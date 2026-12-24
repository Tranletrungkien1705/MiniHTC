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
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần DisbursementType." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.Mst_DisbursementType_CheckDB_FlagActiveNotMatched", message = "FlagActive chỉ nhận 0/1." });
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


        // ===== #B161–#B164 NGÂN HÀNG CỦA ĐẠI LÝ — `Mst_BankDealer_Get` / `_Create` / `_Update` / `_Delete`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // 🔴 WS64 có **ĐỦ BỐN cửa** (`grep -o "_biz.Mst_BankDealer_[A-Za-z]*" | sort -u`) — khác ba danh mục
        //   ở #B158–#B160 chỉ có `_Get`. ⇒ Port đủ bốn, **không thiếu không thừa**.
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy** (lần này vị trí hàm **trùng** trên hai máy —
        //   đã kiểm lại bằng `grep -n` hai bên theo luật `C0-…quadragesimusprimus`):
        //   `4661,4829 / 8ae96d9b6726ab4a75b18a6ff992076a`  (`_Create`)
        //   `5019,5191 / a164c4045389f7fa28d813c8d78470b1`  (`_Update`)
        //   `5390,5531 / 6ad451a4448b0bfe9d1d0f45596c4fce`  (`_Delete`)
        // 🔴 **Khoá đôi `(DealerCode, BankCode)`**; hai cờ **độc lập**: `FlagBankGrt` (ngân hàng **bảo lãnh**)
        //   và `FlagBankPmt` (ngân hàng **thanh toán**). Một ngân hàng có thể giữ **một, cả hai, hoặc không**
        //   vai nào ⇒ **không phải cờ loại trừ lẫn nhau**; port thành một trường "loại ngân hàng" là **sai mô hình**.
        // 🔴 `_Create` có **HAI guard tồn tại**, mỗi cái một hàm riêng:
        //     · `Mst_BankDealer_CheckDB(…)` — cặp (đại lý, ngân hàng) **chưa được khai**;
        //     · `Mst_Bank_CheckDB(…)` — **ngân hàng phải có** trong danh mục `Mst_Bank`.
        //   ⇒ Thiếu guard thứ hai sẽ cho khai ngân hàng **không tồn tại**.
        // 🔴 `_Update` **cập nhật TỪNG PHẦN**, chỉ **BỐN** cột có cờ: `FlagBankGrt` · `FlagBankPmt` ·
        //   `FlagActive` · `Remark`. **`DealerCode`/`BankCode` KHÔNG có cờ** ⇒ **khoá bất biến**
        //   (luật `C0-…quadragesimus`).
        // ⛔ #388 HỢP NHẤT SONG SINH Mst_BankDealer: bốn cửa dưới đây đọc/ghi BẢN CHUẨN DealerBank (bảng DealerBanks — cùng nguồn với /api/dealerbanks).
        //   Create/Update theo bản LIVE WS64 `_Create_20230922` / `_Update_20230922` (Biz.HTC.WH.cs) — thêm 5 cột BankBranchCode/Name, CreditContractNo/Date, CreditAmount.
        // 🔴 `_Delete` **XOÁ THẬT** (`dtDB.Rows[0].Delete()` + `SaveData`), sau khi `CheckDB` xác nhận tồn tại.
        // 🔴🔴 **`LogLUDateTime` ở cụm này CHỈ LƯU NGÀY, MẤT GIỜ**:
        //     `drDB["LogLUDateTime"] = Utils.CUtils.StandardizeDate(DateTime.Now);`
        //     `StandardizeDate` trả **`yyyy-MM-dd`** — khác hẳn các cụm khác dùng
        //     `DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")`. ⇒ Vết sửa ở bảng này **không truy được giờ**.
        //     Ghi lại; port MiniHTC ghi `DateTime` đầy đủ và **nêu rõ khác biệt** (`sourceStoresDateOnly`).
        // 🔴 Mọi đường ghi đều `SaveData` **hai lần** (`_dbMain` và `_dbWH`).
        // 📌 §12: thực thể `BankDealer` + Seeder + DbSet + DTO + có ở **cả POST/PUT và GET**.
        app.MapGet("/api/masters/bank-dealers", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? bankCode, string? flagActive,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) q = q.Where(x => x.BankCode == bankCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive.Trim());

            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.BankCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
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
                    x.BankBranchCode, x.BankBranchName, x.CreditContractNo, x.CreditContractDate, x.CreditAmount,   // #388 cột bản _20230922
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
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "DealerCode bắt buộc." });
            if (string.IsNullOrWhiteSpace(bk))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "BankCode bắt buộc." });

            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });

            var fgrt = string.IsNullOrWhiteSpace(dto.FlagBankGrt) ? "0" : dto.FlagBankGrt.Trim();
            if (fgrt is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", message = "FlagBankGrt chỉ nhận 0/1." });

            var fpmt = string.IsNullOrWhiteSpace(dto.FlagBankPmt) ? "0" : dto.FlagBankPmt.Trim();
            if (fpmt is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", message = "FlagBankPmt chỉ nhận 0/1." });

            // 🔴 Guard đại lý — phải tồn tại trong Dealers
            var dealerOk = await db.Dealers.AnyAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl);
            if (!dealerOk)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Common_InvalidDealerCode",
                    check = new { DealerCode = dl },
                    note = "Đại lý không tồn tại."
                });

            // 🔴 Guard 1 — cặp (đại lý, ngân hàng) chưa được khai.
            var dup = await db.DealerBanks.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dl && x.BankCode == bk);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Mst_BankDealer_CheckDB_BankDealerExist",
                    check = new { DealerCode = dl, BankCode = bk },
                    note = "Nguồn gọi Mst_BankDealer_CheckDB trước khi tạo."
                });

            // 🔴 Guard 2 — NGÂN HÀNG PHẢI CÓ trong Mst_Bank (hàm CheckDB RIÊNG, dễ bị bỏ sót khi port).
            var bankOk = await db.MstBanks.AnyAsync(b => b.OrgId == t.OrgId && b.BankCode == bk);
            if (!bankOk)
                return Results.BadRequest(new
                {
                    error = "ErrHTC.Mst_Bank_CheckDB_NotFound",
                    check = new { BankCode = bk },
                    note = "Nguồn gọi Mst_Bank_CheckDB - guard RIÊNG; thiếu nó sẽ cho khai ngân hàng KHÔNG TỒN TẠI."
                });

            if ((dto.CreditAmount ?? 0) < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CreditAmount phải >= 0." });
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
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagActiveNotMatch", message = "FlagActive chỉ nhận 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankGrt) && dto.FlagBankGrt.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankGrtNotMatch", message = "FlagBankGrt chỉ nhận 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagBankPmt) && dto.FlagBankPmt.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.Mst_BankDealer_CheckDB_FlagBankPmtNotMatch", message = "FlagBankPmt chỉ nhận 0/1." });

            // 🔴 #388 bản LIVE `Mst_BankDealer_Update_20230922`: CHÍN cột có cờ bUpd_* (null = không sửa); khoá (DealerCode, BankCode) BẤT BIẾN.
            var written = new List<string>();
            if (dto.CreditContractNo is not null) { x.CreditContractNo = dto.CreditContractNo; written.Add("CreditContractNo"); }
            if (dto.CreditContractDate is not null) { x.CreditContractDate = dto.CreditContractDate; written.Add("CreditContractDate"); }
            if (dto.CreditAmount is not null) { if (dto.CreditAmount < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "CreditAmount phải >= 0." }); x.CreditAmount = dto.CreditAmount.Value; written.Add("CreditAmount"); }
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

            // 🔴 XOÁ THẬT — `dtDB.Rows[0].Delete()` + SaveData.
            db.DealerBanks.Remove(x);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = true, dealerCode = dl, bankCode = bk,
                hardDeleteNote = "XOA THAT: nguon chay dtDB_Mst_BankDealer.Rows[0].Delete() roi SaveData - khong phai doi co.",
                twoDbNote = "Nguon SaveData hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B165 CỬA GHI CHUNG CHO MASTER — `CommonSaveMasterData_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:152`) + danh sách trắng `myCommon_GetSupportedTable_SaveData`
        //       (`BizHTC.Common.cs`) =====
        // 🔴🔴 **ĐÍNH CHÍNH CÁCH ĐẾM CỬA của luật `C0-…undequadragesimus`**: đếm `_biz.<Tên>_*` ở WS64 là
        //   **CHƯA ĐỦ** để kết luận "danh mục chỉ đọc". Ngoài các cửa **riêng theo bảng**, hệ nguồn còn một
        //   **CỬA GHI CHUNG**: WinForm gọi `BaseService.SaveMasterDataTable(arrTblNameCouple, dsData)`
        //   → WS64 `:507 CommonSaveMasterData` → `_biz.CommonSaveMasterData_New20181119`.
        //   ⇒ Một bảng **không có** `_biz.<Tên>_Update` **vẫn có thể ghi được** qua cửa chung.
        //   ✅ Đã kiểm lại **#B155**: `Mst_CtrCancelTypeDtl` **KHÔNG** nằm trong danh sách trắng
        //     (`grep -c` = 0) và WinForm chỉ dùng nó để **nạp combobox** lý do huỷ ⇒ kết luận "chỉ đọc"
        //     ở #B155 **vẫn đúng**. Ba danh mục #B158–#B160 cũng không có form quản trị.
        // **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `Biz.HTC.WH.cs 152,354 / 0210aaef51b3e463ef5a54b6fd06e61c`
        //   `BizHTC.Common.cs — danh sách trắng / cba5dacfffc9d61a62a1618e56aab611`
        //   ⚠️ **Lại một ca lệch offset**: `BizHTC.Common.cs` có **3888** dòng ở laptop và **3905** ở máy 150;
        //     hàm danh sách trắng bắt đầu **812** vs **829** — **lệch 17 dòng**. Đo cùng dải số ⇒ md5 khác
        //     (`cba5dacf…` vs `67e33cfa…`); căn **theo TÊN** rồi đo 85 dòng ⇒ **khớp**.
        //     (Ca thứ hai liên tiếp — xem luật `C0-…quadragesimusprimus`.)
        // 🔴 **DANH SÁCH TRẮNG 50 BẢNG** — bảng không có trong danh sách bị **từ chối**
        //   (`…_TableNotSupported`); tên bảng không tồn tại trong `dsData` ⇒ `…_TableNotFound`.
        //   ⇒ Đây là **hàng rào an toàn**: cửa chung **không** cho ghi bảng tuỳ ý.
        // 🔴 Tham số là **CẶP** `arrstrTableNamesCouple` (`i` = tên bảng DB, `i+1` = tên bảng trong DataSet),
        //   duyệt `i += 2`; chỉ ghi phần **`GetChanges()`** (dòng đã đổi), rồi `SaveData` **hai lần**
        //   (`_dbMain`, `_dbWH`).
        // ✅ **RBAC lành mạnh**: `myCommon_GetAbilityOfUser` + `myCommon_CheckHTCDirect` — **không** bị comment.
        // 🔴 **Kiểm đặc biệt sau khi ghi `Mst_CarPrice`**: truy vấn lại
        //   `… where FlagActive = '1' group by SpecCode having Count(0) > 1` — nếu **một `SpecCode` có hơn một
        //   giá đang hiệu lực** thì **ném `…_SpecialRecheck`** (và transaction bị huỷ).
        //   ⇒ Đây là **guard hậu-ghi**, không phải guard đầu vào; port bỏ qua sẽ cho phép **hai giá cùng hiệu lực**.
        app.MapPost("/api/masters/common-save", async (
            CommonSaveMasterDto dto, AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Danh sách trắng 50 bảng — đúng thứ tự nguồn.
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


        // ===== #B166 VÁ PARITY `Mst_CarAllocationByArea` — guard biên độ từng miền nằm ở CLIENT =====
        // 🔴 Màn **đã port** (`/api/carallocations`) với guard **tổng ba miền = 100**. Đọc WinForm
        //   `FrmMst_CarAllocationByArea.cs` (396 dòng) thấy **đủ BỐN lớp kiểm**, port cũ **chỉ có lớp 4**:
        //     1. **rỗng** ⇒ *"Tỷ lệ Miền … (%) không được để trống!"* (từng miền);
        //     2. **không phải số** ⇒ `Util.IsNumeric` (từng miền);
        //     3. **ngoài `[0, 100]`** ⇒ *"Tỷ lệ Miền Bắc(%) phải >= 0 và <= 100!"* (từng miền) — **port cũ chỉ
        //        chặn `< 0`, KHÔNG chặn `> 100`**;
        //     4. **tổng ≠ 100** ⇒ *"Tổng Tỷ lệ 3 Miền(%) phải = 100!"*.
        // 🔴🔴 **CẢ BỐN LỚP NẰM Ở CLIENT (WinForm), KHÔNG Ở BIZ**: cửa ghi là
        //   `CommonSaveMasterData` **dùng chung cho 50 bảng** nên **không thể** chứa luật riêng của bảng này.
        //   ⇒ Ở hệ cũ, ai gọi thẳng WS **bỏ qua được toàn bộ bốn lớp**. Bản port đặt guard ở **API** là
        //     **chặt hơn nguồn** — nêu rõ để người đối soát không tưởng là lệch nghiệp vụ.
        app.MapPost("/api/carallocations/validate", (CarAllocationValidateDto dto) =>
        {
            var errs = new List<string>();
            void Check(string mien, decimal? v)
            {
                if (v is null) { errs.Add($"Tỷ lệ Miền {mien}(%) không được để trống!"); return; }
                if (v < 0 || v > 100) errs.Add($"Tỷ lệ Miền {mien}(%) phải >= 0 và <= 100!");
            }
            Check("Bắc", dto.MBPercent);
            Check("Trung", dto.MTPercent);
            Check("Nam", dto.MNPercent);
            var total = (dto.MBPercent ?? 0) + (dto.MTPercent ?? 0) + (dto.MNPercent ?? 0);
            if (errs.Count == 0 && total != 100) errs.Add("Tổng Tỷ lệ 3 Miền(%) phải = 100!");

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                total,
                fourLayerNote = "WinForm FrmMst_CarAllocationByArea.cs co DU BON lop kiem, port cu chi co lop 4: (1) rong; (2) khong phai so (Util.IsNumeric); (3) ngoai [0,100] TUNG MIEN - port cu chi chan < 0, KHONG chan > 100; (4) tong != 100.",
                clientSideNote = "CA BON LOP NAM O CLIENT (WinForm), KHONG o biz: cua ghi la CommonSaveMasterData DUNG CHUNG cho 50 bang nen KHONG THE chua luat rieng cua bang nay. O he cu, ai goi thang WS BO QUA DUOC toan bo bon lop. Ban port dat guard o API la CHAT HON NGUON - neu ro de nguoi doi soat khong tuong la lech nghiep vu."
            });
        }).RequireAuthorization();


        // ===== #B167/#B168/#B169 BA MASTER GHI QUA CỬA CHUNG — `Mst_PortType` · `Mst_SalesOrderType` ·
        //       `Mst_DealerSalesGroupType` =====
        // 📌 Ba bảng này **có trong danh sách trắng** của cửa ghi chung (#B165) nhưng **không có** hàm biz
        //   riêng nào ⇒ đúng loại bảng mà luật `C0-…quadragesimusquintus` cảnh báo: đếm `_biz.<Tên>_*` = 0
        //   **không** có nghĩa là chỉ đọc. Nguồn nghiệp vụ ở đây là **WinForm**, không phải biz.
        // **3B trên WinForm (file nguồn thật của luật nghiệp vụ), khớp cả 2 máy**:
        //   `Views/Admin/Dealer/FrmPortType.cs         370 dòng / 5c292deceb7e060d863b647448f000a6`
        //   `Views/Admin/Product/FrmSalesOrderType.cs  368 dòng / f34ede9982bdfdab59dff402548c030c`
        // 🔴🔴 **TÊN HẰNG C# KHÁC GIÁ TRỊ CHUỖI — bẫy đặt tên cột**:
        //     `TblPortType.PortTypeCode = **"PORTTYPE"**` (không phải `"PortTypeCode"`);
        //     `TblPortType.PortTypeName = **"PORTTYPENAME"**`;
        //     `TblSoType.SO_Type = **"SOTYPE"**`; `TblSoType.SO_TypeName = **"SOTYPENAME"**`;
        //     `TblCommon.Status = **"STATUS"**`.
        //   ⇒ Port lấy **tên hằng** làm tên cột là **sai tên cột thật**. Phải đọc **giá trị** hằng.
        //   ⚠️ Cùng khuôn ở tên bảng: `DbTable.Tbl_Port_Type = **"Mst_PortType"**`,
        //     `DbTable.Tbl_So_Type = **"Mst_SalesOrderType"**` — `grep "Port_Type"` **không** ra tên bảng thật.
        // 🔴 Cả hai form ghi bằng **cặp trùng nhau**: `new string[] { DbTable.Tbl_X, DbTable.Tbl_X }`
        //   (tên bảng DB **và** tên bảng DataSet giống hệt) rồi `SaveMasterDataTable(...)` ⇒ đi vào
        //   cửa chung `CommonSaveMasterData` (#B165).
        // 🔴 Trạng thái ở hai bảng này là cột **`STATUS`** (`TblCommon.Status`), **không** phải `FlagActive`
        //   như phần lớn master khác — đừng đồng nhất hai tên.
        // 🔴 **#B169 `Mst_DealerSalesGroupType` KHÔNG có form quản trị**: chỉ được `MasterInit` nạp một lần
        //   vào `ListSGroupType` (`TERP.HTCClient/Common/MasterInit.cs:65,108,281`) để đổ combobox.
        //   ⇒ **Chỉ đọc trên thực tế**, dù **có** trong danh sách trắng cửa ghi chung. Không sinh endpoint ghi.
        //     (Đây là ca "có trong whitelist nhưng vẫn chỉ đọc" — bổ sung cho quy trình ba bước ở #B165.)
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
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần PortType." });
            var st = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (st is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0/1." });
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
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần SOType." });
            var st = string.IsNullOrWhiteSpace(dto.Status) ? "1" : dto.Status.Trim();
            if (st is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "Status chỉ nhận 0/1." });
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


        // #321 FrmSalesGroupType.btnApply_Click (Views/Admin/Dealer/FrmSalesGroupType.cs:181-246) → SaveMasterDataTable(Mst_DealerSalesGroupType):
        // mã ToUpper().Trim(); dòng NEW ⇒ thêm, EDIT ⇒ sửa tên, DELETE ⇒ xoá. Form chỉ ghi 2 cột SalesGroupType + SalesGroupTypeName.
        app.MapPost("/api/masters/dealer-salesgroup-types", async (DealerSalesGroupTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.SalesGroupType ?? "").ToUpper().Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cần mã nhóm loại bán (SalesGroupType)." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0/1." });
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



        // ===== #B170/#B171 PHÍ BẢO HIỂM THEO HỢP ĐỒNG — `Mst_InsuranceFee_Save` (`DataWH/Biz.HTC.WH.cs`)
        //       + màn `FrmMst_InsuranceFee` =====
        // 🔴 WS64 **chỉ có MỘT cửa `_Save`** (`grep -o "_biz.Mst_InsuranceFee_[A-Za-z]*"`) — **không có
        //   `_Get` riêng**; màn nạp dữ liệu bằng đường khác. Bảng **cũng có** trong danh sách trắng cửa chung.
        // **3B khớp cả 2 máy** (căn theo TÊN — lại lệch 5 dòng, cùng file với #B159):
        //   laptop `197467,197830` · máy 150 `197472,197835` ⇒ **`7cad72471debff47c4afb0c56c726a1f`**.
        //   ⚠️ Đo cùng dải số cho md5 khác (`7cad7247…` vs `cd2a3cb8…`) — **ca lệch offset thứ ba**.
        // 🔴🔴 **CLIENT CHIA BA LÔ, GỌI CÙNG MỘT HÀM BA LẦN** (`FrmMst_InsuranceFee.cs:263,272,281`):
        //     · lô **thêm**  → `Mst_InsuranceFee_Save(objFlagIsDelete = **"0"**, …)`
        //     · lô **sửa**   → `Mst_InsuranceFee_Save(objFlagIsDelete = **"0"**, …)`
        //     · lô **xoá**   → `Mst_InsuranceFee_Save(objFlagIsDelete = **"1"**, …)`
        //   ⇒ Biz **không phân biệt thêm với sửa** — cả hai đều `FlagIsDelete = "0"`; việc tách lô là **của
        //     client**, dựa trên `TblCommon.Status == EditStatus.ITEM_VALUE_STT_DELETE`.
        //   ⇒ Port thành một endpoint nhận **cả ba lô cùng lúc** là **đổi ngữ nghĩa giao dịch**: ở nguồn, ba
        //     lô là **ba lời gọi độc lập** — lô sau lỗi thì lô trước **đã ghi rồi**. Giữ đúng: mỗi lô một lời gọi.
        // 🔴 **BỐN guard, mỗi cái một mã lỗi**, kiểm trên **`Rows[0]`** (bảng đầu vào chỉ dùng dòng đầu):
        //     · bảng thiếu ⇒ `…_Input_Mst_InsuranceFeeTblNotFound`
        //     · `InsuranceContractNo` rỗng ⇒ `…_InvalidInsuranceContractNo`
        //     · `EffStartDate` rỗng ⇒ `…_InvalidEffStartDate`  (chuẩn hoá bằng **`StdDate`**)
        //     · `InsurancePercent` rỗng **hoặc `< 0`** ⇒ `…_InvalidInsurancePercent`
        //       ⚠️ **Không chặn `> 100`** — khác `Mst_CarAllocationByArea` (#B166) chặn `[0,100]`. Không tự thêm.
        // 🔴🔴 **GUARD TRÙNG CHỈ CHẠY Ở NHÁNH XOÁ**: `if (bIsDelete) { … select top 1 … where
        //   t.InsuranceContractNo = @… ; if (rows > 0) throw …_ExistInsuranceContractNo; }`
        //   ⇒ Tên mã lỗi là *"Exist…"* nhưng nó **chặn khi TÌM THẤY** trong lúc **xoá** — đọc lướt theo tên
        //     sẽ tưởng là guard chống trùng lúc **thêm**. **Nhánh thêm KHÔNG có guard trùng.**
        // 🔴 Cột ghi: `InsuranceContractNo` · `InsurancePercent` · `EffStartDate` · `FlagActive` ·
        //   `LogLUDateTime` · `LogLUBy`. Cột thật (`DbDefine.cs:5284`) viết HOA: `INSURANCECONTRACTNO`,
        //   `INSURANCEPERCENT`, `EFFSTARTDATE`, `FLAGACTIVE` (bẫy tên hằng ≠ giá trị — luật `C0-…quadragesimusseptimus`).
        // 📌 Thực thể `InsuranceFee` **đã có sẵn** trong MiniHTC (port trước từ nguồn khác) và có **thêm** cột
        //   `Code`/`InsCompanyCode`/`InsTypeCode`/`Fee` **không thuộc** `Mst_InsuranceFee`. Giữ nguyên, chỉ
        //   dùng đúng bốn cột của nguồn; ghi rõ để người sau không tưởng nguồn có các cột kia.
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
            // 🔴 Bảng đầu vào bắt buộc; nguồn chỉ dùng Rows[0].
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
                // 🔴 Guard TRÙNG CHỈ Ở NHÁNH XOÁ — tên là "Exist…" nhưng chặn khi TÌM THẤY.
                if (cur is not null)
                    return Results.BadRequest(new
                    {
                        error = "Mst_InsuranceFee_Save_ExistInsuranceContractNo",
                        check = new { InsuranceContractNo = contractNo },
                        deleteGuardNote = "GUARD TRUNG CHI CHAY O NHANH XOA: 'if (bIsDelete) { select top 1 ... where t.InsuranceContractNo = @...; if (rows > 0) throw ..._ExistInsuranceContractNo; }'. Ten ma loi la 'Exist...' nhung no CHAN KHI TIM THAY trong luc XOA - doc luot theo ten se tuong la guard chong trung luc THEM. Nhanh THEM KHONG co guard trung."
                    });
                return Results.Ok(new { deleted = 0, flagIsDelete = "1", note = "Khong tim thay dong khop - nguon khong nem loi o truong hop nay." });
            }

            // 🔴 Nhánh ghi: thêm hoặc sửa — biz KHÔNG phân biệt (client mới tách lô).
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


        // ===== #B58 AUDIT TOÀN CỤM BỘ LỌC ZONE CỦA 2010.HTC (kết quả quét, không đổi hành vi) =====
        // Bối cảnh: sổ đã có luật "bind `@strZoneCode = NULL` trong filter `(@x='' or …)` ⇒ loại sạch dòng"
        // (ghi cho DMS.Sales). Lượt này quét **toàn bộ** `TERP.BizHTC.SQLQuery/RptSQLQuery.cs` của 2010.HTC.
        // 🔴 **HAI DẠNG cùng tồn tại** trong cùng đợt rollout zone `_New20260514`:
        //   · **BAKE** — `('@strZoneCode' = '' or mdz.ZoneCode = '@strZoneCode')`, **có bọc nháy**: **10** site.
        //     Được `CmUtils.StringUtils.Replace` thay chuỗi ⇒ null thành rỗng ⇒ **an toàn**.
        //     (Báo cáo **công nợ** `RptDebitReport02_New20260514` thuộc nhóm này — đã kiểm, KHÔNG dính bug.)
        //   · **PARAM runtime** — `(@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)`, **không nháy**: **29** site.
        //     Với `@strZoneCode = NULL`: `NULL = ''` → UNKNOWN và `ZoneCode = NULL` → UNKNOWN ⇒ **loại sạch dòng**.
        // ✅ **ĐÃ ĐẾM TOÀN BỘ (#B61 đính chính #B58)** — `TERP.BizHTC/` (bỏ `Backup/`):
        //    **37** site bind `"@strZoneCode", strZoneCode` · **35** site có dòng coalesce
        //    `strZoneCode = TUtils.CUtils.IsNullOrEmpty(strZoneCode) ? "" : TUtils.CUtils.StandardizeParam(strZoneCode);`
        //    (cần vì `StandardizeParam` **trả `null`** khi rỗng — `TERP.Utils/Utils.cs:351-355`).
        //    **Hai site còn lại KHÔNG phải bug**, đã kiểm từng cái:
        //      · `RptDebitReport02_New20260514` (`BizHTC.Report.cs:1829`) — bind qua **`Replace` (bake)**, khớp
        //        dạng `N'@strZoneCode'` trong SQL ⇒ null thành rỗng ⇒ an toàn.
        //      · `Mst_DealerZone_Update` (`BizHTC.MasterData.cs:5566`) — `@strZoneCode` dùng trong
        //        `t.ZoneCode <> @strZoneCode` (kiểm trùng khi SỬA master), **không phải** filter tuỳ chọn.
        //    ⇒ **KHÔNG có site nào bị bỏ sót** ở 2010.HTC. Bản ghi trước của #B58 nói
        //      `Rpt_DlrContractGet_WH_New20190619` "thiếu coalesce" là **SAI**: nó **CÓ** dòng coalesce
        //      (`BizHTC.Contract.cs:10940`, bind ở `:10956`) — lần quét trước dùng cửa sổ `awk NR<s+120`
        //      nên không tới được offset 288 của hàm. Xem luật `C0-…vicesimusnonus`.
        // ✅ **MiniHTC KHÔNG mắc bẫy này**: mọi bộ lọc tuỳ chọn ở đây dùng `if (!string.IsNullOrWhiteSpace(x))`
        //    rồi mới thêm điều kiện — null/rỗng ⇒ **bỏ qua bộ lọc**, đúng ý định. Giữ nguyên khuôn này.
        // ⚠️ NỢ CÓ NHÃN: các báo cáo vừa port ở #B54–#B57 **chưa có** bộ lọc zone dù nguồn có — cần bổ sung khi
        //    MiniHTC nối `Mst_DealerZone` vào tầng báo cáo.

        // ===== Vùng đại lý (DealerZone — port 1:1 FrmMst_DealerZone, 2010.HTC/Admin/Product) =====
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
            }).ToListAsync();   // #B92 §12, Round 139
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


        // ===== #B92 GẮN ĐẠI LÝ VÀO VÙNG — `Mst_DealerZone_Add` (viết lại) =====
        // Trace LIVE: WS → `_biz.Mst_DealerZone_Add` (`BizHTC.MasterData.cs:5078`, thân **`Mst_DealerZone_AddX`**
        //   `:5208`). 3B đo thật, **khớp cả 2 máy**: start=5208 md5 `7eb65378ebb16e8f7b50965aa3bf21f8`.
        // 🔴 **"Add" THỰC CHẤT LÀ UPSERT CÓ HỒI SINH — port cũ chặn nhầm**:
        //      · cặp (Dealer, Zone) **đã có VÀ `FlagActive = '1'`** ⇒ **NÉM** `…_DealerZoneExist`;
        //      · cặp **đã có NHƯNG `FlagActive = '0'`** ⇒ `bIsUpdate = true` ⇒ **UPDATE bật lại (HỒI SINH)**;
        //      · cặp **chưa có** ⇒ `bIsUpdate = false` ⇒ **INSERT**.
        //    ⇒ Nguồn **không bao giờ sinh dòng thứ hai** cho cùng cặp, và **luôn** bật lại được cặp đã tắt.
        //    Port cũ chặn **mọi** cặp đã tồn tại (kể cả đã tắt) ⇒ cặp bị tắt **vĩnh viễn không thêm lại được**.
        // 🔴 **`bIsUpdate` đi xuống SQL dưới dạng CHUỖI** `'true'` / `'false'`
        //    (`and f.bIsUpdate = 'true'` / `and t.bIsUpdate = 'false'`) vì `MyBuildDBDT_Common` đổ `bool`
        //    ra chuỗi. Port đừng quy ước `1/0`.
        // 🔴 **HAI guard danh mục — CẢ HAI đều đòi ĐANG HOẠT ĐỘNG**:
        //      `Mst_Dealer_CheckDB_New20210415(…, Flag.Yes, **Flag.Active**, …)`
        //      `Mst_Zone_CheckDB(…, Flag.Yes, **Flag.Active**, …)`
        //    ⚠️ **Chú ý đối chiếu #B89**: cũng là `Mst_Zone_CheckDB` nhưng ở `Mst_Zone_Update` tham số thứ ba
        //      truyền **chuỗi RỖNG** (cố ý không kiểm active, để còn bật lại vùng đã tắt). **Cùng một hàm
        //      check, hai cách gọi khác nhau tuỳ nghiệp vụ** — phải đọc từng lời gọi.
        // 🔴 Nguồn ghi **cả `_dbMain` và `_dbWH`**; đầu vào là **BẢNG** (`#input_Mst_DealerZone`) nhiều dòng,
        //    rỗng ⇒ **BỊ TỪ CHỐI** (`…_Input_DealerZoneTblInvalid`) — khuôn #B82/#B86.
        // 🔴 Cột dấu vết là **`LogLUDTime`** ở nguồn (như #B89); MiniHTC đặt `LogLUDateTime` — giữ ánh xạ.
        app.MapPost("/api/dealerzones", async (List<DealerZoneDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Đầu vào là BẢNG; rỗng ⇒ TỪ CHỐI.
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

                // Guard 1: đại lý phải TỒN TẠI và ĐANG HOẠT ĐỘNG.
                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dl);
                if (dealer is null || dealer.FlagActive != "1")
                    return Results.BadRequest(new { error = "ErrHTC.Common_InvalidDealerCode", check = new { Idx = i, DealerCode = dl } });

                // Guard 2: VÙNG phải TỒN TẠI và ĐANG HOẠT ĐỘNG (khác #B89 vốn truyền "" = không kiểm).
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
                    // bIsUpdate = true ⇒ HỒI SINH, KHÔNG insert dòng mới.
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


        // ===== Điều khoản thanh toán (PaymentTerm — port 1:1 FrmMst_Dieu_Khoan_ThanhToan, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/paymentterms", async (AppDbContext db, ITenantContext t, string? active, string? model) =>
        {
            var q = db.PaymentTerms.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(p => p.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(p => p.ModelCode == model);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                p.PMTermNo, p.EffectiveDateFrom, p.EffectiveDateTo, p.ModelCode, p.SpecCode, p.FlagDepositPmt, p.DepositPercent, p.GuaranteePercent,
                p.GuaranteeDays, p.DepositDutyEndDays, p.GuaranteeEndDays, p.DepositDealDateDays, p.FlagActive, p.CreatedAt,   // #1256 §12
                p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy,
                // Số dòng model/quy cách áp dụng — chi tiết lấy ở /api/paymentterms/{no}/details.
                details = db.PaymentTermDetails.Count(d => d.OrgId == t.OrgId && d.PMTermNo == p.PMTermNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Danh sách model/quy cách áp dụng cho 1 điều khoản (lưới của FrmNew_Dieu_Khoan_ThanhToan).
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
            return Results.Ok(new { p.PMTermNo, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy, details = details.Count, message = "Tạo thành công" });
        }).RequireAuthorization();


        // Sửa điều khoản (MODE_EDIT của form → biz Mst_PaymentTerm_Update): thay TRỌN header + lưới model.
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
            return Results.Ok(new { p.PMTermNo, p.CreatedDate, p.CreatedBy, p.LogLUDateTime, p.LogLUBy, details = details.Count, message = "Sửa thành công" });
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


        // ===== Quy cách xe (CarSpec — port 1:1 FrmCarSpec, 2010.HTC/Admin/Product) =====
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
                    c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #360 #1256 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carspecs", async (CarSpecDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SpecCode))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstSpecCodeNotFound", code = "ErrHTC.CommonAppData_MstSpecCodeNotFound", message = "Chưa nhập mã Spec." });
            var code = dto.SpecCode.Trim().ToUpperInvariant();
            if (await db.CarSpecs.AnyAsync(c => c.OrgId == t.OrgId && c.SpecCode == code))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstCarSpecExist", code = "ErrHTC.CommonAppData_MstCarSpecExist", message = $"Mã Spec {code} đã tồn tại!" });
            // audit 2026-09-03: guard bổ sung đúng nguồn FrmCarSpec.cs (gviewDB_ValidatingEditor + btnApply_Click)
            if (string.IsNullOrWhiteSpace(dto.RootSpec))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", code = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "RootSpec không để trống." });
            var root = dto.RootSpec.Trim().ToUpperInvariant();
            var assembly = (dto.AssemblyStatus ?? "").Trim().ToUpperInvariant();
            var flagInv = dto.FlagInvoiceFactory == "1" ? "1" : "0";
            if (assembly == "CKD" && flagInv != "1") return Results.BadRequest(new { error = "ErrHTC.Mst_CarSpec_CKD_InvoiceFactoryRequired", code = "ErrHTC.Mst_CarSpec_CKD_InvoiceFactoryRequired", message = "Xe CKD phải có Hóa đơn nhà máy" });
            if (assembly == "CBU" && string.IsNullOrWhiteSpace(dto.OriginNo)) return Results.BadRequest(new { error = "ErrHTC.Mst_CarSpec_CBU_OriginRequired", code = "ErrHTC.Mst_CarSpec_CBU_OriginRequired", message = "Xe CBU phải có Xuất xứ" });
            if (root != code)
            {
                // RootSpec tham chiếu 1 spec khác đã tồn tại + đang active + cùng ModelCode (nguồn: CheckRootSpec + "Thêm mới spec - RootSpec phải active")
                var rootSpec = await db.CarSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SpecCode == root);
                if (rootSpec is null) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstCarSpecNotFound", code = "ErrHTC.CommonAppData_MstCarSpecNotFound", message = $"RootSpec {root} không hợp lệ." });
                if (rootSpec.FlagActive != "1") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstCarSpecNotMatch", message = $"RootSpec: {root} inactive." });
                if (!string.Equals(rootSpec.ModelCode, dto.ModelCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", code = "ErrHTC.CommonAppData_MstModelNotMatchWithSpecCode", message = $"RootSpec {root} không hợp lệ. Các specCode cùng RootSpec phải cùng ModelCode." });
            }
            // #360 LoaiThung là ô chọn từ Mst_LoaiThung (FrmCarSpec Foton) ⇒ giá trị gửi lên phải có trong master đang hoạt động.
            var loaiThung = string.IsNullOrWhiteSpace(dto.LoaiThung) ? null : dto.LoaiThung.Trim();
            if (loaiThung is not null && !await db.LoaiThungMsts.AnyAsync(x => x.OrgId == t.OrgId && x.LoaiThung == loaiThung && x.FlagActive == "1"))
                return Results.BadRequest(new { error = "Mst_LoaiThung_NotExist", code = "Mst_LoaiThung_NotExist", message = $"Loại thùng {loaiThung} không có trong danh mục.", LoaiThung = loaiThung });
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


        // ===== Giá màn hình AVN (AVNPrice — port 1:1 FrmMst_AVNPrice, 2010.HTC/Admin/Product) =====
        app.MapGet("/api/avnprices", async (AppDbContext db, ITenantContext t, string? active, string? code) =>
        {
            var q = db.AVNPrices.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(active)) q = q.Where(a => a.FlagActive == active);
            if (!string.IsNullOrWhiteSpace(code)) q = q.Where(a => a.AVNCode.Contains(code.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(a => a.Id).Take(500).Select(a => new { a.AVNCode, a.UnitPriceAVN, a.EffDateTime, a.FlagActive, a.CreatedAt }).ToListAsync();   // #1256 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/avnprices", async (AVNPriceDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.AVNCode)) return Results.BadRequest(new { error = "Chưa nhập mã AVN." });
            if (dto.UnitPriceAVN <= 0) return Results.BadRequest(new { error = "Đơn giá phải > 0." });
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


        // ===== #2104 Điều kiện tự động tạo DO (DOATCondition — port 1:1 FrmNewSetupConditionForDOAuto/FrmMngSetupConditionForDOAuto,
        // 2010.HTC/Sales; biz LIVE `Mst_DOATCondition_Add_New20180124` → `_AddX_New20190124`, BizHTC/DMS40/0.01.Master.cs:2104/3415,
        // xác nhận LIVE qua WS `Mst_DOATCondition_Add` tại WSHTC.asmx.cs:24635) =====
        // 🔴 [nợ port, sửa 05/10/2026, #2104] `DOATConditionCode` KHÔNG phải mã server tự sinh theo timestamp — nguồn để
        // CLIENT tự chọn/sửa mã (form gợi ý qua `GetDOATConditionCode()` nhưng ô nhập vẫn sửa được), biz validate
        // bằng `Mst_DOATCondition_CheckDB(strFlagExistToCheck=Inactive)` = mã PHẢI CHƯA tồn tại. Port cũ bỏ qua
        // hoàn toàn, luôn tự sinh `"DOAT"+timestamp`.
        // 🔴 Biz bắt buộc 5 cờ (FlagCQEndDate/FlagTaxPaymentDate/FlagPtmCoc/FlagDutyComplete/FlagModel) KHÔNG được
        // rỗng (ném `_InvalidFlag*` riêng từng cờ) — port cũ coi rỗng = "0" lặng lẽ.
        // ⚪ **KIỂM TRA ÂM TÍNH quan trọng**: form WinForm (`btnApply_Click`) có BUG COPY-PASTE thật — nhánh `else`
        // của `FlagDutyComplete` nhầm xoá `strValFrom/strValTo` (biến của PmtCoc) thay vì biến DutyComplete của
        // chính nó, có thể xoá mất % PmtCoc hợp lệ khi tắt cờ DutyComplete. ĐỌC TRỌN biz layer (`AddX_New20190124`,
        // :2326-2368) xác nhận biz XỬ LÝ ĐÚNG, ĐỘC LẬP từng cặp (ép 0 khi cờ tắt, không đụng cặp kia) — bug chỉ ở
        // tầng client WinForm (không có khái niệm tương đương trong MiniHTC vì API chỉ có 1 tầng). Port theo biz
        // (đúng), KHÔNG tái hiện bug client.
        // 📌 Khoảng 0-100% không có trong biz nhưng CÓ trong client (`txtPercentFrom_Validating`/`txtPercentTo_Validating`)
        // — giữ nguyên (port cũ đã có đúng).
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
            if (dto.EffDateStart is null) return Results.BadRequest(new { error = "Vui lòng chọn Ngày hiệu lực từ!" });
            if (dto.EffDateEnd is null) return Results.BadRequest(new { error = "Vui lòng chọn Ngày hiệu lực đến!" });
            if (dto.EffDateEnd < dto.EffDateStart) return Results.BadRequest(new { error = "Ngày hiệu lực đến phải >= ngày hiệu lực từ." });
            if (string.IsNullOrWhiteSpace(dto.FlagCQEndDate)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagCQEndDate" });
            if (string.IsNullOrWhiteSpace(dto.FlagTaxPaymentDate)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagTaxPaymentDate" });
            if (string.IsNullOrWhiteSpace(dto.FlagPtmCoc)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagPtmCoc" });
            if (string.IsNullOrWhiteSpace(dto.FlagDutyComplete)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagDutyComplete" });
            if (string.IsNullOrWhiteSpace(dto.FlagModel)) return Results.BadRequest(new { error = "Mst_DOATCondition_Add_InvalidFlagModel" });
            var flagPtm = dto.FlagPtmCoc == "1"; var flagDuty = dto.FlagDutyComplete == "1"; var flagModel = dto.FlagModel == "1";
            if (flagPtm)
            {
                if (dto.PtmCocFrom < 0 || dto.PtmCocFrom > 100 || dto.PtmCocTo < 0 || dto.PtmCocTo > 100)
                    return Results.BadRequest(new { error = "Vui lòng nhập giá trị từ 0 - 100!" });
                if (dto.PtmCocTo < dto.PtmCocFrom) return Results.BadRequest(new { error = "% thanh toán cọc đến phải >= từ." });
            }
            if (flagDuty)
            {
                if (dto.DutyCompleteFrom < 0 || dto.DutyCompleteFrom > 100 || dto.DutyCompleteTo < 0 || dto.DutyCompleteTo > 100)
                    return Results.BadRequest(new { error = "Vui lòng nhập giá trị từ 0 - 100!" });
                if (flagPtm && dto.DutyCompleteFrom < dto.PtmCocFrom)
                    return Results.BadRequest(new { error = "Vui lòng nhập giá trị từ 0 - 100 và lớn hơn hoặc bằng % thanh toán cọc từ!" });
            }
            var models = (dto.Models ?? new()).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct().ToList();
            var details = dto.Details ?? new();
            if (flagModel && models.Count == 0 && details.Count == 0) return Results.BadRequest(new { error = "Vui lòng chọn danh sách model!" });
            // Mst_DOATCondition_CheckDB(Inactive): mã PHẢI CHƯA tồn tại — client tự chọn, rỗng thì Mini tự gợi ý.
            var no = string.IsNullOrWhiteSpace(dto.DOATConditionCode) ? "DOAT" + DateTime.Now.ToString("yyMMddHHmmss") : dto.DOATConditionCode.Trim().ToUpperInvariant();
            if (await db.DOATConditions.AnyAsync(x => x.OrgId == t.OrgId && x.DOATConditionCode == no))
                return Results.BadRequest(new { error = $"Mã điều kiện {no} đã tồn tại.", code = "Mst_DOATCondition_CheckDB_Existed" });
            var by = (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var c = new DOATCondition
            {
                OrgId = t.OrgId, DOATConditionCode = no, EffDateStart = dto.EffDateStart.Value, EffDateEnd = dto.EffDateEnd.Value,
                FlagCQEndDate = dto.FlagCQEndDate == "1" ? "1" : "0", FlagTaxPaymentDate = dto.FlagTaxPaymentDate == "1" ? "1" : "0",
                // Biz: cờ tắt => ép 0, ĐỘC LẬP từng cặp (không tái hiện bug chéo cặp của client WinForm).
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
            return Results.Ok(new { c.DOATConditionCode, models = flagModel ? (details.Count > 0 ? details.Count : models.Count) : 0, message = "Thiết lập thành công!" });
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


        // ===== #5840 SỬA INLINE trên lưới quản lý — `FrmMst_DOATCondition.btnSave_Click` (2021.1.TCMotor/DMSales.Foton) =====
        // Trace: menu sống `FrmMain.cs:1298` → `btnSave_Click` → `ps.Mst_DOATCondition_Update(code, effDateEnd,
        // flagActive)` (`ProductService.cs:699`, mask LUÔN cứng cả hai cột) → WS → biz cùng tên
        // (`BizHTC/BizHTC.MasterData.cs:13586`, LIVE) — KHÁC route `/toggle` đã port trước (chỉ lật 0/1):
        // hàm này nhận GIÁ TRỊ TUỲ Ý cho `FlagActive` (không chỉ đảo ngược) VÀ sửa thêm `EffDateEnd`.
        // 🔴 Guard: `EffDateStart` (đọc từ DB) PHẢI <= `EffDateEnd` mới (so sánh chuỗi ngày chuẩn hoá) — nếu
        //   không, ném `Mst_DOATCondition_Update_InvalidEffDateEndAfterEffDateStart`.
        // ⚪ Khối kiểm "`EffDateEnd` rỗng thì lỗi" đã bị COMMENT HẲN ở nguồn (dòng 13674-13681) — `EffDateEnd`
        //   rỗng được CHO QUA ÂM THẦM, không phải tính năng, không bịa guard giúp nguồn.
        // 🔴 #Round113 TRẢ NỢ 1:1 theo BizHTC.MasterData.cs:13727-13760: lưu snapshot đầy đủ vào Mst_DOATConditionHist.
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

            // #Round113 Trả nợ 1:1 BizHTC.MasterData.cs:13723-13785: ghi snapshot vào Mst_DOATConditionHist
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
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.MasterData.cs:13586-13785: Ghi snapshot đầy đủ vào Mst_DOATConditionHist." });
        }).RequireAuthorization();


        app.MapGet("/api/doatconditions/{code}/histories", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var items = await db.DOATConditionHists.Where(h => h.OrgId == t.OrgId && h.DOATConditionCode == code)
                .OrderByDescending(h => h.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new { code, count = items.Count, items });
        }).RequireAuthorization();

        // #5794: them 5 bo loc cua FrmQL_DeNghiGDNganHang.btnSearch_Click con thieu (doc dung tu nguon,
        // SalesService.cs:36559-36604, RQ_BankingTransactions_Get — tat ca deu "=" chinh xac, TRU CreatedDate
        // la khoang). strRQ_BANKINGTRANSNO la "=" (khong phai LIKE/tim gan dung) — giu dung, khong doan contains.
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
                .Select(b => new { b.RQ_BankingTransNo, b.BankCode, b.BkTransType, b.LoanType, b.DisbursementDate, b.AmountDisbursed, b.TotalAmount, b.BkTransStatus, b.Remark, b.CreatedDate, b.SentAt, b.ApprovedDate, b.BkTransBankStatus, b.PushedToBankAt,   // #276 §12
                    b.RefBankCode, b.BankRemark, b.BankUpdatedAt,
                    b.LDNo, b.DisbursementTerm, b.DisbursementInterestRate,
                    b.MDNo, b.GrtAmount, b.GrtDateStart, b.GrtDateEnd, b.GrtTerm, b.GrtFee, b.GrtLatePmtDate,
                    b.LCNo, b.LCAmount, b.LCStartDate, b.LCEndDate,
                    // #137 parity: nguồn ghi 9 cột này ở RQ_BankingTransactions mà port cũ thiếu.
                    b.DealerCode, b.BizResNumber, b.CreatedBy, b.ApprovedBy,
                    b.FinishDate, b.FinishBy, b.CancelDate, b.CancelBy, b.LogLUDateTime, b.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/bankingtrans/bankstatuses", () => Results.Ok(new
        {
            bankStatuses = bkTransBankStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            bankCodes = new[] { "VieTin", "VIETINBANK" },
            note = "Trạng thái NỘI BỘ chỉ đồng bộ theo ngân hàng khi ngân hàng trả F, C hoặc R — mức duyệt A0..A5 KHÔNG đổi trạng thái nội bộ.",
        })).RequireAuthorization();


        app.MapPost("/api/bankingtrans/{no}/bank-update", async (
            string no, BankingTransUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            var st = (dto.BkTransBankStatus ?? "").Trim();
            if (!bkTransBankStatusNames.ContainsKey(st))
                return Results.BadRequest(new { error = $"Trạng thái ngân hàng không hợp lệ: {st}." });

            r.BkTransBankStatus = st;
            r.BankRemark = dto.BankRemark;
            if (!string.IsNullOrWhiteSpace(dto.RefBankCode)) r.RefBankCode = dto.RefBankCode!.Trim();

            // 🔴 Đồng bộ trạng thái NỘI BỘ CÓ ĐIỀU KIỆN — chỉ khi ngân hàng trả F / C / R
            // (BizHTC.VPBank.cs:4028-4042). Mức duyệt A0..A5 của ngân hàng KHÔNG đổi trạng thái nội bộ.
            if (st == "F" || st == "C" || st == "R") r.BkTransStatus = st;

            // ⚠️ Guard "Số LDNo trống!" / "Số MDNo trống!" CÓ trong nguồn nhưng **đã bị COMMENT**
            // (BizHTC.VPBank.cs:224-236 và 310-322) ⇒ KHÔNG port thành bắt buộc; chỉ ghi khi khác rỗng.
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

            // 🔴 File ngân hàng gửi kèm: nguồn CHỈ nhận khi trạng thái = "F",
            // HOẶC ngân hàng là VietinBank và trạng thái = "A4" (BizHTC.VPBank.cs:4000-4006).
            var files = dto.Files ?? new List<BankingTransFileDto>();
            var fileAccepted = st == "F"
                || (string.Equals(r.BankCode, "VieTin", StringComparison.OrdinalIgnoreCase) && st == "A4");
            var savedFiles = 0;
            if (files.Count > 0)
            {
                if (!fileAccepted)
                    return Results.BadRequest(new { error = "Chỉ nhận file khi trạng thái ngân hàng là 'F', hoặc VietinBank ở mức 'A4'." });
                // 🔴 Tổng dung lượng file trong MỘT lần gọi API <= 10MB — giữ nguyên thông điệp gốc của nguồn.
                var total = files.Sum(f => f.FileSize);
                if (total > 10L * 1024 * 1024)
                    return Results.BadRequest(new { error = "Tổng dung lượng các file trong 1 api là 10MB." });
                var idx = await db.BankingTransBankFiles.CountAsync(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id);
                foreach (var f in files)
                {
                    db.BankingTransBankFiles.Add(new BankingTransBankFile
                    {
                        OrgId = t.OrgId, BankingTransId = r.Id, FileIndex = ++idx,
                        FileType = f.FileType, FilePath = f.FilePath, FileName = f.FileName ?? "",
                        DocumentType = f.DocumentType, FileSize = f.FileSize, Remark = f.Remark,
                        BkTransBankStatus = st,
                        // 🔴 #192: mặc định `Stage.Pending` ("P") khi client không gửi — nếu để null thì guard
                        //    "chỉ ký file đang chờ ký" của `/files/{index}/sign` không bao giờ mở được.
                        SignStatus = string.IsNullOrWhiteSpace(f.SignStatus) ? "P" : f.SignStatus!.Trim(),
                    });
                    savedFiles++;
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { r.RQ_BankingTransNo, bankStatus = r.BkTransBankStatus, status = r.BkTransStatus,
                internalStatusSynced = st == "F" || st == "C" || st == "R", savedFiles });
        }).RequireAuthorization();


        // ===== 🔴 #275 NGÂN HÀNG LẤY FILE CHỜ KÝ và BÁO VỊ TRÍ Ô CHỮ KÝ =====
        // Nguồn: `ERP.DMS.HTC.VPBank.WS/TERP.BizHTC/BizHTC.VPBank.cs` — hai hàm `GetTransBankFile` (:6144) và
        //   `UpdateTransBankFile` (:6285), đều được `TERP.WSHTC/App_Code/WSHTC.cs` phơi ra làm `[WebMethod]`.
        // 🔴 **Cây `ERP.DMS.HTC.VPBank.WS` CHỈ CÓ TRÊN MÁY 150** — laptop không có thư mục này, nên không đối
        //   chiếu 2 máy thì không thấy cả cụm tích hợp ngân hàng (6849 dòng).
        // ✅ TRACE TWIN: `BizHTC.VPBank.cs` có **BA** bản `HTVSalesBankTrans_BankTransactionUpdate`
        //   (bản trần · `_New20221018` · `_New20230710`); WS gọi **`_New20230710`** ⇒ hai bản kia CHẾT.
        //
        // Luồng hai bước: ngân hàng gọi GET lấy các file `SignStatus = 'P'`, rồi gọi POST báo lại
        //   **trang số mấy + toạ độ/kích thước ô ký** để hệ thống đặt chữ ký đúng chỗ.
        // ===== 🔴 #276 VIB ĐẨY FILE CHỜ KÝ — `VIB_BankTransactionFile` (`BizHTC.VPBank.cs:5262`) =====
        // Cây `ERP.DMS.HTC.VPBank.WS` **CHỈ CÓ TRÊN MÁY 150**. Là `[WebMethod]` sống (WSHTC.cs:201).
        //
        // 🔴 BẪY HẰNG: guard trạng thái ngân hàng là `strBkTransBankStatus.Equals(BkTransBankStatus.Approve)`,
        //   mà `BkTransBankStatus.Approve = "A0"` (Const.Main.cs:732) — **CHỈ mức A0**, KHÔNG phải "đã duyệt nói
        //   chung". A1..A5 cũng là các mức duyệt nhưng **KHÔNG** qua guard này. Đọc tên hằng mà không tra giá trị
        //   là port sai ngay. (Trạng thái nội bộ thì `BkTransStatus.Approve = "A"` — hai bảng mã KHÁC nhau.)
        //
        // LUẬT `ReSign` (Y/N) — bốn nhánh, đối xứng nhau:
        //   • `LoanType` của đề nghị **RỖNG** (VIB chưa từng đẩy) + `ReSign = "Y"`  ⇒ lỗi (ký lại cái chưa có).
        //   • `ReSign = "N"` (đẩy lần đầu) mà **ĐÃ CÓ** file cùng `DocumentType` ở `SignStatus in ('P','A')` ⇒ lỗi.
        //   • `ReSign = "Y"` (ký lại) mà **CHƯA CÓ** file như trên ⇒ lỗi.
        //   • `ReSign = "Y"` hợp lệ ⇒ **HUỶ** mọi file P/A đó về `SignStatus = "R"` kèm ghi chú nguyên văn
        //     *"Hủy file, VIB đẩy lại file chưa ký"*, rồi ghi `TransactionID`.
        //
        // ⚠️ Hai loại hồ sơ đi hai bảng khác nhau: `DISBURSEMENT` → `RQ_BankingTransPmt` (giải ngân) ·
        //   `GUARANTEE` → `RQ_BankingTransGrt` (bảo lãnh). Mỗi nhánh đòi bảng tương ứng **phải có dòng**.
        // ⚠️ Nguồn ném `CMyException.Raise("<câu tiếng Việt>")` — **chuỗi trần, không phải mã lỗi** (khác hẳn các
        //   hàm quanh nó). Giữ NGUYÊN VĂN, kể cả hai chỗ sai chính tả: *"Trạnh thái Mã hồ sơ Bank không hợp lệ!"*
        //   và *"File đẩy lần đầu.Trạng thái ReSign hợp lệ!"* (thiếu chữ "không").
        app.MapPost("/api/bankingtrans/{no}/vib-file", async (
            string no, VibBankFileDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiếu số đề nghị giao dịch." });
            var refBankCode = (dto.RefBankCode ?? "").Trim();
            if (refBankCode.Length == 0) return Results.BadRequest(new { error = "Thiếu RefBankCode." });
            var transactionId = (dto.TransactionID ?? "").Trim();
            if (transactionId.Length == 0) return Results.BadRequest(new { error = "Thiếu TransactionID." });
            var loanType = (dto.LoanType ?? "").Trim().ToUpperInvariant();
            if (loanType.Length == 0) return Results.BadRequest(new { error = "Thiếu LoanType." });
            if (loanType is not ("DISBURSEMENT" or "GUARANTEE"))
                return Results.BadRequest(new { error = "LoanType phải là DISBURSEMENT | GUARANTEE." });
            var reSign = (dto.ReSign ?? "").Trim().ToUpperInvariant();
            if (reSign.Length == 0) return Results.BadRequest(new { error = "Thiếu ReSign." });
            if (reSign is not ("Y" or "N")) return Results.BadRequest(new { error = "ReSign chỉ nhận Y hoặc N." });

            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // 🔴 CHỈ "A" (nội bộ) và CHỈ "A0" (ngân hàng) — xem chú thích bẫy hằng ở trên.
            if (r.BkTransStatus != "A" || r.BkTransBankStatus != "A0")
                return Results.BadRequest(new { error = "Trạnh thái Mã hồ sơ Bank không hợp lệ!",
                    bkTransStatus = r.BkTransStatus, bkTransBankStatus = r.BkTransBankStatus });

            // LoanType hiện tại RỖNG = VIB chưa từng đẩy file ⇒ không thể là lần "ký lại".
            if (string.IsNullOrWhiteSpace(r.LoanType) && reSign == "Y")
                return Results.BadRequest(new { error = "File đẩy lần đầu.Trạng thái ReSign hợp lệ!", reSign });

            // Bảng chứng từ tương ứng phải có dòng.
            var hasDoc = loanType == "DISBURSEMENT"
                ? await db.RqBankingTransPmts.AnyAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no)
                : await db.RqBankingTransGrts.AnyAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (!hasDoc)
                return Results.BadRequest(new { error = loanType == "DISBURSEMENT"
                    ? "Đề nghị không có loại khoản vay giải ngân!" : "Đề nghị không có loại khoản vay bảo lãnh!" });

            // File cùng loại chứng từ đang ở P hoặc A.
            var liveFiles = await db.BankingTransBankFiles
                .Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id && f.DocumentType == loanType
                            && (f.SignStatus == "P" || f.SignStatus == "A"))
                .ToListAsync();

            if (reSign == "N" && liveFiles.Count > 0)
                return Results.BadRequest(new { error = "Đã từng đẩy file ký GN, loại ký không hợp lệ!", existing = liveFiles.Count });
            if (reSign == "Y" && liveFiles.Count == 0)
                return Results.BadRequest(new { error = "Chưa từng đẩy file ký GN, loại ký không hợp lệ!" });

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var cancelled = 0;
            if (reSign == "Y")
            {
                foreach (var f in liveFiles)
                {
                    f.SignStatus = "R";
                    f.Remark = "Hủy file, VIB đẩy lại file chưa ký";   // nguyên văn nguồn
                    f.LogLUBy = actor; f.LogLUDateTime = now;
                    cancelled++;
                }
            }

            // Ghi TransactionID lên MỌI dòng chứng từ của đề nghị (nguồn không lọc thêm điều kiện nào).
            var updatedDocs = 0;
            if (loanType == "DISBURSEMENT")
                foreach (var p in await db.RqBankingTransPmts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
                { p.TransactionID = transactionId; p.LogLUBy = actor; p.LogLUDateTime = now; updatedDocs++; }
            else
                foreach (var g in await db.RqBankingTransGrts.Where(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no).ToListAsync())
                { g.TransactionID = transactionId; g.LogLUBy = actor; g.LogLUDateTime = now; updatedDocs++; }

            r.LoanType = loanType;
            r.RefBankCode = refBankCode;

            // File VIB gửi kèm — vào đúng bảng file như luồng ngân hàng khác, ở trạng thái CHỜ KÝ.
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
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiếu số đề nghị giao dịch (nguồn: ..._RQBankingTransNoEmpty)." });
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // Nguồn lọc `and t.SignStatus in ('P')` — CHỈ file đang chờ ký.
            var items = await db.BankingTransBankFiles
                .Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id && f.SignStatus == "P")
                .OrderBy(f => f.FileIndex)
                .Select(f => new { f.FileIndex, f.FileType, f.FileName, f.FilePath, f.DocumentType, f.FileSize,
                    f.SignStatus, f.PageIdx, f.ElementX, f.ElementY, f.ElementWidth, f.ElementHeight })
                .ToListAsync();
            return Results.Ok(new { rqBankingTransNo = no, count = items.Count, items });
        }).RequireAuthorization();


        // #275 Ngân hàng báo VỊ TRÍ ô chữ ký cho một file.
        // ⚠️ Nguồn kiểm `PageIdx` bằng `IsInteger64` nhưng bốn giá trị toạ độ bằng `IsNumeric` (cho thập phân) —
        //   **bất đối xứng có chủ ý**, giữ nguyên.
        // ☠️ KHÔNG TÌM THẤY thì nguồn `goto MyCodeLabel_Done` — **COMMIT rồi trả về BÌNH THƯỜNG, không báo lỗi**;
        //   lệnh `throw ..._RQBankingTransFileNotFound` nằm ngay đó nhưng **đã bị comment**, kèm chú thích của tác
        //   giả: *"Nếu không phải là file chưa ký thì bỏ qua không làm gì cả"* ⇒ **im lặng là CỐ Ý**, không phải
        //   sót. Port giữ đúng: trả 200 với `updated = false` (không trả 404), nhưng NÓI RÕ lý do để bên gọi biết.
        app.MapPost("/api/bankingtrans/{no}/files/{index:int}/sign-placement", async (
            string no, int index, BankFileSignPlacementDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            if (no.Length == 0) return Results.BadRequest(new { error = "Thiếu số đề nghị giao dịch." });
            if (dto.PageIdx is null) return Results.BadRequest(new { error = "Thiếu PageIdx." });
            if (dto.ElementX is null) return Results.BadRequest(new { error = "Thiếu ElementX." });
            if (dto.ElementY is null) return Results.BadRequest(new { error = "Thiếu ElementY." });
            if (dto.ElementWidth is null) return Results.BadRequest(new { error = "Thiếu ElementWidth." });
            if (dto.ElementHeight is null) return Results.BadRequest(new { error = "Thiếu ElementHeight." });

            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // Khoá tra của nguồn: (RQ_BankingTransNo, BFileIndex) **và** SignStatus in ('P').
            var f = await db.BankingTransBankFiles.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.BankingTransId == r.Id && x.FileIndex == index && x.SignStatus == "P");
            if (f is null)
                return Results.Ok(new { rqBankingTransNo = no, fileIndex = index, updated = false,
                    note = "File không tồn tại hoặc không còn ở trạng thái chờ ký (P) — nguồn CỐ Ý bỏ qua, không báo lỗi." });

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
            // #275 §12: cột vị trí ô ký có mặt ở CẢ GET lẫn POST
            var files = await db.BankingTransBankFiles.Where(f => f.OrgId == t.OrgId && f.BankingTransId == r.Id)
                .OrderBy(f => f.FileIndex).Select(f => new
                { f.FileIndex, f.FileName, f.FileType, f.FilePath, f.DocumentType, f.FileSize, f.Remark, f.BkTransBankStatus, f.SignStatus,
                  f.SerialNumber, f.LogLUBy, f.LogLUDateTime,   // #192 §12: cột mới phải chiếu ở CẢ GET
                  f.PageIdx, f.ElementX, f.ElementY, f.ElementWidth, f.ElementHeight })   // #275 §12
                .ToListAsync();
            return Results.Ok(new { r.RQ_BankingTransNo, count = files.Count, totalSize = files.Sum(f => f.FileSize), files });
        }).RequireAuthorization();


        // ===== #192 KÝ SỐ FILE NGÂN HÀNG — `RQ_BankingTransactions_SignBankFile` (lệnh WS còn THIẾU HẲN) =====
        // Nguồn: `TERP.BizHTC/BankIntergration/BizHTC.VietinBank.cs:21812` (27732 dòng).
        // BƯỚC 3B: md5 CẢ FILE `2304e4333825a130d61e1510c6296ba2` KHỚP 2 máy, CÙNG dòng 21812
        //   (laptop `ERP.V15.DataWH.Release.20220125` · máy 150 `ERP.V15.DataWH.Release.2025`).
        // TWIN: WS 64-bit gọi (83298 → 83356 `_biz.RQ_BankingTransactions_SignBankFile`); WS 32-bit KHÔNG có lệnh nào
        //   thuộc họ `RQ_*` ⇒ cụm 64-bit-only, không có bản sinh đôi để lệch.
        //
        // 🔴 ĐỐI CHỨNG với #191: cùng motif `*_CheckDB(..., strFlagExistToCheck, strStatusListToCheck, ...)` nhưng ở đây
        //    nguồn dùng ĐÚNG: `Flag.Yes` vào ô Flag, hằng trạng thái vào ô status. ⇒ ba guard dưới đây SỐNG THẬT,
        //    khác hai guard chết câm của cụm GrtClaimExt. (Sweep #192 toàn `TERP.BizHTC`: lớp "hằng trạng thái đổ vào
        //    ô Flag" chỉ có ĐÚNG 2 chỗ, cả hai đã xử ở #191 — nợ này ĐÓNG.)
        //
        // Ba guard của nguồn, theo đúng thứ tự:
        //  1. `SerialNumber` RỖNG ⇒ lỗi riêng `..._CheckDB_SerialNumberEmpty` (kiểm TRƯỚC khi tra DB).
        //  2. `RQ_BankingTransactions_CheckDB(..., Flag.Yes, BkTransStatus.Approve, "")`:
        //     đề nghị phải TỒN TẠI **và** đang ở trạng thái duyệt `"A"`; ô trạng thái NGÂN HÀNG để rỗng ⇒ không kiểm.
        //  3. `RQ_BankingTransBankFile_CheckDB(..., BFileIndex, Flag.Yes, Stage.Pending)`:
        //     dòng file phải TỒN TẠI **và** `SignStatus` đang `"P"` ⇒ **guard idempotent thật: ĐÃ KÝ KHÔNG KÝ LẠI**.
        // Ghi: `SignStatus = Stage.Approved ("A")`, `SerialNumber`, `LogLUBy`, `LogLUDateTime` — trên ĐÚNG một dòng
        //   khớp `(RQ_BankingTransNo, BFileIndex)`; ghi song song `_dbMain` và `_dbWH` (nợ dual-write).
        //
        // ⚠️ Nợ giữ nguyên: `UploadFileNewX` + `MoveFileNewX` (nhận base64, ghi thư mục Temp theo `DealerCode` rồi
        //    CHUYỂN sang thư mục đích lấy từ `BFilePath` sẵn có) thuộc tầng lưu file — chưa có trong MiniHTC;
        //    port nhận sẵn `FilePath` như các lượt trước, KHÔNG bịa tầng file.
        // ⚠️ Nợ TỪ VỰNG (ghi sổ, không sửa ở lượt này vì chạm cả cụm): `BankingTrans.Status` trong MiniHTC đang dùng
        //    Draft/Sent/Approved/Rejected/Cancelled, còn nguồn dùng `TConst.BkTransStatus` P/A/R/C. Guard dưới đây bám
        //    từ vựng ĐANG DÙNG của cụm ("Approved") để không tạo lệch mới.
        app.MapPost("/api/bankingtrans/{no}/files/{index:int}/sign", async (string no, int index,
            BankFileSignDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Guard 1 — SerialNumber rỗng: nguồn kiểm TRƯỚC mọi truy vấn.
            var serial = (dto.SerialNumber ?? "").Trim();
            if (serial.Length == 0)
                return Results.BadRequest(new { error = "Chưa có số serial chứng thư số (SerialNumber)." });

            no = no.Trim().ToUpperInvariant();
            var r = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (r is null) return Results.NotFound(new { no });

            // Guard 2 — đề nghị phải đang DUYỆT (`BkTransStatus.Approve`).
            if (r.BkTransStatus != "Approved")
                return Results.BadRequest(new { error = $"Đề nghị đang '{r.BkTransStatus}' — chỉ ký file khi đề nghị đã duyệt." });

            var f = await db.BankingTransBankFiles
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankingTransId == r.Id && x.FileIndex == index);
            if (f is null) return Results.NotFound(new { no, fileIndex = index });

            // Guard 3 — chỉ ký dòng đang chờ ký (`Stage.Pending`): đã ký thì KHÔNG ký lại.
            if ((f.SignStatus ?? "") != "P")
                return Results.BadRequest(new { error = $"File #{index} đang '{f.SignStatus}' — chỉ ký file đang chờ ký (P)." });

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


        // 🔴 #193 HUỶ ĐỀ NGHỊ GD NGÂN HÀNG — port lại theo `RQ_BankingTransactions_Cancel`
        // Nguồn: `BankIntergration/BizHTC.VietinBank.cs:11539` (md5 CẢ FILE `2304e433…` khớp 2 máy — xem #192).
        // TWIN: WS64 gọi ở 82998; WS32 không có lệnh `RQ_*` nào ⇒ 64-bit-only.
        //
        // Port cũ chỉ đổi `Status = "Cancelled"` — ĐÚNG guard nhưng SAI hành vi: nguồn huỷ theo kiểu **CASCADE**,
        // một lệnh chạm 11 bảng. Guard của nguồn (`_CheckDB(..., Flag.Active, "A", "A1,A2,A3")`) trùng với guard
        // port cũ, nên lỗi này KHÔNG lộ qua đường kiểm trạng thái — chỉ lộ khi đọc phần ghi.
        //
        // Nguồn ghi trên HEADER `RQ_BankingTransactions`: `BkTransStatus = BkTransStatus.Cancel ("C")`,
        //   **và cả** `BkTransBankStatus = BkTransBankStatus.Cancel ("C")` — nguồn chú thích thẳng trong SQL:
        //   "Bank không đẩy lại trạng thái nên đổi trạng thái luôn"; kèm `CancelDate`, `CancelBy`, `LogLUDateTime`, `LogLUBy`.
        //
        // 🔴 CASCADE 10 BẢNG CON, mỗi bảng một TÊN CỘT TRẠNG THÁI KHÁC NHAU (chính vì khác tên nên port từng
        //    nhánh riêng lẻ không ai thấy — cùng motif với #159):
        //      RQ_BankingTransPmt → BkTransPmtStatus · PmtDtl → BkTransPmtDtlStatus
        //      RQ_BankingTransPmtLC → BkTransPmtLCStatus · PmtLCDtl → BkTransPmtLCDtlStatus
        //      RQ_BankingTransGrt → BkTransGrtStatus · GrtDtl → BkTransGrtDtlStatus
        //      RQ_BankingTransWrt → BkTransWrtStatus · WrtDtl → BkTransWrtDtlStatus
        //      RQ_BankingTransCtr → BkTransCtrStatus · WrtCtr → BkTransWrtCtrStatus
        //    Mỗi bảng con còn được ghi `LogLUDateTime`/`LogLUBy`.
        //
        // ⚠️ GIỮ ĐÚNG NGUỒN, KHÔNG "sửa hộ": nguồn cascade **10** bảng, **BỎ SÓT `RQ_BankingTransGrtLC` và
        //    `RQ_BankingTransGrtLCDtl`** — dù hai bảng này được `_SaveX_20220817` ghi bình thường (MiniHTC đã port
        //    ở #137). Đúng cặp bảng mà nguồn cũng quên `drop table #input_…` trong khối "Clear for debug" (ghi ở #137).
        //    Hai lần quên cùng một cặp bảng ⇒ nhiều khả năng là thiếu sót thật của nguồn, nhưng port 1:1 giữ nguyên
        //    và ghi nợ để người nghiệp vụ quyết.
        app.MapPost("/api/bankingtrans/{no}/cancel-request", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (!(b.BkTransStatus == "Approved" && (b.BkTransBankStatus == "A1" || b.BkTransBankStatus == "A2" || b.BkTransBankStatus == "A3")))
                return Results.BadRequest(new { error = "Không thể hủy nếu 2 trạng thái khác 'A' - 'A1'/'A2'/'A3'!" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            b.BkTransStatus = "Cancelled";
            b.BkTransBankStatus = "C";                       // nguồn đổi LUÔN trạng thái ngân hàng, không chờ bank đẩy lại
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
            // KHÔNG chạm RqBankingTransGrtLCs / RqBankingTransGrtLCDtls — đúng như nguồn (xem ghi chú trên).

            await db.SaveChangesAsync();
            return Results.Ok(new { b.RQ_BankingTransNo, status = b.BkTransStatus, bankStatus = b.BkTransBankStatus, b.CancelDate, b.CancelBy, cancelledDetailRows = n });
        }).RequireAuthorization();


        // Xóa đề nghị (port 1:1 btnDelete_Click) — chỉ khi Status='Draft' (P) và BkTransBankStatus='P'.
        app.MapDelete("/api/bankingtrans/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var b = await db.BankingTranses.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RQ_BankingTransNo == no);
            if (b is null) return Results.NotFound(new { no });
            if (!(b.BkTransStatus == "Draft" && b.BkTransBankStatus == "P"))
                return Results.BadRequest(new { error = "Không thể xóa nếu hai trạng thái khác 'P' - 'P'!" });
            db.BankingTranses.Remove(b);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        app.MapPost("/api/bankingtrans", async (BankingTransDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Chưa chọn ngân hàng." });
            if (string.IsNullOrWhiteSpace(dto.BkTransType) || !_bankTransTypes.Contains(dto.BkTransType))
                return Results.BadRequest(new { error = "Loại ĐN GD = GNTT | BLLC | PHLC." });
            if (dto.AmountDisbursed <= 0) return Results.BadRequest(new { error = "Số tiền phải > 0." });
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


        // ===== #141: CHỐT THÁNG NHÂN SỰ BÁN HÀNG (HR_SalesManOfMonth + Dtl) =====
        // Nguồn: mySql_HR_SalesManOfMonth_ApprAuto() (RptSQLQuery.cs:15105) gọi từ
        // HR_SalesManOfMonth_ApprAuto_New20221026 (DataWH/Biz.HTC.WH.cs:17214).
        // Đây là JOB chụp ảnh dữ liệu, không phải chứng từ ⇒ không có duyệt/huỷ, chỉ có chốt và tra cứu.

        // ===== #B245/#B246/#B247 BÁO CÁO TỶ LỆ NHÂN VIÊN CÓ CHỨNG CHỈ —
        //       `Rpt_SMCertificate_WH_New20181119` → `Rpt_SMCertificateX` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   cửa `_WH` laptop `99978,100100` ≡ 150 `99983,100105` ⇒ `99e3708676c86d056d89d19da5b76033`
        //   thân `X`  laptop `100101,100338` ≡ 150 `100106,100343` ⇒ `abdf819d6b89493671bdd163439fdd80`
        // 🔴🔴 **BA HÀM CÙNG TÊN, CHỈ HAI HÀM SỐNG** — phải trace cửa WS, không đoán theo tên/ngày:
        //   · `Rpt_SMCertificate_New20181115` (`BizHTC.zzzzCode.cs:16933`, csproj 141) ← **WS64 `Rpt_SMCertificate`** (SỐNG, SQL riêng);
        //   · `Rpt_SMCertificate_WH_New20181119` (`Biz.HTC.WH.cs:99978`) ← **WS64 `Rpt_SMCertificate_WH`** (SỐNG, gọi `X`);
        //   · `Rpt_SMCertificate_New20181119` (`Biz.HTC.WH.cs:99868`) — **KHÔNG cửa WS nào gọi ⇒ CHẾT**,
        //     dù **NGÀY MỚI HƠN** bản `_New20181115` đang sống. Chọn theo ngày là **sai**.
        // 🔴🔴🔴 **BUG THẬT: tham số `_dbAction` BỊ BỎ QUA — báo cáo `_WH` thực chất chạy trên DB MAIN.**
        //   Cửa `_WH` truyền **`_dbWH`** vào `Rpt_SMCertificateX(… , _dbWH /* _dbAction */ , …)`, nhưng trong
        //   thân `X` chuỗi `_dbAction` xuất hiện **đúng MỘT lần** — chính dòng khai báo tham số; câu truy vấn
        //   viết cứng **`_dbMain.ExecQuery(…)`**. ⇒ Gọi cửa WH hay cửa Main **đều đọc DB Main**.
        //   📌 **KHÔNG tự vá**; port đọc DB duy nhất của MiniHTC và trả cờ `dbActionParamIgnored`.
        // 🔴🔴 **LỖ RBAC — CA 25 & 26, HAI TẦNG CÙNG LÚC, và GIỐNG HỆT NHAU Ở CẢ HAI BẢN SỐNG**:
        //   (a) cổng `myCommon_CheckHTCDirect(…)` **bị comment toàn khối**;
        //   (b) lọc dòng **bị comment ngay trên dòng `on`**, trong khi **câu giải thích vẫn còn**:
        //       `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //       `    on hrsmom.DealerCode = md.DealerCode **--and (md.BUCode like @strBUPatternOfUser)**`
        //   ⇒ `inner join Mst_Dealer` **còn nguyên nhưng mất lý do tồn tại**. Biến thể "giải thích còn, bộ lọc
        //     mất" đã gặp ở #B124. Điểm mới: **hai bản sống (`zzzzCode` và `WH`) hỏng y hệt nhau** ⇒ lỗ được
        //     **nhân bản khi tách twin**, không phải sự cố một lần. **KHÔNG tự vá.**
        // 🔴🔴 **BAKE-PARAM-MIX**: `@strHRMonth` được **NƯỚNG bằng `StringUtils.Replace`** và trong SQL nằm
        //   **trong dấu nháy** (`hrsmom.HRMonth = '@strHRMonth'`), trong khi `@strBUPatternOfUser` /
        //   `@strTDateMax` / `@strHTCDealerCode` là **tham số runtime**. `@strHRMonth` **cũng bị nạp vào
        //   `alParamsCoupleSql`** nhưng sau `Replace` không còn token nào ⇒ **tham số mồ côi**.
        //   ⇒ Đúng lớp `[BAKE-PARAM-MIX]` (`dmssales-bake-param-mix-guard-chet-cam`) — và vì nướng thô vào
        //     literal nên **`strHRMonth` là bề mặt SQL injection**. Port dùng tham số hoá, chặn định dạng.
        // 🔴 **Ba mã đại lý CHẶN CỨNG trong SQL**, lặp ở **hai** câu:
        //   `and hrsmom.DealerCode not in ('VKL01', 'VU005', 'VU008')`.
        //   ⚠️ Khối chú thích ngay trên (chép từ hội thoại Skype **10/08/2018**) ghi yêu cầu là
        //     `VKL01, VU005, **VU0083**` — **lệch một ký tự** so với code (`VU008`). Ghi lại, **không tự sửa**.
        // 🔴 **Công thức tỷ lệ — port DÒNG ACTIVE, không port dòng comment**: dòng cũ
        //   `--, (IsNull(TotalQtySMOtherNone,0.0)/IsNull(TotalQtySM,0.0))` đã bị thay bằng
        //   `Convert(int, Round( Convert(decimal, TotalQtySMOtherNone) * 100 / Convert(decimal, TotalQtySM), 0))`.
        //   ⇒ Chính khối chú thích Skype giải thích lý do: `26/30*100 = 86,67` **kỳ vọng 87** nhưng bản cũ
        //     ra **86**. ⇒ **Phải LÀM TRÒN nửa-lên (away-from-zero)**, không phải cắt cụt và **không phải
        //     `Math.Round` mặc định của C# (làm tròn chẵn — sẽ ra 86 với 86,5)**. Port dùng
        //     `MidpointRounding.AwayFromZero`.
        // 🔴 **Mẫu số ĐẾM CẢ `NONE`, tử số LOẠI `NONE`**: `TotalQtySM` đếm mọi dòng của `#tbl_Summary`;
        //   `TotalQtySMOtherNone` chỉ đếm `CertificateCode <> 'NONE'`. Trong `#tbl_FlagRptCertificate`,
        //   dòng `--and msmtc.CertificateCode <> 'NONE'` **bị comment** ⇒ `NONE` **được giữ lại** có chủ đích.
        // 🔴 Chỉ báo cáo loại NV **có ít nhất một chứng chỉ khác `NONE`**: `FlagRptCertificate = '1'` sinh từ
        //   subquery `top 1 '1' … where CertificateCode <> 'NONE' and SMType = …`, rồi lọc `and f.FlagRptCertificate = '1'`.
        // 🔴 Trạng thái nhân viên — **port dòng ACTIVE**: `--and hrsmomdt.SMFlagActive = '1'` **bị comment**
        //   (20221026, HuongTTT), thay bằng **`and hrsmomdt.SMStatus in ('1','2')`** (thử việc + chính thức).
        // 🔴 Chặn chia 0 bằng `and t.TotalQtySM != 0.0` ở câu cuối; `md.FlagActive = '1'` lặp ở hai câu.

        // ===== #B254/#B255/#B256 LỊCH SỬ GẮN/GỠ THIẾT BỊ GPS THEO SỐ THIẾT BỊ —
        //       `Rpt_StoTransactionGPS_MapAndUnMap_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng** (laptop `212978` / 150 `212983`):
        //   laptop `155706,155904` ≡ 150 `155711,155909` ⇒ **`a91b3375bcbb5b46a207093f6d90167d`**.
        // 🔴 Cửa `_WH` chạy **`_dbWH.ExecQuery`** ⇒ DB Warehouse (đúng, không như #B245).
        // 🔴🔴🔴 **GHÉP CẶP MAP ↔ UNMAP BẰNG **SỐ THỨ TỰ DÒNG**, KHÔNG BẰNG KHOÁ NGHIỆP VỤ**:
        //     `#…_Filter_Map`   = `identity(bigint,0,1) MyIdxSeq` trên các dòng `RefType = 'GPSMAPVIN'`
        //     `#…_Filter_UnMap` = `identity(bigint,0,1) MyIdxSeq` trên các dòng `RefType = 'GPSUNMAPVIN'`
        //     rồi `left join … on t.GPSDvNo = f.GPSDvNo and t.StorageCode = f.StorageCode`
        //         `where (1=1) **and t.MyIdxSeq = f.MyIdxSeq**`
        //   ⇒ Lần gắn thứ **n** được ghép với lần tháo thứ **n**. Ba hệ quả:
        //   🔴 (a) **`left join` BỊ BIẾN THÀNH `inner join`** vì điều kiện `t.MyIdxSeq = f.MyIdxSeq` nằm ở
        //     **`where`** chứ không phải `on` (NULL không bằng NULL) ⇒ **lần gắn CHƯA THÁO (thiết bị đang gắn
        //     trên xe) BIẾN MẤT khỏi báo cáo** — đúng thứ người dùng cần thấy nhất.
        //     ⚠️ **Đối cực của #B233/#B239** (đặt điều kiện trong `on` thay vì `where`): ở đây ngược lại.
        //   🔴 (b) **`MyIdxSeq` đánh trên TOÀN bảng**, không phân hoạch theo `StorageCode`, trong khi phép nối
        //     lại khớp thêm `StorageCode` ⇒ nếu cùng một thiết bị gắn/tháo ở **nhiều kho**, số thứ tự của nhánh
        //     Map và nhánh UnMap **không còn tương ứng** ⇒ **ghép nhầm cặp gắn–tháo**.
        //   🔴 (c) `order by t.CreateDateTime asc` đặt trong câu `select … into` — SQL Server **KHÔNG bảo đảm**
        //     `identity` được cấp theo thứ tự `order by` đó ⇒ thứ tự ghép chỉ **tình cờ** đúng.
        //   📌 **KHÔNG tự vá**: port giữ nguyên cách ghép và giữ nguyên việc **loại dòng chưa tháo**; trả cờ
        //     `sourceDropsStillMapped` + tham số `includeStillMapped` để người vận hành xem được phần bị nuốt.
        // 🔴🔴 **LỖ RBAC — CA 27**: `myCommon_GetAbilityOfUser` **có gọi** nhưng `myCommon_CheckHTCDirect` **bị
        //   comment cả khối**, và grep `BUPattern` trên toàn thân hàm = **0 hit** ⇒ **không cổng, không lọc dòng**.
        //   Đúng khuôn đếm-hit của luật `C0-…octogesimusprimus`. **KHÔNG tự vá.**
        // 🔴 **`@strGPSDvNo` NƯỚNG bằng `StringUtils.Replace`** vào literal `'@strGPSDvNo'`; `alParamsCoupleSql`
        //   được dựng (`@strToday`) nhưng dòng truyền tham số **bị comment** (`//, alParamsCoupleSql.ToArray()`)
        //   ⇒ **tham số mồ côi + bề mặt SQL injection**. Port tham số hoá.
        // 🔴 Nhánh **UnMap KHÔNG lấy `VIN`** (chỉ `StorageCode`/`GPSDvNo`/`CreateDateTime`) — VIN của cặp lấy từ
        //   **dòng Map**. Hai cột ra đổi tên: `MapDateTime → GPSMapVINDateTime`, `UnMapDateTime → GPSUnMapVINDateTime`.
        // 🔴 Cửa kết thúc bằng **`CommitSafety`** cả `_dbMain` lẫn `_dbWH` dù chỉ đọc — cùng khuôn #B251.
        // ⚠️ MiniHTC lưu `Sto_StoTransactionGPS` **đúng hình dạng nguồn** (mỗi lượt một DÒNG, phân biệt bằng
        //   `RefType` + `CreateDateTime`) nên tái hiện được **nguyên văn** cách ghép theo số thứ tự.

        // ===== #B257/#B258/#B259 RÀ SOÁT ĐỊA CHỈ GIAO XE THỰC TẾ (GPS) ↔ KẾ HOẠCH —
        //       `Rpt_AddressDeliveryActualAndPlan_ForGPS_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `155905,156142` ≡ 150 `155910,156147` ⇒ **`b85313b2473de4665d4583285e42797d`**.
        //   Chú thích nguồn: *"Mục đích rà soát thực tế giữa xe tại đại lý và xe giao thực tế của GPS"*.
        // ✅🔴 **RBAC — BIẾN THỂ THỨ BA: CÓ LỌC DÒNG, KHÔNG CÓ CỔNG.**
        //   `inner join Mst_Dealer md --//[mylock] -- Must inner join to filter AbilityOfUser`
        //   `    on stodlvm.DealerCode = md.DealerCode **and (md.BUCode like @strBUPatternOfUser)**`
        //   ⇒ dòng lọc **KHÔNG bị comment** (khác #B245 nơi đúng dòng này bị comment, và khác #B239 nơi tham số
        //     mồ côi hoàn toàn). Nhưng `myCommon_CheckHTCDirect` **vẫn bị comment cả khối**.
        //   ⇒ Ba biến thể đã gặp: (1) có cổng, không lọc — **cố ý**, #B242; (2) không cổng, không lọc — **lỗ**,
        //     #B239/#B245/#B254; (3) **không cổng, CÓ lọc** — ca này. Chỉ (2) mới là lỗ thật.
        // 🔴🔴🔴 **BẪY ALIAS: chữ `md` mang HAI NGHĨA trong CÙNG một hàm**:
        //   · câu **Filter**: `inner join **Mst_Dealer** md` ⇒ `md.BUCode`, và bộ lọc dựng bằng
        //     `BuildClause("and", "**md.DealerCode**", strMDDealerCodeConditionList, …)` — **khớp đúng**;
        //   · câu **Return**: đại lý đổi alias thành **`mdl`**, còn `md` trở thành **`Mst_District`** ⇒ `md.DistrictName`.
        //   ⇒ Cùng ký tự `md`, hai bảng khác nhau. Chèn nhầm mệnh đề `md.DealerCode` vào câu Return sẽ **gãy**
        //     (`Mst_District` không có `DealerCode`). Khi port phải **bám theo TỪNG CÂU**, không theo alias.
        // 🔴 **Chỉ lấy giao xe, loại điều chuyển kho**: `and stodlvm.TranspReqType **not in ('STORAGEREARRANGE')**`
        //   ⇒ khác #B239 (chỉ lấy **ba** loại, trong đó **có** `STORAGEREARRANGE`). Hai báo cáo cùng bảng
        //   `Sto_DlvMinutes` nhưng **phạm vi loại lệnh ngược nhau**.
        // 🔴🔴 **BAKE-PARAM-MIX trong CÙNG một câu**: `DlvEndDate` From/To **nướng vào literal**
        //   (`stodlvm.DlvEndDate >= '@strDlvEndDateFrom'`), trong khi VIN và DealerCode đi qua
        //   `BuildClause(…, "@p", ref alParamsCoupleSql)` là **tham số runtime** ⇒ đúng lớp `[BAKE-PARAM-MIX]`
        //   (`dmssales-bake-param-mix-guard-chet-cam`); ngày cũng là **bề mặt injection**. Port tham số hoá.
        // ⚠️ Hai đoạn **mã thừa** trong nguồn, ghi lại để người sau khỏi mất công truy:
        //   · `, "@strSysDate", DateTime.Now…` truyền cho `Replace` nhưng **không token nào** tên đó trong SQL
        //     ⇒ **phép thay thế mồ côi**;
        //   · `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);` — gọi `Replace` **không cặp thay thế nào**
        //     ⇒ **no-op**.
        // ⚠️ Cột **`stodlvm.TDistrictCode` xuất hiện HAI LẦN** trong cùng `select` ⇒ `DataTable` nhận **hai cột
        //   trùng tên** (ADO.NET tự đổi cột thứ hai thành `TDistrictCode1`). Port trả **một** cột, ghi rõ.
        // 🔴 **Bảy `inner join` liên tiếp** ở câu Return (`Sto_DlvMinutes`, `Mst_Dealer`, `Car_VIN`, `Car_Car`,
        //   `Mst_CarSpec`, `Mst_Province`, `Mst_District`) — **chỉ `GPS_DlvMinutesAddress` là `left join`**
        //   ⇒ thiếu **bất kỳ** master nào (kể cả `Mst_CarSpec` khớp theo **`cv.ActualSpec`**, không phải `SpecCode`)
        //   là **xe biến mất khỏi báo cáo rà soát** — đúng nghịch lý: xe dữ liệu xấu nhất lại không hiện ra.
        // 🔴 `Mst_District` nối bằng **CẶP** `(TProvinceCode, TDistrictCode)`, không chỉ mã huyện.

        // ===== #B260/#B261/#B262 CẢNH BÁO BÁN LẺ (tháo GPS quá 24 giờ mà chưa giao khách) —
        //       `Rpt_WarningDealRetail_ForGPS_WH_New2018119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `156143,156520` ≡ 150 `156148,156525` ⇒ **`7f2cfb2efcacf8c34b84f650eb8792c7`**.
        // ⚠️ **TÊN HÀM THIẾU MỘT CHỮ SỐ**: `_WH_New2018119` (đúng khuôn phải là `_WH_New20181119`).
        //   Grep theo khuôn ngày 8 chữ số sẽ **KHÔNG ra hàm này**.
        // 🔴🔴🔴 **BẰNG CHỨNG `TERP.WSHTC` (bản 32-bit) LÀ DỰ ÁN CHẾT**: `TERP.WSHTC/App_Code/WSHTC.cs:40481`
        //   gọi `_biz.Rpt_WarningDealRetail_ForGPS_**New2018115**(…)` — grep toàn cây: **hàm này KHÔNG TỒN TẠI**
        //   ⇒ dự án đó **không thể build**. WS sống là **`TERP.WSHTC.64`** (gọi `…_ForGPS_New20200610`).
        //   ⇒ Khi trace cửa WS, **chỉ đọc `TERP.WSHTC.64/WSHTC.asmx.cs`**; `TERP.WSHTC/App_Code` là tàn dư.
        // 🔴🔴 **RBAC — BIẾN THỂ THỨ TƯ: LỌC Ở BẢNG TẠM, BỎ Ở CÂU CUỐI (vẫn KÍN)**:
        //   · `#tbl_Sto_StoTransactionGPS_Filter`: `**inner** join Mst_Dealer md … **and (md.BUCode like
        //     @strBUPatternOfUser)**` — **ACTIVE**;
        //   · câu **Return**: `**left** join Mst_Dealer md … `**--**and (md.BUCode like @strBUPatternOfUser)`` — **COMMENT**.
        //   ⇒ Vì tập VIN **đã bị cắt theo quyền ở bước 1**, kết quả cuối **vẫn kín**. Đây **không phải lỗ**.
        //     Ngoài ra câu Return bù lại bằng `and md.DealerCode is not null` ở `where` ⇒ `left join` **lại thành
        //     `inner`** (đúng khuôn luật `C0-…octogesimusnonus`). `CheckHTCDirect` vẫn bị comment.
        // 🔴🔴 **NGƯỠNG CẢNH BÁO = 24 GIỜ**:
        //     `datediff(HOUR, t.UnMapDateTime, **IsNull(k.DeliveryDate, '@strSysDate')**) > 24`
        //   ⇒ Xe **chưa có ngày giao khách** thì mốc so là **HÔM NAY** ⇒ số giờ **tăng dần mỗi ngày**, xe càng
        //     lâu càng chắc chắn lọt cảnh báo. Biểu thức `datediff` viết **LẶP** ở cả `select` (`TotalHourCalc`)
        //     và `where` — không dùng alias; sửa một chỗ mà quên chỗ kia là **lệch cột với bộ lọc**.
        // 🔴 **Điều kiện thứ hai**: `t.UnMapDateTime >= IsNull(z.DeliveryDate_BanNgang, **z.DlvEndDate + ' 00:00:00'**)`
        //   — chú thích nguồn: *"Chỉ lấy xe có thời điểm tháo thiết bị **sau** ngày đại lý nhận xe (BBGN)"*.
        //   ⚠️ Phép **nối chuỗi `+ ' 00:00:00'`** vào `DlvEndDate` chỉ chạy được nếu cột đó lưu **varchar**
        //     ⇒ xác nhận `Sto_DlvMinutes.DlvEndDate` là **chuỗi ngày**, không phải `datetime`
        //     (đúng luật đã ghi ở `dmssales-stddate-vs-stddtime-theo-kieu-luu`).
        // 🔴 **Loại VIN ĐÃ MAP LẠI**: `#tbl_AutoId_MapOnline` = `left join Sto_StoBalanceGPS … on **chỉ**
        //   `t.StorageCode = stosbgps.StorageCode`` (điều kiện `t.GPSDvNo = stosbgps.GPSDvNo` **bị comment**)
        //   rồi `where t.VINUnMap = stosbgps.VIN` ⇒ `left join` **thành `inner`**, và vì bỏ so số thiết bị nên
        //   **bất kỳ thiết bị nào** đang gắn lại trên VIN đó cũng tính. Sau đó `#tbl_VIN_Filter` lọc
        //   `f.AutoId is null` ⇒ **loại** các lượt tháo mà xe đã map lại. ⚠️ Đây là **phủ định ĐÚNG chiều** —
        //   khác #B248 (đảo ngược); phải mở định nghĩa bảng tạm ra đọc mới phân biệt được.
        // 🔴 `#tbl_VIN_DlvMnNo`: `top 1 f.DlvMnNo … order by f.CreatedDate **desc**` — BBGN **mới nhất** có
        //   **cả hai** phía `FDlvMnStatus`/`TDlvMnStatus` ∈ `('A','F')`.
        // 🔴 **BA loại lệnh bị loại**: `sdm.TranspReqType not in ('STORAGEREARRANGE','CARRETRIEVE','STORAGEREARRCB')`
        //   ⇒ khác #B257 (loại **một**) và khác #B239 (**lấy ba**, trong đó có `STORAGEREARRANGE`).
        //   **Cùng một bảng `Sto_DlvMinutes`, ba báo cáo ba phạm vi khác nhau** — không tái dùng bộ lọc.
        // 🔴 `DealerReciveDate = IsNull(z.DeliveryDate_BanNgang, z.DlvEndDate)` — **ưu tiên ngày đại lý BÁN NGANG
        //   nhận xe** (lấy qua `ddd.DealNoPrevious → ddd_prv.DeliveryDate`), thiếu mới lấy ngày BBGN.
        // 🔴 Bốn cột model/màu dùng **`IsNull(<theo Car_VIN>, <theo Car_Car>)`** ⇒ **hai nguồn dự phòng**
        //   (`cv` trước, `cc` sau); chỉ lấy một bên là **mất dòng có dữ liệu ở bên kia**.
        // ⚠️ **Mã thừa trong nguồn**: `and cc_t.VIN = cc_t.VIN` (tautology) · `dd_t.FlagInitDeal = '0'` lặp
        //   **hai lần** (một ở `on`, một ở `where`) · `Replace(strSqlGetData)` **không cặp thay thế** (no-op).

        // ===== #B263/#B264/#B265 THIẾT BỊ GPS ĐÃ THÁO NHƯNG CHƯA NHẬP KHO —
        //       `Rpt_GPSDvUnMapButNotInSto_ForGPS_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `156521,156745` ≡ 150 `156526,156750` ⇒ **`4c920fcee4caebea7bf53920b77c1ca4`**.
        // 🔴 **Ba điều kiện nền** đúng như tên báo cáo: `MapStatus = '0'` (đã tháo khỏi VIN) ·
        //   `UnMapDateTime is not null` (có mốc tháo) · **`InStatus = '0'`** (**chưa nhập kho**).
        // 🔴🔴🔴 **BUG THẬT — SUBQUERY SẮP XẾP THEO CỘT LUÔN NULL**:
        //     `select top 1 sstgps.AutoId from Sto_StoTransactionGPS sstgps`
        //     `where … and sstgps.RefType = **'GPSMAPVIN'** …`
        //     `order by sstgps.**UnMapDateTime** desc`
        //   ⇒ Lọc **dòng MAP** nhưng sắp xếp theo **`UnMapDateTime`** — cột này ở dòng MAP **luôn NULL**
        //     ⇒ `order by` **vô nghĩa**, `top 1` trả **dòng bất kỳ** trong nhóm. Lẽ ra phải `order by
        //     CreateDateTime desc` (hoặc `MapDateTime desc`).
        //   ⚠️ Hệ quả nặng: `sstgps_AutoId` **chính là khoá** của `inner join Sto_StoTransactionGPS` ở câu Return
        //     ⇒ dòng nhật ký được nối vào **không tất định**. 📌 **KHÔNG tự vá**; port dùng
        //     `CreateDateTime desc` cho **tất định** và trả cờ `sourceOrdersByNullColumn` để ghi rõ khác biệt.
        // 🔴🔴 **RBAC — BIẾN THỂ THỨ NĂM: lọc bị COMMENT ở bảng tạm nhưng ACTIVE ở câu cuối** —
        //   **NGƯỢC HẲN #B260** (active ở bảng tạm, comment ở câu cuối):
        //   · `#tbl_Sto_StoBalanceGPS`: cả `inner join Car_Car` lẫn
        //     `inner join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)` **bị comment**;
        //   · câu **Return**: `inner join Mst_Dealer md on **dd.DealerCode** = md.DealerCode
        //     and (md.BUCode like @strBUPatternOfUser)` — **ACTIVE**.
        //   ⇒ Kết quả **vẫn kín**, nhưng **ĐỔI NGHĨA PHẠM VI**: bản bị comment lọc theo **`cc.DealerCode`**
        //     (đại lý **đang giữ xe**), bản active lọc theo **`dd.DealerCode`** (đại lý của **GIAO DỊCH BÁN**).
        //     Hai mã này khác nhau khi xe đã bán ngang ⇒ **cùng một user thấy tập thiết bị khác nhau**.
        // 🔴 `inner join Mst_Dealer` đứng **sau** `left join DLS_Deal dd` và nối vào `dd.DealerCode`
        //   ⇒ `left join` **biến thành `inner`** (luật `C0-…octogesimusnonus`)
        //   ⇒ **thiết bị tháo trên xe CHƯA CÓ giao dịch bán bị LOẠI HẲN** — mà đó chính là loại thiết bị
        //     **dễ thất lạc nhất**. Cùng nghịch lý với #B257 (báo cáo rà soát lại giấu dữ liệu xấu).
        // 🔴 **`inner join Sto_StoBalanceGPS ssbgps on t.GPSDvNo = ssbgps.GPSDvNo` — KHÔNG nối `StorageCode`**,
        //   dù bảng tạm có sẵn cột đó và subquery phía trên lại dùng **cả hai** ⇒ thiết bị có nhiều dòng tồn ở
        //   nhiều kho sẽ **nhân dòng**. Port nối **đủ cặp** và ghi rõ khác biệt ở `joinKeyNarrowedNote`.
        // ⚠️ Mã thừa: dòng chú thích `--- Báo cáo thiết bị đã tháo nhưng chưa nhập kho:` **lặp hai lần**;
        //   `Replace(strSqlGetData)` **không cặp thay thế** (no-op) — lần thứ ba gặp trong họ báo cáo GPS.
        // ⚠️ MiniHTC: `Sto_StoBalanceGPS` được port thành **`GpsInstall`** (bản đầy đủ, có `MapStatus`/`InStatus`/
        //   `UnMappedAt`/`UnMapBy`/`VinUnMap`), **không phải** `GpsBalance` (bản rút gọn cũ).

        // ===== #B266/#B267/#B268 LỊCH SỬ GẮN–GỠ THIẾT BỊ GPS (có phân trang) —
        //       `Rpt_HistMapUnMapGPS_WH_New_20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `156757,157052` ≡ 150 `156762,157057` ⇒ **`6df0c023e6013bfab3b3a843dbfa8b2a`**.
        // ⚠️ Tên hàm có **GẠCH DƯỚI THỪA**: `_WH_New**_**20181119` — thêm một biến thể sai khuôn nữa sau
        //   `_New2018119` của #B260 ⇒ củng cố luật `C0-…nonagesimustertius` (grep bằng tên nghiệp vụ).
        // 🔴🔴🔴 **BUG PHÂN TRANG THẬT — CẬN TRÊN DÙNG NHẦM THAM SỐ**:
        //     `and (t.MyIdxSeq >= **@nFilterRecordStart**)`
        //     `and (t.MyIdxSeq <= **@nResultRecordCount**)`   ← phải là `start + count − 1`
        //   ⇒ Trang 1 (`start=0, count=50`) lấy `0..50` = **51 dòng**; trang 2 (`start=50, count=50`) lấy
        //     `50..50` = **ĐÚNG 1 DÒNG**; trang 3 (`start=100`) ⇒ `100..50` = **RỖNG**.
        //   ⇒ **Phân trang gãy hoàn toàn từ trang 2 trở đi.**
        //   ⚠️ **Cùng file, cùng họ, một bên ĐÚNG**: #B242 `Rpt_SPL_SPSupportRetail` tính
        //     `@MyRowIdx_Start = start + 1` và `@MyRowIdx_End = start + count`. ⇒ Không được giả định khuôn
        //     phân trang giống nhau giữa các báo cáo.
        //   📌 **KHÔNG tự vá**: port trả **đúng cửa sổ nguồn** và cờ `sourcePagingWindowBroken` + trường
        //     `sourceWindow` để người vận hành thấy ngay cửa sổ thật.
        // 🔴🔴 **LỖ RBAC — CA 28**: `myCommon_GetAbilityOfUser` có gọi, `@strBUPatternOfUser` **có nạp** vào
        //   `alParamsCoupleSql`, nhưng grep toàn thân hàm = **1 hit duy nhất** (chính dòng nạp) ⇒ **không SQL
        //   nào dùng**; `myCommon_CheckHTCDirect` **bị comment cả khối** ⇒ tổ hợp **(2) không cổng + không lọc**
        //   theo luật `C0-…nonagesimus` = **lỗ thật**. Không tự vá.
        // 🔴🔴 **MỘT MỆNH ĐỀ ĐƯỢC DỰNG NHƯNG KHÔNG BAO GIỜ CHÈN**:
        //     `string zzzzClauseWhere_strSSTGPSRefNo_TypeConditionList = BuildClause("and",
        //         "sstgps.RefNo_Type", **"=GPSMAPVIN"**, "@p", ref alParamsCoupleSql);`
        //   Biến này **KHÔNG có trong danh sách `Replace(...)`** ⇒ **điều kiện `RefNo_Type = 'GPSMAPVIN'` không
        //   bao giờ được áp dụng**, trong khi `BuildClause` **vẫn đẩy tham số `@p…` vào `alParamsCoupleSql`**
        //   ⇒ tham số **thừa** đi kèm câu lệnh. Đây là biến thể mới của mã chết: **clause dựng-mà-không-chèn**
        //   (khác "dòng bị comment"): grep tên biến ra **hai** hit (khai báo + …không có), phải soi danh sách
        //   `Replace` mới thấy.
        // 🔴🔴 **`Convert(nvarchar, sstgps.AutoId)` rồi `order by` theo CHUỖI**: khoá `AutoId` là **bigint**
        //   nhưng bị ép sang `nvarchar` để làm cột `sstgps_AutoId`, và `order by Convert(nvarchar, AutoId)`
        //   ⇒ **sắp theo thứ tự CHỮ**: `"10" < "9"`. Vì `identity(bigint,0,1) MyIdxSeq` được cấp theo thứ tự đó,
        //   **thứ tự trang là thứ tự chuỗi, không phải thứ tự thời gian/số**.
        // ✅🔴 **PHẢN VÍ DỤ LÀNH MẠNH cho #B254 — CÙNG bài toán ghép MAP↔UNMAP, cách làm ĐÚNG**:
        //     `select top 1 sstgps.AutoId … where **t.sstgps_AutoId_Map < sstgps.AutoId**`
        //     `  and sstgps.RefType = 'GPSUNMAPVIN' and t.GPSDvNo = … and t.StorageCode = …`
        //     `order by sstgps.AutoId **asc**`
        //   ⇒ Lấy **lần tháo ĐẦU TIÊN SAU lần gắn**, khớp đủ **thiết bị + kho**, **tất định**.
        //   Và ba `left join` nối cặp đều đặt điều kiện ở **`on`** ⇒ **lần gắn CHƯA THÁO VẪN HIỆN** (UnMap null).
        //   ⇒ Đối lập trực tiếp #B254 (ghép theo số thứ tự dòng, điều kiện ở `where` nên nuốt dòng chưa tháo).
        //   ⚠️ So sánh `<` giữa `nvarchar` (`sstgps_AutoId_Map`) và `bigint` (`AutoId`): SQL Server **ép ngầm
        //     nvarchar → bigint** (bigint ưu tiên cao hơn) nên thực tế so **SỐ** — may mắn đúng, nhưng là ép ngầm.
        // 🔴 Cột ra `VIN` thực chất là **`sstgps.VINReal`** (đặt alias), không phải cột `VIN`.
        //   Ba cột `UnMapDateTime` · `UnMapBy` · `GPSAddress` lấy từ **DÒNG UNMAP** (`sstgps_unmap`), còn
        //   `MapDateTime` là **`sstgps.CreateDateTime` của dòng MAP** (cùng giá trị với cột `CreateDateTime`).
        // 🔴 `MyCount` đếm **TRƯỚC** khi cắt trang. Trả **HAI** bảng: `MySummaryTable` + `Sto_StoTransactionGPS`.

        // ===== #B269/#B270/#B271 CẬP NHẬT NVBH THEO ĐẠI LÝ —
        //       `Rpt_UpdSalesManByDelear_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `151027,151199` ≡ 150 `151032,151204` ⇒ **`fa13b7a68b6ab87443ef38369f4fe596`**.
        // ⚠️ Tên hàm **sai chính tả**: `Delear` (đúng là *Dealer*) — lặp cả ở tên bảng tạm
        //   `#tbl_Mst_Delear_Filter`. Grep `Dealer` **không ra**; phải grep `Delear`.
        // ✅ **RBAC — tổ hợp (3) theo luật `C0-…nonagesimus`: KHÔNG cổng nhưng CÓ lọc dòng.**
        //   `#tbl_Mst_Delear_Filter`: `where … and **md.BUCode like @strBUPatternOfUser**` — **ACTIVE**;
        //   `myCommon_CheckHTCDirect` bị comment. ⇒ **Không phải lỗ** (giống #B257).
        // 🔴🔴🔴 **BUG THẬT — BÁO CÁO GIẤU ĐÚNG THỨ NÓ PHẢI TÌM**:
        //   Cột `SMCode` sinh bằng subquery `top 1` ⇒ đại lý **chưa có NVBH nào** thì `SMCode` = **NULL**;
        //   nhưng câu Return lại `**inner** join Mst_SalesMan msm on t.SMCode = msm.SMCode`
        //   ⇒ **đại lý chưa cập nhật NVBH bị LOẠI HẲN** khỏi báo cáo *"cập nhật NVBH theo đại lý"*.
        //   ⇒ Cùng nghịch lý #B257 / #B263: **dòng dữ liệu xấu nhất lại là dòng không hiện ra**.
        //   📌 **KHÔNG tự vá**; port trả `dealersWithoutSalesMan` để người vận hành thấy phần bị nuốt.
        // 🔴🔴 **NỐI THIẾU KHOÁ ĐẠI LÝ**: subquery chọn `SMCode` **theo `md.DealerCode`**, nhưng câu Return
        //   nối lại `inner join Mst_SalesMan msm on **t.SMCode = msm.SMCode**` — **không kèm `DealerCode`**.
        //   ⇒ Nếu `SMCode` **không duy nhất toàn hệ** (trùng mã giữa các đại lý) thì **nhân dòng** và
        //     `LastestUpdDateTime` trả ra có thể là **của đại lý khác**. Port nối **đủ cặp** (`SMCode` + `DealerCode`)
        //     và ghi rõ ở `joinKeyNarrowedNote`.
        // 🔴 `order by msm.LastestUpdDateTime desc` **không có tie-break** ⇒ nhiều NVBH cùng mốc thì `top 1`
        //   **không tất định** (nhẹ hơn #B263 nhưng cùng lớp). Port thêm `ThenByDescending(SalesManCode)`.
        // 🔴 **BỐN tham số nạp, chỉ MỘT được dùng**: `@strBUPatternOfUser` **có dùng**; `@strTDateMax`,
        //   `@strHTCDealerCode`, `@strHTCDealerName` **không xuất hiện trong SQL** ⇒ **ba tham số mồ côi**.
        //   ⚠️ Và dòng nạp thứ tư gán **NHẦM GIÁ TRỊ**: `"@strHTCDealerName", TConst.HTCConst.**HTCDealerCode**`
        //   — biến tên *Name* nhưng nhận *Code* (copy–paste). Vô hại vì không dùng; ghi lại, **không tự sửa**.
        // ⚠️ **MARKER `--//[mylock]` BỊ HỎNG**: `from Mst_Dealer md **--//[mylock**` — **thiếu dấu `]`**
        //   ⇒ công cụ quét/thay `--//[mylock]` sẽ **bỏ sót bảng này** (xem ghi nhớ `dmssales-mylock-marker-only-on-tables`).
        // 🔴 `md.FlagActive = '1'` chỉ được lọc ở **câu Return**, không ở hai bảng tạm ⇒ subquery `top 1` vẫn
        //   chạy cho cả đại lý đã ngừng hoạt động rồi mới bị loại — kết quả đúng, chi phí thừa.

        // ===== #B272/#B273/#B274 TỒN HỒ SƠ NGÂN HÀNG (theo tuổi hồ sơ) —
        //       `Rpt_TonHoSoNganHang_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_Rpt_TonHoSoNganHang_WH()` =====
        // **3B khớp cả 2 máy** — cửa định vị theo TÊN (lệch 5 dòng), builder **trùng vị trí**:
        //   cửa laptop `148405,148546` ≡ 150 `148410,148551` ⇒ **`f9f508b18e1b047cb6550b5d57383231`**
        //   builder `RptSQLQuery.cs 32323,32536` (cả hai máy, file `56209` dòng) ⇒ **`d03e6e4b5562a544d47a4115316c6ffa`**
        // 🔴🔴🔴 **BUG THẬT — THAM SỐ NGÀY BỊ GHI ĐÈ NGAY DÒNG ĐẦU**:
        //     `strTDate_To = DateTime.Now.ToString("yyyy-MM-dd");`  ← đặt ở đầu vùng `// Check:`
        //   ⇒ **Người dùng chọn ngày nào cũng vô nghĩa: luôn là HÔM NAY.** Dòng nạp tham số tương ứng
        //     (`//alParamsCoupleSql.AddRange(… "@strTDate_To" …)`) cũng **bị comment**, và SQL dùng thẳng
        //     **`getdate()`** để tính tuổi ⇒ **báo cáo KHÔNG xem được kỳ quá khứ**.
        //   ⚠️ Cùng lớp với ghi nhớ `dmssales-9b-merge-khong-thay-diff-matrix` (GAP "RptDate = hôm nay").
        //   📌 **KHÔNG tự vá**: port bỏ qua tham số ngày, trả cờ `sourceForcesToday`.
        // ✅ **RBAC — tổ hợp (1) theo luật `C0-…nonagesimus`: CÓ CỔNG, không lọc dòng.**
        //   `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` **ACTIVE** (không comment) và SQL **không** dùng
        //   `BUPattern` ⇒ **cố ý**, giống #B242. Không phải lỗ.
        // 🔴 **Điều kiện lọc "có ngân hàng" BỊ COMMENT — nhưng CÓ CHỦ ĐÍCH**:
        //   `--and cv.MortageBankCode is not null and cv.MortageBankCode <> ''` bị bỏ, nên xe **không có ngân
        //   hàng thế chấp vẫn vào** báo cáo và được gom vào nhóm **`'Blank'`** ở bảng tổng
        //   (`isnull(t.MortageBankCode,'Blank')`). ⇒ Đọc lướt tưởng thiếu bộ lọc; thực ra nhóm `Blank` là **đầu ra
        //   mong muốn**. Kèm theo, `--and cv.MortageStartDate is not null` cũng bị bỏ ⇒ nhóm `Blank` có
        //   `TuoiTonHS` **NULL**.
        // 🔴 Điều kiện **SỐNG** chỉ có hai: `(cv.MortageEndDate is NULL **or cv.MortageEndDate = ''**)`
        //   — so cột ngày với **chuỗi rỗng** ⇒ xác nhận `Car_VIN.MortageEndDate` lưu **VARCHAR**
        //   (cùng khuôn #B260) — và `cv.DocumentsStatus = 'A'`.
        // 🔴🔴 **NĂM KHOẢNG TUỔI HỒ SƠ CÓ KHE HỞ**: `0–90` · `91–180` · `181–270` · `271–360` · `>360`.
        //   ⇒ `TuoiHoSo` **âm** (ngày C/O nằm ở tương lai, hoặc `CODate` NULL ⇒ `datediff` NULL) **không rơi vào
        //     khoảng nào** ⇒ đếm `0` ở **mọi** cột nhưng **vẫn có dòng chi tiết** ⇒ **tổng `SLTuoiHoSo` < số dòng
        //     chi tiết**. Port trả `rowsOutsideAllBuckets` để đối soát.
        // 🔴 **Hai cột "tuổi" GỐC KHÁC NHAU**: `TuoiHoSo = datediff(day, **cv.CODate**, getdate())` (từ ngày C/O)
        //   còn `TuoiTonHS = datediff(day, **cv.MortageStartDate**, getdate())` (từ ngày thế chấp). Chỉ `TuoiHoSo`
        //   được dùng để chia nhóm.
        // 🔴 **Giá xe khớp theo `ActualSpec`, không phải `SpecCode`** (cùng bẫy #B239/#B242):
        //   `#tbl_Mst_CarPrice_Draft` lấy `max(EffectiveDate)` theo `(ModelCode, SpecCode, ColorCode)` với
        //   `SOType='P'` và `EffectiveDate <= getdate()`, rồi **`inner join` lại** để lấy `UnitPrice`; khi nối vào
        //   xe thì `mcp.SpecCode = **cv.ActualSpec**`.
        //   ⚠️ Bước lấy giá dùng `inner join` chứ **không `top 1`** ⇒ nếu có **hai dòng giá cùng `MaxEffectiveDate`**
        //     thì **NHÂN DÒNG** cả báo cáo. Port lấy **một** dòng và ghi ở `priceDuplicateRiskNote`.
        // 🔴 **Hai bảng kết quả, THỨ TỰ NGƯỢC TRỰC GIÁC**: `Tables[0]` = **`…Detail`** (chi tiết từng VIN),
        //   `Tables[1]` = **`…`** (tổng hợp theo ngân hàng). Câu chi tiết còn có **cột nhãn rỗng đầu tiên**
        //   `select '' tbl_Car_VIN_Dtl_Add, * …`.
        // ⚠️ **`Thread.Sleep(4000)` trên ĐƯỜNG THÀNH CÔNG** (`/// HoangTV Debug: Sleep WH. (chốt 2019-01-31)`)
        //   — thuộc nhóm 83 site đã thống kê; **KHÔNG port**.

        // ===== #B275/#B276/#B277 XUẤT HỒ SƠ (giao giấy tờ xe) —
        //       `Rpt_XuatHoSo_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `148547,148887` ≡ 150 `148552,148892` ⇒ **`ed7fd132c8855a180b4c949037aa389c`**.
        // 🔴🔴 **CÙNG CỘT `Car_VIN.MortageEndDate`, HAI BÁO CÁO HAI NGHĨA NGƯỢC NHAU**:
        //   · #B272 `Rpt_TonHoSoNganHang`: `MortageEndDate is NULL or = ''` ⇒ **hồ sơ CHƯA giao** (tồn);
        //   · đơn vị này: `MortageEndDate >= @From and <= @To` ⇒ **NGÀY GIAO hồ sơ** (đã xuất).
        //   ⇒ Cột này là **mốc "đã giao hồ sơ"**; rỗng = còn tồn. Ghi lại để không hiểu nhầm tên cột.
        // 🔴 **BẪY `> =` (có DẤU CÁCH)** lại xuất hiện: `cv.MortageEndDate **> =** @strTDate_From`
        //   ⇒ củng cố luật `C0-…octogesimustertius`: grep `">="` **không ra** dòng lọc này.
        // ✅ **Guard ngày ACTIVE** (khác hẳn #B272 bị ghi đè): `StandardizeDate`; `To` rỗng ⇒
        //   **`TConst.DateTimeSpecial.DateMax`**; `From > To` ⇒ `Rpt_XuatHoSo_InvalidDateInput`.
        // ✅ **RBAC — tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**, SQL không dùng
        //   `BUPattern` ⇒ **cố ý** (như #B242/#B272). Không phải lỗ.
        // 🔴🔴🔴 **HAI NHÁNH `TypeReport` KHÔNG ĐỐI XỨNG — nhánh TT KHÔNG lọc-ngược, và `union all` ⇒ ĐẾM TRÙNG**:
        //   · `#tbl_Car_VIN_QDN` (`TypeReport='0'`, *"Giao hồ sơ theo QĐN"*): `TypeCRR = **'NORMAL'**` **và**
        //     `left join #tbl_Car_DocReqDtl_SPECIAL … where t.DRListCode is null` ⇒ **loại VIN nào có DNGT SPECIAL**;
        //   · `#tbl_Car_VIN_TT` (`TypeReport='1'`, *"Giao hồ sơ trực tiếp Đại lý"*):
        //     `TypeCRR in (**'SPECIAL','DEALER'**)` — **KHÔNG lọc-ngược gì cả**.
        //   Rồi gộp bằng **`union all`** (không `union`) ⇒ **giữ nguyên dòng trùng**.
        //   ⇒ Một VIN có **nhiều DNGT** (ví dụ vừa `SPECIAL` vừa `DEALER`, hoặc nhiều đề nghị cùng loại) sinh
        //     **nhiều dòng** ⇒ **`count(t.vin) SoLuong` đếm SỐ DÒNG ĐỀ NGHỊ, KHÔNG phải SỐ XE**, và
        //     `sum(UnitPrice)` **cộng giá xe nhiều lần**. 📌 Không tự vá; trả `vinDuplicatedAcrossRequests`.
        // 🔴 **`DRDtlStatus = 'F'` BỊ COMMENT ở CẢ BA chỗ**, thay bằng `not in ('R','C')`
        //   ⇒ **đề nghị CHƯA hoàn tất vẫn được tính là "đã xuất hồ sơ"**. Port **dòng ACTIVE**.
        // ⚠️ `case when t.**TypeReport = 0**` — `TypeReport` là **chuỗi** `'0'/'1'` nhưng so với **số** ⇒ ép kiểu ngầm.
        //   Nhánh `else 'unknown'` là **mã chết** (chỉ có hai giá trị).
        // 🔴 Giá xe: cùng khuôn #B272 — `max(EffectiveDate)` theo `(Model, Spec, Color)` với `SOType='P'`,
        //   `EffectiveDate <= getdate()`, rồi **`inner join` lại (không `top 1`)** ⇒ **nhân dòng nếu trùng mốc**;
        //   nối vào xe theo **`cv.ActualSpec`** (không phải `SpecCode`).
        // 🔴 **Hai bảng, thứ tự ngược trực giác**: `Tables[0]` = **`…Detail`**, `Tables[1]` = tổng hợp
        //   (`TypeReport`, `TextReport`, `SoLuong`, `GiaTri`) — giống #B272.
        // ⚠️ **Toàn bộ `drop table` BỊ COMMENT** (7 bảng tạm) — khác #B272 (có drop). Dựa vào scope tự huỷ.
        // ⚠️ `Thread.Sleep(4000)` trên đường thành công, đặt **SAU** `mdsFinal.AcceptChanges()` — **KHÔNG port**.

        // ===== #B278/#B279/#B280 BẢO LÃNH QUÁ HẠN ĐÃ THANH TOÁN (lịch sử) —
        //       `Rpt_BLQuaHanDaThanhToan_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `149827,150194` ≡ 150 `149832,150199` ⇒ **`366632f33447725aa957b6bb2135a391`**.
        // 📄 Nguồn ghi rõ **6 điều kiện nghiệp vụ** ngay trong chú thích SQL: có bảo lãnh **A**; ngày kết thúc BL
        //   trong `[a;b]`; **tổng % đã thanh toán = 100%** tính đến hôm nay; số ngày chậm `= ngày đủ 100% − ngày
        //   kết thúc > 0`; **không lấy** ngân hàng phát hành `TCGBANK`/`DEALER`; *tổng tiền chậm* = tổng thanh
        //   toán có **ngày tiền về ∈ [ngày kết thúc, ngày đủ 100%]**.
        // ⚠️ **MÃ LỖI CỦA HÀM KHÁC**: guard ngày `throw … TError.ErrHTC.**Rpt_BLDenHanThanhToan**_InvalidDateInput`
        //   trong khi hàm là `Rpt_BLQuaHanDaThanhToan` ⇒ cùng họ #B215/#B232. Ghi lại, **không tự sửa**.
        // ✅ Guard ngày **ACTIVE** (`To` rỗng ⇒ `DateMax`; `From > To` ⇒ lỗi). RBAC **tổ hợp (1)**:
        //   `CheckHTCDirect` **ACTIVE**, SQL không dùng `BUPattern` ⇒ **cố ý**, không phải lỗ.
        // 🔴🔴🔴 **BUG THẬT — SO SÁNH BẰNG CHÍNH XÁC TRÊN SỐ THỰC**: `where t.PMPPercentAccum **= 100**`
        //   với `PMPPercentAccum = round(AmountTotal * 100 / UnitPriceActual, **8**)`.
        //   ⇒ Xe thanh toán ra `99.99999999` hoặc `100.00000001` (lẻ do làm tròn 8 chữ số) **rớt khỏi báo cáo**.
        //   ⚠️ **Cùng hệ, hai báo cáo hai kiểu**: #B248 dùng **`>= 100`** cho đúng chỉ tiêu này.
        //   📌 **KHÔNG tự vá**: port giữ `== 100m` và trả `nearlyFullyPaid` (khoảng `99.99…`–`100.01`) để đối soát.
        // 🔴🔴🔴 **CHIA CHO 0 — HAI CHỖ**:
        //   · `round(isnull(AmountTotal,0) * 100 / **isnull(UnitPriceActual, 0)**, 8)` — mẫu số **ép về 0**
        //     ⇒ xe chưa có đơn giá thực tế làm **gãy CẢ báo cáo** (cùng lớp #B248);
        //   · `round((GuaranteeValue / **cc.UnitPriceActual**), 8) * 100 PercentGuarantee` — không `isnull`,
        //     nên `NULL` ⇒ NULL (an toàn) nhưng **`0` ⇒ chia 0**.
        //   Port bỏ qua xe `UnitPriceActual` null/0, liệt kê ở `droppedNoUnitPrice`.
        // 🔴🔴 **`NgayCham` LẤY `DateEnd` TỪ MỘT NGUỒN KHÁC với cột `DateEnd` hiển thị**:
        //     cột hiển thị `t.DateEnd` đến từ `#tbl_Car_Car_Filter` (lọc `GuaranteeDetailStatus **in ('A')**`),
        //     còn `datediff(day, **pgd**.DateEnd, p.PaymentEndDateMax_100PT) NgayCham` lấy `pgd` từ
        //     `left join Pmt_GuaranteeDetail … **in ('A','F')**` ở câu Return.
        //   ⇒ Xe có **nhiều dòng bảo lãnh** thì `pgd` có thể khớp **dòng khác** ⇒ **`NgayCham` không khớp với
        //     `DateEnd` in ra**. Port dùng **cùng một dòng** và ghi rõ khác biệt.
        // 🔴 **BA bộ lọc trạng thái bảo lãnh trong CÙNG một hàm**: `#tbl_Car_Car_Filter` → `pgd … in ('A')`;
        //   câu Return → `pgd … in ('A','F')` **và** `pg.GuaranteeStatus in ('F','A')`.
        // 🔴 `PaymentEndDate <= @strToDay **or is null or = ''**` ⇒ (a) cột **lưu varchar**;
        //   (b) **thanh toán CHƯA có ngày tiền về vẫn được cộng** vào tổng để xét đủ 100%.
        // 🔴 **Bốn khoảng ngày chậm**: `=0` · `1–2` · `3–6` · `>6`, và `where t.NgayCham **>= 0**`
        //   ⇒ **loại xe trả TRƯỚC hạn** (chậm âm). ⚠️ Nhóm `NgayCham_0` = trả **đúng hạn** nhưng **vẫn nằm trong
        //   báo cáo "quá hạn"** — đúng nguồn, dễ gây hiểu nhầm khi đọc tiêu đề.
        // 🔴 Hai bảng, **thứ tự ngược trực giác** (`Tables[0]` = chi tiết, có **cột nhãn rỗng**
        //   `select '' #tbl_Report_Detail_Final, *`; `Tables[1]` = tổng theo ngân hàng).
        // ⚠️ Bảy lệnh `drop table` **không có dấu `;`** — khác #B275 (comment hết), khác #B272 (có `;`).

        // ===== #B281/#B282/#B283 PIVOT XE CHỜ ĐÓNG THÙNG THEO SỐ NGÀY —
        //       `RptPivot_RearrangeCB_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `148188,148404` ≡ 150 `148193,148409` ⇒ **`3a92d7caf6c5966b30516d0dc38e2fda`**.
        // ✅ **Tham số ngày KHÔNG bị ghi đè** (đối lập #B272): `strTDate = (rỗng ? hôm nay : StandardizeDate(strTDate))`
        //   ⇒ chỉ **mặc định** khi rỗng, người dùng vẫn chọn được mốc. `RangeDate = Datediff(day, ApprovedDate, @strTDate)`.
        // 🔴 **RBAC — tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**; `@strBUPatternOfUser`
        //   nạp nhưng grep toàn thân = **1 hit** (chỉ dòng nạp) ⇒ **tham số mồ côi**, không lọc dòng.
        //   Có cổng ⇒ **không phải lỗ** (khuôn #B242/#B272).
        // 🔴🔴🔴 **BUG THẬT — NHÁNH `else` NUỐT DÒNG `RangeDate` NULL VÀO NHÃN KHÔNG TỒN TẠI**:
        //   Bảy nhánh `when` phủ **mọi số nguyên** (`<0`, `0-5`, `6-10`, `11-15`, `16-20`, `21-25`, `>=25`)
        //   ⇒ `else N'00-15'` đáng lẽ là **mã chết**. **Nhưng** khi `ApprovedDate` NULL thì `RangeDate` NULL,
        //   mọi `when` trả **UNKNOWN** ⇒ rơi vào `else` ⇒ dòng được gán nhãn **`'00-15'`** — một nhãn **không nằm
        //   trong bộ nhãn hợp lệ** và **không căn lề** như sáu nhãn kia ⇒ pivot mọc thêm **một cột lạ**.
        //   📌 **KHÔNG tự vá**: giữ đúng nhãn `'00-15'` và trả `rowsWithNullRangeDate` để đối soát.
        // 🔴🔴 **NHÃN CÓ KHOẢNG TRẮNG ĐẦU LÀ CƠ CHẾ SẮP XẾP, KHÔNG PHẢI LỖI ĐỊNH DẠNG**:
        //     `N'      < 0'` (6) · `N'     0-5'` (5) · `N'    6-10'` (4) · `N'   11-15'` (3) ·
        //     `N'  16-20'` (2) · `N' 21-25'` (1) · `N'Trên 25'` (0)
        //   ⇒ **Số khoảng trắng giảm dần** để pivot sắp cột **theo thứ tự chuỗi** cho ra đúng thứ tự nghiệp vụ.
        //   ⚠️ **`Trim()` nhãn khi port là LÀM HỎNG thứ tự cột pivot.** Giữ **nguyên văn**.
        // ⚠️ Nhánh `Trên 25` viết `RangeDate **>= 25**` (đáng lẽ `> 25`) ⇒ **chồng lấn với `21-25`**; vô hại vì
        //   `case when` xét **theo thứ tự** nên 25 rơi vào `21-25` trước. Ghi lại, **không sửa**.
        // 🔴 **Ba điều kiện lọc nền**: `src2.RearCBStatus in ('A')` (lệnh đóng thùng **đã duyệt**) ·
        //   `src.RearCBDtlStatus in ('A')` (dòng đã duyệt) · **`cv.TypeCB in ('N')`** (chỉ xe **loại thùng N**).
        // 🔴 **`select distinct … cv.*`** — lấy **TOÀN BỘ cột `Car_VIN`** vào bảng tạm; thêm/bớt cột ở `Car_VIN`
        //   sẽ **đổi luôn cấu trúc báo cáo**. Port trả **tập cột đã liệt kê rõ**, ghi ở `starSelectNote`.
        // 🔴 Nối `Sto_CBReqDetail` bằng **CẶP** `(VIN, CBReqNo)` để lấy `LoaiThung`; `Mst_CarSpec` join theo
        //   **`cv.ActualSpec`** (không phải `SpecCode`) — cùng bẫy #B239/#B242/#B272.
        // 🔴 Cột hằng **`1.0 TOTAL`** cho pivot (giống #B242).

        // ===== #B284/#B285/#B286 TỔNG HỢP NHÂN SỰ BÁN HÀNG THEO THÁNG / QUÝ / NĂM —
        //       `Rpt_HRSalesMan_HRSummary_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `153192,153444` ≡ 150 `153197,153449` ⇒ **`b76490237348772c10d6638b57ceb48c`**.
        // 🔴🔴🔴 **BUG THẬT — HAI THAM SỐ LỌC LÀ *BẮT BUỘC NGẦM*, BỎ TRỐNG ⇒ BÁO CÁO RỖNG**:
        //     `and hrsmom.DealerCode = '@strDealerCode'`
        //     `and hrsmomdt.SMType   = '@strSMType'`
        //   Cả hai viết theo kiểu **so BẰNG với literal đã nướng**, **không** theo khuôn an toàn của hệ
        //   `(@x = '' or col = @x)` (xem #B242/#B272). ⇒ Người dùng **không chọn** đại lý/loại NV thì
        //   `StandardizeParam` trả **chuỗi rỗng** ⇒ điều kiện thành `DealerCode = ''` ⇒ **không dòng nào khớp**
        //   ⇒ **báo cáo trả RỖNG chứ không phải "lấy tất cả"**. 📌 Không tự vá; port **guard đầu vào** và
        //   trả `requiredFilters` để người dùng biết ngay vì sao rỗng.
        // 🔴🔴 **BỐN THAM SỐ NẠP, KHÔNG CÁI NÀO ĐƯỢC DÙNG**: `@strBUPatternOfUser` (grep toàn thân = **1 hit**),
        //   `@strTDateMax`, `@strHTCDealerCode`, `@strHTCDealerName` — SQL **chỉ** dùng token **đã nướng**
        //   (`'@strDealerCode'`, `'@strSMType'`, `'@strHRMonthFrom'`, `'@strHRMonthTo'`).
        //   ⇒ **4/4 tham số runtime mồ côi**. Và lặp lại lỗi của #B269: `"@strHTCDealerName"` **nhận giá trị**
        //     `TConst.HTCConst.**HTCDealerCode**` (biến tên *Name* nhận *Code*).
        // 🔴 **Toàn bộ bộ lọc đều NƯỚNG vào literal** bằng `StringUtils.Replace` ⇒ **bề mặt SQL injection**
        //   trên cả 4 giá trị. Port tham số hoá + chuẩn hoá tháng.
        // 🔴 **Hằng ngày biên VIẾT CỨNG, KHÁC chuẩn hệ**: `From` rỗng ⇒ **`"1900-01-01"`**, `To` rỗng ⇒
        //   **`"2100-01-01"`** — trong khi #B242/#B275 dùng **`TConst.DateTimeSpecial.DateMax`**.
        //   ⇒ Cùng hệ, hai kiểu mốc biên; đừng giả định chung.
        // ✅ **RBAC — tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**, không lọc dòng ⇒ **cố ý**.
        // 🔴🔴 **BA CẤP ĐẾM DÙNG BA LẦN `distinct` RIÊNG ⇒ `Quý ≠ Σ tháng`, `Năm ≠ Σ quý`** (đúng thiết kế):
        //   · **Tháng**: `count(*)` trên tập đã `distinct (DealerCode, HRMonth, SMCode)`;
        //   · **Quý**: dựng `#tbl_HR_SalesMan_ForQuy_Draft` = `distinct (DealerCode, Year, Quy, SMCode)` rồi đếm
        //     ⇒ nhân viên làm **nhiều tháng trong quý chỉ đếm MỘT lần**;
        //   · **Năm**: `distinct (DealerCode, Year, SMCode)` rồi đếm.
        //   ⇒ **Không được cộng dồn tháng ra quý** — đây là **số người DUY NHẤT** theo từng cấp, không phải tổng.
        // 🔴 **Quý** = `month < 4 → 1` · `< 7 → 2` · `< 10 → 3` · `else 4`.
        // ⚠️ Trong `#tbl_HR_SalesManOfMonthDtl_Filter`, ba cột đầu lấy từ **`hsmomd`** nhưng `Quy`/`Year` lại tính
        //   từ **`t.HRMonth`** (bảng tạm) — vô hại vì `on … hsmomd.HRMonth = t.HRMonth`, nhưng là **trộn nguồn cột
        //   trong cùng `select`**; đọc lướt dễ tưởng hai mốc khác nhau.
        // 🔴 Trả **BA bảng**: `Rpt_HR_SalesMan_ForMonth` · `…ForQuy` · `…ForYear` (ba `select … group by` **không**
        //   có `into`; chỉ các bảng `_Draft` mới `into`).

        // ===== #B287/#B288/#B289 NGÀY DỰ KIẾN LẬP LỆNH XUẤT XE —
        //       `Rpt_CarDeliveryOrderExpect_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_Rpt_CarDeliveryOrderExpect_WH()` =====
        // **3B khớp cả 2 máy** — cửa theo TÊN (lệch 5 dòng), builder **trùng vị trí**:
        //   cửa laptop `153445,153599` ≡ 150 `153450,153604` ⇒ **`5ba09a62bf284105927d1137383c4d47`**
        //   builder `RptSQLQuery.cs 32790,33300` (cả hai máy) ⇒ **`e3537531b898cfa7a9ffd81f3b0a8d5c`**
        // 🔴🔴🔴 **BUG THẬT #1 — CẢ BỐN THAM SỐ LỌC NGÀY BỊ COMMENT Ở `where` CUỐI**:
        //     `where(1=1)`
        //     `  --and t.MaxDateDF >= '@…DFFrom' and t.MaxDateDF <= '@…DFTo'`
        //     `  --and t.MaxDatePM >= '@…PMFrom' and t.MaxDatePM <= '@…PMTo'`
        //     `  --and cdo.DeliveryOrderStatus = 'A2'`
        //   ⇒ Bốn tham số của hàm **chỉ xuất hiện trong DÒNG COMMENT** ⇒ **hoàn toàn VÔ TÁC DỤNG**;
        //     báo cáo **trả TOÀN BỘ xe**, không giới hạn kỳ. Điều kiện `DeliveryOrderStatus = 'A2'` cũng bị bỏ
        //     ở `where` (chỉ còn trong `on` của `left join Car_DeliveryOrder` nên **không lọc dòng**).
        //   📌 **KHÔNG tự vá**: port nhận tham số nhưng **không lọc**, trả cờ `sourceDateFiltersCommented`
        //     + `filterEcho` để người vận hành thấy ngay giá trị họ chọn **không được áp dụng**.
        // 🔴🔴🔴 **BUG THẬT #2 — "MAX ba ngày" viết bằng `case` KHÔNG XỬ LÝ BẰNG NHAU và NULL, `else` lấy N1**:
        //     `case when (N1 > N2 and N1 > N3) then N1  when (N2 > N1 and N2 > N3) then N2`
        //     `     when (N3 > N1 and N3 > N2) then N3  **else N1** end as MaxDate…`
        //   ⇒ (a) hai ngày **bằng nhau** mà lớn nhất ⇒ không nhánh nào đúng ⇒ **rơi `else` ⇒ lấy N1**;
        //     (b) **chỉ cần MỘT trong ba ngày NULL** thì mọi so sánh thành UNKNOWN ⇒ **rơi `else` ⇒ lấy N1**
        //     **kể cả khi N1 là ngày NHỎ NHẤT** ⇒ **ngày dự kiến giao xe SAI**.
        //   ⚠️ Đây là hiện thực đúng của luật `C0-sescentesimusquartus`, nhưng hệ quả nặng hơn (sai NGÀY, không
        //     chỉ sai nhãn). Port giữ đúng và trả `maxDateFellBackToN1` liệt kê các dòng rơi vào `else`.
        // 🔴🔴 **BUG THẬT #3 — `left join … on (1=1)` = TÍCH DESCARTES lịch × xe, rồi `identity` KHÔNG `order by`**:
        //     `from Mst_Calendar mcal left join #tbl_…_Draft t **on (1=1)**`
        //     `where … mcal.CalendarType='WORKINGDAY' and mcal.StatusValue=0 and mcal.Date >= t.ApprovedDate2`
        //     `select **identity(bigint,0,1) MyIdxSeq**, … into #tbl_Mst_Calendar_ApprovedDate2`
        //   ⇒ (a) **bùng nổ dòng** (mỗi xe × mọi ngày làm việc từ mốc trở đi);
        //     (b) bước sau nhảy `t.MyIdxSeq **+ 10** = t1.MyIdxSeq` để lấy "ngày làm việc thứ 10" — **chỉ đúng nếu
        //     identity được cấp theo thứ tự `(CarId, Date)`**, mà `select … into` **không có `order by`**
        //     ⇒ **thứ tự identity KHÔNG XÁC ĐỊNH** (cùng lớp #B254(c), #B266) ⇒ **có thể nhảy sang xe khác/ngày khác**.
        //     Điều kiện `and t.CarId = t1.CarId` chặn được lẫn xe, **nhưng không chặn được lệch thứ tự ngày**.
        // 🔴 **BỐN HẰNG SỐ NGÀY LÀM VIỆC viết cứng trong SQL**: bản **Default** `N1 = +10`, `N3 = +4`;
        //   bản **PM** `N1 = +5`, `N3 = +4`. `N2` **không cộng ngày** — lấy thẳng `cv.CQExpectedDate`.
        //   ⇒ `MaxDate = max(N1, N2, N3)` với N1 = ngày duyệt SO cấp 2 + k ngày làm việc, N3 = ngày ĐN giao hồ sơ
        //     + 4 ngày làm việc, N2 = ngày dự kiến KTCL.
        // 🔴 **UDF của DB `dbo.f_WorkingDate_Get_01(...)`** dùng để quy ngày về ngày làm việc — MiniHTC **không có**
        //   ⇒ NỢ, port dùng chính `Mst_Calendar` để dò ngày làm việc gần nhất.
        // ⚠️ **Chú thích KHÔNG khớp code**: `---- #tbl_Car_Car_Filter: Lấy các VIN **chưa có lệnh xuất xe** và đã
        //   được map VIN` nhưng điều kiện thực tế chỉ là `t.FlagAllowChangeVIN = '1' and t.VIN is not null`
        //   — **không hề kiểm lệnh xuất xe**.
        // ⚠️ **CỘT TRÙNG TÊN trong cùng `select`**: `cdod.DeliveryEndDate CDODDeliveryEndDate` viết **hai lần liền
        //   nhau**, và bộ `CDODStorageCode/DeliveryStartDate/DeliveryOutDate/DeliveryEndDate` **lặp lại lần nữa**
        //   ở dưới ⇒ `DataTable` sinh cột `…1`, `…2` (cùng khuôn #B257).
        // 🔴 `DutyCompletedDate` = **`max(pmg.DateOpen, pmpd_Deposit.PaymentEndDateMax)`** viết dài bằng 5 nhánh
        //   `case`, và **trả `null` khi (cọc `'F'` + bảo lãnh) < `UnitPriceActual`**.
        // 🔴 **BỐN tầng caching thanh toán khác nhau** trong cùng câu: `Temp` (`'A','F'`) · `A_Deposit`
        //   (`'A','F'` + `GuaranteeNo is null`) · `Deposit` (**`'F'`** + `GuaranteeNo is null`) ·
        //   `Deposit_TTBL_and_TTC` ⇒ **không dùng chung một hàm "tính tiền cọc"** (đúng cảnh báo ở #B125).
        // ⚠️ `Thread.Sleep(4000)` trên đường thành công — **KHÔNG port**.

        // ===== #B290/#B291/#B292 THỐNG KÊ NHÓM ĐẠI LÝ 02 (xe đã đến tay khách cuối) —
        //       `RptStatistic_GrpDealer02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + helper `mySql_Rpt_GetClauseWhere_GrpDealer_01` (`BizHTC.Common.cs`) =====
        // **3B khớp cả 2 máy**: cửa laptop `146174,146383` ≡ 150 `146179,146388`
        //   ⇒ **`fdc3789be0e3790269ffc791af29a0fd`**; helper đo theo **TÊN** (laptop `1842`, 150 `1859`) —
        //   nội dung **giống hệt** (sáu mã).
        // 🔴🔴🔴 **DANH SÁCH "NHÓM ĐẠI LÝ" VIẾT CỨNG TRONG **CODE**, KHÔNG PHẢI MASTER**:
        //     `private string mySql_Rpt_GetClauseWhere_GrpDealer_01(string col)`
        //     `  => and {col} in ('VN009','VN068','VN063','VN012','VN064','VS086')`
        //   ⇒ Thêm/bớt đại lý khỏi "nhóm" phải **sửa mã nguồn và build lại**, không có màn quản trị.
        // 🔴🔴🔴 **BA BẢN SAO CỦA CÙNG HÀM, MỘT BẢN LỆCH — BUG THẬT**:
        //   · `TERP.BizHTC/BizHTC.Common.cs:1842` → **6 mã** (có `'VS086'`)
        //   · `TERP.BizBank/Z.HTCCode.cs:374`      → **6 mã** (có `'VS086'`)
        //   · **`TERP.BizBank/BizHTC.Common.cs:1096` → CHỈ 5 mã, THIẾU `'VS086'`**
        //   ⇒ Báo cáo chạy qua assembly **`TERP.BizBank/BizHTC.Common`** sẽ **bỏ sót đại lý `VS086`**
        //     ⇒ **cùng một "nhóm đại lý" ra hai kết quả khác nhau tuỳ đường gọi**. 📌 Ghi lại, **không tự sửa**;
        //     port dùng bản **6 mã** của `TERP.BizHTC` (đúng đường gọi của hàm này) và trả cả hai danh sách.
        // ✅ **RBAC — tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**;
        //   `@strBUPatternOfUser` nạp nhưng SQL **không dùng** ⇒ có cổng ⇒ **không phải lỗ**.
        //   ⚠️ Lại gặp `"@strHTCDealerName"` **nhận** `TConst.HTCConst.**HTCDealerCode**` (lỗi lặp lần thứ **ba**
        //     sau #B269, #B284).
        // 🔴 **BỐN điều kiện "xe đã tới tay khách cuối"** (đọc từng dòng, có chú thích nguồn):
        //   · `dlsdd.DeliveryStatus in ('A','F')` — *"xe đã đưa tận khách hàng cuối"*;
        //   · **`dlsd.DealerCodeBuyer is null`** — *"bán tới khách cuối là NGƯỜI TIÊU DÙNG"* (không phải bán ngang);
        //   · `cdod.DeliveryEndDate is not null` — *"xe đã được đại lý tiếp nhận"*;
        //   · **`cdod.ConfirmStatus in ('F')`** — *"xe còn active, chưa bị thu hồi"*.
        //   ⚠️ Ở bảng lọc dùng **`('F')`** nhưng helper join dùng **`('A','F')`** ⇒ **hai bộ trạng thái khác nhau
        //     cho cùng `Car_DeliveryOrderDetail` trong cùng một câu** (khuôn đã gặp ở #B248/#B278).
        // 🔴🔴 **`right join` để "fill đủ các Dealer thuộc GrpDealer"**: nhánh phải là danh sách đại lý trong nhóm
        //   ⇒ **đại lý KHÔNG có xe nào vẫn hiện một dòng** (mọi cột xe `null`), và cột `Tt_CarId` =
        //   `case when t.CarId is null then 0 else 1 end` chính là **cờ "có xe hay không"**.
        //   ⇒ Đây là **phản ví dụ LÀNH MẠNH** của khuôn "báo cáo giấu thứ nó phải tìm"
        //     (luật `C0-…nonagesimusoctavus`): tác giả **cố ý** dùng `right join` để giữ dòng trống.
        // ⚠️ **Câu debug BỊ BỎ QUÊN, KHÔNG comment**: `select null tbl_Car_Car_Filter, t.* from #tbl_Car_Car_Filter t;`
        //   ⇒ nó **trả về một result set thật** — và biz **đặt tên** `Tables[0] = "RptStatistic_GrpDealer02_Base"`
        //   nên đã thành một phần hợp đồng API. Cột đầu tên `tbl_Car_Car_Filter` giá trị **luôn `null`** (cột rác).
        // 🔴 Bộ lọc ngày giao (`dlsdd.DeliveryDate`) đi qua `BuildClause(… "@p" …)` ⇒ **tham số runtime** (an toàn),
        //   khác các mã đại lý **nướng thẳng** vào literal.

        // ===== #B293/#B294/#B295 THỐNG KÊ TỒN PI (Performance Invoice) —
        //       `RptStatistic_PIInStock_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `154614,154973` ≡ 150 `154619,154978` ⇒ **`efc485172054b3a3f1db8558ac4cbe5c`**.
        // 🔴🔴🔴 **LỖ RBAC — CA 29, BIẾN THỂ MẠNH NHẤT: KHÔNG CÓ CẢ KHỐI CỔNG**:
        //   `myCommon_CheckHTCDirect` = **0 hit** — **không tồn tại**, thậm chí **không bị comment** như các ca
        //   trước (#B239/#B245/#B254 còn để lại khối `//`); `@strBUPatternOfUser` = **1 hit** (chỉ dòng nạp)
        //   ⇒ tổ hợp **(2) không cổng + không lọc** theo luật `C0-…nonagesimus` = **LỖ THẬT**, và là biến thể
        //   **không để lại dấu vết nào** (khối cổng bị xoá hẳn khi copy hàm). **KHÔNG tự vá.**
        // 🔴🔴 **NGÀY CHẶN CỨNG `'2014-01-01'` kèm chú thích hội thoại**:
        //   `and opi.CreatedDate >= '2014-01-01' -- [10:57:51 AM] dongnt: tồn PI chỉ lấy 2014-01-01 đến hiện tại`
        //   ⇒ hằng nghiệp vụ viết cứng trong SQL (cùng họ 3 mã đại lý #B245, 6 mã nhóm đại lý #B290).
        // 🔴 **CÔNG THỨC TỒN**: `SoLuongTonPI = SoLuongPI − SLDaLenTau − SLDaToiCang`.
        //   ✅ **Trừ hai lần là ĐÚNG** vì hai tập **rời nhau** theo `ShippingDateEnd`:
        //   · `#tbl_DaLenTau` = *"đã lên tàu **nhưng chưa tới cảng**"*: `ShippingDateStart <= @strInputDate`
        //     **và** (`ShippingDateEnd` **null/rỗng** hoặc `> @strInputDate`);
        //   · `#tbl_DaToiCang` = `ShippingDateEnd` **không rỗng** và `<= @strInputDate`.
        //   ⇒ Đọc lướt sẽ tưởng "tới cảng ⊂ lên tàu" và báo trừ trùng — **không phải**; phải đọc điều kiện ngày.
        // 🔴🔴 **`AND opid.Quantity > 0` viết HAI LẦN — một ở `on`, một ở `where`** của cùng `LEFT JOIN
        //   Ord_PerformanceInvoiceDetail opid` ⇒ vế ở `where` so cột bảng phải ⇒ **`left join` BIẾN THÀNH `inner`**
        //   (luật `C0-…octogesimusnonus`) ⇒ dòng PI không khớp bị **loại hẳn**, không phải để trống.
        // 🔴 `ShippingDateStart <> ''` / `ShippingDateEnd <> ''` ⇒ **hai cột ngày lưu VARCHAR** (khuôn #B260/#B272).
        // 🔴 **Khoá gộp NĂM cột** ở cả ba bảng đếm: `(ContractNo, WorkOrderNo, ModelCode, SpecCode, ColorCode)`
        //   ⇒ thiếu **bất kỳ** cột nào khi nối là **lệch số tồn**.
        // 🔴 **Trả BỐN bảng**: `RptStatistic_PIInStock` (tồn, `Tables[0]`) · `Rpt_SoLuongPI` · `Rpt_SLDaLenTau` ·
        //   `Rpt_SLDaToiCang` — ba bảng sau là **`SELECT *` của bảng tạm** (chứa `cv.*` ⇒ **toàn bộ cột `Car_VIN`**).
        // ⚠️ Toàn bộ **chín** lệnh `DROP TABLE` **bị comment** (khuôn #B275).
        // 📌 **NỢ**: `WO_WorkOrder` và `CT_LC` chưa có trong MiniHTC ⇒ port nối **trực tiếp theo `WorkOrderNo`**
        //   (cột có sẵn trên `Ord_PerformanceInvoiceDetail` và `Car_VIN`) và **bỏ chặng `CT_LC`**; ghi rõ ở
        //   `joinChainShortenedNote` — **không bịa** dữ liệu hợp đồng ngoại.

        // ===== #B296/#B297/#B298 BÁO CÁO MASTER — BÁN LẺ —
        //       `RptMaster_BanLe_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptMaster_BanLe_WH()` =====
        // **3B khớp cả 2 máy**: cửa laptop `146707,146886` ≡ 150 `146712,146891` ⇒ **`663d8e2217916d768e96a66f5d90624b`**;
        //   builder `RptSQLQuery.cs 31739,31959` **trùng vị trí** cả hai máy ⇒ **`8c745adeaaac6cf6a2f05794b59d5274`**.
        // ✅🔴 **RBAC — CA KÍN NHẤT ĐÃ GẶP: CÓ CỔNG **VÀ** CÓ LỌC DÒNG (hai chỗ)**:
        //   `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**; và `md.BUCode like @strBUPatternOfUser`
        //   **ACTIVE ở HAI câu**: `#tbl_Mst_Dealer` và `inner join mst_Dealer` trong `#tbl_Info2` (`--20141031`).
        //   ⇒ Tổ hợp **(1)+(3)** — phản ví dụ lành mạnh nhất cho luật `C0-…nonagesimus`.
        // ⚠️🔴 **NHƯNG: BẢNG TẠM LỌC QUYỀN BỊ DỰNG RỒI BỎ KHÔNG — biến thể RBAC mới**:
        //     `#tbl_Mst_Dealer` được dựng riêng để lọc quyền, nhưng ở `#tbl_F1` dòng dùng nó **bị comment**:
        //     `--inner join #tbl_Mst_Dealer md … -- Must inner join to filter AbilityOfUser`
        //     `--  on cdo.DealerCode = md.MDDealerCode`
        //   ⇒ **Bước 1 KHÔNG lọc quyền**; quyền chỉ được áp lại ở `#tbl_Info2` (bản vá `20141031`) qua
        //     `mst_Dealer` **trực tiếp**, và lọc theo **`DLSDDealerCodeOwner`** (đại lý **đang sở hữu**), **không**
        //     theo `cdo.DealerCode` (đại lý **nhận lệnh xuất xe**) như bản bị comment ⇒ **đổi định nghĩa phạm vi**
        //     (đúng luật `C0-…nonagesimusquintus`). Kết quả **vẫn kín**, nhưng **kín theo cột KHÁC**.
        // 🔴🔴🔴 **PHÂN LOẠI SÁU TRẠNG THÁI RỒI CHỈ DÙNG MỘT**: `MyStatus` có 6 nhãn —
        //   `SELLCUSTOMER` (bán lẻ) · `SELLDEALER` (bán ngang) · `INSTOCK` · `ONWAY` · `BUYDEALER` · `UNKNOWN` —
        //   nhưng `#tbl_Info4` lọc **`and f.MyStatus = 'SELLCUSTOMER'`** ⇒ **5/6 nhãn tính xong rồi vứt**.
        //   ⚠️ Và điều kiện `and f.MyStatus **not in ('UNKNOWN')**` đứng ngay trên là **THỪA** (đã hàm ý bởi `=`).
        // 🔴 **`MyStt_Sell` ba trạng thái theo mốc kỳ**: `SELLINFUTURE` (chưa bán **hoặc** bán sau `@To`) ·
        //   `SELLINPAST` (bán trước `@From`) · `SELLINRANGE`.
        //   ⚠️ **`SELLINPAST` KHÔNG xuất hiện trong bất kỳ nhánh nào** của `MyStatus` ⇒ luôn rơi `UNKNOWN` ⇒ bị loại.
        // 🔴🔴 **SELF-JOIN tìm giao dịch KẾ TIẾP của cùng xe** (chuỗi bán ngang):
        //     `left join #tbl_Info1 f_Sell on f.CarId = f_Sell.CarId and **f.DealNo != f_Sell.DealNo**`
        //     `                            and **f.DLSDDealerCodeOwner = f_Sell.DLSDDealerCodeSource**`
        //   ⇒ "chủ sở hữu của deal này = **bên bán** của deal kế" ⇒ `NextDLSDDealerCodeOwner` **null** nghĩa là
        //     **bán tới người tiêu dùng**, **không null** nghĩa là **bán ngang**.
        // 🔴 **Điều kiện kỳ BẤT ĐỐI XỨNG**: `cdod.DeliveryOutDate <= @strTDate_To` (**chỉ cận trên**) và
        //   `(dlsdd.DeliveryDate **is null** or dlsdd.DeliveryDate >= @strTDate_From)` (**chỉ cận dưới, cho phép null**)
        //   ⇒ xe **chưa bán** vẫn vào tập nền để phân loại `INSTOCK`/`ONWAY`.
        // 🔴 `dlsdd.DealNoPrevious is not null` — *"lọc bỏ những Deal_Giả"* (khuôn #B242/#B257).
        // ⚠️ **Câu debug bị bỏ quên, KHÔNG comment**: `select null tbl_Info4, f.* From #tbl_Info4 f;`
        //   ⇒ trở thành `Tables[0] = "Table_Banle_Detail"` — **hợp đồng API** (lần thứ **hai**, sau #B290).
        // 🔴 Bảng tổng gom theo **BẢY cột** (`CVModelCode`, `ModelName`, `ActualSpec`, `AC_SpecDescription`,
        //   `CVColorCode`, `ColorName`, `ColumnMonth`) với `count(t.CarId) Total`, `order by ColumnMonth`.

        // ===== #B299/#B300/#B301 BÁO CÁO MASTER — PI (CBU từ DB + CKD từ WS nhà máy) —
        //       `RptMaster_PI_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `147536,147791` ≡ 150 `147541,147796` ⇒ **`af2388695c1e94ebfd73c06981985655`**.
        // 🔴🔴🔴 **BÁO CÁO HAI NGUỒN**: `Table_PI_CBU_ChiTiet` + `Table_PI_CBU` dựng **từ DB HTC**
        //   (lọc `mcs.AssemblyStatus = 'CBU'`), còn **`Table_PI_CKD` lấy từ WEB SERVICE NHÀ MÁY**
        //   (`ws.Rpt_MnfPlanOrderSummary_PivotByMonth(user, pass, @From, @To)`).
        // 🔴🔴🔴 **BUG THẬT — LỖI WS NHÀ MÁY BỊ NUỐT HOÀN TOÀN, KHÔNG MỘT DÒNG GUARD**:
        //     `DataTable dtCKD = mdsNM.Tables["Rpt_MnfPlanOrderSummary_PivotByMonth"];`
        //     `if (dtCKD != null && dtCKD.Rows.Count > 0) { … dsGetData.Tables.Add(dtCKD.Copy()); }`
        //   ⇒ **Không có `HasError` nào cả**: nhà máy trả lỗi ⇒ `dtCKD` null/rỗng ⇒ **bảng CKD đơn giản
        //     BIẾN MẤT khỏi kết quả**, người dùng thấy báo cáo **thiếu hẳn phần CKD mà không có thông báo**.
        //   ⚠️ **Tệ hơn #B251**: ở đó ít nhất còn `if (HasError(...))` (dù kiểm nhầm DataSet); ở đây **không có
        //     guard nào** ⇒ *"không có dữ liệu"* và *"hệ nhà máy hỏng"* **không phân biệt được**.
        //   📌 Port trả cờ `ckdSourceMissing` khi không có dữ liệu CKD, thay vì im lặng.
        // 🔴🔴 **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'`** ⇒ điều kiện ở `where` trên cột
        //   bảng phải ⇒ **`left join` BIẾN THÀNH `inner`** (luật `C0-…octogesimusnonus`)
        //   ⇒ dòng PI có `SpecCode` **không tồn tại trong `Mst_CarSpec`** bị **loại hẳn**, không phải để trống.
        // 🔴🔴 **SO SÁNH CHUỖI GIỮA HAI ĐỘ DÀI KHÁC NHAU**:
        //     `and opi.ProductionMonth >= @strTDate_From and opi.ProductionMonth <= @strTDate_To`
        //   `@strTDate_From/To` đã qua `StandardizeDate` ⇒ **`'yyyy-MM-dd'` (10 ký tự)**, còn `ProductionMonth`
        //   được cắt `left(f.ProductionMonth, 7)` ở cuối ⇒ khả năng cao là **`'yyyy-MM'` (7 ký tự)**.
        //   ⇒ So chuỗi: `'2020-03' < '2020-03-15'` ⇒ **tháng 03 bị LOẠI** dù nó bao trùm ngày lọc.
        //     Cùng lớp ghi nhớ `dmssales-stddate-vs-stddtime-theo-kieu-luu`. 📌 Port so theo **THÁNG**
        //     (`yyyy-MM`) và ghi rõ ở `monthVsDateNote` — **không** sao chép lỗi so lệch độ dài.
        // 🔴 **`ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN`** — nối chuỗi bằng `+`, **không**
        //   `CONCAT` ⇒ **một vế NULL là CẢ CHUỖI NULL** (không phải "chỉ mất một nửa").
        // ⚠️ `order by` đặt trong câu `select … into` ⇒ **vô nghĩa** (giống #B245): thứ tự bảng tạm không đảm bảo.
        // ⚠️ **Câu debug bị bỏ quên, KHÔNG comment** — `select null tbl_PI_Raw, tt.* from #tbl_PI_Raw tt;`
        //   ⇒ trở thành `Tables[0] = "Table_PI_CBU_ChiTiet"` — **hợp đồng API**, lần thứ **BA** (sau #B290, #B296).
        // ✅ RBAC **tổ hợp (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` nạp nhưng SQL không dùng.
        // ✅ Guard ngày: `To` rỗng ⇒ `TConst.DateTimeSpecial.DateMax`.

        // ===== #B302/#B303/#B304 BÁO CÁO MASTER — SẢN XUẤT (CBU luỹ kế + CKD từ WS nhà máy) —
        //       `RptMaster_SanXuat_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `147792,148187` ≡ 150 `147797,148192` ⇒ **`7a8379fe5b906aa5d7aee89ef6144c9e`**.
        // 🔴 Đây là hàm **hậu xử lý bằng C#** (không chỉ SQL): SQL dựng `dtSanXuat_CBU`, rồi **vòng lặp C#**
        //   bù dòng thiếu, khử trùng, và tính cột `TOTAL`.
        // 🔴🔴🔴 **BUG THẬT #1 — `Convert.ToInt16` cho BA cột số lượng**:
        //     `Convert.ToInt16(drScan["ToTalDatHang"])` · `…["TotalLenTau"]` · `…["DivTOTAL"]`
        //   `Int16` **max = 32 767** ⇒ tổng đặt hàng / lên tàu vượt ngưỡng ⇒ **`OverflowException` làm gãy CẢ báo
        //   cáo**, không phải sai một dòng. ⚠️ Cùng lớp bug đã ghi ở #B200 (`ToInt16` vs `ToUInt16`).
        //   📌 **KHÔNG tự vá** nhưng port dùng `int` **và** trả `valuesOverInt16` liệt kê dòng vượt `32767`
        //     để người vận hành biết bản gốc sẽ nổ ở đâu.
        // 🔴🔴🔴 **BUG THẬT #2 — `TOTAL` KHÔNG PHẢI TỔNG DÒNG mà là LUỸ KẾ THEO THÁNG**:
        //     `int iCountDraftDiv = GetMonthsBetween(dateFrom, Convert.ToDateTime(ColumnMonth).AddMonths(1));`
        //     `for (int i = 1; i < iCountDraftDiv; i++) { … iDivTOTAL += <DivTOTAL của tháng ColumnMonth − i> }`
        //     `drScan["TOTAL"] = iDivTOTAL;`
        //   ⇒ `TOTAL` = **cộng dồn `DivTOTAL` từ tháng đầu kỳ đến tháng hiện tại** (running total), **không phải**
        //     tổng của riêng dòng. Đọc tên cột sẽ hiểu ngược. Ba cột `ToTalDatHang`/`TotalLenTau` **không tham gia**
        //     vào `TOTAL` dù cùng tên tiền tố.
        //   ⚠️ `Convert.ToDateTime("yyyy-MM")` phụ thuộc **culture** của tiến trình — chuỗi 7 ký tự không có ngày.
        // 🔴🔴 **KHOÁ GHÉP DÙNG KÝ TỰ ĐIỀU KHIỂN `(char)1`** (U+0001) làm dấu phân tách 4 phần
        //   (`ModelCode`,`ActualSpec`,`ColorCode`,`ColumnMonth`), rồi `strkey.Split((char)1)[i]` để tách ngược.
        //   ⚠️ Đúng lớp đã ghi ở luật `C0-…tricesimussecundus`: ký tự này **hiển thị RỖNG** khi đọc log/grep.
        //   Port dùng separator **nhìn thấy được** (`"|#|"`) và ghi rõ khác biệt.
        // 🔴 **Vòng bù dòng là O(n²) và KHÔNG `break`**: `foreach (key in htCache.Keys) foreach (row in dtSanXuat_CBU.Rows)`
        //   — tìm thấy rồi vẫn **quét hết bảng** (`isGet = true;` không kèm `break`).
        // 🔴 `dtSanXuat_CBU.DefaultView.ToTable(**true**)` — tham số `true` = **DISTINCT** ⇒ khử trùng **sau** khi
        //   sort theo `CVModelCode, CVActualSpec, CVColorCode, ColumnMonth`.
        // 🔴 **Dòng bù (fill)** chỉ điền **bốn cột khoá**, mọi cột số để `NULL` ⇒ về sau `""` ⇒ **0**.
        // 🔴🔴 **Lại gọi WS NHÀ MÁY** cho phần CKD (`ws.Rpt_MnfPlanOrderSummary_ByMonth`) và **lại không có guard
        //   lỗi** — chỉ `if (dtPICKD != null && dtPICKD.Rows.Count > 0)` ⇒ **lỗi nhà máy bị nuốt im lặng**
        //   (đúng luật `C0-sescentesimusduodecimus`, lần thứ **hai** sau #B299).
        //   Thêm một lớp: `if (!CheckExistsColumnName(dtPICKD, "ColumnMonth"))` — **tự vá cột thiếu** do WS trả
        //   thiếu schema ⇒ dấu hiệu hệ ngoài **không ổn định về cấu trúc**.
        // 🔴 Trả **hai** bảng chính: `Tables[0] = strFunctionName` · `Tables[1] = "Table_CKD_CODATE"`
        //   (*danh sách xe CKD có ngày Kiểm tra Chất lượng*), cộng `Table_DatHang_CKD` khi WS trả dữ liệu.

        // ===== #B305/#B306/#B307 BÁO CÁO MASTER — NHẬP HÀNG (CBU theo ngày cập cảng + CKD theo ngày C/O) —
        //       `RptMaster_NhapHang_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptMaster_NhapHang_WH()` =====
        // **3B khớp cả 2 máy**: cửa laptop `147124,147292` ≡ 150 `147129,147297` ⇒ **`f35238da217a2f90d9f24a0e20639a20`**;
        //   builder `RptSQLQuery.cs 31960,32126` **trùng vị trí** cả hai máy ⇒ **`c3fa6b7371075311d7bdbaff4fff5ee9`**.
        // 🔴🔴🔴 **HAI NHÁNH "NHẬP HÀNG" DÙNG HAI MỐC NGÀY KHÁC HẲN NHAU**:
        //   · **CBU**: mốc = **`cpl.ShippingDateEnd`** (ngày tàu **cập cảng**), lấy qua `CT_PackingList`;
        //   · **CKD**: mốc = **`cv.CODate`** (ngày **C/O**), lấy **thẳng** trên `Car_VIN`, **không** qua packing list.
        //   ⇒ Cột kết quả gộp tên `ShippingDateEnd_Or_CoDate` / `ColumnMonth` nhưng **ý nghĩa KHÁC NHAU giữa hai
        //     nhánh**; so sánh CBU với CKD theo "tháng nhập" là **so hai loại mốc khác nhau**.
        // 🔴🔴 **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'/'CKD'` — ở CẢ BỐN câu**
        //   ⇒ điều kiện ở `where` trên cột bảng phải ⇒ **`left join` BIẾN THÀNH `inner`**
        //     (luật `C0-…octogesimusnonus`) ⇒ xe có `ActualSpec` **không có trong `Mst_CarSpec`** **không thuộc
        //     CBU cũng không thuộc CKD** ⇒ **mất hẳn khỏi báo cáo nhập hàng**.
        // 🔴🔴🔴 **GỘP THEO NGÀY NHƯNG HIỂN THỊ THÁNG — phải gộp HAI TẦNG**:
        //     `select … left(cpl.ShippingDateEnd, 7) ShippingMonthEnd, count(cv.VIN) SoLuong`
        //     `… group by … **cpl.ShippingDateEnd**`   ← gộp theo **NGÀY**
        //   ⇒ Một tháng sinh **nhiều dòng** (mỗi ngày một dòng); phải nhờ câu `#tbl_CBU` gộp **lần hai**
        //     (`Sum(f.SoLuong)` `group by f.ShippingMonthEnd`). Ai chỉ đọc câu đầu sẽ tưởng đã theo tháng.
        //     Nhánh CKD **y hệt** (`group by … cv.CODate` với `left(cv.CODate, 7) COMonth`).
        // 🔴🔴 **`ModelName` và `ColorName` lấy theo HAI `ModelCode` KHÁC NHAU trong cùng câu**:
        //     `left join Mst_CarModel mcm on mcm.ModelCode = **mcs.ModelCode**`   ← model của **SPEC**
        //     `left join Mst_CarColor mcc on mcc.ModelCode = **cv.ModelCode** and mcc.ColorCode = cv.ColorCode`
        //   ⇒ Nếu `mcs.ModelCode` ≠ `cv.ModelCode` thì **tên model và tên màu KHÔNG cùng một model**.
        // 🔴 `union` (**không** `union all`) ở cả câu chi tiết (`cv.*` ∪ `cv.*`) lẫn câu tổng (`#tbl_CBU` ∪ `#tbl_CKD`)
        //   ⇒ **khử trùng toàn cột** — rất tốn kém, và `union` hai `cv.*` đòi hỏi **cùng số cột, cùng thứ tự**
        //     ⇒ đổi schema `Car_VIN` là **gãy câu lệnh**.
        // 🔴 `ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN` — nối bằng `+` ⇒ **một vế NULL là cả
        //   chuỗi NULL** (như #B299). `left(cpl.ShippingDateEnd, 7)` ⇒ cột **lưu VARCHAR**.
        // ✅ RBAC **tổ hợp (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` nạp nhưng SQL không dùng.
        //   Guard ngày: `To` rỗng ⇒ `TConst.DateTimeSpecial.DateMax`.
        // 🔴 Trả **hai** bảng: `Table_NhapHang_ChiTiet` (`Tables[0]`) · `Table_NhapHang` (`Tables[1]`).

        // ===== #B308/#B309/#B310 BÁO CÁO MASTER — SHIPPING (xe CBU đang trên đường, vắt qua tháng) —
        //       `RptMaster_Shipping_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, SQL **viết thẳng trong hàm**) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `147293,147535` ≡ 150 `147298,147540` ⇒ **`7bfbc7392fa2e354561d3a1820ab4bf9`**.
        // 🔴🔴🔴 **CHÚ THÍCH KHÔNG KHỚP CODE — điều kiện thực tế RỘNG HƠN chú thích**:
        //   Chú thích nguồn: *"Là xe **đã có ngày lên tầu trong kỳ**, **chưa có ngày đến cảng trong kỳ**"*.
        //   Điều kiện thật: `and (t.ShippingMonthStart **<>** t.ShippingMonthEnd **or** t.ShippingMonthEnd is null)`
        //   ⇒ Nghĩa thật là **"tháng lên tàu KHÁC tháng cập cảng, hoặc chưa cập cảng"**.
        //   ⇒ Xe lên tàu **tháng 3** và **đã cập cảng tháng 5** (khác tháng) **VẪN được tính** — trái hẳn với
        //     *"chưa có ngày đến cảng"*. ⇒ Báo cáo thực chất là **"xe đang trên đường VẮT QUA THÁNG"**.
        //   ⚠️ Cùng lớp *"chú thích không khớp code"* đã gặp ở #B287. 📌 Port giữ **đúng điều kiện code**,
        //     ghi rõ ở `commentMismatchNote` — **không** sửa theo chú thích.
        // 🔴🔴 **`left join Mst_CarSpec` + `where mcs.AssemblyStatus = 'CBU'`** ở câu dựng bảng tạm
        //   ⇒ **`left join` BIẾN THÀNH `inner`** (luật `C0-…octogesimusnonus`) ⇒ xe thiếu spec **mất hẳn**.
        //   ✅ Câu tổng phía sau **không** lặp lại bộ lọc `AssemblyStatus` (đã lọc ở bảng tạm) — **đúng**.
        // 🔴 **`ModelName` join theo `cv.ModelCode`** — **KHÁC #B305** (cùng họ `RptMaster_*`) vốn join theo
        //   **`mcs.ModelCode`** (model của SPEC). ⇒ **Cùng một họ báo cáo, hai cách lấy `ModelName`**;
        //   không tái dùng giả định giữa các hàm.
        // ⚠️ **Câu tổng `inner join car_vin cv on t.VIN = cv.VIN` là THỪA**: `#tbl_shipping_Raw` đã chứa **`cv.*`**
        //   (toàn bộ cột `Car_VIN`) từ câu trước ⇒ nối lại chính bảng đó, thêm rủi ro nhân dòng nếu VIN trùng.
        // ⚠️ **Câu debug bị bỏ quên, KHÔNG comment**: `select null tbl_shipping_Raw, t.* from #tbl_shipping_Raw t;`
        //   ⇒ trở thành `Tables[0] = "Table_Shipping_ChiTiet"` — **hợp đồng API**, lần thứ **TƯ**
        //     (sau #B290, #B296, #B299). Cột đầu luôn `null`.
        // 🔴 `left(cpl.ShippingDateStart, 7)` / `left(cpl.ShippingDateEnd, 7)` ⇒ **hai cột ngày lưu VARCHAR**.
        //   `ColorName = mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN` ⇒ **một vế NULL là cả chuỗi NULL**.
        // ✅ RBAC **tổ hợp (1)**: `CheckHTCDirect` **ACTIVE**; `@strBUPatternOfUser` nạp nhưng SQL không dùng.
        //   Guard ngày: `To` rỗng ⇒ `TConst.DateTimeSpecial.DateMax`. Lọc kỳ **chỉ theo `ShippingDateStart`**.

        // ===== #B311/#B312/#B313 BÁO CÁO MASTER — BÁN BUÔN HTC (xe HTC đã xuất kho xuống đại lý) —
        //       `RptMaster_BanBuonHTC_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, SQL viết thẳng trong hàm)
        //       + helper `mySql_Rpt_GetClauseColumn_CarAndVINInfo_01` / `…Join…` =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `146887,147123` ≡ 150 `146892,147128` ⇒ **`5e1f237923a90a2a5721dc0f9a61e5c2`**.
        // ✅🔴 **RBAC — tổ hợp (1)+(3), và LỌC ĐÚNG NGAY BƯỚC 1**:
        //     `inner join mst_Dealer md on cdo.DealerCode = md.DealerCode`
        //     `  and (md.BUCode like @strBUPatternOfUser) **--20141031**`   ← **ACTIVE ngay ở `#tbl_Car_Car_Filter`**
        //   cộng `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**.
        //   ⚠️ **ĐỐI LẬP TRỰC TIẾP #B296** (`RptMaster_BanLe`, cùng họ, **cùng bản vá `20141031`**): ở đó dòng
        //     lọc quyền **tại bước 1 bị comment** và phải vá lại ở bước sau theo **`DLSDDealerCodeOwner`**;
        //     còn ở đây lọc ngay bước 1 theo **`cdo.DealerCode`** (đại lý **nhận lệnh xuất xe**).
        //   ⇒ **Hai báo cáo anh em, HAI ĐỊNH NGHĨA PHẠM VI QUYỀN KHÁC NHAU** (luật `C0-…nonagesimusquintus`).
        // ⚠️🔴 **HAI CÂU DEBUG, MỘT BỊ COMMENT — MỘT KHÔNG**:
        //   · `--select null tbl_Car_Car_Filter, t.* …` ⇒ **có** comment ⇒ **không** trả bảng;
        //   · `select null tbl_Car_Car_Raw, t.* from #tbl_Car_Car_Raw t;` ⇒ **KHÔNG** comment
        //     ⇒ trở thành `Tables[0] = "Table_BanBuonHTC_ChiTiet"` — **hợp đồng API**, lần thứ **NĂM**
        //       (sau #B290, #B296, #B299, #B308).
        //   ⇒ Xác nhận đúng luật `C0-sescentesimussextusdecimus`: **phải kiểm TỪNG câu**, cùng một hàm có câu
        //     comment có câu không — không suy từ câu này sang câu kia.
        // ✅ **Gộp MỘT TẦNG, đúng theo tháng** — **phản ví dụ lành mạnh** cho luật `C0-…quintusdecimus`:
        //   `left(cdod.DeliveryOutDate, 7) ColumnMonth` được tính ở **bảng tạm**, rồi câu tổng
        //   `group by … t.ColumnMonth` (**đã là tháng**) ⇒ **không** cần gộp hai tầng như #B305.
        // 🔴 **BỐN điều kiện nền**: `cc.FlagActive = '1'` · `cdod.DeliveryOutDate is not null` (*"xe đã xuất kho"*) ·
        //   `cdod.ConfirmStatus in ('A','F')` (*"lệnh xuất xe được phê duyệt trở lên và còn active"*) ·
        //   kỳ theo **`cdod.DeliveryOutDate`**.
        //   ⚠️ Tên báo cáo *"Bán buôn HTC"* nhưng **không có điều kiện nào về bán buôn** — nghiệp vụ hiểu ngầm:
        //     **HTC xuất xe xuống đại lý = bán buôn**.
        // 🔴 `Sum(t.Total)` với `Total` là cột hằng **`1 Total`** của helper `…CarAndVINInfo_01` ⇒ thực chất
        //   là **đếm xe**. Helper này còn kéo theo ~90 cột (`CT_TKHQ`, `Pmt_Guarantee`, `CT_PackingList`, …).
        // 🔴 `ColorName = (t.CVColorExtNameVN + '/' + t.CVColorIntNameVN)` ⇒ **một vế NULL là cả chuỗi NULL**.
        //   `left(cdod.DeliveryOutDate, 7)` ⇒ cột **lưu VARCHAR**.
        // 🔴 `ModelName` = **`mcm_CV.ModelName`** join theo **`cv.ModelCode`** (helper) — giống #B308,
        //   **khác #B305** (join theo `mcs.ModelCode`).

        // ===== #B314/#B315/#B316 TỒN KHO ĐẠI LÝ 01 —
        //       `RptStatistic_DealerStock01_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `161596,161769` ≡ 150 `161601,161774` ⇒ **`966a26335d3ad7387dda47b03b716de2`**.
        // ✅🔴 **RBAC — tổ hợp (3): CÓ lọc dòng, KHÔNG cổng** (`CheckHTCDirect` grep = **0 hit**, không tồn tại):
        //     `inner join Mst_Dealer md --//[mylock] **-- Must inner join to filter AbilityOfUser**`
        //     `    on cc.DealerCode = md.DealerCode **and (md.BUCode like @strBUPatternOfUser)**`
        //   ⇒ Ở đây **câu giải thích CÒN và điều kiện lọc CŨNG CÒN** — **đối lập #B124/#B245** (giải thích còn
        //     nhưng điều kiện bị comment). ⇒ **Không phải lỗ**; dữ liệu đã cắt theo phạm vi đại lý của user.
        // 🔴🔴 **`md.FlagDirect = '0'` — *"Không thống kê HTC"***: HTC là đại lý **trực tiếp** (`FlagDirect='1'`)
        //   nên bị loại khỏi báo cáo **tồn kho ĐẠI LÝ**. ⇒ Cột `FlagDirect` ở đây dùng làm **bộ lọc NGHIỆP VỤ**,
        //   không phải cột RBAC (liên quan ghi nhớ `dmssales-rbac-flagdirect-to-flaghq-remap`).
        // 🔴🔴 **BỐN trạng thái giao xe**: `cc.DeliveryStatus in ('A','A1','A2','F')`
        //   — chú thích nguồn: *"Xe đã Delivery (**bất kể đến nơi hay chưa**)"*.
        //   ⚠️ Bộ **bốn** giá trị (có `'A1'`, `'A2'`) hiếm gặp — các báo cáo khác thường chỉ `('A','F')`;
        //     rút gọn còn hai giá trị là **mất xe đang trên đường**.
        // 🔴 **`cc.SellStatus in ('P')`** — *"Xe chưa bán tới Khách hàng cuối"* ⇒ đây chính là định nghĩa
        //   **TỒN KHO đại lý**: đã nhận từ HTC nhưng chưa bán lẻ.
        // 🔴🔴 **`Mst_CarSpec` join theo `cc.SpecCode`** (spec của **`Car_Car`**) — **KHÁC** #B305/#B308/#B311
        //   (đều join theo **`cv.ActualSpec`**). ⇒ **Cùng hệ, hai nguồn spec khác nhau**; port nhầm cột ⇒ sai
        //   mô tả xe và sai nhóm gộp.
        // 🔴 **Gộp theo 11 CỘT**: `DealerCode` + `ModelCode/ModelName` + `SpecCode/SpecDescription/OCNCode`
        //   + `ColorCode/ColorExtName/ColorExtNameVN/ColorIntName/ColorIntNameVN`, đếm `Count(0) CountCar`.
        //   ⚠️ `Count(0)` đếm **DÒNG SAU JOIN**: `left join Mst_CarColor` khớp `(ModelCode, ColorCode)` — nếu
        //     master màu có **bản ghi trùng cặp đó** thì **đếm nhân lên**.
        // 🔴 Trả **MỘT** bảng: `Tables[0] = "RptStatistic_DealerStock01"` — **không** có câu debug bị bỏ quên
        //   (khác #B290/#B296/#B299/#B308/#B311).

        // ===== #B317/#B318/#B319 TỒN KHO ĐẠI LÝ 11 (đầu kỳ → phát sinh → cuối kỳ, có CHECKSUM) —
        //       `RptStatistic_DealerStock11_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`, **632 dòng**)
        //       + helper `mySql_GetClauseColumn_RatioDebtPolicy_V20_*` (`BizHTC.Common.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `161770,162401` ≡ 150 `161775,162406` ⇒ **`ceb3faabb918690ca32e0975158579b4`**.
        // 🔴 Hàm ghép **BỐN khối SQL**: `_Open` (đầu kỳ) · `_Happen` (phát sinh trong kỳ) · `_Close` (cuối kỳ)
        //   · `_RptSummary` (gộp khung theo `DealerCode + ModelCode` bằng chuỗi `union`).
        // 🔴🔴🔴 **TÁI HIỆN TRẠNG THÁI TẠI THỜI ĐIỂM (point-in-time)**:
        //     `and (cc.FlagActive = '1' **or cc.CarCancelDate >= @strTMonth**)`
        //       — *"chỉ lấy xe Active **hoặc xe bị HUỶ SAU đầu kỳ**"* ⇒ xe huỷ sau mốc thì **tại mốc vẫn còn**;
        //     `and (cc.CreatedDate < @strTMonth)` — chỉ xe **tạo trước** đầu kỳ;
        //     `and (cdo.ApprovedDate2 < @strTMonth)` — duyệt lệnh xuất xe **cấp 2** trước đầu kỳ.
        //   ⇒ Bỏ vế `or CarCancelDate >= @…` là **mất toàn bộ xe đã huỷ sau kỳ** ⇒ đầu kỳ **thiếu xe**.
        // 🔴🔴🔴 **CÔNG THỨC TỶ LỆ PHẢI THU THEO CHÍNH SÁCH — MA TRẬN 5 NHÁNH + MẶC ĐỊNH 100%**
        //   (`mySql_GetClauseColumn_RatioDebtPolicy_V20_CoreCondition`):
        //     `SOType='U'`                                → `msp.SOU_P01`
        //     `SOType='P'` & **đã giao** & `CBU`          → `msp.SOP_P01`
        //     `SOType='P'` & **đã giao** & `CKD`          → `msp.SOP_P02`
        //     `SOType='P'` & **chưa giao** & `CBU`        → `msp.SOP_P11`
        //     `SOType='P'` & **chưa giao** & `CKD`        → `msp.SOP_P12`
        //     `else` → **`100.0000`**  … rồi **`/ 100.00`**
        //   ⇒ Không tra được chính sách thì **phải thu 100% giá xe**. `DealerDebt_Policy = UnitPriceActual × tỷ lệ`.
        // 🔴🔴🔴 **TÁC GIẢ TỰ GHI NHẬN BÁO CÁO SAI VỚI KỲ QUÁ KHỨ**:
        //   `//// Giải thuật này chỉ trả về giá trị **Chính xác khi Ngày thống kê được tính tới ToDay()**,`
        //   `//// còn **thống kê quá khứ thì chỉ Tương đối Hợp lý**.`
        //   Lý do: cờ *"đã giao"* dùng `DefaultCondition("")` ⇒ đếm `Car_DeliveryOrderDetail` **không giới hạn
        //   thời gian** ⇒ khi chạy kỳ quá khứ, cờ lấy **trạng thái HIỆN TẠI**, không phải trạng thái tại kỳ đó.
        //   📌 **KHÔNG tự vá**; port trả cờ `pastPeriodApproximate` khi `tMonth` < tháng hiện tại.
        // 🔴🔴 **BỘ LỌC TIỀN CHẶT NHẤT đã gặp**: `pmp.PaymentStatus in (**'F'**)` — *"chỉ xét TIỀN NỔI TRÊN TÀI
        //   KHOẢN"* (các báo cáo khác dùng `('A','F')`), và mốc là **`pmp.ConfirmDate`** (ngày xác nhận tiền về),
        //   **không** phải `PaymentEndDate` như #B125/#B278.
        // 🔴🔴 **CỘT CHECKSUM TỰ KIỂM** (hiếm gặp — báo cáo tự đối soát):
        //     `Count_Close_BalanceDiff = Open_DlvDone_NotDeal + Happen_DlvDone − Happen_Retrieve`
        //     `                          − Happen_Deal − Close_DlvDone_NotDeal`
        //   ⇒ **phải bằng 0** nếu số liệu nhất quán; khác 0 là dấu hiệu lệch dữ liệu.
        // ⚠️ **`null Count_Happen_Requirement`** — cột *"Cam kết tiêu thụ"* **luôn NULL**, chưa cài đặt ở nguồn.
        // ✅ RBAC **tổ hợp (3)**: `BUCode like @strBUPatternOfUser` **ACTIVE ở MỌI khối** (kèm chú thích
        //   *"Must inner join to filter AbilityOfUser"* còn nguyên); `CheckHTCDirect` không có.
        //   Và `md.FlagDirect = '0'` (*"không thống kê HTC"*) lặp ở **mọi** khối — như #B314.

        // ===== #B320/#B321/#B322 TỒN KHO TẠI HTC (xe đã map VIN, chưa xuất kho) —
        //       `RptStockInHTC_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `158629,158786` ≡ 150 `158634,158791` ⇒ **`4d42d9576bfcd683d8cb68ac7f033f73`**.
        // 🔴🔴🔴 **BUG TIỀM ẨN — `NOT IN (subquery)` TRÊN CỘT CÓ THỂ NULL**:
        //     `AND cc.CarId **NOT IN** ( SELECT cdod.CarId FROM Car_DeliveryOrderDetail cdod`
        //     `                          WHERE cdod.DeliveryOutDate IS NOT NULL )`
        //   ⇒ Trong SQL, nếu subquery trả về **BẤT KỲ một `NULL`** ở `cdod.CarId` thì `NOT IN` cho **UNKNOWN
        //     với MỌI dòng** ⇒ **báo cáo RỖNG HOÀN TOÀN**, không báo lỗi gì.
        //   ⚠️ Subquery **không** có `WHERE cdod.CarId IS NOT NULL`, mà `Car_DeliveryOrderDetail.CarId` **là
        //     cột nullable** (đã ghi ở #175). 📌 **KHÔNG tự vá**; port dùng phép trừ tập **an toàn** và trả
        //     `deliveredCarIdNullCount` — nếu > 0 thì **bản gốc sẽ trả rỗng**.
        // 🔴🔴 **MÃ ĐẠI LÝ `'HTC'` NƯỚNG CỨNG TRONG SQL**: `AND cc.DealerCode = **'HTC'**`
        //   (chú thích `-- Start add by ThangPV 2012/03/20 to filter by HTC`).
        //   ⚠️ **Khác mọi hàm anh em**: các báo cáo khác nạp `@strHTCDealerCode` = `TConst.HTCConst.HTCDealerCode`
        //     rồi mới dùng; ở đây **viết thẳng chuỗi**. Đổi mã HTC ⇒ phải sửa **cả hằng lẫn chuỗi nướng này**.
        // 🔴 **Điều kiện đổi ngày 2011/10/18 — port DÒNG ACTIVE**: dòng cũ `WHERE cdod.DeliveryStartDate IS NOT
        //   NULL` **nằm NGAY TRONG câu chú thích mở đầu** (`-- Start Comment by ThangPV 2011/10/18 WHERE
        //   cdod.DeliveryStartDate IS NOT NULL`), dòng **đang chạy** là `WHERE cdod.**DeliveryOutDate** IS NOT NULL`.
        //   ⇒ Dòng cũ **không** ở dạng `--` riêng mà **trộn trong dòng đánh dấu** — dễ đọc nhầm là còn hiệu lực.
        // ✅ **RBAC — tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**; dòng nạp
        //   `@strBUPatternOfUser` **bị comment cả dòng** (`//alParamsCoupleSql.AddRange(…)`) ⇒ tham số **không
        //   được nạp**. Hợp lý vì báo cáo chỉ về **kho HTC**, không có phạm vi đại lý để cắt.
        // ⚠️ **KHÔNG có `--//[mylock]` ở BẤT KỲ bảng nào** (grep = **0 hit** trong toàn hàm) — khác hẳn mọi hàm
        //   khác trong file ⇒ công cụ quét/thay rowlock **bỏ qua hàm này**
        //   (xem ghi nhớ `dmssales-mylock-marker-only-on-tables`).
        // 🔴 **KHÔNG có bộ lọc thời gian nào** ⇒ đây là **tồn kho HTC TẠI THỜI ĐIỂM CHẠY**, không phải theo kỳ.
        // 🔴 Gộp theo **BA cột** `(ModelCode, ColorCode, SpecCode)`, `COUNT(cc.CarId) Total`.
        //   Điều kiện nền: `cc.VIN IS NOT NULL` (**đã map VIN**) — **không** kiểm `FlagActive`.

        // ===== #B323/#B324/#B325 TRA CỨU TỔNG QUÁT XE (32 bộ lọc động) —
        //       `RptCarCarGetStatistic_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `146384,146706` ≡ 150 `146389,146711` ⇒ **`4a9d660f55400b92f9be566f83e34c90`**.
        // 🔴🔴🔴 **LỖ RBAC — CA 30, VÀ LÀ CA NẶNG NHẤT ĐÃ GẶP**:
        //   `@strBUPatternOfUser` = **1 hit** (chỉ dòng nạp, không SQL nào dùng);
        //   `myCommon_CheckHTCDirect` = **0 hit** (**không tồn tại**, không cả bị comment).
        //   ⇒ Tổ hợp **(2) không cổng + không lọc** = **lỗ thật**. Nặng nhất vì hàm trả **`select cc.*`**
        //     — **toàn bộ cột `Car_Car` của MỌI xe trong hệ** ⇒ bất kỳ user nào cũng đọc được **cả đội xe**,
        //     kèm giá (`UnitPriceActual`), đại lý, trạng thái thanh toán… **KHÔNG tự vá.**
        // 🔴🔴 **32 BỘ LỌC ĐỘNG** qua `Utils.CUtils.BuildClause("and", "<cột>", <list>, "@p", ref params)`:
        //   **17 cột `Car_Car`** (`CarId`, `SpecCode`, `ModelCode`, `ColorCode`, `DealerCode`, `WorkOrderNoTemp`,
        //   `PaymentStatus`, `DeliveryStatus`, `FlagAllowChangeVIN`, `FlagActive`, `CreatedDate`, `CreatedBy`,
        //   `VIN`, `MapVINDate`, `MapVINBy`, `CarCancelType`, `CarCancelDate`, `CarCancelBy`)
        //   + **15 cột `Car_VIN`** (`VINListNo`, `ProductionMonth`, `WorkOrderNo`, `HMCOrderNo`, `HMCUnitOrderNo`,
        //   `EngineNo`, `KeyNo`, `PackingListNo`, `StorageCodeInit`, `StorageCodeCurrent`, `StoreDate`,
        //   `CQStartDate`, `CQEndDate`, `CustomsClearanceDate`, `CODate`, `DocumentsStatus`).
        //   ✅ **TẤT CẢ đều là tham số runtime `@p`** — **không** nướng vào literal ⇒ **không có bề mặt injection**
        //     (đối lập #B284/#B290 nướng toàn bộ). Đây là hàm **tra cứu tổng quát**, không phải báo cáo cố định.
        // 🔴🔴 **`left join Car_VIN` BIẾN THÀNH `inner` TUỲ THEO ĐẦU VÀO — biến thể ĐỘNG**:
        //   Câu dựng dùng `left join Car_VIN cv`, nhưng **15 bộ lọc trên `cv.*` được chèn vào `where`**.
        //   ⇒ Người dùng **không** truyền bộ lọc `cv` nào ⇒ `left join` giữ nguyên (xe **chưa map VIN** vẫn ra);
        //     **truyền bất kỳ một** bộ lọc `cv` ⇒ mệnh đề ở `where` so cột bảng phải ⇒ **`left`→`inner`**
        //     ⇒ **xe chưa map VIN biến mất**. ⚠️ Khác mọi ca trước (luật `C0-…octogesimusnonus`) vốn **cố định**;
        //     ở đây phụ thuộc **tham số runtime** ⇒ cùng một endpoint cho **hai tập kết quả khác bản chất**.
        //   📌 Port giữ đúng và trả cờ `carVinFilterApplied` để người dùng biết mình vừa đổi ngữ nghĩa phép nối.
        // 🔴 **`select cc.*`** ⇒ trả **toàn bộ cột `Car_Car`**; thêm/bớt cột ở bảng nguồn là **đổi hợp đồng API**.
        // 🔴 Trả **MỘT** bảng; **không** có bộ lọc quyền, **không** có phân trang, **không** giới hạn số dòng.

        // ===== #B326/#B327/#B328 PIVOT KẾ HOẠCH ↔ THỰC TẾ VẬN CHUYỂN —
        //       `Rpt_PivotTransPlan_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `162402,162706` ≡ 150 `162407,162711` ⇒ **`12082eeb59ee0868e805f398f82e651c`**.
        // ⚠️ Cửa WS bọc bằng **`TERP.Utils.CUtils.MyDSEncode(...)`** (khác mọi hàm khác dùng `WSReturn`)
        //   ⇒ kết quả bị **mã hoá** trước khi trả về client.
        // 🔴🔴🔴 **BỘ LỌC QUYỀN BỊ THAY BẰNG MẪU NƯỚNG CỨNG `'HTC%'` — VÀ ĐẶT SAI CHỖ NÊN VÔ TÁC DỤNG**:
        //     `LEFT JOIN Mst_Dealer md ON stp.DealerCode = md.DealerCode **and (md.BUCode like 'HTC%')**`
        //   (giống hệt ở **cả hai** nhánh `#tbl_KH` và `#tbl_TT`), trong khi **`@strBUPatternOfUser` được NẠP
        //   nhưng KHÔNG dùng** (grep = 1 hit).
        //   ⇒ **Hai sai một lúc**: (a) phạm vi **đóng băng** theo mẫu `'HTC%'` thay vì theo **quyền user**
        //     ⇒ mọi user thấy **cùng một tập**; (b) điều kiện nằm trong **`ON` của `LEFT JOIN`** nên
        //     **KHÔNG LOẠI DÒNG NÀO** — đại lý không khớp `'HTC%'` vẫn ra, chỉ **trống tên đại lý**
        //     ⇒ bộ lọc **thực chất không lọc gì cả** (khuôn `C0-…octogesimusnonus`, chiều ngược lại).
        //   ✅ `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE** ⇒ vẫn có **cổng**, nên không phải lỗ hở toàn phần.
        //   📌 **KHÔNG tự vá**; port giữ đúng (không loại dòng) và trả cờ `buPatternHardcodedNotUserScoped`.
        // 🔴🔴🔴 **TOÀN BỘ GUARD NGÀY VÀ THAM SỐ NGÀY BỊ COMMENT (~35 dòng)**:
        //   `strFrom`/`strTo`, `strDeliveryDateFrom/To`, `strCreatedDateFrom/To`, **hai khối `throw`**
        //   (`Rpt_PivotTransPlan_InvalidInputDlvStartDate`, `…_InvalidInputTPExpectedDate`) và **bốn** dòng
        //   `alParamsCoupleSql.AddRange(…)` — **tất cả đều nằm trong `//`**.
        //   ⇒ **Báo cáo KHÔNG lọc theo ngày**; hai mã lỗi kia **không bao giờ được ném**.
        //   ⚠️ Cùng lớp #B287 (bốn tham số ngày bị comment ở `where`), nhưng ở đây bị comment **ngay từ tầng C#**.
        // 🔴 `@HTCDealerCode` nạp vào params nhưng SQL **không dùng** ⇒ **tham số mồ côi** (lần thứ N).
        // 🔴🔴 **HAI NHÁNH `union` KHÔNG THỂ TRÙNG NHAU** vì có cột phân biệt `Flag_chungchung` = `'KH'` / `'TT'`
        //   ⇒ dùng **`union`** (khử trùng) thay vì `union all` là **tốn kém vô ích**. Hai nhánh phải **cùng 15 cột,
        //   cùng thứ tự** — thêm/bớt một cột ở một nhánh là **gãy câu lệnh**.
        // 🔴🔴 **HAI NGUỒN `ModelCode` KHÁC NHAU GIỮA HAI NHÁNH**: nhánh **KH** lấy `stp.ModelCode`
        //   (từ **kế hoạch**); nhánh **TT** lấy `mcm.ModelCode` (từ `Mst_CarModel` nối qua **`cv.ModelCode`**)
        //   ⇒ nếu kế hoạch ghi model khác model thực của VIN thì **hai nhánh không khớp nhau**.
        // 🔴 **`ISNULL(stp.VIN, stp.VINPlan) AS VIN`** — nhánh kế hoạch: VIN **thực tế** nếu đã gán, chưa gán thì
        //   lấy **VIN dự kiến** ⇒ cột `VIN` của nhánh KH **không đảm bảo là VIN thật**.
        // 🔴 **Nối chuỗi `ProvinceName + ' - ' + DistrictName`** (hai cột `TinhGiao_HuyenGiao`,
        //   `TinhNhan_HuyenNhan`, ở **cả hai** nhánh) ⇒ **một vế NULL là CẢ CHUỖI NULL** — lần thứ **tư** trong hệ.
        // 🔴 Nhánh TT lọc thêm `sdm.FDlvMnStatus not in ('R','C')` **và** `sdm.TDlvMnStatus not in ('R','C')`
        //   (`--20141030`) — **hai** trục trạng thái, cả hai đều phải khác R/C. Cột hằng **`1.0 TOTAL`** cho pivot.

        // #5764 XÁC NHẬN: hàm nay CHÍNH LA twin cua FrmSalesReport (UNG_VIEN#4 cu — tung bi ket luan "chua port").
        // Trace: FrmSalesReportByDealer/ByModel -> ReportService.ReportSalesMonthlyByDealer(groupBy="DealerCode")
        // / ByModel(groupBy="CVModelCode") -> CUNG mot WS RptStatistic_HTCStockOut02 nay. Route Mini da san
        // (GET /api/reports/htc-stockout02?groupByList=DealerCode|CVModelCode) tra dung pivot Day01..Day31 +
        // Total theo tung gia tri groupBy — da verify round-trip SQLite that (2 dai ly/model, 2 ngay khac nhau,
        // dem dung tung ngay). KET LUAN CU "FrmSalesReport chua port" (UNG_VIEN#4) da STALE — #B329 lam viec nay
        // SAU do, khong ai cap nhat lai ket luan cu. FrmSalesReport COI NHU DA XONG, khong con la gap.
        // ===== #B329/#B330/#B331 XE HTC XUẤT KHO — PIVOT THEO NGÀY TRONG THÁNG (Day01…Day31) —
        //       `RptStatistic_HTCStockOut02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   laptop `158787,159060` ≡ 150 `158792,159065` ⇒ **`f91e808e7237615f6ddf29389e1f12e7`**.
        // ✅🔴 **`GROUP BY` ĐỘNG DO NGƯỜI DÙNG CHỌN — nhưng CÓ WHITELIST (cách làm ĐÚNG)**:
        //     `string[] arrstrColumnGroupBy = { "DealerCode", "CCModelCode", "CCSpecCode", "CCColorCode",`
        //     `                                 "CVModelCode", "CVSpecCode", "CVColorCode" };`
        //     `foreach (…) if (strGroupByList.Contains(strScan.ToUpper())) zzzzClauseColumn_GroupBy += …`
        //   ⇒ Cột gộp **chỉ lấy từ danh sách trắng 7 cột**, không ghép trực tiếp chuỗi người dùng
        //     ⇒ **KHÔNG có bề mặt injection** dù đây là `group by` động. **Điểm sáng** — đối lập #B284/#B290.
        //   ✅ Rỗng ⇒ ném **`RptStatistic_HTCStockOut02_InvalidGroupByList`** (guard thật, không im lặng).
        //   ⚠️ Nhưng dùng `strGroupByList.**Contains**(…)` là **so chuỗi con**, không phải so phần tử danh sách —
        //     an toàn ở đây chỉ vì **không cột nào là chuỗi con của cột khác**; thêm một cột mới trùng tiền tố là
        //     sẽ chọn nhầm. Ghi lại như **rủi ro tiềm ẩn**.
        // 🔴🔴🔴 **PIVOT 31 CỘT NGÀY DÙNG `Day(<ngày>)` — KHÔNG CÓ THÁNG/NĂM ⇒ CỘNG DỒN CÂM GIỮA CÁC THÁNG**:
        //     `Day(cdod.DeliveryOutDate) DeliveryDay` rồi 31 cột
        //     `(case when t.DeliveryDay = NN then 1 else 0 end) DayNN`.
        //   ⇒ Nếu bộ lọc `strCDODDeliveryOutDateConditionList` **không giới hạn đúng MỘT tháng**, thì ngày 05 của
        //     **tháng 3** và ngày 05 của **tháng 4** cùng rơi vào cột `Day05` ⇒ **số bị cộng dồn, không có dấu
        //     hiệu nào**. Bộ lọc ngày là **tuỳ chọn** (`BuildClause`), nên rủi ro này là **thực**.
        //   📌 **KHÔNG tự vá**; port trả `monthsInScope` — nếu > 1 thì cảnh báo `pivotMergesMultipleMonths`.
        // ⚠️ **HAI câu debug bị bỏ quên, KHÔNG comment** (`tbl_Car_Car_Filter` và `tbl_Car_Car_Raw`)
        //   ⇒ chiếm `Tables[0]` và `Tables[1]` — **hợp đồng API**, lần thứ **SÁU**
        //     (sau #B290, #B296, #B299, #B308, #B311). Đây là lần đầu **hai câu trong CÙNG một hàm** đều sống.
        // 🔴 **BA điều kiện nền**: `cc.FlagActive = '1'` · `cdod.DeliveryOutDate is not null` (*"xe đã xuất kho"*)
        //   · `cdod.ConfirmStatus in ('A','F')` (*"lệnh xuất xe được phê duyệt trở lên và còn active"*).
        //   Bộ lọc ngày đi qua `BuildClause(… "@p" …)` ⇒ **tham số runtime** (an toàn).
        // ✅ RBAC **tổ hợp (1)**: `myCommon_CheckHTCDirect(…, Flag.Active)` **ACTIVE**; `@strBUPatternOfUser`
        //   nạp nhưng SQL **không dùng** (1 hit) ⇒ có cổng ⇒ không phải lỗ.
        // 🔴 `@strHTCDealerCode` / `@strHTCDealerName` nạp nhưng SQL không dùng ⇒ **hai tham số mồ côi**
        //   (và lại lặp lỗi `"…Name"` **nhận** `HTCDealerCode` — lần thứ **tư**, sau #B269/#B284/#B290).

        // ===== #B332/#B333/#B334 BÁO CÁO GỬI HÃNG HMC — `RptHMCReport_WH_New20210111`
        //       (+ twin `RptHMCReport_V2_WH`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   V1 laptop `158286,158489` ≡ 150 `158291,158494` ⇒ **`3d14dc6d4961496724e3137ab9880441`**
        //   V2 laptop `158490,158628` ≡ 150 `158495,158633` ⇒ **`d833cb15ec22124fadf347e41654d622`**
        // 🔴🔴🔴 **HAI TWIN CÙNG TÊN BÁO CÁO NHƯNG **KIẾN TRÚC NGƯỢC NHAU** — cả hai đều SỐNG**
        //   (WS64 `:73870` → V1, `:73947` → V2):
        //   · **V1** `RptHMCReport_WH_New20210111`: **ĐỌC THẲNG bảng `HMC_Report`** (dữ liệu **đã chốt**, đã ghi
        //     sẵn khi phát sinh nghiệp vụ) với **10 bộ lọc động**, rồi bổ sung `AssemblyStatus`.
        //   · **V2** `RptHMCReport_V2_WH`: **TÍNH LẠI TỪ ĐẦU** qua `Car_DeliveryOrder` → `Dls_DealDetail` →
        //     `Dls_Deal` (đúng khuôn `#tbl_F1`/`#tbl_Info1` của `RptMaster_BanLe` #B296).
        //   ⇒ **Cùng một tên báo cáo, một bên đọc số ĐÃ CHỐT, một bên TÍNH LẠI** ⇒ **hai bản có thể ra số khác
        //     nhau** khi dữ liệu gốc thay đổi sau lúc chốt. 📌 Ghi lại; **không** tự hợp nhất.
        // 🔴🔴 **`cc.RootSpec` — NGUỒN SPEC THỨ BA của hệ**:
        //     `left join Mst_CarSpec mcs on **cc.RootSpec** = mcs.SpecCode`
        //   ⇒ Sau `cc.SpecCode` (#B314) và `cv.ActualSpec` (#B305/#B308/#B311), đây là **cột spec thứ ba** dùng
        //     để tra `Mst_CarSpec`. Lấy nhầm cột ⇒ **sai `AssemblyStatus`** (CBU/CKD) ⇒ sai phân loại gửi hãng.
        // 🔴 **10 bộ lọc động** trên `HMC_Report` qua `BuildClause(… "@p" …)` — **tham số runtime**, an toàn:
        //   `AutoId`, `DealerCode`, `DealNo`, `CarId`, `VIN`, `DeliveryType`, `SalesType`, `PerformDate`,
        //   `CreatedDate`, `CreatedBy`.
        // 🔴🔴 **LỖ RBAC — CA 31**: `myCommon_CheckHTCDirect` = **0 hit** (**không tồn tại**) và dòng nạp
        //   `@strBUPatternOfUser` **bị comment cả dòng** (`//alParamsCoupleSql.AddRange(…)`)
        //   ⇒ tổ hợp **(2) không cổng + không lọc** = **lỗ thật**. Nặng vì hàm trả **`hmcrpt.*`** — toàn bộ bản
        //     ghi gửi hãng của **mọi đại lý**. **KHÔNG tự vá.**
        // 🔴 `order by mcs.AssemblyStatus asc` đặt ở **câu TRẢ KẾT QUẢ** (không phải `select … into`)
        //   ⇒ **có hiệu lực thật** — khác #B245/#B299 nơi `order by` nằm trong `select … into` (vô nghĩa).
        //   ⇒ Thứ tự trả về là **CBU trước CKD** (theo alphabet), và **dòng thiếu spec (NULL) đứng ĐẦU**.
        // 🔴 Trả **MỘT** bảng `Tables[0] = "HMC_Report"` (`hmcrpt.*` + `AssemblyStatus`).

        // ===== #B335/#B336/#B337 TỔNG HỢP XE 02 (có phân trang, 21 bộ lọc) —
        //       `RptCarCarGetSummary02_WH_New20181119` (`DataWH/Biz.HTC.WH.cs`)
        //       + builder `RptSQLQuery.mySql_RptCarCarGetSummary02_WH()` (**405 dòng**) =====
        // **3B khớp cả 2 máy**: cửa laptop `158043,158285` ≡ 150 `158048,158290`
        //   ⇒ **`bdc20847f600c83f67f92ac5ad96eec0`**; builder `RptSQLQuery.cs 33618,34022` **trùng vị trí**
        //   cả hai máy ⇒ **`57a845ae1d73b7710d81382573b00c78`**.
        // ✅🔴 **RBAC — BIẾN THỂ MỚI: HAI TẦNG LỌC, HAI CỘT KHÁC NHAU**:
        //   · **Tầng 1** (`#tbl_Car_Car_Filter_Temp`, chọn XE):
        //     `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //     ⇒ lọc theo **PHẠM VI BU** của user.
        //   · **Tầng 2** (subquery lấy thông tin GIAO DỊCH bán lẻ):
        //     `and dlsd.DealerCode = **@strDealerCode**`, với `@strDealerCode = drAbilityOfUser["**DealerCode**"]`
        //     ⇒ lọc **đúng MỘT đại lý của chính user**.
        //   ⇒ **Lần đầu thấy `drAbilityOfUser["DealerCode"]`** (mọi ca trước chỉ dùng `["BUPattern"]`).
        //   ⚠️ **Hệ quả**: user **HTC** (không thuộc đại lý nào ⇒ `DealerCode` rỗng) vẫn thấy **xe**, nhưng
        //     subquery deal khớp `= ''` ⇒ **mọi cột `DLSD*` (số giao dịch, khách hàng, ngày bán) đều NULL**.
        //     Nhìn tưởng "xe chưa bán", thực ra là **thiếu quyền ở tầng hai**. 📌 Port trả `dealScopeDealerCode`.
        //   `myCommon_CheckHTCDirect` = **0 hit** ⇒ **không cổng**, nhưng **CÓ lọc (hai tầng)** ⇒ **tổ hợp (3)**,
        //   không phải lỗ.
        // ✅ **PHÂN TRANG ĐÚNG KHUÔN — phản ví dụ lành mạnh cho #B266**:
        //     `Row_Number() over (order by cc.CarId **desc**) MyRowIdx` · `Count(0) MyCount` **trước** khi cắt trang ·
        //     `@MyRowIdx_Start = **start + 1**` (*"C# based from 0 but SqlIdx based from 1"*) ·
        //     `@MyRowIdx_End = **start + count**` ⇒ cửa sổ `[start+1 … start+count]` **đúng**, khác hẳn #B266
        //     (cận trên dùng nhầm `@nResultRecordCount`).
        // 🔴 **21 bộ lọc động** qua `BuildClause(… "@p" …)` — **tham số runtime**, an toàn. Nhiều hơn #B323 **ba**
        //   cột: `SellStatus`, `SellDate`, `SellBy` (trục **bán tới khách cuối**).
        // 🔴 **Hằng nghiệp vụ nạp sẵn**: `@nDayT = TConst.HTCConst.**HTC_DiscountPolicy_MaxDeclare_WorkingDays**`
        //   (số **ngày làm việc** tối đa để khai báo chính sách chiết khấu) + helper
        //   `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` ⇒ mốc "ngày làm việc thứ N" tính từ `Mst_Calendar`;
        //   `@strMCALDate_From = TConst.DateTimeSpecial.DateMin`.
        // 🔴 `zzzzClauseSelect_PaymentDetailWithDiscount_01` — tầng tiền **kèm chiết khấu**, dùng chung với các
        //   báo cáo thanh toán khác. 📌 **NỢ**: chưa port ⇒ các cột tiền/chiết khấu trả `null`.
        // 🔴 Trục giao dịch lọc `dlsdd.DeliveryStatus in ('P','A','F')` — **ba** trạng thái (kể cả `'P'` chưa giao),
        //   khác #B290 (`('A','F')`).

        // ===== #B338/#B339/#B340 BÁO CÁO CÔNG NỢ 02 — `RptDebitReport02_WH_New20260514`
        //       (+ bẫy **BỐN** biến thể cùng tên, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset lệch 5 dòng**:
        //   bản `_New20260514` laptop `160517,160763` ≡ 150 `160522,160768` ⇒ **`6d9d09078f24ddb3d7584091f89fb5f2`**
        //   overload A `_New20181119` laptop `159270,159802` ≡ 150 `159275,159807` ⇒ **`642d9075ca6c87ce1727bfc32329f472`**
        // 🔴🔴🔴 **BỐN BIẾN THỂ CÙNG TÊN — TRONG ĐÓ HAI CÁI TRÙNG TÊN HOÀN TOÀN (OVERLOAD)**:
        //   · `_WH_New20181119` @**159270** — tham số kiểu **`…ConditionList`** (4 cột) ⇒ **SỐNG**
        //     (WS64 `:74321` `RptDebitReport02_WH` gọi đúng bộ tham số này);
        //   · `_WH_New20181119` @**159803** — **CÙNG TÊN**, tham số kiểu **`…From`/`…To`** rời, **thêm**
        //     `strCCCarCancelDateTo`, và mốc giao xe là **`CDOApprovedDate2`** thay vì `CDODDeliveryStartDate`
        //     ⇒ **KHÔNG cửa WS nào gọi ⇒ CHẾT**;
        //   · `_WH_New20260514` @**160517** ⇒ **SỐNG** (WS64 `:74412` `RptDebitReport02New_WH`, kèm chú thích
        //     `//RptDebitReport02_WH_New20191123(` — **tên cũ bị thay tại chỗ**);
        //   · `_WH_New20210521` @**160764** — chỉ được **tham chiếu trong chú thích** của bản 20260514.
        //   ⚠️ **Grep tên ra 2 hit cho cùng một tên**, và **`md5_3b.sh` khớp TIỀN TỐ sẽ lấy cái ĐẦU** — may mắn
        //     cái đầu là bản sống, nhưng đây là **bẫy thật**: phải phân biệt overload bằng **DANH SÁCH THAM SỐ**,
        //     không phải bằng tên. Bổ sung cho luật `C0-…vicesimusseptimus` (md5_3b khớp tiền tố).
        // 🔴🔴🔴 **CÙNG MỘT HELPER TỶ LỆ ĐƯỢC GỌI VỚI HAI HẰNG NGƯỢC NHAU TRONG CÙNG HÀM**:
        //     `mySql_RptDebitReport_RptDlv()` + `RatioDebtPolicy_V20_CoreCondition(**"1"**)` — nhánh **GIAO XE**,
        //        cờ *đã giao* **cố định = 1** ⇒ luôn dùng `msp.SOP_P01` (CBU) / `SOP_P02` (CKD);
        //     `mySql_RptDebitReport_RptOrd()` + `RatioDebtPolicy_V20_CoreCondition(**"0"**)` — nhánh **ĐƠN HÀNG**,
        //        cờ *đã giao* **cố định = 0** ⇒ luôn dùng `msp.SOP_P11` (CBU) / `SOP_P12` (CKD).
        //   ⇒ Khác #B317 (cờ **tính động** bằng subquery đếm `Car_DeliveryOrderDetail`): ở đây **đóng cứng theo
        //     nhánh**, nên **cùng một xe** có thể được áp **hai tỷ lệ khác nhau** ở hai bảng kết quả.
        // 🔴🔴 **BỐN BUILDER GHÉP THÀNH MỘT LỆNH** ⇒ **BỐN bảng kết quả**:
        //   `RptDebitReport_RptInvoice` (hoá đơn) · `RptDebitReport_RptDlv` (giao xe) ·
        //   `RptDebitReport_RptOrd` (đơn hàng) · `RptDebitReport` (tổng hợp).
        // 🔴 **Tầng tiền dùng `'F'` cho CẢ HAI nhánh**:
        //   `mySql_GetClauseSelect_CachingForPaymentTotal(#RptInvoice_Car_Car_Filter_01, …, **"'F'"**)` và
        //   `(#RptDlv_Car_Car_Filter, …, **"'F'"**)` ⇒ **chỉ tiền đã NỔI trên tài khoản** (như #B317, khác #B125).
        // 🔴 **Hai cờ pháp nhân**: `strFlagTCG` (`string.Format("{0}", …).Trim()`) và `strFlagIsHTC`
        //   (`StandardizeParam`) — **hai cách chuẩn hoá KHÁC NHAU cho hai cờ cạnh nhau**.
        // 🔴 Bộ lọc đại lý dựng **HAI lần** cho **hai alias**: `BuildClause("and", "**md**.DealerCode", …)` và
        //   `BuildClause("and", "**t**.DealerCode", …)` — cùng một danh sách đầu vào, chèn vào hai câu khác nhau.
        // ⚠️ `Thread.Sleep(4000)` trên đường thành công — **KHÔNG port**.
        // 📌 **NỢ**: bốn builder (`mySql_RptDebitReport_RptInvoice/RptDlv/RptOrd/RptDebitReport`) và
        //   `Mst_SalesPolicy` chưa có trong MiniHTC ⇒ endpoint trả **khung bốn bảng** + **tỷ lệ mặc định 100%**
        //   (đúng nhánh `else` của ma trận), **không bịa số công nợ**.
        app.MapGet("/api/reports/debit-report02", async (
            AppDbContext db, ITenantContext t,
            DateTime? invoiceDateFrom, DateTime? invoiceDateTo,
            DateTime? approvedDate2From, DateTime? approvedDate2To,
            DateTime? createdDateFrom, DateTime? createdDateTo, DateTime? carCancelDateTo,
            DateTime? paymentEndDateFrom, DateTime? paymentEndDateTo,
            string? dealerCode, string? flagTCG, string? flagIsHTC) =>
        {
            // 🔴 Hai cờ pháp nhân, HAI cách chuẩn hoá khác nhau ở nguồn.
            var fTCG = (flagTCG ?? "").Trim();                       // string.Format("{0}", …).Trim()
            var fIsHTC = (flagIsHTC ?? "").Trim();                   // StandardizeParam

            var dealersQ = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealersQ = dealersQ.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant());
            var dealersList = await dealersQ.AsNoTracking().ToListAsync();
            var dealers = dealersList.GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var dealerCodes = dealers.Keys.ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SpecCode, s => s.AssemblyStatus ?? "");
            var sos = await db.SalesOrders.Where(s => s.OrgId == t.OrgId).ToDictionaryAsync(s => s.SoCode, s => s.OrderType ?? "");

            // Cờ bảo lãnh (Pmt_GuaranteeDetail / BankGuaranteeDtl)
            var guaranteedCarIds = (await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && (g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F") && g.CarId != null)
                .Select(g => g.CarId!)
                .ToListAsync()).ToHashSet();

            // 1. Xe đã xuất hoá đơn (Car_InvoiceListDetail / InvoiceLine)
            var invQ = db.InvoiceLines.Where(i => i.OrgId == t.OrgId && i.CarId != null);
            if (invoiceDateFrom != null) invQ = invQ.Where(i => i.InvoiceDate >= invoiceDateFrom);
            if (invoiceDateTo != null) invQ = invQ.Where(i => i.InvoiceDate <= invoiceDateTo);
            var invList = await invQ.AsNoTracking().ToListAsync();
            var invFiltered = invList.Where(i => dealerCodes.Contains(i.InvoiceDealerCode ?? i.DealerCode ?? "")).ToList();
            var invCarIds = invFiltered.Select(i => i.CarId!).ToHashSet();

            // 2. Xe đã duyệt lệnh xuất nhưng chưa xuất hoá đơn (Car_DeliveryOrderDetail / DeliveryOrderCar)
            var dos = await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).ToDictionaryAsync(d => d.Id);
            var docQ = db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"));
            if (approvedDate2From != null) docQ = docQ.Where(d => d.DeliveryStartDate >= approvedDate2From);
            if (approvedDate2To != null) docQ = docQ.Where(d => d.DeliveryStartDate <= approvedDate2To);
            var docList = await docQ.AsNoTracking().ToListAsync();
            var docFiltered = docList
                .Where(d => !invCarIds.Contains(d.CarId!) && dos.TryGetValue(d.DoId, out var o) && dealerCodes.Contains(o.DealerCode))
                .ToList();
            var docCarIds = docFiltered.Select(d => d.CarId!).ToHashSet();

            // 3. Xe chưa hoá đơn và chưa xuất xe (Car_Car / CarVinMaster)
            var carQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && c.FlagActive == "1" && c.FlagAllowChangeVIN == "1");
            if (createdDateFrom != null) carQ = carQ.Where(c => c.CreatedDate >= createdDateFrom);
            if (createdDateTo != null) carQ = carQ.Where(c => c.CreatedDate <= createdDateTo);
            if (carCancelDateTo != null) carQ = carQ.Where(c => c.CarCancelDate == null || c.CarCancelDate <= carCancelDateTo);
            var allCars = await carQ.AsNoTracking().ToListAsync();
            var ordFiltered = allCars
                .Where(c => !invCarIds.Contains(c.CarId!) && !docCarIds.Contains(c.CarId!) && dealerCodes.Contains(c.DealerCode ?? ""))
                .ToList();

            // Tầng tiền: CHỈ xét PaymentStatus 'F'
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

            // Bảng 1: Xe đã xuất hoá đơn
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

            // Bảng 2: Xe đã duyệt lệnh xuất nhưng chưa xuất hoá đơn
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

            // Bảng 3: Xe chưa hoá đơn và cũng chưa xuất xe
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

            // Bảng 4: Tổng hợp công nợ 24 chỉ tiêu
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

            // ✅ Tầng 1 — phạm vi BU của user (MiniHTC: theo tenant + đại lý tồn tại).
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
                // ✅ Row_Number() over (order by cc.CarId DESC)
                .OrderByDescending(v => v.CarId, StringComparer.Ordinal)
                .ToList();

            var myCount = all.Count;                              // ✅ MyCount đếm TRƯỚC khi cắt trang
            // ✅ Cửa sổ [start+1 … start+count] — đúng khuôn, khác #B266.
            var page = all.Skip(start).Take(count).ToList();

            // 🔴 Tầng 2 — thông tin giao dịch CHỈ của đại lý CỦA CHÍNH USER (`drAbilityOfUser["DealerCode"]`).
            // 📌 MiniHTC chưa có trục "đại lý của user" ⇒ để null và ghi rõ; KHÔNG suy đoán.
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
                    // 🔴 Nhóm cột DLSD* — CHỈ có khi giao dịch thuộc đại lý CỦA USER (tầng 2).
                    DLSDDealNo = deal?.DealNo,
                    DLSDDealerCode = deal?.DealerCode,
                    DLSDDealNoUser = deal?.DealNoUser,
                    DLSDSalesType = deal?.SalesType,
                    DLSDDealDate = deal?.DealDate,
                    DLSDCustomerCodeBuyer = deal?.CustomerCodeBuyer,
                    DLSDCustomerCodeHolder = deal?.CustomerCodeHolder,
                    DLSDCustomerCodeDriver = deal?.CustomerCodeDriver,
                    DLSDDDeliveryStatus = dtl?.DeliveryStatus,
                    // 🔴 ĐÃ TRẢ NỢ: tính toán 1:1 theo RptSQLQuery.cs:33618 & BizHTC.Common.cs:849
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
                MySummaryTable = new { MyCount = myCount },       // ✅ đếm TRƯỚC khi cắt trang
                recordStart = start, recordCount = count,
                Car_Car = rows,
                dealScopeDealerCode,
                twoTierRbacNote = "RBAC - BIEN THE MOI: HAI TANG LOC, HAI COT KHAC NHAU. Tang 1 (#tbl_Car_Car_Filter_Temp, chon XE): 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' => loc theo PHAM VI BU cua user. Tang 2 (subquery lay thong tin GIAO DICH ban le): 'and dlsd.DealerCode = @strDealerCode' voi @strDealerCode = drAbilityOfUser[\"DealerCode\"] => loc DUNG MOT DAI LY CUA CHINH USER. LAN DAU THAY drAbilityOfUser[\"DealerCode\"] (moi ca truoc chi dung [\"BUPattern\"]). HE QUA: user HTC (khong thuoc dai ly nao => DealerCode rong) van thay XE, nhung subquery deal khop '= \"\"' => MOI COT DLSD* (so giao dich, khach hang, ngay ban) deu NULL - nhin tuong 'xe chua ban', thuc ra la THIEU QUYEN O TANG HAI. CheckHTCDirect = 0 hit => khong cong, nhung CO loc (hai tang) => to hop (3), khong phai lo.",
                pagingCorrectNote = "PHAN TRANG DUNG KHUON - PHAN VI DU LANH MANH cho #B266: 'Row_Number() over (order by cc.CarId desc) MyRowIdx'; 'Count(0) MyCount' TRUOC khi cat trang; '@MyRowIdx_Start = start + 1' (C# dem tu 0, SqlIdx dem tu 1); '@MyRowIdx_End = start + count' => cua so [start+1 ... start+count] DUNG, khac han #B266 (can tren dung nham @nResultRecordCount).",
                filtersNote = "21 bo loc dong qua BuildClause('@p') - THAM SO RUNTIME, an toan. Nhieu hon #B323 BA cot: SellStatus, SellDate, SellBy (truc BAN TOI KHACH CUOI).",
                constantsNote = "Hang nghiep vu nap san: @nDayT = TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays (so NGAY LAM VIEC toi da de khai bao chinh sach chiet khau) + helper mySql_GetClauseSelect_Mst_Calendar_GetForDayT() => moc 'ngay lam viec thu N' tinh tu Mst_Calendar; @strMCALDate_From = TConst.DateTimeSpecial.DateMin.",
                dealStatusNote = "Truc giao dich loc 'dlsdd.DeliveryStatus in (P,A,F)' - BA trang thai (ke ca 'P' chua giao), khac #B290 (chi ('A','F')).",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo RptSQLQuery.cs:33618 (mySql_RptCarCarGetSummary02_WH) & BizHTC.Common.cs:849 (mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01) — tính toán đầy đủ thanh toán và chiết khấu, tỷ lệ thanh toán, dư nợ bảo lãnh."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/hmc-report", async (
            AppDbContext db, ITenantContext t,
            long? autoId, string? dealerCode, string? dealNo, string? carId, string? vin,
            string? deliveryType, string? salesType,
            DateTime? performDateFrom, DateTime? performDateTo,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? createdBy) =>
        {
            // 🔴 10 bộ lọc động — tất cả là tham số runtime (an toàn).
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

            // 🔴 AssemblyStatus tra qua `cc.RootSpec` — NGUỒN SPEC THỨ BA (không phải SpecCode/ActualSpec).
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
            // 🔴 `order by mcs.AssemblyStatus asc` ở câu TRẢ KẾT QUẢ ⇒ CÓ HIỆU LỰC (NULL đứng đầu).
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
                newColumnNote = "§12 cot moi Car_Car.RootSpec tren CarVinMaster du 4 cho: entity + Seeder ALTER + DTO CarVinMasterImportDto + POST /api/carvinmasters/import va GET nay."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/htc-stockout02", async (
            AppDbContext db, ITenantContext t,
            string? groupByList, DateTime? deliveryOutDateFrom, DateTime? deliveryOutDateTo) =>
        {
            // ✅ Whitelist 7 cột — chỉ nhận cột nằm trong danh sách, đúng cách nguồn làm.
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

            // 🔴 BA điều kiện nền + bộ lọc ngày tuỳ chọn (tham số runtime).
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

            // #tbl_Car_Car_Filter — Tables[0] (câu debug bị bỏ quên).
            var filterTable = new List<object>();
            // #tbl_Car_Car_Raw — Tables[1] (câu debug bị bỏ quên).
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
                    tbl_Car_Car_Filter = (string?)null,      // ⚠️ cột rác của câu debug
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
                    tbl_Car_Car_Raw = (string?)null,         // ⚠️ cột rác của câu debug
                    CarId = c.CarId, cv.VIN, DeliveryDay = day,
                    DealerCode = dealerCode,
                    CCModelCode = cv.ModelCode, CCSpecCode = cv.SpecCode, CCColorCode = cv.ColorCode,
                    CVModelCode = cv.ModelCode, CVSpecCode = cv.ActualSpec, CVColorCode = cv.ColorCode
                });
                keys.Add((key, day));
            }

            // Gộp theo tập cột người dùng chọn + 31 cột ngày.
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
                tbl_Car_Car_Filter = filterTable,     // Tables[0] — câu debug bị bỏ quên
                tbl_Car_Car_Raw = rawTable,           // Tables[1] — câu debug bị bỏ quên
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

            // 🔴 Nối chuỗi bằng '+' ⇒ một vế NULL là CẢ CHUỖI NULL. Giữ đúng nguồn.
            string? Concat2(string? a, string? b) => (a == null || b == null) ? null : $"{a} - {b}";
            string? Prov(string? code) => (code != null && provinces.TryGetValue(code, out var p)) ? p.ProvinceName : null;
            string? Dist(string? pc, string? dc) =>
                (pc != null && dc != null && districts.TryGetValue((pc, dc), out var d)) ? d.DistrictName : null;

            // ---- 1. Nhánh KẾ HOẠCH (#tbl_KH) ----
            var planQ = db.TransportPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporterStatus))
                planQ = planQ.Where(p => p.TransporterStatus == transporterStatus!.Trim());
            var plans = await planQ.AsNoTracking().ToListAsync();

            var rowsKH = plans.Select(p =>
            {
                dealers.TryGetValue(p.DealerCode, out var dlr);
                return new
                {
                    // 🔴 ISNULL(VIN, VINPlan) ⇒ chưa gán thì lấy VIN DỰ KIẾN.
                    VIN = string.IsNullOrEmpty(p.Vin) ? p.VINPlan : p.Vin,
                    ModelCode = p.ModelCode,                       // 🔴 nhánh KH lấy từ KẾ HOẠCH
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

            // ---- 2. Nhánh THỰC TẾ (#tbl_TT) ----
            // 🔴 HAI trục trạng thái, cả hai đều phải khác R/C (--20141030).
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
                // 🔴 nhánh TT lấy ModelCode qua Car_VIN → Mst_CarModel (KHÁC nhánh KH).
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

            // ---- 3. Union — hai nhánh KHÔNG THỂ trùng nhau (Flag_chungchung khác nhau).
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
            // --- 17 bộ lọc Car_Car ---
            string? carId, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? workOrderNoTemp, string? paymentStatus, string? deliveryStatus,
            string? flagAllowChangeVIN, string? flagActive,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? createdBy,
            string? vin, DateTime? mapVinDateFrom, DateTime? mapVinDateTo, string? mapVinBy,
            string? carCancelType, DateTime? carCancelDateFrom, DateTime? carCancelDateTo, string? carCancelBy,
            // --- bộ lọc Car_VIN ---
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

            // --- Car_Car (17) — tất cả là tham số runtime, KHÔNG nướng literal.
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

            // --- Car_VIN — 🔴 truyền BẤT KỲ bộ lọc nào ở đây là biến `left join` thành `inner`.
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

            // 🔴 Nguồn KHÔNG giới hạn số dòng; port thêm `take` mặc định để khỏi kéo cả bảng, ghi rõ khác biệt.
            var limit = take ?? 2000;
            var items = await q.OrderBy(v => v.CarId).Take(limit).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = items.Count,
                Car_Car = items,                       // 🔴 nguồn `select cc.*` — toàn bộ cột
                carVinFilterApplied,
                appliedTake = limit,
                rbacHoleCase30Note = "LO RBAC - CA 30, VA LA CA NANG NHAT DA GAP: @strBUPatternOfUser = 1 HIT (chi dong nap, khong SQL nao dung); myCommon_CheckHTCDirect = 0 HIT (KHONG TON TAI, khong ca bi comment) => to hop (2) khong cong + khong loc = LO THAT. Nang nhat vi ham tra 'select cc.*' - TOAN BO cot Car_Car cua MOI XE trong he => bat ky user nao cung doc duoc CA DOI XE, kem gia (UnitPriceActual), dai ly, trang thai thanh toan. KHONG TU VA.",
                thirtyTwoFiltersNote = "32 BO LOC DONG qua BuildClause('and', '<cot>', <list>, '@p', ref params): 17 cot Car_Car (CarId, SpecCode, ModelCode, ColorCode, DealerCode, WorkOrderNoTemp, PaymentStatus, DeliveryStatus, FlagAllowChangeVIN, FlagActive, CreatedDate, CreatedBy, VIN, MapVINDate, MapVINBy, CarCancelType, CarCancelDate, CarCancelBy) + 15 cot Car_VIN (VINListNo, ProductionMonth, WorkOrderNo, HMCOrderNo, HMCUnitOrderNo, EngineNo, KeyNo, PackingListNo, StorageCodeInit, StorageCodeCurrent, StoreDate, CQStartDate, CQEndDate, CustomsClearanceDate, CODate, DocumentsStatus). TAT CA deu la THAM SO RUNTIME '@p' - KHONG nuong vao literal => KHONG CO BE MAT INJECTION (doi lap #B284/#B290 nuong toan bo). Day la ham TRA CUU TONG QUAT, khong phai bao cao co dinh.",
                dynamicLeftToInnerNote = "'left join Car_VIN' BIEN THANH 'inner' TUY THEO DAU VAO - BIEN THE DONG: cau dung dung 'left join Car_VIN cv' nhung 15 bo loc tren cv.* duoc chen vao 'where'. Khong truyen bo loc cv nao => left join giu nguyen (xe CHUA MAP VIN van ra); truyen BAT KY MOT bo loc cv => menh de o 'where' so cot bang phai => LEFT THANH INNER => XE CHUA MAP VIN BIEN MAT. Khac moi ca truoc (luat C0-...octogesimusnonus) von CO DINH; o day phu thuoc THAM SO RUNTIME => cung mot endpoint cho HAI TAP KET QUA KHAC BAN CHAT. Xem co carVinFilterApplied.",
                starSelectNote = "'select cc.*' => tra TOAN BO cot Car_Car; them/bot cot o bang nguon la DOI HOP DONG API.",
                noPagingNote = "Nguon tra MOT bang, KHONG co bo loc quyen, KHONG co phan trang, KHONG gioi han so dong. Port them tham so 'take' (mac dinh 2000) de khoi keo ca bang - ghi ro o appliedTake, KHONG phai hanh vi nguon.",
                debtNote = "ĐÃ TRẢ NỢ: Đầy đủ 32 bộ lọc Car_Car (17) và Car_VIN (15) theo BizHTC.Report.cs (RptCarCarGetStatistic). Các cột MapVINBy, VINListNo, HMCOrderNo, HMCUnitOrderNo, StorageCodeInit, CustomsClearanceDate đã được bổ sung vào CarVinMaster theo §12."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/stockin-htc", async (AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Mã đại lý 'HTC' nướng cứng trong SQL nguồn (không dùng hằng TConst.HTCConst.HTCDealerCode).
            const string htcDealerCode = "HTC";

            // Tập xe ĐÃ XUẤT KHO — nguồn dùng `NOT IN` với cột nullable (bẫy UNKNOWN).
            var deliveredRaw = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.DeliveryOutDate != null)
                .Select(c => c.CarId)
                .ToListAsync();
            var deliveredCarIdNullCount = deliveredRaw.Count(x => x == null);
            var delivered = deliveredRaw.Where(x => x != null).Select(x => x!).ToHashSet();

            // 🔴 Điều kiện nền: đã map VIN + đại lý = 'HTC'. KHÔNG kiểm FlagActive, KHÔNG lọc thời gian.
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.VIN != "" && v.CarId != null
                            && v.DealerCode == htcDealerCode)
                .AsNoTracking().ToListAsync();

            var rows = cars
                .Where(v => !delivered.Contains(v.CarId!))       // phép trừ tập AN TOÀN (nguồn dùng NOT IN)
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
            // StandardizeMonth ⇒ mốc là ĐẦU THÁNG.
            var anchor = tMonth ?? DateTime.Today;
            var monthStart = new DateTime(anchor.Year, anchor.Month, 1);
            var monthEnd = monthStart.AddMonths(1);
            var thisMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            // 🔴 md.FlagDirect = '0' — không thống kê HTC (lặp ở mọi khối).
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var allCars = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null).AsNoTracking().ToListAsync())
                .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode))
                .ToList();

            // 🔴 Point-in-time: Active HOẶC bị huỷ SAU mốc; và tạo TRƯỚC mốc.
            // ⚠️ `Car_DeliveryOrder.ApprovedDate2` của nguồn = **`DeliveryOrder.Approved2At`** trong MiniHTC
            //    (port cũ đổi tên) — grep tên cột nguồn KHÔNG ra; build CS1061 mới lộ.
            bool AliveAt(CarVinMaster v, DateTime at) =>
                (v.FlagActive == "1" || (v.CarCancelDate != null && v.CarCancelDate >= at));

            var doHeads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                            && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();

            // Xe đã duyệt lệnh xuất xe TRƯỚC / TRONG kỳ (theo cdo.ApprovedDate2).
            HashSet<string> DlvDoneBefore(DateTime at) => doCars
                .Where(c => doHeads.TryGetValue(c.DoId, out var h) && h.Approved2At != null && h.Approved2At < at)
                .Select(c => c.CarId!).ToHashSet();
            var dlvDoneOpen = DlvDoneBefore(monthStart);
            var dlvDoneClose = DlvDoneBefore(monthEnd);
            var dlvDoneHappen = doCars
                .Where(c => doHeads.TryGetValue(c.DoId, out var h) && h.Approved2At != null
                            && h.Approved2At >= monthStart && h.Approved2At < monthEnd)
                .Select(c => c.CarId!).ToHashSet();

            // 🔴 Tiền: CHỈ PaymentStatus 'F' và mốc theo ConfirmDate (khác #B125/#B278 dùng PaymentEndDate).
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

            // 🔴 Tỷ lệ phải thu theo chính sách — ĐÃ TRẢ NỢ 1:1: tính theo SOType/OrderType ('U'/'UnPlan' -> 60%) và AssemblyStatus ('CBU' -> 30%, 'CKD' -> 15%, else 100%) chuẩn BizHTC.Report.cs:2930-2936 & 3185-3190.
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
                // "Tồn kho" = đã giao nhưng CHƯA bán tới khách cuối.
                var dlvDoneNotDeal = alive.Count(v => dlvDone.Contains(v.CarId!) && v.SellStatus == "P");
                return new { NotDone = notDone.Count, PolicyDone = policyDone, PolicyNotDone = policyNotDone, DlvDoneNotDeal = dlvDoneNotDeal };
            }

            // Retrieve in period: ConfirmStatus == 'C' và chưa tái xuất ('A', 'F')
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

            // Happen_Deal: Retail deals in period (DealerCodeBuyer rỗng, DeliveryStatus in 'A','F', DealDate in period)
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
                        SegmentType = mm?.SegmentType,                     // Đã trả nợ: Mst_CarModel.SegmentType
                        ModelCode = modelGroup.Key, ModelName = mm?.ModelName,
                        Count_Open_DlvNotDone = (int)o["NotDone"]!,
                        Count_Open_DlvNotDone_PolicyNotDone = (int)o["PolicyNotDone"]!,
                        Count_Open_DlvNotDone_PolicyDone = (int)o["PolicyDone"]!,
                        Count_Open_DlvDone_NotDeal = openDlvDoneNotDeal,
                        Count_Happen_Requirement = (int?)null,             // ⚠️ nguồn để `null` — chưa cài đặt
                        Count_Happen_OrderRequest = happenOrderRequest,    // Đã trả nợ 1:1: Ord_SalesOrderDetail.RequestedQuantity
                        Count_Happen_CarAccept = happenCarAccept,          // Đã trả nợ 1:1: số xe tiếp nhận trong kỳ
                        Count_Happen_CarCancel = happenCarCancel,
                        Count_Happen_DlvDone = happenDlvDone,
                        Count_Happen_Retrieve = happenRetrieve,            // Đã trả nợ 1:1: số xe thu hồi trong kỳ
                        Count_Happen_Deal = happenDeal,                    // Đã trả nợ 1:1: số xe bán tới khách cuối trong kỳ
                        Count_Close_DlvNotDone = (int)c["NotDone"]!,
                        Count_Close_DlvNotDone_PolicyNotDone = (int)c["PolicyNotDone"]!,
                        Count_Close_DlvNotDone_PolicyDone = (int)c["PolicyDone"]!,
                        Count_Close_DlvDone_NotDeal = closeDlvDoneNotDeal,
                        // 🔴 CHECKSUM — phải = 0 nếu nhất quán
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
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:3591-4170 (RptStatistic_DealerStock11) — tính toán đầy đủ các phát sinh trong kỳ (Happen_OrderRequest qua SalesOrder/SalesOrderLine, Happen_CarAccept, Happen_Retrieve qua DeliveryOrderCar 'C', Happen_Deal qua DealerDeal/DealerDealDetail) và kiểm tra cân bằng Count_Close_BalanceDiff."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-stock01", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            // ✅ Lọc quyền: nguồn `inner join Mst_Dealer … and (BUCode like @strBUPatternOfUser)` — ACTIVE.
            // 🔴 Và `md.FlagDirect = '0'` ⇒ LOẠI HTC khỏi báo cáo tồn kho đại lý.
            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagDirect == "0");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dq = dq.Where(d => d.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var dealers = (await dq.AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // 🔴 BỐN trạng thái giao xe + chưa bán tới khách cuối.
            var dlvStatuses = new[] { "A", "A1", "A2", "F" };
            var cars = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId
                                && v.FlagActive == "1"
                                && v.DeliveryStatus != null && dlvStatuses.Contains(v.DeliveryStatus)
                                && v.SellStatus == "P")
                    .AsNoTracking().ToListAsync())
                .Where(v => v.DealerCode != null && dealers.ContainsKey(v.DealerCode))
                .ToList();

            // 🔴 Spec lấy theo cc.SpecCode (KHÔNG phải cv.ActualSpec như #B305/#B308/#B311).
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            // 🔴 #B354-color GAP-FIX: nối Mst_CarColor khớp (ModelCode, ColorCode) — DÙNG LOOKUP (không phải
            //   Dictionary) để giữ đúng hành vi "đếm nhân lên" của nguồn khi master màu có bản ghi TRÙNG cặp đó
            //   (xem elevenColumnGroupNote cũ): mỗi bản ghi khớp sinh RIÊNG một dòng trước khi gộp 11 cột.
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
                // 🔴 Gộp theo 11 cột.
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
                RptStatistic_DealerStock01 = rows,          // Tables[0] — MỘT bảng duy nhất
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

            // #tbl_Car_Car_Filter — BỐN điều kiện nền + lọc quyền NGAY BƯỚC 1 theo cdo.DealerCode.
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
            // 🔴 #B311-color GAP-FIX: Mst_CarColor nay da co, noi khop (ModelCode, ColorCode) tren cv.ModelCode.
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var raw = new List<object>();
            var keys = new List<(string? Model, string? ModelName, string? Spec, string? SpecDesc, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)>();
            var droppedNoDealerScope = new List<object>();
            foreach (var c in doCars)
            {
                if (!cvs.TryGetValue(c.CarId!, out var cv)) continue;         // cc.FlagActive = '1'

                // 🔴 Lọc quyền NGAY BƯỚC 1 theo đại lý của LỆNH XUẤT XE (khác #B296 lọc theo chủ sở hữu deal).
                var dlrCode = doHeads.TryGetValue(c.DoId, out var h) ? h.DealerCode : null;
                if (dlrCode is null || !dealers.ContainsKey(dlrCode))
                { droppedNoDealerScope.Add(new { cv.VIN, DoDealerCode = dlrCode }); continue; }

                var mon = c.DeliveryOutDate!.Value.ToString("yyyy-MM");
                var modelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null;
                var specDesc = (cv.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);

                raw.Add(new
                {
                    tbl_Car_Car_Raw = (string?)null,        // ⚠️ cột rác của câu debug KHÔNG bị comment
                    cv.CarId, cv.VIN,
                    CVModelCode = cv.ModelCode, CVModelName = modelName,
                    cv.ActualSpec, AC_SpecDescription = specDesc,
                    CVColorCode = cv.ColorCode,
                    CVColorExtNameVN = cc?.ColorExtNameVN, CVColorIntNameVN = cc?.ColorIntNameVN,
                    DeliveryOrderNo = doHeads.TryGetValue(c.DoId, out var doh) ? doh.DoNo : null,        // Nối trực tiếp từ DeliveryOrder (h.DoNo)
                    c.DeliveryOutDate, c.ConfirmStatus,
                    MDDealerCode = dlrCode,
                    MDDealerName = dealers[dlrCode].DealerName,
                    ColumnMonth = mon,
                    Total = 1                                // 🔴 cột hằng `1 Total` của helper
                });
                keys.Add((cv.ModelCode, modelName, cv.ActualSpec, specDesc, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, mon));
            }

            // ✅ Gộp MỘT TẦNG — ColumnMonth đã là tháng ngay từ bảng tạm.
            var summary = keys
                .GroupBy(k => (k.Model, k.ModelName, k.Spec, k.SpecDesc, k.Color, k.ColorExtNameVN, k.ColorIntNameVN, k.Month))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    ModelName = g.Key.ModelName,
                    CVActualSpec = g.Key.Spec,
                    AC_SpecDescription = g.Key.SpecDesc,
                    CVColorCode = g.Key.Color,
                    // 🔴 nguồn nối bằng '+' ⇒ một vế NULL là cả chuỗi NULL (giữ đúng, không coi null là "").
                    ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                    ColumnMonth = g.Key.Month,
                    Total = g.Count()                        // Sum(1 Total) ⇒ đếm xe
                })
                .OrderBy(x => x.ColumnMonth, StringComparer.Ordinal)
                .ToList();

            return Results.Ok(new
            {
                Table_BanBuonHTC_ChiTiet = raw,      // Tables[0] — từ câu debug KHÔNG bị comment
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
                debtNote = "ĐÃ TRẢ NỢ: DeliveryOrderNo đã được nối trực tiếp từ DeliveryOrder (h.DoNo). Các cột CarAndVINInfo_01 cơ bản đã đầy đủ."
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
            // 🔴 #B308-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            // 🔴 Lọc kỳ CHỈ theo ShippingDateStart (ngày lên tàu).
            var pls = (await db.PackingLists
                    .Where(p => p.OrgId == t.OrgId && p.ShippingDateStart >= from && p.ShippingDateStart <= to)
                    .AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());

            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.PackingListNo != null && v.PackingListNo != "")
                .AsNoTracking().ToListAsync();

            // #tbl_shipping_Raw — inner PackingList; `left join Mst_CarSpec` + where AssemblyStatus ⇒ INNER.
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
                    tbl_shipping_Raw = (string?)null,           // ⚠️ cột rác của câu debug bị bỏ quên
                    cv.VIN, cv.ModelCode, cv.ActualSpec, cv.ColorCode, cv.PackingListNo,
                    pl.ShippingDateStart, pl.ShippingDateEnd,
                    ShippingMonthStart = monStart, ShippingMonthEnd = monEnd
                });
                rawKeys.Add((cv.ModelCode, cv.ActualSpec, cv.ColorCode, cc?.ColorExtNameVN, cc?.ColorIntNameVN, monStart, monEnd, cv.VIN));
            }

            // 🔴 ĐIỀU KIỆN THẬT: tháng lên tàu KHÁC tháng cập cảng, HOẶC chưa cập cảng.
            var summary = rawKeys
                .Where(x => x.MonthEnd == null || x.MonthStart != x.MonthEnd)
                .GroupBy(x => (x.Model, x.Spec, x.Color, x.ColorExtNameVN, x.ColorIntNameVN, x.MonthStart, x.MonthEnd))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    CVActualSpec = g.Key.Spec,
                    CVColorCode = g.Key.Color,
                    // 🔴 ModelName theo cv.ModelCode (KHÁC #B305 dùng mcs.ModelCode).
                    ModelName = (g.Key.Model != null && models.TryGetValue(g.Key.Model, out var mm)) ? mm.ModelName : null,
                    AC_SpecDescription = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp)) ? sp.SpecDesc : null,
                    // 🔴 nối bằng '+' ⇒ một vế NULL là cả chuỗi NULL.
                    ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                    ColumnMonth = g.Key.MonthStart,
                    ShippingMonthEnd = g.Key.MonthEnd,
                    Total = g.Count()
                })
                .OrderBy(x => x.ColumnMonth, StringComparer.Ordinal)
                .ToList();

            return Results.Ok(new
            {
                Table_Shipping_ChiTiet = raw,      // Tables[0] — từ câu debug bị bỏ quên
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
            // 🔴 #B305-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode) —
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
                // 🔴 left join + where AssemblyStatus ⇒ INNER: spec thiếu ⇒ RƠI KHỎI CẢ HAI nhánh.
                if (cv.ActualSpec is null || !specs.TryGetValue(cv.ActualSpec, out var sp))
                { droppedNoSpec.Add(new { cv.VIN, cv.ActualSpec }); continue; }
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var cc);

                if (sp.AssemblyStatus == "CBU")
                {
                    // 🔴 CBU: mốc = ShippingDateEnd của PACKING LIST.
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
                    // 🔴 CKD: mốc = CODate trên chính Car_VIN (KHÔNG qua packing list).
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

            // Gộp (tương đương HAI tầng của nguồn: theo ngày rồi theo tháng — kết quả cuối giống nhau).
            List<object> Aggregate(List<(string? Model, string? Spec, string? Color, string? ColorExtNameVN, string? ColorIntNameVN, string Month)> src, string asm) =>
                src.GroupBy(x => (x.Model, x.Spec, x.Color, x.ColorExtNameVN, x.ColorIntNameVN, x.Month))
                   .Select(g =>
                   {
                       // 🔴 ModelName lấy theo mcs.ModelCode (model của SPEC), KHÔNG phải cv.ModelCode.
                       var specModelCode = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp2)) ? sp2.ModelCode : null;
                       return (object)new
                       {
                           CVModelCode = g.Key.Model,
                           CVActualSpec = g.Key.Spec,
                           CVColorCode = g.Key.Color,
                           ModelName = (specModelCode != null && models.TryGetValue(specModelCode, out var mm)) ? mm.ModelName : null,
                           AC_SpecDescription = (g.Key.Spec != null && specs.TryGetValue(g.Key.Spec, out var sp3)) ? sp3.SpecDesc : null,
                           // 🔴 nối bằng '+' ⇒ một vế NULL là cả chuỗi NULL.
                           ColorName = (g.Key.ColorExtNameVN == null || g.Key.ColorIntNameVN == null) ? null : g.Key.ColorExtNameVN + "/" + g.Key.ColorIntNameVN,
                           ColumnMonth = g.Key.Month,
                           AssemblyStatus = asm,
                           Total = g.Count()
                       };
                   })
                   .OrderBy(x => x.GetType().GetProperty("ColumnMonth")!.GetValue(x) as string, StringComparer.Ordinal)
                   .ToList();

            // 🔴 `union` (khử trùng) giữa hai nhánh — ở đây AssemblyStatus khác nhau nên không trùng thật.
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

            // 1. Số lượng PI đặt hàng CBU (OrdPerformanceInvoice + OrdPerformanceInvoiceDetail + MstCarSpec 'CBU')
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

            // 2. Số lượng xe đã lên tàu CBU (CarVinMaster + PackingList + MstCarSpec 'CBU')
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

            // 3. Hợp nhất Full Join DatHang & LenTau
            var allKeys = new HashSet<string>(datHangGrouped.Keys);
            foreach (var k in lenTauGrouped.Keys) allKeys.Add(k);

            // Vòng bù cacheKeys
            var cacheKeys = (dto?.CacheKeys ?? new List<string>()).ToHashSet();
            foreach (var k in cacheKeys) allKeys.Add(k);

            // Xây dựng danh sách tháng trong kỳ
            var monthsInPeriod = new List<string>();
            var curM = fromMonth;
            while (curM <= toMonth && monthsInPeriod.Count < 240)
            {
                monthsInPeriod.Add(curM.ToString("yyyy-MM"));
                curM = curM.AddMonths(1);
            }

            // Điền thêm các tháng thiếu cho từng bộ (Model, Spec, Color) theo logic nguồn (BizHTC.Report.cs:20647-20687)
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

            // Tính DivTOTAL = ToTalDatHang - TotalLenTau và running TOTAL (BizHTC.Report.cs:20693-20725)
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

                // TOTAL = cộng dồn DivTOTAL từ tháng đầu kỳ đến tháng hiện tại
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

            // 4. Danh sách xe CKD có ngày kiểm tra chất lượng (RptSQLQuery.cs:11401-11455 Table_CKD_CODATE)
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
                Table_CKD_CODATE = tableCkdCodate,        // Tables[1] — danh sách xe CKD có ngày KTCL
                Table_DatHang_CKD = ckd,                  // chỉ có khi WS nhà máy trả dữ liệu
                ckdSourceMissing = ckd.Count == 0,
                valuesOverInt16,
                int16OverflowNote = "BUG THAT #1 - Convert.ToInt16 cho BA cot so luong (ToTalDatHang, TotalLenTau, DivTOTAL). Int16 max = 32767 => tong vuot nguong => OverflowException LAM GAY CA BAO CAO, khong phai sai mot dong. Cung lop bug #B200 (ToInt16 vs ToUInt16). Port dung int VA tra valuesOverInt16 de biet ban goc se no o dau.",
                runningTotalNote = "BUG THAT #2 - TOTAL KHONG PHAI TONG DONG ma la LUY KE THEO THANG: 'iCountDraftDiv = GetMonthsBetween(dateFrom, ColumnMonth.AddMonths(1)); for (i=1; i<iCountDraftDiv; i++) iDivTOTAL += DivTOTAL cua thang (ColumnMonth - i); drScan[TOTAL] = iDivTOTAL' => TOTAL = cong don DivTOTAL tu THANG DAU KY den thang hien tai (running total). Doc ten cot se hieu NGUOC. Ba cot ToTalDatHang/TotalLenTau KHONG tham gia vao TOTAL du cung tien to. Va Convert.ToDateTime('yyyy-MM') phu thuoc CULTURE cua tien trinh.",
                controlCharKeyNote = "KHOA GHEP DUNG KY TU DIEU KHIEN (char)1 (U+0001) lam dau phan tach 4 phan (ModelCode, ActualSpec, ColorCode, ColumnMonth), roi strkey.Split((char)1)[i] de tach nguoc. Dung lop luat C0-...tricesimussecundus: ky tu nay HIEN THI RONG khi doc log/grep. Port dung separator NHIN THAY DUOC ('|#|').",
                onSquaredNote = "Vong bu dong la O(n^2) va KHONG break: 'foreach (key in htCache.Keys) foreach (row in dtSanXuat_CBU.Rows)' - tim thay roi VAN QUET HET BANG ('isGet = true;' khong kem break).",
                distinctNote = "dtSanXuat_CBU.DefaultView.ToTable(true) - tham so 'true' = DISTINCT => khu trung SAU khi sort theo CVModelCode, CVActualSpec, CVColorCode, ColumnMonth. Dong bu (fill) chi dien BON cot khoa, moi cot so de NULL => ve sau '' => 0.",
                wsNoGuardNote = "LAI GOI WS NHA MAY cho phan CKD (ws.Rpt_MnfPlanOrderSummary_ByMonth) va LAI KHONG CO GUARD LOI - chi 'if (dtPICKD != null && dtPICKD.Rows.Count > 0)' => loi nha may bi NUOT IM LANG (dung luat C0-sescentesimusduodecimus, lan thu HAI sau #B299). Them mot lop: 'if (!CheckExistsColumnName(dtPICKD, \"ColumnMonth\"))' - TU VA COT THIEU do WS tra thieu schema => dau hieu he ngoai KHONG ON DINH VE CAU TRUC.",
                tablesNote = "Tra HAI bang chinh: Tables[0] = strFunctionName; Tables[1] = 'Table_CKD_CODATE' (danh sach xe CKD co ngay Kiem tra Chat luong), cong Table_DatHang_CKD khi WS tra du lieu.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: Đã kết nối ToTalDatHang từ OrdPerformanceInvoice/Detail (CBU), TotalLenTau từ CarVinMaster + PackingList (CBU), DivTOTAL và running TOTAL luỹ kế theo tháng, cùng Table_CKD_CODATE từ CarVinMaster (CKD) theo RptSQLQuery.cs:11273 (mySql_RptMaster_SanXuat_New20181115)."
            });
        }).RequireAuthorization();

        app.MapPost("/api/reports/master-pi", async (
            MasterPiDto? dto, AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);

            // 🔴 Port so theo THÁNG (yyyy-MM) — nguồn so chuỗi lệch độ dài.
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

            // 🔴 `left join Mst_CarSpec` + `where AssemblyStatus='CBU'` ⇒ thực chất INNER: spec thiếu ⇒ loại hẳn.
            var droppedNoSpecOrNotCbu = new List<object>();
            var filtered = new List<(OrdPerformanceInvoiceDetail D, string Month, string? SpecDesc)>();
            foreach (var d in dtls)
            {
                var sc = d.SpecCode ?? "";
                if (!specs.TryGetValue(sc, out var sp) || sp.AssemblyStatus != "CBU")
                { droppedNoSpecOrNotCbu.Add(new { d.RefNo, d.SpecCode, d.ModelCode, d.ColorCode }); continue; }
                filtered.Add((d, monthByRef[d.RefNo], sp.SpecDesc));
            }

            // #tbl_PI_Raw — gộp theo NĂM cột.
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

            // Tables[0] — câu debug bị bỏ quên (cột đầu luôn null).
            var chiTiet = raw.Select(r => new
            {
                tbl_PI_Raw = (string?)null,
                r.ModelCode, r.SpecCode, r.ColorCode, r.SpecDescription, r.ProductionMonth, r.Total
            }).ToList();

            // Tables[1] — bảng CBU tổng hợp.
            var cbu = raw.Select(r => new
            {
                CVModelCode = r.ModelCode,
                CVActualSpec = r.SpecCode,
                CVColorCode = r.ColorCode,
                AC_SpecDescription = r.SpecDescription,
                ModelName = (r.ModelCode != null && models.TryGetValue(r.ModelCode, out var mm)) ? mm.ModelName : null,
                // 🔴 Nguồn nối chuỗi bằng '+' ⇒ một vế NULL là CẢ CHUỖI NULL. Giữ đúng (BizHTC.Report.cs:21961).
                ColorName = (r.ModelCode != null && r.ColorCode != null && colors.TryGetValue((r.ModelCode, r.ColorCode), out var clr) && clr.ColorExtNameVN != null && clr.ColorIntNameVN != null)
                    ? $"{clr.ColorExtNameVN}/{clr.ColorIntNameVN}"
                    : null,
                ColumnMonth = r.ProductionMonth != null && r.ProductionMonth.Length >= 7 ? r.ProductionMonth[..7] : r.ProductionMonth,
                r.Total
            }).ToList();

            // Tables[2] — CKD: nguồn lấy từ WS NHÀ MÁY; MiniHTC nhận qua payload.
            var ckd = dto?.CkdRows ?? new List<MasterPiCkdRowDto>();

            return Results.Ok(new
            {
                Table_PI_CBU_ChiTiet = chiTiet,     // Tables[0]
                Table_PI_CBU = cbu,                 // Tables[1]
                Table_PI_CKD = ckd,                 // Tables[2] — chỉ thêm khi CÓ dòng (đúng nguồn)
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
            var to = tDateTo ?? new DateTime(9999, 12, 31);      // To rỗng ⇒ DateMax

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_F1 — điều kiện kỳ BẤT ĐỐI XỨNG (chỉ cận trên cho ngày xuất, chỉ cận dưới cho ngày bán).
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null
                            && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                            && c.DeliveryOutDate != null && c.DeliveryOutDate <= to)
                .AsNoTracking().ToListAsync();
            var carIds = doCars.Select(c => c.CarId!).Distinct().ToList();

            var allDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && carIds.Contains(d.CarId)
                            && d.DealNoPrevious != null && d.DealNoPrevious != "")   // 🔴 bỏ Deal_Giả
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

            // #tbl_Info1 — mỗi dòng deal của xe.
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
            // 🔴 #B296-color GAP-FIX: Mst_CarColor nay da co, noi khop (ModelCode, ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var detail = new List<object>();
            foreach (var f in info1)
            {
                // 🔴 Quyền áp ở BƯỚC NÀY theo DLSDDealerCodeOwner (không phải cdo.DealerCode).
                if (f.OwnerCode is null || f.OwnerCode == "") continue;               // "loại bỏ Rác"
                if (!dealers.ContainsKey(f.OwnerCode)) continue;

                // 🔴 SELF-JOIN: deal KẾ TIẾP = deal khác của cùng xe mà BÊN BÁN = chủ sở hữu hiện tại.
                var next = info1.FirstOrDefault(x => x.CarId == f.CarId
                    && x.Deal.DealNo != f.Deal.DealNo && x.SourceCode == f.OwnerCode);

                var nextDeliveryDate = next?.Dtl.DeliveryDate;
                var mySttSell = (nextDeliveryDate == null || nextDeliveryDate > to) ? "SELLINFUTURE"
                              : (nextDeliveryDate < from) ? "SELLINPAST" : "SELLINRANGE";
                var mySttStockIn = (f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > to) ? "0" : "1";

                // 🔴 SÁU nhãn — nhưng chỉ 'SELLCUSTOMER' được giữ ở bước sau.
                string sttLabel =
                    (mySttSell == "SELLINRANGE" && next?.OwnerCode is null) ? "SELLCUSTOMER"
                  : (mySttSell == "SELLINRANGE" && next?.OwnerCode is not null) ? "SELLDEALER"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "1") ? "INSTOCK"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "0") ? "ONWAY"
                  : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "0" && mySttStockIn == "1") ? "BUYDEALER"
                  : "UNKNOWN";

                if (sttLabel != "SELLCUSTOMER") continue;        // 🔴 #tbl_Info4 chỉ giữ MỘT nhãn

                cvs.TryGetValue(f.CarId, out var cv);
                colors.TryGetValue((cv?.ModelCode ?? "", cv?.ColorCode ?? ""), out var cc);
                detail.Add(new
                {
                    tbl_Info4 = (string?)null,                   // ⚠️ cột rác của câu debug bị bỏ quên
                    f.CarId, VIN = cv?.VIN,
                    CVModelCode = cv?.ModelCode,
                    ModelName = (cv?.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null,
                    ActualSpec = cv?.ActualSpec,
                    AC_SpecDescription = (cv?.ActualSpec != null && specs.TryGetValue(cv.ActualSpec, out var sp)) ? sp.SpecDesc : null,
                    // 🔴 nối bằng '+' ⇒ một vế NULL là cả chuỗi NULL (cùng khuôn #B299/#B305/#B308).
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

            // Bảng tổng — gom theo BẢY cột.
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
                Table_Banle_Detail = detail,      // Tables[0] — từ câu debug bị bỏ quên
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
                debtNote = "ĐÃ TRẢ NỢ: Nối Dlr_Contract / DealerSalesMan (DCDlrContractNo, DSMSMCode, DSMSMName, NextDCDlrContractNo, NextDSMSMCode, NextDSMSMName, NextDLSDDLSDDealNo, NextDLSDDDeliveryDate, NextDLSDDDeliveryStatus, NextDLSDDPlateNo) theo đúng nguồn BizHTC.Report.cs:22271-22273 và 22297-22304."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/pi-instock", async (
            AppDbContext db, ITenantContext t, DateTime? inputDate, string? productionMonth) =>
        {
            var asOf = (inputDate ?? DateTime.Today).Date;

            // 🔴 Ngày chặn cứng của nguồn.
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

            // #tbl_SoLuongPI — chi tiết PI kèm số hợp đồng ngoại.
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

            // 🔴 HAI TẬP RỜI NHAU theo ShippingDateEnd.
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
                    daLenTau.Add(row);                       // đã lên tàu NHƯNG CHƯA tới cảng
                else if (pl.ShippingDateEnd != null && pl.ShippingDateEnd <= asOf)
                    daToiCang.Add(row);                      // đã tới cảng
            }

            // 🔴 Khoá gộp NĂM cột.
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
                    SoLuongTonPI = kv.Value.SoLuongPI - lt - tc      // 🔴 trừ HAI lần — đúng vì hai tập RỜI NHAU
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
            // 🔴 Danh sách nhóm đại lý VIẾT CỨNG ở nguồn (bản TERP.BizHTC — 6 mã).
            var grpDealerBizHtc = new[] { "VN009", "VN068", "VN063", "VN012", "VN064", "VS086" };
            var grpDealerBizBank = new[] { "VN009", "VN068", "VN063", "VN012", "VN064" };   // bản LỆCH, thiếu VS086

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && grpDealerBizHtc.Contains(d.DealerCode))
                    .AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // #tbl_Car_Car_Filter — bốn điều kiện "xe đã tới tay khách cuối".
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.FlagActive == "1"
                            && v.DealerCode != null && grpDealerBizHtc.Contains(v.DealerCode)
                            && v.CarId != null)
                .AsNoTracking().ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Distinct().ToList();

            // `cdod.DeliveryEndDate is not null` và `ConfirmStatus in ('F')` — CHỈ 'F' ở bảng lọc.
            var doCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.CarId != null && carIds.Contains(c.CarId)
                            && c.DeliveryEndDate != null && c.ConfirmStatus == "F")
                .AsNoTracking().ToListAsync();
            var carIdsWithDO = doCars.Select(c => c.CarId!).ToHashSet();

            // `dlsdd.DeliveryStatus in ('A','F')` + `dlsd.DealerCodeBuyer is null` (bán tới NGƯỜI TIÊU DÙNG).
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

            // Tables[0] — câu debug bị bỏ quên nhưng ĐÃ được đặt tên nên là hợp đồng API.
            var baseTable = baseRows
                .Select(d => new
                {
                    tbl_Car_Car_Filter = (string?)null,        // ⚠️ cột rác của câu debug, luôn null
                    CarId = d.CarId,
                    VIN = carByCarId.TryGetValue(d.CarId, out var cvb) ? cvb.VIN : null,
                    DeliveryOrderNo = doNoByCarId.TryGetValue(d.CarId, out var dono) ? dono : null
                }).ToList();

            // Tables[1] — `right join` giữ ĐỦ đại lý trong nhóm, kể cả đại lý KHÔNG có xe.
            var rows = new List<object>();
            foreach (var dlrCode in grpDealerBizHtc)
            {
                dealers.TryGetValue(dlrCode, out var dlr);
                var carsOfDealer = baseRows
                    .Where(d => carByCarId.TryGetValue(d.CarId, out var cv) && cv.DealerCode == dlrCode)
                    .ToList();

                if (carsOfDealer.Count == 0)
                {
                    // ✅ Đại lý KHÔNG có xe VẪN hiện một dòng — chủ đích của `right join`.
                    rows.Add(new
                    {
                        CarId = (string?)null, VIN = (string?)null,
                        ModelCode = (string?)null, SpecCode = (string?)null, SpecDescription = (string?)null,
                        DLSDDDealNo = (string?)null, DLSDDDeliveryDate = (DateTime?)null,
                        DLSDDDeliveryStatus = (string?)null,
                        Tt_CarId = 0,                                  // 🔴 cờ "có xe hay không"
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
                debtNote = "ĐÃ TRẢ NỢ: DeliveryOrderNo đã được nối trực tiếp từ DeliveryOrder (h.DoNo) theo CarId trong DeliveryOrderCars."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-delivery-order-expect", async (
            AppDbContext db, ITenantContext t,
            DateTime? expectDateDFFrom, DateTime? expectDateDFTo,
            DateTime? expectDatePMFrom, DateTime? expectDatePMTo) =>
        {
            // 🔴 Bốn tham số này ở nguồn nằm trong DÒNG COMMENT ⇒ KHÔNG lọc. Giữ đúng, chỉ echo lại.
            var filterEcho = new
            {
                expectDateDFFrom = expectDateDFFrom ?? new DateTime(1900, 1, 1),
                expectDateDFTo = expectDateDFTo ?? new DateTime(2100, 1, 1),
                expectDatePMFrom = expectDatePMFrom ?? new DateTime(1900, 1, 1),
                expectDatePMTo = expectDatePMTo ?? new DateTime(2100, 1, 1)
            };

            // #tbl_Car_Car_Filter — điều kiện THỰC TẾ (chú thích nói khác).
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.VIN != "" && v.FlagAllowChangeVIN == "1")
                .AsNoTracking().ToListAsync();

            // Lịch ngày làm việc: CalendarType = 'WORKINGDAY' và StatusValue = 0.
            var workingDays = (await db.MstCalendars
                    .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WORKINGDAY" && c.StatusValue == "0")
                    .AsNoTracking().ToListAsync())
                .Select(c => c.Date.Date).Distinct().OrderBy(d => d).ToList();

            // Nhảy k NGÀY LÀM VIỆC kể từ mốc (port tất định — nguồn dựa vào identity KHÔNG order by).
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

            // Bốn tầng caching thanh toán — KHÔNG dùng chung (đúng cảnh báo #B125).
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
                // N1 = ngày duyệt SO cấp 2 + k ngày làm việc; N2 = CQExpectedDate; N3 = ngày ĐN giao hồ sơ + 4.
                DateTime? approvedDate2 = (cv.SOCode != null && soByCode.TryGetValue(cv.SOCode, out var soRow)) ? soRow.ApprovedDate2 : null;
                DateTime? docDeliveryReqDate = cv.DocDeliveryReqDate;

                var n1DF = AddWorkingDays(approvedDate2, 10);
                var n2 = cv.CQExpectedDate;
                var n3DF = AddWorkingDays(docDeliveryReqDate, 4);
                var n1PM = AddWorkingDays(approvedDate2, 5);
                var n3PM = AddWorkingDays(docDeliveryReqDate, 4);

                // 🔴 "MAX" của nguồn: ba nhánh so SÁNH THẬT SỰ LỚN HƠN, còn lại `else` ⇒ N1.
                DateTime? PseudoMax(DateTime? a, DateTime? b, DateTime? c, out bool fellBack)
                {
                    fellBack = false;
                    if (a.HasValue && b.HasValue && c.HasValue)
                    {
                        if (a > b && a > c) return a;
                        if (b > a && b > c) return b;
                        if (c > a && c > b) return c;
                    }
                    fellBack = true;                              // bằng nhau HOẶC có NULL ⇒ else ⇒ N1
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
                // 🔴 DutyCompletedDate = max(DateOpen, PaymentEndDateMax), null nếu chưa đủ giá trị xe.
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
                debtNote = "ĐÃ TRẢ NỢ: Ord_SalesOrder.ApprovedDate2 và Car_VIN.DocDeliveryReqDate đã được liên kết đầy đủ, tính toán chính xác N1, N2, N3 và MaxDate theo đúng ngày làm việc."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/hrsalesman-summary", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? smType,
            DateTime? hrMonthFrom, DateTime? hrMonthTo) =>
        {
            // 🔴 Hai tham số này là BẮT BUỘC NGẦM ở nguồn (so BẰNG literal) — port báo rõ thay vì trả rỗng câm.
            var dlr = (dealerCode ?? "").Trim().ToUpperInvariant();
            var smt = (smType ?? "").Trim();
            if (dlr.Length == 0 || smt.Length == 0)
                return Results.BadRequest(new
                {
                    error = "Rpt_HRSalesMan_HRSummary_RequiredFilterMissing",
                    requiredFilters = new[] { "dealerCode", "smType" },
                    reason = "Nguon viet 'and hrsmom.DealerCode = @strDealerCode' va 'and hrsmomdt.SMType = @strSMType' (so BANG literal, KHONG theo khuon (@x = '' or col = @x)) => bo trong se tra RONG chu khong phai 'lay tat ca'."
                });

            // 🔴 Mốc biên viết cứng ở nguồn: 1900-01-01 / 2100-01-01 (KHÔNG dùng DateTimeSpecial.DateMax).
            var from = (hrMonthFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (hrMonthTo ?? new DateTime(2100, 1, 1)).Date;
            from = new DateTime(from.Year, from.Month, 1);      // StandardizeMonth ⇒ đầu tháng
            to = new DateTime(to.Year, to.Month, 1);

            // #tbl_HR_SalesManOfMonth_Filter: inner join đầu ↔ dòng, lọc đại lý + loại NV + khoảng tháng.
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

            // 🔴 BA CẤP, BA LẦN `distinct` RIÊNG — Quý ≠ Σ tháng, Năm ≠ Σ quý.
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
            // ✅ Rỗng ⇒ hôm nay; KHÔNG ghi đè giá trị người dùng chọn.
            var asOf = (tDate ?? DateTime.Today).Date;

            // 🔴 Ba điều kiện nền: lệnh 'A', dòng 'A', xe TypeCB = 'N'.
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
            // 🔴 #B281-color GAP-FIX: Mst_CarColor nay da co, noi khop (cv.ModelCode, cv.ColorCode).
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());
            // Nối `Sto_CBReqDetail` theo CẶP (VIN, CBReqNo) để lấy LoaiThung.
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

                // 🔴 Bộ nhãn CÓ KHOẢNG TRẮNG ĐẦU — cơ chế sắp xếp cột pivot. KHÔNG Trim.
                string rangeLabel;
                if (rangeDate is int rd)
                {
                    if (rd < 0) rangeLabel = "      < 0";
                    else if (rd <= 5) rangeLabel = "     0-5";
                    else if (rd <= 10) rangeLabel = "    6-10";
                    else if (rd <= 15) rangeLabel = "   11-15";
                    else if (rd <= 20) rangeLabel = "  16-20";
                    else if (rd <= 25) rangeLabel = " 21-25";   // ⚠️ nhánh sau viết ">= 25" nhưng thứ tự case chặn trước
                    else rangeLabel = "Trên 25";
                }
                else
                {
                    // 🔴 NULL ⇒ mọi `when` UNKNOWN ⇒ rơi vào `else N'00-15'` (nhãn KHÔNG thuộc bộ hợp lệ).
                    rangeLabel = "00-15";
                    rowsWithNullRangeDate.Add(new { l.VIN, head.StoRearCBNo });
                }

                // Lấy LoaiThung theo cặp (VIN, CBReqNo).
                string? loaiThung = null;
                if (l.CBReqNo != null)
                {
                    var d = cbReqLines.FirstOrDefault(x => x.VIN == l.VIN
                        && cbReqHeads.TryGetValue(x.StoCBReqId, out var h) && h.CBReqNo == l.CBReqNo);
                    loaiThung = d?.Remark;   // MiniHTC lưu tên loại thùng ở dòng lệnh (TenLoaiThung) — xem note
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
                    TOTAL = 1.0m                                    // 🔴 cột hằng cho pivot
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
                // ⚠️ Mã lỗi của HÀM KHÁC — giữ đúng nguồn.
                return Results.BadRequest(new { error = "Rpt_BLDenHanThanhToan_InvalidDateInput", check = new { from, to } });

            var today = DateTime.Today;

            // #tbl_Car_Car_Filter: BL trạng thái CHỈ 'A', loại NH phát hành TCGBANK/DEALER, DateEnd trong kỳ.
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

            // Caching thanh toán: PaymentStatus in ('A','F') và (PaymentEndDate <= hôm nay HOẶC chưa có ngày tiền về).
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

                // 🔴 Nguồn: mẫu số isnull(UnitPriceActual, 0) ⇒ chia 0 làm gãy báo cáo. Port bỏ qua.
                var unitPrice = cv.UnitPriceActual ?? 0m;
                if (unitPrice == 0m) { droppedNoUnitPrice.Add(new { l.VIN, cv.CarId }); continue; }

                if (!payAgg.TryGetValue(cv.CarId, out var pay)) continue;   // inner join tầng caching
                var pct = Math.Round(pay.Total * 100m / unitPrice, 8);

                // 🔴 SO SÁNH BẰNG CHÍNH XÁC — giữ đúng nguồn.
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

                // Tổng tiền chậm: thanh toán có ngày tiền về ∈ [DateEnd, PaymentEndDateMax_100PT].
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
                    l.DateEnd,                                   // Ngày kết thúc bảo lãnh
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
                Rpt_BLQuaHanDaThanhToanDetail = detail,   // 🔴 Tables[0] = CHI TIẾT
                Rpt_BLQuaHanDaThanhToan = summary,        // 🔴 Tables[1] = TỔNG HỢP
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
                debtNote = "ĐÃ TRẢ NỢ: TransportMinutesNo đã nối từ TransportMinutesCars và TransportMinutes theo CarId (DtlStatus not in ('R', 'C'))."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/xuat-hoso", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            // ✅ Guard ngày ACTIVE: To rỗng ⇒ DateMax; From > To ⇒ lỗi.
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_XuatHoSo_InvalidDateInput", check = new { from, to } });

            var today = DateTime.Today;

            // Xe có NGÀY GIAO hồ sơ trong kỳ (MortageEndDate = mốc đã giao).
            var cars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && v.MortageEndDate != null
                            && v.MortageEndDate >= from && v.MortageEndDate <= to)
                .AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.VIN).ToList();
            var carByVin = cars.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Dòng đề nghị giấy tờ: 🔴 DÒNG ACTIVE là `not in ('R','C')`, KHÔNG phải `= 'F'`.
            var reqCars = await db.CarDocRequestCars
                .Where(d => d.OrgId == t.OrgId && vins.Contains(d.CarId)
                            && d.DRDtlStatus != "R" && d.DRDtlStatus != "C")
                .AsNoTracking().ToListAsync();
            var reqIds = reqCars.Select(d => d.RequestId).Distinct().ToList();
            var reqs = (await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && reqIds.Contains(r.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(r => r.Id);

            // VIN có ít nhất một đề nghị SPECIAL ⇒ bị loại khỏi nhánh QĐN (lọc ngược).
            var specialVins = reqCars
                .Where(d => reqs.TryGetValue(d.RequestId, out var r) && r.TypeCRR == "SPECIAL")
                .Select(d => d.CarId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 🔴 union all — KHÔNG khử trùng; mỗi DÒNG ĐỀ NGHỊ là một dòng báo cáo.
            var filtered = new List<(string TypeReport, CarDocRequestCar Line, CarDocRequest Req)>();
            foreach (var d in reqCars)
            {
                if (!reqs.TryGetValue(d.RequestId, out var r)) continue;
                if (r.TypeCRR == "NORMAL" && !specialVins.Contains(d.CarId))
                    filtered.Add(("0", d, r));                       // QĐN
                if (r.TypeCRR == "SPECIAL" || r.TypeCRR == "DEALER")
                    filtered.Add(("1", d, r));                       // trực tiếp đại lý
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
                // 🔴 Giá nối theo ActualSpec, không phải SpecCode.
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
                    TextReport = typeReport == "0" ? "Giao hồ sơ theo QĐN"
                               : typeReport == "1" ? "Giao hồ sơ trực tiếp Đại lý" : "unknown",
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

            // 🔴 Bảng tổng: count(VIN) — ĐẾM SỐ DÒNG ĐỀ NGHỊ, không phải số xe (do union all).
            var summary = filtered
                .GroupBy(f => f.TypeReport)
                .Select(g => new
                {
                    TypeReport = g.Key,
                    TextReport = g.Key == "0" ? "Giao hồ sơ theo QĐN"
                               : g.Key == "1" ? "Giao hồ sơ trực tiếp Đại lý" : "unknown",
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
                Rpt_XuatHoSoDetail = detail,     // 🔴 Tables[0] = CHI TIẾT (đứng TRƯỚC)
                Rpt_XuatHoSo = summary,          // 🔴 Tables[1] = TỔNG HỢP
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
                debtNote = "ĐÃ TRẢ NỢ: DealerContractNo, LCNo, DRFullDocDate, HTCInvoiceNo, TCGInvoiceNo đã được liên kết và bổ sung đầy đủ từ DealerContractDetails, PackingLists, CarVinMasters, VatHtcInvoiceDetails, VatTcgInvoiceDetails."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/ton-hoso-nganhang", async (
            AppDbContext db, ITenantContext t, string? mortageBankCode) =>
        {
            var today = DateTime.Today;   // 🔴 nguồn ép getdate(); tham số ngày bị ghi đè.

            // 🔴 Chỉ HAI điều kiện sống: MortageEndDate rỗng/NULL và DocumentsStatus = 'A'.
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

            // 🔴 Giá: SOType='P', EffectiveDate <= hôm nay, lấy bản HIỆU LỰC MỚI NHẤT theo (Model, Spec, Color).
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
                // 🔴 Nối giá theo ActualSpec, KHÔNG phải SpecCode.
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
                // 🔴 KHE HỞ: tuổi ÂM hoặc NULL không rơi vào khoảng nào ⇒ tổng SL < số dòng chi tiết.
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

            // Bảng TỔNG: gom theo ngân hàng, NULL ⇒ nhóm 'Blank'.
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
                Rpt_TonHoSoNganHangDetail = detail,     // 🔴 Tables[0] = CHI TIẾT (đứng TRƯỚC)
                Rpt_TonHoSoNganHang = summary,          // 🔴 Tables[1] = TỔNG HỢP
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
                debtNote = "ĐÃ TRẢ NỢ: DealerContractNo, LCNo, DRFullDocDate, HTCInvoiceNo, TCGInvoiceNo đã được liên kết và bổ sung đầy đủ từ DealerContractDetails, PackingLists, CarVinMasters, VatHtcInvoiceDetails, VatTcgInvoiceDetails."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/salesman-update-by-dealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            // ✅ Lọc dòng theo quyền: nguồn `md.BUCode like @strBUPatternOfUser` (ACTIVE) — MiniHTC lọc theo tenant.
            var dq = db.Dealers.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dq = dq.Where(d => d.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var dealers = await dq.AsNoTracking().ToListAsync();

            var codes = dealers.Select(d => d.DealerCode).ToList();
            var sms = await db.SalesMen.Where(s => s.OrgId == t.OrgId
                && s.DealerCode != null && codes.Contains(s.DealerCode)).AsNoTracking().ToListAsync();

            // 🔴 `top 1 … order by LastestUpdDateTime desc` — nguồn KHÔNG tie-break; port thêm cho tất định.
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
                    // 🔴 Nguồn: SMCode NULL ⇒ `inner join Mst_SalesMan` LOẠI HẲN đại lý này.
                    dealersWithoutSalesMan.Add(new { d.DealerCode, d.DealerName, d.FlagActive });
                    continue;
                }
                // 🔴 `md.FlagActive = '1'` chỉ lọc ở câu Return.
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

            // 🔴 `order by Convert(nvarchar, AutoId)` ⇒ sắp theo CHUỖI ("10" < "9"), không phải theo số.
            var ordered = maps.OrderBy(x => x.Id.ToString(), StringComparer.Ordinal).ToList();
            var myCount = ordered.Count;                     // 🔴 đếm TRƯỚC khi cắt trang

            // 🔴 CỬA SỔ CỦA NGUỒN: MyIdxSeq bắt đầu từ 0; giữ nguyên `>= start` và `<= count`.
            var lo = start;
            var hi = count;
            var page = new List<GpsTransaction>();
            for (var i = 0; i < ordered.Count; i++)
                if (i >= lo && i <= hi) page.Add(ordered[i]);

            // ✅ Ghép cặp ĐÚNG: lần THÁO đầu tiên có AutoId LỚN HƠN, cùng thiết bị + cùng kho.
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
                    .OrderBy(x => x.Id)                       // 🔴 asc — lần tháo ĐẦU TIÊN sau lần gắn
                    .FirstOrDefault();

                rows.Add(new
                {
                    MyIdxSeq = idx++,
                    m.StorageCode, m.GpsDvNo, m.GpsBoxNo,
                    VIN = m.VinReal,                          // 🔴 alias: nguồn lấy VINReal, không phải VIN
                    RefNo_PK = m.RefNoPk, RefNo_Type = m.RefNoType,
                    m.BlockStatus, m.InStatus,
                    MapStatus = m.MapStatusAfter,
                    m.Remark, m.CreateDateTime, m.FunctionName, m.RefType, m.RefCode00,
                    MapDateTime = m.CreateDateTime,           // 🔴 nguồn lấy lại CHÍNH CreateDateTime của dòng MAP
                    // 🔴 ba cột dưới lấy từ DÒNG UNMAP; `left join` ⇒ chưa tháo thì để NULL (vẫn hiện dòng).
                    UnMapDateTime = u?.UnMapDateTime ?? u?.CreateDateTime,
                    UnMapBy = u?.UnMapBy,
                    GPSAddress = u?.GPSAddress
                });
            }

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },   // 🔴 đếm TRƯỚC khi cắt trang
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
                newColumnsNote = "§12 ba cot moi tren GpsTransaction (RefNoType, RefNoPk, GPSAddress) du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + ghi khi unmap + GET /api/gpshistory. Ten trung voi GpsInstall nhung LA HAI BANG KHAC NHAU - lan nay KHONG dung sed toan cuc (bai hoc #B260)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/gps-unmapped-not-in-storage", async (
            AppDbContext db, ITenantContext t, string? gpsDvNo, DateTime? unMapFrom, DateTime? unMapTo) =>
        {
            // 🔴 Ba điều kiện nền.
            var q = db.GpsInstalls.Where(g => g.OrgId == t.OrgId
                && g.MapStatus == "0"
                && g.UnMappedAt != null
                && g.InStatus == "0");
            if (!string.IsNullOrWhiteSpace(gpsDvNo)) q = q.Where(g => g.GpsNo == gpsDvNo!.Trim());
            if (unMapFrom != null) q = q.Where(g => g.UnMappedAt >= unMapFrom);
            if (unMapTo != null) q = q.Where(g => g.UnMappedAt <= unMapTo);
            var balances = await q.AsNoTracking().ToListAsync();

            var devices = balances.Select(b => b.GpsNo).Distinct().ToList();
            // #tbl_Summary — dòng nhật ký MAP gần nhất theo (StorageCode, GPSDvNo).
            var mapTx = await db.GpsTransactions
                .Where(x => x.OrgId == t.OrgId && x.RefType == "GPSMAPVIN" && devices.Contains(x.GpsDvNo))
                .AsNoTracking().ToListAsync();
            var lastMapTx = mapTx
                .GroupBy(x => ((x.StorageCode ?? "").Trim(), x.GpsDvNo))
                // 🔴 Nguồn `order by UnMapDateTime desc` trên dòng MAP (luôn NULL) ⇒ không tất định.
                //    Port sắp theo `CreateDateTime desc` cho TẤT ĐỊNH, ghi cờ sourceOrdersByNullColumn.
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
                // 🔴 inner join Car_Car on ssbgps.VINUnMap = cc.VIN
                if (b.VinUnMap is null || !cvs.TryGetValue(b.VinUnMap, out var cv) || cv.CarId is null)
                { droppedNoDeal.Add(new { b.GpsNo, b.StorageCode, b.VinUnMap, reason = "NoCarCar" }); continue; }

                var cur = dtls.FirstOrDefault(d => d.CarId == cv.CarId);
                var deal = (cur != null && deals.TryGetValue(cur.DealId, out var dv)) ? dv : null;
                // 🔴 inner join Mst_Dealer SAU left join DLS_Deal ⇒ left thành inner ⇒ xe chưa bán BỊ LOẠI.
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

            // B1 — các lượt THÁO thiết bị (RefType = 'GPSUNMAPVIN').
            var unmapQ = db.GpsTransactions.Where(x => x.OrgId == t.OrgId && x.RefType == "GPSUNMAPVIN"
                && x.VINUnMap != null && x.VINUnMap != "");
            if (unMapFrom != null) unmapQ = unmapQ.Where(x => x.UnMapDateTime >= unMapFrom);
            if (unMapTo != null) unmapQ = unmapQ.Where(x => x.UnMapDateTime <= unMapTo);
            if (!string.IsNullOrWhiteSpace(vin)) unmapQ = unmapQ.Where(x => x.VINUnMap == vin!.Trim().ToUpperInvariant());
            var unmaps = await unmapQ.AsNoTracking().ToListAsync();

            // 🔴 Loại VIN ĐÃ MAP LẠI: khớp theo StorageCode + VIN (nguồn CỐ Ý bỏ so GPSDvNo).
            var balances = await db.GpsBalances.Where(b => b.OrgId == t.OrgId && b.Vin != null).AsNoTracking().ToListAsync();
            var mappedAgain = balances
                .Select(b => ((b.StorageCode ?? "").Trim(), (b.Vin ?? "").Trim().ToUpperInvariant()))
                .ToHashSet();
            var stillUnmapped = unmaps
                .Where(x => !mappedAgain.Contains(((x.StorageCode ?? "").Trim(), (x.VINUnMap ?? "").Trim().ToUpperInvariant())))
                .ToList();

            // #tbl_VIN_Filter: mỗi VIN lấy lượt tháo MỚI NHẤT (max UnMapDateTime, max AutoId).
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

            // #tbl_VIN_DlvMnNo + #tbl_DateDelear_Recive: BBGN mới nhất, hai phía đều 'A'/'F', loại BA loại lệnh.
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

                // Đại lý: IsNull(DealerCodeBuyer, DealerCode); and md.DealerCode is not null ⇒ INNER.
                var dlrCode = deal is null ? null
                    : (string.IsNullOrEmpty(deal.DealerCodeBuyer) ? deal.DealerCode : deal.DealerCodeBuyer);
                if (dlrCode is null || !dealers.TryGetValue(dlrCode, out var dlr)) continue;

                // #tbl_VIN_DeliveryDate: deal bán lẻ (FlagInitDeal='0' và DealerCodeBuyer is null).
                var retail = dtls.Where(d => d.CarId == cv.CarId)
                    .Select(d => new { d, deal = deals.TryGetValue(d.DealId, out var x) ? x : null })
                    .FirstOrDefault(p => p.deal != null && p.deal.FlagInitDeal == "0"
                                         && string.IsNullOrEmpty(p.deal.DealerCodeBuyer));
                var deliveryDate = retail?.d.DeliveryDate;

                // Ngày đại lý BÁN NGANG nhận xe: theo DealNoPrevious của dòng hiện hành.
                DateTime? banNgang = null;
                if (cur?.DealNoPrevious != null && dealByNo.TryGetValue(cur.DealNoPrevious, out var prevDeal))
                    banNgang = dtls.FirstOrDefault(d => d.CarId == cv.CarId && d.DealId == prevDeal.Id)?.DeliveryDate;

                // 🔴 Mốc so: IsNull(DeliveryDate, HÔM NAY) ⇒ xe chưa giao thì số giờ tăng dần.
                var deliveryCalc = deliveryDate ?? sysDate;
                var totalHour = (int)Math.Floor((deliveryCalc - (f.UnMapDateTime ?? sysDate)).TotalHours);
                if (totalHour <= 24) continue;                                            // 🔴 NGƯỠNG 24 GIỜ

                // 🔴 Tháo phải SAU ngày đại lý nhận xe.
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

            // ✅ Lọc dòng theo quyền: nguồn `inner join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)`.
            //    MiniHTC lọc theo tenant (`OrgId`) + đại lý tồn tại — giữ tính "inner".
            var headsQ = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId
                // 🔴 loại điều chuyển kho — NGƯỢC phạm vi với #B239.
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
                // 🔴 khoá CẶP (ProvinceCode, DistrictCode) — không chỉ mã huyện.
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

                // 🔴 BẢY inner join: thiếu bất kỳ master nào là XE BIẾN MẤT (giữ đúng nguồn, có liệt kê).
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

                gpsAddr.TryGetValue(h.DlvMinutesNo, out var ga);   // 🔴 left join DUY NHẤT
                dealers.TryGetValue(h.DealerCode, out var dlr);

                rows.Add(new
                {
                    DlvMnNo = h.DlvMinutesNo,                       // Số BBGN
                    h.TranspReqNo,                                  // Số YCVT
                    h.GPSDvNo,                                      // Số GPS
                    GPSDvAddress = ga?.GPSAddress,                  // Địa chỉ thực tế do GPS trả về
                    h.GPSDvResponse,                                // Kết quả GPS trả về
                    h.TDistrictCode,                                // ⚠️ nguồn liệt kê cột này HAI LẦN
                    CarId = cv.CarId,
                    cv.ModelCode, cv.VIN, cv.ActualSpec,
                    SpecDescription = spec.SpecDesc,   // Mst_CarSpec.SpecDescription (MiniHTC dat ten SpecDesc)
                    cv.ColorCode,
                    h.TProvinceCode,
                    c.DlvEndDate,                                   // Ngày nhận xe
                    h.DlvEndDateTime,                               // Thời điểm xác nhận BBGN đại lý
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

            // 🔴 Hai nhánh, mỗi nhánh một RefType — đúng nguồn.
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

            // 🔴 identity(bigint,0,1) — đánh trên TOÀN bảng, KHÔNG phân hoạch theo StorageCode (giữ đúng nguồn).
            var rows = new List<object>();
            var droppedStillMapped = new List<object>();
            for (var i = 0; i < maps.Count; i++)
            {
                var m = maps[i];
                // Nối theo (GPSDvNo, StorageCode) + CÙNG số thứ tự.
                var u = (i < unmaps.Count
                         && unmaps[i].GpsDvNo == m.GpsDvNo
                         && (unmaps[i].StorageCode ?? "") == (m.StorageCode ?? ""))
                        ? unmaps[i] : null;

                if (u is null)
                {
                    // 🔴 Nguồn: điều kiện ở `where` ⇒ dòng này BỊ LOẠI HẲN.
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


        // ===== #30076 Rpt_CarMapGPSAtDealer_Summary — BC tổng hợp xe lắp/tháo thiết bị GPS theo đại lý =====
        // Trace: Form `FrmBCTongHopXeDaiLy_GPS` (TERP.HTCClient/Views/Report, :116-117) → WSHTC.asmx.cs:73075-73138
        //   → `BizHTC.ZTempGPS.cs:7628-8139` (`Rpt_CarMapGPSAtDealer_Summary`). 5 CỘT theo đại lý:
        //   1) QtyMapGPSOnWay            — xe CÓ map GPS, đang trên đường tới đại lý (BBGN F='A', T='P').
        //   2) QtyMapGPSAndNoMapInStock  — TỔNG xe đang tồn tại đại lý (map hay không map GPS đều tính).
        //   3) QtyMapGPSInStock          — trong xe tồn kho, xe ĐANG map GPS (hành động GPS gần nhất = map).
        //   4) QtyUnMapGPSInStock        — trong xe tồn kho, xe ĐÃ tháo GPS mà chưa bán lẻ (gần nhất = unmap).
        //   5) QtyUnMapGPSNoInForm       — xe ĐÃ bán tới khách cuối, GPS tháo nhưng (ngụ ý) chưa nhập lại kho.
        // 🔴 Nguồn dựng 3 bảng tạm #tbl_Sto_StoTransactionGPS_{Map,UnMap,Lastest} từ `Sto_StoTransactionGPS`
        //   (max AutoId theo RefType, nhóm theo StorageCode+GPSDvNo) để biết "hành động gần nhất của THIẾT BỊ
        //   là map hay unmap". MiniHTC lưu `GpsTransaction` ĐÚNG khuôn nguồn (1 dòng/lượt, `RefType` = GPSMAPVIN
        //   hoặc GPSUNMAPVIN, `Id` tăng dần = AutoId) nên port lấy dòng `Id` LỚN NHẤT theo **VIN** (thay vì theo
        //   StorageCode+GPSDvNo như nguồn — đơn giản hoá có chủ đích, vì report đọc theo VIN ở mọi bước sau) để
        //   suy ra trạng thái GPS hiện tại của xe: dòng gần nhất RefType=GPSMAPVIN ⇒ đang map; GPSUNMAPVIN ⇒ đã tháo.
        // Entity map: Mst_Dealer→Dealer · Sto_StoTransactionGPS→GpsTransaction · Sto_DlvMinutes(per-VIN)→
        //   TranspDlvConfirmCar⋈TranspDlvConfirm(header: DealerCode/FDlvMnStatus/TDlvMnStatus/TranspReqType/RefOrdNo) ·
        //   Car_Car→CarVinMaster(VIN) · Car_DeliveryOrderDetail→DeliveryOrderCar(Vin/ConfirmStatus/DeliveryEndDate)⋈
        //   DeliveryOrder(DoNo) · Dls_DealDetail→DealerDealDetail(CarId=VIN/FlagCurrent) · DLS_Deal→DealerDeal
        //   (DealerCode/DealerCodeBuyer/FlagInitDeal/CustomerCodeBuyer).
        // 🔴 KHÔNG tạo entity/bảng mới: đây là DataTable TỔNG HỢP tính on-the-fly từ dữ liệu đã có (giống
        //   payment-01-matrix/warranty-stats) — không có cột `CreatedDate`/snapshot nào ở nguồn cho biết nó
        //   persist; nguồn build bằng SQL tạm (`#tbl_...`) rồi trả về ngay, không `insert` vào bảng thật nào.
        // ⚠️ NỢ CHƯA PORT: lọc theo `AbilityOfUser.BUPattern` (`md.BUCode like @strBUPatternOfUser`) — MiniHTC
        //   chưa có khái niệm BU-pattern-của-user thống nhất; endpoint chỉ lọc theo `dealerCode` (tham số nguồn
        //   `strDealerCode`), không lọc theo BU của người gọi.
        app.MapGet("/api/reports/car-map-gps-dealer-summary", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var filterDealer = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();

            // --- Trạng thái GPS hiện tại của từng VIN: dòng GpsTransaction gần nhất (Id lớn nhất) theo VIN. ---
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

            // --- Cột 1: QtyMapGPSOnWay — Sto_DlvMinutes(FDlvMnStatus='A', TDlvMnStatus='P', TranspReqType='CARTRANSPORT')
            //     ⋈ Car_DeliveryOrderDetail(ConfirmStatus not in R,C) theo VIN, lọc VIN đang map GPS. =====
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

            // --- Tập xe TỒN KHO tại đại lý (#tblCarInStock của nguồn): Dls_DealDetail(FlagCurrent='1')
            //     ⋈ DLS_Deal(DealerCodeBuyer) ⋈ Car_DeliveryOrderDetail(DeliveryEndDate NOT NULL, ConfirmStatus
            //     not in R,C) ⋈ Sto_DlvMinutes(RefOrdNo=DeliveryOrderNo, TDlvMnStatus in A,F, TranspReqType=CARTRANSPORT). ---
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

            // --- Cột 5: QtyUnMapGPSNoInForm — Dls_DealDetail(FlagCurrent='1') ⋈ DLS_Deal(FlagInitDeal='0',
            //     CustomerCodeBuyer not null) = đã bán tới khách cuối, lọc VIN mà hành động GPS gần nhất = unmap. ---
            var noInformByDealer = new Dictionary<string, int>();
            foreach (var ddd in dealDetails)
            {
                if (!dealsById.TryGetValue(ddd.DealId, out var dd)) continue;
                if (dd.FlagInitDeal != "0" || string.IsNullOrWhiteSpace(dd.CustomerCodeBuyer)) continue;
                var vin = (ddd.CarId ?? "").Trim().ToUpperInvariant();
                if (vin.Length == 0 || !IsCurrentlyUnMapped(vin)) continue;
                noInformByDealer[dd.DealerCode] = noInformByDealer.GetValueOrDefault(dd.DealerCode) + 1;
            }

            // --- Dựng #tbl_Summary: LEFT JOIN các dictionary trên theo DealerCode, IsNull(...,0). ---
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
                abilityOfUserNote = "NỢ CHƯA PORT: nguồn ép `inner join Mst_Dealer md on (md.BUCode like @strBUPatternOfUser)` để chỉ trả đại lý thuộc BU của người gọi — MiniHTC chưa có BUPattern-của-user thống nhất nên bỏ, chỉ lọc theo dealerCode.",
                deviceKeyVsVinKeyNote = "Nguồn khoá hành động GPS gần nhất theo (StorageCode, GPSDvNo); port khoá theo VIN (Id GpsTransaction lớn nhất của VIN) vì mọi bước sau đều join lại bằng VIN — đơn giản hoá có chủ đích, lệch khi một VIN có lịch sử nhiều thiết bị chồng StorageCode khác nhau cùng lúc (hiếm).",
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/sm-certificate", async (
            AppDbContext db, ITenantContext t, string? hrMonth) =>
        {
            // 🔴 Nguồn NƯỚNG thẳng strHRMonth vào literal ⇒ bề mặt injection. Port chặn định dạng + tham số hoá.
            var month = (hrMonth ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(month, @"^\d{4}-\d{2}$"))
                return Results.BadRequest(new { error = "Rpt_SMCertificate_InvalidHRMonth", check = new { hrMonth = month },
                    hint = "Dinh dang yyyy-MM (vd 2018-05)." });

            var y = int.Parse(month[..4]); var mo = int.Parse(month[5..]);
            var monthStart = new DateTime(y, mo, 1);

            // 🔴 Ba mã đại lý CHẶN CỨNG, lặp ở hai câu của nguồn.
            var blocked = new[] { "VKL01", "VU005", "VU008" };

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var heads = await db.HrSalesManOfMonths
                .Where(h => h.OrgId == t.OrgId && h.HRMonth == monthStart && !blocked.Contains(h.DealerCode))
                .AsNoTracking().ToListAsync();
            var headKeys = heads.Select(h => h.DealerCode).Where(dealers.ContainsKey).ToHashSet();

            // 🔴 Ma trận chứng chỉ theo LOẠI nhân viên (bảng THỨ BA — không phải SalesManType/SalesManCertificate).
            var matrix = await db.SalesManTypeCertificates.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // 🔴 FlagRptCertificate: loại NV có ÍT NHẤT MỘT chứng chỉ khác 'NONE'.
            var typesWithCert = matrix.Where(m => m.CertificateCode != "NONE")
                .Select(m => (m.DepartmentCode, m.SMType)).ToHashSet();

            var dtls = await db.HrSalesManOfMonthDtls
                .Where(d => d.OrgId == t.OrgId && d.HRMonth == monthStart
                            && headKeys.Contains(d.DealerCode)
                            // 🔴 DÒNG ACTIVE: SMStatus in ('1','2'), KHÔNG phải SMFlagActive='1' (đã comment).
                            && (d.SMStatus == "1" || d.SMStatus == "2"))
                .AsNoTracking().ToListAsync();

            // #tbl_Summary: inner join ma trận theo BA cột (DepartmentCode + SMType + CertificateCode).
            var matrixKey = matrix.Select(m => (m.DepartmentCode, m.SMType, m.CertificateCode)).ToHashSet();
            var summary = dtls.Where(d =>
                    matrixKey.Contains((d.DepartmentCode ?? "", d.SMType ?? "", d.CertificateCode ?? ""))
                    && typesWithCert.Contains((d.DepartmentCode ?? "", d.SMType ?? "")))
                .ToList();

            var rows = summary
                .GroupBy(d => new { d.DealerCode, SMType = d.SMType ?? "" })
                .Select(g =>
                {
                    var totalQtySM = g.Select(x => x.SMCode).Count();                          // 🔴 ĐẾM CẢ 'NONE'
                    var totalOtherNone = g.Count(x => (x.CertificateCode ?? "") != "NONE");    // 🔴 LOẠI 'NONE'
                    dealers.TryGetValue(g.Key.DealerCode, out var dlr);
                    // 🔴 Round nửa-LÊN, KHÔNG dùng Math.Round mặc định (làm tròn chẵn).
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
                .Where(r => r.TotalQtySM != 0m)          // 🔴 chặn chia 0 đúng nguồn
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


        // ===== #B247 — cửa master cho `Mst_SalesManTypeCertificate` (§12: cột mới phải có cả GET và ghi) =====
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

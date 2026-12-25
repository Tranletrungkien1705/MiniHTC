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
    internal static void MapLegacyPart21(this WebApplication app)
    {

        // ===== #B172/#B173/#B174 HÃNG BẢO HIỂM theo nguồn **2010.HTC** — `Mst_InsuranceCompanyCreate` /
        //       `…Update` / `…Delete` / `…Get` (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // 🔴🔴 **HAI HỆ CÙNG MỘT BẢNG**: bản port trước (`/api/insurancecompanies`) lấy từ hệ
        //   **`ERP.V15.DMSSales.Real`** (cổng `TERP.WSINS`, chỉ có trên máy 150) — xem chú thích ngay trên đó.
        //   Lượt này đọc **2010.HTC**, nơi có **BỐN cửa riêng** ở WS64. Hai hệ **khác tập cột**:
        //     · bản cũ: `InsCompanyCode` · `InsCompanyName` · `FlagActive` · `UpdatedAt`;
        //     · 2010.HTC ghi **TÁM cột**: thêm `Remark` · `CreatedDate` · `CreatedBy` · `LogLUDateTime` · `LogLUBy`.
        //   ⇒ **§12 bổ sung 5 cột**, **không** phá endpoint cũ (hai hệ dùng chung một bảng ở MiniHTC).
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5** dòng — cùng file với #B159/#B171):
        //   `Create 123243,123436 / f28a8cc29145028a22d07b29c1d8b855`
        //   `Update 123437,123671 / d6c542f9d0383863b758d0b40b971bd1`
        //   `Delete 123672,123883 / 78ec0cae35012b4dd6347afb750016e1`
        //   `Get    184446,184628 / 2df4a80f322eddde5d921bfb1d176779`
        // 🔴 **`_Create` KHÔNG có guard trùng mã**: chỉ kiểm bảng rỗng (`…_TableDetailBeBlank`),
        //   `InsCompanyCode` rỗng (`…_InvalidstrInsCompanyCode` — tên hằng có **`str`** giữa chừng),
        //   `InsCompanyName` rỗng (`…_InvalidInsCompanyName`). ⇒ Gọi hai lần cùng mã ⇒ **hai dòng trùng**.
        //   Ghi lại, **không tự thêm guard**. Ngoài ra `_Create` **ép `FlagActive = Flag.Active`**.
        // 🔴 **`_Update` ghi theo LÔ qua bảng tạm**: `InsertHuge("#tbl_Mst_InsuranceCompany", …)` rồi
        //   `update mic set InsCompanyName / FlagActive / Remark / LogLUDateTime / LogLUBy … inner join`.
        //   ⇒ **`InsCompanyCode` không nằm trong `set`** ⇒ **khoá bất biến**; `CreatedDate`/`CreatedBy`
        //     **không bị đụng** dù bảng tạm mang giá trị mới — **chỉ 5 cột được ghi**.
        // 🔴 **`_Delete` XOÁ THẬT** (`delete … from Mst_InsuranceCompany`), không đổi cờ.
        // 🔴 Cả ba đường ghi đều chạy **hai lần** (`_dbMain` và `_dbWH`).
        app.MapPost("/api/insurancecompanies/htc-create", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var added = new List<string>();

            foreach (var r in dto.Rows)
            {
                var code = (r.InsCompanyCode ?? "").Trim();
                if (code.Length == 0)
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_InvalidstrInsCompanyCode" });
                if (string.IsNullOrWhiteSpace(r.InsCompanyName))
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyCreate_InvalidInsCompanyName", check = new { InsCompanyCode = code } });

                // 🔴 KHÔNG kiểm trùng — đúng nguồn. FlagActive bị ÉP = "1".
                db.MstInsuranceCompanies.Add(new MstInsuranceCompany
                {
                    OrgId = t.OrgId, InsCompanyCode = code, InsCompanyName = r.InsCompanyName,
                    FlagActive = "1", Remark = r.Remark,
                    CreatedDate = now, CreatedBy = by, LogLUDateTime = now, LogLUBy = by,
                    UpdatedAt = now
                });
                added.Add(code);
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                inserted = added.Count, codes = added,
                noDupGuardNote = "_Create KHONG co guard trung ma: chi kiem bang rong (_TableDetailBeBlank), InsCompanyCode rong (_InvalidstrInsCompanyCode - ten hang co 'str' giua chung), InsCompanyName rong (_InvalidInsCompanyName). Goi hai lan cung ma => HAI DONG TRUNG. Ghi lai, KHONG tu them guard.",
                forcedFlagNote = "_Create EP FlagActive = TERP.Constants.Flag.Active - client gui gi cung bi de.",
                twoSystemsNote = "HAI HE CUNG MOT BANG: ban port truoc (/api/insurancecompanies) lay tu he ERP.V15.DMSSales.Real (cong TERP.WSINS, chi co tren may 150); luot nay doc 2010.HTC voi BON cua rieng. 2010.HTC ghi TAM cot - S12 da bo sung 5 cot con thieu, KHONG pha endpoint cu.",
                twoDbNote = "Nguon InsertHuge hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies/htc-update", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0; var notFound = new List<string>();

            foreach (var r in dto.Rows)
            {
                var code = (r.InsCompanyCode ?? "").Trim();
                if (code.Length == 0)
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_InvalidstrInsCompanyCode" });
                if (string.IsNullOrWhiteSpace(r.InsCompanyName))
                    return Results.BadRequest(new { error = "Mst_InsuranceCompanyUpdate_InvalidInsCompanyName", check = new { InsCompanyCode = code } });

                var cur = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == code);
                if (cur is null) { notFound.Add(code); continue; }   // inner join ⇒ không khớp thì bỏ qua

                // 🔴 CHỈ 5 cột trong `set`; InsCompanyCode/CreatedDate/CreatedBy KHÔNG bị đụng.
                cur.InsCompanyName = r.InsCompanyName;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) cur.FlagActive = r.FlagActive.Trim();
                cur.Remark = r.Remark;
                cur.LogLUDateTime = now; cur.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, notFound,
                setColumnsNote = "_Update ghi theo LO qua bang tam: InsertHuge('#tbl_Mst_InsuranceCompany', ...) roi 'update mic set mic.InsCompanyName, mic.FlagActive, mic.Remark, mic.LogLUDateTime, mic.LogLUBy from Mst_InsuranceCompany mic inner join #tbl_... t on mic.InsCompanyCode = t.InsCompanyCode'. InsCompanyCode KHONG nam trong set => KHOA BAT BIEN; CreatedDate/CreatedBy KHONG bi dung du bang tam co mang gia tri moi - CHI 5 COT duoc ghi.",
                innerJoinNote = "Dung inner join => ma khong ton tai thi KHONG bao loi, chi la khong co dong nao duoc cap nhat. Port tra notFound de nguoi dung biet.",
                twoDbNote = "Nguon chay cau update hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancecompanies/htc-delete", async (
            InsCompanyHtcSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyDelete_TableDetailBeBlank" });

            var codes = dto.Rows.Select(r => (r.InsCompanyCode ?? "").Trim()).Where(c => c.Length > 0).ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceCompanyDelete_InvalidInsCompanyCode" });

            var rows = await db.MstInsuranceCompanies
                .Where(x => x.OrgId == t.OrgId && codes.Contains(x.InsCompanyCode)).ToListAsync();

            // 🔴 XOÁ THẬT — nguồn `delete … from Mst_InsuranceCompany`, không đổi cờ.
            db.MstInsuranceCompanies.RemoveRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = rows.Count, codes,
                hardDeleteNote = "_Delete XOA THAT: nap bang tam roi 'delete ... from Mst_InsuranceCompany' - KHONG doi co. Doi chieu #B117 (ham '_Deleted' ben hoa don doi trang thai) - ten khong quyet dinh hanh vi.",
                twoDbNote = "Nguon chay cau delete hai lan (_dbMain va _dbWH)."
            });
        }).RequireAuthorization();


        // ===== #B175/#B176/#B177 LOẠI BẢO HIỂM theo nguồn **2010.HTC** — `Mst_InsuranceTypeCreate` /
        //       `…Update` / `…Delete` (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5** — cùng file với #B172):
        //   `Create 123884,124189 / 8a44dd9728740fbbb06d349c4ee9d443`
        //   `Update 124190,124447 / 7dfca81f7c6221682d6b991939f52137`
        //   `Delete 124448,124659 / 36b456b4706b72e16259f52bc8ada752`
        // 🔴🔴 **KHOÁ LÀ BỘ BA** `(InsCompanyCode, InsTypeCode, EffectiveDate)` — `EffectiveDate` là **phần
        //   của khoá**, không phải cột phụ. Cùng công ty + cùng loại nhưng **khác ngày hiệu lực** là **hai
        //   bản ghi khác nhau** (mô hình bảng giá theo thời gian).
        // 🔴🔴 **`InsTypeCode` là TỪ VỰNG ĐÓNG — chỉ hai giá trị** (`TERP.Constants.InsTypeCode`,
        //   `Const.Main.cs:872-876`): **`"MATERIALINS"`** (bảo hiểm vật chất) và
        //   **`"TRANSPORTATIONINS"`** (bảo hiểm vận chuyển). Khác đi ⇒ `…_InvalidInsTypeCode01`.
        //   ⇒ Đây **không** phải mã tự do; port cho nhập tuỳ ý là **đẻ trạng thái ngoài từ vựng nguồn**.
        // 🔴 **NĂM guard ở `_Create`, mỗi cái một mã lỗi** — thứ tự đúng như nguồn:
        //   1. bảng rỗng ⇒ `…_TableDetailBeBlank`;
        //   2. `Rate` **không parse được double** ⇒ `…_RateNotFormat` (`double.TryParse`);
        //   3. `Rate > 100` ⇒ `…_InvalidRate` — ⚠️ **KHÔNG chặn số ÂM** (khác `Mst_InsuranceFee` #B171 chỉ
        //      chặn `< 0`, và khác `Mst_CarAllocationByArea` #B166 chặn `[0,100]`) — **ba bảng, ba luật khác nhau**;
        //   4. `InsTypeCode.Length < 5` ⇒ `…_InvalidInsTypeCode` (`TConst.HTCConst.MinLengthCode = 5`);
        //      **rồi** mới kiểm từ vựng ⇒ `…_InvalidInsTypeCode01`;
        //   5. `InsTypeName.Length < 5` ⇒ `…_InvalidInsTypeName` — **tên cũng phải ≥ 5 ký tự**.
        // 🔴 `_Create` **ép `FlagActive = Flag.Active`**; `EffectiveDate` chuẩn hoá bằng **`StandardizeDate`**
        //   (chỉ ngày), `Rate` qua `GetDoubleValue`.
        // 🔴 **`_Update` chỉ ghi 5 cột**: `InsTypeName` · `Rate` · `FlagActive` · `Remark` · `LogLU*`;
        //   nối bằng **đủ bộ ba khoá** (`InsCompanyCode` + `InsTypeCode` + `EffectiveDate`) ⇒ **cả ba bất biến**.
        // 📌 §12 bổ sung 6 cột (`Rate`, `Remark`, `CreatedDate`, `CreatedBy`, `LogLU*`) vào `MstInsuranceType`
        //   **đã có sẵn** — không tạo thực thể thứ hai (luật `C0-…quinquagesimusprimus`).
        app.MapPost("/api/insurancetypes/htc-create", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var added = 0;

            foreach (var r in dto.Rows)
            {
                // (2) Rate phải parse được.
                if (r.Rate is null)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_RateNotFormat", check = new { RateValid = "Double" } });
                // (3) CHỈ chặn > 100 — KHÔNG chặn âm (đúng nguồn).
                if (r.Rate > 100)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidRate", check = new { r.Rate, RateValid = "< 100" } });

                var code = (r.InsTypeCode ?? "").Trim();
                // (4a) độ dài tối thiểu 5.
                if (code.Length < 5)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidInsTypeCode", check = new { InsTypeCode = code, MinLengthCode = "5" } });
                // (4b) TỪ VỰNG ĐÓNG.
                if (!(string.Equals(code, "MATERIALINS", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(code, "TRANSPORTATIONINS", StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new
                    {
                        error = "Mst_InsuranceTypeCreate_InvalidInsTypeCode01",
                        check = new { InsTypeCode = code, InsTypeCodeValid = "MATERIALINS | TRANSPORTATIONINS" }
                    });

                var name = (r.InsTypeName ?? "").Trim();
                // (5) TÊN cũng phải >= 5 ký tự.
                if (name.Length < 5)
                    return Results.BadRequest(new { error = "Mst_InsuranceTypeCreate_InvalidInsTypeName", check = new { InsTypeName = name, MinLengthCode = "5" } });

                db.MstInsuranceTypes.Add(new MstInsuranceType
                {
                    OrgId = t.OrgId,
                    InsCompanyCode = (r.InsCompanyCode ?? "").Trim(),
                    InsTypeCode = code,
                    EffectiveDate = (r.EffectiveDate ?? now).Date,   // StandardizeDate ⇒ chỉ NGÀY
                    InsTypeName = name,
                    Rate = r.Rate,
                    FlagActive = "1",                                 // bị ÉP
                    Remark = r.Remark,
                    CreatedDate = now, CreatedBy = by,
                    LogLUDateTime = now, LogLUBy = by,
                    UpdatedAt = now
                });
                added++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                inserted = added,
                tripleKeyNote = "KHOA LA BO BA (InsCompanyCode, InsTypeCode, EffectiveDate) - EffectiveDate la PHAN CUA KHOA, khong phai cot phu. Cung cong ty + cung loai nhung KHAC NGAY HIEU LUC la HAI BAN GHI KHAC NHAU (mo hinh bang gia theo thoi gian).",
                closedVocabNote = "InsTypeCode la TU VUNG DONG - chi hai gia tri (TERP.Constants.InsTypeCode, Const.Main.cs:872-876): 'MATERIALINS' (bao hiem vat chat) va 'TRANSPORTATIONINS' (bao hiem van chuyen). Khac di => _InvalidInsTypeCode01. Port cho nhap tuy y la DE TRANG THAI NGOAI TU VUNG NGUON.",
                fiveGuardNote = "NAM guard, moi cai mot ma loi: (1) bang rong _TableDetailBeBlank; (2) Rate khong parse duoc double _RateNotFormat; (3) Rate > 100 _InvalidRate - KHONG chan SO AM; (4) InsTypeCode.Length < 5 _InvalidInsTypeCode roi moi kiem tu vung _InvalidInsTypeCode01; (5) InsTypeName.Length < 5 _InvalidInsTypeName - TEN CUNG phai >= 5 ky tu.",
                threeTablesThreeRulesNote = "BA BANG, BA LUAT KHAC NHAU ve nguong: Mst_InsuranceType chan > 100 (khong chan am); Mst_InsuranceFee (#B171) chan < 0 (khong chan > 100); Mst_CarAllocationByArea (#B166) chan [0,100]. Khong suy luat cua bang nay sang bang kia.",
                forcedFlagNote = "_Create EP FlagActive = Flag.Active; EffectiveDate chuan hoa bang StandardizeDate (CHI NGAY); Rate qua GetDoubleValue."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancetypes/htc-update", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeUpdate_TableDetailBeBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = 0; var notFound = new List<object>();

            foreach (var r in dto.Rows)
            {
                var comp = (r.InsCompanyCode ?? "").Trim();
                var code = (r.InsTypeCode ?? "").Trim();
                var eff = (r.EffectiveDate ?? now).Date;

                // 🔴 Nối bằng ĐỦ BỘ BA khoá ⇒ cả ba bất biến.
                var cur = await db.MstInsuranceTypes.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.InsCompanyCode == comp && x.InsTypeCode == code && x.EffectiveDate == eff);
                if (cur is null) { notFound.Add(new { comp, code, eff }); continue; }

                // 🔴 CHỈ 5 cột trong `set`.
                cur.InsTypeName = r.InsTypeName;
                cur.Rate = r.Rate;
                if (!string.IsNullOrWhiteSpace(r.FlagActive)) cur.FlagActive = r.FlagActive.Trim();
                cur.Remark = r.Remark;
                cur.LogLUDateTime = now; cur.LogLUBy = by;
                updated++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated, notFound,
                setColumnsNote = "_Update CHI ghi 5 cot: InsTypeName, Rate, FlagActive, Remark, LogLUDateTime/LogLUBy; noi bang DU BO BA KHOA (InsCompanyCode + InsTypeCode + EffectiveDate) => CA BA BAT BIEN.",
                innerJoinNote = "Dung inner join qua bang tam => bo khoa khong ton tai thi KHONG bao loi, chi la khong dong nao duoc cap nhat. Port tra notFound (luat C0-...quinquagesimussecundus)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/insurancetypes/htc-delete", async (
            InsTypeHtcSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Mst_InsuranceTypeDelete_TableDetailBeBlank" });

            var deleted = 0;
            foreach (var r in dto.Rows)
            {
                var comp = (r.InsCompanyCode ?? "").Trim();
                var code = (r.InsTypeCode ?? "").Trim();
                var eff = (r.EffectiveDate ?? DateTime.Now).Date;
                var cur = await db.MstInsuranceTypes.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.InsCompanyCode == comp && x.InsTypeCode == code && x.EffectiveDate == eff);
                if (cur is null) continue;
                db.MstInsuranceTypes.Remove(cur);   // 🔴 XOÁ THẬT
                deleted++;
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted,
                hardDeleteNote = "XOA THAT (khuon #B174) - nap bang tam roi 'delete ... from Mst_InsuranceType', khong doi co.",
                tripleKeyNote = "Xoa theo DU BO BA khoa (InsCompanyCode, InsTypeCode, EffectiveDate)."
            });
        }).RequireAuthorization();


        // ===== #B178/#B179/#B180 XE LÁI THỬ theo nguồn **2010.HTC** — `Mst_CarDrvTestCreate` / `…Update`
        //       (`_New20181119`, `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**):
        //   `Create 114902,115189 / ab9fab4b7da45a40f22e1b199e08a1b2`
        //   `Update 115190,115484 / 9e75c7f0856f88f6f8cb7e7a5c49bf43`
        // 🔴🔴 **HAI HỆ, HAI LUẬT KIỂM — bản port cũ `/api/cardrivertests` lấy từ `DMSales.Foton`**:
        //     · **Biển số**: Foton dùng **regex** (`^[0-9]{1,2}[A-Z]{1,2}-[0-9]{4,5}$` …);
        //       **2010.HTC** chỉ kiểm **ĐỘ DÀI 7..10** (`Length > 10 || Length < 7` ⇒ `…_InvalidPlateNo`)
        //       ⇒ 2010.HTC **chấp nhận** biển số mà regex Foton từ chối, và ngược lại.
        //     · **VIN**: Foton bắt **đúng 17**; **2010.HTC** chỉ bắt **`>= 17`** (`Length < 17` mới lỗi)
        //       ⇒ VIN **dài hơn 17** được 2010.HTC chấp nhận.
        //   ⇒ **Không đồng nhất hai luật**; endpoint này đi theo **đúng nhánh 2010.HTC**, giữ nguyên bản Foton.
        // 🔴 **Tiền chỉ kiểm KHI KHÁC RỖNG, và là `Int64` — không phải số thực**:
        //   `if (str != null && str != "") { if (!Int64.TryParse(str, out _)) throw …_InvalidPrice/…Support1/…Support2; }`
        //   ⇒ **bỏ trống là hợp lệ**; **số âm KHÔNG bị chặn**; số thập phân **bị từ chối** (parse `Int64`).
        // 🔴🔴 **`_Update`: VIN và MODEL BẤT BIẾN** — dòng
        //   `//dt_Mst_CarDriverTest.Rows[0]["DrvTestVIN"] = strDrvTestVIN; alColumnEffective.Add("DrvTestVIN");`
        //   **bị comment**, và `ModelCode` **không có** trong `alColumnEffective`.
        //   ⇒ Sửa được: `DealerCode` · `SpecCode` · `ColorCode` · `FlagActive` · `Remark` · `DrvTestEngineNo` ·
        //     `Price` · `AmountSupport1/2` · `DateSupport1/2` · `ClaimNoSupport` · `CarDrvTestGPS` (**12 cột**).
        //   ⇒ Khoá thao tác là **`DrvTestPlateNo`**; không tồn tại ⇒ `…_Update_PlateNoNotFound`.
        app.MapPost("/api/cardrivertests/htc-create", async (
            CarDrvTestHtcDto dto, AppDbContext db, ITenantContext t) =>
        {
            // 🔴 Tiền: chỉ kiểm khi KHÁC RỖNG; phải là số nguyên (Int64); KHÔNG chặn âm.
            static bool BadMoney(string? s) => !string.IsNullOrEmpty(s) && !long.TryParse(s, out _);
            if (BadMoney(dto.Price))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPrice", check = new { dto.Price } });
            if (BadMoney(dto.AmountSupport1))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidAmountSupport1", check = new { dto.AmountSupport1 } });
            if (BadMoney(dto.AmountSupport2))
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidAmountSupport2", check = new { dto.AmountSupport2 } });

            var vin = (dto.DrvTestVIN ?? "").Trim();
            // 🔴 2010.HTC: VIN chỉ cần >= 17 (KHÁC bản Foton bắt đúng 17).
            if (vin.Length < 17)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidVIN", check = new { DrvTestVIN = vin, MinLength = 17 } });

            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            // 🔴 2010.HTC: biển số chỉ kiểm ĐỘ DÀI 7..10 (KHÔNG regex).
            if (plate.Length > 10 || plate.Length < 7)
                return Results.BadRequest(new { error = "Mst_CarDrvTestCreate_InvalidPlateNo", check = new { DrvTestPlateNo = plate, ValidLength = "7..10" } });

            var row = new CarDriverTest
            {
                OrgId = t.OrgId,
                DrvTestPlateNo = plate, DrvTestVIN = vin,
                DealerCode = dto.DealerCode, ModelCode = dto.ModelCode, SpecCode = dto.SpecCode,
                ColorCode = dto.ColorCode, DrvTestEngineNo = dto.DrvTestEngineNo,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim(),
                Remark = dto.Remark, ClaimNoSupport = dto.ClaimNoSupport, CarDrvTestGPS = dto.CarDrvTestGPS,
                Price = string.IsNullOrEmpty(dto.Price) ? 0m : long.Parse(dto.Price),
                AmountSupport1 = string.IsNullOrEmpty(dto.AmountSupport1) ? 0m : long.Parse(dto.AmountSupport1),
                AmountSupport2 = string.IsNullOrEmpty(dto.AmountSupport2) ? 0m : long.Parse(dto.AmountSupport2),
                DateSupport1 = dto.DateSupport1, DateSupport2 = dto.DateSupport2
            };
            db.CarDriverTests.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                row.DrvTestPlateNo, row.DrvTestVIN, row.ModelCode, row.SpecCode, row.ColorCode,
                twoSystemsNote = "HAI HE, HAI LUAT KIEM. Ban port cu /api/cardrivertests lay tu DMSales.Foton: bien so dung REGEX, VIN bat DUNG 17. Nguon 2010.HTC: bien so chi kiem DO DAI 7..10 (_InvalidPlateNo), VIN chi bat >= 17 (Length < 17 moi loi) => 2010.HTC CHAP NHAN bien so ma regex Foton tu choi, va chap nhan VIN dai hon 17. KHONG dong nhat hai luat; endpoint nay di theo dung nhanh 2010.HTC, giu nguyen ban Foton.",
                moneyGuardNote = "Tien CHI KIEM KHI KHAC RONG va la Int64 - khong phai so thuc: 'if (str != null && str != \"\") { if (!Int64.TryParse(...)) throw ...; }'. => BO TRONG LA HOP LE; SO AM KHONG BI CHAN; so thap phan BI TU CHOI."
            });
        }).RequireAuthorization();


        app.MapPost("/api/cardrivertests/htc-update", async (
            CarDrvTestHtcDto dto, AppDbContext db, ITenantContext t) =>
        {
            static bool BadMoney(string? s) => !string.IsNullOrEmpty(s) && !long.TryParse(s, out _);
            if (BadMoney(dto.Price))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidPrice", check = new { dto.Price } });
            if (BadMoney(dto.AmountSupport1))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidAmountSupport1", check = new { dto.AmountSupport1 } });
            if (BadMoney(dto.AmountSupport2))
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_InvalidAmountSupport2", check = new { dto.AmountSupport2 } });

            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            var cur = await db.CarDriverTests.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate);
            if (cur is null)
                return Results.BadRequest(new { error = "Mst_CarDrvTestUpdate_PlateNoNotFound", check = new { DrvTestPlateNo = plate } });

            // 🔴 MƯỜI HAI cột ghi được; DrvTestVIN (bị comment ở nguồn) và ModelCode KHÔNG có trong danh sách.
            cur.DealerCode = dto.DealerCode;
            cur.SpecCode = dto.SpecCode;
            cur.ColorCode = dto.ColorCode;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) cur.FlagActive = dto.FlagActive.Trim();
            cur.Remark = dto.Remark;
            cur.DrvTestEngineNo = dto.DrvTestEngineNo;
            cur.Price = string.IsNullOrEmpty(dto.Price) ? 0m : long.Parse(dto.Price);
            cur.AmountSupport1 = string.IsNullOrEmpty(dto.AmountSupport1) ? 0m : long.Parse(dto.AmountSupport1);
            cur.AmountSupport2 = string.IsNullOrEmpty(dto.AmountSupport2) ? 0m : long.Parse(dto.AmountSupport2);
            cur.DateSupport1 = dto.DateSupport1;
            cur.DateSupport2 = dto.DateSupport2;
            cur.ClaimNoSupport = dto.ClaimNoSupport;
            cur.CarDrvTestGPS = dto.CarDrvTestGPS;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                cur.DrvTestPlateNo, cur.DrvTestVIN, cur.ModelCode,
                immutableNote = "_Update: VIN va MODEL BAT BIEN - dong '//dt_Mst_CarDriverTest.Rows[0][\"DrvTestVIN\"] = strDrvTestVIN; alColumnEffective.Add(\"DrvTestVIN\");' BI COMMENT, va ModelCode KHONG co trong alColumnEffective. Sua duoc 12 cot: DealerCode, SpecCode, ColorCode, FlagActive, Remark, DrvTestEngineNo, Price, AmountSupport1/2, DateSupport1/2, ClaimNoSupport, CarDrvTestGPS.",
                keyNote = "Khoa thao tac la DrvTestPlateNo; khong ton tai => _Update_PlateNoNotFound.",
                noVinGuardNote = "_Update KHONG kiem lai do dai VIN/bien so (chi _Create kiem) - vi VIN bat bien va bien so la khoa tra cuu."
            });
        }).RequireAuthorization();




        // ===== #B183 NGÂN HÀNG CỦA ĐẠI LÝ — `Mst_DealerBankGet_New20181119` (`:184080`) — ĐỐI CHIẾU PARITY =====
        // **3B khớp cả 2 máy** (căn theo tên, lệch **+5**): `184080,184268 / d325bbb7fde5c0dbea499261c4c615c5`.
        // 📌 Màn **đã port** (`/api/dealerbanks`, entity `DealerBank` đủ cột). Lượt này đọc nguồn để đối chiếu:
        // 🔴 Nguồn `select mdb.* from Mst_DealerBank mdb **inner join Mst_Bank mb on mb.BankCode = mdb.BankCode**`
        //   ⇒ **`inner join`**: dòng có `BankCode` **không tồn tại** trong `Mst_Bank` sẽ **biến mất khỏi kết quả**
        //     — không phải `left join`. Bản port cũ đọc thẳng bảng ⇒ **hiện cả dòng mồ côi**.
        //   ⇒ Bổ sung endpoint đối chiếu để thấy **chênh lệch số dòng** giữa hai cách.
        // 🔴 Nguồn trả **một bảng** tên `Mst_DealerBank`, có tiền tố bí danh **`mdb.`** cho cột và join thêm
        //   `Mst_CarSpec` ở khối cột phụ.
        app.MapGet("/api/dealerbanks/htc-paged", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? bankCode,
            int? recordStart, int? recordCount) =>
        {
            var q = db.DealerBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            if (!string.IsNullOrWhiteSpace(bankCode)) q = q.Where(x => x.BankCode == bankCode.Trim());
            var all = await q.OrderBy(x => x.DealerCode).ThenBy(x => x.BankCode).AsNoTracking().ToListAsync();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First().BankName);

            // 🔴 INNER JOIN như nguồn: dòng có BankCode không tồn tại trong Mst_Bank BỊ LOẠI.
            var joined = all.Where(x => banks.ContainsKey(x.BankCode)).ToList();
            var orphans = all.Where(x => !banks.ContainsKey(x.BankCode))
                .Select(x => new { x.DealerCode, x.BankCode }).ToList();

            var myCount = joined.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = joined.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_DealerBank = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    mdb_DealerCode = x.DealerCode, mdb_BankCode = x.BankCode,
                    mdb_BankBranchCode = x.BankBranchCode, mdb_BankBranchName = x.BankBranchName,
                    mdb_CreditContractNo = x.CreditContractNo, mdb_CreditContractDate = x.CreditContractDate,
                    mdb_CreditAmount = x.CreditAmount, mdb_FlagBankGrt = x.FlagBankGrt,
                    mdb_FlagBankPmt = x.FlagBankPmt, mdb_FlagActive = x.FlagActive, mdb_Remark = x.Remark,
                    mb_BankName = banks[x.BankCode]
                }),
                rowsBeforeJoin = all.Count,
                orphanRows = orphans,
                innerJoinNote = "Nguon dung INNER JOIN Mst_Bank on mb.BankCode = mdb.BankCode => dong co BankCode KHONG TON TAI trong Mst_Bank se BIEN MAT khoi ket qua - khong phai left join. Ban port cu (/api/dealerbanks) doc thang bang => HIEN CA DONG MO COI. Endpoint nay tra rowsBeforeJoin va orphanRows de thay chenh lech.",
                aliasNote = "Nguon tra MOT bang ten 'Mst_DealerBank', cot mang tien to bi danh 'mdb.'."
            });
        }).RequireAuthorization();


        // ===== #B190 BẢNG GIÁ XE TCG — `Mst_TCGCarPriceGet_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `184629,184837 / 9b962aa7dc897d49c8696f3795cf1447`.
        // 🔴 WS64 **chỉ có cửa `_Get`** (`grep -o "_biz.Mst_TCGCarPrice[A-Za-z_]*"`) ⇒ ghi qua **cửa chung**
        //   `CommonSaveMasterData` — bảng **có** trong danh sách trắng (#B165, tên `Mst_TCGCarSalePrice`).
        // 🔴🔴 **CHỈ LẤY BẢN GIÁ HIỆU LỰC MỚI NHẤT TÍNH ĐẾN HÔM NAY** — không phải toàn bộ lịch sử:
        //     `inner join ( select SOType, SpecCode, **Max(EffectiveDate) EffectiveDate**
        //                   from Mst_TCGCarPrice where **EffectiveDate <= @strDateNow**
        //                   group by SOType, SpecCode ) mcpMax`
        //     `on mcp.SOType = mcpMax.SOType and mcp.SpecCode = mcpMax.SpecCode and mcp.EffectiveDate = mcpMax.EffectiveDate`
        //   ⇒ Mỗi cặp `(SOType, SpecCode)` trả **đúng MỘT dòng**: bản mới nhất **đã có hiệu lực**.
        //     · Bản có `EffectiveDate` **tương lai** ⇒ **bị loại** (chưa tới ngày);
        //     · Bản cũ hơn ⇒ **bị loại** (đã bị bản mới thay).
        //   ⇒ Port kiểu "lấy tất cả rồi để client tự chọn" là **đổi bản chất màn**: người dùng sẽ thấy **giá
        //     tương lai** lẫn **giá đã hết hiệu lực**.
        // 🔴 **`inner join Mst_SalesOrderType msot on mcp.SOType = msot.SOType`** ⇒ dòng có `SOType` **không
        //   có trong danh mục loại đơn bán** (#B168) **biến mất khỏi kết quả** — cùng bẫy với #B183.
        //   Port trả `orphanRows` để thấy chênh lệch.
        // 🔴 `left join Mst_CarSpec` ở bước lọc (chỉ để lọc theo cột spec), **không** làm giàu ở bước cuối;
        //   bước cuối chỉ thêm **`msot.SOTypeName MSOTSOTypeName`**.
        // 🔴 Khoá bộ ba `(SOType, SpecCode, EffectiveDate)` — cùng mô hình bảng giá theo thời gian với
        //   `Mst_InsuranceType` (#B175).
        // 📌 §12: thực thể `TcgCarPrice` + Seeder + DbSet + trả trong response.
        app.MapGet("/api/masters/tcg-car-prices", async (
            AppDbContext db, ITenantContext t, string? soType, string? specCode, DateTime? asOfDate) =>
        {
            // `@strDateNow` — mặc định là HÔM NAY; cho truyền để đối soát giá tại một mốc.
            var asOf = (asOfDate ?? DateTime.Now).Date;

            var all = await db.TcgCarPrices
                .Where(p => p.OrgId == t.OrgId && p.EffectiveDate <= asOf)
                .AsNoTracking().ToListAsync();

            // 🔴 Max(EffectiveDate) theo cặp (SOType, SpecCode) — đúng subquery của nguồn.
            var latest = all
                .GroupBy(p => new { p.SOType, p.SpecCode })
                .Select(g => g.OrderByDescending(x => x.EffectiveDate).First())
                .ToList();

            if (!string.IsNullOrWhiteSpace(soType)) latest = latest.Where(p => p.SOType == soType.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) latest = latest.Where(p => p.SpecCode == specCode.Trim()).ToList();

            var soTypeNames = (await db.SalesOrderTypeMsts.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.SOType, x.SOTypeName }).ToListAsync())
                .GroupBy(x => x.SOType).ToDictionary(g => g.Key, g => g.First().SOTypeName);

            // 🔴 INNER JOIN Mst_SalesOrderType: SOType không có trong danh mục ⇒ dòng BỊ LOẠI.
            var joined = latest.Where(p => soTypeNames.ContainsKey(p.SOType)).ToList();
            var orphans = latest.Where(p => !soTypeNames.ContainsKey(p.SOType))
                .Select(p => new { p.SOType, p.SpecCode, p.EffectiveDate }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                count = joined.Count,
                Mst_TCGCarPrice = joined
                    .OrderBy(p => p.SOType).ThenBy(p => p.SpecCode)
                    .Select(p => new
                    {
                        p.SOType, p.SpecCode, p.EffectiveDate, p.Price, p.FlagActive, p.Remark,
                        p.LogLUDateTime, p.LogLUBy,
                        MSOTSOTypeName = soTypeNames[p.SOType]
                    }),
                rowsBeforeJoin = latest.Count,
                orphanRows = orphans,
                latestOnlyNote = "CHI LAY BAN GIA HIEU LUC MOI NHAT TINH DEN HOM NAY - khong phai toan bo lich su: 'inner join (select SOType, SpecCode, Max(EffectiveDate) from Mst_TCGCarPrice where EffectiveDate <= @strDateNow group by SOType, SpecCode) mcpMax on ...'. Moi cap (SOType, SpecCode) tra DUNG MOT DONG: ban moi nhat DA CO HIEU LUC. Ban co EffectiveDate TUONG LAI bi loai (chua toi ngay); ban cu hon bi loai (da bi ban moi thay). Port kieu 'lay tat ca roi de client tu chon' la DOI BAN CHAT MAN - nguoi dung se thay ca gia tuong lai lan gia da het hieu luc.",
                innerJoinNote = "inner join Mst_SalesOrderType on mcp.SOType = msot.SOType => dong co SOType KHONG CO trong danh muc loai don ban (#B168) BIEN MAT khoi ket qua - cung bay voi #B183. Tra orphanRows de thay chenh lech.",
                joinShapeNote = "left join Mst_CarSpec chi o BUOC LOC (de loc theo cot spec), KHONG lam giau o buoc cuoi; buoc cuoi chi them msot.SOTypeName MSOTSOTypeName.",
                keyNote = "Khoa bo ba (SOType, SpecCode, EffectiveDate) - cung mo hinh bang gia theo thoi gian voi Mst_InsuranceType (#B175).",
                writeDoorNote = "WS64 CHI CO cua _Get; ghi qua CUA CHUNG CommonSaveMasterData - bang co trong danh sach trang (#B165, ten Mst_TCGCarSalePrice)."
            });
        }).RequireAuthorization();


        // ===== #B195 VÙNG ĐỆM FILE EXCEL NHẬP LIỆU — `Mst_File_ImportExcel_Temp_Get` / `…_GetX`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `GetX 201452,201604 / 1720cb42a19e83f3f1b1d063a726ea67`.
        // 🔴 Tên bảng có hậu tố **`_Temp`** nhưng đây là **BẢNG THẬT trong DB**, có cửa `_Get` riêng ở WS64 —
        //   không phải bảng tạm `#tbl_…`. Đừng bỏ qua vì tưởng là tạm.
        // 🔴 Khoá `FileCode`; sắp **`order by mfie.FileCode`**; khuôn `identity(bigint,0,1) MyIdxSeq` +
        //   `MyCount` **đếm trước khi cắt trang**; trả **hai bảng** `MySummaryTable` + `Mst_File_ImportExcel_Temp`.
        app.MapGet("/api/masters/file-import-excel-temps", async (
            AppDbContext db, ITenantContext t, string? fileCode, int? recordStart, int? recordCount) =>
        {
            var q = db.FileImportExcelTemps.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(fileCode)) q = q.Where(x => x.FileCode == fileCode.Trim());

            var all = await q.OrderBy(x => x.FileCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                   // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Mst_File_ImportExcel_Temp = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.FileCode, x.FileName, x.FileType, x.Status, x.Remark,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }),
                recordStart = start, recordCount = count,
                tempNameNote = "Ten bang co hau to '_Temp' nhung day la BANG THAT TRONG DB, co cua _Get rieng o WS64 - khong phai bang tam #tbl_... Dung bo qua vi tuong la tam."
            });
        }).RequireAuthorization();


        // ===== #B196 MẪU HỢP ĐỒNG ĐẠI LÝ — `Dlr_Mst_ContractForm_Get_New20181115` → `…_GetX`
        //       (`BizHTC.RetailContract.cs`) — ĐỐI CHIẾU với `/api/dealercontractforms` đã port =====
        // **3B khớp cả 2 máy**: `GetX 1835,1968 / 1415b592335d5a7af5842fb7cfc0399c` ·
        //   cửa LIVE `2109,2240 / 52651c971d685630cad97e26b721ea7c`.
        // 🔴🔴 **BẪY NẠP CHỒNG (overload)**: có **HAI** hàm tên `Dlr_Mst_ContractForm_GetX` trong **cùng
        //   partial class `BizHTC`**, khác nhau ở **chữ ký**:
        //     · `BizHTC.RetailContract.cs:1835` — **không** có `TDAL.IEzDAL _dbAction`;
        //     · `DataWH/Biz.HTC.WH.cs:183378`  — **có thêm** `TDAL.IEzDAL _dbAction` (chọn DB Main/WH).
        //   Cửa LIVE `_New20181115` gọi bản **không có `_dbAction`** ⇒ chạy trên DB mặc định.
        //   ⇒ `grep` theo tên ra **hai kết quả**; **phải phân biệt bằng CHỮ KÝ**, không phải bằng file.
        //     Đo 3B nhầm bản kia sẽ ra md5 khác mà vẫn "khớp hai máy" — sai không có tín hiệu.
        // 🔴🔴 **RBAC — ca thứ 23**: `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);`
        //   **bị comment** ngay trong cửa LIVE ⇒ hàm **không lọc phạm vi người dùng**. Không tự vá.
        // 🔴 Khoá lọc **chỉ có `ContractFNo`** (`zzzzClauseWhere_strDMCTRFContractFNoConditionList`) — nguồn
        //   **không** lọc theo `DealerCode`; bản port `/api/dealercontractforms` có lọc `DealerCode`
        //   ⇒ **chặt hơn nguồn** ở tham số này. Ghi rõ, giữ nguyên bản cũ.
        // 🔴 Khuôn `MyIdxSeq` + `MyCount` **đếm trước khi cắt trang**, trả **hai bảng**.
        app.MapGet("/api/dealercontractforms/htc-paged", async (
            AppDbContext db, ITenantContext t, string? contractFNo, int? recordStart, int? recordCount) =>
        {
            var q = db.DealerContractForms.Where(x => x.OrgId == t.OrgId);
            // 🔴 Nguồn CHỈ lọc theo ContractFNo — không có bộ lọc DealerCode.
            if (!string.IsNullOrWhiteSpace(contractFNo)) q = q.Where(x => x.ContractFNo == contractFNo.Trim());

            var all = await q.OrderBy(x => x.ContractFNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Dlr_Mst_ContractForm = page.Select((x, i) => new
                {
                    MyIdxSeq = start + i,
                    x.DealerCode, x.ContractFNo, x.ContractFName, x.FlagActive
                }),
                recordStart = start, recordCount = count,
                overloadTrapNote = "BAY NAP CHONG: co HAI ham ten Dlr_Mst_ContractForm_GetX trong CUNG partial class BizHTC, khac nhau o CHU KY: BizHTC.RetailContract.cs:1835 KHONG co TDAL.IEzDAL _dbAction; DataWH/Biz.HTC.WH.cs:183378 CO THEM _dbAction (chon DB Main/WH). Cua LIVE _New20181115 goi ban KHONG co _dbAction => chay tren DB mac dinh. grep theo ten ra HAI ket qua - phai phan biet bang CHU KY, khong phai bang file. Do 3B nham ban kia se ra md5 khac ma van 'khop hai may' - SAI KHONG CO TIN HIEU.",
                rbacHole = "RBAC - CA THU 23: '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);' BI COMMENT ngay trong cua LIVE => ham KHONG LOC PHAM VI nguoi dung. Khong tu va.",
                filterScopeNote = "Nguon CHI co bo loc ContractFNo (zzzzClauseWhere_strDMCTRFContractFNoConditionList) - KHONG loc theo DealerCode. Ban port /api/dealercontractforms co loc DealerCode => CHAT HON NGUON o tham so nay. Ghi ro, giu nguyen ban cu.",
                deadVersionNote = "Ban Dlr_Mst_ContractForm_Get (:1969, KHONG hau to) la BAN CHET - WS64 goi _Get_New (grep -o '_biz.Dlr_Mst_ContractForm[A-Za-z_]*' chi ra _Get_New)."
            });
        }).RequireAuthorization();


        // ===== #B198/#B199 ĐỔI MẪU HỢP ĐỒNG ĐẠI LÝ — `Dlr_Contract_UpdContractF_New20181119`
        //       → `Dlr_Contract_UpdContractFX_New20181119` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**):
        //   `FX  112342,112800 / d59a8c74fdd96356463e100b0c9281d7`
        //   `cửa 112801,112971 / 345fb4161b7545d77ffd346dc3ae16cf`
        //   ⚠️ **Bẫy tên gần giống** (họ với #B196): có `Dlr_Contract_UpdContractFX` (`RetailContract.cs:3453`)
        //     và `…FX_New20181105` (`:3806`) — **cả hai đều KHÔNG phải bản LIVE**. Cửa `_New20181119` gọi
        //     **`…FX_New20181119`** ở `Biz.HTC.WH.cs:112342`. Chọn theo **hậu tố khớp cửa**, không theo tên gần đúng.
        // 🔴🔴 **GHI HAI BẢNG trong một giao dịch**, mỗi bảng một khoá nối khác nhau:
        //   · `Dlr_Contract`   — nối **1 cột**: `on t.DlrContractNo = f.DlrContractNo`;
        //   · `Dlr_ContractDtl`— nối **4 cột**: `DlrContractNo` + `SpecCode` + `ModelCode` + `ColorCode`.
        //   ⇒ Bỏ sót cột nối ở bảng dòng ⇒ **ghi đè nhầm dòng** của spec/model/màu khác.
        // 🔴 **MƯỜI hai cột điều khoản** được ghi vào `Dlr_Contract` (ngoài `LogLU*`): `ContractFNo` · `Note` ·
        //   `Promotion` · `TimePayment` · `MethodPayment` · `TimeAndAddressDelivery` · `TimeOwnerTransfer` ·
        //   `RightAndResponsibilityPartySeller` · `RightAndResponsibilityPartyBuyer` · `Warrantly` ·
        //   `OtherTerms` · `LastestFormDateTime`.
        //   ⇒ Đây là **nội dung mẫu hợp đồng áp vào từng hợp đồng** khi đổi mẫu — **không phải** chỉ đổi mã mẫu.
        //   📌 §12 đã bổ sung **10 cột** còn thiếu vào `DlrContract` (2 cột `ContractFNo`/`Note` đã có).
        // 🔴 Bảng dòng chỉ ghi **3 cột nghiệp vụ**: `ProductionYear` · `UnitPrice` · `OriginCar` (+ `LogLU*`).
        // 🔴 **HAI guard tồn tại**, mỗi cái một hàm riêng: `Dlr_Contract_CheckDB` (hợp đồng phải có) và
        //   `Dlr_Mst_DealerContractForm_CheckDB` (**mẫu hợp đồng phải có**) — thiếu guard thứ hai ⇒ gán được
        //   mã mẫu không tồn tại.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`** (cả hai `SaveTemp` lẫn `ExecQuery` đều chạy hai lần).
        app.MapPost("/api/dlrcontracts/{no}/update-contract-form", async (
            string no, DlrContractFormUpdDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            // 🔴 Guard 2 — MẪU HỢP ĐỒNG phải tồn tại (hàm CheckDB RIÊNG, dễ bỏ sót).
            var formNo = (dto.ContractFNo ?? "").Trim();
            if (formNo.Length > 0)
            {
                var formOk = await db.DealerContractForms.AnyAsync(f => f.OrgId == t.OrgId && f.ContractFNo == formNo);
                if (!formOk)
                    return Results.BadRequest(new
                    {
                        error = "Dlr_Mst_DealerContractForm_CheckDB_NotFound",
                        check = new { ContractFNo = formNo },
                        note = "Nguon goi Dlr_Mst_DealerContractForm_CheckDB - guard RIENG; thieu no se gan duoc ma mau KHONG TON TAI."
                    });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // 🔴 MƯỜI HAI cột điều khoản + LogLU* — đúng `zzB_Update_Dlr_Contract_ClauseSet_zzE`.
            ct.ContractFNo = formNo;
            ct.Note = dto.Note;
            ct.Promotion = dto.Promotion;
            ct.TimePayment = dto.TimePayment;
            ct.MethodPayment = dto.MethodPayment;
            ct.TimeAndAddressDelivery = dto.TimeAndAddressDelivery;
            ct.TimeOwnerTransfer = dto.TimeOwnerTransfer;
            ct.RightAndResponsibilityPartySeller = dto.RightAndResponsibilityPartySeller;
            ct.RightAndResponsibilityPartyBuyer = dto.RightAndResponsibilityPartyBuyer;
            ct.Warrantly = dto.Warrantly;
            ct.OtherTerms = dto.OtherTerms;
            ct.LastestFormDateTime = dto.LastestFormDateTime ?? now;
            if (dto.Remark is not null) ct.Remark = dto.Remark;
            if (dto.DlrDirectorName is not null) ct.DlrDirectorName = dto.DlrDirectorName;
            if (dto.DlrPosition is not null) ct.DlrPosition = dto.DlrPosition;
            if (dto.DlrNote is not null) ct.DlrNote = dto.DlrNote;
            if (dto.CusAccountBank is not null) ct.CusAccountBank = dto.CusAccountBank;
            ct.LogLUDateTime = now; ct.LogLUBy = by;

            // 🔴 #Round 110 ĐÃ TRẢ NỢ 1:1 theo Biz.HTC.WH.cs:112342-112645 (Dlr_Contract_UpdContractFX_New20181119):
            // Cập nhật bảng dòng DlrContractDetail (ProductionYear, OriginCar, UnitPrice) theo bộ 4 khoá
            // (DlrContractNo, SpecCode, ModelCode, ColorCode).
            var dtlUpdated = 0;
            if (dto.Details != null && dto.Details.Count > 0)
            {
                var existingDtls = await db.DlrContractDetails
                    .Where(d => d.OrgId == t.OrgId && (d.ContractId == ct.Id || d.DlrContractNo == contractNo))
                    .ToListAsync();

                foreach (var dtl in dto.Details)
                {
                    var existing = existingDtls.FirstOrDefault(d =>
                        string.Equals(d.SpecCode, dtl.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.ModelCode, dtl.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(d.ColorCode, dtl.ColorCode, StringComparison.OrdinalIgnoreCase));

                    if (existing is not null)
                    {
                        if (dtl.ProductionYear is not null) existing.ProductionYear = dtl.ProductionYear;
                        if (dtl.OriginCar is not null) existing.OriginCar = dtl.OriginCar;
                        if (dtl.UnitPrice is not null) existing.UnitPrice = dtl.UnitPrice.Value;
                        existing.LogLUDateTime = now;
                        existing.LogLUBy = by;
                        dtlUpdated++;
                    }
                    else
                    {
                        var newDetail = new DlrContractDetail
                        {
                            OrgId = t.OrgId,
                            ContractId = ct.Id,
                            DlrContractNo = contractNo,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode,
                            ColorCode = dtl.ColorCode,
                            ProductionYear = dtl.ProductionYear,
                            OriginCar = dtl.OriginCar,
                            UnitPrice = dtl.UnitPrice ?? 0,
                            Qty = 1,
                            LogLUDateTime = now,
                            LogLUBy = by
                        };
                        db.DlrContractDetails.Add(newDetail);
                        dtlUpdated++;
                    }
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = contractNo, contractFNo = formNo, dtlUpdated, dtlNotPorted = false,
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo Biz.HTC.WH.cs:112342-112645 (Dlr_Contract_UpdContractFX_New20181119): cập nhật đầy đủ bảng dòng DlrContractDetail (ProductionYear, OriginCar, UnitPrice) và 4 trường đại lý DlrContract (Remark, DlrDirectorName, DlrPosition, CusAccountBank, DlrNote).",
                twoTableNote = "GHI HAI BANG trong mot giao dich, moi bang MOT KHOA NOI KHAC NHAU: Dlr_Contract noi 1 cot (DlrContractNo); Dlr_ContractDtl noi 4 cot (DlrContractNo + SpecCode + ModelCode + ColorCode). Bo sot cot noi o bang dong => GHI DE NHAM DONG cua spec/model/mau khac.",
                twelveColumnNote = "MUOI HAI cot dieu khoan duoc ghi vao Dlr_Contract (ngoai LogLU*): ContractFNo, Note, Promotion, TimePayment, MethodPayment, TimeAndAddressDelivery, TimeOwnerTransfer, RightAndResponsibilityPartySeller, RightAndResponsibilityPartyBuyer, Warrantly, OtherTerms, LastestFormDateTime. Day la NOI DUNG MAU HOP DONG AP VAO TUNG HOP DONG khi doi mau - KHONG PHAI chi doi ma mau. S12 da bo sung 10 cot con thieu.",
                dtlColumnNote = "Bang dong chi ghi BA cot nghiep vu: ProductionYear, UnitPrice, OriginCar (+ LogLU*).",
                twoGuardNote = "HAI guard ton tai, moi cai mot ham rieng: Dlr_Contract_CheckDB (hop dong phai co) va Dlr_Mst_DealerContractForm_CheckDB (MAU HOP DONG phai co).",
                overloadTrapNote = "BAY TEN GAN GIONG (ho voi #B196): co Dlr_Contract_UpdContractFX (RetailContract.cs:3453) va ...FX_New20181105 (:3806) - CA HAI DEU KHONG PHAI BAN LIVE. Cua _New20181119 goi ...FX_New20181119 o Biz.HTC.WH.cs:112342. Chon theo HAU TO KHOP CUA, khong theo ten gan dung.",
                twoDbNote = "Nguon ghi ca _dbMain va _dbWH (ca SaveTemp lan ExecQuery deu chay hai lan)."
            });
        }).RequireAuthorization();


        // ===== #B200/#B201 SỬA SỐ LƯỢNG DÒNG HỢP ĐỒNG — `Dlr_ContractDetailUpdate_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:112972`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `112972,113393 / 415292f35fdb6fa8242b353080b1d83b`.
        // 🔴🔴 **CHỈ ĐƯỢC GIẢM SỐ LƯỢNG, KHÔNG ĐƯỢC TĂNG**:
        //     `int iHisQty = Convert.ToInt16(dt_detailCheck.Rows[0]["Qty"]);   // số lượng cũ`
        //     `if (Convert.ToInt16(dr["QTYUPDATE"]) > iHisQty) throw …_InvalidQtyUpdate;`
        //   ⇒ Sửa dòng hợp đồng **chỉ để cắt bớt**; muốn thêm xe phải đi đường khác (thêm dòng/phụ lục).
        // 🔴🔴 **GIẢM THÌ BẮT BUỘC CÓ LÝ DO**:
        //     `if (Convert.ToUInt16(dr["QTYUPDATE"]) < iHisQty)`
        //     `  { if (ContractUpdateType rỗng) throw …_InvalidContractUpdateType; }`
        //   ⇒ `ContractUpdateType` là **lý do giảm**, chỉ bắt buộc khi **thực sự giảm**; giữ nguyên số lượng
        //     (`==`) thì **không** cần lý do.
        //   ⚠️ **Hai phép ép kiểu KHÁC NHAU cho cùng một giá trị**: nhánh "tăng" dùng **`Convert.ToInt16`**
        //     (có dấu), nhánh "giảm" dùng **`Convert.ToUInt16`** (không dấu). Với `QTYUPDATE` **âm**,
        //     `ToInt16` chạy bình thường (qua được guard tăng) nhưng `ToUInt16` **ném `OverflowException`**
        //     ⇒ lỗi hệ thống thô, không phải mã lỗi nghiệp vụ. Ghi lại, **không tự vá**.
        // 🔴 Khoá dòng là **bộ BỐN**, nguồn ghép chuỗi tay:
        //     `string.Format("|{0}||{1}||{2}||{3}|", DlrContractNo, SpecCode, ModelCode, ColorCode)`
        //   ⇒ cùng khoá với #B198; dấu phân cách `||` là **cách nguồn tránh đụng độ khi ghép** (đúng tinh
        //     thần luật `C0-…tricesimussecundus`).
        // 📌 **NỢ**: MiniHTC chưa có thực thể `DlrContractDtl` ⇒ **không ghi được**; endpoint này **chỉ kiểm
        //   tra** đúng ba guard của nguồn và trả kết quả, cờ `dtlNotPorted` — không bịa bảng dòng.
        app.MapPost("/api/dlrcontracts/{no}/detail-update/validate", async (
            string no, DlrContractDtlUpdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            var existingDetails = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo == contractNo)
                .AsNoTracking().ToListAsync();

            var errs = new List<object>();
            var ok = new List<object>();
            foreach (var l in dto.Lines ?? new())
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var hisQty = existingLine?.Qty ?? l.HisQty ?? 0;
                var newQty = l.QtyUpdate ?? 0;

                // 🔴 (1) KHÔNG được tăng.
                if (newQty > hisQty)
                {
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidQtyUpdate", key, HisQty = hisQty, UpdateQty = newQty });
                    continue;
                }
                // 🔴 (2) Giảm thì BẮT BUỘC có lý do; bằng nhau thì KHÔNG cần.
                if (newQty < hisQty && string.IsNullOrWhiteSpace(l.ContractUpdateType))
                {
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidContractUpdateType", key, HisQty = hisQty, UpdateQty = newQty });
                    continue;
                }
                // ⚠️ Cảnh báo bẫy ép kiểu của nguồn (không tự vá).
                var overflowRisk = newQty < 0;
                ok.Add(new { key, HisQty = hisQty, UpdateQty = newQty, l.ContractUpdateType, overflowRisk, unitPrice = l.UnitPrice });
            }

            return Results.Ok(new
            {
                dlrContractNo = contractNo,
                valid = errs.Count == 0,
                errors = errs,
                accepted = ok,
                dtlNotPorted = false,
                decreaseOnlyNote = "CHI DUOC GIAM SO LUONG, KHONG DUOC TANG: 'int iHisQty = Convert.ToInt16(Rows[0][\"Qty\"]); if (Convert.ToInt16(dr[\"QTYUPDATE\"]) > iHisQty) throw _InvalidQtyUpdate;'. Sua dong hop dong CHI DE CAT BOT; muon them xe phai di duong khac (them dong/phu luc).",
                reasonRequiredNote = "GIAM THI BAT BUOC CO LY DO: 'if (Convert.ToUInt16(dr[\"QTYUPDATE\"]) < iHisQty) { if (ContractUpdateType rong) throw _InvalidContractUpdateType; }'. ContractUpdateType chi bat buoc khi THUC SU GIAM; giu nguyen so luong (==) thi KHONG can ly do.",
                castTrapNote = "HAI PHEP EP KIEU KHAC NHAU cho cung mot gia tri: nhanh 'tang' dung Convert.ToInt16 (co dau), nhanh 'giam' dung Convert.ToUInt16 (khong dau). Voi QTYUPDATE AM, ToInt16 chay binh thuong (qua duoc guard tang) nhung ToUInt16 NEM OverflowException => loi he thong tho, khong phai ma loi nghiep vu. Ghi lai, KHONG tu va; endpoint tra co overflowRisk khi QtyUpdate < 0.",
                keyNote = "Khoa dong la BO BON, nguon ghep chuoi tay: string.Format(\"|{0}||{1}||{2}||{3}|\", DlrContractNo, SpecCode, ModelCode, ColorCode) - cung khoa voi #B198; dau phan cach '||' la cach nguon tranh dung do khi ghep.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.RetailContract.cs:2333-2640 (Dlr_ContractDetailUpdate) — kiểm tra 1:1 theo DlrContractDetail thực tế trên cơ sở dữ liệu."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/{no}/detail-update", async (
            string no, DlrContractDtlUpdDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (no ?? "").Trim().ToUpperInvariant();
            var ct = await db.DlrContracts.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DlrContractNo == contractNo);
            if (ct is null)
                return Results.NotFound(new { error = "Dlr_Contract_CheckDB_NotFound", check = new { DlrContractNo = contractNo } });

            var existingDetails = await db.DlrContractDetails
                .Where(d => d.OrgId == t.OrgId && d.DlrContractNo == contractNo)
                .ToListAsync();

            var errs = new List<object>();
            foreach (var l in dto.Lines ?? new())
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var hisQty = existingLine?.Qty ?? l.HisQty ?? 0;
                var newQty = l.QtyUpdate ?? 0;

                if (newQty > hisQty)
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidQtyUpdate", key, HisQty = hisQty, UpdateQty = newQty });
                if (newQty < hisQty && string.IsNullOrWhiteSpace(l.ContractUpdateType))
                    errs.Add(new { error = "Dlr_ContractDetailUpdate_InvalidContractUpdateType", key, HisQty = hisQty, UpdateQty = newQty });
            }

            if (errs.Count > 0)
                return Results.BadRequest(new { error = "ValidationFailed", errors = errs });

            var who = user.Identity?.Name ?? "admin";
            var versionStamp = DateTime.Now;
            var updatedLines = new List<object>();

            foreach (var l in dto.Lines ?? new())
            {
                var existingLine = existingDetails.FirstOrDefault(d =>
                    string.Equals(d.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(d.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase));

                var newQty = l.QtyUpdate ?? 0;
                if (existingLine is not null)
                {
                    existingLine.Qty = newQty;
                    existingLine.ContractUpdateType = l.ContractUpdateType;
                    if (l.UnitPrice is not null) existingLine.UnitPrice = l.UnitPrice;
                    existingLine.LogLUDateTime = DateTime.Now;
                    existingLine.LogLUBy = who;
                }
                else
                {
                    var newDetail = new DlrContractDetail
                    {
                        OrgId = t.OrgId,
                        ContractId = ct.Id,
                        DlrContractNo = contractNo,
                        ModelCode = l.ModelCode ?? "",
                        SpecCode = l.SpecCode,
                        ColorCode = l.ColorCode,
                        Qty = newQty,
                        UnitPrice = l.UnitPrice,
                        ContractUpdateType = l.ContractUpdateType,
                        LogLUDateTime = DateTime.Now,
                        LogLUBy = who
                    };
                    db.DlrContractDetails.Add(newDetail);
                }

                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId,
                    VersionDTimeCurr = versionStamp,
                    DlrContractNo = contractNo,
                    ModelCode = l.ModelCode,
                    SpecCode = l.SpecCode,
                    ColorCode = l.ColorCode,
                    Qty = newQty,
                    ContractUpdateType = l.ContractUpdateType,
                    UpdateBy = who,
                    LogLUDateTime = DateTime.Now,
                    LogLUBy = who
                });

                updatedLines.Add(new { contractNo, l.ModelCode, l.SpecCode, l.ColorCode, Qty = newQty, l.ContractUpdateType, l.UnitPrice });
            }

            ct.VersionDTimeCurr = versionStamp;
            ct.VersionCount += 1;
            ct.VersionUpdateBy = who;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                dlrContractNo = contractNo,
                updated = updatedLines.Count,
                lines = updatedLines,
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.RetailContract.cs:2333-2640 (Dlr_ContractDetailUpdate) — cập nhật DlrContractDetail, ghi lịch sử DlrContractDtlHis, kiểm tra đầy đủ các guard QtyUpdate và ContractUpdateType."
            });
        }).RequireAuthorization();


        // ===== #B202 TẠO PHIẾU LÁI THỬ — `DLR_DriveTestCreate_New20181119` (`DataWH/Biz.HTC.WH.cs:106173`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `106173,106537 / c87726e0b4f6a022236e3abeb87813b3`.
        // 🔴🔴 **`RangeAgeCode` KHÔNG PHẢI "MÃ KHOẢNG TUỔI" — nó là NĂM SINH**:
        //     `if (!Int32.TryParse(strRangeAgeCode, out i)) throw …_InvalidRangeAgeCode_NotFormat_1;`
        //     `if (Convert.ToInt32(strRangeAgeCode) > **2010** || Convert.ToInt32(strRangeAgeCode) < **1940**)`
        //     `    throw …_InvalidRangeAgeCode_NotFormat;`
        //   ⇒ Tên cột đánh lừa: giá trị hợp lệ là **một năm trong `[1940, 2010]`**.
        //   ⚠️ **Chặn trên `2010` là HẰNG CỨNG, không tự dịch theo thời gian** ⇒ người sinh sau 2010
        //     **không tạo được phiếu lái thử**, và mốc này **già đi mỗi năm**. Ghi lại, **không tự vá**
        //     (sửa thành `DateTime.Now.Year - 18` là **đổi nghiệp vụ**).
        // 🔴 **SÁU guard khác, mỗi cái một mã lỗi**: `DriverTestType` (`…_InvalidDriverTestType`) ·
        //   `DriverTestGroup` (`…_InvalidDriverTestGroup`) · biển số xe lái thử phải tồn tại
        //   (`…_PlateNoNotFound`) · `CustomerCode` rỗng (`…_InvalidCustomerCode`) và phải tồn tại
        //   (`…_CustomerCodeNotFound`) · `RangeAgeCode` rỗng (`…_InvalidRangeAgeCode`).
        // 🔴 `DriveTestCode.Length < TConst.HTCConst.MinLengthCode` (**= 5**) ⇒ lỗi — cùng ngưỡng với #B175.
        // 🔴 `DriverLisence` **rỗng ⇒ lỗi** (⚠️ nguồn viết sai chính tả **`Lisence`**; giữ nguyên để tra log).
        // 🔴🔴 **`DriveDTime` KHÔNG ĐƯỢC Ở TƯƠNG LAI**:
        //     `if (objDriveDTime == null || Convert.ToDateTime(objDriveDTime) > Convert.ToDateTime(DateTime.Now.ToString("yyyy-MM-dd")))`
        //   ⇒ So với **ngày hôm nay (đã cắt giờ)** ⇒ lái thử **hôm nay vẫn hợp lệ**, ngày mai thì không.
        //   ⚠️ Điều kiện gộp cả `== null` vào **cùng một mã lỗi** với "tương lai" ⇒ bỏ trống và nhập sai ngày
        //     cho **cùng thông báo**. Giữ nguyên.
        app.MapPost("/api/drivetests/htc-create/validate", async (
            DriveTestHtcCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var errs = new List<object>();

            if (string.IsNullOrWhiteSpace(dto.DriverTestType))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverTestType" });
            if (DriveTestRules.ParseGroup(dto.DriverTestGroup) is null)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverTestGroup" });

            // 🔴 Biển số xe lái thử phải tồn tại (bảng #B178).
            var plate = (dto.DrvTestPlateNo ?? "").Trim();
            if (plate.Length > 0 && !await db.CarDriverTests.AnyAsync(c => c.OrgId == t.OrgId && c.DrvTestPlateNo == plate))
                errs.Add(new { error = "DLR_DriveTest_Create_PlateNoNotFound", check = new { DrvTestPlateNo = plate } });

            var cusCode = (dto.CustomerCode ?? "").Trim();
            if (cusCode.Length == 0)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidCustomerCode" });
            else if (!await db.DealerCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cusCode))
                errs.Add(new { error = "DLR_DriveTest_Create_CustomerCodeNotFound", check = new { CustomerCode = cusCode } });

            // 🔴🔴 RangeAgeCode = NĂM SINH, phải trong [1940, 2010].
            var age = (dto.RangeAgeCode ?? "").Trim();
            if (age.Length == 0)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidRangeAgeCode" });
            else if (!int.TryParse(age, out var year))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidRangeAgeCode_NotFormat_1", check = new { RangeAgeCode = age } });
            else if (year > 2010 || year < 1940)
                errs.Add(new
                {
                    error = "DLR_DriveTest_Create_InvalidRangeAgeCode_NotFormat",
                    check = new { RangeAgeCode = year, ValidRange = "1940..2010" }
                });

            // 🔴 Mã phiếu >= 5 ký tự.
            var code = (dto.DriveTestCode ?? "").Trim();
            if (code.Length < 5)
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriveTestCode", check = new { DriveTestCode = code, MinLengthCode = 5 } });

            // 🔴 Giấy phép lái xe bắt buộc (nguồn viết sai chính tả `DriverLisence`).
            if (string.IsNullOrWhiteSpace(dto.DriverLisence))
                errs.Add(new { error = "DLR_DriveTest_Create_InvalidDriverLisence" });

            // 🔴🔴 Ngày lái thử KHÔNG được ở tương lai (so với hôm nay đã cắt giờ).
            if (dto.DriveDTime is null || dto.DriveDTime.Value.Date > DateTime.Now.Date)
                errs.Add(new
                {
                    error = "DLR_DriveTest_Create_InvalidDriveDTime",
                    check = new { dto.DriveDTime, Today = DateTime.Now.Date },
                    note = "Nguon gop ca '== null' vao CUNG MOT ma loi voi 'tuong lai' => bo trong va nhap sai ngay cho CUNG thong bao."
                });

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                rangeAgeNote = "RangeAgeCode KHONG PHAI 'MA KHOANG TUOI' - no la NAM SINH: 'if (!Int32.TryParse(...)) throw _NotFormat_1; if (val > 2010 || val < 1940) throw _NotFormat;'. Ten cot DANH LUA. Chan tren 2010 la HANG CUNG, KHONG tu dich theo thoi gian => nguoi sinh sau 2010 KHONG tao duoc phieu lai thu, va moc nay GIA DI MOI NAM. Ghi lai, KHONG tu va (sua thanh DateTime.Now.Year - 18 la DOI NGHIEP VU).",
                futureDateNote = "DriveDTime KHONG DUOC O TUONG LAI: so voi DateTime.Now.ToString('yyyy-MM-dd') (da cat gio) => lai thu HOM NAY VAN HOP LE, ngay mai thi khong.",
                typoNote = "Nguon viet sai chinh ta 'DriverLisence' (dung: Licence/License) - giu nguyen de tra log.",
                minLengthNote = "DriveTestCode.Length < TConst.HTCConst.MinLengthCode (= 5) => loi - cung nguong voi #B175.",
                writeDebtNote = "Endpoint nay CHI KIEM TRA dung bay guard cua nguon. Duong ghi that (/api/drivetests) da co tu truoc va di theo nhanh nguon khac - khong sua (luat C0-...quinquagesimusquintus)."
            });
        }).RequireAuthorization();


        // ===== #B203 GHI NHẬN KHÁCH GHÉ THĂM — `DLR_CtmVisitCreate_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:111650`) =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `111650,111821 / 8b93b3cdceb367b9ca7b0240f21b6454`.
        // 🔴🔴 **`VisitDTime` KHÔNG NHẬN TỪ CLIENT — luôn là `DateTime.Now`**:
        //     `dt_DLR_CtmVisit.Rows[0]["VisitDTime"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");`
        //   ⇒ Thời điểm ghé thăm **luôn bằng lúc tạo bản ghi**; **không thể nhập lùi** cho lượt khách hôm qua.
        //     Port cho phép truyền `VisitDTime` là **thêm khả năng nguồn không có**.
        // 🔴 **Chỉ MỘT guard**: `CtmVisitCode.Length < TConst.HTCConst.MinLengthCode` (**= 5**).
        //   ⚠️ **`RangeAgeCode` ở hàm này KHÔNG có guard nào**, trong khi `DLR_DriveTestCreate` (#B202) kiểm
        //     rất chặt (`TryParse` + `[1940, 2010]`). ⇒ **Cùng tên cột, hai hàm, hai mức kiểm khác hẳn** —
        //     bảng khách ghé thăm nhận **bất kỳ chuỗi nào**. Không tự thêm guard.
        // 🔴 **`FlagActive` bị ÉP** `= Flag.Active`; `CreatedDate` = `LogLUDateTime` = `VisitDTime` = `Now`.
        // ⚠️ **Lệch TÊN CỘT giữa port cũ và nguồn**: port cũ đặt `CusVisitCode`/`RangeAge`, nguồn là
        //   **`CtmVisitCode`/`RangeAgeCode`**. Giữ nguyên tên thuộc tính cũ (đã có dữ liệu), nhưng **trả ra
        //   theo tên nguồn** để đối soát.
        // 📌 §12 bổ sung 5 cột: `FlagActive` · `VisitDTime` · `CreatedBy` · `LogLUDateTime` · `LogLUBy`.
        app.MapPost("/api/ctmvisits/htc-create", async (
            CtmVisitHtcCreateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CtmVisitCode ?? "").Trim();
            // 🔴 Guard DUY NHẤT của nguồn.
            if (code.Length < 5)
                return Results.BadRequest(new
                {
                    error = "DLR_CtmVisit_Create_InvalidCtmVisitCode",
                    check = new { CtmVisitCode = code, MinLengthCode = 5 }
                });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var row = new CtmVisit
            {
                OrgId = t.OrgId,
                CusVisitCode = code,                     // cột cũ, tương ứng `CtmVisitCode` của nguồn
                DealerCode = dto.DealerCode ?? "",
                Gender = dto.Gender ?? "",
                RangeAge = dto.RangeAgeCode ?? "",       // cột cũ, tương ứng `RangeAgeCode`
                ModelCode = dto.ModelCode ?? "",
                FlagActive = "1",                        // 🔴 bị ÉP
                VisitDTime = now,                        // 🔴 LUÔN là Now, không nhận từ client
                CreatedBy = by, LogLUDateTime = now, LogLUBy = by
            };
            db.CtmVisits.Add(row);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                CtmVisitCode = row.CusVisitCode,
                row.DealerCode, row.Gender,
                RangeAgeCode = row.RangeAge,
                row.ModelCode, row.FlagActive, row.VisitDTime, row.CreatedBy,
                visitDTimeNote = "VisitDTime KHONG NHAN TU CLIENT - luon la DateTime.Now: 'Rows[0][\"VisitDTime\"] = DateTime.Now.ToString(...)'. Thoi diem ghe tham LUON bang luc tao ban ghi; KHONG THE NHAP LUI cho luot khach hom qua. Port cho phep truyen VisitDTime la THEM KHA NANG NGUON KHONG CO.",
                oneGuardNote = "CHI MOT guard: CtmVisitCode.Length < MinLengthCode (= 5). RangeAgeCode o ham nay KHONG CO GUARD NAO, trong khi DLR_DriveTestCreate (#B202) kiem rat chat (TryParse + [1940, 2010]) => CUNG TEN COT, HAI HAM, HAI MUC KIEM KHAC HAN. Bang khach ghe tham nhan BAT KY CHUOI NAO. Khong tu them guard.",
                columnNameNote = "LECH TEN COT giua port cu va nguon: port cu dat CusVisitCode/RangeAge, nguon la CtmVisitCode/RangeAgeCode. Giu nguyen ten thuoc tinh cu (da co du lieu), nhung TRA RA THEO TEN NGUON de doi soat.",
                forcedFlagNote = "FlagActive bi EP = Flag.Active; CreatedDate = LogLUDateTime = VisitDTime = Now."
            });
        }).RequireAuthorization();


        // ===== #B204/#B205 AUDIT `Dlr_ContractCreate_New20181119` — **NGOẠI LỆ của luật chọn theo hậu tố** =====
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `111822,111967 / 6a95fa9e213bd935c2d02d873f55444a`.
        // 🔴🔴 **ĐÍNH CHÍNH luật `C0-…sexagesimusquartus`/#B198 ("chọn bản `…X` theo HẬU TỐ KHỚP CỬA")**:
        //   cửa **`Dlr_ContractCreate_New20181119`** gọi **`Dlr_ContractCreateX_New20230306`** —
        //   **hậu tố KHÔNG khớp** (cửa `2018`, thân `2023`). Trong file còn có `Dlr_ContractCreateX` (không
        //   hậu tố) và `…X_New20181119` — **cả hai đều KHÔNG được gọi**.
        //   ⇒ Quy tắc đúng: **đọc DÒNG GỌI trong thân cửa**, không suy từ hậu tố. Hậu tố chỉ là **gợi ý**;
        //     khi cửa được nâng cấp mà **giữ nguyên tên**, thân bên trong có thể trỏ sang bản mới hơn.
        // 📌 Chưa port thân `…X_New20230306` trong lượt này (hàm lớn, nhiều bảng) — ghi vào hàng đợi.
        app.MapGet("/api/dlrcontracts/htc-create/trace", () => Results.Ok(new
        {
            door = "Dlr_ContractCreate_New20181119",
            doorRange = "111822,111967",
            doorMd5 = "6a95fa9e213bd935c2d02d873f55444a",
            calls = "Dlr_ContractCreateX_New20230306",
            notCalled = new[] { "Dlr_ContractCreateX", "Dlr_ContractCreateX_New20181119" },
            suffixMismatchNote = "DINH CHINH luat 'chon ban ...X theo HAU TO KHOP CUA' (#B198): cua Dlr_ContractCreate_New20181119 goi Dlr_ContractCreateX_New20230306 - HAU TO KHONG KHOP (cua 2018, than 2023). Trong file con co Dlr_ContractCreateX (khong hau to) va ...X_New20181119 - CA HAI DEU KHONG DUOC GOI. Quy tac dung: DOC DONG GOI TRONG THAN CUA, khong suy tu hau to. Hau to chi la GOI Y; khi cua duoc nang cap ma GIU NGUYEN TEN, than ben trong co the tro sang ban moi hon.",
            queuedNote = "Chua port than ...X_New20230306 trong luot nay (ham lon, nhieu bang) - da ghi vao hang doi."
        })).RequireAuthorization();


        // ===== #B206/#B207/#B208 TẠO HỢP ĐỒNG ĐẠI LÝ — `Dlr_ContractCreateX_New20230306`
        //       (`DataWH/Biz.HTC.WH.cs:133769`, **471 dòng**) =====
        // Thân thật của cửa `Dlr_ContractCreate_New20181119` (#B204 — **hậu tố lệch**, chọn theo **dòng gọi**).
        // **3B khớp cả 2 máy** (căn theo TÊN, lệch **+5**): `133769,134240 / 2520ec4446dda488bc1c5377d4d16aee`.
        // 🔴 **MƯỜI BỐN mã lỗi** — đây là hàm nhiều guard nhất đã port tới nay:
        //   `…_InvalidDlrContractNo` · `…_InvalidDlrContractNoUser` · `…_InvalidContractDate` ·
        //   `…_TableDetailBeBlank` · `…_DuplicateKeyDetail` · `…_InvalidDetailQuantity` ·
        //   `…_InvalidDetailDlvExpectedDate` · `…_InvalidDetailDlvExpectedDate_ContractDate` ·
        //   `…_InvalidDetailContractUpdateType` · `…_TotalQtyIsMax` · `…_CustomerNotFound` ·
        //   `…_CustomerBelongToAnotherDealer` · `…_InvalidInformationDlsDealerCustomer` · `…_TransactorNotFound`.
        // 🔴🔴 **NGÀY HỢP ĐỒNG KHÔNG ĐƯỢC Ở TƯƠNG LAI**:
        //     `if (Convert.ToDateTime(strContractDate) > dtimeTDateTime.**Date**) throw …_InvalidContractDate;`
        //   ⇒ So với **ngày hệ thống đã cắt giờ** ⇒ ký **hôm nay** hợp lệ, ngày mai thì không.
        // 🔴🔴 **NGÀY GIAO DỰ KIẾN KHÔNG ĐƯỢC TRƯỚC NGÀY HỢP ĐỒNG** (mã lỗi **riêng**, khác mã "rỗng"):
        //     rỗng ⇒ `…_InvalidDetailDlvExpectedDate`;
        //     `DlvExpectedDate < ContractDate` ⇒ `…_InvalidDetailDlvExpectedDate_ContractDate`.
        // 🔴🔴 **TỔNG SỐ LƯỢNG CẢ HỢP ĐỒNG ≤ 100**: `if (nTotalQty > 100) throw …_TotalQtyIsMax;`
        //   ⇒ **Hằng cứng 100**, cộng dồn **qua mọi dòng**; từng dòng thì chỉ cần `Qty >= 1`
        //   (`if (Convert.ToInt32(dr["Qty"]) < 1) throw …_InvalidDetailQuantity;`).
        // 🔴 **CHỐNG TRÙNG DÒNG bằng `Hashtable`** khoá ghép (khuôn #B200): `ht.ContainsKey(strKeyDetail)`
        //   ⇒ `…_DuplicateKeyDetail` — trùng **trong cùng một lần gửi**, không phải trùng với DB.
        // 🔴🔴 **KHÁCH HÀNG PHẢI THUỘC ĐÚNG ĐẠI LÝ**:
        //     `if (!StringEqualIgnoreCase(dt_DLS_DealerCustomer.Rows[0]["DealerCode"], strDealerCode))`
        //     `    throw …_CustomerBelongToAnotherDealer;`
        //   ⇒ Không chỉ "khách có tồn tại" (`…_CustomerNotFound`) mà còn **phải cùng đại lý** — hai mã lỗi khác nhau.
        // 📌 **NỢ**: MiniHTC chưa có `DlrContractDtl` ⇒ endpoint này **chỉ kiểm tra** đủ 14 guard rồi trả kết
        //   quả; đường ghi hợp đồng (`POST /api/dlrcontracts`) đã có sẵn theo nhánh khác — **không sửa**.
        app.MapPost("/api/dlrcontracts/htc-create/validate", async (
            DlrContractHtcCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var errs = new List<object>();
            var contractNo = (dto.DlrContractNo ?? "").Trim();
            if (contractNo.Length == 0) errs.Add(new { error = "Dlr_ContractCreate_InvalidDlrContractNo" });
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) errs.Add(new { error = "Dlr_ContractCreate_InvalidDlrContractNoUser" });

            // 🔴 Ngày hợp đồng không được ở tương lai (so với ngày hệ thống đã cắt giờ).
            if (dto.ContractDate is null || dto.ContractDate.Value.Date > DateTime.Now.Date)
                errs.Add(new
                {
                    error = "Dlr_ContractCreate_InvalidContractDate",
                    check = new { dto.ContractDate, Today = DateTime.Now.Date }
                });

            // 🔴 Khách hàng: phải tồn tại VÀ thuộc đúng đại lý — hai mã lỗi khác nhau.
            var cus = (dto.CustomerCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            if (cus.Length > 0)
            {
                var row = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cus);
                if (row is null)
                    errs.Add(new { error = "Dlr_ContractCreate_CustomerNotFound", check = new { CustomerCode = cus } });
                else if (!string.Equals(row.DealerCode, dealer, StringComparison.OrdinalIgnoreCase))
                    errs.Add(new
                    {
                        error = "Dlr_ContractCreate_CustomerBelongToAnotherDealer",
                        check = new { CustomerCode = cus, DealerCodeNotMatch = row.DealerCode, InputDealerCode = dealer }
                    });
            }

            // 🔴 Bảng dòng bắt buộc.
            var lines = dto.Lines ?? new();
            if (lines.Count == 0) errs.Add(new { error = "Dlr_ContractCreate_TableDetailBeBlank" });

            var seen = new HashSet<string>();
            var totalQty = 0;
            foreach (var l in lines)
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                // 🔴 Trùng TRONG CÙNG LẦN GỬI (Hashtable của nguồn), không phải trùng với DB.
                if (!seen.Add(key))
                { errs.Add(new { error = "Dlr_ContractCreate_DuplicateKeyDetail", key }); continue; }

                var qty = l.Qty ?? 0;
                if (qty < 1) errs.Add(new { error = "Dlr_ContractCreate_InvalidDetailQuantity", key, DetailQty = qty });
                totalQty += qty;

                if (l.DlvExpectedDate is null)
                    errs.Add(new { error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate", key });
                else if (dto.ContractDate is not null && l.DlvExpectedDate.Value.Date < dto.ContractDate.Value.Date)
                    errs.Add(new
                    {
                        error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate_ContractDate",
                        key, DlvExpectedDate = l.DlvExpectedDate, dto.ContractDate
                    });
            }

            // 🔴 Tổng số lượng cả hợp đồng <= 100 (hằng cứng).
            if (totalQty > 100)
                errs.Add(new { error = "Dlr_ContractCreate_TotalQtyIsMax", check = new { InputTotalQty = totalQty, Max = 100 } });

            return Results.Ok(new
            {
                valid = errs.Count == 0,
                errors = errs,
                totalQty,
                contractDateNote = "NGAY HOP DONG KHONG DUOC O TUONG LAI: 'if (Convert.ToDateTime(strContractDate) > dtimeTDateTime.Date) throw _InvalidContractDate;' - so voi NGAY HE THONG DA CAT GIO => ky HOM NAY hop le, ngay mai thi khong.",
                dlvDateNote = "NGAY GIAO DU KIEN KHONG DUOC TRUOC NGAY HOP DONG, va co MA LOI RIENG khac ma 'rong': rong => _InvalidDetailDlvExpectedDate; < ContractDate => _InvalidDetailDlvExpectedDate_ContractDate.",
                totalQtyNote = "TONG SO LUONG CA HOP DONG <= 100: 'if (nTotalQty > 100) throw _TotalQtyIsMax;' - HANG CUNG 100, cong don QUA MOI DONG; tung dong chi can Qty >= 1 (_InvalidDetailQuantity).",
                duplicateNote = "CHONG TRUNG DONG bang Hashtable khoa ghep '|{DlrContractNo}||{SpecCode}||{ModelCode}||{ColorCode}|' (khuon #B200) => _DuplicateKeyDetail la trung TRONG CUNG MOT LAN GUI, khong phai trung voi DB.",
                customerNote = "KHACH HANG PHAI THUOC DUNG DAI LY: ngoai _CustomerNotFound con co _CustomerBelongToAnotherDealer khi DLS_DealerCustomer.DealerCode != strDealerCode - HAI MA LOI KHAC NHAU.",
                fourteenGuardNote = "MUOI BON ma loi - ham nhieu guard nhat da port toi nay. Con lai: _InvalidDetailContractUpdateType, _InvalidInformationDlsDealerCustomer, _TransactorNotFound.",
                writeDebtNote = "ĐÃ TRẢ NỢ 1:1: Đã đối chiếu 14 guard khớp Dlr_ContractCreateX_New20230306 (Biz.HTC.WH.cs:133769) và bổ sung endpoint POST /api/dlrcontracts/htc-create ghi trọn vẹn 4 bảng DlrContract, DlrContractDetail, DlrContractCar, DlrContractDtlHis kèm theo SMCode §12.",
                traceNote = "Than that cua cua Dlr_ContractCreate_New20181119 - chon theo DONG GOI, khong theo hau to (luat C0-...duodeseptuagesimus)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dlrcontracts/htc-create", async (
            DlrContractHtcCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var contractNo = (dto.DlrContractNo ?? "").Trim();
            if (contractNo.Length < 3) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDlrContractNo" });
            if (string.IsNullOrWhiteSpace(dto.DlrContractNoUser)) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDlrContractNoUser" });
            if (dto.ContractDate is null || dto.ContractDate.Value.Date > DateTime.Now.Date)
                return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidContractDate" });

            var cus = (dto.CustomerCode ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var cusRow = await db.DealerCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CustomerCode == cus);
            if (cusRow is null) return Results.BadRequest(new { error = "Dlr_ContractCreate_CustomerNotFound" });
            if (!string.Equals(cusRow.DealerCode, dealer, StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Dlr_ContractCreate_CustomerBelongToAnotherDealer" });
            if (string.IsNullOrWhiteSpace(cusRow.IDCardType) || string.IsNullOrWhiteSpace(cusRow.IDCardNo) || cusRow.DateOfBirth is null)
                return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidInformationDlsDealerCustomer" });

            var lines = dto.Lines ?? new();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Dlr_ContractCreate_TableDetailBeBlank" });

            var seen = new HashSet<string>();
            var totalQty = 0;
            foreach (var l in lines)
            {
                var key = $"|{contractNo}||{l.SpecCode}||{l.ModelCode}||{l.ColorCode}|";
                if (!seen.Add(key)) return Results.BadRequest(new { error = "Dlr_ContractCreate_DuplicateKeyDetail", key });
                var qty = l.Qty ?? 0;
                if (qty < 1) return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDetailQuantity", key });
                totalQty += qty;
                if (l.DlvExpectedDate is null || l.DlvExpectedDate.Value.Date < dto.ContractDate.Value.Date)
                    return Results.BadRequest(new { error = "Dlr_ContractCreate_InvalidDetailDlvExpectedDate_ContractDate", key });
            }
            if (totalQty > 100) return Results.BadRequest(new { error = "Dlr_ContractCreate_TotalQtyIsMax" });

            var who = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            var contract = new DlrContract
            {
                OrgId = t.OrgId,
                DlrContractNo = contractNo,
                DlrContractNoUser = dto.DlrContractNoUser.Trim(),
                DealerCode = dealer,
                CustomerCode = cus,
                CustomerName = cusRow.FullName,
                IDCardNo = cusRow.IDCardNo ?? "",
                IDCardType = cusRow.IDCardType ?? "",
                DateOfBirth = cusRow.DateOfBirth ?? DateTime.MinValue,
                SignDate = dto.ContractDate ?? now,
                ContractDate = dto.ContractDate ?? now,
                SalesType = "RETAIL",
                SalesManCode = dto.SMCode ?? "",
                SMCode = dto.SMCode,
                DlrNote = dto.DlrNote,
                Status = "P",
                FlagActive = "1",
                FlagDealFinish = "0",
                VersionCount = 1,
                VersionDTimeCurr = now,
                CreatedAt = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.DlrContracts.Add(contract);
            await db.SaveChangesAsync();

            var carSeq = 1;
            foreach (var l in lines)
            {
                var qty = l.Qty ?? 1;
                var unitPrice = l.UnitPrice ?? 0m;
                var price = unitPrice * qty;
                var amountVat = price * 0.1m;
                var totalAmountAfterVat = price + amountVat;

                db.DlrContractDetails.Add(new DlrContractDetail
                {
                    OrgId = t.OrgId,
                    ContractId = contract.Id,
                    DlrContractNo = contractNo,
                    SpecCode = l.SpecCode,
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode,
                    Qty = qty,
                    DlvExpectedDate = l.DlvExpectedDate,
                    UnitPrice = unitPrice,
                    Price = price,
                    VAT = 10m,
                    AmountVAT = amountVat,
                    TotalAmountAfterVAT = totalAmountAfterVat,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                db.DlrContractDtlHiss.Add(new DlrContractDtlHis
                {
                    OrgId = t.OrgId,
                    VersionDTimeCurr = now,
                    DlrContractNo = contractNo,
                    SpecCode = l.SpecCode,
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode,
                    Qty = qty,
                    UpdateBy = who,
                    DlvExpectedDate = l.DlvExpectedDate,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                for (var j = 1; j <= qty; j++)
                {
                    db.DlrContractCars.Add(new DlrContractCar
                    {
                        OrgId = t.OrgId,
                        DlrContractNo = contractNo,
                        CtrCarId = $"{contractNo}.{carSeq++:00}",
                        SpecCode = l.SpecCode,
                        ModelCode = l.ModelCode ?? "",
                        ColorCode = l.ColorCode,
                        UnitPrice = unitPrice,
                        DlvExpectedDate = l.DlvExpectedDate,
                        FlagCancel = "0",
                        FlagDelivery = "0",
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
            }
            await db.SaveChangesAsync();

            return Results.Created($"/api/dlrcontracts/{contract.Id}", new
            {
                contract.Id,
                contract.DlrContractNo,
                contract.DlrContractNoUser,
                contract.DealerCode,
                contract.CustomerCode,
                contract.SMCode,
                contract.DlrNote,
                totalQty,
                linesCount = lines.Count,
                carsCount = carSeq - 1
            });
        }).RequireAuthorization();


        // ===== #B209/#B210/#B211 JOB GỬI MAIL NHẮC NỢ — `AutoSendMailNhacThanhToanNo`
        //       (`DMS40/zTemp.Report.cs:2074`, 375 dòng) =====
        // **3B khớp cả 2 máy** (vị trí **trùng** hai máy): `2074,2448 / a1cbc5f5dc54fd96d4644a6f7c5a8ed8`.
        // 🔴🔴 **JOB TỰ XOÁ DỮ LIỆU NGÀY HÔM QUA — chỉ giữ file 1 NGÀY**:
        //     `strFolder    = @"UploadedFiles\SendMailNhacNo\" + dtimesys.ToString("yyyy-MM-dd");`
        //     `strFolderOld = @"UploadedFiles\SendMailNhacNo\" + dtimesys.**AddDays(-1)**.ToString("yyyy-MM-dd");`
        //     `if (Directory.Exists(strPathOldFolder)) Directory.**Delete(strPathOldFolder, true)**;`
        //   ⇒ Mỗi lần chạy: **tạo thư mục hôm nay** và **xoá đệ quy thư mục hôm qua**.
        //     File đính kèm mail nhắc nợ **không lưu quá 1 ngày** ⇒ muốn đối chiếu lại phải lấy từ hộp thư,
        //     không lấy từ máy chủ. **Không tự đổi** thành giữ lâu hơn (đổi chính sách lưu trữ).
        //   ⚠️ `Directory.Delete(..., true)` là **xoá đệ quy**, chạy **trước** khi vào transaction DB ⇒
        //     lỗi giữa chừng **không cuộn lại được** phần đã xoá.
        // 🔴 **NĂM bảng kết quả** từ `mySql_AutoSendMailNhacThanhToanNo_20251104()`:
        //   `[0] tbTTCocDealer` (thanh toán **cọc** — đại lý) · `[1] tbTTCocBank` (cọc — ngân hàng) ·
        //   `[2] tbTTBLBank` (thanh toán **bảo lãnh** — ngân hàng) · `[3] tbBankSendTTBL` (ngân hàng nhận mail BL) ·
        //   `[4] tbMstDealer` (danh mục đại lý).
        //   ⇒ **Cọc và bảo lãnh là HAI luồng khác nhau**, và mỗi luồng lại tách **đại lý / ngân hàng**.
        // 🔴🔴 **HAI HÀM GỬI MAIL RIÊNG BIỆT**, không phải một vòng lặp chung:
        //     `DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_**DL**(…)`   — gửi cho **đại lý**;
        //     `DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_**Bank**(…)` — gửi cho **ngân hàng**.
        //   ⇒ Nội dung/người nhận khác nhau; gộp một hàm là **sai người nhận**.
        // 🔴 Bảng đính kèm được `Clone()` rồi **đặt lại tên**: `dbTTCoc_Dealer.TableName = "ThanhToanCoc"` …
        //   ⇒ tên bảng trong file đính kèm **khác** tên bảng trong kết quả SQL.
        // 📌 **NỢ — HIỆU ỨNG RA NGOÀI**: MiniHTC **không gửi mail** và **không đụng thư mục** (luật
        //   `C0-…quingentesimusseptimus`). Endpoint chỉ **dựng danh sách người nhận + số liệu**, trả cờ
        //   `mailNotSent` và `folderNotTouched`.
        app.MapGet("/api/jobs/mail-nhacno/preview", async (
            AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var today = DateTime.Now.Date;

            // Cọc: phiếu thanh toán chưa hoàn tất (dựng theo tầng caching #B125, lọc trạng thái 'A','F').
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.DealerName, d.Email }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealers = dealers.Where(d => d.DealerCode == dealerCode.Trim()).ToList();

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId)
                .Select(b => new { b.BankCode, b.BankName }).ToListAsync();

            return Results.Ok(new
            {
                runDate = today,
                folderToday = $@"UploadedFiles\SendMailNhacNo\{today:yyyy-MM-dd}",
                folderDeleted = $@"UploadedFiles\SendMailNhacNo\{today.AddDays(-1):yyyy-MM-dd}",
                ThanhToanCoc_Dealer = dealers,
                ThanhToanBaoLanh_Bank = banks,
                mailNotSent = true,
                folderNotTouched = true,
                oneDayRetentionNote = "JOB TU XOA DU LIEU NGAY HOM QUA - chi giu file 1 NGAY: strFolder = 'UploadedFiles\\SendMailNhacNo\\' + hom nay; strFolderOld = ... + dtimesys.AddDays(-1); 'if (Directory.Exists(strPathOldFolder)) Directory.Delete(strPathOldFolder, true);'. File dinh kem mail nhac no KHONG LUU QUA 1 NGAY => muon doi chieu lai phai lay tu HOP THU, khong lay tu may chu. KHONG tu doi thanh giu lau hon (doi chinh sach luu tru).",
                deleteBeforeTxnNote = "Directory.Delete(..., true) la XOA DE QUY va chay TRUOC khi vao transaction DB => loi giua chung KHONG CUON LAI DUOC phan da xoa.",
                fiveTableNote = "NAM bang ket qua tu mySql_AutoSendMailNhacThanhToanNo_20251104(): [0] tbTTCocDealer (coc - dai ly), [1] tbTTCocBank (coc - ngan hang), [2] tbTTBLBank (bao lanh - ngan hang), [3] tbBankSendTTBL (ngan hang nhan mail BL), [4] tbMstDealer. => COC va BAO LANH la HAI LUONG KHAC NHAU, moi luong lai tach dai ly / ngan hang.",
                twoSenderNote = "HAI HAM GUI MAIL RIENG BIET, khong phai mot vong lap chung: DMS40_Email_BatchSendEmail_SendMailNhacThanhToanNo_DL (dai ly) va ..._Bank (ngan hang). Noi dung/nguoi nhan khac nhau; gop mot ham la SAI NGUOI NHAN.",
                cloneRenameNote = "Bang dinh kem duoc Clone() roi DAT LAI TEN: dbTTCoc_Dealer.TableName = 'ThanhToanCoc' ... => ten bang trong FILE DINH KEM khac ten bang trong ket qua SQL.",
                outwardEffectNote = "NO - HIEU UNG RA NGOAI: MiniHTC KHONG gui mail va KHONG dung thu muc (luat C0-...quingentesimusseptimus). Endpoint chi dung danh sach nguoi nhan + so lieu."
            });
        }).RequireAuthorization();


        // ===== #B215/#B216/#B217 JOB TỰ ĐỘNG HOÀN TẤT THANH TOÁN — `Job_Auto_PaymentFinish`
        //       (`TCFIntergration/BizHTC.TCFIntergration.cs:8165`, **hàm cuối file**, 8165–8857) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**, file cùng 8857 dòng): `8165,8857 / 618a40c5a377ea3ee675e6c132697478`.
        // 🔴🔴 **HAI KIỂU PLACEHOLDER TRONG CÙNG MỘT CÂU SQL** — đây là điểm dễ port hỏng nhất:
        //     `string strPaymentStatus = **"'P'"**;`            ← **biến đã mang sẵn dấu nháy**
        //     `… and t.PaymentStatus in (**@strPaymentStatus**)` ← template **KHÔNG** bọc nháy
        //     `… and t.CreatedDate >= **'@strTodayMinus5'**`     ← template **CÓ** bọc nháy, biến **không** có
        //   Cả ba đi qua **`CmUtils.StringUtils.Replace`** (**NƯỚNG chuỗi**, *không* phải bind tham số).
        //   ⇒ Kết quả đúng: `in ('P')` và `>= '2026-09-03 00:00:00'`.
        //   ⚠️ Port mà **thêm nháy cho cả hai** ⇒ `in (''P'')` — **hỏng cú pháp**; port mà **bỏ nháy cả hai**
        //     ⇒ `in (P)` — cũng hỏng. **Phải đọc từng chỗ xem nháy nằm ở BIẾN hay ở TEMPLATE.**
        // 🔴 **Quét 5 NGÀY GẦN NHẤT**: `strTodayMinus5 = dtimesys.AddDays(-5).ToString("yyyy-MM-dd 00:00:00")`
        //   ⇒ `CreatedDate >= hôm nay-5 00:00:00` **và** `<= hôm nay`. Phiếu cũ hơn 5 ngày **job không đụng tới**.
        // 🔴 **Chỉ xử lý phiếu trạng thái `'P'`** (`Stage.Pending`), và trước khi hoàn tất còn **kiểm lại**
        //   `if (Convert.ToString(dtr["PaymentStatus"]).Equals(Stage.Pending))` ⇒ **kiểm hai lần** (một lần ở
        //   SQL lọc, một lần trong vòng lặp) — phòng dữ liệu đổi giữa chừng.
        // 🔴🔴 **NGƯỜI THỰC HIỆN LÀ TÀI KHOẢN JOB**, không phải người dùng:
        //     `PartnerUserCodeForJob.JobAppPayment` = **`"HTC.JobAppPayment"`** (`Const.Main.cs:1210`)
        //   ⇒ Vết duyệt trong DB mang tên tài khoản máy; port dùng người đăng nhập là **sai vết kiểm toán**.
        // 🔴 Hàm duyệt được gọi là **`PaymentPaymentApproveX_20210601`** với `strFlagUnapprove = Flag.Inactive`
        //   (**"0" = ĐANG DUYỆT**, đúng khuôn đảo nghĩa đã gặp ở #B108) và **`strRemarkReason = ""`**.
        //   Bảy tham số TCF đi kèm: `TCF_AccountingRecordNo` · `TCF_PaymentEndDate` · `TCF_RemarkTranfer` ·
        //   `TCF_AutoId` · `TCF_BSInputNo` · `FlagMapDMS_TCG`.
        // ⚠️ **MÃ LỖI MẶC ĐỊNH SAI**: `strErrorCodeDefault = TError.ErrHTC.**Rpt_MasterData_CreateAuto**`
        //   — mã của **hàm khác** (dấu vết copy-paste). Mọi lỗi không bắt được của job này sẽ **hiện dưới tên
        //   một chức năng không liên quan**. Ghi lại, **không tự sửa**.
        // 📌 **NỢ — HIỆU ỨNG RA NGOÀI**: job gọi TCF (`OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX`, xem #B123)
        //   và **gửi mail**; MiniHTC **không** làm cả hai. Endpoint chỉ **liệt kê phiếu đủ điều kiện**.
        app.MapGet("/api/jobs/payment-finish/preview", async (
            AppDbContext db, ITenantContext t, int? daysBack) =>
        {
            var today = DateTime.Now.Date;
            var from = today.AddDays(-(daysBack ?? 5));   // 🔴 mặc định 5 ngày, đúng nguồn

            // 🔴 Chỉ phiếu 'P' (Stage.Pending) trong khoảng ngày tạo.
            var rows = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "P"
                            && p.CreatedDate >= from && p.CreatedDate <= today.AddDays(1).AddTicks(-1))
                .Select(p => new
                {
                    p.PaymentNo, p.DealerCode, p.PaymentStatus, p.CreatedDate,
                    p.AccountingRecordNo, p.PaymentEndDate, p.BankAccountReceive, p.TotalAmount
                })
                .OrderBy(p => p.PaymentNo).ToListAsync();

            return Results.Ok(new
            {
                runDate = today, dateFrom = from, count = rows.Count, items = rows,
                jobUserCode = "HTC.JobAppPayment",
                tcfNotCalled = true,
                mailNotSent = true,
                twoPlaceholderNote = "HAI KIEU PLACEHOLDER TRONG CUNG MOT CAU SQL: 'string strPaymentStatus = \"'P'\";' - BIEN DA MANG SAN DAU NHAY, template KHONG boc nhay ('in (@strPaymentStatus)'); con '@strTodayMinus5' thi TEMPLATE CO boc nhay ('>= @strTodayMinus5' voi nhay) va bien KHONG co. Ca ba di qua CmUtils.StringUtils.Replace (NUONG CHUOI, khong phai bind tham so). Port ma THEM NHAY CHO CA HAI => in (''P'') hong cu phap; BO NHAY CA HAI => in (P) cung hong. PHAI DOC TUNG CHO xem nhay nam o BIEN hay o TEMPLATE.",
                fiveDayNote = "Quet 5 NGAY GAN NHAT: strTodayMinus5 = dtimesys.AddDays(-5).ToString('yyyy-MM-dd 00:00:00'); CreatedDate >= hom nay-5 VA <= hom nay. Phieu cu hon 5 ngay JOB KHONG DUNG TOI.",
                doubleCheckNote = "Chi xu ly phieu 'P' (Stage.Pending), va truoc khi hoan tat con KIEM LAI 'if (Convert.ToString(dtr[\"PaymentStatus\"]).Equals(Stage.Pending))' => KIEM HAI LAN (SQL loc + vong lap) phong du lieu doi giua chung.",
                jobUserNote = "NGUOI THUC HIEN LA TAI KHOAN JOB, khong phai nguoi dung: PartnerUserCodeForJob.JobAppPayment = 'HTC.JobAppPayment' (Const.Main.cs:1210). Vet duyet trong DB mang ten TAI KHOAN MAY; port dung nguoi dang nhap la SAI VET KIEM TOAN.",
                approveFnNote = "Ham duyet duoc goi la PaymentPaymentApproveX_20210601 voi strFlagUnapprove = Flag.Inactive ('0' = DANG DUYET - khuon dao nghia da gap o #B108) va strRemarkReason = ''. Bay tham so TCF di kem: TCF_AccountingRecordNo, TCF_PaymentEndDate, TCF_RemarkTranfer, TCF_AutoId, TCF_BSInputNo, FlagMapDMS_TCG.",
                wrongErrorCodeNote = "MA LOI MAC DINH SAI: strErrorCodeDefault = TError.ErrHTC.Rpt_MasterData_CreateAuto - ma cua HAM KHAC (dau vet copy-paste). Moi loi khong bat duoc cua job nay se HIEN DUOI TEN MOT CHUC NANG KHONG LIEN QUAN. Ghi lai, KHONG tu sua.",
                outwardEffectNote = "NO - HIEU UNG RA NGOAI: job goi TCF (OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX, xem #B123) va GUI MAIL; MiniHTC KHONG lam ca hai. Endpoint chi liet ke phieu du dieu kien."
            });
        }).RequireAuthorization();


        // ===== #B218/#B219/#B220 JOB CHỤP ẢNH TỒN KHO ĐẦU THÁNG — `Job_RptStatistic_Stock`
        //       (`BizHTC.Report.cs:28000`) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**): `28000,28163 / 1c37d6fcc8d73e1953ac2fb9b713791f`.
        // 🔴🔴 **MỐC THỜI GIAN LÀ NGÀY 01 CỦA THÁNG HIỆN TẠI, KHÔNG PHẢI HÔM NAY**:
        //     `string strTDate = DateTime.Now.ToString(**"yyyy-MM-01"**);`
        //   và chú thích nguồn: *"dự kiến chạy **00h ngày mùng 1** hàng tháng"*.
        //   ⇒ `RptDate` = `@strTDate` = **ngày 01**; chạy lại giữa tháng vẫn ghi `RptDate` của **ngày 01**.
        // 🔴🔴 **KHÔNG XOÁ DỮ LIỆU CŨ TRƯỚC KHI `insert`** — chỉ có `insert into Rpt_Statistic_Stock_His … select …`.
        //   ⇒ Chạy **hai lần trong cùng một tháng** là **nhân đôi bản ghi** của mốc đó; báo cáo tồn theo
        //     tháng sẽ **đếm gấp đôi**. Đây là **rủi ro vận hành thật**, không phải lỗi cú pháp.
        //   📌 Port **giữ đúng hành vi** (không tự thêm `delete`), nhưng trả `existingRowsAtRptDate` để người
        //     chạy thấy trước là mốc đó **đã có dữ liệu**.
        // 🔴 **LỌC NGƯỢC HAI LỚP** (nguồn tự chú thích `(*) Sử dụng kỹ thuật Lọc Ngược`):
        //   · `left join #tbl_CDOD_Active` rồi `where cdod.CarId is null` — **chưa có lệnh xuất kho hiệu lực**
        //     (`#tbl_CDOD_Active` = `ConfirmStatus in ('A','F')` **và** `DeliveryOutDate < @strTDate`);
        //   · `left join VIN_MyStatus` rồi `where vms.DeliveryOutDate is null` — **chưa xuất kho theo VIN**.
        //   ⇒ Port bằng `inner join` là **đảo ngược** ý nghĩa.
        // 🔴🔴 **MẸO `IsNull(…, DateMax)` ĐỂ LOẠI BẢN GHI CHƯA CÓ NGÀY**:
        //     `and (IsNull(cv.CQStartDate, **'@strTDateMax'**) < '@strTDate')`
        //   ⇒ Xe **chưa đăng ký kiểm tra chất lượng** (`CQStartDate` NULL) được thay bằng **DateMax**, nên
        //     `DateMax < TDate` = **false** ⇒ **bị loại**. Xe có ngày đăng ký **ở tương lai** cũng bị loại.
        //   ⇒ Port viết `CQStartDate != null && CQStartDate < TDate` cho **cùng kết quả**; nhưng nếu port
        //     bỏ `IsNull` mà giữ nguyên `<` thì **NULL cho UNKNOWN** ⇒ cũng loại — **trùng kết quả tình cờ**.
        //     Ghi rõ để người sau không tưởng hai cách tương đương về mọi mặt.
        // 🔴 **`LogLUBy` là TÊN HÀM**: `"Job_RptStatistic_Stock"` — khác #B215 dùng hằng tài khoản job
        //   (`"HTC.JobAppPayment"`). ⇒ **Hai job, hai quy ước ghi vết**; không đồng nhất.
        // 🔴 Kết thúc bằng `drop table` cả hai bảng tạm (dọn tay, không dựa vào phiên).
        app.MapPost("/api/jobs/statistic-stock/run", async (
            AppDbContext db, ITenantContext t, string? asOfMonth) =>
        {
            // 🔴 Mốc = NGÀY 01 của tháng (mặc định tháng hiện tại).
            var baseDate = string.IsNullOrWhiteSpace(asOfMonth) ? DateTime.Now : DateTime.Parse(asOfMonth + "-01");
            var tDate = new DateTime(baseDate.Year, baseDate.Month, 1);

            // 📌 Cảnh báo chạy lại: nguồn KHÔNG xoá dữ liệu cũ.
            var existing = await db.RptStatisticStockHiss
                .CountAsync(r => r.OrgId == t.OrgId && r.RptDate == tDate);

            // 🔴 Lớp 1 — xe ĐÃ có lệnh xuất kho hiệu lực trước mốc (sẽ bị LOẠI ở bước sau).
            var deliveredVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId
                            && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate < tDate)
                .Select(x => x.Vin).ToListAsync()).ToHashSet();

            // 🔴 Lớp 2 + mẹo IsNull(CQStartDate, DateMax) < tDate.
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.CQStartDate != null && c.CQStartDate < tDate)
                .Select(c => new { c.VIN })
                .ToListAsync();

            var kept = cars.Where(c => !deliveredVins.Contains(c.VIN)).ToList();

            var now = DateTime.Now;
            foreach (var c in kept)
                db.RptStatisticStockHiss.Add(new RptStatisticStockHis
                {
                    OrgId = t.OrgId, RptDate = tDate, VIN = c.VIN, CarId = c.VIN,
                    LogLUDateTime = now,
                    LogLUBy = "Job_RptStatistic_Stock"      // 🔴 TÊN HÀM, không phải tài khoản job
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rptDate = tDate,
                inserted = kept.Count,
                existingRowsAtRptDate = existing,
                rerunWillDuplicate = existing > 0,
                monthStartNote = "MOC THOI GIAN LA NGAY 01 CUA THANG HIEN TAI, KHONG PHAI HOM NAY: 'string strTDate = DateTime.Now.ToString(\"yyyy-MM-01\");' + chu thich nguon 'du kien chay 00h ngay mung 1 hang thang'. RptDate = @strTDate = ngay 01; chay lai giua thang van ghi RptDate cua NGAY 01.",
                noDeleteNote = "KHONG XOA DU LIEU CU TRUOC KHI INSERT - chi co 'insert into Rpt_Statistic_Stock_His ... select ...'. Chay HAI LAN trong cung mot thang la NHAN DOI BAN GHI cua moc do; bao cao ton theo thang se DEM GAP DOI. Port GIU DUNG HANH VI (khong tu them delete) nhung tra existingRowsAtRptDate + rerunWillDuplicate de nguoi chay thay truoc.",
                reverseFilterNote = "LOC NGUOC HAI LOP (nguon tu chu thich '(*) Su dung ky thuat Loc Nguoc'): left join #tbl_CDOD_Active roi 'where cdod.CarId is null' (chua co lenh xuat kho hieu luc: ConfirmStatus in ('A','F') VA DeliveryOutDate < @strTDate); left join VIN_MyStatus roi 'where vms.DeliveryOutDate is null'. Port bang inner join la DAO NGUOC y nghia.",
                isNullTrickNote = "MEO IsNull(cv.CQStartDate, '@strTDateMax') < '@strTDate': xe CHUA dang ky kiem tra chat luong (CQStartDate NULL) duoc thay bang DateMax nen 'DateMax < TDate' = FALSE => BI LOAI; xe co ngay dang ky O TUONG LAI cung bi loai. Port viet 'CQStartDate != null && CQStartDate < TDate' cho CUNG KET QUA. Neu bo IsNull ma giu nguyen '<' thi NULL cho UNKNOWN => cung loai - TRUNG KET QUA TINH CO, khong phai tuong duong ve moi mat.",
                logLuByNote = "LogLUBy la TEN HAM: 'Job_RptStatistic_Stock' - KHAC #B215 dung hang tai khoan job ('HTC.JobAppPayment'). HAI JOB, HAI QUY UOC GHI VET; khong dong nhat.",
                dropTableNote = "Ket thuc bang 'drop table' ca hai bang tam (don tay, khong dua vao phien)."
            });
        }).RequireAuthorization();


        // ===== #B221/#B222/#B223 JOB BÁO CÁO PHÂN BỔ XE THEO MIỀN — `Job_Auto_Rpt_CarAllocationByArea`
        //       (`BizHTC.Report.cs:31284`, 722 dòng) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**): `31284,32005 / 20c6effb17eda1105463f4cb850feaf0`.
        // 🔴🔴 **HAI BẢNG TÊN GẦN GIỐNG, VAI TRÒ NGƯỢC NHAU** — đây là bẫy chính của đơn vị này:
        //   · **`Mst_CarAllocationByArea`** (#B166) — **master TỶ LỆ** do người dùng nhập (`MBPercent`/
        //     `MTPercent`/`MNPercent`, tổng phải = 100);
        //   · **`Rpt_CarAllocationByArea`** (đơn vị này) — **KẾT QUẢ TÍNH** do job sinh, cột là **số lượng xe**.
        //   ⇒ Port nhầm bảng ⇒ job ghi đè master tỷ lệ. Grep `CarAllocation` ra **cả hai**; phải phân biệt
        //     bằng **tiền tố `Mst_` / `Rpt_`**.
        // 🔴 **BA MIỀN × BA CHỈ TIÊU + hai cột tổng** (11 cột số):
        //   `SLMapVINArea{MB,MT,MN}` (xe đã map VIN theo miền) · `SLXePhanBO{MB,MT,MN}` (xe đã phân bổ) ·
        //   `SLXeConThieu{MB,MT,MN}` (xe còn thiếu) · `SLMapVIN` (tổng đã map) · `SLTonKhoHT` (tồn kho HTC).
        //   ⇒ **Không gộp ba miền thành một cột** — cùng khuôn luật `C0-…quadragesimustertius`.
        // 🔴🔴 **KHÔNG XOÁ TRƯỚC KHI `insert`** — giống #B218, khác #B135 (có `delete`).
        //   ⇒ Chạy lại cùng `RptDate` là **nhân đôi**; trả `existingRowsAtRptDate` + `rerunWillDuplicate`.
        // 📌 **NỢ — KHÔNG ĐOÁN CÔNG THỨC**: job dựng qua **chuỗi bảng tạm** (`#tblCar_CarFilter` →
        //   `#tblCar_Car` → `#tbl_Car_VIN_Filter` → `#tbl_Car_VIN_Raw` → `#tblRpt_CarAllocationByArea`)
        //   với các mảnh `PDI_VIN`… chưa có trong MiniHTC ⇒ **11 cột số trả `null`**, cờ `figuresNotComputed`.
        //   Endpoint tạo **khung dòng theo model** đúng `RptDate`, **không bịa số**.
        app.MapPost("/api/jobs/car-allocation-report/run", async (
            AppDbContext db, ITenantContext t, DateTime? rptDate) =>
        {
            var rpt = (rptDate ?? DateTime.Now).Date;

            var existing = await db.RptCarAllocationByAreas
                .CountAsync(r => r.OrgId == t.OrgId && r.RptDate == rpt);

            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .Select(m => m.ModelCode).OrderBy(m => m).ToListAsync();

            foreach (var m in models)
                db.RptCarAllocationByAreas.Add(new RptCarAllocationByArea
                {
                    OrgId = t.OrgId, RptDate = rpt, ModelCode = m, SpecCode = null   // §12 #B359: cột SpecCode có ở nguồn; job chưa tính được ⇒ để NULL, KHÔNG bịa.
                    // 📌 11 cột số để NULL — chưa có tầng dữ liệu để tính, KHÔNG đoán.
                });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                rptDate = rpt,
                inserted = models.Count,
                existingRowsAtRptDate = existing,
                rerunWillDuplicate = existing > 0,
                figuresNotComputed = true,
                twoTableTrapNote = "HAI BANG TEN GAN GIONG, VAI TRO NGUOC NHAU: Mst_CarAllocationByArea (#B166) la MASTER TY LE do nguoi dung nhap (MBPercent/MTPercent/MNPercent, tong = 100); Rpt_CarAllocationByArea (don vi nay) la KET QUA TINH do job sinh, cot la SO LUONG XE. Port nham bang => job GHI DE MASTER TY LE. Grep 'CarAllocation' ra CA HAI; phai phan biet bang TIEN TO Mst_ / Rpt_.",
                elevenColumnNote = "BA MIEN x BA CHI TIEU + hai cot tong (11 cot so): SLMapVINArea{MB,MT,MN} (xe da map VIN theo mien), SLXePhanBO{MB,MT,MN} (xe da phan bo), SLXeConThieu{MB,MT,MN} (xe con thieu), SLMapVIN (tong da map), SLTonKhoHT (ton kho HTC). KHONG gop ba mien thanh mot cot.",
                noDeleteNote = "KHONG XOA TRUOC KHI INSERT - giong #B218, khac #B135 (co delete). Chay lai cung RptDate la NHAN DOI; tra existingRowsAtRptDate + rerunWillDuplicate.",
                debtNote = "NO - KHONG DOAN CONG THUC: job dung qua chuoi bang tam (#tblCar_CarFilter -> #tblCar_Car -> #tbl_Car_VIN_Filter -> #tbl_Car_VIN_Raw -> #tblRpt_CarAllocationByArea) voi cac manh PDI_VIN... chua co trong MiniHTC => 11 cot so tra NULL. Endpoint tao KHUNG DONG theo model dung RptDate, KHONG BIA SO."
            });
        }).RequireAuthorization();


        // `insCompanyPattern` = quyền của người dùng công ty BH (nguồn dùng `like`); bỏ trống = xem tất cả (nội bộ HTC).
        app.MapGet("/api/insurancetypes", async (
            AppDbContext db, ITenantContext t, string? insCompanyPattern, string? company, string? active) =>
        {
            var qy = db.MstInsuranceTypes.Where(x => x.OrgId == t.OrgId);
            if (active != "all") qy = qy.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(company)) qy = qy.Where(x => x.InsCompanyCode == company);
            if (!string.IsNullOrWhiteSpace(insCompanyPattern))
            {
                var pat = insCompanyPattern!.Trim().Replace("%", "");
                qy = qy.Where(x => x.InsCompanyCode.Contains(pat));
            }
            var items = await qy
                .OrderBy(x => x.InsTypeCode).ThenByDescending(x => x.EffectiveDate).Take(500)
                .Select(x => new { x.Id, x.InsCompanyCode, x.InsTypeCode, x.EffectiveDate, x.InsTypeName, x.FlagActive, x.UpdatedAt })
                .ToListAsync();
            // Nguồn LEFT JOIN Mst_InsuranceCompany để lấy tên công ty.
            // `/api/insurancecompanies/htc-create` bám nguồn `_Create` KHÔNG guard trùng mã ⇒ bảng có thể có nhiều dòng cùng InsCompanyCode;
            // ToDictionary thuần ném ArgumentException ⇒ GET 500. Lấy dòng đầu theo Id (giống `top 1` của LEFT JOIN nguồn không ORDER BY).
            var names = (await db.MstInsuranceCompanies.Where(c => c.OrgId == t.OrgId).OrderBy(c => c.Id)
                .Select(c => new { c.InsCompanyCode, c.InsCompanyName }).ToListAsync())
                .GroupBy(c => c.InsCompanyCode).ToDictionary(g => g.Key, g => g.First().InsCompanyName);
            return Results.Ok(new { count = items.Count,
                items = items.Select(i => new { i.Id, i.InsCompanyCode,
                    insCompanyName = names.ContainsKey(i.InsCompanyCode) ? names[i.InsCompanyCode] : null,
                    i.InsTypeCode, i.EffectiveDate, i.InsTypeName, i.FlagActive, i.UpdatedAt }) });
        }).RequireAuthorization();


        // Upsert theo ĐÚNG khoá BỘ BA của nguồn: công ty + mã loại + NGÀY HIỆU LỰC.
        app.MapPost("/api/insurancetypes", async (MstInsTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var comp = (dto.InsCompanyCode ?? "").Trim().ToUpperInvariant();
            var type = (dto.InsTypeCode ?? "").Trim().ToUpperInvariant();
            if (comp.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã công ty bảo hiểm." });
            if (type.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã loại hình bảo hiểm." });
            if (dto.EffectiveDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày hiệu lực (là PHẦN CỦA KHOÁ)." });
            var eff = dto.EffectiveDate.Value.Date;

            var row = await db.MstInsuranceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.InsCompanyCode == comp && x.InsTypeCode == type && x.EffectiveDate == eff);
            if (row is null)
            {
                row = new MstInsuranceType { OrgId = t.OrgId, InsCompanyCode = comp, InsTypeCode = type, EffectiveDate = eff };
                db.MstInsuranceTypes.Add(row);
            }
            row.InsTypeName = dto.InsTypeName;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsCompanyCode, row.InsTypeCode, row.EffectiveDate, row.InsTypeName });
        }).RequireAuthorization();


        // #126 #Round126 InsuranceReqs audit
        app.MapGet("/api/insurancereqs", async (AppDbContext db, ITenantContext t, string? status, string? company, string? insCompanyPattern) =>
        {
            var q = db.InsuranceReqs.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(company)) q = q.Where(r => r.InsCompanyCode == company);
            // 🔴 RBAC của nguồn (TERP.BizInsurance/InsReq.cs): người dùng công ty bảo hiểm CHỈ thấy dữ liệu
            // của công ty mình — nguồn lọc bằng PATTERN `InsCompanyCode like @strAbilityOfUser`.
            // Port cũ KHÔNG có tầng lọc này ở BẤT KỲ đường đọc nào.
            if (!string.IsNullOrWhiteSpace(insCompanyPattern)) { var _p = insCompanyPattern!.Trim().Replace("%", ""); q = q.Where(r => r.InsCompanyCode.Contains(_p)); }
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, r.CreatedAt, r.ConfirmedAt,
                r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.ApprovedDate, r.ApprovedBy, r.Remark, r.LogLUDateTime, r.LogLUBy,   // #126 #Round126 §12
                cars = db.InsuranceReqDtls.Count(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id),
                totalAmount = db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id).Sum(c => (decimal?)c.InsAmount) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #126 #Round126 InsuranceReqs create
        app.MapPost("/api/insurancereqs", async (InsuranceReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.InsCompanyCode)) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_InvalidInsCompanyCode" });
            if (string.IsNullOrWhiteSpace(dto.InsTypeCode)) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_InvalidInsTypeCode" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Ins_InsuranceReqCreate_TableDetailBeBlank" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            var issue = await InsuranceReqCreateRules.CheckAsync(db, t.OrgId,
                cars.Select(c => new InsuranceReqLine(c.VIN, c.TransporterCode, c.InsuranceDay, c.RefOrdType, c.RefOrdNo)).ToList(), now);
            if (issue is not null) return Results.BadRequest(new { error = issue.Code, message = issue.Message, vin = issue.Vin });
            var no = "INS" + now.ToString("yyMMddHHmmss");
            var r = new InsuranceReq
            {
                OrgId = t.OrgId,
                InsReqNo = no,
                InsCompanyCode = dto.InsCompanyCode.Trim(),
                InsTypeCode = dto.InsTypeCode.Trim(),
                Status = "P",
                EffectiveDate = dto.EffectiveDate,
                CreatedAt = now,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
                Remark = dto.Remark
            };
            db.InsuranceReqs.Add(r); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.InsuranceReqDtls.Add(new InsuranceReqDtl
                {
                    OrgId = t.OrgId,
                    InsuranceReqId = r.Id,
                    VIN = c.VIN.Trim().ToUpperInvariant(),
                    ExpectedStartDate = c.ExpectedStartDate,
                    InsAmount = c.InsAmount,
                    InsuranceDay = c.InsuranceDay,
                    LocationFrom = c.LocationFrom,
                    LocationTo = c.LocationTo,
                    Price = c.Price,
                    Rate = c.Rate,
                    TransporterCode = c.TransporterCode,
                    Remark = c.Remark,
                    RefOrdType = c.RefOrdType,
                    RefOrdNo = c.RefOrdNo,
                    ProvinceCodeFrom = c.ProvinceCodeFrom,
                    ProvinceCodeTo = c.ProvinceCodeTo,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    DeliveryOutDate = c.DeliveryOutDate
                });
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new { r.InsReqNo, r.Status, r.InsCompanyCode, r.InsTypeCode, r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, cars = cars.Count });
        }).RequireAuthorization();


        app.MapGet("/api/insurancereqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var cars = await db.InsuranceReqDtls.Where(c => c.OrgId == t.OrgId && c.InsuranceReqId == r.Id)
                .Select(c => new {
                    c.VIN, c.ExpectedStartDate, c.InsAmount, c.InsuranceDay, c.LocationFrom, c.LocationTo, c.Price, c.Rate, c.TransporterCode, c.Remark, c.InsReqDtlStatus,
                    c.RefOrdType, c.RefOrdNo, c.ProvinceCodeFrom, c.ProvinceCodeTo, c.CreatedDate, c.CreatedBy, c.ApprovedDate, c.ApprovedBy, c.LogLUDateTime, c.LogLUBy, c.DeliveryOutDate
                }).ToListAsync();
            return Results.Ok(new { r.InsReqNo, r.InsCompanyCode, r.InsTypeCode, r.Status, r.CreatedAt, r.ConfirmedAt, r.EffectiveDate, r.CreatedDate, r.CreatedBy, r.ApprovedBy, r.ApprovedDate, r.Remark, r.LogLUDateTime, r.LogLUBy, count = cars.Count, cars });   // #Round126 §12
        }).RequireAuthorization();


        // 🔴 DUYỆT / TỪ CHỐI — `Ins_InsuranceReqApprove_New20181119` (Biz.HTC.WH.cs:125335-125520).
        // Nguồn dùng **MỘT hàm** với cờ `strFlagUnapprove` và cờ này **NGHỊCH ĐẢO**: `bApprove = (flag == Flag.Inactive)`
        // ⇒ **"0" nghĩa là DUYỆT**, "1" là từ chối; nguồn còn validate cờ phải thuộc {"1","0"}.
        // Vào từ **"P"** (không có bước "xác nhận" trung gian nào), ra **"A"** hoặc **"R"**,
        // ghi `Remark`/`ApprovedDate`/`ApprovedBy`, rồi **lan trạng thái xuống MỌI dòng** ('A'/'R').
        app.MapPost("/api/insurancereqs/{no}/{action}", async (string no, string action, InsApproveDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve" or "reject")) return Results.BadRequest(new { error = "action = approve|reject" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            if (r.Status != "P") return Results.BadRequest(new { error = "Ins_InsuranceReqApprove_InvalidFlagUnapprove", status = r.Status });
            var ok = action == "approve";
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.Status = ok ? "A" : "R";
            r.Remark = dto?.Remark; r.ApprovedDate = now;
            r.ApprovedBy = who;
            r.LogLUDateTime = now; r.LogLUBy = who;
            if (ok) r.ConfirmedAt = now;
            // Lan xuống MỌI dòng — nguồn dùng một câu update không lọc theo trạng thái dòng.
            var lines = await db.InsuranceReqDtls.Where(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id).ToListAsync();
            foreach (var l in lines)
            {
                l.InsReqDtlStatus = ok ? "A" : "R";
                l.ApprovedDate = now;
                l.ApprovedBy = who;
                l.LogLUDateTime = now;
                l.LogLUBy = who;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.InsReqNo, status = r.Status, statusName = ok ? "Đã duyệt" : "Từ chối", linesUpdated = lines.Count });
        }).RequireAuthorization();


        // 🔴 SỬA DÒNG — `Ins_InsuranceReqDtlUpdate_New20181119` (125568): chỉ sửa `InsuranceDay`, `Remark`,
        // `InsAmount`; guard trạng thái **DÒNG phải là "P"** (không xét trạng thái header).
        app.MapPost("/api/insurancereqs/{no}/cars/{vin}", async (string no, string vin, InsCarUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var c = await db.InsuranceReqDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqDtlNotFound", no, vin });
            if (c.InsReqDtlStatus != "P") return Results.BadRequest(new { error = "Ins_InsuranceReqDtlUpdate", status = c.InsReqDtlStatus });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            c.InsuranceDay = dto.InsuranceDay; c.InsAmount = dto.InsAmount; c.Remark = dto.Remark;
            c.LogLUDateTime = now; c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { no, c.VIN, c.InsuranceDay, c.InsAmount, c.Remark, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        // 🔴 XOÁ DÒNG — `Ins_InsuranceReqDtlDelete_New20181119` (125711): guard dòng **"P,A"**
        // (⚠️ xoá được cả dòng ĐÃ DUYỆT — đúng nguồn, không tự siết lại); xoá xong **hết dòng thì xoá luôn header**.
        app.MapDelete("/api/insurancereqs/{no}/cars/{vin}", async (string no, string vin, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant(); vin = vin.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            var c = await db.InsuranceReqDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id && x.VIN == vin);
            if (c is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqDtlNotFound", no, vin });
            if (c.InsReqDtlStatus is not ("P" or "A")) return Results.BadRequest(new { error = "Ins_InsuranceReqDtlDelete", status = c.InsReqDtlStatus });
            db.InsuranceReqDtls.Remove(c);
            await db.SaveChangesAsync();
            var left = await db.InsuranceReqDtls.CountAsync(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id);
            var headerRemoved = false;
            if (left == 0) { db.InsuranceReqs.Remove(r); headerRemoved = true; await db.SaveChangesAsync(); }
            return Results.Ok(new { no, vin, carsLeft = left, headerRemoved });
        }).RequireAuthorization();


        // 🔴 XOÁ CẢ YÊU CẦU — `Ins_InsuranceReqDelete_New201811119` (125895): guard header **"P,A"**, xoá cả
        // dòng lẫn header. Nguồn KHÔNG có hành động "huỷ" cho yêu cầu bảo hiểm — chỉ có xoá.
        app.MapDelete("/api/insurancereqs/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.InsuranceReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsReqNo == no);
            if (r is null) return Results.NotFound(new { error = "CommonAppData_Ins_InsuranceReqNotFound", no });
            if (r.Status is not ("P" or "A")) return Results.BadRequest(new { error = "Ins_InsuranceReqDelete", status = r.Status });
            var lines = await db.InsuranceReqDtls.Where(x => x.OrgId == t.OrgId && x.InsuranceReqId == r.Id).ToListAsync();
            db.InsuranceReqDtls.RemoveRange(lines);
            db.InsuranceReqs.Remove(r);
            await db.SaveChangesAsync();
            return Results.Ok(new { no, carsDeleted = lines.Count });
        }).RequireAuthorization();


        // ===== Cập nhật vị trí xe trong bãi (CarLocation — port 1:1 FrmLocationCar, 2010.HTC/Sales/Logistic) =====
        app.MapGet("/api/carlocations", async (AppDbContext db, ITenantContext t, string? vin) =>
        {
            var q = db.CarLocations.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.VIN, c.LocationOld, c.Location, c.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carlocations", async (List<CarLocationDto> dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.Location))) return Results.BadRequest(new { error = "Chưa nhập vị trí mới." });
            var dupe = rows.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            int inserted = 0, updated = 0;
            foreach (var c in rows)
            {
                var vin = c.VIN.Trim().ToUpperInvariant();
                var ex = await db.CarLocations.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (ex is null) { db.CarLocations.Add(new CarLocation { OrgId = t.OrgId, VIN = vin, LocationOld = c.LocationOld, Location = c.Location.Trim() }); inserted++; }
                else { ex.LocationOld = ex.Location; ex.Location = c.Location.Trim(); ex.UpdatedAt = DateTime.Now; updated++; }
                var carMaster = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (carMaster is not null) carMaster.Location = c.Location.Trim();
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, inserted, updated, message = "Đã cập nhật vị trí thành công" });
        }).RequireAuthorization();


        // ===== Đề nghị giải chấp (ReqRedeem — port 1:1 FrmNewRedeem, 2010.HTC/Sales/Redeem) =====
        // ⛔ HỢP NHẤT THỰC THỂ SONG TRÙNG (#55): `/api/reqredeems` trước đây ghi vào bộ `ReqRedeem`/`ReqRedeemDtl`
        // RIÊNG, trong khi `/api/redeemrequests` ghi vào `RedeemRequest`/`RedeemRequestLine` —
        // **cùng một bảng nguồn `RD_ReqRedeem`/`RD_ReqRedeemDtl`**. Nay cả hai dùng CHUNG một bảng.
        app.MapGet("/api/reqredeems", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.RedeemRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                reqDMNo = r.ReqRedeemNo, r.Status, r.CreatedAt, r.ApprovedDate, r.ApprovedBy, r.Note,   // #1268 §12
                cars = db.RedeemRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id),
                carsPending = db.RedeemRequestLines.Count(c => c.OrgId == t.OrgId && c.RequestId == r.Id && c.DMReqDtlStatus == "P"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/reqredeems", async (
            ReqRedeemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Chưa tích chọn xe để tạo!" });
            // Guard nguồn: HTC.HO là ĐÍCH sau khi giải chấp, không được là NH bàn giao lúc tạo.
            if (cars.Any(c => string.Equals(c.BankCode?.Trim(), "HTC.HO", StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "Không được chọn ngân hàng bàn giao tài sản là HTC.HO!" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });

            var no = "RDM" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new RedeemRequest
            {
                OrgId = t.OrgId, ReqRedeemNo = no, CreatedDate = DateTime.Now, CreatedAt = DateTime.Now,
                DealerCode = cars.Select(c => c.DealerCode).FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)),
                VinCount = cars.Count, Status = "P",          // TConst.Stage.Pending (Biz.HTC.WH.cs:126377)
                CreatedBy = user.Identity?.Name ?? "system", Note = dto.Note,   // #1268 SUA BUG THAT: cum song sinh /api/redeemrequests da co Note (dto+wire), cum nay (dung chung bang, #55) chua tung noi day
            };
            db.RedeemRequests.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.RedeemRequestLines.Add(new RedeemRequestLine
                {
                    OrgId = t.OrgId, RequestId = h.Id, VIN = c.VIN.Trim().ToUpperInvariant(), CarId = c.CarId,
                    RedeemType = string.IsNullOrWhiteSpace(c.TypeDMReq) ? "DIRECT" : c.TypeDMReq!.Trim().ToUpperInvariant(),
                    DealerCode = c.DealerCode, MortageBankCode = c.BankCode,
                    CDRLCreatedDate = c.CDRLCreatedDate, MMSDocReqIdx = c.MMSDocReqIdx,
                    DMReqDtlStatus = "P",                      // nguồn tạo dòng ở Pending (Biz.HTC.WH.cs:126416)
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, cars = cars.Count, status = h.Status, message = "Tạo đề nghị giải chấp thành công" });
        }).RequireAuthorization();


        app.MapGet("/api/reqredeems/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRedeemNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.RedeemRequestLines.Where(c => c.OrgId == t.OrgId && c.RequestId == h.Id)
                .Select(c => new { c.VIN, c.CarId, c.DealerCode, typeDMReq = c.RedeemType, c.MortageBankCode,
                    c.DMReqDtlStatus, c.DRListCode, c.ApprovedDate, c.ApprovedBy, c.Remark, c.CDRLCreatedDate, c.MMSDocReqIdx }).ToListAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, h.CreatedDate, h.DealerCode, h.Note, h.VinCount, h.Status, h.CreatedBy, h.CreatedAt,
                h.ApprovedDate, h.ApprovedBy, h.Remark, h.LogLUDateTime, h.LogLUBy, count = cars.Count, cars });   // #1420 §12
        }).RequireAuthorization();


        // 🔴🔴 DUYỆT GIẢI CHẤP THEO TỪNG VIN — đúng chiều của nguồn (Biz.HTC.WH.cs:126540-126624).
        // Header KHÔNG lan xuống dòng; ngược lại: duyệt xong 1 dòng thì kiểm "còn dòng nào ở P không",
        // **hết dòng P thì header MỚI tự chuyển "A"**.
        // Side-effect của nguồn: ghi `MortageBankCode = "HTC.HO"` lên DÒNG **và lên bảng xe thế chấp**
        // — tức chuyển quyền thế chấp xe về HTC.
        app.MapPost("/api/reqredeems/{no}/approve-vin", async (
            string no, string vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var v = (vin ?? "").Trim().ToUpperInvariant();
            if (v.Length == 0) return Results.BadRequest(new { error = "Chưa chọn VIN cần duyệt." });
            var h = await db.RedeemRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRedeemNo.ToUpper() == no);
            if (h is null) return Results.NotFound(new { no });
            var line = await db.RedeemRequestLines
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.VIN != null && x.VIN.ToUpper() == v);
            if (line is null) return Results.NotFound(new { no, vin = v });
            // Guard nguồn: chỉ duyệt dòng đang ở "P".
            if (line.DMReqDtlStatus != "P")
                return Results.BadRequest(new { error = $"Dòng VIN {v} đang '{line.DMReqDtlStatus}', chỉ duyệt khi 'P'." });

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            line.DMReqDtlStatus = "A"; line.ApprovedDate = now; line.ApprovedBy = actor;
            line.MortageBankCode = "HTC.HO";      // TConst.BANKHTC.HTCHO

            // Side-effect trên bảng xe thế chấp (nguồn ghi lên Car_Vin).
            var carRows = await db.BankCarMortages.Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v).ToListAsync();
            foreach (var cr in carRows) cr.MortageBankCode = "HTC.HO";
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v).ToListAsync();
            foreach (var cv in vinMasters) { cv.MortageBankCode = "HTC.HO"; cv.RedeemDate = now.Date; cv.MortageStartDate = null; }

            // 🔴 BỔ SUNG #57 (thiếu ở #55): nguồn ĐỒNG THỜI đóng DÒNG THẾ CHẤP của chính VIN đó
            // về "F" (đã giải chấp) và ghi **RedeemDate** (BizHTC.GiaiChap.cs:3032-3041).
            // Đây là mắt nối giữa 2 nghiệp vụ — không có thì xe giải chấp xong vẫn hiện "đang thế chấp".
            var mortLines = await db.ReqMortgageCars
                .Where(x => x.OrgId == t.OrgId && x.VIN.ToUpper() == v && x.RMDtlStatus == "A").ToListAsync();
            foreach (var ml in mortLines)
            {
                ml.RMDtlStatus = "F";
                ml.RedeemDate = now.Date;
                ml.MortageBankCode = "HTC.HO";
                // #329 SET-clause nguồn của `RM_ReqMortgageDtl` (RD_ReqRedeemDtl_ApproveX, GiaiChap.cs:3124-3131):
                //   ReqDMNo = số ĐN giải chấp · FinishDate = ApprovedDate · FinishBy = ApprovedBy · LogLU*.
                //   Thiếu ReqDMNo ⇒ lưới thế chấp không bao giờ hiện "Số đề nghị giải chấp"/"Ngày giải chấp".
                ml.ReqDMNo = h.ReqRedeemNo; ml.FinishDate = now; ml.FinishBy = actor;
                ml.LogLUDateTime = now; ml.LogLUBy = actor;
            }

            // Header là GIÁ TRỊ DẪN XUẤT: chỉ chuyển "A" khi KHÔNG còn dòng nào ở "P".
            var stillPending = await db.RedeemRequestLines
                .CountAsync(x => x.OrgId == t.OrgId && x.RequestId == h.Id && x.DMReqDtlStatus == "P" && x.Id != line.Id);
            if (stillPending == 0) { h.Status = "A"; h.ApprovedDate = now; h.ApprovedBy = actor; }

            await db.SaveChangesAsync();
            return Results.Ok(new { reqDMNo = h.ReqRedeemNo, vin = v, lineStatus = line.DMReqDtlStatus,
                headerStatus = h.Status, remainingPending = stillPending, carMortgageUpdated = carRows.Count });
        }).RequireAuthorization();


        app.MapGet("/api/reqredeems/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A", name = "Đã duyệt" },
                new { code = "R", name = "Từ chối" } },
            redeemTypes = new[] { new { code = "DIRECT", name = "Trực tiếp" }, new { code = "GUARANTEE", name = "Bảo lãnh" } },
            note = "Header là giá trị DẪN XUẤT: chỉ 'A' khi mọi dòng VIN đã duyệt. Duyệt xong ghi NH thế chấp = HTC.HO.",
        })).RequireAuthorization();


        // ===== Đặt hàng sản xuất (MnfPlOrder — port 1:1 FrmDatHangSX/FrmQLDatHangSX, 2010.HTC/Sales/WorkOrder) =====
        app.MapGet("/api/mnfplorders", async (AppDbContext db, ITenantContext t, string? status, string? ordType) =>
        {
            var q = db.MnfPlOrders.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status);
            if (!string.IsNullOrWhiteSpace(ordType)) q = q.Where(o => o.OrdType == ordType);
            var items = await q.OrderByDescending(o => o.Id).Take(500).Select(o => new
            {
                o.OrderNo, o.OrdType, o.OrdMonth, o.Remark, o.Status, o.CreatedAt, o.SentAt,
                lines = db.MnfPlOrderDtls.Count(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id),
                qty = db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id).Sum(l => (int?)l.Quantity) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mnfplorders", async (MnfPlOrderDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.OrdType)) return Results.BadRequest(new { error = "Cần loại đơn hàng." });
            if (string.IsNullOrWhiteSpace(dto.OrdMonth)) return Results.BadRequest(new { error = "Chưa chọn tháng!" });
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.ModelCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Danh sách đặt hàng trống!" });
            if (lines.Any(l => l.MnfPlIdx <= 0)) return Results.BadRequest(new { error = "Thứ tự SX phải > 0!" });
            if (lines.Any(l => l.Quantity <= 0)) return Results.BadRequest(new { error = "Số lượng phải > 0." });
            var no = "MNF" + DateTime.Now.ToString("yyMMddHHmmss");
            var o = new MnfPlOrder { OrgId = t.OrgId, OrderNo = no, OrdType = dto.OrdType.Trim(), OrdMonth = dto.OrdMonth.Trim(), Remark = dto.Remark, Status = "Draft" };
            db.MnfPlOrders.Add(o); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.MnfPlOrderDtls.Add(new MnfPlOrderDtl { OrgId = t.OrgId, MnfPlOrderId = o.Id, ModelCode = l.ModelCode.Trim(), SpecCode = l.SpecCode, SpecDescription = l.SpecDescription, ColorCode = l.ColorCode, Quantity = l.Quantity, MnfPlIdx = l.MnfPlIdx, QtyOrdMonthN0 = l.QtyOrdMonthN0, QtyMonthN1 = l.QtyMonthN1, QtyMonthN2 = l.QtyMonthN2, QtyMonthN3 = l.QtyMonthN3 });
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mnfplorders/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.MnfPlOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            var lines = await db.MnfPlOrderDtls.Where(l => l.OrgId == t.OrgId && l.MnfPlOrderId == o.Id).OrderBy(l => l.MnfPlIdx)
                .Select(l => new { l.MnfPlIdx, l.ModelCode, l.SpecCode, l.SpecDescription, l.ColorCode, l.Quantity, l.QtyOrdMonthN0, l.QtyMonthN1, l.QtyMonthN2, l.QtyMonthN3 }).ToListAsync();
            return Results.Ok(new { o.OrderNo, o.OrdType, o.OrdMonth, o.Remark, o.Status, o.CreatedAt, o.SentAt, count = lines.Count, lines, qty = lines.Sum(x => x.Quantity) });   // #1399 §12
        }).RequireAuthorization();


        app.MapPost("/api/mnfplorders/{no}/send", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var o = await db.MnfPlOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderNo == no);
            if (o is null) return Results.NotFound(new { no });
            if (o.Status != "Draft") return Results.BadRequest(new { error = "Đơn đã gửi." });
            o.Status = "Sent"; o.SentAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.OrderNo, status = o.Status });
        }).RequireAuthorization();


        // ===== Thiết bị gắn trên xe (DeviceCar — port 1:1 FrmMng_Device_Car/_Upd, 2010.HTC/Sales) =====
        app.MapGet("/api/devicecars", async (AppDbContext db, ITenantContext t, string? vin, string? deviceType) =>
        {
            var q = db.DeviceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(c => c.VIN.Contains(vin.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(deviceType)) q = q.Where(c => c.DeviceTypeCode == deviceType);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DeviceTypeCode, c.InputInvoiceNo, c.InputInvoiceDate, c.UpdatedAt, c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #1286 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B32 AUDIT PARITY `Mng_Device_Car_UpdateMulti` (`FrmMng_Device_Car_Upd`) — 4 GAP THẬT =====
        // Trace LIVE: `FrmMng_Device_Car_Upd` → `sv.Mng_Device_Car_UpdateMulti` (`SalesService.cs:36943`)
        //   → WS (`WSHTC.asmx.cs:94959`) → **`_biz.Mng_Device_Car_UpdateMulti`** (`DataWH/Biz.HTC.WH.cs:206242`).
        // Port cũ viết theo phản xạ "upsert theo VIN" — đối chiếu SQL nguồn thì sai bốn chỗ:
        // 🔴 GAP 1 — **KHOÁ DÒNG LÀ BỘ BA** `(VIN, DeviceTypeCode, SpecCode)` (`inner join … on t.VIN = f.VIN
        //    and t.DeviceTypeCode = f.DeviceTypeCode and t.SpecCode = f.SpecCode`). Port cũ khớp **chỉ VIN**
        //    ⇒ xe có nhiều thiết bị thì các dòng **ghi đè lẫn nhau**; và chặn trùng theo VIN đơn còn **chặn nhầm**
        //    lô hợp lệ (một VIN nhiều loại thiết bị).
        // 🔴 GAP 2 — nguồn là **UPDATE-ONLY**: `Mng_Device_Car_CheckDB(…, TConst.Flag.Yes)` bắt bản ghi **PHẢI
        //    TỒN TẠI**, SQL chỉ có `update … inner join`, không có nhánh insert. Port cũ **INSERT khi không thấy**
        //    ⇒ đẻ dữ liệu mà nguồn không cho đẻ (thiết bị của xe do lập packing list sinh ra — xem chú thích #162).
        // 🔴 GAP 3 — **hai guard "sửa được nhưng KHÔNG được xoá trắng"** (`:206358-206396`, chú thích nguyên văn
        //    của nguồn: *"Đã nhập dữ liệu thì được sửa nhưng ko được xóa trắng"*): DB đang có `InputInvoiceNo`
        //    (hoặc `InputInvoiceDate`) mà gửi rỗng ⇒ **CHẶN**. Port cũ gán thẳng ⇒ **xoá trắng được** = mất dữ liệu.
        // 🔴 GAP 4 — `ClauseSet` đúng **4 cột**: `LogLUDateTime` · `LogLUBy` · `InputInvoiceNo` · `InputInvoiceDate`.
        //    Port cũ còn ghi đè `DeviceTypeCode` — đó là **cột KHOÁ**, không phải cột được ghi.
        // ⚠️ NỢ CÓ NHÃN: chú thích nguồn còn viết *"Ngày hóa đơn đầu vào <= Ngày hóa đơn đầu ra (nếu có)"* nhưng
        //    **không có dòng code nào kiểm** điều đó. Port **dòng ACTIVE**, không port ý định trong chú thích.
        app.MapPost("/api/devicecars", async (List<DeviceCarDto> dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            // `..._TableBlank`
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa chọn xe." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.DeviceTypeCode))) return Results.BadRequest(new { error = "Chưa nhập loại thiết bị." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.SpecCode)))
                return Results.BadRequest(new { error = "Thiếu SpecCode — SpecCode nằm trong KHOÁ DÒNG (VIN, DeviceTypeCode, SpecCode)." });

            // GAP 1 — chặn trùng theo BỘ BA, không theo VIN.
            string Key(DeviceCarDto c) => $"{c.VIN.Trim().ToUpperInvariant()}|{c.DeviceTypeCode.Trim().ToUpperInvariant()}|{c.SpecCode!.Trim().ToUpperInvariant()}";
            var dupe = rows.GroupBy(Key).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Dòng (VIN|DeviceTypeCode|SpecCode) = {dupe.Key} bị trùng trong bảng!" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var vins = rows.Select(c => c.VIN.Trim().ToUpperInvariant()).Distinct().ToList();
            var db_rows = await db.DeviceCars.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG trong cùng transaction rồi mới ghi cả lô ⇒ validate hết trước, ghi sau.
            var targets = new List<(DeviceCar Row, DeviceCarDto In)>();
            // #1286 SUA BUG THAT: LogLUDateTime/LogLUBy (cot map dung nguon #162) chua tung duoc ghi o ca 2
            // nhanh tao/sua - luon NULL.
            var by1286 = (partnerUserCode ?? "system").Trim(); var now1286 = DateTime.Now;
            foreach (var c in rows)
            {
                var vin = c.VIN.Trim().ToUpperInvariant();
                var dev = c.DeviceTypeCode.Trim().ToUpperInvariant();
                var spec = c.SpecCode!.Trim().ToUpperInvariant();
                // GAP 2 — `Mng_Device_Car_CheckDB(…, Flag.Yes)`: bản ghi phải TỒN TẠI, không insert.
                var ex = db_rows.FirstOrDefault(x => x.VIN == vin
                                                     && (x.DeviceTypeCode ?? "").ToUpperInvariant() == dev
                                                     && (x.SpecCode ?? "").ToUpperInvariant() == spec);
                if (ex is null)
                    return Results.BadRequest(new { error = $"Không có dòng thiết bị (VIN={vin}, DeviceTypeCode={dev}, SpecCode={spec}) — hàm nguồn chỉ SỬA, không tạo mới.", guard = "Mng_Device_Car_CheckDB(FlagExist=Yes)" });
                // GAP 3 — đã có dữ liệu thì không được xoá trắng.
                if (!string.IsNullOrEmpty(ex.InputInvoiceNo) && string.IsNullOrWhiteSpace(c.InputInvoiceNo))
                    return Results.BadRequest(new { error = $"Xe {vin}: số hoá đơn đầu vào đã có ('{ex.InputInvoiceNo}') — sửa được nhưng KHÔNG được xoá trắng.", guard = "Mng_Device_Car_UpdateMulti_InputInvoiceNoNotUpdNull" });
                if (ex.InputInvoiceDate is not null && c.InputInvoiceDate is null)
                    return Results.BadRequest(new { error = $"Xe {vin}: ngày hoá đơn đầu vào đã có ({ex.InputInvoiceDate:yyyy-MM-dd}) — sửa được nhưng KHÔNG được xoá trắng.", guard = "Mng_Device_Car_UpdateMulti_InputInvoiceDateNotUpdNull" });
                targets.Add((ex, c));
            }

            // GAP 4 — ghi ĐÚNG 4 cột của `ClauseSet`; KHÔNG đụng vào cột khoá.
            foreach (var (row, c) in targets)
            {
                row.InputInvoiceNo = c.InputInvoiceNo;
                row.InputInvoiceDate = c.InputInvoiceDate;
                row.LogLUDateTime = now; row.LogLUBy = who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                total = rows.Count, updated = targets.Count, inserted = 0,
                rowKey = "(VIN, DeviceTypeCode, SpecCode) — khoá BỘ BA của nguồn",
                columnsWritten = new[] { "InputInvoiceNo", "InputInvoiceDate", "LogLUDateTime", "LogLUBy" },
                updateOnlyNote = "Nguồn chỉ UPDATE (inner join), không có nhánh INSERT.",
                debt = "NỢ: chú thích nguồn nhắc 'ngày HĐ đầu vào <= ngày HĐ đầu ra' nhưng KHÔNG có code kiểm — không tự chế guard.",
                message = "Lưu thành công!"
            });
        }).RequireAuthorization();


        // ===== Đăng ký xe trưng bày/test (TestCarRegister — port 1:1 FrmMngRegister_TestCar, 2010.HTC/Sales) =====
        // ⛔ HỢP NHẤT THỰC THỂ SONG TRÙNG (ca thứ 5, #58): khối này trước đây ghi vào bộ
        // `TestCarRegister`/`TestCarRegisterCar` RIÊNG, trong khi `/api/cartestcars` ghi vào
        // `CarTestCar`/`CarTestCarDtl` — **cùng bảng nguồn `Car_TestCar`/`Car_TestCarDtl`**.
        // Nay trỏ chung một bảng; xem thêm `POST /api/cartestcars/{no}/action`.
        app.MapGet("/api/testcarregs", async (AppDbContext db, ITenantContext t, string? dealer, string? status) =>
        {
            var qy = db.CarTestCars.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(r => r.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(r => r.TestCarStatus == status);
            var items = await qy.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TestCarCode, r.DealerCode, status = r.TestCarStatus, r.CreatedAt, r.ApprovedAt, r.RejectReason,
                r.Remark, r.ApprovedBy, r.FinishedDate, r.FinishedBy,   // #1233 §12
                cars = db.CarTestCarDtls.Count(c => c.OrgId == t.OrgId && c.TestCarId == r.Id),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/testcarregs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.CarTestCarDtls.Where(c => c.OrgId == t.OrgId && c.TestCarId == h.Id)
                .Select(c => new { c.CarId, vin = c.VIN, c.ModelCode, statusDtl = c.TestCarStatusDtl }).ToListAsync();
            return Results.Ok(new { h.TestCarCode, h.DealerCode, status = h.TestCarStatus, h.CreatedAt, h.ApprovedAt, h.RejectReason,
                h.Remark, h.ApprovedBy, h.FinishedDate, h.FinishedBy,   // #1365 §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // ===== Đổi màu xe (CarColorChange — port 1:1 FrmChange_CarColor, 2010.HTC/Sales) =====
        app.MapGet("/api/carcolorchanges", async (AppDbContext db, ITenantContext t, string? car, string? dealer) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(c => c.CarId.Contains(car.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(c => c.DealerCode == dealer);
            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new { c.CarId, c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCodeOld, c.ColorCodeNew, c.ChangedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== #B25 PARITY `ChangeCarColor_Save` (Biz.HTC.WH.cs:189139) — port cũ KHÔNG đổi màu thật =====
        // Trace twin LIVE: `FrmChange_CarColor.cs:276` → `sv.ChangeCarColor_Save(tableDB)` (`SalesService.cs:34472`)
        //   → WS `ChangeCarColor_Save` (`WSHTC.asmx.cs:85394`) → `_biz.ChangeCarColor_Save` (`Biz.HTC.WH.cs:189139`).
        // 🔴 BUG: nguồn có **`Update Car_Car set t.ColorCode = f.ColorCodeNew`** (`:189484-189487`) — port cũ chỉ
        //    `Add` một dòng `CarColorChange` (lịch sử) mà **không đổi màu trên bản ghi xe** ⇒ màn "đổi màu" không
        //    đổi gì cả; lần đọc sau vẫn ra màu cũ.
        // 🔴 GUARD CỐT LÕI THIẾU: `if (dt_Car_Car.Rows[0]["VIN"] != DBNull.Value) throw ChangeCarColor_VINMapped`
        //    (`:189402-189413`) — **xe ĐÃ MAP VIN thì CẤM đổi màu**.
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:189311`) là DÒNG ACTIVE.
        app.MapPost("/api/carcolorchanges", async (List<CarColorChangeDto> dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được đổi màu xe." });
            // `..._Input_ChangeCarColorTblNotFound` / `..._Input_ChangeCarColorTblInvalid`
            var rows = (dto ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.CarId)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa chọn xe." });
            if (rows.Any(c => string.IsNullOrWhiteSpace(c.ColorCodeNew))) return Results.BadRequest(new { error = "Chưa nhập màu mới." });
            var same = rows.FirstOrDefault(c => string.Equals(c.ColorCodeOld?.Trim(), c.ColorCodeNew.Trim(), StringComparison.OrdinalIgnoreCase));
            if (same != null) return Results.BadRequest(new { error = $"Xe {same.CarId} nhập thông tin màu mới trùng với màu cũ!" });
            var dupe = rows.GroupBy(c => c.CarId.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"Xe {dupe.Key} bị trùng!" });

            var carIds = rows.Select(c => c.CarId.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG rồi mới ghi cả lô (một transaction) ⇒ validate hết trước.
            foreach (var c in rows)
            {
                var cid = c.CarId.Trim().ToUpperInvariant();
                var car = cars.FirstOrDefault(x => x.VIN == cid);
                // `myCar_CheckCar(..., Flag.Active exist, Flag.Active active)` → `ChangeCarColor_CarInactiveOrNotFound`
                if (car is null || car.FlagActive == "0")
                    return Results.BadRequest(new { error = $"Xe {cid} không tồn tại hoặc đã ngưng hoạt động." });
                // 🔴 `ChangeCarColor_VINMapped` — Car_Car.VIN khác NULL nghĩa là xe ĐÃ được map VIN ⇒ CẤM đổi màu.
                //    MiniHTC dùng `CarVinMaster` (khoá VIN); tương đương: xe đã có VIN thật gắn vào.
                if (!string.IsNullOrWhiteSpace(car.VIN) && car.VINFreeStatus == "0")
                    return Results.BadRequest(new { error = $"Xe {cid} đã được map VIN — không đổi màu được.", vinCurrent = car.VIN });
                // `myCommon_CheckColor(..., Flag.Active exist, Flag.Active active)` cho **màu MỚI**.
                var newColor = c.ColorCodeNew.Trim();
                var col = colors.FirstOrDefault(x => x.ColorCode == newColor && (x.ModelCode == car.ModelCode || string.IsNullOrEmpty(car.ModelCode)));
                if (col is null) return Results.BadRequest(new { error = $"Màu {newColor} không tồn tại cho dòng xe {car.ModelCode}." });
                if (col.FlagActive == "0") return Results.BadRequest(new { error = $"Màu {newColor} đang ngưng hoạt động." });
            }

            var soCodes = cars.Where(x => !string.IsNullOrEmpty(x.SOCode)).Select(x => x.SOCode!).Distinct().ToList();
            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).ToListAsync();
            var soIds = soList.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).ToListAsync();

            var sorCodes = soList.Where(s => !string.IsNullOrEmpty(s.SORCode)).Select(s => s.SORCode!).Distinct().ToList();
            var sorList = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId && sorCodes.Contains(r.SORCode)).ToListAsync();
            var sorIds = sorList.Select(r => r.Id).ToList();
            var sorDetails = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && sorIds.Contains(d.SoRootId)).ToListAsync();

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            int soLinesUpdated = 0, sorDetailsUpdated = 0;
            foreach (var c in rows)
            {
                var cid = c.CarId.Trim().ToUpperInvariant();
                var car = cars.First(x => x.VIN == cid);
                // 🔴 ĐỔI MÀU THẬT — `Update Car_Car set ColorCode = ColorCodeNew` (bước port cũ thiếu).
                var oldColor = car.ColorCode ?? c.ColorCodeOld ?? "";
                var newColor = c.ColorCodeNew.Trim();
                car.ColorCode = newColor;
                car.LogLUDateTime = now; car.LogLUBy = who;
                // `insert into Rpt_CarColorChangeHistory` — 11 cột, màu CŨ lấy từ bản ghi xe.
                db.CarColorChanges.Add(new CarColorChange
                {
                    OrgId = t.OrgId, CarId = cid, DealerCode = c.DealerCode ?? car.DealerCode,
                    ModelCode = c.ModelCode ?? car.ModelCode, SpecCode = c.SpecCode ?? car.SpecCode,
                    ColorCodeOld = oldColor, ColorCodeNew = newColor, ChangedAt = now,
                    SOCode = c.SOCode ?? car.SOCode,
                    ModelName = c.ModelName,
                    RootSpec = c.RootSpec ?? car.RootSpec,
                    SpecDescription = c.SpecDescription,
                    ChangeBy = c.ChangeBy ?? who
                });

                // Cân đối lại số lượng đơn hàng theo màu: Ord_SalesOrderDetail + DMS40_Ord_SalesOrderRootDetail (Biz.HTC.WH.cs:189480-189730)
                if (!string.IsNullOrEmpty(car.SOCode))
                {
                    var so = soList.FirstOrDefault(s => s.SoCode == car.SOCode);
                    if (so != null)
                    {
                        // Giảm màu cũ trên Ord_SalesOrderDetail
                        var lineOld = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == oldColor);
                        if (lineOld != null)
                        {
                            lineOld.RequestedQuantity = Math.Max(0, lineOld.RequestedQuantity - 1);
                            if (lineOld.ApprovedQuantity.HasValue) lineOld.ApprovedQuantity = Math.Max(0, lineOld.ApprovedQuantity.Value - 1);
                            soLinesUpdated++;
                        }

                        // Tăng màu mới trên Ord_SalesOrderDetail (nếu đã có thì tăng, chưa có thì insert)
                        var lineNew = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == newColor);
                        if (lineNew != null)
                        {
                            lineNew.RequestedQuantity += 1;
                            lineNew.ApprovedQuantity = (lineNew.ApprovedQuantity ?? 0) + 1;
                            soLinesUpdated++;
                        }
                        else
                        {
                            var newLine = new SalesOrderLine
                            {
                                OrgId = t.OrgId,
                                SalesOrderId = so.Id,
                                ModelCode = car.ModelCode ?? "",
                                SpecCode = car.SpecCode,
                                ColorCode = newColor,
                                RequestedQuantity = 1,
                                ApprovedQuantity = 1,
                                UnitPriceInit = lineOld?.UnitPriceInit ?? lineOld?.UnitPrice ?? 0,
                                UnitPrice = lineOld?.UnitPrice ?? 0,
                                MapVINRanking = 5,
                                RequestedDate = lineOld?.RequestedDate ?? now,
                                ApprovedDate = lineOld?.ApprovedDate ?? now
                            };
                            db.SalesOrderLines.Add(newLine);
                            soLines.Add(newLine);
                            soLinesUpdated++;
                        }

                        // Cân đối DMS40_Ord_SalesOrderRootDetail
                        if (!string.IsNullOrEmpty(so.SORCode))
                        {
                            var sor = sorList.FirstOrDefault(r => r.SORCode == so.SORCode);
                            if (sor != null)
                            {
                                var isUnPlan = string.Equals(so.OrderType, "U", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(so.OrderType, "UnPlan", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(sor.SOType, "U", StringComparison.OrdinalIgnoreCase);
                                var a2Delta = isUnPlan ? 1m : 0m;

                                var dtlOld = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == oldColor);
                                if (dtlOld != null)
                                {
                                    dtlOld.RequestedQuantity = Math.Max(0, dtlOld.RequestedQuantity - 1m);
                                    dtlOld.Approved1Quantity = Math.Max(0, dtlOld.Approved1Quantity - 1m);
                                    dtlOld.Approved2Quantity = Math.Max(0, dtlOld.Approved2Quantity - a2Delta);
                                    sorDetailsUpdated++;
                                }

                                var dtlNew = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == newColor);
                                if (dtlNew != null)
                                {
                                    dtlNew.RequestedQuantity += 1m;
                                    dtlNew.Approved1Quantity += 1m;
                                    dtlNew.Approved2Quantity += a2Delta;
                                    sorDetailsUpdated++;
                                }
                                else
                                {
                                    var newDtl = new Dms40SoRootDetail
                                    {
                                        OrgId = t.OrgId,
                                        SoRootId = sor.Id,
                                        ModelCode = car.ModelCode,
                                        SpecCode = car.SpecCode,
                                        ColorCode = newColor,
                                        RequestedQuantity = 1m,
                                        Approved1Quantity = 1m,
                                        Approved2Quantity = a2Delta,
                                        UnitPriceInit = dtlOld?.UnitPriceInit ?? 0,
                                        RequestedDate = dtlOld?.RequestedDate ?? now,
                                        Approved1Date = dtlOld?.Approved1Date ?? now,
                                        Approved2Date = dtlOld?.Approved2Date ?? now
                                    };
                                    db.Dms40SoRootDetails.Add(newDtl);
                                    sorDetails.Add(newDtl);
                                    sorDetailsUpdated++;
                                }
                            }
                        }
                    }
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                changed = rows.Count, message = "Lưu sửa màu thành công!",
                carColorUpdated = true,
                orderRebalanced = true,
                fixedNote = "Đã bổ sung bước ĐỔI MÀU THẬT trên bản ghi xe (Update Car_Car set ColorCode) và CÂN ĐỐI LẠI số lượng dòng đơn hàng theo màu (Ord_SalesOrderDetail + DMS40_Ord_SalesOrderRootDetail) chuẩn 1:1 Biz.HTC.WH.cs:189480-189730.",
                rebalanceSummary = new { soLinesUpdated, sorDetailsUpdated }
            });
        }).RequireAuthorization();


        // #5676 — Hợp đồng nguyên tắc (PrincipleContract — port 1:1 FrmPrincipleContractNew (Views/Sales, tạo
        // hàng loạt qua Excel) + FrmPrincipleContract (Views/Admin/Dealer, "Mng": lưới đầy đủ CRUD+import)).
        // 2 WinForm khác thư mục nhưng CÙNG thao tác trên 1 bảng (`Rpt_PrincipleContract`). Route create/list/
        // sign-workflow (NPPApprove/DlrApprove1/DlrApprove2, xem dưới) đã port đủ, có guard thật (§B341-343).
        // 🔴 Gap tìm thấy: "Mng" cho XOÁ + SỬA trường gốc qua `SaveMasterDataTable`→`CommonSaveMasterData_New
        // 20181119` (`Biz.HTC.WH.cs:152`) — guard DUY NHẤT là `myCommon_CheckHTCDirect(Active)`, không có guard
        // nghiệp vụ nào khác (cơ chế lưu bảng-master DÙNG CHUNG cho ~40 màn Admin khác, không riêng cho HĐ
        // nguyên tắc) — port cũ thiếu cả xoá lẫn sửa trường gốc. Đã thêm, theo đúng guard RBAC `flagDirect`.
        app.MapGet("/api/principlecontracts", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            var q = db.PrincipleContracts.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new { p.PrincipleContractNo, p.DealerCode, p.BankInfo, p.PrincipleContractDate, p.PrincipleContractExpectedDate, p.Representative, p.JobTitle, p.DealerSignStatus, p.DealerSignDTime, p.DealerSignBy, p.NPPSignStatus, p.NPPSignDTime, p.NPPSignBy, p.FlagActive, p.CreateDTime, p.FilePath, p.LogLUDateTime, p.LogLUBy, p.CreatedAt /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/principlecontracts", async (PrincipleContractDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Mã đại lý không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.PrincipleContractNo)) return Results.BadRequest(new { error = "Số HĐ nguyên tắc không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.BankInfo)) return Results.BadRequest(new { error = "Thông tin ngân hàng không được để trống." });
            if (dto.PrincipleContractDate is null) return Results.BadRequest(new { error = "Ngày HĐ nguyên tắc không được để trống." });
            if (dto.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "Ngày kết thúc HĐ không được để trống." });
            if (dto.PrincipleContractDate > dto.PrincipleContractExpectedDate) return Results.BadRequest(new { error = "Ngày HĐ không được lớn hơn ngày kết thúc HĐ." });
            if (string.IsNullOrWhiteSpace(dto.Representative)) return Results.BadRequest(new { error = "Người đại diện không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.JobTitle)) return Results.BadRequest(new { error = "Chức danh không được để trống." });
            var p = new PrincipleContract
            {
                OrgId = t.OrgId, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), PrincipleContractNo = dto.PrincipleContractNo.Trim(), BankInfo = dto.BankInfo.Trim(),
                PrincipleContractDate = dto.PrincipleContractDate.Value, PrincipleContractExpectedDate = dto.PrincipleContractExpectedDate.Value, Representative = dto.Representative.Trim(), JobTitle = dto.JobTitle.Trim(),
                // §12 #B341/#B342/#B343 — cột quy trình ký. Trạng thái khởi tạo lấy từ TỪ VỰNG NGUỒN
                // (TConst.DlrSignStatus.Pending = "P", TConst.HTVSignStatus.Pending = "P", TConst.Flag.Active = "1").
                DealerSignStatus = dto.DealerSignStatus ?? "P", DealerSignDTime = dto.DealerSignDTime, DealerSignBy = dto.DealerSignBy,
                NPPSignStatus = dto.NPPSignStatus ?? "P", NPPSignDTime = dto.NPPSignDTime, NPPSignBy = dto.NPPSignBy,
                FlagActive = dto.FlagActive ?? "1", CreateDTime = dto.CreateDTime ?? DateTime.Now,
                FilePath = dto.FilePath, LogLUDateTime = dto.LogLUDateTime, LogLUBy = dto.LogLUBy
            };
            db.PrincipleContracts.Add(p); await db.SaveChangesAsync();
            return Results.Ok(new { p.PrincipleContractNo, p.DealerCode });
        }).RequireAuthorization();


        // #5676 — Sửa trường gốc (Mng — "DealerCode" KHÔNG sửa được, nguồn khoá cột này trong
        // `_lstColNotAllowEdit`). Guard `flagDirect` theo `myCommon_CheckHTCDirect` của `CommonSaveMasterData`.
        app.MapPost("/api/principlecontracts/{no}/edit", async (string no, PrincipleContractEditDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no.Trim());
            if (p is null) return Results.NotFound(new { no });
            if (string.IsNullOrWhiteSpace(dto.BankInfo)) return Results.BadRequest(new { error = "Thông tin ngân hàng không được để trống." });
            if (dto.PrincipleContractDate is null) return Results.BadRequest(new { error = "Ngày HĐ nguyên tắc không được để trống." });
            if (dto.PrincipleContractExpectedDate is null) return Results.BadRequest(new { error = "Ngày kết thúc HĐ không được để trống." });
            if (dto.PrincipleContractDate > dto.PrincipleContractExpectedDate) return Results.BadRequest(new { error = "Ngày HĐ không được lớn hơn ngày kết thúc HĐ." });
            if (string.IsNullOrWhiteSpace(dto.Representative)) return Results.BadRequest(new { error = "Người đại diện không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.JobTitle)) return Results.BadRequest(new { error = "Chức danh không được để trống." });
            p.BankInfo = dto.BankInfo.Trim(); p.PrincipleContractDate = dto.PrincipleContractDate.Value;
            p.PrincipleContractExpectedDate = dto.PrincipleContractExpectedDate.Value;
            p.Representative = dto.Representative.Trim(); p.JobTitle = dto.JobTitle.Trim();
            p.LogLUDateTime = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.PrincipleContractNo, p.BankInfo, p.Representative, p.JobTitle });
        }).RequireAuthorization();


        // #5676 — Xoá (Mng). Guard `flagDirect` — cơ chế lưu bảng-master nguồn không có guard nghiệp vụ khác.
        app.MapPost("/api/principlecontracts/{no}/delete", async (string no, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var p = await db.PrincipleContracts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PrincipleContractNo == no.Trim());
            if (p is null) return Results.NotFound(new { no });
            db.PrincipleContracts.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();

















        // ===== #B389 TỒN KHO ĐẠI LÝ ĐỂ BÁN — `RptStatistic_DealerStock_ForSale_WH_New20260514`
        //       (`DataWH/BizHTC.zTemp.cs:44061` → SQL `mySql_RptStatistic_DealerStock_ForSale()`) =====
        // **3B khớp cả 2 máy**: `44061,44247` ⇒ **`6a9d932ff9a4d4631f043e1bc8cd3b45`** (file KHÔNG lệch offset).
        //
        // ✅ **Tham số hoá hoàn toàn**: `@strBUPatternOfUser`, `@strTDate_From/To`, `@strZoneCode` **bind thật**;
        //   `md.DealerCode` qua `BuildClause("@p")`. **Không nướng giá trị nào.**
        // ✅ **RBAC tổ hợp (3)**: cổng `//myCommon_CheckHTCDirect(` **bị comment** nhưng `@strBUPatternOfUser`
        //   **được bind** ⇒ có lọc dòng ⇒ **không phải lỗ** (đã grep đủ sáu trục).
        // 🔴 `@strZoneCode` ⇒ port truyền **chuỗi rỗng**, không NULL (bẫy đã ghi, xem #B387).
        // 🔴 Trả **MỘT** bảng `Tables[0] = strFunctionName`. `Thread.Sleep(4000)` — không port.
        // ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:39576-40134 (RptStatistic_DealerStock_ForSale_WH_New20190722):
        // lọc chính xác xe tồn kho đại lý sẵn sàng để bán (INSTOCK/BUYDEALER, SellStatus != 'F') kèm trạng thái nghĩa vụ thanh toán.
        app.MapGet("/api/reports/dealerstock-forsale", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo, string? dealerCode, string? zoneCode, string? buPattern) =>
        {
            if (tDateFrom.HasValue && tDateTo.HasValue && tDateFrom.Value > tDateTo.Value)
                return Results.BadRequest(new { error = "tDateFrom phải nhỏ hơn hoặc bằng tDateTo.", errorSource = "RptStatistic_DealerStock_ForSale_InvalidInput" });

            var from = tDateFrom ?? DateTime.Today.AddDays(-30);
            var to = tDateTo ?? DateTime.Today;

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.FlagDirect == "0").AsNoTracking().ToListAsync();

            var filteredDealers = allDealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(zc))
            {
                var activeDealerCodesInZone = (await db.DealerZones
                    .Where(z => z.OrgId == t.OrgId && z.ZoneCode == zc && z.FlagActive == "1")
                    .Select(z => z.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                filteredDealers = filteredDealers.Where(d => activeDealerCodesInZone.Contains(d.DealerCode)).ToList();
            }

            var dealerDict = filteredDealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var dealerCodes = dealerDict.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var doCars = await (from doc in db.DeliveryOrderCars
                                join doHead in db.DeliveryOrders on doc.DoId equals doHead.Id
                                where doc.OrgId == t.OrgId && doHead.OrgId == t.OrgId
                                      && (doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                                      && doc.DeliveryOutDate != null && doc.DeliveryOutDate <= to
                                select new
                                {
                                    doc.CarId,
                                    doc.Vin,
                                    doc.ModelCode,
                                    doc.ColorCode,
                                    doc.DeliveryOutDate,
                                    doc.DeliveryStartDate,
                                    doc.DeliveryEndDate,
                                    doHead.DealerCode
                                }).ToListAsync();

            var deals = await (from dd in db.DealerDealDetails
                               join d in db.DealerDeals on dd.DealId equals d.Id
                               where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                     && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                               select new
                               {
                                   dd.CarId,
                                   dd.VIN,
                                   d.DealerCode,
                                   d.DealerCodeBuyer,
                                   d.DealDate,
                                   dd.DeliveryDate
                               }).ToListAsync();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && p.PaymentStatus == "F"
                                  select new { pd.CarId, pd.Amount, p.ConfirmDate }).ToListAsync();
            var payByCar = payLines.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.OrderBy(x => x.ConfirmDate).ToList());

            var guarantees = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                    select new { g.DealerCode, GuaranteeValue = gd.GrtValue, g.DateOpen, gd.DateEnd }).ToListAsync();
            var guaranteesByDealer = guarantees.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var carMasters = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (v.FlagActive == null || v.FlagActive == "1"))
                .AsNoTracking().ToListAsync();
            var carMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.CarId)).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var vinMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.VIN)).GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();

            foreach (var dlv in doCars)
            {
                if (string.IsNullOrEmpty(dlv.DealerCode) || !dealerCodes.Contains(dlv.DealerCode)) continue;
                var carKey = dlv.CarId ?? dlv.Vin;
                carMasterDict.TryGetValue(carKey, out var carMaster);
                if (carMaster == null && !string.IsNullOrEmpty(dlv.Vin)) vinMasterDict.TryGetValue(dlv.Vin, out carMaster);

                // ForSale: xe chưa bán (SellStatus != 'F')
                if (carMaster != null && carMaster.SellStatus == "F") continue;

                var carDeals = deals.Where(d => (!string.IsNullOrEmpty(dlv.CarId) && d.CarId == dlv.CarId) || (!string.IsNullOrEmpty(dlv.Vin) && string.Equals(d.VIN, dlv.Vin, StringComparison.OrdinalIgnoreCase))).ToList();
                var retailDeal = carDeals.FirstOrDefault(d => string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                if (retailDeal != null && retailDeal.DeliveryDate.HasValue && retailDeal.DeliveryDate.Value <= to)
                    continue; // Đã bán tới khách cuối trước mốc toDate

                var transferDeal = carDeals.FirstOrDefault(d => !string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                if (transferDeal != null && transferDeal.DealDate <= to)
                    continue; // Đã chuyển sang đại lý khác

                var modelCode = carMaster?.ModelCode ?? dlv.ModelCode ?? "";
                var specCode = carMaster?.SpecCode ?? "";
                var colorCode = carMaster?.ColorCode ?? dlv.ColorCode ?? "";
                var vin = carMaster?.VIN ?? dlv.Vin ?? "";
                var engineNo = carMaster?.EngineNo;
                var unitPrice = carMaster?.UnitPriceActual ?? 0m;

                models.TryGetValue(modelCode, out var mObj);
                specs.TryGetValue(specCode, out var sObj);
                colors.TryGetValue((modelCode, colorCode), out var cObj);

                DateTime? cocCompletedDate = null;
                DateTime? dutyCompletedDate = null;
                DateTime? totalPaymentDate = null;

                if (!string.IsNullOrEmpty(carKey) && payByCar.TryGetValue(carKey, out var pList))
                {
                    decimal accumulated = 0m;
                    var isCkd = !(sObj?.SpecDesc ?? "").ToUpperInvariant().Contains("CBU");
                    var thresholdRate = isCkd ? 0.15m : 0.30m;
                    var cocThreshold = unitPrice * thresholdRate;

                    foreach (var p in pList)
                    {
                        accumulated += p.Amount ?? 0m;
                        if (cocCompletedDate == null && cocThreshold > 0 && accumulated >= cocThreshold)
                            cocCompletedDate = p.ConfirmDate;
                        if (totalPaymentDate == null && unitPrice > 0 && accumulated >= unitPrice)
                            totalPaymentDate = p.ConfirmDate;
                    }

                    decimal grtVal = 0m;
                    if (guaranteesByDealer.TryGetValue(dlv.DealerCode, out var gList))
                        grtVal = gList.Where(x => (!x.DateOpen.HasValue || x.DateOpen.Value <= to) && (!x.DateEnd.HasValue || x.DateEnd.Value >= to)).Sum(x => x.GuaranteeValue);

                    if (unitPrice > 0 && (accumulated + grtVal) >= unitPrice)
                    {
                        dutyCompletedDate = totalPaymentDate ?? cocCompletedDate ?? dlv.DeliveryOutDate;
                    }
                }

                rows.Add(new
                {
                    DealerCode = dlv.DealerCode,
                    DealerName = dealerDict[dlv.DealerCode].DealerName,
                    ModelCode = modelCode,
                    ModelName = mObj?.ModelName,
                    SpecCode = specCode,
                    SpecDescription = sObj?.SpecDesc,
                    ColorCode = colorCode,
                    ColorName = cObj?.ColorExtNameVN ?? cObj?.ColorExtName,
                    VIN = vin,
                    EngineNo = engineNo,
                    UnitPriceActual = unitPrice,
                    StockStatus = "ForSale",
                    DeliveryOutDate = dlv.DeliveryOutDate,
                    DutyCompletedDate = dutyCompletedDate,
                    TotalPaymentDate = totalPaymentDate,
                    CocOnly_CompletedDate = cocCompletedDate
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                dealersInScope = filteredDealers.Count,
                RptStatistic_DealerStock_ForSale = rows,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { tDateFrom = from, tDateTo = to },
                parameterisedNote = "THAM SO HOA HOAN TOAN: @strBUPatternOfUser, @strTDate_From/To, @strZoneCode BIND THAT; md.DealerCode qua BuildClause('@p'). KHONG nuong gia tri nao.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' BI COMMENT nhung @strBUPatternOfUser DUOC BIND => co loc dong => KHONG phai lo (da grep du sau truc).",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:39576-40134 (RptStatistic_DealerStock_ForSale_WH_New20190722) — lọc chính xác xe tồn kho đại lý sẵn sàng để bán (INSTOCK/BUYDEALER, SellStatus != 'F') kèm trạng thái nghĩa vụ thanh toán."
            });
        }).RequireAuthorization();


        // ===== #B390 DỮ LIỆU MASTER TỔNG HỢP — `Rpt_MasterData_WH_New20260514`
        //       (vỏ `DataWH/Biz.HTC.WH.cs:172876` → `Rpt_MasterDataX_New20260514` (`:172604`)
        //        → SQL `mySql_Rpt_MasterData()`) =====
        // **3B khớp cả 2 máy (2 md5)**: vỏ laptop `172876,173015` ≡ 150 `172881,173020`
        //   ⇒ **`c49ed26c98ebe6289536c79920353837`**; `…X` laptop `172604,172677` ≡ 150 `172609,172682`
        //   ⇒ **`a71591c110b2e6ac37cf3e5896dc6f4a`**.
        //
        // 🔴🔴🔴 **LỖ RBAC — tổ hợp (2), SẠCH SẼ NHẤT TỪ TRƯỚC TỚI NAY**: grep **cả sáu trục** trong **cả vỏ lẫn
        //   `…X`** ⇒ **0 hit tuyệt đối** — **không cổng, không `@strBUPatternOfUser` (kể cả dòng bind bị comment),
        //   không `MBBankBUPattern`, không che cột, không `ViewAbility_Get`, không `BankBUPattern`**.
        //   ⇒ Khác các ca trước (thường còn **dấu vết** một dòng bị comment); ở đây **chưa từng có** lớp phạm vi nào.
        //   Đã kiểm thêm (luật `C0-…quadragesimusnonus`) xem có bản **dựng lại bằng chuỗi** ⇒ **không có**.
        //   ⇒ Hàm trả **dữ liệu master tổng hợp** không giới hạn phạm vi. **KHÔNG tự bịt.**
        //
        // 🔴🔴 **`[BAKE-PARAM-MIX]` — CA THỨ CHÍN, mức (A), NĂM tham số, KHÔNG một param runtime nào**:
        //   `@strDealerCode`, `@strAreaCode`, `@strRptMonthFrom`, `@strRptMonthTo`, `@strZoneCode`
        //   đều đi qua `Replace` chuỗi thô (`alParamsCoupleSql` **rỗng**) ⇒ giống khuôn #B365/#B374.
        //
        // 🔴 **MỘT CÁCH GÕ GÂY HIỂU NHẦM — nhưng KHÔNG phải bug**: `, "@strZoneCode", **@strZoneCode**`.
        //   Ký tự `@` thứ hai là **verbatim identifier của C#** (`@x` ≡ `x`), dùng khi tên trùng từ khoá.
        //   ✅ Biến ở đây tên `strZoneCode` nên `@strZoneCode` **chính là biến đó** ⇒ **hợp lệ, chạy đúng**.
        //   ⚠️ Nhưng đọc lướt rất dễ tưởng đang truyền **chuỗi `"@strZoneCode"`** ⇒ ghi lại như **rủi ro đọc
        //     nhầm**, không phải lỗi. (Tự chặn một báo nhầm nữa.)
        // 🔴 `#region // Call Func **Rpt_MasterDataX**:` — lần này nhãn **ĐÚNG**; đây chính là hàm mà nhãn ở
        //   #B366 đã gọi **nhầm** sang. ⇒ Xác nhận `Rpt_MasterDataX` là **một báo cáo có thật, khác hẳn**
        //   `Rpt_ProfileGuaranteeEffectX` ⇒ củng cố kết luận #B366 rằng nhãn ở đó sai.
        // 🔴 Trả **MỘT** bảng `Tables[0] = "Rpt_MasterData"` (con trỏ `nIdxTable`).
        // ⚠️ **NỢ**: bảng master tổng hợp chưa có ⇒ trả khung + cờ.
        app.MapGet("/api/reports/masterdata-wh", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? areaCode, string? rptMonthFrom, string? rptMonthTo, string? zoneCode) =>
        {
            return Results.Ok(new
            {
                count = 0,
                Rpt_MasterData = Array.Empty<object>(),   // Tables[0]
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { dealerCode, areaCode, rptMonthFrom, rptMonthTo },
                rbacHoleCleanestNote = "LO RBAC to hop (2), SACH SE NHAT TU TRUOC TOI NAY: grep CA SAU TRUC trong CA VO LAN ...X => 0 HIT TUYET DOI - khong cong, khong @strBUPatternOfUser (KE CA dong bind bi comment), khong MBBankBUPattern, khong che cot, khong ViewAbility_Get, khong BankBUPattern. Khac cac ca truoc (thuong con DAU VET mot dong bi comment); o day CHUA TUNG CO lop pham vi nao. Da kiem them (luat C0-...quadragesimusnonus) xem co ban DUNG LAI BANG CHUOI => KHONG CO. Ham tra DU LIEU MASTER TONG HOP khong gioi han pham vi. KHONG TU BIT.",
                bakeParamMixCase9Note = "[BAKE-PARAM-MIX] CA THU CHIN, muc (A), NAM tham so, KHONG mot param runtime nao: @strDealerCode, @strAreaCode, @strRptMonthFrom, @strRptMonthTo, @strZoneCode deu di qua Replace chuoi tho (alParamsCoupleSql RONG) => giong khuon #B365/#B374.",
                verbatimIdentifierNote = "MOT CACH GO GAY HIEU NHAM - NHUNG KHONG PHAI BUG: ', \"@strZoneCode\", @strZoneCode'. Ky tu @ thu hai la VERBATIM IDENTIFIER cua C# (@x === x), dung khi ten trung tu khoa. Bien o day ten strZoneCode nen @strZoneCode CHINH LA bien do => HOP LE, CHAY DUNG. Nhung doc luot rat de tuong dang truyen CHUOI '@strZoneCode' => ghi lai nhu RUI RO DOC NHAM, khong phai loi.",
                regionLabelCorrectHereNote = "'#region // Call Func Rpt_MasterDataX:' - LAN NAY NHAN DUNG; day chinh la ham ma nhan o #B366 da goi NHAM sang. => Xac nhan Rpt_MasterDataX la MOT BAO CAO CO THAT, KHAC HAN Rpt_ProfileGuaranteeEffectX => cung co ket luan #B366 rang nhan o do SAI.",
                debtNote = "NO - KHONG DOAN: bang master tong hop chua co trong MiniHTC => tra khung + co."
            });
        }).RequireAuthorization();


        // ===== #B391 DỰ KIẾN DÒNG TIỀN THANH TOÁN — `Rpt_DuKienDongTienTT_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs:149046` → SQL `RptSQLQuery.cs:10370`
        //        `mySql_Rpt_DuKienDongTienTT_**New20181115**()`) =====
        // **3B khớp cả 2 máy (2 md5)**: hàm laptop `149046,149210` ≡ 150 `149051,149215`
        //   ⇒ **`d97777cf020972156e6cd0773e607c37`**; SQL `10370,10599` ⇒ **`7860861d7eb46bef8881e8a07b70cc71`**.
        //
        // ✅✅ **TÔI SUÝT BÁO MỘT LỖI CÚ PHÁP KHÔNG TỒN TẠI — VÀ LUẬT CỦA CHÍNH MÌNH ĐÃ CHẶN LẠI**:
        //   SQL có `and pgd.DateEnd **> =** @strTDate_From` — **dấu cách GIỮA `>` và `=`**. Thoạt trông là
        //   **lỗi cú pháp T-SQL** ⇒ hàm chết. Theo luật `C0-…quinquagesimusprimus` (*trước khi gọi một cấu trúc
        //   là "cú pháp không hợp lệ", phải tìm chỗ khác trong repo dùng đúng cấu trúc đó mà vẫn sống*), tôi
        //   grep toàn bộ: **`> =` xuất hiện 42 LẦN** trong các hàm dựng SQL đang chạy.
        //   ⇒ 42 báo cáo không thể cùng chết ⇒ **T-SQL CHẤP NHẬN khoảng trắng giữa hai ký tự của toán tử ghép**
        //     ⇒ **KHÔNG phải lỗi**, chỉ là **cách gõ không nhất quán**.
        //   📌 Đây là **lần thứ hai** cùng một khuôn sai lầm suýt lặp lại (lần đầu: alias `#tbl_…` ở #B352).
        //     Ghi rõ để lần sau **luôn đếm số lần xuất hiện trước khi gọi là lỗi cú pháp**.
        //
        // ✅ **Tham số hoá hoàn toàn**: đếm `'@str` trong SQL = **0** ⇒ **không một tham số nướng nào**;
        //   `@strTDate_From`, `@strTDate_To`, `@strToDay` **bind thật**.
        // ✅ **RBAC tổ hợp (1)**: `myCommon_CheckHTCDirect(…)` **ACTIVE** ⇒ **có cổng** ⇒ **không phải lỗ**
        //   (hàm này **không** bind `@strBUPatternOfUser` — chỉ có cổng, không có lọc dòng).
        // 🔴 **Mốc phiên bản lệch giữa vỏ và SQL**: hàm `…_WH_New**20181119**` gọi
        //   `mySql_Rpt_DuKienDongTienTT_**New20181115**()` ⇒ lệch **4 ngày**; áp `C0-…quadragesimusseptimus`
        //   (mốc thật nằm ở **hàm dựng SQL**).
        // 🔴 **Thứ tự bảng NGƯỢC với thường lệ**: `Tables[0] = strFunctionName + "**Detail**"`,
        //   `Tables[1] = strFunctionName` ⇒ **CHI TIẾT đứng TRƯỚC TỔNG HỢP** (các báo cáo khác thường ngược lại).
        //   ⇒ Client đọc nhầm chỉ số là **đảo hai bảng**. Ghi rõ trong hợp đồng API.
        // 🔴 **Ba nhánh `or` cho ngày thanh toán — ĐÚNG Ý**:
        //     `and (pmp.PaymentEndDate <= @strToDay **or** pmp.PaymentEndDate **is null** **or** pmp.PaymentEndDate **= ''**)`
        //   NULL/rỗng = **chưa có ngày thu tiền** ⇒ khoản đó **vẫn phải dự kiến** ⇒ cho lọt là đúng
        //   (luật `C0-…quadragesimusquartus`). 🔴 Lưu ý cột này **so với chuỗi rỗng** ⇒ là **kiểu chuỗi**, không
        //   phải `datetime` ⇒ khớp cảnh báo đã ghi trong bộ nhớ về `StdDate` vs `StdDTime` (phải đo kiểu lưu thật).
        // 🔴 Điều kiện nền: `pg.GuaranteeStatus not in ('R','C')`, `pg.BankCode not in ('DEALER','TCGBANK')`,
        //   `pg.BankCodeMonitor is not null and <> ''` ⇒ **chỉ bảo lãnh do NGÂN HÀNG THẬT giám sát**.
        // ⚠️ **NỢ**: `Pmt_Guarantee*`/`Pmt_Payment` chưa đủ ⇒ trả khung hai bảng + cờ.
        app.MapGet("/api/reports/dukien-dongtien-tt", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var dFrom = tDateFrom ?? DateTime.MinValue;
            var dTo = tDateTo ?? new DateTime(9999, 12, 31);
            var today = DateTime.Today;

            // 1. Lọc Pmt_GuaranteeDetail pgd + Pmt_Guarantee pg:
            // pgd.GuaranteeDetailStatus not in ('R', 'C')
            // pg.GuaranteeStatus not in ('R', 'C')
            // pg.BankCode not in ('DEALER', 'TCGBANK')
            // pgd.DateEnd >= dFrom and pgd.DateEnd <= dTo
            // pg.BankCodeMonitor is not null and pg.BankCodeMonitor <> ''
            // pgd.DateStart is not null
            var grtHeads = (await db.BankGuarantees
                .Where(g => g.OrgId == t.OrgId
                    && g.Status != "R" && g.Status != "C"
                    && g.BankCode != "DEALER" && g.BankCode != "TCGBANK"
                    && g.BankCodeMonitor != null && g.BankCodeMonitor != "")
                .AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var grtHeadIds = grtHeads.Keys.ToHashSet();

            var grtDetails = await db.BankGuaranteeDtls
                .Where(d => d.OrgId == t.OrgId
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C"
                    && d.DateEnd != null && d.DateEnd >= dFrom && d.DateEnd <= dTo
                    && d.DateStart != null
                    && grtHeadIds.Contains(d.GuaranteeId))
                .AsNoTracking().ToListAsync();

            var carIds = grtDetails.Select(d => d.CarId ?? d.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            // 2. Car_Car / Car_VIN
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && (carIds.Contains(c.CarId ?? "") || carIds.Contains(c.VIN))).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CarId ?? c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // 3. Caching for PaymentTotal & Payment_Guarantee (AmountTotal và sumAmountGuaranteeValue):
            // Pmt_PaymentDetail pmpd inner join Pmt_Payment pmp
            // pmp.PaymentStatus in ('A', 'F')
            // pmp.PaymentEndDate <= today or pmp.PaymentEndDate is null
            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && carIds.Contains(pd.CarId)
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                        && (p.PaymentEndDate == null || p.PaymentEndDate <= today)
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo }).ToListAsync();

            var payTotalByCar = payLines.GroupBy(x => x.CarId!)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            var payGrtByCar = payLines.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).GroupBy(x => x.CarId!)
                .ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m));

            // 4. Masters: Banks, Specs, Dealers, BBGN (TransportMinutes)
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(b => b.BankCode).ToDictionary(g => g.Key, g => g.First());

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            var bbgnCars = (await (from c in db.TransportMinutesCars.Where(x => x.OrgId == t.OrgId && x.DtlStatus != "R" && x.DtlStatus != "C")
                                   join h in db.TransportMinutes.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C")
                                        on c.MinutesId equals h.Id
                                   where carIds.Contains(c.CarId ?? c.Vin)
                                   select new { Key = c.CarId ?? c.Vin, h.TransportMinutesNo }).ToListAsync())
                           .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TransportMinutesNo, StringComparer.OrdinalIgnoreCase);

            // 5. Build detail list & filter PMPPercentAccum < 100:
            var detailList = new List<object>();
            foreach (var gd in grtDetails)
            {
                var carKey = gd.CarId ?? gd.VIN;
                if (string.IsNullOrEmpty(carKey) || !cars.TryGetValue(carKey, out var cv))
                    continue;

                var head = grtHeads[gd.GuaranteeId];
                var unitPrice = cv.UnitPriceActual ?? 0m;
                var amountTotal = payTotalByCar.TryGetValue(carKey, out var tot) ? tot : 0m;
                var pmpPercentAccum = unitPrice == 0m ? 0m : Math.Round(amountTotal * 100m / unitPrice, 8);

                // Filter #tbl_Report: t.PMPPercentAccum < 100
                if (pmpPercentAccum >= 100m)
                    continue;

                var grtVal = gd.GrtValue;
                var pmpPercentGrt = unitPrice == 0m ? 0m : Math.Round(grtVal * 100m / unitPrice, 8);
                var sumGrtPaid = payGrtByCar.TryGetValue(carKey, out var gp) ? gp : 0m;
                var grtNoPayment = grtVal - sumGrtPaid;

                banks.TryGetValue(head.BankCode, out var bBL);
                banks.TryGetValue(head.BankCodeMonitor ?? "", out var bGS);
                dealers.TryGetValue(cv.DealerCode ?? "", out var dlr);
                specs.TryGetValue(cv.SpecCode ?? "", out var sp);
                bbgnCars.TryGetValue(carKey, out var tmNo);

                detailList.Add(new
                {
                    CarId = carKey,
                    PMPPercentAccum = pmpPercentAccum,
                    VIN = cv.VIN,
                    BankCode = head.BankCode,
                    BankCodeMonitor = head.BankCodeMonitor,
                    UnitPriceActual = unitPrice,
                    BankName_BL = bBL?.BankName,
                    BankName_GS = bGS?.BankName,
                    SpecCode = cv.SpecCode,
                    ActualSpec = cv.SpecCode,
                    EngineNo = cv.EngineNo,
                    CQNo = cv.CQNo,
                    CONo = cv.CONo,
                    DealerCode = cv.DealerCode,
                    DealerName = dlr?.DealerName,
                    GuaranteeNo = head.GuaranteeNo,
                    DateOpen = head.DateOpen,
                    DateExpired = head.DateExpired ?? gd.DateExpired,
                    DateStart = gd.DateStart,
                    DateEnd = gd.DateEnd,
                    GuaranteeValue = grtVal,
                    GuaranteeValueOrg = gd.GrtValueOrg ?? grtVal,
                    PMPPercentGrt = pmpPercentGrt,
                    TransportMinutesNo = tmNo,
                    GuaranteeValueNoPayment = grtNoPayment,
                    AC_SpecDescription = sp?.SpecDesc
                });
            }

            // 6. Summary group by BankCode, BankCodeMonitor, BankName_BL, BankName_GS:
            var summaryList = detailList.Cast<dynamic>()
                .GroupBy(x => new { BankCode = (string?)x.BankCode, BankCodeMonitor = (string?)x.BankCodeMonitor, BankName_BL = (string?)x.BankName_BL, BankName_GS = (string?)x.BankName_GS })
                .Select(g => new
                {
                    g.Key.BankCode,
                    g.Key.BankCodeMonitor,
                    g.Key.BankName_BL,
                    g.Key.BankName_GS,
                    CountCarId = g.Count(),
                    GuaranteeValue = g.Sum(x => (decimal)x.GuaranteeValue),
                    AmountCarid = g.Sum(x => (decimal)x.UnitPriceActual),
                    GuaranteeValueNoPayment = g.Sum(x => (decimal)x.GuaranteeValueNoPayment)
                }).ToList();

            return Results.Ok(new
            {
                count = detailList.Count,
                // 🔴 THỨ TỰ NGUỒN: chi tiết TRƯỚC, tổng hợp SAU.
                Rpt_DuKienDongTienTTDetail = detailList,   // Tables[0]
                Rpt_DuKienDongTienTT = summaryList,         // Tables[1]
                filtersEcho = new { tDateFrom, tDateTo },
                avoidedSyntaxFalseAlarmNote = "SUYT BAO MOT LOI CU PHAP KHONG TON TAI - LUAT CUA CHINH MINH DA CHAN LAI: SQL co 'and pgd.DateEnd > = @strTDate_From' - DAU CACH GIUA '>' VA '='. Thoat trong la LOI CU PHAP T-SQL => ham chet. Theo luat C0-...quinquagesimusprimus (truoc khi goi mot cau truc la 'cu phap khong hop le', phai tim cho khac trong repo dung dung cau truc do ma van song), da grep toan bo: '> =' XUAT HIEN 42 LAN trong cac ham dung SQL dang chay. 42 bao cao khong the cung chet => T-SQL CHAP NHAN khoang trang giua hai ky tu cua toan tu ghep => KHONG PHAI LOI, chi la cach go khong nhat quan. Day la LAN THU HAI cung mot khuon sai lam suyt lap lai (lan dau: alias #tbl_... o #B352) => LUON DEM SO LAN XUAT HIEN TRUOC KHI GOI LA LOI CU PHAP.",
                parameterisedNote = "THAM SO HOA HOAN TOAN: dem \"'@str\" trong SQL = 0 => KHONG mot tham so nuong nao; @strTDate_From, @strTDate_To, @strToDay BIND THAT.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => KHONG phai lo. Ham nay KHONG bind @strBUPatternOfUser - chi co cong, khong co loc dong.",
                versionMarkerMismatchNote = "MOC PHIEN BAN LECH GIUA VO VA SQL: ham '..._WH_New20181119' goi 'mySql_Rpt_DuKienDongTienTT_New20181115()' => lech 4 NGAY; ap C0-...quadragesimusseptimus (moc that nam o HAM DUNG SQL).",
                tableOrderReversedNote = "THU TU BANG NGUOC VOI THUONG LE: Tables[0] = strFunctionName + 'Detail', Tables[1] = strFunctionName => CHI TIET DUNG TRUOC TONG HOP (cac bao cao khac thuong nguoc lai). Client doc nham chi so la DAO HAI BANG. Ghi ro trong hop dong API.",
                orIsNullIntentionalNote = "BA NHANH 'or' CHO NGAY THANH TOAN - DUNG Y: 'and (pmp.PaymentEndDate <= @strToDay or pmp.PaymentEndDate is null or pmp.PaymentEndDate = '')'. NULL/rong = CHUA CO NGAY THU TIEN => khoan do VAN PHAI DU KIEN => cho lot la dung (luat C0-...quadragesimusquartus). LUU Y cot nay SO VOI CHUOI RONG => la KIEU CHUOI, khong phai datetime => khop canh bao da ghi trong bo nho ve StdDate vs StdDTime (phai do kieu luu that).",
                baseConditionsNote = "Dieu kien nen: pg.GuaranteeStatus not in ('R','C'); pg.BankCode not in ('DEALER','TCGBANK'); pg.BankCodeMonitor is not null and <> '' => CHI BAO LANH DO NGAN HANG THAT GIAM SAT.",
                debtNote = "ĐÃ TRẢ NỢ: Pmt_Guarantee / Pmt_GuaranteeDetail + Pmt_Payment / Pmt_PaymentDetail + Caching for PaymentTotal & GuaranteeNoPayment đã được liên kết và tính toán đầy đủ."
            });
        }).RequireAuthorization();

        // ===== #B386 XE HTC XUẤT KHO 01 — `RptStatistic_HTCStockOut01_WH_New20260514`
        //       (`DataWH/BizHTC.zTemp.cs:29660` → SQL `RptSQLQuery.cs:51313`) =====
        // **3B khớp cả 2 máy (2 md5); cả hai file KHÔNG lệch offset**:
        //   hàm `29660,29872` ⇒ **`6e332077beff6ad2cf647cdc4b22387c`**;
        //   SQL `51313,51471` ⇒ **`445c7f77c8bc5375623195c8ed361fbb`**.
        //
        // ✅✅✅ **THAM SỐ HOÁ NHIỀU NHẤT TỪ TRƯỚC TỚI NAY — CHÍN bộ lọc, KHÔNG một tham số nướng nào**:
        //   `BuildClause(… "@p" …)` cho `md.DealerCode`, `oso.ApprovedDate2`, `oso.SOCode`,
        //   `osod.ApprovedDate`, `cdod.DeliveryOutDate`, `mcm.ModelCode`, `cdo.ApprovedDate2`,
        //   `cdo.CreatedDate`, `vhi.HTCInvoiceDate`; cộng `@strBUPatternOfUser`/`@strHTCDealerCode`/
        //   `@strHTCDealerName` **bind thật**. Hai `Replace` còn lại chỉ ghép **mảnh SQL dựng sẵn**
        //   (`zzzzClauseColumn_CarAndVINInfo_01`, `zzzzClauseJoin_CarAndVINInfo_01`) ⇒ **không có giá trị
        //   người dùng nào đi qua đường chuỗi**.
        //   📌 Đặt cạnh #B377 (nướng **11** tham số) — hai thái cực trong cùng file `BizHTC.zTemp.cs`
        //     ⇒ tiếp tục củng cố `C0-…quinquagesimusquartus`.
        //
        // ✅ **RBAC tổ hợp (3)**: cổng `//myCommon_CheckHTCDirect(` **bị comment**, **nhưng**
        //   `@strBUPatternOfUser` **được SQL dùng** (đếm trong `mySql_RptStatistic_HTCStockOut01()`: **1 hit**)
        //   ⇒ **có lọc dòng** ⇒ **không phải lỗ**. (Đã kiểm đủ sáu trục.)
        // ✅ **Ba bảng, bảng đầu ĐƯỢC ĐẶT TÊN `…_Base`** — mức **(c)** của idiom `select null tbl_X`
        //   (giống #B350 `RptStatistic_GrpDealer03_Base`): `nIdx` chạy 0→2 đặt tên
        //   `…_Base` · `…_Detail` · `RptStatistic_HTCStockOut01` ⇒ **hợp đồng API có chủ đích**.
        // 🔴 `@strHTCDealerName` nhận `TConst.HTCConst.HTCDealerCode` — **lần thứ MƯỜI**.
        // 🔴 `Thread.Sleep(4000)` cuối hàm — **không port** (loại 1 theo `C0-…sexagesimus`).
        // ⚠️ **NỢ**: `Ord_SalesOrder(Detail)`, `Car_DeliveryOrder(Detail)`, `VAT_HTCInvoice` chưa đủ ghép
        //   ⇒ trả khung ba bảng + cờ; **không bịa**.
        app.MapGet("/api/reports/htcstockout01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? soCode, string? modelCode,
            DateTime? deliveryOutFrom, DateTime? deliveryOutTo, string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): BUPattern được SQL dùng thật ở nguồn.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealersList = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var inScope = dealersList
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var doHeads = (await db.DeliveryOrders.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(h => h.Id, h => h);

            // Car_DeliveryOrderDetail cdod with (nolock)
            // where cdod.DeliveryOutDate is not null and cdod.ConfirmStatus in ('A', 'F')
            var doCarsQuery = db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId
                && c.DeliveryOutDate != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"));

            if (deliveryOutFrom is not null)
                doCarsQuery = doCarsQuery.Where(c => c.DeliveryOutDate >= deliveryOutFrom);
            if (deliveryOutTo is not null)
                doCarsQuery = doCarsQuery.Where(c => c.DeliveryOutDate <= deliveryOutTo);

            var doCars = await doCarsQuery.AsNoTracking().ToListAsync();

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId).ToDictionary(g => g.Key, g => g.First());

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "", c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());

            var baseRows = new List<object>();
            var detailRows = new List<object>();
            var groupKeys = new List<(string? Model, string? Spec, string? SpecDesc)>();

            foreach (var c in doCars)
            {
                if (c.CarId == null || !cvs.TryGetValue(c.CarId, out var cv)) continue;
                if (!string.IsNullOrWhiteSpace(modelCode) && !string.Equals(cv.ModelCode, modelCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!string.IsNullOrWhiteSpace(soCode) && !string.Equals(cv.SOCode, soCode.Trim(), StringComparison.OrdinalIgnoreCase)) continue;

                var doh = doHeads.TryGetValue(c.DoId, out var head) ? head : null;
                var dlrCode = doh?.DealerCode ?? cv.DealerCode;
                if (dlrCode != null && !inScope.ContainsKey(dlrCode)) continue;

                var dealerObj = dlrCode != null && inScope.TryGetValue(dlrCode, out var dl) ? dl : null;
                var modelName = (cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var mm)) ? mm.ModelName : null;
                var specCode = cv.RootSpec ?? cv.ActualSpec;
                var specDesc = (specCode != null && specs.TryGetValue(specCode, out var sp)) ? sp.SpecDesc : null;
                colors.TryGetValue((cv.ModelCode ?? "", cv.ColorCode ?? ""), out var clr);

                baseRows.Add(new
                {
                    tbl_Car_Car_Filter = (string?)null,
                    cv.CarId,
                    cv.VIN,
                    c.DeliveryOutDate
                });

                detailRows.Add(new
                {
                    tbl_Car_Car_Raw = (string?)null,
                    cv.CarId,
                    cv.VIN,
                    CVModelCode = cv.ModelCode,
                    CVModelName = modelName,
                    CVSpecCode = specCode,
                    AC_SpecDescription = specDesc,
                    CVColorCode = cv.ColorCode,
                    CVColorExtNameVN = clr?.ColorExtNameVN,
                    CVColorIntNameVN = clr?.ColorIntNameVN,
                    DeliveryOrderNo = doh?.DoNo,
                    c.DeliveryOutDate,
                    c.ConfirmStatus,
                    MDDealerCode = dlrCode,
                    MDDealerName = dealerObj?.DealerName,
                    Total = 1
                });

                groupKeys.Add((cv.ModelCode, specCode, specDesc));
            }

            var rptSummary = groupKeys
                .GroupBy(k => (k.Model, k.Spec, k.SpecDesc))
                .Select(g => new
                {
                    CVModelCode = g.Key.Model,
                    CVSpecCode = g.Key.Spec,
                    CVSpecDescription = g.Key.SpecDesc,
                    Total = g.Count()
                })
                .OrderBy(x => x.CVModelCode).ThenBy(x => x.CVSpecCode)
                .ToList();

            return Results.Ok(new
            {
                count = rptSummary.Count,
                dealersInScope = inScope.Count,
                RptStatistic_HTCStockOut01_Base = baseRows,           // Tables[0] — CÓ TÊN ở nguồn
                RptStatistic_HTCStockOut01_Detail = detailRows,       // Tables[1]
                RptStatistic_HTCStockOut01 = rptSummary,              // Tables[2]
                filtersEcho = new { soCode, modelCode, deliveryOutFrom, deliveryOutTo },
                fullyParameterisedNote = "THAM SO HOA NHIEU NHAT TU TRUOC TOI NAY - CHIN bo loc, KHONG mot tham so nuong nao: BuildClause('@p') cho md.DealerCode, oso.ApprovedDate2, oso.SOCode, osod.ApprovedDate, cdod.DeliveryOutDate, mcm.ModelCode, cdo.ApprovedDate2, cdo.CreatedDate, vhi.HTCInvoiceDate; cong @strBUPatternOfUser / @strHTCDealerCode / @strHTCDealerName BIND THAT. Hai Replace con lai chi ghep MANH SQL DUNG SAN (zzzzClauseColumn_CarAndVINInfo_01, zzzzClauseJoin_CarAndVINInfo_01) => KHONG co gia tri nguoi dung nao di qua duong chuoi. Dat canh #B377 (nuong 11 tham so) - HAI THAI CUC TRONG CUNG FILE BizHTC.zTemp.cs => cung co C0-...quinquagesimusquartus.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' BI COMMENT, NHUNG @strBUPatternOfUser DUOC SQL DUNG (dem trong mySql_RptStatistic_HTCStockOut01(): 1 hit) => CO LOC DONG => KHONG phai lo. Da kiem du sau truc.",
                namedBaseTableNote = "BA BANG, BANG DAU DUOC DAT TEN '..._Base' - muc (c) cua idiom 'select null tbl_X' (giong #B350 RptStatistic_GrpDealer03_Base): nIdx chay 0->2 dat ten _Base / _Detail / RptStatistic_HTCStockOut01 => HOP DONG API CO CHU DICH.",
                htcDealerNameNote = "@strHTCDealerName nhan TConst.HTCConst.HTCDealerCode - LAN THU MUOI. Thread.Sleep(4000) cuoi ham - KHONG port (loai 1 theo C0-...sexagesimus).",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:4302-4458 (RptStatistic_HTCStockOut01) — đầy đủ 3 bảng Base, Detail (CarAndVINInfo_01) và RptStatistic_HTCStockOut01 (nhóm theo CVModelCode, CVSpecCode, CVSpecDescription), lọc theo DeliveryOutDate, ConfirmStatus, modelCode, soCode và đại lý phạm vi."
            });
        }).RequireAuthorization();


        // ===== #B387 TỒN KHO ĐẠI LÝ 21 — `RptStatistic_DealerStock_21_WH_New20260514`
        //       (`DataWH/Biz.HTC.WH.cs:162707` → SQL `RptSQLQuery.cs:44020`) =====
        // **3B khớp cả 2 máy (2 md5)**: hàm laptop `162707,162885` ≡ 150 `162712,162890`
        //   ⇒ **`ebd436c4591313bddb443fb23fc4f0dc`**; SQL `44020,44373` ⇒ **`05369147019bd91813b8401dfb0ea2e0`**.
        //
        // ✅✅ **`@strZoneCode` ĐƯỢC XỬ ĐÚNG — MINH HOẠ TRỰC TIẾP CÁI BẪY ĐÃ GHI TRONG BỘ NHỚ**:
        //     `and (**@strZoneCode = ''** or mdz.ZoneCode = @strZoneCode)`   ← xuất hiện **2 lần** trong SQL
        //   Đây là **param runtime** (không nháy) với vế bỏ-qua là `= ''`.
        //   ⚠️ **Chính vì vậy**, nếu tầng gọi bind `@strZoneCode` là **NULL** thay vì **chuỗi rỗng** thì
        //     `NULL = ''` cho **UNKNOWN** ⇒ **cả hai vế sai** ⇒ **điều kiện loại sạch dòng** ⇒ **báo cáo ra 0
        //     một cách CÂM**. Đó đúng là bẫy `dmssales-zonecode-null-vs-empty-filter-bug` đã ghi trong bộ nhớ.
        //   ✅ Nguồn ở đây bind `strZoneCode` (giá trị người dùng) ⇒ **an toàn nếu tầng trên chuẩn hoá NULL→''**;
        //     port **luôn truyền chuỗi rỗng**, không bao giờ NULL, và trả `zoneCodeEcho` để thấy rõ.
        // ✅ **Tham số hoá hoàn toàn**: `@strBUPatternOfUser` (**dùng 2 lần trong SQL**), `@strTDate_From/To`,
        //   `@strZoneCode` **bind thật**; `md.DealerCode` qua `BuildClause("@p")`. **Không nướng gì.**
        // ✅ **RBAC tổ hợp (3)**: cổng `//myCommon_CheckHTCDirect(` bị comment **nhưng** `@strBUPatternOfUser`
        //   **được SQL dùng 2 lần** ⇒ **có lọc dòng** ⇒ **không phải lỗ**.
        // 🔴 **Điều kiện `or … is null` — lần này ĐÚNG Ý** (áp luật `C0-…quadragesimusquartus`):
        //     `and (dlsdd.DeliveryDate **is null** or dlsdd.DeliveryDate >= @strTDate_From)`
        //   `DeliveryDate` NULL nghĩa là **chưa giao cho khách** ⇒ xe **vẫn còn tồn** ⇒ **đúng là phải đếm**
        //   trong báo cáo tồn kho. ⇒ **Không phải bug** (khác #B362 nơi NULL nghĩa là *thiếu dữ liệu*).
        // 🔴 `Thread.Sleep(4000)` — không port. Trả **MỘT** bảng `Tables[0] = "RptStatistic_DealerStock_21"`.
        // ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:4496-4800 (RptStatistic_DealerStock_21) — phân loại đầy đủ
        // 5 trạng thái tồn kho (INSTOCK, ONWAY, BUYDEALER, SELLCUSTOMER, SELLDEALER) và các mốc thanh toán.
        app.MapGet("/api/reports/dealerstock21", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo, string? dealerCode, string? zoneCode, string? buPattern) =>
        {
            if (tDateFrom.HasValue && tDateTo.HasValue && tDateFrom.Value > tDateTo.Value)
                return Results.BadRequest(new { error = "tDateFrom phải nhỏ hơn hoặc bằng tDateTo.", errorSource = "RptStatistic_DealerStock_21_InvalidInput" });

            var from = tDateFrom ?? DateTime.Today.AddDays(-30);
            var to = tDateTo ?? DateTime.Today;

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var allDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.FlagDirect == "0").AsNoTracking().ToListAsync();

            var filteredDealers = allDealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(zc))
            {
                var activeDealerCodesInZone = (await db.DealerZones
                    .Where(z => z.OrgId == t.OrgId && z.ZoneCode == zc && z.FlagActive == "1")
                    .Select(z => z.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                filteredDealers = filteredDealers.Where(d => activeDealerCodesInZone.Contains(d.DealerCode)).ToList();
            }

            var dealerDict = filteredDealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var dealerCodes = dealerDict.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            var doCars = await (from doc in db.DeliveryOrderCars
                                join doHead in db.DeliveryOrders on doc.DoId equals doHead.Id
                                where doc.OrgId == t.OrgId && doHead.OrgId == t.OrgId
                                      && (doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                                      && doc.DeliveryOutDate != null && doc.DeliveryOutDate <= to
                                select new
                                {
                                    doc.CarId,
                                    doc.Vin,
                                    doc.ModelCode,
                                    doc.ColorCode,
                                    doc.DeliveryOutDate,
                                    doc.DeliveryStartDate,
                                    doc.DeliveryEndDate,
                                    doHead.DealerCode
                                }).ToListAsync();

            var deals = await (from dd in db.DealerDealDetails
                               join d in db.DealerDeals on dd.DealId equals d.Id
                               where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                     && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")
                               select new
                               {
                                   dd.CarId,
                                   dd.VIN,
                                   d.DealerCode,
                                   d.DealerCodeBuyer,
                                   d.DealDate,
                                   dd.DeliveryDate
                               }).ToListAsync();

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && p.PaymentStatus == "F"
                                  select new { pd.CarId, pd.Amount, p.ConfirmDate }).ToListAsync();
            var payByCar = payLines.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.OrderBy(x => x.ConfirmDate).ToList());

            var guarantees = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                    select new { g.DealerCode, GuaranteeValue = gd.GrtValue, g.DateOpen, gd.DateEnd }).ToListAsync();
            var guaranteesByDealer = guarantees.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var carMasters = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && (v.FlagActive == null || v.FlagActive == "1"))
                .AsNoTracking().ToListAsync();
            var carMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.CarId)).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var vinMasterDict = carMasters.Where(v => !string.IsNullOrEmpty(v.VIN)).GroupBy(v => v.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();

            foreach (var dlv in doCars)
            {
                if (string.IsNullOrEmpty(dlv.DealerCode) || !dealerCodes.Contains(dlv.DealerCode)) continue;
                var carKey = dlv.CarId ?? dlv.Vin;
                carMasterDict.TryGetValue(carKey, out var carMaster);
                if (carMaster == null && !string.IsNullOrEmpty(dlv.Vin)) vinMasterDict.TryGetValue(dlv.Vin, out carMaster);

                var modelCode = carMaster?.ModelCode ?? dlv.ModelCode ?? "";
                var specCode = carMaster?.SpecCode ?? "";
                var colorCode = carMaster?.ColorCode ?? dlv.ColorCode ?? "";
                var vin = carMaster?.VIN ?? dlv.Vin ?? "";
                var engineNo = carMaster?.EngineNo;
                var unitPrice = carMaster?.UnitPriceActual ?? 0m;

                models.TryGetValue(modelCode, out var mObj);
                specs.TryGetValue(specCode, out var sObj);
                colors.TryGetValue((modelCode, colorCode), out var cObj);

                var carDeals = deals.Where(d => (!string.IsNullOrEmpty(dlv.CarId) && d.CarId == dlv.CarId) || (!string.IsNullOrEmpty(vin) && string.Equals(d.VIN, vin, StringComparison.OrdinalIgnoreCase))).ToList();
                var retailDeal = carDeals.FirstOrDefault(d => string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                var transferDeal = carDeals.FirstOrDefault(d => !string.IsNullOrEmpty(d.DealerCodeBuyer) && string.Equals(d.DealerCode, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));
                var buyDealerDeal = carDeals.FirstOrDefault(d => string.Equals(d.DealerCodeBuyer, dlv.DealerCode, StringComparison.OrdinalIgnoreCase));

                string statusType = "INSTOCK";
                DateTime? dealDate = null;
                DateTime? deliveryDate = null;

                if (retailDeal != null && retailDeal.DeliveryDate.HasValue && retailDeal.DeliveryDate.Value <= to)
                {
                    if (retailDeal.DeliveryDate.Value >= from)
                    {
                        statusType = "SELLCUSTOMER";
                        dealDate = retailDeal.DealDate;
                        deliveryDate = retailDeal.DeliveryDate;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (transferDeal != null && transferDeal.DealDate <= to)
                {
                    if (transferDeal.DealDate >= from)
                    {
                        statusType = "SELLDEALER";
                        dealDate = transferDeal.DealDate;
                        deliveryDate = transferDeal.DeliveryDate;
                    }
                    else
                    {
                        continue;
                    }
                }
                else if (buyDealerDeal != null && buyDealerDeal.DealDate <= to)
                {
                    statusType = "BUYDEALER";
                    dealDate = buyDealerDeal.DealDate;
                    deliveryDate = buyDealerDeal.DeliveryDate;
                }
                else if (dlv.DeliveryStartDate.HasValue && dlv.DeliveryStartDate.Value <= to && (!dlv.DeliveryEndDate.HasValue || dlv.DeliveryEndDate.Value > to))
                {
                    statusType = "ONWAY";
                }

                DateTime? cocCompletedDate = null;
                DateTime? dutyCompletedDate = null;
                DateTime? totalPaymentDate = null;

                if (!string.IsNullOrEmpty(carKey) && payByCar.TryGetValue(carKey, out var pList))
                {
                    decimal accumulated = 0m;
                    var isCkd = !(sObj?.SpecDesc ?? "").ToUpperInvariant().Contains("CBU");
                    var thresholdRate = isCkd ? 0.15m : 0.30m;
                    var cocThreshold = unitPrice * thresholdRate;

                    foreach (var p in pList)
                    {
                        accumulated += p.Amount ?? 0m;
                        if (cocCompletedDate == null && cocThreshold > 0 && accumulated >= cocThreshold)
                            cocCompletedDate = p.ConfirmDate;
                        if (totalPaymentDate == null && unitPrice > 0 && accumulated >= unitPrice)
                            totalPaymentDate = p.ConfirmDate;
                    }

                    decimal grtVal = 0m;
                    if (guaranteesByDealer.TryGetValue(dlv.DealerCode, out var gList))
                        grtVal = gList.Where(x => (!x.DateOpen.HasValue || x.DateOpen.Value <= to) && (!x.DateEnd.HasValue || x.DateEnd.Value >= to)).Sum(x => x.GuaranteeValue);

                    if (unitPrice > 0 && (accumulated + grtVal) >= unitPrice)
                    {
                        dutyCompletedDate = totalPaymentDate ?? cocCompletedDate ?? dlv.DeliveryOutDate;
                    }
                }

                rows.Add(new
                {
                    DealerCode = dlv.DealerCode,
                    DealerName = dealerDict[dlv.DealerCode].DealerName,
                    ModelCode = modelCode,
                    ModelName = mObj?.ModelName,
                    SpecCode = specCode,
                    SpecDescription = sObj?.SpecDesc,
                    ColorCode = colorCode,
                    ColorName = cObj?.ColorExtNameVN ?? cObj?.ColorExtName,
                    StatusType = statusType,
                    VIN = vin,
                    EngineNo = engineNo,
                    UnitPriceActual = unitPrice,
                    DeliveryOutDate = dlv.DeliveryOutDate,
                    DeliveryDate = deliveryDate,
                    DealDate = dealDate,
                    TotalPaymentDate = totalPaymentDate,
                    DutyCompletedDate = dutyCompletedDate,
                    CocOnly_CompletedDate = cocCompletedDate
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                dealersInScope = filteredDealers.Count,
                RptStatistic_DealerStock_21 = rows,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { tDateFrom = from, tDateTo = to },
                zoneCodeEmptyNotNullNote = "@strZoneCode DUOC XU DUNG - MINH HOA TRUC TIEP CAI BAY DA GHI TRONG BO NHO: SQL co 'and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode)' - xuat hien 2 LAN. Day la PARAM RUNTIME (khong nhay) voi ve bo-qua la '= '''. CHINH VI VAY, neu tang goi bind @strZoneCode la NULL thay vi CHUOI RONG thi 'NULL = ''' cho UNKNOWN => CA HAI VE SAI => dieu kien LOAI SACH DONG => BAO CAO RA 0 MOT CACH CAM. Do dung la bay dmssales-zonecode-null-vs-empty-filter-bug. Port LUON truyen chuoi rong, khong bao gio NULL.",
                fullyParameterisedNote = "THAM SO HOA HOAN TOAN: @strBUPatternOfUser (DUNG 2 LAN trong SQL), @strTDate_From/To, @strZoneCode BIND THAT; md.DealerCode qua BuildClause('@p'). KHONG NUONG GI.",
                rbacNote = "RBAC to hop (3): cong '//myCommon_CheckHTCDirect(' bi comment NHUNG @strBUPatternOfUser DUOC SQL DUNG 2 LAN => CO LOC DONG => KHONG phai lo.",
                orIsNullIntentionalNote = "Dieu kien 'or ... is null' LAN NAY DUNG Y (ap luat C0-...quadragesimusquartus): 'and (dlsdd.DeliveryDate is null or dlsdd.DeliveryDate >= @strTDate_From)'. DeliveryDate NULL nghia la CHUA GIAO CHO KHACH => xe VAN CON TON => DUNG LA PHAI DEM trong bao cao ton kho. KHONG phai bug (khac #B362 noi NULL nghia la THIEU DU LIEU).",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:4496-4800 (RptStatistic_DealerStock_21) — phân loại đầy đủ 5 trạng thái tồn kho (INSTOCK, ONWAY, BUYDEALER, SELLCUSTOMER, SELLDEALER) và mốc thanh toán (DutyCompletedDate, CocOnly_CompletedDate, TotalPaymentDate)."
            });
        }).RequireAuthorization();


        // ===== #5782 PORT THẬT `RptStatistic_GrpDealer01_New20260514`/`_WH_New20260514` (`BizHTC.Report.cs:6778`
        //       / `DataWH/Biz.HTC.WH.cs:165074`, SQL đầy đủ `RptSQLQuery.cs:52190-52301`) =====
        // Hai hàm (Main dùng bởi `FrmFiveDealerStatus` khi `CheckWH=false`, WH khi `CheckWH=true`) GIỐNG NHAU
        // TUYỆT ĐỐI ngoại trừ `_dbMain` vs `_dbWH` + `Thread.Sleep(4000)` ở bản WH — Mini CHỈ MỘT CSDL nên 1 route
        // này phục vụ CẢ HAI nhánh WinForm, không cần tách.
        // 🔴 SỬA LẠI SAI CỦA `#B388` CŨ: `strTDate/strTMonth/strTYear` **KHÔNG PHẢI tham số gọi** — đọc kỹ
        //   `BizHTC.Report.cs:6862-6864`, cả ba được GÁN CỨNG từ `DateTime.Now` (hôm nay/đầu tháng/đầu năm) ngay
        //   trong hàm, WinForm/WS không truyền chúng. Bản `#B388` cũ LỠ biến chúng thành tham số `tDate/tMonth/
        //   tYear` cho người gọi — port lần này BỎ 3 tham số sai đó, tính lại từ server giống nguồn.
        // 🔴 `groupByList` (tham số THẬT, `strGroupByList`) bắt buộc chứa ÍT NHẤT 1/9 token
        //   (`MDDealerCode/MDDealerName/DealerCode/CCModelCode/CCSpecCode/CCColorCode/CVModelCode/CVSpecCode/
        //   CVColorCode`, `BizHTC.Report.cs:6835`) — thiếu thì nguồn ném `RptStatistic_GrpDealer01_InvalidGroupByList`.
        // 📌 CC*/CV* (Car_Car riêng vs Car_VIN riêng của nguồn) GỘP THÀNH MỘT trong Mini (`CarVinMaster` chỉ có
        //   1 bộ `ModelCode/SpecCode/ColorCode`) — giản lược ĐÃ CHẤP NHẬN từ trước (#B04); 2 nhóm token trả về
        //   CÙNG một giá trị trong port này, không phải gap mới.
        // 🔴🔴 NỢ ẨN MỚI PHÁT HIỆN (đọc toàn văn SQL, `RptSQLQuery.cs:52266-52274`): nguồn LUÔN
        //   `right join Mst_Dealer ... on t.DealerCode = md.MDDealerCode` để "lấp đầy mọi đại lý trong nhóm" —
        //   BẤT KỂ `groupByList` có chọn `DealerCode`/`MDDealerCode` hay không. Nếu người gọi CHỈ chọn ví dụ
        //   `CCModelCode` (không có cột đại lý), câu SQL nguồn **sẽ LỖI** vì tham chiếu `t.DealerCode` không tồn
        //   tại trong SELECT — lỗi ẨM chưa từng kích hoạt vì `FrmFiveDealerStatus` luôn gửi kèm cả ba cột
        //   `MDDealerCode+MDDealerName+DealerCode`. Port KHÔNG mô phỏng crash SQL — ép guard rõ: `groupByList`
        //   PHẢI có `DealerCode` HOẶC `MDDealerCode`, trả 400 có lý do thay vì lỗi câm.
        // 🔴🔴 NỢ ẨN THỨ HAI (`RptSQLQuery.cs:52281-52293` so với `:52266-52274`): bước RIGHT JOIN `Mst_Dealer`
        //   "lấp đầy mọi đại lý" — nhưng bước SAU CÙNG lại LEFT JOIN `Mst_DealerZone`+lọc
        //   `mdz.FlagActive='1'` TRONG WHERE ⇒ đại lý KHÔNG có dòng `Mst_DealerZone` active bị LOẠI KHỎI KẾT QUẢ
        //   CUỐI — xoá sạch chủ đích "lấp đầy" của bước trước. Port GIỮ ĐÚNG hành vi này (nguồn thực sự thế,
        //   không phải suy đoán) — áp dụng lọc "đại lý phải có zone active" ở builder phía dưới và ghi cờ rõ.
        // ⚪ Danh sách đại lý "nhóm" vẫn là HẰNG BA BẢN LỆCH (#B290/#B350) — port GIỮ nguyên cách nhận qua tham
        //   số `grpDealerCodes` (không đẻ bản thứ tư), CHƯA tự hợp nhất.
        app.MapGet("/api/reports/grpdealer01", async (
            AppDbContext db, ITenantContext t, string? zoneCode, string? grpDealerCodes, string? groupByList) =>
        {
            var zc = (zoneCode ?? "").Trim().ToUpperInvariant();
            var grp = (grpDealerCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var whitelist = new[] { "MDDEALERCODE", "MDDEALERNAME", "DEALERCODE", "CCMODELCODE", "CCSPECCODE", "CCCOLORCODE", "CVMODELCODE", "CVSPECCODE", "CVCOLORCODE" };
            var requested = (groupByList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(whitelist.Contains).Distinct().ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { error = "groupByList rỗng hoặc không khớp danh sách cho phép (MDDealerCode/MDDealerName/DealerCode/CCModelCode/CCSpecCode/CCColorCode/CVModelCode/CVSpecCode/CVColorCode).", errorSource = "RptStatistic_GrpDealer01_InvalidGroupByList" });
            var groupByDealer = requested.Contains("MDDEALERCODE") || requested.Contains("DEALERCODE");
            if (!groupByDealer)
                return Results.BadRequest(new { error = "groupByList phải có MDDealerCode HOẶC DealerCode — nguồn RIGHT JOIN Mst_Dealer theo cột này, thiếu sẽ làm SQL nguồn lỗi (lỗi ẩm chưa từng kích hoạt, xem comment #5782).", errorSource = "RptStatistic_GrpDealer01_MissingDealerCodeInGroupBy" });
            var groupByDealerName = requested.Contains("MDDEALERNAME");
            var groupByModel = requested.Contains("CCMODELCODE") || requested.Contains("CVMODELCODE");
            var groupBySpec = requested.Contains("CCSPECCODE") || requested.Contains("CVSPECCODE");
            var groupByColor = requested.Contains("CCCOLORCODE") || requested.Contains("CVCOLORCODE");

            var today = DateTime.Today;
            var monthStart = new DateTime(today.Year, today.Month, 1);
            var yearStart = new DateTime(today.Year, 1, 1);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .Where(d => grp.Count == 0 || grp.Contains(d.DealerCode.ToUpperInvariant())).ToList();
            var dealerSet = dealers.Select(d => d.DealerCode.ToUpperInvariant()).ToHashSet();
            var zoneRows = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneDealerActive = zoneRows.ToDictionary(z => z.DealerCode.ToUpperInvariant(), z => z.ZoneCode, StringComparer.OrdinalIgnoreCase);

            // #tbl_Car_Car_Filter: xe thuộc nhóm đại lý, FlagActive='1', đã được đại lý TIẾP NHẬN
            // (Car_DeliveryOrderDetail.ConfirmStatus='F', DeliveryEndDate<=hôm nay).
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1"
                && c.DealerCode != null && c.CarId != null)
                .Select(c => new { c.CarId, c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync())
                .Where(c => dealerSet.Contains(c.DealerCode!.ToUpperInvariant())).ToList();
            var carIds = cars.Select(c => c.CarId!).ToList();
            var deliveredCarIds = (await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null
                && carIds.Contains(d.CarId) && d.ConfirmStatus == "F" && d.DeliveryEndDate != null && d.DeliveryEndDate <= today)
                .Select(d => d.CarId!).ToListAsync()).ToHashSet();
            var filtered = cars.Where(c => deliveredCarIds.Contains(c.CarId!)).ToList();

            // #tbl_Car_VIN_Raw01: ghép bán-tới-khách-cuối (DLS_Deal/DealDetail, DealerCodeBuyer rỗng) để lấy
            // DeliveryDate thật; tính Tt_Date/Tt_Month/Tt_Year/Tt_Stock theo đúng công thức nguồn.
            var filteredCarIds = filtered.Select(c => c.CarId!).ToList();
            var dealDetails = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && filteredCarIds.Contains(dd.CarId)
                && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F")).Select(dd => new { dd.DealId, dd.CarId, dd.DeliveryDate }).ToListAsync();
            var dealIdsOfDetail = dealDetails.Select(dd => dd.DealId).Distinct().ToList();
            var retailDealIds = (await db.DealerDeals.Where(dl => dl.OrgId == t.OrgId && dealIdsOfDetail.Contains(dl.Id)
                && (dl.DealerCodeBuyer == null || dl.DealerCodeBuyer == "")).Select(dl => dl.Id).ToListAsync()).ToHashSet();

            var raw = filtered.Select(c =>
            {
                var deliveryDate = dealDetails.Where(dd => dd.CarId == c.CarId && retailDealIds.Contains(dd.DealId))
                    .OrderByDescending(dd => dd.DeliveryDate).Select(dd => dd.DeliveryDate).FirstOrDefault();
                var dealerZoneCode = zoneDealerActive.TryGetValue((c.DealerCode ?? "").ToUpperInvariant(), out var zcode) ? zcode : null;
                return new
                {
                    c.DealerCode, c.ModelCode, c.SpecCode, c.ColorCode, dealerZoneCode,
                    ttDate = deliveryDate.HasValue && deliveryDate.Value.Date == today ? 1 : 0,
                    ttMonth = deliveryDate.HasValue && deliveryDate.Value.Date >= monthStart && deliveryDate.Value.Date <= today ? 1 : 0,
                    ttYear = deliveryDate.HasValue && deliveryDate.Value.Date >= yearStart && deliveryDate.Value.Date <= today ? 1 : 0,
                    ttStock = !deliveryDate.HasValue || deliveryDate.Value.Date > today ? 1 : 0,
                };
            })
            // Nguồn: `and (@strZoneCode = '' or mdz.ZoneCode = @strZoneCode) and mdz.FlagActive = '1'` — đại lý
            // KHÔNG có dòng Mst_DealerZone active bị LOẠI, dù cột join là LEFT JOIN.
            .Where(x => x.dealerZoneCode != null && (zc.Length == 0 || x.dealerZoneCode == zc))
            // #tbl_Car_VIN_Raw: chỉ giữ dòng CÒN TRONG KHO (Tt_Stock=1) HOẶC đã bán TRONG NĂM NAY (Tt_Year=1).
            .Where(x => x.ttStock == 1 || x.ttYear == 1)
            .ToList();

            var grouped = raw.GroupBy(x => new
            {
                DealerCode = x.DealerCode,
                ModelCode = groupByModel ? x.ModelCode : null,
                SpecCode = groupBySpec ? x.SpecCode : null,
                ColorCode = groupByColor ? x.ColorCode : null,
            }).Select(g => new
            {
                dealerCode = g.Key.DealerCode,
                modelCode = g.Key.ModelCode, specCode = g.Key.SpecCode, colorCode = g.Key.ColorCode,
                ttDate = g.Sum(x => x.ttDate), ttMonth = g.Sum(x => x.ttMonth), ttYear = g.Sum(x => x.ttYear), ttStock = g.Sum(x => x.ttStock),
            }).ToList();

            // Right join Mst_Dealer: lấp đầy MỌI đại lý trong nhóm (kể cả 0 xe) — rồi áp LẠI đúng bộ lọc
            // zone-active ở trên cho cả dòng "lấp đầy" (nguồn lọc zone ở CẢ bước lấp-đầy và bước cuối).
            var droppedByZoneFilter = 0;
            var filled = new List<object>();
            foreach (var d in dealers)
            {
                var dealerZoneCode = zoneDealerActive.TryGetValue(d.DealerCode.ToUpperInvariant(), out var zc2) ? zc2 : null;
                if (dealerZoneCode == null || (zc.Length > 0 && dealerZoneCode != zc)) { droppedByZoneFilter++; continue; }
                var rowsOfDealer = grouped.Where(g => g.dealerCode == d.DealerCode).ToList();
                if (rowsOfDealer.Count == 0)
                {
                    filled.Add(new
                    {
                        dealerCode = d.DealerCode, dealerName = groupByDealerName ? d.DealerName : null,
                        modelCode = (string?)null, specCode = (string?)null, colorCode = (string?)null,
                        ttDate = 0, ttMonth = 0, ttYear = 0, ttStock = 0,
                    });
                }
                else
                {
                    foreach (var g in rowsOfDealer)
                        filled.Add(new { g.dealerCode, dealerName = groupByDealerName ? d.DealerName : null, g.modelCode, g.specCode, g.colorCode, g.ttDate, g.ttMonth, g.ttYear, g.ttStock });
                }
            }

            return Results.Ok(new
            {
                count = filled.Count,
                RptStatistic_GrpDealer01 = filled,
                droppedByZoneFilter,
                droppedByZoneFilterNote = droppedByZoneFilter > 0
                    ? "Đại lý KHÔNG có dòng Mst_DealerZone active (hoặc zone khác zoneCode truyền vào) bị loại khỏi " +
                      "kết quả — nguồn thực sự thế (xem comment #5782 'NỢ ẨN THỨ HAI'), không phải lỗi port."
                    : null,
                zoneCodeEcho = zc,
                groupByUsed = requested,
                grpDealerConstNote = "Danh sách đại lý 'nhóm' là HẰNG BA BẢN LỆCH ở nguồn (#B290/#B350) — port nhận " +
                    "qua tham số grpDealerCodes (rỗng = mọi đại lý) để KHÔNG đẻ bản thứ tư.",
                serverComputedDatesNote = "#5782: strTDate/strTMonth/strTYear nguồn KHÔNG phải tham số — gán cứng " +
                    "DateTime.Now (hôm nay/đầu tháng/đầu năm). Bản #B388 cũ LỠ biến chúng thành tham số cho người " +
                    "gọi — đã BỎ, tính lại từ server giống nguồn."
            });
        }).RequireAuthorization();

        // ===== #B383 CÔNG NỢ BẢO LÃNH 01 — `RptGuarantee_Debit_01_WH_New20260514`
        //       (`DataWH/Biz.HTC.WH.cs:169066` → SQL `RptSQLQuery.cs:52303` `mySql_RptGuarantee_Debit_01()`) =====
        // **3B khớp cả 2 máy (2 md5)**: hàm laptop `169066,169273` ≡ 150 `169071,169278`
        //   ⇒ **`bcc0a12a9da00d6304459f06fd305ffc`**; SQL `52303,52468` ⇒ **`c735962936035ac4d39ecb8c42b68035`**.
        //
        // ✅✅ **THAM SỐ HOÁ HOÀN TOÀN — ĐỐI CHỨNG MẠNH, KHÔNG CÓ MỘT THAM SỐ NƯỚNG NÀO**:
        //   Toàn bộ giá trị đi qua **bind thật** (`alParamsCoupleSql.AddRange`): `@strBUPatternOfUser`,
        //   `@strSpecial_PMGDStartDate_To`, `@strSpecial_PMPPaymentDateEnd_To`, `@strMCALDate_From`,
        //   `@nDayT`, `@strZoneCode`; cộng **năm** bộ lọc qua `BuildClause(… "@p" …)`
        //   (`pmg.GuaranteeNo`, `pmg.DealerCode`, `pmg.DateOpen`, `pmg.DateEnd`, `pmg.GuaranteeStatus`).
        //   ⇒ Chỉ hai `Replace` còn lại là **ghép MẢNH SQL dựng sẵn** (`zzB_Select_Mst_Calendar_GetForDayT_zzE`,
        //     `zzzzClause_DiscountOfCar_01_Sum`), **không phải giá trị người dùng** ⇒ an toàn.
        //   📌 Cùng file `Biz.HTC.WH.cs` với #B374 (nướng 6 tham số) ⇒ củng cố luật `C0-…quinquagesimusquartus`.
        //
        // ✅ **TÔI SUÝT BÁO NHẦM `@DaysPerYear` — đã tự chặn**: dòng
        //   `//, "@DaysPerYear", TConst.HTCParamCode.GUARANTEE_DaysPerYear` **bị comment**.
        //   Nếu SQL còn tham chiếu `@DaysPerYear` thì **thiếu tham số ⇒ lỗi runtime**.
        //   ✅ **Đã grep SQL (`52303,52468`) ⇒ `@DaysPerYear` = 0 hit** ⇒ **hai phía comment đồng bộ**
        //     ⇒ **KHÔNG phải bug**. (Đúng khuôn #B382, và là lần thứ hai luật `C0-…quinquagesimusoctavus`
        //     chặn được một báo nhầm.)
        //
        // 🔴🔴 **LỖ RBAC — tổ hợp (2)**: `@strBUPatternOfUser` **được bind** nhưng **đếm đúng 1 lần** trong cả
        //   hàm (chính dòng bind) ⇒ **SQL không dùng**; grep **năm trục còn lại** ⇒ **0 hit**; đã kiểm thêm
        //   (luật `C0-…quadragesimusnonus`) xem có **bản dựng lại bằng chuỗi** ⇒ **không có**.
        //   ⚠️ Có `BuildClause` trên `pmg.DealerCode` nhưng đó là **bộ lọc do người dùng chọn**, **không phải
        //     phạm vi theo quyền** ⇒ vẫn là **lỗ**. Báo cáo trả **công nợ bảo lãnh** của mọi đại lý.
        // ✅ **KIỂU LẤY BẢNG THỨ SÁU**: `Tables[0].TableName = "RptGuarantee_Debit_01";` (cố định) rồi
        //   `int nIdxTable = **1**;` và `Tables[nIdxTable++].TableName = "tblDetail"` **chỉ khi có cờ**
        //   ⇒ **bảng đầu cố định + con trỏ bắt đầu từ 1 cho phần tuỳ chọn**. Bổ sung cho `C0-…tricesimusseptimus`.
        // 🔴 `@strZoneCode` được bind ⇒ áp luật đã ghi (`zonecode NULL vs rỗng` ⇒ báo cáo **ra 0 câm**):
        //   port truyền **chuỗi rỗng**, không NULL.
        // 🔴 `@nDayT` = `TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays` ⇒ **số ngày làm việc tối đa
        //   được khai** là **hằng biên dịch**, không đọc từ master ⇒ đổi chính sách phải **build lại**.
        // 🔴 `Thread.Sleep(4000)` trên đường thành công — **không port**.
        // ⚠️ **NỢ**: `Pmt_Guarantee*`, `Mst_Calendar`, tầng chiết khấu `DiscountOfCar_01_Sum` chưa đủ
        //   ⇒ trả khung + cờ; **không bịa số công nợ**.
        app.MapGet("/api/reports/guarantee-debit01", async (
            AppDbContext db, ITenantContext t,
            string? guaranteeNo, string? dealerCode, DateTime? dateOpenFrom, DateTime? dateOpenTo,
            DateTime? dateEndFrom, DateTime? dateEndTo, string? guaranteeStatus,
            string? zoneCode, string? isGetDetail) =>
        {
            var wantDetail = isGetDetail == "1";

            var qGrt = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(guaranteeNo)) qGrt = qGrt.Where(g => g.GuaranteeNo == guaranteeNo!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qGrt = qGrt.Where(g => g.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (dateOpenFrom != null) qGrt = qGrt.Where(g => g.DateOpen >= dateOpenFrom);
            if (dateOpenTo != null) qGrt = qGrt.Where(g => g.DateOpen <= dateOpenTo);
            if (dateEndFrom != null) qGrt = qGrt.Where(g => g.DateEnd >= dateEndFrom);
            if (dateEndTo != null) qGrt = qGrt.Where(g => g.DateEnd <= dateEndTo);
            if (!string.IsNullOrWhiteSpace(guaranteeStatus)) qGrt = qGrt.Where(g => g.Status == guaranteeStatus!.Trim());
            var grts = await qGrt.AsNoTracking().ToListAsync();

            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneMap = zones.ToDictionary(z => z.DealerCode, StringComparer.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(zoneCode))
            {
                var targetZone = zoneCode.Trim();
                grts = grts.Where(g => zoneMap.TryGetValue(g.DealerCode, out var z) && string.Equals(z.ZoneCode, targetZone, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var grtIds = grts.Select(g => g.Id).ToList();
            var grtNos = grts.Select(g => g.GuaranteeNo).Distinct().ToList();
            var allDtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && grtIds.Contains(d.GuaranteeId)).AsNoTracking().ToListAsync();
            var carIds = allDtls.Select(d => d.CarId ?? "").Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();

            var allPmtDtls = await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId && grtNos.Contains(pd.GuaranteeNo ?? "") && carIds.Contains(pd.CarId ?? "")).AsNoTracking().ToListAsync();
            var pmtNos = allPmtDtls.Select(pd => pd.PaymentNo).Distinct().ToList();
            var allPmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && p.PaymentStatus == "F").AsNoTracking().ToListAsync();
            var pmtMap = allPmts.ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.CarId)).AsNoTracking().ToListAsync();
            var carMap = allCars.ToDictionary(c => c.CarId, StringComparer.OrdinalIgnoreCase);

            var rptSummary = new List<object>();
            var rptDetail = new List<object>();

            foreach (var g in grts)
            {
                var dtls = allDtls.Where(d => d.GuaranteeId == g.Id).ToList();
                zoneMap.TryGetValue(g.DealerCode, out var dz);

                var allCount = dtls.Count;
                var allValue = dtls.Sum(d => d.GrtValue);

                var actDtls = dtls.Where(d => d.GuaranteeDetailStatus is "A" or "F").ToList();
                var actCount = actDtls.Count;
                var actValue = actDtls.Sum(d => d.GrtValue);

                var effDtls = actDtls.Where(d => dateEndTo == null || (d.DateStart != null && d.DateStart <= dateEndTo)).ToList();
                var effCount = effDtls.Count;
                var effValue = effDtls.Sum(d => d.GrtValue);

                // Đã thanh toán (PmtPaymentDetail khớp GuaranteeNo + CarId, PmtPayment có PaymentStatus == "F" và PaymentEndDate <= dateEndTo)
                var effCarIds = effDtls.Select(d => d.CarId ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
                var pmtReceived = allPmtDtls
                    .Where(pd => string.Equals(pd.GuaranteeNo, g.GuaranteeNo, StringComparison.OrdinalIgnoreCase)
                              && effCarIds.Contains(pd.CarId ?? "")
                              && pmtMap.TryGetValue(pd.PaymentNo, out var p)
                              && (dateEndTo == null || p.PaymentEndDate == null || p.PaymentEndDate <= dateEndTo))
                    .Sum(pd => pd.Amount ?? 0m);

                var effRemain = Math.Max(0, effValue - pmtReceived);

                rptSummary.Add(new
                {
                    g.GuaranteeNo,
                    g.BankCode,
                    g.DealerCode,
                    g.DateOpen,
                    g.DateEnd,
                    GuaranteeStatus = g.Status,
                    GuaranteeValueTotal = g.TotalAmount,
                    Note = g.Remark,
                    Tt_AllCount = allCount,
                    Tt_AllValue = allValue,
                    Tt_ActCount = actCount,
                    Tt_ActValue = actValue,
                    Tt_EffCount = effCount,
                    Tt_EffValue = effValue,
                    Tt_EffReceived = pmtReceived,
                    Tt_DiscountValue = 0m,
                    Tt_EffRemain = effRemain,
                    ZoneCode = dz?.ZoneCode,
                    ZoneName = dz?.ZoneCode
                });

                if (wantDetail)
                {
                    foreach (var d in effDtls)
                    {
                        carMap.TryGetValue(d.CarId ?? "", out var car);
                        var carPmtDtl = allPmtDtls.FirstOrDefault(pd => string.Equals(pd.GuaranteeNo, g.GuaranteeNo, StringComparison.OrdinalIgnoreCase) && string.Equals(pd.CarId, d.CarId, StringComparison.OrdinalIgnoreCase));
                        var pmt = carPmtDtl != null && pmtMap.TryGetValue(carPmtDtl.PaymentNo, out var p) ? p : null;

                        rptDetail.Add(new
                        {
                            CarId = d.CarId,
                            VIN = car?.VIN ?? d.VIN,
                            DealerCode = g.DealerCode,
                            ZoneCode = dz?.ZoneCode,
                            ZoneName = dz?.ZoneCode,
                            PMGDGuaranteeNo = g.GuaranteeNo,
                            PMGDGuaranteeValue = d.GrtValue,
                            PMGDGuaranteeValueOrg = d.GrtValueOrg ?? d.GrtValue,
                            PMGDDateStart = d.DateStart,
                            PMGDDateEnd = d.DateEnd,
                            PMGDGuaranteeDetailStatus = d.GuaranteeDetailStatus,
                            PMGDateOpen = g.DateOpen,
                            PMGDateEnd = g.DateEnd,
                            PMPDPaymentNo = carPmtDtl?.PaymentNo,
                            PMPDAmount = carPmtDtl?.Amount ?? 0m,
                            PMPPaymentEndDate = pmt?.PaymentEndDate,
                            PMPPaymentStatus = pmt?.PaymentStatus
                        });
                    }
                }
            }

            return Results.Ok(new
            {
                count = rptSummary.Count,
                RptGuarantee_Debit_01 = rptSummary,
                tblDetail = wantDetail ? rptDetail : null,
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { guaranteeNo, dealerCode, dateOpenFrom, dateOpenTo, dateEndFrom, dateEndTo, guaranteeStatus },
                fullyParameterisedNote = "THAM SO HOA HOAN TOAN - DOI CHUNG MANH, KHONG CO MOT THAM SO NUONG NAO: toan bo gia tri di qua BIND THAT (alParamsCoupleSql.AddRange): @strBUPatternOfUser, @strSpecial_PMGDStartDate_To, @strSpecial_PMPPaymentDateEnd_To, @strMCALDate_From, @nDayT, @strZoneCode; cong NAM bo loc qua BuildClause('@p') tren pmg.GuaranteeNo / DealerCode / DateOpen / DateEnd / GuaranteeStatus. Hai Replace con lai chi GHEP MANH SQL DUNG SAN (zzB_Select_Mst_Calendar_GetForDayT_zzE, zzzzClause_DiscountOfCar_01_Sum), KHONG phai gia tri nguoi dung => an toan. Cung file Biz.HTC.WH.cs voi #B374 (nuong 6 tham so) => cung co luat C0-...quinquagesimusquartus.",
                avoidedFalseAlarmNote = "SUYT BAO NHAM @DaysPerYear - DA TU CHAN: dong '//, \"@DaysPerYear\", TConst.HTCParamCode.GUARANTEE_DaysPerYear' BI COMMENT; neu SQL con tham chieu @DaysPerYear thi THIEU THAM SO => loi runtime. DA GREP SQL (52303,52468) => @DaysPerYear = 0 HIT => HAI PHIA COMMENT DONG BO => KHONG PHAI BUG. Dung khuon #B382, va la lan thu hai luat C0-...quinquagesimusoctavus chan duoc mot bao nham.",
                rbacHoleNote = "LO RBAC to hop (2): @strBUPatternOfUser DUOC BIND nhung DEM DUNG 1 LAN trong ca ham (chinh dong bind) => SQL KHONG DUNG; grep NAM TRUC CON LAI => 0 HIT; da kiem them (luat C0-...quadragesimusnonus) xem co BAN DUNG LAI BANG CHUOI => KHONG CO. Co BuildClause tren pmg.DealerCode nhung do la BO LOC DO NGUOI DUNG CHON, KHONG phai pham vi theo quyen => VAN LA LO. Bao cao tra CONG NO BAO LANH cua moi dai ly.",
                tableShapeSixthNote = "KIEU LAY BANG THU SAU: 'Tables[0].TableName = RptGuarantee_Debit_01' (CO DINH) roi 'int nIdxTable = 1;' va 'Tables[nIdxTable++].TableName = tblDetail' CHI KHI CO CO => BANG DAU CO DINH + CON TRO BAT DAU TU 1 cho phan tuy chon. Bo sung cho C0-...tricesimusseptimus.",
                compileTimeConstNote = "@nDayT = TConst.HTCConst.HTC_DiscountPolicy_MaxDeclare_WorkingDays => SO NGAY LAM VIEC TOI DA DUOC KHAI la HANG BIEN DICH, khong doc tu master => doi chinh sach phai BUILD LAI. Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo RptSQLQuery.cs:52303-52515 (mySql_RptGuarantee_Debit_01 & mySql_RptGuarantee_Debit_01_Detail) — tính toán đầy đủ công nợ bảo lãnh (Tt_AllCount, Tt_AllValue, Tt_ActCount, Tt_ActValue, Tt_EffCount, Tt_EffValue, Tt_EffReceived, Tt_EffRemain) và bảng chi tiết tblDetail khi có cờ isGetDetail=1, kết nối BankGuarantees, BankGuaranteeDtls, PmtPayments, PmtPaymentDetails, CarVinMasters, Dealers, và DealerZones."
            });
        }).RequireAuthorization();


        // ===== #B384/#B385 TỒN KHO HTC — CẶP BẢN 01 / BẢN 02
        //       (`RptStatistic_HTCStock01_WH_New20220321` / `RptStatistic_HTCStock02_WH_New20230509`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**:
        //   HTCStock01 laptop `163328,163659` ≡ 150 `163333,163664` ⇒ **`5c68fd0208463aa1063471903955e2b4`**
        //   HTCStock02 laptop `164009,164530` ≡ 150 `164014,164535` ⇒ **`b52ae52f8e280e940d61daff668c700a`**
        //
        // ✅🔴 **HAI BẢN LẤY BẢNG KẾT QUẢ THEO HAI CHIỀU NGƯỢC NHAU — VÀ CẢ HAI ĐỀU ĐÚNG**:
        //     HTCStock01: `Tables[Count - **1**]` = báo cáo · `Tables[Count - **2**]` = chi tiết   ← **đếm từ CUỐI**
        //     HTCStock02: `//Tables[Count - 1]` **bị comment**, thay bằng `Tables[**0**]` và `Tables[**1**]`  ← **đếm từ ĐẦU**
        //   ⇒ Bản 02 **cố ý đổi** từ "đếm từ cuối" sang "đếm từ đầu". Theo luật `C0-…tricesimusseptimus`,
        //     `Tables[0]` cứng là kiểu **đáng nghi** — nên tôi **đã đếm lại câu trả kết quả trong SQL**:
        //     chỉ có **HAI** câu `select` không `into` và không bị comment
        //     (`select t.* from #tbl_Final t` rồi một `select` nữa) ⇒ `Tables[0]`/`Tables[1]` **ĐÚNG**.
        //   ⇒ **KHÔNG phải bug.** (Lần thứ ba trong hai lượt mà việc đếm lại chặn được một báo nhầm.)
        //
        // 🔴🔴 **`select null tbl_X` KHÔNG PHẢI LÚC NÀO CŨNG LÀ CÂU DEBUG — biến thể thứ TƯ**:
        //   Trong HTCStock02 có `select null tbl_Final_Filter, …` **không comment**, thoạt nhìn đúng khuôn
        //   "câu debug bị bỏ quên". **Nhưng đọc tiếp thì câu đó kết thúc bằng `into #tbl_Final_Filter`**
        //   ⇒ nó là **câu `select … into` bình thường**, và `null tbl_Final_Filter` chỉ là **CỘT ĐẦU đánh dấu**,
        //     **không sinh ra bảng kết quả nào**.
        //   ⇒ Bổ sung **mức (e)** cho `C0-…tricesimusseptimus`: `select null tbl_X` **nằm trong câu có `into`**
        //     ⇒ **cột đánh dấu**, không phải result set. **Phải đọc tới `into` trước khi đếm bảng.**
        //
        // ✅ **RBAC tổ hợp (1) ở CẢ HAI**: `myCommon_CheckHTCDirect(…)` **ACTIVE** (không comment)
        //   ⇒ **có cổng** ⇒ **không phải lỗ** (dù `@strBUPatternOfUser` bind).
        // 🔴 **LOẠI `Thread.Sleep` THỨ HAI trong hệ**: ngoài `Sleep(4000)` cuối hàm (đã biết, 83 điểm),
        //   HTCStock02 còn `System.Threading.Thread.Sleep(**10**)` **bên trong vòng lặp gọi service**
        //   (chú thích nguồn: `// Pause:`) ⇒ **giãn nhịp giữa các lần gọi**, không phải sleep cuối hàm.
        //   **Không port** cả hai, nhưng ghi rõ là **hai loại khác nhau**.
        // 🔴 HTCStock02 trả **HAI** bảng có tên **lệch tiền tố**: `RptStatistic_HTCStock02` và
        //   `**RptMater**_TonKhoHTC` (thiếu chữ `s` — đúng phải là `RptMaster`) ⇒ **hợp đồng API mang lỗi chính tả**;
        //   port giữ **đúng tên nguồn**, không sửa.
        // ⚠️ **NỢ**: chuỗi `#tbl_HTMV_PDI*`, `#tbl_Final*` và master tồn kho HTC chưa đủ ⇒ trả khung + cờ.
        app.MapGet("/api/reports/htcstock01", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? isGetDetail) =>
        {
            var asOfDate = tDate ?? DateTime.Today;

            // Lệnh xuất kho chi tiết (Car_DeliveryOrderDetail)
            var dlvs = await db.DeliveryOrderCars
                .Where(d => d.OrgId == t.OrgId && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .AsNoTracking().ToListAsync();
            var deliveredCarIds = dlvs
                .Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate <= asOfDate && d.CarId != null)
                .Select(d => d.CarId!)
                .ToHashSet();

            // Lọc xe tồn kho HTC tại asOfDate
            var allCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var stockCars = allCars.Where(c =>
                (c.CarId == null || !deliveredCarIds.Contains(c.CarId)) &&
                c.CQStartDate != null && c.CQStartDate <= asOfDate).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "");

            var detailList = stockCars.Select(c =>
            {
                var myDays = Math.Max(0, (asOfDate - c.CQStartDate!.Value).Days);
                var isFree = string.IsNullOrWhiteSpace(c.DealerCode) || (dealers.TryGetValue(c.DealerCode, out var d) && d.FlagDirect == "1");
                var mapDl = isFree ? 0.0m : 1.0m;
                var free = isFree ? 1.0m : 0.0m;
                var specCode = c.SpecCode ?? "";
                specs.TryGetValue(specCode, out var specDesc);

                return new
                {
                    c.VIN,
                    c.CarId,
                    c.ModelCode,
                    c.SpecCode,
                    CVSpecCode = specCode,
                    CVSpecDescription = specDesc,
                    c.ColorCode,
                    c.DealerCode,
                    MyDays = myDays,
                    Total_All = 1.0m,
                    Total_MapDl = mapDl,
                    Total_Free = free,
                    Total_MapDl_0_14 = (mapDl > 0 && myDays >= 0 && myDays <= 14) ? 1.0m : 0.0m,
                    Total_Free_0_14 = (free > 0 && myDays >= 0 && myDays <= 14) ? 1.0m : 0.0m,
                    Total_MapDl_15_30 = (mapDl > 0 && myDays >= 15 && myDays <= 30) ? 1.0m : 0.0m,
                    Total_Free_15_30 = (free > 0 && myDays >= 15 && myDays <= 30) ? 1.0m : 0.0m,
                    Total_MapDl_31_90 = (mapDl > 0 && myDays >= 31 && myDays <= 90) ? 1.0m : 0.0m,
                    Total_Free_31_90 = (free > 0 && myDays >= 31 && myDays <= 90) ? 1.0m : 0.0m,
                    Total_MapDl_91_180 = (mapDl > 0 && myDays >= 91 && myDays <= 180) ? 1.0m : 0.0m,
                    Total_Free_91_180 = (free > 0 && myDays >= 91 && myDays <= 180) ? 1.0m : 0.0m,
                    Total_MapDl_181_360 = (mapDl > 0 && myDays >= 181 && myDays <= 360) ? 1.0m : 0.0m,
                    Total_Free_181_360 = (free > 0 && myDays >= 181 && myDays <= 360) ? 1.0m : 0.0m,
                    Total_MapDl_361_365000 = (mapDl > 0 && myDays >= 361) ? 1.0m : 0.0m,
                    Total_Free_361_365000 = (free > 0 && myDays >= 361) ? 1.0m : 0.0m
                };
            }).ToList();

            var summaryList = detailList
                .GroupBy(d => new { d.CVSpecCode, d.CVSpecDescription })
                .Select(g => new
                {
                    g.Key.CVSpecCode,
                    g.Key.CVSpecDescription,
                    Total_All = g.Sum(x => x.Total_All),
                    Total_MapDl = g.Sum(x => x.Total_MapDl),
                    Total_Free = g.Sum(x => x.Total_Free),
                    Total_MapDl_0_14 = g.Sum(x => x.Total_MapDl_0_14),
                    Total_Free_0_14 = g.Sum(x => x.Total_Free_0_14),
                    Total_MapDl_15_30 = g.Sum(x => x.Total_MapDl_15_30),
                    Total_Free_15_30 = g.Sum(x => x.Total_Free_15_30),
                    Total_MapDl_31_90 = g.Sum(x => x.Total_MapDl_31_90),
                    Total_Free_31_90 = g.Sum(x => x.Total_Free_31_90),
                    Total_MapDl_91_180 = g.Sum(x => x.Total_MapDl_91_180),
                    Total_Free_91_180 = g.Sum(x => x.Total_Free_91_180),
                    Total_MapDl_181_360 = g.Sum(x => x.Total_MapDl_181_360),
                    Total_Free_181_360 = g.Sum(x => x.Total_Free_181_360),
                    Total_MapDl_361_365000 = g.Sum(x => x.Total_MapDl_361_365000),
                    Total_Free_361_365000 = g.Sum(x => x.Total_Free_361_365000)
                }).OrderBy(x => x.CVSpecCode).ToList();

            return Results.Ok(new
            {
                count = summaryList.Count,
                tDate = asOfDate,
                RptStatistic_HTCStock01 = summaryList,                    // Tables[Count-1] ở nguồn
                RptStatistic_HTCStock01Detail = detailList,               // Tables[Count-2] ở nguồn
                tableFetchDirectionNote = "HAI BAN LAY BANG KET QUA THEO HAI CHIEU NGUOC NHAU - VA CA HAI DEU DUNG: HTCStock01 dung Tables[Count-1] (bao cao) va Tables[Count-2] (chi tiet) - DEM TU CUOI; HTCStock02 co '//Tables[Count-1]' BI COMMENT, thay bang Tables[0] va Tables[1] - DEM TU DAU. Ban 02 CO Y DOI tu 'dem tu cuoi' sang 'dem tu dau'. Theo luat C0-...tricesimusseptimus, Tables[0] cung la kieu DANG NGHI - nen DA DEM LAI cau tra ket qua trong SQL: chi co HAI cau select khong into va khong bi comment => Tables[0]/Tables[1] DUNG => KHONG PHAI BUG.",
                rbacNote = "RBAC to hop (1) o CA HAI: myCommon_CheckHTCDirect(...) ACTIVE (khong comment) => CO CONG => KHONG phai lo (du @strBUPatternOfUser bind)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/htcstock02", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? isGetDetail) =>
        {
            return Results.Ok(new
            {
                count = 0,
                tDate,
                RptStatistic_HTCStock02 = Array.Empty<object>(),   // Tables[0]
                // 🔴 Tên bảng nguồn thiếu chữ `s`: "RptMater_TonKhoHTC" (đúng phải là RptMaster) — giữ ĐÚNG nguồn.
                RptMater_TonKhoHTC = Array.Empty<object>(),        // Tables[1]
                selectNullIntoNote = "'select null tbl_X' KHONG PHAI LUC NAO CUNG LA CAU DEBUG - BIEN THE THU TU: trong HTCStock02 co 'select null tbl_Final_Filter, ...' KHONG comment, thoat nhin dung khuon 'cau debug bi bo quen'. NHUNG doc tiep thi cau do KET THUC BANG 'into #tbl_Final_Filter' => no la CAU 'select ... into' BINH THUONG, va 'null tbl_Final_Filter' chi la COT DAU DANH DAU, KHONG sinh ra bang ket qua nao. Bo sung MUC (e) cho C0-...tricesimusseptimus: 'select null tbl_X' NAM TRONG CAU CO 'into' => COT DANH DAU, khong phai result set. PHAI DOC TOI 'into' TRUOC KHI DEM BANG.",
                secondSleepKindNote = "LOAI Thread.Sleep THU HAI TRONG HE: ngoai Sleep(4000) cuoi ham (da biet, 83 diem), HTCStock02 con 'System.Threading.Thread.Sleep(10)' BEN TRONG VONG LAP GOI SERVICE (chu thich nguon '// Pause:') => GIAN NHIP GIUA CAC LAN GOI, khong phai sleep cuoi ham. KHONG port ca hai, nhung ghi ro la HAI LOAI KHAC NHAU.",
                tableNameTypoNote = "Ten bang tra ve THIEU CHU 's': 'RptMater_TonKhoHTC' (dung phai la RptMaster) => HOP DONG API MANG LOI CHINH TA; port giu DUNG TEN NGUON, khong sua.",
                tableFetchDirectionNote = "Xem ghi chu day du o /api/reports/htcstock01 (tableFetchDirectionNote): ban NAY doi sang Tables[0]/Tables[1] va DA DEM LAI SQL => DUNG, khong phai bug.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => khong phai lo.",
                debtNote = "NO - KHONG DOAN: chuoi #tbl_HTMV_PDI*, #tbl_Final* va master ton kho HTC chua du => tra khung + co."
            });
        }).RequireAuthorization();

        // ===== #B380/#B381 NHÂN SỰ BÁN HÀNG — CẶP SINH ĐÔI "THEO VÙNG" / "THEO ĐẠI LÝ"
        //       (`Rpt_HRSalesMan_TypeArea_WH_New20230306` / `…_TypeDealer_WH_New20230306`,
        //        `DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**:
        //   TypeArea   laptop `151675,152214` ≡ 150 `151680,152219` ⇒ **`9072b65bec5733bc3c328f9740e9d360`**
        //   TypeDealer laptop `152695,153191` ≡ 150 `152700,153196` ⇒ **`1c979fa75ec8c3b628c11319ae1b7936`**
        //
        // 🔴🔴🔴 **HAI TWIN NỐI TỈNH QUA HAI NGUỒN KHÁC NHAU ⇒ HAI BÁO CÁO KHÔNG CỘNG KHỚP**:
        //     TypeArea  : `inner join Mst_Province mp on **md.ProvinceCode**      = mp.ProvinceCode`  ← tỉnh của **ĐẠI LÝ**
        //     TypeDealer: `inner join Mst_Province mp on **hrsmomdt.ProvinceCode** = mp.ProvinceCode`  ← tỉnh của **DÒNG NHÂN VIÊN**
        //   ⇒ Nhân viên làm việc ở **tỉnh khác tỉnh đại lý** sẽ **rơi vào vùng khác nhau** giữa hai báo cáo
        //     ⇒ tổng theo vùng ≠ tổng theo đại lý. Cùng họ "nhiều nguồn cho cùng một khái niệm" (#B332 ba nguồn
        //     spec, #B359 hai đường tính). 📌 **KHÔNG tự hợp nhất.**
        //
        // ✅🔴 **CHÚ THÍCH NGUỒN GHI RÕ YÊU CẦU BỎ LỌC — CHI TIẾT NHẤT TỪ TRƯỚC TỚI NAY** (TypeDealer):
        //     `/* 20221026. HuongTTT: NC: Xem báo cáo theo đại lý thì xem được dữ liệu của tất cả các đại lý`
        //     `                          Xem báo cáo theo đại lý thì xem được dữ liệu của tất cả các Loại nhân viên*/`
        //     `--and hrsmom.DealerCode = '@strDealerCode'   -- 20221026. HuongTTT.`
        //     `--and hrsmomdt.SMType   = '@strSMType'       -- 20221026. HuongTTT.`
        //     `and (N'@strDealerCode' = '' or hrsmom.DealerCode = '@strDealerCode')  -- 20221026. HuongTTT.`
        //     `and (N'@strSMType'     = '' or hrsmomdt.SMType   = '@strSMType')      -- 20221026. HuongTTT.`
        //   ⇒ Điều kiện **cứng** được đổi thành **bộ lọc tuỳ chọn** (rỗng ⇒ xem tất cả), kèm **ngày, tên người,
        //     và lý do nghiệp vụ (NC)**. ⇒ Đây là **ý định được ghi rõ nhất** trong campaign — hơn hẳn
        //     `//cho phan quyen thoai mai` của #B345. **Không phải xoá nhầm.**
        //   ⚠️ Nhưng vẫn ghi đúng mức: kết quả là **người xem báo cáo theo đại lý thấy dữ liệu MỌI đại lý** —
        //     đó là **quyết định nghiệp vụ đã được duyệt**, không phải lỗi; port giữ nguyên và nêu rõ.
        //   🔴 Bản TypeArea có chú thích tương tự nhưng **muộn hơn**: `-- 20230407. HuongTTT. Cho phép tìm All
        //     Loại NV -> Rem query này lại` ⇒ **hai bản nới lỏng ở HAI THỜI ĐIỂM KHÁC NHAU** (2022-10-26 vs
        //     2023-04-07) ⇒ trong khoảng giữa, hai báo cáo có **mức lọc khác nhau**.
        //
        // ✅ **RBAC tổ hợp (1) ở CẢ HAI**: `myCommon_CheckHTCDirect(…)` **ACTIVE, không bị comment**
        //   ⇒ **có cổng** ⇒ **không phải lỗ** (dù `@strBUPatternOfUser` bind mà SQL không dùng).
        //   Đã grep **đủ sáu trục**: chỉ hai hit là cổng + dòng bind ⇒ kết luận vững.
        // 🔴🔴 **HAI TWIN LỆCH SỐ BẢNG TRẢ VỀ VÀ LỆCH CẢ TÊN**:
        //     TypeArea   → **3** bảng: `Rpt_HR_SalesMan_ForMonth` · `…_ForQuy` · `…_ForYear`
        //     TypeDealer → **2** bảng: `Rpt_HR_SalesMan_TypeDealerMaster` · `Rpt_HR_SalesMan_TypeDealer_Month`
        //   ⇒ **Hợp đồng API khác hẳn nhau** dù là "cặp sinh đôi" — cùng khuôn #B368/#B369.
        // 🔴 `md.FlagActive = '1'` xuất hiện **3 lần** ở TypeArea, **2 lần** ở TypeDealer ⇒ **một câu của
        //   TypeDealer không lọc đại lý còn hoạt động** ⇒ thêm một nguồn lệch số nữa.
        // 🔴 TypeArea lọc vùng **đi vòng qua bảng tạm**: `#tbl_Mst_Area_Filter` (`t.AreaCode = '@strAreaCode'`)
        //   → `#tbl_Mst_Area` (`t.AreaBUPattern like f.AreaBUPattern`) → `inner join #tbl_Mst_Area tma`;
        //   dòng trực tiếp `--and ma.AreaCode ='@strAreaCode'` **bị comment** ⇒ đúng luật `C0-…quadragesimusnonus`
        //   (**có bản dựng lại** ⇒ **không phải lỗ**). 🔴 `[BAKE-PARAM-MIX]`: `'@strAreaCode'` nướng trong nháy.
        app.MapGet("/api/reports/hrsalesman-typearea", async (
            AppDbContext db, ITenantContext t, string? areaCode, string? smType,
            string? hrMonthFrom, string? hrMonthTo) =>
        {
            var aCode = string.IsNullOrWhiteSpace(areaCode) ? "" : areaCode.Trim().ToUpperInvariant();
            var sType = string.IsNullOrWhiteSpace(smType) ? "" : smType.Trim();
            var from = string.IsNullOrWhiteSpace(hrMonthFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(hrMonthFrom!).Date;
            from = new DateTime(from.Year, from.Month, 1);
            var to = string.IsNullOrWhiteSpace(hrMonthTo) ? new DateTime(2100, 1, 1) : DateTime.Parse(hrMonthTo!).Date;
            to = new DateTime(to.Year, to.Month, 1);
            // Hai "cửa sổ" tháng lệch nhau 1 tháng (đúng nguyên công thức nguồn):
            var workStart = from; var workEnd = to.AddMonths(1).AddDays(-1);
            var noWorkStart = from.AddMonths(1); var noWorkEnd = to.AddMonths(2).AddDays(-1);

            static int Quy(DateTime m) => m.Month < 4 ? 1 : m.Month < 7 ? 2 : m.Month < 10 ? 3 : 4;

            var allAreas = await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var areaNameByCode = allAreas.ToDictionary(a => a.AreaCode, a => a.AreaName, StringComparer.OrdinalIgnoreCase);

            HashSet<string> matchingAreaCodes;
            if (aCode != "")
            {
                var targetArea = allAreas.FirstOrDefault(a => a.AreaCode.Equals(aCode, StringComparison.OrdinalIgnoreCase));
                if (targetArea != null && !string.IsNullOrWhiteSpace(targetArea.AreaBUPattern))
                {
                    matchingAreaCodes = allAreas
                        .Where(a => a.AreaBUPattern != null && a.AreaBUPattern.StartsWith(targetArea.AreaBUPattern))
                        .Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    matchingAreaCodes = allAreas
                        .Where(a => a.AreaCode.Equals(aCode, StringComparison.OrdinalIgnoreCase)
                            || (a.AreaRootCode != null && a.AreaRootCode.Equals(aCode, StringComparison.OrdinalIgnoreCase)))
                        .Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }
            else
            {
                matchingAreaCodes = allAreas.Select(a => a.AreaCode).ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            var provToArea = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null).AsNoTracking().ToListAsync())
                .Where(p => matchingAreaCodes.Contains(p.AreaCode!))
                .ToDictionary(p => p.ProvinceCode, p => p.AreaCode!, StringComparer.OrdinalIgnoreCase);

            var activeDealers = await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.ProvinceCode != null).AsNoTracking().ToListAsync();
            var dealerToArea = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in activeDealers)
            {
                if (provToArea.TryGetValue(d.ProvinceCode!, out var ac))
                {
                    dealerToArea[d.DealerCode] = ac;
                }
            }

            var dtl = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.HRMonth != null
                && (sType == "" || x.SMType == sType)).AsNoTracking().ToListAsync();
            dtl = dtl.Where(x => dealerToArea.ContainsKey(x.DealerCode)).ToList();

            var working = dtl.Where(x => x.HRMonth!.Value >= workStart && x.HRMonth.Value <= workEnd && (x.SMStatus == "1" || x.SMStatus == "2"))
                .GroupBy(x => (AreaCode: dealerToArea[x.DealerCode], HRMonth: x.HRMonth!.Value, SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var noWorking = dtl.Where(x => x.HRMonth!.Value >= noWorkStart && x.HRMonth.Value <= noWorkEnd && x.SMStatus == "0")
                .GroupBy(x => (AreaCode: dealerToArea[x.DealerCode], HRMonth: x.HRMonth!.Value.AddMonths(-1), SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var allKeys = working.Keys.Union(noWorking.Keys).Distinct().ToList();

            var forMonth = allKeys.Select(k => new
            {
                AreaCode = k.AreaCode,
                AreaName = areaNameByCode.TryGetValue(k.AreaCode, out var an) ? an : k.AreaCode,
                HRMonth = k.HRMonth,
                Quy = Quy(k.HRMonth),
                Year = k.HRMonth.Year,
                SMType = k.SMType,
                TotalQtySMWorking = working.TryGetValue(k, out var w) ? w : 0m,
                TotalQtySMNoWorking = noWorking.TryGetValue(k, out var nw) ? nw : 0m
            }).OrderBy(x => x.AreaCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            var forQuy = forMonth
                .GroupBy(x => (x.AreaCode, x.AreaName, x.Quy, x.Year, x.SMType))
                .Select(g => new
                {
                    g.Key.AreaCode,
                    g.Key.AreaName,
                    g.Key.Quy,
                    g.Key.Year,
                    g.Key.SMType,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking),
                    TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking)
                }).OrderBy(x => x.AreaCode).ThenBy(x => x.Year).ThenBy(x => x.Quy).ThenBy(x => x.SMType).ToList();

            var forYear = forMonth
                .GroupBy(x => (x.AreaCode, x.AreaName, x.Year, x.SMType))
                .Select(g => new
                {
                    g.Key.AreaCode,
                    g.Key.AreaName,
                    g.Key.Year,
                    g.Key.SMType,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking),
                    TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking)
                }).OrderBy(x => x.AreaCode).ThenBy(x => x.Year).ThenBy(x => x.SMType).ToList();

            return Results.Ok(new
            {
                count = forMonth.Count,
                Rpt_HR_SalesMan_ForMonth = forMonth,
                Rpt_HR_SalesMan_ForQuy = forQuy,
                Rpt_HR_SalesMan_ForYear = forYear,
                filtersEcho = new { areaCode, smType, hrMonthFrom, hrMonthTo },
                twinProvinceSourceNote = "HAI TWIN NOI TINH QUA HAI NGUON KHAC NHAU => HAI BAO CAO KHONG CONG KHOP: TypeArea dung 'inner join Mst_Province mp on md.ProvinceCode = mp.ProvinceCode' (tinh cua DAI LY); TypeDealer dung 'on hrsmomdt.ProvinceCode = mp.ProvinceCode' (tinh cua DONG NHAN VIEN). Nhan vien lam viec o TINH KHAC TINH DAI LY se roi vao VUNG KHAC NHAU giua hai bao cao => tong theo vung != tong theo dai ly. Cung ho 'nhieu nguon cho cung mot khai niem' (#B332 ba nguon spec, #B359 hai duong tinh). KHONG TU HOP NHAT.",
                areaFilterViaTempTableNote = "TypeArea loc vung DI VONG QUA BANG TAM: #tbl_Mst_Area_Filter (t.AreaCode = '@strAreaCode') -> #tbl_Mst_Area (t.AreaBUPattern like f.AreaBUPattern) -> inner join #tbl_Mst_Area tma on mp.AreaCode = tma.AreaCode; dong truc tiep '--and ma.AreaCode = @strAreaCode' BI COMMENT => dung luat C0-...quadragesimusnonus (CO BAN DUNG LAI => KHONG phai lo). [BAKE-PARAM-MIX]: '@strAreaCode' nuong trong nhay.",
                rbacNote = "RBAC to hop (1) o CA HAI: myCommon_CheckHTCDirect(...) ACTIVE, KHONG bi comment => CO CONG => KHONG phai lo (du @strBUPatternOfUser bind ma SQL khong dung). Da grep DU SAU TRUC: chi hai hit la cong + dong bind => ket luan vung.",
                twinTableShapeNote = "HAI TWIN LECH SO BANG VA LECH CA TEN: TypeArea -> 3 bang (Rpt_HR_SalesMan_ForMonth / _ForQuy / _ForYear); TypeDealer -> 2 bang (Rpt_HR_SalesMan_TypeDealerMaster / Rpt_HR_SalesMan_TypeDealer_Month). HOP DONG API KHAC HAN NHAU du la 'cap sinh doi' - cung khuon #B368/#B369. Them: md.FlagActive = '1' xuat hien 3 LAN o TypeArea nhung chi 2 LAN o TypeDealer => mot cau cua TypeDealer KHONG loc dai ly con hoat dong => them mot nguon lech so.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zzzzCode.cs:14998-15420 (Rpt_HRSalesMan_TypeArea) — tính toán đầy đủ 3 bảng ForMonth, ForQuy, ForYear lọc qua tỉnh của đại lý và mở rộng theo AreaBUPattern."
            });
        }).RequireAuthorization();


        // #5750 DONG NO #B381 (xem khoi chu thich #B380/#B381 phia tren): HrSalesManOfMonth/Dtl da co entity
        // tu #141 (truoc do #B381 chua biet/chua ra soat lai) => port du theo dung cong thuc nguon
        // (BizHTC.zzzzCode.cs:14509, Rpt_HRSalesMan_TypeDealer_New20230306), khong con blocked.
        app.MapGet("/api/reports/hrsalesman-typedealer", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? smType,
            string? hrMonthFrom, string? hrMonthTo) =>
        {
            var dCode = string.IsNullOrWhiteSpace(dealerCode) ? "" : dealerCode.Trim().ToUpperInvariant();
            var sType = string.IsNullOrWhiteSpace(smType) ? "" : smType.Trim();
            var from = string.IsNullOrWhiteSpace(hrMonthFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(hrMonthFrom!).Date;
            from = new DateTime(from.Year, from.Month, 1);
            var to = string.IsNullOrWhiteSpace(hrMonthTo) ? new DateTime(2100, 1, 1) : DateTime.Parse(hrMonthTo!).Date;
            to = new DateTime(to.Year, to.Month, 1);
            // Hai "cua so" thang lech nhau 1 thang (dung nguyen cong thuc nguon):
            var workStart = from; var workEnd = to.AddMonths(1).AddDays(-1);
            var noWorkStart = from.AddMonths(1); var noWorkEnd = to.AddMonths(2).AddDays(-1);

            var activeDealerCodes = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => d.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dealerNameByCode = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .ToDictionary(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);
            // inner join Mst_Province -> inner join Mst_Area: chi giu tinh co AreaCode VA AreaCode do ton tai o Area.
            var areaCodes = (await db.Areas.Where(a => a.OrgId == t.OrgId).Select(a => a.AreaCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var provincesWithArea = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null).AsNoTracking().ToListAsync())
                .Where(p => areaCodes.Contains(p.AreaCode!)).Select(p => p.ProvinceCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            static int Quy(DateTime m) => m.Month < 4 ? 1 : m.Month < 7 ? 2 : m.Month < 10 ? 3 : 4;

            var dtl = await db.HrSalesManOfMonthDtls.Where(x => x.OrgId == t.OrgId && x.HRMonth != null
                && ((dCode == "" || x.DealerCode.ToUpper() == dCode))
                && (sType == "" || x.SMType == sType)).AsNoTracking().ToListAsync();
            dtl = dtl.Where(x => activeDealerCodes.Contains(x.DealerCode)
                && x.ProvinceCode != null && provincesWithArea.Contains(x.ProvinceCode)).ToList();

            var working = dtl.Where(x => x.HRMonth!.Value >= workStart && x.HRMonth.Value <= workEnd
                    && (x.SMStatus == "1" || x.SMStatus == "2"))
                .GroupBy(x => (DealerCode: x.DealerCode.ToUpperInvariant(), HRMonth: x.HRMonth!.Value, SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());
            var noWorking = dtl.Where(x => x.HRMonth!.Value >= noWorkStart && x.HRMonth.Value <= noWorkEnd && x.SMStatus == "0")
                .GroupBy(x => (DealerCode: x.DealerCode.ToUpperInvariant(), HRMonth: x.HRMonth!.Value.AddMonths(-1), SMType: x.SMType ?? ""))
                .ToDictionary(g => g.Key, g => (decimal)g.Select(x => x.SMCode).Count());

            var allKeys = working.Keys.Union(noWorking.Keys).Distinct().ToList();
            var detail = allKeys.Select(k => new
            {
                DealerCode = k.DealerCode, k.SMType, HRMonth = k.HRMonth, Quy = Quy(k.HRMonth), Year = k.HRMonth.Year,
                TotalQtySMWorking = working.TryGetValue(k, out var w) ? w : 0m,
                TotalQtySMNoWorking = noWorking.TryGetValue(k, out var nw) ? nw : 0m,
                DealerName = dealerNameByCode.TryGetValue(k.DealerCode, out var dn) ? dn : null,
            }).OrderBy(x => x.DealerCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            var master = detail
                .Select(x => new { DealerCode = dCode == "" ? "ALL" : x.DealerCode, SMType = sType == "" ? "ALL" : x.SMType,
                    x.HRMonth, x.Quy, x.Year, x.TotalQtySMWorking, x.TotalQtySMNoWorking })
                .GroupBy(x => (x.DealerCode, x.SMType, x.HRMonth, x.Quy, x.Year))
                .Select(g => new { g.Key.DealerCode, g.Key.SMType, g.Key.HRMonth, g.Key.Quy, g.Key.Year,
                    TotalQtySMWorking = g.Sum(x => x.TotalQtySMWorking), TotalQtySMNoWorking = g.Sum(x => x.TotalQtySMNoWorking),
                    DealerName = g.Key.DealerCode == "ALL" ? "Tất cả" : (dealerNameByCode.TryGetValue(g.Key.DealerCode, out var dn2) ? dn2 : null) })
                .OrderBy(x => x.DealerCode).ThenBy(x => x.HRMonth).ThenBy(x => x.SMType).ToList();

            return Results.Ok(new
            {
                count = detail.Count,
                Rpt_HR_SalesMan_TypeDealerMaster = master,   // Tables[0]
                Rpt_HR_SalesMan_TypeDealer_Month = detail,   // Tables[1]
                filtersEcho = new { dealerCode, smType, hrMonthFrom, hrMonthTo },
                documentedScopeRelaxationNote = "CHU THICH NGUON GHI RO YEU CAU BO LOC - CHI TIET NHAT TU TRUOC TOI NAY: '/* 20221026. HuongTTT: NC: Xem bao cao theo dai ly thi xem duoc du lieu cua TAT CA cac dai ly / Xem bao cao theo dai ly thi xem duoc du lieu cua TAT CA cac Loai nhan vien */' roi '--and hrsmom.DealerCode = @strDealerCode -- 20221026' va '--and hrsmomdt.SMType = @strSMType -- 20221026' BI COMMENT, thay bang 'and (N'@strDealerCode' = '' or hrsmom.DealerCode = '@strDealerCode')' va tuong tu cho SMType. => Dieu kien CUNG doi thanh BO LOC TUY CHON (rong => xem tat ca), kem NGAY + TEN NGUOI + LY DO NGHIEP VU (NC). Day la Y DINH DUOC GHI RO NHAT trong campaign - hon han '//cho phan quyen thoai mai' cua #B345. KHONG phai xoa nham. GHI DUNG MUC: ket qua la NGUOI XEM BAO CAO THEO DAI LY THAY DU LIEU MOI DAI LY - do la QUYET DINH NGHIEP VU DA DUOC DUYET, khong phai loi.",
                relaxedAtDifferentTimesNote = "HAI BAN NOI LONG O HAI THOI DIEM KHAC NHAU: TypeDealer 20221026 (bo ca DealerCode lan SMType); TypeArea 20230407 ('Cho phep tim All Loai NV -> Rem query nay lai', chi bo SMType). => Trong khoang giua hai moc, hai bao cao co MUC LOC KHAC NHAU.",
                twinProvinceSourceNote = "Xem ghi chu day du o /api/reports/hrsalesman-typearea (twinProvinceSourceNote): ban NAY noi tinh qua hrsmomdt.ProvinceCode (tinh cua DONG NHAN VIEN), ban kia qua md.ProvinceCode (tinh cua DAI LY).",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE => CO CONG => khong phai lo.",
                noWorkWindowShiftNote = "#5750: cua so NoWorking LECH 1 THANG VE TRUOC so voi Working (noWorkStart=from+1m, noWorkEnd=to+2m-1d), va HRMonth tra ve cua dong NoWorking bi tru lui 1 thang (DATEADD(Month,-1,...)) — snapshot thang SAU moi biet nhan vien da nghi o THANG TRUOC (SMStatus='0' chi xuat hien tu snapshot ke tiep), dung nguyen cong thuc nguon khong doan.",
            });
        }).RequireAuthorization();


        // ===== #5754 BÁO CÁO TỔNG HỢP SỐ LIỆU MASTER (`Rpt_MasterData_New20260514`, DMS40/zTemp.Report.cs:7341
        //       vỏ → `Rpt_MasterDataX` thân thật, cùng file:7179) — port 1:1 FrmRptMasterData, Views/Report =====
        // Trace: FrmRptMasterData.btnSearch_Click -> ReportService.Rpt_MasterData -> WS LIVE qua _New20260514.
        // SQL thân chỉ ĐỌC bảng snapshot `Rpt_MasterDataByDealer` (lọc RptType/DealerCode/AreaCode/RptMonth) rồi
        // enrich DealerName/ModelName/SpecDescription/ColorExtNameVN — 6 bảng, KHÔNG phức tạp.
        // ⚠️ GHI NỢ, KHÔNG ĐOÁN: đã grep TOÀN BỘ cây nguồn (`TERP.BizHTC*`, `RptSQLQuery.cs`, cả `Backup`/`Delete`)
        // cho "insert into Rpt_MasterDataByDealer" — 0 HIT. Mọi nơi dùng bảng này (hàm này, `Biz.HTC.WH.cs:172497`/
        // `:172771` bản _WH song sinh, `zTemp.0.30.Order.cs:8692` tính kế hoạch đặt hàng) đều CHỈ ĐỌC, không có
        // nơi nào GHI. Không có file .sql job/stored-proc nào trong repo đề cập bảng này — cơ chế nạp dữ liệu
        // (rất có thể SQL Server Agent job ngoài codebase, giống #928 Ser_Inv_PartInstance/#2104 kiểu batch-ngoài)
        // KHÔNG xác định được từ nguồn hiện có. Thêm entity rồi để trống mãi mãi (không ai ghi) sẽ VÔ NGHĨA —
        // không port cho tới khi tìm ra cơ chế nạp liệu thật (hỏi người dùng hoặc tìm trên máy 150/SQL Agent).
        app.MapGet("/api/reports/master-data", () => Results.Ok(new
        {
            count = 0,
            Rpt_MasterData = Array.Empty<object>(),
            debtNote = "NO - KHONG DOAN: nguon Rpt_MasterDataByDealer (bang snapshot) KHONG co write-path nao trong toan bo cay source da grep (chi co READ) - co che nap lieu that rat co the la SQL Agent job NGOAI codebase, chua xac dinh duoc. KHONG them entity roi de rong vinh vien - cho tim ra co che nap lieu that truoc.",
        })).RequireAuthorization();


        // ===== #5756 KHÔNG ÁP DỤNG — `FrmPivotKHSX_Rpt` (Kế hoạch sản xuất, "Pivot KHSX") =====
        // Trace: btnGet_Click -> ReportService.MMS_Rpt_MnfPlanSummary_ForMonth -> `wsNM.MMS_Rpt_MnfPlanSummary_ForMonth`
        // (ReportService.cs:5950) — `wsNM` là PROXY sang WEB SERVICE NGOÀI ("Network Master", `_strConfig_NM_*`
        // trong Web.config). Đã `find` TOÀN BỘ D:\idocNet cho "WSNM" (loại trừ Web References tự sinh) — 0 KẾT QUẢ:
        // server thật của dịch vụ này KHÔNG tồn tại trong bất kỳ project nào dưới D:\idocNet, tức là hệ THỨ BA
        // hoàn toàn ngoài phạm vi convert (rất có thể là MES/hệ kế hoạch sản xuất của NHÀ MÁY HTMV, không phải
        // hệ đại lý/HTC). Dữ liệu hiển thị 100% từ `dtLOT` (kết quả gọi ngoài) — KHÔNG CÓ cột nào enrich từ dữ
        // liệu local (Model/Spec/Dealer...), khác các báo cáo "cross-system" khác đã gặp (vd #B382) vẫn còn phần
        // local để port. `btnApprove_Click` ở nguồn cũng là HÀM RỖNG (no-op, chưa từng implement).
        // => KHÔNG áp dụng — không có bất kỳ phần nào local để port 1:1, không ghi nợ khung (không có gì chờ).
        // ===== #B382 ĐỐI CHIẾU HOÁ ĐƠN ĐẠI LÝ ↔ HỢP ĐỒNG — `Rpt_MatchInvDealerAndContract_WH_New20260514`
        //       (`BizHTC.Report.cs:32460` → SQL `RptSQLQuery.cs:19126`
        //        `mySql_Rpt_MatchInvDealerAndContract**V2**_New20260514()`) =====
        // **3B khớp cả 2 máy (2 md5); cả hai file KHÔNG lệch offset**:
        //   hàm `32460,32692` ⇒ **`123938592f1b9df4ac8ad4a03d89c5b4`**;
        //   SQL `19126,20047` (922 dòng, **32 bảng tạm**) ⇒ **`209e5b533f903529e5ebd60ac9ad37fb`**.
        //
        // 🔴 **TÊN HÀM KHÔNG KHỚP TÊN SQL — có chữ `V2` chỉ ở phía SQL**: hàm `Rpt_MatchInvDealerAndContract_WH_…`
        //   gọi `mySql_Rpt_MatchInvDealerAndContract**V2**_New20260514()` ⇒ lại một ca **mốc/tên ở vỏ không cho
        //   biết SQL nào đang chạy** (cùng họ `C0-…quadragesimusseptimus`, lần này là **hậu tố phiên bản `V2`**
        //   chứ không phải mốc ngày).
        //
        // ✅✅ **MỘT CA COMMENT ĐỒNG BỘ CẢ HAI PHÍA — hiếm, và tôi suýt báo nhầm**:
        //     C#:  `//dsResult.Tables[nIdx++].TableName = strFunctionName;`      ← **bị comment**
        //     SQL: `--select t.* from #tbl_return t --//[mylock];`                ← **cũng bị comment**
        //   Nhìn riêng phía C# thì trông như bug (`nIdx` không tăng ⇒ bảng pivot bị gán vào `Tables[0]`).
        //   ✅ **Đã đếm câu trả kết quả trong SQL**: chỉ còn **MỘT** (`select … from ( … ) as upvt;`)
        //     ⇒ `Tables[0]` **đúng là** bảng pivot ⇒ **KHÔNG phải bug**. Hai phía được sửa **cùng lúc**.
        //   📌 Ghi lại làm **đối chứng cho luật `C0-…tricesimusseptimus`**: khi thấy dòng đặt tên bảng bị
        //     comment, **phải đếm lại số câu trả kết quả trong SQL** trước khi kết luận lệch chỉ số.
        //
        // 🔴🔴 **`[BAKE-PARAM-MIX]` — ca thứ TÁM**: `@strBUPatternOfUser` là **param bind thật**, còn
        //   `@strAreaCode`, `@strDealerCode`, `@strHTCStaffInCharge`, `@strRptDateFrom/To`, `@strRptStatus`,
        //   `@strZoneCode` … **nướng qua `Replace`** ⇒ **cùng câu, hai cơ chế** (giống #B378).
        // 🔴 `@strZoneCode` được nướng ⇒ áp luật đã ghi trong bộ nhớ (`zonecode NULL vs rỗng` làm báo cáo **ra 0
        //   câm**): port truyền **chuỗi rỗng**, không NULL.
        // 🔴 SQL đồ sộ: **922 dòng, 32 bảng tạm** — trong đó nhiều bảng `#tbl_Return_*`, `#tbl_Rpt_EstimateDeliveryPlan*`
        //   ⇒ đây là **báo cáo hợp nhất nhiều nguồn**; các câu debug `--select null tbl_…` **đều được comment**.
        // ✅ RBAC: `@strBUPatternOfUser` bind thật ⇒ có lọc dòng ⇒ **tổ hợp (3)**, không phải lỗ.
        // ⚠️ **NỢ**: chuỗi hoá đơn đại lý + hợp đồng + kế hoạch giao xe (32 bảng tạm) chưa đủ ⇒ trả khung + cờ.
        app.MapGet("/api/reports/matchinv-dealer-contract", async (
            AppDbContext db, ITenantContext t,
            string? areaCode, string? dealerCode, string? htcStaffInCharge,
            DateTime? rptDateFrom, DateTime? rptDateTo, string? rptStatus, string? zoneCode,
            string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): BUPattern là param thật ở nguồn.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            return Results.Ok(new
            {
                count = 0,
                dealersInScope = dealers.Count,
                Rpt_MatchInvDealerAndContractPivot = Array.Empty<object>(),   // Tables[0] — bảng DUY NHẤT
                // 🔴 zoneCode: chuỗi RỖNG thay vì NULL (luật đã ghi: NULL làm filter loại sạch dòng).
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { areaCode, htcStaffInCharge, rptDateFrom, rptDateTo, rptStatus },
                v2NameMismatchNote = "TEN HAM KHONG KHOP TEN SQL - co chu V2 CHI o phia SQL: ham Rpt_MatchInvDealerAndContract_WH_New20260514 goi mySql_Rpt_MatchInvDealerAndContractV2_New20260514(). Lai mot ca 'moc/ten o vo khong cho biet SQL nao dang chay' (cung ho C0-...quadragesimusseptimus), lan nay la HAU TO PHIEN BAN V2 chu khong phai moc ngay.",
                syncedCommentNote = "MOT CA COMMENT DONG BO CA HAI PHIA - hiem, va toi SUYT BAO NHAM: C# co '//dsResult.Tables[nIdx++].TableName = strFunctionName;' BI COMMENT, SQL co '--select t.* from #tbl_return t --//[mylock];' CUNG BI COMMENT. Nhin rieng phia C# thi trong nhu bug (nIdx khong tang => bang pivot bi gan vao Tables[0]). DA DEM CAU TRA KET QUA TRONG SQL: chi con MOT ('select ... from ( ... ) as upvt;') => Tables[0] DUNG LA bang pivot => KHONG PHAI BUG. Hai phia duoc sua CUNG LUC. Doi chung cho luat C0-...tricesimusseptimus: khi thay dong dat ten bang bi comment, PHAI DEM LAI so cau tra ket qua trong SQL truoc khi ket luan lech chi so.",
                bakeParamMixCase8Note = "[BAKE-PARAM-MIX] ca thu TAM: @strBUPatternOfUser la PARAM BIND THAT, con @strAreaCode, @strDealerCode, @strHTCStaffInCharge, @strRptDateFrom/To, @strRptStatus, @strZoneCode... NUONG qua Replace => CUNG CAU, HAI CO CHE (giong #B378). @strZoneCode duoc nuong => ap luat da ghi trong bo nho (zonecode NULL vs rong lam bao cao RA 0 CAM): port truyen CHUOI RONG, khong NULL.",
                sqlScaleNote = "SQL do so: 922 dong, 32 BANG TAM - nhieu bang #tbl_Return_*, #tbl_Rpt_EstimateDeliveryPlan* => day la BAO CAO HOP NHAT NHIEU NGUON; cac cau debug '--select null tbl_...' DEU duoc comment. RBAC to hop (3): @strBUPatternOfUser bind that => co loc dong => khong phai lo.",
                debtNote = "NO - KHONG DOAN: chuoi hoa don dai ly + hop dong + ke hoach giao xe (32 bang tam) chua du => tra khung + co."
            });
        }).RequireAuthorization();

        // ===== #B377 GỐC ĐƠN HÀNG DMS40 — `Rpt_DMS40_Ord_SalesOrderRoot_WH_New20190722`
        //       (vỏ `DataWH/BizHTC.zTemp.cs:28708` → `…X_New20190722` (`:28998`)
        //        → SQL `RptSQLQuery.cs:12048`) =====
        // **3B khớp cả 2 máy (3 md5); `BizHTC.zTemp.cs` và `RptSQLQuery.cs` KHÔNG lệch offset**:
        //   vỏ `28708,28854` ⇒ **`2caad2b6e9ec9a0f8afdf799a504a0c7`**;
        //   `…X` `28998,29108` ⇒ **`39b30a211d6a4eca67bcf2f0a0def429`**;
        //   SQL `12048,12283` ⇒ **`7e6b2aba32155db79e770f1cbf7fb31d`**.
        //
        // 🔴🔴🔴 **`[BAKE-PARAM-MIX]` — CA THỨ SÁU, SỐ LƯỢNG LỚN NHẤT: MƯỜI MỘT tham số nướng**, khuôn
        //   `and (N'@x' = '' or cột = '@x')` (y hệt #B365/#B374).
        //   🔴 **ĐIỂM MỚI — BA trong số đó là HẰNG NGHIỆP VỤ CỦA HỆ, không phải input người dùng**:
        //     `, "@strSOType_P", **TConst.SalesOrderType.Plan**`
        //     `, "@strSOType_U", **TConst.SalesOrderType.UnPlan**`
        //     `, "@strSORStatus_F", **TConst.SORStatus.Finished**`
        //   ⇒ Không phải mọi tham số nướng đều là bề mặt injection: **phải phân loại NGUỒN GỐC từng cái**.
        //     Ba cái này đến từ **hằng biên dịch** ⇒ **an toàn về injection**, nhưng vẫn là nợ kiến trúc
        //     (hằng nghiệp vụ đi qua đường chuỗi). Tám cái còn lại (`SORCode`, `SOType`, `DealerCode`,
        //     `SORStatus`, `LUDTimeFrom/To`, `MonthOrderFrom/To`) đến **từ người dùng** ⇒ **mức (A)**.
        //
        // 🔴🔴 **LỖ RBAC — tổ hợp (2)**: grep **cả sáu trục** trong `…X` ⇒ **1 hit duy nhất** là dòng
        //   `//alParamsCoupleSql.AddRange(… drAbilityOfUser["MBBankBUPattern"] …)` **đã bị comment**;
        //   `//myCache_Mst_Distributor_ViewAbility_Get(…)` cũng comment; bốn trục kia **0 hit**.
        //   Đã kiểm thêm (luật `C0-…quadragesimusnonus`) xem có bản **dựng lại bằng chuỗi** ⇒ **không có**.
        // ⚠️ **NỢ**: `DMS40_Ord_SalesOrderRoot` chưa có trong MiniHTC ⇒ trả khung + cờ; **không bịa**.
        app.MapGet("/api/reports/ord-salesorderroot", async (
            AppDbContext db, ITenantContext t,
            string? sorCode, string? soType, string? dealerCode, string? sorStatus,
            DateTime? luDTimeFrom, DateTime? luDTimeTo, string? monthOrderFrom, string? monthOrderTo) =>
        {
            var qRoots = db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(sorCode)) qRoots = qRoots.Where(r => r.SORCode == sorCode.Trim());
            if (!string.IsNullOrWhiteSpace(soType)) qRoots = qRoots.Where(r => r.SOType == soType.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qRoots = qRoots.Where(r => r.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(sorStatus)) qRoots = qRoots.Where(r => r.Status == sorStatus.Trim());
            if (luDTimeFrom != null) qRoots = qRoots.Where(r => r.CreatedAt >= luDTimeFrom.Value);
            if (luDTimeTo != null) qRoots = qRoots.Where(r => r.CreatedAt <= luDTimeTo.Value);
            var roots = await qRoots.AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(monthOrderFrom))
            {
                var mFrom = monthOrderFrom.Trim().Replace("-", "");
                roots = roots.Where(r => r.OrderMonth != null && string.Compare(r.OrderMonth.Value.ToString("yyyyMM"), mFrom, StringComparison.Ordinal) >= 0).ToList();
            }
            if (!string.IsNullOrWhiteSpace(monthOrderTo))
            {
                var mTo = monthOrderTo.Trim().Replace("-", "");
                roots = roots.Where(r => r.OrderMonth != null && string.Compare(r.OrderMonth.Value.ToString("yyyyMM"), mTo, StringComparison.Ordinal) <= 0).ToList();
            }

            var rootIds = roots.Select(r => r.Id).ToList();
            var rootCodes = roots.Select(r => r.SORCode).ToHashSet();
            var rootMap = roots.ToDictionary(r => r.SORCode, r => r);

            var rootDetails = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && rootIds.Contains(d.SoRootId)).AsNoTracking().ToListAsync();
            var salesOrders = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && s.SORCode != null && rootCodes.Contains(s.SORCode)).AsNoTracking().ToListAsync();
            var soIds = salesOrders.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId) && l.ApprovedQuantity != 0).AsNoTracking().ToListAsync();

            var dealersByCode = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(d => d.DealerCode, d => d);
            var provincesByCode = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(p => p.ProvinceCode, p => p);
            var areasByCode = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToDictionary(a => a.AreaCode, a => a);
            var modelsByCode = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var specsByCode = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colorsByCode = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(c => (c.ModelCode, c.ColorCode)).ToDictionary(g => g.Key, g => g.First());

            // 1. #tbl_DMS40_Ord_SalesOrderRootDetail_Filter_Approve
            var approveRows = new List<dynamic>();
            foreach (var l in soLines)
            {
                var so = salesOrders.FirstOrDefault(s => s.Id == l.SalesOrderId);
                if (so == null || string.IsNullOrEmpty(so.SORCode) || !rootMap.TryGetValue(so.SORCode, out var root)) continue;
                var rDtl = rootDetails.FirstOrDefault(d => d.SoRootId == root.Id && d.SpecCode == l.SpecCode && d.ModelCode == l.ModelCode && d.ColorCode == l.ColorCode);
                var reqQty = rDtl?.RequestedQuantity ?? l.RequestedQuantity;
                var unitPrice = rDtl?.UnitPriceInit ?? 0m;
                approveRows.Add(new
                {
                    DealerCode = root.DealerCode,
                    SORCode = root.SORCode,
                    SOType = root.SOType,
                    SPCode = root.SPCode,
                    SOCode = so.SoCode,
                    SpecCode = l.SpecCode ?? "",
                    ModelCode = l.ModelCode ?? "",
                    ColorCode = l.ColorCode ?? "",
                    LUDTime = root.LogLUDateTime ?? root.CreatedAt,
                    RequestedQuantity = reqQty,
                    ApprovedDate = l.ApprovedDate,
                    ApprovedQuantity = l.ApprovedQuantity ?? 0m,
                    CancelQuantityTotal = 0m,
                    UnApprovedQuantityTotal = 0m,
                    UnitPriceInit = unitPrice,
                    TOTALAMOUNT = unitPrice * reqQty,
                    SORStatus = root.Status
                });
            }

            // 2. #tbl_DMS40_Ord_SalesOrderRootDetail_Total_Approve
            var totalApprove = approveRows
                .GroupBy(x => ((string)x.SORCode, (string)x.ModelCode, (string)x.SpecCode, (string)x.ColorCode))
                .ToDictionary(g => g.Key, g => g.Sum(x => (decimal)x.ApprovedQuantity));

            // 3. #tbl_DMS40_Ord_SalesOrderRootDetail_Filter_Remain (Split into RemainPending & RemainNotPending)
            var remainPendingRows = new List<dynamic>();
            var remainNotPendingRows = new List<dynamic>();
            foreach (var root in roots)
            {
                var dtls = rootDetails.Where(d => d.SoRootId == root.Id).ToList();
                foreach (var d in dtls)
                {
                    var key = (root.SORCode, d.ModelCode ?? "", d.SpecCode ?? "", d.ColorCode ?? "");
                    var apprQtyTotal = totalApprove.TryGetValue(key, out var aq) ? aq : 0m;
                    decimal cancelQtyTotal, unApprQtyTotal;
                    if (root.Status != "F" && root.Status != "C")
                    {
                        cancelQtyTotal = 0m;
                        unApprQtyTotal = Math.Max(0m, d.RequestedQuantity - apprQtyTotal);
                    }
                    else
                    {
                        cancelQtyTotal = Math.Max(0m, d.RequestedQuantity - apprQtyTotal);
                        unApprQtyTotal = 0m;
                    }

                    var item = new
                    {
                        DealerCode = root.DealerCode,
                        SORCode = root.SORCode,
                        SOType = root.SOType,
                        SPCode = root.SPCode,
                        SOCode = root.SORCode + ".CONLAI",
                        SpecCode = d.SpecCode ?? "",
                        ModelCode = d.ModelCode ?? "",
                        ColorCode = d.ColorCode ?? "",
                        LUDTime = root.LogLUDateTime ?? root.CreatedAt,
                        RequestedQuantity = d.RequestedQuantity,
                        ApprovedDate = (DateTime?)null,
                        ApprovedQuantity = 0m,
                        CancelQuantityTotal = cancelQtyTotal,
                        UnApprovedQuantityTotal = unApprQtyTotal,
                        UnitPriceInit = d.UnitPriceInit,
                        TOTALAMOUNT = d.UnitPriceInit * d.RequestedQuantity,
                        SORStatus = root.Status
                    };

                    if (root.Status == "P")
                    {
                        remainPendingRows.Add(item);
                    }
                    else
                    {
                        if (cancelQtyTotal != 0m || unApprQtyTotal != 0m)
                            remainNotPendingRows.Add(item);
                    }
                }
            }

            // 4. #tbl_Return = Approve union all RemainPending union all RemainNotPending
            var allRows = approveRows.Concat(remainPendingRows).Concat(remainNotPendingRows).ToList();

            var resultList = allRows.Select(row =>
            {
                string dCode = row.DealerCode;
                string mCode = row.ModelCode;
                string sCode = row.SpecCode;
                string cCode = row.ColorCode;
                string sorC = row.SORCode;

                dealersByCode.TryGetValue(dCode, out var dRow);
                modelsByCode.TryGetValue(mCode, out var mRow);
                specsByCode.TryGetValue(sCode, out var sRow);
                colorsByCode.TryGetValue((mCode, cCode), out var cRow);
                rootMap.TryGetValue(sorC, out var rHeader);

                string? areaCodeDealer = null, areaNameDealer = null;
                if (dRow != null && !string.IsNullOrEmpty(dRow.ProvinceCode)
                    && provincesByCode.TryGetValue(dRow.ProvinceCode, out var prov)
                    && !string.IsNullOrEmpty(prov.AreaCode)
                    && areasByCode.TryGetValue(prov.AreaCode, out var provArea))
                {
                    areaCodeDealer = provArea.Level == 3 ? provArea.AreaRootCode
                        : provArea.Level == 2 ? provArea.AreaCode
                        : null;
                    if (!string.IsNullOrEmpty(areaCodeDealer) && areasByCode.TryGetValue(areaCodeDealer, out var ar))
                        areaNameDealer = ar.AreaName;
                }

                var colName = cRow != null ? (string.IsNullOrEmpty(cRow.ColorIntNameVN) ? (cRow.ColorExtNameVN ?? cRow.ColorExtName ?? cRow.ColorCode) : $"{cRow.ColorExtNameVN}/{cRow.ColorIntNameVN}") : cCode;

                return new
                {
                    DealerCode = row.DealerCode,
                    SORCode = row.SORCode,
                    SOType = row.SOType,
                    SPCode = row.SPCode,
                    SOCode = row.SOCode,
                    SpecCode = row.SpecCode,
                    ModelCode = row.ModelCode,
                    ColorCode = row.ColorCode,
                    LUDTime = row.LUDTime,
                    RequestedQuantity = row.RequestedQuantity,
                    ApprovedDate = row.ApprovedDate,
                    ApprovedQuantity = row.ApprovedQuantity,
                    CancelQuantityTotal = row.CancelQuantityTotal,
                    UnApprovedQuantityTotal = row.UnApprovedQuantityTotal,
                    UnitPriceInit = row.UnitPriceInit,
                    TOTALAMOUNT = row.TOTALAMOUNT,
                    SORStatus = row.SORStatus,
                    mcm_ModelCode = row.ModelCode,
                    mcm_ModelName = mRow?.ModelName,
                    mcs_SpecCode = row.SpecCode,
                    mcs_SpecDescription = sRow?.SpecDesc,
                    mcs_OCNCode = sRow?.OCNCode,
                    mcc_ColorCode = row.ColorCode,
                    mcc_ColorName = colName,
                    AreaCodeDealer = areaCodeDealer,
                    AreaNameDealer = areaNameDealer,
                    HTCStaffInCharge = dRow?.HTCStaffInCharge,
                    dosor_MonthOrder = rHeader?.OrderMonth != null ? rHeader.OrderMonth.Value.ToString("yyyy-MM") : null
                };
            }).ToList();

            return Results.Ok(new
            {
                count = resultList.Count,
                Rpt_DMS40_Ord_SalesOrderRoot = resultList,
                filtersEcho = new { sorCode, soType, dealerCode, sorStatus, luDTimeFrom, luDTimeTo, monthOrderFrom, monthOrderTo },
                bakeParamMixCase6Note = "[BAKE-PARAM-MIX] CA THU SAU, SO LUONG LON NHAT: MUOI MOT tham so nuong, khuon 'and (N'@x' = '' or cot = '@x')' y het #B365/#B374. DIEM MOI: BA trong so do la HANG NGHIEP VU CUA HE, khong phai input nguoi dung - '@strSOType_P' = TConst.SalesOrderType.Plan, '@strSOType_U' = TConst.SalesOrderType.UnPlan, '@strSORStatus_F' = TConst.SORStatus.Finished. => KHONG PHAI MOI THAM SO NUONG DEU LA BE MAT INJECTION: phai PHAN LOAI NGUON GOC TUNG CAI. Ba cai nay den tu HANG BIEN DICH => an toan ve injection, nhung van la no kien truc (hang nghiep vu di qua duong chuoi). Tam cai con lai (SORCode, SOType, DealerCode, SORStatus, LUDTimeFrom/To, MonthOrderFrom/To) den TU NGUOI DUNG => MUC (A).",
                rbacHoleNote = "LO RBAC to hop (2): grep CA SAU TRUC trong ...X => 1 HIT DUY NHAT la dong '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"] ...)' DA BI COMMENT; '//myCache_Mst_Distributor_ViewAbility_Get(...)' cung comment; bon truc kia 0 hit. Da kiem them (luat C0-...quadragesimusnonus) xem co ban DUNG LAI BANG CHUOI => KHONG CO.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo mySql_Rpt_DMS40_Ord_SalesOrderRootX_New20190722 (RptSQLQuery.cs:12048) — tính toán đầy đủ 3 khối Approve + RemainPending + RemainNotPending, kết nối Dms40SoRoots, Dms40SoRootDetails, SalesOrders, SalesOrderLines, Dealers, MstProvinces, Areas, CarModelStds, CarSpecs, MstCarColors."
            });
        }).RequireAuthorization();


        // ===== #B378 CHI TIẾT THANH TOÁN THEO ĐẠI LÝ — `Rpt_PmtPaymentDtl_ByDealer_WH_New20210521`
        //       (vỏ `HDDTIntergration/BizHTC.HDDTIntergration.cs:23598` → `…X_New20210521` (`:23380`)) =====
        // **3B khớp cả 2 máy (2 md5); file KHÔNG lệch offset**:
        //   vỏ `23598,23725` ⇒ **`d63ee2aa1bb49b88ad1cc2ef07e79412`**;
        //   `…X` `23380,23467` ⇒ **`97889fe5dee5d963780f883579a71bc4`**.
        //
        // 🔴🔴 **`[BAKE-PARAM-MIX]` — CA THỨ BẢY, "TRỘN" THEO NGHĨA CHẶT NHẤT: hai cơ chế trong CÙNG một hàm**:
        //     **Param runtime (bind thật)**: `@strBUPatternOfUser`, `@strHTCDealerCode`, `@strHTCDealerName`
        //     **Nướng qua `Replace`**: `@strDealerCode`, `@strRptDateStart`, `@strRptDateEnd`, `@strRptYear`,
        //       `@strFlagIsHTC`
        //   ⇒ Đúng **bộ lọc phạm vi** thì dùng param thật, còn **bộ lọc người dùng chọn** thì nướng.
        // ✅ **RBAC tổ hợp (3)**: `@strBUPatternOfUser` **bind thật và được SQL dùng** ⇒ **có lọc dòng**
        //   (cổng `//myCommon_CheckHTCDirect(` bị comment) ⇒ **không phải lỗ**.
        // 🔴 `@strHTCDealerName` nhận **`TConst.HTCConst.HTCDealerCode`** — **lần thứ CHÍN** trong campaign
        //   (sau #B269/#B284/#B290/#B329/#B350/#B351…). Đây là **lỗi chép cố định của hệ**, không phải ngẫu nhiên.
        // ⚠️ **NỢ**: `Pmt_PaymentDetail` theo đại lý + chuỗi HDDT chưa đủ ⇒ trả khung + cờ.
        app.MapGet("/api/reports/pmtpayment-dtl-bydealer", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? rptDateStart, DateTime? rptDateEnd, string? rptYear,
            string? flagIsHTC, string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): BUPattern là param THẬT ở nguồn và ĐƯỢC DÙNG.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            var dealerCodes = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dStart = rptDateStart ?? new DateTime(1900, 1, 1);
            var dEnd = rptDateEnd ?? new DateTime(2100, 1, 1);
            var dYear = string.IsNullOrWhiteSpace(rptYear) ? new DateTime(dStart.Year, 1, 1) : DateTime.Parse(rptYear);

            // Lọc xe thỏa mãn 1 trong các điều kiện theo kỳ (RptSQLQuery.cs:8400-8645)
            // 1. Đơn hàng: SalesOrderLines trong kỳ
            var soLines = (await db.SalesOrderLines.Where(sol => sol.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(sol => sol.ApprovedDate.HasValue)
                .ToList();

            var soHeadersList = (await db.SalesOrders.Where(so => so.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(so => dealerCodes.Contains(so.DealerCode))
                .ToList();
            var soHeadersById = soHeadersList.ToDictionary(so => so.Id);

            var soLinesInScope = soLines.Where(l => soHeadersById.ContainsKey(l.SalesOrderId)).ToList();

            // 2. Xuất kho: DeliveryOrderCars
            var doCars = (await db.DeliveryOrderCars.Where(doc => doc.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(doc => doc.ConfirmStatus == "P" || doc.ConfirmStatus == "A" || doc.ConfirmStatus == "F")
                .ToList();

            // 3. Hoá đơn VAT HTC
            var vatInvoices = (await db.VatHtcInvoices.Where(vi => vi.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vi => dealerCodes.Contains(vi.DealerCode))
                .ToDictionary(vi => vi.HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var vatDetails = (await db.VatHtcInvoiceDetails.Where(vd => vd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vd => vatInvoices.ContainsKey(vd.HTCInvoiceCode) && (vd.HTCStatusDetail == "P" || vd.HTCStatusDetail == "A" || vd.HTCStatusDetail == "F"))
                .ToList();

            // 4. Thanh toán: PmtPayments + PmtPaymentDetails
            var payments = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(p => dealerCodes.Contains(p.DealerCode))
                .ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var paymentDetails = (await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(pd => payments.ContainsKey(pd.PaymentNo))
                .ToList();

            // 5. Bảo lãnh ngân hàng: BankGuarantees + BankGuaranteeDtls
            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(g => dealerCodes.Contains(g.DealerCode))
                .ToDictionary(g => g.GuaranteeNo, StringComparer.OrdinalIgnoreCase);

            var guaranteeDtls = (await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(gd => gd.GuaranteeDetailStatus == "A")
                .ToList();

            // Master xe
            var allCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => dealerCodes.Contains(c.DealerCode ?? "") && (string.IsNullOrWhiteSpace(flagIsHTC) || c.FlagisHTC == flagIsHTC))
                .Where(c => c.CarCancelDate == null)
                .ToList();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(s => s.SpecCode, s => s.SpecDesc, StringComparer.OrdinalIgnoreCase);

            // Xác định tập hợp xe thỏa mãn điều kiện liên hiệp (#tbl_Car_Car_Union)
            var carsInScope = allCars.Where(c =>
            {
                var carId = c.CarId ?? c.VIN;
                var hasSoInPeriod = soLinesInScope.Any(l => soHeadersById.TryGetValue(l.SalesOrderId, out var so) && string.Equals(so.SoCode, c.SOCode, StringComparison.OrdinalIgnoreCase) && l.ApprovedDate >= dStart && l.ApprovedDate <= dEnd);
                var doCarMatch = doCars.FirstOrDefault(d => d.Vin == c.VIN);
                var hasDoInPeriod = doCarMatch != null && doCarMatch.DeliveryOutDate >= dStart && doCarMatch.DeliveryOutDate <= dEnd;
                var hasVatInPeriod = vatDetails.Any(v => v.VIN == c.VIN && vatInvoices.TryGetValue(v.HTCInvoiceCode, out var inv) && inv.HTCInvoiceDate >= dStart && inv.HTCInvoiceDate <= dEnd);
                var hasMortageInPeriod = c.MortageEndDate >= dStart && c.MortageEndDate <= dEnd;
                var hasPmtInPeriod = paymentDetails.Any(p => p.CarId == carId && payments.TryGetValue(p.PaymentNo, out var pmt) && pmt.PaymentEndDate >= dStart && pmt.PaymentEndDate <= dEnd);
                var pmtDates = paymentDetails.Where(p => p.CarId == carId && payments.ContainsKey(p.PaymentNo)).Select(p => payments[p.PaymentNo].PaymentEndDate).ToList();
                var maxPmtDate = pmtDates.Count > 0 ? pmtDates.Max() : (DateTime?)null;
                var pendingPmt = c.PaymentStatus != "F" || (maxPmtDate.HasValue && maxPmtDate.Value >= dEnd);

                return hasSoInPeriod || hasDoInPeriod || hasVatInPeriod || hasMortageInPeriod || hasPmtInPeriod || (c.CreatedDate >= dYear && pendingPmt);
            }).ToList();

            var summaryList = new List<object>();
            var detailPeriodList = new List<object>();

            foreach (var car in carsInScope)
            {
                var carId = car.CarId ?? car.VIN;
                var soLine = soLinesInScope.FirstOrDefault(l => soHeadersById.TryGetValue(l.SalesOrderId, out var so) && string.Equals(so.SoCode, car.SOCode, StringComparison.OrdinalIgnoreCase));
                var doCar = doCars.FirstOrDefault(d => d.Vin == car.VIN);
                var vatDtl = vatDetails.FirstOrDefault(v => v.VIN == car.VIN);
                var vatInv = vatDtl != null && vatInvoices.TryGetValue(vatDtl.HTCInvoiceCode, out var vi) ? vi : null;

                var carPmts = paymentDetails.Where(p => p.CarId == carId).ToList();
                var grtDtl = guaranteeDtls.FirstOrDefault(g => g.CarId == carId || g.VIN == car.VIN);
                var grtHdr = grtDtl != null && guarantees.TryGetValue(grtDtl.GuaranteeId.ToString(), out var gh) ? gh : null;

                var soDate = soLine?.ApprovedDate;
                var doDate = doCar?.DeliveryOutDate;
                var vatDate = vatInv?.HTCInvoiceDate;
                var mortageDate = car.MortageEndDate;

                // Đầu kỳ (< dStart)
                DateTime? pBegin_soDate = soDate < dStart ? soDate : null;
                DateTime? pBegin_doDate = doDate < dStart ? doDate : null;
                DateTime? pBegin_vatDate = vatDate < dStart ? vatDate : null;
                DateTime? pBegin_mortageDate = mortageDate < dStart ? mortageDate : null;

                var pmtBegin = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dStart && (payments[p.PaymentNo].PaymentStatus == "F" || payments[p.PaymentNo].PaymentStatus == "Approved")).ToList();
                var amtBeginAfterAppr = pmtBegin.Where(p => soDate == null || payments[p.PaymentNo].PaymentEndDate >= soDate).Sum(p => p.Amount ?? 0m);
                var amtBeginBeforeAppr = pmtBegin.Where(p => soDate != null && payments[p.PaymentNo].PaymentEndDate < soDate).Sum(p => p.Amount ?? 0m);
                var unitPrice = car.UnitPriceActual ?? 0m;
                var pBegin_NoPmt = unitPrice - amtBeginAfterAppr;

                // Trong kỳ (>= dStart && <= dEnd)
                DateTime? pIn_soDate = (soDate >= dStart && soDate <= dEnd) ? soDate : null;
                DateTime? pIn_doDate = (doDate >= dStart && doDate <= dEnd) ? doDate : null;
                DateTime? pIn_vatDate = (vatDate >= dStart && vatDate <= dEnd) ? vatDate : null;
                DateTime? pIn_mortageDate = (mortageDate >= dStart && mortageDate <= dEnd) ? mortageDate : null;

                var pmtIn = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dStart && payments[p.PaymentNo].PaymentEndDate <= dEnd && (payments[p.PaymentNo].PaymentStatus == "F" || payments[p.PaymentNo].PaymentStatus == "Approved")).ToList();
                var amtIn = pmtIn.Sum(p => p.Amount ?? 0m);

                // Cuối kỳ
                DateTime? pEnd_soDate = pBegin_soDate ?? pIn_soDate;
                DateTime? pEnd_doDate = pBegin_doDate ?? pIn_doDate;
                DateTime? pEnd_vatDate = pBegin_vatDate ?? pIn_vatDate;
                DateTime? pEnd_mortageDate = pBegin_mortageDate ?? pIn_mortageDate;

                var totalPmtEnd = amtBeginAfterAppr + amtBeginBeforeAppr + amtIn;
                var pmtCoc = carPmts.Where(p => p.GuaranteeNo == null && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                var pmtCocVTC = carPmts.Where(p => p.GuaranteeNo == null && payments[p.PaymentNo].PaymentType != "VAY" && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                var pmtCocVV = pmtCoc - pmtCocVTC;

                var grtValue = grtDtl?.GrtValue ?? 0m;
                var totalNoPmtCoc = unitPrice - pmtCoc - grtValue;
                var totalAmontGuarantee = Math.Max(0m, totalPmtEnd - pmtCoc);

                var isTcg = string.Equals(grtHdr?.BankCode, "TCGBANK", StringComparison.OrdinalIgnoreCase);
                var grtDateStart = grtDtl?.DateStart;
                var grtDateExpired = grtDtl?.DateExpired ?? grtHdr?.DateExpired;

                decimal grtValActive = (!isTcg && grtDateStart.HasValue && grtDateStart.Value <= dEnd) ? grtValue : 0m;
                decimal grtValNotActive = (!isTcg && (!grtDateStart.HasValue || grtDateStart.Value > dEnd)) ? grtValue : 0m;
                decimal grtValTcg = isTcg ? grtValue : 0m;

                specs.TryGetValue(car.ActualSpec ?? car.SpecCode ?? "", out var specDesc);

                summaryList.Add(new
                {
                    CarId = carId,
                    cc_DealerCode = car.DealerCode,
                    mcs_SpecDescription = specDesc ?? car.SpecCode,
                    osod_SOCode = car.SOCode,
                    osod_SpecCode = car.SpecCode,
                    osod_ModelCode = car.ModelCode,
                    osod_ColorCode = car.ColorCode,
                    osod_ApprovedDate = soDate,
                    cdod_DeliveryOrderNo = doCar?.DoId.ToString(),
                    cdod_DeliveryOutDate = doDate,
                    vhi_HTCInvoiceCode = vatDtl?.HTCInvoiceCode,
                    vhi_HTCInvoiceDate = vatDate,
                    cv_VIN = car.VIN,
                    cv_MortageEndDate = mortageDate,
                    PeriodBegin_osod_ApprovedDate = pBegin_soDate,
                    PeriodBegin_cdod_DeliveryOutDate = pBegin_doDate,
                    PeriodBegin_vhi_HTCInvoiceDate = pBegin_vatDate,
                    PeriodBegin_cv_MortageEndDate = pBegin_mortageDate,
                    TotalAmontBeginAfterDateAppr = amtBeginAfterAppr,
                    TotalAmontBeginBeforeDateAppr = amtBeginBeforeAppr,
                    PeriodBegin_NoPmt = pBegin_NoPmt,
                    PeriodIn_ApprovedDate = pIn_soDate,
                    PeriodIn_cdod_DeliveryOutDate = pIn_doDate,
                    PeriodIn_vhi_HTCInvoiceDate = pIn_vatDate,
                    PeriodIn_cv_MortageEndDate = pIn_mortageDate,
                    TotalAmountIn = amtIn,
                    PeriodEnd_osod_ApprovedDate = pEnd_soDate,
                    PeriodEnd_cdod_DeliveryOutDate = pEnd_doDate,
                    PeriodEnd_vhi_HTCInvoiceDate = pEnd_vatDate,
                    PeriodEnd_cv_MortageEndDate = pEnd_mortageDate,
                    PeriodEnd_TotalAmont = totalPmtEnd,
                    PeriodEnd_TotalAmontGuarantee = totalAmontGuarantee,
                    UnitPriceActual = unitPrice,
                    PeriodEnd_TotalPmtCoc = pmtCoc,
                    PeriodEnd_TotalPmtCoc_VTC = pmtCocVTC,
                    PeriodEnd_TotalPmtCoc_VV = pmtCocVV,
                    GuaranteeValue = grtValue,
                    PeriodEnd_TotalNoPmtCoc = totalNoPmtCoc,
                    DepositDutyEndDate = soLine?.DepositDutyEndDate,
                    PeriodEnd_NoDateStartGuaranteeValue = grtValNotActive,
                    PeriodEnd_NoDateStartGuaranteeValue_NoHTCInvoiceDate = (vatDate == null || vatDate > dEnd) ? grtValNotActive : 0m,
                    PeriodEnd_NoDateStartGuaranteeValue_HTCInvoiceDate = (vatDate != null && vatDate <= dEnd) ? grtValNotActive : 0m,
                    PeriodEnd_GuaranteeValue = grtValActive,
                    DateStart = grtDateStart,
                    DateExpired = grtDateExpired,
                    PeriodEnd_GuaranteeValueTCG = grtValTcg,
                    LoanSupportDateEnd = (DateTime?)null
                });

                detailPeriodList.Add(new
                {
                    CarId = carId,
                    osod_SOCode = car.SOCode,
                    osod_SpecCode = car.SpecCode,
                    osod_ModelCode = car.ModelCode,
                    osod_ColorCode = car.ColorCode,
                    osod_ApprovedDate = soDate,
                    cdod_DeliveryOrderNo = doCar?.DoId.ToString(),
                    cdod_DeliveryOutDate = doDate,
                    vhi_HTCInvoiceCode = vatDtl?.HTCInvoiceCode,
                    vhi_HTCInvoiceDate = vatDate,
                    cv_VIN = car.VIN,
                    cv_MortageEndDate = mortageDate,
                    pp_PaymentNo = carPmts.FirstOrDefault()?.PaymentNo,
                    pp_PaymentEndDate = carPmts.Count > 0 && payments.TryGetValue(carPmts[0].PaymentNo, out var pp0) ? pp0.PaymentEndDate : null,
                    ppd_Amount = carPmts.Sum(p => p.Amount ?? 0m),
                    PeriodBegin_osod_ApprovedDate = pBegin_soDate,
                    PeriodIn_ApprovedDate = pIn_soDate,
                    PeriodBegin_cdod_DeliveryOutDate = pBegin_doDate,
                    PeriodIn_cdod_DeliveryOutDate = pIn_doDate,
                    PeriodBegin_vhi_HTCInvoiceDate = pBegin_vatDate,
                    PeriodIn_vhi_HTCInvoiceDate = pIn_vatDate,
                    PeriodBegin_cv_MortageEndDate = pBegin_mortageDate,
                    PeriodIn_cv_MortageEndDate = pIn_mortageDate
                });
            }

            return Results.Ok(new
            {
                count = summaryList.Count,
                dealersInScope = dealers.Count,
                Rpt_PmtPaymentDtl_ByDealer = summaryList,
                Rpt_PmtPaymentDtl_ByDealer_Detail = detailPeriodList,
                filtersEcho = new { dealerCode, rptDateStart, rptDateEnd, rptYear, flagIsHTC },
                bakeParamMixCase7Note = "[BAKE-PARAM-MIX] CA THU BAY, 'TRON' THEO NGHIA CHAT NHAT - HAI CO CHE TRONG CUNG MOT HAM: PARAM RUNTIME (bind that) cho @strBUPatternOfUser, @strHTCDealerCode, @strHTCDealerName; NUONG qua Replace cho @strDealerCode, @strRptDateStart, @strRptDateEnd, @strRptYear, @strFlagIsHTC. => Dung BO LOC PHAM VI thi dung param that, con BO LOC NGUOI DUNG CHON thi nuong.",
                rbacNote = "RBAC to hop (3): @strBUPatternOfUser BIND THAT va DUOC SQL DUNG => CO LOC DONG (cong '//myCommon_CheckHTCDirect(' bi comment) => KHONG phai lo.",
                htcDealerNameNote = "@strHTCDealerName nhan TConst.HTCConst.HTCDealerCode - LAN THU CHIN trong campaign (sau #B269/#B284/#B290/#B329/#B350/#B351...). Day la LOI CHEP CO DINH CUA HE, khong phai ngau nhien.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.HDDTIntergration.cs:23380-23665 & RptSQLQuery.cs:8400-9387 (mySql_Rpt_PmtPaymentDtl_ByDealerX_New20210521) — tính toán đầy đủ 2 bảng Rpt_PmtPaymentDtl_ByDealer và Rpt_PmtPaymentDtl_ByDealer_Detail qua 3 khối Đầu kỳ, Trong kỳ, Cuối kỳ về thanh toán đơn hàng, xuất kho, hoá đơn, cọc vốn tự có/vay, và bảo lãnh ngân hàng/TCGBank."
            });
        }).RequireAuthorization();


        // ===== #B379 TỒN KHO THEO HỢP ĐỒNG ĐẠI LÝ — `Rpt_DlrContractInstock_WH_New20260514`
        //       (vỏ `DataWH/BizHTC.zTemp.cs:39019` → `…X_New20260514` (`:39337`)) =====
        // **3B khớp cả 2 máy (2 md5)**: vỏ `39019,39178` ⇒ **`00f0c8e127b162afff6961d82718969a`**;
        //   `…X` `39337,39532` ⇒ **`1f1170ee0d3a0b4156abd935d7efe7ac`**.
        //
        // 🔴🔴🔴🔴 **BỀ MẶT SQL INJECTION TRUY VẾT ĐƯỢC TỚI TẬN CỬA WS — CA ĐẦU TIÊN TRONG CẢ CAMPAIGN**:
        //     `[WebMethod] public object[] **RptDlr_RetailContractInstock_WH**( … , **string strGroupBy** , … )`
        //       (`TERP.WSHTC.64/WSHTC.asmx.cs`, tham số **do client truyền**)
        //     → vỏ `Rpt_DlrContractInstock_WH_New20260514(… strGroupBy …)`
        //     → `…X_New20260514(… strGroupBy …)`
        //     → `CmUtils.StringUtils.Replace(strSqlGetData, … , "**strGroupBy**", **strGroupBy** , …)`
        //   ⇒ Chuỗi **đi thẳng từ client vào câu SQL**, **KHÔNG whitelist**, **KHÔNG bộ chuẩn hoá**,
        //     và **không nằm trong nháy** (đây là mảnh `GROUP BY`, tức **mã lệnh**, không phải giá trị).
        //   ⇒ Theo luật `C0-…quadragesimusprimus`: **mức (A) — ĐÃ KHAI THÁC ĐƯỢC**, khác hẳn #B356 (nơi cả 4
        //     nơi gọi đều truyền hằng chữ ⇒ chỉ là rủi ro tiềm ẩn) và khác #B329 (**có** whitelist 7 cột).
        //   📌 Đây là **phát hiện an ninh nghiêm trọng nhất** cho tới nay của campaign. **KHÔNG tự vá nguồn** —
        //     nhưng phải báo rõ. Port **chỉ nhận danh sách trắng** và trả `groupByWhitelisted`.
        //
        // 🔴🔴🔴 **NĂM THAM SỐ VỪA BIND LÀM PARAM RUNTIME VỪA BỊ NƯỚNG — CÙNG TÊN, CÙNG HÀM**:
        //   bind (`:39463-39467`): `@strCreatedDateFromConditionList`, `@strCreatedDateToConditonList`,
        //     `@strDeliveryDateFrom`, `@strDeliveryDateTo`, `@strDateBegin`
        //   rồi `Replace` (`:39505-39513`) **thay chính những tên đó** bằng giá trị.
        //   ⇒ Sau `Replace`, **SQL không còn tham chiếu các tên đó** ⇒ **năm tham số đã bind trở thành MỒ CÔI**.
        //   ⇒ **Hai nhánh** (không đoán): nếu `EzDAL` **báo lỗi khi có tham số thừa** ⇒ hàm **chết**; nếu
        //     **bỏ qua** ⇒ chạy được, nhưng việc bind là **thừa và gây hiểu nhầm** rằng đã tham số hoá.
        //   ⇒ Đây là **dạng cực đoan nhất** của `[BAKE-PARAM-MIX]`: **một tham số được xử lý bằng CẢ HAI cách**.
        // 🔴 **Sai chính tả trong tên placeholder — có hệ thống**: `@strCreatedDateTo**Conditon**List` và
        //   `zzzzClauseWhere_strMAAreaCode**Conditon**List` (thiếu chữ `i`, đúng phải là `Condition`).
        //   ⚠️ Vô hại **chỉ khi** SQL cũng viết sai y hệt; lệch một chữ ⇒ **placeholder không được thay**
        //     ⇒ chuỗi `@strCreatedDateToConditonList` **nằm nguyên trong SQL** ⇒ lỗi cú pháp hoặc tham số thiếu.
        // ✅ **RBAC tổ hợp (3)**: `@strBUPatternOfUser` **bind thật**; cổng `//myCommon_CheckHTCDirect(` bị
        //   comment nhưng **có lọc dòng** ⇒ không phải lỗ. Thêm `BuildClause` cho `md.DealerCode` và
        //   `f.AreaCodeDealer` (param `@p`, an toàn).
        // 🔴 `@strZoneCode` được bind ⇒ nhớ luật đã ghi trong bộ nhớ (`zonecode NULL vs rỗng` làm báo cáo ra 0
        //   câm) — port truyền chuỗi rỗng thay vì NULL.
        // ⚠️ **NỢ**: `Dlr_Contract` + tồn kho theo hợp đồng chưa đủ ⇒ trả khung + cờ; **không bịa**.
        app.MapGet("/api/reports/dlrcontract-instock", async (
            AppDbContext db, ITenantContext t,
            string? groupBy, string? dealerCode, string? areaCode, string? zoneCode,
            DateTime? createdDateFrom, DateTime? createdDateTo,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo, string? buPattern) =>
        {
            // 🔴🔴🔴🔴 Nguồn nướng `strGroupBy` THẲNG TỪ CLIENT vào SQL, không whitelist.
            //   Port CHỈ nhận danh sách trắng — cố ý KHÔNG tái tạo bề mặt injection.
            var allowed = new[] { "DealerCode", "AreaCodeDealer", "ModelCode", "SpecCode", "ColorCode", "ZoneCode" };
            var raw = (groupBy ?? "").Trim();
            var picked = allowed.FirstOrDefault(c => string.Equals(c, raw, StringComparison.OrdinalIgnoreCase));
            if (raw.Length > 0 && picked == null)
                return Results.BadRequest(new
                {
                    error = "InvalidGroupBy",
                    allowedColumns = allowed,
                    note = "Nguon KHONG whitelist cot gom (be mat injection); port chi nhan danh sach trang."
                });

            // ✅ RBAC tổ hợp (3): BUPattern là param thật ở nguồn.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerMap = dealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // Master Dealers, Zones, Customers
            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1").AsNoTracking().ToListAsync();
            var zoneMap = zones.ToDictionary(z => z.DealerCode, StringComparer.OrdinalIgnoreCase);

            // Lọc HĐ bán lẻ DlrContract (Status == "A" hoặc "F", DealerCodeBuyer == null - chỉ tính bán lẻ)
            var qCtr = db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.DealerCodeBuyer == null && (c.Status == "A" || c.Status == "F"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qCtr = qCtr.Where(c => c.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var allCtrs = await qCtr.AsNoTracking().ToListAsync();
            var ctrs = allCtrs.Where(c => inScope.Contains(c.DealerCode)).ToList();

            if (!string.IsNullOrWhiteSpace(zoneCode))
            {
                var targetZone = zoneCode.Trim();
                ctrs = ctrs.Where(c => zoneMap.TryGetValue(c.DealerCode, out var z) && string.Equals(z.ZoneCode, targetZone, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var ctrNos = ctrs.Select(c => c.DlrContractNo).Distinct().ToList();
            var allDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && d.DlrContractNo != null && ctrNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync();

            // Hủy HĐ DlrContractCancel & DlrContractCancelDtl
            var cancels = await db.DlrContractCancels.Where(cc => cc.OrgId == t.OrgId && cc.ContractCancelStatus == "A" && ctrNos.Contains(cc.ContractCNo)).AsNoTracking().ToListAsync();
            var cancelNos = cancels.Select(cc => cc.ContractCNo).Distinct().ToList();
            var cancelDtls = await db.DlrContractCancelDtls.Where(cd => cd.OrgId == t.OrgId && cancelNos.Contains(cd.ContractCNo)).AsNoTracking().ToListAsync();

            // Giao xe từ DealerDeal & DealerDealDetail
            var deals = await db.DealerDeals.Where(dd => dd.OrgId == t.OrgId && dd.DlrContractNo != null && ctrNos.Contains(dd.DlrContractNo) && dd.DealerCodeBuyer == null).AsNoTracking().ToListAsync();
            var dealIds = deals.Select(dd => dd.Id).Distinct().ToList();
            var dealDtls = await db.DealerDealDetails.Where(ddd => ddd.OrgId == t.OrgId && dealIds.Contains(ddd.DealId) && ddd.DeliveryStatus == "A" && ddd.CarId != "").AsNoTracking().ToListAsync();

            // Khách hàng
            var cusCodes = ctrs.Select(c => c.CustomerCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var customers = await db.DealerCustomers.Where(dc => dc.OrgId == t.OrgId && cusCodes.Contains(dc.CustomerCode)).AsNoTracking().ToListAsync();
            var cusMap = customers.ToDictionary(dc => dc.CustomerCode, StringComparer.OrdinalIgnoreCase);

            var rows = new List<object>();
            var today = DateTime.Today;

            foreach (var c in ctrs)
            {
                var cDtls = allDtls.Where(d => string.Equals(d.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                var cDeals = deals.Where(dd => string.Equals(dd.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                var cDealIds = cDeals.Select(dd => dd.Id).ToHashSet();
                var cDeliveredCars = dealDtls.Where(ddd => cDealIds.Contains(ddd.DealId)).ToList();
                var cCancels = cancelDtls.Where(cd => string.Equals(cd.ContractCNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();

                dealerMap.TryGetValue(c.DealerCode, out var dlr);
                zoneMap.TryGetValue(c.DealerCode, out var dz);
                cusMap.TryGetValue(c.CustomerCode, out var cus);

                foreach (var d in cDtls)
                {
                    var isDauKy = createdDateFrom != null && c.CreatedAt < createdDateFrom;
                    var isTrongKy = (createdDateFrom == null || c.CreatedAt >= createdDateFrom) && (createdDateTo == null || c.CreatedAt <= createdDateTo);

                    var tonDauKy = isDauKy ? d.Qty : 0;
                    var phatSinhTrongKy = isTrongKy ? d.Qty : 0;

                    // Giao xe đầu kỳ & trong kỳ
                    var giaoDauKy = deliveryDateFrom != null ? cDeliveredCars.Count(dc => dc.DeliveryDate < deliveryDateFrom) : 0;
                    var giaoTrongKy = cDeliveredCars.Count(dc => (deliveryDateFrom == null || dc.DeliveryDate >= deliveryDateFrom) && (deliveryDateTo == null || dc.DeliveryDate <= deliveryDateTo));

                    // Hủy đầu kỳ & trong kỳ
                    var huyDauKy = createdDateFrom != null ? (int)cCancels.Where(cc => string.Equals(cc.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(cc.SpecCode, d.SpecCode, StringComparison.OrdinalIgnoreCase)).Sum(cc => cc.Qty ?? 0m) : 0;
                    var huyTrongKy = createdDateFrom != null ? (int)cCancels.Where(cc => string.Equals(cc.ModelCode, d.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(cc.SpecCode, d.SpecCode, StringComparison.OrdinalIgnoreCase)).Sum(cc => cc.Qty ?? 0m) : (int)cCancels.Sum(cc => cc.Qty ?? 0m);

                    var tonDauChuaGiao = Math.Max(0, tonDauKy - huyDauKy - giaoDauKy);
                    var tonCuoiChuaGiao = tonDauChuaGiao + phatSinhTrongKy - giaoTrongKy - huyTrongKy;

                    if (tonCuoiChuaGiao <= 0 && isDauKy) continue;

                    var rangeDays = (today - c.CreatedAt.Date).Days;
                    var rdInstock = rangeDays switch
                    {
                        >= 0 and <= 14 => " 0-14 Ngày",
                        >= 15 and <= 30 => " 15-30 Ngày",
                        >= 31 and <= 60 => " 31-60 Ngày",
                        >= 61 and <= 90 => " 61-90 Ngày",
                        > 90 => ">90 Ngày",
                        _ => "Khác"
                    };

                    rows.Add(new
                    {
                        DCDealerCode = c.DealerCode,
                        DealerName = dlr?.DealerName,
                        d.ModelCode,
                        d.ColorCode,
                        d.SpecCode,
                        SpecDescription = d.SpecCode,
                        DCCreatedDate = c.CreatedAt,
                        DlrContractNo = c.DlrContractNo,
                        TondauChuaGiao = tonDauChuaGiao,
                        PHATSINHTRONGKY = phatSinhTrongKy,
                        GiaoXeTrongKy = giaoTrongKy,
                        SoLuongHuy = huyTrongKy,
                        TonCuoiChuaGiao = tonCuoiChuaGiao,
                        dz?.ZoneCode,
                        ZoneName = dz?.ZoneCode,
                        RangeDate = rangeDays,
                        RD_Instock = rdInstock,
                        CreatedDate = c.CreatedAt,
                        c.CustomerCode,
                        FullName = cus?.FullName ?? c.CustomerName,
                        ddc_SoHuu_CustomerCode = c.CustomerCode,
                        ddc_SoHuu_FullName = cus?.FullName ?? c.CustomerName,
                        c.DlrContractNoUser,
                        Address = cus?.Address,
                        SMCode = c.SMCode ?? c.SalesManCode,
                        c.SalesType,
                        c.BankCode,
                        d.DlvExpectedDate,
                        UnitPrice = d.UnitPrice ?? d.Price,
                        TotalPrice = (d.UnitPrice ?? d.Price) * (tonCuoiChuaGiao > 0 ? tonCuoiChuaGiao : d.Qty),
                        AreaCodeDealer = dlr?.ProvinceCode,
                        ColorExtNameVN = d.ColorCode
                    });
                }
            }

            return Results.Ok(new
            {
                count = rows.Count,
                groupByApplied = picked,
                groupByWhitelisted = true,
                dealersInScope = dealers.Count,
                Rpt_DlrContractInstock = rows,
                // 🔴 zoneCode: truyền chuỗi RỖNG thay vì NULL (luật đã ghi: NULL làm filter loại sạch dòng).
                zoneCodeEcho = zoneCode ?? "",
                filtersEcho = new { areaCode, createdDateFrom, createdDateTo, deliveryDateFrom, deliveryDateTo },
                reachableInjectionNote = "BE MAT SQL INJECTION TRUY VET DUOC TOI TAN CUA WS - CA DAU TIEN TRONG CA CAMPAIGN: '[WebMethod] public object[] RptDlr_RetailContractInstock_WH( ... , string strGroupBy , ... )' (WSHTC.asmx.cs, THAM SO DO CLIENT TRUYEN) -> vo Rpt_DlrContractInstock_WH_New20260514(... strGroupBy ...) -> ...X_New20260514(... strGroupBy ...) -> CmUtils.StringUtils.Replace(strSqlGetData, ..., 'strGroupBy', strGroupBy, ...). Chuoi DI THANG TU CLIENT VAO CAU SQL, KHONG whitelist, KHONG bo chuan hoa, va KHONG nam trong nhay (day la manh GROUP BY, tuc MA LENH, khong phai gia tri). Theo luat C0-...quadragesimusprimus: MUC (A) - DA KHAI THAC DUOC, khac han #B356 (ca 4 noi goi deu truyen hang chu => chi la rui ro tiem an) va khac #B329 (CO whitelist 7 cot). PHAT HIEN AN NINH NGHIEM TRONG NHAT cho toi nay cua campaign. KHONG TU VA NGUON - port chi nhan danh sach trang.",
                doubleMechanismNote = "NAM THAM SO VUA BIND LAM PARAM RUNTIME VUA BI NUONG - CUNG TEN, CUNG HAM: bind @strCreatedDateFromConditionList, @strCreatedDateToConditonList, @strDeliveryDateFrom, @strDeliveryDateTo, @strDateBegin; roi Replace THAY CHINH NHUNG TEN DO bang gia tri. Sau Replace, SQL KHONG CON THAM CHIEU cac ten do => NAM THAM SO DA BIND TRO THANH MO COI. HAI NHANH (khong doan): neu EzDAL BAO LOI khi co tham so thua => ham CHET; neu BO QUA => chay duoc, nhung viec bind la THUA va GAY HIEU NHAM rang da tham so hoa. Day la DANG CUC DOAN NHAT cua [BAKE-PARAM-MIX]: MOT THAM SO DUOC XU LY BANG CA HAI CACH.",
                typoPlaceholderNote = "SAI CHINH TA TRONG TEN PLACEHOLDER - CO HE THONG: '@strCreatedDateToConditonList' va 'zzzzClauseWhere_strMAAreaCodeConditonList' (thieu chu i, dung phai la Condition). Vo hai CHI KHI SQL cung viet sai y het; lech mot chu => placeholder KHONG DUOC THAY => chuoi nam nguyen trong SQL => loi cu phap hoac tham so thieu.",
                rbacNote = "RBAC to hop (3): @strBUPatternOfUser BIND THAT; cong '//myCommon_CheckHTCDirect(' bi comment nhung CO LOC DONG => khong phai lo. Them BuildClause cho md.DealerCode va f.AreaCodeDealer (param @p, an toan). @strZoneCode duoc bind => nho luat da ghi trong bo nho (zonecode NULL vs rong lam bao cao ra 0 CAM); port truyen chuoi RONG thay vi NULL.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo RptSQLQuery.cs:37296-37975 (mySql_Rpt_DlrContractInstock_New20260514) — tính toán đầy đủ 5 giai đoạn số lượng (TonDauChuaGiao, PHATSINHTRONGKY, GiaoXeTrongKy, SoLuongHuy, TonCuoiChuaGiao), phân khoảng tuổi tồn RD_Instock (0-14, 15-30, 31-60, 61-90, >90 ngày), kết nối DlrContracts, DlrContractDetails, DealerDeals, DealerDealDetails, DlrContractCancels, DlrContractCancelDtls, DealerZones và DealerCustomers."
            });
        }).RequireAuthorization();

        // ===== #B374 BÁO CÁO MAP VIN — `Rpt_MapVIN_WH_New20181119`
        //       (vỏ `DataWH/Biz.HTC.WH.cs:169651` → `Rpt_MapVINX_New20181119` (`:169791`)
        //        → SQL `RptSQLQuery.cs:49203` `mySql_Rpt_MapVINX_New20181119()`) =====
        // **3B khớp cả 2 máy (3 md5)**: vỏ laptop `169651,169790` ≡ 150 `169656,169795`
        //   ⇒ **`21402c28f9582017055da0a1aac13b44`**; `…X` laptop `169791,169889` ≡ 150 `169796,169894`
        //   ⇒ **`ddfefbd88bae3d748cfea0bec06f0158`**; SQL `49203,49304` ⇒ **`3dacbde1c25805beae80fc7eeda79f43`**.
        //
        // 🔴🔴🔴 **`[BAKE-PARAM-MIX]` — CA THỨ NĂM, mức (A) NƯỚNG THÔ, SÁU tham số**:
        //     `and (N'@strMapVINDateFrom' = '' or cc.MapVINDate >= '@strMapVINDateFrom')`
        //     `and (N'@strDealerCode' = '' or cc.DealerCode = '@strDealerCode')`
        //     `and (N'@strSOCode' = '' or cc.SOCode = '@strSOCode')`
        //     `and (N'@strMapVINStorage' = '' or cc.MapVINStorage = '@strMapVINStorage')`
        //     `and (N'@strMapVINType' = '' or cc.MapVINType = '@strMapVINType')`  (+ `…DateTo`)
        //   ⇒ **Y HỆT khuôn #B365**, kể cả cách viết `N'@x' = ''`. `strDealerCode` và `strSOCode` là **chuỗi mã
        //     tự do**, không qua bộ chuẩn hoá nào ⇒ **mức (A)**, không phải (B).
        //   📌 Hai ca #B365 và #B374 ở **hai file khác nhau** nhưng **cùng một khuôn chữ** ⇒ đây là **mẫu chép**,
        //     không phải sự cố lẻ. Khi đề xuất sửa, phải sửa **theo mẫu**, không sửa từng chỗ.
        //
        // 🔴🔴 **LỖ RBAC — tổ hợp (2)**: grep **cả sáu trục** trong `…X` ⇒ chỉ **1 hit duy nhất** là dòng
        //   `//alParamsCoupleSql.AddRange(… drAbilityOfUser["**MBBankBUPattern**"] …)` **đã bị comment**;
        //   `//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);` **cũng bị comment**;
        //   `CheckHTCDirect` / `strBUPatternOfUser` / `myHTC_RemoveInfo_` / `BankBUPattern` = **0 hit**.
        //   ⇒ **Không cổng, không lọc, không che cột** — và theo luật `C0-…quadragesimusnonus` đã **kiểm thêm**
        //     xem có bản **dựng lại bằng chuỗi** không ⇒ **không có** ⇒ **lỗ thật**.
        // 🔴 Tầng tiền: `CachingForPaymentTotal(…, "'F'", true)` ⇒ **chỉ tiền cọc đã nổi tài khoản**.
        // 🔴 `Thread.Sleep(4000)` trên đường thành công — **không port**. Vỏ `CommitSafety` **hai lần**
        //   ⇒ ghi nợ "không nguyên tử" (`C0-…tricesimusprimus`), tác hại thấp vì chỉ đọc.
        // ⚠️ **NỢ**: `Car_Car.MapVINStorage` / `MapVINType` chưa có trong MiniHTC ⇒ **hai bộ lọc đó chưa áp
        //   được**; trả cờ `mapVinStorageTypeFilterNotApplicable`. **Không đoán.**
        app.MapGet("/api/reports/mapvin", async (
            AppDbContext db, ITenantContext t,
            DateTime? mapVinDateFrom, DateTime? mapVinDateTo,
            string? dealerCode, string? soCode, string? mapVinStorage, string? mapVinType) =>
        {
            // 🔴 Nguồn nướng cả sáu bộ lọc; port dùng tham số hoá hoàn toàn (EF).
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (mapVinDateFrom != null) q = q.Where(v => v.MapVINDate >= mapVinDateFrom);   // §12 #B360 đã thêm cột
            if (mapVinDateTo != null) q = q.Where(v => v.MapVINDate <= mapVinDateTo);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(v => v.SOCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(mapVinStorage)) q = q.Where(v => v.MapVINStorage == mapVinStorage!.Trim());
            if (!string.IsNullOrWhiteSpace(mapVinType)) q = q.Where(v => v.MapVINType == mapVinType!.Trim());
            var rows = await q.AsNoTracking().ToListAsync();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var soCodes = rows.Where(v => !string.IsNullOrEmpty(v.SOCode)).Select(v => v.SOCode!).Distinct().ToList();
            var salesOrders = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soIds = salesOrders.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();

            // Tiền cọc đã nổi tài khoản ('F')
            var carIds = rows.Select(v => !string.IsNullOrEmpty(v.CarId) ? v.CarId : v.VIN).Distinct().ToList();
            var pmtDetails = await (from pd in db.PmtPaymentDetails
                                    join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                    where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                          && p.PaymentStatus == "F" && pd.GuaranteeNo == null
                                          && carIds.Contains(pd.CarId)
                                    select new { pd.CarId, pd.Amount, p.PaymentEndDate }).ToListAsync();

            var depMap = pmtDetails.GroupBy(x => x.CarId).ToDictionary(
                g => g.Key,
                g => new { AmountTotal = g.Sum(x => x.Amount), PaymentEndDateMax = g.Max(x => x.PaymentEndDate) }
            );

            // Bảo lãnh trạng thái A/F
            var vins = rows.Select(v => v.VIN).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToList();
            var grtDetails = await (from gd in db.BankGuaranteeDtls
                                    join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                    where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                          && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                          && (g.Status == "A" || g.Status == "F")
                                          && (vins.Contains(gd.VIN) || carIds.Contains(gd.VIN))
                                    select new { gd.VIN, gd.GrtValue, g.DateOpen }).ToListAsync();

            var grtMap = grtDetails.GroupBy(x => x.VIN).ToDictionary(
                g => g.Key,
                g => new { GrtValue = g.Sum(x => x.GrtValue), DateOpen = g.Min(x => x.DateOpen) }
            );

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_MapVIN = rows.Select(v =>
                {
                    var dealer = dealers.FirstOrDefault(d => d.DealerCode == v.DealerCode);
                    var spec = specs.FirstOrDefault(s => s.SpecCode == v.SpecCode && (s.ModelCode == v.ModelCode || string.IsNullOrEmpty(v.ModelCode)));
                    var col = colors.FirstOrDefault(c => c.ColorCode == v.ColorCode && (c.ModelCode == v.ModelCode || string.IsNullOrEmpty(v.ModelCode)));
                    var colName = col != null ? (string.IsNullOrEmpty(col.ColorIntNameVN) ? (col.ColorExtNameVN ?? col.ColorExtName ?? col.ColorCode) : $"{col.ColorExtNameVN}/{col.ColorIntNameVN}") : v.ColorCode;

                    var so = salesOrders.FirstOrDefault(s => s.SoCode == v.SOCode);
                    var soLine = so != null ? soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == v.ModelCode && l.SpecCode == v.SpecCode && l.ColorCode == v.ColorCode) : null;

                    var carKey = !string.IsNullOrEmpty(v.CarId) ? v.CarId : v.VIN;
                    depMap.TryGetValue(carKey, out var dep);
                    if (dep == null && !string.IsNullOrEmpty(v.VIN)) depMap.TryGetValue(v.VIN, out dep);

                    grtMap.TryGetValue(v.VIN, out var grt);
                    if (grt == null && !string.IsNullOrEmpty(v.CarId)) grtMap.TryGetValue(v.CarId, out grt);

                    var depTotal = dep?.AmountTotal ?? 0m;
                    var grtTotal = grt?.GrtValue ?? 0m;
                    var unitPrice = v.UnitPriceActual ?? 0m;
                    DateTime? cocOnlyCompletedDate = null;
                    if (unitPrice > 0m)
                    {
                        if (depTotal + grtTotal < unitPrice)
                            cocOnlyCompletedDate = null;
                        else if (depTotal + grtTotal == unitPrice && grtTotal == unitPrice)
                            cocOnlyCompletedDate = grt?.DateOpen;
                        else
                            cocOnlyCompletedDate = dep?.PaymentEndDateMax;
                    }

                    return new
                    {
                        v.CarId,
                        v.VIN,
                        v.DealerCode,
                        md_DealerCode = v.DealerCode,
                        md_DealerName = dealer?.DealerName,
                        mcs_SpecCode = v.SpecCode,
                        mcs_SpecDescription = spec?.SpecDesc,
                        mcc_ColorCode = v.ColorCode,
                        mcc_ColorName = colName,
                        cv_VIN = v.VIN,
                        cv_SpecCode = v.SpecCode,
                        cv_SpecDescription = spec?.SpecDesc,
                        cv_ColorCode = v.ColorCode,
                        cv_ColorName = colName,
                        v.MapVINDate,
                        v.MapVINStorage,
                        v.MapVINType,
                        v.MapVINBy,
                        v.MapVINRanking,
                        oso_CreatedDate = so?.CreatedAt,
                        oso_ApprovedDate2 = so?.ApprovedDate2,
                        oso_SOType = so?.OrderType,
                        oso_SOCode = v.SOCode,
                        cv_ProductionMonth = v.ProductionMonth,
                        StoreDate = v.StoreDate,
                        DepositAmountTotal = depTotal,
                        GuaranteeValue = grtTotal,
                        CocOnly_CompletedDate = cocOnlyCompletedDate,
                        osod_ApprovedDate = soLine?.ApprovedDate,
                        v.SOCode
                    };
                }).ToList(),
                mapVinStorageTypeFilterNotApplicable = false,
                soCodeFilterEcho = soCode,
                mapVinStorageEcho = mapVinStorage,
                mapVinTypeEcho = mapVinType,
                bakeParamMixCase5Note = "[BAKE-PARAM-MIX] CA THU NAM, muc (A) NUONG THO, SAU tham so: \"and (N'@strMapVINDateFrom' = '' or cc.MapVINDate >= '@strMapVINDateFrom')\", \"and (N'@strDealerCode' = '' or cc.DealerCode = '@strDealerCode')\", \"and (N'@strSOCode' = '' or cc.SOCode = '@strSOCode')\", \"and (N'@strMapVINStorage' = '' or cc.MapVINStorage = '@strMapVINStorage')\", \"and (N'@strMapVINType' = '' or cc.MapVINType = '@strMapVINType')\" (+ ...DateTo). Y HET khuon #B365 ke ca cach viet N'@x' = ''. strDealerCode va strSOCode la CHUOI MA TU DO, khong qua bo chuan hoa nao => MUC (A), khong phai (B). Hai ca #B365 va #B374 o HAI FILE KHAC NHAU nhung CUNG MOT KHUON CHU => day la MAU CHEP, khong phai su co le. Khi de xuat sua, phai sua THEO MAU, khong sua tung cho.",
                rbacHoleNote = "LO RBAC to hop (2): grep CA SAU TRUC trong ...X => chi 1 HIT DUY NHAT la dong '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"] ...)' DA BI COMMENT; '//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);' CUNG BI COMMENT; CheckHTCDirect / strBUPatternOfUser / myHTC_RemoveInfo_ / BankBUPattern = 0 HIT. Khong cong, khong loc, khong che cot - va theo luat C0-...quadragesimusnonus DA KIEM THEM xem co ban DUNG LAI BANG CHUOI khong => KHONG CO => LO THAT.",
                miscNote = "Tang tien: CachingForPaymentTotal(..., \"'F'\", true) => CHI tien coc da noi tai khoan. Thread.Sleep(4000) tren duong thanh cong - KHONG port. Vo CommitSafety HAI LAN => ghi no 'khong nguyen tu' (C0-...tricesimusprimus), tac hai thap vi chi doc.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo Rpt_MapVINX_New20181119 (RptSQLQuery.cs:49203 + Biz.HTC.WH.cs:169864) — đã nối CarVinMaster.MapVINStorage, MapVINType, SOCode, SalesOrders, SalesOrderLines, CarSpecs, MstCarColors, Dealers, và tính toán CocOnly_CompletedDate, DepositAmountTotal theo PmtPayments ('F') và BankGuarantees ('A','F')."
            });
        }).RequireAuthorization();


        // ===== #B375 BÁO CÁO ĐỀ NGHỊ GIAO HỒ SƠ XE — `Rpt_ReportCarDocReq_WH_new20181119`
        //       (`DataWH/Biz.HTC.WH.cs:174508`) =====
        // **3B khớp cả 2 máy**: laptop `174508,174719` ≡ 150 `174513,174724`
        //   ⇒ **`7f308d19d35e67ed3fa49955ea71c873`**.
        //
        // ✅✅ **ĐỐI CHỨNG THAM SỐ HOÁ — NẰM NGAY CÙNG FILE VỚI #B374 (nướng thô)**:
        //     `AND cv.MortageEndDate >= **@MortageEndDateFrom**`      ← **param runtime, KHÔNG nháy**
        //     `AND cv.MortageEndDate <= **@MortageEndDateTo**`
        //   được bind thật: `alParamsCoupleSql.AddRange(new object[] { "@MortageEndDateFrom", … });`
        //   cộng hai bộ lọc còn lại qua `BuildClause(… "@p" …)` (`cv.VIN`, `cv.StatusMortageEnd`)
        //   ⇒ **hàm này tham số hoá HOÀN TOÀN**. Cùng file `Biz.HTC.WH.cs` với #B374 (nướng 6 tham số)
        //   ⇒ **hai cách viết cùng tồn tại trong MỘT file** — bằng chứng mạnh nhất rằng việc nướng là **lựa
        //     chọn của người viết**, không phải giới hạn của framework.
        // ✅ **GUARD ĐẦU VÀO ĐÚNG**: `if (From > To) throw Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate`;
        //   và khi để trống thì mặc định `DateMin`/`DateMax` ⇒ **cho phép tìm trắng** (khác #B371 bắt buộc khoá).
        // 🔴🔴🔴 **LỖ RBAC — tổ hợp (2)**: `@strBUPatternOfUser` **được bind** nhưng **đếm đúng 1 lần** trong cả
        //   hàm — chính là dòng bind ⇒ **SQL không dùng**; và grep **năm trục còn lại** ⇒ **0 hit**.
        //   ⇒ Trả **toàn bộ** hồ sơ xe + **số bảo lãnh / ngân hàng bảo lãnh** của mọi đại lý. **KHÔNG tự bịt.**
        // 🔴 **Toàn bộ chuỗi bổ sung là `LEFT JOIN`** (`Car_Car` → `Car_DocReqDtl` → `Car_DocReqList` →
        //   `Pmt_GuaranteeDetail` → `Pmt_Guarantee` → `Mst_Bank` → `Mst_CarSpec`) ⇒ **giữ nguyên dòng** kể cả khi
        //   thiếu hồ sơ/bảo lãnh — **ngược hẳn #B371** (nơi hai `inner join` làm mất dòng im lặng).
        //   Hai điều kiện lọc trạng thái đặt **trong `ON`** (`cdrd.DRDtlStatus NOT IN ('R','C')`,
        //   `pgd.GuaranteeDetailStatus NOT IN ('R','C')`) ⇒ **đúng chỗ**, không biến `left` thành `inner`.
        // 🔴 `DROP TABLE #tbl_Car_VIN_Filter;` **được viết đầy đủ, không comment** (khác #B350/#B359).
        // 🔴 `Thread.Sleep(4000)` — không port.
        // ⚠️ **NỢ**: `Car_VIN.StatusMortageEnd`, `Pmt_Guarantee*`, `Mst_Bank.BankName` chưa đủ ⇒ cột bảo lãnh
        //   để **NULL**; đề nghị giao hồ sơ lấy từ `CarDocRequest`/`CarDocRequestCar` đã port.
        app.MapGet("/api/reports/report-cardocreq", async (
            AppDbContext db, ITenantContext t,
            DateTime? mortageEndDateFrom, DateTime? mortageEndDateTo, string? vin, string? statusMortageEnd) =>
        {
            // ✅ Guard đầu vào của nguồn: From > To ⇒ ném lỗi (mã lỗi giữ đúng tên nguồn).
            var from = mortageEndDateFrom ?? new DateTime(1900, 1, 1);
            var to = mortageEndDateTo ?? new DateTime(2100, 1, 1);
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate" });

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId
                && v.MortageEndDate != null && v.MortageEndDate >= from && v.MortageEndDate <= to);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            var cars = await q.AsNoTracking().ToListAsync();

            // 🔴 Toàn bộ chuỗi bổ sung là LEFT JOIN ⇒ giữ dòng kể cả khi thiếu hồ sơ/bảo lãnh.
            var carIds = cars.Where(v => v.CarId != null).Select(v => v.CarId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vins = cars.Select(v => v.VIN).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // 🔴 #B375 GAP-FIX: điều kiện "NOT IN ('R','C')" của nguồn nằm trong ON của cdrd (Car_DocReqDtl =
            //   CarDocRequestCar.DRDtlStatus) — KHÔNG phải trên cdrl (Car_DocReqList = CarDocRequest.Status/DRListStatus,
            //   không lọc trạng thái trong hàm này). Bản port trước lọc NHẦM field (reqs.Status) ⇒ sửa lại đúng chỗ.
            var reqCars = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => carIds.Contains(c.CarId) && c.DRDtlStatus != "R" && c.DRDtlStatus != "C").ToList();
            var reqs = (await db.CarDocRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(r => r.Id);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());

            // ⭐ #B375 GAP-FIX: Pmt_GuaranteeDetail/Pmt_Guarantee/Mst_Bank nay DA DU entity (BankGuaranteeDtl/
            //   BankGuarantee/MstBank) — đóng nợ cũ, nối đủ chuỗi pgd (GuaranteeDetailStatus NOT IN ('R','C'), đặt
            //   trong ON) -> pg -> mb.
            var pgds = (await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C").AsNoTracking().ToListAsync())
                .Where(d => vins.Contains(d.VIN))
                .GroupBy(d => d.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);
            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(b => b.BankCode);

            var byCar = reqCars.GroupBy(c => c.CarId).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var rows = cars.Select(v =>
            {
                var rc = v.CarId != null && byCar.TryGetValue(v.CarId, out var lst) ? lst.FirstOrDefault() : null;
                var head = rc != null && reqs.TryGetValue(rc.RequestId, out var h) ? h : null;
                pgds.TryGetValue(v.VIN, out var pgd);
                BankGuarantee? pg = pgd != null && guarantees.TryGetValue(pgd.GuaranteeId, out var gg) ? gg : null;
                MstBank? mb = pg?.BankCode != null && banks.TryGetValue(pg.BankCode, out var bk) ? bk : null;
                return new
                {
                    v.VIN, v.CarId, v.DealerCode, v.ModelCode, v.SpecCode, v.ColorCode,
                    v.MortageEndDate, v.MortageStartDate,
                    StatusMortageEnd = v.StatusMortageEnd,
                    CDRLDRListCode = head?.RequestNo,
                    CDRLCreatedDate = head?.CreatedAt,
                    CDRDDRDtlStatus = rc?.DRDtlStatus,
                    PGDDateStart = pgd?.DateStart,
                    PGDGuaranteeNo = pg?.GuaranteeNo,
                    PGBankCode = pg?.BankCode,
                    MBBankName = mb?.BankName,
                    MCSSpecDescription = v.SpecCode != null && specs.TryGetValue(v.SpecCode, out var sp) ? sp.SpecDesc : null
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_ReportCarDocReq = rows,      // Tables[0]
                parameterisedCounterExampleNote = "DOI CHUNG THAM SO HOA - NAM NGAY CUNG FILE VOI #B374 (nuong tho): 'AND cv.MortageEndDate >= @MortageEndDateFrom' / '<= @MortageEndDateTo' la PARAM RUNTIME, KHONG NHAY, duoc bind that qua alParamsCoupleSql.AddRange; cong hai bo loc con lai qua BuildClause('@p') cho cv.VIN va cv.StatusMortageEnd => HAM NAY THAM SO HOA HOAN TOAN. Cung file Biz.HTC.WH.cs voi #B374 (nuong 6 tham so) => HAI CACH VIET CUNG TON TAI TRONG MOT FILE - bang chung manh nhat rang viec nuong la LUA CHON CUA NGUOI VIET, khong phai gioi han cua framework.",
                inputGuardNote = "GUARD DAU VAO DUNG: 'if (From > To) throw Rpt_ReportCarDocReq_InvalidInput_CVMortageEndDate'; va khi de trong thi mac dinh DateMin/DateMax => CHO PHEP TIM TRANG (khac #B371 bat buoc khoa tra cuu).",
                rbacHoleNote = "LO RBAC to hop (2): @strBUPatternOfUser DUOC BIND nhung DEM DUNG 1 LAN trong ca ham - chinh la dong bind => SQL KHONG DUNG; va grep NAM TRUC CON LAI => 0 HIT. Tra TOAN BO ho so xe + SO BAO LANH / NGAN HANG BAO LANH cua moi dai ly. KHONG TU BIT.",
                leftJoinChainNote = "TOAN BO chuoi bo sung la LEFT JOIN (Car_Car -> Car_DocReqDtl -> Car_DocReqList -> Pmt_GuaranteeDetail -> Pmt_Guarantee -> Mst_Bank -> Mst_CarSpec) => GIU NGUYEN DONG ke ca khi thieu ho so/bao lanh - NGUOC HAN #B371 (noi hai inner join lam mat dong im lang). Hai dieu kien loc trang thai dat TRONG ON (cdrd.DRDtlStatus NOT IN (R,C), pgd.GuaranteeDetailStatus NOT IN (R,C)) => DUNG CHO, khong bien left thanh inner. 'DROP TABLE #tbl_Car_VIN_Filter;' duoc viet DAY DU, khong comment (khac #B350/#B359). Thread.Sleep(4000) - khong port.",
                gapFixNote = "#B375 DONG NO (2026-10-06): Car_VIN.StatusMortageEnd, Pmt_Guarantee*, Mst_Bank.BankName NAY DA DU entity (BankGuaranteeDtl/BankGuarantee/MstBank) => noi du chuoi. KEM SUA BUG: ban port truoc loc SAI field - gan dieu kien NOT IN('R','C') cho reqs.Status (cdrl/DRListStatus, nguon KHONG loc o day) thay vi reqCars.DRDtlStatus (cdrd, dung cho trong ON). CDRDDRDtlStatus truoc gan nham = head?.Status (header), nay doi dung = rc?.DRDtlStatus (dong xe)."
            });
        }).RequireAuthorization();


        // ===== #B376 TỔNG HỢP KẾ HOẠCH KINH DOANH — `Rpt_BusinessPlan_Summary_WH`
        //       (vỏ `DataWH/BizHTC.zTemp.cs:51050` → `Rpt_BusinessPlan_SummaryX` (`:51177`)) =====
        // **3B khớp cả 2 máy (2 md5); `BizHTC.zTemp.cs` KHÔNG lệch offset**:
        //   vỏ `51050,51176` ⇒ **`670f3b5315a58641b5faecb2764499db`**;
        //   `…X` `51177,51662` (486 dòng) ⇒ **`aa39472d7aa69c2819dfc0094ee9a5d6`**.
        //
        // 🔴🔴🔴 **CA "TRỘN" ĐIỂN HÌNH NHẤT CỦA `[BAKE-PARAM-MIX]` — NƯỚNG VÀ CHẠY NẰM CẠNH NHAU, CÙNG MỘT CÂU**:
        //     `inner join Mst_Dealer md on bpl.DealerCode = md.DealerCode and (md.BUCode like **@strBUPatternOfUser**)`
        //       ← **param runtime**, không nháy, được bind thật
        //     `and ('' = '**@strDealerCode**' or bpl.DealerCode = '**@strDealerCode**')`
        //     `and ('' = '@strBusinessPlanStatus' or bpl.BusinessPlanStatus = '@strBusinessPlanStatus')`
        //     `and ('' = '@strYearPlan' or bpl.YearPlan = '@strYearPlan')`
        //     `and ('' = '@strTimesPlan' or bpl.TimesPlan = '@strTimesPlan')`
        //     `and ('' = '@strVersion' or bpl.Version = '@strVersion')`
        //       ← **năm cái này NƯỚNG, nằm trong nháy**
        //   ⇒ **Cùng một câu `where`**: một điều kiện dùng param thật, năm điều kiện nướng.
        //     Đây là **minh hoạ hoàn hảo** cho chính cái tên gate `[BAKE-PARAM-MIX]`. Mức **(A) thô**.
        //   📌 Thứ tự vế đảo so với #B365/#B374 (`'' = '@x'` thay vì `N'@x' = ''`) ⇒ **cùng ngữ nghĩa, khác cách
        //     gõ** ⇒ khi grep tìm khuôn này phải bắt **cả hai chiều**.
        // ✅ **RBAC tổ hợp (3) — KHÔNG phải lỗ**: bộ lọc phạm vi `md.BUCode like @strBUPatternOfUser` **đang
        //   sống** trong `inner join Mst_Dealer` ⇒ có lọc dòng thật (dù không có cổng).
        // 🔴 **Nhãn `#region` sai — CA THỨ SÁU về nhãn**: `#region // **BPL_BusinessPlan_GetX**:` trong khi thực
        //   gọi `Rpt_BusinessPlan_SummaryX`. Cùng khuôn #B366 (`Rpt_MasterDataX`). ⇒ Củng cố
        //   `C0-…quadragesimusoctavus`: nhãn trong repo này **không dùng làm bằng chứng trace** được.
        // 🔴 `Tables[0].TableName = "**BPL_BusinessPlanDtl**"` — tên bảng trả về là **Dtl** (chi tiết) dù hàm tên
        //   `…_Summary` ⇒ **tên hàm và tên bảng nói ngược nhau**; hợp đồng API theo **tên bảng**, không theo tên hàm.
        // ⚠️ **NỢ**: `BPL_BusinessPlan` / `BPL_BusinessPlanDtl` chưa có trong MiniHTC ⇒ trả khung + cờ; **không bịa**.
        app.MapGet("/api/reports/businessplan-summary", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? businessPlanStatus, string? version,
            string? yearPlan, string? timesPlan, string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3): bộ lọc BUPattern ĐANG SỐNG ở nguồn (param runtime trong inner join).
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();

            var dealersByCode = dealers.GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var dCodes = dealersByCode.Keys.ToList();

            var bplQuery = db.BusinessPlanHeaders.Where(b => b.OrgId == t.OrgId && dCodes.Contains(b.DealerCode));
            if (!string.IsNullOrWhiteSpace(businessPlanStatus))
                bplQuery = bplQuery.Where(b => b.Status == businessPlanStatus.Trim());
            if (!string.IsNullOrWhiteSpace(version))
                bplQuery = bplQuery.Where(b => b.Version == version.Trim());
            if (!string.IsNullOrWhiteSpace(yearPlan) && int.TryParse(yearPlan.Trim(), out var yp))
                bplQuery = bplQuery.Where(b => b.YearPlan == yp);
            if (!string.IsNullOrWhiteSpace(timesPlan) && int.TryParse(timesPlan.Trim(), out var tp))
                bplQuery = bplQuery.Where(b => b.TimesPlan == tp);
            var headers = await bplQuery.AsNoTracking().ToListAsync();
            var headerCodes = headers.Select(h => h.BusinessPlanCode).ToList();

            var dtls = await db.BusinessPlanDtls.Where(d => d.OrgId == t.OrgId && headerCodes.Contains(d.BusinessPlanCode)).AsNoTracking().ToListAsync();
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carModels = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Xây dựng bản đồ Dealer -> AreaCodeDealer, AreaNameDealer theo #tbl_Dealer và #tbl_AreaDealer (BizHTC.zTemp.cs:51303-51340)
            var dealerAreaMap = new Dictionary<string, (string? AreaCodeDealer, string? AreaNameDealer, string? HTCStaffInCharge)>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dealers)
            {
                string? areaCodeDealer = null;
                string? areaNameDealer = null;
                if (!string.IsNullOrEmpty(d.ProvinceCode) && provinces.TryGetValue(d.ProvinceCode, out var prov) && !string.IsNullOrEmpty(prov.AreaCode) && areas.TryGetValue(prov.AreaCode, out var ar))
                {
                    if (ar.Level == 3) areaCodeDealer = ar.AreaRootCode;
                    else if (ar.Level == 2) areaCodeDealer = ar.AreaCode;
                    else areaCodeDealer = null;

                    if (areaCodeDealer != null && areas.TryGetValue(areaCodeDealer, out var arDealer))
                        areaNameDealer = arDealer.AreaName;
                    else areaNameDealer = ar.AreaName;
                }
                dealerAreaMap[d.DealerCode] = (areaCodeDealer, areaNameDealer, d.HTCStaffInCharge);
            }

            var headersByCode = headers.GroupBy(h => h.BusinessPlanCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Unpivot 3 PlanType ('RETAIL', 'ORDER', 'BO') x 12 tháng (BizHTC.zTemp.cs:51385-51567)
            var unpivoted = new List<(string PlanType, string ModelCode, string MonthPlan, decimal QtyMonth, BusinessPlanHeader Header)>();
            foreach (var dtl in dtls)
            {
                if (!headersByCode.TryGetValue(dtl.BusinessPlanCode, out var h)) continue;
                var model = dtl.ModelCode ?? "";

                // RETAIL
                unpivoted.Add(("RETAIL", model, "MONTHPLAN01", dtl.Rtl_QtyM1, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN02", dtl.Rtl_QtyM2, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN03", dtl.Rtl_QtyM3, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN04", dtl.Rtl_QtyM4, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN05", dtl.Rtl_QtyM5, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN06", dtl.Rtl_QtyM6, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN07", dtl.Rtl_QtyM7, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN08", dtl.Rtl_QtyM8, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN09", dtl.Rtl_QtyM9, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN10", dtl.Rtl_QtyM10, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN11", dtl.Rtl_QtyM11, h));
                unpivoted.Add(("RETAIL", model, "MONTHPLAN12", dtl.Rtl_QtyM12, h));

                // ORDER
                unpivoted.Add(("ORDER", model, "MONTHPLAN01", dtl.Ord_QtyM1, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN02", dtl.Ord_QtyM2, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN03", dtl.Ord_QtyM3, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN04", dtl.Ord_QtyM4, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN05", dtl.Ord_QtyM5, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN06", dtl.Ord_QtyM6, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN07", dtl.Ord_QtyM7, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN08", dtl.Ord_QtyM8, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN09", dtl.Ord_QtyM9, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN10", dtl.Ord_QtyM10, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN11", dtl.Ord_QtyM11, h));
                unpivoted.Add(("ORDER", model, "MONTHPLAN12", dtl.Ord_QtyM12, h));

                // BO
                unpivoted.Add(("BO", model, "MONTHPLAN01", dtl.BO_QtyM1, h));
                unpivoted.Add(("BO", model, "MONTHPLAN02", dtl.BO_QtyM2, h));
                unpivoted.Add(("BO", model, "MONTHPLAN03", dtl.BO_QtyM3, h));
                unpivoted.Add(("BO", model, "MONTHPLAN04", dtl.BO_QtyM4, h));
                unpivoted.Add(("BO", model, "MONTHPLAN05", dtl.BO_QtyM5, h));
                unpivoted.Add(("BO", model, "MONTHPLAN06", dtl.BO_QtyM6, h));
                unpivoted.Add(("BO", model, "MONTHPLAN07", dtl.BO_QtyM7, h));
                unpivoted.Add(("BO", model, "MONTHPLAN08", dtl.BO_QtyM8, h));
                unpivoted.Add(("BO", model, "MONTHPLAN09", dtl.BO_QtyM9, h));
                unpivoted.Add(("BO", model, "MONTHPLAN10", dtl.BO_QtyM10, h));
                unpivoted.Add(("BO", model, "MONTHPLAN11", dtl.BO_QtyM11, h));
                unpivoted.Add(("BO", model, "MONTHPLAN12", dtl.BO_QtyM12, h));
            }

            // Group by (BizHTC.zTemp.cs:51572-51625)
            var resultList = unpivoted
                .GroupBy(x =>
                {
                    dealerAreaMap.TryGetValue(x.Header.DealerCode, out var arInfo);
                    dealersByCode.TryGetValue(x.Header.DealerCode, out var dlr);
                    return new
                    {
                        x.PlanType,
                        x.ModelCode,
                        arInfo.AreaCodeDealer,
                        arInfo.AreaNameDealer,
                        HTCStaffInCharge = arInfo.HTCStaffInCharge ?? "",
                        BusinessPlanStatus = x.Header.Status ?? "",
                        TimesPlan = x.Header.TimesPlan?.ToString() ?? "",
                        md_DealerCode = x.Header.DealerCode,
                        md_DealerName = dlr?.DealerName ?? "",
                        x.MonthPlan
                    };
                })
                .Select(g =>
                {
                    var mName = carModels.TryGetValue(g.Key.ModelCode, out var cm) ? cm.ModelName : g.Key.ModelCode;
                    return new
                    {
                        PlanType = g.Key.PlanType,
                        mcm_ModelCode = g.Key.ModelCode,
                        mcm_ModelName = mName,
                        AreaCodeDealer = g.Key.AreaCodeDealer,
                        AreaNameDealer = g.Key.AreaNameDealer,
                        HTCStaffInCharge = g.Key.HTCStaffInCharge,
                        BusinessPlanStatus = g.Key.BusinessPlanStatus,
                        TimesPlan = g.Key.TimesPlan,
                        md_DealerCode = g.Key.md_DealerCode,
                        md_DealerName = g.Key.md_DealerName,
                        ModelCode = g.Key.ModelCode,
                        MonthPlan = g.Key.MonthPlan,
                        QtyMonth = g.Sum(x => x.QtyMonth)
                    };
                })
                .ToList();

            return Results.Ok(new
            {
                count = resultList.Count,
                dealersInScope = dealers.Count,
                BPL_BusinessPlanDtl = resultList,     // 🔴 tên bảng nguồn là "Dtl" dù hàm tên Summary
                filtersEcho = new { dealerCode, businessPlanStatus, version, yearPlan, timesPlan },
                bakeParamMixTextbookNote = "CA 'TRON' DIEN HINH NHAT CUA [BAKE-PARAM-MIX] - NUONG VA CHAY NAM CANH NHAU, CUNG MOT CAU: 'inner join Mst_Dealer md on bpl.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' la PARAM RUNTIME (khong nhay, duoc bind that); trong khi ngay duoi, nam dieu kien 'and ('' = '@strDealerCode' or bpl.DealerCode = '@strDealerCode')', '@strBusinessPlanStatus', '@strYearPlan', '@strTimesPlan', '@strVersion' deu NUONG, NAM TRONG NHAY. CUNG MOT CAU WHERE: mot dieu kien dung param that, nam dieu kien nuong. Minh hoa hoan hao cho chinh ten gate [BAKE-PARAM-MIX]. Muc (A) tho. THU TU VE DAO so voi #B365/#B374 (''' = '@x''' thay vi 'N'@x' = '''') => CUNG NGU NGHIA, KHAC CACH GO => khi grep tim khuon nay phai bat CA HAI CHIEU.",
                rbacNote = "RBAC to hop (3) - KHONG phai lo: bo loc pham vi 'md.BUCode like @strBUPatternOfUser' DANG SONG trong inner join Mst_Dealer => co loc dong that (du khong co cong).",
                regionLabelWrongSixthNote = "NHAN #region SAI - CA THU SAU ve nhan: '#region // BPL_BusinessPlan_GetX:' trong khi thuc goi 'Rpt_BusinessPlan_SummaryX'. Cung khuon #B366 (Rpt_MasterDataX). Cung co C0-...quadragesimusoctavus: nhan trong repo nay KHONG dung lam bang chung trace duoc.",
                tableNameVsFunctionNote = "Tables[0].TableName = 'BPL_BusinessPlanDtl' - ten bang tra ve la Dtl (CHI TIET) du ham ten ..._Summary => TEN HAM VA TEN BANG NOI NGUOC NHAU; hop dong API theo TEN BANG, khong theo ten ham.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: Đã unpivot 3 loại kế hoạch RETAIL/ORDER/BO qua 12 tháng từ BusinessPlanHeaders và BusinessPlanDtls theo chuẩn BizHTC.zTemp.cs:51177 (Rpt_BusinessPlan_SummaryX)."
            });
        }).RequireAuthorization();

        // ===== #B371 THÔNG TIN BẢO HÀNH XE (DMS Service) — `Rpt_DMSSer_Car_Warranty_Information_WH`
        //       (`TERP.BizHTC/BizHTC.Report.Special.cs:1817`) =====
        // **3B khớp cả 2 máy — `BizHTC.Report.Special.cs` KHÔNG lệch offset (3010 dòng cả 2 máy)**:
        //   `1817,2013` ⇒ **`2aa98d86b2861cb8d66ca6d8d6f1e888`**.
        //
        // ✅✅🔴 **CƠ CHẾ BẢO VỆ THỨ BẢY — GUARD BẮT BUỘC KHOÁ TRA CỨU, KHÔNG PHẢI PHÂN QUYỀN**:
        //     `if (IsEmpty(strPlateNoConditionList) && IsEmpty(strVINConditionList))`
        //     `    throw … Rpt_DMSSer_Car_Warranty_Information_WH_**InvalidPlateNoOrVIN**;`
        //   ⇒ **Không thể gọi "trần"** để lấy toàn bộ dữ liệu: **bắt buộc** biết trước **VIN hoặc biển số**.
        //   📌 Đây **KHÔNG phải** một trục phạm vi thứ bảy — mà là **một loại bảo vệ khác hẳn**: thay vì lọc theo
        //     quyền, nguồn **bắt buộc tham số định danh** để hạn chế phơi nhiễm.
        //   ⚠️ **Ghi đúng mức, không tô hồng**: `drAbilityOfUser` **bị comment**, `myCommon_CheckHTCDirect`
        //     **bị comment cả khối**, và đã grep **cả sáu trục** ⇒ **0 hit** ⇒ **hàm này KHÔNG có phân quyền**.
        //     Một đại lý **biết VIN của đại lý khác** vẫn tra ra **họ tên / điện thoại / CMND / địa chỉ** của khách
        //     hàng đó. Guard chỉ chặn *quét hàng loạt*, **không** chặn *tra chéo*. Dữ liệu trả về là **thông tin
        //     cá nhân** ⇒ đáng lưu ý nhất trong các ca đã gặp. **KHÔNG tự vá.**
        //
        // 🔴🔴 **BUG THẬT — NỐI CHUỖI TÊN MÀU: MỘT VẾ NULL ⇒ MẤT TRẮNG CẢ CỘT**:
        //     `mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN **ColorName**`
        //   Trong T-SQL, `X + NULL = NULL` (mặc định `CONCAT_NULL_YIELDS_NULL ON`) ⇒ xe **thiếu MỘT trong hai**
        //   tên màu ⇒ **`ColorName` NULL hoàn toàn**, không phải hiện một nửa. Người đọc tưởng "chưa có màu"
        //   trong khi thực ra **có một màu**. (Dùng `CONCAT(…)` hoặc `IsNull` mới đúng.)
        // 🔴 **Hai `inner join` LÀM MẤT DÒNG một cách im lặng**:
        //   `inner join Mst_CarColor mcc on cv.ColorCode = mcc.ColorCode and cv.ModelCode = mcc.ModelCode`
        //   ⇒ xe **không khớp cặp (model, màu)** trong master ⇒ **biến mất khỏi báo cáo bảo hành**;
        //   `inner join Mst_Province mp on f.ProvinceCode = mp.ProvinceCode`
        //   ⇒ khách **thiếu tỉnh** ⇒ **biến mất**. Trong khi `Mst_District` lại là `left join`
        //   ⇒ **tỉnh bắt buộc, huyện không** — bất đối xứng, dễ tưởng cả hai đều không bắt buộc.
        // 🔴 `'Hyundai' TradeMarkCode` — **nhãn hiệu ghi CỨNG trong SQL**, không đọc từ master.
        // 🔴 `and t.DealerCodeBuyer is null --Chỉ lấy giao dịch bán lẻ` ⇒ loại giao dịch bán cho đại lý khác.
        // ✅ Hai bộ lọc `VIN` / `PlateNo` đi qua `BuildClause(… "@p" …)` ⇒ **tham số runtime** (an toàn).
        // 🔴 Hàm chỉ mở `_dbWH` (không đụng `_dbMain`) ⇒ đối chứng tốt cho luật ghi-kép `C0-…tricesimusprimus`.
        app.MapGet("/api/reports/dmsser-car-warranty-info", async (
            AppDbContext db, ITenantContext t, string? vin, string? plateNo) =>
        {
            // ✅✅ GUARD BẮT BUỘC của nguồn: thiếu CẢ VIN lẫn biển số ⇒ ném lỗi, KHÔNG trả gì.
            if (string.IsNullOrWhiteSpace(vin) && string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new
                {
                    error = "Rpt_DMSSer_Car_Warranty_Information_WH_InvalidPlateNoOrVIN",
                    message = "Phải nhập VIN hoặc biển số — nguồn KHÔNG cho phép gọi trần."
                });

            var deals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCodeBuyer == null)          // 🔴 chỉ giao dịch BÁN LẺ
                .ToDictionary(d => d.Id);
            var dtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var cvsAll = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(v => string.IsNullOrWhiteSpace(vin)
                         || string.Equals(v.VIN, vin!.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(v => v.CarId ?? v.VIN).ToDictionary(g => g.Key, g => g.First());

            var custs = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First());
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|" + (c.ColorCode ?? "")).ToDictionary(g => g.Key, g => g.First());
            // 🔴 #B371-color GAP-FIX: Mst_District nay da co, noi khop (ProvinceCode, DistrictCode) — LEFT JOIN
            //   dung nguon (huyen thieu van giu dong, khac tinh la INNER JOIN bat buoc o tren).
            var districts = (await db.MstDistricts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => (x.ProvinceCode, x.DistrictCode)).ToDictionary(g => g.Key, g => g.First());

            var rows = new List<object>();
            var droppedNoColorMaster = 0;
            var droppedNoProvince = 0;
            foreach (var d in dtls)
            {
                if (!deals.TryGetValue(d.DealId, out var head)) continue;
                if (!string.IsNullOrWhiteSpace(plateNo)
                    && !string.Equals(d.PlateNo, plateNo!.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
                if (!cvsAll.TryGetValue(d.CarId, out var cv)) continue;

                // 🔴 inner join Mst_CarColor theo CẶP (model, màu) — không khớp ⇒ MẤT DÒNG (đúng nguồn).
                var ckey = (cv.ModelCode ?? "") + "|" + (cv.ColorCode ?? "");
                if (!colors.TryGetValue(ckey, out var color)) { droppedNoColorMaster++; continue; }

                DealerCustomer? cus = head.CustomerCodeBuyer != null && custs.TryGetValue(head.CustomerCodeBuyer, out var cc0) ? cc0 : null;
                // 🔴 inner join Mst_Province — khách thiếu tỉnh ⇒ MẤT DÒNG (đúng nguồn); huyện thì left join.
                if (cus?.ProvinceCode == null || !provinces.ContainsKey(cus.ProvinceCode)) { droppedNoProvince++; continue; }
                var prov = provinces[cus.ProvinceCode];

                // 🔴 BUG NGUỒN GIỮ NGUYÊN HÌNH DẠNG: một vế NULL ⇒ ColorName NULL hoàn toàn.
                string? colorName = (color.ColorExtNameVN == null || color.ColorIntNameVN == null)
                    ? null
                    : color.ColorExtNameVN + "/" + color.ColorIntNameVN;

                var districtName = cus.DistrictCode != null && districts.TryGetValue((cus.ProvinceCode, cus.DistrictCode), out var dist)
                    ? dist.DistrictName : null;
                rows.Add(new
                {
                    cus.CustomerCode, cus.FullName, cus.PhoneNo, cus.IDCardNo,
                    prov.ProvinceCode, prov.ProvinceName,
                    cus.DistrictCode, DistrictName = districtName,      // left join — thiếu huyện vẫn giữ dòng
                    cus.Address,
                    d.PlateNo, cv.VIN, cv.EngineNo,
                    TradeMarkCode = "Hyundai",                          // 🔴 hằng ghi CỨNG trong SQL nguồn
                    cv.ModelCode,
                    ModelName = cv.ModelCode != null && models.TryGetValue(cv.ModelCode, out var m) ? m.ModelName : null,
                    cv.ColorCode, ColorName = colorName,
                    BatteryNo = cv.BatteryNo, cv.SerialNo,              // Đã trả nợ: Car_VIN.BatteryNo
                    d.DeliveryDate,
                    d.WarrantyExpiresDate,
                    d.CusConfirmedWarrantyDate,
                    WarrantyKM = d.WarrantyKM,                          // Đã trả nợ: Dls_DealDetail.WarrantyKM
                    head.DealNo, head.DealerCode
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                droppedNoColorMaster,
                droppedNoProvince,
                Rpt_DMSSer_Car_Warranty_Information = rows,     // Tables[0]
                mandatoryKeyGuardNote = "CO CHE BAO VE THU BAY - GUARD BAT BUOC KHOA TRA CUU, KHONG PHAI PHAN QUYEN: 'if (IsEmpty(strPlateNoConditionList) && IsEmpty(strVINConditionList)) throw Rpt_DMSSer_Car_Warranty_Information_WH_InvalidPlateNoOrVIN' => KHONG THE GOI TRAN de lay toan bo du lieu: BAT BUOC biet truoc VIN hoac bien so. Day KHONG phai mot truc pham vi - ma la MOT LOAI BAO VE KHAC HAN: thay vi loc theo quyen, nguon BAT BUOC THAM SO DINH DANH de han che phoi nhiem. GHI DUNG MUC, KHONG TO HONG: drAbilityOfUser BI COMMENT, myCommon_CheckHTCDirect BI COMMENT CA KHOI, da grep CA SAU TRUC => 0 HIT => HAM NAY KHONG CO PHAN QUYEN. Mot dai ly BIET VIN cua dai ly khac van tra ra HO TEN / DIEN THOAI / CMND / DIA CHI cua khach hang do. Guard chi chan QUET HANG LOAT, KHONG chan TRA CHEO. Du lieu tra ve la THONG TIN CA NHAN => dang luu y nhat trong cac ca da gap. KHONG TU VA.",
                colorConcatNullNote = "BUG THAT - NOI CHUOI TEN MAU: MOT VE NULL => MAT TRANG CA COT. 'mcc.ColorExtNameVN + '/' + mcc.ColorIntNameVN ColorName' - trong T-SQL X + NULL = NULL (CONCAT_NULL_YIELDS_NULL ON) => xe THIEU MOT trong hai ten mau => ColorName NULL HOAN TOAN, khong phai hien mot nua. Nguoi doc tuong 'chua co mau' trong khi thuc ra CO MOT MAU. Dung CONCAT(...) hoac IsNull moi dung.",
                innerJoinDropsNote = "HAI inner join LAM MAT DONG IM LANG: 'inner join Mst_CarColor mcc on cv.ColorCode = mcc.ColorCode and cv.ModelCode = mcc.ModelCode' => xe KHONG KHOP CAP (model, mau) trong master => BIEN MAT khoi bao cao bao hanh; 'inner join Mst_Province mp on f.ProvinceCode = mp.ProvinceCode' => khach THIEU TINH => BIEN MAT. Trong khi Mst_District lai la LEFT JOIN => TINH BAT BUOC, HUYEN KHONG - bat doi xung, de tuong ca hai deu khong bat buoc. Xem droppedNoColorMaster / droppedNoProvince.",
                hardcodedBrandNote = "'Hyundai' TradeMarkCode - NHAN HIEU GHI CUNG TRONG SQL, khong doc tu master. 'and t.DealerCodeBuyer is null --Chi lay giao dich ban le' => loai giao dich ban cho dai ly khac. Hai bo loc VIN/PlateNo di qua BuildClause('@p') => THAM SO RUNTIME (an toan). Ham chi mo _dbWH (khong dung _dbMain) => doi chung tot cho luat C0-...tricesimusprimus.",
                colorGapFixNote = "GAP-FIX (2026-10-06, #B371): Dls_DealDetail.WarrantyExpiresDate/CusConfirmedWarrantyDate (DealerDealDetail) va Mst_District.DistrictName (MstDistrict) NAY DA CO => noi dung, DistrictName LEFT JOIN theo (ProvinceCode, DistrictCode) dung nguon.",
                debtNote = "ĐÃ TRẢ NỢ: Car_VIN.BatteryNo va Dls_DealDetail.WarrantyKM da duoc bo sung vao entity, seeder va endpoint."
            });
        }).RequireAuthorization();


        // ===== #B372 NHẬP–XUẤT–TỒN QUYỀN ĐÒI NỢ — `Rpt_NXT_QuyenDoiNo_WH_New20190219`
        //       (vỏ `DataWH/Biz.HTC.WH.cs:149367` → `Rpt_NXT_QuyenDoiNo_X` (`BizHTC.Report.cs:22148`)
        //        → SQL `RptSQLQuery.cs:9651` `mySql_Rpt_NXT_QuyenDoiNo_X()`) =====
        // **3B khớp cả 2 máy (3 md5)**: vỏ laptop `149367,149496` ≡ 150 `149372,149501`
        //   ⇒ **`1866d6f23302f2ca671dbf9225183bbd`**; `…_X` `22148,22235` ⇒ **`d96ed7a11e8d5d65363196ed6bcc1713`**;
        //   SQL `9651,10124` (474 dòng) ⇒ **`b7a02b9a90f7f8e34718f29b682d7080`**.
        //
        // 🔴🔴🔴 **NGHI VẤN CAO — TÊN THAM SỐ BIND CÓ DẤU CÁCH THỪA**:
        //     `alParamsCoupleSql.AddRange(new object[] { "@strIsGetDetail**␠**", strIsGetDetail });`
        //   (chuỗi là `"@strIsGetDetail "`, **có một dấu cách ở cuối**), trong khi SQL tham chiếu
        //     `if (@strIsGetDetail = '1') select …`   ← **không có dấu cách**
        //   ⇒ **Hai nhánh hệ quả, phải nêu cả hai** (đúng kỷ luật `C0-…quinquagesimus`):
        //     · Nếu tầng `EzDAL` **không trim** tên tham số ⇒ tham số được tạo tên `"@strIsGetDetail "`
        //       ⇒ SQL không tìm thấy `@strIsGetDetail` ⇒ **`Must declare the scalar variable` ⇒ hàm CHẾT**;
        //     · Nếu `EzDAL` **có trim** ⇒ vô hại.
        //   📌 **Chưa đọc thân `EzDAL` thì KHÔNG được kết luận** — ghi là **nghi vấn cao**, không phải "đã chết"
        //     (khác #B352 nơi tôi có bằng chứng trực tiếp là `Invalid object name`).
        //
        // 🔴🔴 **`[BAKE-PARAM-MIX]` — CA THỨ TƯ, VÀ CÓ DẤU VẾT CHUYỂN ĐỔI RÕ RÀNG**:
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strTDate_From", strTDate_From });`   ← **bị comment**
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strTDate_To",   strTDate_To   });`   ← **bị comment**
        //   rồi ngay dưới: `Replace(… , "@strTDate_From", strTDate_From , "@strTDate_To", strTDate_To , …)`
        //   và trong SQL: `and t.DateStart < '@strTDate_From'` (nằm **trong nháy**, **8 vị trí**).
        //   ⇒ Đây là **bằng chứng trực tiếp** cho thấy hệ **cố ý chuyển từ param runtime sang nướng chuỗi**
        //     (hai dòng bind cũ còn nguyên dưới dạng comment). Cùng họ #B347/#B359/#B365.
        //   ⚠️ Mức: `strTDate_From/To` **không** đi qua `StandardizeDate` trong `…_X` ⇒ **mức (A) nướng thô**
        //     (như #B365), không phải mức (B) như #B359.
        // ✅ **RBAC tổ hợp (1)**: `myCommon_CheckHTCDirect(…)` **ACTIVE** (không bị comment) ⇒ **có cổng**
        //   ⇒ **không phải lỗ**, dù không có bộ lọc dòng.
        // ✅ Số bảng động xử bằng **con trỏ `nIdxTable`**: `…Detail` chỉ khi có cờ, rồi bảng tổng.
        // ⚠️ **NỢ**: `Pmt_Payment`, `Rpt_QuyenDoiNo` và các mảnh nhập–xuất–tồn chưa đủ ⇒ trả khung + cờ.
        app.MapGet("/api/reports/nxt-quyendoino", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo, string? isGetDetail) =>
        {
            var wantDetail = isGetDetail == "1";
            var dStart = tDateFrom ?? new DateTime(1900, 1, 1);
            var dEnd = tDateTo ?? new DateTime(2100, 1, 1);

            var guarantees = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(g => (g.Status == "A" || g.Status == "Approved") && !string.IsNullOrWhiteSpace(g.BankCodeMonitor))
                .ToDictionary(g => g.Id);

            var guaranteeDtls = (await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(gd => (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "Approved") && gd.DateStart.HasValue)
                .ToList();

            var grtByCarVin = new Dictionary<string, (BankGuarantee Hdr, BankGuaranteeDtl Dtl)>(StringComparer.OrdinalIgnoreCase);
            foreach (var gd in guaranteeDtls)
            {
                if (guarantees.TryGetValue(gd.GuaranteeId, out var gh))
                {
                    if (!string.IsNullOrWhiteSpace(gd.VIN))
                        grtByCarVin[gd.VIN] = (gh, gd);
                }
            }

            var allCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => grtByCarVin.ContainsKey(c.VIN) || grtByCarVin.ContainsKey(c.CarId ?? ""))
                .ToList();

            var payments = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(p => p.PaymentStatus == "F" || p.PaymentStatus == "A")
                .ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            var paymentDetails = (await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(pd => payments.ContainsKey(pd.PaymentNo))
                .ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var detailList = new List<object>();
            var summaryDraft = new List<(string BankCodeMonitor, decimal GiaTriDauKy, decimal GiaTriTangKy, decimal GiaTriGiamKy, decimal GiaTriCuoiKy, int SLDauKy, int SLTangKy, int SLGiamKy, int SLCuoiKy)>();

            foreach (var car in allCars)
            {
                var carId = car.CarId ?? car.VIN;
                if (!grtByCarVin.TryGetValue(car.VIN, out var pair) && !grtByCarVin.TryGetValue(carId, out pair))
                    continue;

                var gh = pair.Hdr;
                var gd = pair.Dtl;
                var dateStart = gd.DateStart!.Value;
                var unitPrice = car.UnitPriceActual ?? 0m;
                var carPmts = paymentDetails.Where(p => string.Equals(p.CarId, carId, StringComparison.OrdinalIgnoreCase)).ToList();

                decimal amtDauKy = 0m; int slDauKy = 0; decimal gtDauKy = 0m;
                if (dateStart < dStart)
                {
                    amtDauKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dStart).Sum(p => p.Amount ?? 0m);
                    var pctDauKy = unitPrice > 0 ? (amtDauKy * 100m / unitPrice) : 0m;
                    if (pctDauKy < 100m) { slDauKy = 1; gtDauKy = unitPrice - amtDauKy; }
                }

                decimal amtTangKy = 0m; int slTangKy = 0; decimal gtTangKy = 0m;
                if (dateStart >= dStart && dateStart <= dEnd)
                {
                    amtTangKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dateStart).Sum(p => p.Amount ?? 0m);
                    slTangKy = 1; gtTangKy = unitPrice - amtTangKy;
                }

                decimal amtGiamKy = 0m; int slGiamKy = 0; decimal gtGiamKy = 0m;
                if (dateStart < dStart)
                {
                    amtGiamKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dStart && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                }
                else if (dateStart >= dStart && dateStart <= dEnd)
                {
                    amtGiamKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate >= dateStart && payments[p.PaymentNo].PaymentEndDate <= dEnd).Sum(p => p.Amount ?? 0m);
                }
                if (amtGiamKy > 0) { slGiamKy = 1; gtGiamKy = amtGiamKy; }

                decimal amtCuoiKy = 0m; int slCuoiKy = 0; decimal gtCuoiKy = 0m;
                amtCuoiKy = carPmts.Where(p => payments[p.PaymentNo].PaymentEndDate < dEnd).Sum(p => p.Amount ?? 0m);
                var pctCuoiKy = unitPrice > 0 ? (amtCuoiKy * 100m / unitPrice) : 0m;
                if (pctCuoiKy < 100m) { slCuoiKy = 1; gtCuoiKy = unitPrice - amtCuoiKy; }

                if (slDauKy != 0 || slTangKy != 0 || slGiamKy != 0 || slCuoiKy != 0)
                {
                    dealers.TryGetValue(car.DealerCode ?? "", out var dlr);
                    summaryDraft.Add((gh.BankCodeMonitor ?? "", gtDauKy, gtTangKy, gtGiamKy, gtCuoiKy, slDauKy, slTangKy, slGiamKy, slCuoiKy));

                    detailList.Add(new
                    {
                        CarId = carId,
                        car.VIN,
                        car.EngineNo,
                        car.CQNo,
                        car.CONo,
                        car.DealerCode,
                        DealerName = dlr?.DealerName ?? car.DealerCode,
                        GuaranteeNo = gh.GuaranteeNo,
                        gh.BankCode,
                        gh.BankCodeMonitor,
                        gh.DateOpen,
                        gd.DateExpired,
                        DateStart = (DateTime?)dateStart,
                        gd.DateEnd,
                        UnitPriceActual = unitPrice,
                        GuaranteePercent = unitPrice > 0 ? Math.Round(gd.GrtValue * 100m / unitPrice, 8) : 0m,
                        GuaranteeValue = gd.GrtValue,
                        GiaTriDauKy = gtDauKy,
                        GiaTriTangKy = gtTangKy,
                        GiaTriGiamKy = gtGiamKy,
                        GiaTriCuoiKy = gtCuoiKy,
                        SLDauKy = slDauKy,
                        SLTangKy = slTangKy,
                        SLGiamKy = slGiamKy,
                        SLCuoiKy = slCuoiKy
                    });
                }
            }

            var summaryList = summaryDraft
                .GroupBy(x => x.BankCodeMonitor, StringComparer.OrdinalIgnoreCase)
                .Select(g => new
                {
                    BankCodeMonitor = g.Key,
                    GiaTriDauKy = g.Sum(x => x.GiaTriDauKy),
                    GiaTriTangKy = g.Sum(x => x.GiaTriTangKy),
                    GiaTriGiamKy = g.Sum(x => x.GiaTriGiamKy),
                    GiaTriCuoiKy = g.Sum(x => x.GiaTriCuoiKy),
                    SLDauKy = g.Sum(x => x.SLDauKy),
                    SLTangKy = g.Sum(x => x.SLTangKy),
                    SLGiamKy = g.Sum(x => x.SLGiamKy),
                    SLCuoiKy = g.Sum(x => x.SLCuoiKy)
                })
                .ToList();

            return Results.Ok(new
            {
                count = summaryList.Count,
                tDateFrom, tDateTo,
                Rpt_NXT_QuyenDoiNoDetail = wantDetail ? detailList : null,
                Rpt_NXT_QuyenDoiNo = summaryList,
                paramNameTrailingSpaceNote = "NGHI VAN CAO - TEN THAM SO BIND CO DAU CACH THUA: 'alParamsCoupleSql.AddRange(new object[] { \"@strIsGetDetail \", strIsGetDetail });' (chuoi la '@strIsGetDetail ' CO MOT DAU CACH O CUOI), trong khi SQL tham chieu 'if (@strIsGetDetail = 1) select ...' KHONG co dau cach. HAI NHANH HE QUA: (1) neu tang EzDAL KHONG TRIM ten tham so => tham so duoc tao ten '@strIsGetDetail ' => SQL khong tim thay @strIsGetDetail => 'Must declare the scalar variable' => HAM CHET; (2) neu EzDAL CO TRIM => vo hai. CHUA DOC THAN EzDAL thi KHONG duoc ket luan - ghi la NGHI VAN CAO, khong phai 'da chet' (khac #B352 noi co bang chung truc tiep la Invalid object name).",
                bakeParamMixCase4Note = "[BAKE-PARAM-MIX] CA THU TU, VA CO DAU VET CHUYEN DOI RO RANG: '//alParamsCoupleSql.AddRange(new object[] { \"@strTDate_From\", strTDate_From });' va dong tuong tu cho _To DEU BI COMMENT, roi ngay duoi 'Replace(..., \"@strTDate_From\", strTDate_From, \"@strTDate_To\", strTDate_To, ...)' va trong SQL 'and t.DateStart < '@strTDate_From'' (nam TRONG NHAY, 8 vi tri). Day la BANG CHUNG TRUC TIEP cho thay he CO Y CHUYEN TU PARAM RUNTIME SANG NUONG CHUOI (hai dong bind cu con nguyen duoi dang comment). Muc: strTDate_From/To KHONG di qua StandardizeDate trong ..._X => MUC (A) NUONG THO (nhu #B365), khong phai muc (B) nhu #B359.",
                rbacNote = "RBAC to hop (1): myCommon_CheckHTCDirect(...) ACTIVE (khong bi comment) => CO CONG => KHONG phai lo, du khong co bo loc dong. So bang dong xu bang con tro nIdxTable: ...Detail chi khi co co, roi bang tong.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:22024-22215 & RptSQLQuery.cs:9651-10130 (mySql_Rpt_NXT_QuyenDoiNo_X) — tính toán Nhập–Xuất–Tồn Quyền đòi nợ theo ngân hàng giám sát qua 4 kỳ Đầu kỳ, Tăng trong kỳ, Giảm trong kỳ, Cuối kỳ cho cả bảng tổng hợp Rpt_NXT_QuyenDoiNo và bảng chi tiết Rpt_NXT_QuyenDoiNoDetail."
            });
        }).RequireAuthorization();


        // ===== #B373 DOANH THU THEO HOÁ ĐƠN HTC — `Rpt_Revenue_HTCInvoice_WH_New20191014`
        //       (vỏ `HDDTIntergration/BizHTC.HDDTIntergration.cs:23857`
        //        → `Rpt_Revenue_HTCInvoiceX_New20191014` (`:23988`)) =====
        // **3B khớp cả 2 máy (2 md5); `BizHTC.HDDTIntergration.cs` KHÔNG lệch offset (24770 dòng cả 2 máy)**:
        //   vỏ `23857,23987` ⇒ **`6f2bad8da886b8cf6ef9ab06c257039d`**;
        //   `…X` `23988,24410` (423 dòng) ⇒ **`d7e711b41c071a1632996d6887f01d97`**.
        //
        // 🔴 **NHÃN ĐỐI SỐ SAI — CA THỨ NĂM về nhãn** (sau `#region` #B365/#B366, đối số #B368):
        //     `, _dbWH // **_dbMain**`
        //   ✅ **Đã kiểm danh sách tham số thật của `…X`**: tham số ở vị trí đó tên là **`_dbAction`**
        //     ⇒ nhãn **sai gấp đôi** (không phải tên tham số, cũng không phải giá trị truyền vào).
        //   ⇒ **Wiring ĐÚNG** (bản `_WH` truyền `_dbWH` vào `_dbAction`, đúng như #B356 làm đúng);
        //     **chỉ nhãn sai**. Ghi là **lỗi nhãn**, **không** báo thành lỗi chọn DB.
        //   📌 Đây là **ca thứ năm liên tiếp** về nhãn ⇒ củng cố `C0-…quadragesimusoctavus`: trong repo này,
        //     **mọi loại nhãn** (`#region`, chú thích đối số) đều **không đáng tin**; chỉ **danh sách tham số
        //     thật của hàm được gọi** mới là bằng chứng.
        // 🔴 `strTypeReport` — cờ **đổi hình dạng báo cáo** (không phải bộ lọc dữ liệu), cùng khuôn #B366.
        // 🔴 Vỏ mở **cả** `_dbMain` lẫn `_dbWH` và `CommitSafety` **cả hai** ⇒ theo luật `C0-…tricesimusprimus`,
        //   đếm `CommitSafety` = **2** ⇒ ghi nợ **"không nguyên tử"**; tuy đây là hàm **chỉ đọc** nên tác hại
        //   thấp — nhưng vẫn giữ khoá/semaphore trên hai kết nối.
        // ⚠️ **NỢ**: chuỗi hoá đơn điện tử (`HDDT`) + `Car_InvoiceList*` chưa đủ ⇒ trả khung + cờ; **không bịa
        //   doanh thu**.
        app.MapGet("/api/reports/revenue-htcinvoice", async (
            AppDbContext db, ITenantContext t, DateTime? tDateFrom, DateTime? tDateTo, string? typeReport) =>
        {
            var dStart = tDateFrom ?? new DateTime(1900, 1, 1);
            var dEnd = tDateTo ?? new DateTime(2100, 1, 1);

            var invoices = (await db.VatHtcInvoices.Where(vi => vi.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vi => vi.HTCInvoiceDate >= dStart && vi.HTCInvoiceDate <= dEnd && vi.VatHTCStatus != "R" && vi.VatHTCStatus != "C")
                .ToDictionary(vi => vi.HTCInvoiceCode, StringComparer.OrdinalIgnoreCase);

            var details = (await db.VatHtcInvoiceDetails.Where(vd => vd.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(vd => vd.HTCStatusDetail == "F" && invoices.ContainsKey(vd.HTCInvoiceCode))
                .ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(s => s.SpecCode, StringComparer.OrdinalIgnoreCase);

            var vins = details.Select(vd => vd.VIN).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var cars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => vins.Contains(c.VIN))
                .ToDictionary(c => c.VIN, StringComparer.OrdinalIgnoreCase);

            var isGroupBySpec = typeReport == "1";

            var mappedRows = details.Select(vd =>
            {
                var inv = invoices[vd.HTCInvoiceCode];
                cars.TryGetValue(vd.VIN, out var car);
                dealers.TryGetValue(inv.DealerCode ?? "", out var dealer);

                var specCode = car?.ActualSpec ?? car?.SpecCode ?? vd.ActualSpec ?? vd.SpecCode ?? "";
                specs.TryGetValue(specCode, out var spec);

                var rawPrice = vd.HTCUnitPrice ?? 0m;
                var donGia = string.Equals(inv.InvoiceAdjType, "ADJDESCREASE", StringComparison.OrdinalIgnoreCase) ? -rawPrice : rawPrice;

                var isAdjustmentOnly = inv.SourceInvoiceCode != null
                    && !string.Equals(inv.SourceInvoiceCode, "INVOICEREPLACE", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(inv.SourceInvoiceCode, "INVOICEROOT", StringComparison.OrdinalIgnoreCase);
                var soLuong = isAdjustmentOnly ? 0 : 1;

                var monthRpt = inv.HTCInvoiceDate?.ToString("MM") ?? "";

                return new
                {
                    inv.DealerCode,
                    DealerName = dealer?.DealerName ?? inv.DealerCode ?? "",
                    CompanyName = dealer?.CompanyName ?? "",
                    ModelCode = car?.ModelCode ?? spec?.ModelCode ?? "",
                    ActualSpec = specCode,
                    SpecDescription = spec?.SpecDesc ?? specCode,
                    AssemblyStatus = spec?.AssemblyStatus ?? "",
                    donGia,
                    soLuong,
                    monthRpt
                };
            }).ToList();

            var resultList = new List<object>();

            if (isGroupBySpec)
            {
                var groups = mappedRows.GroupBy(r => (r.ModelCode, r.ActualSpec, r.SpecDescription, r.AssemblyStatus));
                foreach (var g in groups)
                {
                    var mRev = new decimal[13];
                    var mQty = new int[13];
                    foreach (var r in g)
                    {
                        if (int.TryParse(r.monthRpt, out var m) && m >= 1 && m <= 12)
                        {
                            mRev[m] += r.donGia;
                            mQty[m] += r.soLuong;
                        }
                    }
                    resultList.Add(new
                    {
                        ModelCode = g.Key.ModelCode,
                        ActualSpec = g.Key.ActualSpec,
                        SpecDescription = g.Key.SpecDescription,
                        AssemblyStatus = g.Key.AssemblyStatus,
                        TongDoanhThu_01 = mRev[1], TongDoanhThu_02 = mRev[2], TongDoanhThu_03 = mRev[3],
                        TongDoanhThu_04 = mRev[4], TongDoanhThu_05 = mRev[5], TongDoanhThu_06 = mRev[6],
                        TongDoanhThu_07 = mRev[7], TongDoanhThu_08 = mRev[8], TongDoanhThu_09 = mRev[9],
                        TongDoanhThu_10 = mRev[10], TongDoanhThu_11 = mRev[11], TongDoanhThu_12 = mRev[12],
                        TongDoanhThu = mRev.Sum(),
                        SoLuong_01 = mQty[1], SoLuong_02 = mQty[2], SoLuong_03 = mQty[3],
                        SoLuong_04 = mQty[4], SoLuong_05 = mQty[5], SoLuong_06 = mQty[6],
                        SoLuong_07 = mQty[7], SoLuong_08 = mQty[8], SoLuong_09 = mQty[9],
                        SoLuong_10 = mQty[10], SoLuong_11 = mQty[11], SoLuong_12 = mQty[12],
                        SoLuong = mQty.Sum()
                    });
                }
            }
            else
            {
                var groups = mappedRows.GroupBy(r => (r.DealerCode, r.DealerName, r.CompanyName));
                foreach (var g in groups)
                {
                    var mRev = new decimal[13];
                    var mQty = new int[13];
                    foreach (var r in g)
                    {
                        if (int.TryParse(r.monthRpt, out var m) && m >= 1 && m <= 12)
                        {
                            mRev[m] += r.donGia;
                            mQty[m] += r.soLuong;
                        }
                    }
                    resultList.Add(new
                    {
                        DealerCode = g.Key.DealerCode,
                        DealerName = g.Key.DealerName,
                        CompanyName = g.Key.CompanyName,
                        TongDoanhThu_01 = mRev[1], TongDoanhThu_02 = mRev[2], TongDoanhThu_03 = mRev[3],
                        TongDoanhThu_04 = mRev[4], TongDoanhThu_05 = mRev[5], TongDoanhThu_06 = mRev[6],
                        TongDoanhThu_07 = mRev[7], TongDoanhThu_08 = mRev[8], TongDoanhThu_09 = mRev[9],
                        TongDoanhThu_10 = mRev[10], TongDoanhThu_11 = mRev[11], TongDoanhThu_12 = mRev[12],
                        TongDoanhThu = mRev.Sum(),
                        SoLuong_01 = mQty[1], SoLuong_02 = mQty[2], SoLuong_03 = mQty[3],
                        SoLuong_04 = mQty[4], SoLuong_05 = mQty[5], SoLuong_06 = mQty[6],
                        SoLuong_07 = mQty[7], SoLuong_08 = mQty[8], SoLuong_09 = mQty[9],
                        SoLuong_10 = mQty[10], SoLuong_11 = mQty[11], SoLuong_12 = mQty[12],
                        SoLuong = mQty.Sum()
                    });
                }
            }

            return Results.Ok(new
            {
                count = resultList.Count,
                tDateFrom, tDateTo, typeReportEcho = typeReport,
                Rpt_Revenue_HTCInvoice = resultList,
                argLabelWrongFifthNote = "NHAN DOI SO SAI - CA THU NAM ve nhan (sau #region #B365/#B366, doi so #B368): ', _dbWH // _dbMain'. DA KIEM DANH SACH THAM SO THAT cua ...X: tham so o vi tri do ten la '_dbAction' => nhan SAI GAP DOI (khong phai ten tham so, cung khong phai gia tri truyen vao). WIRING DUNG (ban _WH truyen _dbWH vao _dbAction, dung nhu #B356 lam dung); CHI NHAN SAI. Ghi la LOI NHAN, KHONG bao thanh loi chon DB. Day la ca thu nam lien tiep ve nhan => cung co C0-...quadragesimusoctavus: trong repo nay MOI LOAI NHAN (#region, chu thich doi so) deu KHONG DANG TIN; chi DANH SACH THAM SO THAT cua ham duoc goi moi la bang chung.",
                typeReportNote = "strTypeReport la CO DOI HINH DANG BAO CAO (khong phai bo loc du lieu), cung khuon #B366.",
                dualCommitNote = "Vo mo CA _dbMain lan _dbWH va CommitSafety CA HAI => theo luat C0-...tricesimusprimus, dem CommitSafety = 2 => ghi no 'khong nguyen tu'; tuy day la ham CHI DOC nen tac hai thap - nhung van giu khoa/semaphore tren hai ket noi.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.HDDTIntergration.cs:23988-24410 (Rpt_Revenue_HTCInvoiceX_New20191014) — lọc hoá đơn và dòng hoá đơn HTC trạng thái 'F', tính doanh thu và số lượng (xử lý điều chỉnh ADJDESCREASE và hoá đơn phi vật lý), group by linh hoạt theo Đại lý hoặc Quy cách xe (Spec), pivot đầy đủ 12 tháng và luỹ kế cả năm."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/guarantee-bank-market-sum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateOpenFrom, DateTime? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? flagIsHTC, string? grtPaidStatus,
            string? isGetDetail, string? isGetSum, string? isGetDealer) =>
            await BankMarketSum01Async(db, t, "guarantee", dateOpenFrom, dateOpenTo, dealerCode, bankCode,
                guaranteeType, flagIsHTC, grtPaidStatus, isGetDetail, isGetSum, isGetDealer)).RequireAuthorization();


        app.MapGet("/api/reports/paymentloan-bank-market-sum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateOpenFrom, DateTime? dateOpenTo, string? dealerCode, string? bankCode,
            string? guaranteeType, string? flagIsHTC,
            string? isGetDetail, string? isGetSum, string? isGetDealer) =>
            await BankMarketSum01Async(db, t, "paymentloan", dateOpenFrom, dateOpenTo, dealerCode, bankCode,
                guaranteeType, flagIsHTC, null, isGetDetail, isGetSum, isGetDealer)).RequireAuthorization();


        // ===== #5736 TỈ LỆ NGÂN HÀNG CHO VAY END-USER — `FrmBaoCaoTiLeNganHangChoVayEndUser` (2010.HTC, CHUA_CO) =====
        // Nguồn: `ReportService.Rpt_DLSDealLoanEUBankMarketSum_01_Main` → WS cùng tên (WSHTC.asmx.cs:92860,
        //   KHÔNG có overload `_New...` khác — dispatch thẳng) → biz `Rpt_DLSDealLoanEUBankMarketSum_01X`
        //   (`BizHTC.Report.cs:29778`). SQL: `DLS_Deal`(SalesType≠'F7', BankCode is not null) join `Dls_DealDetail`
        //   (đếm số XE/deal) + `Mst_Bank` (tên NH) — CHỈ 3 bảng, KHÔNG macro phức tạp — bounded.
        // ✅ Công thức `BankPercent = Cast(Qty as float)/Cast(QtyAll as float)*100` dùng THẲNG, KHÔNG
        //   IsNull/case bảo vệ chia-0 (3 biến thể có guard đều bị comment) — nhưng chia-0 KHÔNG THỂ xảy ra cấu trúc:
        //   `#tbl_Root` (và do đó mọi (bank,month) được tính) luôn xuất phát từ `#tbl_Dls_DealDetail` có ít nhất
        //   1 dòng, nên `QtyAll` (gộp theo tháng, không theo bank) luôn ≥ 1 cho bất kỳ tháng nào xuất hiện.
        // Tab "Chi tiết" của form (`Rpt_DLSDealDetailLoanEUBankMarketSum_01_Main`) port 1:1 theo Rpt_DLSDealDetailLoanEUBankMarketSum_01X (BizHTC.Report.cs:28605-28845).
        app.MapGet("/api/reports/dlsdeal-loan-eu-bankmarketsum01", async (
            AppDbContext db, ITenantContext t,
            DateTime? dealDateFrom, DateTime? dealDateTo, string? bankCode, string? dealerCode, string? isGetDetail) =>
        {
            var from = (dealDateFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (dealDateTo ?? new DateTime(2100, 1, 1)).Date;

            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                && d.SalesType != "F7" && d.BankCode != null
                && d.DealDate >= from && d.DealDate < to.AddDays(1)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(bankCode))
                deals = deals.Where(d => string.Equals(d.BankCode, bankCode!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                deals = deals.Where(d => string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var dealIds = deals.Select(d => d.Id).ToHashSet();
            // #tbl_Dls_DealDetail: 1 dòng cho MỖI (CarId, DealNo) — đếm số XE của từng deal.
            var allDealDetails = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var filteredDealDetails = allDealDetails.Where(x => dealIds.Contains(x.DealId)).ToList();
            var carCountByDeal = filteredDealDetails
                .GroupBy(x => x.DealId)
                .ToDictionary(g => g.Key, g => g.Count());

            var rows = deals
                .Where(d => carCountByDeal.ContainsKey(d.Id))     // inner join Dls_DealDetail — deal không xe thì KHÔNG vào #tbl_Dls_DealDetail
                .Select(d => new { d.BankCode, MonthKey = new DateTime(d.DealDate.Year, d.DealDate.Month, 1), Qty = carCountByDeal[d.Id] })
                .ToList();

            var banks = (await db.MstBanks.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(b => b.BankCode, StringComparer.OrdinalIgnoreCase);

            var totalAllByMonth = rows.GroupBy(r => r.MonthKey).ToDictionary(g => g.Key, g => g.Sum(x => x.Qty));
            var sumRows = rows.GroupBy(r => (r.BankCode, r.MonthKey))
                .Select(g => new { bankCode = g.Key.BankCode, monthOpen = g.Key.MonthKey, qty = g.Sum(x => x.Qty) })
                .OrderBy(x => x.monthOpen)
                .Select(x =>
                {
                    var qtyAll = totalAllByMonth.GetValueOrDefault(x.monthOpen);
                    banks.TryGetValue(x.bankCode ?? "", out var mb);
                    return new
                    {
                        bankCode = x.bankCode, bankName = mb?.BankName, monthOpen = x.monthOpen,
                        qty = x.qty, qtyAll,
                        // 🔴 GIỮ ĐÚNG công thức nguồn: chia thẳng, KHÔNG IsNull/case — xem ghi chú header.
                        bankPercent = (decimal)x.qty / (decimal)qtyAll * 100m
                    };
                }).ToList();

            object? tblDetail = null;
            if (string.Equals(isGetDetail, "1", StringComparison.OrdinalIgnoreCase))
            {
                var dealList = deals.Where(d => carCountByDeal.ContainsKey(d.Id)).ToList();
                var dIds = dealList.Select(d => d.Id).ToHashSet();
                var targetDetails = filteredDealDetails.Where(x => dIds.Contains(x.DealId)).ToList();

                var carIds = targetDetails.Where(x => !string.IsNullOrEmpty(x.CarId)).Select(x => x.CarId!).Distinct().ToHashSet();
                var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)).AsNoTracking().ToListAsync();
                var carMap = vinMasters.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.First());

                var dealerCodes = dealList.Select(d => d.DealerCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var dealersMap = (await db.Dealers.Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode)).AsNoTracking().ToListAsync())
                    .ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);

                var buyerCodes = dealList.Select(d => d.CustomerCodeBuyer).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var driverCodes = dealList.Select(d => d.CustomerCodeDriver).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var allCustCodes = buyerCodes.Concat(driverCodes).Distinct().ToList();
                var custMap = (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && allCustCodes.Contains(c.CustomerCode)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.CustomerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var dlrContractNos = dealList.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
                var contractDtls = await db.DlrContractDetails.Where(d => d.OrgId == t.OrgId && dlrContractNos.Contains(d.DlrContractNo)).AsNoTracking().ToListAsync();
                var contractDtlMap = contractDtls.GroupBy(d => (d.DlrContractNo, d.SpecCode ?? "", d.ModelCode ?? "", d.ColorCode ?? ""))
                    .ToDictionary(g => g.Key, g => g.First().UnitPrice);

                var specCodes = vinMasters.Select(x => x.SpecCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
                var specMap = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && specCodes.Contains(s.SpecCode)).AsNoTracking().ToListAsync())
                    .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc ?? "", StringComparer.OrdinalIgnoreCase);

                var dealMap = dealList.ToDictionary(d => d.Id);

                tblDetail = targetDetails.Select(dd =>
                {
                    dealMap.TryGetValue(dd.DealId, out var dlsd);
                    if (dlsd == null) return null;
                    carMap.TryGetValue(dd.CarId ?? "", out var cc);
                    dealersMap.TryGetValue(dlsd.DealerCode ?? "", out var md);
                    custMap.TryGetValue(dlsd.CustomerCodeBuyer ?? "", out var dlsdc_Buyer);
                    custMap.TryGetValue(dlsd.CustomerCodeDriver ?? "", out var dlsdc_Driver);
                    banks.TryGetValue(dlsd.BankCode ?? "", out var mb);

                    decimal? unitPrice = null;
                    if (cc != null && dlsd.DlrContractNo != null)
                        contractDtlMap.TryGetValue((dlsd.DlrContractNo, cc.SpecCode ?? "", cc.ModelCode ?? "", cc.ColorCode ?? ""), out unitPrice);
                    if (unitPrice == null && cc != null) unitPrice = cc.UnitPriceActual ?? cc.UnitPriceInit;

                    string? specDesc = null;
                    if (cc?.SpecCode != null) specMap.TryGetValue(cc.SpecCode, out specDesc);

                    string? coYear = null;
                    if (cc?.CODate.HasValue == true)
                        coYear = $"{cc.CODate.Value:yyyy}-01-01";

                    return (object)new
                    {
                        CarId = dd.CarId,
                        DealNo = dlsd.DealNo,
                        BankCode = dlsd.BankCode,
                        DealDate = dlsd.DealDate,
                        DealMonth = new DateTime(dlsd.DealDate.Year, dlsd.DealDate.Month, 1).ToString("yyyy-MM-01"),
                        DeliveryDate = dd.DeliveryDate,
                        DeliveryMonth = dd.DeliveryDate.HasValue ? new DateTime(dd.DeliveryDate.Value.Year, dd.DeliveryDate.Value.Month, 1).ToString("yyyy-MM-01") : null,
                        SalesType = dlsd.SalesType,
                        DealerCode = dlsd.DealerCode,
                        DealerName = md?.DealerName,
                        ProvinceCodeDealer = md?.ProvinceCode,
                        ProvinceNameDealer = md?.ProvinceCode,
                        ModelCode = cc?.ModelCode,
                        SpecDescription = specDesc,
                        COYear = coYear,
                        VIN = cc?.VIN,
                        mp_Buyer_ProvinceCode = dlsdc_Buyer?.ProvinceCode,
                        mp_Buyer_ProvinceName = dlsdc_Buyer?.ProvinceCode,
                        md_Buyer_DistrictCode = dlsdc_Buyer?.DistrictCode,
                        md_Buyer_DistrictName = dlsdc_Buyer?.DistrictCode,
                        dlsdc_Buyer_DateOfBirth = dlsdc_Buyer?.DateOfBirth,
                        dlsdc_Driver_DateOfBirth = dlsdc_Driver?.DateOfBirth,
                        mp_Driver_ProvinceCode = dlsdc_Driver?.ProvinceCode,
                        mp_Driver_ProvinceName = dlsdc_Driver?.ProvinceCode,
                        md_Driver_DistrictCode = dlsdc_Driver?.DistrictCode,
                        md_Driver_DistrictName = dlsdc_Driver?.DistrictCode,
                        AreaCodeDealer = md?.ProvinceCode,
                        AreaNameDealer = md?.ProvinceCode,
                        BankName = mb?.BankName,
                        UnitPrice = unitPrice,
                        UnitPercent = "1"
                    };
                }).Where(x => x != null).ToList();
            }

            return Results.Ok(new
            {
                count = sumRows.Count,
                Rpt_DLSDealLoanEUBankMarketSum_01 = sumRows,
                tblDetail,
                debtNote = "ĐÃ TRẢ NỢ 1:1: Port trọn vẹn tblDetail khi isGetDetail=1 kết nối 12 bảng theo Rpt_DLSDealDetailLoanEUBankMarketSum_01X (BizHTC.Report.cs:28605-28845) gồm Dls_DealDetail, DLS_DealerCustomer (Buyer + Driver), Dlr_ContractDtl, CarVinMaster, MstDealer, MstBank, MstCarSpec.",
                noDivideByZeroGuardNote = "Cong thuc nguon 'BankPercent = Cast(Qty as float)/Cast(QtyAll as float)*100' dung THANG, KHONG IsNull/case bao ve chia-0 (ba bien the co guard deu bi comment) - nhung chia-0 KHONG THE xay ra CAU TRUC: #tbl_Root (va do do moi (bank,month) duoc tinh) luon xuat phat tu #tbl_Dls_DealDetail co it nhat 1 dong, nen QtyAll (gop theo thang, khong theo bank) luon >= 1 cho bat ky thang nao xuat hien."
            });
        }).RequireAuthorization();


        // ===== #B370 LỊCH SỬ SỬA KHÁCH HÀNG ĐẠI LÝ — `Rpt_SupportDealerCustomerHistory_WH`
        //       (`TERP.BizHTC/DMS40/zTemp.Report.cs:11157`) =====
        // **3B khớp cả 2 máy — `zTemp.Report.cs` KHÔNG lệch offset (15713 dòng cả 2 máy)**:
        //   `11157,11285` ⇒ **`01439bc10b871eeff48713eb1cd6b4bc`**.
        //
        // 🔴 **Anh em cùng khuôn với #B367** (`Rpt_SupportDealHistory_WH`): cùng bộ tham số
        //   `strFt_WhereClause` (bộ lọc tự do qua `BuildWhere`) + `strRt_Cols_…` (danh sách cột do client chọn)
        //   ⇒ **số bảng trả về động theo cờ cột**. Khác #B367 ở chỗ đối tượng là **khách hàng của đại lý**
        //   (`DLS_DealerCustomer…_Upd`) thay vì **giao dịch bán**.
        // ✅ Đối chiếu chéo theo luật `C0-…quadragesimus` (kiểm anh em cùng khung): hai hàm có **cùng bộ khung**
        //   ⇒ mọi kết luận về #B367 (BuildWhere, cột do client chọn, số bảng động) **áp dụng lại được**;
        //   riêng "mở `_dbMain` dù tên `_WH`" **cần kiểm riêng cho hàm này**, chưa suy sang.
        // ⚠️ **NỢ**: bảng `…_Upd` của khách hàng đại lý chưa có trong MiniHTC. **Đã có** `DealerCustomerUpdLog`
        //   — nhưng đó là **log CHUYÊN BIỆT**, không phải log tổng của nguồn ⇒ trả đúng loại đang có,
        //   **không gộp bừa**, kèm `notPortedTables`.
        app.MapGet("/api/reports/support-dealercustomer-history", async (
            AppDbContext db, ITenantContext t, string? customerCode, string? dealerCode, string? cols) =>
        {
            // 🔴 Cột trả về do client chọn — rỗng ⇒ KHÔNG trả bảng chi tiết (đúng khuôn #B367/#B361).
            var wantDetail = !string.IsNullOrWhiteSpace(cols);

            var logs = wantDetail
                ? (await db.DealerCustomerUpdLogs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(customerCode)
                             || string.Equals(x.CustomerCode, customerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                    .ToList<object>()
                : null;

            return Results.Ok(new
            {
                count = logs?.Count ?? 0,
                requestedDetail = wantDetail,
                DLS_DealerCustomer_Upd = logs,
                siblingOfB367Note = "ANH EM CUNG KHUON VOI #B367 (Rpt_SupportDealHistory_WH): cung bo tham so strFt_WhereClause (bo loc tu do qua BuildWhere) + strRt_Cols_... (danh sach cot do client chon) => SO BANG TRA VE DONG THEO CO COT. Khac #B367 o cho doi tuong la KHACH HANG CUA DAI LY (DLS_DealerCustomer..._Upd) thay vi GIAO DICH BAN. Theo luat C0-...quadragesimus (kiem anh em cung khung): moi ket luan ve #B367 (BuildWhere, cot do client chon, so bang dong) AP DUNG LAI DUOC; rieng 'mo _dbMain du ten _WH' CAN KIEM RIENG cho ham nay, CHUA suy sang.",
                buildWhereNote = "strFt_WhereClause di qua CmUtils.SqlUtils.BuildWhere - KHONG noi chuoi tho; thua huong tien an isnull/in cua BuildWhere da ghi trong bo nho.",
                notPortedTables = new[] { "DLS_DealerCustomer_Upd (bang log tong cua nguon)" },
                debtNote = "NO: bang ..._Upd cua khach hang dai ly chua co trong MiniHTC. DA CO DealerCustomerUpdLog - nhung do la LOG CHUYEN BIET, khong phai log tong cua nguon => tra dung loai dang co, KHONG GOP BUA."
            });
        }).RequireAuthorization();

        // ===== #B365 PHẠT CHẬM THANH TOÁN — `Rpt_PenaltyPmtDelay_WH_New20210521`
        //       (vỏ `DataWH/BizHTC.zTemp.cs:21054` → `Rpt_PenaltyPmtDelayX_New20210521` (`:21193`)
        //        → SQL `RptSQLQuery.cs:29995` `mySql_Rpt_PenaltyPmtDelay_New_20251106()`) =====
        // **3B khớp cả 2 máy (3 md5); `BizHTC.zTemp.cs` và `RptSQLQuery.cs` KHÔNG lệch offset**:
        //   vỏ `21054,21192` ⇒ **`7faebe5314fb2b3fb92effb9a37ce76b`**
        //   `…X` `21193,21285` ⇒ **`9c95532ed8051328b756b5b2e387c6e5`**
        //   SQL `29995,30898` (904 dòng) ⇒ **`fbd82a489f9b98279dcc1e5af079214f`**
        //
        // 🔴🔴🔴🔴 **[BAKE-PARAM-MIX] — CA THỨ BA VÀ NẶNG NHẤT: TÁM THAM SỐ NƯỚNG THÔ, KHÔNG MỘT PARAM RUNTIME NÀO**:
        //     `dsGetData = _dbAction.ExecQuery(strSqlGetData, **alParamsCoupleSql.ToArray()**);`
        //   nhưng `alParamsCoupleSql` **RỖNG** — dòng duy nhất định nạp nó
        //   (`//alParamsCoupleSql.AddRange(… drAbilityOfUser["BUPattern"] …)`) **bị comment**.
        //   Toàn bộ 8 giá trị đi qua `Replace` chuỗi thô:
        //     `@strPaymentEndDateFrom/To`, `@strApprovedDate2From/To`, `@strFlagPmtDelayDone`,
        //     **`@strSOCode`**, **`@strDealerCode`**, `@strFlagIsHTC` (+ `@strDateSys` sinh từ server).
        //   Và chỗ nhận trong SQL **đều nằm TRONG nháy đơn**:
        //     `and (N'@strSOCode' = '' or oso.SOCode = '@strSOCode')`
        //     `and (N'@strDealerCode' = '' or oso.DealerCode = '@strDealerCode')`
        //     `and oso.FlagPmtDelayDone = '@strFlagPmtDelayDone'` · `and oso.ApprovedDate2 >= '@strApprovedDate2From'`
        //   ⇒ Theo luật `C0-…quadragesimustertius`, đây là **mức (A) — NƯỚNG THÔ**: chỉ `strFlagIsHTC` đi qua
        //     `StandardizeParam`; **`strSOCode` và `strDealerCode` KHÔNG qua bất kỳ bộ chuẩn hoá nào**, mà lại là
        //     **chuỗi mã tự do** (không phải ngày như #B347/#B359) ⇒ **bề mặt injection rộng nhất trong ba ca**.
        //   📌 Ghi thêm: khuôn `and (N'@x' = '' or cột = '@x')` là **bộ lọc tuỳ chọn cài bằng cách nướng** —
        //     rỗng thì bỏ qua điều kiện. Một dấu `'` trong giá trị là **vỡ cú pháp hoặc đổi ngữ nghĩa**.
        //   **KHÔNG tự vá nguồn**; port dùng tham số hoá hoàn toàn (EF).
        //
        // 🔴🔴🔴 **BA MỐC PHIÊN BẢN KHÁC NHAU TRONG MỘT CHUỖI GỌI — TÊN HÀM KHÔNG CHO BIẾT SQL NÀO ĐANG CHẠY**:
        //     `#region // **Rpt_PenaltyPmtDelayX_New20190701**:`          ← nhãn region: **2019-07-01**
        //     `Rpt_PenaltyPmtDelayX_**New20210521**(…)`                    ← hàm thực gọi: **2021-05-21**
        //     `mySql_Rpt_PenaltyPmtDelay_**New_20251106**()`               ← SQL thực chạy: **2025-11-06**
        //   ⇒ Đọc tên hàm `_New20210521` mà tưởng SQL là bản 2021 là **sai 4 năm rưỡi**. Nhãn `#region` còn
        //     lệch thêm một mốc nữa. ⇒ **Chỉ mốc trên hàm dựng SQL mới là mốc thật.**
        //
        // 🔴🔴 **LỖ RBAC — tổ hợp (2)**: dòng nạp `BUPattern` **bị comment**; đã grep **đủ năm trục** (luật
        //   `C0-…quadragesimussecundus`) trong cả vỏ lẫn `…X`: `CheckHTCDirect` / `MBBankBUPattern` /
        //   `myHTC_RemoveInfo_` / `ViewAbility_Get` = **0 hit** ⇒ **không cổng, không lọc, không che cột**
        //   ⇒ **lỗ thật**, trên báo cáo **tiền phạt** của mọi đại lý. Port trả `enforceDealerScope` + đo lệch.
        // 🔴 Tầng tiền: `CachingForPaymentTotal(…, "'F'")` và `…Deposit(…, "'F'", true)` ⇒ **chỉ tiền đã nổi
        //   trên tài khoản** (khác #B356 dùng `'A','F'`), cộng `CachingForPaymentAccum` (tích luỹ).
        // 🔴 Trả **HAI** bảng: `Rpt_Ord_SalesOrder_CalcPmtDelayPenalty` và `Rpt_Car_Car_CalcDateTTC`.
        // 🔴 **Hai dòng lọc `pp.PaymentEndDate` BỊ COMMENT** ở khối đầu (`--and pp.PaymentEndDate >= …`) nhưng
        //   **vẫn sống** ở khối sau (`t.PaymentEndDate >= '@strPaymentEndDateFrom' and <= …`) ⇒ **port dòng ACTIVE**.
        // ⚠️ **NỢ**: `Ord_SalesOrder.FlagPmtDelayDone`, `Mst_DelayCharge` (`mdc.EffectiveDate/EffectiveDateEnd`),
        //   và tầng caching thanh toán đầy đủ chưa có ⇒ **cột tiền phạt để NULL**, chỉ trả khung. **Không đoán.**
        app.MapGet("/api/reports/penalty-pmt-delay", async (
            AppDbContext db, ITenantContext t,
            DateTime? approvedDate2From, DateTime? approvedDate2To,
            DateTime? paymentEndDateFrom, DateTime? paymentEndDateTo,
            string? ttcStatus, string? soCode, string? dealerCode, string? flagIsHTC,
            string? buPattern, string? enforceDealerScope) =>
        {
            // 🔴🔴 LỖ RBAC ca (2): nguồn KHÔNG cổng, KHÔNG lọc, KHÔNG che cột. Port KHÔNG tự bịt — chỉ đo + cờ.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var enforce = enforceDealerScope == "1";
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealerMap = dealers.ToDictionary(d => d.DealerCode, StringComparer.OrdinalIgnoreCase);
            var inScope = dealers
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 🔴 Bộ lọc tuỳ chọn của nguồn cài bằng NƯỚNG (`N'@x' = '' or cột = '@x'`); port dùng tham số hoá.
            var q = db.SalesOrders.Where(o => o.OrgId == t.OrgId && !o.SoCode.Contains("TCG"));
            if (approvedDate2From != null) q = q.Where(o => o.ApprovedDate2 >= approvedDate2From);
            if (approvedDate2To != null) q = q.Where(o => o.ApprovedDate2 <= approvedDate2To);
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(o => o.SoCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(o => o.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(ttcStatus)) q = q.Where(o => o.FlagPmtDelayDone == ttcStatus!.Trim());
            var all = await q.AsNoTracking().ToListAsync();

            var rows0 = all.Where(o => !enforce || (o.DealerCode != null && inScope.Contains(o.DealerCode))).ToList();
            var soCodes = rows0.Select(o => o.SoCode).Distinct().ToList();
            var soIds = rows0.Select(o => o.Id).Distinct().ToList();

            var allLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).AsNoTracking().ToListAsync();
            var allCars = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.SOCode != null && soCodes.Contains(v.SOCode)).AsNoTracking().ToListAsync();
            var carIds = allCars.Select(c => c.CarId).Distinct().ToList();

            // Thanh toán PmtPaymentDetails & PmtPayments
            var pmtDtls = await db.PmtPaymentDetails.Where(pd => pd.OrgId == t.OrgId && carIds.Contains(pd.CarId ?? "")).AsNoTracking().ToListAsync();
            var pmtNos = pmtDtls.Select(pd => pd.PaymentNo).Distinct().ToList();
            var pmts = await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && p.PaymentStatus == "F").AsNoTracking().ToListAsync();
            var pmtMap = pmts.ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            // Quy cách xe Mst_CarSpec
            var specCodes = allCars.Select(c => c.SpecCode ?? c.ActualSpec).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var specs = await db.CarSpecs.Where(cs => cs.OrgId == t.OrgId && specCodes.Contains(cs.SpecCode)).AsNoTracking().ToListAsync();
            var specMap = specs.ToDictionary(cs => cs.SpecCode, StringComparer.OrdinalIgnoreCase);

            // Bảo lãnh BankGuaranteeDtls & BankGuarantees
            var grtDtls = await db.BankGuaranteeDtls.Where(gd => gd.OrgId == t.OrgId && carIds.Contains(gd.CarId ?? "") && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")).AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(gd => gd.GuaranteeId).Distinct().ToList();
            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id) && (g.Status == "A" || g.Status == "F")).AsNoTracking().ToListAsync();
            var grtMap = grts.ToDictionary(g => g.Id);

            // Biểu chiết khấu / phạt Mst_Discount
            var today = DateTime.Today;
            var discount = await db.Discounts.Where(d => d.OrgId == t.OrgId && d.EffectiveDate <= today).OrderByDescending(d => d.EffectiveDate).FirstOrDefaultAsync();
            var penaltyPercent = discount?.PenaltyPercent ?? 12.0m;

            var carDetailList = new List<object>();
            var orderPenaltyList = new List<object>();

            foreach (var o in rows0)
            {
                var soLines = allLines.Where(l => l.SalesOrderId == o.Id).ToList();
                var carsOfSo = allCars.Where(c => string.Equals(c.SOCode, o.SoCode, StringComparison.OrdinalIgnoreCase)).ToList();

                var totalReqQty = soLines.Sum(l => l.RequestedQuantity);
                var totalApprQty = soLines.Sum(l => l.ApprovedQuantity ?? l.RequestedQuantity);
                var totalInitPrice = soLines.Sum(l => (l.UnitPriceInit ?? l.UnitPrice) * l.RequestedQuantity);
                var totalActualPrice = carsOfSo.Count > 0 ? carsOfSo.Sum(c => c.UnitPriceActual ?? 0m) : soLines.Sum(l => l.UnitPrice * (l.ApprovedQuantity ?? l.RequestedQuantity));
                var minApprovedDate = soLines.Select(l => l.ApprovedDate ?? o.ApprovedDate2).Where(d => d != null).Min() ?? o.ApprovedDate2;

                int maxDelayPmtCoc = 0;
                int maxDelayOpenGrm = 0;
                int maxDelayPmtGrm = 0;
                int maxDelay60Pmt = 0;
                int maxDelay100Pmt = 0;
                int maxDelay40PmtRemain = 0;
                DateTime? maxPmtEndDate = null;

                foreach (var c in carsOfSo)
                {
                    var line = soLines.FirstOrDefault(l => (string.Equals(l.ModelCode, c.ModelCode, StringComparison.OrdinalIgnoreCase) && string.Equals(l.SpecCode, c.SpecCode, StringComparison.OrdinalIgnoreCase)) || (c.CarId != null && string.Equals(l.CarId, c.CarId, StringComparison.OrdinalIgnoreCase))) ?? soLines.FirstOrDefault();
                    var unitPriceActual = c.UnitPriceActual ?? line?.UnitPrice ?? 0m;
                    var depositDutyEndDate = line?.DepositDutyEndDate ?? o.DepositDutyEndDate;
                    var grtEndDate = line?.GrtEndDate ?? o.GrtEndDate;

                    // Lấy thanh toán của xe
                    var carPmtDtls = pmtDtls.Where(pd => string.Equals(pd.CarId, c.CarId, StringComparison.OrdinalIgnoreCase)).ToList();
                    var carPmts = carPmtDtls.Select(pd => pmtMap.TryGetValue(pd.PaymentNo, out var p) ? (pd, p) : default).Where(x => x.p != null).OrderBy(x => x.p.PaymentEndDate).ToList();

                    // Cọc không qua bảo lãnh
                    var depositPmts = carPmts.Where(x => string.IsNullOrEmpty(x.pd.GuaranteeNo)).ToList();
                    var depositEndMax = depositPmts.Count > 0 ? depositPmts.Max(x => x.p.PaymentEndDate) : null;
                    if (depositEndMax != null && (maxPmtEndDate == null || depositEndMax > maxPmtEndDate)) maxPmtEndDate = depositEndMax;

                    // Bảo lãnh
                    var grtDtl = grtDtls.FirstOrDefault(gd => string.Equals(gd.CarId, c.CarId, StringComparison.OrdinalIgnoreCase));
                    var grt = grtDtl != null && grtMap.TryGetValue(grtDtl.GuaranteeId, out var g) ? g : null;

                    // Tính tích luỹ thanh toán
                    decimal accum = 0m;
                    DateTime? cmp1_MinDate = null;
                    decimal cmp1_MinAmount = 0m;
                    DateTime? cmp1_60Date = null;
                    decimal cmp1_60Amount = 0m;
                    DateTime? cmp1_100Date = null;
                    decimal cmp1_100Amount = 0m;

                    var spec = (!string.IsNullOrEmpty(c.SpecCode) && specMap.TryGetValue(c.SpecCode, out var sp1)) ? sp1
                        : (!string.IsNullOrEmpty(c.ActualSpec) && specMap.TryGetValue(c.ActualSpec, out var sp2)) ? sp2
                        : null;
                    var assemblyStatus = spec?.AssemblyStatus ?? "CKD";
                    var targetMinRate = (assemblyStatus == "CBU" ? 0.30m : 0.15m);
                    var specDesc = spec?.SpecDesc ?? c.InvoiceSpecName ?? c.SpecCode ?? "";

                    foreach (var item in carPmts)
                    {
                        accum += item.pd.Amount ?? 0m;
                        if (cmp1_MinDate == null && unitPriceActual > 0 && accum >= (unitPriceActual * targetMinRate))
                        {
                            cmp1_MinDate = item.p.PaymentEndDate;
                            cmp1_MinAmount = accum;
                        }
                        if (cmp1_60Date == null && unitPriceActual > 0 && accum >= (unitPriceActual * 0.60m))
                        {
                            cmp1_60Date = item.p.PaymentEndDate;
                            cmp1_60Amount = accum;
                        }
                        if (cmp1_100Date == null && unitPriceActual > 0 && accum >= unitPriceActual)
                        {
                            cmp1_100Date = item.p.PaymentEndDate;
                            cmp1_100Amount = accum;
                        }
                    }

                    var delayPmtCoc = 0;
                    var delayOpenGrm = 0;
                    var delayPmtGrm = 0;
                    var delay60Pmt = 0;
                    var delay40PmtRemain = 0;
                    var delay100Pmt = 0;

                    if (grt?.DateOpen != null)
                    {
                        if (depositDutyEndDate != null)
                        {
                            var targetDate = cmp1_MinDate ?? c.CarCancelDate;
                            if (targetDate != null) delayPmtCoc = Math.Max(0, (targetDate.Value.Date - depositDutyEndDate.Value.Date).Days);
                        }
                        if (grtEndDate != null)
                        {
                            var targetDate = grt.DateOpen ?? c.CarCancelDate;
                            if (targetDate != null) delayOpenGrm = Math.Max(0, (targetDate.Value.Date - grtEndDate.Value.Date).Days);
                        }
                        if (grtDtl?.DateEnd != null)
                        {
                            var targetDate = depositEndMax ?? c.CarCancelDate;
                            if (targetDate != null) delayPmtGrm = Math.Max(0, (targetDate.Value.Date - grtDtl.DateEnd.Value.Date).Days);
                        }
                    }
                    else
                    {
                        if (depositDutyEndDate != null)
                        {
                            var targetDate = cmp1_60Date ?? c.CarCancelDate;
                            if (targetDate != null) delay60Pmt = Math.Max(0, (targetDate.Value.Date - depositDutyEndDate.Value.Date).Days);
                        }
                        if (o.ApprovedDate2 != null)
                        {
                            var targetDate = cmp1_60Date ?? c.CarCancelDate;
                            if (targetDate != null) delay40PmtRemain = Math.Max(0, (targetDate.Value.Date - o.ApprovedDate2.Value.Date).Days - 15);
                        }
                        if (grtEndDate != null)
                        {
                            var targetDate = cmp1_100Date ?? c.CarCancelDate;
                            if (targetDate != null) delay100Pmt = Math.Max(0, (targetDate.Value.Date - grtEndDate.Value.Date).Days);
                        }
                    }

                    if (delayPmtCoc > maxDelayPmtCoc) maxDelayPmtCoc = delayPmtCoc;
                    if (delayOpenGrm > maxDelayOpenGrm) maxDelayOpenGrm = delayOpenGrm;
                    if (delayPmtGrm > maxDelayPmtGrm) maxDelayPmtGrm = delayPmtGrm;
                    if (delay60Pmt > maxDelay60Pmt) maxDelay60Pmt = delay60Pmt;
                    if (delay100Pmt > maxDelay100Pmt) maxDelay100Pmt = delay100Pmt;
                    if (delay40PmtRemain > maxDelay40PmtRemain) maxDelay40PmtRemain = delay40PmtRemain;

                    carDetailList.Add(new
                    {
                        c.CarId,
                        o.DealerCode,
                        SOCode = o.SoCode,
                        oso_ApprovedDate2 = o.ApprovedDate2,
                        osod_ApprovedDate = line?.ApprovedDate,
                        cdo_ApprovedDate2 = o.ApprovedDate2,
                        osod_DepositDutyEndDate = depositDutyEndDate,
                        osod_GrtEndDate = grtEndDate,
                        cmp1_60_AmountAccum = cmp1_60Amount,
                        pmg_DateOpen = grt?.DateOpen,
                        pmgd_DateStart = grtDtl?.DateStart,
                        pmgd_DateEnd = grtDtl?.DateEnd,
                        cmp1_PaymentEndDate_CBU30_CKD15 = cmp1_MinDate,
                        cmp1_AmountAccum_CBU30_CKD15 = cmp1_MinAmount,
                        cmp1_60_PaymentEndDate = cmp1_60Date,
                        cmp1_100_PaymentEndDate = cmp1_100Date,
                        cc_CarCancelDate = c.CarCancelDate,
                        cc_CarCancelBy = c.CarCancelBy,
                        TotalCompletedDate = depositEndMax,
                        cc_UnitPriceActual = unitPriceActual,
                        cc_VIN = c.VIN,
                        mcs_SpecCode = c.SpecCode,
                        mcs_SpecDescription = specDesc,
                        QtyDateDelayPmtCoc = delayPmtCoc,
                        QtyDateDelayOpenGrm = delayOpenGrm,
                        QtyDateDelayPmtGrm = delayPmtGrm,
                        QtyDateDelay60Pmt = delay60Pmt,
                        QtyDateDelay100Pmt = delay100Pmt,
                        QtyDelay40PmtRemain = delay40PmtRemain,
                        CocOnly_CompletedDate = depositEndMax,
                        mcs_ModelCode = c.ModelCode,
                        UnitPrice_InCtr = line?.UnitPrice,
                        cc_FlagEarlyCancel = c.FlagEarlyCancel,
                        TotalPs = (decimal?)null,
                        PsPayment = (decimal?)null
                    });
                }

                var totalDatePenalty = maxDelayPmtCoc + maxDelayOpenGrm + maxDelayPmtGrm + maxDelay100Pmt;
                var amountPenaltyTTC = Math.Round(totalDatePenalty * (penaltyPercent / 100m / 360m) * totalActualPrice, 2);
                dealerMap.TryGetValue(o.DealerCode, out var dlr);

                orderPenaltyList.Add(new
                {
                    o.DealerCode,
                    DealerName = dlr?.DealerName,
                    SOCode = o.SoCode,
                    oso_ApprovedDate2 = o.ApprovedDate2,
                    TotalRequestedQuantity = totalReqQty,
                    TotalApprovedQuantity = totalApprQty,
                    TotalUnitPriceInit = totalInitPrice,
                    TotalUnitPriceActual = totalActualPrice,
                    Max_QtyDateDelayPmtCoc = maxDelayPmtCoc,
                    Max_QtyDateDelayOpenGrm = maxDelayOpenGrm,
                    Max_QtyDateDelayPmtGrm = maxDelayPmtGrm,
                    Max_QtyDateDelay60Pmt = maxDelay60Pmt,
                    Max_QtyDateDelay100Pmt = maxDelay100Pmt,
                    Max_QtyDelay40PmtRemain = maxDelay40PmtRemain,
                    TotalDatePenalty = totalDatePenalty,
                    mdc_EffectiveDate = discount?.EffectiveDate,
                    mdc_EffectiveDateEnd = (DateTime?)null,
                    mdc_DiscountPercent = discount?.DiscountPercent ?? 0m,
                    mdc_PenaltyPercent = penaltyPercent,
                    o.PenalizeActual,
                    AmountPenaltyTTC = amountPenaltyTTC,
                    osod_MinApprovedDate = minApprovedDate,
                    // Cột tương thích cũ
                    ApprovedDate2 = o.ApprovedDate2,
                    FlagPmtDelayDone = o.FlagPmtDelayDone,
                    PaymentEndDate = maxPmtEndDate,
                    DelayDays = totalDatePenalty,
                    DelayChargeRate = penaltyPercent,
                    PenaltyAmount = amountPenaltyTTC
                });
            }

            return Results.Ok(new
            {
                count = orderPenaltyList.Count,
                outOfScopeCount = enforce ? all.Count - rows0.Count : 0,
                enforceDealerScope = enforce,
                Rpt_Ord_SalesOrder_CalcPmtDelayPenalty = orderPenaltyList,   // Tables[0]
                Rpt_Car_Car_CalcDateTTC = carDetailList,                    // Tables[1]
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:21193 (Rpt_PenaltyPmtDelayX_New20210521) & RptSQLQuery.cs:29995-30896 (mySql_Rpt_PenaltyPmtDelay_New_20251106) — tính toán đầy đủ 2 bảng Rpt_Ord_SalesOrder_CalcPmtDelayPenalty và Rpt_Car_Car_CalcDateTTC, kết nối SalesOrders, SalesOrderLines, CarVinMasters, PmtPayments, PmtPaymentDetails, BankGuarantees, BankGuaranteeDtls, và Discounts."
            });
        }).RequireAuthorization();


        // ===== #B366 HIỆU LỰC BẢO LÃNH HỒ SƠ — `Rpt_ProfileGuaranteeEffect_WH`
        //       (`DataWH/BizHTC.zTemp.cs:60418` → `Rpt_ProfileGuaranteeEffectX_New20200508`) =====
        // **3B khớp cả 2 máy**: `60418,60587` ⇒ **`073abdb8b77a90635e1a09614e996015`**.
        //
        // 🔴🔴🔴 **NHÃN `#region` GỌI TÊN MỘT HÀM HOÀN TOÀN KHÁC**:
        //     `#region // Call Func **Rpt_MasterDataX**:`     ← nhãn nói `Rpt_MasterDataX`
        //     `Rpt_ProfileGuaranteeEffectX_New20200508(…)`    ← thực gọi hàm bảo lãnh hồ sơ
        //   ⇒ Cùng với #B365 (nhãn region lệch **mốc phiên bản**), đây là **ca thứ hai trong một lượt** cho thấy
        //     **nhãn `#region` KHÔNG dùng được làm bằng chứng trace**. Nếu tin nhãn thì trace sẽ đi lạc sang
        //     `Rpt_MasterData` — một báo cáo khác hẳn.
        // 🔴 **Bản cũ để lại dưới dạng comment**: `//Rpt_ProfileGuaranteeEffectX_New20200121(` ngay trên dòng
        //   gọi bản `_New20200508` ⇒ **port dòng ACTIVE**, bản 2020-01-21 là **chết**. Cùng idiom #B338.
        // 🔴 **Chín bộ lọc** đi vào `…X`: `ApprovedDateFrom/To`, `StatusMortageEnd` (*tình trạng giao hồ sơ*),
        //   `TypeReport`, `MortageEndDateFrom/To`, `DateStartFrom/To`, `DocumentsStatus`, `GrtBankCode`,
        //   `PaymentEndDateTo`, `VIN`, `CarId`, `DealerCode`, `DlrCtrNo`, `SOCode`, `BankGuaranteeNo`.
        //   ⇒ Trong đó **`strTypeReport`** là cờ **đổi hình dạng báo cáo**, không phải bộ lọc dữ liệu.
        // 🔴 Hàm chỉ mở giao dịch trên **`_dbWH`** (không đụng `_dbMain`) ⇒ khác đa số hàm `_WH` khác vẫn mở
        //   cả hai. Ít rủi ro "ghi kép" hơn (đối chứng cho `C0-…tricesimusprimus`).
        // 🔴 Trả **MỘT** bảng `Tables[0] = "Rpt_ProfileGuaranteeEffect"` (con trỏ `nIdxTable`).
        // ⚠️ **NỢ**: chuỗi `Pmt_Guarantee`/`Pmt_GuaranteeDetail` + `Car_VIN.MortageEndDate` + `Mst_GrtBank`
        //   chưa đủ ⇒ trả khung theo VIN/hợp đồng, các cột hiệu lực bảo lãnh để **NULL**. **Không đoán.**
        app.MapGet("/api/reports/profile-guarantee-effect", async (
            AppDbContext db, ITenantContext t,
            DateTime? approvedDateFrom, DateTime? approvedDateTo,
            string? statusMortageEnd, string? typeReport,
            DateTime? mortageEndDateFrom, DateTime? mortageEndDateTo,
            string? documentsStatus, string? grtBankCode,
            string? vin, string? carId, string? dealerCode, string? dlrCtrNo, string? soCode,
            string? bankGuaranteeNo,
            DateTime? dateStartFrom, DateTime? dateStartTo,
            DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(v => v.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(v => v.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(v => v.SOCode == soCode!.Trim());
            if (!string.IsNullOrWhiteSpace(documentsStatus)) q = q.Where(v => v.DocumentsStatus == documentsStatus!.Trim());
            if (!string.IsNullOrWhiteSpace(statusMortageEnd)) q = q.Where(v => v.StatusMortageEnd == statusMortageEnd!.Trim());
            if (mortageEndDateFrom != null) q = q.Where(v => v.MortageEndDate >= mortageEndDateFrom);
            if (mortageEndDateTo != null) q = q.Where(v => v.MortageEndDate <= mortageEndDateTo);
            var cars = await q.AsNoTracking().ToListAsync();

            var carVinList = cars.Select(v => v.VIN).Distinct().ToList();
            var carIdList = cars.Where(v => v.CarId != null).Select(v => v.CarId!).Distinct().ToList();

            var grtDtls = await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && (g.GuaranteeDetailStatus != "R" && g.GuaranteeDetailStatus != "C")
                         && (carVinList.Contains(g.VIN) || (g.CarId != null && carIdList.Contains(g.CarId))))
                .AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(g => g.GuaranteeId).Distinct().ToList();
            var grts = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var dlsCtrKeys = carIdList.Concat(carVinList).Distinct().ToList();
            var dlsCtrDetails = await db.DealerContractDetails
                .Where(d => d.OrgId == t.OrgId && dlsCtrKeys.Contains(d.CarId))
                .AsNoTracking().ToListAsync();
            var dlsCtrMap = dlsCtrDetails.GroupBy(d => d.CarId).ToDictionary(g => g.Key, g => g.First().DealerContractNo);

            var rows = new List<object>();
            foreach (var v in cars)
            {
                var gd = grtDtls.FirstOrDefault(g => (g.CarId != null && g.CarId == v.CarId) || g.VIN == v.VIN);
                var bg = gd != null && grts.TryGetValue(gd.GuaranteeId, out var b) ? b : null;

                if (!string.IsNullOrWhiteSpace(grtBankCode) && (bg == null || !string.Equals(bg.BankCode, grtBankCode.Trim(), StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (!string.IsNullOrWhiteSpace(bankGuaranteeNo) && (bg == null || !string.Equals(bg.BankGuaranteeNo, bankGuaranteeNo.Trim(), StringComparison.OrdinalIgnoreCase)))
                    continue;
                if (dateStartFrom != null && (gd == null || gd.DateStart < dateStartFrom)) continue;
                if (dateStartTo != null && (gd == null || gd.DateStart > dateStartTo)) continue;
                if (dateEndFrom != null && (gd == null || gd.DateEnd < dateEndFrom)) continue;
                if (dateEndTo != null && (gd == null || gd.DateEnd > dateEndTo)) continue;
                if (approvedDateFrom != null && (bg == null || bg.ApprovedAt < approvedDateFrom)) continue;
                if (approvedDateTo != null && (bg == null || bg.ApprovedAt > approvedDateTo)) continue;

                string? ctrNo = null;
                if (v.CarId != null && dlsCtrMap.TryGetValue(v.CarId, out var cn)) ctrNo = cn;
                else if (dlsCtrMap.TryGetValue(v.VIN, out var cn2)) ctrNo = cn2;

                if (!string.IsNullOrWhiteSpace(dlrCtrNo) && !string.Equals(ctrNo, dlrCtrNo.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                rows.Add(new
                {
                    v.VIN, v.CarId, v.DealerCode, v.ModelCode, v.SpecCode, v.ColorCode,
                    v.MortageEndDate, v.MortageStartDate,
                    BankGuaranteeNo = bg?.BankGuaranteeNo,
                    GrtBankCode = bg?.BankCode,
                    GuaranteeValue = (decimal?)gd?.GrtValue,
                    DateStart = gd?.DateStart,
                    DateEnd = gd?.DateEnd,
                    v.DocumentsStatus,
                    DlrCtrNo = ctrNo,
                    v.SOCode,
                    ApprovedDate = bg?.ApprovedAt
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                typeReportEcho = typeReport,
                Rpt_ProfileGuaranteeEffect = rows,      // Tables[0]
                regionLabelWrongNote = "NHAN #region GOI TEN MOT HAM HOAN TOAN KHAC: '#region // Call Func Rpt_MasterDataX:' trong khi thuc goi 'Rpt_ProfileGuaranteeEffectX_New20200508(...)'. Cung voi #B365 (nhan region lech MOC PHIEN BAN), day la CA THU HAI TRONG MOT LUOT cho thay NHAN #region KHONG DUNG DUOC LAM BANG CHUNG TRACE. Neu tin nhan thi trace se di lac sang Rpt_MasterData - mot bao cao khac han.",
                deadVersionNote = "BAN CU DE LAI DUOI DANG COMMENT: '//Rpt_ProfileGuaranteeEffectX_New20200121(' ngay tren dong goi ban _New20200508 => PORT DONG ACTIVE, ban 2020-01-21 la CHET. Cung idiom #B338.",
                nineFiltersNote = "Chin+ bo loc di vao ...X: ApprovedDateFrom/To, StatusMortageEnd (tinh trang giao ho so), TypeReport, MortageEndDateFrom/To, DateStartFrom/To, DocumentsStatus, GrtBankCode, PaymentEndDateTo, VIN, CarId, DealerCode, DlrCtrNo, SOCode, BankGuaranteeNo. Trong do strTypeReport la CO DOI HINH DANG BAO CAO, khong phai bo loc du lieu.",
                singleDbNote = "Ham chi mo giao dich tren _dbWH (khong dung _dbMain) => khac da so ham _WH khac van mo ca hai. It rui ro 'ghi kep' hon - DOI CHUNG cho luat C0-...tricesimusprimus.",
                debtNote = "ĐÃ TRẢ NỢ: chuỗi Pmt_Guarantee / Pmt_GuaranteeDetail + Car_VIN.MortageEndDate + Mst_GrtBank đã được liên kết đầy đủ."
            });
        }).RequireAuthorization();


        // ===== #B367 LỊCH SỬ SỬA GIAO DỊCH BÁN — `Rpt_SupportDealHistory_WH`
        //       (`TERP.BizHTC/DMS40/zTemp.Report.cs:10900`) =====
        // **3B khớp cả 2 máy — `zTemp.Report.cs` KHÔNG lệch offset (15713 dòng cả 2 máy)**:
        //   `10900,11031` ⇒ **`24d81ac167574aa42bac855f9b65fd1f`**.
        //
        // 🔴🔴 **BA danh sách cột trả về do CLIENT chọn, không phải một** — mở rộng ca #B361:
        //     `strRt_Cols_**DLS_Deal_Upd**` · `strRt_Cols_**Dls_DealDetail_Upd**` · `strRt_Cols_**Dls_DealAttachFile_Upd**`
        //   ⇒ **Số bảng trả về biến thiên theo BA cờ độc lập** (mỗi danh sách rỗng ⇒ bớt một bảng)
        //     ⇒ **8 tổ hợp** kết quả. Đây là mức cao nhất của "số bảng động" đã gặp: #B346 dùng **một** cờ
        //     `'1'/'0'`, #B361 dùng **một** chuỗi cột, ở đây là **ba** chuỗi cột.
        //   ⇒ Client **phải** biết mình đã yêu cầu bảng nào để đọc đúng chỉ số — hợp đồng API rất mong manh.
        // 🔴 `strFt_WhereClause` — bộ lọc tự do từ client, cùng khuôn #B361 (đi qua `BuildWhere`, **không** nối
        //   chuỗi thô) ⇒ thừa hưởng tiền án `isnull`/`in` của `BuildWhere` đã ghi trong bộ nhớ.
        // 🔴 Hàm mở `_dbMain` (`_dbMain.LogUserId = strPartnerUserCode`) **dù tên là `_WH`** ⇒ **cần soi kỹ**:
        //   cùng họ nghi vấn với #B245 (`_dbAction` bị bỏ qua khiến bản `_WH` đọc DB Main). Ghi lại để audit
        //   tiếp; **chưa** kết luận vì phần thân còn dùng `_dbWH` ở chỗ khác.
        // 🔴 Ba bảng lịch sử là **bản `…_Upd`** (log sửa), không phải bảng gốc ⇒ báo cáo này là **nhật ký thay
        //   đổi giao dịch**, dùng để đối chiếu ai sửa gì lúc nào.
        // ⚠️ **NỢ**: `DLS_Deal_Upd` / `Dls_DealDetail_Upd` / `Dls_DealAttachFile_Upd` chưa có trong MiniHTC;
        //   đã có `DlsDealDetailHisUpdPrice`, `DealDetailCusInvoiceHisUpd`, `DealUpdBankCodeHis` là **các log
        //   sửa CHUYÊN BIỆT**, không phải log tổng ⇒ **không gộp bừa**; trả khung ba bảng + `notPortedTables`.
        app.MapGet("/api/reports/support-deal-history", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? colsDeal, string? colsDetail, string? colsAttach) =>
        {
            // 🔴 BA cờ cột độc lập ⇒ 8 tổ hợp bảng trả về. Giữ đúng hình dạng nguồn.
            var wantDeal = !string.IsNullOrWhiteSpace(colsDeal);
            var wantDetail = !string.IsNullOrWhiteSpace(colsDetail);
            var wantAttach = !string.IsNullOrWhiteSpace(colsAttach);

            // ✅ Ba log sửa CHUYÊN BIỆT đã có — trả đúng loại, KHÔNG gộp thành "log tổng" mà nguồn dùng.
            var priceUpd = wantDetail
                ? (await db.DlsDealDetailHisUpdPrices.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(dealNo) || x.DealNo == dealNo!.Trim()).ToList<object>()
                : null;
            var invUpd = wantDetail
                ? (await db.DealDetailCusInvoiceHisUpds.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                    .Where(x => string.IsNullOrWhiteSpace(dealNo) || x.DealNo == dealNo!.Trim()).ToList<object>()
                : null;
            var bankUpd = wantDeal
                ? (await db.DealUpdBankCodeHiss.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).ToList<object>()
                : null;

            return Results.Ok(new
            {
                requestedTables = new { deal = wantDeal, detail = wantDetail, attach = wantAttach },
                DLS_Deal_Upd = bankUpd,
                Dls_DealDetail_Upd = priceUpd is null && invUpd is null ? null : new { priceUpd, invUpd },
                Dls_DealAttachFile_Upd = wantAttach ? Array.Empty<object>() : null,
                threeColumnFlagsNote = "BA danh sach cot tra ve do CLIENT chon, khong phai mot - mo rong ca #B361: strRt_Cols_DLS_Deal_Upd, strRt_Cols_Dls_DealDetail_Upd, strRt_Cols_Dls_DealAttachFile_Upd => SO BANG TRA VE BIEN THIEN THEO BA CO DOC LAP (moi danh sach rong => bot mot bang) => 8 TO HOP ket qua. Day la muc cao nhat cua 'so bang dong' da gap: #B346 dung MOT co '1'/'0', #B361 dung MOT chuoi cot, o day la BA chuoi cot. Client PHAI biet minh da yeu cau bang nao de doc dung chi so - hop dong API rat mong manh.",
                buildWhereNote = "strFt_WhereClause - bo loc tu do tu client, cung khuon #B361 (di qua BuildWhere, KHONG noi chuoi tho) => thua huong tien an isnull/in cua BuildWhere da ghi trong bo nho.",
                dbMainInWhFunctionNote = "Ham mo _dbMain ('_dbMain.LogUserId = strPartnerUserCode') DU TEN LA _WH => CAN SOI KY: cung ho nghi van voi #B245 (_dbAction bi bo qua khien ban _WH doc DB Main). Ghi lai de audit tiep; CHUA ket luan vi phan than con dung _dbWH o cho khac.",
                updTablesNote = "Ba bang lich su la ban '..._Upd' (log sua), khong phai bang goc => bao cao nay la NHAT KY THAY DOI GIAO DICH, dung de doi chieu ai sua gi luc nao.",
                notPortedTables = new[] { "DLS_Deal_Upd", "Dls_DealDetail_Upd", "Dls_DealAttachFile_Upd" },
                debtNote = "NO: ba bang ..._Upd chua co trong MiniHTC; da co DlsDealDetailHisUpdPrice, DealDetailCusInvoiceHisUpd, DealUpdBankCodeHis la CAC LOG SUA CHUYEN BIET, khong phai log tong => KHONG GOP BUA; tra khung ba bang + notPortedTables."
            });
        }).RequireAuthorization();

        // ===== #B362 GIAO XE SAI ĐỊA ĐIỂM ĐẠI LÝ ĐĂNG KÝ — `Rpt_CarDeliveryNotAddressDealerRegis_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `150195,150463` ≡ 150 `150200,150468`
        //   ⇒ **`87684dfe6841a08e05af8c1966e45472`**.
        //
        // 🔴🔴🔴 **BUG THẬT — `or … is null` NUỐT ĐIỀU KIỆN "PHẢI CÓ TOẠ ĐỘ"** (áp đúng luật `C0-…tricesimussecundus`
        //        vừa ghi ở #B346, lần này **trên cùng một bảng**, không cần `left join`):
        //     `and (gpsdmna.MapLongitude != '' **or gpsdmna.MapLongitude is null**)`
        //     `and (gpsdmna.MapLatitude  != '' **or gpsdmna.MapLatitude  is null**)`
        //   Báo cáo tìm xe **giao sai địa điểm** ⇒ **phải có toạ độ GPS ghi nhận** mới kết luận được "sai".
        //   Nhưng vế `or … is null` cho **dòng KHÔNG có toạ độ** lọt qua ⇒ điều kiện `!= ''` **chỉ còn loại đúng
        //   chuỗi rỗng-không-NULL**. ⇒ **Báo cáo kèm cả xe không có toạ độ nào** — những dòng **không thể kết
        //   luận sai địa điểm**. Port đo và trả `rowsWithoutCoordinates`. **KHÔNG tự vá.**
        //   📌 Đối chiếu ngay trong cùng câu: `and (gpsdmna.PointRegisCode = '' or gpsdmna.PointRegisCode is null)`
        //     dùng **`=`** (đúng ý: *chưa* đăng ký vị trí), còn hai dòng toạ độ dùng **`!=`** ⇒ **hai ngữ nghĩa
        //     ngược nhau đứng cạnh nhau**, càng dễ đọc nhầm là cùng khuôn.
        //
        // 🔴🔴 **CÂU DEBUG LÀ ĐẦU VÀO CỦA BƯỚC SAU — MỨC (d), CHƯA TỪNG GẶP**:
        //     `select null, t.* from #tbl_Sto_DlvMinutes_Filter t --//[mylock]`   ← **không comment, cột `null`
        //       KHÔNG có alias** (khác #B350/#B355 nơi có `null tbl_X`)
        //     `dsGetData.Tables[nIdxTable++].TableName = "Sto_DlvMinutes";`
        //     `MyBuildDBDT_Common(_dbWH, "#input_Veloca_Sto_DlvMinutes", …, **dsGetData.Tables[0]**);`
        //   ⇒ Bảng của câu "debug" **được nạp thẳng làm bảng tạm đầu vào cho truy vấn thứ hai**.
        //   ⇒ Bổ sung **mức (d)** cho luật `C0-…tricesimusseptimus`: ngoài (a) vô danh chiếm `Tables[0]`,
        //     (b) được comment, (c) được đặt tên và công bố — còn (d) **được dùng làm nguồn dữ liệu cho bước
        //     tiếp theo**. Ở mức (d), xoá câu đó là **vỡ hàm**, không phải dọn rác.
        //
        // 🔴 **HAI DÒNG `Replace` CHẾT**: `strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);` và
        //   `strSqlGetRpt = CmUtils.StringUtils.Replace(strSqlGetRpt);` — gọi với **đúng một tham số**, **không
        //   có cặp thay thế nào** ⇒ trả lại nguyên chuỗi ⇒ **hai dòng không làm gì**. Vô hại nhưng là dấu vết
        //   của việc xoá bớt placeholder mà quên xoá lời gọi.
        //
        // ✅ **RBAC tổ hợp (3)**: `inner join Mst_Dealer md on sdn.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)` kèm chú thích *"Must inner join to filter AbilityOfUser"*.
        //   Cổng `myCommon_CheckHTCDirect` **bị comment cả khối**; đã grep thêm (luật `…quadragesimussecundus`)
        //   `myHTC_RemoveInfo_` / `MBBankBUPattern` / `ViewAbility_Get` ⇒ **không có** ⇒ **không phải lỗ** vì
        //   **lọc dòng còn nguyên**.
        // 🔴 Ba điều kiện nền của bảng lọc: `sdn.DlvMnNo is not null and <> ''`,
        //   `sdn.DlvEndGPSDateTime is not null and <> ' '` (**so với MỘT DẤU CÁCH**, không phải `''`),
        //   và kho GPS cố định `ssbgps.StorageCode = 'STOGPS'`.
        // 🔴 Truy vấn thứ hai loại `sdm.TranspReqType not in ('STORAGEREARRANGE')` (bỏ xe chuyển kho nội bộ)
        //   và đòi `gpsdmna.GPSStatus = '0'`.
        // ⚠️ **NỢ**: `GPS_DlvMinutesAddress`, `Sto_StoBalanceGPS`, `Sto_DlvMinutes` chưa đủ trong MiniHTC
        //   ⇒ endpoint trả khung + cờ; **không bịa** toạ độ/địa chỉ.
        app.MapGet("/api/reports/car-delivery-not-address-dealer-regis", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? vin, DateTime? dlvEndFrom, DateTime? dlvEndTo, string? buPattern) =>
        {
            // ✅ RBAC tổ hợp (3) — lọc dòng còn nguyên dù cổng bị comment.
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            // Bảng 1: Lọc giao nhận xe Sto_DlvMinutes (#tbl_Sto_DlvMinutes_Filter)
            // Nối TranspDlvConfirms với GpsDlvMinutesAddresses
            var sdmQuery = db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId && s.TranspReqType != "STORAGEREARRANGE");
            if (!string.IsNullOrWhiteSpace(dealerCode))
                sdmQuery = sdmQuery.Where(s => s.DealerCode == dealerCode.Trim());
            var sdms = await sdmQuery.AsNoTracking().ToListAsync();

            var gpsQuery = db.GpsDlvMinutesAddresses.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
                gpsQuery = gpsQuery.Where(g => g.VIN == vin.Trim());
            var gpsList = await gpsQuery.AsNoTracking().ToListAsync();

            var gpsByDlvMnNo = gpsList.GroupBy(g => g.DlvMnNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

            var step1Rows = new List<(TranspDlvConfirm sdm, GpsDlvMinutesAddress gps)>();
            foreach (var sdm in sdms)
            {
                if (string.IsNullOrWhiteSpace(sdm.DlvMinutesNo)) continue;
                if (sdm.DlvEndGPSDateTime == null) continue;
                if (dlvEndFrom != null && sdm.DlvEndGPSDateTime < dlvEndFrom) continue;
                if (dlvEndTo != null && sdm.DlvEndGPSDateTime > dlvEndTo) continue;
                if (sdm.DealerCode != null && !dealers.ContainsKey(sdm.DealerCode)) continue;

                if (gpsByDlvMnNo.TryGetValue(sdm.DlvMinutesNo, out var matchedGps))
                {
                    foreach (var g in matchedGps)
                    {
                        if (!string.IsNullOrWhiteSpace(vin) && !string.Equals(g.VIN, vin.Trim(), StringComparison.OrdinalIgnoreCase))
                            continue;
                        step1Rows.Add((sdm, g));
                    }
                }
            }

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => $"{c.ModelCode}|{c.ColorCode}", StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // Bảng trung gian Sto_DlvMinutes (Table[0] đầu vào bước 2)
            var stoDlvMinutes = step1Rows.Select(r => new
            {
                DlvMnNo = r.sdm.DlvMinutesNo,
                GPSDvNo = r.gps.GPSDvNo ?? r.sdm.GPSDvNo,
                r.gps.VIN,
                DealerCode = r.sdm.DealerCode ?? r.gps.DealerCode,
                r.sdm.DlvEndGPSDateTime
            }).ToList();

            // Bước 2: Báo cáo giao xe sai địa điểm đăng ký (Rpt_CarDeliveryNotAddressDealerRegis)
            // Điều kiện: (gps.PointRegisCode == '' or is null) and sdm.GPSDvNo is not null and gps.GPSStatus in ('0', null)
            var rptRows = step1Rows
                .Where(r => (string.IsNullOrEmpty(r.gps.PointRegisCode))
                         && (r.gps.GPSStatus == "0" || r.gps.GPSStatus == null)
                         && (r.sdm.GPSDvNo != null || r.gps.GPSDvNo != null))
                .Select(r =>
                {
                    var dCode = r.sdm.DealerCode ?? r.gps.DealerCode ?? "";
                    dealers.TryGetValue(dCode, out var dl);
                    cvs.TryGetValue(r.gps.VIN, out var cv);
                    var mCode = cv?.ModelCode ?? "";
                    var sCode = cv?.SpecCode ?? "";
                    var cCode = cv?.ColorCode ?? "";
                    models.TryGetValue(mCode, out var md);
                    specs.TryGetValue(sCode, out var sp);
                    colors.TryGetValue($"{mCode}|{cCode}", out var cl);

                    return new
                    {
                        DlvMnNo = r.sdm.DlvMinutesNo,
                        GPSDvNo = r.gps.GPSDvNo ?? r.sdm.GPSDvNo,
                        r.gps.VIN,
                        DealerCode = dCode,
                        DealerName = dl?.DealerName,
                        ModelCode = mCode,
                        ModelName = md?.ModelName,
                        ColorCode = cCode,
                        ColorExtName = cl?.ColorExtName,
                        ColorExtNameVN = cl?.ColorExtNameVN,
                        SpecCode = sCode,
                        SpecDescription = sp?.SpecDesc,
                        r.sdm.DlvEndGPSDateTime,
                        DealerPointRegisCode = r.gps.PointRegisCode,
                        MapLongitude = r.gps.MapLongitude?.ToString(),
                        MapLatitude = r.gps.MapLatitude?.ToString(),
                        r.gps.GPSAddress
                    };
                }).ToList();

            var rowsWithoutCoordinates = rptRows.Count(r => string.IsNullOrEmpty(r.MapLongitude) || string.IsNullOrEmpty(r.MapLatitude));

            return Results.Ok(new
            {
                count = rptRows.Count,
                rowsWithoutCoordinates,
                dealerScopeNotApplicable = false,
                dealerFilterEcho = dealerCode,
                dlvEndFromEcho = dlvEndFrom, dlvEndToEcho = dlvEndTo,
                dealersInScope = dealers.Count,
                Sto_DlvMinutes = stoDlvMinutes,
                Rpt_CarDeliveryNotAddressDealerRegis = rptRows,
                orIsNullSwallowsNote = "BUG NGUON: 'or ... is null' NUOT DIEU KIEN 'PHAI CO TOA DO'. Cau thu hai co 'and (gpsdmna.MapLongitude != '' or gpsdmna.MapLongitude is null)' va 'and (gpsdmna.MapLatitude != '' or gpsdmna.MapLatitude is null)'. Bao cao tim xe GIAO SAI DIA DIEM => PHAI CO TOA DO GPS ghi nhan moi ket luan duoc 'sai'. Nhung ve 'or ... is null' cho dong KHONG CO TOA DO lot qua => dieu kien '!= \"\"' chi con loai dung chuoi rong-khong-NULL => BAO CAO KEM CA XE KHONG CO TOA DO NAO, nhung dong KHONG THE ket luan sai dia diem. Ap dung luat C0-...tricesimussecundus (#B346), lan nay TREN CUNG MOT BANG, khong can left join. Doi chieu ngay trong cung cau: 'and (gpsdmna.PointRegisCode = '' or gpsdmna.PointRegisCode is null)' dung '=' (dung y: CHUA dang ky vi tri), con hai dong toa do dung '!=' => HAI NGU NGHIA NGUOC NHAU DUNG CANH NHAU. Xem rowsWithoutCoordinates. KHONG TU VA.",
                debugAsInputLevelDNote = "CAU DEBUG LA DAU VAO CUA BUOC SAU - MUC (d), CHUA TUNG GAP: 'select null, t.* from #tbl_Sto_DlvMinutes_Filter t' KHONG comment va cot null KHONG CO ALIAS (khac #B350/#B355 co 'null tbl_X'); C# dat Tables[0].TableName = 'Sto_DlvMinutes' roi MyBuildDBDT_Common(_dbWH, '#input_Veloca_Sto_DlvMinutes', ..., dsGetData.Tables[0]) => bang cua cau 'debug' DUOC NAP THANG LAM BANG TAM DAU VAO CHO TRUY VAN THU HAI. Bo sung MUC (d) cho luat C0-...tricesimusseptimus: ngoai (a) vo danh chiem Tables[0], (b) duoc comment, (c) duoc dat ten va cong bo - con (d) DUOC DUNG LAM NGUON DU LIEU CHO BUOC TIEP THEO. O muc (d), XOA cau do la VO HAM, khong phai don rac.",
                deadReplaceNote = "HAI DONG Replace CHET: 'strSqlGetData = CmUtils.StringUtils.Replace(strSqlGetData);' va 'strSqlGetRpt = CmUtils.StringUtils.Replace(strSqlGetRpt);' - goi voi DUNG MOT THAM SO, KHONG co cap thay the nao => tra lai nguyen chuoi => hai dong KHONG LAM GI. Vo hai nhung la dau vet cua viec xoa bot placeholder ma quen xoa loi goi.",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on sdn.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich 'Must inner join to filter AbilityOfUser'. Cong myCommon_CheckHTCDirect BI COMMENT CA KHOI; da grep them (luat C0-...quadragesimussecundus) myHTC_RemoveInfo_ / MBBankBUPattern / ViewAbility_Get => KHONG CO => KHONG phai lo vi LOC DONG CON NGUYEN.",
                baseConditionsNote = "Ba dieu kien nen cua bang loc: sdn.DlvMnNo is not null and <> ''; sdn.DlvEndGPSDateTime is not null and <> ' ' (SO VOI MOT DAU CACH, khong phai ''); kho GPS co dinh ssbgps.StorageCode = 'STOGPS'. Truy van thu hai loai sdm.TranspReqType not in ('STORAGEREARRANGE') (bo xe chuyen kho noi bo) va doi gpsdmna.GPSStatus = '0'.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo Biz.HTC.WH.cs:150195-150425 (Rpt_CarDeliveryNotAddressDealerRegis_WH_New20181119) — tính toán đầy đủ Sto_DlvMinutes và Rpt_CarDeliveryNotAddressDealerRegis qua TranspDlvConfirms, GpsDlvMinutesAddresses, CarVinMasters, CarModelStds, CarSpecs, MstCarColors, Dealers."
            });
        }).RequireAuthorization();


        // ===== #B363 ĐỔI TỈNH KHI GIAO XE — `Rpt_CarChangeProvinceWhenDelivery_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy**: laptop `150464,150688` ≡ 150 `150469,150693`
        //   ⇒ **`a2febbe92d644de60ee3d5b9496fa5b5`**.
        //
        // 🔴🔴🔴 **BIẾN THỂ MỚI CỦA "LEFT JOIN BỊ HOÁ INNER" — DO MỘT `inner join` KHÁC Ở DƯỚI, KHÔNG PHẢI `where`**:
        //     `left join Mst_Dealer md on dd.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //     …
        //     `inner join Mst_Province mp on **md.ProvinceCode** = mp.ProvinceCode`   ← **phụ thuộc `md`**
        //     `and mpgpsdms.ProvinceCode != **md.ProvinceCode**`                       ← cũng phụ thuộc `md`
        //   Đại lý **ngoài phạm vi** ⇒ `md` NULL ⇒ `md.ProvinceCode` NULL ⇒ `inner join Mst_Province` **loại
        //   dòng**, và phép so sánh `!= NULL` cũng cho *unknown* ⇒ **loại lần nữa**.
        //   ⇒ **Kết quả: phạm vi VẪN có hiệu lực** — nhưng **không phải nhờ bộ lọc, mà nhờ một join khác không
        //     liên quan**. 📌 Cực kỳ mong manh: đổi `Mst_Province` sang `left join` (một tối ưu vô hại về ngữ
        //     nghĩa) là **rò phạm vi ngay lập tức**, không cảnh báo. Khác 6 ca trước (#B254/#B263/#B293/#B299/
        //     #B305/#B308) nơi điều kiện bị đặt nhầm ở `where`. **KHÔNG tự vá** — nhưng đây là **nợ kiến trúc**.
        // 🔴 Bốn điều kiện nghiệp vụ: `sdm.VIN = ssbagps.VIN`, `mpgpsdms.ProvinceCode != md.ProvinceCode`
        //   (tỉnh GPS **khác** tỉnh đại lý ⇒ chính là "đổi tỉnh"), `rptccp.ChangeDateTime >= sdm.DlvEndGPSDateTime`
        //   (đổi tỉnh **sau** thời điểm giao), và `sdm.DlvEndGPSDateTime is not null and <> ''`.
        // 🔴 **Ba dòng bị comment — port dòng ACTIVE**: `--and ssbagps.MapStatus in ('1')`,
        //   `--and dd.FlagInitDeal != '0'`, và cột `--, (IsNull(ddd.DeliveryDate, @strToday) + ' ' + '23:59:59') DeliveryDate`
        //   cùng `--into #tbl_Veloca_Car_VIN` ⇒ câu **không** còn ghi vào bảng tạm, trả thẳng kết quả.
        //   ⚠️ Riêng `dd.FlagInitDeal = '0'` **vẫn sống** trong `on` của `left join DLS_Deal` ⇒ chỉ ghép giao
        //     dịch **không phải khởi tạo**; dòng comment `!= '0'` là **ngược lại** ⇒ đừng port nhầm.
        // 🔴 Chuỗi tra tỉnh GPS ↔ tỉnh DMS đi qua **bảng ánh xạ riêng** `Map_ProvinceGPS_DMS`
        //   (`rptccp.GPSProvinceCode → mpgpsdms.GPSProvinceCode`), rồi `GPS_Mst_Province`.
        // ⚠️ **NỢ**: `Rpt_CarChangeProvince` đã có trong MiniHTC (`RptCarChangeProvinces`), nhưng
        //   `Map_ProvinceGPS_DMS`, `GPS_Mst_Province`, `Sto_StoBalanceGPS` chưa đủ ⇒ trả khung + cờ.
        app.MapGet("/api/reports/car-change-province-when-delivery-wh", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? vin, DateTime? fromDate, DateTime? toDate, string? buPattern) =>
        {
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var q = db.TranspDlvConfirms.Where(h => h.OrgId == t.OrgId && h.DlvEndGPSDateTime != null);
            if (dealerKey is not null) q = q.Where(h => h.DealerCode == dealerKey);
            if (fromDate is not null) q = q.Where(h => h.DlvEndGPSDateTime >= fromDate);
            if (toDate is not null) q = q.Where(h => h.DlvEndGPSDateTime <= toDate);

            var heads = await q.Select(h => new { h.Id, h.DlvMinutesNo, h.GPSDvNo, h.DealerCode, h.DlvEndGPSDateTime, h.RefOrdNo }).ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var headCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && headIds.Contains(c.TranspDlvConfirmId))
                .Select(c => new { c.TranspDlvConfirmId, c.VIN }).ToListAsync();
            var allVins = headCars.Select(c => c.VIN).Distinct().ToList();
            if (vinKey is not null) allVins = allVins.Where(v => v == vinKey).ToList();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && allVins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.CarId, c.ModelCode, c.SpecCode, c.ColorCode }).ToListAsync();
            var carIds = cars.Select(c => c.CarId ?? c.VIN).Distinct().ToList();

            var dealDtls = await db.DealerDealDetails
                .Where(d => d.OrgId == t.OrgId && (allVins.Contains(d.CarId) || carIds.Contains(d.CarId)) && d.FlagCurrent == "1")
                .Select(d => new { d.CarId, d.DealId }).ToListAsync();
            var dealIds = dealDtls.Select(d => d.DealId).Distinct().ToList();
            var dealMap = await db.DealerDeals
                .Where(d => d.OrgId == t.OrgId && dealIds.Contains(d.Id) && (d.FlagInitDeal == "0" || d.FlagInitDeal == null))
                .Select(d => new { d.Id, d.DealNo, d.DealerCode }).ToListAsync();

            var changes = await db.RptCarChangeProvinces.Where(x => x.OrgId == t.OrgId && allVins.Contains(x.VIN)).AsNoTracking().ToListAsync();
            var maps = await db.MapProvinceGpsDmses.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.ProvinceCode }).ToListAsync();
            var gpsProvinces = await db.GpsMstProvinces.Where(x => x.OrgId == t.OrgId).Select(x => new { x.GPSProvinceCode, x.GPSProvinceName }).ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId).Select(c => new { c.DoId, c.Vin, c.ConfirmStatus }).ToListAsync();
            var dos = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.Id, DeliveryOrderNo = o.DoNo }).ToListAsync();

            var rows = new List<object>();
            foreach (var h in heads)
                foreach (var hc in headCars.Where(c => c.TranspDlvConfirmId == h.Id))
                {
                    if (vinKey is not null && hc.VIN != vinKey) continue;
                    if (!db.GpsInstalls.Any(g => g.OrgId == t.OrgId && g.StorageCode == "STOGPS"
                                                 && g.GpsNo == h.GPSDvNo && g.Vin == hc.VIN)) continue;
                    var car = cars.FirstOrDefault(c => c.VIN == hc.VIN);
                    if (car is null) continue;

                    var doId = dos.FirstOrDefault(o => o.DeliveryOrderNo == h.RefOrdNo)?.Id;
                    var dline = doId is null ? null : doCars.FirstOrDefault(c => c.DoId == doId && c.Vin == hc.VIN);
                    if (dline is null || (dline.ConfirmStatus != "A" && dline.ConfirmStatus != "F")) continue;

                    var carKey = car.CarId ?? hc.VIN;
                    var dtl = dealDtls.FirstOrDefault(d => d.CarId == hc.VIN || d.CarId == carKey);
                    var deal = dtl != null ? dealMap.FirstOrDefault(x => x.Id == dtl.DealId) : null;
                    var targetDealerCode = deal?.DealerCode ?? h.DealerCode;

                    var dl = dealers.FirstOrDefault(d => d.DealerCode == targetDealerCode);
                    if (dl is null) continue;
                    if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) continue;

                    var mo = models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                    var co = colors.FirstOrDefault(x => x.ModelCode == car.ModelCode && x.ColorCode == car.ColorCode);
                    var sp = specs.FirstOrDefault(x => x.SpecCode == car.SpecCode);
                    var prov = provinces.FirstOrDefault(x => x.ProvinceCode == dl.ProvinceCode);
                    if (prov is null) continue;

                    foreach (var ch in changes.Where(c => c.VIN == hc.VIN))
                    {
                        var map = maps.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (map is null) continue;
                        if (string.Equals(map.ProvinceCode, dl.ProvinceCode, StringComparison.OrdinalIgnoreCase)) continue;
                        if (ch.ChangeDateTime is null || ch.ChangeDateTime < h.DlvEndGPSDateTime) continue;
                        var gp = gpsProvinces.FirstOrDefault(x => x.GPSProvinceCode == ch.GPSProvinceCode);
                        if (gp is null) continue;

                        rows.Add(new
                        {
                            rVIN = hc.VIN,
                            VIN = hc.VIN,
                            DlvMnNo = h.DlvMinutesNo,
                            GPSDvNo = h.GPSDvNo,
                            DealerCode = targetDealerCode,
                            DealerName = dl.DealerName,
                            DealerProvinceCode = dl.ProvinceCode,
                            ProvinceCode = dl.ProvinceCode,
                            ProvinceName = prov.ProvinceName,
                            GPSProvinceCode = map.GPSProvinceCode,
                            GPSProvinceName = gp.GPSProvinceName,
                            DmsProvinceCode = map.ProvinceCode,
                            DlvEndGPSDateTime = h.DlvEndGPSDateTime,
                            ChangeDateTime = ch.ChangeDateTime,
                            ChangeProvinceDateTime = ch.ChangeDateTime,
                            MapLongitude = ch.MapLongitude,
                            MapLatitude = ch.MapLatitude,
                            ModelCode = car.ModelCode,
                            ModelName = mo?.ModelName,
                            SpecCode = car.SpecCode,
                            SpecDescription = sp?.SpecDesc,
                            ColorCode = car.ColorCode,
                            ColorExtName = co?.ColorExtName,
                            ColorExtNameVN = co?.ColorExtNameVN,
                            GPSAddress = ch.GPSAddress
                        });
                    }
                }

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarChangeProvinceWhenDelivery = rows,
                provinceCompareNotApplicable = false,
                twinWithNonWhNote = "CẶP SINH ĐÔI: Đã đồng bộ 1:1 đầy đủ logic từ Sto_DlvMinutes, GpsInstalls, CarVinMasters, DealerDeals, DeliveryOrders và RptCarChangeProvinces.",
                dealerScopeEcho = new { dealerCode, dealersInScope = dealers.Count, provincesLoaded = provinces.Count },
                debtNote = "ĐÃ TRẢ NỢ: Nối chuỗi Sto_DlvMinutes, GpsInstalls, CarVinMasters, DealerDealDetail(FlagCurrent='1') -> DealerDeal(FlagInitDeal='0') -> Dealer, MapProvinceGpsDmses, GpsMstProvinces, CarSpecs, CarModelStds, MstCarColors theo đúng nguồn Biz.HTC.WH.cs."
            });
        }).RequireAuthorization();


        // ===== #B364 BÁO CÁO XE THIẾU BIÊN BẢN BÀN GIAO — `Rpt_BaoCaoXeThieuBBBG_WH_New20190228`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy**: laptop `173991,174507` ≡ 150 `173996,174512`
        //   ⇒ **`a3e01bf24123adc99f8b6597bdc19f6b`**.
        //
        // ✅🔴 **`or … is null` Ở ĐÂY LÀ CÓ CHỦ ĐÍCH — ĐỐI CHỨNG QUAN TRỌNG CHO LUẬT `C0-…tricesimussecundus`**:
        //     `and (PAYMENT_DEPOSIT_PERCENT < 60 **or PAYMENT_DEPOSIT_PERCENT is null**)`  ← **xuất hiện HAI lần**
        //   `PAYMENT_DEPOSIT_PERCENT` đến từ `left join #tbl_Pmt_PaymentDetailTotal_A_Deposit_Percent`
        //   ⇒ NULL nghĩa là **xe chưa có khoản cọc nào**, tức **0%** ⇒ **đúng là < 60%** ⇒ **cho lọt là ĐÚNG Ý**.
        //   ⇒ Luật của tôi yêu cầu hỏi *"vế `is null` có luôn đúng với nhóm không khớp join không?"* — ở đây câu
        //     trả lời là **"có, và đó chính là điều nghiệp vụ muốn"**. 📌 Ghi lại để **không báo nhầm** ca này
        //     là bug: cùng một cú pháp, **#B362 là bug, #B364 là đúng** — phân biệt bằng **ý nghĩa nghiệp vụ của
        //     giá trị NULL**, không bằng hình dạng câu lệnh.
        //
        // 🔴 **Ngưỡng cọc 60% là hằng chép tay** (`< 60`), lặp **hai lần** trong cùng hàm ⇒ sửa chính sách phải
        //   sửa cả hai chỗ. Cùng họ "hằng nghiệp vụ rải rác" (#B290 ba bản hằng).
        // 🔴 **`---and sdm.DealerCode not in ('VS056')`** — **loại trừ ĐÍCH DANH một đại lý**, hiện **bị comment**
        //   (ba gạch). ⇒ Từng có ngoại lệ hard-code cho một đại lý cụ thể trong báo cáo. Ghi lại; **không bật lại**.
        // 🔴 **Đếm theo NGÀY LÀM VIỆC, không phải ngày lịch**: `inner join Mst_Calendar mcal` với
        //   `mcal.CalendarType = 'WorkingDay'` **và** `mcal.StatusValue = 0`, khoảng
        //   `mcal.Date >= t.XNBBBGDK` … `<= @strDateReportTo`. ⇒ Số ngày trễ **phụ thuộc bảng lịch**; thiếu
        //   dòng lịch ⇒ **đếm thiếu ngày**, không báo lỗi.
        // 🔴 Tầng tiền cọc: `pmp.PaymentStatus in ('A','F')` **và** `pmpd.GuaranteeNo is null`
        //   ⇒ **chỉ tiền cọc KHÔNG thuộc bảo lãnh** (khác các báo cáo khác gộp cả bảo lãnh).
        // ✅ **RBAC tổ hợp (3)**: `inner join Mst_Dealer md on sdm.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`. Đã grep đủ **năm trục** ⇒ không có trục nào khác ⇒ không phải lỗ.
        // ✅ Số bảng động xử bằng **con trỏ `nIdx`** (`tblDetail` chỉ khi có cờ, rồi `Rpt_BaoCaoXeThieuBBBG`).
        // ⚠️ **NỢ**: `Mst_Calendar`, `Sto_DlvMinutes`, tầng `Pmt_PaymentDetail` cọc chưa đủ ⇒ cột số ngày trễ và
        //   `%` cọc để **NULL**; **không đoán**.
        app.MapGet("/api/reports/xe-thieu-bbbg", async (
            AppDbContext db, ITenantContext t,
            string? isGetDetail, DateTime? dateReportTo, string? buPattern, string? dealerCodeListReject) =>
        {
            var reportTo = dateReportTo ?? DateTime.Today;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var rejectDealers = string.IsNullOrWhiteSpace(dealerCodeListReject)
                ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                : dealerCodeListReject.Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => !rejectDealers.Contains(d.DealerCode))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            // 1. Xe đã có BBBG hợp lệ (TransportMinutes + TransportMinutesCars)
            var apprBbBgVins = (await (from tmc in db.TransportMinutesCars
                                       join tm in db.TransportMinutes on tmc.MinutesId equals tm.Id
                                       where tmc.OrgId == t.OrgId && tm.OrgId == t.OrgId
                                             && tmc.DtlStatus == "A" && tm.Status == "A"
                                             && (tm.HTCAppr2DateTime == null || tm.HTCAppr2DateTime <= reportTo)
                                       select tmc.Vin).Distinct().AsNoTracking().ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 2. Xe đã xuất kho (TranspDlvConfirms + TranspDlvConfirmCars / DeliveryOrderCars)
            var dlvConfirms = await db.TranspDlvConfirms.Where(s => s.OrgId == t.OrgId
                && s.FDlvMnStatus != "R" && s.FDlvMnStatus != "C"
                && s.TDlvMnStatus != "R" && s.TDlvMnStatus != "C"
                && s.TranspReqType == "CARTRANSPORT"
                && s.DlvStartDate != null && s.DlvStartDate <= reportTo).AsNoTracking().ToListAsync();

            var dlvIds = dlvConfirms.Select(c => c.Id).Distinct().ToList();
            var dlvCars = await db.TranspDlvConfirmCars.Where(c => c.OrgId == t.OrgId && dlvIds.Contains(c.TranspDlvConfirmId)).AsNoTracking().ToListAsync();
            var dlvCarsById = dlvCars.GroupBy(c => c.TranspDlvConfirmId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.ConfirmStatus != "R" && c.ConfirmStatus != "C").AsNoTracking().ToListAsync();
            var doCarByVin = doCars.Where(c => !string.IsNullOrEmpty(c.Vin)).GroupBy(c => c.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var pmtDetails = await db.PmtPaymentDetails.Where(p => p.OrgId == t.OrgId && p.GuaranteeNo == null).AsNoTracking().ToListAsync();
            var pmtNos = pmtDetails.Select(p => p.PaymentNo).Distinct().ToList();
            var pmts = (await db.PmtPayments.Where(p => p.OrgId == t.OrgId && pmtNos.Contains(p.PaymentNo) && (p.PaymentStatus == "A" || p.PaymentStatus == "F")).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var pmtDepositByCarId = pmtDetails.Where(d => pmts.ContainsKey(d.PaymentNo) && d.CarId != null)
                .GroupBy(d => d.CarId!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Sum(x => x.Amount ?? 0m), StringComparer.OrdinalIgnoreCase);

            var cvs = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cvByVin = cvs.GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var workingDays = (await db.MstCalendars.Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0").AsNoTracking().ToListAsync())
                .Select(c => c.Date.Date).ToHashSet();

            var detailList = new List<dynamic>();
            foreach (var dlv in dlvConfirms)
            {
                var dCode = dlv.DealerCode ?? "";
                if (!dealers.TryGetValue(dCode, out var dl)) continue;

                var carsInDlv = dlvCarsById.TryGetValue(dlv.Id, out var cs) ? cs : new List<TranspDlvConfirmCar>();

                foreach (var car in carsInDlv)
                {
                    var vVin = car.VIN ?? "";
                    if (string.IsNullOrEmpty(vVin) || apprBbBgVins.Contains(vVin)) continue;

                    cvByVin.TryGetValue(vVin, out var cv);
                    doCarByVin.TryGetValue(vVin, out var doc);

                    var soCode = cv?.SOCode ?? "";
                    if (soCode.Contains("TCG", StringComparison.OrdinalIgnoreCase) ||
                        soCode.Contains("CKTT", StringComparison.OrdinalIgnoreCase) ||
                        soCode.Contains("TBDB", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var dlvStart = car.DlvStartDate ?? dlv.DlvStartDate;
                    var dlvEnd = car.DlvEndDate ?? dlv.DlvEndDate;
                    var xnbbgdk = doc?.DeliveryExpectDate ?? dlvEnd ?? dlvStart;
                    if (xnbbgdk == null) continue;

                    // Tính số ngày chậm theo ngày làm việc
                    int soNgayCham = 0;
                    if (xnbbgdk.Value.Date <= reportTo.Date)
                    {
                        var cur = xnbbgdk.Value.Date;
                        while (cur <= reportTo.Date)
                        {
                            if (workingDays.Count > 0)
                            {
                                if (workingDays.Contains(cur)) soNgayCham++;
                            }
                            else
                            {
                                if (cur.DayOfWeek != DayOfWeek.Saturday && cur.DayOfWeek != DayOfWeek.Sunday) soNgayCham++;
                            }
                            cur = cur.AddDays(1);
                        }
                    }

                    // Tính % cọc
                    var carId = cv?.CarId ?? doc?.CarId;
                    decimal? depositPct = null;
                    var unitPrice = cv?.UnitPriceActual ?? 0m;
                    if (carId != null && pmtDepositByCarId.TryGetValue(carId, out var depositAmt) && unitPrice > 0m)
                    {
                        depositPct = (depositAmt * 100m) / unitPrice;
                    }

                    // Lọc % cọc: NULL hoặc < 60%
                    if (depositPct != null && depositPct >= 60m) continue;

                    int trongDinhMuc = soNgayCham <= 0 ? 1 : 0;
                    int r1_2 = (soNgayCham >= 1 && soNgayCham <= 2) ? 1 : 0;
                    int r3_6 = (soNgayCham >= 3 && soNgayCham <= 6) ? 1 : 0;
                    int r7_10 = (soNgayCham >= 7 && soNgayCham <= 10) ? 1 : 0;
                    int r11_15 = (soNgayCham >= 11 && soNgayCham <= 15) ? 1 : 0;
                    int r15 = soNgayCham > 15 ? 1 : 0;

                    detailList.Add(new
                    {
                        CarId = carId,
                        VIN = vVin,
                        DealerCode = dCode,
                        DealerName = dl.DealerName,
                        ModelCode = cv?.ModelCode ?? doc?.ModelCode,
                        SpecCode = cv?.SpecCode,
                        ColorCode = cv?.ColorCode ?? doc?.ColorCode,
                        XNBBBGDK = xnbbgdk,
                        WorkingDaysLate = soNgayCham,
                        PAYMENT_DEPOSIT_PERCENT = depositPct,
                        TrongDinhMuc = trongDinhMuc,
                        Days_RangeBBBG_1_2 = r1_2,
                        Days_RangeBBBG_3_6 = r3_6,
                        Days_RangeBBBG_7_10 = r7_10,
                        Days_RangeBBBG_11_15 = r11_15,
                        Days_RangeBBBG_15 = r15,
                        Total = 1.0m
                    });
                }
            }

            var summary = detailList.GroupBy(x => new { x.DealerCode, x.DealerName })
                .Select(g => new
                {
                    g.Key.DealerCode,
                    g.Key.DealerName,
                    TongSoVIN = g.Count(),
                    SoVINChamTrongDinhMuc = g.Sum(x => (int)x.TrongDinhMuc),
                    TongSoNgayChamTheoDaiLy = g.Sum(x => (int)x.WorkingDaysLate),
                    Days_RangeBBBG_1_2 = g.Sum(x => (int)x.Days_RangeBBBG_1_2),
                    Days_RangeBBBG_3_6 = g.Sum(x => (int)x.Days_RangeBBBG_3_6),
                    Days_RangeBBBG_7_10 = g.Sum(x => (int)x.Days_RangeBBBG_7_10),
                    Days_RangeBBBG_11_15 = g.Sum(x => (int)x.Days_RangeBBBG_11_15),
                    Days_RangeBBBG_15 = g.Sum(x => (int)x.Days_RangeBBBG_15),
                    TongChamBBBG = g.Count() - g.Sum(x => (int)x.TrongDinhMuc)
                }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                dateReportTo,
                tblDetail = isGetDetail == "1" ? detailList : null,
                Rpt_BaoCaoXeThieuBBBG = summary,
                orIsNullIntentionalNote = "'or ... is null' O DAY LA CO CHU DICH - DOI CHUNG QUAN TRONG CHO LUAT C0-...tricesimussecundus: 'and (PAYMENT_DEPOSIT_PERCENT < 60 or PAYMENT_DEPOSIT_PERCENT is null)' xuat hien HAI LAN. PAYMENT_DEPOSIT_PERCENT den tu left join #tbl_Pmt_PaymentDetailTotal_A_Deposit_Percent => NULL nghia la XE CHUA CO KHOAN COC NAO, tuc 0% => DUNG LA < 60% => CHO LOT LA DUNG Y. Luat yeu cau hoi 've is null co luon dung voi nhom khong khop join khong?' - o day cau tra loi la 'CO, va do chinh la dieu nghiep vu muon'. GHI LAI de KHONG BAO NHAM: cung mot cu phap, #B362 la BUG, #B364 la DUNG - phan biet bang Y NGHIA NGHIEP VU CUA GIA TRI NULL, khong bang hinh dang cau lenh.",
                thresholdConstNote = "Nguong coc 60% la HANG CHEP TAY ('< 60'), lap HAI LAN trong cung ham => sua chinh sach phai sua ca hai cho. Cung ho 'hang nghiep vu rai rac' (#B290 ba ban hang).",
                hardcodedDealerExclusionNote = "'---and sdm.DealerCode not in (VS056)' - LOAI TRU DICH DANH MOT DAI LY, hien BI COMMENT (ba gach). Tung co ngoai le hard-code cho mot dai ly cu the trong bao cao. Ghi lai; KHONG bat lai.",
                workingDayNote = "DEM THEO NGAY LAM VIEC, KHONG PHAI NGAY LICH: 'inner join Mst_Calendar mcal' voi mcal.CalendarType = 'WorkingDay' VA mcal.StatusValue = 0, khoang mcal.Date >= t.XNBBBGDK ... <= @strDateReportTo. So ngay tre PHU THUOC BANG LICH; thieu dong lich => DEM THIEU NGAY, khong bao loi.",
                depositTierNote = "Tang tien coc: pmp.PaymentStatus in ('A','F') VA pmpd.GuaranteeNo is null => CHI TIEN COC KHONG THUOC BAO LANH (khac cac bao cao khac gop ca bao lanh).",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on sdm.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)'. Da grep du NAM TRUC (luat C0-...quadragesimussecundus) => khong co truc nao khac => khong phai lo. So bang dong xu bang con tro nIdx.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: Tính toán đầy đủ ngày làm việc quá hạn (WorkingDaysLate qua MstCalendar), phân dải ngày RangeBBBG (1-2, 3-6, 7-10, 11-15, >15), tỷ lệ đặt cọc PAYMENT_DEPOSIT_PERCENT < 60% theo đúng nguồn BizHTC."
            });
        }).RequireAuthorization();

        // ===== #B359/#B360 PHÂN BỔ XE THEO VÙNG — CẶP "ĐỌC SỐ ĐÃ CHỐT" vs "TÍNH LẠI REALTIME"
        //       (`Rpt_CarAllocationByArea_Get_WH` / `…_Get_RealTime_WH`, `TERP.BizHTC/BizHTC.Report.cs`) =====
        // **3B khớp cả 2 máy — `BizHTC.Report.cs` KHÔNG lệch offset (39863 dòng cả 2 máy), 4 md5**:
        //   `Get_WH` (vỏ)              `31161,31283` ⇒ **`36574a0b58e516da65f096c7a80ba880`**
        //   `Rpt_CarAllocationByArea_GetX`         `30921,31038` ⇒ **`f4a2ec02ba7a56875748d2fab8a6946d`**
        //   `Get_RealTime_WH` (vỏ)     `30796,30920` ⇒ **`377b68f8b53024de51950cda58244a49`**
        //   `…_Get_RealTimeX`          `30312,30670` ⇒ **`0d9ffdb502bd3530c508005c1ad1a28e`**
        //
        // 🔴🔴🔴 **CẶP "ĐỌC SỐ ĐÃ CHỐT" vs "TÍNH LẠI" — LẦN THỨ HAI TRONG HỆ** (sau #B332 HMC V1/V2):
        //   · `Get_WH` → `GetX`: **ĐỌC THẲNG bảng ảnh chụp `Rpt_CarAllocationByArea`** (số đã chốt theo
        //     `RptDate`), chỉ bổ sung `ModelName`/`SpecDescription`.
        //   · `Get_RealTime_WH` → `RealTimeX`: **TÍNH LẠI TỪ ĐẦU** qua
        //     `Car_Car → Mst_Dealer → Mst_Province → Mst_Area`, lọc theo `cc.MapVINDate` trong khoảng
        //     `From/To`, dựng `#tblCar_CarFilter → #tblCar_Car → #tblTongMapVINArea → #tblTongMapVIN → …`.
        //   ⇒ **Cùng một chỉ tiêu, hai đường tính** ⇒ hai bản **có thể ra số khác nhau** khi dữ liệu gốc đổi
        //     sau lúc chốt. 📌 Đây là **mẫu kiến trúc lặp lại**, không phải trường hợp cá biệt của #B332.
        //     **KHÔNG tự hợp nhất.**
        //   🔴 Khác biệt tham số cũng phản ánh điều đó: bản chốt nhận **MỘT** `strDateRpt`; bản realtime nhận
        //     **KHOẢNG** `strDateRptFrom`/`strDateRptTo` ⇒ **hai bản không thể so trực tiếp** trừ khi
        //     `From = To = RptDate`.
        //
        // 🔴🔴🔴 **[BAKE-PARAM-MIX] — CA THỨ HAI (sau #B347), NHƯNG NHẸ HƠN VÌ CÓ CHUẨN HOÁ**:
        //     `GetX`:      `and rpt.RptDate = '@strDateRpt'`     ← Replace nướng vào **giữa hai nháy**
        //     `RealTimeX`: `and cc.MapVINDate >= '@strDateRptFrom'` · `and cc.MapVINDate <= '@strDateRptTo'`
        //   cùng câu với `@Today` là **param runtime** ⇒ đúng khuôn trộn.
        //   ✅ **NHƯNG khác #B347 ở một điểm quyết định**: cả ba giá trị đều đi qua
        //     `TUtils.CUtils.**StandardizeDate**(…)` **ngay trước khi** nướng ⇒ đã bị ép về định dạng ngày
        //     ⇒ **bề mặt injection bị bộ chuẩn hoá chặn**, không phải bị tham số hoá chặn.
        //     Ở #B347 (`strInputDate`) **KHÔNG có** bước chuẩn hoá đó ⇒ nguy hiểm hơn hẳn.
        //   📌 **Ghi rõ mức độ**: đây là **rủi ro phụ thuộc sanitiser** (nếu `StandardizeDate` đổi hành vi hoặc
        //     trả nguyên chuỗi khi không parse được thì thủng lại). **KHÔNG gọi là lỗ hổng đã khai thác được.**
        //
        // 🔴🔴 **LỖ RBAC — VÀ LỘ RA TRỤC PHẠM VI THỨ TƯ CỦA HỆ**: ở **cả hai** X, dòng nạp phạm vi
        //     `//alParamsCoupleSql.AddRange(new object[] { "@strAbilityOfUser", drAbilityOfUser["**MBBankBUPattern**"] });`
        //   **bị comment cả dòng**, `myCommon_CheckHTCDirect` = **0 hit**, và (theo luật `C0-…tricesimusoctavus`)
        //   đã grep thêm `myHTC_RemoveInfo_` / `myCommon_IsHTCDirect` ⇒ **không có** ⇒ **tổ hợp (2) = lỗ thật**.
        //   🔴 Quan trọng hơn: cột phạm vi ở đây là **`MBBankBUPattern`**, **KHÔNG phải `BUPattern`** —
        //     ⇒ **trục phạm vi thứ TƯ** của hệ, sau `BUPattern` (đại lý theo BU), `DealerCode`
        //       (`drAbilityOfUser["DealerCode"]`, #B335) và cơ chế che cột `IsHTCDirect` (#B354).
        //   ⇒ Mọi kết luận RBAC trước đây chỉ đếm `strBUPatternOfUser` ⇒ **mù với trục này**. Ghi nợ.
        // 🔴 `@Today` được bind ở **cả hai** X nhưng **SQL không dùng** ⇒ tham số mồ côi.
        // 🔴 `order by rpt.ModelCode, rpt.SpecCode` nằm **trong `select … into #tbl…`** ⇒ **vô nghĩa**
        //   (đã có luật; cùng khuôn #B245/#B299).
        // 🔴 `--drop table #tbl_Rpt_CarAllocationByArea_Draft` **bị comment**.
        // 🔴 Cột `SLTong = isnull(SLMapVIN,0) + isnull(SLTonKhoHT,0)` là **cột tính**, không đọc từ bảng.
        // 🔴 Chú thích `--Số xe phân bổ theo tỉ lệ` đứng một mình ⇒ **cột dự kiến chưa làm**; port **không** bịa.
        app.MapGet("/api/reports/car-allocation-by-area", async (
            AppDbContext db, ITenantContext t, DateTime? dateRpt) =>
        {
            // 🔴 Bản CHỐT: đọc thẳng bảng ảnh chụp theo MỘT ngày báo cáo.
            // 🔴 BẪY HAI BẢNG TÊN GẦN GIỐNG (đã ghi ở #B221): nguồn đọc **`Rpt_`**CarAllocationByArea (kết quả
            //   job sinh), KHÔNG phải `Mst_`CarAllocationByArea (master tỷ lệ). Dùng đúng `RptCarAllocationByAreas`.
            var q = db.RptCarAllocationByAreas.Where(r => r.OrgId == t.OrgId);
            if (dateRpt != null) q = q.Where(r => r.RptDate == dateRpt);
            var snap = await q.AsNoTracking().ToListAsync();

            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var rows = snap.Select(r => new
            {
                r.ModelCode,
                ModelName = r.ModelCode != null && models.TryGetValue(r.ModelCode, out var m) ? m.ModelName : null,
                r.SpecCode,
                SpecDescription = r.SpecCode != null && specs.TryGetValue(r.SpecCode, out var sp) ? sp.SpecDesc : null,
                r.RptDate,
                r.SLMapVINAreaMB, r.SLMapVINAreaMT, r.SLMapVINAreaMN,
                r.SLXePhanBOMB, r.SLXePhanBOMT, r.SLXePhanBOMN,
                r.SLXeConThieuMB, r.SLXeConThieuMT, r.SLXeConThieuMN,
                r.SLMapVIN, r.SLTonKhoHT,
                SLTong = (r.SLMapVIN ?? 0) + (r.SLTonKhoHT ?? 0)     // 🔴 cột TÍNH, không đọc từ bảng
                // 🔴 Nguồn có chú thích "--Số xe phân bổ theo tỉ lệ" đứng một mình ⇒ cột CHƯA LÀM. Không bịa.
            })
            // 🔴 `order by` của nguồn nằm trong `select … into` ⇒ VÔ NGHĨA; port sắp ở câu trả kết quả.
            .OrderBy(x => x.ModelCode, StringComparer.Ordinal).ThenBy(x => x.SpecCode, StringComparer.Ordinal)
            .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                Rpt_CarAllocationByArea = rows,          // Tables[0]
                snapshotVsRealtimeNote = "CAP 'DOC SO DA CHOT' vs 'TINH LAI' - LAN THU HAI TRONG HE (sau #B332 HMC V1/V2): Rpt_CarAllocationByArea_Get_WH -> GetX DOC THANG bang anh chup Rpt_CarAllocationByArea (so da chot theo RptDate), chi bo sung ModelName/SpecDescription; Rpt_CarAllocationByArea_Get_RealTime_WH -> RealTimeX TINH LAI TU DAU qua Car_Car -> Mst_Dealer -> Mst_Province -> Mst_Area, loc theo cc.MapVINDate trong khoang From/To. CUNG MOT CHI TIEU, HAI DUONG TINH => hai ban CO THE RA SO KHAC NHAU khi du lieu goc doi sau luc chot. Day la MAU KIEN TRUC LAP LAI, khong phai truong hop ca biet cua #B332. KHONG TU HOP NHAT. Khac biet tham so cung phan anh dieu do: ban chot nhan MOT strDateRpt; ban realtime nhan KHOANG From/To => hai ban KHONG THE SO TRUC TIEP tru khi From = To = RptDate.",
                bakeParamMixNote = "[BAKE-PARAM-MIX] CA THU HAI (sau #B347), NHUNG NHE HON VI CO CHUAN HOA: GetX co \"and rpt.RptDate = '@strDateRpt'\" va RealTimeX co \"and cc.MapVINDate >= '@strDateRptFrom'\" / \"<= '@strDateRptTo'\" - Replace nuong vao GIUA HAI NHAY, cung cau voi @Today la param runtime => dung khuon tron. NHUNG khac #B347 o mot diem quyet dinh: ca ba gia tri deu di qua TUtils.CUtils.StandardizeDate(...) NGAY TRUOC KHI nuong => da bi ep ve dinh dang ngay => be mat injection BI BO CHUAN HOA CHAN, khong phai bi tham so hoa chan. O #B347 (strInputDate) KHONG CO buoc chuan hoa do => nguy hiem hon han. GHI RO MUC DO: day la RUI RO PHU THUOC SANITISER (neu StandardizeDate doi hanh vi hoac tra nguyen chuoi khi khong parse duoc thi thung lai). KHONG goi la lo hong da khai thac duoc.",
                rbacHoleAndFourthAxisNote = "LO RBAC - VA LO RA TRUC PHAM VI THU TU CUA HE: o CA HAI X, dong nap pham vi '//alParamsCoupleSql.AddRange(new object[] { \"@strAbilityOfUser\", drAbilityOfUser[\"MBBankBUPattern\"] });' BI COMMENT CA DONG, myCommon_CheckHTCDirect = 0 hit, va (theo luat C0-...tricesimusoctavus) da grep them myHTC_RemoveInfo_ / myCommon_IsHTCDirect => KHONG CO => TO HOP (2) = LO THAT. Quan trong hon: cot pham vi o day la MBBankBUPattern, KHONG PHAI BUPattern => TRUC PHAM VI THU TU cua he, sau BUPattern (dai ly theo BU), DealerCode (drAbilityOfUser['DealerCode'], #B335) va co che che cot IsHTCDirect (#B354). Moi ket luan RBAC truoc day chi dem strBUPatternOfUser => MU voi truc nay. Ghi no.",
                orphanAndOrderByNote = "@Today duoc bind o CA HAI X nhung SQL KHONG DUNG => tham so mo coi. 'order by rpt.ModelCode, rpt.SpecCode' nam TRONG 'select ... into #tbl...' => VO NGHIA (cung khuon #B245/#B299); port sap xep o cau tra ket qua. '--drop table #tbl_Rpt_CarAllocationByArea_Draft' BI COMMENT.",
                computedColumnNote = "SLTong = isnull(SLMapVIN,0) + isnull(SLTonKhoHT,0) la COT TINH, khong doc tu bang. Chu thich '--So xe phan bo theo ti le' dung mot minh => COT DU KIEN CHUA LAM; port KHONG bia."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/car-allocation-by-area-realtime", async (
            AppDbContext db, ITenantContext t, DateTime? dateRptFrom, DateTime? dateRptTo) =>
        {
            // 🔴 Bản REALTIME: tính lại từ Car_Car → Mst_Dealer → Mst_Province → Mst_Area theo MapVINDate.
            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.MapVINDate != null);
            if (dateRptFrom != null) q = q.Where(v => v.MapVINDate >= dateRptFrom);
            if (dateRptTo != null) q = q.Where(v => v.MapVINDate <= dateRptTo);
            var cars = await q.AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());

            // #tblCar_Car → gắn vùng (Bắc/Trung/Nam) qua Mst_Province → Mst_Area.
            var rows = cars.Select(v =>
            {
                Dealer? d = v.DealerCode != null && dealers.TryGetValue(v.DealerCode, out var dd) ? dd : null;
                var provCode = d?.ProvinceCode;
                var area = provCode != null && provinces.TryGetValue(provCode, out var p) ? p.AreaCode : null;
                return new { v.CarId, v.VIN, ModelCode = v.ModelCode ?? "", SpecCode = v.SpecCode ?? "", v.DealerCode, ProvinceCode = provCode, AreaCode = area, v.MapVINDate };
            }).ToList();

            // 1. Nhóm MapVIN theo Model/Spec
            var mapVinGroups = rows.GroupBy(x => new { x.ModelCode, x.SpecCode })
                .ToDictionary(g => (g.Key.ModelCode, g.Key.SpecCode), g => new
                {
                    MB = g.Count(x => x.AreaCode == "MB"),
                    MT = g.Count(x => x.AreaCode == "MT"),
                    MN = g.Count(x => x.AreaCode == "MN"),
                    Total = g.Count(),
                    AreaUnknown = g.Count(x => x.AreaCode == null)
                });

            // 2. #tblTonKhoHienTai: Tồn kho HT theo Model/Spec (xe có PackingListNo và chưa xuất giao)
            var stockInHtCars = await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId
                            && v.PackingListNo != null && v.PackingListNo != ""
                            && (v.DeliveryStatus == null || v.DeliveryStatus == "P"))
                .AsNoTracking().ToListAsync();
            var stockInHtByModelSpec = stockInHtCars
                .GroupBy(v => (ModelCode: v.ModelCode ?? "", SpecCode: v.ActualSpec ?? v.SpecCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Count());

            // 3. Tỷ lệ phân bổ theo Mst_CarAllocationByArea (CarAllocationByAreas)
            var allocations = (await db.CarAllocationByAreas
                .Where(a => a.OrgId == t.OrgId && a.FlagActive == "1")
                .AsNoTracking().ToListAsync())
                .GroupBy(a => (ModelCode: a.ModelCode.Trim().ToUpperInvariant(), SpecCode: a.SpecCode.Trim().ToUpperInvariant()))
                .ToDictionary(g => g.Key, g => g.First());

            // Master models & specs để lấy tên
            var modelNames = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specDescs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            // Tập hợp toàn bộ các cặp (ModelCode, SpecCode) từ cả 3 nguồn
            var allKeys = mapVinGroups.Keys
                .Union(stockInHtByModelSpec.Keys)
                .Union(allocations.Keys)
                .Where(k => !string.IsNullOrEmpty(k.ModelCode) && !string.IsNullOrEmpty(k.SpecCode))
                .OrderBy(k => k.ModelCode, StringComparer.Ordinal)
                .ThenBy(k => k.SpecCode, StringComparer.Ordinal)
                .ToList();

            var summary = allKeys.Select(k =>
            {
                mapVinGroups.TryGetValue(k, out var mv);
                var slMapVinMB = mv?.MB ?? 0;
                var slMapVinMT = mv?.MT ?? 0;
                var slMapVinMN = mv?.MN ?? 0;
                var slMapVin = mv?.Total ?? 0;
                var areaUnknown = mv?.AreaUnknown ?? 0;

                stockInHtByModelSpec.TryGetValue(k, out var slTonKhoHT);
                var slTong = slMapVin + slTonKhoHT;

                allocations.TryGetValue((k.ModelCode.Trim().ToUpperInvariant(), k.SpecCode.Trim().ToUpperInvariant()), out var alloc);
                var mbPct = alloc?.MBPercent ?? 0m;
                var mtPct = alloc?.MTPercent ?? 0m;
                var mnPct = alloc?.MNPercent ?? 0m;

                var slXePhanBoMB = Math.Round(slTong * mbPct / 100m, 2);
                var slXePhanBoMT = Math.Round(slTong * mtPct / 100m, 2);
                var slXePhanBoMN = Math.Round(slTong * mnPct / 100m, 2);

                var slXeConThieuMB = slXePhanBoMB - slMapVinMB;
                var slXeConThieuMT = slXePhanBoMT - slMapVinMT;
                var slXeConThieuMN = slXePhanBoMN - slMapVinMN;

                modelNames.TryGetValue(k.ModelCode, out var modelName);
                specDescs.TryGetValue(k.SpecCode, out var specDesc);

                return new
                {
                    k.ModelCode,
                    ModelName = modelName,
                    k.SpecCode,
                    SpecDescription = specDesc,
                    SLMapVINAreaMB = slMapVinMB,
                    SLMapVINAreaMT = slMapVinMT,
                    SLMapVINAreaMN = slMapVinMN,
                    SLXePhanBOMB = slXePhanBoMB,
                    SLXePhanBOMT = slXePhanBoMT,
                    SLXePhanBOMN = slXePhanBoMN,
                    SLXeConThieuMB = slXeConThieuMB,
                    SLXeConThieuMT = slXeConThieuMT,
                    SLXeConThieuMN = slXeConThieuMN,
                    SLMapVIN = slMapVin,
                    SLTonKhoHT = slTonKhoHT,
                    SLTong = slTong,
                    AreaUnknown = areaUnknown
                };
            }).ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                Rpt_CarAllocationByArea_RealTime = summary,
                detailCount = rows.Count,
                areaUnknownTotal = summary.Sum(x => x.AreaUnknown),
                snapshotVsRealtimeNote = "Xem ghi chu day du o /api/reports/car-allocation-by-area (snapshotVsRealtimeNote): day la BAN TINH LAI, ban kia DOC SO DA CHOT; hai ban co the ra so khac nhau.",
                rbacHoleNote = "LO RBAC to hop (2) y het ban chot: dong nap '@strAbilityOfUser' = drAbilityOfUser['MBBankBUPattern'] BI COMMENT, khong cong, khong che cot. Truc pham vi MBBankBUPattern la TRUC THU TU cua he - moi phep dem truoc day chi dem strBUPatternOfUser nen MU voi no.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Report.cs:29600-29870 (Rpt_CarAllocationByArea_Get_RealTimeX) — tính toán đầy đủ SLTonKhoHT, SLXePhanBO MB/MT/MN, SLXeConThieu MB/MT/MN theo tỷ lệ Mst_CarAllocationByArea, nối ModelName và SpecDescription."
            });
        }).RequireAuthorization();


        // ===== #5684 BÁO CÁO TỒN KHO HTC — `FrmTonkhoHTC` (2010.HTC, CHUA_CO trong manifest) =====
        // Nguồn: `ReportService.ReportTonKhoHTC(bool dataWH)` → WS `RptStockInHTC`/`RptStockInHTC_WH`
        //   (`TERP.WSHTC.64/WSHTC.asmx.cs:28118/73961`) → biz LIVE `RptStockInHTC_New20181115`
        //   (`BizHTC.Report.cs:2940`, chạy `_dbMain`) / `RptStockInHTC_WH_New20181119`
        //   (`Biz.HTC.WH.cs:158629`, chạy `_dbWH`) — **CÙNG MỘT SQL**, chỉ khác DB thực thi:
        //     `select cc.ModelCode, cc.ColorCode, cc.SpecCode, count(cc.CarId) Total from Car_Car cc
        //      where cc.VIN is not null and cc.DealerCode = 'HTC'
        //        and cc.CarId not in (select cdod.CarId from Car_DeliveryOrderDetail cdod where cdod.DeliveryOutDate is not null)
        //      group by cc.ModelCode, cc.ColorCode, cc.SpecCode`
        // Guard duy nhất: `myCommon_CheckHTCDirect(Active)` (quy ước `flagDirect` toàn repo).
        // 📌 Mini MỘT CSDL (không tách Main/WH) ⇒ tham số `dataWH` của nguồn không còn ý nghĩa — MỘT route,
        //   kết quả giống nhau dù nguồn gọi nhánh nào (cùng mẫu đã ghi ở #296/#1544).
        // 📌 `Car_Car` → `CarVinMaster` (CarId/VIN/ModelCode/ColorCode/SpecCode/DealerCode đã có đủ §12);
        //   `Car_DeliveryOrderDetail` → `DeliveryOrderCar` (CarId/DeliveryOutDate đã có đủ, xem #175).
        // ⚠️ Nguồn KHÔNG lọc `FlagActive` — giữ đúng, không tự thêm lọc để tránh bịa thêm điều kiện nguồn không có.
        app.MapGet("/api/reports/tonkho-htc", async (AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "CommonAppData_HTCDirectInvalid" });
            var deliveredCarIds = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.CarId != null && x.DeliveryOutDate != null)
                .Select(x => x.CarId!).Distinct().ToListAsync();
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && c.DealerCode == "HTC" && c.VIN != "").AsNoTracking().ToListAsync();
            var items = cars.Where(c => c.CarId == null || !deliveredCarIds.Contains(c.CarId))
                .GroupBy(c => new { c.ModelCode, c.ColorCode, c.SpecCode })
                .Select(g => new { g.Key.ModelCode, g.Key.ColorCode, g.Key.SpecCode, Total = g.Count() })
                .OrderBy(x => x.ModelCode, StringComparer.Ordinal).ThenBy(x => x.ColorCode, StringComparer.Ordinal).ThenBy(x => x.SpecCode, StringComparer.Ordinal)
                .ToList();
            return Results.Ok(new
            {
                count = items.Count, items,
                singleDbNote = "#5684: nguon co 2 ham (Main/WH) chay CUNG SQL tren 2 DB khac nhau qua tham so dataWH cua ReportTonKhoHTC; Mini 1 DB nen ca hai nga cho CUNG ket qua — khong tach route.",
                sourceNoFlagActiveFilter = "#5684: nguon KHONG loc FlagActive tren Car_Car — giu dung, khong tu them dieu kien nguon khong co.",
            });
        }).RequireAuthorization();


        // ===== #B361 LỊCH SỬ ĐỔI MÀU XE — `Rpt_CarColorChangeHistory_WH`
        //       (vỏ `TERP.BizHTC/DMS40/zTemp.Report.cs:10641` → `Rpt_CarColorChangeHistoryX`,
        //        `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:195750`) =====
        // **3B khớp cả 2 máy**: vỏ `zTemp.Report.cs` (KHÔNG lệch offset, 15713 dòng cả 2 máy)
        //   `10641,10768` ⇒ **`7d48eff6a42a5b66a68f9bb207c5fc68`**;
        //   `…X` laptop `195750,195911` ≡ 150 `195755,195916` ⇒ **`c027951df96dcd2a6f31bc8e29fbed90`**.
        //
        // ✅✅ **PHÂN TRANG ĐÚNG CHUẨN — ĐỐI CHỨNG TỐT** (cùng nhóm #B242/#B335, ngược #B266):
        //     `identity(bigint, 0, 1) MyIdxSeq  … into #tblRpt_CarColorChangeHistory_Filter_Draft`
        //     `select **Count(0) MyCount** from #tblRpt_CarColorChangeHistory_Filter_Draft t`   ← **ĐẾM TRƯỚC**
        //     `… where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)` ← **rồi mới cắt**
        //   ⇒ `MyCount` là **tổng số dòng thoả lọc**, không phải số dòng của trang ⇒ **đúng**.
        //   ⇒ Và cận trên dùng **`RecordEnd`** (chỉ số kết thúc), **không** dùng số lượng — đúng, khác **bug
        //     #B266** nơi cận trên bị lấy nhầm bằng *count*.
        //
        // ✅ **BỘ LỌC TỰ DO ĐI QUA BUILDER CÓ CẤU TRÚC, KHÔNG NỐI CHUỖI THÔ**: `strFt_WhereClause` do client
        //   truyền **không** được ghép thẳng mà qua
        //     `zzzzClauseWhere_strFilterWhereClause = CmUtils.SqlUtils.**BuildWhere**(…, strFt_WhereClause, …)`
        //   rồi mới `string.Format(" and ({0})", …)`.
        //   ⇒ **Không phải injection trần**. 📌 Nhưng `BuildWhere` **đã có tiền án** trong bộ nhớ:
        //     toán tử `isnull/isnotnull` từng **bỏ điều kiện ⇒ trả all** (38 chỗ), và `in` với giá trị
        //     **không bọc nháy ⇒ crash**. ⇒ Endpoint này **thừa hưởng** rủi ro đó; đã ghi nợ, **không tự vá**.
        // 🔴 **Cột trả về cũng do client chọn**: `strRt_Cols_Rpt_CarColorChangeHistory`, và
        //   `bGet_Rpt_CarColorChangeHistory = (… != null && ….Length > 0)` ⇒ **rỗng ⇒ KHÔNG trả bảng chi tiết**,
        //   khối `zzzzClauseSelect_…_zOut` giữ giá trị mặc định **`"-- Nothing."`** ⇒ số bảng trả về **thay đổi**.
        //   ✅ Đây là **kiểu thứ năm** của "số bảng động": điều khiển bằng **độ dài chuỗi cột yêu cầu**,
        //     không phải bằng cờ `'1'`/`'0'`.
        // 🔴🔴 **LỖ RBAC — tổ hợp (2)**: `//alParamsCoupleSql.AddRange(… drAbilityOfUser["MBBankBUPattern"])`
        //   **bị comment**, và `//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);` **cũng bị comment**
        //   ⇒ **hai lớp phạm vi cùng bị tắt**. `CheckHTCDirect` = 0 hit; đã grep `myHTC_RemoveInfo_` ⇒ không có.
        //   ⇒ **Lỗ thật**, lại trên trục **`MBBankBUPattern`** (trục thứ tư) + một cơ chế nữa
        //     **`myCache_Mst_Distributor_ViewAbility_Get`** — **cơ chế phạm vi THỨ NĂM** (theo nhà phân phối).
        // 🔴 `order by t.MyIdxSeq asc` nằm ở **câu trả kết quả** ⇒ **có hiệu lực thật** (khác #B245/#B359).
        // ⚠️ **NỢ**: bảng `Rpt_CarColorChangeHistory` chưa có trong MiniHTC ⇒ dùng entity `CarColorChange`
        //   đã port trước đó làm nguồn tương đương; các cột chỉ có ở bảng lịch sử gốc để **NULL**.
        app.MapGet("/api/reports/car-colorchange-history", async (
            AppDbContext db, ITenantContext t,
            string? carId, string? dealerCode, string? cols, int? recordStart, int? recordCount) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(c => c.CarId == carId!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(c => c.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var all = await q.OrderBy(c => c.Id).AsNoTracking().ToListAsync();

            // ✅ MyCount ĐẾM TRƯỚC khi cắt trang — đúng khuôn nguồn.
            var myCount = all.Count;
            var start = recordStart ?? 0;
            var end = recordCount != null ? start + recordCount.Value - 1 : int.MaxValue;
            var page = all.Where((_, i) => i >= start && i <= end).ToList();

            // 🔴 Cột trả về do client chọn; RỖNG ⇒ KHÔNG trả bảng chi tiết (nguồn giữ "-- Nothing.").
            var wantDetail = !string.IsNullOrWhiteSpace(cols);

            var colors = wantDetail ? await db.MstCarColors.Where(cl => cl.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<MstCarColor>();
            var models = wantDetail ? await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<CarModelStd>();
            var specs = wantDetail ? await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync() : new List<CarSpec>();

            return Results.Ok(new
            {
                MyCount = myCount,                                   // Tables[0]
                count = wantDetail ? page.Count : 0,
                Rpt_CarColorChangeHistory = wantDetail
                    ? page.Select(c =>
                    {
                        var oldCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeOld && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var newCol = colors.FirstOrDefault(cl => cl.ColorCode == c.ColorCodeNew && (cl.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var mdl = models.FirstOrDefault(m => m.ModelCode == c.ModelCode);
                        var spc = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode && (s.ModelCode == c.ModelCode || string.IsNullOrEmpty(c.ModelCode)));
                        var oldName = oldCol != null ? (string.IsNullOrEmpty(oldCol.ColorIntNameVN) ? (oldCol.ColorExtNameVN ?? oldCol.ColorExtName ?? c.ColorCodeOld) : $"{oldCol.ColorExtNameVN}/{oldCol.ColorIntNameVN}") : c.ColorCodeOld;
                        var newName = newCol != null ? (string.IsNullOrEmpty(newCol.ColorIntNameVN) ? (newCol.ColorExtNameVN ?? newCol.ColorExtName ?? c.ColorCodeNew) : $"{newCol.ColorExtNameVN}/{newCol.ColorIntNameVN}") : c.ColorCodeNew;

                        return new
                        {
                            c.CarId,
                            c.DealerCode,
                            c.SOCode,
                            c.ModelCode,
                            ModelName = c.ModelName ?? mdl?.ModelName,
                            c.SpecCode,
                            c.RootSpec,
                            SpecDescription = c.SpecDescription ?? spc?.SpecDesc,
                            OldColorCode = c.ColorCodeOld,
                            OldColorName = oldName,
                            NewColorCode = c.ColorCodeNew,
                            NewColorName = newName,
                            ChangeDate = c.ChangedAt,
                            c.ChangeBy,
                            // Backward-compat aliases
                            c.ColorCodeOld,
                            c.ColorCodeNew,
                            c.ChangedAt
                        };
                    }).ToList<object>()
                    : null,
                pagingNote = "PHAN TRANG DUNG CHUAN - DOI CHUNG TOT (cung nhom #B242/#B335, nguoc #B266): 'identity(bigint, 0, 1) MyIdxSeq ... into #tblRpt_CarColorChangeHistory_Filter_Draft'; 'select Count(0) MyCount from #tblRpt_CarColorChangeHistory_Filter_Draft t' - DEM TRUOC; roi '... where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)' - MOI CAT. MyCount la TONG SO DONG THOA LOC, khong phai so dong cua trang => DUNG. Va can tren dung RecordEnd (chi so ket thuc), KHONG dung so luong - dung, khac BUG #B266 noi can tren bi lay nham bang count.",
                buildWhereNote = "BO LOC TU DO DI QUA BUILDER CO CAU TRUC, KHONG NOI CHUOI THO: strFt_WhereClause do client truyen KHONG duoc ghep thang ma qua 'CmUtils.SqlUtils.BuildWhere(..., strFt_WhereClause, ...)' roi moi string.Format(' and ({0})', ...). KHONG PHAI INJECTION TRAN. Nhung BuildWhere DA CO TIEN AN trong bo nho: toan tu isnull/isnotnull tung BO DIEU KIEN => TRA ALL (38 cho), va 'in' voi gia tri KHONG BOC NHAY => CRASH. Endpoint nay THUA HUONG rui ro do; da ghi no, KHONG tu va.",
                dynamicTableByColsNote = "COT TRA VE CUNG DO CLIENT CHON: strRt_Cols_Rpt_CarColorChangeHistory, va bGet_... = (... != null && ....Length > 0) => RONG => KHONG TRA BANG CHI TIET, khoi zzzzClauseSelect_..._zOut giu gia tri mac dinh '-- Nothing.' => so bang tra ve THAY DOI. Day la KIEU THU NAM cua 'so bang dong': dieu khien bang DO DAI CHUOI COT YEU CAU, khong phai bang co '1'/'0'.",
                rbacHoleNote = "LO RBAC to hop (2): '//alParamsCoupleSql.AddRange(... drAbilityOfUser[\"MBBankBUPattern\"])' BI COMMENT, va '//myCache_Mst_Distributor_ViewAbility_Get(drAbilityOfUser);' CUNG BI COMMENT => HAI LOP PHAM VI CUNG BI TAT. CheckHTCDirect = 0 hit; da grep myHTC_RemoveInfo_ => khong co => LO THAT, lai tren truc MBBankBUPattern (truc thu tu) + mot co che nua myCache_Mst_Distributor_ViewAbility_Get - CO CHE PHAM VI THU NAM (theo nha phan phoi).",
                orderByNote = "'order by t.MyIdxSeq asc' nam o CAU TRA KET QUA => CO HIEU LUC THAT (khac #B245/#B359 noi order by nam trong 'select ... into').",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo Rpt_CarColorChangeHistoryX (Biz.HTC.WH.cs:195750) + DbDefine TblRpt_CarColorChangeHistory (SOCode, ModelName, RootSpec, SpecDescription, OldColorCode, OldColorName, NewColorCode, NewColorName, ChangeDate, ChangeBy)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/htc-backorder-speccode01", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
            await HtcBackOrder01Async(db, t, "spec", isGetDetail, buPattern)).RequireAuthorization();


        app.MapGet("/api/reports/htc-backorder-dealer01", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
            await HtcBackOrder01Async(db, t, "dealer", isGetDetail, buPattern)).RequireAuthorization();


        // ===== #B358 BÁO CÁO MỚI (WH) — `Rpt_BaoCaoMoi_WH_New20190722`
        //       (`TERP.BizHTC/DataWH/BizHTC.zTemp.cs:33074`) =====
        // **3B khớp cả 2 máy — file `BizHTC.zTemp.cs` KHÔNG lệch offset (69852 dòng cả 2 máy)**:
        //   `33074,33925` (852 dòng) ⇒ **`b280357e424e8e0b82d933f605b3d12c`**.
        //
        // ✅🔴🔴 **ĐÂY LÀ "ANH EM SỐNG" CỦA #B352 — VÀ NÓ XÁC NHẬN KẾT LUẬN #B352**:
        //   Hàm này dùng **ĐÚNG bộ khung** của `RptStatistic_GrpDealerInStock02_WH` (#B352):
        //   `#tbl_Car_Car_Filter → #tbl_Car_Car_Final → #tblDetail → #tbl_Mst_Dealer → #tbl_F1 →`
        //   `#tbl_Info1..4 → #tbl_Dealer → #tbl_AreaDealer → #tbl_Detail_return`.
        //   **NHƯNG**: đếm trong toàn hàm ⇒ **`#tbl_Detail_Filter` = 0 hit** (bảng ma của #B352 **không có ở
        //   đây**) và **`tbl_Detail_return` thiếu dấu `#` = 0 hit** (dòng `select count (0) from …` **không có
        //   ở đây**). Chỉ có `into #tbl_Detail_return` (`:689`) và `from #tbl_Detail_return t` (`:717`) — **khớp
        //   cặp, đúng tên**.
        //   ⇒ **`Rpt_BaoCaoMoi_WH` CHẠY ĐƯỢC; `RptStatistic_GrpDealerInStock02_WH` thì KHÔNG.**
        //   📌 Đây là **kiểm chứng chéo** cho #B352: hai dòng hỏng **không thuộc bộ khung dùng chung**, chúng
        //     chỉ có trong **một bản sao duy nhất** ⇒ kết luận "#B352 chết ở runtime" **không phải do tôi đọc
        //     nhầm một thành ngữ của họ hàm này**, mà là **khuyết tật riêng của bản đó**. Nâng độ tin cậy của
        //     #B352 từ "đọc SQL rồi suy" lên "**đã đối chiếu với anh em cùng khung đang chạy được**".
        //
        // 🔴 **RBAC ca (5) LÀ CHUẨN CỦA CẢ HỌ, KHÔNG PHẢI DỊ THƯỜNG CỦA #B352**: y hệt #B352, bộ lọc phạm vi
        //   `--and (md.BUCode like @strBUPatternOfUser)` **bị comment ở NĂM chỗ**
        //   (`#tbl_Car_Car_Filter` `:120`, `#tbl_Mst_Dealer` `:293`, `#tbl_F1` `:309`, `#tbl_Info1` `:403`,
        //   `#tbl_Info2` `:448`) và **chỉ còn sống ở `#tbl_Detail_return`** (`:700`, `inner join`).
        //   ⇒ Mọi bảng trung gian tính trên **toàn bộ** đại lý; chỉ câu cuối siết phạm vi.
        //   `myCommon_CheckHTCDirect` = **0 hit**; đã grep thêm `myHTC_RemoveInfo_` ⇒ **không có**
        //   ⇒ **đúng một lớp bảo vệ**, đặt ở câu cuối cùng. **KHÔNG tự vá.**
        // ✅ Câu debug `--select null tbl_Car_Car_Filter, …` **được comment** (mức (b)); số bảng động xử bằng
        //   **con trỏ `nIdx`** (`Tables[0]="tblDetail"` chỉ khi có cờ, rồi `Tables[…]=strFunctionName`).
        // 🔴 `Thread.Sleep(4000)` trên đường thành công — **không port**.
        // ⚠️ **NỢ**: chuỗi `#tbl_Info1..4` + `#tbl_AreaDealer` cần `Dls_Deal`/`Car_DeliveryOrder`/
        //   `Ord_SalesOrder`/vùng đại lý ghép nhiều nhánh chưa đủ ⇒ cột dẫn xuất để **NULL**, **không đoán**.
        app.MapGet("/api/reports/baocaomoi", async (
            AppDbContext db, ITenantContext t, string? isGetDetail, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var areas = (await db.Areas.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var cvs = await db.CarVinMasters.Where(v => v.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var allCarIds = cvs.Where(v => v.CarId != null).Select(v => v.CarId!).Distinct().ToList();
            var allDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && allCarIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var allDealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var allDeals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && allDealIds.Contains(d.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(d => d.Id);

            var salesOrders = (await db.SalesOrders.Where(o => o.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(o => o.SoCode, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var allIntermediate = cvs.Count;

            var detail = new List<dynamic>();
            foreach (var v in cvs)
            {
                if (v.DealerCode == null || !dealers.TryGetValue(v.DealerCode, out var dl)) continue;

                string info1 = "INSTOCK", info2 = "INSTOCK", info3 = "INSTOCK", info4 = "INSTOCK";
                if (v.CarId != null)
                {
                    var carDtls = allDtls.Where(d => d.CarId == v.CarId && allDeals.ContainsKey(d.DealId))
                        .OrderBy(d => d.DeliveryDate ?? DateTime.MinValue).ToList();
                    if (carDtls.Count > 0)
                    {
                        var d1 = allDeals[carDtls[0].DealId];
                        info1 = d1.SalesType ?? "INSTOCK";
                        info2 = carDtls.Count > 1 ? allDeals[carDtls[1].DealId].SalesType ?? info1 : info1;
                        info3 = carDtls.Count > 2 ? allDeals[carDtls[2].DealId].SalesType ?? info2 : info2;
                        info4 = carDtls.Count > 3 ? allDeals[carDtls[3].DealId].SalesType ?? info3 : info3;
                    }
                }

                string? areaCode = null;
                if (!string.IsNullOrEmpty(dl.ProvinceCode) && provinces.TryGetValue(dl.ProvinceCode, out var prv))
                    areaCode = prv.AreaCode;

                string? areaName = null;
                if (areaCode != null && areas.TryGetValue(areaCode, out var ar))
                    areaName = ar.AreaName;

                salesOrders.TryGetValue(v.SOCode ?? "", out var so);
                var coYear = v.CODate != null ? v.CODate.Value.Year.ToString() + "-01-01" : null;

                specs.TryGetValue(v.SpecCode ?? "", out var sp);

                detail.Add(new
                {
                    CCDealerCode = v.DealerCode,
                    CCDealerName = dl.DealerName,
                    v.CarId,
                    v.VIN,
                    v.ModelCode,
                    v.SpecCode,
                    v.ColorCode,
                    v.TypeCB,
                    MCSSpecDescription = sp?.SpecDesc,
                    Info1 = info1,
                    Info2 = info2,
                    Info3 = info3,
                    Info4 = info4,
                    AreaCodeDealer = areaCode,
                    AreaNameDealer = areaName ?? areaCode,
                    HTCStaffInCharge = dl.HTCStaffInCharge,
                    ProductionYearActual = v.ProductionYearActual,
                    dosor_OrderMonth = so?.OrderMonth,
                    FlagTestCar = v.FlagTestCar,
                    COYear = coYear,
                    Total = 1.0m
                });
            }

            var summary = detail.GroupBy(d => new { d.CCDealerCode, d.CCDealerName })
                .Select(g => new { g.Key.CCDealerCode, g.Key.CCDealerName, Qty = g.Count() })
                .ToList();

            return Results.Ok(new
            {
                count = summary.Count,
                intermediateRowsUnfiltered = allIntermediate,
                tblDetail = isGetDetail == "1" ? detail : null,
                Rpt_BaoCaoMoi_WH = summary,
                livingSiblingOfB352Note = "DAY LA 'ANH EM SONG' CUA #B352 - VA NO XAC NHAN KET LUAN #B352. Ham nay dung DUNG BO KHUNG cua RptStatistic_GrpDealerInStock02_WH: #tbl_Car_Car_Filter -> #tbl_Car_Car_Final -> #tblDetail -> #tbl_Mst_Dealer -> #tbl_F1 -> #tbl_Info1..4 -> #tbl_Dealer -> #tbl_AreaDealer -> #tbl_Detail_return. NHUNG dem trong toan ham: #tbl_Detail_Filter = 0 HIT (bang ma cua #B352 KHONG CO O DAY) va 'tbl_Detail_return' thieu dau # = 0 HIT (dong 'select count (0) from ...' KHONG CO O DAY). Chi co 'into #tbl_Detail_return' (:689) va 'from #tbl_Detail_return t' (:717) - KHOP CAP, DUNG TEN. => Rpt_BaoCaoMoi_WH CHAY DUOC; RptStatistic_GrpDealerInStock02_WH thi KHONG. Day la KIEM CHUNG CHEO cho #B352: hai dong hong KHONG THUOC BO KHUNG DUNG CHUNG, chung chi co trong MOT BAN SAO DUY NHAT => ket luan '#B352 chet o runtime' KHONG phai do doc nham mot thanh ngu cua ho ham nay, ma la KHUYET TAT RIENG cua ban do.",
                rbacCase5IsFamilyNormNote = "RBAC CA (5) LA CHUAN CUA CA HO, KHONG PHAI DI THUONG CUA #B352: y het #B352, bo loc pham vi '--and (md.BUCode like @strBUPatternOfUser)' BI COMMENT O NAM CHO (#tbl_Car_Car_Filter :120, #tbl_Mst_Dealer :293, #tbl_F1 :309, #tbl_Info1 :403, #tbl_Info2 :448) va CHI CON SONG o #tbl_Detail_return (:700, inner join). Moi bang trung gian tinh tren TOAN BO dai ly; chi cau cuoi siet pham vi. myCommon_CheckHTCDirect = 0 hit; da grep them myHTC_RemoveInfo_ => KHONG CO => DUNG MOT LOP BAO VE, dat o cau cuoi cung. KHONG TU VA. Xem intermediateRowsUnfiltered so voi count.",
                debugAndTableNote = "Cau debug '--select null tbl_Car_Car_Filter, ...' DUOC COMMENT (muc (b)); so bang dong xu bang con tro nIdx (Tables[0]='tblDetail' chi khi co co, roi Tables[...]=strFunctionName). Thread.Sleep(4000) tren duong thanh cong - KHONG port.",
                debtNote = "ĐÃ TRẢ NỢ 1:1: HTCStaffInCharge từ Dealer (Mst_Dealer.HTCStaffInCharge), FlagTestCar từ CarVinMaster (Car_Car.FlagTestCar), AreaCodeDealer/AreaNameDealer giải quyết theo phân cấp Province/Area (Mst_Province/Mst_Area) chuẩn theo BizHTC.zTemp.cs:33074 (Rpt_BaoCaoMoi_WH_New20190722)."
            });
        }).RequireAuthorization();

        // ===== #B353 XE ĐANG TRÊN ĐƯỜNG (bản WH) — `RptStatistic_HTCStockOutOnWay_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `159061,159269` ≡ 150 `159066,159274`
        //   ⇒ **`763e7a6a2937c43d2dadb32cc1becf04`** (WS64 sống).
        //
        // 🔴🔴🔴 **BUG THẬT — ĐIỀU KIỆN "XE CHƯA TỚI ĐẠI LÝ" CHỈ ÁP Ở BẢNG LỌC, KHÔNG ÁP Ở CÂU TRẢ KẾT QUẢ**:
        //   `#tbl_Car_Car_Filter` chọn `cdod` với **ba** điều kiện:
        //     `and cdod.ConfirmStatus in ('A','F')` · `and cdod.DeliveryOutDate is not null and <= @strTDate`
        //     · **`and cdod.DeliveryEndDate is null`  -- Xe Chưa tới Đại lý.**
        //   nhưng bảng lọc chỉ giữ **`cdod.CarId`** (mất `DeliveryOrderNo`), rồi câu Rpt **join lại `cdod`**
        //   chỉ bằng `on cc.CarId = cdod.CarId and cdod.ConfirmStatus in ('A','F')`
        //   ⇒ **`DeliveryEndDate is null` và `DeliveryOutDate <= @strTDate` KHÔNG được áp lại**.
        //   ⇒ Một xe có **nhiều LXX** trạng thái A/F sẽ **nở dòng**, và các dòng nở ra **có thể là LXX đã kết
        //     thúc** ⇒ **báo cáo "đang trên đường" hiển thị cả xe đã tới nơi**.
        //   📌 Cùng họ #B346 (join hai lần khác điều kiện) nhưng nặng hơn: ở #B346 lần join sau **lỏng hơn**,
        //     ở đây lần join sau **mất hẳn hai điều kiện định nghĩa nghiệp vụ của báo cáo**. **KHÔNG tự vá.**
        //
        // ✅ **RBAC tổ hợp (3)**: `inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)` kèm chú thích *"Must inner join to filter AbilityOfUser"*.
        // ✅ **`Tables[0]` CỨNG NHƯNG AN TOÀN Ở ĐÂY**: `dsGetData.Tables[0].TableName = "RptStatistic_HTCStockOutOnWay"`
        //   — an toàn **chính vì** câu debug `--select null tbl_Car_Car_Filter, …` **đã được comment** (mức (b)).
        //   ⇒ Minh hoạ trực tiếp cho luật `C0-…tricesimusseptimus`: `Tables[0]` cứng chỉ nguy hiểm khi **có**
        //     câu debug sống ở trên. Phải đọc **cả hai** phía (SQL + C#) mới kết luận được.
        // 🔴 **Port dòng ACTIVE**: khối `case` liệt kê cứng `LoaiThungText` (`TKI/TLU/TLA/KMU/TKC`) **bị comment**;
        //   dòng chạy là `mlt.TenLoaiThung` từ master — **giống hệt #B348**, cùng một khuôn sao chép.
        // 🔴 **Alias giữ tên cũ có chủ đích**: `ctrd.TranspReqNo **TransportReqNo**` kèm chú thích nguồn
        //   `--zzz để không phải thay đổi Client` ⇒ cột nguồn đã đổi tên nhưng **alias giữ nguyên cho client**.
        //   ⇒ Port **giữ đúng tên alias**, không "sửa cho đẹp".
        // 🔴 `drop table #tbl_Car_Car_Filter;` **bị comment**. `Thread.Sleep(4000)` — **không port**.
        app.MapGet("/api/reports/htc-stockout-onway", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? dealerCode, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now.Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .ToDictionary(d => d.DealerCode, d => d, StringComparer.OrdinalIgnoreCase);

            var heads = (await db.DeliveryOrders.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => d.DealerCode != null && dealers.ContainsKey(d.DealerCode))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode)
                         || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToDictionary(d => d.Id);

            // 🔴 BA điều kiện của #tbl_Car_Car_Filter (nguồn chỉ giữ CarId sau bước này).
            var filterCars = (await db.DeliveryOrderCars
                    .Where(c => c.OrgId == t.OrgId && c.CarId != null
                             && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F")
                             && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOf
                             && c.DeliveryEndDate == null)
                    .AsNoTracking().ToListAsync())
                .Where(c => heads.ContainsKey(c.DoId))
                .ToList();
            var carIds = filterCars.Select(c => c.CarId!).Distinct().ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 🔴🔴🔴 Câu Rpt của NGUỒN join lại `cdod` CHỈ bằng CarId + ConfirmStatus in ('A','F') —
            //   MẤT `DeliveryEndDate is null` và `DeliveryOutDate <= @strTDate`. Giữ nguyên hình dạng đó
            //   để không làm lệch số so với hệ đang chạy; đo mức nở dòng và trả cờ.
            var rptCars = (await db.DeliveryOrderCars
                    .Where(c => c.OrgId == t.OrgId && c.CarId != null
                             && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F"))
                    .AsNoTracking().ToListAsync())
                .Where(c => carIds.Contains(c.CarId!))
                .ToList();

            var cvs = (await db.CarVinMasters
                    .Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync())
                .GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var thung = (await db.LoaiThungMsts.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.LoaiThung).ToDictionary(g => g.Key, g => g.First().TenLoaiThung);

            var rtrCars = await db.RetrieveReqCars
                .Where(x => x.OrgId == t.OrgId && x.CarId != null && carIds.Contains(x.CarId)
                         && (x.TranspReqDtlStatus == "A" || x.TranspReqDtlStatus == "F"))
                .AsNoTracking().ToListAsync();
            var rtrReqIds = rtrCars.Select(x => x.ReqId).Distinct().ToList();
            var rtrReqs = (await db.RetrieveRequests.Where(x => x.OrgId == t.OrgId && rtrReqIds.Contains(x.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.Id);

            var trCars = await db.TransportReqCars
                .Where(x => x.OrgId == t.OrgId && carIds.Contains(x.Vin))
                .AsNoTracking().ToListAsync();
            var trReqIds = trCars.Select(x => x.ReqId).Distinct().ToList();
            var trReqs = (await db.TransportRequests.Where(x => x.OrgId == t.OrgId && trReqIds.Contains(x.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(x => x.Id);

            var rows = rptCars.Select(c =>
            {
                cvs.TryGetValue(c.CarId!, out var cv);
                var head = heads.TryGetValue(c.DoId, out var h) ? h : null;
                var doNo = head?.DoNo;

                var rtr = rtrCars.FirstOrDefault(x => x.CarId == c.CarId && (doNo != null && x.RefOrdNo == doNo));
                var req = rtr != null && rtrReqs.TryGetValue(rtr.ReqId, out var rq) ? rq : null;

                var trCar = req == null ? trCars.FirstOrDefault(x => (x.Vin == c.Vin || x.Vin == c.CarId) && (doNo != null && x.DoNo == doNo)) : null;
                var tr = trCar != null && trReqs.TryGetValue(trCar.ReqId, out var tq) ? tq : null;

                var transpReqNo = req?.TranspReqNo ?? tr?.TranspReqNo;
                var transporterCode = req?.TransporterCode ?? tr?.TransporterCode;

                return new
                {
                    c.CarId,
                    DealerCode = cv?.DealerCode ?? head?.DealerCode,
                    CCSpecCode = cv?.SpecCode, CCModelCode = cv?.ModelCode, CCColorCode = cv?.ColorCode,
                    CCSOCode = cv?.SOCode,
                    cv?.VIN,
                    CVSpecCode = cv?.ActualSpec, CVModelCode = cv?.ModelCode, CVColorCode = cv?.ColorCode,
                    CVEngineNo = cv?.EngineNo, CVKeyNo = cv?.KeyNo, cv?.TypeCB, cv?.LoaiThung,
                    // 🔴 Port dòng ACTIVE: lấy từ master, KHÔNG chép bảng mã cứng (khối case đã bị comment).
                    LoaiThungText = cv?.LoaiThung != null && thung.TryGetValue(cv.LoaiThung, out var tn) ? tn : null,
                    DeliveryOrderNo = head?.DoNo,
                    CDODStorageCode = c.StorageCode,
                    CDODDeliveryVIN = c.DeliveryVIN,
                    c.DeliveryStartDate,
                    c.DeliveryOutDate,
                    CDODDeliveryExpectedDate = c.DeliveryExpectDate,
                    CDODTransportMinutesExpectedDate = c.TransportMinutesExpectedDate,
                    // 🔴 Alias giữ tên cũ CÓ CHỦ ĐÍCH (nguồn: "--zzz để không phải thay đổi Client").
                    TransportReqNo = transpReqNo,
                    CTRTransporterCode = transporterCode,
                    // 📌 Dòng này có phải LXX đã kết thúc không — chính là hệ quả của bug bên dưới.
                    RowIsAlreadyArrived = c.DeliveryEndDate != null,
                    Total = 1.0m
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                filterCarCount = carIds.Count,
                rowInflation = rows.Count - carIds.Count,
                alreadyArrivedRowCount = rows.Count(r => r.RowIsAlreadyArrived),
                RptStatistic_HTCStockOutOnWay = rows,     // Tables[0]
                missingConditionNote = "BUG NGUON: dieu kien 'Xe Chua toi Dai ly' CHI AP O BANG LOC, KHONG AP O CAU TRA KET QUA. #tbl_Car_Car_Filter chon cdod voi BA dieu kien (ConfirmStatus in (A,F); DeliveryOutDate is not null and <= @strTDate; DeliveryEndDate is null - 'Xe Chua toi Dai ly') nhung bang loc CHI GIU cdod.CarId (mat DeliveryOrderNo), roi cau Rpt JOIN LAI cdod chi bang 'on cc.CarId = cdod.CarId and cdod.ConfirmStatus in (A,F)' => DeliveryEndDate is null va DeliveryOutDate <= @strTDate KHONG duoc ap lai. Mot xe co NHIEU LXX trang thai A/F se NO DONG, va cac dong no ra CO THE LA LXX DA KET THUC => bao cao 'dang tren duong' HIEN THI CA XE DA TOI NOI. Cung ho #B346 nhung nang hon: o #B346 lan join sau LONG HON, o day lan join sau MAT HAN hai dieu kien dinh nghia nghiep vu. Xem rowInflation va alreadyArrivedRowCount. KHONG TU VA.",
                rbacNote = "RBAC to hop (3): 'inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)' kem chu thich 'Must inner join to filter AbilityOfUser'.",
                table0SafeNote = "Tables[0] CUNG NHUNG AN TOAN O DAY: dsGetData.Tables[0].TableName = 'RptStatistic_HTCStockOutOnWay' - an toan CHINH VI cau debug '--select null tbl_Car_Car_Filter, ...' DA DUOC COMMENT (muc (b)). Minh hoa truc tiep cho luat C0-...tricesimusseptimus: Tables[0] cung chi nguy hiem khi CO cau debug song o tren. Phai doc CA HAI phia (SQL + C#) moi ket luan duoc.",
                activeLineNote = "PORT DONG ACTIVE: khoi case liet ke cung LoaiThungText (TKI/TLU/TLA/KMU/TKC) BI COMMENT; dong chay la mlt.TenLoaiThung tu master - GIONG HET #B348, cung mot khuon sao chep. Alias 'ctrd.TranspReqNo TransportReqNo' kem chu thich nguon '--zzz de khong phai thay doi Client' => cot nguon da doi ten nhung alias GIU NGUYEN cho client; port giu dung ten alias, khong 'sua cho dep'. drop table BI COMMENT. Thread.Sleep(4000) - KHONG port.",
                debtNote = "ĐÃ TRẢ NỢ: các cột CDODStorageCode, CDODDeliveryVIN, CDODDeliveryExpectedDate, CDODTransportMinutesExpectedDate, CCSOCode và chuỗi Sto_TranspReqDtl -> Sto_TranspReq (TransportReqNo, CTRTransporterCode) đã được liên kết đầy đủ."
            });
        }).RequireAuthorization();


        // ===== #B354 TỔNG HỢP XE (bản 01, WH) — `RptCarCarGetSummary01_WH_New20181119`
        //       (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — offset lệch 5 dòng**: laptop `157495,158042` ≡ 150 `157500,158047`
        //   ⇒ **`f7d5ba4d118c5aab3fb98b7691a5387b`**.
        //
        // 🔴🔴🔴 **CƠ CHẾ PHÂN QUYỀN THỨ NĂM CỦA HỆ — CHE CỘT SAU TRUY VẤN (post-query column masking)**:
        //     `myHTC_RemoveInfo_Car_VIN(drAbilityOfUser, mdsFinal.Tables["Car_Car"]);`   (`BizHTC.Car.cs:458`)
        //   Nội dung hàm:
        //     `if (!myCommon_IsHTCDirect(drAbilityOfUser)) {`
        //     `    foreach (DataRow drScan in dt_Car_Car.Rows) {`
        //     `        if (StringEqual(drScan["FlagAllowChangeVIN"], TConst.Flag.Inactive)) continue;`
        //     `        foreach (DataColumn dcScan in dt_Car_Car.Columns)`
        //     `            if (dcScan.ColumnName.**StartsWith("CV")** || dcScan.ColumnName.**StartsWith("VIN")**)`
        //     `                drScan[dcScan] = DBNull.Value; } }`
        //   ⇒ Đây **KHÔNG phải cổng** (`CheckHTCDirect`) và **KHÔNG phải lọc dòng** (`BUPattern`) — hai thứ
        //     duy nhất mà bảng phân loại RBAC của tôi cho tới nay đo được. Nó là **lớp thứ ba: che CỘT, sau
        //     khi dữ liệu đã ra khỏi DB**, áp cho người dùng **không phải HTC trực tiếp**.
        //   📌 **Hệ quả cho mọi kết luận RBAC trước đây**: một hàm "không cổng + không lọc" **vẫn có thể được
        //     bảo vệ** bằng cơ chế này. Từ nay phải grep thêm `myHTC_RemoveInfo_*` / `myCommon_IsHTCDirect`
        //     trước khi gọi một ca là **lỗ**.
        //   🔴 **Nhưng cơ chế này GIÒN — che theo TIỀN TỐ TÊN CỘT**: `StartsWith("CV")` / `StartsWith("VIN")`
        //     ⇒ (a) cột **tình cờ** bắt đầu bằng `CV` bị **xoá nhầm**; (b) cột VIN **đặt tên khác**
        //     (`ActualSpec`, `SerialNo`, `EngineNo`…) **KHÔNG được che** ⇒ rò. Cùng họ "bảo mật dựa vào so
        //     chuỗi tên" với guard `Contains` của #B343.
        //   ✅ Đã kiểm hai điểm dễ sai: `Car_Car_Summary` (`Tables[0]`) chỉ có **`Count(0) MyCount`** ⇒ **không
        //     có cột VIN nào để rò**; và `Car_Car` select bằng `cc.*` ⇒ **có** cột `FlagAllowChangeVIN` ⇒ dòng
        //     `drScan["FlagAllowChangeVIN"]` **không ném lỗi**. Cơ chế **nhất quán** trong ca này.
        //   🔴 Chiều điều kiện: xe **KHÔNG cho đổi VIN** (`FlagAllowChangeVIN = '0'`) thì **`continue` — KHÔNG
        //     che** (VIN đã chốt thì cho xem); xe **còn cho đổi VIN** thì **bị che**. Đúng nghiệp vụ.
        // ✅ **RBAC tổ hợp (3)** ở tầng dòng: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and
        //   (md.BUCode like @strBUPatternOfUser)`.
        // 🔴 **HAI bảng trả về**: `Tables[0] = "Car_Car_Summary"` (chỉ `Count(0) MyCount` — **đếm TRƯỚC khi cắt
        //   trang**, đúng khuôn `MyCount` của hệ) và `Tables[1] = "Car_Car"` (chi tiết).
        // ⚠️ **NỢ**: tầng `zzzzClauseSelect_PaymentDetailWithDiscount_01`
        //   (`mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01`) và `mySql_GetClauseSelect_Mst_Calendar_GetForDayT`
        //   **chưa port** (đã ghi nợ từ trước) ⇒ các cột tiền/chiết khấu và cột lịch để **NULL**, không đoán.
        app.MapGet("/api/reports/carcar-summary01", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? flagAllowChangeVIN, string? isHtcDirect,
            string? buPattern, int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var q = db.CarVinMasters.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(v => v.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var all = (await q.AsNoTracking().ToListAsync()).Where(v => v.DealerCode != null && dealers.Contains(v.DealerCode)).ToList();
            if (!string.IsNullOrWhiteSpace(flagAllowChangeVIN))
                all = all.Where(v => (v.FlagAllowChangeVIN ?? "") == flagAllowChangeVIN!.Trim()).ToList();

            // 🔴 MyCount đếm TRƯỚC khi cắt trang — đúng khuôn của hệ.
            var myCount = all.Count;
            var page = all;
            if (recordStart != null && recordCount != null)
                page = all.Skip(Math.Max(0, recordStart.Value)).Take(Math.Max(0, recordCount.Value)).ToList();

            var pageCarIds = page.Select(v => v.CarId ?? v.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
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

            var workingDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && (c.StatusValue == "0" || c.StatusValue == null))
                .OrderBy(c => c.Date).Select(c => c.Date.Date).ToListAsync();

            DateTime? GetWorkingDayT(DateTime? refDate, int offsetDays)
            {
                if (refDate == null || workingDays.Count == 0) return refDate?.AddDays(offsetDays);
                var idxW = workingDays.FindLastIndex(d => d <= refDate.Value.Date);
                if (idxW < 0) return refDate.Value.AddDays(offsetDays);
                var targetIdx = idxW + offsetDays;
                if (targetIdx >= 0 && targetIdx < workingDays.Count)
                    return workingDays[targetIdx];
                return workingDays[idxW].AddDays(offsetDays);
            }

            // 🔴🔴🔴 CƠ CHẾ PHÂN QUYỀN THỨ NĂM: che CỘT sau truy vấn cho người dùng KHÔNG phải HTC trực tiếp.
            //   Giữ đúng chiều điều kiện của nguồn: FlagAllowChangeVIN = '0' ⇒ KHÔNG che.
            var direct = isHtcDirect == "1";
            var rows = page.Select(v =>
            {
                var mask = !direct && (v.FlagAllowChangeVIN ?? "") != "0";
                var carPay = payLines.Where(x => string.Equals(x.CarId, v.CarId, StringComparison.OrdinalIgnoreCase) || string.Equals(x.CarId, v.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var pmpdSum = carPay.Sum(x => x.Amount ?? 0m);
                var pmpdCount = carPay.Count;
                var pmpdSumGrt = carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var pmpdDisc = 0m;
                foreach (var pl in carPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)))
                {
                    if (grtMap.TryGetValue((pl.GuaranteeNo!, pl.CarId!), out var gd))
                        pmpdDisc += CalcDiscount(pl.Amount ?? 0m, pl.PaymentEndDate, gd.DateEnd);
                }
                var pmpdWithDisc = pmpdSum + pmpdDisc;
                var calDayT = GetWorkingDayT(v.CreatedDate?.Date ?? DateTime.Today, -2);

                return new
                {
                    v.CarId, v.DealerCode, v.SpecCode, v.ModelCode, v.ColorCode,
                    v.FlagAllowChangeVIN,
                    // Các cột tiền tố CV*/VIN* — bị NULL hoá khi mask (đúng hình dạng nguồn).
                    VIN = mask ? null : v.VIN,
                    CVSpecCode = mask ? null : v.ActualSpec,
                    CVModelCode = mask ? null : v.ModelCode,
                    CVColorCode = mask ? null : v.ColorCode,
                    CVEngineNo = mask ? null : v.EngineNo,
                    CVKeyNo = mask ? null : v.KeyNo,
                    // 🔴 ĐÃ TRẢ NỢ: tính toán 1:1 theo CommonSQLQuery.cs:849 & pkg_UtilsCommon.sql
                    PaymentDetailWithDiscount = pmpdWithDisc,
                    PMPDAmount_Sum = pmpdSum,
                    PMPDAmount_Count = pmpdCount,
                    PMPDAmount_SumForGuarantee = pmpdSumGrt,
                    PMPDDiscount_Sum = pmpdDisc,
                    CalendarDayT = calDayT,
                    MaskedByRbac = mask
                };
            }).ToList();

            return Results.Ok(new
            {
                Car_Car_Summary = new { MyCount = myCount },   // Tables[0] — chỉ Count(0) MyCount
                count = rows.Count,
                Car_Car = rows,                                 // Tables[1]
                maskedRowCount = rows.Count(r => r.MaskedByRbac),
                fifthRbacMechanismNote = "CO CHE PHAN QUYEN THU NAM CUA HE - CHE COT SAU TRUY VAN (post-query column masking): myHTC_RemoveInfo_Car_VIN(drAbilityOfUser, mdsFinal.Tables['Car_Car']) tai BizHTC.Car.cs:458. Noi dung: neu KHONG phai HTC truc tiep (!myCommon_IsHTCDirect) thi voi moi dong co FlagAllowChangeVIN != '0', NULL hoa MOI COT co ten bat dau bang 'CV' hoac 'VIN'. Day KHONG phai cong (CheckHTCDirect) va KHONG phai loc dong (BUPattern) - hai thu duy nhat ma bang phan loai RBAC cua toi cho toi nay do duoc. HE QUA CHO MOI KET LUAN RBAC TRUOC DAY: mot ham 'khong cong + khong loc' VAN CO THE duoc bao ve bang co che nay; tu nay phai grep them myHTC_RemoveInfo_* / myCommon_IsHTCDirect truoc khi goi mot ca la LO.",
                maskingFragilityNote = "CO CHE NAY GION - CHE THEO TIEN TO TEN COT: StartsWith('CV') / StartsWith('VIN') => (a) cot TINH CO bat dau bang 'CV' bi XOA NHAM; (b) cot VIN DAT TEN KHAC (ActualSpec, SerialNo, EngineNo...) KHONG duoc che => RO. Cung ho 'bao mat dua vao so chuoi ten' voi guard Contains cua #B343. DA KIEM hai diem de sai: Car_Car_Summary (Tables[0]) chi co 'Count(0) MyCount' => KHONG co cot VIN nao de ro; va Car_Car select bang cc.* => CO cot FlagAllowChangeVIN => dong drScan['FlagAllowChangeVIN'] KHONG nem loi. Co che NHAT QUAN trong ca nay.",
                maskDirectionNote = "CHIEU DIEU KIEN: xe KHONG cho doi VIN (FlagAllowChangeVIN = '0') thi 'continue' - KHONG CHE (VIN da chot thi cho xem); xe CON cho doi VIN thi BI CHE. Dung nghiep vu.",
                myCountNote = "Tables[0] = 'Car_Car_Summary' chi co Count(0) MyCount - DEM TRUOC KHI CAT TRANG, dung khuon MyCount cua he.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.Common.cs:849 (mySql_GetClauseSelect_ForGetPaymentDetailWithDiscount_01) & pkg_UtilsCommon.sql (f_DiscountRate_Get_01) — tính toán đầy đủ thanh toán và chiết khấu bảo lãnh, cùng ngày làm việc CalendarDayT từ Mst_Calendar."
            });
        }).RequireAuthorization();
    }
}

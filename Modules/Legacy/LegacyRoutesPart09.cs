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
    internal static void MapLegacyPart09(this WebApplication app)
    {

        // ===== 🔴 #1511 `Ser_Mst_Part_PartExtra_Get` (LIVE, `BizCarSv.Service.cs:4026`, WS `HTCWSCarSv/WSCarSv.asmx.cs:36303`) =====
        // Nguồn: `Ser_MST_Part t` INNER JOIN `Ser_Mst_PartGroup pg` INNER JOIN `Ser_MST_PartExtra smstpe` (on PartCode,
        //   `smstpe.FlagActive='1'`) — chỉ phụ tùng CÓ trong danh mục phụ tùng phát sinh. Lọc: `t.DealerCode` (list) ·
        //   `t.PartCode like` · (`t.VieName like` OR `t.EngName like` cùng `strPartNameList`) · `t.IsActive` (list).
        //   ⚠️ `strPartCodeList` dùng như PATTERN LIKE (không phải list) — nguồn `BuildClauseConditionSingle(..., "like", ...)`.
        //   ⚠️ `strPartNameList` áp cho CẢ `EngName` LẪN `VieName` (OR) — cùng một tham số hai cột.
        // Kết quả (K10) = cột `Ser_MST_Part` + ECHO: `TotalLimit` (smstpe) · `PartGroupName` (pg) · `PartTypeName` (pt) ·
        //   `Factor` (isnull(mcpf.Factor, mct.CusFactor) với `CusTypeID = NULL`) · `InStockQuantity`/`InShipmentQuantity`/
        //   `CouldUseQuantity`/`InventoryQuantity`/`BalanceLocationId` (từ `Ser_Inv_StockBalance`) · `PriceEffectTmp`/
        //   `PartPriceID` (giá hiệu lực mới nhất) · `PriceEffect = ISNULL(PriceEffectTmp, Price)` · `TSTPartCode`/`TSTPrice`/
        //   `TSTPriceBefore` (TST_Mst_Part).
        // ⚠️ Nguồn KHÔNG `ORDER BY` ở câu kết quả (chỉ trong `Row_Number`) ⇒ Mini sắp tường minh theo `PartCode`.
        // GREP TRƯỚC: Mini có `/api/partextramsts` (danh mục `Ser_MST_PartExtra`) nhưng KHÔNG có route nào port hàm này ⇒ GAP thật.
        app.MapGet("/api/serviceparts/part-extra", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? partCodeList, string? partNameList, string? isActiveList,
            int? recordStart, int? recordCount) =>
        {
            // Tập cơ sở: phụ tùng CÓ trong danh mục phụ tùng phát sinh đang hoạt động (INNER JOIN smstpe.FlagActive='1').
            var extraCodes = await db.PartExtraMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => x.PartCode).Distinct().ToListAsync();
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId && extraCodes.Contains(x.PartCode));
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dl = dealerCodeList.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                qy = qy.Where(x => x.DealerCode != null && dl.Contains(x.DealerCode));
            }
            // `t.PartCode like @strPartCodeList` — nguồn dùng PATTERN LIKE, không phải list.
            if (!string.IsNullOrWhiteSpace(partCodeList))
            {
                var pat = partCodeList.Trim().Replace("%", "");
                qy = qy.Where(x => x.PartCode.Contains(pat));
            }
            // `strPartNameList` áp cho CẢ EngName LẪN VieName (OR).
            if (!string.IsNullOrWhiteSpace(partNameList))
            {
                var pat = partNameList.Trim().Replace("%", "");
                qy = qy.Where(x => (x.EngName != null && x.EngName.Contains(pat)) || (x.PartName != null && x.PartName.Contains(pat)));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var norm = isActiveList.ToUpper().Replace("TRUE", "1").Replace("FALSE", "0");
                var al = norm.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                qy = qy.Where(x => al.Contains(x.FlagActive));
            }
            var myCount = await qy.CountAsync();
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount is > 0 ? recordCount!.Value : myCount;
            var parts = await qy.OrderBy(x => x.PartCode).Skip(start).Take(count).AsNoTracking().ToListAsync();

            var partCodes = parts.Select(x => x.PartCode).Distinct().ToList();
            var partIds = parts.Select(x => x.PartID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var groupCodes = parts.Select(x => x.PartGroupCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var typeIds = parts.Select(x => x.PartTypeID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var groups = await db.PartGroups.Where(x => x.OrgId == t.OrgId && groupCodes.Contains(x.GroupCode)).AsNoTracking().ToListAsync();
            var types = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId && typeIds.Contains((long?)x.Id)).AsNoTracking().ToListAsync();
            var extras = await db.PartExtraMsts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)).AsNoTracking().ToListAsync();
            // Giá hiệu lực mới nhất (RANK() OVER PARTITION BY PartId ORDER BY DateEffect DESC, rn=1, IsActive='1', DateEffect <= now).
            var now = DateTime.Now;
            var prices = await db.PartPrices.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)
                    && x.IsActive == "1" && x.EffectiveDate <= now).AsNoTracking().ToListAsync();
            var latestPrice = prices.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());
            // Tồn kho theo vị trí (`Ser_Inv_StockBalance`): SUM(InStockQuantity)/SUM(InShipmentQuantity) theo PartID.
            var balances = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var balByPart = balances.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => new
                {
                    TotalInStock = g.Sum(x => x.InStockQuantity),
                    TotalInShipment = g.Sum(x => x.InShipmentQuantity),
                    LocationId = g.Max(x => x.LocationID),
                });
            // Hệ số giá: `isnull(mcpf.Factor, mct.CusFactor)` với `CusTypeID = NULL` (nguồn join cứng NULL).
            var cpfNull = await db.CusPartFactors.Where(x => x.OrgId == t.OrgId && x.CusTypeID == null && x.PartID != null && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var cpfByPart = cpfNull.GroupBy(x => x.PartID!).ToDictionary(g => g.Key, g => g.First().Factor);
            var ctNull = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId && x.CusTypeCode == null).AsNoTracking().ToListAsync();
            var ctFactor = ctNull.Select(x => x.CusFactor).FirstOrDefault();
            // TST_Mst_Part theo PartCode.
            var tstParts = await db.TstParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.TSTPartCode)).AsNoTracking().ToListAsync();
            var tstByCode = tstParts.GroupBy(x => x.TSTPartCode).ToDictionary(g => g.Key, g => g.First());

            var items = parts.Select(x =>
            {
                var grp = groups.FirstOrDefault(g => g.GroupCode == x.PartGroupCode);
                var typ = types.FirstOrDefault(ty => ty.Id == x.PartTypeID);
                var ext = extras.FirstOrDefault(e => e.PartCode == x.PartCode);
                var lp = latestPrice.TryGetValue(x.PartCode, out var p) ? p : null;
                var bal = x.PartID != null && balByPart.TryGetValue(x.PartID, out var b) ? b : null;
                var tst = tstByCode.TryGetValue(x.PartCode, out var tp) ? tp : null;
                decimal? factor = (x.PartID != null && cpfByPart.TryGetValue(x.PartID, out var f)) ? f : ctFactor;
                var inStock = bal?.TotalInStock ?? 0m;
                var inShip = bal?.TotalInShipment ?? 0m;
                return new
                {
                    x.PartID, x.PartCode, x.PartName, x.EngName, x.Unit, x.Price, x.Cost, x.Location,
                    x.Quantity, x.MinQuantity, x.PartGroupCode, x.PartTypeID, x.Model, x.Note, x.FlagActive,
                    x.DealerCode, x.VAT, x.FreqUsed, x.FlagInTST,
                    TotalLimit = ext?.TotalLimit,
                    PartGroupName = grp?.GroupName,
                    PartTypeName = typ?.TypeName,
                    Factor = factor,
                    PriceEffectTmp = lp?.Price,
                    PartPriceID = lp?.Id,
                    PriceEffect = lp?.Price ?? x.Price,
                    InStockQuantity = inStock,
                    InShipmentQuantity = inShip,
                    CouldUseQuantity = inStock - inShip,
                    InventoryQuantity = inStock,
                    BalanceLocationId = bal?.LocationId,
                    TSTPartCode = tst?.TSTPartCode,
                    TSTPrice = tst?.TSTPrice,
                    TSTPriceBefore = tst?.TSTPriceBefore,
                };
            }).ToList();
            return Results.Ok(new { myCount, count = items.Count, items });
        }).RequireAuthorization();


        // Upsert theo mã phụ tùng: chưa có → Ser_Mst_Part_Create_20210303 (LIVE ở HTCWSCarSv:4141); đã có → Ser_Mst_Part_Update.
        app.MapPost("/api/serviceparts", async (ServicePartDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "Chưa nhập mã phụ tùng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "Chưa nhập tên phụ tùng." });
            if (dto.Price < 0 || dto.Cost < 0) return Results.BadRequest(new { error = "Giá/chi phí không hợp lệ." });
            if (dto.FreqUsed is not (null or "" or "Y" or "N")) return Results.BadRequest(new { error = "FreqUsed chỉ nhận Y/N." });
            if (dto.PartTypeID is long ptid && !await db.SerPartTypes.AnyAsync(p => p.OrgId == t.OrgId && p.Id == ptid))
                return Results.BadRequest(new { error = "Loại phụ tùng không tồn tại.", dto.PartTypeID });
            // #252: `Views/Services/FrmPart.cs` cũng kiểm `regex.IsMatch(txtMaDV.Text)`, nhưng ở màn này
            //   `txtMaDV` bind vào **`PartCode`** (:260, :279) ⇒ thông điệp "Mã phụ tùng…" ở đây là ĐÚNG nghĩa.
            if (HasSpecialChar(dto.PartCode.Trim()))
                return Results.BadRequest(new { error = "Mã phụ tùng không được phép chứa các ký tự đặc biệt" });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var ex = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (ex is not null)
            {
                // Ser_Mst_Part_Update: phụ tùng phải đang hoạt động (Ser_Part_NotActive); KHÔNG ghi Price, KHÔNG đổi FlagInTST.
                if (ex.FlagActive != "1") return Results.BadRequest(new { error = "Phụ tùng đã ngừng hoạt động, không sửa được (Ser_Part_NotActive).", ex.PartCode });
                ex.PartName = dto.PartName; ex.EngName = dto.EngName; ex.Unit = dto.Unit; ex.Cost = dto.Cost; ex.Location = dto.Location; ex.Quantity = dto.Quantity; ex.MinQuantity = dto.MinQuantity; ex.PartGroupCode = dto.PartGroupCode; ex.Model = dto.Model; ex.Note = dto.Note; ex.FlagActive = "1";
                ex.PartTypeID = dto.PartTypeID; ex.VAT = dto.VAT; ex.FreqUsed = string.IsNullOrEmpty(dto.FreqUsed) ? "N" : dto.FreqUsed;
                // #404: nguồn LIVE thật của Update (`Ser_Mst_Part_Update`) KHÔNG có nhánh TST override — chỉ
                // Create mới có. Giữ nguyên nhánh Update không đụng TST (đúng bất đối xứng nguồn).
                // #1134 §12: `Ser_Mst_Part_Update` (Service.cs:5407, có strIsActive) LUÔN ghi LogLUDateTime/LogLUBy —
                // cột đã có sẵn trên entity (#1070) nhưng endpoint gộp Create/Update này chưa từng wire cho nhánh SỬA.
                ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = (partnerUserCode ?? "system").Trim();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.PartCode, updated = true, ex.Price, ex.FlagInTST });
            }
            // ===== 🔴 #261 12 CỘT bổ sung của `TblSerMSTPart` (DbDefine.cs:663-693) =====
            // ===== 🔴🔴🔴 #947 companion-scan (#403 mở rộng): CREATE THẬT của nguồn KHÔNG phải `Ser_Mst_Part_Create`
            var r = new ServicePart { OrgId = t.OrgId, PartCode = code, PartName = dto.PartName, EngName = dto.EngName, Unit = dto.Unit, Price = dto.Price, Cost = dto.Cost, Location = dto.Location, Quantity = dto.Quantity, MinQuantity = dto.MinQuantity, PartGroupCode = dto.PartGroupCode, Model = dto.Model, Note = dto.Note, FlagActive = "1",
                PartTypeID = dto.PartTypeID, VAT = dto.VAT, FreqUsed = string.IsNullOrEmpty(dto.FreqUsed) ? "N" : dto.FreqUsed, FlagInTST = "0" };
            // Trùng mã TST_Mst_Part (không lọc IsActive) ⇒ FlagInTST='1' và Tên, ĐVT, VAT, Giá bán lấy theo TST.
            var tp = await db.TstParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.TSTPartCode == code);
            if (tp is not null) { r.PartName = tp.VieName; r.Unit = tp.Unit; r.VAT = tp.VAT; r.Price = tp.TSTPrice; r.FlagInTST = "1"; }
            // merge session-a #261/#1134: cột khối phụ TblSerMSTPart + 4 cột nhật ký lúc tạo (Ser_Mst_Part_Create_20210303).
            r.PartID = dto.PartID; r.DealerCode = dto.DealerCode; r.TotalPrice = dto.TotalPrice; r.BalanceLocationId = dto.BalanceLocationId;
            r.PriceEffect = dto.PriceEffect; r.TSTPrice ??= dto.TSTPrice; r.TSTPriceBefore = dto.TSTPriceBefore;
            r.CreatedDate = DateTime.Now; r.CreatedBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            db.ServiceParts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.PartCode, updated = false, r.Price, r.FlagInTST  });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #938 `Ser_Mst_Part_Import` (LIVE, `BizCarSv.Service.cs:5843`) — NHẬP HÀNG LOẠT DANH MỤC PHỤ TÙNG, CHƯA CÓ =====
        // Nguồn nhận DataSet Excel (`PARTCODE`/`ENGNAME`/`VIENAME`/`UNIT`/`VAT`/`MODEL`/`MINQUANTITY`/`COST`/`PRICE`/
        // `GROUPNAME`/`TYPENAME`), với 3 điểm nghiệp vụ đáng chú ý:
        //   1) Nếu `PartCode` ĐÃ có trong `TST_Mst_Part` (danh mục hãng), GHI ĐÈ `VieName`/`Unit`/`VAT`/`Price` bằng
        //      giá trị của TST — Excel gửi gì cũng bị bỏ qua cho bốn cột đó (đại lý không tự đặt giá cho PT hãng).
        //   2) `GroupName`/`TypeName` phải khớp một dòng ĐANG ACTIVE trong `Ser_Mst_PartGroup`/`Ser_Mst_PartType` của
        //      ĐÚNG đại lý — không thấy thì ném `..._PartGroupNotFound`/`..._PartTypeNotFound` (dừng cả dòng).
        //   3) Upsert theo `(PartCode, DealerCode)`.
        // 🔴 **Nợ #395 CHƯA đóng lan sang đây**: `PartGroup`/`SerPartType` (entity Mini của #839) không có cột
        // `DealerCode` (chưa retrofit — xem #921/#911 cùng họ) ⇒ tra theo TÊN không lọc được đại lý; giữ nguyên nợ đó,
        // không tự ý thêm cột giữa một lượt import (rủi ro regression 12+4 endpoint đang đọc hai bảng này).
        // ⚠️ Route KHÁC `/api/serviceparts/import` (đã có, port `FrmImportPart` — kênh WinForm, guard lỏng hơn,
        // KHÔNG override theo TST, KHÔNG tra Group/Type theo tên). Hai kênh nguồn riêng biệt, không phải trùng lặp
        // (đúng họ #397): WinForm gọi `FrmImportPart`, hệ ngoài/đối tác gọi thẳng WS `Ser_Mst_Part_Import`.
        app.MapPost("/api/serviceparts/import-catalog", async (List<ServicePartImportRowDto> rows, string? dealerCode,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dl = (dealerCode ?? "").Trim();
            var saved = new List<object>();
            var errors = new List<object>();
            foreach (var row in rows)
            {
                var code = (row.PartCode ?? "").Trim().ToUpperInvariant();
                if (code.Length == 0) { errors.Add(new { row.PartCode, error = "PartCode rong" }); continue; }
                var vieName = row.VieName; var unit = row.Unit; var vat = row.VAT; var price = row.Price;
                var tst = await db.TstParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TSTPartCode == code);
                if (tst is not null) { vieName = tst.VieName; unit = tst.Unit; vat = tst.VAT; price = tst.TSTPrice; }
                if (string.IsNullOrWhiteSpace(vieName)) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_VieNameNotEmty" }); continue; }
                if (string.IsNullOrWhiteSpace(unit)) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_UnitNotEmty" }); continue; }
                if (price is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_PriceNotEmty" }); continue; }
                if (row.MinQuantity is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_MinQuantityNotEmty" }); continue; }
                if (row.Cost is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_CostNotEmty" }); continue; }
                if (vat is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_VATNotEmty" }); continue; }
                var group = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupName == row.GroupName && x.FlagActive == "1");
                if (group is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_PartGroupNotFound", row.GroupName }); continue; }
                var type = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeName == row.TypeName && x.FlagActive == "1");
                if (type is null) { errors.Add(new { row.PartCode, error = "Ser_Mst_Part_Import_PartTypeNotFound", row.TypeName }); continue; }
                var r = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.DealerCode == dl);
                var by1174 = (partnerUserCode ?? "system").Trim(); var now1174 = DateTime.Now;
                var isNewPart1174 = r is null;
                if (r is null) { r = new ServicePart { OrgId = t.OrgId, PartCode = code, DealerCode = dl }; db.ServiceParts.Add(r); }
                // #1174 SUA BUG THAT: nguon Ser_Mst_Part_Import (BizCarSv.Service.cs:6102-6105 tao, :6206-6207/6223-6224
                // sua) ghi du 4 cot nhat ky khi tao / LogLUDateTime+LogLUBy khi sua tren dt_part_Check — port cu bo sot.
                if (isNewPart1174) { r.CreatedDate = now1174; r.CreatedBy = by1174; }
                r.LogLUDateTime = now1174; r.LogLUBy = by1174;
                r.EngName = row.EngName; r.PartName = vieName; r.Unit = unit; r.Model = row.Model;
                r.VAT = vat; r.MinQuantity = row.MinQuantity.Value; r.Cost = row.Cost.Value; r.Price = price.Value;
                r.PartGroupCode = group.GroupCode; r.PartTypeID = type.Id; r.FlagActive = "1";
                // #1175 SUA GAP THAT (khong chi audit-trail): nguon Ser_Mst_Part_Import CON tao/cap-nhat MOT dong
                // Ser_Inv_PartPrice (khoa PartID+DateEffect=HOM NAY, :6240-6241 tao moi neu khong thay dong nao, :6403
                // sua neu da co) — port cu CHUA TUNG cham bang gia, ca create lan update deu roi mat lich su gia.
                var priceRow = await db.PartPrices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code && x.EffectiveDate == now1174.Date);
                var isNewPrice1175 = priceRow is null;
                if (priceRow is null) { priceRow = new PartPrice { OrgId = t.OrgId, PartCode = code, EffectiveDate = now1174.Date }; db.PartPrices.Add(priceRow); }
                priceRow.PartName = vieName; priceRow.Price = price.Value; priceRow.IsActive = "1";
                if (isNewPrice1175) { priceRow.CreatedDate = now1174; priceRow.CreatedBy = by1174; }
                priceRow.LogLUDateTime = now1174; priceRow.LogLUBy = by1174;
                saved.Add(new { r.PartCode, r.PartName, r.Price, r.PartGroupCode, r.PartTypeID });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { savedCount = saved.Count, errorCount = errors.Count, saved, errors,
                tstOverrideNote = "PartCode co trong TST_Mst_Part thi VieName/Unit/VAT/Price lay tu TST, bo qua gia tri Excel gui.",
                dealerScopeDebtOnGroupType = "PartGroup/SerPartType (#839) chua co DealerCode (no #395 chua dong) - tra theo ten KHONG loc dai ly." });
        }).RequireAuthorization();


        // ===== 🔴 #374 XOÁ MASTER PHỤ TÙNG (`Ser_Mst_Part_Delete`, `Service.cs:4482`) =====
        // Guard: phụ tùng **đang được tham chiếu ở BẤT KỲ đâu** thì không cho xoá. Nguồn chạy MỘT câu lệnh
        // trả về **5 bảng kết quả** (mỗi bảng một nơi tham chiếu) rồi `foreach` qua **tất cả** các bảng —
        // bảng nào có dòng là ném lỗi `Ser_Part_NotDelete`. Vì chỉ hỏi "có tồn tại không", `select top 1`
        // **không** `order by` ở đây là **vô hại** (đúng loại guard).
        // Năm nơi tham chiếu: `Ser_ROPartItems` · `Ser_ServicePackagePartItems` ·
        //   `Ser_Inv_StockOutOrderDetail` · `Ser_Inv_StockInDetail` · `Ser_ROWarrantyReportPartItems`.
        //
        // 🔴 **PHẠM VI KIỂM ≠ PHẠM VI XOÁ** — lỗ hổng thật của nguồn:
        //   Guard chạy trên `_dbDealer`, nhưng lệnh xoá chạy trên `_dbMain` **và** `_dbWH`, còn `_dbDealer`
        //   thì **chỉ xoá khi** `bNeedTransaction_Dealer`. ⇒ Phụ tùng chỉ được tham chiếu ở Main/WH mà không
        //   có ở DB đại lý vẫn **qua được guard** rồi bị xoá khỏi Main/WH.
        // 🔴 **GUARD CÓ THỂ ĐẬU VÌ LÝ DO SAI**: bảng tạm `#tbl_part` dựng từ `ser_mst_part` **trên DB đại lý**.
        //   Phụ tùng không tồn tại ở DB đại lý ⇒ `#tbl_part` RỖNG ⇒ mọi `join` không ra dòng nào ⇒ guard đậu
        //   **rỗng tuếch**, rồi vẫn xoá ở Main/WH.
        // ⚠️ Nguồn khai `dtROPartItems` và `dtROServicePackagePartItems` rồi **không dùng đến** — biến chết;
        //   vòng lặp duyệt hết mọi bảng nên hai biến đó thừa.
        // 📌 MiniHTC dùng MỘT cơ sở dữ liệu ⇒ không tái hiện được lệch phạm vi; kiểm và xoá cùng một chỗ,
        //   và trả cờ `scopeDivergenceNote` để không ai tưởng đã port thiếu.
        app.MapDelete("/api/serviceparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (part is null) return Results.NotFound(new { code });

            // Năm nơi tham chiếu — ĐÚNG thứ tự của nguồn.
            var used = new List<string>();
            if (await db.RoPartItems.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ROPartItems (dòng phụ tùng của lệnh sửa chữa)");
            if (await db.ServicePackageParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ServicePackagePartItems (gói dịch vụ)");
            if (await db.SerStockOutOrderLines.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_Inv_StockOutOrderDetail (dòng lệnh xuất)");
            if (await db.PartStockInLines.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_Inv_StockInDetail (dòng phiếu nhập)");
            if (await db.WarrantyClaimPartItems.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ROWarrantyReportPartItems (dòng phụ tùng của BCBH)");

            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_Part_NotDelete",
                    message = "Phụ tùng đang được tham chiếu, không xoá được.",
                    code, referencedIn = used,
                });

            db.ServiceParts.Remove(part);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                code, deleted = true,
                checkedTables = 5,
                scopeDivergenceNote = "Nguồn KIỂM trên DB đại lý nhưng XOÁ trên Main + WH (đại lý chỉ khi có giao dịch) "
                    + "⇒ phụ tùng chỉ tham chiếu ở Main/WH vẫn qua guard. MiniHTC một CSDL nên kiểm và xoá cùng phạm vi.",
                vacuousGuardNote = "Nguồn dựng #tbl_part từ DB đại lý: phụ tùng không có ở đó ⇒ guard đậu rỗng tuếch.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #375 TIÊU ĐỀ BÁO CÁO theo đại lý (`Mst_ReportHeader`) =====
        // Nguồn có **BA nơi đọc cùng bảng này, ba hành vi khác nhau** — không thể port thành một hàm:
        //   1. `Mst_ReportHeader_Get`      (`Service.Report.cs:83`)  — `select top 1 rpt.*`, DB **Main**
        //   2. `Mst_ReportHeader_Getnew`   (`Service.Report.cs:196`) — `select top 1` + **ĐỔI NHÃN CỘT**, DB **Main**
        //   3. `SerMasterInitGet`          (`Master.cs:7811`)        — **KHÔNG `top 1`** (trả cả danh sách),
        //      đọc từ **CSDL CommonCenter** `[@strDBName_CommonCenter]`. `Service01.cs:13289` cũng đọc CommonCenter.
        //   ⇒ Cùng một tên bảng nhưng **hai CSDL khác nhau** và **một dòng vs cả danh sách**.
        //
        // 🔴 **TÊN CỘT NÓI DỐI, LẦN NÀY LÀ CỘT BỊ DÙNG LẠI**: bản (2) và (3) đổi nhãn khi trả về:
        //   `DealerName → info1` · `CompanyName → info2` · `CompanyAddress → info3` · `Website → info4`
        //   🔴 `Showroom1 → Tel` · `Showroom2 → Fax` · `Showroom3 → Mobile`
        //   ⇒ Ba cột mang tên 'phòng trưng bày' thực chất chứa **số điện thoại / fax / di động**. Ai đọc
        //     thẳng CSDL sẽ hiểu sai hoàn toàn. Giữ tên cột theo nguồn, nhưng nêu rõ ở entity và output.
        // 🔴 `top 1` **không** `order by` trong khi bộ lọc là **DANH SÁCH đại lý** (`BuildClauseConditionList`,
        //   ngăn cách `|`) ⇒ truyền nhiều đại lý thì nhận **tiêu đề của MỘT đại lý tuỳ ý**, và biểu mẫu sẽ được
        //   in với **thư đầu của đại lý khác**. Giữ 1:1 nhưng trả cờ để lộ ra.
        // ⚠️ Bản (1) viết marker khoá dòng **thiếu dấu đóng**: `--//[mylock` (2 chỗ), trong khi bản (2) viết đúng
        //   `--//[mylock]` ⇒ bộ hậu xử lý rowlock **không nhận ra** hai bảng của bản (1).
        app.MapGet("/api/reportheaders", async (AppDbContext db, ITenantContext t, string? dealers) =>
        {
            // Bộ lọc danh sách đại lý ngăn cách bằng "|" — đúng quy ước BuildClauseConditionList của nguồn.
            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var q0 = db.ReportHeaders.Where(x => x.OrgId == t.OrgId);
            if (codes.Count > 0) q0 = q0.Where(x => codes.Contains(x.DealerCode));

            // Hành vi (3): trả CẢ DANH SÁCH, có đổi nhãn cột.
            var rows = await q0.OrderBy(x => x.DealerCode).Select(x => new
            {
                x.DealerCode,
                x.DealerName, x.CompanyName, x.CompanyAddress, x.Website,
                x.Showroom1, x.Showroom2, x.Showroom3,
                info1 = x.DealerName, info2 = x.CompanyName, info3 = x.CompanyAddress, info4 = x.Website,
                Tel = x.Showroom1, Fax = x.Showroom2, Mobile = x.Showroom3,
                x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,   // #1275 §12
            }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                dealerFilter = codes,
                aliasNote = "info1..4 = DealerName/CompanyName/CompanyAddress/Website; Tel/Fax/Mobile = Showroom1/2/3.",
                repurposedColumnsNote = "Ba cột tên Showroom1/2/3 THỰC CHẤT chứa điện thoại/fax/di động — tên cột trong CSDL nói dối.",
                sourceDbNote = "Nguồn của hành vi này đọc từ CSDL CommonCenter; hai hàm Service.Report đọc từ DB Main.",
            });
        }).RequireAuthorization();


        // Hành vi (1)+(2): `top 1` KHÔNG `order by` trên một DANH SÁCH đại lý.
        app.MapGet("/api/reportheaders/one", async (AppDbContext db, ITenantContext t, string? dealers, string? shape) =>
        {
            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var q0 = db.ReportHeaders.Where(x => x.OrgId == t.OrgId);
            if (codes.Count > 0) q0 = q0.Where(x => codes.Contains(x.DealerCode));

            var all = await q0.AsNoTracking().ToListAsync();
            var one = all.FirstOrDefault();          // đúng nghĩa "top 1 không order by"
            if (one is null) return Results.Ok(new { found = false, dealerFilter = codes });

            var labeled = (shape ?? "labeled").Trim().ToLowerInvariant() != "raw";
            object payload = labeled
                ? new
                  {
                      one.DealerCode,
                      info1 = one.DealerName, info2 = one.CompanyName, info3 = one.CompanyAddress, info4 = one.Website,
                      Tel = one.Showroom1, Fax = one.Showroom2, Mobile = one.Showroom3,
                      one.CreatedAt, one.CreatedDate, one.CreatedBy, one.LogLUDateTime, one.LogLUBy,
                  }
                : new
                  {
                      one.DealerCode, one.DealerName, one.CompanyName, one.CompanyAddress,
                      one.Website, one.Showroom1, one.Showroom2, one.Showroom3,
                      one.CreatedAt, one.CreatedDate, one.CreatedBy, one.LogLUDateTime, one.LogLUBy,
                  };

            var distinctDealers = all.Select(x => x.DealerCode).Distinct().Count();
            return Results.Ok(new
            {
                found = true, header = payload,
                shape = labeled ? "labeled (Mst_ReportHeader_Getnew)" : "raw (Mst_ReportHeader_Get)",
                matchedCount = all.Count, distinctDealers,
                // Nhiều đại lý khớp ⇒ nguồn trả tiêu đề của MỘT đại lý tuỳ ý.
                ambiguous = distinctDealers > 1,
                ambiguousNote = distinctDealers > 1
                    ? "Bộ lọc khớp nhiều đại lý nhưng nguồn dùng `top 1` KHÔNG `order by` ⇒ biểu mẫu có thể in thư đầu của ĐẠI LÝ KHÁC."
                    : null,
                mylockNote = "Bản Mst_ReportHeader_Get viết marker `--//[mylock` THIẾU dấu đóng ⇒ hậu xử lý rowlock bỏ sót.",
            });
        }).RequireAuthorization();


        // #375 §12: đường GHI cho tiêu đề báo cáo (nguồn sửa bằng màn master riêng).
        app.MapPost("/api/reportheaders", async (ReportHeaderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "DealerCode bắt buộc." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.ReportHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == code);
            if (row is null)
            {
                row = new ReportHeader
                {
                    OrgId = t.OrgId,
                    DealerCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who,
                };
                db.ReportHeaders.Add(row);
            }
            row.DealerName = dto.DealerName; row.CompanyName = dto.CompanyName;
            row.CompanyAddress = dto.CompanyAddress; row.Website = dto.Website;
            row.Showroom1 = dto.Showroom1; row.Showroom2 = dto.Showroom2; row.Showroom3 = dto.Showroom3;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.LogLUBy ?? who;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.DealerCode, row.DealerName, row.CompanyName, row.CompanyAddress, row.Website,
                row.Showroom1, row.Showroom2, row.Showroom3,
                row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                saved = true
            });
        }).RequireAuthorization();


        app.MapDelete("/api/reportheaders/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.ReportHeaders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstReportHeaderNotFound", dealerCode = c });
            db.ReportHeaders.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { dealerCode = c, deleted = true });
        }).RequireAuthorization();


        // ===== 🔴 #400 CẬP NHẬT SỐ LƯỢNG **BO** TỪ MÀN TỒN KHO TỐI ƯU (`FrmTonKhoToiUu`) =====
        // TRACE 4 tầng, **hai lần tên nói dối**:
        //   `FrmTonKhoToiUu.btnUpdateBO_Click` → `Inventory.ReportService.SerMstPartUpdateBO`
        //   → WS **`Ser_MST_PartUpdateCusDebt`** → biz cùng tên (`Inventory.Report.cs:7849`).
        //   ⇒ Hàm tên 'UpdateBO' gọi web method tên 'UpdateCusDebt'; và cột thật được ghi là `CUSDEBT`.
        // 🔴 **CỘT BỊ DÙNG LẠI**: form khai `private const string colBO = "CUSDEBT"; //Nhap truc tiep`,
        //   đồng thời khai `colCusDebt = "CUSDEBT"` — **cùng một cột, hai tên hằng, hai ý nghĩa**.
        //   Ở màn này `CUSDEBT` là **số lượng BO nhập tay**, KHÔNG phải công nợ khách.
        // 🔴 **BỐN GUARD, xét TỪNG DÒNG** của bảng gửi lên:
        //   1. `…_DuplicateKeyDetail` — trùng khoá trong chính bảng đầu vào
        //   2. `…_NotActive` — phụ tùng không tồn tại **hoặc không còn hiệu lực**
        //   3. `…_CusDebtNotFormat` — giá trị không phải số
        //   4. `…_CusDebtNotFormat01` — giá trị **âm**
        // ⚠️ Chỉ gửi lên **những dòng người dùng đã SỬA** (form lọc `Status == ITEM_VALUE_STT_EDIT`).
        // ⚠️ Ghi `Ser_Mst_Part` trên **Main + WH + Dealer**, và `alEffectiveColumn` **RỖNG** ⇒ theo lệ đã đo
        //   ở #374/#381, dạng này **ghi mọi cột của bảng client gửi**, không chỉ `CUSDEBT`.
        // ⚠️ Màn đọc báo cáo bằng `Ser_ReportTonKhoToiUu(strPartCode)` nhưng hàm đó gọi WS **`Ser_InvReportPart`**,
        //   bọc mã đại lý + mã phụ tùng trong `%…%` (LIKE hai đầu).
        app.MapPost("/api/serviceparts/update-bo", async (PartUpdateBoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Items ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng dữ liệu rỗng." });

            // Guard 1: trùng khoá NGAY TRONG bảng đầu vào.
            var dupKey = rows.GroupBy(r => (r.PartCode ?? "").Trim().ToUpperInvariant())
                .FirstOrDefault(g => g.Count() > 1);
            if (dupKey is not null)
                return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_DuplicateKeyDetail",
                    message = "Trùng mã phụ tùng trong bảng gửi lên.", partCode = dupKey.Key });

            var updated = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.PartCode ?? "").Trim().ToUpperInvariant();

                // Guard 3: phải là SỐ.
                if (r.CusDebt is null)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_CusDebtNotFormat",
                        message = "Giá trị BO không phải số.", partCode = code });
                // Guard 4: KHÔNG được âm.
                if (r.CusDebt < 0m)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_CusDebtNotFormat01",
                        message = "Giá trị BO không được âm.", partCode = code, value = r.CusDebt });

                // Guard 2: phụ tùng phải tồn tại VÀ còn hiệu lực.
                var p = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code
                    && x.FlagActive == "1");
                if (p is null)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_NotActive",
                        message = "Phụ tùng không tồn tại hoặc không còn hiệu lực.", partCode = code });

                p.CusDebt = r.CusDebt;
                updated.Add(new { partCode = code, boQty = r.CusDebt });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = updated.Count, updated,
                columnMeaningNote = "Cột ghi là CUSDEBT nhưng ở màn Tồn kho tối ưu nó mang nghĩa SỐ LƯỢNG BO nhập tay, "
                    + "không phải công nợ khách — form khai colBO = \"CUSDEBT\" (//Nhap truc tiep).",
                namingNote = "Chuỗi gọi có HAI lần lệch tên: SerMstPartUpdateBO → WS Ser_MST_PartUpdateCusDebt.",
                editedRowsOnlyNote = "Form chỉ gửi những dòng người dùng ĐÃ SỬA (Status = ITEM_VALUE_STT_EDIT).",
                wholeRowWriteNote = "Nguồn truyền alEffectiveColumn RỖNG ⇒ ghi MỌI cột của bảng client gửi "
                    + "(lệ đã đo ở #374/#381), không chỉ CUSDEBT. MiniHTC chỉ ghi đúng cột này.",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #851 PARITY: BẬT / TẮT PHỤ TÙNG — `SerMstPartUpdateActive` (`Service.cs:5674`) =====
        // md5 `a07f2f19` (169 dòng), LIVE (4 vỏ bọc). **3B**: **KHỚP** máy 150. Mini đã có `/toggle` từ trước
        // nhưng **chưa hề có** luật "không cho hai phụ tùng cùng mã cùng hoạt động" ⇒ **vòng parity**, không tăng bộ đếm.
        //
        // 🔴🔴🔴 **`top 2` NHƯNG NGƯỠNG LẠI LÀ `>= 1` — HAI THIẾT KẾ TRỘN LẪN, KHÔNG CÁI NÀO CHẠY ĐÚNG**
        //   Khi bật (`strIsActive == Flag.Active`), nguồn tra:
        //     `GetTableContents(_dbDealer, "Ser_Mst_Part", "**top 2** *", "", "PartCode","=",…, "IsActive","=",Flag.Active, "DealerCode","=",…)`
        //     `if (dt_PartActiveCheck != null && dt_PartActiveCheck.Rows.Count **>= 1**) throw …Ser_Part_ActiveMuti;`
        //   ⇒ Lấy **2** dòng chỉ có nghĩa nếu ngưỡng là **`>= 2`** (để **loại chính mình** ra). Ngưỡng `>= 1` thì
        //     `top 1` là đủ. ⇒ Con số `2` là **tàn dư của thiết kế loại-chính-mình** chưa bao giờ được viết nốt.
        //   ⇒ Hệ quả thật: câu tra **không loại dòng đang thao tác** (`PartID <> @` **không có**). Nếu phụ tùng
        //     **đang hoạt động** mà gọi bật lại (thao tác **vô hại, idempotent**), câu tra **tìm thấy chính nó**
        //     ⇒ ném `Ser_Part_ActiveMuti` ⇒ **bật lại một phụ tùng đang bật thì báo lỗi "trùng"**.
        //   ⇒ Hai cách viết đúng: `top 1` + thêm `"PartID","<>",strPartID` + `>= 1`; **hoặc** `top 2` + `>= 2`.
        //     Nguồn **không** dùng cách nào trong hai.
        //   📌 Chú thích của chính tác giả ngay trên khối (“nếu PT đó đang ở trạng thái KHÔNG kích hoạt → chuyển sang
        //     kích hoạt thì check điều kiện bên dưới”) cho thấy **tiền đề** là "đang tắt" — nhưng **không dòng nào
        //     kiểm tiền đề đó**, nên nó chỉ là mong đợi, không phải ràng buộc.
        //
        // 🔴🔴 **GUARD TỒN TẠI ĐỌC `_dbDealer`, NHƯNG LỆNH GHI CHẠY TRÊN CẢ BA CSDL**
        //   `dt_Ser_Mst_Part = GetTableContents(**_dbDealer**, "Ser_Mst_Part", "top 1 *", "", "PartID","=",strPartID)`
        //   `if (… Rows.Count == 0) throw …Ser_PartCode_NotFound;`  rồi
        //   `_dbMain.SaveData(…)` · `_dbWH.SaveData(…)` · `if (bNeedTransaction_Dealer) _dbDealer.SaveData(…)`
        //   ⇒ Phụ tùng **có ở Main nhưng chưa đồng bộ xuống Dealer** ⇒ báo **`Ser_PartCode_NotFound`** dù Main **có**.
        //   ⇒ Biến thể của #845 (guard đọc một CSDL, ghi ở CSDL khác) nhưng **ngược chiều**: ở #845 guard **rộng hơn**
        //     phạm vi ghi nên bỏ sót; ở đây guard **hẹp hơn** nên **chặn nhầm**. Và `DataTable` mang **schema của Dealer**
        //     lại được `SaveData` lên Main/WH.
        //
        // 🔴 **`#region // Check` RỖNG — NHƯNG GUARD CÓ THẬT, CHỈ NẰM SAI CHỖ** (lần thứ TƯ gặp region rỗng
        //   sau #841, #843, #845): ở đây `#region // Check` chỉ chứa `string strTDate = …`, còn **cả hai** `throw`
        //   nằm trong `#region // **Update:**`.
        //   ⇒ Tinh chỉnh dấu hiệu "region Check rỗng": có **hai** trường hợp con — (i) **không có guard nào**
        //     (#841 `Ser_CustomerCareBth`, #843 `Mst_Param_Delete`, #845 `Ser_Mst_Model_Create`), và (ii) **guard có**
        //     nhưng **đặt trong region khác** (ca này). ⇒ Vẫn phải đọc trọn thân hàm, đừng kết luận từ tên region.
        // 📌 Mini: `/toggle` **giữ nguyên đường dẫn cũ** nhưng nay áp luật `Ser_Part_ActiveMuti` **có loại chính mình**,
        //   và khi bật lại một phụ tùng **đang bật** thì trả về **không đổi** thay vì báo lỗi như nguồn.
        // ===== 🔴🔴🔴 #882 MÀN MỚI (chỉ có trên cây 150): ĐỒNG BỘ THÔNG TIN PHỤ TÙNG TỪ TRUNG TÂM XUỐNG ĐẠI LÝ =====
        // `TST_Mst_Part_SyncPartInfo_DMSDealer` — `BizCarSv.Service.cs:16845` trên `V20.2023.Release`,
        // md5 `892297b3` (191 dòng), **1** vỏ bọc. **3B**: cây laptop **KHÔNG CÓ**. Hàng đợi **60** (#874).
        //
        // 🔴🔴🔴 **HÀM GUARD TÊN `CheckNOTExistPartID` NHƯNG KIỂM "PHẢI TỒN TẠI"**
        //     `private void **CheckNotExistPartID**(TDAL.IEzDAL dbAction, ref ArrayList …, string strPartID, out DataTable dt_Part)`
        //     `{ dt_Part = GetTableContents(dbAction, "Ser_Mst_Part", "top 1 *", "", "PartID","=",strPartID);`
        //     `  if (dt_Part == null || dt_Part.Rows.Count == **0**) throw …**Ser_PartID_NotExist**; }`
        //   ⇒ Tên nói *"kiểm KHÔNG tồn tại"*, thân làm *"phải TỒN TẠI"* — **ngữ nghĩa ngược hoàn toàn**.
        //   ⇒ Người đọc lướt sẽ tưởng đây là guard **chống trùng** khi thêm mới; thực ra nó **bắt buộc phải có sẵn**.
        //     Đây là ca rõ nhất của "tên nói dối" trong họ guard (nặng hơn #850/#872 vì nó đảo **ý nghĩa kiểm**).
        //   🔴 Và bên trong: `//, "IsActive", "=", "1"` **bị comment** ⇒ phụ tùng **đã vô hiệu hoá** vẫn qua guard.
        //
        // 🔴🔴🔴 **`'@LogLUDateTime'` VÀ `'@LogLUBy'` BAKE TRONG NHÁY — TRÊN CÂU `UPDATE`**
        //     `set … , msp.LogLUDateTime = '**@LogLUDateTime**' , msp.LogLUBy = '**@LogLUBy**'`
        //     `… StringUtils.Replace(…, "@LogLUDateTime", dtimeSys.ToString("yyyy-MM-dd HH:mm:ss"), "@LogLUBy", **strPartnerUserCode**)`
        //   ⇒ `strPartnerUserCode` đến **thẳng từ tham số WS** ⇒ **bề mặt SQL injection**, và ở đây là câu **UPDATE**
        //     nên hậu quả là **ghi**, không chỉ đọc (nặng hơn #846/#860/#868 vốn ở câu `select`).
        //
        // 🔴🔴 **ĐỒNG BỘ BỎ QUA NHÓM PHỤ TÙNG — HAI DÒNG BỊ COMMENT ĐỐI XỨNG**
        //     `--, mmsp.**PartGroupID**`                    (ở câu gom dữ liệu từ trung tâm)
        //     `--, msp.**PartGroupID** = t.PartGroupID`     (ở câu `update` xuống đại lý)
        //   ⇒ Port **dòng ACTIVE**: luồng đồng bộ **không bao giờ** cập nhật nhóm phụ tùng ⇒ nhóm ở đại lý
        //     **vĩnh viễn lệch** với trung tâm, kể cả khi trung tâm đổi nhóm. Các cột khác (`VieName`, `VAT`,
        //     `Unit`, `FlagInTST`, `MinQuantity`, `PartTypeID`, `Note`) **đều** được đồng bộ.
        //   ⇒ Hai dòng comment **đối xứng** (một ở `select`, một ở `update`) ⇒ là **quyết định có chủ ý** của ai đó,
        //     nhưng **không có chú thích lý do** ⇒ người sau không biết bật lại có an toàn không.
        //
        // ⚪ **"CHỈ UPDATE, KHÔNG THÊM MỚI" LÀ CỐ Ý VÀ NHẤT QUÁN**: chú thích nguyên văn
        //   `#region // Ser_MST_Part  **Chỉ có update không có thêm mới**`, và guard `CheckNotExistPartID` ném nếu
        //   phụ tùng **chưa có** ở đại lý ⇒ hai thứ **khớp nhau**. ⇒ Phụ tùng mới ở trung tâm **không** tự xuống đại lý;
        //   phải có đường tạo riêng. Ghi âm tính để không báo nhầm là "thiếu insert".
        // 🔴 **Guard chạy TRONG vòng lặp**: `for (i…) { … CheckNotExistPartID(_dbDealer, …); }` ⇒ **N+1** —
        //   đồng bộ 500 phụ tùng là 500 round-trip, giống #879.
        // 🔴 **Mã lỗi mặc định khác tên hàm**: `strErrorCodeDefault = TError.ErrCarSv.**TST_SendPartInfo_DMSDealer**`
        //   trong hàm tên `TST_Mst_Part_**SyncPartInfo**_DMSDealer` ⇒ họ #879 (mã lỗi mượn/lệch tên).
        // ⚪ Hàm **chỉ** chạm `_dbDealer` (mở/commit/rollback đúng một CSDL) ⇒ hợp với nghĩa "đồng bộ **xuống** đại lý";
        //   dữ liệu nguồn đọc từ `[@strDBName_CommonCenter].[dbo].Ser_MST_Part` ⇒ **DB trung tâm** (họ #853).
        // 📌 Mini: `POST /api/serviceparts/sync-from-center` — **đồng bộ CẢ nhóm phụ tùng** (cột nguồn bỏ qua),
        //   kiểm tồn tại **một lượt** thay vì N+1, và đặt tên guard **đúng nghĩa**.
        app.MapPost("/api/serviceparts/sync-from-center", async (ServicePartSyncDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Items ?? new List<ServicePartSyncLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "khong co dong nao de dong bo" });
            var ids = lines.Select(x => (x.PartID ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            // Kiem ton tai MOT LUOT (nguon goi CheckNotExistPartID trong VONG LAP => N+1).
            var rows = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && ids.Contains(x.PartID)).ToListAsync();
            var missing = ids.Where(i => rows.All(r => r.PartID != i)).ToList();
            if (missing.Count > 0)
            {
                return Results.NotFound(new
                {
                    error = "Ser_PartID_NotExist", partIds = missing,
                    note = "nguon CHI UPDATE, khong them moi — phu tung chua co o dai ly thi nem loi (co y va nhat quan)",
                });
            }
            var map = lines.GroupBy(x => (x.PartID ?? "").Trim()).ToDictionary(g => g.Key, g => g.Last());
            var updated = 0; var groupSynced = 0;
            foreach (var r in rows)
            {
                if (!map.TryGetValue(r.PartID!, out var s)) continue;
                if (s.VieName != null) r.PartName = s.VieName;
                if (s.VAT != null) r.VAT = s.VAT;
                if (s.Unit != null) r.Unit = s.Unit;
                if (s.FlagInTST != null) r.FlagInTST = s.FlagInTST;
                if (s.MinQuantity != null) r.MinQuantity = s.MinQuantity.Value;
                if (s.PartTypeID != null) r.PartTypeID = long.TryParse(s.PartTypeID, out var ptid2) ? ptid2 : r.PartTypeID;
                if (s.Note != null) r.Note = s.Note;
                // NGUON BO QUA cot nay (hai dong bi comment doi xung) — Mini DONG BO.
                if (s.PartGroupCode != null) { r.PartGroupCode = s.PartGroupCode; groupSynced++; }
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, partGroupSynced = groupSynced,
                onlyExistsOnMachine150_882 = "#882: TST_Mst_Part_SyncPartInfo_DMSDealer — BizCarSv.Service.cs:16845 tren V20.2023.Release, md5 892297b3 (191 dong), 1 vo boc; cay laptop KHONG CO",
                guardNameSaysNotExistButChecksMustExist = "#882 HAM GUARD TEN CheckNotExistPartID NHUNG KIEM PHAI TON TAI: private void CheckNotExistPartID(dbAction, ref ..., strPartID, out dt_Part) { dt_Part = GetTableContents(dbAction, Ser_Mst_Part, top 1 *, rong, PartID, =, strPartID); if (dt_Part == null || dt_Part.Rows.Count == 0) throw Ser_PartID_NotExist; } => ten noi kiem-KHONG-ton-tai, than lam phai-TON-TAI, NGU NGHIA NGUOC HOAN TOAN. Nguoi doc luot se tuong day la guard CHONG TRUNG khi them moi; thuc ra no BAT BUOC PHAI CO SAN. Nang hon #850/#872 vi no dao Y NGHIA KIEM",
                activeFilterCommentedInGuard = "ben trong guard: //, IsActive, =, 1 BI COMMENT => phu tung DA VO HIEU HOA van qua guard",
                bakesUserCodeIntoUpdateStatement = "@LogLUDateTime va @LogLUBy BAKE TRONG NHAY — TREN CAU UPDATE: set ..., msp.LogLUDateTime = (nhay)@LogLUDateTime(nhay), msp.LogLUBy = (nhay)@LogLUBy(nhay) roi StringUtils.Replace(..., @LogLUBy, strPartnerUserCode) — strPartnerUserCode den THANG tu tham so WS => BE MAT SQL INJECTION, va o day la cau UPDATE nen hau qua la GHI, khong chi doc (nang hon #846/#860/#868 von o cau select)",
                partGroupNotSynced = "DONG BO BO QUA NHOM PHU TUNG — HAI DONG BI COMMENT DOI XUNG: --, mmsp.PartGroupID (o cau gom du lieu tu trung tam) va --, msp.PartGroupID = t.PartGroupID (o cau update xuong dai ly) => port dong ACTIVE: luong dong bo KHONG BAO GIO cap nhat nhom phu tung => nhom o dai ly VINH VIEN LECH voi trung tam. Cac cot khac (VieName, VAT, Unit, FlagInTST, MinQuantity, PartTypeID, Note) DEU duoc dong bo. Hai dong comment DOI XUNG nen la quyet dinh CO CHU Y, nhung KHONG CO CHU THICH LY DO => nguoi sau khong biet bat lai co an toan khong. Mini DONG BO cot nay va dem partGroupSynced",
                updateOnlyIsIntentional = "AM TINH: chu thich nguyen van #region // Ser_MST_Part Chi co update khong co them moi, va guard CheckNotExistPartID nem neu phu tung CHUA CO o dai ly => hai thu KHOP NHAU. Phu tung moi o trung tam KHONG tu xuong dai ly, phai co duong tao rieng. Ghi am tinh de khong bao nham la thieu insert",
                guardInsideLoop882 = "GUARD CHAY TRONG VONG LAP: for (i...) { ... CheckNotExistPartID(_dbDealer, ...); } => N+1 — dong bo 500 phu tung la 500 round-trip, giong #879. Mini kiem MOT LUOT",
                errorCodeNameMismatch882 = "MA LOI MAC DINH KHAC TEN HAM: strErrorCodeDefault = TError.ErrCarSv.TST_SendPartInfo_DMSDealer trong ham ten TST_Mst_Part_SyncPartInfo_DMSDealer => ho #879",
                positiveSingleDbAndCentralSource = "AM TINH: ham CHI cham _dbDealer (mo/commit/rollback dung mot CSDL) => hop voi nghia dong bo XUONG dai ly; du lieu nguon doc tu [@strDBName_CommonCenter].[dbo].Ser_MST_Part => DB TRUNG TAM (ho #853)",
            });
        }).RequireAuthorization();

        app.MapPost("/api/serviceparts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.ServiceParts.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.PartCode == code);
            if (x is null) return Results.NotFound(new { code });
            var turningOn = x.FlagActive != "1";
            if (turningOn)
            {
                // Luat Ser_Part_ActiveMuti cua nguon — NHUNG co LOAI CHINH MINH (nguon khong loai).
                var otherActive = await db.ServiceParts.CountAsync(v => v.OrgId == t.OrgId
                    && v.PartCode == code && v.Id != x.Id && v.FlagActive == "1");
                if (otherActive > 0)
                {
                    return Results.Conflict(new
                    {
                        error = "Ser_Part_ActiveMuti", partCode = code, otherActiveCount = otherActive,
                        rule = "khong cho hai phu tung cung PartCode trong cung dai ly cung o trang thai hoat dong",
                    });
                }
            }
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            // #1135: nguồn `SerMstPartUpdateActive` (Service.cs:5674) ghi `IsActive`/`LogLUDateTime`/`LogLUBy` trong
            // CÙNG một `alEffectiveColumn`/`SaveData` — cột đã có sẵn từ #1134 nhưng endpoint toggle này chưa wire.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.PartCode, flagActive = x.FlagActive, turnedOn = turningOn,
                sourceFetchesTwoButTestsOne = "#851: khi bat, nguon tra GetTableContents(_dbDealer, Ser_Mst_Part, top 2 *, rong, PartCode, IsActive = Flag.Active, DealerCode) roi if (Rows.Count >= 1) throw Ser_Part_ActiveMuti. Lay 2 dong CHI co nghia neu nguong la >= 2 (de LOAI CHINH MINH); nguong >= 1 thi top 1 la du => con so 2 la TAN DU cua thiet ke loai-chinh-minh chua bao gio duoc viet not",
                sourceDoesNotExcludeItself = "cau tra KHONG loai dong dang thao tac (khong co PartID <> @) => neu phu tung DANG HOAT DONG ma goi bat lai (thao tac VO HAI, idempotent) thi cau tra TIM THAY CHINH NO => nem Ser_Part_ActiveMuti => bat lai mot phu tung dang bat thi bao loi trung. Hai cach viet dung: top 1 + PartID <> @ + >= 1, HOAC top 2 + >= 2; nguon khong dung cach nao trong hai",
                authorsCommentStatesUncheckedPremise = "chu thich cua chinh tac gia ngay tren khoi (neu PT do dang o trang thai KHONG kich hoat -> chuyen sang kich hoat thi check dieu kien ben duoi) cho thay TIEN DE la dang tat — nhung KHONG dong nao kiem tien de do, nen no chi la mong doi, khong phai rang buoc",
                existenceGuardReadsDealerButWritesThreeDbs = "guard ton tai doc _dbDealer (GetTableContents(_dbDealer, Ser_Mst_Part, top 1 *, rong, PartID, =, strPartID) roi if Rows.Count == 0 throw Ser_PartCode_NotFound) nhung lenh ghi chay _dbMain.SaveData + _dbWH.SaveData + _dbDealer.SaveData => phu tung CO o Main nhung chua dong bo xuong Dealer se bao Ser_PartCode_NotFound du Main CO. Bien the cua #845 nhung NGUOC CHIEU: o #845 guard RONG HON pham vi ghi nen bo sot; o day guard HEP HON nen CHAN NHAM. Va DataTable mang SCHEMA CUA DEALER lai duoc SaveData len Main/WH",
                emptyCheckRegionButGuardsExistElsewhere = "#region // Check chi chua string strTDate = ..., con CA HAI throw nam trong #region // Update: => TINH CHINH dau hieu region-Check-rong: co HAI truong hop con — (i) KHONG co guard nao (#841 Ser_CustomerCareBth, #843 Mst_Param_Delete, #845 Ser_Mst_Model_Create), (ii) guard CO nhung dat trong REGION KHAC (ca nay). Van phai doc tron than ham, dung ket luan tu ten region",
                twoMachinesVerified851 = "md5 chuan hoa a07f2f19 KHOP may 150",
            });
        }).RequireAuthorization();


        app.MapGet("/api/serpartorders", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? q) =>
        {
            var qy = db.SerPartOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer.Trim().ToUpper());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(q)) qy = qy.Where(x => (x.OrderNo != null && x.OrderNo.Contains(q.ToUpper())) || (x.OrderNoUser != null && x.OrderNoUser.Contains(q.ToUpper())) || (x.VIN != null && x.VIN.Contains(q)));
            var rows = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var sups = await db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id, x => new { x.SupplierCode, x.SupplierName });
            var items = rows.Select(x => new
            {
                x.Id, OrderPartID = x.Id, x.DealerCode, x.OrderNo, x.OrderNoUser, x.CreateDate, x.Status,
                NewStatus = x.Status != null && serPartOrderStatusNames.TryGetValue(x.Status, out var sn) ? sn : x.Status,   // nguồn: case op.status → N'Mới tạo'…
                x.ReceivePartDate, x.SendDate, x.SupplierID,
                SupplierCode = x.SupplierID is { } s1 && sups.TryGetValue(s1, out var sp1) ? sp1.SupplierCode : null,
                SupplierName = x.SupplierID is { } s2 && sups.TryGetValue(s2, out var sp2) ? sp2.SupplierName : null,
                x.UserCreate, x.UserApproved, x.ApprovedDate, x.TypeOrder, x.HTCConfirm, x.PartialShipment, x.TypeTransport, x.VIN, x.ConfirmNo, x.CusCharges,
                x.IsActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.FinishDate   // #411
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serpartorders/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.SerPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            var lines = await db.SerPartOrderDetails.Where(x => x.OrgId == t.OrgId && x.OrderPartID == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, OrderPartDetailID = x.Id, x.OrderPartID, x.PartID, x.Quantity, x.Factor, x.VAT, x.Cost, x.Discount, x.Note, x.Model, x.HTCConfirm,
                    x.MIP, x.OO, x.BO, x.OH, x.SOQ, x.ICC, x.DeliveryQuantity, x.LastDateDelivery, x.LogLUDateTime, x.LogLUBy,
                    RemainQuantity = x.Quantity - (x.DeliveryQuantity ?? 0) }).ToListAsync();   // #411
            return Results.Ok(new { header = h, NewStatus = h.Status != null && serPartOrderStatusNames.TryGetValue(h.Status, out var sn) ? sn : h.Status, lines });
        }).RequireAuthorization();


        // TẠO = `Ser_Part_OrderCreate` (PartOrder.cs:756). Guard: OrderNo trùng (cùng đại lý) ⇒ Ser_OrderPart_Exist; OrderNoUser trùng ⇒
        //   Ser_OrderPart_OrderNoUser_Exist (nguồn so `=` với tham số — rỗng không khớp vì cột chỉ được ghi khi khác rỗng); dòng chi tiết như trên.
        //   🔴 Create KHÔNG kiểm ConfirmNo (chỉ Update kiểm). OrderNo rỗng ⇒ sinh DH-{Dealer}-{yyMMdd}-NNN (client GenerateOrderPartNo).
        //   Chỉ ghi tham số khác rỗng; OrderNo/OrderNoUser ToUpper; IsActive "1"; CreatedDate/By + LogLU*.
        app.MapPost("/api/serpartorders", async (SerPartOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer == "") return Results.BadRequest(new { error = "Chưa chọn đại lý." });
            var orderNo = SerPoStr(dto.OrderNo)?.ToUpper();
            if (orderNo is null)
            {
                var pat = CmSeq.Pattern("DH-", dealer);
                orderNo = CmSeq.Next(await db.SerPartOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNo != null && x.OrderNo.StartsWith(pat)).Select(x => x.OrderNo!).ToListAsync(), pat);
            }
            if (await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNo == orderNo))
                return Results.BadRequest(new { error = $"Số đơn {orderNo} đã tồn tại.", code = "Ser_OrderPart_Exist" });
            var orderNoUser = SerPoStr(dto.OrderNoUser)?.ToUpper();
            if (orderNoUser != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNoUser == orderNoUser))
                return Results.BadRequest(new { error = $"Số đơn người dùng {orderNoUser} đã tồn tại.", code = "Ser_OrderPart_OrderNoUser_Exist" });
            if (SerPartOrderCheckLines(SerPoStr(dto.VIN), dto.Lines) is { } bad) return bad;
            if (dto.SupplierID is { } sid && !await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id == sid))
                return Results.BadRequest(new { error = $"Nhà cung cấp {sid} không tồn tại." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var h = new SerPartOrder
            {
                OrgId = t.OrgId, DealerCode = dealer, OrderNo = orderNo, OrderNoUser = orderNoUser, CreateDate = dto.CreateDate ?? now.Date,
                Status = SerPoStr(dto.Status) ?? "1", ReceivePartDate = dto.ReceivePartDate, SendDate = dto.SendDate, SupplierID = dto.SupplierID,
                UserCreate = SerPoStr(dto.UserCreate), UserApproved = SerPoStr(dto.UserApproved), ApprovedDate = dto.ApprovedDate, TypeOrder = SerPoStr(dto.TypeOrder),
                HTCConfirm = SerPoStr(dto.HTCConfirm), PartialShipment = SerPoStr(dto.PartialShipment), TypeTransport = SerPoStr(dto.TypeTransport), VIN = SerPoStr(dto.VIN),
                ConfirmNo = SerPoStr(dto.ConfirmNo), CusCharges = SerPoStr(dto.CusCharges), IsActive = "1", CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            };
            db.SerPartOrders.Add(h); await db.SaveChangesAsync();
            SerPartOrderAddLines(db, t.OrgId, h.Id, dto.Lines, who, now);
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, OrderPartID = h.Id, h.OrderNo, h.Status, lines = (dto.Lines ?? new()).Count });
        }).RequireAuthorization();


        // SỬA = `Ser_Part_OrderUpdate` → `UpdatePartOrder` (PartOrder.cs:1155/1265). Thứ tự guard nguồn:
        //   (1) OrderNoUser trùng đơn KHÁC cùng đại lý ⇒ Ser_OrderPart_Exist (mã nguồn dùng _Exist, không phải _OrderNoUser_Exist);
        //   (2) ConfirmNo trùng (cùng đại lý) ⇒ Ser_OrderPart_ConfirmNo_Exist — 🔴 nguồn KHÔNG loại chính đơn đang sửa ⇒ lưu lại đơn
        //       đã có ConfirmNo với CÙNG số sẽ bị chặn (port nguyên); (3) đơn phải tồn tại theo OrderPartID + DealerCode.
        //   Ghi header: rỗng ⇒ NULL cho OrderNoUser/ReceivePartDate/ApprovedDate/UserCreate/ConfirmNo/CusCharges; các cột còn lại chỉ ghi khi
        //   có. CreateDate KHÔNG đổi. Chi tiết: XOÁ HẾT rồi tạo lại (VIN có + không gửi dòng ⇒ giữ nguyên dòng cũ).
        //   🔴 Xoá-tạo-lại làm MẤT DeliveryQuantity đã nhập kho của các dòng (đúng nguồn).
        app.MapPost("/api/serpartorders/{id:long}/update", async (long id, SerPartOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var orderNoUser = SerPoStr(dto.OrderNoUser)?.ToUpper();
            if (orderNoUser != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNoUser == orderNoUser && x.Id != id))
                return Results.BadRequest(new { error = $"Số đơn người dùng {orderNoUser} đã tồn tại.", code = "Ser_OrderPart_Exist" });
            var confirmNo = SerPoStr(dto.ConfirmNo);
            if (confirmNo != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ConfirmNo == confirmNo))
                return Results.BadRequest(new { error = $"Số xác nhận {confirmNo} đã tồn tại.", code = "Ser_OrderPart_ConfirmNo_Exist" });
            var h = await db.SerPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dealer);
            if (h is null) return Results.BadRequest(new { error = "không tồn tại đơn hàng này", code = "Ser_Part_OrderUpdate" });
            var vin = SerPoStr(dto.VIN);
            var replaceLines = vin is null || (dto.Lines?.Count ?? 0) > 0;
            if (replaceLines && SerPartOrderCheckLines(vin, dto.Lines) is { } bad) return bad;
            if (dto.SupplierID is { } sid && !await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id == sid))
                return Results.BadRequest(new { error = $"Nhà cung cấp {sid} không tồn tại." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            if (dto.SupplierID is not null) h.SupplierID = dto.SupplierID;
            if (SerPoStr(dto.OrderNo) is { } on) h.OrderNo = on.ToUpper();
            h.OrderNoUser = orderNoUser;
            if (SerPoStr(dto.Status) is { } st) h.Status = st;
            h.ReceivePartDate = dto.ReceivePartDate;
            h.ApprovedDate = dto.ApprovedDate;
            if (dto.SendDate is not null) h.SendDate = dto.SendDate;
            h.UserCreate = SerPoStr(dto.UserCreate);
            if (SerPoStr(dto.UserApproved) is { } ua) h.UserApproved = ua;
            if (SerPoStr(dto.TypeOrder) is { } to) h.TypeOrder = to;
            if (SerPoStr(dto.HTCConfirm) is { } hc) h.HTCConfirm = hc;
            if (SerPoStr(dto.PartialShipment) is { } ps) h.PartialShipment = ps;
            if (SerPoStr(dto.TypeTransport) is { } tt) h.TypeTransport = tt;
            if (vin is not null) h.VIN = vin;
            h.ConfirmNo = confirmNo;
            h.CusCharges = SerPoStr(dto.CusCharges);
            h.LogLUDateTime = now; h.LogLUBy = who;
            if (replaceLines)
            {
                db.SerPartOrderDetails.RemoveRange(await db.SerPartOrderDetails.Where(x => x.OrgId == t.OrgId && x.OrderPartID == id).ToListAsync());
                SerPartOrderAddLines(db, t.OrgId, id, dto.Lines, who, now);
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.OrderNo, h.Status, h.ConfirmNo, linesReplaced = replaceLines });
        }).RequireAuthorization();


        // ===== Nhóm phụ tùng phân cấp (PartGroup — port 1:1 FrmPartGroup, TCMotor) =====
        app.MapGet("/api/partgroups", async (AppDbContext db, ITenantContext t, string? q, string? parent, string? active) =>
        {
            var query = db.PartGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.GroupCode.Contains(q!.ToUpper()) || (x.GroupName != null && x.GroupName.Contains(q!)));
            var byId = await db.PartGroups.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id, x => new { x.GroupCode, x.GroupName });
            if (!string.IsNullOrWhiteSpace(parent))
            {
                // #408 lọc nhóm cha nhận Id (ParentID) hoặc mã nhóm cha.
                long? pid = long.TryParse(parent, out var pidNum) ? pidNum : byId.Where(kv => kv.Value.GroupCode == parent.Trim().ToUpperInvariant()).Select(kv => (long?)kv.Key).FirstOrDefault();
                query = query.Where(x => x.ParentID == pid);
            }
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var all = await query.OrderBy(x => x.OrderId).ThenBy(x => x.GroupCode).Take(1000).AsNoTracking().ToListAsync();
            var items = all.Select(x => new
            {
                x.Id, x.GroupCode, x.GroupName, x.ParentID,
                parentCode = x.ParentID is { } p1 && byId.TryGetValue(p1, out var pg1) ? pg1.GroupCode : null,   // dẫn xuất hiển thị
                parentName = x.ParentID is { } p2 && byId.TryGetValue(p2, out var pg2) ? pg2.GroupName : null,
                x.OrderId, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.FamilyID, x.UpdatedAt   // merge #1508 #1316 §12
            }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/partgroups/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var gc = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == gc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartGroup_NotFound", groupCode = gc });
            string? parentCode = null; string? parentName = null;
            if (row.ParentID is { } pid)
            {
                var parent = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == pid);
                parentCode = parent?.GroupCode; parentName = parent?.GroupName;
            }
            return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.ParentID, parentCode, parentName, row.OrderId, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.FamilyID, row.UpdatedAt });
        }).RequireAuthorization();


        // Upsert theo mã nhóm = `Ser_MST_PartGroup_Create` (mới) / `_Update` (đã có) — BizCarSv.Master.cs:3840/4200.
        //   #408 ParentID = khoá (Id) nhóm cha như nguồn; Update: rỗng ⇒ NULL (nguồn gán DBNull + alEffectiveColumn), Create: rỗng ⇒ không gán.
        //   Vẫn nhận `ParentCode` kiểu cũ (đổi ra Id). Guard nhóm cha tồn tại + không tự trỏ là guard MiniHTC giữ lại (nguồn chọn từ lookup).
        //   Ghi DealerCode, CreatedBy (tạo) + LogLU* (cả hai) như nguồn.
        app.MapPost("/api/partgroups", async (PartGroupDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GroupCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "GroupCode", message = "Chưa nhập mã nhóm." });
            if (string.IsNullOrWhiteSpace(dto.GroupName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "GroupName", message = "Chưa nhập tên nhóm." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });
            var code = dto.GroupCode.Trim().ToUpperInvariant();
            var dup = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            if (dup is not null) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartGroupCode_Exist", groupCode = code });
            long? parentId = dto.ParentID;
            if (parentId is null && !string.IsNullOrWhiteSpace(dto.ParentCode))
            {
                var pc = dto.ParentCode.Trim().ToUpperInvariant();
                var pg = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == pc);
                if (pg is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_PartGroup_ParentNotFound", message = $"Nhóm cha {pc} không tồn tại." });
                parentId = pg.Id;
            }
            if (parentId is not null)
            {
                if (!await db.PartGroups.AnyAsync(x => x.OrgId == t.OrgId && x.Id == parentId)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_PartGroup_ParentNotFound", message = $"Nhóm cha (ParentID {parentId}) không tồn tại." });
            }
            var who = user.Identity?.Name ?? (partnerUserCode ?? "system").Trim(); var now = DateTime.Now;
            var dealer = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode.Trim().ToUpperInvariant();
            var r = new PartGroup
            {
                OrgId = t.OrgId, GroupCode = code, GroupName = dto.GroupName, ParentID = parentId, OrderId = dto.OrderId, FlagActive = fa,
                DealerCode = dealer, CreatedAt = now, CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = now, LogLUBy = who, UpdatedAt = now
            };
            db.PartGroups.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.GroupCode, r.GroupName, r.ParentID, r.OrderId, r.FlagActive, r.DealerCode, r.CreatedAt, r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, r.UpdatedAt, updated = false });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #839 MÀN MỚI: SỬA / XOÁ NHÓM PHỤ TÙNG — `Ser_MST_PartGroup_{Create,Update,Delete}` =====
        // `BizCarSv.Master.cs`, **cả ba LIVE** qua web WS (Mini mới có `GET`/`POST /api/partgroups` + `/toggle`):
        //   `:3839 Create` md5 `4edf08ca` (207 dòng, `SaveData`=**6**) → `this.checkExistPartGroupCode(...)`
        //   `:4189 Update` md5 `ec8846f5` (198, `SaveData`=**6**) → `this.checkExistPartGroupCodeModify(...)`
        //   `:4063 Delete` md5 `6628b66b` (117, `Raise`=**0**, `SaveData`=0) → **KHÔNG guard nào**
        //   **BƯỚC 3B**: md5 `Delete` trên máy 150 = `6628b66b` **KHỚP**.
        //
        // 🔴🔴🔴 **LẶP LẠI CHÍNH XÁC BẪY #818 — LẦN THỨ HAI ⇒ ĐÂY LÀ KHUÔN CHÉP-DÁN**
        //   `checkExistPartGroupCode` (dùng khi **TẠO**):
        //     `… "GroupCode","=",strGroupCode, "DealerCode","=",strDealerCode, "IsActive","=",**strIsActive**`
        //   `checkExistPartGroupCodeModify` (dùng khi **SỬA**):
        //     `… "PartGroupID","<>",strPartGroup**D**, "GroupCode","=",…, "DealerCode","=",…, "IsActive","=",**"1"**`
        //   ⇒ **Y hệt** cặp `checkExistSupplierCode` / `…Modify` ở **#818**: nhánh **TẠO** lọc theo `IsActive` **của chính
        //     bản ghi sắp tạo**, nhánh **SỬA** lọc cứng `"1"`.
        //   ⇒ Tạo nhóm phụ tùng với `IsActive = "0"` thì guard **chỉ tìm trong nhóm đã vô hiệu hoá** ⇒ **trùng mã với
        //     một nhóm ĐANG HOẠT ĐỘNG vẫn lọt**.
        //   📌 Gặp **hai lần với hai màn master khác nhau** (`SerSupplier*` ở `Inventory.Master.cs`, `Ser_MST_PartGroup_*`
        //     ở `Master.cs`) ⇒ **không còn là cá biệt**: đây là **khuôn chép-dán** của cặp helper `checkExist…Code` /
        //     `checkExist…CodeModify`. ⇒ Mọi màn master khác dùng cặp tên này **phải soi lại**.
        //   🔴 Và biến trong helper sửa tên là `strPartGroup**D**` — **thiếu chữ `I`** (đáng lẽ `strPartGroupID`),
        //     nguyên văn nguồn.
        //
        // 🔴🔴 **`Ser_MST_PartGroup_Delete` KHÔNG CÓ GUARD NÀO** — áp **#403**, trích **trọn** danh sách region:
        //   `#region // Temp:` · `#region // Init:` · `#region // **Delete:**` · catch · finally — **không** `#region Check`;
        //   `Raise` = 0, `this.Check*` = 0, `my*_Check*` = 0.
        //   Thân xoá là `delete t from Ser_MST_PartGroup t …` chạy trên **ba** CSDL
        //   (`_dbMain.ExecQuery` · `_dbWH.ExecQuery` · `_dbDealer.ExecQuery` — lại đúng **#742**).
        //   ⇒ **Xoá một nhóm phụ tùng không kiểm ràng buộc**: phụ tùng đang thuộc nhóm đó thành **mồ côi**, và
        //     nhóm con (`ParentCode`) cũng mất cha.
        //   ⇒ Đây là ca **thứ tư** trong nhóm 16 hàm `Delete` không guard của **#825** được đọc tay (sau `SerInsuranceDelete`
        //     #824, `Ser_Email_Attachment_Delete` #821, `Ser_Mst_Service_Delete` #825 — cái cuối hoá ra là **guard im lặng**).
        // 📌 Mini: `PUT /api/partgroups/{code}` và `DELETE /api/partgroups/{code}` — kiểm trùng mã **không phân biệt**
        //   `FlagActive` (vá bẫy #818), và **chặn xoá** khi còn phụ tùng/nhóm con tham chiếu (nguồn không kiểm).
        // ===== ⚪🔴 #840 QUÉT TRỌN CẶP `checkExist…Code` / `…CodeModify` (#818, #839) — **ĐÚNG HAI CA** =====
        // ⛔ **Thu hẹp phát biểu của chính #839**: ở đó tôi viết *"đây là khuôn chép-dán ⇒ mọi màn master khác dùng
        //   cặp tên này phải soi lại"*. Nay **soi hết** rồi: khuôn chỉ có **đúng hai** ca, và **cả hai đã được ghi**.
        //
        // **Phương pháp**: liệt kê mọi helper `…Modify` trong `TERP.BizCarSv/*.cs` (**13** cái), rồi với từng cái tìm
        // bản **CREATE** cùng tên (bỏ hậu tố `Modify`) và so **đối số thứ ba của mệnh đề `"IsActive"`**.
        //
        // 🔴 **HAI ca dùng BIẾN ở nhánh CREATE** (⇒ lỗ hổng đã ghi):
        //   `checkExistSupplierCode`  → `"IsActive","=",**strIsActive**`  (#818, `Inventory.Master.cs`)
        //   `checkExistPartGroupCode` → `"IsActive","=",**strIsActive**`  (#839, `Master.cs`)
        //   ⇒ Nhánh **SỬA** của cả hai đều lọc **cứng** `"1"` ⇒ bất đối xứng.
        //
        // ⚪ **BA cặp làm ĐÚNG — cứng `"1"` ở CẢ HAI nhánh**:
        //   `CheckExistPlateNo` (`Customer.cs`) · `checkExistLocationCode` (`Master.cs`) · `CheckExistPartCode` (`Service.cs`)
        //   ⇒ Tạo mới **luôn** so với nhóm **đang hoạt động** — đúng ý nghiệp vụ.
        //
        // ⚪ **SÁU cặp CREATE KHÔNG có `IsActive` chút nào** ⇒ kiểm **chặt hơn** (trùng mã là chặn, bất kể trạng thái):
        //   `CheckExistCamNo` · `CheckExistGroupRNo` · `CheckExistEngineerNo` (#819) · `CheckExistCavityNo` ·
        //   `CheckExistInsContractNo` · `CheckExistServicePackageNo`.
        //   Nhánh `Modify` của chúng lọc `TConst.Flag.Active` ⇒ **vẫn bất đối xứng nhưng theo chiều AN TOÀN**
        //   (tạo chặt hơn sửa), ngược hẳn hai ca lỗi ở trên.
        //
        // ⚪ **HAI cặp không có bản CREATE**: `CheckExistCusTypeName` · `CheckExistServiceCode` — chỉ tồn tại nhánh `Modify`.
        //
        // 📌 **Bài học đo lường**: hai lần gặp **chưa đủ** để gọi là "khuôn của tầng". Ở #820 phép lọc LIVE/CHẾT hạ
        //   8 ứng viên xuống 1; ở đây phép **liệt kê trọn họ** cho thấy 2/13 — và **11 cái còn lại làm đúng hoặc chặt hơn**.
        //   ⇒ Khi đã ghi "phải soi lại toàn bộ", **hãy soi ngay trong lượt kế tiếp** rồi chốt con số, đừng để lời cảnh báo
        //     treo lơ lửng — nó sẽ thành nợ mà người sau phải trả lại từ đầu.
        app.MapGet("/api/_meta/checkexist-code-pair-sweep", () => Results.Ok(new
        {
            trigger = "#818 (SerSupplier*) va #839 (Ser_MST_PartGroup_*) deu co checkExist...Code (TAO) loc IsActive = strIsActive trong khi ...CodeModify (SUA) loc cung 1",
            modifyHelpersFound = 13,
            narrowsClaimOf839 = "THU HEP phat bieu cua #839: o do viet day la khuon chep-dan => moi man master khac dung cap ten nay phai soi lai. Nay SOI HET: khuon chi co DUNG HAI ca, va ca hai DA duoc ghi",
            twoBuggyPairs = new[] { "checkExistSupplierCode -> IsActive = strIsActive (#818, Inventory.Master.cs)",
                "checkExistPartGroupCode -> IsActive = strIsActive (#839, Master.cs)" },
            threeCorrectPairs = new[] { "CheckExistPlateNo (Customer.cs)", "checkExistLocationCode (Master.cs)",
                "CheckExistPartCode (Service.cs)" },
            correctPairsExplanation = "cung 1 o CA HAI nhanh => tao moi LUON so voi nhom dang hoat dong, dung y nghiep vu",
            sixCreateHelpersWithoutIsActive = new[] { "CheckExistCamNo", "CheckExistGroupRNo", "CheckExistEngineerNo (#819)",
                "CheckExistCavityNo", "CheckExistInsContractNo", "CheckExistServicePackageNo" },
            sixExplanation = "CREATE khong co IsActive chut nao => kiem CHAT HON (trung ma la chan, bat ke trang thai). Nhanh Modify cua chung loc TConst.Flag.Active => van bat doi xung NHUNG theo chieu AN TOAN (tao chat hon sua), nguoc han hai ca loi",
            twoWithoutCreateCounterpart = new[] { "CheckExistCusTypeName", "CheckExistServiceCode" },
            measurementLesson = "HAI lan gap CHUA DU de goi la khuon cua tang. O #820 phep loc LIVE/CHET ha 8 ung vien xuong 1; o day phep LIET KE TRON HO cho thay 2/13 — va 11 cai con lai lam dung hoac chat hon. Khi da ghi phai soi lai toan bo thi HAY SOI NGAY o luot ke tiep roi chot con so, dung de loi canh bao treo lo lung",
        })).RequireAuthorization();

        app.MapPut("/api/partgroups/{code}", async (string code, PartGroupDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var gc = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == gc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartGroup_NotFound", groupCode = gc });
            var newCode = (dto.GroupCode ?? gc).Trim().ToUpperInvariant();
            if (!string.Equals(newCode, gc, StringComparison.OrdinalIgnoreCase))
            {
                // Va bay #818/#839: kiem trung ma KHONG phan biet FlagActive.
                var dup = await db.PartGroups.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.GroupCode == newCode);
                if (dup) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartGroupCode_Exist", groupCode = newCode });
                row.GroupCode = newCode;
            }
            if (dto.GroupName != null) row.GroupName = dto.GroupName;
            if (dto.ParentCode != null) row.ParentID = string.IsNullOrWhiteSpace(dto.ParentCode) ? null : await db.PartGroups.Where(x => x.OrgId == t.OrgId && x.GroupCode == dto.ParentCode.Trim().ToUpper()).Select(x => (long?)x.Id).FirstOrDefaultAsync();   // merge: ParentID (#408)
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && (dto.FlagActive == "0" || dto.FlagActive == "1")) row.FlagActive = dto.FlagActive;
            if (dto.OrderId != 0) row.OrderId = dto.OrderId;
            if (dto.DealerCode != null) row.DealerCode = dto.DealerCode;
            // #1071: Ser_MST_PartGroup_Update ghi lại LogLUDateTime/LogLUBy.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim(); row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.GroupCode, row.GroupName, row.ParentID, row.OrderId, row.FlagActive, row.DealerCode,
                row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                updated = true
            });
        }).RequireAuthorization();


        app.MapDelete("/api/partgroups/{code}", async (string code, AppDbContext db, ITenantContext t,
            bool? force) =>
        {
            var gc = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == gc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartGroup_NotFound", groupCode = gc });
            // Guard NGUON KHONG CO — Mini them: phu tung dang thuoc nhom, va nhom con.
            var partCount = await db.ServiceParts.CountAsync(x => x.OrgId == t.OrgId && x.PartGroupCode == gc);
            var childCount = await db.PartGroups.CountAsync(x => x.OrgId == t.OrgId && x.ParentID == row.Id);
            if ((partCount > 0 || childCount > 0) && force != true)
            {
                return Results.Conflict(new
                {
                    error = "nhom phu tung con duoc tham chieu",
                    groupCode = gc, partCount, childGroupCount = childCount,
                    hint = "goi lai voi force=true neu that su muon xoa",
                    sourceHasNoSuchGuard = true,
                });
            }
            db.PartGroups.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = gc,
                groupCode = gc, orphanedParts = partCount, orphanedChildGroups = childCount,
            });
        }).RequireAuthorization();

        app.MapPost("/api/partgroups/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            code = code.Trim().ToUpperInvariant();
            var x = await db.PartGroups.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.GroupCode == code);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartGroup_NotFound", groupCode = code });
            x.FlagActive = x.FlagActive == "1" ? "0" : "1";
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim(); x.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { x.Id, x.GroupCode, flagActive = x.FlagActive, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt });
        }).RequireAuthorization();


        // ===== Công nợ khách hàng dịch vụ + thu tiền (CusDebit — port 1:1 FrmCusDebitCreate/FrmCusPaymentCreate, TCMotor) =====
        // ===== 🔴 #555 CÔNG NỢ **BẢO HIỂM** VÀ **NHÀ CUNG CẤP** — MỘT BẢNG, BA LOẠI =====
        // ===== 🔴🔴🔴 #790 `SerInsuranceDebitDetailGet` ↔ `_WH` — CẶP NÀY **KHÔNG** LÀNH: KHÁC CHÍNH SÁCH KHOÁ VÀ KHÁC CSDL =====
        // `BizCarSv.Debit.cs:1314-1474` md5 `2a156e2f` (149 dòng) ↔ `BizCarSv.WH.cs:4814-4969` md5 `15480e2b` (145 dòng).
        // #625 đã đối chiếu cặp **nhà cung cấp** (`SerSupplierDebitDetailGet` ↔ `_WH`); đây là cặp **bảo hiểm**.
        //
        // 🔴🔴🔴 **HAI BẢN DÙNG HAI CHÍNH SÁCH KHOÁ KHÁC NHAU TRÊN CÙNG MỘT CÂU**
        //     bản đại lý: `FROM Ser_Insurance d **with(nolock)**` · `FROM Ser_CusDebit d **with(nolock)**` ·
        //                 `LEFT JOIN Ser_RO r **with(nolock)**` · `left join ser_car car **with(nolock)**` ·
        //                 `FROM […].Ser_Payment d **with(nolock)**`
        //     bản kho   : cùng những bảng đó nhưng viết `--//[mylock]` (marker house-style, để tầng DAL quyết định)
        //   ⇒ Cùng một báo cáo **công nợ bảo hiểm**: chạy ở **đại lý** thì **luôn đọc bẩn** (thấy được dữ liệu chưa commit),
        //     chạy ở **kho** thì không. Đây là khác biệt **hành vi**, không phải khoảng trắng.
        //   📌 Ngược chiều với #779/#788 (hai cặp đó lành) ⇒ **không được suy "cặp `_WH` nào cũng chỉ khác vỏ"**.
        //     Mỗi cặp phải diff riêng — đây là cặp thứ ba trong loạt và là cặp **đầu tiên lệch về chính sách khoá**.
        //
        // 🔴🔴 **`Ser_Payment` LẤY TỪ HAI CSDL KHÁC NHAU — VÀ ĐÂY LÀ SỐ TIỀN**
        //     bản đại lý: `FROM **[@strDBName_CommonCenter].[dbo]**.Ser_Payment d` (`@strDBName_CommonCenter` ←
        //                 `_strConfig_DBName_**Main**` — **lần thứ SÁU** gặp tên hằng nói dối này, sau #745/#750/#763/#768/#779)
        //     bản kho   : `from **Ser_Payment** d` (**cục bộ**)
        //   ⇒ Bảng phiếu thu của hai bản là **hai bảng vật lý khác nhau** ⇒ **số tiền đã thu có thể lệch nhau**
        //     giữa màn đại lý và màn kho, trong khi phần công nợ (`Ser_CusDebit`) thì cùng nguồn.
        //   ⚪ `and PaymentType = '2'` — mở hằng: `InsurancePayment = "2"` ⇒ **đúng** loại bảo hiểm (đã ghi ở #…).
        // 🔴 `left join ser_car car on r.CarID = car.carID **and r.CusID = car.CusID** and r.DealerCode = car.DealerCode`
        //   ⇒ lại là khuôn "join xe theo cả chủ xe" (#752, #788). ⚪ Nhưng ở đây là **LEFT** join ⇒ **không nuốt dòng nợ**,
        //     chỉ **mất thông tin xe** khi xe đã đổi chủ ⇒ nhẹ hơn hai ca kia, ghi đúng mức đó.
        // 🔴 Lớp mã lỗi: bản kho dùng `TError.**ErrCarSv_WH**.…` (khuôn đã đếm 128 lần ở #788, đính chính #491 ở #789).
        // Nguồn: `BizCarSv.Debit.cs:1314 SerInsuranceDebitDetailGet` · `:1475 SerSupplierDebitDetailGet`.
        // Endpoint: `GET /api/debits/detail?debitType=1|2|3`. **§12**: thêm `DebitType` · `InsNo` ·
        //   `SupplierCode` · `StockInID` vào `CusDebit`.
        //
        // 📐 **DIFF BA HÀM ANH EM** (#554 là loại 1) — cùng khuôn *ba bảng*, khác đúng bốn chỗ:
        //   · bảng **đối tượng**: `Ser_Customer` / `Ser_Insurance` / `Ser_Mst_supplier`
        //   · **khoá lọc**: `d.CusID` / `d.InsNo` / `d.SupplierID`
        //   · **hằng loại**: `DebitType/PaymentType = '1'` / `'2'` / `'3'`
        //   · **khoá nối chứng từ**: loại 1 và 2 nối `Ser_RO` qua `d.ROID`; loại **3** nối
        //     `Ser_Inv_StockIn` qua `d.**StockInID**` ⇒ **cùng một bảng công nợ, hai khoá nối khác nhau**.
        // 🔴 **CẢ BA LOẠI DÙNG CHUNG BẢNG `Ser_CusDebit`** — tên bảng nói "Cus" nhưng chứa cả nợ bảo hiểm
        //   và nợ nhà cung cấp. ⇒ Bất kỳ truy vấn nào **quên `DebitType`** sẽ **trộn ba loại nợ** vào một.
        //   MiniHTC trước nay chỉ có loại 1 và **không có cột `DebitType`** ⇒ nay bổ sung; endpoint cũ
        //   `/api/cusdebits` vẫn giữ nguyên hành vi vì dữ liệu cũ mặc định `'1'`.
        // 🔴 **Bộ lọc lại dùng chung alias `d` cho cả ba câu** (như #554): với loại 2 thì `d.InsNo` phải tồn tại
        //   trên **cả** `Ser_Insurance`, `Ser_CusDebit` **và** `Ser_Payment` — ba bảng bắt buộc có cùng tên cột,
        //   nếu một bảng đổi tên cột là **SQL nổ** (lớp lỗi alias #537).
        // ⚠️ **Hai quy ước khoá đọc trong CÙNG một file**: bản bảo hiểm viết `with(nolock)` **thẳng**,
        //   bản khách và bản nhà cung cấp dùng dấu `--//[mylock]`. Chép nguyên trạng, không "sửa cho đều".
        // ⚠️ Bản nhà cung cấp lọc theo tham số tên `strSupplierIDConditionList` nhưng cột select là
        //   `d.SupplierCode` — **tên tham số và tên cột lệch nhau** (ID vs Code).
        app.MapGet("/api/debits/detail", async (AppDbContext db, ITenantContext t,
            string? debitType, string? cusId, string? insNo, string? supplierCode, string? dealerCode) =>
        {
            var type = (debitType ?? "1").Trim();
            if (type is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "debitType chỉ nhận 1 (khách), 2 (bảo hiểm), 3 (nhà cung cấp)." });

            // ===== 🔴 #574 DIFF BA BẢN `*DebitDetailGet` — CÙNG KHUNG, KHÁC BẢNG NỐI VÀ KHÁC CHIẾN LƯỢC KHOÁ =====
            // Ba hàm: `SerCusDebitDetailGet` (`:997`, #554) · `SerInsuranceDebitDetailGet` (`:1314`) ·
            //   `SerSupplierDebitDetailGet` (`:1475`). Mỗi hàm trả **BA bảng**: danh mục đối tượng · nợ · phiếu thu.
            // 📐 Khác biệt thật (luật #414 — nằm ở **danh sách cột** và **bảng nối**, không ở `where`):
            //   · bảo hiểm: danh mục `Ser_Insurance` (`InsNo`, `InsVieName`, `Address`, `TelePhone`, `Email`),
            //     nợ nối `Ser_RO` **và** `ser_car` (3 điều kiện) để lấy `RONo` + **`PlateNo`**;
            //   · nhà cung cấp: danh mục `Ser_Mst_supplier` (`SupplierCode`, `SupplierName`, `Phone`,
            //     **`ContactName`**, **`ContactPhone`**), nợ nối `Ser_Inv_stockIn` để lấy `StockInNo`;
            //   · hằng lọc: `DebitType='2'`/`PaymentType='2'` so với `'3'`/`'3'`.
            // 🔴 **MỘT CHUỖI MỆNH ĐỀ CHÈN VÀO CẢ BA CÂU `SELECT` KHÁC BẢNG**: `zzzzClauseWhere_strInsNoConditionList`
            //   (và bản NCC là `…strSupplierIDConditionList`) xuất hiện **ba lần** — trong câu danh mục, câu nợ, và
            //   câu phiếu thu — mà **cả ba bảng đều đặt alias `d`**. Chỉ cần một bảng thiếu cột đó là **hỏng cả câu**.
            //   Cùng dạng với cảnh báo alias dùng chung đã ghi ở #554.
            // 🔴 **HAI BẢN SINH ĐÔI DÙNG HAI CHIẾN LƯỢC KHOÁ KHÁC NHAU**: bản **bảo hiểm** viết `with(nolock)` trên
            //   **mọi** bảng (đọc bẩn); bản **nhà cung cấp** viết `--//[mylock]` (chuẩn khoá của hệ). Cùng chức năng,
            //   cùng tác giả, hai kiểu — nên số dư hai màn có thể "sạch" khác nhau khi hệ đang ghi.
            // ⚠️ Bản NCC còn thừa biến `int nTidSeq = 0;` (bản bảo hiểm không có) — dấu vết chép hàm.
            // ⚠️ Bản NCC lọc theo `d.**SupplierID**` trong khi câu danh mục chọn `d.**SupplierCode**` — hai tên cột
            //   khác nhau trên cùng bảng; MiniHTC chỉ mô hình hoá `SupplierCode` nên lọc theo mã, nêu cờ.
            //
            // ===== 🔴🔴 #558 SỬA LẠI #555: MiniHTC **ĐÃ CÓ BA BẢNG RIÊNG**, không phải một bảng ba loại =====
            // #555 đọc `db.CusDebits` cho **cả ba** loại vì nguồn dùng chung `Ser_CusDebit`. Nhưng grep route
            //   (`/api/debits/search`, `:27235` — cụm #213/#214/#215) cho thấy MiniHTC **từ trước** đã tách:
            //   `CusDebits` (khách) · `InsDebits` (bảo hiểm) · `SupplierDebits` (nhà cung cấp).
            // ⇒ Nếu giữ nguyên #555 thì `debitType=2|3` **luôn trả rỗng** — dữ liệu nằm ở hai bảng kia.
            //   Nay đọc **đúng bảng theo loại**; cột `DebitType` thêm ở #555 vẫn giữ để đánh dấu nguồn gốc
            //   dữ liệu nhập từ hệ cũ (nơi cả ba loại nằm chung một bảng).
            // 📌 Bài học quy trình: BƯỚC 2 phải grep **cả ROUTE** (`MapGet("/api/…")`), không chỉ tên hàm nguồn —
            //   ở đây tên hàm `SerCusDebitSearch` chỉ xuất hiện trong **chú thích** nên grep tên trượt,
            //   và lỗi lộ ra ở **cảnh báo route trùng** lúc build chứ không phải lúc đọc.
            object? party = null;
            var debits = new List<object>();
            var debitIds = new List<long>();
            if (type == "1")
            {
                var cus = (cusId ?? "").Trim();
                if (cus.Length == 0) return Results.BadRequest(new { error = "Loại 1 cần cusId." });
                var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cus);
                party = c is null ? null : new { c.CusCode, c.CusName, c.Address, c.ContName };
                var rows1 = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == cus)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, x.DebitNo, key = x.CusId, name = x.CusName, doc = x.RONo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.DealerCode, x.CreatedAt }).ToListAsync();   // #1457 §12
                debits.AddRange(rows1);
                debitIds.AddRange(rows1.Select(x => x.Id));
            }
            else if (type == "2")
            {
                var ins = (insNo ?? "").Trim();
                if (ins.Length == 0) return Results.BadRequest(new { error = "Loại 2 cần insNo." });
                // MiniHTC lưu danh mục bảo hiểm theo InsCompanyCode (nguồn dùng Ser_Insurance.InsNo).
                var i = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == ins);
                // #574 §12: nguồn chọn thêm Address/TelePhone/Email ở bảng danh mục bảo hiểm.
                party = i is null ? null : new { i.InsCompanyCode, i.InsCompanyName, i.FlagActive,
                    i.Address, tel = i.Tel, i.Fax, i.Website };
                var rows2 = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.InsNo == ins)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, x.DebitNo, key = x.InsNo, name = x.InsName, doc = x.RONo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1457 §12
                debits.AddRange(rows2);
                debitIds.AddRange(rows2.Select(x => x.Id));
            }
            else
            {
                var sup = (supplierCode ?? "").Trim();
                if (sup.Length == 0) return Results.BadRequest(new { error = "Loại 3 cần supplierCode." });
                var sp = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == sup);
                // #574 §12: nguồn chọn thêm ContactName/ContactPhone ở bảng danh mục nhà cung cấp.
                party = sp is null ? null : new { sp.SupplierCode, sp.SupplierName, sp.Address, sp.Phone,
                    sp.ContactName, sp.ContactPhone };
                var rows3 = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == sup)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, DebitNo = (string?)null, key = x.SupplierCode, name = (string?)null, doc = x.StockInNo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1457 §12
                debits.AddRange(rows3);
                debitIds.AddRange(rows3.Select(x => x.Id));
            }


            // Mỗi loại nợ có bảng phiếu thu RIÊNG trong MiniHTC (nguồn dùng chung Ser_Payment + PaymentType).
            List<object> payments = new();
            if (type == "1")
            {
                var pq = db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.CusDebitId));
                if (!string.IsNullOrWhiteSpace(dealerCode)) pq = pq.Where(x => x.DealerCode == dealerCode!.Trim());
                payments.AddRange((await pq.OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.CusDebitId, x.PaymentNo, x.DealerCode, x.PayPersonName,
                        x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt }).ToListAsync()).Cast<object>());   // #1457 §12
            }
            else if (type == "2")
            {
                payments.AddRange((await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.InsDebitId))
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.InsDebitId, x.PaymentNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1457 §12
                    .ToListAsync()).Cast<object>());
            }
            else
            {
                payments.AddRange((await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.SupplierDebitId))
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.SupplierDebitId, x.PaymentNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1457 §12
                    .ToListAsync()).Cast<object>());
            }

            return Results.Ok(new
            {
                debitType = type, party, partyFound = party is not null,
                debits, debitCount = debits.Count,
                payments, paymentCount = payments.Count,
                oneTableThreeDebitTypesInSource = "Ser_CusDebit chua ca no khach (1), bao hiem (2), nha cung cap (3)",
                miniHtcUsesThreeSeparateTables = "CusDebits / InsDebits / SupplierDebits — sua lai #555",
                // ===== #574 =====
                catalogColumnsPerType = "bao hiem: Address/TelePhone/Email; NCC: Phone/ContactName/ContactPhone",
                docTableJoinedPerType = "1,2 -> Ser_RO (ban bao hiem noi them ser_car lay PlateNo); 3 -> Ser_Inv_stockIn (StockInNo)",
                oneClauseInjectedIntoThreeSelects = "zzzzClauseWhere_str...ConditionList xuat hien o CA BA cau (danh muc, no, phieu thu) va ca ba deu dat alias d",
                // ===== #790 PARITY bản kho `SerInsuranceDebitDetailGet_WH` (`BizCarSv.WH.cs:4814`) =====
                insurancePairIsNotClean = "#790: cap BAO HIEM KHONG lanh nhu cap NCC (#625). Ban dai ly dung with(nolock) THO tren ca 5 bang, ban kho dung marker --//[mylock] => chay o dai ly thi LUON doc ban, chay o kho thi khong",
                insurancePaymentTableFromDifferentDb = "#790: ban dai ly doc [@strDBName_CommonCenter].[dbo].Ser_Payment (= _strConfig_DBName_Main — lan thu SAU sau #745/#750/#763/#768/#779), ban kho doc Ser_Payment CUC BO => so tien DA THU co the lech nhau giua man dai ly va man kho",
                insuranceCarJoinIsLeftNotInner = "#790 AM TINH: left join ser_car ... and r.CusID = car.CusID — cung khuon join xe theo chu xe (#752/#788) NHUNG la LEFT => khong nuot dong no, chi mat thong tin xe khi xe doi chu",
                insurancePaymentTypeConstantVerified = "#790: and PaymentType = 2 khop hang InsurancePayment = 2",
                // ===== #625 PARITY bản kho `SerSupplierDebitDetailGet_WH` (`BizCarSv.WH.cs:4661`) =====
                whVariantMd5Verified = "3B: ban _WH md5 2b9b2746 va ban dai ly md5 e38039b0 — CA HAI khop 2 may",
                fourthEvidenceOfPerGatewayCatalogSplit = "DIFF hai ban: ban dai ly doc [CommonCenter].[dbo].Ser_Payment, ban _WH doc Ser_Payment CUC BO; ngoai ra khong con khac biet nghia nao (chi khac hoa/thuong SELECT/select va khoang trang) => ca thu TU sau #619 sys_user, #621 ser_mst_Model, #624 Ser_GroupRepair",
                filterOnColumnNeverReturned = "cau DANH MUC loc bang d.SupplierID nhung danh sach cot chi tra SupplierCode/SupplierName/Address/Phone/ContactName/ContactPhone — KHONG tra SupplierID => client loc duoc bang mot khoa ma no KHONG BAO GIO nhin thay; hai cau con lai dung select d.* / select * nen CO tra SupplierID => ba cau, hai hop dong khac nhau",
                supplierIdColumnDoesExist = "KIEM TRA AM TINH: da nghi d.SupplierID tren bang danh muc la cot khong ton tai (cau do chi liet ke SupplierCode); truy tiep thay ser_mst_supplier sup … sup.SupplierID o BizCarSv.WH.cs => cot CO that => KHONG phai loi Invalid column name. Ghi lai de luot sau khong bao nham",
                tableNameCasingInconsistent = "cung mot bang viet ba kieu trong cung tang biz: Ser_Mst_supplier / Ser_Mst_Supplier / ser_mst_supplier — vo hai tren collation CI, nhung la bay khi doi chieu bang grep phan biet hoa thuong",
                debitTypeAndPaymentTypeAreLiterals = "no NCC = DebitType 3 tren Ser_CusDebit, phieu thu = PaymentType 3 tren Ser_Payment — hai hang literal roi rac, khong qua TConst",
                stockInLeftJoinAlive = "left join Ser_Inv_stockIn r on d.StockInID = r.StockInID — WHERE khong co dieu kien nao tren r (ba menh de zzzz deu dat alias d) => LEFT con song, no chua gan phieu nhap van ra (am tinh #414)",
                noOrderByInAllThreeSelects = true,
                readOnlyButOpensTransaction = "bNeedTransaction = true o CA HAI ban du ham chi doc",
                twinsUseDifferentLockingStrategy = "ban bao hiem with(nolock) tren moi bang; ban NCC dung --//[mylock]",
                supplierFilterColumnMismatch = "nguon loc d.SupplierID nhung cau danh muc chon d.SupplierCode",
                plateNoOnlyOnInsuranceBranch = true,
                documentJoinKeyDiffersByType = "loai 1/2 noi Ser_RO qua ROID; loai 3 noi Ser_Inv_StockIn qua StockInID",
                filterAliasSharedAcrossThreeTables = true,
                insuranceVariantUsesRawNolock = true,
                supplierParamNameVsColumnMismatch = "strSupplierIDConditionList vs cot d.SupplierCode",
            });
        }).RequireAuthorization();


        // ===== 🔴 #554 CHI TIẾT CÔNG NỢ KHÁCH — BA BẢNG, MỘT BỘ LỌC DÙNG CHUNG QUA **ALIAS** =====
        // Nguồn: `BizCarSv.Debit.cs:997 SerCusDebitDetailGet`. Endpoint: `GET /api/cusdebits/{cusId}/detail`.
        // Nguồn trả **ba bảng** trong một lời gọi: `Ser_Customer` · `Ser_CusDebit` · `Ser_Payment`.
        //
        // 🔴 **`JOIN Ser_Car` (INNER) Ở CÂU KHÁCH HÀNG — HAI HẬU QUẢ CÙNG LÚC**:
        //     `FROM Ser_Customer d JOIN Ser_Car car ON d.CusID = car.CusID`
        //   · Khách **chưa có xe** ⇒ **không ra dòng nào** ⇒ màn công nợ **không hiện được tên khách**
        //     dù bảng công nợ bên dưới vẫn có số (luật #410).
        //   · Khách có **nhiều xe** ⇒ bảng "khách hàng" trả **nhiều dòng cho một khách** (mỗi xe một dòng)
        //     ⇒ hình dạng kết quả **không phải một-khách-một-dòng** như tên bảng gợi ý (§12: "một bản ghi là gì?").
        //   Port: lấy khách **một dòng**, kèm **danh sách biển số**, và đếm `plateCount`.
        // 🔴 **MỘT CẶP MỆNH ĐỀ LỌC DÙNG LẠI CHO CẢ BA CÂU QUA ALIAS `d`**:
        //   `BuildClause("and", "**d**.DealerCode", …)` · `BuildClause("and", "**d**.CusID", …)` — mà `d` lần lượt là
        //   `Ser_Customer` · `Ser_CusDebit` · `Ser_Payment`. Tiết kiệm nhưng **giòn**: đổi alias ở **một** câu là
        //   mệnh đề bám sang bảng khác hoặc **SQL nổ** (đúng lớp lỗi alias của #537).
        // ⚠️ **Câu thứ nhất KHÔNG có dấu `;`** kết thúc (hai câu sau đều có) — hợp lệ với SQL Server nên chỉ là
        //   bất nhất về hình thức; ghi lại để lượt sau khỏi tưởng thiếu câu.
        // ⚠️ HẰNG literal: `DebitType = '1'` (công nợ **khách hàng**) và `PaymentType = '1'` (thu **của khách**)
        //   — hai bảng dùng **hai tên cột khác nhau** cho cùng ý "loại 1".
        // ⚠️ **Phạm vi dữ liệu khác nhau**: `Ser_Payment` nằm ở `[@strDBName_CommonCenter].[dbo]` (**dùng chung**
        //   toàn hệ) còn `Ser_Customer`/`Ser_CusDebit` ở **DB hiện hành** — cùng lớp phát hiện với #541.
        // ⚪ Hai `left join` ở câu công nợ (`Ser_RO`, `ser_car`) **còn sống**: không điều kiện WHERE nào trên chúng
        //   ⇒ công nợ **không gắn lệnh sửa chữa** vẫn ra dòng, chỉ trống `RONo`/`PlateNo` (kiểm tra âm tính).
        // ===== 🔴🔴 #561 API TVO: KHÁCH ĐÃ LÀM DỊCH VỤ (MỜI KHẢO SÁT) — **BỐN LỖI SQL Ở NGUỒN** =====
        // Nguồn: `BizCarSv.TVO.cs:159-425 HTCMobileTVO_GetCustomersUsedService` (một hàm, không sinh đôi).
        // Chuỗi ba bảng tạm `_Draft_01` → `_Draft` (đánh `identity`) → `_Filter` (cắt trang), rồi câu trả về.
        // Tiêu chí nghiệp vụ (chép từ chú thích nguồn): làm dịch vụ tại đại lý + có báo giá · loại việc BDD/SCC/SCD/SCS
        //   · đối tượng thanh toán là khách · phát sinh phí > 0 · trạng thái báo giá `FNS` (đã giao xe).
        //
        // 🔴🔴 **LỖI 1 — `left join` VIẾT SAI ĐIỀU KIỆN, THÀNH TÍCH ĐỀ-CÁC**:
        //     `left join TVO_Ser_RO_RollbackStatus tvo_ro on **t.ROID = ro.ROID**`
        //   Điều kiện **không hề nhắc alias `tvo_ro`** — nó so hai bảng **khác** (và luôn đúng, vì `ro` đã nối theo
        //   `t.ROID`) ⇒ mỗi dòng kết quả **nhân với TOÀN BỘ số dòng** của `TVO_Ser_RO_RollbackStatus`.
        //   Câu trả về **không có `distinct`** ⇒ **nở dòng thật**. Mà không cột nào của `tvo_ro` được chọn
        //   ⇒ phép nối vừa **thừa** vừa **phá kết quả**. Chính là câu hỏi thứ ba của luật #414.
        // 🔴 **LỖI 2 — `left join` bị điều kiện `where` biến thành `inner`**: `rosi` (`Ser_ROServiceItems`) nối
        //   `left` nhưng `where` có `and rosi.ROType in (...)` **và** `and rosi.ExpenseType in (...)` ⇒ RO nào
        //   **chỉ có phụ tùng** (không có dòng công) **rơi hết**, dù khối `or` phía trên có nhánh tính riêng `ropi`.
        //   ⚠️ Chú thích *"-- Đối tượng thanh toán: Khách hàng"* đặt **trên** dòng `rosi.ExpenseType` nhưng thực ra
        //     nằm **giữa** hai điều kiện khác — chú thích và điều kiện **lệch nhau**.
        // 🔴 **LỖI 3 — `Convert(nvarchar, …, N)` CẮT CỤT CHUỖI Ở 30 KÝ TỰ**: trong SQL Server, tham số thứ ba của
        //   `CONVERT` là **style**, **không phải độ dài**; `nvarchar` **không ghi độ dài** ⇒ mặc định **30**.
        //   ⇒ `Convert(nvarchar, ro.CusAddress, **200**) CustomerAddress` **vẫn chỉ trả 30 ký tự** — con số 200
        //     trông như "cho rộng hơn" nhưng **không có tác dụng gì**. Tên khách, địa chỉ dài **bị cắt câm**.
        //   ⚠️ Riêng `Left(Convert(nvarchar, ro.ActualDeliveryDate, 120), 19)` thì **đúng**: với ngày, 120 **là**
        //     mã style thật (`yyyy-mm-dd hh:mi:ss`) — cùng một cách viết, chỗ đúng chỗ sai.
        // 🔴 **LỖI 4 — `<= @strToDate` mất ngày cuối** (#415): `ro.LogLUDateTime <= @strToDate`; nếu client gửi
        //   `00:00:00` thì **cả ngày cuối biến mất**. Port dùng **< ngày-kế-tiếp** và nêu cờ.
        // ⚠️ Phân trang: `nFilterRecordEnd = 0 + Convert.ToInt64(strCount) - 1` ⇒ `strCount` **rỗng thì ném lỗi**,
        //   `"0"` thì `end = -1` ⇒ **rỗng**; và luôn bắt đầu từ **0**, **không có tham số trang**.
        // ⚪ Kiểm tra âm tính: `union all` với `TVO_Ser_RO_RollbackStatus` (đơn hàng bị thu hồi trạng thái) là **cố ý**
        //   — `AutoId = 0` ⇒ `IsDeleted='0'`; khác 0 ⇒ `IsDeleted='1'` + `DeletionTime`. Đây là cơ chế báo **xoá**
        //   cho phía TVO, **không** phải rác. MiniHTC chưa có bảng thu hồi ⇒ mọi dòng `isDeleted="0"`, nêu cờ.
        app.MapGet("/api/tvo/customers-used-service", async (AppDbContext db, ITenantContext t,
            string? fromDate, string? toDate, int? count) =>
        {
            if (!DateTime.TryParse(fromDate, out var f) || !DateTime.TryParse(toDate, out var to))
                return Results.BadRequest(new { error = "fromDate/toDate không hợp lệ." });
            var n = count ?? 0;
            if (n <= 0)
                return Results.BadRequest(new { error = "count phải > 0 (nguồn: count=0 ⇒ end=-1 ⇒ rỗng câm)." });
            var toEx = to.Date == to ? to.AddDays(1) : to;   // #415 — nguồn dùng <=, mất ngày cuối

            var ROTYPES = new[] { "BDD", "SCC", "SCD", "SCS" };
            var EXPENSES = new[] { "ROREPAIR", "ROINSURANCE" };

            // Bước 1: RO đủ điều kiện. Nguồn lọc rosi.ROType + rosi.ExpenseType trong WHERE trên bảng left join
            //   ⇒ hoá inner. Port GIỮ đúng phạm vi đó (RO phải có dòng công hợp lệ) nhưng ĐẾM số RO bị loại.
            var baseQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && r.Status == "Finished" && (r.IsReRepair == null || r.IsReRepair == "0")
                && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx);

            var withSer = await (from r in baseQ
                                 join si in db.RoServiceItems.Where(x => x.OrgId == t.OrgId) on r.Id equals si.RoId
                                 where si.ROType != null && ROTYPES.Contains(si.ROType)
                                       && si.ExpenseType != null && EXPENSES.Contains(si.ExpenseType)
                                       && (si.Price * si.Factor) * (si.Vat / 100m + 1m) - (si.InsurancePrice ?? 0m) > 0m
                                 select r.Id).Distinct().ToListAsync();

            // Số RO chỉ có phụ tùng (đủ phí) mà nguồn LÀM RƠI vì left join hoá inner.
            var partOnly = await (from r in baseQ
                                  join pi in db.RoPartItems.Where(x => x.OrgId == t.OrgId) on r.Id equals pi.RoId
                                  where (pi.UnitPrice * pi.NeedQty * pi.Factor) * (pi.Vat / 100m + 1m) - (pi.InsurancePrice ?? 0m) > 0m
                                        && !withSer.Contains(r.Id)
                                  select r.Id).Distinct().CountAsync();

            var rows = await (from r in db.RepairOrders.Where(x => x.OrgId == t.OrgId && withSer.Contains(x.Id))
                              join c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId)
                                  on r.CusID equals c.CusCode into gc
                              from c in gc.DefaultIfEmpty()
                              join car in db.CustomerCars.Where(x => x.OrgId == t.OrgId)
                                  on r.LicensePlate equals car.PlateNo into gcar
                              from car in gcar.DefaultIfEmpty()
                              orderby r.LogLUDateTime
                              select new
                              {
                                  cusId = r.CusID, roId = r.Id, r.RONo,
                                  customerCode = c == null ? null : c.CusCode,
                                  customerName = c == null ? r.CusName : c.CusName,
                                  customerMobile = c == null ? r.CusMobile : c.Mobile,
                                  r.ActualDeliveryDate,
                                  customerAddress = r.CusAddress,          // KHÔNG cắt 30 ký tự như nguồn
                                  r.CarID, plateNo = r.LicensePlate,
                                  vin = car == null ? r.Vin : car.FrameNo,
                                  modelCode = car == null ? null : car.ModelCode,
                                  r.DealerCode,
                                  deletionTime = (DateTime?)null, isDeleted = "0",
                                  createDateTime = r.CheckInDate, r.LogLUDateTime,
                              }).Skip(0).Take(n).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                criteria = new { status = "FNS", roTypes = ROTYPES, expenseTypes = EXPENSES, feeGreaterThanZero = true },
                sourceCartesianJoinOnRollbackTable = "left join TVO_Ser_RO_RollbackStatus tvo_ro ON t.ROID = ro.ROID — dieu kien KHONG nhac tvo_ro => no dong, va khong cot nao cua no duoc chon",
                sourceLeftJoinTurnedInnerByWhere = "rosi.ROType/ExpenseType nam trong WHERE tren bang left join",
                droppedByThatBug_partOnlyRoCount = partOnly,
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, N): N la STYLE khong phai do dai; nvarchar khong ghi do dai => mac dinh 30 ky tu",
                sourceCusAddressDeclared200ButGets30 = true,
                dateUpperBoundFixed = "nguon <= @strToDate (mat ngay cuoi); port dung < ngay ke tiep",
                pagingAlwaysFromZero = "nguon: nFilterRecordStart = 0 co dinh, khong co tham so trang",
                rollbackRowsNotModelled = "TVO_Ser_RO_RollbackStatus chua co trong MiniHTC => moi dong isDeleted=0",
            });
        }).RequireAuthorization();


        // ===== 🔴 #560 BẢN `_WH` CỦA CHI TIẾT CÔNG NỢ — **BA NGUỒN DỮ LIỆU TUỲ HÀM** =====
        // Nguồn: `BizCarSv.Debit.cs:1155 SerCusDebitDetailGet_WH` — sinh đôi của `:997` (đã port #554).
        // 📐 **DIFF hai bản** (luật #414) — khác đúng **hai** chỗ, và cả hai đều về **NGUỒN DỮ LIỆU**:
        //   1) Bản chính đọc bằng `_dbDealer.ExecQuery(...)`; bản `_WH` đọc bằng `_dbWH.ExecQuery(...)`.
        //   2) Bản chính lấy phiếu thu từ `[@strDBName_CommonCenter].[dbo].**Ser_Payment**` (**cross-DB**);
        //      bản `_WH` lấy `Ser_Payment` **tại chỗ** (không tiền tố) ⇒ đọc bảng thu **của DB kho**.
        //   ⇒ **Cùng một câu hỏi nghiệp vụ ("khách này nợ bao nhiêu?"), ba nguồn dữ liệu khác nhau**:
        //     nợ ở **DB đại lý** hoặc **DB kho**; thu ở **CommonCenter** hoặc **DB kho**.
        //     Hai màn có thể cho **hai con số khác nhau** mà không màn nào sai theo định nghĩa của nó.
        // ⚠️ Câu SQL còn lại **giống hệt** — kể cả `JOIN Ser_Car` (INNER) làm rơi khách chưa có xe (#554)
        //   và cặp mệnh đề lọc dùng chung alias `d`. Sai sót của bản chính **được sao y** sang bản kho.
        // 📌 MiniHTC **một DB** ⇒ không tái hiện được sự lệch; thêm tham số `scope=main|wh` để **đánh dấu**
        //   người gọi đang hỏi theo phạm vi nào, và trả cờ nêu rõ nguồn dữ liệu của từng bản.
        app.MapGet("/api/cusdebits/{cusId}/detail", async (string cusId, AppDbContext db, ITenantContext t,
            string? dealerCode, string? scope) =>
        {
            const string kDebitTypeCustomer = "1";     // DebitType = '1'
            const string kPaymentTypeCustomer = "1";   // PaymentType = '1'
            var cus = (cusId ?? "").Trim();
            if (cus.Length == 0) return Results.BadRequest(new { error = "Cần cusId." });

            // Bảng 1 — khách hàng. Nguồn INNER JOIN xe ⇒ ở đây lấy MỘT dòng + danh sách biển số.
            var customer = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cus);
            var plates = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CusID == cus)
                .Select(x => x.PlateNo).ToListAsync();

            // Bảng 2 — công nợ khách (DebitType = 1).
            var debitQuery = db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == cus);
            var debits = await debitQuery.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.DebitNo, x.CusId, x.CusName, x.RONo, x.DebitAmount, x.PaidAmount,
                    balance = x.DebitAmount - x.PaidAmount, x.DebitDate, x.Status, x.Note, x.DealerCode, x.CreatedAt })   // #1456 §12
                .ToListAsync();
            var debitIds = debits.Select(x => x.Id).ToList();

            // Bảng 3 — phiếu thu của khách (PaymentType = 1).
            var payQuery = db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.CusDebitId));
            if (!string.IsNullOrWhiteSpace(dealerCode)) payQuery = payQuery.Where(x => x.DealerCode == dealerCode!.Trim());
            var payments = await payQuery.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.CusDebitId, x.PaymentNo, x.DealerCode, x.PayPersonName,
                    x.PayPersonIDCardNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1456 §12
                .ToListAsync();

            return Results.Ok(new
            {
                customer = customer is null ? null : new
                {
                    customer.CusCode, customer.CusName, customer.Address, customer.ContName,
                    plateNos = plates,
                },
                customerFound = customer is not null,
                plateCount = plates.Count,
                // Nguồn INNER JOIN xe ⇒ khách chưa có xe thì BẢNG KHÁCH RỖNG dù công nợ vẫn có.
                sourceInnerJoinCarDropsCarlessCustomer = plates.Count == 0,
                sourceDuplicatesCustomerPerCar = plates.Count > 1,
                debits, debitCount = debits.Count,
                payments, paymentCount = payments.Count,
                totalDebit = debits.Sum(x => x.DebitAmount),
                totalPaid = debits.Sum(x => x.PaidAmount),
                totalBalance = debits.Sum(x => x.balance),
                // ===== #560 =====
                scope = string.Equals((scope ?? "main").Trim(), "wh", StringComparison.OrdinalIgnoreCase) ? "wh" : "main",
                sourceReadsDifferentDbPerVariant = "ban chinh: _dbDealer + Ser_Payment o CommonCenter; ban _WH: _dbWH + Ser_Payment tai cho",
                twoVariantsMayReturnDifferentNumbers = true,
                whVariantCopiesSameInnerJoinFlaw = "JOIN Ser_Car (INNER) va alias dung chung — sao y ban chinh",
                filterAliasSharedAcrossThreeTables = "d.DealerCode / d.CusID — alias d lan luot la Ser_Customer, Ser_CusDebit, Ser_Payment",
                constants = new { debitType = kDebitTypeCustomer, paymentType = kPaymentTypeCustomer },
                paymentTableIsCommonCenter = true,
                firstStatementHasNoSemicolonInSource = true,
                leftJoinsOnDebitAreAlive = true,
            });
        }).RequireAuthorization();


        app.MapGet("/api/cusdebits", async (AppDbContext db, ITenantContext t, string? q, string? status, bool? isDebit) =>
        {
            var query = db.CusDebits.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.DebitNo.Contains(q!) || (x.CusName != null && x.CusName.Contains(q!)) || (x.RONo != null && x.RONo.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(status)) query = query.Where(x => x.Status == status);
            // #1684 §12 FrmCusDebitSearch/FrmInsDebitSearch/FrmSupplierDebitSearch chkIsDebit (mac dinh Checked):
            // nguon `strIsDebit.Equals(TConst.Flag.Active)` => loc "db.Deb > 0" (BizCarSv.Debit.cs:1923-1928);
            // khong tick => khong loc (ca da tat toan). Deb = DebitAmount - PaidAmount.
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DebitNo, x.DealerCode, x.CusId, x.CusName, x.RONo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1409 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Tạo công nợ (theo RO/khách). DebitAmount > 0.
        // ===== 🔴 #557 XOÁ CÔNG NỢ — **GUARD ĐỌC MỘT DB, THAO TÁC BA DB** =====
        // Nguồn: `BizCarSv.Debit.cs:850 SerCusDebitDelete`. Endpoint: `POST /api/cusdebits/{id}/delete`.
        //
        // 🔴🔴 **GUARD KIỂM TRÊN `_dbDealer` NHƯNG XOÁ Ở CẢ BA DB**:
        //     `this.CheckExistCusDebit(**_dbDealer**, …)`
        //     rồi `_dbMain.ExecQuery(delete …)` · `_dbWH.ExecQuery(…)` · `_dbDealer.ExecQuery(…)` (nếu cần).
        //   ⇒ Nếu DB **đại lý** chưa có bản ghi (mà Main/WH thì có — chuyện thường gặp khi ba DB lệch nhau),
        //     hàm **báo "không tồn tại"** và **không xoá được gì**, dù dữ liệu vẫn nằm ở Main.
        //   ⇒ Ngược lại, nếu chỉ Dealer có thì guard qua và ba lệnh xoá vẫn chạy (hai lệnh đầu xoá 0 dòng).
        //   **Guard và thao tác không cùng phạm vi** — lớp lỗi mới, khác họ #530 (guard sai toán tử).
        // 🔴 **KHÔNG kiểm phiếu thu trước khi xoá**: công nợ đã có `Ser_Payment` vẫn bị xoá ⇒ **phiếu thu mồ côi**
        //   (cùng lớp #541/#549). Port **đếm và chặn** (lệch cố ý, có cờ) vì tiền đã thu là dữ liệu kế toán.
        // ⚪ **Đối chứng lành thứ hai về tham số hoá** (sau #549): câu xoá dùng `@CusDebitID` + `@DealerCode`,
        //   `ExecQuery` có truyền tham số ⇒ **không** bake (khác #536/#538/#540).
        // ⚠️ Điều kiện xoá là **CẶP** `(CusDebitID, DealerCode)` — không phải riêng khoá chính ⇒ gọi đúng ID mà
        //   sai `DealerCode` thì **xoá 0 dòng và KHÔNG báo lỗi** (nguồn không kiểm số dòng ảnh hưởng).
        app.MapPost("/api/cusdebits/{id:long}/delete", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode, bool? force) =>
        {
            // CheckExistCusDebit — nguồn đọc trên _dbDealer; MiniHTC một DB nên không tái hiện được sự lệch.
            var r = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { error = "CheckExistCusDebit: không tìm thấy công nợ.", id });

            // Nguồn xoá theo CẶP (ID, DealerCode) — sai DealerCode là xoá 0 dòng, im lặng.
            var dealerMismatch = !string.IsNullOrWhiteSpace(dealerCode) && r.DealerCode != dealerCode!.Trim();
            if (dealerMismatch)
                return Results.BadRequest(new
                {
                    error = "DealerCode không khớp — nguồn sẽ xoá 0 dòng mà KHÔNG báo lỗi.",
                    requested = dealerCode, actual = r.DealerCode,
                    sourceDeletesZeroRowsSilently = true,
                });

            // LỆCH CỐ Ý: nguồn KHÔNG kiểm phiếu thu ⇒ mồ côi. Ở đây chặn, trừ khi force = true.
            var payCount = await db.CusDebitPayments.CountAsync(x => x.OrgId == t.OrgId && x.CusDebitId == id);
            if (payCount > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = "Công nợ đã có phiếu thu — xoá sẽ làm phiếu thu mồ côi.",
                    paymentCount = payCount,
                    sourceHasNoPaymentGuard = true,
                    hint = "Gọi lại với force=true nếu thực sự muốn xoá đúng như nguồn.",
                });

            var removedPayments = 0;
            if (payCount > 0 && force == true)
            {
                // Nguồn KHÔNG xoá phiếu thu; ở đây cũng KHÔNG xoá — chỉ nêu rõ chúng thành mồ côi.
                removedPayments = 0;
            }
            db.CusDebits.Remove(r);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deletedId = id, r.DebitNo, r.DebitType, r.DealerCode,
                orphanedPayments = payCount, removedPayments,
                guardReadsDealerDbButDeletesThree = "CheckExistCusDebit(_dbDealer) roi xoa _dbMain + _dbWH + _dbDealer",
                sourceHasNoPaymentGuard = true,
                sourceDeleteIsParameterised = "@CusDebitID + @DealerCode",
                deleteKeyIsPair = "(CusDebitID, DealerCode)",
            });
        }).RequireAuthorization();


        // ===== 🔴 #556 TẠO / SỬA CÔNG NỢ — **CREATE BẮT BUỘC BA TRƯỜNG, UPDATE CHO XOÁ TRẮNG CHÚNG** =====
        // Nguồn: `BizCarSv.Debit.cs:432 SerCusDebitCreate` · `:645 SerCusDebitUpdate`.
        // Endpoint: `POST /api/cusdebits` (vá guard) + `POST /api/cusdebits/{id}/update` (mới).
        //
        // 📐 **DIFF CẶP CREATE/UPDATE** (luật #404) — khác nhau ở **guard** và ở **nghĩa của rỗng**:
        //   · `Create`: `checkCusDebitFieldEmpty(strDealerCode, strDebitAmount, strDebitDate)` ⇒ **ba trường
        //     BẮT BUỘC**. Khuôn ghi: `if (!IsEmpty) gán` (rỗng ⇒ **bỏ qua**, cột giữ mặc định).
        //   · `Update`: **CHỈ** `CheckExistCusDebit(ID)` — **KHÔNG có `checkCusDebitFieldEmpty`**!
        //     Khuôn ghi: `if (!IsEmpty) gán **else DBNull**` (rỗng ⇒ **XOÁ**).
        //   🔴 ⇒ **Ba trường mà Create bắt buộc thì Update cho phép xoá trắng**: gửi `DebitDate` rỗng khi sửa là
        //     công nợ **mất ngày**; `Note` cũng vậy. Lỗ hổng nằm ở **guard thiếu**, không ở câu ghi.
        //     Port: **kiểm cả hai vế** (lệch cố ý, an toàn hơn) và nêu cờ `sourceUpdateSkipsFieldEmptyGuard`.
        // ⚠️ `DebitDate` ở nhánh sửa còn bị chuẩn hoá `Convert.ToDateTime(x).ToString("yyyy-MM-dd **HH:mm**")`
        //   ⇒ **mất giây**, và **chỉ ở nhánh sửa** — tạo mới ghi thẳng chuỗi người dùng gửi.
        //   ⇒ Cùng một cột, hai độ chính xác tuỳ đường ghi.
        // ⚠️ `DebitAmount` / `Note` ở nhánh **tạo** gán **thẳng, không guard rỗng** (chỉ có guard tổng ở
        //   `checkCusDebitFieldEmpty`) — nên số tiền rỗng bị chặn ở guard chứ không ở câu gán.
        // ⚠️ Cột `SupplierID` (không phải `SupplierCode`) mới là tên cột thật trên `Ser_CusDebit` ở hàm ghi —
        //   trong khi câu ĐỌC của #555 select `d.SupplierCode`. **Hai tên cho một khái niệm**; MiniHTC dùng
        //   `SupplierCode` (theo câu đọc) và nêu cờ.
        app.MapPost("/api/cusdebits", async (CusDebitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // checkCusDebitFieldEmpty(DealerCode, DebitAmount, DebitDate) — BA trường bắt buộc của nguồn.
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "checkCusDebitFieldEmpty: thiếu DealerCode." });
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Số tiền công nợ phải lớn hơn 0." });
            if (dto.DebitDate is null)
                return Results.BadRequest(new { error = "checkCusDebitFieldEmpty: thiếu DebitDate." });

            var type = string.IsNullOrWhiteSpace(dto.DebitType) ? "1" : dto.DebitType!.Trim();
            if (type is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "DebitType chỉ nhận 1 (khách), 2 (bảo hiểm), 3 (nhà cung cấp)." });

            var no = "CD" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new CusDebit
            {
                OrgId = t.OrgId, DebitNo = no, DebitType = type, DealerCode = dto.DealerCode!.Trim(),   // #557 §12
                CusId = dto.CusId, CusName = dto.CusName, RONo = dto.RONo,
                // Rỗng ⇒ BỎ QUA (đúng khuôn `if (!IsEmpty)` của nhánh TẠO).
                InsNo = string.IsNullOrWhiteSpace(dto.InsNo) ? null : dto.InsNo,
                SupplierCode = string.IsNullOrWhiteSpace(dto.SupplierCode) ? null : dto.SupplierCode,
                StockInID = string.IsNullOrWhiteSpace(dto.StockInID) ? null : dto.StockInID,
                DebitAmount = dto.DebitAmount, PaidAmount = 0,
                DebitDate = dto.DebitDate, Note = dto.Note, Status = "Open",
            };
            // #1082: SerCusDebitCreate (Debit.cs:432) ghi du 4 cot nhat ky khi TAO.
            var by1082 = (partnerUserCode ?? "system").Trim(); var now1082 = DateTime.Now;
            r.CreatedDate = now1082; r.CreatedBy = by1082; r.LogLUDateTime = now1082; r.LogLUBy = by1082;
            db.CusDebits.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                r.DebitNo, r.DebitType, r.DealerCode,
                requiredFields = new[] { "DealerCode", "DebitAmount", "DebitDate" },
                emptyMeansSkipOnCreate = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #575 ĐỐI CHIẾU LẠI `SerCusDebitCreate` (`:432`) / `SerCusDebitUpdate` (`:645`) — BA PHÁT HIỆN MỚI =====
        // (Vòng parity: endpoint đã có từ #557; dưới đây là những gì DIFF hai hàm lộ ra mà lượt trước chưa ghi.)
        //
        // 🔴🔴 **NHÁNH SỬA XOÁ TRẮNG CẢ `DebitType`** — trích nguyên văn:
        //     `if (!StringUtils.IsEmpty(strDebitType)) { dt_CusDebit.Rows[0]["DebitType"] = strDebitType; }`
        //     `else dt_CusDebit.Rows[0]["DebitType"] = **DBNull.Value**;`
        //   và `alColumnEffective.Add("DebitType")` **vô điều kiện** ⇒ cột **luôn được ghi**.
        //   ⇒ Client sửa một công nợ mà **quên gửi loại** ⇒ bản ghi **mất `DebitType`**. Ghép với hai kết luận trước:
        //     · `SerCusDebitSearch` (#568) lọc **`d.DebitType = @DebitType`** trong **cả ba** nhánh;
        //     · `SerPaymentGet` (#572) lọc `p.PaymentType in ('1','2')`;
        //   ⇒ Công nợ mất loại **biến mất khỏi MỌI màn tra cứu** — không xoá, không log, chỉ là **không tìm thấy nữa**.
        //     Đây là ví dụ rõ nhất về **hệ quả chuỗi**: một lỗi ghi cộng một bộ lọc đọc = dữ liệu bốc hơi khỏi giao diện.
        //   📌 MiniHTC **cố ý lệch**: rỗng thì **giữ nguyên** loại cũ (`if (!IsNullOrWhiteSpace(dto.DebitType))`).
        // 🔴 **NHÁNH SỬA ĐỌC BẢN GHI TỪ `_dbDealer` RỒI GHI CẢ BA DB** — `CheckExistCusDebit(**_dbDealer**, …)` rồi
        //   `_dbMain.SaveData` / `_dbWH.SaveData` / `_dbDealer.SaveData`. **Y HỆT `UpdateInsDebit` (#573)** ⇒ không
        //   phải cá biệt mà là **khuôn của cả cụm công nợ**: nguồn sự thật khi SỬA là **DB đại lý**, kể cả khi lệnh
        //   chạy ở trung tâm. Bất kỳ lệch nào giữa ba DB đều được "san phẳng theo phía đại lý" ở lần sửa kế tiếp.
        // 🔴 **NHÁNH TẠO GHI KHO BẰNG CÁCH DỰNG LẠI BẢN GHI VÀ CHÉP KHOÁ**:
        //     `string strSqlGet_CusDebitID = "select @@Identity CusDebitID";`
        //     `Int32 i_CusDebitID = Convert.ToInt32(_dbMain.ExecQuery(...).Tables[0].Rows[0][0]);`
        //     `dt_CusDebit_WH.Rows[0]["CusDebitID"] = i_CusDebitID; //pK`
        //   ⇒ Khoá **được CHÉP** sang kho chứ không sinh lại — đúng nguyên tắc, nhưng `@@IDENTITY` **không giới hạn
        //     phạm vi** (trigger ở bảng khác trả nhầm khoá) và `Int32` trên khoá **bigint**. Cùng lỗi với #570.
        //   ⚠️ Nhánh **tạo** chép tay **từng cột** sang `dt_CusDebit_WH`; nhánh **sửa** thì dùng lại **cùng một**
        //     `DataTable` cho cả ba DB. Hai cách đồng bộ kho khác nhau **trong cùng một cặp hàm**.
        // ⚠️ Nhánh sửa gán `DebitAmount` **vô điều kiện** (không guard rỗng) trong khi `DebitDate`/`Note` thì có
        //   nhánh `else DBNull` ⇒ ba cột số/ngày/ghi chú, **ba cách xử lý rỗng khác nhau** trong cùng một khối lệnh.
        app.MapPost("/api/cusdebits/{id:long}/update", async (long id, CusDebitDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // CheckExistCusDebit(ID) — guard DUY NHẤT của nguồn ở nhánh sửa.
            var r = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { error = "CheckExistCusDebit: không tìm thấy công nợ.", id });

            // LỆCH CỐ Ý: nguồn KHÔNG kiểm ba trường bắt buộc ở nhánh sửa ⇒ cho xoá trắng. Ở đây kiểm.
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || dto.DebitAmount <= 0 || dto.DebitDate is null)
                return Results.BadRequest(new
                {
                    error = "checkCusDebitFieldEmpty (bo sung o nhanh SUA): can DealerCode, DebitAmount > 0, DebitDate.",
                    sourceUpdateSkipsFieldEmptyGuard = true,
                });

            // Rỗng ⇒ DBNull (đúng khuôn nhánh SỬA — ngược nhánh TẠO).
            r.DealerCode = dto.DealerCode!.Trim();   // #557 §12 — nguồn ghi thẳng, không guard rỗng ở câu gán
            r.CusId = string.IsNullOrWhiteSpace(dto.CusId) ? null : dto.CusId;
            r.CusName = string.IsNullOrWhiteSpace(dto.CusName) ? null : dto.CusName;
            r.RONo = string.IsNullOrWhiteSpace(dto.RONo) ? null : dto.RONo;
            r.InsNo = string.IsNullOrWhiteSpace(dto.InsNo) ? null : dto.InsNo;
            r.SupplierCode = string.IsNullOrWhiteSpace(dto.SupplierCode) ? null : dto.SupplierCode;
            r.StockInID = string.IsNullOrWhiteSpace(dto.StockInID) ? null : dto.StockInID;
            r.DebitAmount = dto.DebitAmount;
            // Nguồn chuẩn hoá "yyyy-MM-dd HH:mm" ⇒ MẤT GIÂY, và chỉ ở nhánh sửa.
            r.DebitDate = new DateTime(dto.DebitDate!.Value.Year, dto.DebitDate.Value.Month, dto.DebitDate.Value.Day,
                dto.DebitDate.Value.Hour, dto.DebitDate.Value.Minute, 0);
            r.Note = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note;
            if (!string.IsNullOrWhiteSpace(dto.DebitType)) r.DebitType = dto.DebitType!.Trim();
            // #1082: SerCusDebitUpdate (Debit.cs:645) chi ghi LogLUDateTime/LogLUBy khi SUA.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                r.Id, r.DebitNo, r.DebitType, r.DealerCode, r.DebitAmount, r.DebitDate, r.Status,
                emptyMeansClearOnUpdate = true,
                contrastWithCreate = "nhanh TAO: rong = BO QUA; nhanh SUA: rong = XOA",
                sourceUpdateSkipsFieldEmptyGuard = "nguon chi co CheckExistCusDebit(ID)",
                debitDateLosesSecondsOnUpdateOnly = "Convert.ToDateTime(x).ToString(\"yyyy-MM-dd HH:mm\")",
                supplierColumnNameDiffersBetweenReadAndWrite = "ghi: SupplierID / doc: SupplierCode",
                // ===== #575 =====
                sourceClearsDebitTypeWhenEmpty = "else row[DebitType] = DBNull + alColumnEffective.Add(DebitType) vo dieu kien",
                portKeepsDebitTypeInstead = true,
                chainedConsequence = "mat DebitType + bo loc d.DebitType (#568) va p.PaymentType (#572) => cong no bien mat khoi MOI man tra cuu, khong xoa khong log",
                updateReadsDealerDbWritesAllThree = "CheckExistCusDebit(_dbDealer) roi SaveData len Main/WH/Dealer — y het UpdateInsDebit (#573)",
                createCopiesPrimaryKeyToWh = "select @@Identity roi gan dt_CusDebit_WH[CusDebitID] — khoa duoc CHEP, nhung @@IDENTITY khong gioi han pham vi va ep Int32 tren khoa bigint",
                twoDifferentWhSyncStylesInOnePair = "nhanh tao chep tay tung cot sang DataTable rieng; nhanh sua dung chung mot DataTable cho ca ba DB",
                threeEmptyHandlingsInOneBlock = "DebitAmount gan vo dieu kien; DebitDate va Note co else DBNull; DebitType cung else DBNull",
            });
        }).RequireAuthorization();


        app.MapGet("/api/cusdebits/{no}/payments", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            var pays = await db.CusDebitPayments.Where(p => p.OrgId == t.OrgId && p.CusDebitId == h.Id).OrderBy(p => p.Id)
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 §12
            return Results.Ok(new { h.DebitNo, h.DealerCode, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });   // #1410 §12
        }).RequireAuthorization();


        // Thu tiền công nợ (không vượt số dư; đủ tiền -> Paid).
        app.MapPost("/api/cusdebits/{no}/payments", async (string no, CusDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Số tiền thu phải lớn hơn 0." });
            // ===== 🔴 #570 SỬA CHÚ THÍCH SAI Ở TRÊN — ĐỌC TRỌN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // Chú thích cũ ghi *"người nộp + CMND/CCCD ... đều BẮT BUỘC"* — **sai**. Trong thân hàm check,
            //   **cả hai** guard đó nằm trong một khối `/* … */` **bị comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw … Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw … Ser_CusDebit_PayPersonIDEmpty;  */`
            //   ⇒ Nguồn hiện chỉ bắt buộc **ba** thứ: `DealerCode` · `PaymentAmount` · `PayDate`.
            //   Hai tham số kia **vẫn nằm trong chữ ký hàm** nên đọc chữ ký sẽ tưởng còn kiểm.
            //   📌 MiniHTC **giữ** chặt hơn nguồn (vẫn bắt buộc) vì phiếu thu tiền mặt cần danh tính người nộp —
            //     nhưng nay nói **đúng** rằng đó là **lựa chọn của port**, không phải guard của nguồn.
            // 🔴 **GUARD SỐ TIỀN CỦA NGUỒN KHÔNG BAO GIỜ CHẠY ĐÚNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   · Chuỗi **hợp lệ** ⇒ `TryParse` true ⇒ vế đầu **false** ⇒ bỏ qua kiểm ⇒ số **âm** vẫn lọt.
            //   · Chuỗi **không phải số** ⇒ vế đầu true ⇒ chạy tiếp `float.Parse(...)` ⇒ **ném `FormatException` thô**,
            //     **không** phải mã lỗi nghiệp vụ `Ser_CusDebit_ReceptAmountNotNumber` mà dòng này định ném.
            //   ⇒ Mã lỗi "số tiền không phải số" **không bao giờ tới tay người dùng**. Port kiểm số âm/không phải số tử tế.
            // ⚠️ `//, strCusID` — lời gọi có comment **đúng tham số này**, và hàm check cũng **không còn** tham số đó.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "Chưa nhập tên người nộp tiền." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "Chưa nhập số CMND/CCCD người nộp tiền." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày thu tiền." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Số tiền thu vượt số dư công nợ ({balance})." });
            db.CusDebitPayments.Add(new CusDebitPayment { OrgId = t.OrgId, CusDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.DebitNo, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== 🔴🔴 #573 CẬP NHẬT NỢ BẢO HIỂM THEO LỆNH SỬA (`UpdateInsDebit`, `Debit.cs:2609`) =====
        // Hàm tính lại **số nợ bảo hiểm** của một lệnh sửa chữa (`ROID`) từ phần tiền do bảo hiểm chi trả.
        //
        // 🔴🔴 **ĐỌC TỪ DB ĐẠI LÝ, GHI ĐÈ LÊN CẢ BA DB**:
        //     `this.CheckExistInsDebit(**_dbDealer**, ref …, strROID, out dtCusDebit);`   ← đọc bản ghi ở **đại lý**
        //     `_dbMain.SaveData("Ser_CusDebit", dtCusDebit, alColumnEffective…);`
        //     `_dbWH.SaveData(…)` · `_dbDealer.SaveData(…)`
        //   ⇒ Bản ghi lấy từ **một** DB rồi ghi lên **ba**. Nếu Main/WH đang giữ giá trị khác (đã lệch từ trước),
        //     lần chạy này **ghi đè bằng dữ liệu của đại lý** — kể cả những cột hàm **không** định sửa (xem gạch dưới).
        //   ⇒ Ngược lại, nếu DB đại lý **không có** dòng đó (mà Main có), guard ném *"không tồn tại"* ⇒ **không sửa
        //     được** dù dữ liệu ở trung tâm vẫn còn. Cùng họ #571 (ba DB) nhưng chiều **ghi**.
        // 🔴 **`_dbDealer.SaveData` GỌI VÔ ĐIỀU KIỆN, TRONG KHI GIAO DỊCH ĐẠI LÝ CHỈ MỞ CÓ ĐIỀU KIỆN**:
        //     `if (bIsWSMain) bNeedTransaction_Dealer = false;` … `if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction();`
        //     nhưng `_dbDealer.SaveData(...)` và `CommitSafety(_dbDealer)` **không** bọc điều kiện nào.
        //   ⇒ Khi chạy ở WS Main, dữ liệu **vẫn ghi xuống đại lý nhưng NGOÀI giao dịch** ⇒ Main lỗi sau đó thì
        //     Main/WH quay lui, **đại lý thì không** ⇒ lệch vĩnh viễn. Đối xứng ngược với #571: ở đó **quên ghi**
        //     đại lý, ở đây **ghi mà không bảo vệ**.
        // 🔴 **"RỖNG THÌ KHÔNG GÁN" NHƯNG CỘT VẪN NẰM TRONG DANH SÁCH GHI** — chính là kênh ghi đè chéo ở trên:
        //     `if (!IsEmpty(strCusID)) dtCusDebit.Rows[0]["CusID"] = strCusID;`   (tương tự `InsNo`, `DebitAmount`)
        //     `alColumnEffective.Add("InsNo"); Add("CusID"); Add("DebitAmount"); …`   ← **thêm vô điều kiện**
        //   ⇒ Không gán mới **không có nghĩa là không ghi**: cột vẫn được ghi bằng **giá trị đọc từ DB đại lý**.
        //     Đây là biến thể thứ ba của "rỗng nghĩa là gì" (so với #570: tạo = bỏ qua, sửa = xoá trắng).
        // 🔴 **GUARD MÂU THUẪN NỬA VỜI** giữa hai bảng kết quả của `ProcessGetInsuranceDebit`:
        //   · có `AmountInsurance` mà **không** có `Insurance` ⇒ **ném** `SerROInsuranceNotFound`.
        //   · có `Insurance` mà **không** có `AmountInsurance` ⇒ **im lặng bỏ qua**: `strDebitAmount` rỗng ⇒ số nợ
        //     **không** được cập nhật, nhưng `LogLUDateTime`/`LogLUBy` **vẫn** được ghi ⇒ bản ghi mang dấu vết
        //     *"vừa sửa"* mà **không có gì đổi**. Người đối soát sau này tin nhầm là đã tính lại.
        // ⚠️ `strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")` — giờ của **máy ứng dụng**, không phải giờ DB;
        //   ba DB có thể nằm ba máy, nên mốc sửa đổi ghi vào cả ba là mốc của **một** máy.
        // 📌 MiniHTC một DB ⇒ endpoint dưới tính lại số nợ bảo hiểm từ dòng dịch vụ/phụ tùng có phần bảo hiểm chi trả,
        //   và **không** ghi mốc sửa khi không có gì đổi (nêu cờ để thấy chỗ lệch với nguồn).
        app.MapPost("/api/insdebits/recalc-from-ro/{roNo}", async (string roNo, AppDbContext db, ITenantContext t,
            string? cusId) =>
        {
            var no = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var d = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (d is null) return Results.NotFound(new { error = "Chưa có công nợ bảo hiểm cho lệnh sửa này." });

            // ProcessGetInsuranceDebit: phần tiền bảo hiểm chi trả trên dòng dịch vụ + phụ tùng.
            var serIns = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .SumAsync(x => (decimal?)x.InsurancePrice) ?? 0m;
            var partIns = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .SumAsync(x => (decimal?)x.InsurancePrice) ?? 0m;
            var amount = serIns + partIns;
            var insNo = ro.InsNo;

            // Nguồn: có tiền mà KHÔNG có hãng bảo hiểm ⇒ ném lỗi.
            if (amount > 0m && string.IsNullOrWhiteSpace(insNo))
                return Results.BadRequest(new { error = "Lệnh sửa có tiền bảo hiểm nhưng chưa gắn hãng bảo hiểm (SerROInsuranceNotFound)." });

            // Nguồn: có hãng mà KHÔNG có tiền ⇒ im lặng, vẫn đóng dấu đã sửa. Port KHÔNG đóng dấu, nêu cờ.
            var nothingToUpdate = amount <= 0m;
            var changed = false;
            // Nguồn gán thêm CusID vào bản ghi nợ; MiniHTC tách bảng nên InsDebit KHÔNG có cột khách — ghi nợ, không bịa.
            if (!string.IsNullOrWhiteSpace(insNo) && d.InsNo != insNo) { d.InsNo = insNo!; changed = true; }
            if (!nothingToUpdate && d.DebitAmount != amount) { d.DebitAmount = amount; changed = true; }
            if (changed) { d.Status = d.PaidAmount >= d.DebitAmount ? "Paid" : "Open"; await db.SaveChangesAsync(); }

            return Results.Ok(new
            {
                d.DebitNo, d.InsNo, d.InsName, roNo = no,
                debitAmount = d.DebitAmount, paidAmount = d.PaidAmount,
                balance = d.DebitAmount - d.PaidAmount, d.Status,
                insuranceFromServiceItems = serIns, insuranceFromPartItems = partIns,
                changed, nothingToUpdate,
                readsDealerDbWritesAllThreeInSource = "CheckExistInsDebit(_dbDealer) roi SaveData len _dbMain + _dbWH + _dbDealer => ban ghi cua dai ly ghi de len trung tam",
                dealerWriteOutsideTransactionInSource = "_dbDealer.SaveData va CommitSafety(_dbDealer) goi VO DIEU KIEN trong khi BeginTransaction chi chay khi bNeedTransaction_Dealer",
                emptyMeansKeepButStillWritten = "khong gan moi KHONG co nghia khong ghi: InsNo/CusID/DebitAmount luon nam trong alColumnEffective",
                halfGuard = "co AmountInsurance ma khong co Insurance thi NEM LOI; co Insurance ma khong co AmountInsurance thi IM LANG va van ghi LogLUDateTime",
                portSkipsStampWhenNothingChanged = true,
                appServerClockNotDbClock = "strTDate = DateTime.Now cua may ung dung, ghi cho ca ba DB",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #662 CHĂM SÓC KHÁCH SINH NHẬT `Ser_CustomerCareBth_Get_WH` (`WH.cs:26174-26393`) =====
        // 3B: laptop `:26174` md5 `61486e41` **KHỚP** máy 150 `:26174`. WS gọi thẳng bản này (không hậu tố).
        //
        // 🔴🔴🔴 **LỌC SINH NHẬT LẠI LỌC THEO NGÀY CHĂM SÓC — VÀ CỘT ĐÚNG CÓ SẴN NGAY TRONG CÂU**:
        //     `BuildClause("and", "**t.Date**", **strDOBConditionList**, "@p", ref alParamsCoupleSql)`
        //   `t` ở đây là **`Ser_CustomerCare`** ⇒ `t.Date` là **ngày chăm sóc**, không phải ngày sinh.
        //   📌 Bằng chứng cột đúng tồn tại: `Ser_Customer` **có** cột `DOB` — dùng ở **3 site** khác
        //     (`Inventory.StockOut.cs` ×2 dưới tên `scus.DOB CustomerDateOfBirth`, `Service.cs` ×1 `cus.DOB`).
        //     Và bảng `cus` **đã được `inner join`** ngay trong chính câu này ⇒ chỉ cần đổi `t.Date` → `cus.DOB`.
        //   ⇒ Đây là màn **"chăm sóc khách SINH NHẬT"** (`Bth` = Birthday) mà bộ lọc sinh nhật **không chạm** tới ngày
        //     sinh. Cùng loại "LỌC SAI CỘT" với #637, nhưng lần này **chứng minh được cột đúng có thật và ở ngay đó**.
        // 🔴 Kèm theo: `and t.Date is not null` ở `WHERE` — lọc "có ngày chăm sóc", tức bản ghi **chưa chăm sóc lần nào**
        //   bị loại khỏi màn *lập kế hoạch* chăm sóc.
        //
        // 🔴🔴🔴 **`min(t.CarId)` — CHỌN ĐẠI MỘT CHIẾC XE CỦA KHÁCH, RỒI LỌC BIỂN SỐ TRÊN CHÍNH CHIẾC ĐÓ**:
        //     `left join (select t.CusID, **min(t.CarId) CarId** from ser_car t where … group by t.CusId) tt`
        //     `  on cus.CusID = tt.cusId` · `left join Ser_Car car on tt.CarId = car.CarId`
        //   ⇒ Khách có **nhiều xe** thì màn chỉ hiện **một** chiếc (mã nhỏ nhất). Nghiêm trọng hơn: hai bộ lọc
        //     `FrameNo`/`PlateNo` áp lên `car` ⇒ **chỉ khớp được đúng chiếc đã bị `min()` chọn** ⇒ tìm theo biển số
        //     **chiếc xe thứ hai** của khách ⇒ **0 dòng**, không lỗi, không cảnh báo.
        // 🔴🔴 **MỘT MỆNH ĐỀ CHẠY TRÊN HAI BẢNG NHỜ TRÙNG ALIAS `t`** (họ #617/#620): `zzzzClauseWhereDealerCodeConditionList`
        //   được chèn **cả trong subquery** (`t` = `ser_car`) **lẫn ở `WHERE` chính** (`t` = `Ser_CustomerCare`).
        //   ⚪ Ở đây **cố ý và chạy được** vì cả hai bảng đều có `DealerCode` — nhưng vẫn là phụ thuộc vào trùng alias.
        // 🔴🔴 **PHÂN TRANG KHÔNG ỔN ĐỊNH — `Row_Number()` THIẾU TIE-BREAKER**:
        //     `Row_Number() over (order by **cus.CusID desc**) MyRowIdx`
        //   `#tblCustomerCare` là bảng **chăm sóc**: một khách có **nhiều** bản ghi ⇒ các dòng cùng `CusID` được đánh số
        //   theo thứ tự **bất định** ⇒ giữa hai lần gọi, một bản ghi có thể **xuất hiện hai lần** hoặc **rơi mất** giữa
        //   hai trang. Đây là bản chính xác hơn của bẫy đã ghi ở #533/#542.
        // ⚪ **Nhưng phân trang ở đây CÓ CHẠY THẬT** (`and t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End`) — khác
        //   **12/40** site đã đếm ở #626 nơi hai dòng này bị comment. Và dùng `Row_Number()` là cách **đúng hơn**
        //   `identity()` trên `SELECT … INTO` (#415).
        // 🔴 `Convert.ToInt32(strResultRecordStart)` **không guard rỗng** ⇒ FormatException (họ #626/#627).
        // 🔴 Cột tên **`Date`** (từ khoá SQL) **không được bọc ngoặc vuông** — chạy được nhưng là bẫy khi ai đó đổi
        //   mức tương thích hoặc chép sang ngữ cảnh khác.
        app.MapGet("/api/customercare/birthday", async (AppDbContext db, ITenantContext t,
            string? cusId, string? cusName, string? plateNo, string? status, int? recordStart, int? recordCount) =>
        {
            var qy = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(cusId)) qy = qy.Where(c => c.CusCode == cusId!.Trim());
            if (!string.IsNullOrWhiteSpace(cusName)) qy = qy.Where(c => c.CusName!.Contains(cusName!.Trim()));
            var custs = await qy.Select(c => new { c.CusCode, c.CusName, c.Address, c.Tel, c.Mobile }).ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.CusName }).ToListAsync();

            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 1000 ? recordCount!.Value : 500;

            var rows = custs.Select(c =>
            {
                // Nguồn lấy min(CarId) — MỘT xe duy nhất cho mỗi khách. Port trả CẢ danh sách để thấy phần bị bỏ.
                var owned = cars.Where(x => x.CusName == c.CusName).OrderBy(x => x.FrameNo).ToList();
                var picked = owned.FirstOrDefault();
                return new
                {
                    cusId = c.CusCode, c.CusName, c.Address, phone = c.Tel ?? c.Mobile,
                    pickedCarFrameNo = picked?.FrameNo, pickedCarPlateNo = picked?.PlateNo,
                    modelCode = picked?.ModelCode,
                    ownedCarCount = owned.Count,
                    otherCarsHiddenBySource = owned.Count > 1 ? owned.Count - 1 : 0,
                    allPlateNos = owned.Select(x => x.PlateNo).ToList(),
                };
            })
            // Nguồn lọc biển số trên CHIẾC ĐÃ ĐƯỢC min() CHỌN; port lọc trên MỌI xe của khách và nêu cờ.
            .Where(x => string.IsNullOrWhiteSpace(plateNo) || x.allPlateNos.Any(p => p == plateNo!.Trim()))
            .OrderByDescending(x => x.cusId).Skip(skip).Take(take).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                carsHiddenTotal = rows.Sum(x => x.otherCarsHiddenBySource),
                // ===== #662 =====
                // 🔴🔴🔴 #664 RUT LAI PHAT HIEN CHINH CUA #662 — TOI DA DOC SAI TEN COT.
                retracted_dobFilterBoundToCareDate = "RUT LAI (#664). #662 ghi BuildClause(and, t.Date, strDOBConditionList, …) va ket luan bo loc sinh nhat lai loc NGAY CHAM SOC. SAI. Doc lai nguon: FROM Ser_CustomerCareBth t va BuildClause(and, t.DateBth, strDOBConditionList, …). Bang phieu cham soc sinh nhat CO cot rieng DateBth (dem 35 lan trong tang biz) va bo loc rang DUNG vao no. Dem quyet dinh: chuoi \"t.Date\" (dau nhay chinh xac, khong phai DateBth) xuat hien 0 lan trong toan bo TERP.BizCarSv => cot do KHONG TON TAI o day. KHONG co loi loc sai cot o man nay.",
                retracted_correctColumnExistsRightThere = "RUT LAI (#664) — he qua cua tren. Ser_Customer.DOB co that nhung KHONG lien quan: phieu sinh nhat luu ngay nhac o DateBth cua chinh phieu, khong doc DOB cua khach.",
                retracted_careDateNotNullFilter = "RUT LAI (#664). Dong that la AND t.DateBth is not null — loc phieu CO ngay sinh nhat, dung nghiep vu, khong phai loc ngay cham soc. Khop voi ghi chep #492 da co tu truoc (Sinh nhat: AND t.DateBth is not null + zzzzClauseWhereDateBthConditionList) — #662 mau thuan voi #492 ve CUNG MOT BANG ma toi khong doi chieu.",
                retractionLesson = "#662 mau thuan voi #492 da ghi truoc do ve CUNG MOT BANG (Ser_CustomerCareBth) va toi khong doi chieu => luat moi: phat hien moi mau thuan voi ghi chep cu ve CUNG bang/cot thi PHAI mo lai ghi chep cu truoc khi ket luan",
                survivingFindings662 = "CON DUNG sau khi ra soat lai: min(t.CarId) chon dai mot xe (da doc lai nguyen khoi left join subquery tai WH.cs:26271-26282), bo loc FrameNo/PlateNo ap len car nen chi khop chiec da chon, Row_Number() over (order by cus.CusID desc) thieu tie-breaker, va phan trang o day CO chay that",
                minCarIdPicksOneCarArbitrarily = "left join (select t.CusID, min(t.CarId) CarId from ser_car t … group by t.CusId) tt on cus.CusID = tt.cusId, roi left join Ser_Car car on tt.CarId = car.CarId => khach nhieu xe thi man chi hien MOT chiec (ma nho nhat)",
                plateFilterOnlyMatchesThePickedCar = "hai bo loc FrameNo/PlateNo ap len car => CHI khop duoc dung chiec da bi min() chon; tim theo bien so chiec xe THU HAI cua khach => 0 dong, khong loi khong canh bao",
                portFiltersAcrossAllCars = "port loc tren MOI xe cua khach va tra allPlateNos + otherCarsHiddenBySource de do phan bi bo",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhereDealerCodeConditionList duoc chen CA trong subquery (t = ser_car) LAN o WHERE chinh (t = Ser_CustomerCare) — chay duoc vi ca hai bang deu co DealerCode, nhung van la phu thuoc vao TRUNG ALIAS (ho #617/#620)",
                rowNumberHasNoTieBreaker = "Row_Number() over (order by cus.CusID desc) MyRowIdx tren bang CHAM SOC (mot khach nhieu ban ghi) => cac dong cung CusID duoc danh so theo thu tu BAT DINH => giua hai lan goi, mot ban ghi co the XUAT HIEN HAI LAN hoac ROI MAT giua hai trang (ban chinh xac hon cua bay #533/#542)",
                pagingActuallyRunsHere = "AM TINH: phan trang o day CO CHAY THAT (and t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End) — khac 12/40 site da dem o #626 noi hai dong nay bi comment; va Row_Number() la cach DUNG HON identity() tren SELECT … INTO (#415)",
                recordStartHasNoGuard = "Convert.ToInt32(strResultRecordStart) khong guard rong => FormatException (ho #626/#627)",
                dateKeywordNotBracketed = "cot ten Date (tu khoa SQL) khong duoc boc ngoac vuong — chay duoc nhung la bay khi doi muc tuong thich hoac chep sang ngu canh khac",
                careTableNotModelledInMini = "MiniHTC chua mo hinh hoa Ser_CustomerCare => port dung tu danh muc khach + xe, chua co cot ngay cham soc/trang thai; ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #661 TRA CỨU YÊU CẦU XUẤT KHO `SerStockOutOrderGetAll_WH` (`WH.cs:28259-28493`) =====
        // 3B: laptop `:28259` md5 `3347054f` **KHỚP** máy 150 `:28259`. WS gọi thẳng bản này (không hậu tố).
        //
        // 🔴 **ĐÍNH CHÍNH #643 — "TRỌN MỘT TÍNH NĂNG CHƯA BAO GIỜ CHẠY" LÀ DIỄN ĐẠT SAI**:
        //   Ở #643 tôi đếm được **9 hàm** `_New20240115` (thêm **Mã kho**) và **không nơi nào ngoài tầng biz gọi tới**
        //   — **phần đếm đó vẫn đúng**. Nhưng kết luận "tính năng chưa bao giờ được bật" thì **sai**: hàm này cho thấy
        //   **bốn ngày sau** (19/01/2024) họ sửa **THẲNG vào hàm đang chạy**:
        //     `, siso.StockNo   -- 20240119. HuongTTT:` · `, sis.StockName -- 20240119. HuongTTT:`
        //     `left join Ser_Inv_StockOut siso … on si.StockOutID = siso.StockOutID`
        //     `left join Ser_Inv_Stock    sis  … on siso.StockNo   = sis.StockNo`
        //   📌 Đếm chú thích `20240119`: **11 site** (`Inventory.Stock.cs` 1 · `Inventory.StockOut.cs` 5 · `WH.cs` 5).
        //   ⇒ **Đợt "thêm Mã kho" được triển khai theo HAI cách**: (A) 15/01 tạo 9 biến thể `_New20240115` — **bị bỏ**;
        //     (B) 19/01 sửa thẳng hàm đang chạy — **được dùng**. Tính năng **CÓ chạy**, chỉ là qua đường khác.
        //   ⇒ Bài học: "không ai gọi bản mới" **không** đồng nghĩa "tính năng không tồn tại" — phải tìm xem **thay đổi
        //     tương đương có được đưa vào bản đang chạy hay không**, và mốc thời gian gần nhau là manh mối.
        //
        // 🔴🔴🔴 **`INNER JOIN Ser_Customer` LÀM MẤT YÊU CẦU XUẤT KHO NỘI BỘ**:
        //     `FROM #tbl_Ser_Inv_StockOutOrder si INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID`
        //   ⇒ Yêu cầu xuất kho **không gắn khách hàng** (xuất nội bộ, xuất sang kho khác, xuất bảo hành nội bộ)
        //     **biến mất khỏi màn tra cứu**. Đây là màn tra **yêu cầu xuất kho**, nơi xuất nội bộ là chuyện thường.
        // 🔴🔴 **`AND BackOrderIndex = 0` — HẰNG CỨNG LOẠI HẾT HÀNG ĐANG VỀ**: bộ lọc nghiệp vụ **không tham số hoá**,
        //   nằm cuối `WHERE` của bảng tạm ⇒ mọi dòng back-order (`BackOrderIndex > 0`) **không bao giờ tra được** qua
        //   hàm này, dù giao diện không có ô nào để bật/tắt.
        // ⚪ **CA HIẾM — DÒNG BỊ COMMENT CHÍNH LÀ DÒNG SAI, VÀ HỌ ĐÃ SỬA ĐÚNG**:
        //     `--left join ser_car car --//[mylock] on cus.CusID = car.**CarID**`  ← nối **mã KHÁCH** với **mã XE**
        //     `--, car.PlateNo`  → thay bằng `, sr.PlateNo` (lấy biển số từ **lệnh sửa chữa**)
        //   ⇒ Khác hầu hết các ca comment đã gặp (nơi dòng bị tắt là dòng **đúng**), ở đây họ **tắt đúng thứ cần tắt**.
        //     Ghi lại để cân bằng: không phải mọi dòng comment đều là "chức năng bị đánh rơi".
        // 🔴 **CÙNG MỘT THAM SỐ SINH HAI MỆNH ĐỀ TRÊN HAI BẢNG** (họ #624): `strStockOutOrderIDConditionList` và
        //   `strDealerCodeConditionList` mỗi cái có **hai** bản — hậu tố `…SOD` (áp trong subquery trên
        //   `Ser_Inv_StockOutDetail`) và `…SI` (áp trên `Ser_Inv_StockOutOrder`).
        //   ⚪ **Nhưng ở đây an toàn hơn #624**: subquery được nối bằng `Left join` nên lọc bên trong **không** làm mất
        //     yêu cầu xuất kho, chỉ làm `StockOutID` về NULL. Cùng khuôn, khác hậu quả — phải phân biệt.
        // 🔴 Khối chi tiết chỉ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngược lại `-- Nothing.`
        //   (khuôn #582). **Không** câu nào có `ORDER BY`.
        app.MapGet("/api/stockoutorders/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockOutOrderNo, string? dealerCode, string? status, string? cusName, bool? isGetDetail) =>
        {
            var qy = db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockOutOrderNo)) qy = qy.Where(x => x.StockOutOrderNo == stockOutOrderNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            // #1470 §12: entity SerStockOutOrder DA co cot DealerCode (#263) — nguon SerStockOutOrderGetWH
            // (LIVE, WS asmx:14890) ap `strDealerCodeConditionList` tren `t.DealerCode`; comment cu ("Mini KHONG co
            // cot DealerCode") da LOI THOI. Ap lai bo loc dealerCode (bai hoc #540: tham so nhan vao phai duoc dung).
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());

            var orders = await qy.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();

            var items = orders.Select(o => new
            {
                o.Id, stockOutOrderNo = o.StockOutOrderNo, o.StockOutOrderTime, o.Status, o.SourceType, o.RONo,
                o.CusName, o.Address, phone = o.Phone ?? o.Mobile, cusTel = o.Phone, cusMobile = o.Mobile,
                o.BackOrderIndex, o.TotalQty,
                // Nguon INNER JOIN Ser_Customer => yeu cau khong gan khach se bien mat; port GIU va danh dau.
                wouldBeDroppedByCustomerJoin = string.IsNullOrWhiteSpace(o.CusName),
                // Nguon AND BackOrderIndex = 0 => moi dong back-order bi loai; port GIU va danh dau.
                wouldBeDroppedByBackOrderFilter = !string.IsNullOrWhiteSpace(o.BackOrderIndex) && o.BackOrderIndex != "0",
            })
            .Where(x => string.IsNullOrWhiteSpace(cusName) || (x.CusName ?? "").Contains(cusName!.Trim()))
            .OrderBy(x => x.stockOutOrderNo).ToList();

            object? lines = null;
            if (isGetDetail == true)
            {
                var ids = items.Select(x => x.Id).ToList();
                lines = await db.SerStockOutOrderLines.Where(l => l.OrgId == t.OrgId && ids.Contains(l.OrderId))
                    .Select(l => new { l.OrderId, l.PartCode, l.PartName, l.Unit, l.OrderQuantity })
                    .ToListAsync();
            }

            return Results.Ok(new
            {
                count = items.Count, items, lines,
                droppedByCustomerJoin = items.Count(x => x.wouldBeDroppedByCustomerJoin == true),
                droppedByBackOrderFilter = items.Count(x => x.wouldBeDroppedByBackOrderFilter == true),
                miniOrderHasNoDealerOrCusId = "DINH CHINH #1470: entity SerStockOutOrder DA co CusID/DealerCode/StockOutType tu #263/#293 => bo loc dealerCode nay DA ap duoc (nguon GetWH loc tren t.DealerCode); CusID/StockOutType van chua co tham so tuong ung o route nay",
                // ===== #661 =====
                correctionOfIssue643 = "DINH CHINH #643: phan dem 9 ham _New20240115 khong duoc dau day VAN DUNG, nhung ket luan tron mot tinh nang chua bao gio chay la SAI — bon ngay sau (19/01/2024) ho sua THANG vao ham dang chay, danh dau bang chu thich 20240119, dem duoc 11 site (Inventory.Stock.cs 1, Inventory.StockOut.cs 5, WH.cs 5)",
                twoRoutesForOneFeature = "dot them Ma kho trien khai theo HAI cach: (A) 15/01 tao 9 bien the _New20240115 — BI BO; (B) 19/01 sua thang ham dang chay — DUOC DUNG; tinh nang CO chay, chi la qua duong khac",
                methodLesson = "khong ai goi ban moi KHONG dong nghia tinh nang khong ton tai; phai tim xem thay doi tuong duong co duoc dua vao ban dang chay khong, va moc thoi gian gan nhau la manh moi",
                customerInnerJoinDropsInternalOrders = "FROM #tbl_Ser_Inv_StockOutOrder si INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID => yeu cau xuat kho KHONG gan khach hang (xuat noi bo, xuat sang kho khac, xuat bao hanh noi bo) BIEN MAT khoi man tra cuu",
                backOrderIndexHardFilter = "AND BackOrderIndex = 0 — hang cung, khong tham so hoa, nam cuoi WHERE cua bang tam => moi dong back-order (BackOrderIndex > 0) KHONG BAO GIO tra duoc qua ham nay du giao dien khong co o nao de bat/tat",
                commentedLineWasTheWrongOne = "CA HIEM: --left join ser_car car on cus.CusID = car.CarID (noi MA KHACH voi MA XE) va --, car.PlateNo bi comment, thay bang , sr.PlateNo lay bien so tu LENH SUA CHUA => ho TAT DUNG thu can tat; khac hau het cac ca comment da gap noi dong bi tat la dong DUNG",
                sameParamTwoClausesButSafeHere = "strStockOutOrderIDConditionList va strDealerCodeConditionList moi cai co HAI ban: hau to …SOD (ap trong subquery tren Ser_Inv_StockOutDetail) va …SI (ap tren Ser_Inv_StockOutOrder) — ho #624; NHUNG o day an toan hon vi subquery duoc noi bang Left join nen loc ben trong KHONG lam mat yeu cau xuat kho, chi lam StockOutID ve NULL",
                detailGatedAndNoOrderBy = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); KHONG cau nao co ORDER BY",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #659 TỔNG HỢP CHIẾN DỊCH HTC `Rpt_SerCamMarketingHTC_Summary_WH` (`WH.cs:18754-19247`) =====
        // 3B: laptop `:18754` md5 `bdb6ec88` **KHỚP** máy 150 `:18754`. WS gọi thẳng bản này (không hậu tố).
        //
        // 🔴🔴🔴 **BỘ LỌC CHIẾN DỊCH GẦN NHƯ KHÔNG LỌC GÌ — SÁU VẾ `OR` TRÊN HAI BẢNG `left join`**:
        //     `left join Ser_ROServiceItems sros on sro.ROID = sros.ROID`
        //     `left join Ser_ROPartItems  srop on sro.ROID = srop.ROID`
        //     `where … and ((sros.CamMarketingNo = '') **or** (sros.CamMarketingNo is null) **or** (sros.CamMarketingNo = f.CamMarketingNo)`
        //     `          **or** (srop.CamMarketingNo = '') **or** (srop.CamMarketingNo is null) **or** (srop.CamMarketingNo = f.CamMarketingNo))`
        //   ⇒ Vì `sros`/`srop` là **`left join`**, một lệnh **không có dòng dịch vụ** đã cho `sros.CamMarketingNo IS NULL`
        //     ⇒ **vế thứ hai TRUE** ⇒ cả điều kiện TRUE ⇒ lệnh được nhận **bất kể chiến dịch nào**. Tương tự cho phụ tùng.
        //   ⇒ Mục đích là "lệnh **thuộc** chiến dịch đang xét", nhưng công thức nhận **cả lệnh không thuộc chiến dịch nào**.
        //     Chỉ cần **một trong sáu** vế đúng ⇒ **hầu như mọi lệnh đều lọt**.
        // 🔴🔴 **`inner join … ON (1=1)` — TÍCH DESCARTES TRÁ HÌNH**:
        //     `inner join #tbl_Ser_CampaignMarketing_Filter f --//[mylock] on (1=1)`
        //   ⇒ Mỗi lệnh nhân với **mọi** chiến dịch trong tập lọc. ⚪ `select distinct (ROID, DealerCode)` ở trên **cứu**
        //     bảng tạm khỏi nở dòng, nhưng tích vẫn được **tính đầy đủ trước khi khử trùng** ⇒ chi phí O(lệnh × chiến dịch).
        //   ⚠️ Và kết hợp với gạch đầu dòng trên: vì `f` là **mọi** chiến dịch, vế `= f.CamMarketingNo` chỉ cần khớp
        //     **một chiến dịch bất kỳ** trong tập ⇒ bộ lọc "một chiến dịch" thành **"khớp bất kỳ chiến dịch nào"**.
        //
        // 🔴🔴 **MỘT KÝ TỰ THỪA TRONG 8607 MARKER TOÀN HỆ**:
        //     `left join Ser_ROPartItems srop --//**[[**mylock]`   ← thừa một dấu `[`
        //   📌 Đếm toàn tầng biz: `--//[mylock]` **đúng 8606 lần**, `--//[[mylock]` **đúng 1 lần** — chính dòng này
        //     (máy 150 đếm lại cũng **1**). ⇒ Marker của nhà **không được nhận diện** ở đúng bảng đó ⇒ `Ser_ROPartItems`
        //     trong hàm này **nằm ngoài** cơ chế khoá mà cả hệ đang dùng. Lỗi **1/8607** — chỉ đếm mới thấy.
        //
        // 🔴 **BAKE THAM SỐ NGÀY**: `Convert(char(10), sro.CheckInDate, 126) >= '@strCheckInDateFrom'` (và `<=` cho
        //   `@strCheckInDateTo`) — thay chuỗi, không tham số hoá ⇒ **bề mặt tiêm SQL**. ⚪ Nhưng style **126** là ISO nên
        //   phép so **chuỗi** vẫn **đúng thứ tự thời gian**, và cả hai mốc đều `Convert` cùng kiểu ⇒ không lệch ngày cuối.
        // ⚪ **Âm tính về rủi ro chia nguyên** (theo tiêu chí đã chốt ở #643): `(sros.Price * sros.Factor) + (sros.Price *`
        //   `sros.Factor) * sros.VAT / 100` — nhân **trước**, `Price` là kiểu tiền ⇒ cả biểu thức đã là decimal trước khi
        //   chia ⇒ **an toàn**. Tương tự ở khối phụ tùng.
        // 🔴 **CỘT "SỐ TIỀN KHUYẾN MÃI" BỊ COMMENT Ở CẢ HAI KHỐI**: `--, (Price - Price * Factor) … as SoTienKM` ⇒ báo cáo
        //   **tổng hợp chiến dịch** nhưng **không còn cột nào đo phần khuyến mãi**. Port dòng ACTIVE, nêu cờ.
        // 🔴 `MixCode = Convert(varchar, SerID) + 'SERVICE'` / `+ 'PART'` — khoá ghép chuỗi, và `convert(varchar, …)`
        //   **không nêu độ dài** (mặc định 30).
        app.MapGet("/api/report/campaign-htc-summary", async (AppDbContext db, ITenantContext t,
            string? camMarketingNo, string? dealerCode, DateTime? checkInFrom, DateTime? checkInTo) =>
        {
            var from = (checkInFrom ?? DateTime.Today.AddMonths(-1)).Date;
            var to = (checkInTo ?? DateTime.Today).Date;

            var qy = db.RepairOrders.Where(x => x.OrgId == t.OrgId && (x.Status == "Paid" || x.Status == "Finished"));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var ros = (await qy.Select(x => new { x.Id, x.RONo, x.DealerCode, x.CheckInDate }).ToListAsync())
                .Where(r => r.CheckInDate.HasValue && r.CheckInDate.Value.Date >= from && r.CheckInDate.Value.Date <= to)
                .ToList();
            var roIds = ros.Select(r => r.Id).ToList();

            var svc = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.SerCode, x.Price, x.Factor, x.Vat }).ToListAsync();
            var prt = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && roIds.Contains(x.RoId))
                .Select(x => new { x.RoId, x.PartCode, x.NeedQty, x.UnitPrice, x.Factor, x.Vat }).ToListAsync();

            // Nguồn: (Price * Factor) + (Price * Factor) * VAT / 100 — nhân trước nên là phép chia decimal.
            var svcRows = svc.Select(x => new { x.RoId, mixCode = x.SerCode + "SERVICE",
                priceAfterTax = (x.Price * x.Factor) + (x.Price * x.Factor) * x.Vat / 100m }).ToList();
            var prtRows = prt.Select(x => new { x.RoId, mixCode = x.PartCode + "PART",
                priceAfterTax = (x.UnitPrice * x.Factor * x.NeedQty) + x.UnitPrice * x.Factor * x.NeedQty * x.Vat / 100m }).ToList();

            var byDealer = ros.GroupBy(r => r.DealerCode).Select(g => new
            {
                dealerCode = g.Key,
                roCount = g.Count(),
                serviceAmount = svcRows.Where(x => g.Select(r => r.Id).Contains(x.RoId)).Sum(x => x.priceAfterTax),
                partAmount = prtRows.Where(x => g.Select(r => r.Id).Contains(x.RoId)).Sum(x => x.priceAfterTax),
            }).OrderBy(x => x.dealerCode).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to, camMarketingNo,
                roCount = ros.Count, byDealer,
                // ===== #659 =====
                campaignFilterBarelyFilters = "where … and ((sros.CamMarketingNo = rong) or (sros.CamMarketingNo is null) or (sros.CamMarketingNo = f.CamMarketingNo) or (srop.CamMarketingNo = rong) or (srop.CamMarketingNo is null) or (srop.CamMarketingNo = f.CamMarketingNo)) — vi sros/srop la LEFT JOIN, mot lenh khong co dong dich vu da cho sros.CamMarketingNo IS NULL => ve thu hai TRUE => ca dieu kien TRUE => lenh duoc nhan BAT KE chien dich nao",
                purposeVsFormula = "muc dich la lenh THUOC chien dich dang xet, nhung cong thuc nhan CA lenh khong thuoc chien dich nao; chi can MOT trong SAU ve dung => hau nhu moi lenh deu lot",
                crossJoinInDisguise = "inner join #tbl_Ser_CampaignMarketing_Filter f on (1=1) => moi lenh nhan voi MOI chien dich trong tap loc; select distinct (ROID, DealerCode) cuu bang tam khoi no dong nhung tich VAN duoc tinh day du truoc khi khu trung => chi phi O(lenh x chien dich)",
                crossJoinMakesFilterAny = "vi f la MOI chien dich, ve = f.CamMarketingNo chi can khop MOT chien dich bat ky trong tap => bo loc mot chien dich thanh khop bat ky chien dich nao",
                oneTypoInEightThousandMarkers = "left join Ser_ROPartItems srop --//[[mylock] — thua mot dau ngoac vuong; dem toan tang biz: --//[mylock] dung 8606 lan, --//[[mylock] dung 1 lan (may 150 dem lai cung 1) => marker cua nha KHONG duoc nhan dien o dung bang do, Ser_ROPartItems trong ham nay nam NGOAI co che khoa ma ca he dang dung; loi 1/8607, chi dem moi thay",
                dateParamsAreBaked = "Convert(char(10), sro.CheckInDate, 126) >= @strCheckInDateFrom (va <= cho ToDate) — thay chuoi, khong tham so hoa => be mat tiem SQL",
                dateComparisonItselfIsFine = "AM TINH: style 126 la ISO nen phep so CHUOI van dung thu tu thoi gian, va ca hai moc deu Convert cung kieu => khong lech ngay cuoi",
                integerDivisionRiskAbsent = "AM TINH theo tieu chi #643: (Price * Factor) + (Price * Factor) * VAT / 100 — nhan TRUOC, Price la kieu tien nen ca bieu thuc da la decimal truoc khi chia => an toan; tuong tu o khoi phu tung",
                promotionAmountColumnCommentedOut = "--, (Price - Price * Factor) … as SoTienKM bi comment o CA HAI khoi => bao cao TONG HOP CHIEN DICH nhung KHONG con cot nao do phan khuyen mai; port dong ACTIVE",
                mixCodeIsConcatenatedKey = "MixCode = Convert(varchar, SerID) + SERVICE / + PART — khoa ghep chuoi, va convert(varchar, …) khong neu do dai (mac dinh 30)",
                campaignLinkNotModelledInMini = "MiniHTC chua mo hinh hoa CamMarketingNo tren dong dich vu/phu tung => port KHONG ap bo loc chien dich (ghi NO), chi tong hop theo dai ly va ky",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #657 XE CÒN HẠN BẢO HÀNH `Rpt_DMSSer_XeConHanBaoHanh_WH` (`WH.cs:14423-14722`) =====
        // 3B: laptop `:14423` md5 `5cf4ea5f` **KHỚP** máy 150 `:14423`. Cùng khuôn liên hệ thống với #651/#654.
        //
        // 🔴🔴🔴 **HAI BÁO CÁO, HAI CHÍNH SÁCH BẢO HÀNH KHÁC NHAU CHO CÙNG MỘT CHIẾC XE**:
        //   DIFF khối `case` tính hạn của hàm này với hàm ở #654 (`Rpt_DMSSer_ThongKeBaoHanhTheoModel_WH`):
        //     #654: `when t.OrginalCode = 'HTMV' then CONVERT(…, dateadd(year, **3**, DeliveryDate), 126)`
        //     #657: `when t.OrginalCode = 'HTMV' then (case`
        //           `   when t.Model_CarSv in ('TUCSON','SANTAFE','KONA')`
        //           `   and t.DeliveryDate >= '2020-07-15' and t.DeliveryDate <= '2020-12-31'`
        //           `   then CONVERT(…, dateadd(year, **5**, DeliveryDate), 126)`
        //           `   else CONVERT(…, dateadd(year, 3, DeliveryDate), 126) end)`
        //   ⇒ Xe **TUCSON/SANTAFE/KONA** giao trong khoảng **15/07/2020 – 31/12/2020** được tính **5 năm** ở báo cáo
        //     "xe còn hạn bảo hành" nhưng chỉ **3 năm** ở báo cáo "thống kê bảo hành theo model".
        //   📌 Kiểm chứng: grep `TUCSON` trong thân hàm #654 ⇒ **0 lần**. Hai báo cáo **không cùng một định nghĩa hạn**.
        //   🔴 Ba mốc ngày `'2016-03-01'`, `'2020-07-15'`, `'2020-12-31'` đều là **hằng cứng trong SQL** (họ #413):
        //     một chương trình khuyến mãi bảo hành 5 năm được **nhúng vĩnh viễn** vào mã nguồn của **một** báo cáo.
        //
        // ⚪ **HÀM NÀY CÓ GUARD MÀ #654 THIẾU** (xác nhận kết quả rà nợ ở #656):
        //     `where (1=1) and t.ExpiredDateWarranty **not in ('Unknown')**` ở câu cuối.
        //   ⚠️ Nhưng guard chỉ nằm ở **câu cuối**: bảng tạm `#tbl_XeConHanBaoHanh_Final` **vẫn chứa** dòng `'Unknown'`
        //     ⇒ ai dùng lại bảng tạm đó ở chỗ khác thì **vẫn dính** lỗi so chuỗi của #654.
        //
        // ⚪ **MỘT CA LÀM ĐÚNG ĐÁNG GHI**: `left join Ser_RO sr on sc.CarId = sr.CarId **and sr.Status = 'FNS'**` —
        //   điều kiện lọc trạng thái đặt **TRONG `ON`**, không phải trong `WHERE` ⇒ **LEFT vẫn sống**: xe chưa từng có
        //   lệnh hoàn thành vẫn ra với `KM = 0` (nhờ `isnull(max(sr.KM),0)`). Tương phản với hàng loạt ca trước
        //   (#619/#624/#638/#647) nơi cùng kiểu điều kiện đặt vào `WHERE` và **giết** `left join`.
        // 🔴 `order by max(sr.KM) desc` nằm trên `SELECT … INTO` ⇒ **vô nghĩa** (#415) — bảng tạm không giữ thứ tự, và
        //   câu **kết quả cuối cùng không có `ORDER BY`** ⇒ thứ tự trả về là bất kỳ.
        // 🔴 `left join Mst_VINModelOrginal on (left(t.VIN,4) = mvo.VINCode or left(t.VIN,5) = mvo.VINCode)` + `group by`
        //   **có** `mvo.OrginalCode`/`mvo.ModelCode` ⇒ **một xe ra hai dòng** nếu danh mục có cả mã 4 và 5 ký tự khớp
        //   (giống #655; khác #651/#654 vốn dùng `inner join` nên **mất xe**).
        // 🔴 `t.DeliveryDate` đến từ bảng tạm khai **`nvarchar`** ⇒ `< '2016-03-01'` là so **chuỗi với chuỗi** và
        //   `dateadd(year, n, …)` ép **varchar → datetime** ⇒ phụ thuộc định dạng DMS Sale trả về (như #654).
        app.MapGet("/api/report/xe-con-han-bao-hanh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? orginal, string? modelCode, string? vin) =>
        {
            var today = DateTime.Today;
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(c => c.FrameNo == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(c => c.ModelCode == modelCode!.Trim());
            var cars = await qy.Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark,
                                                  c.WarrantyRegistrationDate, c.WarrantyExpiresDate }).ToListAsync();

            // Km lớn nhất từ các lệnh đã hoàn thành — nguồn đặt điều kiện Status trong ON nên LEFT còn sống.
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "Finished")
                .Select(r => new { r.Vin, r.Km }).ToListAsync();

            // Hai chính sách hạn bảo hành của nguồn — port tính CẢ HAI để thấy chênh lệch.
            static DateTime? Expiry(DateTime? delivery, string? model, int years)
                => delivery?.AddYears(years);
            static bool IsPromoWindow(DateTime? d) =>
                d.HasValue && d.Value.Date >= new DateTime(2020, 7, 15) && d.Value.Date <= new DateTime(2020, 12, 31);
            var promoModels = new[] { "TUCSON", "SANTAFE", "KONA" };

            var rows = cars.Select(c =>
            {
                // RepairOrder.Km cua Mini la CHUOI => parse an toan roi lay max (nguon dung isnull(max(sr.KM),0)).
                var km = ros.Where(r => r.Vin == c.FrameNo)
                    .Select(r => decimal.TryParse(r.Km, out var v) ? v : 0m)
                    .DefaultIfEmpty(0m).Max();
                var delivery = c.WarrantyRegistrationDate;
                var promo = promoModels.Contains((c.ModelCode ?? "").ToUpperInvariant()) && IsPromoWindow(delivery);
                var expThisReport = Expiry(delivery, c.ModelCode, promo ? 5 : 3);
                var expOtherReport = Expiry(delivery, c.ModelCode, 3);
                return new
                {
                    dealerCode, vin = c.FrameNo, plateNo = c.PlateNo,
                    modelCarSv = c.ModelCode, orginalCode = c.TradeMark,
                    deliveryDate = delivery, km,
                    expiredDateWarranty = expThisReport,
                    expiredDateWarrantyAsOtherReport = expOtherReport,
                    policyDiffers = expThisReport != expOtherReport,
                    unknownExpiry = delivery == null,
                };
            })
            // Nguồn: and t.ExpiredDateWarranty not in ('Unknown') — loại bản ghi không xác định được hạn.
            .Where(x => !x.unknownExpiry)
            .Where(x => x.expiredDateWarranty!.Value.Date >= today)
            .OrderByDescending(x => x.km).ToList();

            return Results.Ok(new
            {
                asOf = today, count = rows.Count, rows,
                policyDiffCount = rows.Count(x => x.policyDiffers == true),
                // ===== #657 =====
                twoReportsTwoWarrantyPolicies = "DIFF khoi case tinh han giua ham nay va #654: #654 chi co when OrginalCode = HTMV then 3 nam; ham nay co case LONG — when Model_CarSv in (TUCSON, SANTAFE, KONA) and DeliveryDate >= 2020-07-15 and <= 2020-12-31 then 5 NAM else 3 nam => cung mot chiec xe co HAI han bao hanh khac nhau tuy bao cao nao doc",
                verifiedByGrep = "grep TUCSON trong than ham #654 => 0 lan; hai bao cao KHONG cung mot dinh nghia han",
                threeHardcodedPolicyDates = "2016-03-01, 2020-07-15, 2020-12-31 deu la hang cung trong SQL (ho #413): mot chuong trinh khuyen mai bao hanh 5 nam duoc NHUNG VINH VIEN vao ma nguon cua MOT bao cao",
                portComputesBothPolicies = "port tra expiredDateWarranty (chinh sach cua bao cao nay) VA expiredDateWarrantyAsOtherReport (chinh sach cua #654) kem co policyDiffers de DO so xe bi lech",
                thisFunctionHasTheGuardThat654Lacks = "where (1=1) and t.ExpiredDateWarranty not in (Unknown) o cau cuoi — xac nhan ket qua ra no o #656",
                butGuardIsOnlyOnTheFinalSelect = "guard chi nam o CAU CUOI; bang tam #tbl_XeConHanBaoHanh_Final VAN CHUA dong Unknown => ai dung lai bang tam do o cho khac thi VAN DINH loi so chuoi cua #654",
                statusConditionInOnNotWhere = "CA LAM DUNG dang ghi: left join Ser_RO sr on sc.CarId = sr.CarId AND sr.Status = FNS — dieu kien loc trang thai dat TRONG ON chu khong phai WHERE => LEFT VAN SONG, xe chua tung co lenh hoan thanh van ra voi KM = 0 (nho isnull(max(sr.KM),0)); tuong phan voi #619/#624/#638/#647 noi cung kieu dieu kien dat vao WHERE va GIET left join",
                orderByOnSelectIntoIsMeaningless = "order by max(sr.KM) desc nam tren SELECT … INTO => vo nghia (#415); cau ket qua cuoi cung KHONG co ORDER BY nen thu tu tra ve la bat ky — port sap tuong minh theo km giam dan",
                vinPrefixJoinDuplicatesRows = "left join Mst_VINModelOrginal on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) + group by co mvo.OrginalCode/ModelCode => mot xe ra HAI DONG neu danh muc co ca ma 4 va 5 ky tu khop (giong #655; khac #651/#654 von dung inner join nen MAT xe)",
                deliveryDateIsNvarchar = "t.DeliveryDate den tu bang tam khai nvarchar => < 2016-03-01 la so CHUOI voi CHUOI va dateadd(year, n, …) ep varchar sang datetime => phu thuoc dinh dang DMS Sale tra ve (nhu #654)",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale => port dung tu du lieu xe cuc bo; phan goi lien he thong ghi NO (nhu #651/#654)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #655 BIỂU ĐỒ THỐNG KÊ BẢO HÀNH — TÌM RA *CƠ CHẾ* ĐỨNG SAU CHUYỆN "CommonCenter" =====
        // TRACE: WS gọi `Rpt_DMSSer_Chart_ThongKeBaoHanh_WH_New20180807` (`WH.cs:13055-13156`, md5 `0ddcabd6`) —
        //   **vỏ bọc**, thân thật là `Rpt_DMSSer_Chart_ThongKeBaoHanhX` (`ZTemp.cs:910-1203`, md5 `9b571d4d`
        //   **KHỚP** máy 150 `:910`). Trả **bốn** bảng: `…_ByDealer` · `…_ByMonth` · `…_ByArea` · `…_ByModelB`.
        //
        // 🔴🔴🔴 **TÌM RA CƠ CHẾ — MỘT DÒNG TERNARY QUYẾT ĐỊNH ĐỌC DB NÀO**:
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData,`
        //     `  "@strDBName_CommonCenter.", dbAction == **_dbDealer** ? "[" + _strConfig_DBName_Main + "].[dbo]." : **""**);`
        //   ⇒ Chạy trên **`_dbDealer`** ⇒ thay bằng `[<DBName_Main>].[dbo].` (**gọi chéo sang Main**);
        //     chạy trên **`_dbWH`/`_dbMain`** ⇒ thay bằng **chuỗi RỖNG** ⇒ **đọc cục bộ**.
        //   📌 Đây chính là **lời giải thích** cho toàn bộ chuỗi quan sát #619 · #621 · #624 · #625 · #636 · #652:
        //     cùng một câu SQL, hai cổng ⇒ hai đích DB. Ở các hàm kia họ **viết cứng hai bản**; ở đây họ làm **động**.
        //   ⇒ Củng cố thêm phần **RÚT LẠI ở #619**: chỗ giữ chỗ `@strDBName_CommonCenter` **không hề là một DB riêng** —
        //     nó chỉ là **tiền tố tuỳ chọn**, và giá trị duy nhất từng được gán là **tên DB Main**.
        //   📌 Đếm cơ chế động này: `dbAction == _dbDealer ?` có **7** site (`ZTemp.cs` 3 · `Inventory.Stock.cs` 2 ·
        //     `SendMail.cs` 1 · `Tab.cs` 1) ⇒ **thiểu số**: phần lớn cụm vẫn nhân bản hai hàm thay vì dùng cách này.
        //
        // 🔴🔴 **JOIN TIỀN TỐ VIN 4-HOẶC-5 — CA THỨ BA, LẦN NÀY LÀ `left join` NÊN HẬU QUẢ KHÁC**:
        //     `left join @strDBName_CommonCenter.Mst_VINModelOrginal mvo on (mvo.VINCode = left(sc.FrameNo,4)`
        //     `or mvo.VINCode = left(sc.FrameNo,5))`
        //   ⇒ Khác #651/#654 (dùng `inner join` ⇒ **mất xe**): ở đây là `left join` nên **không mất**, **nhưng** `or`
        //     hai độ dài vẫn **nở dòng**, và `group by` **có** `mvo.ModelCode` + `mvo.OrginalCode` ⇒ hai dòng vẫn là
        //     **hai nhóm** ⇒ **một BCBH bị đếm HAI LẦN** trong biểu đồ thống kê. Cùng một mẫu join, **ba hàm, hai loại**
        //     **hậu quả** — phải phân biệt khi báo.
        // 🔴 **BA TẦNG `left join` PHỤ THUỘC NHAU**: `left join Ser_ROWarrantyReport srr` → `left join ser_car sc on`
        //   `**srr**.CarID = sc.CarID` → `left join Ser_MST_Model smm on smm.ModelID = **sc**.ModelID` ⇒ khoá nối lấy từ
        //   bảng LEFT phía trước (luật #414 câu 1). Hiện không hỏng vì `srr` luôn khớp bảng tạm đã lọc, nhưng là
        //   **phụ thuộc ngầm**.
        // ⚪ **KHỐI `case` PHÂN LOẠI THEO TIỀN TỐ VIN LẠI BỊ COMMENT** (`--when sc.FrameNo like 'KMJW%' then 'HMC'` …)
        //   — **ca thứ hai** sau #646. ⇒ Củng cố đính chính #645/#646: các bảng phân loại VIN trong hệ này **đều đã tắt**,
        //   nên **không được** dùng chúng làm bằng chứng về phân loại đang chạy.
        // ⚪ **DÒNG DEBUG Ở ĐÂY ĐÃ ĐƯỢC COMMENT** (`-- select '' #tbl_x,* from #tbl_x`) — **ngược với #654** nơi dòng
        //   tương tự **còn ACTIVE** và vẫn trả về client. Cùng một thói quen debug, hai kết cục.
        // ⚪ Âm tính: khối `union all` gộp tiền phụ tùng và tiền công rồi `sum()` theo `ROWID` — hợp lệ, không nhân đôi
        //   (mỗi nhánh chỉ đóng góp cột của mình). `CONVERT(varchar(10)/(7), CreatedDate, 126)` để gom ngày/tháng —
        //   style 126 ISO nên **thứ tự chuỗi = thứ tự thời gian**.
        app.MapGet("/api/report/warranty-chart", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? reportDateFrom, DateTime? reportDateTo) =>
        {
            var from = (reportDateFrom ?? DateTime.Today.AddMonths(-3)).Date;
            var to = (reportDateTo ?? DateTime.Today).Date;

            // #5742: from/to duoc tinh nhung CHUA TUNG duoc ap dung loc — route tra ve TOAN BO claim
            // (khong gioi han theo reportDateFrom/reportDateTo) tu khi tao o #655. Nguon loc theo
            // srr.CreatedDate (ngay gui BCBH); Mini khong co cot CreatedDate rieng, dung CreatedAt
            // (duoc gan DateTime.Now luc tao claim, tuong duong ngu nghia).
            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId
                && x.CreatedAt >= from && x.CreatedAt < to.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim());
            var claims = await qy.Select(x => new { x.Id, x.ROWNo, x.DealerCode, x.Vin, x.Amount, x.WarrantyStatus, x.CreatedAt }).ToListAsync();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.ModelCode, c.TradeMark }).ToListAsync();

            var joined = claims.Select(c =>
            {
                var car = c.Vin == null ? null : cars.FirstOrDefault(x => x.FrameNo == c.Vin);
                return new { c.Id, c.ROWNo, c.DealerCode, c.Vin, c.Amount, c.CreatedAt, modelCode = car?.ModelCode,
                             tradeMark = car?.TradeMark };
            }).ToList();

            var byDealer = joined.GroupBy(x => x.DealerCode)
                .Select(g => new { dealerCode = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderBy(x => x.dealerCode).ToList();
            var byModel = joined.GroupBy(x => x.modelCode)
                .Select(g => new { modelCode = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderBy(x => x.modelCode).ToList();
            // #5742: dong no "_ByMonth" (nguon: CONVERT(varchar(7),srr.CreatedDate,126) — nhom theo thang,
            // dinh dang "yyyy-MM" de thu tu chuoi = thu tu thoi gian, giong quy uoc #655 dateGroupingUsesIso).
            var byMonth = joined.GroupBy(x => x.CreatedAt.ToString("yyyy-MM"))
                .Select(g => new { month = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderBy(x => x.month).ToList();

            // #5776: "_ByArea"/"_ByModelB" nguon join Mst_VINModelOrginal theo tien to VIN (4 HOAC 5 ky tu).
            // Khac bai tap nguon (left join + "or" => nguon dem MOT BCBH HAI LAN khi ca hai tien to deu khop):
            // o day uu tien tien to 5 ky tu, chi lay DUNG MOT dong moi VIN de khong dem trung.
            var vinLookups = await db.VinModelOrginalMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => new { x.VINCode, x.ModelCode, x.OrginalCode }).ToListAsync();
            var vinLookupByCode = vinLookups.ToDictionary(x => x.VINCode, x => x);
            var withOrginal = joined.Select(c =>
            {
                var vin = c.Vin ?? "";
                var m5 = vin.Length >= 5 ? vinLookupByCode.GetValueOrDefault(vin.Substring(0, 5)) : null;
                var m4 = m5 ?? (vin.Length >= 4 ? vinLookupByCode.GetValueOrDefault(vin.Substring(0, 4)) : null);
                return new { c.DealerCode, c.Amount, orginalCode = m4?.OrginalCode, modelB = m4?.ModelCode };
            }).ToList();
            var byArea = withOrginal.GroupBy(x => x.orginalCode)
                .Select(g => new { orginalCode = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderBy(x => x.orginalCode).ToList();
            var byModelB = withOrginal.GroupBy(x => x.modelB)
                .Select(g => new { modelB = g.Key, count = g.Count(), amount = g.Sum(x => x.Amount) })
                .OrderBy(x => x.modelB).ToList();

            return Results.Ok(new
            {
                fromDate = from, toDate = to,
                byDealer, byModel, byMonth, byArea, byModelB,
                // ===== #655 =====
                mechanismBehindTheCommonCenterStory = "tim ra CO CHE: StringUtils.Replace(sql, @strDBName_CommonCenter., dbAction == _dbDealer ? [<DBName_Main>].[dbo]. : chuoi RONG) => chay tren _dbDealer thi GOI CHEO sang Main, chay tren _dbWH/_dbMain thi doc CUC BO; day chinh la loi giai thich cho chuoi quan sat #619/#621/#624/#625/#636/#652",
                reinforcesRetractionInIssue619 = "cung co them phan RUT LAI o #619: @strDBName_CommonCenter KHONG he la mot DB rieng — no chi la TIEN TO TUY CHON, va gia tri duy nhat tung duoc gan la ten DB Main",
                dynamicMechanismIsTheMinority = "dem dbAction == _dbDealer ? tren toan tang biz: 7 site (ZTemp.cs 3, Inventory.Stock.cs 2, SendMail.cs 1, Tab.cs 1) => THIEU SO; phan lon cum van nhan ban HAI HAM thay vi dung cach dong nay",
                vinPrefixJoinThirdCaseButLeftJoin = "left join Mst_VINModelOrginal on (VINCode = left(FrameNo,4) or VINCode = left(FrameNo,5)) — khac #651/#654 (inner join => MAT xe): o day left join nen KHONG mat, NHUNG or hai do dai van NO DONG va group by co mvo.ModelCode + mvo.OrginalCode nen hai dong van la HAI NHOM => mot BCBH bi DEM HAI LAN trong bieu do",
                sameJoinPatternTwoKindsOfDamage = "cung mot mau join, ba ham, HAI loai hau qua (mat dong vs dem trung) — phai phan biet khi bao",
                threeLevelChainedLeftJoins = "left join Ser_ROWarrantyReport srr -> left join ser_car sc on srr.CarID = sc.CarID -> left join Ser_MST_Model smm on smm.ModelID = sc.ModelID => khoa noi lay tu bang LEFT phia truoc (#414 cau 1); hien khong hong vi srr luon khop bang tam da loc, nhung la PHU THUOC NGAM",
                vinClassifierCaseCommentedAgain = "khoi case phan loai theo tien to VIN (--when sc.FrameNo like KMJW% then HMC …) LAI BI COMMENT — ca thu hai sau #646 => cung co dinh chinh #645/#646: cac bang phan loai VIN trong he nay DEU DA TAT, khong duoc dung lam bang chung ve phan loai dang chay",
                debugLinesAreCommentedHere = "AM TINH: dong -- select \"\" #tbl_x,* from #tbl_x o day DA duoc comment — NGUOC voi #654 noi dong tuong tu con ACTIVE va van tra ve client",
                unionAllAggregationIsCorrect = "AM TINH: khoi union all gop tien phu tung va tien cong roi sum() theo ROWID — hop le, khong nhan doi (moi nhanh chi dong gop cot cua minh)",
                dateGroupingUsesIso = "CONVERT(varchar(10)/(7), CreatedDate, 126) de gom ngay/thang — style 126 ISO nen thu tu chuoi = thu tu thoi gian",
                sourceReturnsFourTables = "nguon tra BON bang: …_ByDealer, …_ByMonth, …_ByArea, …_ByModelB; port du CA BON (xem byArea/byModelB duoi day, bo sung #5776)",
                // #5742 SUA LAI LY DO NO (ban ghi cu "_ByArea thieu vi MiniHTC chua mo hinh hoa VUNG" SAI —
                // doc toan van BizCarSv.ZTemp.cs:910-1199 (V20.2023.Release.V2) xac nhan "_ByArea" KHONG phai
                // dia ly/Mst_Area: la "t.Orginal" = mvo.OrginalCode lay qua left join Mst_VINModelOrginal (bang
                // tra cuu XUAT XU theo tien to VIN — vd HMC/HMI/HTMV). "_ByModelB" dung CUNG join nay
                // (mvo.ModelCode) nen chung 1 nguyen nhan chan.
                // #5776 MO NO: ly do chan cu da STALE — entity nay DA TON TAI tu #726 (`VinModelOrginalMst`,
                // `/api/vinmodelorginalmsts`, Program.cs:44299) duoi dang danh muc quan tri rieng, chi la bao
                // cao nay chua tung noi (JOIN) toi. Port duoi day dung dung VinModelOrginalMst, va SUA loi dem
                // trung cua nguon (left join voi "or" 2 do dai tien to VIN => 1 BCBH bi dem HAI LAN, xem #655
                // vinPrefixJoinThirdCaseButLeftJoin): uu tien khop tien to 5 ky tu truoc, chi lay DUNG MOT dong
                // moi VIN (khong port y nguyen loi nguon).
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #654 THỐNG KÊ BẢO HÀNH THEO MODEL `Rpt_DMSSer_ThongKeBaoHanhTheoModel_WH` (`WH.cs:13620-14159`) =====
        // 3B: laptop `:13620` md5 `229429a2` **KHỚP** máy 150 `:13620`. WS gọi thẳng bản này (không hậu tố).
        // Cùng khuôn **liên hệ thống** với #651: gọi WS DMS Sale → `InsertHuge` vào `#tbl_Rpt_FromSale` → nối cục bộ.
        //
        // 🔴🔴🔴 **`'Unknown'` ĐỨNG SAU MỌI NGÀY KHI SO CHUỖI ⇒ XE KHÔNG XÁC ĐỊNH HẠN BỊ TÍNH LÀ *CÒN HẠN***:
        //   Cột hạn bảo hành được dựng bằng `case` trả **CHUỖI**:
        //     `CONVERT(varchar(10), dateadd(year, 2|3, t.DeliveryDate), 126) … **else 'Unknown'** end as ExpiredDateWarranty`
        //   rồi lọc "còn hạn" bằng `and t.ExpiredDateWarranty **>= @strToday**`.
        //   ⚪ Style **126** = `yyyy-mm-dd` nên với ngày thật, so chuỗi **cùng thứ tự** với so ngày — phần đó **đúng**.
        //   🔴 **Nhưng** `'Unknown'` bắt đầu bằng chữ **`U`**, mà `'U' > '2'` trong bảng mã ⇒ `'Unknown' >= '2026-…'`
        //     là **TRUE** ⇒ **mọi xe không khớp quy tắc nào đều bị đếm vào "còn hạn bảo hành"**.
        //   📌 Chứng minh **hoàn toàn bằng thứ tự ký tự**, không cần dữ liệu. Đếm: `else 'Unknown'` có **8** site toàn
        //     tầng biz (`WH.cs` 3 · `Report.Special.Warranty.cs` 3 · `Inventory.Report.cs` 1 · `ZTemp.cs` 1) ⇒ cần soi
        //     từng chỗ xem nó có bị đem đi **so sánh** hay chỉ để **hiển thị**.
        //
        // 🔴🔴 **QUY TẮC HẠN BẢO HÀNH PHỤ THUỘC THỨ TỰ `case` VÀ CÓ MỐC NGÀY CỨNG**:
        //     `when mvo.ModelCode = 'HR-CKD' → 2 năm` · `when mvo.ModelCode = 'HR' → 2 năm`
        //     `when OrginalCode in ('HMC','HMI') and DeliveryDate **< '2016-03-01'** → 2 năm`
        //     `when OrginalCode in ('HMC','HMI') and DeliveryDate **>= '2016-03-01'** → 3 năm`
        //     `when OrginalCode = 'HTMV' → 3 năm` · else `'Unknown'`
        //   ⇒ Hai nhánh `HR` đứng **trước** nên xe `HR` do `HMC` sản xuất **sau 2016 vẫn chỉ 2 năm** — kết quả phụ
        //     thuộc **thứ tự** các `when`, không phải mức độ cụ thể của điều kiện. Ghi rõ, không kết luận đúng/sai.
        //   🔴 `'2016-03-01'` là **hằng ngày cứng trong SQL** (họ #413 — nợ dữ liệu đóng băng): đổi chính sách bảo hành
        //     phải sửa **mã nguồn**, và mọi báo cáo chạy lại quá khứ vẫn dùng mốc mới.
        //
        // 🔴🔴 **CHUỖI HOÁ TOÀN BỘ: NGÀY VÀ SỐ THỨ TỰ ĐỀU LÀ `nvarchar`** (bảng tạm nhận từ DMS Sale):
        //     `Cast(null as nvarchar(100)) **MyRowIdx**` · `Cast(null as nvarchar(50)) **DeliveryDate**`
        //   ⇒ ① Phân trang so `t.MyRowIdx >= @MyRowIdx_Start` với **tham số kiểu số** ⇒ SQL Server ép **varchar → int**
        //        (int ưu tiên cao hơn) ⇒ **số học đúng**, nhưng **vỡ ngay** nếu DMS Sale gửi giá trị phi số/rỗng.
        //     ② `dateadd(year, 2, t.DeliveryDate)` ép **varchar → datetime** ⇒ **phụ thuộc định dạng**;
        //        và `t.DeliveryDate < '2016-03-01'` là so **chuỗi với chuỗi** ⇒ chỉ đúng nếu DMS Sale trả `yyyy-mm-dd`.
        //        Trả `dd/MM/yyyy` thì mốc 2016 so **sai âm thầm** còn `dateadd` có thể parse lệch.
        //   ⇒ Cùng họ "phụ thuộc dữ liệu" với #615 (`isnull(chuỗi,0)`) và #652 (`case` so chuỗi với số).
        // 🔴 **CÙNG BẪY JOIN TIỀN TỐ VIN VỚI #651**: `inner join Mst_VINModelOrginal mvo on (left(t.VIN,4) = mvo.VINCode`
        //   `or left(t.VIN,5) = mvo.VINCode)` ⇒ xe tiền tố lạ **mất**, và `or` hai độ dài có thể **nhân đôi dòng** —
        //   ở đây hậu quả nặng hơn vì hai bảng đếm (`CountVINBan`, `CountVINConHanBH`) dùng `count(t.VIN)`.
        // 🔴 **DÒNG GỠ LỖI CÒN TRONG BẢN CHẠY**: `select ''#tbl_Dls_DealDetail_Filter_Sale_Final, * From …` — một cột
        //   hằng rỗng mang **alias là tên bảng tạm**, kiểu đánh dấu khi debug, nhưng **vẫn trả về cho client**.
        app.MapGet("/api/report/warranty-stats-by-model", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? modelCode) =>
        {
            var today = DateTime.Today;
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.FrameNo, c.ModelCode, c.TradeMark, c.WarrantyExpiresDate, c.WarrantyRegistrationDate })
                .ToListAsync();

            var rows = cars
                .Where(c => string.IsNullOrWhiteSpace(modelCode) || c.ModelCode == modelCode!.Trim())
                .GroupBy(c => new { dealerCode, model = c.ModelCode })
                .Select(g => new
                {
                    dealerCode = g.Key.dealerCode,
                    modelCarSv = g.Key.model,
                    countVinBan = g.Count(),
                    // Port so NGÀY thật, không so chuỗi; xe KHÔNG xác định được hạn KHÔNG bị tính là còn hạn.
                    countVinConHanBH = g.Count(x => x.WarrantyExpiresDate.HasValue && x.WarrantyExpiresDate.Value.Date >= today),
                    countVinKhongXacDinhHan = g.Count(x => !x.WarrantyExpiresDate.HasValue),
                })
                .OrderBy(x => x.modelCarSv).ToList();

            return Results.Ok(new
            {
                asOf = today, count = rows.Count, rows,
                // ===== #654 =====
                unknownSortsAfterAnyDate = "cot han bao hanh la CHUOI (CONVERT(varchar(10), …, 126)) voi nhanh else Unknown, roi loc con han bang and t.ExpiredDateWarranty >= @strToday; Unknown bat dau bang chu U ma U > 2 trong bang ma => Unknown >= 2026-… la TRUE => MOI XE khong khop quy tac nao deu bi dem vao con han bao hanh",
                provableByCharacterOrderOnly = "chung minh hoan toan bang thu tu ky tu, khong can du lieu",
                style126ComparisonItselfIsFine = "AM TINH: style 126 = yyyy-mm-dd nen voi NGAY THAT, so chuoi cung thu tu voi so ngay — phan do dung; chi rieng gia tri Unknown pha vo",
                unknownLiteralCountedInBiz = "else Unknown co 8 site toan tang biz (WH.cs 3, Report.Special.Warranty.cs 3, Inventory.Report.cs 1, ZTemp.cs 1)",
                // ===== #656: ĐÃ RÀ XONG NỢ ĐẶT RA Ở #654 =====
                unknownSweepCompleted = "ra du 8/8 site: 3 BI COMMENT (Report.Special.Warranty.cs:2916, WH.cs:12882, ZTemp.cs:1067) va 5 ACTIVE",
                unknownSweepHarmlessSite = "1/5 site ACTIVE la VO HAI: Inventory.Report.cs:7730 co alias TypeOrderText — cot NHAN HIEN THI loai don hang, khong bi dem di so sanh",
                unknownSweepFourDateSites = "4/5 site ACTIVE con lai deu la cot ExpiredDateWarranty (ngay dang chuoi): Report.Special.Warranty.cs:539, Report.Special.Warranty.cs:1991, WH.cs:13806 (chinh la ham nay), WH.cs:14626",
                unknownSweepTwoHaveTheGuard = "HAI trong bon CO guard tuong minh: Report.Special.Warranty.cs:551 va WH.cs:14638 deu co and t.ExpiredDateWarranty not in (Unknown) — do la cap ban thuong + ban _WH cua bao cao Rpt_DMSSer_XeConHanBaoHanh",
                unknownSweepTwoAreBuggy = "HAI cai KHONG co guard: Report.Special.Warranty.cs:1991 va WH.cs:13806 — do la cap ban thuong + ban _WH cua bao cao Rpt_DMSSer_ThongKeBaoHanhTheoModel (chinh cum nay)",
                guardExistsInCodebaseSoThisIsARealBug = "KET LUAN: guard dung TON TAI trong chinh codebase va duoc ap o bao cao Xe con han bao hanh, nhung BO SOT o bao cao Thong ke bao hanh theo model => #654 la LOI THAT, khong phai quy uoc; ty le dinh loi la 2/8 site",
                unknownAlsoGuardedOnAnotherColumn = "ngoai ra con 3 site guard t.Orginal not in (Unknown) (Report.Special.Warranty.cs:2998, WH.cs:12964, ZTemp.cs:1149) => cot Orginal cung dung sentinel Unknown va DUOC guard day du",
                warrantyRuleDependsOnCaseOrder = "hai nhanh HR-CKD/HR dung TRUOC nen xe HR do HMC san xuat SAU 2016 van chi 2 nam — ket qua phu thuoc THU TU cac when, khong phai muc do cu the cua dieu kien; ghi ro, khong ket luan dung/sai",
                hardcodedPolicyDate = "2016-03-01 la hang ngay CUNG trong SQL (ho #413): doi chinh sach bao hanh phai sua MA NGUON, va moi bao cao chay lai qua khu van dung moc moi",
                everythingArrivesAsNvarchar = "bang tam nhan tu DMS Sale khai Cast(null as nvarchar(100)) MyRowIdx va Cast(null as nvarchar(50)) DeliveryDate",
                pagingComparesVarcharToIntParam = "t.MyRowIdx >= @MyRowIdx_Start voi tham so kieu SO => SQL Server ep varchar sang int (int uu tien cao hon) => so hoc DUNG, nhung VO NGAY neu DMS Sale gui gia tri phi so hoac rong",
                dateArithmeticOnStringIsFormatDependent = "dateadd(year, 2, t.DeliveryDate) ep varchar sang datetime => phu thuoc dinh dang; va t.DeliveryDate < 2016-03-01 la so CHUOI voi CHUOI => chi dung neu DMS Sale tra yyyy-mm-dd; tra dd/MM/yyyy thi moc 2016 so SAI AM THAM con dateadd co the parse lech",
                sameDataDependentFamily = "cung ho phu thuoc du lieu voi #615 (isnull(chuoi,0)) va #652 (case so chuoi voi so)",
                sameVinPrefixJoinTrapAsIssue651 = "inner join Mst_VINModelOrginal on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) => xe tien to la MAT, va or hai do dai co the NHAN DOI dong; o day hau qua nang hon vi hai bang dem (CountVINBan, CountVINConHanBH) dung count(t.VIN)",
                debugLineShippedToProduction = "select (hai nhay don)#tbl_Dls_DealDetail_Filter_Sale_Final, * From … — mot cot hang rong mang ALIAS la ten bang tam, kieu danh dau khi debug, nhung VAN TRA VE cho client",
                portComparesRealDates = "port so NGAY that va tra rieng countVinKhongXacDinhHan thay vi gop chung vao con han nhu nguon",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale => port dung tu du lieu xe cuc bo; phan goi lien he thong ghi NO (nhu #651)",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #653 BÁO CÁO KPI `Report_KPIGet_WH` — CỘNG NGÀY VỚI GIỜ, CỘNG ĐƠN GIÁ VỚI ĐƠN GIÁ =====
        // 3B: vỏ bọc `WH.cs:23301-23332` md5 `4ab7c563`; **thân thật** `Report_KPIGet_WithParams_WH_New20221101`
        //   (`:22972-23300`) md5 `1668a1fc` **KHỚP** máy 150 `:22972`.
        // 🔴 **ĐÚNG KHUÔN "VỎ BỌC GỌI …WithParams"**: `Report_KPIGet_WH` chỉ **32 dòng**, không có SQL — nó gọi
        //   `this.Report_KPIGet_WithParams_WH_New20221101(…, strFunctionName, strErrorCodeDefault)`.
        //   ⚪ **Điểm TỐT hiếm gặp**: vỏ bọc **truyền tên hàm và mã lỗi của chính nó xuống** thân dùng chung ⇒ nhật ký
        //     ghi đúng danh tính người gọi. **Ngược hẳn #636/#645** (nơi mọi biến thể tự ghi đè `strFunctionName` bằng
        //     một tên chung nên log không phân biệt được). Cùng một codebase, hai cách làm trái ngược.
        //
        // DIFF `…WithParams_WH` (cũ) → `…_New20221101` (LIVE) — bản mới **mở rộng công thức tổng**:
        // 🔴🔴🔴 **CỘNG SỐ NGÀY VÀO TỔNG SỐ GIỜ** (lỗi đơn vị đo, chứng minh bằng chính chú thích của nguồn):
        //     `isnull(rk.**WorkDayQty**,0) + isnull(rk.WorkHourQty,0) + isnull(rk.WorkHourFeeQty,0)`
        //     `+ isnull(rk.WorkHourActualQty,0) **WorkHourKTV** -- IV.Số giờ làm việc của KTV: Tổng 1+2+3+4`
        //   mà mục 1 được chú thích là `-- 1. **Tổng số ngày làm việc**: Bằng tổng số ngày tạo RO trong tháng`.
        //   ⇒ Một **số ngày** bị cộng thẳng vào **tổng số giờ**. Không lỗi, không cảnh báo — chỉ sai đơn vị.
        // 🔴🔴🔴 **CỘNG BỐN ĐƠN GIÁ ĐỂ RA "ĐƠN GIÁ"**:
        //     `isnull(rk.UnitPriceBDN,0) + isnull(rk.UnitPriceSCC,0) + isnull(rk.UnitPriceSCD,0)`
        //     `+ isnull(rk.UnitPriceSCS,0) **UnitPrice** -- III. Đơn giá nhân công: Tổng 1+2+3+4`
        //   Bốn mục con đều là **VND/giờ** của bốn loại công ⇒ tổng của chúng **không phải một đơn giá** nào cả.
        // 🔴🔴 **CỘNG HAI TỶ LỆ PHẦN TRĂM**: `isnull(rk.SerProfitRate,0) + isnull(rk.PartProfitRate,0) **ProfitRate**`
        //   `-- V.Tỷ lệ lợi nhuận gộp: Tổng 1+2` — hai mục con đều ghi rõ **(%)** ⇒ tổng hai tỷ lệ **không phải** tỷ lệ
        //   lợi nhuận gộp chung (phải tính lại từ tử số/mẫu số).
        //   ⇒ Ba cột `WorkHourKTV` · `UnitPrice` · `ProfitRate` đều là **"SỐ ĐÃ BỊ NHÀO"** đúng nghĩa §12, và cả ba
        //     **chứng minh được chỉ bằng chú thích của chính nguồn**, không cần dữ liệu.
        //
        // 🔴🔴 **HAI CHỈ TIÊU ĐỔI ĐỊNH NGHĨA GIỮA HAI PHIÊN BẢN** ⇒ số liệu trước/sau nâng cấp **không cùng thước đo**:
        //     `EmployeeNumber`: cũ = `Advisory + Enginer + EnginerBP + StaffOrther` (4 hạng);
        //                       mới = **+ `ServiceTechnicianQty` + `PaintingTechnicianQty` + `SparePartsStaff`** (7 hạng)
        //     `CavityNumber`  : cũ = `CavityRO + CavityBP + CavityParking` (3 hạng);
        //                       mới = **+ `CavityMaintainNumber` + `CavityOtherNumber` + `CavityCopperNumber`
        //                       **+ `CabinetPaintNumber`** (7 hạng)
        //   ⚪ Nguồn tự ghi chú các cột này là `-- Trường thêm mới` và một cột nói rõ `-- DL lịch sử = 0` ⇒ **giả định**
        //     **của chính tác giả** là dữ liệu cũ bằng 0 nên chuỗi thời gian vẫn liền mạch. Đó là **giả định**, không
        //     phải bảo đảm — nếu bảng KPI cũ có giá trị khác 0 ở các cột đó thì biểu đồ **nhảy bậc** tại tháng nâng cấp.
        // 🔴 Bản cũ có khối `-- ,(isnull(rk.CountBDDRoRepair,0) + … ) CountCarService` **bị comment nguyên khối** —
        //   port theo **dòng ACTIVE**, tức bản mới không còn cột đó.
        app.MapGet("/api/report/kpi-wh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? dateReport, string? status) =>
        {
            var rows = await db.ReportKpis.Where(x => x.OrgId == t.OrgId)
                .Where(x => string.IsNullOrWhiteSpace(dealerCode) || x.DealerCode == dealerCode!.Trim())
                .OrderBy(x => x.DealerCode).Take(500).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count,
                rows,
                // ===== #653 =====
                wrapperDelegatesToWithParams = "Report_KPIGet_WH chi 32 dong, khong co SQL — no goi this.Report_KPIGet_WithParams_WH_New20221101(…, strFunctionName, strErrorCodeDefault); than that o WH.cs:22972-23300",
                wrapperPassesItsOwnIdentityDown = "DIEM TOT hiem gap: vo boc truyen TEN HAM va MA LOI cua chinh no xuong than dung chung => nhat ky ghi dung danh tinh nguoi goi; NGUOC HAN #636/#645 noi moi bien the tu ghi de strFunctionName bang mot ten chung",
                sumsMixDaysAndHours = "WorkHourKTV = WorkDayQty + WorkHourQty + WorkHourFeeQty + WorkHourActualQty, chu thich nguon ghi IV. So gio lam viec cua KTV: Tong 1+2+3+4 — nhung muc 1 duoc chu thich la 1. Tong so NGAY lam viec => mot so NGAY bi cong thang vao TONG SO GIO",
                sumsUnitPricesToMakeAUnitPrice = "UnitPrice = UnitPriceBDN + UnitPriceSCC + UnitPriceSCD + UnitPriceSCS, chu thich III. Don gia nhan cong: Tong 1+2+3+4 — bon muc con deu la VND/gio cua bon loai cong nen tong cua chung KHONG PHAI mot don gia nao ca",
                sumsTwoPercentages = "ProfitRate = SerProfitRate + PartProfitRate, chu thich V. Ty le loi nhuan gop: Tong 1+2 — hai muc con deu ghi ro (%) nen tong hai ty le khong phai ty le loi nhuan gop chung (phai tinh lai tu tu so/mau so)",
                allThreeProvableFromSourceComments = "ba cot WorkHourKTV / UnitPrice / ProfitRate deu la SO DA BI NHAO dung nghia §12, va ca ba chung minh duoc CHI BANG chu thich cua chinh nguon, khong can du lieu",
                employeeNumberDefinitionChanged = "cu = Advisory + Enginer + EnginerBP + StaffOrther (4 hang); moi = them ServiceTechnicianQty + PaintingTechnicianQty + SparePartsStaff (7 hang)",
                cavityNumberDefinitionChanged = "cu = CavityRO + CavityBP + CavityParking (3 hang); moi = them CavityMaintainNumber + CavityOtherNumber + CavityCopperNumber + CabinetPaintNumber (7 hang)",
                historicalComparabilityIsAnAssumption = "nguon tu ghi chu cac cot nay la Truong them moi va mot cot noi ro DL lich su = 0 => GIA DINH cua chinh tac gia la du lieu cu bang 0 nen chuoi thoi gian van lien mach; day la GIA DINH chu khong phai bao dam — neu bang KPI cu co gia tri khac 0 o cac cot do thi bieu do NHAY BAC tai thang nang cap",
                countCarServiceBlockIsCommentedOut = "ban cu co khoi -- ,(isnull(rk.CountBDDRoRepair,0) + … ) CountCarService BI COMMENT NGUYEN KHOI; port theo dong ACTIVE nen ban moi khong con cot do",
                miniKpiTableIsFlat = "MiniHTC luu KPI o bang phang ReportKpis (#329); cac cot thanh phan (WorkDayQty, UnitPriceBDN, SerProfitRate, …) chua duoc mo hinh hoa day du => KHONG tu tinh lai ba cot tong o day, chi ghi ro cong thuc cua nguon va vi sao no sai don vi",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #652 PARITY BẢN KHO `SerPaymentGet_WH` (`WH.cs:9165-9315`) =====
        // 3B: laptop `:9165` md5 `713a5e18` **KHỚP** máy 150 `:9165`. DIFF với bản dealer (`Debit.cs:3628`) rất gọn —
        //   **toàn bộ phần nghiệp vụ giống hệt** (hai bộ lọc loại phiếu triệt tiêu nhau, `else ''`, BAKE-PARAM-MIX,
        //   `#region // Check` rỗng, ba `left join` chỉ hai cái nối theo đại lý — tất cả đã ghi ở #572, không lặp lại).
        //   Chỉ có **hai** khác biệt thật, cộng **một** điểm mới mà #572 chưa nêu:
        //
        // 🔴 **(1) HAI CỔNG ĐỌC `ser_payment` Ở HAI DB** — xác nhận lại #625, nay là **hàm thứ hai** cùng kết luận:
        //     dealer: `from **[@strDBName_CommonCenter].[dbo]**.ser_payment p`   (chỗ giữ chỗ này = **DB Main**, xem #619)
        //     `_WH` : `from **ser_payment** p`                                    (**cục bộ**)
        //   ⇒ Ở #625 tôi thấy đúng cặp này trên `SerSupplierDebitDetailGet`; nay `SerPaymentGet` **lặp lại y hệt**
        //     ⇒ với bảng `Ser_Payment`, phân kỳ theo cổng là **nhất quán qua hai hàm độc lập**, không phải ca lẻ.
        // 🔴 **(2) CHIẾN LƯỢC KHOÁ NGƯỢC NHAU**: bản dealer dùng `with(nolock)` cho **mọi** bảng; bản `_WH` dùng
        //   `--//[mylock]` cho **mọi** bảng. ⇒ **Ngược chiều #648** (ở cụm `Ser_Count_Customer*` thì bản `_ToHTC` dùng
        //   `mylock` còn hai bản kia dùng `nolock`). ⇒ Không suy được "cổng nào thì dùng khoá nào".
        //
        // 🔴 **(3) ĐIỂM MỚI #572 CHƯA NÊU — `case` SO CỘT CHUỖI VỚI HẰNG SỐ**:
        //     `case p.PaymentType when **1** then N'Khách hàng' when **2** then N'Bảo hiểm' else '' end`
        //   Hằng viết **không có nháy** (số), trong khi cột chứa **chuỗi**: `TConst.SerPaymentType.CusPayment = **"1"**`
        //   · `InsurancePayment = **"2"**` · `SupplierPayment = **"3"**` (`Const.Main.cs:379-384`).
        //   ⇒ SQL Server **ép kiểu ngầm varchar → int** (int có độ ưu tiên cao hơn) ⇒ chỉ chạy được **vì mọi giá trị
        //     hiện có đều là chuỗi số**. Một giá trị phi số trong cột là **lỗi conversion cả câu** — cùng họ lỗi
        //     **phụ thuộc dữ liệu** với #615 (`isnull(cột chuỗi, 0)`).
        //   ⚪ Và nhánh `else ''` là **NHÁNH CHẾT**: dòng `PaymentType = '3'` đã bị `and p.PaymentType in ('1','2')`
        //     loại từ trước ⇒ `else` **không bao giờ chạy**. Một guard chết được chứng minh bằng **điều kiện ở nơi khác**.
        // 📌 Lượt PARITY — vá endpoint `/api/payments/search` đã có, **không** tăng bộ đếm màn.

        // ===== 🔴🔴 #572 TRA PHIẾU THU THEO KỲ (`SerPaymentGet`, `Debit.cs:3628`) =====
        //
        // 🔴🔴 **HAI BỘ LỌC LOẠI PHIẾU CHỒNG NHAU VÀ LOẠI TRỪ NHAU**:
        //     `and p.PaymentType in ('1','2')`            ← **cứng trong SQL**
        //     `zzzzClauseWhere_strPaymentTypeConditionList` ← do **client** chọn
        //   ⇒ Client chọn loại **3 (nhà cung cấp)** thì hai điều kiện **triệt tiêu nhau** ⇒ **luôn rỗng**, không lỗi.
        //     Mà câu vẫn `left join ser_mst_supplier spp` và **chọn ba cột** `SupplierCode` / `SupplierName` /
        //     `SppPhone` ⇒ **ba cột không bao giờ có dữ liệu**. Giao diện có ô "nhà cung cấp" nhưng ô đó **chết**.
        //   ⚠️ Nhãn cũng khớp: `case p.PaymentType when 1 then N'Khách hàng' when 2 then N'Bảo hiểm' **else ''** end`
        //     — **không có nhánh cho loại 3**; nếu ai gỡ dòng lọc cứng thì nhãn ra **chuỗi rỗng**, không phải NULL,
        //     nên không cách nào phân biệt "chưa có nhãn" với "nhãn rỗng".
        // 🔴 **[BAKE-PARAM-MIX] — TRỘN CHUỖI DÁN VÀ THAM SỐ RUNTIME TRONG CÙNG MỘT CÂU**:
        //     dán chuỗi: `convert(datetime, '**@FromDate**', 20)` và `'**@ToDate**'` ← thay bằng `StringUtils.Replace`
        //     tham số:   `BuildClause("and", "p.DealerCode", …, **"@p"**, ref alParamsCoupleSql)` ← `@p0` runtime
        //   ⇒ Đúng cái bẫy đã ghi trong sổ: một câu **hai cơ chế**. Ngày do client gửi được **dán thẳng vào chuỗi
        //     trong dấu nháy** ⇒ chỉ cần một dấu nháy là **hỏng câm hoặc chèn SQL**.
        //   ⚠️ Thêm: chuỗi ngày **rỗng** ⇒ `convert(datetime, '', 20)` = **1900-01-01** ⇒ điều kiện luôn đúng ⇒
        //     **không lọc kỳ nào cả**, và **không** báo lỗi. Port bắt buộc phải có cả hai mốc.
        // 🔴 `BuildClauseConditionList("and", "p.PaymentType", strPaymentType, "|")` — biến thể này **không nhận**
        //   `ref alParamsCoupleSql` nên **nướng thẳng giá trị vào chuỗi SQL** ⇒ **bề mặt SQL injection** ngay trên
        //   đường ĐỌC (trước nay ghi nhận ở đường XOÁ).
        // 🔴 **`#region // Check` RỖNG** (trích theo luật #403): giữa `#region // Check` và `#endregion` **không có
        //   dòng nào**. Không chặn ngày rỗng, không chặn đại lý rỗng — cộng với gạch đầu dòng trên là **trả cả hệ**.
        // 🔴 **BA `left join`, CHỈ HAI CÁI NỐI THEO ĐẠI LÝ**:
        //     `left join ser_insurance ins on p.insno=ins.insno **and p.DealerCode = ins.DealerCode**`
        //     `left join ser_mst_supplier spp on p.SupplierID=spp.SupplierID **and p.DealerCode = spp.DealerCode**`
        //     `left join ser_customer cus on p.cusid=cus.cusid`   ← **thiếu vế đại lý**
        //   ⇒ Mã khách trùng nhau giữa hai đại lý là **nở dòng** (cùng dạng lỗi với `sys_user` ở #563).
        // ⚠️ `datediff(day, convert(datetime,…), p.paydate) >= 0` — **hàm bọc quanh cột** ⇒ không dùng được chỉ mục;
        //   với bảng phiếu thu toàn hệ thì đây là quét bảng. (Cách viết `>= / <` vừa nhanh vừa không mất ngày cuối.)
        // ⚠️ `select p.*` + `with(nolock)` trên **mọi** bảng ⇒ hợp đồng không xác định + đọc bẩn.
        // ⚠️ Đọc bằng `_dbDealer` nhưng `ser_payment` lấy từ `[CommonCenter]` — lại là **hai nguồn trong một câu** (#560).
        // #652: các cờ `whTwin*` bên dưới mô tả bản `SerPaymentGet_WH` — cùng nghiệp vụ, khác DB và khác chiến lược khoá.
        app.MapGet("/api/payments/search", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? paymentType) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new
                {
                    error = "fromDate và toDate bắt buộc.",
                    sourceWouldNotFilterAtAll = "nguon dan chuoi rong vao convert(datetime,'',20) = 1900-01-01 nen dieu kien luon dung",
                });
            var f = fromDate!.Value.Date;
            var toEx = toDate!.Value.Date.AddDays(1);   // nguồn dùng datediff(day,…)>=0 ⇒ trọn ngày cuối

            // Nguồn CỨNG in ('1','2') rồi CỘNG THÊM bộ lọc của client ⇒ loại 3 luôn rỗng.
            var HARD = new[] { "1", "2" };
            var picked = (paymentType ?? "").Split((char)124, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
            var effective = picked.Count == 0 ? HARD.ToList() : picked.Where(x => HARD.Contains(x)).ToList();
            var supplierTypeRequestedButImpossible = picked.Contains("3");

            var rows = new List<object>();
            if (effective.Contains("1"))
            {
                var qc = db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && x.PayDate >= f && x.PayDate < toEx);
                if (!string.IsNullOrWhiteSpace(dealerCode)) qc = qc.Where(x => x.DealerCode == dealerCode!.Trim());
                rows.AddRange((await qc.OrderByDescending(x => x.PayDate)
                    .Select(x => new { x.Id, x.PaymentNo, x.PaymentAmount, x.PayDate, x.DealerCode, x.Note,
                        x.PayPersonName, paymentType = "1", paymentTypeText = "Khách hàng",
                        partyCode = (string?)null, partyName = (string?)null })
                    .ToListAsync()).Cast<object>());
            }
            if (effective.Contains("2"))
            {
                var qi = db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PayDate >= f && x.PayDate < toEx);
                rows.AddRange((await qi.OrderByDescending(x => x.PayDate)
                    .Select(x => new { x.Id, x.PaymentNo, x.PaymentAmount, x.PayDate, dealerCode = (string?)null, x.Note,
                        payPersonName = (string?)null, paymentType = "2", paymentTypeText = "Bảo hiểm",
                        partyCode = (string?)null, partyName = (string?)null })
                    .ToListAsync()).Cast<object>());
            }

            return Results.Ok(new
            {
                count = rows.Count, rows,
                effectivePaymentTypes = effective,
                hardCodedTypeFilterInSource = "and p.PaymentType in (1,2) — CONG THEM bo loc cua client",
                supplierTypeRequestedButImpossible,
                supplierColumnsNeverPopulated = "left join ser_mst_supplier + ba cot SupplierCode/SupplierName/SppPhone khong bao gio co du lieu",
                labelHasNoBranchForType3 = "case ... else rong => khong phan biet duoc chua-co-nhan voi nhan-rong",
                bakeParamMixInSource = "@FromDate/@ToDate dan chuoi bang StringUtils.Replace trong khi p.DealerCode dung tham so @p runtime",
                emptyDateBecomes1900 = "convert(datetime, rong, 20) = 1900-01-01 => khong loc ky nao ca",
                conditionListBakesValues = "BuildClauseConditionList khong nhan ref alParamsCoupleSql => be mat SQL injection tren duong DOC",
                checkRegionIsEmptyInSource = true,
                customerJoinMissingDealerScope = "ser_insurance va ser_mst_supplier deu noi them DealerCode; ser_customer thi khong => no dong",
                // ===== #652 (ban kho SerPaymentGet_WH) =====
                whTwinReadsPaymentLocally = "ban dealer doc [CommonCenter].[dbo].ser_payment (= DB Main, xem #619) con ban _WH doc ser_payment CUC BO; o #625 toi thay dung cap nay tren SerSupplierDebitDetailGet, nay SerPaymentGet LAP LAI Y HET => voi bang Ser_Payment, phan ky theo cong la NHAT QUAN qua hai ham doc lap",
                whTwinLockStrategyIsOpposite = "ban dealer dung with(nolock) cho MOI bang; ban _WH dung --//[mylock] cho MOI bang => NGUOC CHIEU #648 (cum Ser_Count_Customer* thi _ToHTC dung mylock con hai ban kia dung nolock) => khong suy duoc cong nao thi dung khoa nao",
                caseComparesVarcharColumnToIntLiteral = "case p.PaymentType when 1 … when 2 … — hang viet KHONG co nhay (so) trong khi cot chua CHUOI (TConst.SerPaymentType = 1/2/3 dang chuoi, Const.Main.cs:379-384) => SQL Server ep kieu ngam varchar sang int, chi chay duoc VI moi gia tri hien co deu la chuoi so; mot gia tri phi so la loi conversion CA CAU (cung ho phu thuoc du lieu voi #615)",
                elseBranchIsDeadProvenByAnotherCondition = "nhanh else rong KHONG BAO GIO chay: dong PaymentType = 3 da bi and p.PaymentType in (1,2) loai tu truoc => guard chet duoc chung minh bang dieu kien o NOI KHAC",
                nonSargableDateFilter = "datediff(day, convert(...), p.paydate) >= 0 — ham boc quanh cot, khong dung chi muc",
                selectStarWithNolock = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #571 XOÁ PHIẾU THU (`SerPaymentDelete`, `Debit.cs:3261`) — **BA DB, MỘT DÒNG GÕ NHẦM** =====
        //
        // 🔴🔴 **NHÁNH XOÁ Ở DB ĐẠI LÝ GỌI NHẦM ĐỐI TƯỢNG DAL** — trích nguyên văn:
        //     `// Delete in Data Dealer`
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@PaymentID", strPaymentID, "@DealerCode", strDealerCode);`
        //     `}`
        //   Chú thích nói *"Delete in Data Dealer"* nhưng lệnh chạy trên **`_dbWH`** — cùng đối tượng vừa dùng ở
        //   dòng trên. ⇒ **DB đại lý KHÔNG BAO GIỜ bị xoá**; kho bị xoá **hai lần** (vô hại vì `delete` luỹ đẳng).
        //   Tệ hơn: giao dịch `_dbDealer` vẫn được **mở** và **commit** — commit một giao dịch **rỗng**, nên mọi dấu
        //   hiệu bên ngoài đều báo "đã xoá đủ ba nơi". Phiếu thu **ở lại DB đại lý vĩnh viễn**.
        //   📌 Đây là dạng lỗi mà build, test khói, và cả log đều **không** thấy — chỉ lộ khi đối soát số dư giữa
        //     ba DB. Cùng họ với #560 (mỗi hàm đọc một DB) nhưng nặng hơn: ở đây là **ghi**.
        // 🔴 **CHI TIẾT VÀ ĐẦU PHIẾU XOÁ TRÊN PHẠM VI KHÁC NHAU**: `ProcessDeletePaymentDetail` chỉ chạy
        //   `_dbMain.ExecQuery(delete from Ser_PaymentDetail …)` — **một DB**; còn đầu phiếu xoá ở **Main + WH**.
        //   ⇒ Ở kho, **đầu phiếu biến mất nhưng dòng chi tiết ở lại** ⇒ chi tiết **mồ côi**, không đường nào lần ra.
        // 🔴 **GUARD ĐỌC MỘT PHẠM VI, LỆNH GHI PHẠM VI KHÁC**: `CheckExistPayment` tra `Ser_Payment` **chỉ theo**
        //   `PaymentID`, **không** kiểm `DealerCode`; còn câu xoá lại có `and DealerCode = @DealerCode`.
        //   ⇒ Người dùng đại lý A truyền số phiếu của đại lý B: **guard đi qua** (phiếu có tồn tại), câu xoá khớp
        //     **0 dòng**, và hàm **không kiểm số dòng ảnh hưởng** ⇒ trả về **thành công** trong khi **không xoá gì**.
        //     Một cửa "xoá" báo OK mà không làm gì là mìn cho mọi quy trình đối soát phía sau.
        // ⚠️ `CheckExistPayment` dùng `GetTableContents(…, "top 1 *", strClauseOrderBy = **""**, …)` — `TOP` **không**
        //   `ORDER BY` (#415). Ở đây tra theo **khoá chính** nên chỉ có một dòng ⇒ **âm tính**, nhưng cùng hàm dùng
        //   lại cho tra theo cột không duy nhất thì sẽ lấy **dòng bất kỳ**.
        // ⚠️ `Convert.ToInt32(strPaymentID)` ở lời gọi `ProcessDeletePaymentDetail` — chuỗi không phải số ⇒
        //   **`FormatException` thô**, không phải mã lỗi nghiệp vụ (cùng họ với guard số tiền ở #570).
        // ⚠️ **Một biến hai vai**: `bNeedTransaction_Dealer` vừa là cờ *"có mở giao dịch không"* vừa là cờ nghiệp vụ
        //   *"hệ này có DB đại lý không"* (`if (bIsWSMain) bNeedTransaction_Dealer = false;`). Đổi ý nghĩa một vai là
        //   hỏng vai kia.
        // 📌 MiniHTC một DB ⇒ xoá đủ **đầu phiếu + chi tiết + cập nhật lại số đã thu**, và trả cờ mô tả những gì
        //   nguồn **không** làm được, để chỗ đối soát nhìn thấy.
        app.MapPost("/api/cusdebits/payments/{paymentNo}/delete", async (string paymentNo, AppDbContext db,
            ITenantContext t, string? dealerCode) =>
        {
            var no = paymentNo.Trim().ToUpperInvariant();
            // Nguồn: CheckExistPayment tra CHỈ theo PaymentID (không có DealerCode).
            var p = await db.CusDebitPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { paymentNo = no });

            // Nguồn: câu xoá LẠI có "and DealerCode = @DealerCode" ⇒ lệch phạm vi với guard.
            var scopeMismatch = !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(p.DealerCode ?? "", dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase);
            if (scopeMismatch)
                return Results.BadRequest(new
                {
                    error = "Phiếu thu không thuộc đại lý này.",
                    sourceWouldReturnSuccessWithoutDeleting = "nguon: guard tra theo PaymentID, cau xoa loc them DealerCode, khong kiem so dong anh huong",
                });

            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == p.CusDebitId);
            db.CusDebitPayments.Remove(p);
            await db.SaveChangesAsync();

            decimal remainPaid = 0m;
            if (h is not null)
            {
                remainPaid = await db.CusDebitPayments
                    .Where(x => x.OrgId == t.OrgId && x.CusDebitId == h.Id)
                    .SumAsync(x => (decimal?)x.PaymentAmount) ?? 0m;
                h.PaidAmount = remainPaid;
                h.Status = remainPaid >= h.DebitAmount ? "Paid" : "Open";
                await db.SaveChangesAsync();
            }

            return Results.Ok(new
            {
                deleted = no, debitNo = h?.DebitNo, paidAmount = remainPaid,
                balance = h is null ? (decimal?)null : h.DebitAmount - remainPaid, status = h?.Status,
                dealerDeleteUsesWrongDalInSource = "// Delete in Data Dealer nhung lenh chay tren _dbWH => DB dai ly KHONG BAO GIO bi xoa, kho bi xoa hai lan, giao dich _dbDealer commit RONG",
                detailDeletedOnMainOnlyInSource = "ProcessDeletePaymentDetail chi chay _dbMain trong khi dau phieu xoa ca Main+WH => chi tiet MO COI o kho",
                guardScopeNarrowerThanDeleteScope = "CheckExistPayment chi theo PaymentID; cau xoa them DealerCode",
                sourceDoesNotCheckAffectedRows = true,
                topWithoutOrderByInGuard = "GetTableContents(top 1 *, orderBy rong) — o day tra theo khoa chinh nen vo hai",
                parseIntThrowsRawException = "Convert.ToInt32(strPaymentID) truoc khi goi ProcessDeletePaymentDetail",
                oneFlagTwoRoles = "bNeedTransaction_Dealer vua la co giao dich vua la co nghiep vu \"he nay co DB dai ly khong\"",
                miniHtcSingleDbSoAllThreeWritesCollapse = true,
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #570 SỬA PHIẾU THU (`SerPaymentUpdate`, `Debit.cs:3089`) — **"RỖNG" ĐỔI NGHĨA GIỮA TẠO VÀ SỬA** =====
        // Đối chiếu cặp create/update (luật #404) — hai hàm **lệch nhau ở cả guard lẫn ý nghĩa của chuỗi rỗng**:
        //
        // 🔴🔴 **UPDATE KHÔNG CÓ GUARD TRƯỜNG BẮT BUỘC**: `SerPaymentCreate` gọi `checkPaymentFieldEmpty(...)`;
        //   `SerPaymentUpdate` chỉ gọi `CheckExistPayment(...)` — **kiểm phiếu có tồn tại, hết**.
        //   ⇒ Sửa một phiếu thu về **số tiền rỗng**, **ngày thu rỗng**, **đại lý rỗng** đều **lọt**. Cửa tạo khoá,
        //     cửa sửa mở toang — và cửa sửa ghi đè **chính bản ghi** mà cửa tạo đã kiểm.
        // 🔴 **"RỖNG" NGHĨA KHÁC NHAU** (đúng cảnh báo #404):
        //   · Create: `if (!IsEmpty(strCusID)) dt.Rows[0]["CusID"] = strCusID;` — rỗng ⇒ **không gán** (giữ mặc định).
        //   · Update: `… else dt_Payment.Rows[0]["CusID"] = **DBNull.Value**;` — rỗng ⇒ **XOÁ TRẮNG**.
        //     Áp cho **bốn** cột: `CusID` · `InsNo` · `SupplierID` · `PayPersonName`; và cả bốn đều được thêm vào
        //     `alColumnEffective` **sau** vòng gán, nên chúng **luôn** nằm trong danh sách cột ghi.
        //   ⇒ Client gửi thiếu một trường lúc **sửa** là **mất dữ liệu**, trong khi lúc **tạo** thì vô hại.
        // 🔴 **HAI ĐƯỜNG GHI, HAI ĐỊNH DẠNG NGÀY**: Update ghi `Convert.ToDateTime(strPayDate).ToString("yyyy-MM-dd HH:mm")`
        //   ⇒ **mất giây**; Create ghi thẳng chuỗi client gửi. Cùng một cột `PayDate`, hai độ chính xác.
        // ⚠️ Create lấy khoá mới bằng `select @@Identity` rồi `Convert.ToInt32` — `@@IDENTITY` **không giới hạn phạm vi**
        //   (trigger ở bảng khác sẽ trả nhầm khoá; đúng ra dùng `SCOPE_IDENTITY()`), và `Int32` trên khoá **bigint**.
        // ⚠️ Create ghi Main rồi **chép sang WH bằng câu SQL**; Update gọi `_dbMain.SaveData` **và** `_dbWH.SaveData`
        //   với cùng `alColumnEffective` — **hai cơ chế đồng bộ khác nhau** cho cùng một bảng.
        // 📌 MiniHTC một DB: endpoint dưới giữ **ngữ nghĩa xoá-trắng** của nguồn (đúng 1:1) nhưng **thêm** guard
        //   bắt buộc mà nguồn thiếu, và nói rõ bằng cờ `guardsAddedByPort`.
        app.MapPost("/api/cusdebits/payments/{paymentNo}/update", async (string paymentNo, CusDebitPaymentDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var no = paymentNo.Trim().ToUpperInvariant();
            var p = await db.CusDebitPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { paymentNo = no });   // nguồn: CheckExistPayment

            // Guard nguồn KHÔNG có ở nhánh sửa — port thêm vào (xem chú thích trên).
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Số tiền thu phải lớn hơn 0." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày thu tiền." });

            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == p.CusDebitId);
            if (h is null) return Results.NotFound(new { error = "Không thấy công nợ gốc của phiếu thu." });

            // Số dư còn lại KHÔNG tính phiếu đang sửa (nguồn không kiểm — port kiểm, nêu cờ).
            var otherPaid = await db.CusDebitPayments
                .Where(x => x.OrgId == t.OrgId && x.CusDebitId == h.Id && x.Id != p.Id)
                .SumAsync(x => (decimal?)x.PaymentAmount) ?? 0m;
            if (otherPaid + dto.PaymentAmount > h.DebitAmount)
                return Results.BadRequest(new { error = $"Tổng thu vượt số nợ ({h.DebitAmount})." });

            p.DealerCode = dto.DealerCode;
            p.PaymentAmount = dto.PaymentAmount;
            p.PayDate = dto.PayDate!.Value;
            p.Note = dto.Note;
            p.PayPersonIDCardNo = dto.PayPersonIDCardNo;
            // ĐÚNG NGUỒN: rỗng = XOÁ TRẮNG (khác hẳn nhánh tạo).
            p.PayPersonName = string.IsNullOrWhiteSpace(dto.PayPersonName) ? null : dto.PayPersonName;

            h.PaidAmount = otherPaid + dto.PaymentAmount;
            h.Status = h.PaidAmount >= h.DebitAmount ? "Paid" : "Open";
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                p.PaymentNo, p.PaymentAmount, p.PayDate, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.Note,
                debitNo = h.DebitNo, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status,
                // ===== #570 =====
                sourceUpdateHasNoFieldGuards = "SerPaymentUpdate chi goi CheckExistPayment; khong kiem DealerCode/PaymentAmount/PayDate",
                guardsAddedByPort = new[] { "DealerCode", "PaymentAmount > 0", "PayDate", "tong thu khong vuot no" },
                emptyMeansClearOnUpdateOnly = new[] { "CusID", "InsNo", "SupplierID", "PayPersonName" },
                emptyMeansSkipOnCreate = "nhanh tao: rong thi KHONG gan (giu mac dinh), khong xoa trang",
                payDateLosesSecondsInSource = "Update: ToString(yyyy-MM-dd HH:mm); Create ghi thang chuoi client gui",
                identityScopeIssueInSource = "Create: select @@Identity + Convert.ToInt32 tren khoa bigint (nen la SCOPE_IDENTITY)",
                twoDifferentWhSyncMechanisms = "Create chep sang WH bang cau SQL; Update goi _dbWH.SaveData",
            });
        }).RequireAuthorization();


        // ===== 🔴 #302 CHI TIẾT PHIẾU ĐỀ NGHỊ BẢO HÀNH — LUẬT ĐỌC của bản LIVE =====
        // ===== 🔴🔴 #618 BÁO CÁO SỬA CHỮA BẢO HÀNH `SerWarrantyRepairRpt_WH_New20230417` (`BizCarSv.WH.cs:297`) =====
        // DIFF với bản trần `SerWarrantyRepairRpt_WH` (`:27`). TRACE WS: `WSCarSv.asmx.cs:32955` gọi bản
        //   `_New20230417`; hai file WS cũ gọi bản trần ⇒ **bản trần chết**. Bản mới **viết lại toàn bộ** câu SQL,
        //   không phải sửa vặt — ba khác biệt có hệ quả:
        //
        // 🔴🔴 **`Mst_Dealer` VÀ `Sys_User` CHUYỂN SANG CROSS-DB `[CommonCenter]`**:
        //     bản trần: `SELECT * FROM **Mst_Dealer t**` · `FROM **sys_user t** with(nolock)`
        //     bản LIVE: `from **[@strDBName_CommonCenter].[dbo].Mst_Dealer t**` ·
        //               `from **[@strDBName_CommonCenter].[dbo].Sys_User t**`
        //   ⇒ **LẦN THỨ BA** gặp đúng kiểu chuyển này: #581 (bản tin theo VIN), #611 (`Sys_User` của danh sách đơn
        //     hàng), nay #618 (đại lý + người dùng của báo cáo bảo hành). ⇒ Đây là **một đợt di trú danh mục dùng**
        //     **chung sang DB trung tâm**, làm dần qua nhiều năm — mỗi hàm được chuyển vào một thời điểm khác nhau.
        //   ⚠️ Hệ quả: hai bản của **cùng một báo cáo** đọc danh mục từ **hai DB**; đại lý/người dùng chỉ có ở DB cục
        //     bộ mà chưa đồng bộ lên trung tâm sẽ **mất** ở bản mới (các join này là `where`-lọc, xem #611).
        // 🔴 **ĐỔI CHIẾN LƯỢC KHOÁ THEO CHIỀU NGƯỢC #574**: bản trần dùng `with(nolock)` **khắp nơi**; bản LIVE dùng
        //   `--//[mylock]` (chuẩn nhà). Ở #574 hai bản sinh đôi *cùng thời* lệch nhau; ở đây là **bản mới sửa về**
        //   **chuẩn** ⇒ cùng một hệ có cả hai chiều, **không suy được** "bản mới thì nolock" hay ngược lại.
        // 🔴 **ĐỔI TÊN BẢNG TẠM + THÊM MỘT BẢNG TẠM**: `#tbl_ser_ro` → `#tbl_Ser_RO` (khác **hoa/thường**) và bản mới
        //   thêm `#tbl_Ser_Warranty` (gom `Ser_ROWarrantyReport` **inner join** `#tbl_Ser_RO`).
        //   ⚠️ Tên bảng tạm phân biệt hoa/thường **tuỳ collation** của tempdb ⇒ một câu vá lẫn tên cũ là **lỗi câm**
        //     trên máy chủ collation CS. Ghi lại làm bẫy khi ai đó merge hai bản.
        // ⚪ Âm tính: `inner join #tbl_Ser_RO` ở bảng bảo hành là **đúng ý** (chỉ lấy BCBH của các lệnh đã lọc).
        //
        // TRACE TWIN: `Ser_ROWarrantyReport` có **BỐN** bản Get (`_GetOld` :12318 · bản trần :12605 ·
        //   `_New20230220` :12973 · `_New20230417` :13388). WS `WSCarSv.asmx.cs:19855` gọi **`_New20230417`**
        //   ⇒ ba bản kia CHẾT.
        //
        // 🔴 BẢN LIVE ĐÃ ĐỔI LUẬT ĐỌC — điểm dễ port sai nhất ở màn này:
        //   Bản `_New20230220` (CHẾT) đọc thông tin xe qua `isnull(td.X, car.X)` — bản chụp của PHIẾU, dự phòng
        //   là XE. Bản LIVE **bỏ hết chuỗi isnull đó** và lấy thẳng `ro.FrameNo` / `ro.PlateNo` / `ro.BatteryNo` /
        //   `ro.SerialNo` / `ro.WarrantyRegistrationDate` / `ro.WarrantyExpiresDate` — tức **lấy BẢN CHỤP CỦA LỆNH
        //   SỬA CHỮA**, không phải của phiếu, cũng không phải của master xe.
        //   ⇒ Đi theo bản chụp của phiếu (như sweep gợi ý) là port đúng bản CHẾT. Nguồn sự thật = `ro`.
        //   Cột duy nhất còn lấy từ master xe: `car.CusConfirmedWarrantyDate`.
        //
        // ⚠️ `WarrantyRegistrationDate` nguồn `convert(nvarchar, …, 23)` ⇒ trả **CHUỖI yyyy-MM-dd**, trong khi
        //   `WarrantyExpiresDate` để nguyên datetime. Bất đối xứng có thật, giữ đúng.
        //
        // ⚠️ QUYẾT ĐỊNH NGHIỆP VỤ CÓ GHI LÝ DO (nên BẮT CHƯỚC, theo lệ #275): nguồn **cố ý bỏ** điều kiện
        //   `and td.cusID = car.CusID` kèm chú thích *"2022-05-23. Confirm vs Ms.Đông KH ko bắt buộc phải giống
        //   nhau"* ⇒ khách trên phiếu bảo hành **KHÔNG bắt buộc** là chủ xe. Ghép xe **CHỈ theo `CarID`**.
        // ===== 🔴 #369 GUARD DUYỆT BCBH theo "lần thay PHỤ TÙNG CHÍNH gần nhất" =====
        // Nguồn: `BizCarSv.WarrantyReport.cs` — `ROWarrantyReport_Approve_Check_CreatedDate_OtherROActualDeliveryDate`
        //   (7120) và biến thể `…DeliveryDate2` (7276). Bản ở 7015 là **khối comment ⇒ luật ĐÃ CHẾT** (lệ #305).
        //
        // 🔴 HAI BIẾN THỂ ĐỀU LIVE, và điều kiện **NGƯỢC CHIỀU NHAU** — chọn theo loại BCBH:
        //   • `XM`/`W` (5839) và `SB`/`W` (6019) → bản **2**: từ chối khi phụ tùng chính được thay
        //     **TRONG VÒNG 6 tháng** VÀ xe mới chạy **DƯỚI 10.000 km**. Ý nghĩa: lần thay trước còn
        //     trong hạn bảo hành của chính nó, không cho khai lại.
        //   • `PT`/`S` (6065) → bản **1**: từ chối khi phụ tùng chính được thay **QUÁ 6 tháng** hoặc xe đã
        //     chạy **TRÊN 10.000 km**. Ý nghĩa: bảo hành PHỤ TÙNG chỉ còn hiệu lực trong hạn đó.
        //   ⇒ Đây **không phải mâu thuẫn**: hai chế độ bảo hành khác nhau trên cùng một mốc 6 tháng /
        //     10.000 km. **Port chung một luật cho cả hai là sai đúng một nửa số hồ sơ.**
        //
        // 🔴 NHÁNH CHẾT trong bản 2 (giữ 1:1 nhưng phải biết): nguồn viết
        //   `if (kmDiff < 10000 && trong6Thang) { if (trong6Thang) {…throw…} if (kmDiff < 10000) {…throw…} }`
        //   ⇒ `if` trong cùng LUÔN đúng nên luôn ném trước; lỗi *"Xe chạy chưa được 10.000 KM…"* của nhánh
        //     thứ hai **KHÔNG BAO GIỜ hiện ra được**. Người dùng chỉ thấy lý do 6 tháng.
        //
        // ⚠️ Truy vấn tìm RO gần nhất chạy trên **DB Main** và **KHÔNG lọc đại lý** — cố ý: *"Check theo VIN
        //   không phân biệt đại lý"*. Lọc thêm đại lý sẽ bỏ sót lần thay ở đại lý khác.
        // ⚠️ Nó là `select top 1 … order by sr.ActualDeliveryDate desc` — **có** `order by`, nên KHÔNG thuộc
        //   nhóm "top 1 không tất định"; cột `order` nằm trong danh sách select, chỉ không đứng đầu.
        // 📌 Đối chiếu 2 máy: md5 CẢ FILE **khác nhau** (laptop `ba1fb715` / 150 `19b741ca`) nhưng md5 **vùng
        //   7120-7440** giống hệt (`42a367f1`) ⇒ khác biệt nằm ngoài guard, port an toàn.
        // ===== 🔴🔴🔴 #776 BA BẢN `Ser_ROWarrantyReport_Update*` — BẢN MỚI NHẤT LẠI LÀ BẢN CHẾT =====
        // `BizCarSv.WarrantyReport.cs`: `_Update` `:3908-4173` md5 `3e19693a` (243 dòng, `Raise` = **0**) ·
        // `_Update_V2` `:4174-4615` md5 `b2b65bbc` (405 dòng, `Raise` = 7) ·
        // `_Update_V2_**New20230220**` `:4616-5101` md5 `1088d8d3` (**447 dòng**, `Raise` = 6).
        // WS gọi **`_Update`** và **`_Update_V2`** — **KHÔNG gọi** bản `_New20230220`.
        //
        // 🔴🔴🔴 **BẢN CÓ HẬU TỐ NGÀY MỚI NHẤT (2023-02-20) KHÔNG ĐƯỢC AI GỌI ⇒ CHẾT**
        //   Đây là **chiều ngược** của bài học ở #372 (ở đó `HTCMobileTVO_GetServiceReminders_**20210603**` mới là bản SỐNG
        //   còn bản trần đã chết). ⇒ **Hậu tố ngày KHÔNG cho biết bản nào sống** — chỉ `_biz.<tên>(` trong WS mới cho biết.
        //   Đã gặp cả hai chiều nên từ nay phải coi hậu tố ngày là **thông tin trung tính**.
        // 🔴🔴 **VÀ BẢN CHẾT KHAI TÊN CỦA BẢN SỐNG**: `strFunctionName = "Ser_ROWarrantyReport_Update_**V2**"` —
        //   **trùng y hệt** bản `_V2` đang chạy. ⇒ Nếu mai này ai repoint WS sang bản mới, **log không hề thay đổi**
        //   ⇒ không có cách nào biết hệ đang chạy bản nào. Cùng họ nhãn-log-nói-dối ở #741/#744/#755/#770/#775.
        //
        // 🕓🕓 **BẢN CHẾT ĐỊNH MỞ 13 TRƯỜNG MÀ HIỆN KHÔNG ĐƯỜNG NÀO GHI ĐƯỢC**
        //   DIFF `_V2` → `_V2_New20230220` cho thấy bản mới thêm **13 tham số**, chia hai nhóm có chú thích sẵn:
        //     `// // Khách Hàng` : `strCusMobile` · `strCusTaxCode`
        //     `// // Xe`         : `strModelID` · `strPlateNo` · `strFrameNo` · `strEngineNo` · `strColorCode` ·
        //                          `strTradeMarkCode` · `strBatteryNo` · `strSerialNo` ·
        //                          `strWarrantyRegistrationDate` · `strWarrantyExpiresDate` · `strWarrantyKM`
        //   ⇒ Ý định rõ ràng: cho phép **sửa thông tin xe và khách ngay trên báo cáo bảo hành**. Tính năng đã viết xong
        //     từ **2023-02-20** và **chưa bao giờ được bật** — chỉ thiếu đúng một dòng repoint ở tầng WS.
        //   ⇒ Ghi thành **nợ có điều kiện kích hoạt** (cùng loại với #757: hai khối `Table1` chờ hoán đổi).
        //
        // 🔴🔴 **BẢN `_Update` (KHÔNG V2) VẪN LIVE VÀ VẪN `Raise` = 0** — lặp lại đúng khuôn #774 (`_Create`) và #775
        //   (`_ItemStatus_Update`). Ba cặp liên tiếp trong **cùng một file**, cùng một hình dạng:
        //     bản trần **không guard** + bản `_V2`/`_20220218` **có guard**, và **cả hai đều nhận lời gọi**.
        //   📌 Ba lần ⇒ theo luật "lần thứ ba thì đi tìm một hàm làm ĐÚNG": trong `WarrantyReport.cs`, hàm làm đúng là
        //     **bản `_V2` của chính từng cặp** — tức bản vá đã tồn tại đủ ba lần, **nhưng chưa lần nào tắt đường cũ**.
        //     Vậy vấn đề của cụm bảo hành không phải "thiếu guard" mà là **không có ai đóng cửa sau**.
        // 📌 Mini: `PUT /api/warrantyclaims/{id}` port theo bản `_V2` (đường đang sống, có guard) và **mở sẵn 13 trường**
        //   của bản `_New20230220` — đánh dấu rõ là **vượt trước nguồn có chủ ý**, kèm cờ giải thích.
        // ===== ⚪⚪⚪ #777 `Ser_ROWarrantyReport_Delete_New20191121` — HÀM XOÁ LÀM ĐÚNG TOÀN DIỆN =====
        // `BizCarSv.WarrantyReport.cs:12062-12317` md5 `387720ce` (233 dòng active). `Raise` = **3**, `this.Check*` = **1**.
        //
        // ⚪⚪⚪ **PHẢN VÍ DỤ DỨT ĐIỂM CHO #754 VÀ #772: "XOÁ TRƯỚC — KIỂM SAU" LÀ LỖI, KHÔNG PHẢI KHUÔN CỦA TẦNG**
        //   Thứ tự thật trong hàm này: `this.CheckExistROWarrantyReport(...)` (**dòng 48**) → ba `throw` (dòng 56/66/74)
        //   → **rồi mới** năm câu `delete` (dòng 123-151) → ba `ExecQuery` trên `_dbMain`/`_dbWH`/`_dbDealer` (170/175/182).
        //   ⇒ **Guard chạy TRƯỚC mọi thao tác ghi.** Cùng tầng, cùng file họ hàng, cùng kiểu "xoá bản ghi có ràng buộc
        //     nghiệp vụ" — mà `Ser_ReceptionF_DeleteX` (#772) và `SP_SharePartUpdate` (#754) lại **xoá xong mới hỏi**.
        //   ⇒ Áp luật "đi tìm một hàm làm ĐÚNG": **tìm được**, và nó nằm ngay trong cùng hệ ⇒ hai hàm kia là **LỖI**.
        //
        // ⚪⚪ **GUARD TRẠNG THÁI ĐẦY ĐỦ — VÀ TÔI SUÝT BÁO THIẾU**
        //   Đọc lướt danh sách mã lỗi (`…_NotDelete_**Sent**`, `…_NotDelete_**Accept**`) thì tưởng chỉ chặn hai trạng thái,
        //   và `CONF` (*"Chờ duyệt // Đã gửi HMC, chờ HMC duyệt"* — bảng hằng ở #775) **bị bỏ lọt**. Đọc điều kiện thật:
        //     `if (strStatus.Equals(…Status.**Sent**) || strStatus.Equals(…Status.**Confirmed**)) throw …_NotDelete_Sent;`
        //     `if (strStatus.Equals(…Status.**Accepted**)) throw …_NotDelete_Accept;`
        //   ⇒ **CÓ** chặn `CONF`. Ba trạng thái bị chặn: `SENT` · `CONF` · `ACCE`. Hai trạng thái cho xoá: `REJ` (bị HMC
        //     từ chối — xoá để làm lại) và `REVERT` ⇒ **hợp lý về nghiệp vụ**.
        //   🔴 Điểm thật còn lại: **một mã lỗi gánh hai trạng thái** — `…_NotDelete_**Sent**` ném cho cả `CONF` ⇒ người dùng
        //     ở trạng thái "đã gửi HMC chờ duyệt" nhận thông báo nói là "đã gửi" ⇒ nhãn **hẹp hơn** điều kiện (nhẹ hơn
        //     #741/#755 nhưng cùng họ).
        //
        // 🔴 **`strFunctionName = "Ser_ROWarrantyReport_Delete"` — RỤNG HẬU TỐ `_New20191121`** (họ #772). Nhẹ: grep cho thấy
        //   **không có** hàm nào tên trần như vậy trong `TERP.BizCarSv` ⇒ log **mờ** chứ không lẫn (khác #775 — ở đó tên
        //   trùng một hàm có thật).
        // ⚪ **XOÁ ĐỦ NĂM BẢNG, TRÊN CẢ BA CSDL**: `Ser_ROWarrantyReportTransaction` · `…ServiceItems` · `…PartItems` ·
        //   `Ser_ROAttachment` (alias `swa`) · `Ser_ROWarrantyReport` — cùng một chuỗi SQL chạy lần lượt trên `_dbMain`,
        //   `_dbWH`, `_dbDealer` ⇒ không sót bảng con, không lệch CSDL. Khuôn sạch nhất của cụm bảo hành.
        // 📌 Mini: `DELETE /api/warrantyclaims/{id}` giữ **đúng thứ tự guard-trước-xoá-sau** và xoá đủ các bảng con.
        // ===== 🔴🔴🔴 #780 `Ser_ROWarrantyReport_HTCConfirm` vs `_HTCReject` — CẶP DUYỆT/TỪ CHỐI LỆCH PHẠM VI =====
        // `WarrantyReport.cs:8905-9148` md5 `d289dc02` (221 dòng) · `:11822-12061` md5 `d9e1d44f` (218 dòng).
        // Cả hai: `Raise` = 1, `this.Check*` = 1 (`CheckExistROWarrantyReport(… //Nghiệp vụ HTC)`), ghi trên **ba** CSDL.
        //
        // 🔴🔴🔴 **PHẠM VI TRẠNG THÁI ĐẦU VÀO LỆCH NHAU — VÀ LỆCH THEO CHIỀU KHÔNG QUAY LẠI ĐƯỢC** (luật #404)
        //   `_HTCConfirm`: `if (!StringEqual(strWarrantyStatus, Status.**Sent**)) throw …_HTCConfirm_InvalidWarrantyStatus;`
        //     ⇒ **chỉ** duyệt được khi đang `SENT`.
        //   `_HTCReject` : `if (!strStatus.Equals(Status.**Sent**) && !strStatus.Equals(Status.**Confirmed**)) throw …;`
        //     ⇒ từ chối được khi `SENT` **hoặc** `CONF`.
        //   ⇒ Ghép lại thành sơ đồ chuyển trạng thái:
        //       `SENT → CONF` (duyệt)  ·  `SENT → REJ` (từ chối)  ·  `CONF → REJ` (**huỷ duyệt** — cố ý cho phép)
        //     nhưng **`REJ → CONF` KHÔNG có**: `_HTCConfirm` không nhận `REJ`.
        //   ⇒ **Sau khi HTC từ chối, hai hàm này không cho quay lại.** Nếu từ chối nhầm thì phải đi đường khác
        //     (hoặc sửa tay CSDL) — và trong phạm vi cặp hàm này thì **không có đường nào**.
        //   📌 Đây là kiểu lệch phạm vi **có chủ ý một nửa**: mở thêm `CONF` cho nhánh từ chối là quyết định rõ ràng,
        //     nhưng chiều ngược lại thì không ai mở ⇒ cần đọc **cả cặp** mới thấy, đọc riêng từng hàm thì cả hai đều "hợp lý".
        //
        // ⚪⚪ **KIỂM TRA ÂM TÍNH — HAI LỐI VIẾT SO SÁNH LÀ TƯƠNG ĐƯƠNG**
        //   `_HTCConfirm` dùng `StringUtils.StringEqual(a, b)`, `_HTCReject` dùng `strStatus.Equals(...)` ⇒ thoạt nghĩ
        //   một bên phân biệt hoa/thường một bên không ⇒ dữ liệu lưu `'sent'` thường sẽ lệch nhau.
        //   Mở thân (`CommonUtils/CommonUtils.cs:372`): `StringEqual(obj1, obj2)` = `string.Equals(Convert.ToString(obj1),
        //   Convert.ToString(obj2))` ⇒ **cũng phân biệt hoa/thường**, chỉ khác ở chỗ an toàn với `DBNull`.
        //   ⇒ **Tương đương**. (Bản có `bIgnoreCase` là overload khác, không được dùng ở đây.) Không phải bug.
        //
        // 🔴🔴 **CẢ HAI ĐỀU KHÔNG CẬP NHẬT TRẠNG THÁI HẠNG MỤC CON**
        //   Trong cả hai hàm, khối cập nhật `Ser_ROWarrantyReportServiceItems` **bị comment trọn**:
        //     `-- set WarrantyStatus = N'CONF'` / `-- update Ser_ROWarrantyReportServiceItems`   (bản Confirm)
        //     `--set WarrantyStatus = N'REJ'`  / `--update Ser_ROWarrantyReportServiceItems`     (bản Reject)
        //   ⇒ Duyệt/từ chối **chỉ đổi trạng thái ở BÁO CÁO**, các **hạng mục dịch vụ vẫn giữ trạng thái cũ**.
        //   ⚪ Hai bản comment **giống nhau** ⇒ theo lập luận đối xứng (#749) là **chủ ý**, không phải bỏ sót một phía.
        //     Nhưng nó giải thích một điều quan trọng: **trạng thái hạng mục và trạng thái báo cáo có thể lệch nhau**,
        //     nên mọi báo cáo đọc theo `WarrantyStatus` của **hạng mục** sẽ không khớp với trạng thái báo cáo.
        // 🔴 Ghi chú `// Update in **DatA** WH` / `// Update in **DatA** Dealer` ở bản Confirm (bản Reject viết `Data`)
        //   — chép tay, giữ nguyên văn.
        // 📌 Mini: hai endpoint dưới đây giữ **đúng phạm vi trạng thái của từng nhánh** và **nói rõ** rằng `REJ` là ngõ cụt.
        app.MapPost("/api/warrantyclaims/{id:long}/htc-confirm", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null) return Results.NotFound(new { id });
            var st = (claim.WarrantyStatus ?? "").Trim();
            // #1210 SUA BUG THAT: endpoint nay truoc day GHI ma nguon tho ("CONF") trong khi CA HE THONG (GET
            // /api/warrantyclaims, /action, moi dashboard/filter WarrantyClaim) dung MOT tu vung tieng Anh duy
            // nhat ("Pending"/"Sent"/"Confirmed"/"Accepted"/"Rejected"/"Reverted" - xem
            // /api/warrantyclaims/statusnames: "Cung SAU trang thai"). Ghi "CONF" khien claim TRO NEN VO HINH
            // voi /action (rule.from chi nhan "Confirmed"), voi GET listing (dem theo "Confirmed"), va voi guard
            // xoa (#1209) - mot claim di qua duong nay khong bao gio "approve" hay "delete-block" dung duoc nua.
            var stUp = st.ToUpperInvariant();
            if (st != "Sent" && stUp != "SENT")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCConfirm_InvalidWarrantyStatus",
                    currentStatus = st, allowed = new[] { "Sent" },
                    rejectedIsDeadEnd = st is "Rejected" || stUp == "REJ" ? "Da bi tu choi: cap ham nguon KHONG co duong dua REJ ve CONF" : null,
                });
            claim.WarrantyStatus = "Confirmed"; claim.UpdatedAt = DateTime.Now;
            // #1144: Ser_ROWarrantyReport_HTCConfirm ghi LogLUDateTime/LogLUBy trong CUNG alColumnEffective voi WarrantyStatus.
            claim.LogLUDateTime = DateTime.Now; claim.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id, status = claim.WarrantyStatus,
                sourceConfirmOnlyFromSent = "nguon: if (!StringEqual(WarrantyStatus, Sent)) throw => CHI duyet duoc tu SENT",
                sourceRejectAlsoAcceptsConfirmed = "nhanh tu choi nhan CA SENT lan CONF => CONF -> REJ duoc (huy duyet) nhung REJ -> CONF KHONG => sau khi tu choi la NGO CUT trong pham vi cap ham nay",
                sourceDoesNotUpdateServiceItems = "khoi update Ser_ROWarrantyReportServiceItems bi comment tron o CA HAI ham => trang thai HANG MUC giu nguyen, co the lech voi trang thai BAO CAO",
                stringEqualIsCaseSensitive = "AM TINH: StringUtils.StringEqual = string.Equals(Convert.ToString(...)) => CUNG phan biet hoa/thuong nhu .Equals; hai loi viet TUONG DUONG",
            });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id:long}/htc-reject", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null) return Results.NotFound(new { id });
            var st = (claim.WarrantyStatus ?? "").Trim();
            var stUp = st.ToUpperInvariant();
            // Nguồn nhận CẢ SENT lẫn CONF — rộng hơn nhánh duyệt đúng một trạng thái.
            // #1210: cùng sửa như htc-confirm — so/ghi theo tu vung tieng Anh duy nhat cua he thong.
            if (st is not ("Sent" or "Confirmed") && stUp is not ("SENT" or "CONF"))
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_HTCReject_InvalidWarrantyStatus",
                    currentStatus = st, allowed = new[] { "Sent", "Confirmed" },
                });
            claim.WarrantyStatus = "Rejected"; claim.UpdatedAt = DateTime.Now;
            // #1144: Ser_ROWarrantyReport_HTCReject ghi LogLUDateTime/LogLUBy trong CUNG alColumnEffective voi WarrantyStatus.
            claim.LogLUDateTime = DateTime.Now; claim.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                id, status = claim.WarrantyStatus,
                rejectIsOneWay = "Cap ham nguon khong co duong dua REJ ve CONF: _HTCConfirm chi nhan SENT",
                sourceDoesNotUpdateServiceItems = "khoi update Ser_ROWarrantyReportServiceItems bi comment tron (--set WarrantyStatus = N'REJ')",
            });
        }).RequireAuthorization();

        // merge: gỡ route trùng: app.MapDelete("/api/warrantyclaims/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        app.MapPut("/api/warrantyclaims/{id:long}", async (long id, WarrantyClaimPutDto dto, AppDbContext db, ITenantContext t) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null) return Results.NotFound(new { id });
            // Guard trạng thái: giống #775 — bản có guard chỉ cho sửa ở PEND / REVERT.
            var st = (claim.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            if (st != "PEND" && st != "REVERT")
                return Results.BadRequest(new { error = "WarrantyStatus không cho phép sửa.", currentStatus = st, allowed = new[] { "PEND", "REVERT" } });
            if (dto.CusName != null) claim.CusName = dto.CusName;
            if (dto.CusAddress != null) claim.CusAddress = dto.CusAddress;
            if (dto.CusTel != null) claim.CusTel = dto.CusTel;
            if (dto.Description != null) claim.Description = dto.Description;
            if (dto.HtcNote != null) claim.HtcNote = dto.HtcNote;
            // 🕓 13 trường dưới đây chỉ có ở bản `_V2_New20230220` — bản CHẾT. Mini mở sẵn, CÓ CHỦ Ý.
            var openedAhead = 0;
            if (dto.PlateNo != null) { claim.PlateNo = dto.PlateNo; openedAhead++; }
            if (dto.Vin != null) { claim.Vin = dto.Vin; openedAhead++; }
            if (dto.ModelID != null) { claim.ModelID = dto.ModelID; openedAhead++; }
            if (dto.BatteryNo != null) { claim.BatteryNo = dto.BatteryNo; openedAhead++; }
            if (dto.SerialNo != null) { claim.SerialNo = dto.SerialNo; openedAhead++; }
            if (dto.WarrantyRegistrationDate.HasValue) { claim.WarrantyRegistrationDate = dto.WarrantyRegistrationDate; openedAhead++; }
            if (dto.WarrantyExpiresDate.HasValue) { claim.WarrantyExpiresDate = dto.WarrantyExpiresDate; openedAhead++; }
            if (dto.WarrantyKM.HasValue) { claim.WarrantyKM = dto.WarrantyKM; openedAhead++; }
            claim.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                claim.Id, claim.ROWNo, claim.WarrantyStatus, fieldsFromDeadVersionUsed = openedAhead,
                sourceNewestVersionIsDead = "WS goi _Update va _Update_V2 nhung KHONG goi _Update_V2_New20230220 (ban moi nhat, 447 dong) => hau to ngay KHONG cho biet ban nao song; #372 la chieu nguoc lai",
                deadVersionLogsLiveVersionName = "ban chet khai strFunctionName = Ser_ROWarrantyReport_Update_V2 — trung ten ban dang chay => repoint WS xong thi log KHONG doi, khong biet dang chay ban nao",
                deadVersionOpens13Fields = "ban chet them 13 tham so co chu thich san: // Khach Hang (CusMobile, CusTaxCode) va // Xe (ModelID, PlateNo, FrameNo, EngineNo, ColorCode, TradeMarkCode, BatteryNo, SerialNo, WarrantyRegistrationDate, WarrantyExpiresDate, WarrantyKM) => tinh nang viet xong tu 2023-02-20, chua bao gio duoc bat",
                thirdLegacyPathWithoutGuard = "ban _Update (khong V2) van LIVE va van Raise=0 — lan thu BA trong cung file sau #774 (_Create) va #775 (_ItemStatus_Update): ban va da co du ba lan nhung CHUA LAN NAO tat duong cu",
                miniOpensAhead = "Mini mo san cac truong cua ban chet — VUOT TRUOC nguon CO CHU Y, dem trong fieldsFromDeadVersionUsed",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyclaims/{id:long}/approve-check", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });

            var violations = new List<object>();
            void Deny(string code, string desc, object? ctx = null) => violations.Add(new { code, desc, ctx });

            if (string.IsNullOrWhiteSpace(c.Km)) Deny("InvalidKM", "Số Km của BCBH trống!");
            // `ROWarrantyReport_Approve_Check` (BizCarSv.WarrantyReport.cs:3979): VIN của BCBH rỗng ⇒ `DMSSer_ROWarrantyReport_Approve_Check_InvalidVIN`
            // (nguồn chặn ngay đầu hàm, trước khi rẽ nhánh theo ROWTypeCode/ROWTypeDtlCode). Mini gom vi phạm thay vì ném ngay.
            if (string.IsNullOrWhiteSpace(c.Vin)) Deny("InvalidVIN", "VIN của BCBH trống!");

            // Cây quyết định của nguồn (WARRANTY_APPROVE_CHECK_TREE.md): kiểm con theo (ROWTypeCode, ROWTypeDtlCode). Mini gom vi phạm thay vì ném ngay.
            var tc = c.ROWTypeCode; var dc = c.ROWTypeDtlCode;
            // FinishedDate (WarrantyReport.cs:4833) — nhánh XM|SB × A|B|P|W và PT × S: BCBH phải có ngày sửa xong; ngày gửi BCBH không quá 7 ngày sau ngày sửa xong.
            if ((tc is "XM" or "SB" && dc is "A" or "B" or "P" or "W") || (tc == "PT" && dc == "S"))
            {
                if (c.FinishedDate is null) Deny("InvalidRO_FinishedDate", "BCBH chưa có ngày sửa xong!");
                else if (c.FinishedDate.Value.Date.AddDays(7) < c.CreatedAt.Date) Deny("InvalidRO_FinishedDate", "Ngày gửi BCBH-Ngày sửa xong <=7!");
            }
            // CVC (WarrantyReport.cs:4963) — mọi nhánh trừ TC: BCBH phải có ĐÚNG 1 công việc chính (ROWSerType = CVC) và công việc đó thuộc danh mục bảo hành.
            if (tc is "XM" or "SB" or "PT" or "BT")
            {
                var cvcItems = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                if (cvcItems.Count == 0) Deny("InvalidCVC", "BCBH chưa có công việc chính!");
                else if (cvcItems.Count > 1) Deny("InvalidCVC", "BCBH có nhiều hơn công việc chính!");
                else
                {
                    var cvcCode = cvcItems[0].SerCode;
                    var master = await db.ServiceItemMsts.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.SerCode == cvcCode && (m.DealerCode == c.DealerCode || m.DealerCode == null));
                    if (master is null || master.FlagWarranty != "1") Deny("InvalidCVC", $"{cvcCode} không thuộc Mst công việc bảo hành!", new { serCode = cvcCode });
                }
            }
            // Bulletin (WarrantyReport.cs:6151) — BT × C: công việc chính (CVC) phải thuộc một bản tin kỹ thuật ĐANG HOẠT ĐỘNG có VIN của xe ở trạng thái P,
            // bản tin liệt kê đúng mã công việc đó (Btl_BulletinDtl.SerCode) và chưa hết hạn. Đếm dòng join như nguồn: 0 ⇒ InvalidCVC, >1 ⇒ InvalidCVC.
            if (tc == "BT" && dc == "C")
            {
                var btItems = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC" && x.BulletinID != null).AsNoTracking().ToListAsync();
                var btRows = new List<(Bulletin Bul, bool SerInBulletin)>();
                foreach (var it in btItems)
                {
                    var bul = await db.Bulletins.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.Id == it.BulletinID && b.FlagActive == "1");
                    if (bul is null) continue;
                    if (!await db.BulletinVins.AnyAsync(v => v.OrgId == t.OrgId && v.BulletinNo == bul.BulletinNo && v.VinNo == c.Vin && v.Status == "P")) continue;
                    var dtlHits = await db.BulletinDtls.CountAsync(d => d.OrgId == t.OrgId && d.BulletinNo == bul.BulletinNo && d.SerCode == it.SerCode);
                    if (dtlHits == 0) btRows.Add((bul, false));
                    else for (var k = 0; k < dtlHits; k++) btRows.Add((bul, true));
                }
                if (btRows.Count == 0) Deny("InvalidCVC", "BCBH chưa có công việc chính hoặc chưa có công việc chính theo bản tin kỹ thuật!");
                else if (btRows.Count > 1) Deny("InvalidCVC", "BCBH chỉ có 1 công việc chính!");
                else
                {
                    if (!btRows[0].SerInBulletin) Deny("InvalidCVC", "Công việc chính không có trong bản tin kỹ thuật!");
                    if (btRows[0].Bul.DateExpired is { } exp && exp.Date < DateTime.Today) Deny("InvalidBulletin", "Số bản tin kỹ thuật hết hạn!");
                }
            }
            // SerialNo (WarrantyReport.cs:4699) — XM|SB × A: BCBH phải có số seri. BatteryNo (:4721) — XM|SB × B: phải có mã ắc quy.
            if ((tc is "XM" or "SB") && dc == "A" && string.IsNullOrEmpty(c.SerialNo)) Deny("InvalidSerialNo", "BCBH chưa có số seri!");
            if ((tc is "XM" or "SB") && dc == "B" && string.IsNullOrEmpty(c.BatteryNo)) Deny("InvalidBatteryNo", "BCBH chưa có mã ắc quy!");
            // WarrantyExpiresDateAndWarrantyKM (:6490) — SB × A|P|W: ngày sửa xong <= ngày hết hạn BH của xe và Km BCBH <= Km giới hạn BH của xe (xe tra theo CarID của BCBH).
            if (tc == "SB" && dc is "A" or "P" or "W")
            {
                var carW = string.IsNullOrEmpty(c.CarID) ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == c.CarID);
                if (carW is null) Deny("InvalidCarID", "Không tìm thấy thông tin xe của BCBH!");
                else if (carW.WarrantyExpiresDate is null) Deny("InvalidCarID", "Không tìm thấy ngày hết hạn bảo hành của xe!");
                else if (carW.WarrantyKM is null) Deny("InvalidCarID", "Không tìm thấy Km giới hạn BH của xe!");
                else
                {
                    if (c.FinishedDate is { } fin && fin.Date > carW.WarrantyExpiresDate.Value.Date)
                        Deny("InvalidFinishedDate", "Ngày sửa xong > Ngày hết hạn bảo hành của xe tạo BCBH!");
                    if (decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmW) && kmW > carW.WarrantyKM.Value)
                        Deny("InvalidKM", "Số Km của BCBH > Số KM giới hạn bảo hành của xe tạo BCBH!");
                }
            }
            // ServiceROTypeBDD (WarrantyReport.cs:6066) — SB × W: số RO đã hoàn thành (FNS) khác RO của BCBH, cùng VIN (không phân biệt đại lý), có công việc bảo dưỡng định kỳ
            // (ROType = BDD) phải >= số lần bảo dưỡng yêu cầu theo Km (max Maintances của Ser_MST_ROMaintanceSetting với Km <= Km BCBH).
            if (tc == "SB" && dc == "W" && !string.IsNullOrWhiteSpace(c.Km) && !string.IsNullOrWhiteSpace(c.Vin)
                && decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmBdd))
            {
                var countBdd = await (from ro in db.RepairOrders
                                      join si in db.RoServiceItems on ro.Id equals si.RoId
                                      where ro.OrgId == t.OrgId && si.OrgId == t.OrgId && ro.Vin == c.Vin && ro.Status == "FNS" && ro.RONo != c.RONo && si.ROType == "BDD"
                                      select ro.Id).Distinct().CountAsync();
                var needBdd = (await db.RoMaintanceSettings.Where(m => m.OrgId == t.OrgId && m.Km != null && m.Km <= kmBdd).Select(m => m.Maintances).ToListAsync())
                    .Select(s => int.TryParse(s, out var n) ? n : 0).DefaultIfEmpty(0).Max();
                if (countBdd < needBdd) Deny("InvalidROMaintanceSetting", "Số lượt bảo dưỡng (số RO có chứa loại CV là bảo dưỡng định kỳ) < số lần bảo dưỡng theo Km!", new { countBdd, needBdd });
            }
            // ComplaintDiagnosticError (WarrantyReport.cs:5886) — XM|SB × A|B|P|W: mã lỗi phàn nàn (PN) và mã lỗi chẩn đoán (CD) của BCBH phải tồn tại trong danh mục
            // đúng loại và đang hoạt động. (Các luật Km/ngày bảo hành theo mã lỗi đã bị nguồn COMMENT bỏ từ 20220402 ⇒ không port.)
            if ((tc is "XM" or "SB") && dc is "A" or "B" or "P" or "W")
            {
                if (string.IsNullOrEmpty(c.ErrorCodePN) || !await db.RoComplaintDiagnosticErrors.AnyAsync(e => e.OrgId == t.OrgId && e.ErrorCode == c.ErrorCodePN && e.ErrorTypeCode == "PN" && e.FlagActive == "1"))
                    Deny("InvalidComplaintDiagnosticError", "Không tìm thấy mã lỗi phàn nàn!");
                if (string.IsNullOrEmpty(c.ErrorCodeCD) || !await db.RoComplaintDiagnosticErrors.AnyAsync(e => e.OrgId == t.OrgId && e.ErrorCode == c.ErrorCodeCD && e.ErrorTypeCode == "CD" && e.FlagActive == "1"))
                    Deny("InvalidComplaintDiagnosticError", "Không tìm thấy mã lỗi chuẩn đoán!");
            }
            // WarrantyFile / _VIN / _KM (WarrantyReport.cs:4905, ~5060, ~5120) — mọi nhánh trừ TC: ảnh đính kèm của RO.
            if (tc is "XM" or "SB" or "PT" or "BT")
            {
                var atts = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo).AsNoTracking().ToListAsync();
                // WarrantyFile: loại bảo hành → các loại ảnh BẮT BUỘC (trừ 'KHAC') phải có ít nhất 1 ảnh theo ROWPTCode.
                var wt = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWTypeCode == tc && x.ROWTypeDtlCode == dc);
                if (wt is not null)
                {
                    var required = await db.ROWarrantyTypePhotos.Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == wt.Id && x.ROWPTCode != "KHAC").AsNoTracking().ToListAsync();
                    var missingPhotos = required.Where(p => !atts.Any(a => a.ROWPTCode == p.ROWPTCode)).Select(p => p.ROWPTCode).ToList();
                    if (missingPhotos.Count > 0) Deny("InvalidWarrantyFile", "BCBH chưa đủ loại ảnh!", new { missing = missingPhotos });
                }
                // WarrantyFile_VIN: đúng 1 ảnh VIN và giá trị nhập (Remark) trùng VIN của BCBH.
                if (!string.IsNullOrWhiteSpace(c.Vin))
                {
                    var vinPhotos = atts.Where(a => a.ROWPTCode == "VIN").ToList();
                    if (vinPhotos.Count == 0) Deny("InvalidWarrantyFile_VIN", "BCBH chưa có ảnh VIN!");
                    else if (vinPhotos.Count > 1) Deny("InvalidWarrantyFile_VIN", "BCBH có nhiều hơn 1 ảnh VIN!");
                    else if (!string.Equals((vinPhotos[0].Remark ?? "").Trim(), c.Vin.Trim(), StringComparison.OrdinalIgnoreCase))
                        Deny("InvalidWarrantyFile_VIN", "Giá trị của ảnh VIN không trùng với VIN của BCBH!");
                }
                // WarrantyFile_KM: đúng 1 ảnh KM và giá trị nhập trùng Km của BCBH (Km rỗng đã báo InvalidKM ở trên).
                if (!string.IsNullOrWhiteSpace(c.Km))
                {
                    var kmPhotos = atts.Where(a => a.ROWPTCode == "KM").ToList();
                    if (kmPhotos.Count == 0) Deny("InvalidWarrantyFile_KM", "BCBH chưa có ảnh KM!");
                    else if (kmPhotos.Count > 1) Deny("InvalidWarrantyFile_KM", "BCBH có nhiều hơn 1 ảnh KM!");
                    else if ((kmPhotos[0].Remark ?? "").Trim() != c.Km.Trim())
                        Deny("InvalidWarrantyFile_KM", "Giá trị của ảnh KM không trùng với số Km của báo giá!");
                }
            }
            // PartIDError (:6467) — XM|SB × P|W, PT × S, TC × R: BCBH phải có phụ tùng lỗi.
            if ((((tc is "XM" or "SB") && dc is "P" or "W") || (tc == "PT" && dc == "S") || (tc == "TC" && dc == "R")) && string.IsNullOrEmpty(c.PartIDError))
                Deny("InvalidPartIDError", "Báo cáo bảo hành chưa có phụ tùng lỗi!");
            // WarrantyRegistrationDate (:5198) — SB × A|B|P|W: phải có ngày đăng ký bảo hành.
            if (tc == "SB" && dc is "A" or "B" or "P" or "W" && c.WarrantyRegistrationDate is null) Deny("InvalidWarrantyRegisDate", "Ngày ĐKBH của BCBH trống!");
            // CreatedDateAndWarrantyRegisDateAndKM (:5212) — SB × B: Km < 20.000 và (ngày gửi BCBH − ngày ĐKBH) không quá 360 ngày.
            if (tc == "SB" && dc == "B")
            {
                if (decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmB) && kmB >= 20000m)
                    Deny("InvalidKM", "Số Km của BCBH lớn hơn 20,000KM!");
                if (c.WarrantyRegistrationDate is { } regB && regB.Date.AddDays(360) < c.CreatedAt.Date)
                    Deny("InvalidCreatedDateAndWarrantyRegisDate", "Ngày gửi BCBH-Ngày bảo hành > 12 tháng!");
            }

            // Phụ tùng CHÍNH của hồ sơ (PTC) — nguồn lọc đúng loại này, không phải mọi dòng phụ tùng.
            var ptcCodes = await db.WarrantyClaimPartItems
                .Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.RowPartType == "PTC")
                .Select(x => x.PartCode).Distinct().ToListAsync();

            // RO gần nhất (theo NGÀY GIAO XE) của cùng VIN có chứa một trong các PTC đó.
            // KHÔNG lọc đại lý — chủ ý của nguồn. Bỏ RO hiện tại và các RO đã từ chối.
            var roQ =
                from ro in db.RepairOrders
                join pi in db.RoPartItems on ro.Id equals pi.RoId
                where ro.OrgId == t.OrgId && pi.OrgId == t.OrgId
                      && ro.Vin == c.Vin && ptcCodes.Contains(pi.PartCode)
                      && ro.ActualDeliveryDate != null && ro.Status != "Rejected"
                      && (c.ROID == null || ro.RONo != c.ROID)
                orderby ro.ActualDeliveryDate descending
                select new { ro.RONo, ro.Km, ro.ActualDeliveryDate };
            var other = ptcCodes.Count == 0 ? null : await roQ.FirstOrDefaultAsync();

            var isPartWarranty = c.ROWTypeCode == "PT" && c.ROWTypeDtlCode == "S";
            var rule = isPartWarranty ? "PT/S — bảo hành PHỤ TÙNG (bản 1)" : "XM|SB + W — bảo hành thường (bản 2)";

            if (other is null)
            {
                Deny("InvalidPTC", "Phụ tùng chính của BCBH không được sửa chữa gần đây!");
            }
            else
            {
                var replacedAt = other.ActualDeliveryDate!.Value;
                var submittedAt = c.CreatedAt;
                var within6Months = replacedAt.AddMonths(6) > submittedAt;
                decimal.TryParse(c.Km, out var kmNow);
                decimal.TryParse(other.Km, out var kmThen);
                var kmDiff = kmNow - kmThen;
                var ctx = new { otherRONo = other.RONo, otherKm = other.Km, replacedAt, kmDiff };

                if (string.IsNullOrWhiteSpace(other.Km))
                    Deny("InvalidOtherKM", "Số KM của báo giá có phụ tùng chính gần nhất trống!", ctx);

                if (isPartWarranty)
                {
                    // BẢN 1 — hết hạn thì từ chối.
                    if (!within6Months)
                        Deny("InvalidCreatedDate_OtherROActualDeliveryDate",
                             "Phụ tùng chính đã được thay thế hơn 6 tháng trước!", ctx);
                    if (kmDiff > 10000m)
                        Deny("InvalidKM", "Xe đã chạy được hơn 10,000 KM từ khi Phụ tùng chính đã được thay thế!", ctx);
                    // WarrantyFile_KM1 (WarrantyReport.cs:5779, gọi cuối `CreatedDate_OtherROActualDeliveryDate`): đúng 1 ảnh KM1; giá trị nhập (Remark) không rỗng,
                    // là số, và bằng Km của RO có phụ tùng chính đã giao xe gần nhất.
                    var km1Photos = await db.RoAttachments.Where(a => a.OrgId == t.OrgId && a.RONo == c.RONo && a.ROWPTCode == "KM1").AsNoTracking().ToListAsync();
                    if (km1Photos.Count == 0) Deny("InvalidWarrantyFile_KM1", "BCBH chưa có ảnh KM1!");
                    else if (km1Photos.Count > 1) Deny("InvalidWarrantyFile_KM1", "BCBH có nhiều hơn 1 ảnh KM1!");
                    else
                    {
                        var km1Text = (km1Photos[0].Remark ?? "").Trim();
                        if (km1Text.Length == 0) Deny("InvalidWarrantyFile_KM1", "Giá trị của ảnh KM1 không được trống!");
                        else if (!decimal.TryParse(km1Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var km1Val))
                            Deny("InvalidWarrantyFile_KM1", "Giá trị của ảnh KM1 phải là chữ số!");
                        else if (!decimal.TryParse(other.Km, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var otherKmVal) || km1Val != otherKmVal)
                            Deny("InvalidWarrantyFile_KM1", "Giá trị của ảnh KM1 không trùng với số KM của báo giá có chứa phụ tùng chính đã giao xe gần nhất!", ctx);
                    }
                }
                else
                {
                    // BẢN 2 — CÒN trong hạn của lần thay trước thì từ chối. Điều kiện là phép VÀ.
                    if (!string.IsNullOrWhiteSpace(other.Km) && kmThen > kmNow)
                        Deny("InvalidOtherKM", "Số KM của báo giá có phụ tùng chính gần nhất lớn hơn số KM của BCBH!", ctx);

                    if (kmDiff < 10000m && within6Months)
                    {
                        // Nguồn còn một nhánh KM ngay sau đây nhưng KHÔNG BAO GIỜ tới được (xem chú thích trên).
                        Deny("InvalidCreatedDate_OtherROActualDeliveryDate",
                             "Phụ tùng chính đã được thay thế trong 6 tháng gần đây!", ctx);
                    }
                }
            }

            return Results.Ok(new
            {
                claimId = id, c.ROWNo, c.ROWTypeCode, c.ROWTypeDtlCode,
                ruleApplied = rule,
                canApprove = violations.Count == 0,
                violations,
                ptcPartCodes = ptcCodes,
                ruleClassified = c.ROWTypeCode != null && c.ROWTypeDtlCode != null,
                ruleNote = "Hai luật NGƯỢC CHIỀU: PT/S từ chối khi ĐÃ QUÁ 6 tháng; XM|SB+W từ chối khi CÒN TRONG 6 tháng.",
                deadBranchNote = "Bản 2 của nguồn có nhánh lỗi KM không bao giờ chạy tới (if lồng luôn đúng) — "
                    + "người dùng chỉ nhận được lý do 6 tháng.",
                dealerScopeNote = "Tìm RO gần nhất theo VIN trên toàn hệ, KHÔNG lọc đại lý — chủ ý của nguồn.",
            });
        }).RequireAuthorization();


        // ===== 🏆🔴🔴 #894 — `Rpt_DMSSer_Warranty_MainPart_New20230417` (báo cáo PT chính đã duyệt bảo hành) — **1438/`2800 (51,5%)**
        // `BizCarSv.Report.Special.Warranty.cs:3550` (vỏ) + thân thật `…MainPartX_New20230417` ở
        // `BizCarSv.ZTemp.cs:719` (dùng nhánh dự phòng — không còn hàm cùng tên gần đó để neo mốc cuối chuẩn, đã
        // xác nhận qua khớp cấu trúc với bản liền trước `MainPartX` không hậu tố tại `:529`). Hàng đợi **29**.
        //
        // 🏆🔴 **TÁI XUẤT HIỆN ĐÚNG NGUYÊN LÝ #301 Ở MỘT BÁO CÁO KHÁC — "NÂNG CẤP 2023-04-17" = ĐỔI NGUỒN
        // FrameNo/WarrantyRegistrationDate TỪ BẢNG XE (MASTER) SANG LỆNH SỬA CHỮA (BẢN CHỤP)**: so hai bản
        // (`MainPartX` cũ vs `…_New20230417`, khác NHAU đúng hai chỗ):
        //     Cũ:  `,sc.FrameNo` · `,sc.WarrantyRegistrationDate` (đọc thẳng `ser_Car sc`)
        //     Mới: `,ro.FrameNo` · `,ro.WarrantyRegistrationDate` (thêm `left join Ser_RO ro on srr.ROID = ro.ROID`)
        //   ⇒ Đúng nguyên lý #301 (sửa hồ sơ xe HÔM NAY không được làm đổi báo cáo bảo hành đã duyệt của NĂM
        //   NGOÁI) — **xác nhận đây là mẫu lặp lại có chủ đích của tác giả nguồn qua đợt 2023-04-17**, không phải
        //   một lần chỉnh đơn lẻ (chú thích nguyên văn tại #874: hậu tố này xuất hiện ở **23 hàm** cùng đợt).
        // ⚠️ **RỦI RO CHO ĐỀ NGHỊ CŨ**: `left join Ser_RO ro on srr.ROID = ro.ROID` — nếu `srr.ROID` rỗng/NULL ở
        //   những đề nghị bảo hành tạo TRƯỚC KHI cột `ROID` được ghi nhận đầy đủ, `ro` là NULL ⇒ `FrameNo`/
        //   `WarrantyRegistrationDate` trắng trơn, trong khi bản CŨ (đọc `sc` qua `CarID`) vẫn còn hiển thị được.
        //   ⇒ Bản mới ĐÚNG hơn cho đề nghị mới nhưng CÓ THỂ kém hơn cho đề nghị cũ thiếu `ROID` — chưa đo được tỉ lệ
        //   NULL thật trên dữ liệu sản xuất nên ghi RỦI RO, không khẳng định là bug (#362/#364).
        // ⚪ `Amount_Part = Factor*Price*Quantity + Factor*Price*Quantity*VAT*0.01` = đúng công thức VAT-gồm-thuế
        //   (họ `*0.01` đúng, không dính bug `/100` của #860).
        // ⚪ `(srrpi.FlagMainPart = '1' or srrpi.ROWPartType = 'PTC')` — lọc đúng PT CHÍNH, khớp taxonomy đã ghi ở
        //   entity `WarrantyClaimPartItem` (`RowPartType`, `FlagMainPart`).
        // 📌 Mini: `GET /api/warrantyclaims/report/main-part` — đọc snapshot RO như bản `_New20230417`, và THÊM
        // (cải tiến, không phải nguồn) fallback sang `ServiceCar` qua `CarID` khi RO không tìm thấy, để giảm rủi ro
        // vừa ghi ở trên — có gắn cờ `frameNoSource` để phân biệt rõ nguồn dữ liệu mỗi dòng.
        app.MapGet("/api/warrantyclaims/report/main-part", async (AppDbContext db, ITenantContext t,
            string? partCodeList, DateTime? dateFrom, DateTime? dateTo) =>
        {
            if (dateFrom is null) return Results.BadRequest(new { error = "Can dateFrom (nguon: Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate)." });
            var toDate = dateTo ?? new DateTime(2100, 1, 1);
            var partCodes = (partCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var claims = await db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.WarrantyStatus == "Accepted"
                && x.CreatedAt >= dateFrom && x.CreatedAt <= toDate).AsNoTracking().ToListAsync();
            var claimIds = claims.Select(x => x.Id).ToList();
            var itemsQ = db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId)
                && (x.FlagMainPart == "1" || x.RowPartType == "PTC")
                && (x.WarrantyStatus == null || x.WarrantyStatus == "ACCE"));
            if (partCodes.Count > 0) itemsQ = itemsQ.Where(x => partCodes.Contains(x.PartCode));
            var items = await itemsQ.AsNoTracking().ToListAsync();

            var roNos = claims.Select(c => c.RONo).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo)).AsNoTracking().ToListAsync();
            var dealerCodes = claims.Select(c => c.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode)).AsNoTracking().ToListAsync();
            var carIds = claims.Select(c => c.CarID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            // #981: nguồn còn nối `Ser_MST_Model` theo `sc.ModelID` (Model/ProductionCode/ModelName) và
            // `Mst_VINModelOrginal` theo 4-5 ký tự đầu VIN (`Model_CarSv`/`OrginalCode`) — chưa từng ghép.
            var modelIds = cars.Select(x => x.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId && modelIds.Contains(x.ModelCode)).AsNoTracking().ToListAsync();
            var vinModels = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var rows = items.GroupBy(x => new { x.ClaimId, x.PartCode }).Select(g =>
            {
                var first = g.First();
                var claim = claims.First(c => c.Id == g.Key.ClaimId);
                var ro = claim.RONo is null ? null : ros.FirstOrDefault(r => r.RONo == claim.RONo);
                // #894: RO SNAPSHOT truoc (dung nguon _New20230417); fallback ServiceCar khi RO khong tim thay
                // (cai tien cua Mini, giam rui ro ROID rong da ghi o tren) — KHONG phai hanh vi nguon.
                var car = claim.CarID is null ? null : cars.FirstOrDefault(x => x.CarID == claim.CarID);
                string? frameNo; DateTime? wrd; string frameSource;
                if (ro is not null) { frameNo = ro.Vin; wrd = ro.WarrantyRegistrationDate; frameSource = "RO_SNAPSHOT"; }
                else if (car is not null) { frameNo = car.FrameNo; wrd = car.WarrantyRegistrationDate; frameSource = "CAR_MASTER_FALLBACK"; }
                else { frameNo = null; wrd = null; frameSource = "NONE"; }
                var model = car?.ModelCode is null ? null : models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                // #981: nguồn `on (mvo.VINCode = left(sc.FrameNo,4) or mvo.VINCode = left(sc.FrameNo,5))` — thử 4 rồi 5.
                var vinModel = frameNo is null ? null
                    : vinModels.FirstOrDefault(x => x.VINCode == frameNo.Substring(0, Math.Min(4, frameNo.Length)))
                      ?? vinModels.FirstOrDefault(x => x.VINCode == frameNo.Substring(0, Math.Min(5, frameNo.Length)));
                var qty = g.Sum(x => x.Quantity);
                var amount = first.Factor * first.Price * qty * (1 + first.Vat / 100m);
                return new
                {
                    claim.ROWNo, claim.DealerCode, rowNo = claim.ROWNo, km = claim.Km,   // #981
                    dealerName = dealers.FirstOrDefault(d => d.DealerCode == claim.DealerCode)?.DealerName,
                    frameNo, PartCode = g.Key.PartCode, first.PartName, quantity = qty,
                    first.Price, first.Factor, first.Vat, amountPart = amount,
                    createdDate = claim.CreatedAt, warrantyRegistrationDate = wrd, frameSource,
                    modelId = car?.ModelCode, productionCode = model?.ProductionCode, modelName = model?.ModelName,   // #981
                    modelCarSv = vinModel?.ModelCode, orginalCode = vinModel?.OrginalCode,   // #981
                };
            }).ToList();

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                onlyExistsOnBoth894 = "#894: Rpt_DMSSer_Warranty_MainPart_New20230417 — BizCarSv.Report.Special.Warranty.cs:3550 (vo) + BizCarSv.ZTemp.cs:719 (than that MainPartX_New20230417). Hang doi 29",
                confirms301PatternRecurring = "TAI XUAT HIEN DUNG NGUYEN LY #301 O MOT BAO CAO KHAC: ban _New20230417 doi nguon FrameNo/WarrantyRegistrationDate tu BANG XE MASTER (sc.*) sang LENH SUA CHUA (ro.*, qua left join Ser_RO ro on srr.ROID = ro.ROID) — dung nguyen ly #301, xac nhan la mau lap lai co chu dich cua dot nang cap 2023-04-17 (23 ham cung dot theo #874), khong phai chinh don le",
                romNullRiskForOldClaims = "RUI RO CHUA KHANG DINH: neu srr.ROID rong/NULL o de nghi TAO TRUOC KHI ROID duoc ghi nhan day du, ro la NULL => FrameNo/WarrantyRegistrationDate trang trong ban nguon, trong khi ban CU (doc qua CarID) van hien thi duoc. Chua do ty le NULL that tren du lieu san xuat nen ghi RUI RO, khong khang dinh loi (#362/#364)",
                miniAddsCarMasterFallback = "CAI TIEN CUA MINI (khong phai hanh vi nguon): fallback sang ServiceCar qua CarID khi RO khong tim thay, giam rui ro vua ghi — co gan co frameSource de phan biet ro nguon du lieu moi dong",
            });
        }).RequireAuthorization();

        // ===== 🏆🔴🔴 #898 — `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_New20230417` (chi tiết 1 claim + tra "lần lắp trước") — **1442/`2800 (51,5%)**
        // `BizCarSv.WarrantyReport.cs:18587` (382 dòng). So dòng-đối-dòng với `HTC_Get_New20230417` (#895): tham
        // số nhỏ hơn hẳn (chỉ `ROWID`+`IsGetDetail`), bỏ cụm CVC/PTC đại diện, nhưng THÊM một khối logic mới THẬT
        // SỰ, không phải bản sao.
        //
        // 🏆🔴 **TRA "LẦN LẮP PHỤ TÙNG NÀY GẦN NHẤT TRƯỚC ĐÓ" — CHỈ ÁP DỤNG CHO KHIẾU NẠI BẢO HÀNH PHỤ TÙNG
        // (`ROWTypeCode='PT'` + `ROWTypeDtlCode='S'` + dòng `ROWPartType='PTC'`)**: dựng `#tblSer_RO...ServiceItems`
        // (car+part của claim hiện tại) rồi `select top 1 … from … inner join Ser_RO sr on cc.CarID = sr.CarID and
        // t.ROID > sr.ROID -- Chỉ lấy những báo giá TRƯỚC ĐÓ … inner join Ser_ROPartItems srpart on … t.PartID =
        // srpart.PartID where sr.ActualDeliveryDate is not null and sr.Status not in ('REJ') order by
        // sr.ActualDeliveryDate desc` ⇒ trả về ngày GIAO XE THỰC TẾ của lần sửa chữa **gần nhất, trước claim này**,
        // trên CÙNG xe, CÙNG phụ tùng, đã giao thành công (không phải phiếu bị huỷ) — dùng để xét "phụ tùng này mới
        // lắp cách đây bao lâu thì hỏng" khi HTC duyệt claim.
        // ⚠️ **DÙNG THỨ TỰ `ROID` LÀM ĐẠI DIỆN CHO THỨ TỰ THỜI GIAN, KHÔNG SO SÁNH NGÀY** (`t.ROID > sr.ROID`,
        // không phải `t.CreatedDate > sr.CheckInDate`) — chỉ đúng nếu `ROID` là chuỗi tăng dần NGHIÊM NGẶT theo
        // thời gian tạo, không bị chia theo đại lý/nguồn tạo riêng. Chưa xác minh được tính đơn điệu thật của cột
        // này trên dữ liệu sản xuất nên ghi RỦI RO, không khẳng định là lỗi (#362/#364).
        // 🔴🔴 **NGUỒN CATALOG `Ser_MST_ROWarrantyType` LỆCH GIỮA HAI ANH EM**: `HTC_Get` (#895) đọc bảng LOCAL
        // (`Ser_MST_ROWarrantyType`, không tiền tố CSDL); `HTC_Get_OnlyOneROWID` đọc TỪ TRUNG TÂM
        // (`[@strDBName_CommonCenter].[dbo].Ser_MST_ROWarrantyType`) — CÙNG một danh mục loại bảo hành, HAI hàm anh
        // em đọc HAI NGUỒN khác nhau ⇒ nếu bản LOCAL và TRUNG TÂM lệch nhau, hai màn xem CÙNG một ROWID có thể hiện
        // `ROWTypeName` khác nhau. Họ #853 (Model đọc từ DB trung tâm), lần này là danh mục loại BCBH.
        // ⚪ Thêm **`BulletinNoHMC`** (số bản tin PHÍA HÃNG, khác `BulletinNo` nội bộ) và **`PartOrderType`/
        // `PartOrderNo`** (nguồn gốc phụ tùng: TST hay khác) ở khối chi tiết dòng phụ tùng — cột thật, không có ở
        // #895, khớp đúng field Mini đã mô hình hoá sẵn (`WarrantyClaimPartItem.PartOrderType/PartOrderNo`).
        // 📌 Mini: `GET /api/warrantyclaims/{claimNo}/prior-part-delivery` — tra lần giao xe gần nhất trước đó có
        // CÙNG xe + CÙNG phụ tùng + đã giao thật, CHỈ áp dụng đúng điều kiện `ROWTypeCode/ROWTypeDtlCode/ROWPartType`
        // như nguồn; dùng `CreatedAt`/`Id` của RO làm khoá thứ tự (Mini `RepairOrder.Id` là auto-increment tuần tự
        // thật trong CÙNG một CSDL đơn — không có rủi ro chia đại lý như nguồn multi-DB).
        app.MapGet("/api/warrantyclaims/{claimNo}/prior-part-delivery", async (string claimNo, AppDbContext db, ITenantContext t) =>
        {
            const string RowTypeCodePT = "PT"; const string RowTypeDtlCodeS = "S"; const string RowPartTypePTC = "PTC";
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWNo == claimNo);
            if (claim is null) return Results.NotFound(new { error = "Khong tim thay khieu nai." });
            if (claim.ROWTypeCode != RowTypeCodePT || claim.ROWTypeDtlCode != RowTypeDtlCodeS)
                return Results.Ok(new { applicable = false, reason = "Chi ap dung cho BCBH phu tung (ROWTypeCode=PT, ROWTypeDtlCode=S) — dung nguon" });

            var mainPart = await db.WarrantyClaimPartItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id && x.RowPartType == RowPartTypePTC);
            if (mainPart is null || claim.RONo is null || claim.CarID is null)
                return Results.Ok(new { applicable = true, priorDeliveryDate = (DateTime?)null, reason = "Thieu du lieu (khong co dong PTC, RONo, hoac CarID)" });

            var thisRo = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == claim.RONo);
            if (thisRo is null) return Results.Ok(new { applicable = true, priorDeliveryDate = (DateTime?)null, reason = "Khong tim thay RO cua claim" });

            // Vi FIX ho so RUI RO: dung Id (auto-increment tuan tu that trong 1 CSDL) thay ROID da bao rui ro o tren.
            var priorRos = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && x.CarID == claim.CarID
                && x.Id < thisRo.Id && x.ActualDeliveryDate != null && x.Status != "REJ").OrderByDescending(x => x.ActualDeliveryDate).AsNoTracking().ToListAsync();
            DateTime? priorDate = null; string? priorRoNo = null;
            foreach (var pr in priorRos)
            {
                var hasSamePart = await db.RoPartItems.AnyAsync(x => x.OrgId == t.OrgId && x.RoId == pr.Id && x.PartCode == mainPart.PartCode);
                if (hasSamePart) { priorDate = pr.ActualDeliveryDate; priorRoNo = pr.RONo; break; }
            }

            return Results.Ok(new
            {
                applicable = true, claimNo, partCode = mainPart.PartCode, priorDeliveryDate = priorDate, priorRoNo,
                onlyExistsOnBoth898 = "#898: Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_New20230417 — BizCarSv.WarrantyReport.cs:18587 (382 dong). So dong-doi-dong voi HTC_Get_New20230417 (#895): tham so nho hon han, bo cum CVC/PTC dai dien, THEM khoi logic moi that su",
                roidAsChronologyProxyRisk = "DUNG THU TU ROID LAM DAI DIEN THOI GIAN, KHONG SO SANH NGAY (t.ROID > sr.ROID, khong phai t.CreatedDate > sr.CheckInDate) — chi dung neu ROID la chuoi tang dan NGHIEM NGAT theo thoi gian tao, khong chia theo dai ly/nguon tao rieng. Chua xac minh tinh don dieu that tren du lieu san xuat nen ghi RUI RO, khong khang dinh loi",
                catalogSourceMismatchBetweenSiblings = "NGUON CATALOG Ser_MST_ROWarrantyType LECH GIUA HAI ANH EM: HTC_Get (#895) doc bang LOCAL, HTC_Get_OnlyOneROWID doc TU TRUNG TAM ([@strDBName_CommonCenter]) — CUNG mot danh muc loai bao hanh, HAI ham anh em doc HAI NGUON khac nhau => neu local va trung tam lech nhau, hai man xem CUNG mot ROWID co the hien ROWTypeName khac nhau. Ho #853, lan nay la danh muc loai BCBH",
                newRealColumnsVsHtc895 = "AM TINH: them BulletinNoHMC (so ban tin PHIA HANG, khac BulletinNo noi bo) va PartOrderType/PartOrderNo (nguon goc phu tung) o khoi chi tiet dong phu tung — cot THAT, khong co o #895, khop dung field Mini da mo hinh hoa san",
            });
        }).RequireAuthorization();

        app.MapGet("/api/warrantyclaims/{id:long}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });

            // Lệnh sửa chữa — nguồn INNER JOIN theo `td.ROID = ro.ROID`; MiniHTC chưa có ROID trên mọi bản ghi cũ
            //   nên tra theo ROID trước, thiếu thì theo số lệnh (khai rõ, không im lặng).
            var ro = c.ROID is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id.ToString() == c.ROID)
                : null;
            ro ??= c.RONo is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == c.RONo)
                : null;

            // Xe: ghép CHỈ theo CarID (xem quyết định nghiệp vụ 2022-05-23 ở trên).
            var car = c.CarID is not null
                ? await db.ServiceCars.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.FrameNo == c.CarID)
                : null;
            var cus = c.CusID is not null
                ? await db.ServiceCustomers.FirstOrDefaultAsync(u => u.OrgId == t.OrgId && u.CusCode == c.CusID)
                : null;

            return Results.Ok(new
            {
                c.Id, c.ROWNo,  c.DealerCode, c.RONo, c.ROID, c.CusID, c.CarID,
                c.Creator, c.Assistant, c.CreatedBy, c.ApprovedBy, c.ApprovedDate,
                c.Km, c.CheckInDate, c.FinishedDate, c.CusRequest, c.CarStatus, c.StartDate,
                c.NaturalCode, c.CauseCode, c.ErrorCodeCD, c.ErrorCodePN, c.PartIDError, c.FlagReadySend,
                c.ROWTID, c.WarrantyType, c.WarrantySerCode, c.Amount, c.Description, c.HtcNote,
                c.ROWTypeCode, c.ROWTypeDtlCode, c.LogLUDateTime, c.LogLUBy, c.CreatedAt, c.UpdatedAt,   // #1447 §12
                c.WarrantyStatus,
                warrantyStatusText = warrantyClaimStatusNames.TryGetValue(c.WarrantyStatus, out var sn) ? sn : null,
                c.HMCApiStatus, c.SyncHMCDateTime, c.ClmRcptNo, c.HMCApiQtyA, c.ClmNoSrl,

                // --- thông tin XE lấy TỪ LỆNH SỬA CHỮA (đúng bản LIVE), KHÔNG từ master xe ---
                frameNo = ro?.Vin,
                plateNo = ro?.LicensePlate,
                batteryNo = ro?.BatteryNo,
                serialNo = ro?.SerialNo,
                // nguồn convert sang chuỗi yyyy-MM-dd; cột hết hạn để nguyên datetime
                warrantyRegistrationDate = ro?.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                warrantyExpiresDate = ro?.WarrantyExpiresDate,
                roCreator = ro?.Creator,

                // 🔴 #322 BẢN CHỤP TRÊN CHÍNH PHIẾU — ghi bởi `_Update_V2` nhưng hàm Get LIVE KHÔNG đọc.
                //   Trả kèm để lộ nghịch lý: nếu lệch với khối lấy từ LỆNH ở trên thì dữ liệu hai nơi đã rời nhau.
                claimSnapshot = new
                {
                    c.CusName, c.CusAddress, c.CusTel, c.ModelID, c.BatteryNo, c.SerialNo,
                    c.WarrantyRegistrationDate, c.WarrantyExpiresDate, c.WarrantyKM, c.Note,
                },
                snapshotDiffersFromRo = (c.BatteryNo ?? "") != (ro?.BatteryNo ?? "")
                                     || (c.SerialNo ?? "") != (ro?.SerialNo ?? ""),

                // --- cột DUY NHẤT còn lấy từ master xe ---
                cusConfirmedWarrantyDate = car?.WarrantyDate,
                ownerName = cus?.CusName,

                roResolvedBy = c.ROID is not null ? "ROID" : (c.RONo is not null ? "RONo (xấp xỉ)" : null),
                note = "Thông tin xe lấy từ LỆNH SỬA CHỮA theo bản LIVE _New20230417; bản _New20230220 (đọc từ phiếu/master) đã CHẾT.",
            });
        }).RequireAuthorization();


        // ===== 🔴 #466 `Ser_ROWarrantyReportGetByROID` — TRA ĐỀ NGHỊ BẢO HÀNH THEO LỆNH =====
        // TRACE 4 TẦNG: `FrmQuotation` → `SerROWarrantyReportSerivce.Ser_ROWarrantyReportGetByROID` (`:160`)
        //   → WS `Ser_ROWarrantyReport_Get` (tên KHÁC tên hàm client) → biz **`…_Get_New20230417`**
        //   (`BizCarSv.WarrantyReport.cs:13388`; bản kho: `…_Get_WH_New20230417`).
        // ⚠️ Tầng service **đóng cứng 6 ô điều kiện thành `""`** và chỉ truyền ba thứ: `"=" + strROWID`,
        //   `"=" + strROID`, `"=" + SystemGlobal.strDealerCode` (đại lý ĐANG đăng nhập, không cho chọn),
        //   cộng `strIsGetDetail`. ⇒ Lối vào này **luôn bị giới hạn trong đại lý của người dùng**.
        //
        // 🔴🔴 **HAI MÀN CÙNG DỮ LIỆU NHƯNG NỐI XE KHÁC NHAU** — mâu thuẫn thật giữa hai nguồn:
        //   · #460 `Ser_RO_GetWarranty_V2_New20230417`: `inner join ser_car on ro.CarID=car.CarID`
        //     **`and ro.cusid = car.cusid`** (ĐANG CHẠY) ⇒ xe sang tên ⇒ **mất dòng**.
        //   · #466 `Ser_ROWarrantyReport_Get_New20230417`: cùng phép nối nhưng vế thứ hai **ĐÃ BỊ COMMENT**,
        //     kèm lý do ghi thẳng trong nguồn: `--and td.cusID=car.CusID // 2022-05-23. Confirm vs Ms.Đông`
        //     `KH ko bắt buộc phải giống nhau` ⇒ ở đây xe sang tên **VẪN ra dòng**.
        //   ⇒ Cùng một câu hỏi nghiệp vụ, hai màn trả **hai kết quả khác nhau**. Người ta đã sửa MỘT chỗ
        //     (2022-05-23) mà quên chỗ kia. Port giữ đúng từng bên và **nêu tên mâu thuẫn** để nghiệp vụ chốt.
        //     Cờ `carOwnerJoinInconsistentAcrossScreens`.
        // 🔴 Bảng lọc đầu tiên `left join Ser_MST_ROWarrantyType` nhưng WHERE có `zzzz…ROWTypeCodeConditionList`
        //   **đặt trên bảng LEFT** ⇒ LEFT **chết KHI VÀ CHỈ KHI** người gọi truyền bộ lọc đó (luật #414).
        //   Lối `…GetByROID` truyền `""` ⇒ LEFT còn sống; lối `Ser_ROWarrantyReportHTC_Get` truyền mã ⇒ LEFT chết.
        //   📌 "LEFT chết" **không phải thuộc tính của câu SQL**, mà của **từng người gọi**. Cờ `leftJoinDiesWhenRowTypeFiltered`.
        // ⚠️ Bảng kết quả thứ hai còn **ba `inner join`** (Ser_RO · Ser_Customer · ser_car) ⇒ vẫn mất dòng nếu
        //   thiếu khách hoặc thiếu xe. Đếm và trả `droppedByRequiredMaster`.
        // ⚠️ Cùng bảng dịch 6 mã trạng thái, **không có ELSE** ⇒ mã lạ ra **null** (đã có ở endpoint này).
        // ===== 🔴 #470 NHÁNH KHO `Ser_ROWarrantyReport_Get_WH` LỌC **SAI CỘT** so với bản chính =====
        // DIFF hai nhánh (`_audit/diffwh.js`, 77 vs 50 dòng SQL) — khác biệt cốt lõi nằm ở **cột được lọc**:
        //   · bản chính `_New20230417`: `BuildClause("and", "**ro**.FrameNo", …)` · `"**ro**.PlateNo"`
        //     ⇒ lọc theo **ẢNH CHỤP trên lệnh sửa chữa** (đúng tinh thần đợt sửa 2023-04-17, xem #460).
        //   · bản kho `_WH`:            `BuildClause("and", "**car**.FrameNo", …)` · `"**car**.PlateNo"`
        //     ⇒ lọc theo **DANH MỤC XE HIỆN TẠI**.
        //   ⇒ Xe **đổi biển số** sau khi sửa: tra ở màn chính phải gõ biển **lúc sửa**, tra ở màn kho phải gõ biển
        //     **hiện tại** — cùng một câu hỏi, hai đáp án. Đây đúng là loại lỗi "**LỌC SAI CỘT**" mà §12 không bắt.
        // 🔴 Bản kho còn **THIẾU HẲN**: bảng lọc trung gian `#Ser_ROWarrantyReportFilter` · hai bộ lọc
        //   `ROWTypeCode`/`ROWTID` (nên **không lọc được theo loại đề nghị bảo hành**) · `left join Ser_MST_Part`
        //   (nên **không có tên phụ tùng lỗi**) · `order by rt.ROWRTransactionID` · ba `left join` dịch vụ/phụ tùng/
        //   `Btl_Bulletin`. ⇒ Khớp đúng hình dạng "nhánh kho tụt hậu" mà #468 đo được trên toàn cây.
        // ⇒ Port cho tham số `scope` chọn **cột lọc**, mặc định `main` (ảnh chụp). Không tự hợp nhất hai bên.
        // ===== 🔴🔴🔴 #895 — `Ser_ROWarrantyReportHTC_Get_New20230417` (màn HTC xem đề nghị bảo hành toàn hệ thống) — **1439/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:17780` (426 dòng), LIVE. **3B**: chỉ đọc trên máy 150 (chưa xác nhận laptop —
        // hàm nằm trong nhóm `_New20230417` #874 đã ghi là đợt nâng cấp riêng của cây 150). Hàng đợi **29**.
        //
        // 🔴🔴🔴 **TỔNG TIỀN ĐẦU CLAIM (`TotalAmount`) THIẾU BẢO VỆ `NULL VAT` MÀ CHI TIẾT DÒNG THÌ CÓ**:
        //   `#tbl_rsv`/`#tbl_rsp` (dựng `TotalAmount`): `Factor*Price**+**Factor*Price*VAT*0.01` — KHÔNG kiểm
        //   `VAT is null`. Khối "Detail" (`ServiceItems`/`PartItem`, cùng hàm, phía dưới) tính CÙNG khái niệm nhưng
        //   CÓ guard: `case when VAT is null or VAT=0 then Factor*Price else Factor*Price*(1+VAT/100) end`.
        //   ⇒ Một dòng bảo hành có `VAT` NULL: dòng CHI TIẾT vẫn hiện đúng số tiền (nhờ guard), nhưng dòng đó bị
        //   `SUM()` **loại khỏi tổng** (SQL Server bỏ qua NULL trong SUM, không cộng dồn được) ⇒ **`TotalAmount` của
        //   claim bị THIẾU đúng phần của dòng NULL VAT đó**, trong khi bảng chi tiết NGAY BÊN CẠNH vẫn hiện đủ —
        //   người xem dễ thấy "cộng dòng chi tiết ra không khớp tổng đầu claim".
        // 🔴🔴 **HAI `inner join` LÀM CLAIM CŨ CỦA ĐẠI LÝ ĐÃ ĐÓNG BIẾN MẤT KHỎI MÀN HTC**:
        //   `inner join ser_car car on td.CarID = car.CarID and td.CusID = car.CusID` (xe bị xoá ⇒ mất claim) và
        //   `inner join Mst_Dealer dl on dl.DealerCode = td.DealerCode **and dl.DealerStatus = '1'**` (đại lý đã
        //   NGƯNG hoạt động ⇒ MỌI claim lịch sử của đại lý đó biến mất khỏi màn xem của HTC, kể cả claim đã duyệt
        //   từ nhiều năm trước). Họ #410, nhưng hậu quả nặng hơn thường lệ vì đây là **màn tổng hợp của HÃNG**,
        //   không phải màn thao tác của đại lý — mất khả năng tra cứu lịch sử khi đại lý ngừng hợp tác.
        // ⚪ `zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(...)` truyền cứng `"ACCE"` — `HTCROWNo` chỉ tồn tại cho
        //   claim đã CHẤP THUẬN, các trạng thái khác `NULL` là **đúng thiết kế** (chưa có số biên nhận), không bug.
        // 📌 Mini: `GET /api/warrantyclaims/report/htc` — `LEFT JOIN` xe/đại lý (vá #410, gắn cờ `carMissing`/
        // `dealerInactive` thay vì im lặng mất dòng), và `TotalAmount` cộng đúng cả dòng VAT rỗng (Mini dùng
        // `decimal` không-null cho VAT nên không tự dính bug NULL — vẫn giữ CÙNG MỘT công thức cho tổng lẫn chi
        // tiết, không tách hai công thức như nguồn).
        // ===== 🔴🔴🔴 #896 — `Ser_ROWarrantyReportHTC_RLU_Get_New20230417` (báo cáo HTC riêng dòng xe VIN tiền tố "RLU") — **1440/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:19619` (401 dòng), LIVE trên máy 150. Hàng đợi **29**. Cấu trúc gần như
        // SAO-DÁN của `HTC_Get_New20230417` (#895) — cùng khối `#tbl_rsv`/`#tbl_rsp`/`#tbl_amount` — nhưng KHÔNG
        // phải trùng lặp vô ích: đây là báo cáo RIÊNG cho MỘT DÒNG XE (VIN tiền tố cố định), tham số nhỏ hơn hẳn
        // (không có `ROWTypeCode`/`ROWTID`/`HMCApiStatus`/`WarrantyStaffInCharge` như #895), và thêm `ModelName`.
        //
        // 🔴🔴🔴 **HAI HẰNG SỐ NÓI CỨNG NGAY TRONG SQL, KHÔNG ĐẶT TÊN, KHÔNG THAM SỐ HOÁ (HẰNG≠GIÁ TRỊ)**:
        //     `and ro.FrameNo like 'RLU%'` — chốt CỨNG dòng xe theo tiền tố VIN, đây chính là ĐIỂM KHÁC BIỆT DUY
        //     NHẤT so với #895 nhưng lại nằm trong THÂN CÂU LỆNH, không phải tham số WS ⇒ muốn thêm dòng xe mới
        //     phải SỬA CODE, không cấu hình được.
        //     `and srr.CreatedDate >= '2016-01-01'` — mốc ngày CỨNG không giải thích, khả năng là ngày dòng xe RLU
        //     ra mắt, nhưng **không có hằng số đặt tên** nào trong `TERP.Constants` ghi lại ý nghĩa mốc này.
        // 🔴🔴🔴 **XÁC NHẬN LẶP LẠI ĐÚNG HAI BUG CỦA #895 — LẦN THỨ HAI, CHỨNG MINH ĐÂY LÀ LỖI HỆ THỐNG CỦA CẢ
        // HỌ HÀM, KHÔNG PHẢI RIÊNG MỘT HÀM**:
        //   ⓵ `#tbl_rsv`/`#tbl_rsp` tính `Factor*Price+Factor*Price*VAT*0.01` KHÔNG kiểm `VAT is null`, trong khi
        //   khối Detail CÙNG HÀM có guard `case when VAT is null or VAT=0 then …` — Y HỆT #895.
        //   ⓶ `inner join ser_car`/`inner join Mst_Dealer … DealerStatus='1'` xuất hiện **BỐN LẦN** (Draft, Main,
        //   ServiceItems Detail, PartItem Detail) — NHIỀU HƠN #895 (hai lần) vì khối Detail ở đây tự JOIN lại xe/dealer
        //   một lần nữa thay vì tái dùng từ bảng tạm.
        // ⚪ Model xe (`smm.ModelName`) — cột #895 không có, xác nhận đây là báo cáo THẬT KHÁC, không phải bản sao vô
        //   nghĩa.
        // 📌 Mini: `GET /api/warrantyclaims/report/htc?vinPrefix=RLU&dateFrom=2016-01-01` — TÁI DÙNG endpoint #895,
        // thêm hai tham số **cấu hình được** (`vinPrefix`, `dateFrom`) thay vì hai hằng cứng trong SQL nguồn — vá
        // đúng phát hiện HẰNG≠GIÁ TRỊ ở trên mà không tạo endpoint trùng lặp logic.
        app.MapGet("/api/_meta/htc-rlu-report-audit", () => Results.Ok(new
        {
            scope896 = "#896: Ser_ROWarrantyReportHTC_RLU_Get_New20230417 — BizCarSv.WarrantyReport.cs:19619 (401 dong), LIVE tren may 150. Cau truc gan nhu sao-dan cua HTC_Get_New20230417 (#895) nhung la bao cao RIENG cho MOT DONG XE (VIN tien to co dinh), tham so nho hon han",
            hardcodedUnnamedConstants = "HAI HANG SO NOI CUNG NGAY TRONG SQL, KHONG DAT TEN, KHONG THAM SO HOA: and ro.FrameNo like RLU% (chot cung dong xe theo tien to VIN — DIEM KHAC BIET DUY NHAT so voi #895 nhung nam trong THAN cau lenh, khong phai tham so WS => them dong xe moi phai SUA CODE); and srr.CreatedDate >= 2016-01-01 (moc ngay cung khong giai thich, khong co hang so dat ten nao trong TERP.Constants ghi lai y nghia)",
            confirmsSameTwoBugsAsHtc895SecondOccurrence = "XAC NHAN LAP LAI DUNG HAI BUG CUA #895 LAN THU HAI — CHUNG MINH LA LOI HE THONG CUA CA HO HAM: (1) #tbl_rsv/#tbl_rsp khong kiem VAT is null trong khi Detail CUNG HAM co guard; (2) inner join ser_car/Mst_Dealer DealerStatus=1 xuat hien BON LAN (Draft, Main, ServiceItems Detail, PartItem Detail) — nhieu hon #895 (hai lan) vi khoi Detail tu JOIN lai xe/dealer thay vi tai dung tu bang tam",
            modelNameIsRealDifference = "AM TINH: cot smm.ModelName ma #895 KHONG co — xac nhan day la bao cao THAT KHAC, khong phai ban sao vo nghia",
            miniReusesEndpoint895WithConfigurableParams = "Mini KHONG tao endpoint trung logic: tai dung GET /api/warrantyclaims/report/htc (#895), them hai tham so CAU HINH DUOC (vinPrefix, dateFrom) thay vi hai hang cung trong SQL nguon — va dung phat hien HANG=GIA TRI o tren",
        })).RequireAuthorization();

        // ===== 🏆🔴🔴 #897 — `Ser_ROWarrantyReportHTMV_Get_New20230417` (báo cáo HTMV = RLU TRỪ RLUU) + xác nhận `HTC_RLUU_Get` là bản sao 100% của #896 — **1441/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:22633` (425 dòng). `Ser_ROWarrantyReportHTC_RLUU_Get_New20230417` (:21215,
        // 425 dòng) — diff dòng-đối-dòng với `HTC_RLU_Get` (#896) cho thấy **CHỈ khác đúng một literal**
        // (`'RLU%'` → `'RLUU%'` và tên hàm/mã lỗi) ⇒ **không cần code mới**, `vinPrefix=RLUU` trên endpoint #896
        // đã phủ đúng hàm này.
        //
        // 🏆🔴🔴 **HTMV_Get PHÂN VÙNG DÒNG XE BẰNG PHÉP TRỪ TẬP HỢP, ẨN TRONG HAI HẰNG SỐ CỤC BỘ**:
        //     `string strFrameNoFIXConditionList = "like RLU%";           //Chỉ lấy VIN bắt đầu RLU`
        //     `string strFrameNoFIX_RLUUConditionList = "not like RLUU%"; //trừ RLUU`
        //   Cả hai đi qua `SqlUtils.BuildClause("and", "car.FrameNo", …, "@p", …)` — **tham số hoá đúng cú pháp SQL**
        //   (không injection) — nhưng **giá trị KHÔNG đến từ tham số WS nào**, hai chuỗi này là **hằng cục bộ khai
        //   ngay trong thân hàm**, dù chữ ký hàm KHÔNG hề khai `strFrameNoFIXConditionList`/`_RLUUConditionList`.
        //   ⇒ Kết hợp AND: `FrameNo LIKE 'RLU%' AND FrameNo NOT LIKE 'RLUU%'` = **đúng nghĩa "RLU trừ RLUU"**.
        //   ⇒ Xác nhận **họ #413 (HẰNG≠GIÁ TRỊ)** ở dạng mới: tham số hoá đúng KỸ THUẬT (chống injection) nhưng
        //   GIÁ TRỊ vẫn bị khoá cứng — khác #896 (literal thẳng trong SQL) chỉ ở LỚP BỌC, không ở bản chất.
        // ⚪ Việc `zzzzClauseWhere_FrameNoFix_RLUZConditionList` bị COMMENT (dòng #3, cùng khối) cho thấy TỪNG có
        //   dòng xe thứ ba "RLUZ" định đưa vào loại trừ nhưng bị bỏ dở — nợ kỹ thuật CÓ CHỦ Ý, không phải quên.
        // 📌 Mini: thêm `excludeVinPrefix` (cấu hình được) vào CÙNG endpoint `GET /api/warrantyclaims/report/htc`
        // (#895/#896) — `vinPrefix=RLU&excludeVinPrefix=RLUU` tái tạo đúng HTMV_Get mà không nhân bản code, và WS
        // caller giờ CHỌN ĐƯỢC dòng xe cần loại trừ thay vì phải sửa nguồn như #896/#897.
        // ===== 🏆🔴🔴🔴 #905 QUÉT ĐÓNG NỐT 2 SONG SINH `_WH` CUỐI CÙNG — `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_WH_New20230417` + `…RLUU_Get_WH_New20230417` (đều LIVE) — vòng parity, KHÔNG tăng bộ đếm =====
        // `BizCarSv.WH.cs:33646` (382 dòng) + `BizCarSv.WH.cs:18191` (395 dòng). Hàng đợi vòng quét mới ĐÃ ĐÓNG HẾT.
        //
        // 🏆🔴🔴🔴 **SONG SINH `_WH` LÀM HỎNG ĐÚNG LOGIC "LẦN LẮP TRƯỚC" MÀ #898 (BẢN MAIN/DEALER) LÀM ĐÚNG**:
        //     Bản Main/Dealer (`HTC_Get_OnlyOneROWID_New20230417`, #898): `and t.ROID **>** sr.ROID -- Chỉ lấy
        //     những báo giá TRƯỚC ĐÓ`
        //     Bản `_WH` (đây): `and t.ROID **<>** sr.ROID` — bỏ hẳn ràng buộc "trước đó", chỉ còn "khác chính nó"
        //   ⇒ Bản `_WH` có thể trả về `ActualDeliveryDate` của một RO **TẠO SAU** claim hiện tại — vô nghĩa với mục
        //   đích thật của cột này ("phụ tùng lắp cách đây bao lâu thì hỏng"). **Hai anh em cùng tên gần giống nhau
        //   triển khai HAI PHIÊN BẢN khác nhau của cùng MỘT quy tắc nghiệp vụ**, một đúng một hỏng — không phải lỗi
        //   gõ nhầm đơn lẻ vì #895/#896/#897/#898 đã cho thấy các cặp `_WH` khác đều CHỦ ĐÍCH khác nhau vài chỗ (tiền
        //   tố DB, `nolock`), nên đây nhiều khả năng là **DIVERGENCE theo thời gian** (một bên được sửa sau, bên kia
        //   bị bỏ quên) hơn là cố ý.
        // ⚪ Xác nhận lại pattern đã biết (#655/#663/#671/#900): tiền tố `[@strDBName_CommonCenter]` cho
        //   `Ser_MST_ROWarrantyType`/`Mst_Dealer` có ở bản Main/Dealer nhưng KHÔNG có ở bản `_WH` — vẫn đúng luật
        //   "phân giải theo TỪNG HÀM, không theo Main-hay-WH" đã chốt ở #900.
        // 📌 Mini KHÔNG có kiến trúc tách Main/WH (một CSDL đơn) nên KHÔNG có "song sinh WH" để port riêng —
        //   endpoint `GET /api/warrantyclaims/{claimNo}/prior-part-delivery` (#898) đã dùng ĐÚNG logic `Id < thisRo.Id`
        //   (khớp bản Main/Dealer đúng), tự động tránh được lỗi của bản `_WH`. `RLUU_Get_WH` không có khối logic này
        //   nên không áp dụng. Ghi log để đóng hồ sơ vòng quét nguồn `_New202xxxxx` — **không còn hàm LIVE nào khác**
        //   trong danh sách 130 hàm hậu tố ngày đã quét.
        app.MapGet("/api/_meta/htc-wh-twins-final-audit", () => Results.Ok(new
        {
            scope905 = "#905: Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_WH_New20230417 (BizCarSv.WH.cs:33646) + …RLUU_Get_WH_New20230417 (BizCarSv.WH.cs:18191), ca hai LIVE. Vong quet nguon _New202xxxxx (130 ham) DA DONG HET",
            whTwinBreaksPriorDeliveryLogic = "SONG SINH _WH LAM HONG DUNG LOGIC LAN LAP TRUOC MA #898 (ban Main/Dealer) lam dung: Main dung t.ROID > sr.ROID (chi lay bao gia TRUOC DO); ban _WH dung t.ROID <> sr.ROID (bo han rang buoc truoc do, chi con khac chinh no) => ban _WH co the tra ve ActualDeliveryDate cua mot RO TAO SAU claim hien tai — vo nghia voi muc dich that. Nhieu kha nang la DIVERGENCE theo thoi gian (mot ben duoc sua sau, ben kia bi bo quen), khong phai loi go nham don le",
            confirmsKnownCommonCenterPrefixPattern = "AM TINH — xac nhan lai pattern da biet #655/#663/#671/#900: tien to [@strDBName_CommonCenter] cho Ser_MST_ROWarrantyType/Mst_Dealer co o ban Main/Dealer nhung KHONG co o ban _WH — van dung luat da chot o #900 (phan giai theo TUNG HAM, khong theo Main-hay-WH)",
            miniAvoidsWhBugByArchitecture = "Mini KHONG co kien truc tach Main/WH (mot CSDL don) nen KHONG co song sinh WH de port rieng — endpoint prior-part-delivery (#898) da dung DUNG logic Id < thisRo.Id (khop ban Main/Dealer dung), tu dong tranh duoc loi cua ban _WH. RLUU_Get_WH khong co khoi logic nay nen khong ap dung",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/htmv-rluu-report-audit", () => Results.Ok(new
        {
            scope897 = "#897: Ser_ROWarrantyReportHTMV_Get_New20230417 — BizCarSv.WarrantyReport.cs:22633 (425 dong). Ser_ROWarrantyReportHTC_RLUU_Get_New20230417 (:21215) da doi chieu dong-doi-dong voi RLU_Get/#896 — CHI khac dung mot literal (RLU% -> RLUU%) => KHONG can code moi, vinPrefix=RLUU tren endpoint #896 da phu dung",
            htmvIsSetSubtraction = "HTMV_Get PHAN VUNG DONG XE BANG PHEP TRU TAP HOP, AN TRONG HAI HANG SO CUC BO: strFrameNoFIXConditionList = like RLU%, strFrameNoFIX_RLUUConditionList = not like RLUU% — ca hai qua SqlUtils.BuildClause (tham so hoa DUNG KY THUAT, khong injection) nhung GIA TRI khong den tu tham so WS nao, la hang cuc bo khai trong than ham dù chu ky ham KHONG khai bao chung. Ket hop AND = FrameNo LIKE RLU% AND FrameNo NOT LIKE RLUU% = dung nghia RLU tru RLUU",
            confirmsHang413NewShape = "XAC NHAN HO #413 (HANG KHAC GIA TRI) O DANG MOI: tham so hoa dung KY THUAT (chong injection qua BuildClause) nhung GIA TRI van bi khoa cung — khac #896 (literal thang trong SQL) chi o LOP BOC, khong o ban chat",
            rluzCommentedOutIsIntentionalDebt = "AM TINH: zzzzClauseWhere_FrameNoFix_RLUZConditionList bi COMMENT (dong thu ba cung khoi) cho thay TUNG co dong xe thu ba RLUZ dinh dua vao loai tru nhung bi bo do — no ky thuat CO CHU Y, khong phai quen",
            miniAddsExcludeVinPrefixNoCodeDuplication = "Mini them excludeVinPrefix (cau hinh duoc) vao CUNG endpoint GET /api/warrantyclaims/report/htc (#895/#896) — vinPrefix=RLU&excludeVinPrefix=RLUU tai tao dung HTMV_Get ma khong nhan ban code, va WS caller gio CHON DUOC dong xe can loai tru thay vi phai sua nguon",
        })).RequireAuthorization();

        // #5772: FrmWarrantyReportHTCSearch con 4 o tim kiem rieng le chua co filter (SerROWarrantyReportSerivce.cs:
        // strROWID "=" exact, strROID "=" exact, strPlateNo "like %...%", strFrameNo "like %...%" - CHUA DOAN,
        // doc dung tu khoi dieu kien nguon). Them du 4, giu dung kieu so khop (exact vs contains) tung cot.
        app.MapGet("/api/warrantyclaims/report/htc", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? statusList, string? rowTypeCodeList, string? hmcApiStatusList,
            DateTime? createdDateFrom, DateTime? createdDateTo, string? vinPrefix, string? excludeVinPrefix,
            string? warrantyStaffInChargeList, long? rowId, string? roId, string? plateNo, string? frameNo,
            bool includeDetail = false) =>
        {
            // #977: strWarrantyStaffInChargeConditionList (nguon) - loc theo NHAN VIEN HTC phu trach BAO HANH cua dai ly, khac HTCStaffInCharge.
            var warrantyStaff = (warrantyStaffInChargeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            // #896: vinPrefix la tham so CAU HINH DUOC thay cho hang cung "and ro.FrameNo like 'RLU%'" cua nguon
            // (dung chung endpoint nay cho ca man HTC_Get lan man rieng dong xe HTC_RLU_Get/HTC_RLUU_Get).
            // #897: excludeVinPrefix thay hang cung "not like RLUU%" cua Ser_ROWarrantyReportHTMV_Get_New20230417
            // (nguon: strFrameNoFIXConditionList = "like RLU%" + strFrameNoFIX_RLUUConditionList = "not like RLUU%",
            // hai chuoi HARDCODE cuc bo, khong phai tham so WS, du di qua SqlUtils.BuildClause).
            var dealerCodes = (dealerCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statuses = (statusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var rowTypes = (rowTypeCodeList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var hmcStatuses = (hmcApiStatusList ?? "").Split(new[] { '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var query = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            if (dealerCodes.Count > 0) query = query.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (statuses.Count > 0) query = query.Where(x => statuses.Contains(x.WarrantyStatus));
            if (rowTypes.Count > 0) query = query.Where(x => x.ROWTypeCode != null && rowTypes.Contains(x.ROWTypeCode));
            if (hmcStatuses.Count > 0) query = query.Where(x => hmcStatuses.Contains(x.HMCApiStatus));
            if (createdDateFrom is not null) query = query.Where(x => x.CreatedAt >= createdDateFrom);
            if (createdDateTo is not null) query = query.Where(x => x.CreatedAt <= createdDateTo);
            if (rowId is not null) query = query.Where(x => x.Id == rowId.Value);        // #5772: strROWID "=" exact
            if (!string.IsNullOrWhiteSpace(roId)) query = query.Where(x => x.ROID == roId.Trim());   // #5772: strROID "=" exact
            if (!string.IsNullOrWhiteSpace(plateNo)) query = query.Where(x => x.PlateNo != null && x.PlateNo.Contains(plateNo.Trim()));   // #5772: strPlateNo "like %...%"
            var claims = await query.OrderByDescending(x => x.CreatedAt).Take(500).AsNoTracking().ToListAsync();

            var carIds = claims.Select(x => x.CarID).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cars = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarID)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(frameNo))   // #5772: strFrameNo "like %...%" (khac vinPrefix la StartsWith)
            {
                var frameMatchIds = cars.Where(x => (x.FrameNo ?? "").Contains(frameNo.Trim(), StringComparison.OrdinalIgnoreCase)).Select(x => x.CarID).ToHashSet();
                claims = claims.Where(c => c.CarID != null && frameMatchIds.Contains(c.CarID)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(vinPrefix))
            {
                var matchIds = cars.Where(x => (x.FrameNo ?? "").StartsWith(vinPrefix, StringComparison.OrdinalIgnoreCase)).Select(x => x.CarID).ToHashSet();
                claims = claims.Where(c => c.CarID != null && matchIds.Contains(c.CarID)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(excludeVinPrefix))
            {
                var excludeIds = cars.Where(x => (x.FrameNo ?? "").StartsWith(excludeVinPrefix, StringComparison.OrdinalIgnoreCase)).Select(x => x.CarID).ToHashSet();
                claims = claims.Where(c => c.CarID == null || !excludeIds.Contains(c.CarID)).ToList();
            }
            var dealerCodesUsed = claims.Select(x => x.DealerCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodesUsed.Contains(x.DealerCode)).AsNoTracking().ToListAsync();
            if (warrantyStaff.Count > 0)
            {
                var staffDealerCodes = dealers.Where(d => d.WarrantyStaffInCharge != null && warrantyStaff.Contains(d.WarrantyStaffInCharge)).Select(d => d.DealerCode).ToHashSet();
                claims = claims.Where(c => c.DealerCode != null && staffDealerCodes.Contains(c.DealerCode)).ToList();
            }
            var claimIds = claims.Select(x => x.Id).ToList();
            var svcItems = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId)).AsNoTracking().ToListAsync();
            var partItems = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId)).AsNoTracking().ToListAsync();
            // #978: nguồn `td.*, ro.RONo, ro.StartDate, ro.FinishedDate, ro.FrameNo, ro.PlateNo, ro.BatteryNo,
            // ro.SerialNo, ro.WarrantyExpiresDate, car.CusConfirmedWarrantyDate` — port cũ chỉ lấy FrameNo qua xe,
            // bỏ sót toàn bộ cụm ngày/PT ở cấp LỆNH SỬA (RepairOrder) này.
            var roNos = claims.Where(x => x.RONo != null).Select(x => x.RONo!).Distinct().ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo)).AsNoTracking().ToListAsync();
            // #979: nguồn nối thêm `smstrwt` (tên loại BCBH), `smpt` (mã+tên PT LỖI qua `td.PartIDError`),
            // và hai bảng tạm CVC/PTC (dòng CÔNG/PT được đánh dấu "chính" của đề nghị) — 5 cụm cột port cũ
            // chưa từng ghép dù entity liên quan đã có sẵn từ trước (#369/#396).
            var rowTypeMasterList = await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partIdsError = claims.Where(x => x.PartIDError != null).Select(x => x.PartIDError!).Distinct().ToList();
            var errorParts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIdsError.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            // #984: nguồn còn trả riêng "Lấy ra log" (`Ser_ROWarrantyReportTransaction … and rt.CurrentStatus <> 'PEND'`)
            // trong CÙNG DataSet — port cũ có endpoint riêng (`ServiceWarrantyClaimTransactions`) nhưng chưa từng
            // nhúng vào chính #895 khi `includeDetail=true`.
            var claimTransactions = includeDetail
                // merge: doc tu bang THUC SU duoc ghi (ban twin ServiceWarrantyClaimTransaction chua tung co dong INSERT)
                ? await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId) && x.CurrentStatus != "PEND").AsNoTracking().ToListAsync()
                : new List<WarrantyClaimTransaction>();
            static string? WarrantyStatusText(string? code) => code switch
            {
                "SENT" => "Chờ xem xét", "PEND" => "Chưa gửi", "CONF" => "Chờ duyệt",
                "ACCE" => "Chấp thuận B.H", "REJ" => "Không duyệt", "REVERT" => "HTC Hoàn trả",
                _ => null,
            };

            var items = claims.Select(c =>
            {
                var car = c.CarID is null ? null : cars.FirstOrDefault(x => x.CarID == c.CarID);
                var dealer = c.DealerCode is null ? null : dealers.FirstOrDefault(x => x.DealerCode == c.DealerCode);
                var ro = c.RONo is null ? null : ros.FirstOrDefault(x => x.RONo == c.RONo);   // #978
                var svc = svcItems.Where(x => x.ClaimId == c.Id);
                var parts = partItems.Where(x => x.ClaimId == c.Id);
                // Vi FIX: CUNG MOT cong thuc cho tong lan chi tiet — Mini VAT la decimal khong-null nen khong
                // dinh bug NULL cua nguon, nhung van cong DU moi dong (khong dung SUM co the bo qua NULL nhu nguon).
                var totalAmount = svc.Sum(x => x.Factor * x.Price * (1 + x.VAT / 100m))
                    + parts.Sum(x => x.Factor * x.Price * x.Quantity * (1 + x.Vat / 100m));
                // #979: `rsvCVC`/`rspPTC` nguồn KHÔNG group theo dòng nào là "chính" — inner join theo ROWID nên
                // nếu có NHIỀU dòng CVC/PTC thì kết quả nhân bản dòng claim (1 claim ra nhiều dòng SQL); port ở
                // đây lấy dòng ĐẦU (tương đương hành vi hiển thị "1 dòng đại diện" mà báo cáo chấp thuận đã dùng).
                var cvc = svc.FirstOrDefault(x => x.ROWSerType == "CVC");
                var ptc = parts.FirstOrDefault(x => x.RowPartType == "PTC");
                var rowType = (c.ROWTypeCode is null && c.ROWTypeDtlCode is null) ? null
                    : rowTypeMasterList.FirstOrDefault(x => x.ROWTypeCode == c.ROWTypeCode && x.ROWTypeDtlCode == c.ROWTypeDtlCode);
                var errorPart = c.PartIDError is null ? null : errorParts.FirstOrDefault(x => x.PartID == c.PartIDError);
                return new
                {
                    c.ROWNo, c.ROWTypeCode, c.DealerCode, dealerName = dealer?.DealerName,
                    warrantyStaffInCharge = dealer?.WarrantyStaffInCharge,   // #977
                    dealerInactive = dealer is null || dealer.Status != "1",   // #895: vs INNER JOIN + DealerStatus=1 cua nguon
                    carMissing = car is null,                                  // #895: vs INNER JOIN ser_car cua nguon
                    c.RONo, c.WarrantyStatus, c.HMCApiStatus, c.ClmRcptNo, totalAmount, c.CreatedAt,
                    warrantyStatusText = WarrantyStatusText(c.WarrantyStatus),   // #979
                    rowTypeName = rowType?.ROWTypeName, rowTypeDtlName = rowType?.ROWTypeDtlName,   // #979
                    partCodeError = errorPart?.PartCode, partNameError = errorPart?.PartName,   // #979
                    serIdCvc = cvc?.SerID, serCodeCvc = cvc?.SerCode, bulletinIdCvc = cvc?.BulletinID,   // #979
                    partIdPtc = ptc?.PartCode,   // #979: nguồn PTC chỉ trả PartID+PartCode, không có tên riêng
                    frameNo = car?.FrameNo, warrantyRegistrationDate = c.WarrantyRegistrationDate,
                    // #978: cụm ngày/PT cấp LỆNH SỬA — nguồn lấy từ `ro.*`, không phải từ xe/claim.
                    roStartDate = ro?.StartDate, roFinishedDate = ro?.FinishedDate, roPlateNo = ro?.LicensePlate,
                    roBatteryNo = ro?.BatteryNo, roSerialNo = ro?.SerialNo, roWarrantyExpiresDate = ro?.WarrantyExpiresDate,
                    cusConfirmedWarrantyDate = car?.CusConfirmedWarrantyDate,
                    // #980: khối Detail nguồn (`zzzzClauseSelect_ROWarrantyDetail`) còn trả `AMOUNTBEFOREVAT` (khác
                    // `AMOUNT` đã có) + `BulletinID` (dòng công) + `FlagMainPart` (dòng PT, khác `RowPartType`/PTC ở #979).
                    // #984: "Lấy ra log" — nguồn loại CurrentStatus='PEND' (bước tạo mặc định, không đáng xem lại).
                    transactions = includeDetail ? claimTransactions.Where(x => x.ClaimId == c.Id)
                        .Select(x => new { x.Creator, x.CreatedDate, x.CurrentStatus, x.Note }) : null,
                    serviceItems = includeDetail ? svc.Select(x => new { x.SerCode, x.Factor, x.Price, x.VAT, x.BulletinID,
                        amountBeforeVat = x.Factor * x.Price, amount = x.Factor * x.Price * (1 + x.VAT / 100m) }) : null,
                    partItems = includeDetail ? parts.Select(x => new { x.PartCode, x.Quantity, x.Factor, x.Price, x.Vat, x.FlagMainPart,
                        amountBeforeVat = x.Factor * x.Price * x.Quantity, amount = x.Factor * x.Price * x.Quantity * (1 + x.Vat / 100m) }) : null,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                onlyExistsOnMachine150_895 = "#895: Ser_ROWarrantyReportHTC_Get_New20230417 — BizCarSv.WarrantyReport.cs:17780 (426 dong). Hang doi 29",
                totalAmountMissesNullVatLines = "TONG TIEN THIEU BAO VE NULL VAT MA CHI TIET THI CO: #tbl_rsv/#tbl_rsp tinh Factor*Price+Factor*Price*VAT*0.01 KHONG kiem VAT is null; khoi Detail (ServiceItems/PartItem) tinh CUNG khai niem nhung CO guard (case when VAT is null or VAT=0 then Factor*Price else ...). Mot dong VAT NULL bi SUM() LOAI KHOI TONG (SQL Server bo qua NULL trong SUM) => TotalAmount THIEU dung phan dong do, trong khi bang chi tiet ngay ben canh van hien du",
                innerJoinsHideClosedDealerHistory = "HAI inner join LAM CLAIM CU CUA DAI LY DA DONG BIEN MAT KHOI MAN HTC: inner join ser_car (xe bi xoa => mat claim) va inner join Mst_Dealer ... and DealerStatus = 1 (dai ly NGUNG hoat dong => MOI claim lich su cua dai ly do bien mat khoi man xem cua HANG, ke ca claim da duyet tu nhieu nam truoc). Ho #410, hau qua nang hon vi day la man tong hop cua HANG",
                htcrownoAcceOnlyIsIntentional = "AM TINH: zzB_tbl_..._HTCROWNo truyen cung ACCE — HTCROWNo chi ton tai cho claim da CHAP THUAN, cac trang thai khac NULL la DUNG THIET KE, khong phai bug",
            });
        }).RequireAuthorization();

        // #5908 FrmWarrantyReportHTC_HTMV_Search/_RLU_Search/_RLUU_Search (Views/Warranty) gọi các biến thể
        //   `Ser_ROWarrantyReportHTMV_Get`/`_HTC_RLU_Get`/`_HTC_RLUU_Get` (BizCarSv.WarrantyReport.cs:15276+) —
        //   CÙNG bảng `Ser_ROWarrantyReport` đã port ở đây, chỉ khác: (a) luôn ép cứng `car.FrameNo like 'RLU%'`
        //   (không phải tham số người dùng — khoá cứng theo dòng xe) + (b) lọc khoảng ngày CreatedDate
        //   + (c) hiển thị thêm DealerName/TotalAmount. Đơn-giản-hoá-có-chủ-đích: KHÔNG tách route riêng cho
        //   3 biến thể VIN-prefix (RLU/RLUU/HTMV dùng chung logic, chỉ khác tiền tố ép cứng) — client gọi
        //   `vin=RLU` (Contains, gần đúng LIKE 'RLU%') để mô phỏng; đã thêm 2 gap THẬT dùng chung cho mọi
        //   biến thể: `fromDate`/`toDate` (lọc CreatedDate, srr.CreatedDate nguồn) + `dealerName` trong output
        //   (join `db.Dealers`, nguồn join `Mst_Dealer dl`). TotalAmount đã có sẵn field `Amount` denorm.
        app.MapGet("/api/warrantyclaims", async (AppDbContext db, ITenantContext t, string? status, string? plate,
            string? vin, string? dealer, string? roId, string? rowId, string? isGetDetail, string? scope,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var useMasterCar = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            // #466: hai bộ lọc chính của lối vào theo lệnh sửa chữa (nguồn so BẰNG, không LIKE).
            if (!string.IsNullOrWhiteSpace(roId)) q = q.Where(x => x.ROID == roId!.Trim());
            if (!string.IsNullOrWhiteSpace(rowId)) q = q.Where(x => x.ROWNo == rowId!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.WarrantyStatus == status);
            // #5908: khoảng ngày tạo (srr.CreatedDate nguồn, FrmWarrantyReportHTC_HTMV_Search/_RLU(U)_Search).
            if (fromDate is not null) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate is not null) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            // #470: nhánh kho lọc trên DANH MỤC XE, nhánh chính lọc trên ẢNH CHỤP của lệnh.
            if (useMasterCar)
            {
                if (!string.IsNullOrWhiteSpace(plate))
                {
                    var carIdsByPlate = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                        && c.PlateNo != null && c.PlateNo.Contains(plate!) && c.CarID != null)
                        .Select(c => c.CarID!).ToListAsync();
                    q = q.Where(x => x.CarID != null && carIdsByPlate.Contains(x.CarID));
                }
                if (!string.IsNullOrWhiteSpace(vin))
                {
                    var carIdsByVin = await db.ServiceCars.Where(c => c.OrgId == t.OrgId
                        && c.FrameNo.Contains(vin!) && c.CarID != null)
                        .Select(c => c.CarID!).ToListAsync();
                    q = q.Where(x => x.CarID != null && carIdsByVin.Contains(x.CarID));
                }
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(plate)) q = q.Where(x => x.PlateNo != null && x.PlateNo.Contains(plate!));
                if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.Vin != null && x.Vin.Contains(vin!));
            }
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ROWNo, x.DealerCode, x.RONo, x.Vin, x.PlateNo, x.WarrantyType, x.PartCode, x.Description, x.Amount, x.WarrantyStatus, x.HMCApiStatus, x.SyncHMCDateTime, x.ClmRcptNo, x.HMCApiQtyA, x.ClmNoSrl, x.HtcNote, x.WarrantySerCode, x.ApprovedDate,
                x.Creator, x.Assistant, x.CusID, x.CusName, x.CusAddress, x.CusTel, x.CheckInDate, x.StartDate, x.FinishedDate, x.CusRequest, x.CarStatus,   // #412
                x.NaturalCode, x.CauseCode, x.Km, x.CarID, x.ROWTID, x.ErrorCodePN, x.ErrorCodeCD, x.PartIDError, x.CreatedAt, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.ApprovedBy,
                x.FlagReadySend,   // #425
                 
                // #302 §12: cột mới có mặt ở CẢ GET lẫn POST
                x.ROID,
                // #369 §12: hai ma phan loai quyet dinh AP LUAT DUYET NAO
                x.ROWTypeCode, x.ROWTypeDtlCode,
                // #322 §12: bản chụp khách + xe (ghi bởi _Update_V2)
                x.ModelID, x.BatteryNo, x.SerialNo,
                x.WarrantyRegistrationDate, x.WarrantyExpiresDate, x.WarrantyKM, x.Note,
                x.UpdatedAt,   // #1306 §12
            }).ToListAsync();
            // #5908: tên đại lý (nguồn `inner join Mst_Dealer dl on dl.DealerCode = td.DealerCode`).
            var dealerNameByCode = await db.Dealers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.DealerCode, x.DealerName }).ToDictionaryAsync(x => x.DealerCode, x => x.DealerName);
            var withLabel = items.Select(i => new
            {
                i.Id, i.ROWNo, i.DealerCode,
                dealerName = i.DealerCode != null && dealerNameByCode.TryGetValue(i.DealerCode, out var dn) ? dn : null,   // #5908
                i.RONo, i.Vin, i.PlateNo, i.WarrantyType, i.PartCode,
                i.Description, i.Amount, i.WarrantyStatus,
                warrantyStatusText = warrantyClaimStatusNames.TryGetValue(i.WarrantyStatus, out var wn) ? wn : null,
                i.HMCApiStatus, i.SyncHMCDateTime, i.ClmRcptNo, i.HMCApiQtyA, i.ClmNoSrl, i.HtcNote,
                i.WarrantySerCode, i.ApprovedDate,
                i.ROID, i.CusID, i.CarID, i.Creator, i.Assistant, i.Km, i.CheckInDate, i.FinishedDate,
                i.ROWTypeCode, i.ROWTypeDtlCode,
                i.CusName, i.CusAddress, i.CusTel, i.ModelID, i.BatteryNo, i.SerialNo,
                i.WarrantyRegistrationDate, i.WarrantyExpiresDate, i.WarrantyKM, i.Note,
                i.CusRequest, i.CarStatus, i.NaturalCode, i.CauseCode, i.StartDate, i.ROWTID,
                i.ErrorCodeCD, i.ErrorCodePN, i.FlagReadySend, i.PartIDError, i.ApprovedBy, i.CreatedBy,
                i.LogLUDateTime, i.LogLUBy, i.CreatedAt, i.UpdatedAt,   // #1440 §12
            }).ToList();
            // #466: ba bảng bắt buộc của nguồn (Ser_RO · Ser_Customer · ser_car) — đếm dòng bị nuốt.
            var roNos = await db.RepairOrders.Where(x => x.OrgId == t.OrgId).Select(x => x.RONo).ToListAsync();
            var cusCodes = await db.ServiceCustomers.Where(x => x.OrgId == t.OrgId).Select(x => x.CusCode).ToListAsync();
            var carIds = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CarID != null)
                .Select(x => x.CarID!).ToListAsync();
            var droppedByRequiredMaster = items.Count(i =>
                (i.RONo != null && !roNos.Contains(i.RONo))
                || (i.CusID != null && !cusCodes.Contains(i.CusID))
                || (i.CarID != null && !carIds.Contains(i.CarID)));

            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(i => i.Amount),
                // ===== #466 =====
                droppedByRequiredMaster,
                isGetDetail = isGetDetail,
                dealerScopeForcedInSource = true,
                leftJoinDiesWhenRowTypeFiltered = true,
                // ===== #470 =====
                scope = useMasterCar ? "wh" : "main",
                filterColumnDiffersByScope = true,
                filterColumnNote = "scope=main lọc PlateNo/Vin ẢNH CHỤP trên lệnh (ro.*); scope=wh lọc theo DANH "
                    + "MỤC XE hiện tại (car.*) — đúng nguồn Ser_ROWarrantyReport_Get_WH. Xe đổi biển số thì hai "
                    + "phạm vi cho kết quả khác nhau.",
                whBranchMissing = new[] { "loc ROWTypeCode", "loc ROWTID", "ten phu tung loi (Ser_MST_Part)",
                    "order by ROWRTransactionID", "left join dich vu/phu tung/Btl_Bulletin" },
                carOwnerJoinInconsistentAcrossScreens = true,
                carOwnerJoinNote = "Ser_ROWarrantyReport_Get_New20230417 ĐÃ BỎ vế `td.cusID = car.CusID` "
                    + "(comment 2022-05-23: khách không bắt buộc phải giống nhau), nhưng Ser_RO_GetWarranty_V2"
                    + "_New20230417 (#460) VẪN GIỮ vế đó ⇒ hai màn cho kết quả khác nhau khi xe đã sang tên.",
                pending = items.Count(i => i.WarrantyStatus == "PEND"), sent = items.Count(i => i.WarrantyStatus == "SENT"),
                accepted = items.Count(i => i.WarrantyStatus == "ACCE"), rejected = items.Count(i => i.WarrantyStatus == "REJ"),
                confirmed = items.Count(i => i.WarrantyStatus == "Confirmed"), reverted = items.Count(i => i.WarrantyStatus == "Reverted"),
                items = withLabel });
        }).RequireAuthorization();


        // Đại lý tạo báo cáo/đề nghị bảo hành = `Ser_ROWarrantyReport_Create_20220218` (BizCarSv.WarrantyReport.cs:2015; WS LIVE;
        //   client SerROWarrantyReportSerivce.Create_V2). Thứ tự guard nguồn:
        //   (1) RO đã có báo cáo BH ⇒ Ser_WarrantyReportCode_Exist (CheckROExistROWarrantyReport :147);
        //   (2) ROWTID rỗng ⇒ _Create_InvalidROWTID; không có trong Ser_MST_ROWarrantyType ⇒ _Update_InvalidROWTID (mã nguồn dùng _Update_);
        //   (3) ErrorCodePN rỗng ⇒ _InvalidErrorCodePN; (4) ErrorCodeCD rỗng ⇒ _InvalidErrorCodeCD;
        //   (5) PartIDError có ⇒ phải là Ser_MST_Part FlagInTST='1'; rỗng CHỈ được khi ROWTypeDtlCode ∈ {A,B,C} ⇒ _InvalidPartIDError.
        //   WarrantyStatus = PEND; StartDate cắt về ngày; chỉ ghi tham số khác rỗng; CreatedDate/By + LogLU*.
        //   ROWTID ở MiniHTC: khớp ROWarrantyType.ROWTID hoặc Id (nguồn là khoá identity). Guard cũ "cần VIN hoặc biển số" + Amount ≥ 0
        //   của MiniHTC giữ lại. 📌 NỢ: Note nguồn ghi vào Ser_ROWarrantyReportTransaction (lịch sử) — chưa có bảng; dòng công việc
        //   (Ser_ROWarrantyReportServiceItems, luật đúng 1 CVC thuộc master BH) — cụm sau.
        app.MapPost("/api/warrantyclaims", async (WarrantyClaimDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin) && string.IsNullOrWhiteSpace(dto.PlateNo))
                return Results.BadRequest(new { error = "Cần số khung (VIN) hoặc biển số." });
            if (dto.Amount < 0) return Results.BadRequest(new { error = "Số tiền bảo hành không được âm." });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            var roNo = S(dto.RONo)?.ToUpperInvariant();
            if (roNo != null && await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo))
                return Results.BadRequest(new { error = $"RO {roNo} đã có báo cáo bảo hành.", code = "Ser_WarrantyReportCode_Exist" });
            var rowtid = S(dto.ROWTID);
            if (rowtid is null) return Results.BadRequest(new { error = "Chưa chọn loại báo cáo bảo hành (ROWTID).", code = "Ser_WarrantyReport_Create_InvalidROWTID" });
            var wtype = (await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).FirstOrDefault(x => x.ROWTID == rowtid || x.Id.ToString() == rowtid);
            if (wtype is null) return Results.BadRequest(new { error = "Không tìm thấy loại BCBH hoặc loại chi tiết BH!", code = "Ser_WarrantyReport_Update_InvalidROWTID", ROWTID = rowtid });
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi PN.", code = "Ser_WarrantyReport_Create_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi CD.", code = "Ser_WarrantyReport_Create_InvalidErrorCodeCD" });
            var partErr = S(dto.PartIDError);
            if (partErr != null)
            {
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partErr && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = "Không tìm thấy phụ tùng lỗi hoặc phụ tùng lỗi không phải phụ tùng TST!", code = "Ser_WarrantyReport_Create_InvalidPartIDError", PartIDError = partErr });
            }
            else if (wtype.ROWTypeDtlCode is not ("A" or "B" or "C"))
                return Results.BadRequest(new { error = "Chưa nhập phụ tùng lỗi (chỉ loại chi tiết A/B/C được bỏ trống).", code = "Ser_WarrantyReport_Create_InvalidPartIDError", wtype.ROWTypeDtlCode });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // #415 ROWNo nguồn = SỐ RO (FrmWarrantyReport.cs:1434 truyền `RONo // as ROWNo`; mỗi RO chỉ 1 báo cáo ⇒ duy nhất).
            //   Không có RO (MiniHTC cho phép) ⇒ "BH-" + DealerCode + "-" + yyMMdd + "-" + NNN thay cho "WC"+giờ (trùng cùng giây).
            var bhDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var bhPat = CmSeq.Pattern("BH-", bhDealer);
            var no = S(dto.ROWNo) ?? roNo ?? CmSeq.Next(await db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.ROWNo.StartsWith(bhPat)).Select(x => x.ROWNo).ToListAsync(), bhPat);
            if (await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.ROWNo == no))
                return Results.BadRequest(new { error = $"Số báo cáo bảo hành {no} đã tồn tại.", code = "Ser_WarrantyReportCode_Exist" });
            var c = new ServiceWarrantyClaim { OrgId = t.OrgId, ROWNo = no, DealerCode = dto.DealerCode, RONo = roNo,
                ROWTypeCode = dto.ROWTypeCode, ROWTypeDtlCode = dto.ROWTypeDtlCode,   // #369 §12
                Vin = dto.Vin, PlateNo = dto.PlateNo, WarrantyType = dto.WarrantyType, PartCode = dto.PartCode, Description = dto.Description,
                Amount = dto.Amount, WarrantyStatus = "PEND", WarrantySerCode = dto.WarrantySerCode,
                Creator = S(dto.Creator), Assistant = S(dto.Assistant), CusID = S(dto.CusID), CusName = S(dto.CusName), CusAddress = S(dto.CusAddress), CusTel = S(dto.CusTel),
                CheckInDate = dto.CheckInDate, StartDate = dto.StartDate?.Date, FinishedDate = dto.FinishedDate, CusRequest = S(dto.CusRequest), CarStatus = S(dto.CarStatus),
                NaturalCode = S(dto.NaturalCode), CauseCode = S(dto.CauseCode), Km = S(dto.Km), CarID = S(dto.CarID), ROWTID = rowtid,
                ErrorCodePN = S(dto.ErrorCodePN), ErrorCodeCD = S(dto.ErrorCodeCD), PartIDError = partErr, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                // merge session-a #302/#322: bản chụp xe + ROID
                ROID = dto.ROID, ModelID = dto.ModelID, BatteryNo = dto.BatteryNo, SerialNo = dto.SerialNo,
                WarrantyRegistrationDate = dto.WarrantyRegistrationDate, WarrantyExpiresDate = dto.WarrantyExpiresDate, WarrantyKM = dto.WarrantyKM,
                FlagReadySend = S(dto.FlagReadySend), Note = S(dto.Note) };
            db.ServiceWarrantyClaims.Add(c); await db.SaveChangesAsync();
            if (S(dto.Note) is { } noteNew)   // #413 ProcessSaveSerROWarrantyReportTransaction(ROWID, Creator, PEND, Note)
            { db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction { OrgId = t.OrgId, ClaimId = c.Id, Creator = c.Creator, Note = noteNew, CurrentStatus = "PEND", CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who }); await db.SaveChangesAsync(); }
            return Results.Ok(new { c.Id, c.ROWNo, c.WarrantyStatus });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/hmcapistatuses", () => Results.Ok(new
        {
            statuses = hmcApiStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Trục ĐỘC LẬP với Status duyệt nội bộ; nguồn set 'P' ngay khi tạo đề nghị."
        })).RequireAuthorization();


        // Ghi kết quả đồng bộ HMC (bộ đẩy API gọi lại sau khi có phản hồi của hãng).
        // ===== 🔴🔴🔴 #778 `Ser_ROWarrantyReport_SendHMC` / `_SendHMC_Auto` — HAI MÁY CHẠY HAI LOGIC KHÁC NHAU =====
        // Trả nợ mở ở #695 ("cặp `Ser_ROWarrantyReport_*` KHÔNG dùng cách bỏ bộ lọc ngày — phải kiểm riêng").
        // Vỏ bọc: `_SendHMC` `WarrantyReport.cs:22782-22911` md5 `6796f1ad` (119 dòng) · `_SendHMC_Auto` `:22912-23124`
        // md5 `7647e931` (191 dòng) — **hàm cuối file**, phải dùng công thức có fallback `[ -z "$E" ] && E=$((L+1))`
        // (không có fallback thì md5 ra `d41d8cd9` = md5 của chuỗi rỗng — bẫy đã gặp ở #724/#729).
        //
        // 🔴🔴🔴 **BƯỚC 3B LÒI RA CHÊNH LỆCH NGHIỆP VỤ THẬT GIỮA HAI MÁY — KHÔNG PHẢI KHOẢNG TRẮNG**
        //   `BizCarSv.WarrantyReport.cs`: laptop **23124** dòng · máy 150 **23646** dòng (chênh **522**).
        //   Định vị theo TÊN trên từng máy:
        //     laptop: `Ser_ROWarrantyReport_SendHMCX` `:9149` — và **chỉ có bản này**;
        //     150   : `…SendHMCX` `:9149` **và** `…SendHMCX_**20260227**` `:9659` ← **laptop KHÔNG có**.
        //   Quan trọng hơn là **ai gọi bản nào**:
        //     laptop `:22835` và `:23015` → gọi `Ser_ROWarrantyReport_SendHMCX(` (bản cũ)
        //     150    `:23356` và `:23537` → gọi `Ser_ROWarrantyReport_SendHMCX_**20260227**(` (bản mới)
        //   ⇒ **Cùng tên hàm public, cùng nghiệp vụ "đẩy báo cáo bảo hành sang HMC", nhưng thân thật KHÁC NHAU tuỳ máy.**
        //     Đây là chênh lệch **nghiệp vụ**, và nó nằm đúng ở đường gửi dữ liệu sang **hãng**.
        //   ⇒ 📌 **NỢ**: chưa biết bản nào đang chạy trên môi trường thật. Port dưới đây theo bản **150** (mới hơn, và
        //     máy 150 là máy dev chính), nhưng ghi cờ để không ai tưởng đã chốt.
        //
        // 🔴🔴🔴 **BẢN 150 (`…_20260227`): GUARD NGƯỢC HẲN VỚI COMMENT NGAY TRÊN NÓ**
        //     `//Nếu BCBH đã gửi HMC thành công thì **không cho gửi lại**`
        //     `if (!StringUtils.StringEqual(strHMCApiStatus, TConst.HMCApiStatus.**Success**))`
        //     `{ … throw …_SendHMCX_HMCApiStatusNotMatch; }`
        //   Đọc đúng: **ném lỗi khi trạng thái KHÁC `Success`** ⇒ **chặn đúng những ca cần gửi** (`Pending` = chưa gửi,
        //     `Fail` = gửi lỗi cần gửi lại), và **cho gửi lại** đúng ca đã thành công — tức **ngược hoàn toàn** ý định.
        //   ⚪⚪ **Chính thông báo lỗi của nó xác nhận điều đó**: khối `alParamsCoupleError` ngay trên `throw` ghi
        //     `"Check.HMCApiStatusListToCheck", string.Format("{0},{1}", TConst.HMCApiStatus.**Pending**, TConst.HMCApiStatus.**Fail**)`
        //     ⇒ **danh sách hợp lệ mà tác giả tự khai là `{Pending, Fail}`** ⇒ điều kiện đúng phải là
        //     `if (status NOT IN {Pending, Fail}) throw`. Không cần suy đoán: **guard và thông báo của chính nó mâu thuẫn nhau**.
        //
        // ⚪⚪ **ÂM TÍNH — `if (strHMCApiStatus != TConst.Stage.Approved)` ở BẢN LAPTOP KHÔNG phải bug hành vi**
        //   Thoạt đọc là so `HMCApiStatus` với hằng thuộc lớp **`Stage`** — hai miền giá trị khác nhau ⇒ tưởng điều kiện luôn đúng.
        //   Mở cả hai lớp hằng (`Const.Main.cs`): `HMCApiStatus.Pending = "**P**"` · `Success = "**A**"` · `Fail = "**R**"`;
        //     `Stage.Approved = "**A**"` ⇒ **tình cờ CÙNG giá trị "A"** ⇒ `!= Stage.Approved` **thực chất** là
        //     `!= HMCApiStatus.Success` ⇒ **đúng ý nghiệp vụ**.
        //   ⇒ Không phải bug hành vi, mà là **bug bảo trì**: đổi `Stage.Approved` sang giá trị khác là logic HMC vỡ câm.
        //     Đúng tinh thần "HẰNG ≠ GIÁ TRỊ" — mở ra mới biết hai lớp hằng khác nhau **tình cờ trùng giá trị**.
        // 🔴 **BẢN CŨ VÀ BẢN MỚI YÊU CẦU HAI TRẠNG THÁI ĐẦU VÀO KHÁC NHAU**:
        //     laptop: `CheckExistROWarrantyReport(…, Ser_WarrantyReport_Status.**Accepted**, …)`  (`ACCE`)
        //     150   : `CheckExistROWarrantyReport(…, Ser_WarrantyReport_Status.**Confirmed**, …)` (`CONF`)
        //   ⇒ Cùng một nút "gửi HMC": máy này đòi báo cáo **đã được chấp nhận**, máy kia đòi **đang chờ duyệt**.
        // ⚪ Bản laptop **không có** guard chặn gửi trùng — chỉ đọc `strHMCApiStatus` rồi ghi chú
        //   `//Nếu đã duyệt BCBH lần 1 và gửi thành công. thì các lần duyệt và gửi lại BCBH vẫn lưu thông tin lần 1`
        //   ⇒ bản cũ **cố ý cho gửi lại**; bản mới định thêm guard nhưng **viết ngược**.
        // TWIN: bản LIVE trên máy 150 là `Ser_ROWarrantyReport_SendHMCX_20260227` — bản laptop KHÔNG có hàm này.
        // 🔴 JOB QUÉT ứng viên đẩy HMC — port từ bản biz CHỈ CÓ TRÊN MÁY 150 (WarrantyReport.cs:23477-23505).
        // Bản laptop lọc `WarrantyStatus = 'ACCE'` (Accepted) và KHÔNG lọc hãng bảo hành; bản 150 đổi thành
        // trạng thái Confirmed + CHỈ hãng HMC/HTMV. Port cũ không có job này ⇒ không có cách lấy danh sách cần đẩy.
        app.MapGet("/api/warrantyclaims/hmc-pending", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            // Cửa sổ thời gian của nguồn: 3 ngày gần nhất, LÙI THÊM 5 GIỜ.
            // Lý do ghi ngay trong nguồn: "tránh job chạy lâu chạy vào sáng sớm hôm sau ==> bỏ sót BCBH".
            var fromDate = DateTime.Now.AddDays(-3).AddHours(-5).Date;

            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId
                // đại lý test của idocNet — nguồn loại trừ thẳng trong câu SQL
                && x.DealerCode != "VN101"
                // chưa đẩy (P) hoặc chưa có trạng thái đồng bộ
                && (x.HMCApiStatus == "P" || x.HMCApiStatus == "")
                // trạng thái duyệt: bản 150 đổi từ Accepted sang Confirmed
                && x.WarrantyStatus == "CONF"
                // chỉ hãng HMC/HTMV — điều kiện MỚI của bản 150
                && (x.WarrantySerCode == "HMC" || x.WarrantySerCode == "HTMV")
                && x.ApprovedDate != null && x.ApprovedDate >= fromDate);
            if (!string.IsNullOrWhiteSpace(dealer)) qy = qy.Where(x => x.DealerCode == dealer);

            var items = await qy.OrderBy(x => x.Id).Select(x => new
            {
                x.Id, x.ROWNo, x.DealerCode, x.RONo, x.Vin, x.PlateNo, x.WarrantySerCode,
                x.WarrantyStatus, x.HMCApiStatus, x.HMCApiQtyA, x.ClmNoSrl, x.ApprovedDate,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, fromDate = fromDate.ToString("yyyy-MM-dd"), items });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id}/hmcsync", async (
            long id, WarrantyHmcSyncDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });
            var target = (dto.ToStatus ?? "").Trim().ToUpperInvariant();
            if (!hmcApiStatusNames.ContainsKey(target))
                return Results.BadRequest(new { error = $"Trạng thái hợp lệ: {string.Join(", ", hmcApiStatusNames.Keys)}" });

            // 🔴 Guard MỚI của bản _20260227: chỉ đẩy HMC khi đề nghị đang ở trạng thái duyệt "CONF"
            // (`CheckExistROWarrantyReport(..., Ser_WarrantyReport_Status.Confirmed, ...)`).
            if (c.WarrantyStatus != "CONF")
                return Results.BadRequest(new { error = $"Chỉ đẩy HMC khi đề nghị ở trạng thái CONF (đang: {c.WarrantyStatus})." });

            // Guard: đã gửi THÀNH CÔNG ("A") thì KHÔNG gửi lại.
            // ⚠️ Ở nguồn, ĐIỀU KIỆN CODE và COMMENT/tham số lỗi MÂU THUẪN nhau:
            //    comment + `HMCApiStatusListToCheck` ghi hợp lệ = "Pending,Fail" (chỉ cho gửi khi P hoặc R),
            //    nhưng biểu thức lại là `if (status != Success) throw`.
            //    Port theo COMMENT + danh sách hợp lệ vì đó mới khớp nghiệp vụ "đã gửi thành công thì thôi".
            //    ĐÃ FLAG trong sổ theo dõi để người xác nhận — không tự quyết là bug của nguồn.
            if (c.HMCApiStatus == "A")
                return Results.BadRequest(new { error = "Đề nghị đã đồng bộ thành công sang HMC, không gửi lại." });

            c.HMCApiStatus = target;
            c.SyncHMCDateTime = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.ClmRcptNo)) c.ClmRcptNo = dto.ClmRcptNo.Trim();

            if (target == "A")
            {
                // Chỉ lần gửi THÀNH CÔNG mới tăng đếm (nguồn: `HMCApiQtyA = iHMCApiQtyACur`).
                var previousSuccess = c.HMCApiQtyA;   // số lần đã gửi thành công TRƯỚC lần này
                c.HMCApiQtyA = previousSuccess + 1;
                // Từ lần đẩy THỨ 2 trở đi: đổi "-" trong số serial claim thành chữ cái theo số lần đã gửi.
                // Lần 1 giữ nguyên; lần 2 = A; lần 3 = B…
                var serial = (dto.ClmNoSrl ?? c.ClmNoSrl ?? "").Trim();
                if (serial.Length > 0)
                    c.ClmNoSrl = previousSuccess > 0 ? serial.Replace("-", ResendSuffixLetter(previousSuccess)) : serial;
            }

            c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                c.Id, c.HMCApiStatus, statusName = hmcApiStatusNames[target],
                c.SyncHMCDateTime, c.ClmRcptNo, c.HMCApiQtyA, c.ClmNoSrl
            });
        }).RequireAuthorization();


        // #394: trả bảng nhãn trạng thái theo MÀN. Mặc định `biz`; `?screen=approve` cho hộp thoại duyệt.
        app.MapGet("/api/warrantyclaims/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "biz" : screen!.Trim().ToLowerInvariant();
            if (!warrantyClaimStatusNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen phải là biz | approve.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                screens = warrantyClaimStatusNamesByScreen.Keys,
                note = "Cùng SÁU trạng thái nhưng nguồn có TÁM hằng nhãn: Rejected và Reverted mỗi cái hai cách gọi "
                    + "(bản UI của màn duyệt vs bản nghiệp vụ). Giữ cả hai, tách theo màn.",
                divergentCodes = new[] { "Rejected", "Reverted" },
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/rowparttypes", () => Results.Ok(new
        {
            types = rowPartTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Bắt buộc nhập cho mỗi dòng PT; mỗi đề nghị chỉ được ĐÚNG 1 dòng PTC.",
            partOrderTypes = new[] { new { code = "TST", name = "Mua qua đơn đặt TST" }, new { code = "OTHER", name = "Nguồn khác" } },
        })).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/{id}/parts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            // Đọc xong mới tra tên loại: EF không dịch được từ điển rowPartTypeNames nên trước đây API luôn trả 500.
            var rows = await db.WarrantyClaimPartItems.AsNoTracking().Where(x => x.OrgId == t.OrgId && x.ClaimId == id)
                .OrderBy(x => x.Id).ToListAsync();
            var items = rows.Select(x => new
                {
                    x.Id, x.ClaimId, x.PartCode, x.PartName, x.RowPartType, x.PartOrderType, x.PartOrderNo,
                    x.Quantity, x.Price, x.Factor, x.Vat, x.InsurancePrice, x.ExpenseType, x.WarrantyStatus,
                    x.FlagMainPart, x.Note, x.CreatedAt, x.UpdatedAt, x.ApprovedDate, x.ApprovedBy,   // #1448 §12
                    // #1485 §12: ba cot nguon `Ser_ROWarrantyReportPartItems` ma entity Mini thieu.
                    x.PartID, x.PartTypeID, x.PartGroupID,
                    // #1468 §12: nguồn ProcessSaveROWarrantyReportItems (WarrantyReport.cs:169) ghi đủ 4 cột nhật ký
                    // (= strPartnerUserCode) cho dòng PHỤ TÙNG; POST /parts đã ghi nhưng GET này chưa echo ra.
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    rowPartTypeName = rowPartTypeNames.ContainsKey(x.RowPartType) ? rowPartTypeNames[x.RowPartType] : x.RowPartType,
                    amount = x.Quantity * x.Price * x.Factor,
                }).ToList();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(i => i.amount), items });
        }).RequireAuthorization();


        // Thêm 1 dòng phụ tùng vào đề nghị bảo hành — port ĐỦ chuỗi guard của nguồn.
        app.MapPost("/api/warrantyclaims/{id}/parts", async (
            long id, WarrantyClaimPartItemDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Không tìm thấy đề nghị bảo hành." });

            var partCode = (dto.PartCode ?? "").Trim();
            if (partCode.Length == 0) return Results.BadRequest(new { error = "Chưa nhập mã phụ tùng." });

            // Guard 1 (nguồn): loại phụ tùng KHÔNG được trống và phải thuộc PTC/PTTT/VTP.
            var rowPartType = (dto.RowPartType ?? "").Trim().ToUpperInvariant();
            if (rowPartType.Length == 0)
                return Results.BadRequest(new { error = $"PT {partCode} loại phụ tùng không được trống!" });
            if (!rowPartTypeNames.ContainsKey(rowPartType))
                return Results.BadRequest(new { error = $"Loại phụ tùng không hợp lệ (chỉ PTC/PTTT/VTP), nhận: {rowPartType}." });

            // Guard 2 (nguồn, biến bCheckPTC): mỗi đề nghị chỉ được ĐÚNG 1 phụ tùng chính.
            // ⚠️ Nguồn CÓ đoạn bắt buộc phải có PTC nhưng đã COMMENT (dòng ~1285) ⇒ KHÔNG port thành ràng buộc.
            if (rowPartType == "PTC")
            {
                var hasPtc = await db.WarrantyClaimPartItems
                    .AnyAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.RowPartType == "PTC");
                if (hasPtc) return Results.BadRequest(new { error = "Báo cáo bảo hành chỉ có 1 phụ tùng chính!" });
                // #413 nguồn (:960): PTC phải là Ser_MST_Part FlagInTST = '1' ⇒ "{mã} không thuộc danh sách phụ tùng chính!".
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partCode && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = $"{partCode} không thuộc danh sách phụ tùng chính!", code = "Ser_WarrantyReport_Create_InvalidROWPartType" });
            }

            // Guard 3 (nguồn): nguồn gốc phụ tùng bắt buộc và chỉ nhận TST/OTHER.
            var partOrderType = (dto.PartOrderType ?? "").Trim().ToUpperInvariant();
            if (partOrderType.Length == 0)
                return Results.BadRequest(new { error = "Chưa có nguồn gốc phụ tùng!" });
            if (partOrderType != "TST" && partOrderType != "OTHER")
                return Results.BadRequest(new { error = "Nguồn gốc phụ tùng không hợp lệ!" });

            var partOrderNo = (dto.PartOrderNo ?? "").Trim();
            if (partOrderType == "TST")
            {
                // Guard 4 (nguồn): TST thì số đơn hàng bắt buộc.
                if (partOrderNo.Length == 0) return Results.BadRequest(new { error = "Chưa nhập số đơn hàng!" });

                // Guard 5 (nguồn): đơn hàng phải TỒN TẠI và đã được duyệt/hoàn thành, có đúng dòng phụ tùng này.
                var order = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == partOrderNo);
                // 🔴 #237 GUARD CHẾT CÂM (do #234 đổi từ vựng): guard này so với "Approved"/"Finished" trong khi
                //    #234 đã chuyển `OrderPartStatus` sang mã 1 ký tự "A"/"F" ⇒ điều kiện LUÔN ĐÚNG ⇒ **mọi số đơn
                //    hàng TST đều bị báo "không hợp lệ"**. Grep của #234 chỉ tìm `== "Finished"` nên trượt dạng `!=`.
                if (order is null || (order.OrderPartStatus != "A" && order.OrderPartStatus != "F"))
                    return Results.BadRequest(new { error = "Số đơn hàng không hợp lệ!" });
                var line = await db.OrderPartLines
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartId == order.Id && x.PartCode == partCode);
                if (line is null) return Results.BadRequest(new { error = "Số đơn hàng không hợp lệ!" });

                // Guard 6 (nguồn): tổng SL trên MỌI đề nghị bảo hành (trừ đề nghị bị từ chối) phải <= SL duyệt của đơn.
                var usedQty = await db.WarrantyClaimPartItems
                    .Where(x => x.OrgId == t.OrgId && x.ClaimId != id && x.PartOrderType == "TST"
                                && x.PartOrderNo == partOrderNo && x.PartCode == partCode)
                    .Join(db.ServiceWarrantyClaims.Where(w => w.OrgId == t.OrgId && w.WarrantyStatus != "REJ"),
                          x => x.ClaimId, w => w.Id, (x, w) => x.Quantity)
                    .SumAsync();
                if (line.OrderQty < usedQty + dto.Quantity)
                    return Results.BadRequest(new { error = $"Số lượng phụ tùng BCBH phải <= số lượng duyệt của đơn hàng (duyệt {line.OrderQty}, đã dùng {usedQty})." });

                // Guard 7 (nguồn): đơn giá BCBH phải BẰNG đơn giá của đơn hàng.
                if (line.Price != dto.Price)
                    return Results.BadRequest(new { error = $"Đơn giá BCBH và đơn giá của đơn hàng phải bằng nhau (đơn hàng {line.Price})." });
            }

            if (dto.Quantity <= 0) return Results.BadRequest(new { error = "Số lượng phải lớn hơn 0." });
            if (dto.Price < 0) return Results.BadRequest(new { error = "Đơn giá không được âm." });

            var row = new WarrantyClaimPartItem
            {
                OrgId = t.OrgId, ClaimId = id, PartCode = partCode, PartName = dto.PartName,
                RowPartType = rowPartType, PartOrderType = partOrderType,
                PartOrderNo = partOrderNo.Length == 0 ? null : partOrderNo,
                Quantity = dto.Quantity, Price = dto.Price, Factor = dto.Factor <= 0 ? 1 : dto.Factor,
                Vat = dto.Vat, InsurancePrice = dto.InsurancePrice, ExpenseType = dto.ExpenseType,
                WarrantyStatus = dto.WarrantyStatus, FlagMainPart = rowPartType == "PTC" ? "1" : dto.FlagMainPart,
                Note = dto.Note,
                // #1485 §12: ba cot nguon `Ser_ROWarrantyReportPartItems` ma entity Mini thieu.
                PartID = dto.PartID, PartTypeID = dto.PartTypeID, PartGroupID = dto.PartGroupID,
                // #1116 §12: ProcessSaveROWarrantyReportItems ghi đủ 4 cột nhật ký = strPartnerUserCode.
                CreatedDate = DateTime.Now, CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.WarrantyClaimPartItems.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ClaimId, row.PartCode, row.RowPartType, amount = row.Quantity * row.Price * row.Factor });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyclaims/{id}/parts/{lineId}", async (
            long id, long lineId, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.WarrantyClaimPartItems
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.Id == lineId);
            if (row is null) return Results.NotFound(new { error = "Không tìm thấy dòng phụ tùng." });
            db.WarrantyClaimPartItems.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = lineId });
        }).RequireAuthorization();


        // ===== #413 DÒNG CÔNG VIỆC báo cáo bảo hành (Ser_ROWarrantyReportServiceItems) — `ProcessSaveROWarrantyReportItems_20220218` (:738) =====
        //   Mỗi dòng: ROWSerType BẮT BUỘC ("CV{mã} loại công việc không được trống!") ∈ {CVC, CVPSN}; CVC chỉ ĐÚNG 1 ("chỉ có 1 công việc chính!")
        //   và phải thuộc master công việc BH (Ser_MST_Service.FlagWarranty = 1 ⇒ ServiceItemMst.FlagWarranty, #397) ⇒ _InvalidROWSerType.
        //   Luật "có dòng công việc thì PHẢI có 1 CVC" nguồn kiểm lúc Create (gửi cả bảng); MiniHTC thêm từng dòng ⇒ kiểm ở bước Gửi (submit).
        //   BulletinID rỗng hoặc "0" ⇒ không ghi. Factor/Price/VAT/Note/WarrantyStatus chỉ ghi khi có; CreatedDate/By + LogLU*.
        app.MapGet("/api/warrantyclaims/{id}/services", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, ItemID = x.Id, x.ClaimId, x.SerID, x.TypeID, x.Factor, x.Price, x.ActManHour, x.VAT, x.Note, x.ExpenseType, x.WarrantyStatus,
                    x.InsurancePrice, x.BulletinID, x.ROWSerType, x.CreatedDate, x.CreatedBy, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyclaims/{id}/services", async (long id, WarrantyClaimServiceItemDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "Không tìm thấy báo cáo bảo hành." });
            var serId = (dto.SerID ?? "").Trim().ToUpperInvariant();
            if (serId.Length == 0) return Results.BadRequest(new { error = "Chưa chọn công việc." });
            var st = (dto.ROWSerType ?? "").Trim().ToUpperInvariant();
            if (st.Length == 0) return Results.BadRequest(new { error = $"CV{serId} loại công việc không được trống!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            if (st is not ("CVC" or "CVPSN")) return Results.BadRequest(new { error = $"Loại công việc không hợp lệ (CVC/CVPSN), nhận: {st}.", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            if (st == "CVC")
            {
                if (await db.WarrantyClaimServiceItems.AnyAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC"))
                    return Results.BadRequest(new { error = "Báo cáo bảo hành chỉ có 1 công việc chính!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
                if (!await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId && x.SerCode == serId && x.FlagWarranty == "1"))
                    return Results.BadRequest(new { error = $"{serId} không thuộc Mst công việc bảo hành!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            }
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var row = new WarrantyClaimServiceItem
            {
                OrgId = t.OrgId, ClaimId = id, SerID = serId, TypeID = string.IsNullOrWhiteSpace(dto.TypeID) ? null : dto.TypeID.Trim(), Factor = dto.Factor, Price = dto.Price,
                ActManHour = dto.ActManHour, VAT = dto.VAT, Note = string.IsNullOrEmpty(dto.Note) ? null : dto.Note, ExpenseType = string.IsNullOrEmpty(dto.ExpenseType) ? null : dto.ExpenseType,
                WarrantyStatus = string.IsNullOrEmpty(dto.WarrantyStatus) ? null : dto.WarrantyStatus, InsurancePrice = dto.InsurancePrice,
                BulletinID = long.TryParse(dto.BulletinID?.ToString(), out var bidv) && bidv > 0 ? bidv : null, ROWSerType = st, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who
            };
            db.WarrantyClaimServiceItems.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SerID, row.ROWSerType });
        }).RequireAuthorization();


        app.MapDelete("/api/warrantyclaims/{id}/services/{lineId}", async (long id, long lineId, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.Id == lineId);
            if (row is null) return Results.NotFound(new { lineId });
            db.WarrantyClaimServiceItems.Remove(row); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = lineId });
        }).RequireAuthorization();


        // #413 LỊCH SỬ ghi chú/trạng thái (Ser_ROWarrantyReportTransaction).
        app.MapGet("/api/warrantyclaims/{id}/transactions", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, ROWRTransactionID = x.Id, x.ClaimId, x.Creator, x.Note, x.CurrentStatus, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #414 LUỒNG TRẠNG THÁI báo cáo bảo hành — map 1:1 về các hàm nguồn (BizCarSv.WarrantyReport.cs):
        //   submit  ⇒ `Ser_ROWarrantyReportUpdateStatus` (:6998) NewStatus = SENT (đại lý gửi HTC)
        //   revert  ⇒ `Ser_ROWarrantyReportUpdateStatus` NewStatus = REVERT (HTC trả lại — TConst HTCRevert)
        //   review  ⇒ `Ser_ROWarrantyReport_HTCConfirm` (:7230) ⇒ CONF
        //   reject  ⇒ `Ser_ROWarrantyReport_HTCReject` (:9670) ⇒ REJ
        //   approve ⇒ `Ser_ROWarrantyReport_HTCApproved_New20230112` (:7458): WarrantyStatus = tham số (mặc định ACCE; CONF = "đã gửi HMC, chờ duyệt"),
        //             ApprovedDate (phải ≥ CreatedDate ⇒ _HTCApproved_InvalidApproved; rỗng ⇒ nguồn Convert.ToDateTime(null)=MinValue ⇒ cũng lỗi) +
        //             ApprovedBy cho đầu phiếu VÀ từng dòng công việc/phụ tùng; DealerCode/CusRequest/CarStatus/NaturalCode/CauseCode ghi đè khi có.
        //   🔴 Nguồn KHÔNG chặn theo trạng thái hiện tại (mọi hàm chỉ `CheckExistROWarrantyReport` = tồn tại) và Note KHÔNG bắt buộc ⇒ BỎ bảng
        //      chuyển tiếp + "phải ghi lý do" tự đặt của port cũ (guard chặt hơn nguồn). Giữ luật nguồn "phải có 1 CVC" ở submit (#413).
        //   Mọi hành động: LogLU*; có Note ⇒ 1 dòng Ser_ROWarrantyReportTransaction (CurrentStatus = trạng thái mới).
        //   #424 submit/revert (= Ser_ROWarrantyReportUpdateStatus:6998) ⇒ `ProcessUpdateStatusItem` (:3689): WarrantyStatus của MỌI dòng
        //        công việc + phụ tùng = trạng thái mới (chỉ cột này). review/reject/approve KHÔNG gọi hàm đó (dòng giữ trạng thái riêng).
        //   #424 Btl_Bulletin_VIN (`UpdateBulletinDetail`, BizCarSv.Bulletin.cs:4227) cho mỗi bản tin (BulletinID ≠ NULL) trên dòng công việc,
        //        khoá (bản tin, số khung xe của RO):
        //        · SENT (UpdateStatus:7120): dòng VIN phải có ⇒ Blt_Bulletin_NotFound; Status = P, DealerCode = NULL (nguồn truyền strDealer rỗng).
        //        · approve với trạng thái ACCE (HTCApproved_New20230112:7665): phải có ⇒ Blt_Bulletin_NotFound; đã F ⇒ Blt_Bulletin_HTCApproved;
        //          Status = F, DealerCode = đại lý của xe. Ghi LogLU* cho dòng VIN.
        app.MapPost("/api/warrantyclaims/{id}/action", async (long id, WarrantyClaimActionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "Không tìm thấy báo cáo bảo hành.", code = "Ser_WarrantyReport_NotFound" });
            var act = (dto.Action ?? "").Trim().ToLowerInvariant();
            var to = act switch { "submit" => "SENT", "revert" => "REVERT", "review" => "CONF", "reject" => "REJ",
                "approve" => string.IsNullOrWhiteSpace(dto.WarrantyStatus) ? "ACCE" : dto.WarrantyStatus.Trim().ToUpperInvariant(), _ => "" };
            if (to == "") return Results.BadRequest(new { error = "Hành động không hợp lệ (submit/revert/review/reject/approve)." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            if (act == "submit")
            {
                var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).Select(x => x.ROWSerType).ToListAsync();
                if (svcs.Count > 0 && !svcs.Contains("CVC"))
                    return Results.BadRequest(new { error = "Báo cáo bảo hành phải có 1 công việc chính!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            }
            if (act is "submit" or "revert")
            {
                // #424 ProcessUpdateStatusItem: mọi dòng công việc + phụ tùng nhận trạng thái mới.
                foreach (var sv in await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) sv.WarrantyStatus = to;
                foreach (var pt in await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) pt.WarrantyStatus = to;
            }
            if (to == "SENT" && act == "submit" || to == "ACCE" && act == "approve")
            {
                // #424 Btl_Bulletin_VIN theo bản tin trên dòng công việc × số khung xe của RO.
                var bltIds = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.BulletinID != null)
                    .Select(x => x.BulletinID!.Value).Distinct().ToListAsync();
                if (bltIds.Count > 0)
                {
                    var ro = string.IsNullOrWhiteSpace(c.RONo) ? null : await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == c.RONo);
                    var frameNo = (ro?.Vin ?? c.Vin ?? "").Trim().ToUpperInvariant();
                    var bltNos = await db.Bulletins.Where(x => x.OrgId == t.OrgId && bltIds.Contains(x.Id)).Select(x => new { x.Id, x.BulletinNo }).ToListAsync();
                    foreach (var bid in bltIds)
                    {
                        var bno = bltNos.FirstOrDefault(x => x.Id == bid)?.BulletinNo;
                        var bv = bno is null ? null : await db.BulletinVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bno && x.VinNo == frameNo);
                        if (bv is null) return Results.BadRequest(new { error = $"Bản tin {bno ?? bid.ToString()} không áp dụng cho xe {frameNo}.", code = "Blt_Bulletin_NotFound", bulletinID = bid, vinNo = frameNo });
                        if (to == "ACCE" && bv.Status == "F")
                            return Results.BadRequest(new { error = $"Xe {frameNo} đã được duyệt thực hiện bản tin {bno}.", code = "Blt_Bulletin_HTCApproved", bulletinID = bid, vinNo = frameNo });
                        bv.DealerCode = to == "ACCE" ? (string.IsNullOrWhiteSpace(ro?.DealerCode) ? null : ro!.DealerCode) : null;
                        bv.Status = to == "ACCE" ? "F" : "P";
                        bv.LogLUDateTime = now; bv.LogLUBy = who;
                    }
                }
            }
            if (act == "approve")
            {
                var created = (c.CreatedAt).Date;
                if (dto.ApprovedDate is null || created > dto.ApprovedDate.Value.Date)
                    return Results.BadRequest(new { error = $"Ngày duyệt phải ≥ ngày lập báo cáo ({created:yyyy-MM-dd}).", code = "Ser_ROWarrantyReport_HTCApproved_InvalidApproved" });
                var appr = dto.ApprovedDate.Value.Date;
                static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
                if (S(dto.DealerCode) is { } dl) c.DealerCode = dl;
                if (S(dto.CusRequest) is { } cr) c.CusRequest = cr;
                if (S(dto.CarStatus) is { } cs) c.CarStatus = cs;
                if (S(dto.NaturalCode) is { } nc) c.NaturalCode = nc;
                if (S(dto.CauseCode) is { } cc) c.CauseCode = cc;
                c.ApprovedDate = appr; c.ApprovedBy = who;
                foreach (var sv in await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) { sv.ApprovedDate = appr; sv.ApprovedBy = who; sv.LogLUDateTime = now; sv.LogLUBy = who; }
                foreach (var pt in await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) { pt.ApprovedDate = appr; pt.ApprovedBy = who; pt.UpdatedAt = now; }
            }
            c.WarrantyStatus = to;
            if (!string.IsNullOrWhiteSpace(dto.Note)) c.HtcNote = dto.Note;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;
            if (!string.IsNullOrWhiteSpace(dto.Note))
                db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction { OrgId = t.OrgId, ClaimId = c.Id, Creator = string.IsNullOrWhiteSpace(dto.Creator) ? who : dto.Creator.Trim(),
                    Note = dto.Note!.Trim(), CurrentStatus = to, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.WarrantyStatus, c.ApprovedDate, c.ApprovedBy });
        }).RequireAuthorization();


        // #425 SỬA đầu báo cáo BH = `Ser_ROWarrantyReport_Update_V2` (BizCarSv.WarrantyReport.cs:3257). Thứ tự nguồn:
        //   CheckExistROWarrantyReport ⇒ ROWTID rỗng/không có ⇒ Ser_WarrantyReport_Update_InvalidROWTID ⇒ ErrorCodePN/CD rỗng ⇒ _Update_InvalidErrorCodePN/CD
        //   ⇒ PartIDError có thì phải TST, rỗng chỉ khi ROWTypeDtlCode ∈ {A,B,C} ⇒ _Update_InvalidPartIDError.
        //   Ghi: DealerCode + ROID(RONo) LUÔN gán (kể cả rỗng); các cột còn lại chỉ khi khác rỗng (ROWNo, Creator, CreatedDate, Assistant, Cus*, CheckInDate,
        //   FinishedDate, CusRequest, CarStatus, NaturalCode, CauseCode, Km, CreatedBy, CarID, ROWTID, ErrorCodePN/CD, PartIDError, FlagReadySend).
        //   Nguồn KHÔNG ghi LogLU*, KHÔNG chặn theo trạng thái, KHÔNG dùng Note; khối xoá/tạo lại dòng CV/PT đã comment ⇒ dòng sửa qua /services, /parts.
        app.MapPost("/api/warrantyclaims/{id}/update", async (long id, WarrantyClaimUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "Không tìm thấy báo cáo bảo hành.", code = "Ser_WarrantyReport_NotFound" });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            var rowtid = S(dto.ROWTID);
            var wtype = rowtid is null ? null : (await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).FirstOrDefault(x => x.ROWTID == rowtid || x.Id.ToString() == rowtid);
            if (wtype is null) return Results.BadRequest(new { error = "Không tìm thấy loại BCBH hoặc loại chi tiết BH!", code = "Ser_WarrantyReport_Update_InvalidROWTID", ROWTID = rowtid });
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi PN.", code = "Ser_WarrantyReport_Update_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi CD.", code = "Ser_WarrantyReport_Update_InvalidErrorCodeCD" });
            var partErr = S(dto.PartIDError);
            if (partErr != null)
            {
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partErr && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = "Không tìm thấy phụ tùng lỗi hoặc phụ tùng lỗi không phải phụ tùng TST!", code = "Ser_WarrantyReport_Update_InvalidPartIDError", PartIDError = partErr });
            }
            else if (wtype.ROWTypeDtlCode is not ("A" or "B" or "C"))
                return Results.BadRequest(new { error = "Chưa nhập phụ tùng lỗi (chỉ loại chi tiết A/B/C được bỏ trống).", code = "Ser_WarrantyReport_Update_InvalidPartIDError", wtype.ROWTypeDtlCode });
            if (S(dto.ROWNo) is { } rn) c.ROWNo = rn;
            c.DealerCode = S(dto.DealerCode); c.RONo = S(dto.RONo)?.ToUpperInvariant();
            if (S(dto.Creator) is { } cr) c.Creator = cr;
            if (dto.CreatedDate is { } cd) c.CreatedAt = cd;
            if (S(dto.Assistant) is { } asst) c.Assistant = asst;
            if (S(dto.CusID) is { } ci) c.CusID = ci;
            if (S(dto.CusName) is { } cn) c.CusName = cn;
            if (S(dto.CusAddress) is { } ca) c.CusAddress = ca;
            if (S(dto.CusTel) is { } ct) c.CusTel = ct;
            if (dto.CheckInDate is { } chk) c.CheckInDate = chk;
            if (dto.FinishedDate is { } fd) c.FinishedDate = fd;
            if (S(dto.CusRequest) is { } rq) c.CusRequest = rq;
            if (S(dto.CarStatus) is { } cs) c.CarStatus = cs;
            if (S(dto.NaturalCode) is { } nc) c.NaturalCode = nc;
            if (S(dto.CauseCode) is { } cc) c.CauseCode = cc;
            if (S(dto.Km) is { } km) c.Km = km;
            if (S(dto.CreatedBy) is { } cb) c.CreatedBy = cb;
            if (S(dto.CarID) is { } car) c.CarID = car;
            c.ROWTID = rowtid; c.ErrorCodePN = S(dto.ErrorCodePN); c.ErrorCodeCD = S(dto.ErrorCodeCD);
            if (partErr != null) c.PartIDError = partErr;
            if (S(dto.FlagReadySend) is { } frs) c.FlagReadySend = frs;
            c.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.ROWNo, c.DealerCode, c.RONo, c.ROWTID, c.PartIDError, c.FlagReadySend, c.WarrantyStatus });
        }).RequireAuthorization();


        // #425 CẬP NHẬT TRẠNG THÁI theo lưới = `Ser_ROWarrantyReport_ItemStatus_Update_V2` (:6638):
        //   CheckExist ⇒ ErrorCodePN/CD rỗng ⇒ Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodePN/CD (nguồn gán vào hàng nhưng KHÔNG đưa
        //   vào alColumnEffective ⇒ hai mã lỗi CHỈ là guard, không được lưu). DealerCode luôn gán; CusRequest/CarStatus/FinishedDate/WarrantyStatus
        //   khi khác rỗng; StartDate cắt về ngày; LogLU*. Sau đó ProcessUpdateStatusItem(ROWID, WarrantyStatus) — nguồn truyền nguyên tham số kể cả
        //   rỗng ⇒ mọi dòng CV/PT nhận đúng giá trị đó; Note ⇒ 1 dòng Ser_ROWarrantyReportTransaction (CurrentStatus = WarrantyStatus).
        //   ⛔ MỘT guard con BLOCKED: `ROWarrantyReport_Approve_Check` (:3979) gọi `DMSSale_ROWarrantyReport_Approve_Check` (:4538)
        //   TRƯỚC HẾT ở MỌI nhánh (WS ngoài DMS.Sales WSHTC64 kiểm hợp đồng/VIN/hạn giao 6 tháng) — MiniHTC không có kênh tích hợp đó,
        //   giữ BLOCKED cho riêng mảnh này.
        // ===== 🔴🔴🔴 [hợp nhất twin-port, queue sau #551] CHÍN guard con CÒN LẠI của cascade KHÔNG phụ thuộc WS — port sang từ
        // `POST /api/warrantyclaims/{claimId}/items/{itemId}/status` (route #775/#1016-#1025, có đủ 9 guard nhưng KHÔNG trang nào
        // gọi — xem log) — vì route NÀY (`/item-status`) mới là route THẬT `wwwroot/warrantyclaim.html:121` gọi, và tham số hàm
        // nguồn `Ser_ROWarrantyReport_ItemStatus_Update_V2` thực ra KHÔNG có `itemId` (chỉ `strROWID` = khoá CLAIM) — route song
        // sinh kia tự thêm `itemId` không có trong nguồn. Nguồn gọi `ROWarrantyReport_Approve_Check` SAU khi save + SAU
        // `ProcessUpdateStatusItem` nhưng TRONG CÙNG transaction — guard lỗi thì rollback toàn bộ ⇒ hành vi quan sát được TƯƠNG
        // ĐƯƠNG chạy guard TRƯỚC SaveChangesAsync (đọc giá trị ĐÃ patch của chính lượt gọi này, vd FinishedDate vừa gửi lên).
        app.MapPost("/api/warrantyclaims/{id}/item-status", async (long id, WarrantyClaimItemStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "Không tìm thấy báo cáo bảo hành.", code = "Ser_WarrantyReport_NotFound" });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi PN.", code = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "Chưa nhập mã lỗi CD.", code = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodeCD" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var st = (dto.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            c.DealerCode = S(dto.DealerCode);
            if (S(dto.CusRequest) is { } rq) c.CusRequest = rq;
            if (S(dto.CarStatus) is { } cs) c.CarStatus = cs;
            if (dto.StartDate is { } sd) c.StartDate = sd.Date;
            if (dto.FinishedDate is { } fd) c.FinishedDate = fd;
            if (st == "SENT")
            {
                // ===== #1016 `…_CreatedDateAndWarrantyRegisDateAndKM` (WarrantyReport.cs:5220) =====
                if (c.WarrantyKM is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Số Km của BCBH trống!" });
                if (c.WarrantyKM >= 20000)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Số Km của BCBH lớn hơn 20,000KM!" });
                if (c.WarrantyRegistrationDate is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyRegisDate", message = "Ngày ĐKBH của BCBH trống!" });
                if (c.WarrantyRegistrationDate.Value.AddDays(360) < c.CreatedAt)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDateAndWarrantyRegisDate",
                        message = "Ngày gửi BCBH - Ngày bảo hành > 12 tháng!" });

                // ===== #1017 `…_WarrantyFile` (WarrantyReport.cs:4905) =====
                if (!string.IsNullOrWhiteSpace(c.ROWTID))
                {
                    var wt = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWTID == c.ROWTID);
                    if (wt is not null)
                    {
                        var requiredCodes = await db.ROWarrantyTypePhotos
                            .AsNoTracking()
                            .Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == wt.Id && x.ROWPTCode != "KHAC")
                            .Join(db.RoWarrantyPhotoTypes.AsNoTracking().Where(p => p.OrgId == t.OrgId && p.FlagActive == "1"),
                                rp => rp.ROWPTCode, pt => pt.ROWPTCode, (rp, pt) => rp.ROWPTCode)
                            .Distinct().ToListAsync();
                        if (requiredCodes.Count > 0)
                        {
                            var uploadedCodes = await db.RoAttachments
                                .Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo && x.ROWPTCode != null)
                                .Select(x => x.ROWPTCode!).ToListAsync();
                            var missingPhotoTypes = requiredCodes.Except(uploadedCodes).ToList();
                            if (missingPhotoTypes.Count > 0)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile",
                                    message = "BCBH chưa đủ loại ảnh!", missingPhotoTypes });
                        }
                    }
                }

                // ===== #1018 `…_WarrantyFile_VIN` / `_KM` (WarrantyReport.cs:6289/6378) =====
                var vinAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo && x.ROWPTCode == "VIN").AsNoTracking().ToListAsync();
                if (vinAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = vinAttachments.Count == 0 ? "BCBH chưa có ảnh VIN!" : "BCBH có nhiều hơn 1 ảnh VIN!" });
                if (!string.Equals((vinAttachments[0].Remark ?? "").Trim(), (c.Vin ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = "Giá trị của ảnh VIN không trùng với số VIN của xe!" });

                var kmAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo && x.ROWPTCode == "KM").AsNoTracking().ToListAsync();
                if (kmAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = kmAttachments.Count == 0 ? "BCBH chưa có ảnh KM!" : "BCBH có nhiều hơn 1 ảnh KM!" });
                if (!string.Equals((kmAttachments[0].Remark ?? "").Trim(), c.WarrantyKM!.Value.ToString(), StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = "Giá trị của ảnh KM không trùng với số Km của báo giá!" });

                // ===== #1019 `…_FinishedDate` / `_BatteryNo` (WarrantyReport.cs:4833/4721) =====
                var rowType = (c.ROWTypeCode ?? "").Trim().ToUpperInvariant();
                var rowTypeDtl = (c.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
                var isBTC = rowType == "BT" && rowTypeDtl == "C";
                var isTCR = rowType == "TC" && rowTypeDtl == "R";
                if (!isBTC && !isTCR)
                {
                    if (c.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "BCBH chưa có ngày sửa xong!" });
                    if (c.FinishedDate.Value.AddDays(7) < c.CreatedAt)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "Ngày gửi BCBH - Ngày sửa xong <= 7!" });
                }
                if (rowTypeDtl == "B" && string.IsNullOrWhiteSpace(c.BatteryNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBatteryNo",
                        message = "VIN không có mã Ắc quy!" });

                // ===== #1021 `…_CVC` (WarrantyReport.cs:4963) =====
                if (!isTCR)
                {
                    var cvcItems = await db.WarrantyClaimServiceItems
                        .Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                    if (cvcItems.Count != 1)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = cvcItems.Count == 0 ? "BCBH chưa có công việc chính!" : "BCBH có nhiều hơn công việc chính!" });
                    var cvcCode = (cvcItems[0].SerCode ?? "").Trim().ToUpperInvariant();
                    var cvcMst = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == cvcCode);
                    if (cvcMst is null || cvcMst.FlagWarranty != "1")
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = $"{cvcCode} không thuộc Mst công việc bảo hành!" });
                }

                // ===== #1025 `…_CreatedDate_OtherROActualDeliveryDate` (WarrantyReport.cs:5483) — CHỈ (PT,S) =====
                if (rowType == "PT" && rowTypeDtl == "S")
                {
                    if (c.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH trống!" });
                    var mainPart = await db.WarrantyClaimPartItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == id && x.RowPartType == "PTC");
                    if (mainPart is not null && !string.IsNullOrWhiteSpace(c.Vin))
                    {
                        var otherRO = await (from ro in db.RepairOrders
                                              join rp in db.RoPartItems on ro.Id equals rp.RoId
                                              where ro.OrgId == t.OrgId && ro.Vin == c.Vin && ro.RONo != c.RONo
                                                  && ro.ActualDeliveryDate != null && ro.Status != "Rejected"
                                                  && rp.PartCode == mainPart.PartCode
                                              orderby ro.ActualDeliveryDate descending
                                              select new { ro.RONo, ro.ActualDeliveryDate, ro.Km }).FirstOrDefaultAsync();
                        if (otherRO is not null)
                        {
                            if (otherRO.ActualDeliveryDate!.Value.AddMonths(6) < c.CreatedAt)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDate_OtherROActualDeliveryDate",
                                    message = "Phụ tùng chính đã được thay thế hơn 6 tháng trước!", otherRO.RONo });
                            if (string.IsNullOrWhiteSpace(otherRO.Km))
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Số KM của báo giá có phụ tùng chính gần nhất trống!", otherRO.RONo });
                            if (Convert.ToDouble(otherRO.Km) > (double)c.WarrantyKM.Value)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Số Km của báo giá có phụ tùng chính gần nhất lớn hơn Km của BCBH!", otherRO.RONo, otherRO.Km });
                        }
                    }
                }

                // ===== #1022 `…_WarrantyExpiresDateAndWarrantyKM` (WarrantyReport.cs:6490) — CHỈ (SB,A)/(SB,P)/(SB,W) =====
                if (rowType == "SB" && (rowTypeDtl == "A" || rowTypeDtl == "P" || rowTypeDtl == "W"))
                {
                    if (string.IsNullOrWhiteSpace(c.CarID))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy thông tin xe của BCBH!" });
                    if (c.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "Ngày sửa xong của BCBH trống!" });
                    if (c.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH trống!" });
                    var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == c.CarID);
                    if (car is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy thông tin xe của BCBH!" });
                    if (car.WarrantyExpiresDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy ngày hết hạn bảo hành của xe!" });
                    if (car.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy Km giới hạn BH của xe!" });
                    if (c.FinishedDate.Value.Date > car.WarrantyExpiresDate.Value.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "Ngày sửa xong > Ngày hết hạn bảo hành của xe tạo BCBH!" });
                    if (c.WarrantyKM.Value > car.WarrantyKM.Value)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH > Số KM giới hạn bảo hành của xe tạo BCBH!" });
                }

                // ===== `…_SerialNo` (WarrantyReport.cs:4699) — CHỈ *,A =====
                if (rowTypeDtl == "A" && string.IsNullOrWhiteSpace(c.SerialNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidSerialNo",
                        message = "VIN không có mã AVN!" });
                // ===== `…_PartIDError` (WarrantyReport.cs:6467) — CHỈ (PT,S)/(TC,R) =====
                if ((rowType == "PT" && rowTypeDtl == "S") || (rowType == "TC" && rowTypeDtl == "R"))
                {
                    if (string.IsNullOrWhiteSpace(c.PartIDError))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidPartIDError",
                            message = "Báo cáo bảo hành chưa có phụ tùng lỗi!" });
                }

                // ===== #1024 `…_Bulletin` (WarrantyReport.cs:6151) — CHỈ (BT,C) =====
                if (rowType == "BT" && rowTypeDtl == "C")
                {
                    var cvc = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC");
                    if (cvc is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chưa có công việc chính hoặc chưa có công việc chính theo bản tin kỹ thuật!" });
                    var bulletinNo = cvc.BulletinID is { } bidc ? (await db.Bulletins.Where(x => x.OrgId == t.OrgId && x.Id == bidc).Select(x => x.BulletinNo).FirstOrDefaultAsync()) ?? "" : "";
                    if (bulletinNo.Length == 0)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Công việc chính chưa chọn bản tin kỹ thuật!" });
                    var bulletin = await db.Bulletins.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.FlagActive == "1");
                    if (bulletin is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chưa có công việc chính hoặc chưa có công việc chính theo bản tin kỹ thuật!" });
                    var dtlOk = await db.BulletinDtls.AnyAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bulletinNo
                        && x.SerCode == cvc.SerCode);
                    if (!dtlOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Công việc chính không có trong bản tin kỹ thuật!" });
                    var vinOk = !string.IsNullOrWhiteSpace(c.Vin) && await db.BulletinVins.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.VinNo == c.Vin && x.Status == "P");
                    if (!vinOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Không tìm thấy bản tin kỹ thuật của VIN!" });
                    if (bulletin.DateExpired is null || bulletin.DateExpired.Value.Date < DateTime.Now.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBulletin",
                            message = "Số bản tin kỹ thuật hết hạn!" });
                }

                // ===== #1020 `…_ComplaintDiagnosticError` (WarrantyReport.cs:5886) — CHỈ (XM,*)/(SB,*) =====
                if (rowType == "XM" || rowType == "SB")
                {
                    var pnCode = (c.ErrorCodePN ?? "").Trim().ToUpperInvariant();
                    var cdCode = (c.ErrorCodeCD ?? "").Trim().ToUpperInvariant();
                    var pnOk = pnCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == pnCode && x.ErrorTypeCode == "PN" && x.FlagActive == "1");
                    if (!pnOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "Không tìm thấy mã lỗi phàn nàn!" });
                    var cdOk = cdCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == cdCode && x.ErrorTypeCode == "CD" && x.FlagActive == "1");
                    if (!cdOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "Không tìm thấy mã lỗi chẩn đoán!" });
                }
            }
            if (st != "") c.WarrantyStatus = st;
            c.UpdatedAt = now; c.LogLUDateTime = now; c.LogLUBy = who;
            foreach (var sv in await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) sv.WarrantyStatus = st;
            foreach (var pt in await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) pt.WarrantyStatus = st;
            if (S(dto.Note) is { } note)
                db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction { OrgId = t.OrgId, ClaimId = c.Id, Creator = S(dto.Creator) ?? who, Note = note,
                    CurrentStatus = st, CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who });
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.WarrantyStatus, c.DealerCode, c.StartDate, c.FinishedDate });
        }).RequireAuthorization();


        // ===== MERGE session-a: hai endpoint bảo hành chỉ có ở session-a (#397 approve-auto, #775 items/{itemId}/status) — chỉnh theo cột master =====
        // ===== 🔴 #397 DUYỆT HÀNG LOẠT (`…_HTCApproved_ForAuto`, `:10797`) — GOM THEO ĐẠI LÝ =====
        // Nhánh tự động của cùng cụm #395/#396. Khác bản thủ công ở **chữ ký**: thay 11 tham số lẻ
        // + 2 DataSet chi tiết bằng **MỘT DataSet lô hồ sơ** (`ds_Ser_ROWarrantyReport`).
        //
        // 🔴 **HAI VÒNG LẶP TÁCH BIỆT**, và đó là luật:
        //   · Vòng 1 — **kiểm TOÀN BỘ** dòng: `ROWID` hợp lệ (`…ForAuto_InvalidROWID`) và có `DealerCode`
        //     (`…ForAuto_DealerCode_NotFound`).
        //   · Vòng 2 — mới lưu. ⇒ Một dòng hỏng là **cả lô không ghi gì**, không phải 'ghi được dòng nào hay dòng đó'.
        // 🔴 **MỘT LỜI GỌI WS CHO MỖI ĐẠI LÝ, KHÔNG PHẢI MỖI HỒ SƠ**: vòng 2 giữ `listDealer`; gặp đại lý
        //   đã xử lý thì `continue`, gặp đại lý mới thì `Select("DealerCode = '…'")` **gom hết hồ sơ của đại lý
        //   đó** rồi đẩy sang WS của họ một lần.
        // ⚠️ **BẤT ĐỐI XỨNG khi lỗi**: trùng đại lý thì `continue` (bỏ qua êm), nhưng thiếu bản ghi mạng lưới
        //   hoặc thiếu `WSUrlAddr` thì **`throw`** ⇒ **huỷ cả lô ngay giữa chừng**, kể cả các đại lý đã đẩy xong.
        // ⚠️ Bộ lọc gom theo đại lý dựng bằng `string.Format("DealerCode = '{0}'")` — mã đại lý chứa dấu nháy
        //   sẽ làm hỏng biểu thức lọc.
        // 📌 MiniHTC chưa có tầng gọi WS ⇒ gom nhóm + guard đầy đủ, trả `dealerBatches` để thấy rõ số lời gọi
        // ===== 🔴🔴🔴 #775 `Ser_ROWarrantyReport_ItemStatus_Update` vs `…_V2` — SỬA TRẠNG THÁI HẠNG MỤC BẢO HÀNH =====
        // `BizCarSv.WarrantyReport.cs`: bản cũ `:5192-5391` md5 `2f57074d` (176 dòng, `Raise` = **0**) ·
        // bản `_V2` `:8297-8544` md5 `3e9ca064` (222 dòng, `Raise` = **3**). **WS gọi CẢ HAI** — lặp đúng khuôn #774.
        //
        // 🔴🔴🔴 **BẢN CŨ GHI TÊN HÀM KHÁC VÀO LOG — VÀ HÀM ĐÓ CÓ THẬT**
        //   Bản cũ khai `string strFunctionName = "**Ser_WarrantyReport_UpdateStatus**";` và
        //   `strErrorCodeDefault = TError.ErrCarSv.**Ser_WarrantyReport_UpdateStatus**` — trong khi tên thật của nó là
        //   `Ser_ROWarrantyReport_ItemStatus_Update`. Mà `Ser_ROWarrantyReport**UpdateStatus**` là **một hàm khác có thật**
        //   (`:8671-8904` md5 `7a5944cc`, 219 dòng).
        //   ⇒ Hai hàm khác nhau ghi **cùng một tên** vào log request/log lỗi ⇒ tra sự cố **không phân biệt được**
        //     "sửa trạng thái HẠNG MỤC" với "sửa trạng thái BÁO CÁO". Nặng đúng bằng #755 (`OS_Ser_CustomerCareMace_Update`).
        //   ⚪ Bản `_V2` thì khai đúng tên của chính nó ⇒ **bản mới đã sửa, bản cũ vẫn sai và vẫn LIVE**.
        //
        // 🔴🔴🔴 **HAI BỘ MÃ LỖI KHÁC NHAU CHO CÙNG MỘT NGHIỆP VỤ**
        //   bản cũ nhận `strNaturalCode` + `strCauseCode`; bản `_V2` nhận `str**ErrorCodePN**` + `str**ErrorCodeCD**`.
        //   ⇒ Khớp đúng phát hiện #774: bản `_Create_20220218` cũng là bản **thêm** `ErrorCodePN`/`ErrorCodeCD`.
        //     ⇒ Hệ đang **chuyển từ cặp `NaturalCode`/`CauseCode` sang cặp `ErrorCodePN`/`ErrorCodeCD`**, nhưng đường cũ
        //     **chưa bị tắt** ⇒ cùng một hạng mục có thể được cập nhật bằng **hai hệ mã lỗi khác nhau**, tuỳ màn hình nào gọi.
        //   📌 Đây là lý do đọc riêng một hàm không đủ: chỉ khi đặt `_Create` (#774) và `_ItemStatus_Update` (đây) cạnh nhau
        //     mới thấy đó là **một cuộc di trú dở dang**, không phải hai hàm lệch nhau ngẫu nhiên.
        //
        // 🔴🔴 **BẢN CŨ KHÔNG KIỂM TRẠNG THÁI TRƯỚC KHI SỬA**
        //   Bản `_V2` có guard:
        //     `if (!Equals(dt_Warranty.Rows[0]["WarrantyStatus"], TConst.Ser_WarrantyReport_Status.**Pending**)`
        //     ` && !Equals(…, TConst.Ser_WarrantyReport_Status.**HTCRevert**)) { … throw … }`
        //   Bản cũ: `Raise` = 0, `this.Check*` = 1 (chỉ tra tồn tại) ⇒ **sửa được hạng mục ở BẤT KỲ trạng thái nào**,
        //     kể cả báo cáo **đã gửi HMC** hoặc **đã được chấp nhận**.
        //   🔴 **HẰNG ≠ GIÁ TRỊ** (`TERP.Constants/Const.Main.cs:298-306`, nguyên văn cả chú thích tiếng Việt):
        //     `Pending = "**PEND**"` · `Sent = "**SENT**"` *(Chờ xem xét)* · `Confirmed = "**CONF**"` *(Chờ duyệt // Đã gửi HMC,
        //     chờ HMC duyệt)* · `Accepted = "**ACCE**"` · `Rejected = "**REJ**"` · `HTCRevert = "**REVERT**"`.
        //     ⇒ Sáu trạng thái; guard của `_V2` chỉ cho sửa ở **hai** (`PEND`, `REVERT`) ⇒ bốn trạng thái còn lại bị chặn
        //       ở đường mới nhưng **mở toang ở đường cũ**.
        // 📌 Mini: `POST /api/warrantyclaims/{claimId}/items/{itemId}/status` port theo **bản `_V2`** (có guard trạng thái,
        //   dùng cặp mã lỗi mới) và nêu rõ đường cũ vẫn sống.
        app.MapPost("/api/warrantyclaims/{claimId:long}/items/{itemId:long}/status", async (long claimId, long itemId,
            WarrantyItemStatusDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == claimId);
            if (claim is null) return Results.NotFound(new { claimId });
            var item = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == itemId && x.ClaimId == claimId);
            if (item is null) return Results.NotFound(new { claimId, itemId });
            // Guard của bản _V2: chỉ sửa được khi báo cáo ở PEND hoặc REVERT.
            var st = (claim.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            if (st != "PEND" && st != "REVERT")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_ItemStatus_Update_V2: WarrantyStatus không cho phép sửa.",
                    currentStatus = st,
                    allowed = new[] { "PEND", "REVERT" },
                    allStatuses = new { PEND = "Pending", SENT = "Chờ xem xét", CONF = "Chờ duyệt / đã gửi HMC", ACCE = "Accepted", REJ = "Rejected", REVERT = "HTCRevert" },
                    sourceLegacyPathHasNoStatusGuard = "duong cu Ser_ROWarrantyReport_ItemStatus_Update (Raise=0) van LIVE va sua duoc o BAT KY trang thai nao",
                });
            var newItemStatus = string.IsNullOrWhiteSpace(dto.WarrantyStatus) ? null : dto.WarrantyStatus!.Trim().ToUpperInvariant();
            // ===== #1016 `ROWarrantyReport_Approve_Check` (WarrantyReport.cs:3979, gọi từ CHÍNH `_ItemStatus_Update_V2`
            // mà Mini đã chọn port theo #775) — CHỈ chạy khi chuyển sang "SENT" (đại lý nộp hồ sơ cho HTC xem xét).
            // Port ĐÚNG MỘT trong mười guard con của cascade — `…_CreatedDateAndWarrantyRegisDateAndKM`
            // (`WarrantyReport.cs:5220`, dễ đọc/kiểm chứng nhất): Km bắt buộc và phải < 20.000; CreatedDate (ngày lập)
            // và WarrantyRegistrationDate (ngày ĐKBH) đều bắt buộc; và khoảng cách CreatedDate − WarrantyRegistrationDate
            // không được vượt quá 360 ngày (~12 tháng). Nguồn đọc Km/CreatedDate/WarrantyRegistrationDate từ MỘT dòng
            // `Ser_ROWarrantyReport` — Mini đã đưa ba cột này về CẤP CLAIM (không có bản sao cấp item) nên dùng thẳng
            // `claim.WarrantyKM`/`claim.CreatedAt`/`claim.WarrantyRegistrationDate`.
            // 📌 CHÍN guard con còn lại (WarrantyFile tồn tại, VIN khớp, KM khớp, BatteryNo, CVC, FinishedDate,
            // ComplaintDiagnosticError, WarrantyRegistrationDate riêng, WarrantyExpiresDateAndWarrantyKM) CHƯA port
            // — ghi nợ ở manifest, không bịa để tránh chặn sai các lượt chuyển trạng thái hợp lệ.
            if (newItemStatus == "SENT")
            {
                if (claim.WarrantyKM is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Số Km của BCBH trống!" });
                if (claim.WarrantyKM >= 20000)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Số Km của BCBH lớn hơn 20,000KM!" });
                if (claim.WarrantyRegistrationDate is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyRegisDate", message = "Ngày ĐKBH của BCBH trống!" });
                if (claim.WarrantyRegistrationDate.Value.AddDays(360) < claim.CreatedAt)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDateAndWarrantyRegisDate",
                        message = "Ngày gửi BCBH - Ngày bảo hành > 12 tháng!" });

                // ===== #1017 `ROWarrantyReport_Approve_Check_WarrantyFile` (WarrantyReport.cs:4905) =====
                // Nguồn: mỗi loại bảo hành (`Ser_MST_ROWarrantyType`) đòi một danh sách loại ảnh chứng minh bắt buộc
                // (`Ser_MST_ROWarrantyType_PhotoType`, trừ mã "KHAC"); left join `Ser_ROAttachment` theo `ROWPTCode`,
                // loại nào CHƯA có ảnh (`roam.ROWPTCode is null`) thì BCBH bị chặn không cho chuyển sang "SENT".
                // Mini đã có sẵn cả ba mảnh (§12 từ #850/#910): `ROWarrantyType`, `ROWarrantyTypePhoto`
                // (loại ảnh bắt buộc theo loại BH), `RoAttachment.ROWPTCode` (ảnh đã tải theo RONo).
                if (!string.IsNullOrWhiteSpace(claim.ROWTID))
                {
                    var wt = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWTID == claim.ROWTID);
                    if (wt is not null)
                    {
                        var requiredCodes = await db.ROWarrantyTypePhotos
                            .AsNoTracking()
                            .Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == wt.Id && x.ROWPTCode != "KHAC")
                            .Join(db.RoWarrantyPhotoTypes.AsNoTracking().Where(p => p.OrgId == t.OrgId && p.FlagActive == "1"),
                                rp => rp.ROWPTCode, pt => pt.ROWPTCode, (rp, pt) => rp.ROWPTCode)
                            .Distinct().ToListAsync();
                        if (requiredCodes.Count > 0)
                        {
                            var uploadedCodes = await db.RoAttachments
                                .Where(x => x.OrgId == t.OrgId && x.RONo == claim.RONo && x.ROWPTCode != null)
                                .Select(x => x.ROWPTCode!).ToListAsync();
                            var missingPhotoTypes = requiredCodes.Except(uploadedCodes).ToList();
                            if (missingPhotoTypes.Count > 0)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile",
                                    message = "BCBH chưa đủ loại ảnh!", missingPhotoTypes });
                        }
                    }
                }

                // ===== #1018 `ROWarrantyReport_Approve_Check_WarrantyFile_VIN` / `_KM` (WarrantyReport.cs:6289/6378) =====
                // Nguồn: PHẢI có ĐÚNG MỘT ảnh mang mã "VIN"/"KM" cho RO, và giá trị người dùng gõ vào ô `Remark` lúc
                // tải ảnh lên phải KHỚP CHÍNH XÁC với `claim.Vin`/`claim.WarrantyKM` (so chuỗi, giữ nguyên khuôn nguồn).
                var vinAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == claim.RONo && x.ROWPTCode == "VIN").AsNoTracking().ToListAsync();
                if (vinAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = vinAttachments.Count == 0 ? "BCBH chưa có ảnh VIN!" : "BCBH có nhiều hơn 1 ảnh VIN!" });
                if (!string.Equals((vinAttachments[0].Remark ?? "").Trim(), (claim.Vin ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = "Giá trị của ảnh VIN không trùng với số VIN của xe!" });

                var kmAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == claim.RONo && x.ROWPTCode == "KM").AsNoTracking().ToListAsync();
                if (kmAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = kmAttachments.Count == 0 ? "BCBH chưa có ảnh KM!" : "BCBH có nhiều hơn 1 ảnh KM!" });
                if (!string.Equals((kmAttachments[0].Remark ?? "").Trim(), claim.WarrantyKM!.Value.ToString(), StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = "Giá trị của ảnh KM không trùng với số Km của báo giá!" });

                // ===== #1019 `ROWarrantyReport_Approve_Check_FinishedDate` / `_BatteryNo` (WarrantyReport.cs:4833/4721) =====
                // Nguồn nhánh hoá theo (ROWTypeCode, ROWTypeDtlCode) — bản đồ đủ 11 nhánh lá đã đọc trọn:
                //   `FinishedDate` gọi ở 9/11 nhánh, trừ (BT, C) VÀ (TC, R) — nhánh "Bảo hành thiện chí" (TC,R) chỉ
                //   gọi `PartIDError`, không hề gọi `FinishedDate`/`CVC`. 🔴 #1021 SỬA LỖI TỰ GÂY Ở #1019: bản trước
                //   chỉ loại trừ (BT,C), THIẾU (TC,R) — đúng lỗi over-generalize mà #428/#430 đã cảnh báo, tự dẫm lại.
                //   `BatteryNo` CHỈ gọi ở (XM,B) và (SB,B) — tức khi `ROWTypeDtlCode == "B"` (Ắc quy), bất kể ROWTypeCode.
                var rowType = (claim.ROWTypeCode ?? "").Trim().ToUpperInvariant();
                var rowTypeDtl = (claim.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
                var isBTC = rowType == "BT" && rowTypeDtl == "C";
                var isTCR = rowType == "TC" && rowTypeDtl == "R";
                if (!isBTC && !isTCR)
                {
                    if (claim.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "BCBH chưa có ngày sửa xong!" });
                    if (claim.FinishedDate.Value.AddDays(7) < claim.CreatedAt)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "Ngày gửi BCBH - Ngày sửa xong <= 7!" });
                }
                if (rowTypeDtl == "B" && string.IsNullOrWhiteSpace(claim.BatteryNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBatteryNo",
                        message = "VIN không có mã Ắc quy!" });

                // ===== #1021 `ROWarrantyReport_Approve_Check_CVC` (WarrantyReport.cs:4963) =====
                // Gọi ở 10/11 nhánh — CHỈ trừ (TC, R) (nhánh "Bảo hành thiện chí" chỉ gọi `PartIDError`).
                // Nguồn: ĐÚNG MỘT dòng công việc trên claim có `ROWSerType = "CVC"` (công việc chính); mã dịch vụ đó
                // phải thuộc danh mục có `FlagWarranty` bật (`Ser_MST_Service` → Mini `ServiceItemMst`).
                if (!isTCR)
                {
                    var cvcItems = await db.WarrantyClaimServiceItems
                        .Where(x => x.OrgId == t.OrgId && x.ClaimId == claimId && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                    if (cvcItems.Count != 1)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = cvcItems.Count == 0 ? "BCBH chưa có công việc chính!" : "BCBH có nhiều hơn công việc chính!" });
                    var cvcCode = (cvcItems[0].SerCode ?? "").Trim().ToUpperInvariant();
                    var cvcMst = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == cvcCode);
                    if (cvcMst is null || cvcMst.FlagWarranty != "1")
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = $"{cvcCode} không thuộc Mst công việc bảo hành!" });
                }

                // ===== #1025 `ROWarrantyReport_Approve_Check_CreatedDate_OtherROActualDeliveryDate` (WarrantyReport.cs:5483)
                // — CHỈ (PT,S) (Bảo hành phụ tùng) =====
                // Nguồn: tìm RO GẦN NHẤT (khác RO hiện tại, CÙNG VIN, đã giao xe, chưa Reject) có dùng CÙNG phụ tùng
                // CHÍNH (RowPartType="PTC") của claim. Nếu có: (a) RO đó phải giao xe trong vòng 6 tháng trước ngày
                // gửi BCBH (chặn "phụ tùng đã thay hơn 6 tháng trước"), (b) RO đó phải có Km, (c) Km của RO đó KHÔNG
                // được vượt quá Km của BCBH hiện tại (logic ngược đời có chủ đích của nguồn — Km RO CŨ không được
                // CAO HƠN Km RO hiện tại đang xin bảo hành, vì Km luôn tăng theo thời gian).
                if (rowType == "PT" && rowTypeDtl == "S")
                {
                    if (claim.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH trống!" });
                    var mainPart = await db.WarrantyClaimPartItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == claimId && x.RowPartType == "PTC");
                    if (mainPart is not null && !string.IsNullOrWhiteSpace(claim.Vin))
                    {
                        var otherRO = await (from ro in db.RepairOrders
                                              join rp in db.RoPartItems on ro.Id equals rp.RoId
                                              where ro.OrgId == t.OrgId && ro.Vin == claim.Vin && ro.RONo != claim.RONo
                                                  && ro.ActualDeliveryDate != null && ro.Status != "Rejected"
                                                  && rp.PartCode == mainPart.PartCode
                                              orderby ro.ActualDeliveryDate descending
                                              select new { ro.RONo, ro.ActualDeliveryDate, ro.Km }).FirstOrDefaultAsync();
                        if (otherRO is not null)
                        {
                            if (otherRO.ActualDeliveryDate!.Value.AddMonths(6) < claim.CreatedAt)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDate_OtherROActualDeliveryDate",
                                    message = "Phụ tùng chính đã được thay thế hơn 6 tháng trước!", otherRO.RONo });
                            if (string.IsNullOrWhiteSpace(otherRO.Km))
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Số KM của báo giá có phụ tùng chính gần nhất trống!", otherRO.RONo });
                            if (Convert.ToDouble(otherRO.Km) > (double)claim.WarrantyKM.Value)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Số Km của báo giá có phụ tùng chính gần nhất lớn hơn Km của BCBH!", otherRO.RONo, otherRO.Km });
                        }
                    }
                }

                // ===== #1022 `ROWarrantyReport_Approve_Check_WarrantyExpiresDateAndWarrantyKM` (WarrantyReport.cs:6490) =====
                // Gọi ở ĐÚNG 3/11 nhánh — (SB,A)/(SB,P)/(SB,W) (bảo hành xe SAU BÁN, trừ nhánh Ắc quy SB.B đã có
                // guard riêng ở #1019). Đối chiếu với hạn bảo hành THẬT của XE (`Ser_Car.WarrantyExpiresDate`/
                // `.WarrantyKM` — mốc gốc khi đăng ký, KHÁC `claim.WarrantyExpiresDate`/`WarrantyKM` là bản chụp
                // trên claim) — Mini có sẵn `ServiceCar.CarID`/`WarrantyExpiresDate`/`WarrantyKM`.
                if (rowType == "SB" && (rowTypeDtl == "A" || rowTypeDtl == "P" || rowTypeDtl == "W"))
                {
                    if (string.IsNullOrWhiteSpace(claim.CarID))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy thông tin xe của BCBH!" });
                    if (claim.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "Ngày sửa xong của BCBH trống!" });
                    if (claim.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH trống!" });
                    var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == claim.CarID);
                    if (car is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy thông tin xe của BCBH!" });
                    if (car.WarrantyExpiresDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy ngày hết hạn bảo hành của xe!" });
                    if (car.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "Không tìm thấy Km giới hạn BH của xe!" });
                    if (claim.FinishedDate.Value.Date > car.WarrantyExpiresDate.Value.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "Ngày sửa xong > Ngày hết hạn bảo hành của xe tạo BCBH!" });
                    if (claim.WarrantyKM.Value > car.WarrantyKM.Value)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Số Km của BCBH > Số KM giới hạn bảo hành của xe tạo BCBH!" });
                }

                // ===== #1023 `ROWarrantyReport_Approve_Check_SerialNo` (WarrantyReport.cs:4699) — CHỈ (XM,A)/(SB,A) =====
                if (rowTypeDtl == "A" && string.IsNullOrWhiteSpace(claim.SerialNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidSerialNo",
                        message = "VIN không có mã AVN!" });
                // ===== `ROWarrantyReport_Approve_Check_PartIDError` (WarrantyReport.cs:6467) — CHỈ (PT,S)/(TC,R) =====
                if ((rowType == "PT" && rowTypeDtl == "S") || (rowType == "TC" && rowTypeDtl == "R"))
                {
                    if (string.IsNullOrWhiteSpace(claim.PartIDError))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidPartIDError",
                            message = "Báo cáo bảo hành chưa có phụ tùng lỗi!" });
                }

                // ===== #1024 `ROWarrantyReport_Approve_Check_Bulletin` (WarrantyReport.cs:6151) — CHỈ (BT,C) =====
                // Nguồn: dòng công CVC của claim phải gắn `BulletinID` (Mini lưu BulletinNo vào field cùng tên, khớp
                // quy ước đã có ở #396); bản tin đó phải ĐANG HOẠT ĐỘNG, có dòng chi tiết (`BulletinDtl`) cùng mã dịch
                // vụ với dòng CVC, có dòng VIN (`BulletinVin`) khớp VIN xe với Status="P" (chưa xử lý), và CHƯA HẾT HẠN
                // (`DateExpired`).
                if (rowType == "BT" && rowTypeDtl == "C")
                {
                    var cvc = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == claimId && x.ROWSerType == "CVC");
                    if (cvc is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chưa có công việc chính hoặc chưa có công việc chính theo bản tin kỹ thuật!" });
                    var bulletinNo = cvc.BulletinID is { } bidc ? (await db.Bulletins.Where(x => x.OrgId == t.OrgId && x.Id == bidc).Select(x => x.BulletinNo).FirstOrDefaultAsync()) ?? "" : "";   // merge: BulletinID = khoá số
                    if (bulletinNo.Length == 0)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Công việc chính chưa chọn bản tin kỹ thuật!" });
                    var bulletin = await db.Bulletins.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.FlagActive == "1");
                    if (bulletin is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chưa có công việc chính hoặc chưa có công việc chính theo bản tin kỹ thuật!" });
                    var dtlOk = await db.BulletinDtls.AnyAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bulletinNo
                        && x.SerCode == cvc.SerCode);
                    if (!dtlOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Công việc chính không có trong bản tin kỹ thuật!" });
                    var vinOk = !string.IsNullOrWhiteSpace(claim.Vin) && await db.BulletinVins.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.VinNo == claim.Vin && x.Status == "P");
                    if (!vinOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "Không tìm thấy bản tin kỹ thuật của VIN!" });
                    if (bulletin.DateExpired is null || bulletin.DateExpired.Value.Date < DateTime.Now.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBulletin",
                            message = "Số bản tin kỹ thuật hết hạn!" });
                }

                // ===== #1020 `ROWarrantyReport_Approve_Check_ComplaintDiagnosticError` (WarrantyReport.cs:5886) =====
                // Gọi ở 8/11 nhánh — CHỈ trong (XM,*)/(SB,*) (cả bốn ROWTypeDtlCode A/B/P/W), loại trừ (PT,S)/(TC,R)/(BT,C).
                // Nguồn: mã lỗi phàn nàn (`ErrorCodePN`) và mã lỗi chẩn đoán (`ErrorCodeCD`) của claim đều PHẢI tồn tại
                // và ĐANG HOẠT ĐỘNG trong danh mục `Ser_MST_ROComplaintDiagnosticError`, đúng `ErrorTypeCode` tương ứng
                // ("PN"/"CD") — dùng lại đúng master `RoComplaintDiagnosticError` đã có từ #784. Bốn luật KM/ngày còn
                // lại trong hàm nguồn đã bị COMMENT ("20220402 bỏ luật check KM"/"…Ngày gửi BCBH…") — port dòng ACTIVE,
                // không port phần đã tắt.
                if (rowType == "XM" || rowType == "SB")
                {
                    var pnCode = (claim.ErrorCodePN ?? "").Trim().ToUpperInvariant();
                    var cdCode = (claim.ErrorCodeCD ?? "").Trim().ToUpperInvariant();
                    var pnOk = pnCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == pnCode && x.ErrorTypeCode == "PN" && x.FlagActive == "1");
                    if (!pnOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "Không tìm thấy mã lỗi phàn nàn!" });
                    var cdOk = cdCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == cdCode && x.ErrorTypeCode == "CD" && x.FlagActive == "1");
                    if (!cdOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "Không tìm thấy mã lỗi chẩn đoán!" });
                }
            }
            if (newItemStatus != null) item.WarrantyStatus = newItemStatus;
            if (dto.Note != null) item.Note = dto.Note;
            // Bản _V2 dùng cặp mã lỗi MỚI (ErrorCodePN/ErrorCodeCD); bản cũ dùng NaturalCode/CauseCode.
            if (!string.IsNullOrWhiteSpace(dto.ErrorCodePN)) claim.ErrorCodePN = dto.ErrorCodePN;
            if (!string.IsNullOrWhiteSpace(dto.ErrorCodeCD)) claim.ErrorCodeCD = dto.ErrorCodeCD;
            // #1146 SUA BUG THAT: nguon Ser_ROWarrantyReport_ItemStatus_Update_V2 ghi LogLUBy = strPartnerUserCode
            // (actor server) — port cu hard-code chuoi "api" thay vi dung actor thuc su.
            item.LogLUDateTime = DateTime.Now; item.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                claimId, itemId, item.WarrantyStatus, claim.ErrorCodePN, claim.ErrorCodeCD,
                sourceHasTwoLivePaths = "WS goi CA HAI ban: ban cu (Raise=0, khong kiem trang thai) va _V2 (3 Raise + guard PEND/REVERT)",
                sourceLegacyLogsAnotherFunctionName = "ban cu khai strFunctionName = Ser_WarrantyReport_UpdateStatus — trung ten voi ham Ser_ROWarrantyReportUpdateStatus CO THAT (:8671) => log khong phan biet duoc sua trang thai HANG MUC voi sua trang thai BAO CAO",
                sourceMigratesErrorCodePair = "ban cu nhan NaturalCode + CauseCode, ban _V2 nhan ErrorCodePN + ErrorCodeCD; #774 cho thay _Create_20220218 cung la ban THEM cap moi => mot cuoc di tru DO DANG, duong cu chua tat",
                sourceSixStatusesOnlyTwoEditable = "Const.Main.cs:298-306 co SAU trang thai (PEND/SENT/CONF/ACCE/REJ/REVERT); _V2 chi cho sua o PEND va REVERT",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyclaims/approve-auto", async (WarrantyClaimAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Claims ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAutoTableNotBlank",
                    message = "Bảng hồ sơ đầu vào rỗng." });

            // --- VÒNG 1: kiểm TOÀN BỘ trước khi ghi bất cứ gì.
            var claims = new List<ServiceWarrantyClaim>();
            foreach (var r in rows)
            {
                var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == r.ClaimId);
                if (c is null)
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_InvalidROWID",
                        message = "Không tìm thấy đề nghị.", claimId = r.ClaimId });
                if (string.IsNullOrWhiteSpace(c.DealerCode))
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_DealerCode_NotFound",
                        message = "Đề nghị không có mã đại lý.", claimId = r.ClaimId });
                claims.Add(c);
            }

            // --- VÒNG 2: GOM THEO ĐẠI LÝ, mỗi đại lý MỘT lời gọi.
            var batches = new List<object>();
            // 🔴 #398 ĐÍNH CHÍNH #397: nhánh LÔ **không nhận ngày duyệt từ người gọi**.
            //   Đầu nhận `…_HTCApproved_ForDealerAuto` (`:11433`) gán thẳng
            //     `string objApprovedDate = dtimeSys.ToString("yyyy-MM-dd")`
            //   ⇒ **ngày HỆ THỐNG, và CHỈ NGÀY — bỏ giờ** (cùng lệ cắt giờ ở #391).
            //   ⇒ Vì luôn là hôm nay nên nhánh lô **không cần** guard 'ngày duyệt < ngày tạo' mà nhánh thủ công
            //     có (#396) — **thiếu guard ở đây là NHẤT QUÁN, không phải sót**.
            //   #397 của tôi nhận `dto.ApprovedDate` là **sai 1:1**; nay bỏ, giữ trường trong DTO cho tương thích.
            var apprAt = DateTime.Today;
            foreach (var g in claims.GroupBy(c => c.DealerCode!))
            {
                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == g.Key);
                if (dealer is null)
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_NetworkID_NotFound",
                        message = "Đại lý chưa khai trong master mạng lưới — nguồn HUỶ CẢ LÔ tại đây.",
                        dealerCode = g.Key, batchesAlreadyPushed = batches.Count });
                if (string.IsNullOrWhiteSpace(dealer.WsUrlAddr))
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_WSUrlAddr_NotFound",
                        message = "Đại lý chưa có địa chỉ web service — nguồn HUỶ CẢ LÔ tại đây.",
                        dealerCode = g.Key, batchesAlreadyPushed = batches.Count });

                foreach (var c in g)
                {
                    c.WarrantyStatus = "ACCE";   // merge: mã nguồn
                    c.ApprovedDate = apprAt;
                    if (!string.IsNullOrWhiteSpace(dto.Note)) c.HtcNote = dto.Note;
                    c.UpdatedAt = DateTime.Now;
                }
                batches.Add(new { dealerCode = g.Key, wsUrl = dealer.WsUrlAddr, claims = g.Select(x => x.Id).ToList() });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                claimCount = claims.Count,
                dealerBatches = batches.Count,
                batches,
                approvedDate = apprAt,
                approvedDateFromServer = true,
                approvedDateNote = "Nhánh LÔ đóng dấu NGÀY HỆ THỐNG (bỏ giờ) và BỎ QUA ngày do client gửi — đúng nguồn; "
                    + "vì thế nhánh này không có guard 'ngày duyệt < ngày tạo' như nhánh thủ công.",
                receiverParityNote = "Đầu nhận lô (…_ForDealerAuto) làm y hệt đầu nhận đơn (…_ForDealer): ghi 3 bảng "
                    + "× 3 CSDL và cập nhật Btl_Bulletin_VIN; khác biệt DUY NHẤT là nguồn của ApprovedDate.",
                twoPassNote = "Nguồn kiểm TOÀN BỘ dòng ở vòng 1 rồi mới ghi ở vòng 2 ⇒ một dòng hỏng là cả lô không ghi gì.",
                oneCallPerDealerNote = "MỘT lời gọi WS cho MỖI ĐẠI LÝ, không phải mỗi hồ sơ — nguồn gom hồ sơ theo DealerCode.",
                asymmetryNote = "Trùng đại lý thì bỏ qua êm, nhưng thiếu mạng lưới/WSUrlAddr thì THROW ⇒ huỷ cả lô "
                    + "giữa chừng, kể cả các đại lý đã đẩy xong.",
                filterInjectionNote = "Nguồn gom bằng string.Format(\"DealerCode = '{0}'\") — mã đại lý có dấu nháy sẽ hỏng bộ lọc.",
                dealerPushPending = true,
            });
        }).RequireAuthorization();


        // ===== Wave 2 — `Ser_ROWarrantyReport_HTCApproved_ForDealerAuto` (LIVE, `BizCarSv.WarrantyReport.cs:9325-9665`, WS `WSCarSv.asmx.cs:18532`, callers: `WarrantyReport.cs:8896` + `SerROWarrantyReportSerivce.cs:1159`) =====
        // Đầu nhận phía đại lý cho luồng duyệt lô tự động từ HTC:
        //   · Bảng đầu vào rỗng ⇒ `ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAutoTableNotBlank`
        //   · Dòng có ROWID <= 0 ⇒ `ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAuto_InvalidROWID`
        //   · Lặp từng dòng (try/catch bỏ qua dòng lỗi, duyệt tiếp — nguồn :9417):
        //     cập nhật `Ser_ROWarrantyReport` + `Ser_ROWarrantyReportServiceItems` + `Ser_ROWarrantyReportPartItems`
        //     sang `WarrantyStatus = 'ACCE'`, `ApprovedDate = yyyy-MM-dd` (ngày server, cắt giờ), `ApprovedBy`/`LogLU*`;
        //     nếu dòng công việc có `BulletinID` thì cập nhật `Btl_Bulletin_VIN` sang `Status = 'F'`.
        app.MapPost("/api/warrantyclaims/approve-dealer-auto", async (
            WarrantyDealerAutoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Claims ?? new List<WarrantyDealerAutoItemDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Bảng hồ sơ đầu vào rỗng.", code = "ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAutoTableNotBlank" });
            foreach (var r in rows)
            {
                if (r.RowId <= 0)
                    return Results.BadRequest(new { error = "ROWID không hợp lệ.", code = "ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAuto_InvalidROWID", rowId = r.RowId });
            }

            var who = !string.IsNullOrWhiteSpace(dto.PartnerUserCode)
                ? dto.PartnerUserCode!.Trim()
                : (user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system");
            var now = DateTime.Now;
            var apprDate = DateTime.Today;   // nguồn: objApprovedDate = dtimeSys.ToString("yyyy-MM-dd")

            var approved = new List<object>();
            var skipped = new List<object>();

            foreach (var r in rows)
            {
                var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == r.RowId);
                if (c is null)
                {
                    skipped.Add(new { rowId = r.RowId, error = "Ser_WarrantyReport_NotFound" });
                    continue;
                }

                var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == c.Id).ToListAsync();
                var bltIds = svcs.Where(x => x.BulletinID.HasValue && x.BulletinID.Value > 0)
                    .Select(x => x.BulletinID!.Value).Distinct().ToList();
                var bltVinsToFinish = new List<BulletinVin>();
                string? bltDealerCode = c.DealerCode;
                string? bltError = null;
                if (bltIds.Count > 0)
                {
                    // Fallback sang r.RoId khi c.RONo rỗng (theo V20.2023.Release.V2)
                    RepairOrder? ro = null;
                    if (!string.IsNullOrWhiteSpace(c.RONo))
                        ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == c.RONo);
                    else if (!string.IsNullOrWhiteSpace(r.RoId))
                    {
                        var roKey = r.RoId.Trim();
                        if (long.TryParse(roKey, out var roNum))
                            ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.Id == roNum || x.RONo == roKey));
                        else
                            ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roKey);
                    }
                    var frameNo = (ro?.Vin ?? c.Vin ?? "").Trim().ToUpperInvariant();
                    bltDealerCode = ro?.DealerCode ?? c.DealerCode;
                    var blts = await db.Bulletins.Where(x => x.OrgId == t.OrgId && bltIds.Contains(x.Id))
                        .Select(x => new { x.Id, x.BulletinNo }).ToListAsync();
                    foreach (var bid in bltIds)
                    {
                        var bno = blts.FirstOrDefault(x => x.Id == bid)?.BulletinNo;
                        if (bno is null || frameNo.Length == 0)
                        {
                            bltError = "Blt_Bulletin_NotFound";
                            break;
                        }
                        var bv = await db.BulletinVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bno && x.VinNo == frameNo);
                        if (bv is null)
                        {
                            bltError = "Blt_Bulletin_NotFound";
                            break;
                        }
                        // Nguồn BizCarSv.Bulletin.cs:581-607: nếu Btl_Bulletin_VIN đã Status='F' ⇒ ném Blt_Bulletin_HTCApproved, không âm thầm ghi đè
                        if (bv.Status == "F")
                        {
                            bltError = "Blt_Bulletin_HTCApproved";
                            break;
                        }
                        bltVinsToFinish.Add(bv);
                    }
                }
                if (bltError is not null)
                {
                    skipped.Add(new { rowId = r.RowId, error = bltError });
                    continue;
                }

                c.WarrantyStatus = "ACCE";
                c.ApprovedDate = apprDate;
                c.ApprovedBy = who;
                // Nguồn V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.WarrantyReport.cs:11542-11554:
                // Nếu gửi HMC thất bại nhưng duyệt lại BCBH thì đặt lại HMCApiStatus='P' để job đẩy lại (chỉ bỏ qua khi đã 'A' hoặc 'P')
                if (c.HMCApiStatus != "A" && c.HMCApiStatus != "P") c.HMCApiStatus = "P";
                c.LogLUDateTime = now;
                c.LogLUBy = who;
                c.UpdatedAt = now;

                foreach (var sv in svcs)
                {
                    sv.WarrantyStatus = "ACCE";
                    sv.ApprovedDate = apprDate;
                    sv.ApprovedBy = who;
                    sv.LogLUDateTime = now;
                    sv.LogLUBy = who;
                }

                foreach (var bv in bltVinsToFinish)
                {
                    bv.Status = "F";
                    if (!string.IsNullOrWhiteSpace(bltDealerCode)) bv.DealerCode = bltDealerCode;
                    bv.LogLUDateTime = now;
                    bv.LogLUBy = who;
                }

                var parts = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == c.Id).ToListAsync();
                foreach (var pt in parts)
                {
                    pt.WarrantyStatus = "ACCE";
                    pt.ApprovedDate = apprDate;
                    pt.ApprovedBy = who;
                    pt.LogLUDateTime = now;
                    pt.LogLUBy = who;
                    pt.UpdatedAt = now;
                }

                approved.Add(new { rowId = c.Id, c.ROWNo, c.WarrantyStatus, c.HMCApiStatus, serviceItemsUpdated = svcs.Count, partItemsUpdated = parts.Count, bulletinVinsUpdated = bltVinsToFinish.Count });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                approvedDate = apprDate,
                approvedBy = who,
                approvedCount = approved.Count,
                skippedCount = skipped.Count,
                approved,
                skipped,
                sourceMethod = "Ser_ROWarrantyReport_HTCApproved_ForDealerAuto (V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.WarrantyReport.cs:11542-11554 & BizCarSv.Bulletin.cs:581-607)",
            });
        }).RequireAuthorization();



        // #414 XOÁ báo cáo bảo hành — `Ser_ROWarrantyReport_Delete_New20191121`: không có ⇒ _ROWID_NotFound; SENT/CONF ⇒ _NotDelete_Sent;
        //   ACCE ⇒ _NotDelete_Accept; còn lại (PEND/REJ/REVERT) xoá lịch sử → dòng công việc → dòng phụ tùng → đính kèm → đầu phiếu.
        app.MapDelete("/api/warrantyclaims/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "Không tìm thấy báo cáo bảo hành.", code = "Ser_WarrantyReport_ROWID_NotFound" });
            if (c.WarrantyStatus is "SENT" or "CONF") return Results.BadRequest(new { error = "Báo cáo đã gửi HTC, không xoá được.", code = "Ser_WarrantyReport_NotDelete_Sent" });
            if (c.WarrantyStatus == "ACCE") return Results.BadRequest(new { error = "Báo cáo đã được chấp nhận, không xoá được.", code = "Ser_WarrantyReport_NotDelete_Accept" });
            db.WarrantyClaimTransactions.RemoveRange(await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyClaimServiceItems.RemoveRange(await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyClaimPartItems.RemoveRange(await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyAttachments.RemoveRange(await db.WarrantyAttachments.Where(x => x.OrgId == t.OrgId && x.ServiceWarrantyClaimId == id).ToListAsync());
            db.ServiceWarrantyClaims.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, c.ROWNo });
        }).RequireAuthorization();


        // ===== Gói dịch vụ (ServicePackage — port 1:1 FrmServicePackageCreate/Search, TCMotor/Services) =====
        // ===== 🔴 #550 VÁ TRA CỨU GÓI DỊCH VỤ THEO `SerServicePackageGet` — **KHÁC MÀN, KHÁC LỌC** =====
        // Nguồn: `BizCarSv.ServicePackage.cs:1329 SerServicePackageGet`. **Endpoint**: `GET /api/servicepackages` (vá).
        //
        // 📐 **DIFF `SerServicePackageGet` ↔ `SerServicePackageGetSearchCreateRO`** (#546) — hai hàm gần **giống hệt**,
        //   khác đúng **ba** điểm, và cả ba đều nói lên **hai màn khác nhau**:
        //   1) 🔴 Bản này lọc `Creator` và `IsPublicFlag` **THẲNG trong mệnh đề chính**;
        //      bản kia **comment cả hai** ở đó rồi áp lại trong **hai nhánh `Union`** (công khai ∪ riêng của mình).
        //      ⇒ Màn **quản lý gói** (đây) xem theo đúng bộ lọc người dùng chọn; màn **tạo lệnh sửa chữa** (#546)
        //        luôn hợp hai tập. **Không** dùng chung một endpoint.
        //   2) 🔴 Bản này **có thêm** bộ lọc `TakingTime` (thời gian thực hiện gói) — bản kia **không có**.
        //   3) ⚠️ Bản kia có thêm `IsPrivateFlag` và **không** có `TakingTime`; mã lỗi mặc định cũng khác
        //      (`SerServicePackageGet` vs `Ser_ServicePackage_GetRO` — **tên hằng lỗi không theo tên hàm**).
        //   ⇒ Đây là **cặp sinh đôi** đúng nghĩa: khác biệt thật nằm ở **danh sách mệnh đề lọc**, không ở WHERE
        //     tổng thể — đúng cảnh báo của luật #414.
        // ⚠️ Tám bộ lọc của nguồn đều qua `BuildClause` (bẫy #410) và **không có `order by`** ở câu cuối.
        // ⚠️ Hai cờ `strIsGetService`/`strIsGetPart` quyết định có ghép hai khối bảng con hay không —
        //   MiniHTC luôn trả **số đếm** dòng con (rẻ hơn) và có endpoint `/detail` riêng (#546) cho chi tiết.
        app.MapGet("/api/servicepackages", async (AppDbContext db, ITenantContext t, string? q, string? active,
            string? dealerCode, string? packageNo, string? packageName, string? takingTime,
            string? creator, DateTime? createdDate, string? isPublicFlag) =>
        {
            var query = db.ServicePackages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ServicePackageNo.Contains(q!) || (x.ServicePackageName != null && x.ServicePackageName.Contains(q!)));
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            // #550 sáu bộ lọc còn thiếu của nguồn (lọc THẲNG, không qua Union).
            if (!string.IsNullOrWhiteSpace(dealerCode)) query = query.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(packageNo)) query = query.Where(x => x.ServicePackageNo == packageNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(packageName)) query = query.Where(x => x.ServicePackageName != null && x.ServicePackageName!.Contains(packageName!.Trim()));
            var takingTimeInt = int.TryParse(takingTime, out var ttv) ? ttv : -1; if (!string.IsNullOrWhiteSpace(takingTime)) query = query.Where(x => x.TakingTime == takingTimeInt);
            if (!string.IsNullOrWhiteSpace(creator)) query = query.Where(x => x.Creator == creator!.Trim());
            if (createdDate is not null) query = query.Where(x => x.CreatedDate != null && x.CreatedDate!.Value.Date == createdDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(isPublicFlag)) query = query.Where(x => x.IsPublicFlag == isPublicFlag!.Trim());

            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ServicePackageNo, x.ServicePackageName, x.DealerCode, x.TakingTime, x.Description, x.Creator,
                x.CreatedDate, x.CreatedBy, x.IsPublicFlag, x.IsUserBasePrice, x.LogLUDateTime, x.LogLUBy,
                x.ServiceTotal, x.PartTotal, x.GrandTotal, x.FlagActive, x.UpdatedAt,   // #1353
                services = db.ServicePackageServices.Count(s => s.OrgId == t.OrgId && s.ServicePackageId == x.Id),
                parts = db.ServicePackageParts.Count(p => p.OrgId == t.OrgId && p.ServicePackageId == x.Id)
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                filtersAppliedDirectlyNotViaUnion = true,
                contrastWithCreateRoScreen = "#546 comment Creator + IsPublicFlag roi ap lai o hai nhanh Union",
                takingTimeFilterOnlyExistsHere = true,
                errorConstantDiffersFromFunctionName = "Ser_ServicePackage_GetRO (ham kia) vs SerServicePackageGet",
                sourceHasNoOrderBy = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #5900 ĐÓNG GAP #546 — TÌM GÓI DỊCH VỤ ĐỂ TẠO RO (`FrmROServicePackageSearchCreate`, chế độ tìm) =====
        // `#550` đã ghi: route `/api/servicepackages` ngay trên lọc THẲNG, KHÔNG replicate đúng màn này —
        // `SerServicePackageGetSearchCreateRO` (`BizCarSv.ServicePackage.cs:1794`, nhánh tìm-kiếm khi
        // `ServicePackageID` rỗng) UNION hai nhánh: ① `IsPublicFlag='1'` (gói DÙNG CHUNG — mọi người thấy) ∪
        // ② `Creator=<user hiện tại> AND IsPublicFlag='0'` (gói RIÊNG của CHÍNH người tạo). 🔴 Tên tham số client
        // `strIsPrivateFlagConditionList` ĐÁNH LẠC HƯỚNG — code áp đặt NÓ LÊN CHÍNH CỘT `sp.IsPublicFlag`
        // (`BizCarSv.ServicePackage.cs:1797`), KHÔNG PHẢI một cột "IsPrivateFlag" riêng — "riêng tư" chỉ là
        // `IsPublicFlag='0'` + đúng người tạo. KHÔNG có bộ lọc `TakingTime` ở hàm này (khác #550).
        // Đã đóng nợ bằng route riêng, Union đúng 2 nhánh, không dùng chung endpoint với #550 (đúng kết luận #550).
        app.MapGet("/api/servicepackages/search-for-ro", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? packageNo, string? packageName, string? creator,
            DateTime? createdDateFrom, DateTime? createdDateTo) =>
        {
            var cr = (creator ?? "").Trim();
            var q = db.ServicePackages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode!.Trim());
            if (!string.IsNullOrWhiteSpace(packageNo)) q = q.Where(x => x.ServicePackageNo.Contains(packageNo!.Trim()));
            if (!string.IsNullOrWhiteSpace(packageName)) q = q.Where(x => x.ServicePackageName != null && x.ServicePackageName!.Contains(packageName!.Trim()));
            if (createdDateFrom is not null) q = q.Where(x => x.CreatedDate != null && x.CreatedDate >= createdDateFrom);
            if (createdDateTo is not null) q = q.Where(x => x.CreatedDate != null && x.CreatedDate <= createdDateTo);
            // #5900: UNION 2 nhanh cua nguon — cong khai HOAC rieng cua chinh nguoi tao.
            q = q.Where(x => x.IsPublicFlag == "1" || (cr.Length > 0 && x.Creator == cr && x.IsPublicFlag == "0"));

            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ServicePackageNo, x.ServicePackageName, x.DealerCode, x.Description, x.Creator,
                x.CreatedDate, x.CreatedBy, x.IsPublicFlag, x.IsUserBasePrice,
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                unionOfPublicOrOwnPrivateNote = "#5900/#546: hai nhanh UNION cua nguon - cong khai (IsPublicFlag=1) HOAC rieng cua chinh nguoi tao (Creator=user VA IsPublicFlag=0). Tham so client ten 'IsPrivateFlag' nhung ap len CHINH cot IsPublicFlag, khong phai cot rieng.",
                noTakingTimeFilterHere = "Khac #550 (SerServicePackageGet): ham nay KHONG co bo loc TakingTime.",
                detailEndpointIsSeparate = "Chi tiet dich vu/phu tung cua 1 goi (khi double-click chon) dung /api/servicepackages/{id}/detail da port (#546/#551).",
            });
        }).RequireAuthorization();


        // #308 Tạo (ServicePackageID rỗng → SerServicePackageCreate) / sửa (có ID → SerServicePackageUpdate), BizCarSv.ServicePackage.cs:179/546.
        // Thay toàn bộ dòng CV + PT, tính tổng (Price×Factor mỗi dòng).
        app.MapPost("/api/servicepackages", async (ServicePackageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // Giá trị hằng — chép từ Const.Main.cs, KHÔNG chép tên lớp.
            const string kROTypeBDD = "BDD";                 // Ser_ROType_New.BDD (loại công việc)
            string[] kExpenseAllowedForBDD = { "ROREPAIR", "LOCAL" };   // Ser_ROType.RORepair / .ROLocal

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isCreate = dto.ServicePackageID is null;
            var no = (dto.ServicePackageNo ?? "").Trim();
            var name = (dto.ServicePackageName ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            ServicePackage? h = null;
            if (!isCreate)
            {
                // CheckExistServicePackage → Ser_ServicePackageNo_NotFound
                h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.ServicePackageID);
                if (h is null) return Results.NotFound(new { error = "Không tìm thấy gói dịch vụ (Ser_ServicePackageNo_NotFound).", dto.ServicePackageID });
            }
            // Create: CheckExistServicePackageNo chạy TRƯỚC CheckServicePackageFieldEmpty; Update: ngược lại (giữ thứ tự nguồn).
            async Task<bool> NoExists() => await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                && x.ServicePackageNo.ToUpper() == no.ToUpper() && (isCreate || x.Id != dto.ServicePackageID));
            if (isCreate && no != "" && await NoExists()) return Results.BadRequest(new { error = "Mã gói dịch vụ đã tồn tại ở đại lý (Ser_ServicePackageNo_Exist).", servicePackageNo = no });
            // CheckServicePackageFieldEmpty
            if (no == "") return Results.BadRequest(new { error = "Thiếu mã gói dịch vụ (Ser_ServicePackage_ServicePackageNoEmpty)." });
            if (dealer == "") return Results.BadRequest(new { error = "Thiếu mã đại lý (Ser_ServicePackage_DealerEmpty)." });
            if (name == "") return Results.BadRequest(new { error = "Thiếu tên gói dịch vụ (Ser_ServicePackage_ServicePackageNameEmpty)." });
            if (!isCreate && await NoExists()) return Results.BadRequest(new { error = "Mã gói dịch vụ đã tồn tại ở đại lý (Ser_ServicePackageNo_Exist).", servicePackageNo = no });
            // Guard form (FrmServicePackageCreate.CheckFieldEmpty/CheckFieldLength:770-830).
            if (dto.TakingTime is null) return Results.BadRequest(new { error = "Thiếu thời gian thực hiện (TakingTime)." });
            if (dto.TakingTime < 0) return Results.BadRequest(new { error = "Thời gian thực hiện phải trong khoảng 0..2147483647." });
            if (no.Length > 50) return Results.BadRequest(new { error = "Mã gói dịch vụ tối đa 50 ký tự." });
            if (name.Length > 200) return Results.BadRequest(new { error = "Tên gói dịch vụ tối đa 200 ký tự." });
            if ((dto.Description ?? "").Length > 500) return Results.BadRequest(new { error = "Mô tả tối đa 500 ký tự." });
            var svcs = dto.Services ?? new(); var parts = dto.Parts ?? new();
            // SerServicePackageCreate_ServiceTableNotBlank — CHỈ có ở Create (Update nguồn không chặn).
            if (isCreate && svcs.Count == 0) return Results.BadRequest(new { error = "Phần công lao động không được trống! (SerServicePackageCreate_ServiceTableNotBlank)" });
            decimal svcTotal = 0, partTotal = 0;
            var svcRows = new List<ServicePackageService>();
            // #309 Guard dòng (biz:378-475) — CHỈ ở Create; SerServicePackageUpdate KHÔNG kiểm dòng (0 hit ExpenseType/Raise trong 546-788).
            static bool Eq(string? a, string b) => string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase);
            foreach (var s in svcs)
            {
                if (string.IsNullOrWhiteSpace(s.SerCode)) return Results.BadRequest(new { error = "Có dòng công thiếu mã (SerServicePackageCreate_ServiceNotInList)." });
                if (isCreate)
                {
                    if (string.IsNullOrWhiteSpace(s.ExpenseType)) return Results.BadRequest(new { error = "Dòng công thiếu đối tượng thanh toán (SerServicePackageCreate_Invalid_ExpenseType).", s.SerCode });
                    if (string.IsNullOrWhiteSpace(s.ROType)) return Results.BadRequest(new { error = "Dòng công thiếu loại công việc (SerServicePackageCreate_Invalid_ROType).", s.SerCode });
                    // ROType=BDD (bảo dưỡng) chỉ cho ExpenseType ROREPAIR hoặc LOCAL.
                    if (Eq(s.ROType, "BDD") && !Eq(s.ExpenseType, "ROREPAIR") && !Eq(s.ExpenseType, "LOCAL"))
                        return Results.BadRequest(new { error = "Công BDD chỉ cho đối tượng thanh toán ROREPAIR/LOCAL (SerServicePackageCreate_Invalid_ExpenseType).", s.SerCode, s.ROType, s.ExpenseType });
                }
                var f = s.Factor <= 0 ? 1 : s.Factor; var amt = Math.Round(s.Price * f, 2);
                svcTotal += amt;
                // Nguồn ProcessSaveServicePackageServiceItem KHÔNG gán LogLU* cho dòng công (chỉ dòng PT có) ⇒ để NULL.
                svcRows.Add(new ServicePackageService { OrgId = t.OrgId, SerCode = s.SerCode.Trim(), SerName = s.SerName, Price = s.Price, Factor = f, Amount = amt,
                    ActManHour = s.ActManHour, VAT = s.VAT, Note = N(s.Note), ExpenseType = N(s.ExpenseType), ROType = N(s.ROType) });
            }
            var partRows = new List<ServicePackagePart>();
            var seenP = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts)
            {
                if (string.IsNullOrWhiteSpace(p.PartCode)) return Results.BadRequest(new { error = "Có dòng PT thiếu mã (SerServicePackageCreate_PartNotInStock)." });
                if (!seenP.Add(p.PartCode.Trim())) return Results.BadRequest(new { error = "Trùng mã PT trong gói: " + p.PartCode });
                if (isCreate)
                {
                    if (string.IsNullOrWhiteSpace(p.ExpenseType)) return Results.BadRequest(new { error = "Dòng PT thiếu đối tượng thanh toán (SerServicePackageCreate_Part_InvalidExpenseType).", p.PartCode });
                    if (!Eq(p.ExpenseType, "ROREPAIR") && !Eq(p.ExpenseType, "LOCAL") && !Eq(p.ExpenseType, "ROINSURANCE") && !Eq(p.ExpenseType, "ROWARRANTY"))
                        return Results.BadRequest(new { error = "Đối tượng thanh toán PT phải là ROREPAIR/LOCAL/ROINSURANCE/ROWARRANTY (SerServicePackageCreate_InvalidPart_ExpenseType).", p.PartCode, p.ExpenseType });
                }
                // Thành tiền PT = Price × Factor × Quantity (Frm:1022); Quantity rỗng coi như 1 (dòng mới Frm:491 Amount = Price).
                var f = p.Factor <= 0 ? 1 : p.Factor; var qty = p.Quantity ?? 1; var amt = Math.Round(p.Price * f * qty, 2);
                partTotal += amt;
                partRows.Add(new ServicePackagePart { OrgId = t.OrgId, PartCode = p.PartCode.Trim(), PartName = p.PartName, Price = p.Price, Factor = f, Amount = amt,
                    Quantity = p.Quantity, VAT = p.VAT, Note = N(p.Note), ExpenseType = N(p.ExpenseType), LogLUDateTime = now, LogLUBy = who });
            }
            static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
            if (isCreate)
            {
                // Create: CreatedDate = ngày server (bỏ qua strCreatedDate client), CreatedBy = user; cột rỗng thì không gán.
                h = new ServicePackage { OrgId = t.OrgId, CreatedDate = now.Date, CreatedBy = who };
                db.ServicePackages.Add(h);
            }
            else
            {
                // Update: CreatedDate lấy từ client, rỗng ⇒ NULL (mọi cột tuỳ chọn rỗng đều về NULL).
                h!.CreatedDate = DateTime.TryParse(dto.CreatedDate, out var cd) ? cd : null;
            }
            h.DealerCode = dealer; h.ServicePackageNo = no.ToUpperInvariant(); h.ServicePackageName = name;
            h.TakingTime = dto.TakingTime; h.Description = N(dto.Description); h.Creator = N(dto.Creator);
            h.IsPublicFlag = N(dto.IsPublicFlag); h.IsUserBasePrice = N(dto.IsUserBasePrice);
            h.LogLUDateTime = now; h.LogLUBy = who;
            h.ServiceTotal = svcTotal; h.PartTotal = partTotal; h.GrandTotal = svcTotal + partTotal; h.UpdatedAt = now;
            await db.SaveChangesAsync();
            db.ServicePackageServices.RemoveRange(db.ServicePackageServices.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == h.Id));
            db.ServicePackageParts.RemoveRange(db.ServicePackageParts.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == h.Id));
            foreach (var s in svcRows) { s.ServicePackageId = h.Id; db.ServicePackageServices.Add(s); }
            foreach (var p in partRows) { p.ServicePackageId = h.Id; db.ServicePackageParts.Add(p); }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                h.Id, h.ServicePackageNo, h.ServiceTotal, h.PartTotal, h.GrandTotal,
                guardsAddedFromSource = new[] { "ServiceTableNotBlank", "ServiceNotInList",
                    "Invalid_ExpenseType", "Invalid_ROType", "BDD => ExpenseType in (ROREPAIR, LOCAL)",
                    "CheckExistServicePackageNo" },
                twoConstantClassesLookAlike = "Ser_ROType (doi tuong thanh toan) vs Ser_ROType_New (loai cong viec)",
                roLocalValueHasNoRoPrefix = "Ser_ROType.ROLocal = \"LOCAL\"",
            });
        }).RequireAuthorization();


        // #308 SerServicePackageDelete (BizCarSv.ServicePackage.cs:1165): xoá CỨNG dòng CV + PT rồi header.
        app.MapPost("/api/servicepackages/{id}/delete", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { error = "Không tìm thấy gói dịch vụ (Ser_ServicePackageNo_NotFound).", id });
            db.ServicePackageServices.RemoveRange(db.ServicePackageServices.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id));
            db.ServicePackageParts.RemoveRange(db.ServicePackageParts.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id));
            db.ServicePackages.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { id, deleted = true });
        }).RequireAuthorization();


        // merge: gỡ route trùng: app.MapPost("/api/servicepackages/{id:long}/delete", async (long id, AppDbContext db, ITenantContext

        // ===== 🔴 #548 SỬA GÓI DỊCH VỤ — `SerServicePackageUpdate`, VÀ MỘT LỜI GỌI GUARD **LẶP THỪA** =====
        // Nguồn: `BizCarSv.ServicePackage.cs:546 SerServicePackageUpdate`. Endpoint: `POST /api/servicepackages/{id}/update`.
        // **§12**: thêm 7 cột `DealerCode · TakingTime · Description · Creator · CreatedDate · IsPublicFlag · IsUserBasePrice`.
        //
        // 📐 **DIFF `Create` ↔ `Update`** (luật #404) — khác ở **guard**, không ở phần ghi:
        //   · `Create`: `CheckExistServicePackageNo` (chặn trùng mã).
        //   · `Update`: `CheckExistServicePackage(ID)` · `CheckServicePackageFieldEmpty(No, DealerCode, Name)`
        //     · `CheckExistServicePackage(ID)` **LẦN HAI** · `CheckExistServicePackageNoModify(No, DealerCode, ID)`.
        // 🔴 **`CheckExistServicePackage` ĐƯỢC GỌI HAI LẦN, CÙNG THAM SỐ, CÁCH NHAU MỘT LỜI GỌI** —
        //   lần thứ hai **thừa hoàn toàn** (cùng họ `SetDataRowStateOfAllRows` gọi hai lần ở #528).
        //   Vô hại về kết quả, nhưng là **một truy vấn DB thừa mỗi lần sửa gói**.
        // 🔴 **Chống trùng khi SỬA dùng hàm KHÁC**: `…NoModify(No, DealerCode, **ID**)` — có thêm `ID` để
        //   **loại trừ chính bản ghi đang sửa**; nếu port dùng nhầm hàm của `Create` thì **không sửa được**
        //   chính gói đó (tự báo trùng với chính mình). ⚠️ Khoá chống trùng là **cặp** `(No, DealerCode)`,
        //   không phải riêng `No` — nghĩa là **hai đại lý được dùng chung một mã gói**.
        // 🔴 **Rỗng ⇒ `DBNull`** cho **năm** cột (`TakingTime · Description · Creator · CreatedDate · IsPublicFlag`
        //   · `IsUserBasePrice`): ở đây gửi rỗng là **XOÁ** — ngược hẳn #528 (rỗng = giữ nguyên).
        //   Ba cột bắt buộc (`No · DealerCode · Name`) được `CheckServicePackageFieldEmpty` chặn từ trước.
        // ⚠️ `ServicePackageNo` được `.ToUpper()` trước khi ghi (chuẩn hoá **chỉ ở nhánh sửa**).
        app.MapPost("/api/servicepackages/{id:long}/update", async (long id, ServicePackageUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // CheckExistServicePackage(ID) — nguồn gọi HAI lần; ở đây một lần là đủ (nêu cờ).
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { error = "CheckExistServicePackage: không tìm thấy gói.", id });

            // CheckServicePackageFieldEmpty(No, DealerCode, Name) — ba trường BẮT BUỘC.
            var no = (dto.PackageNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.PackageName ?? "").Trim();
            if (no.Length == 0 || dealer.Length == 0 || name.Length == 0)
                return Results.BadRequest(new
                {
                    error = "CheckServicePackageFieldEmpty: thiếu ServicePackageNo / DealerCode / ServicePackageName.",
                    packageNo = no, dealerCode = dealer, packageName = name,
                });

            // CheckExistServicePackageNoModify(No, DealerCode, ID) — trùng theo CẶP (No, DealerCode), TRỪ chính mình.
            var dup = await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id
                && x.ServicePackageNo == no.ToUpperInvariant() && x.DealerCode == dealer);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "CheckExistServicePackageNoModify: mã gói đã tồn tại ở đại lý này.",
                    packageNo = no, dealerCode = dealer,
                    uniqueKeyIsPair = "(ServicePackageNo, DealerCode)",
                });

            h.ServicePackageNo = no.ToUpperInvariant();          // nguồn .ToUpper() CHỈ ở nhánh sửa
            h.DealerCode = dealer;
            h.ServicePackageName = name;
            // Rỗng ⇒ null (khuôn DBNull của nguồn: gửi rỗng XOÁ).
            h.TakingTime = int.TryParse(dto.TakingTime?.ToString(), out var tt2) ? tt2 : null;
            h.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description;
            h.Creator = string.IsNullOrWhiteSpace(dto.Creator) ? null : dto.Creator;
            h.CreatedDate = dto.CreatedDate;
            h.IsPublicFlag = string.IsNullOrWhiteSpace(dto.IsPublicFlag) ? null : dto.IsPublicFlag;
            h.IsUserBasePrice = string.IsNullOrWhiteSpace(dto.IsUserBasePrice) ? null : dto.IsUserBasePrice;
            h.UpdatedAt = DateTime.Now;
            // #1050: SerServicePackageUpdate ghi LogLUDateTime/LogLUBy (alColumnEffective, không guard rỗng).
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            // #1011: chỉ đụng vào hai bảng con khi client THẬT SỰ gửi danh sách (khác `null`) — nguồn luôn nhận
            // dsFull (không có null) nên XOÁ-RỒI-CHÈN-LẠI vô điều kiện; Mini thêm lằn ranh "null = không đụng"
            // để tránh xoá trắng khi client chỉ gửi 9 trường đầu phiếu (payload rút gọn), giống #1010.
            int? newServiceCount = null, newPartCount = null;
            if (dto.Services is not null)
            {
                db.ServicePackageServices.RemoveRange(db.ServicePackageServices.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == h.Id));
                decimal svcTotal2 = 0;
                foreach (var s in dto.Services)
                {
                    if (string.IsNullOrWhiteSpace(s.SerCode)) continue;
                    var f = s.Factor <= 0 ? 1 : s.Factor; var amt = Math.Round(s.Price * f, 2);
                    svcTotal2 += amt;
                    db.ServicePackageServices.Add(new ServicePackageService { OrgId = t.OrgId, ServicePackageId = h.Id,
                        SerCode = s.SerCode.Trim(), SerName = s.SerName, ExpenseType = s.ExpenseType, ROType = s.ROType,
                        Price = s.Price, Factor = f, Amount = amt, ActManHour = s.ActManHour, VAT = s.VAT, Note = s.Note });
                }
                h.ServiceTotal = svcTotal2; newServiceCount = dto.Services.Count;
            }
            if (dto.Parts is not null)
            {
                db.ServicePackageParts.RemoveRange(db.ServicePackageParts.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == h.Id));
                decimal partTotal2 = 0; var seenP2 = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var p in dto.Parts)
                {
                    if (string.IsNullOrWhiteSpace(p.PartCode) || !seenP2.Add(p.PartCode.Trim())) continue;
                    var f = p.Factor <= 0 ? 1 : p.Factor; var amt = Math.Round(p.Price * f, 2);
                    partTotal2 += amt;
                    db.ServicePackageParts.Add(new ServicePackagePart { OrgId = t.OrgId, ServicePackageId = h.Id,
                        PartCode = p.PartCode.Trim(), PartName = p.PartName, Price = p.Price, Factor = f, Amount = amt,
                        Quantity = p.Quantity, VAT = p.VAT, Note = p.Note, ExpenseType = p.ExpenseType });
                }
                h.PartTotal = partTotal2; newPartCount = dto.Parts.Count;
            }
            if (newServiceCount.HasValue || newPartCount.HasValue) h.GrandTotal = h.ServiceTotal + h.PartTotal;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                h.Id, h.ServicePackageNo, h.DealerCode, h.ServicePackageName, h.TakingTime, h.Description,
                h.Creator, h.CreatedDate, h.IsPublicFlag, h.IsUserBasePrice,
                h.ServiceTotal, h.PartTotal, h.GrandTotal, services = newServiceCount, parts = newPartCount,
                duplicateGuardExcludesSelf = "CheckExistServicePackageNoModify(No, DealerCode, ID)",
                uniqueKeyIsPair = "(ServicePackageNo, DealerCode) — hai dai ly duoc trung ma goi",
                emptyMeansClear = "5 cot: TakingTime/Description/Creator/CreatedDate/IsPublicFlag/IsUserBasePrice",
                duplicateGuardCallInSource = "CheckExistServicePackage(ID) goi HAI lan cung tham so — lan hai thua",
                packageNoUpperCasedOnUpdateOnly = true,
            });
        }).RequireAuthorization();


        // ===== 🔴 #546 VÁ CHI TIẾT GÓI DỊCH VỤ THEO `SerServicePackageGetSearchCreateRO` =====
        // Nguồn: `BizCarSv.ServicePackage.cs:1582 SerServicePackageGetSearchCreateRO` (kênh ClientService).
        // Bản port cũ trả gói + hai bảng con **giá cố định trên dòng**; nguồn còn kèm **giá hiệu lực** và **tồn kho**.
        //
        // 🔴 **GIÁ PHỤ TÙNG LẤY THEO NGÀY HIỆU LỰC** (đúng luật #412 — danh mục CÓ hiệu lực và CÓ dùng):
        //     `left join (SELECT PartPriceID, PartId, Price, DateEffect,`
        //     `   RANK() OVER(PARTITION BY PartId ORDER BY DateEffect DESC) AS rn`
        //     ` FROM Ser_Inv_Partprice WHERE DateEffect <= <hôm nay> and IsActive = '1') tmpprice WHERE rn = 1`
        //   ⇒ Giá **mới nhất còn hiệu lực tính đến hôm nay**, chỉ lấy dòng `IsActive = '1'`.
        //   🔴 **DÙNG `RANK()` CHỨ KHÔNG PHẢI `ROW_NUMBER()`**: hai bảng giá **cùng `DateEffect`** cho cùng mã
        //     ⇒ **cả hai đều có `rn = 1`** ⇒ `left join` **NHÂN ĐÔI dòng phụ tùng** của gói, và tổng tiền
        //     hiển thị bị đếm lặp. Port lấy **một** dòng (mới nhất, rồi tới Id lớn nhất) + đếm `priceTies`
        //     để nêu đúng chỗ nguồn sẽ nhân dòng.
        //   ⚠️ Mốc so là **CHUỖI**: `Replace(CONVERT(VARCHAR, Getdate(), 111), '/', '-')` ⇒ `yyyy-mm-dd`.
        // 🔴 **`InventoryQuantity` Ở ĐÂY CHỈ LÀ TỒN KHO**: `(isnull(sb.TotalInStock, 0))` — **không** cộng
        //   "hàng đang về" như màn hẹn (#544). Xác nhận lần thứ hai rằng **hai công thức là chủ đích**,
        //   không hợp nhất (đã ghi ở `/api/serviceparts/{code}/inventory`).
        // ⚠️ Bảng con nối `INNER JOIN Ser_Mst_Part` ⇒ phụ tùng **đã xoá khỏi danh mục** thì **rơi khỏi gói**
        //   (luật #410) — khác các bảng con của lịch hẹn (#544) vốn `left join`.
        // ⚠️ Ở câu lọc gói: hai mệnh đề bị **comment trong bảng lọc đầu** rồi áp lại ở **hai nhánh `Union`** —
        //   nhánh 1 lọc `IsPublicFlag`, nhánh 2 lọc `Creator` + `IsPrivateFlag` ⇒ *gói công khai* **hợp** *gói riêng
        //   của người tạo*. `Union` (không `ALL`) nên gói vừa công khai vừa của mình **chỉ ra một lần**.
        // ⚠️ `case sp.IsUserBasePrice when 1 then N'Giá chung' when 0 then N'Giá theo gói dịch vụ'
        //   else N'Giá theo gói dịch vụ' end` — **nhánh `else` trùng nhánh `0`** ⇒ NULL cũng hiện *"Giá theo gói"*.
        app.MapGet("/api/servicepackages/{id}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            // ===== 🔴 #551 HAI BỘ GIÁ SONG SONG — nguồn `SerServicePackageGetSearchCreateRO`
            // (`BizCarSv.ServicePackage.cs:1707` phần/`:1758` dịch vụ). Port cũ chỉ trả giá CHỐT trên gói
            // (Price/Amount) — thiếu bộ giá HIỆN HÀNH trong danh mục (NewPrice/NewVAT/NewAmount) để màn tạo
            // lệnh sửa chữa từ gói cho người dùng thấy chênh lệch giá từ lúc lập gói đến hôm nay.
            var svcRows551 = await db.ServicePackageServices.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id).AsNoTracking().ToListAsync();
            var svcCodes551 = svcRows551.Select(x => x.SerCode).ToList();
            var svcMaster551 = (await db.ServiceItemMsts.Where(m => m.OrgId == t.OrgId && svcCodes551.Contains(m.SerCode))
                .Select(m => new { m.SerCode, m.Price, m.Vat, m.StdManHour, m.FlagWarranty }).ToListAsync())
                .GroupBy(m => m.SerCode).ToDictionary(g => g.Key, g => g.First());
            var svcs = svcRows551.Select(x =>
            {
                svcMaster551.TryGetValue(x.SerCode, out var m);
                return new
                {
                    x.SerCode, x.SerName, x.Price, x.Factor, x.Amount, x.ActManHour, x.VAT, x.Note, x.ExpenseType, x.ROType, x.LogLUDateTime, x.LogLUBy,
                    StdManHour = m?.StdManHour, NewPrice = m?.Price, NewVAT = m?.Vat,
                    NewAmount = m is null ? (decimal?)null : x.Factor * m.Price,
                    FlagWarranty = m?.FlagWarranty,
                    PriceChanged = m is not null && m.Price != x.Price,
                    // Ba cột nguồn ghi HẰNG SỐ CỨNG (không đọc từ đâu) — giữ để khớp hình dạng khi tạo RO từ gói.
                    WarrantyStatus = "", InsurancePrice = 0.0m, CamID = "",
                };
            }).ToList();

            var partRows551 = await db.ServicePackageParts.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id).AsNoTracking().ToListAsync();
            var partCodes551 = partRows551.Select(x => x.PartCode).ToList();
            var partMaster551 = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes551.Contains(p.PartCode))
                .Select(p => new { p.PartCode, p.PartID, p.Price, p.VAT, p.FlagInTST }).ToListAsync())
                .GroupBy(p => p.PartCode).ToDictionary(g => g.Key, g => g.First());
            var today551 = DateTime.Now.Date;
            var prices551 = await db.PartPrices.Where(p => p.OrgId == t.OrgId && partCodes551.Contains(p.PartCode)
                    && p.EffectiveDate <= today551 && p.IsActive == "1")
                .Select(p => new { p.Id, p.PartCode, p.Price, p.PriceVAT, p.EffectiveDate }).ToListAsync();
            var stock551 = await db.PartStocks.Where(s => s.OrgId == t.OrgId && partCodes551.Contains(s.PartCode))
                .GroupBy(s => s.PartCode).Select(g => new { PartCode = g.Key, OnHand = g.Sum(x => x.OnHand) }).ToListAsync();
            var parts = partRows551.Select(x =>
            {
                partMaster551.TryGetValue(x.PartCode, out var p);
                var eff = prices551.Where(e => e.PartCode == x.PartCode)
                    .OrderByDescending(e => e.EffectiveDate).ThenByDescending(e => e.Id).FirstOrDefault();
                var newPrice551 = eff?.Price ?? p?.Price;
                return new
                {
                    x.PartCode, x.PartName, x.Price, x.Factor, x.Amount, x.Quantity, x.VAT, x.Note, x.ExpenseType, x.LogLUDateTime, x.LogLUBy,
                    NewVAT = p?.VAT, NewPrice = newPrice551,
                    NewAmount = newPrice551 is null ? (decimal?)null : x.Factor * newPrice551 * x.Quantity,
                    PartPriceId = eff?.Id, FlagInTST = p?.FlagInTST,
                    InventoryQuantity = stock551.FirstOrDefault(s => s.PartCode == x.PartCode)?.OnHand ?? 0m,
                    PriceChanged = newPrice551 is not null && newPrice551 != x.Price,
                    WarrantyStatus = "", InsurancePrice = 0.0m, CamID = "",
                };
            }).ToList();

            return Results.Ok(new { h.Id, h.ServicePackageNo, h.ServicePackageName, h.DealerCode, h.TakingTime, h.Description, h.Creator,
                h.CreatedDate, h.CreatedBy, h.IsPublicFlag, h.IsUserBasePrice, h.LogLUDateTime, h.LogLUBy,
                h.ServiceTotal, h.PartTotal, h.GrandTotal, services = svcs, parts });
        }).RequireAuthorization();


        app.MapPost("/api/servicepackages/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            h.FlagActive = h.FlagActive == "1" ? "0" : "1"; h.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.Id, h.FlagActive });
        }).RequireAuthorization();


        // ===== Master hãng bảo hiểm DV (SerInsurance — port 1:1 FrmInsuranceCreate/Search, TCMotor DMSCarSv) =====
        // #381 bản CHUẨN của Ser_Insurance (song sinh ServiceInsurance đã gộp vào). Cột theo TblInsurance (Telephone/Taxcode/Website/DealerCode);
        //   ValidateInput bắt buộc InsNo + InsVieName + Address (nguyên văn thông báo form gốc). Màn này tạo + sửa (FrmInsuranceModify) ⇒ upsert.
        app.MapGet("/api/serinsurances", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerInsurances.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.InsNo.Contains(q!) || x.InsVieName!.Contains(q!));
            var items = await qry.OrderBy(x => x.InsNo).Take(500).Select(x => new { x.Id, x.InsNo, x.InsVieName, x.InsEngName, x.Address, x.Email, x.Telephone, x.Fax, x.Website, x.Taxcode, x.Description, x.DealerCode, x.FlagActive,  x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1272 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/serinsurances", async (SerInsuranceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (dto.InsNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Phải nhập vào mã hãng bảo hiểm." });
            if (string.IsNullOrWhiteSpace(dto.InsVieName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Phải nhập vào tên tiếng việt." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Phải nhập vào địa chỉ." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email!.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_INVALID_EMAIL", message = "Email không hợp lệ." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var dealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            // #1199 SUA BUG THAT: nguon checkExistSerIns/checkCreateExistSerIns (BizCarSv.Service.cs:8868/8925)
            // khoa TON TAI theo BO DOI (InsNo, DealerCode) — port cu khoa InsNo TOAN CUC (cung lop bug #1008 da
            // vá cho ServiceInsurance/api/insurances, bang nay la BAN PORT THU HAI cua CUNG mot nguon).
            var row = await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo.ToUpper() == no.ToUpper() && x.DealerCode == dealerCode);
            var by1199 = (partnerUserCode ?? "system").Trim(); var now1199 = DateTime.Now;
            var isNewIns1199 = row is null;
            if (row is null) { row = new SerInsurance { OrgId = t.OrgId, InsNo = no, DealerCode = dealerCode, FlagActive = "1" }; db.SerInsurances.Add(row); }
            // #1199: SerInsuranceCreate (:9308+9396-9399) ghi du 4 cot nhat ky khi TAO; SerInsuranceUpdate
            // (:9147+9236-9237) chi ghi LogLUDateTime/LogLUBy khi SUA.
            if (isNewIns1199) { row.CreatedDate = now1199; row.CreatedBy = by1199; }
            row.LogLUDateTime = now1199; row.LogLUBy = by1199;
            row.InsVieName = dto.InsVieName; row.InsEngName = dto.InsEngName; row.Address = dto.Address; row.Email = dto.Email; row.Telephone = dto.Telephone; row.Fax = dto.Fax; row.Taxcode = dto.Taxcode; row.Description = dto.Description; row.UpdatedAt = now1199;
            row.Website = dto.Website;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsNo, row.InsVieName, row.InsEngName, row.Address, row.Email, row.Telephone, row.Fax, row.Website, row.Taxcode, row.Description, row.DealerCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/serinsurances/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Insurance_NotExist" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1199: nhất quán với POST cùng bảng (LogLUBy đã đóng ở nhánh sửa của SerInsuranceUpdate).
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsNo, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                sourceActuallyHardDeletesNotToggle = "SerInsuranceDelete (BizCarSv.Service.cs:9475) la XOA CUNG (delete Ser_InsuranceCustomer + Ser_Insurance theo InsNo+DealerCode), KHONG co ham doi FlagActive nao trong nguon — toggle o day la thiet ke rieng cua Mini, giu nguyen vi doi sang xoa cung se mat du lieu; chua co bang con SerInsuranceCustomer tuong ung o bang nay (khac /api/insurances da co)." });
        }).RequireAuthorization();


        // `SerInsuranceDelete` (BizCarSv.Service.cs:9475): xoá CỨNG bản ghi theo mã/id, guard 404 `ErrCarSv.Ser_Insurance_NotExist`.
        app.MapDelete("/api/serinsurances/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Insurance_NotExist" });
            db.SerInsurances.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== Master thương hiệu xe dịch vụ (ServiceTradeMark — port 1:1 FrmTradeMarkCreate/Search, TCMotor DMSCarSv/Admin) =====
        // #915 §12: nguồn Ser_Mst_TradeMark_Create/_Update đều ghi DealerCode — trước đây phải lách bằng cách
        // lấy DealerCode của RO ở /api/osveloca/ro/{roNo}/catalogs, nay đã có cột thật trên chính bản ghi.
        app.MapGet("/api/servicetrademarks", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TradeMarkCode.Contains(q!) || x.TradeMarkName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TradeMarkCode).Take(500).Select(x => new { x.Id, x.TradeMarkCode, x.TradeMarkName, x.DealerCode, x.FlagActive,
                x.Logo, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1343 §12 + #1508 echo Logo (nguon t.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/servicetrademarks/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_TradeMark_NotFound", id });
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.TradeMarkName, row.DealerCode, row.FlagActive, row.Logo, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapGet("/api/servicetrademarks/{dealerCode}/{code}", async (string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var d = (dealerCode ?? "").Trim();
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == c && x.DealerCode == d);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_TradeMark_NotFound", dealerCode = d, code = c });
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.TradeMarkName, row.DealerCode, row.FlagActive, row.Logo, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicetrademarks", async (ServiceTradeMarkDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.TradeMarkCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_TradeMarkCodeNotEmty", message = "Chưa nhập mã thương hiệu." });
            if (string.IsNullOrWhiteSpace((dto.TradeMarkName ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên thương hiệu." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == code && x.DealerCode == dto.DealerCode);
            // #1049: Ser_Mst_TradeMark_Create ghi CreatedDate/CreatedBy lúc TẠO.
            if (row is null)
            {
                row = new ServiceTradeMark
                {
                    OrgId = t.OrgId,
                    TradeMarkCode = code,
                    DealerCode = dto.DealerCode,
                    CreatedAt = DateTime.Now,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? (partnerUserCode ?? "system").Trim()
                };
                db.ServiceTradeMarks.Add(row);
            }
            row.TradeMarkName = dto.TradeMarkName; row.UpdatedAt = DateTime.Now;
            if (dto.DealerCode != null) row.DealerCode = dto.DealerCode;
            if (dto.Logo != null) row.Logo = dto.Logo;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1128 §12: nguồn `Ser_Mst_TradeMark_Create` LẪN `_Update` đều ghi `LogLUDateTime`/`LogLUBy` =
            // strPartnerUserCode (thêm 2 cột vào entity, chưa từng có) — endpoint này gộp cả hai nhánh nên ghi vô điều kiện.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.TradeMarkName, row.DealerCode, row.FlagActive, row.Logo, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicetrademarks/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Mst_TradeMark_NotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1128: toggle = gọi Ser_Mst_TradeMark_Update đổi IsActive — hàm nguồn luôn ghi 2 cột nhật ký.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicetrademarks/{dealerCode}/{code}/toggle", async (string dealerCode, string code, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim();
            var d = (dealerCode ?? "").Trim();
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == c && x.DealerCode == d);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_TradeMark_NotFound", dealerCode = d, code = c });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.DealerCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== 🔴🔴 #965 `Ser_Mst_TradeMark_Delete` (LIVE, `BizCarSv.Master.cs:1778`) — XOÁ CỨNG CÓ GUARD THAM CHIẾU
        //   THẬT, CHƯA CÓ =====
        // Khác #963/#964 (PartType/ServiceType — Delete KHÔNG kiểm tham chiếu): TradeMark có guard THẬT
        // `CheckTrademarkForDelete` — chặn xoá nếu còn `Ser_MST_Model` (dòng xe) nào đang gán TradeMarkCode này
        // (cùng DealerCode). Chỉ có `toggle` (soft) từ trước, chưa có xoá cứng thật.
        app.MapDelete("/api/servicetrademarks/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Mst_TradeMark_NotFound" });
            var inUse = await db.ServiceModels.AnyAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == row.TradeMarkCode && x.DealerCode == row.DealerCode);
            if (inUse) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_TradeMark_Delete_UserAnother",
                message = "Còn dòng xe (Ser_MST_Model) đang dùng thương hiệu này ở cùng đại lý — không xoá được." });
            db.ServiceTradeMarks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        app.MapDelete("/api/servicetrademarks/{dealerCode}/{code}", async (string dealerCode, string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var d = (dealerCode ?? "").Trim();
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == c && x.DealerCode == d);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_TradeMark_NotFound", dealerCode = d, code = c });
            var inUse = await db.ServiceModels.AnyAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == row.TradeMarkCode && x.DealerCode == row.DealerCode);
            if (inUse) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_TradeMark_Delete_UserAnother",
                message = "Còn dòng xe (Ser_MST_Model) đang dùng thương hiệu này ở cùng đại lý — không xoá được." });
            db.ServiceTradeMarks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c, dealerCode = d });
        }).RequireAuthorization();


        // ===== 🔴 #1519 `Ser_Mst_TradeMark_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:2113`) — GET DANH MỤC THƯƠNG HIỆU =====
        // Nguồn `BizCarSv.Master.cs:1515` — `select t.* from Ser_Mst_TradeMark t` với 4 bộ lọc:
        //   `t.TradeMarkCode` (list `|`, `BuildClauseConditionList`) · `t.TradeMarkName` **LIKE**
        //   (`BuildClauseConditionSingle`) · `t.DealerCode` (list `|`) · `t.IsActive` (list `|`).
        // ⚠️ Route `/api/servicetrademarks` (POST) + `/{id}/toggle` + DELETE đã có, nhưng KHÔNG có GET nào
        //   theo bộ lọc nguồn ⇒ đây là GAP thật (grep `Ser_Mst_TradeMark_Get` = 0 hit).
        // 📌 §12: entity `ServiceTradeMark` đã đủ cột (t.* = cả bảng, kể cả `Logo` #1508) — không thêm field mới.
        // 3B: hai cây nguồn (V20 vs V20.2023.Release) — thân hàm `Ser_Mst_TradeMark_Get` md5 KHỚP (1050e6fd).
        app.MapGet("/api/servicetrademarks/get", async (AppDbContext db, ITenantContext t,
            string? tradeMarkCodeList, string? tradeMarkNamePattern, string? dealerCodeList, string? isActiveList) =>
        {
            var qry = db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.TradeMarkCode", strTradeMarkCodeList, "|") — danh sách phân tách bằng '|'.
            if (!string.IsNullOrWhiteSpace(tradeMarkCodeList))
            {
                var codes = tradeMarkCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => codes.Contains(x.TradeMarkCode));
            }
            // BuildClauseConditionSingle("and", "t.TradeMarkName", "like", …) — LIKE, không phải khớp chính xác.
            if (!string.IsNullOrWhiteSpace(tradeMarkNamePattern)) qry = qry.Where(x => x.TradeMarkName != null && x.TradeMarkName.Contains(tradeMarkNamePattern!));
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dlrs = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dlrs.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.FlagActive));
            }
            var items = await qry.OrderBy(x => x.TradeMarkCode)
                .Select(x => new { x.Id, x.TradeMarkCode, x.TradeMarkName, x.DealerCode, x.FlagActive, x.Logo,
                    x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1519 = "#1519: Ser_Mst_TradeMark_Get — BizCarSv.Master.cs:1515, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2113",
                echoAllColumnsFromStar = "#1519: nguon SELECT t.* => moi cot Ser_Mst_TradeMark phai co o GET (bai hoc #539)",
                twoTreesMatch = "3B: than ham Ser_Mst_TradeMark_Get md5 KHOP giua V20 va V20.2023.Release (1050e6fd)" });
        }).RequireAuthorization();


        // ===== 🔴 #1486 `Ser_MST_ROWarrantyWork` — DANH MỤC CÔNG BẢO HÀNH HÃNG (CRUD 1:1) =====
        // Nguồn: `BizCarSv.AssignmentOfWork.cs` — `_Get` (:3388, SELECT `smroww.*`), `_Save` (:4036, insert/update),
        // `_Delete` (:5378, xoá CỨNG theo `ROWWorkCode`). Ba `[WebMethod]` LIVE ở `HTCWSCarSv/WSCarSv.asmx.cs`
        // (:36048/:36082/:36238) gọi thẳng bản trần ⇒ đây là bản LIVE. Bảng ở DB CommonCenter (dùng chung).
        // `_Get` lọc theo `ROWWorkCode`/`ROWWorkName`/`Model`/`FlagActive` (bài học #540: áp đủ tham số).
        app.MapGet("/api/rowwarrantyworks", async (AppDbContext db, ITenantContext t, string? rowWorkCode, string? rowWorkName, string? model, string? flagActive) =>
        {
            var qry = db.ROWarrantyWorks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rowWorkCode)) qry = qry.Where(x => x.ROWWorkCode == rowWorkCode);
            if (!string.IsNullOrWhiteSpace(rowWorkName)) qry = qry.Where(x => x.ROWWorkName != null && x.ROWWorkName.Contains(rowWorkName!));
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ROWWorkCode).Take(500).Select(x => new { x.Id, x.ROWWorkCode, x.ROWWorkName, x.Model,
                x.RateHour, x.Price, x.RatePrice, x.VAT, x.Remark, x.AppTypeCode, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1486 §12 — echo đủ cột (nguồn SELECT smroww.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();
    }
}

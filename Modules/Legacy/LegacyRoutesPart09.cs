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

        // ===== đŸ”´ #1511 `Ser_Mst_Part_PartExtra_Get` (LIVE, `BizCarSv.Service.cs:4026`, WS `HTCWSCarSv/WSCarSv.asmx.cs:36303`) =====
        // Nguá»“n: `Ser_MST_Part t` INNER JOIN `Ser_Mst_PartGroup pg` INNER JOIN `Ser_MST_PartExtra smstpe` (on PartCode,
        //   `smstpe.FlagActive='1'`) â€” chá»‰ phá»¥ tĂ¹ng CĂ“ trong danh má»¥c phá»¥ tĂ¹ng phĂ¡t sinh. Lá»c: `t.DealerCode` (list) Â·
        //   `t.PartCode like` Â· (`t.VieName like` OR `t.EngName like` cĂ¹ng `strPartNameList`) Â· `t.IsActive` (list).
        //   â ï¸ `strPartCodeList` dĂ¹ng nhÆ° PATTERN LIKE (khĂ´ng pháº£i list) â€” nguá»“n `BuildClauseConditionSingle(..., "like", ...)`.
        //   â ï¸ `strPartNameList` Ă¡p cho Cáº¢ `EngName` LáºªN `VieName` (OR) â€” cĂ¹ng má»™t tham sá»‘ hai cá»™t.
        // Káº¿t quáº£ (K10) = cá»™t `Ser_MST_Part` + ECHO: `TotalLimit` (smstpe) Â· `PartGroupName` (pg) Â· `PartTypeName` (pt) Â·
        //   `Factor` (isnull(mcpf.Factor, mct.CusFactor) vá»›i `CusTypeID = NULL`) Â· `InStockQuantity`/`InShipmentQuantity`/
        //   `CouldUseQuantity`/`InventoryQuantity`/`BalanceLocationId` (tá»« `Ser_Inv_StockBalance`) Â· `PriceEffectTmp`/
        //   `PartPriceID` (giĂ¡ hiá»‡u lá»±c má»›i nháº¥t) Â· `PriceEffect = ISNULL(PriceEffectTmp, Price)` Â· `TSTPartCode`/`TSTPrice`/
        //   `TSTPriceBefore` (TST_Mst_Part).
        // â ï¸ Nguá»“n KHĂ”NG `ORDER BY` á»Ÿ cĂ¢u káº¿t quáº£ (chá»‰ trong `Row_Number`) â‡’ Mini sáº¯p tÆ°á»ng minh theo `PartCode`.
        // GREP TRÆ¯á»C: Mini cĂ³ `/api/partextramsts` (danh má»¥c `Ser_MST_PartExtra`) nhÆ°ng KHĂ”NG cĂ³ route nĂ o port hĂ m nĂ y â‡’ GAP tháº­t.
        app.MapGet("/api/serviceparts/part-extra", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? partCodeList, string? partNameList, string? isActiveList,
            int? recordStart, int? recordCount) =>
        {
            // Táº­p cÆ¡ sá»Ÿ: phá»¥ tĂ¹ng CĂ“ trong danh má»¥c phá»¥ tĂ¹ng phĂ¡t sinh Ä‘ang hoáº¡t Ä‘á»™ng (INNER JOIN smstpe.FlagActive='1').
            var extraCodes = await db.PartExtraMsts.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => x.PartCode).Distinct().ToListAsync();
            var qy = db.ServiceParts.Where(x => x.OrgId == t.OrgId && extraCodes.Contains(x.PartCode));
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dl = dealerCodeList.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                qy = qy.Where(x => x.DealerCode != null && dl.Contains(x.DealerCode));
            }
            // `t.PartCode like @strPartCodeList` â€” nguá»“n dĂ¹ng PATTERN LIKE, khĂ´ng pháº£i list.
            if (!string.IsNullOrWhiteSpace(partCodeList))
            {
                var pat = partCodeList.Trim().Replace("%", "");
                qy = qy.Where(x => x.PartCode.Contains(pat));
            }
            // `strPartNameList` Ă¡p cho Cáº¢ EngName LáºªN VieName (OR).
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
            // GiĂ¡ hiá»‡u lá»±c má»›i nháº¥t (RANK() OVER PARTITION BY PartId ORDER BY DateEffect DESC, rn=1, IsActive='1', DateEffect <= now).
            var now = DateTime.Now;
            var prices = await db.PartPrices.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)
                    && x.IsActive == "1" && x.EffectiveDate <= now).AsNoTracking().ToListAsync();
            var latestPrice = prices.GroupBy(x => x.PartCode)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.EffectiveDate).First());
            // Tá»“n kho theo vá»‹ trĂ­ (`Ser_Inv_StockBalance`): SUM(InStockQuantity)/SUM(InShipmentQuantity) theo PartID.
            var balances = await db.SerInvStockBalances.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIds.Contains(x.PartID)).AsNoTracking().ToListAsync();
            var balByPart = balances.GroupBy(x => x.PartID!)
                .ToDictionary(g => g.Key, g => new
                {
                    TotalInStock = g.Sum(x => x.InStockQuantity),
                    TotalInShipment = g.Sum(x => x.InShipmentQuantity),
                    LocationId = g.Max(x => x.LocationID),
                });
            // Há»‡ sá»‘ giĂ¡: `isnull(mcpf.Factor, mct.CusFactor)` vá»›i `CusTypeID = NULL` (nguá»“n join cá»©ng NULL).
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


        // Upsert theo mĂ£ phá»¥ tĂ¹ng: chÆ°a cĂ³ â†’ Ser_Mst_Part_Create_20210303 (LIVE á»Ÿ HTCWSCarSv:4141); Ä‘Ă£ cĂ³ â†’ Ser_Mst_Part_Update.
        app.MapPost("/api/serviceparts", async (ServicePartDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PartCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });
            if (string.IsNullOrWhiteSpace(dto.PartName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn phá»¥ tĂ¹ng." });
            if (dto.Price < 0 || dto.Cost < 0) return Results.BadRequest(new { error = "GiĂ¡/chi phĂ­ khĂ´ng há»£p lá»‡." });
            if (dto.FreqUsed is not (null or "" or "Y" or "N")) return Results.BadRequest(new { error = "FreqUsed chá»‰ nháº­n Y/N." });
            if (dto.PartTypeID is long ptid && !await db.SerPartTypes.AnyAsync(p => p.OrgId == t.OrgId && p.Id == ptid))
                return Results.BadRequest(new { error = "Loáº¡i phá»¥ tĂ¹ng khĂ´ng tá»“n táº¡i.", dto.PartTypeID });
            // #252: `Views/Services/FrmPart.cs` cÅ©ng kiá»ƒm `regex.IsMatch(txtMaDV.Text)`, nhÆ°ng á»Ÿ mĂ n nĂ y
            //   `txtMaDV` bind vĂ o **`PartCode`** (:260, :279) â‡’ thĂ´ng Ä‘iá»‡p "MĂ£ phá»¥ tĂ¹ngâ€¦" á»Ÿ Ä‘Ă¢y lĂ  ÄĂNG nghÄ©a.
            if (HasSpecialChar(dto.PartCode.Trim()))
                return Results.BadRequest(new { error = "MĂ£ phá»¥ tĂ¹ng khĂ´ng Ä‘Æ°á»£c phĂ©p chá»©a cĂ¡c kĂ½ tá»± Ä‘áº·c biá»‡t" });
            var code = dto.PartCode.Trim().ToUpperInvariant();
            var ex = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (ex is not null)
            {
                // Ser_Mst_Part_Update: phá»¥ tĂ¹ng pháº£i Ä‘ang hoáº¡t Ä‘á»™ng (Ser_Part_NotActive); KHĂ”NG ghi Price, KHĂ”NG Ä‘á»•i FlagInTST.
                if (ex.FlagActive != "1") return Results.BadRequest(new { error = "Phá»¥ tĂ¹ng Ä‘Ă£ ngá»«ng hoáº¡t Ä‘á»™ng, khĂ´ng sá»­a Ä‘Æ°á»£c (Ser_Part_NotActive).", ex.PartCode });
                ex.PartName = dto.PartName; ex.EngName = dto.EngName; ex.Unit = dto.Unit; ex.Cost = dto.Cost; ex.Location = dto.Location; ex.Quantity = dto.Quantity; ex.MinQuantity = dto.MinQuantity; ex.PartGroupCode = dto.PartGroupCode; ex.Model = dto.Model; ex.Note = dto.Note; ex.FlagActive = "1";
                ex.PartTypeID = dto.PartTypeID; ex.VAT = dto.VAT; ex.FreqUsed = string.IsNullOrEmpty(dto.FreqUsed) ? "N" : dto.FreqUsed;
                // #404: nguá»“n LIVE tháº­t cá»§a Update (`Ser_Mst_Part_Update`) KHĂ”NG cĂ³ nhĂ¡nh TST override â€” chá»‰
                // Create má»›i cĂ³. Giá»¯ nguyĂªn nhĂ¡nh Update khĂ´ng Ä‘á»¥ng TST (Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng nguá»“n).
                // #1134 Â§12: `Ser_Mst_Part_Update` (Service.cs:5407, cĂ³ strIsActive) LUĂ”N ghi LogLUDateTime/LogLUBy â€”
                // cá»™t Ä‘Ă£ cĂ³ sáºµn trĂªn entity (#1070) nhÆ°ng endpoint gá»™p Create/Update nĂ y chÆ°a tá»«ng wire cho nhĂ¡nh Sá»¬A.
                ex.LogLUDateTime = DateTime.Now; ex.LogLUBy = (partnerUserCode ?? "system").Trim();
                await db.SaveChangesAsync();
                return Results.Ok(new { ex.PartCode, updated = true, ex.Price, ex.FlagInTST });
            }
            // ===== đŸ”´ #261 12 Cá»˜T bá»• sung cá»§a `TblSerMSTPart` (DbDefine.cs:663-693) =====
            // ===== đŸ”´đŸ”´đŸ”´ #947 companion-scan (#403 má»Ÿ rá»™ng): CREATE THáº¬T cá»§a nguá»“n KHĂ”NG pháº£i `Ser_Mst_Part_Create`
            var r = new ServicePart { OrgId = t.OrgId, PartCode = code, PartName = dto.PartName, EngName = dto.EngName, Unit = dto.Unit, Price = dto.Price, Cost = dto.Cost, Location = dto.Location, Quantity = dto.Quantity, MinQuantity = dto.MinQuantity, PartGroupCode = dto.PartGroupCode, Model = dto.Model, Note = dto.Note, FlagActive = "1",
                PartTypeID = dto.PartTypeID, VAT = dto.VAT, FreqUsed = string.IsNullOrEmpty(dto.FreqUsed) ? "N" : dto.FreqUsed, FlagInTST = "0" };
            // TrĂ¹ng mĂ£ TST_Mst_Part (khĂ´ng lá»c IsActive) â‡’ FlagInTST='1' vĂ  TĂªn, ÄVT, VAT, GiĂ¡ bĂ¡n láº¥y theo TST.
            var tp = await db.TstParts.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.TSTPartCode == code);
            if (tp is not null) { r.PartName = tp.VieName; r.Unit = tp.Unit; r.VAT = tp.VAT; r.Price = tp.TSTPrice; r.FlagInTST = "1"; }
            // merge session-a #261/#1134: cá»™t khá»‘i phá»¥ TblSerMSTPart + 4 cá»™t nháº­t kĂ½ lĂºc táº¡o (Ser_Mst_Part_Create_20210303).
            r.PartID = dto.PartID; r.DealerCode = dto.DealerCode; r.TotalPrice = dto.TotalPrice; r.BalanceLocationId = dto.BalanceLocationId;
            r.PriceEffect = dto.PriceEffect; r.TSTPrice ??= dto.TSTPrice; r.TSTPriceBefore = dto.TSTPriceBefore;
            r.CreatedDate = DateTime.Now; r.CreatedBy = (partnerUserCode ?? "system").Trim(); r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();
            db.ServiceParts.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.PartCode, updated = false, r.Price, r.FlagInTST  });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #938 `Ser_Mst_Part_Import` (LIVE, `BizCarSv.Service.cs:5843`) â€” NHáº¬P HĂ€NG LOáº T DANH Má»¤C PHá»¤ TĂ™NG, CHÆ¯A CĂ“ =====
        // Nguá»“n nháº­n DataSet Excel (`PARTCODE`/`ENGNAME`/`VIENAME`/`UNIT`/`VAT`/`MODEL`/`MINQUANTITY`/`COST`/`PRICE`/
        // `GROUPNAME`/`TYPENAME`), vá»›i 3 Ä‘iá»ƒm nghiá»‡p vá»¥ Ä‘Ă¡ng chĂº Ă½:
        //   1) Náº¿u `PartCode` ÄĂƒ cĂ³ trong `TST_Mst_Part` (danh má»¥c hĂ£ng), GHI ÄĂˆ `VieName`/`Unit`/`VAT`/`Price` báº±ng
        //      giĂ¡ trá»‹ cá»§a TST â€” Excel gá»­i gĂ¬ cÅ©ng bá»‹ bá» qua cho bá»‘n cá»™t Ä‘Ă³ (Ä‘áº¡i lĂ½ khĂ´ng tá»± Ä‘áº·t giĂ¡ cho PT hĂ£ng).
        //   2) `GroupName`/`TypeName` pháº£i khá»›p má»™t dĂ²ng ÄANG ACTIVE trong `Ser_Mst_PartGroup`/`Ser_Mst_PartType` cá»§a
        //      ÄĂNG Ä‘áº¡i lĂ½ â€” khĂ´ng tháº¥y thĂ¬ nĂ©m `..._PartGroupNotFound`/`..._PartTypeNotFound` (dá»«ng cáº£ dĂ²ng).
        //   3) Upsert theo `(PartCode, DealerCode)`.
        // đŸ”´ **Ná»£ #395 CHÆ¯A Ä‘Ă³ng lan sang Ä‘Ă¢y**: `PartGroup`/`SerPartType` (entity Mini cá»§a #839) khĂ´ng cĂ³ cá»™t
        // `DealerCode` (chÆ°a retrofit â€” xem #921/#911 cĂ¹ng há») â‡’ tra theo TĂN khĂ´ng lá»c Ä‘Æ°á»£c Ä‘áº¡i lĂ½; giá»¯ nguyĂªn ná»£ Ä‘Ă³,
        // khĂ´ng tá»± Ă½ thĂªm cá»™t giá»¯a má»™t lÆ°á»£t import (rá»§i ro regression 12+4 endpoint Ä‘ang Ä‘á»c hai báº£ng nĂ y).
        // â ï¸ Route KHĂC `/api/serviceparts/import` (Ä‘Ă£ cĂ³, port `FrmImportPart` â€” kĂªnh WinForm, guard lá»ng hÆ¡n,
        // KHĂ”NG override theo TST, KHĂ”NG tra Group/Type theo tĂªn). Hai kĂªnh nguá»“n riĂªng biá»‡t, khĂ´ng pháº£i trĂ¹ng láº·p
        // (Ä‘Ăºng há» #397): WinForm gá»i `FrmImportPart`, há»‡ ngoĂ i/Ä‘á»‘i tĂ¡c gá»i tháº³ng WS `Ser_Mst_Part_Import`.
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
                // sua) ghi du 4 cot nhat ky khi tao / LogLUDateTime+LogLUBy khi sua tren dt_part_Check â€” port cu bo sot.
                if (isNewPart1174) { r.CreatedDate = now1174; r.CreatedBy = by1174; }
                r.LogLUDateTime = now1174; r.LogLUBy = by1174;
                r.EngName = row.EngName; r.PartName = vieName; r.Unit = unit; r.Model = row.Model;
                r.VAT = vat; r.MinQuantity = row.MinQuantity.Value; r.Cost = row.Cost.Value; r.Price = price.Value;
                r.PartGroupCode = group.GroupCode; r.PartTypeID = type.Id; r.FlagActive = "1";
                // #1175 SUA GAP THAT (khong chi audit-trail): nguon Ser_Mst_Part_Import CON tao/cap-nhat MOT dong
                // Ser_Inv_PartPrice (khoa PartID+DateEffect=HOM NAY, :6240-6241 tao moi neu khong thay dong nao, :6403
                // sua neu da co) â€” port cu CHUA TUNG cham bang gia, ca create lan update deu roi mat lich su gia.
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


        // ===== đŸ”´ #374 XOĂ MASTER PHá»¤ TĂ™NG (`Ser_Mst_Part_Delete`, `Service.cs:4482`) =====
        // Guard: phá»¥ tĂ¹ng **Ä‘ang Ä‘Æ°á»£c tham chiáº¿u á»Ÿ Báº¤T Ká»² Ä‘Ă¢u** thĂ¬ khĂ´ng cho xoĂ¡. Nguá»“n cháº¡y Má»˜T cĂ¢u lá»‡nh
        // tráº£ vá» **5 báº£ng káº¿t quáº£** (má»—i báº£ng má»™t nÆ¡i tham chiáº¿u) rá»“i `foreach` qua **táº¥t cáº£** cĂ¡c báº£ng â€”
        // báº£ng nĂ o cĂ³ dĂ²ng lĂ  nĂ©m lá»—i `Ser_Part_NotDelete`. VĂ¬ chá»‰ há»i "cĂ³ tá»“n táº¡i khĂ´ng", `select top 1`
        // **khĂ´ng** `order by` á»Ÿ Ä‘Ă¢y lĂ  **vĂ´ háº¡i** (Ä‘Ăºng loáº¡i guard).
        // NÄƒm nÆ¡i tham chiáº¿u: `Ser_ROPartItems` Â· `Ser_ServicePackagePartItems` Â·
        //   `Ser_Inv_StockOutOrderDetail` Â· `Ser_Inv_StockInDetail` Â· `Ser_ROWarrantyReportPartItems`.
        //
        // đŸ”´ **PHáº M VI KIá»‚M â‰  PHáº M VI XOĂ** â€” lá»— há»•ng tháº­t cá»§a nguá»“n:
        //   Guard cháº¡y trĂªn `_dbDealer`, nhÆ°ng lá»‡nh xoĂ¡ cháº¡y trĂªn `_dbMain` **vĂ ** `_dbWH`, cĂ²n `_dbDealer`
        //   thĂ¬ **chá»‰ xoĂ¡ khi** `bNeedTransaction_Dealer`. â‡’ Phá»¥ tĂ¹ng chá»‰ Ä‘Æ°á»£c tham chiáº¿u á»Ÿ Main/WH mĂ  khĂ´ng
        //   cĂ³ á»Ÿ DB Ä‘áº¡i lĂ½ váº«n **qua Ä‘Æ°á»£c guard** rá»“i bá»‹ xoĂ¡ khá»i Main/WH.
        // đŸ”´ **GUARD CĂ“ THá»‚ Äáº¬U VĂŒ LĂ DO SAI**: báº£ng táº¡m `#tbl_part` dá»±ng tá»« `ser_mst_part` **trĂªn DB Ä‘áº¡i lĂ½**.
        //   Phá»¥ tĂ¹ng khĂ´ng tá»“n táº¡i á»Ÿ DB Ä‘áº¡i lĂ½ â‡’ `#tbl_part` Rá»–NG â‡’ má»i `join` khĂ´ng ra dĂ²ng nĂ o â‡’ guard Ä‘áº­u
        //   **rá»—ng tuáº¿ch**, rá»“i váº«n xoĂ¡ á»Ÿ Main/WH.
        // â ï¸ Nguá»“n khai `dtROPartItems` vĂ  `dtROServicePackagePartItems` rá»“i **khĂ´ng dĂ¹ng Ä‘áº¿n** â€” biáº¿n cháº¿t;
        //   vĂ²ng láº·p duyá»‡t háº¿t má»i báº£ng nĂªn hai biáº¿n Ä‘Ă³ thá»«a.
        // đŸ“Œ MiniHTC dĂ¹ng Má»˜T cÆ¡ sá»Ÿ dá»¯ liá»‡u â‡’ khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c lá»‡ch pháº¡m vi; kiá»ƒm vĂ  xoĂ¡ cĂ¹ng má»™t chá»—,
        //   vĂ  tráº£ cá» `scopeDivergenceNote` Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng Ä‘Ă£ port thiáº¿u.
        app.MapDelete("/api/serviceparts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = (code ?? "").Trim().ToUpperInvariant();
            var part = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code);
            if (part is null) return Results.NotFound(new { code });

            // NÄƒm nÆ¡i tham chiáº¿u â€” ÄĂNG thá»© tá»± cá»§a nguá»“n.
            var used = new List<string>();
            if (await db.RoPartItems.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ROPartItems (dĂ²ng phá»¥ tĂ¹ng cá»§a lá»‡nh sá»­a chá»¯a)");
            if (await db.ServicePackageParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ServicePackagePartItems (gĂ³i dá»‹ch vá»¥)");
            if (await db.SerStockOutOrderLines.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_Inv_StockOutOrderDetail (dĂ²ng lá»‡nh xuáº¥t)");
            if (await db.PartStockInLines.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_Inv_StockInDetail (dĂ²ng phiáº¿u nháº­p)");
            if (await db.WarrantyClaimPartItems.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == code))
                used.Add("Ser_ROWarrantyReportPartItems (dĂ²ng phá»¥ tĂ¹ng cá»§a BCBH)");

            if (used.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Ser_Part_NotDelete",
                    message = "Phá»¥ tĂ¹ng Ä‘ang Ä‘Æ°á»£c tham chiáº¿u, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.",
                    code, referencedIn = used,
                });

            db.ServiceParts.Remove(part);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                code, deleted = true,
                checkedTables = 5,
                scopeDivergenceNote = "Nguá»“n KIá»‚M trĂªn DB Ä‘áº¡i lĂ½ nhÆ°ng XOĂ trĂªn Main + WH (Ä‘áº¡i lĂ½ chá»‰ khi cĂ³ giao dá»‹ch) "
                    + "â‡’ phá»¥ tĂ¹ng chá»‰ tham chiáº¿u á»Ÿ Main/WH váº«n qua guard. MiniHTC má»™t CSDL nĂªn kiá»ƒm vĂ  xoĂ¡ cĂ¹ng pháº¡m vi.",
                vacuousGuardNote = "Nguá»“n dá»±ng #tbl_part tá»« DB Ä‘áº¡i lĂ½: phá»¥ tĂ¹ng khĂ´ng cĂ³ á»Ÿ Ä‘Ă³ â‡’ guard Ä‘áº­u rá»—ng tuáº¿ch.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #375 TIĂU Äá»€ BĂO CĂO theo Ä‘áº¡i lĂ½ (`Mst_ReportHeader`) =====
        // Nguá»“n cĂ³ **BA nÆ¡i Ä‘á»c cĂ¹ng báº£ng nĂ y, ba hĂ nh vi khĂ¡c nhau** â€” khĂ´ng thá»ƒ port thĂ nh má»™t hĂ m:
        //   1. `Mst_ReportHeader_Get`      (`Service.Report.cs:83`)  â€” `select top 1 rpt.*`, DB **Main**
        //   2. `Mst_ReportHeader_Getnew`   (`Service.Report.cs:196`) â€” `select top 1` + **Äá»”I NHĂƒN Cá»˜T**, DB **Main**
        //   3. `SerMasterInitGet`          (`Master.cs:7811`)        â€” **KHĂ”NG `top 1`** (tráº£ cáº£ danh sĂ¡ch),
        //      Ä‘á»c tá»« **CSDL CommonCenter** `[@strDBName_CommonCenter]`. `Service01.cs:13289` cÅ©ng Ä‘á»c CommonCenter.
        //   â‡’ CĂ¹ng má»™t tĂªn báº£ng nhÆ°ng **hai CSDL khĂ¡c nhau** vĂ  **má»™t dĂ²ng vs cáº£ danh sĂ¡ch**.
        //
        // đŸ”´ **TĂN Cá»˜T NĂ“I Dá»I, Láº¦N NĂ€Y LĂ€ Cá»˜T Bá» DĂ™NG Láº I**: báº£n (2) vĂ  (3) Ä‘á»•i nhĂ£n khi tráº£ vá»:
        //   `DealerName â†’ info1` Â· `CompanyName â†’ info2` Â· `CompanyAddress â†’ info3` Â· `Website â†’ info4`
        //   đŸ”´ `Showroom1 â†’ Tel` Â· `Showroom2 â†’ Fax` Â· `Showroom3 â†’ Mobile`
        //   â‡’ Ba cá»™t mang tĂªn 'phĂ²ng trÆ°ng bĂ y' thá»±c cháº¥t chá»©a **sá»‘ Ä‘iá»‡n thoáº¡i / fax / di Ä‘á»™ng**. Ai Ä‘á»c
        //     tháº³ng CSDL sáº½ hiá»ƒu sai hoĂ n toĂ n. Giá»¯ tĂªn cá»™t theo nguá»“n, nhÆ°ng nĂªu rĂµ á»Ÿ entity vĂ  output.
        // đŸ”´ `top 1` **khĂ´ng** `order by` trong khi bá»™ lá»c lĂ  **DANH SĂCH Ä‘áº¡i lĂ½** (`BuildClauseConditionList`,
        //   ngÄƒn cĂ¡ch `|`) â‡’ truyá»n nhiá»u Ä‘áº¡i lĂ½ thĂ¬ nháº­n **tiĂªu Ä‘á» cá»§a Má»˜T Ä‘áº¡i lĂ½ tuá»³ Ă½**, vĂ  biá»ƒu máº«u sáº½ Ä‘Æ°á»£c
        //   in vá»›i **thÆ° Ä‘áº§u cá»§a Ä‘áº¡i lĂ½ khĂ¡c**. Giá»¯ 1:1 nhÆ°ng tráº£ cá» Ä‘á»ƒ lá»™ ra.
        // â ï¸ Báº£n (1) viáº¿t marker khoĂ¡ dĂ²ng **thiáº¿u dáº¥u Ä‘Ă³ng**: `--//[mylock` (2 chá»—), trong khi báº£n (2) viáº¿t Ä‘Ăºng
        //   `--//[mylock]` â‡’ bá»™ háº­u xá»­ lĂ½ rowlock **khĂ´ng nháº­n ra** hai báº£ng cá»§a báº£n (1).
        app.MapGet("/api/reportheaders", async (AppDbContext db, ITenantContext t, string? dealers) =>
        {
            // Bá»™ lá»c danh sĂ¡ch Ä‘áº¡i lĂ½ ngÄƒn cĂ¡ch báº±ng "|" â€” Ä‘Ăºng quy Æ°á»›c BuildClauseConditionList cá»§a nguá»“n.
            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var q0 = db.ReportHeaders.Where(x => x.OrgId == t.OrgId);
            if (codes.Count > 0) q0 = q0.Where(x => codes.Contains(x.DealerCode));

            // HĂ nh vi (3): tráº£ Cáº¢ DANH SĂCH, cĂ³ Ä‘á»•i nhĂ£n cá»™t.
            var rows = await q0.OrderBy(x => x.DealerCode).Select(x => new
            {
                x.DealerCode,
                x.DealerName, x.CompanyName, x.CompanyAddress, x.Website,
                x.Showroom1, x.Showroom2, x.Showroom3,
                info1 = x.DealerName, info2 = x.CompanyName, info3 = x.CompanyAddress, info4 = x.Website,
                Tel = x.Showroom1, Fax = x.Showroom2, Mobile = x.Showroom3,
                x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,   // #1275 Â§12
            }).ToListAsync();

            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                dealerFilter = codes,
                aliasNote = "info1..4 = DealerName/CompanyName/CompanyAddress/Website; Tel/Fax/Mobile = Showroom1/2/3.",
                repurposedColumnsNote = "Ba cá»™t tĂªn Showroom1/2/3 THá»°C CHáº¤T chá»©a Ä‘iá»‡n thoáº¡i/fax/di Ä‘á»™ng â€” tĂªn cá»™t trong CSDL nĂ³i dá»‘i.",
                sourceDbNote = "Nguá»“n cá»§a hĂ nh vi nĂ y Ä‘á»c tá»« CSDL CommonCenter; hai hĂ m Service.Report Ä‘á»c tá»« DB Main.",
            });
        }).RequireAuthorization();


        // HĂ nh vi (1)+(2): `top 1` KHĂ”NG `order by` trĂªn má»™t DANH SĂCH Ä‘áº¡i lĂ½.
        app.MapGet("/api/reportheaders/one", async (AppDbContext db, ITenantContext t, string? dealers, string? shape) =>
        {
            var codes = (dealers ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var q0 = db.ReportHeaders.Where(x => x.OrgId == t.OrgId);
            if (codes.Count > 0) q0 = q0.Where(x => codes.Contains(x.DealerCode));

            var all = await q0.AsNoTracking().ToListAsync();
            var one = all.FirstOrDefault();          // Ä‘Ăºng nghÄ©a "top 1 khĂ´ng order by"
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
                // Nhiá»u Ä‘áº¡i lĂ½ khá»›p â‡’ nguá»“n tráº£ tiĂªu Ä‘á» cá»§a Má»˜T Ä‘áº¡i lĂ½ tuá»³ Ă½.
                ambiguous = distinctDealers > 1,
                ambiguousNote = distinctDealers > 1
                    ? "Bá»™ lá»c khá»›p nhiá»u Ä‘áº¡i lĂ½ nhÆ°ng nguá»“n dĂ¹ng `top 1` KHĂ”NG `order by` â‡’ biá»ƒu máº«u cĂ³ thá»ƒ in thÆ° Ä‘áº§u cá»§a Äáº I LĂ KHĂC."
                    : null,
                mylockNote = "Báº£n Mst_ReportHeader_Get viáº¿t marker `--//[mylock` THIáº¾U dáº¥u Ä‘Ă³ng â‡’ háº­u xá»­ lĂ½ rowlock bá» sĂ³t.",
            });
        }).RequireAuthorization();


        // #375 Â§12: Ä‘Æ°á»ng GHI cho tiĂªu Ä‘á» bĂ¡o cĂ¡o (nguá»“n sá»­a báº±ng mĂ n master riĂªng).
        app.MapPost("/api/reportheaders", async (ReportHeaderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "DealerCode báº¯t buá»™c." });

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


        // ===== đŸ”´ #400 Cáº¬P NHáº¬T Sá» LÆ¯á»¢NG **BO** Tá»ª MĂ€N Tá»’N KHO Tá»I Æ¯U (`FrmTonKhoToiUu`) =====
        // TRACE 4 táº§ng, **hai láº§n tĂªn nĂ³i dá»‘i**:
        //   `FrmTonKhoToiUu.btnUpdateBO_Click` â†’ `Inventory.ReportService.SerMstPartUpdateBO`
        //   â†’ WS **`Ser_MST_PartUpdateCusDebt`** â†’ biz cĂ¹ng tĂªn (`Inventory.Report.cs:7849`).
        //   â‡’ HĂ m tĂªn 'UpdateBO' gá»i web method tĂªn 'UpdateCusDebt'; vĂ  cá»™t tháº­t Ä‘Æ°á»£c ghi lĂ  `CUSDEBT`.
        // đŸ”´ **Cá»˜T Bá» DĂ™NG Láº I**: form khai `private const string colBO = "CUSDEBT"; //Nhap truc tiep`,
        //   Ä‘á»“ng thá»i khai `colCusDebt = "CUSDEBT"` â€” **cĂ¹ng má»™t cá»™t, hai tĂªn háº±ng, hai Ă½ nghÄ©a**.
        //   á» mĂ n nĂ y `CUSDEBT` lĂ  **sá»‘ lÆ°á»£ng BO nháº­p tay**, KHĂ”NG pháº£i cĂ´ng ná»£ khĂ¡ch.
        // đŸ”´ **Bá»N GUARD, xĂ©t Tá»ªNG DĂ’NG** cá»§a báº£ng gá»­i lĂªn:
        //   1. `â€¦_DuplicateKeyDetail` â€” trĂ¹ng khoĂ¡ trong chĂ­nh báº£ng Ä‘áº§u vĂ o
        //   2. `â€¦_NotActive` â€” phá»¥ tĂ¹ng khĂ´ng tá»“n táº¡i **hoáº·c khĂ´ng cĂ²n hiá»‡u lá»±c**
        //   3. `â€¦_CusDebtNotFormat` â€” giĂ¡ trá»‹ khĂ´ng pháº£i sá»‘
        //   4. `â€¦_CusDebtNotFormat01` â€” giĂ¡ trá»‹ **Ă¢m**
        // â ï¸ Chá»‰ gá»­i lĂªn **nhá»¯ng dĂ²ng ngÆ°á»i dĂ¹ng Ä‘Ă£ Sá»¬A** (form lá»c `Status == ITEM_VALUE_STT_EDIT`).
        // â ï¸ Ghi `Ser_Mst_Part` trĂªn **Main + WH + Dealer**, vĂ  `alEffectiveColumn` **Rá»–NG** â‡’ theo lá»‡ Ä‘Ă£ Ä‘o
        //   á»Ÿ #374/#381, dáº¡ng nĂ y **ghi má»i cá»™t cá»§a báº£ng client gá»­i**, khĂ´ng chá»‰ `CUSDEBT`.
        // â ï¸ MĂ n Ä‘á»c bĂ¡o cĂ¡o báº±ng `Ser_ReportTonKhoToiUu(strPartCode)` nhÆ°ng hĂ m Ä‘Ă³ gá»i WS **`Ser_InvReportPart`**,
        //   bá»c mĂ£ Ä‘áº¡i lĂ½ + mĂ£ phá»¥ tĂ¹ng trong `%â€¦%` (LIKE hai Ä‘áº§u).
        app.MapPost("/api/serviceparts/update-bo", async (PartUpdateBoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Items ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Báº£ng dá»¯ liá»‡u rá»—ng." });

            // Guard 1: trĂ¹ng khoĂ¡ NGAY TRONG báº£ng Ä‘áº§u vĂ o.
            var dupKey = rows.GroupBy(r => (r.PartCode ?? "").Trim().ToUpperInvariant())
                .FirstOrDefault(g => g.Count() > 1);
            if (dupKey is not null)
                return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_DuplicateKeyDetail",
                    message = "TrĂ¹ng mĂ£ phá»¥ tĂ¹ng trong báº£ng gá»­i lĂªn.", partCode = dupKey.Key });

            var updated = new List<object>();
            foreach (var r in rows)
            {
                var code = (r.PartCode ?? "").Trim().ToUpperInvariant();

                // Guard 3: pháº£i lĂ  Sá».
                if (r.CusDebt is null)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_CusDebtNotFormat",
                        message = "GiĂ¡ trá»‹ BO khĂ´ng pháº£i sá»‘.", partCode = code });
                // Guard 4: KHĂ”NG Ä‘Æ°á»£c Ă¢m.
                if (r.CusDebt < 0m)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_CusDebtNotFormat01",
                        message = "GiĂ¡ trá»‹ BO khĂ´ng Ä‘Æ°á»£c Ă¢m.", partCode = code, value = r.CusDebt });

                // Guard 2: phá»¥ tĂ¹ng pháº£i tá»“n táº¡i VĂ€ cĂ²n hiá»‡u lá»±c.
                var p = await db.ServiceParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PartCode == code
                    && x.FlagActive == "1");
                if (p is null)
                    return Results.BadRequest(new { error = "Ser_MST_PartUpdateCusDebt_NotActive",
                        message = "Phá»¥ tĂ¹ng khĂ´ng tá»“n táº¡i hoáº·c khĂ´ng cĂ²n hiá»‡u lá»±c.", partCode = code });

                p.CusDebt = r.CusDebt;
                updated.Add(new { partCode = code, boQty = r.CusDebt });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                count = updated.Count, updated,
                columnMeaningNote = "Cá»™t ghi lĂ  CUSDEBT nhÆ°ng á»Ÿ mĂ n Tá»“n kho tá»‘i Æ°u nĂ³ mang nghÄ©a Sá» LÆ¯á»¢NG BO nháº­p tay, "
                    + "khĂ´ng pháº£i cĂ´ng ná»£ khĂ¡ch â€” form khai colBO = \"CUSDEBT\" (//Nhap truc tiep).",
                namingNote = "Chuá»—i gá»i cĂ³ HAI láº§n lá»‡ch tĂªn: SerMstPartUpdateBO â†’ WS Ser_MST_PartUpdateCusDebt.",
                editedRowsOnlyNote = "Form chá»‰ gá»­i nhá»¯ng dĂ²ng ngÆ°á»i dĂ¹ng ÄĂƒ Sá»¬A (Status = ITEM_VALUE_STT_EDIT).",
                wholeRowWriteNote = "Nguá»“n truyá»n alEffectiveColumn Rá»–NG â‡’ ghi Má»ŒI cá»™t cá»§a báº£ng client gá»­i "
                    + "(lá»‡ Ä‘Ă£ Ä‘o á»Ÿ #374/#381), khĂ´ng chá»‰ CUSDEBT. MiniHTC chá»‰ ghi Ä‘Ăºng cá»™t nĂ y.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #851 PARITY: Báº¬T / Táº®T PHá»¤ TĂ™NG â€” `SerMstPartUpdateActive` (`Service.cs:5674`) =====
        // md5 `a07f2f19` (169 dĂ²ng), LIVE (4 vá» bá»c). **3B**: **KHá»P** mĂ¡y 150. Mini Ä‘Ă£ cĂ³ `/toggle` tá»« trÆ°á»›c
        // nhÆ°ng **chÆ°a há» cĂ³** luáº­t "khĂ´ng cho hai phá»¥ tĂ¹ng cĂ¹ng mĂ£ cĂ¹ng hoáº¡t Ä‘á»™ng" â‡’ **vĂ²ng parity**, khĂ´ng tÄƒng bá»™ Ä‘áº¿m.
        //
        // đŸ”´đŸ”´đŸ”´ **`top 2` NHÆ¯NG NGÆ¯á» NG Láº I LĂ€ `>= 1` â€” HAI THIáº¾T Káº¾ TRá»˜N LáºªN, KHĂ”NG CĂI NĂ€O CHáº Y ÄĂNG**
        //   Khi báº­t (`strIsActive == Flag.Active`), nguá»“n tra:
        //     `GetTableContents(_dbDealer, "Ser_Mst_Part", "**top 2** *", "", "PartCode","=",â€¦, "IsActive","=",Flag.Active, "DealerCode","=",â€¦)`
        //     `if (dt_PartActiveCheck != null && dt_PartActiveCheck.Rows.Count **>= 1**) throw â€¦Ser_Part_ActiveMuti;`
        //   â‡’ Láº¥y **2** dĂ²ng chá»‰ cĂ³ nghÄ©a náº¿u ngÆ°á»¡ng lĂ  **`>= 2`** (Ä‘á»ƒ **loáº¡i chĂ­nh mĂ¬nh** ra). NgÆ°á»¡ng `>= 1` thĂ¬
        //     `top 1` lĂ  Ä‘á»§. â‡’ Con sá»‘ `2` lĂ  **tĂ n dÆ° cá»§a thiáº¿t káº¿ loáº¡i-chĂ­nh-mĂ¬nh** chÆ°a bao giá» Ä‘Æ°á»£c viáº¿t ná»‘t.
        //   â‡’ Há»‡ quáº£ tháº­t: cĂ¢u tra **khĂ´ng loáº¡i dĂ²ng Ä‘ang thao tĂ¡c** (`PartID <> @` **khĂ´ng cĂ³**). Náº¿u phá»¥ tĂ¹ng
        //     **Ä‘ang hoáº¡t Ä‘á»™ng** mĂ  gá»i báº­t láº¡i (thao tĂ¡c **vĂ´ háº¡i, idempotent**), cĂ¢u tra **tĂ¬m tháº¥y chĂ­nh nĂ³**
        //     â‡’ nĂ©m `Ser_Part_ActiveMuti` â‡’ **báº­t láº¡i má»™t phá»¥ tĂ¹ng Ä‘ang báº­t thĂ¬ bĂ¡o lá»—i "trĂ¹ng"**.
        //   â‡’ Hai cĂ¡ch viáº¿t Ä‘Ăºng: `top 1` + thĂªm `"PartID","<>",strPartID` + `>= 1`; **hoáº·c** `top 2` + `>= 2`.
        //     Nguá»“n **khĂ´ng** dĂ¹ng cĂ¡ch nĂ o trong hai.
        //   đŸ“Œ ChĂº thĂ­ch cá»§a chĂ­nh tĂ¡c giáº£ ngay trĂªn khá»‘i (â€œnáº¿u PT Ä‘Ă³ Ä‘ang á»Ÿ tráº¡ng thĂ¡i KHĂ”NG kĂ­ch hoáº¡t â†’ chuyá»ƒn sang
        //     kĂ­ch hoáº¡t thĂ¬ check Ä‘iá»u kiá»‡n bĂªn dÆ°á»›iâ€) cho tháº¥y **tiá»n Ä‘á»** lĂ  "Ä‘ang táº¯t" â€” nhÆ°ng **khĂ´ng dĂ²ng nĂ o
        //     kiá»ƒm tiá»n Ä‘á» Ä‘Ă³**, nĂªn nĂ³ chá»‰ lĂ  mong Ä‘á»£i, khĂ´ng pháº£i rĂ ng buá»™c.
        //
        // đŸ”´đŸ”´ **GUARD Tá»’N Táº I Äá»ŒC `_dbDealer`, NHÆ¯NG Lá»†NH GHI CHáº Y TRĂN Cáº¢ BA CSDL**
        //   `dt_Ser_Mst_Part = GetTableContents(**_dbDealer**, "Ser_Mst_Part", "top 1 *", "", "PartID","=",strPartID)`
        //   `if (â€¦ Rows.Count == 0) throw â€¦Ser_PartCode_NotFound;`  rá»“i
        //   `_dbMain.SaveData(â€¦)` Â· `_dbWH.SaveData(â€¦)` Â· `if (bNeedTransaction_Dealer) _dbDealer.SaveData(â€¦)`
        //   â‡’ Phá»¥ tĂ¹ng **cĂ³ á»Ÿ Main nhÆ°ng chÆ°a Ä‘á»“ng bá»™ xuá»‘ng Dealer** â‡’ bĂ¡o **`Ser_PartCode_NotFound`** dĂ¹ Main **cĂ³**.
        //   â‡’ Biáº¿n thá»ƒ cá»§a #845 (guard Ä‘á»c má»™t CSDL, ghi á»Ÿ CSDL khĂ¡c) nhÆ°ng **ngÆ°á»£c chiá»u**: á»Ÿ #845 guard **rá»™ng hÆ¡n**
        //     pháº¡m vi ghi nĂªn bá» sĂ³t; á»Ÿ Ä‘Ă¢y guard **háº¹p hÆ¡n** nĂªn **cháº·n nháº§m**. VĂ  `DataTable` mang **schema cá»§a Dealer**
        //     láº¡i Ä‘Æ°á»£c `SaveData` lĂªn Main/WH.
        //
        // đŸ”´ **`#region // Check` Rá»–NG â€” NHÆ¯NG GUARD CĂ“ THáº¬T, CHá»ˆ Náº°M SAI CHá»–** (láº§n thá»© TÆ¯ gáº·p region rá»—ng
        //   sau #841, #843, #845): á»Ÿ Ä‘Ă¢y `#region // Check` chá»‰ chá»©a `string strTDate = â€¦`, cĂ²n **cáº£ hai** `throw`
        //   náº±m trong `#region // **Update:**`.
        //   â‡’ Tinh chá»‰nh dáº¥u hiá»‡u "region Check rá»—ng": cĂ³ **hai** trÆ°á»ng há»£p con â€” (i) **khĂ´ng cĂ³ guard nĂ o**
        //     (#841 `Ser_CustomerCareBth`, #843 `Mst_Param_Delete`, #845 `Ser_Mst_Model_Create`), vĂ  (ii) **guard cĂ³**
        //     nhÆ°ng **Ä‘áº·t trong region khĂ¡c** (ca nĂ y). â‡’ Váº«n pháº£i Ä‘á»c trá»n thĂ¢n hĂ m, Ä‘á»«ng káº¿t luáº­n tá»« tĂªn region.
        // đŸ“Œ Mini: `/toggle` **giá»¯ nguyĂªn Ä‘Æ°á»ng dáº«n cÅ©** nhÆ°ng nay Ă¡p luáº­t `Ser_Part_ActiveMuti` **cĂ³ loáº¡i chĂ­nh mĂ¬nh**,
        //   vĂ  khi báº­t láº¡i má»™t phá»¥ tĂ¹ng **Ä‘ang báº­t** thĂ¬ tráº£ vá» **khĂ´ng Ä‘á»•i** thay vĂ¬ bĂ¡o lá»—i nhÆ° nguá»“n.
        // ===== đŸ”´đŸ”´đŸ”´ #882 MĂ€N Má»I (chá»‰ cĂ³ trĂªn cĂ¢y 150): Äá»’NG Bá»˜ THĂ”NG TIN PHá»¤ TĂ™NG Tá»ª TRUNG TĂ‚M XUá»NG Äáº I LĂ =====
        // `TST_Mst_Part_SyncPartInfo_DMSDealer` â€” `BizCarSv.Service.cs:16845` trĂªn `V20.2023.Release`,
        // md5 `892297b3` (191 dĂ²ng), **1** vá» bá»c. **3B**: cĂ¢y laptop **KHĂ”NG CĂ“**. HĂ ng Ä‘á»£i **60** (#874).
        //
        // đŸ”´đŸ”´đŸ”´ **HĂ€M GUARD TĂN `CheckNOTExistPartID` NHÆ¯NG KIá»‚M "PHáº¢I Tá»’N Táº I"**
        //     `private void **CheckNotExistPartID**(TDAL.IEzDAL dbAction, ref ArrayList â€¦, string strPartID, out DataTable dt_Part)`
        //     `{ dt_Part = GetTableContents(dbAction, "Ser_Mst_Part", "top 1 *", "", "PartID","=",strPartID);`
        //     `  if (dt_Part == null || dt_Part.Rows.Count == **0**) throw â€¦**Ser_PartID_NotExist**; }`
        //   â‡’ TĂªn nĂ³i *"kiá»ƒm KHĂ”NG tá»“n táº¡i"*, thĂ¢n lĂ m *"pháº£i Tá»’N Táº I"* â€” **ngá»¯ nghÄ©a ngÆ°á»£c hoĂ n toĂ n**.
        //   â‡’ NgÆ°á»i Ä‘á»c lÆ°á»›t sáº½ tÆ°á»Ÿng Ä‘Ă¢y lĂ  guard **chá»‘ng trĂ¹ng** khi thĂªm má»›i; thá»±c ra nĂ³ **báº¯t buá»™c pháº£i cĂ³ sáºµn**.
        //     ÄĂ¢y lĂ  ca rĂµ nháº¥t cá»§a "tĂªn nĂ³i dá»‘i" trong há» guard (náº·ng hÆ¡n #850/#872 vĂ¬ nĂ³ Ä‘áº£o **Ă½ nghÄ©a kiá»ƒm**).
        //   đŸ”´ VĂ  bĂªn trong: `//, "IsActive", "=", "1"` **bá»‹ comment** â‡’ phá»¥ tĂ¹ng **Ä‘Ă£ vĂ´ hiá»‡u hoĂ¡** váº«n qua guard.
        //
        // đŸ”´đŸ”´đŸ”´ **`'@LogLUDateTime'` VĂ€ `'@LogLUBy'` BAKE TRONG NHĂY â€” TRĂN CĂ‚U `UPDATE`**
        //     `set â€¦ , msp.LogLUDateTime = '**@LogLUDateTime**' , msp.LogLUBy = '**@LogLUBy**'`
        //     `â€¦ StringUtils.Replace(â€¦, "@LogLUDateTime", dtimeSys.ToString("yyyy-MM-dd HH:mm:ss"), "@LogLUBy", **strPartnerUserCode**)`
        //   â‡’ `strPartnerUserCode` Ä‘áº¿n **tháº³ng tá»« tham sá»‘ WS** â‡’ **bá» máº·t SQL injection**, vĂ  á»Ÿ Ä‘Ă¢y lĂ  cĂ¢u **UPDATE**
        //     nĂªn háº­u quáº£ lĂ  **ghi**, khĂ´ng chá»‰ Ä‘á»c (náº·ng hÆ¡n #846/#860/#868 vá»‘n á»Ÿ cĂ¢u `select`).
        //
        // đŸ”´đŸ”´ **Äá»’NG Bá»˜ Bá» QUA NHĂ“M PHá»¤ TĂ™NG â€” HAI DĂ’NG Bá» COMMENT Äá»I Xá»¨NG**
        //     `--, mmsp.**PartGroupID**`                    (á»Ÿ cĂ¢u gom dá»¯ liá»‡u tá»« trung tĂ¢m)
        //     `--, msp.**PartGroupID** = t.PartGroupID`     (á»Ÿ cĂ¢u `update` xuá»‘ng Ä‘áº¡i lĂ½)
        //   â‡’ Port **dĂ²ng ACTIVE**: luá»“ng Ä‘á»“ng bá»™ **khĂ´ng bao giá»** cáº­p nháº­t nhĂ³m phá»¥ tĂ¹ng â‡’ nhĂ³m á»Ÿ Ä‘áº¡i lĂ½
        //     **vÄ©nh viá»…n lá»‡ch** vá»›i trung tĂ¢m, ká»ƒ cáº£ khi trung tĂ¢m Ä‘á»•i nhĂ³m. CĂ¡c cá»™t khĂ¡c (`VieName`, `VAT`,
        //     `Unit`, `FlagInTST`, `MinQuantity`, `PartTypeID`, `Note`) **Ä‘á»u** Ä‘Æ°á»£c Ä‘á»“ng bá»™.
        //   â‡’ Hai dĂ²ng comment **Ä‘á»‘i xá»©ng** (má»™t á»Ÿ `select`, má»™t á»Ÿ `update`) â‡’ lĂ  **quyáº¿t Ä‘á»‹nh cĂ³ chá»§ Ă½** cá»§a ai Ä‘Ă³,
        //     nhÆ°ng **khĂ´ng cĂ³ chĂº thĂ­ch lĂ½ do** â‡’ ngÆ°á»i sau khĂ´ng biáº¿t báº­t láº¡i cĂ³ an toĂ n khĂ´ng.
        //
        // âª **"CHá»ˆ UPDATE, KHĂ”NG THĂM Má»I" LĂ€ Cá» Ă VĂ€ NHáº¤T QUĂN**: chĂº thĂ­ch nguyĂªn vÄƒn
        //   `#region // Ser_MST_Part  **Chá»‰ cĂ³ update khĂ´ng cĂ³ thĂªm má»›i**`, vĂ  guard `CheckNotExistPartID` nĂ©m náº¿u
        //   phá»¥ tĂ¹ng **chÆ°a cĂ³** á»Ÿ Ä‘áº¡i lĂ½ â‡’ hai thá»© **khá»›p nhau**. â‡’ Phá»¥ tĂ¹ng má»›i á»Ÿ trung tĂ¢m **khĂ´ng** tá»± xuá»‘ng Ä‘áº¡i lĂ½;
        //   pháº£i cĂ³ Ä‘Æ°á»ng táº¡o riĂªng. Ghi Ă¢m tĂ­nh Ä‘á»ƒ khĂ´ng bĂ¡o nháº§m lĂ  "thiáº¿u insert".
        // đŸ”´ **Guard cháº¡y TRONG vĂ²ng láº·p**: `for (iâ€¦) { â€¦ CheckNotExistPartID(_dbDealer, â€¦); }` â‡’ **N+1** â€”
        //   Ä‘á»“ng bá»™ 500 phá»¥ tĂ¹ng lĂ  500 round-trip, giá»‘ng #879.
        // đŸ”´ **MĂ£ lá»—i máº·c Ä‘á»‹nh khĂ¡c tĂªn hĂ m**: `strErrorCodeDefault = TError.ErrCarSv.**TST_SendPartInfo_DMSDealer**`
        //   trong hĂ m tĂªn `TST_Mst_Part_**SyncPartInfo**_DMSDealer` â‡’ há» #879 (mĂ£ lá»—i mÆ°á»£n/lá»‡ch tĂªn).
        // âª HĂ m **chá»‰** cháº¡m `_dbDealer` (má»Ÿ/commit/rollback Ä‘Ăºng má»™t CSDL) â‡’ há»£p vá»›i nghÄ©a "Ä‘á»“ng bá»™ **xuá»‘ng** Ä‘áº¡i lĂ½";
        //   dá»¯ liá»‡u nguá»“n Ä‘á»c tá»« `[@strDBName_CommonCenter].[dbo].Ser_MST_Part` â‡’ **DB trung tĂ¢m** (há» #853).
        // đŸ“Œ Mini: `POST /api/serviceparts/sync-from-center` â€” **Ä‘á»“ng bá»™ Cáº¢ nhĂ³m phá»¥ tĂ¹ng** (cá»™t nguá»“n bá» qua),
        //   kiá»ƒm tá»“n táº¡i **má»™t lÆ°á»£t** thay vĂ¬ N+1, vĂ  Ä‘áº·t tĂªn guard **Ä‘Ăºng nghÄ©a**.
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
                    note = "nguon CHI UPDATE, khong them moi â€” phu tung chua co o dai ly thi nem loi (co y va nhat quan)",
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
                // NGUON BO QUA cot nay (hai dong bi comment doi xung) â€” Mini DONG BO.
                if (s.PartGroupCode != null) { r.PartGroupCode = s.PartGroupCode; groupSynced++; }
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, partGroupSynced = groupSynced,
                onlyExistsOnMachine150_882 = "#882: TST_Mst_Part_SyncPartInfo_DMSDealer â€” BizCarSv.Service.cs:16845 tren V20.2023.Release, md5 892297b3 (191 dong), 1 vo boc; cay laptop KHONG CO",
                guardNameSaysNotExistButChecksMustExist = "#882 HAM GUARD TEN CheckNotExistPartID NHUNG KIEM PHAI TON TAI: private void CheckNotExistPartID(dbAction, ref ..., strPartID, out dt_Part) { dt_Part = GetTableContents(dbAction, Ser_Mst_Part, top 1 *, rong, PartID, =, strPartID); if (dt_Part == null || dt_Part.Rows.Count == 0) throw Ser_PartID_NotExist; } => ten noi kiem-KHONG-ton-tai, than lam phai-TON-TAI, NGU NGHIA NGUOC HOAN TOAN. Nguoi doc luot se tuong day la guard CHONG TRUNG khi them moi; thuc ra no BAT BUOC PHAI CO SAN. Nang hon #850/#872 vi no dao Y NGHIA KIEM",
                activeFilterCommentedInGuard = "ben trong guard: //, IsActive, =, 1 BI COMMENT => phu tung DA VO HIEU HOA van qua guard",
                bakesUserCodeIntoUpdateStatement = "@LogLUDateTime va @LogLUBy BAKE TRONG NHAY â€” TREN CAU UPDATE: set ..., msp.LogLUDateTime = (nhay)@LogLUDateTime(nhay), msp.LogLUBy = (nhay)@LogLUBy(nhay) roi StringUtils.Replace(..., @LogLUBy, strPartnerUserCode) â€” strPartnerUserCode den THANG tu tham so WS => BE MAT SQL INJECTION, va o day la cau UPDATE nen hau qua la GHI, khong chi doc (nang hon #846/#860/#868 von o cau select)",
                partGroupNotSynced = "DONG BO BO QUA NHOM PHU TUNG â€” HAI DONG BI COMMENT DOI XUNG: --, mmsp.PartGroupID (o cau gom du lieu tu trung tam) va --, msp.PartGroupID = t.PartGroupID (o cau update xuong dai ly) => port dong ACTIVE: luong dong bo KHONG BAO GIO cap nhat nhom phu tung => nhom o dai ly VINH VIEN LECH voi trung tam. Cac cot khac (VieName, VAT, Unit, FlagInTST, MinQuantity, PartTypeID, Note) DEU duoc dong bo. Hai dong comment DOI XUNG nen la quyet dinh CO CHU Y, nhung KHONG CO CHU THICH LY DO => nguoi sau khong biet bat lai co an toan khong. Mini DONG BO cot nay va dem partGroupSynced",
                updateOnlyIsIntentional = "AM TINH: chu thich nguyen van #region // Ser_MST_Part Chi co update khong co them moi, va guard CheckNotExistPartID nem neu phu tung CHUA CO o dai ly => hai thu KHOP NHAU. Phu tung moi o trung tam KHONG tu xuong dai ly, phai co duong tao rieng. Ghi am tinh de khong bao nham la thieu insert",
                guardInsideLoop882 = "GUARD CHAY TRONG VONG LAP: for (i...) { ... CheckNotExistPartID(_dbDealer, ...); } => N+1 â€” dong bo 500 phu tung la 500 round-trip, giong #879. Mini kiem MOT LUOT",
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
                // Luat Ser_Part_ActiveMuti cua nguon â€” NHUNG co LOAI CHINH MINH (nguon khong loai).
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
            // #1135: nguá»“n `SerMstPartUpdateActive` (Service.cs:5674) ghi `IsActive`/`LogLUDateTime`/`LogLUBy` trong
            // CĂ™NG má»™t `alEffectiveColumn`/`SaveData` â€” cá»™t Ä‘Ă£ cĂ³ sáºµn tá»« #1134 nhÆ°ng endpoint toggle nĂ y chÆ°a wire.
            x.LogLUDateTime = DateTime.Now; x.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                x.PartCode, flagActive = x.FlagActive, turnedOn = turningOn,
                sourceFetchesTwoButTestsOne = "#851: khi bat, nguon tra GetTableContents(_dbDealer, Ser_Mst_Part, top 2 *, rong, PartCode, IsActive = Flag.Active, DealerCode) roi if (Rows.Count >= 1) throw Ser_Part_ActiveMuti. Lay 2 dong CHI co nghia neu nguong la >= 2 (de LOAI CHINH MINH); nguong >= 1 thi top 1 la du => con so 2 la TAN DU cua thiet ke loai-chinh-minh chua bao gio duoc viet not",
                sourceDoesNotExcludeItself = "cau tra KHONG loai dong dang thao tac (khong co PartID <> @) => neu phu tung DANG HOAT DONG ma goi bat lai (thao tac VO HAI, idempotent) thi cau tra TIM THAY CHINH NO => nem Ser_Part_ActiveMuti => bat lai mot phu tung dang bat thi bao loi trung. Hai cach viet dung: top 1 + PartID <> @ + >= 1, HOAC top 2 + >= 2; nguon khong dung cach nao trong hai",
                authorsCommentStatesUncheckedPremise = "chu thich cua chinh tac gia ngay tren khoi (neu PT do dang o trang thai KHONG kich hoat -> chuyen sang kich hoat thi check dieu kien ben duoi) cho thay TIEN DE la dang tat â€” nhung KHONG dong nao kiem tien de do, nen no chi la mong doi, khong phai rang buoc",
                existenceGuardReadsDealerButWritesThreeDbs = "guard ton tai doc _dbDealer (GetTableContents(_dbDealer, Ser_Mst_Part, top 1 *, rong, PartID, =, strPartID) roi if Rows.Count == 0 throw Ser_PartCode_NotFound) nhung lenh ghi chay _dbMain.SaveData + _dbWH.SaveData + _dbDealer.SaveData => phu tung CO o Main nhung chua dong bo xuong Dealer se bao Ser_PartCode_NotFound du Main CO. Bien the cua #845 nhung NGUOC CHIEU: o #845 guard RONG HON pham vi ghi nen bo sot; o day guard HEP HON nen CHAN NHAM. Va DataTable mang SCHEMA CUA DEALER lai duoc SaveData len Main/WH",
                emptyCheckRegionButGuardsExistElsewhere = "#region // Check chi chua string strTDate = ..., con CA HAI throw nam trong #region // Update: => TINH CHINH dau hieu region-Check-rong: co HAI truong hop con â€” (i) KHONG co guard nao (#841 Ser_CustomerCareBth, #843 Mst_Param_Delete, #845 Ser_Mst_Model_Create), (ii) guard CO nhung dat trong REGION KHAC (ca nay). Van phai doc tron than ham, dung ket luan tu ten region",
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
                NewStatus = x.Status != null && serPartOrderStatusNames.TryGetValue(x.Status, out var sn) ? sn : x.Status,   // nguá»“n: case op.status â†’ N'Má»›i táº¡o'â€¦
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


        // Táº O = `Ser_Part_OrderCreate` (PartOrder.cs:756). Guard: OrderNo trĂ¹ng (cĂ¹ng Ä‘áº¡i lĂ½) â‡’ Ser_OrderPart_Exist; OrderNoUser trĂ¹ng â‡’
        //   Ser_OrderPart_OrderNoUser_Exist (nguá»“n so `=` vá»›i tham sá»‘ â€” rá»—ng khĂ´ng khá»›p vĂ¬ cá»™t chá»‰ Ä‘Æ°á»£c ghi khi khĂ¡c rá»—ng); dĂ²ng chi tiáº¿t nhÆ° trĂªn.
        //   đŸ”´ Create KHĂ”NG kiá»ƒm ConfirmNo (chá»‰ Update kiá»ƒm). OrderNo rá»—ng â‡’ sinh DH-{Dealer}-{yyMMdd}-NNN (client GenerateOrderPartNo).
        //   Chá»‰ ghi tham sá»‘ khĂ¡c rá»—ng; OrderNo/OrderNoUser ToUpper; IsActive "1"; CreatedDate/By + LogLU*.
        app.MapPost("/api/serpartorders", async (SerPartOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer == "") return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½." });
            var orderNo = SerPoStr(dto.OrderNo)?.ToUpper();
            if (orderNo is null)
            {
                var pat = CmSeq.Pattern("DH-", dealer);
                orderNo = CmSeq.Next(await db.SerPartOrders.Where(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNo != null && x.OrderNo.StartsWith(pat)).Select(x => x.OrderNo!).ToListAsync(), pat);
            }
            if (await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNo == orderNo))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘Æ¡n {orderNo} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_OrderPart_Exist" });
            var orderNoUser = SerPoStr(dto.OrderNoUser)?.ToUpper();
            if (orderNoUser != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNoUser == orderNoUser))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘Æ¡n ngÆ°á»i dĂ¹ng {orderNoUser} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_OrderPart_OrderNoUser_Exist" });
            if (SerPartOrderCheckLines(SerPoStr(dto.VIN), dto.Lines) is { } bad) return bad;
            if (dto.SupplierID is { } sid && !await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id == sid))
                return Results.BadRequest(new { error = $"NhĂ  cung cáº¥p {sid} khĂ´ng tá»“n táº¡i." });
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


        // Sá»¬A = `Ser_Part_OrderUpdate` â†’ `UpdatePartOrder` (PartOrder.cs:1155/1265). Thá»© tá»± guard nguá»“n:
        //   (1) OrderNoUser trĂ¹ng Ä‘Æ¡n KHĂC cĂ¹ng Ä‘áº¡i lĂ½ â‡’ Ser_OrderPart_Exist (mĂ£ nguá»“n dĂ¹ng _Exist, khĂ´ng pháº£i _OrderNoUser_Exist);
        //   (2) ConfirmNo trĂ¹ng (cĂ¹ng Ä‘áº¡i lĂ½) â‡’ Ser_OrderPart_ConfirmNo_Exist â€” đŸ”´ nguá»“n KHĂ”NG loáº¡i chĂ­nh Ä‘Æ¡n Ä‘ang sá»­a â‡’ lÆ°u láº¡i Ä‘Æ¡n
        //       Ä‘Ă£ cĂ³ ConfirmNo vá»›i CĂ™NG sá»‘ sáº½ bá»‹ cháº·n (port nguyĂªn); (3) Ä‘Æ¡n pháº£i tá»“n táº¡i theo OrderPartID + DealerCode.
        //   Ghi header: rá»—ng â‡’ NULL cho OrderNoUser/ReceivePartDate/ApprovedDate/UserCreate/ConfirmNo/CusCharges; cĂ¡c cá»™t cĂ²n láº¡i chá»‰ ghi khi
        //   cĂ³. CreateDate KHĂ”NG Ä‘á»•i. Chi tiáº¿t: XOĂ Háº¾T rá»“i táº¡o láº¡i (VIN cĂ³ + khĂ´ng gá»­i dĂ²ng â‡’ giá»¯ nguyĂªn dĂ²ng cÅ©).
        //   đŸ”´ XoĂ¡-táº¡o-láº¡i lĂ m Máº¤T DeliveryQuantity Ä‘Ă£ nháº­p kho cá»§a cĂ¡c dĂ²ng (Ä‘Ăºng nguá»“n).
        app.MapPost("/api/serpartorders/{id:long}/update", async (long id, SerPartOrderDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var orderNoUser = SerPoStr(dto.OrderNoUser)?.ToUpper();
            if (orderNoUser != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.OrderNoUser == orderNoUser && x.Id != id))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘Æ¡n ngÆ°á»i dĂ¹ng {orderNoUser} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_OrderPart_Exist" });
            var confirmNo = SerPoStr(dto.ConfirmNo);
            if (confirmNo != null && await db.SerPartOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.ConfirmNo == confirmNo))
                return Results.BadRequest(new { error = $"Sá»‘ xĂ¡c nháº­n {confirmNo} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_OrderPart_ConfirmNo_Exist" });
            var h = await db.SerPartOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dealer);
            if (h is null) return Results.BadRequest(new { error = "khĂ´ng tá»“n táº¡i Ä‘Æ¡n hĂ ng nĂ y", code = "Ser_Part_OrderUpdate" });
            var vin = SerPoStr(dto.VIN);
            var replaceLines = vin is null || (dto.Lines?.Count ?? 0) > 0;
            if (replaceLines && SerPartOrderCheckLines(vin, dto.Lines) is { } bad) return bad;
            if (dto.SupplierID is { } sid && !await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id == sid))
                return Results.BadRequest(new { error = $"NhĂ  cung cáº¥p {sid} khĂ´ng tá»“n táº¡i." });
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


        // ===== NhĂ³m phá»¥ tĂ¹ng phĂ¢n cáº¥p (PartGroup â€” port 1:1 FrmPartGroup, TCMotor) =====
        app.MapGet("/api/partgroups", async (AppDbContext db, ITenantContext t, string? q, string? parent, string? active) =>
        {
            var query = db.PartGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.GroupCode.Contains(q!.ToUpper()) || (x.GroupName != null && x.GroupName.Contains(q!)));
            var byId = await db.PartGroups.Where(x => x.OrgId == t.OrgId).ToDictionaryAsync(x => x.Id, x => new { x.GroupCode, x.GroupName });
            if (!string.IsNullOrWhiteSpace(parent))
            {
                // #408 lá»c nhĂ³m cha nháº­n Id (ParentID) hoáº·c mĂ£ nhĂ³m cha.
                long? pid = long.TryParse(parent, out var pidNum) ? pidNum : byId.Where(kv => kv.Value.GroupCode == parent.Trim().ToUpperInvariant()).Select(kv => (long?)kv.Key).FirstOrDefault();
                query = query.Where(x => x.ParentID == pid);
            }
            if (!string.IsNullOrWhiteSpace(active)) query = query.Where(x => x.FlagActive == active);
            var all = await query.OrderBy(x => x.OrderId).ThenBy(x => x.GroupCode).Take(1000).AsNoTracking().ToListAsync();
            var items = all.Select(x => new
            {
                x.Id, x.GroupCode, x.GroupName, x.ParentID,
                parentCode = x.ParentID is { } p1 && byId.TryGetValue(p1, out var pg1) ? pg1.GroupCode : null,   // dáº«n xuáº¥t hiá»ƒn thá»‹
                parentName = x.ParentID is { } p2 && byId.TryGetValue(p2, out var pg2) ? pg2.GroupName : null,
                x.OrderId, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.FamilyID, x.UpdatedAt   // merge #1508 #1316 Â§12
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


        // Upsert theo mĂ£ nhĂ³m = `Ser_MST_PartGroup_Create` (má»›i) / `_Update` (Ä‘Ă£ cĂ³) â€” BizCarSv.Master.cs:3840/4200.
        //   #408 ParentID = khoĂ¡ (Id) nhĂ³m cha nhÆ° nguá»“n; Update: rá»—ng â‡’ NULL (nguá»“n gĂ¡n DBNull + alEffectiveColumn), Create: rá»—ng â‡’ khĂ´ng gĂ¡n.
        //   Váº«n nháº­n `ParentCode` kiá»ƒu cÅ© (Ä‘á»•i ra Id). Guard nhĂ³m cha tá»“n táº¡i + khĂ´ng tá»± trá» lĂ  guard MiniHTC giá»¯ láº¡i (nguá»“n chá»n tá»« lookup).
        //   Ghi DealerCode, CreatedBy (táº¡o) + LogLU* (cáº£ hai) nhÆ° nguá»“n.
        app.MapPost("/api/partgroups", async (PartGroupDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.GroupCode)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "GroupCode", message = "ChÆ°a nháº­p mĂ£ nhĂ³m." });
            if (string.IsNullOrWhiteSpace(dto.GroupName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "GroupName", message = "ChÆ°a nháº­p tĂªn nhĂ³m." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });
            var code = dto.GroupCode.Trim().ToUpperInvariant();
            var dup = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            if (dup is not null) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartGroupCode_Exist", groupCode = code });
            long? parentId = dto.ParentID;
            if (parentId is null && !string.IsNullOrWhiteSpace(dto.ParentCode))
            {
                var pc = dto.ParentCode.Trim().ToUpperInvariant();
                var pg = await db.PartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == pc);
                if (pg is null) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_PartGroup_ParentNotFound", message = $"NhĂ³m cha {pc} khĂ´ng tá»“n táº¡i." });
                parentId = pg.Id;
            }
            if (parentId is not null)
            {
                if (!await db.PartGroups.AnyAsync(x => x.OrgId == t.OrgId && x.Id == parentId)) return Results.BadRequest(new { error = "ErrCarSv.Ser_Mst_PartGroup_ParentNotFound", message = $"NhĂ³m cha (ParentID {parentId}) khĂ´ng tá»“n táº¡i." });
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


        // ===== đŸ”´đŸ”´đŸ”´ #839 MĂ€N Má»I: Sá»¬A / XOĂ NHĂ“M PHá»¤ TĂ™NG â€” `Ser_MST_PartGroup_{Create,Update,Delete}` =====
        // `BizCarSv.Master.cs`, **cáº£ ba LIVE** qua web WS (Mini má»›i cĂ³ `GET`/`POST /api/partgroups` + `/toggle`):
        //   `:3839 Create` md5 `4edf08ca` (207 dĂ²ng, `SaveData`=**6**) â†’ `this.checkExistPartGroupCode(...)`
        //   `:4189 Update` md5 `ec8846f5` (198, `SaveData`=**6**) â†’ `this.checkExistPartGroupCodeModify(...)`
        //   `:4063 Delete` md5 `6628b66b` (117, `Raise`=**0**, `SaveData`=0) â†’ **KHĂ”NG guard nĂ o**
        //   **BÆ¯á»C 3B**: md5 `Delete` trĂªn mĂ¡y 150 = `6628b66b` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **Láº¶P Láº I CHĂNH XĂC BáºªY #818 â€” Láº¦N THá»¨ HAI â‡’ ÄĂ‚Y LĂ€ KHUĂ”N CHĂ‰P-DĂN**
        //   `checkExistPartGroupCode` (dĂ¹ng khi **Táº O**):
        //     `â€¦ "GroupCode","=",strGroupCode, "DealerCode","=",strDealerCode, "IsActive","=",**strIsActive**`
        //   `checkExistPartGroupCodeModify` (dĂ¹ng khi **Sá»¬A**):
        //     `â€¦ "PartGroupID","<>",strPartGroup**D**, "GroupCode","=",â€¦, "DealerCode","=",â€¦, "IsActive","=",**"1"**`
        //   â‡’ **Y há»‡t** cáº·p `checkExistSupplierCode` / `â€¦Modify` á»Ÿ **#818**: nhĂ¡nh **Táº O** lá»c theo `IsActive` **cá»§a chĂ­nh
        //     báº£n ghi sáº¯p táº¡o**, nhĂ¡nh **Sá»¬A** lá»c cá»©ng `"1"`.
        //   â‡’ Táº¡o nhĂ³m phá»¥ tĂ¹ng vá»›i `IsActive = "0"` thĂ¬ guard **chá»‰ tĂ¬m trong nhĂ³m Ä‘Ă£ vĂ´ hiá»‡u hoĂ¡** â‡’ **trĂ¹ng mĂ£ vá»›i
        //     má»™t nhĂ³m ÄANG HOáº T Äá»˜NG váº«n lá»t**.
        //   đŸ“Œ Gáº·p **hai láº§n vá»›i hai mĂ n master khĂ¡c nhau** (`SerSupplier*` á»Ÿ `Inventory.Master.cs`, `Ser_MST_PartGroup_*`
        //     á»Ÿ `Master.cs`) â‡’ **khĂ´ng cĂ²n lĂ  cĂ¡ biá»‡t**: Ä‘Ă¢y lĂ  **khuĂ´n chĂ©p-dĂ¡n** cá»§a cáº·p helper `checkExistâ€¦Code` /
        //     `checkExistâ€¦CodeModify`. â‡’ Má»i mĂ n master khĂ¡c dĂ¹ng cáº·p tĂªn nĂ y **pháº£i soi láº¡i**.
        //   đŸ”´ VĂ  biáº¿n trong helper sá»­a tĂªn lĂ  `strPartGroup**D**` â€” **thiáº¿u chá»¯ `I`** (Ä‘Ă¡ng láº½ `strPartGroupID`),
        //     nguyĂªn vÄƒn nguá»“n.
        //
        // đŸ”´đŸ”´ **`Ser_MST_PartGroup_Delete` KHĂ”NG CĂ“ GUARD NĂ€O** â€” Ă¡p **#403**, trĂ­ch **trá»n** danh sĂ¡ch region:
        //   `#region // Temp:` Â· `#region // Init:` Â· `#region // **Delete:**` Â· catch Â· finally â€” **khĂ´ng** `#region Check`;
        //   `Raise` = 0, `this.Check*` = 0, `my*_Check*` = 0.
        //   ThĂ¢n xoĂ¡ lĂ  `delete t from Ser_MST_PartGroup t â€¦` cháº¡y trĂªn **ba** CSDL
        //   (`_dbMain.ExecQuery` Â· `_dbWH.ExecQuery` Â· `_dbDealer.ExecQuery` â€” láº¡i Ä‘Ăºng **#742**).
        //   â‡’ **XoĂ¡ má»™t nhĂ³m phá»¥ tĂ¹ng khĂ´ng kiá»ƒm rĂ ng buá»™c**: phá»¥ tĂ¹ng Ä‘ang thuá»™c nhĂ³m Ä‘Ă³ thĂ nh **má»“ cĂ´i**, vĂ 
        //     nhĂ³m con (`ParentCode`) cÅ©ng máº¥t cha.
        //   â‡’ ÄĂ¢y lĂ  ca **thá»© tÆ°** trong nhĂ³m 16 hĂ m `Delete` khĂ´ng guard cá»§a **#825** Ä‘Æ°á»£c Ä‘á»c tay (sau `SerInsuranceDelete`
        //     #824, `Ser_Email_Attachment_Delete` #821, `Ser_Mst_Service_Delete` #825 â€” cĂ¡i cuá»‘i hoĂ¡ ra lĂ  **guard im láº·ng**).
        // đŸ“Œ Mini: `PUT /api/partgroups/{code}` vĂ  `DELETE /api/partgroups/{code}` â€” kiá»ƒm trĂ¹ng mĂ£ **khĂ´ng phĂ¢n biá»‡t**
        //   `FlagActive` (vĂ¡ báº«y #818), vĂ  **cháº·n xoĂ¡** khi cĂ²n phá»¥ tĂ¹ng/nhĂ³m con tham chiáº¿u (nguá»“n khĂ´ng kiá»ƒm).
        // ===== âªđŸ”´ #840 QUĂ‰T TRá»ŒN Cáº¶P `checkExistâ€¦Code` / `â€¦CodeModify` (#818, #839) â€” **ÄĂNG HAI CA** =====
        // â›” **Thu háº¹p phĂ¡t biá»ƒu cá»§a chĂ­nh #839**: á»Ÿ Ä‘Ă³ tĂ´i viáº¿t *"Ä‘Ă¢y lĂ  khuĂ´n chĂ©p-dĂ¡n â‡’ má»i mĂ n master khĂ¡c dĂ¹ng
        //   cáº·p tĂªn nĂ y pháº£i soi láº¡i"*. Nay **soi háº¿t** rá»“i: khuĂ´n chá»‰ cĂ³ **Ä‘Ăºng hai** ca, vĂ  **cáº£ hai Ä‘Ă£ Ä‘Æ°á»£c ghi**.
        //
        // **PhÆ°Æ¡ng phĂ¡p**: liá»‡t kĂª má»i helper `â€¦Modify` trong `TERP.BizCarSv/*.cs` (**13** cĂ¡i), rá»“i vá»›i tá»«ng cĂ¡i tĂ¬m
        // báº£n **CREATE** cĂ¹ng tĂªn (bá» háº­u tá»‘ `Modify`) vĂ  so **Ä‘á»‘i sá»‘ thá»© ba cá»§a má»‡nh Ä‘á» `"IsActive"`**.
        //
        // đŸ”´ **HAI ca dĂ¹ng BIáº¾N á»Ÿ nhĂ¡nh CREATE** (â‡’ lá»— há»•ng Ä‘Ă£ ghi):
        //   `checkExistSupplierCode`  â†’ `"IsActive","=",**strIsActive**`  (#818, `Inventory.Master.cs`)
        //   `checkExistPartGroupCode` â†’ `"IsActive","=",**strIsActive**`  (#839, `Master.cs`)
        //   â‡’ NhĂ¡nh **Sá»¬A** cá»§a cáº£ hai Ä‘á»u lá»c **cá»©ng** `"1"` â‡’ báº¥t Ä‘á»‘i xá»©ng.
        //
        // âª **BA cáº·p lĂ m ÄĂNG â€” cá»©ng `"1"` á»Ÿ Cáº¢ HAI nhĂ¡nh**:
        //   `CheckExistPlateNo` (`Customer.cs`) Â· `checkExistLocationCode` (`Master.cs`) Â· `CheckExistPartCode` (`Service.cs`)
        //   â‡’ Táº¡o má»›i **luĂ´n** so vá»›i nhĂ³m **Ä‘ang hoáº¡t Ä‘á»™ng** â€” Ä‘Ăºng Ă½ nghiá»‡p vá»¥.
        //
        // âª **SĂU cáº·p CREATE KHĂ”NG cĂ³ `IsActive` chĂºt nĂ o** â‡’ kiá»ƒm **cháº·t hÆ¡n** (trĂ¹ng mĂ£ lĂ  cháº·n, báº¥t ká»ƒ tráº¡ng thĂ¡i):
        //   `CheckExistCamNo` Â· `CheckExistGroupRNo` Â· `CheckExistEngineerNo` (#819) Â· `CheckExistCavityNo` Â·
        //   `CheckExistInsContractNo` Â· `CheckExistServicePackageNo`.
        //   NhĂ¡nh `Modify` cá»§a chĂºng lá»c `TConst.Flag.Active` â‡’ **váº«n báº¥t Ä‘á»‘i xá»©ng nhÆ°ng theo chiá»u AN TOĂ€N**
        //   (táº¡o cháº·t hÆ¡n sá»­a), ngÆ°á»£c háº³n hai ca lá»—i á»Ÿ trĂªn.
        //
        // âª **HAI cáº·p khĂ´ng cĂ³ báº£n CREATE**: `CheckExistCusTypeName` Â· `CheckExistServiceCode` â€” chá»‰ tá»“n táº¡i nhĂ¡nh `Modify`.
        //
        // đŸ“Œ **BĂ i há»c Ä‘o lÆ°á»ng**: hai láº§n gáº·p **chÆ°a Ä‘á»§** Ä‘á»ƒ gá»i lĂ  "khuĂ´n cá»§a táº§ng". á» #820 phĂ©p lá»c LIVE/CHáº¾T háº¡
        //   8 á»©ng viĂªn xuá»‘ng 1; á»Ÿ Ä‘Ă¢y phĂ©p **liá»‡t kĂª trá»n há»** cho tháº¥y 2/13 â€” vĂ  **11 cĂ¡i cĂ²n láº¡i lĂ m Ä‘Ăºng hoáº·c cháº·t hÆ¡n**.
        //   â‡’ Khi Ä‘Ă£ ghi "pháº£i soi láº¡i toĂ n bá»™", **hĂ£y soi ngay trong lÆ°á»£t káº¿ tiáº¿p** rá»“i chá»‘t con sá»‘, Ä‘á»«ng Ä‘á»ƒ lá»i cáº£nh bĂ¡o
        //     treo lÆ¡ lá»­ng â€” nĂ³ sáº½ thĂ nh ná»£ mĂ  ngÆ°á»i sau pháº£i tráº£ láº¡i tá»« Ä‘áº§u.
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
            measurementLesson = "HAI lan gap CHUA DU de goi la khuon cua tang. O #820 phep loc LIVE/CHET ha 8 ung vien xuong 1; o day phep LIET KE TRON HO cho thay 2/13 â€” va 11 cai con lai lam dung hoac chat hon. Khi da ghi phai soi lai toan bo thi HAY SOI NGAY o luot ke tiep roi chot con so, dung de loi canh bao treo lo lung",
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
            // #1071: Ser_MST_PartGroup_Update ghi láº¡i LogLUDateTime/LogLUBy.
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
            // Guard NGUON KHONG CO â€” Mini them: phu tung dang thuoc nhom, va nhom con.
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


        // ===== CĂ´ng ná»£ khĂ¡ch hĂ ng dá»‹ch vá»¥ + thu tiá»n (CusDebit â€” port 1:1 FrmCusDebitCreate/FrmCusPaymentCreate, TCMotor) =====
        // ===== đŸ”´ #555 CĂ”NG Ná»¢ **Báº¢O HIá»‚M** VĂ€ **NHĂ€ CUNG Cáº¤P** â€” Má»˜T Báº¢NG, BA LOáº I =====
        // ===== đŸ”´đŸ”´đŸ”´ #790 `SerInsuranceDebitDetailGet` â†” `_WH` â€” Cáº¶P NĂ€Y **KHĂ”NG** LĂ€NH: KHĂC CHĂNH SĂCH KHOĂ VĂ€ KHĂC CSDL =====
        // `BizCarSv.Debit.cs:1314-1474` md5 `2a156e2f` (149 dĂ²ng) â†” `BizCarSv.WH.cs:4814-4969` md5 `15480e2b` (145 dĂ²ng).
        // #625 Ä‘Ă£ Ä‘á»‘i chiáº¿u cáº·p **nhĂ  cung cáº¥p** (`SerSupplierDebitDetailGet` â†” `_WH`); Ä‘Ă¢y lĂ  cáº·p **báº£o hiá»ƒm**.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Báº¢N DĂ™NG HAI CHĂNH SĂCH KHOĂ KHĂC NHAU TRĂN CĂ™NG Má»˜T CĂ‚U**
        //     báº£n Ä‘áº¡i lĂ½: `FROM Ser_Insurance d **with(nolock)**` Â· `FROM Ser_CusDebit d **with(nolock)**` Â·
        //                 `LEFT JOIN Ser_RO r **with(nolock)**` Â· `left join ser_car car **with(nolock)**` Â·
        //                 `FROM [â€¦].Ser_Payment d **with(nolock)**`
        //     báº£n kho   : cĂ¹ng nhá»¯ng báº£ng Ä‘Ă³ nhÆ°ng viáº¿t `--//[mylock]` (marker house-style, Ä‘á»ƒ táº§ng DAL quyáº¿t Ä‘á»‹nh)
        //   â‡’ CĂ¹ng má»™t bĂ¡o cĂ¡o **cĂ´ng ná»£ báº£o hiá»ƒm**: cháº¡y á»Ÿ **Ä‘áº¡i lĂ½** thĂ¬ **luĂ´n Ä‘á»c báº©n** (tháº¥y Ä‘Æ°á»£c dá»¯ liá»‡u chÆ°a commit),
        //     cháº¡y á»Ÿ **kho** thĂ¬ khĂ´ng. ÄĂ¢y lĂ  khĂ¡c biá»‡t **hĂ nh vi**, khĂ´ng pháº£i khoáº£ng tráº¯ng.
        //   đŸ“Œ NgÆ°á»£c chiá»u vá»›i #779/#788 (hai cáº·p Ä‘Ă³ lĂ nh) â‡’ **khĂ´ng Ä‘Æ°á»£c suy "cáº·p `_WH` nĂ o cÅ©ng chá»‰ khĂ¡c vá»"**.
        //     Má»—i cáº·p pháº£i diff riĂªng â€” Ä‘Ă¢y lĂ  cáº·p thá»© ba trong loáº¡t vĂ  lĂ  cáº·p **Ä‘áº§u tiĂªn lá»‡ch vá» chĂ­nh sĂ¡ch khoĂ¡**.
        //
        // đŸ”´đŸ”´ **`Ser_Payment` Láº¤Y Tá»ª HAI CSDL KHĂC NHAU â€” VĂ€ ÄĂ‚Y LĂ€ Sá» TIá»€N**
        //     báº£n Ä‘áº¡i lĂ½: `FROM **[@strDBName_CommonCenter].[dbo]**.Ser_Payment d` (`@strDBName_CommonCenter` â†
        //                 `_strConfig_DBName_**Main**` â€” **láº§n thá»© SĂU** gáº·p tĂªn háº±ng nĂ³i dá»‘i nĂ y, sau #745/#750/#763/#768/#779)
        //     báº£n kho   : `from **Ser_Payment** d` (**cá»¥c bá»™**)
        //   â‡’ Báº£ng phiáº¿u thu cá»§a hai báº£n lĂ  **hai báº£ng váº­t lĂ½ khĂ¡c nhau** â‡’ **sá»‘ tiá»n Ä‘Ă£ thu cĂ³ thá»ƒ lá»‡ch nhau**
        //     giá»¯a mĂ n Ä‘áº¡i lĂ½ vĂ  mĂ n kho, trong khi pháº§n cĂ´ng ná»£ (`Ser_CusDebit`) thĂ¬ cĂ¹ng nguá»“n.
        //   âª `and PaymentType = '2'` â€” má»Ÿ háº±ng: `InsurancePayment = "2"` â‡’ **Ä‘Ăºng** loáº¡i báº£o hiá»ƒm (Ä‘Ă£ ghi á»Ÿ #â€¦).
        // đŸ”´ `left join ser_car car on r.CarID = car.carID **and r.CusID = car.CusID** and r.DealerCode = car.DealerCode`
        //   â‡’ láº¡i lĂ  khuĂ´n "join xe theo cáº£ chá»§ xe" (#752, #788). âª NhÆ°ng á»Ÿ Ä‘Ă¢y lĂ  **LEFT** join â‡’ **khĂ´ng nuá»‘t dĂ²ng ná»£**,
        //     chá»‰ **máº¥t thĂ´ng tin xe** khi xe Ä‘Ă£ Ä‘á»•i chá»§ â‡’ nháº¹ hÆ¡n hai ca kia, ghi Ä‘Ăºng má»©c Ä‘Ă³.
        // đŸ”´ Lá»›p mĂ£ lá»—i: báº£n kho dĂ¹ng `TError.**ErrCarSv_WH**.â€¦` (khuĂ´n Ä‘Ă£ Ä‘áº¿m 128 láº§n á»Ÿ #788, Ä‘Ă­nh chĂ­nh #491 á»Ÿ #789).
        // Nguá»“n: `BizCarSv.Debit.cs:1314 SerInsuranceDebitDetailGet` Â· `:1475 SerSupplierDebitDetailGet`.
        // Endpoint: `GET /api/debits/detail?debitType=1|2|3`. **Â§12**: thĂªm `DebitType` Â· `InsNo` Â·
        //   `SupplierCode` Â· `StockInID` vĂ o `CusDebit`.
        //
        // đŸ“ **DIFF BA HĂ€M ANH EM** (#554 lĂ  loáº¡i 1) â€” cĂ¹ng khuĂ´n *ba báº£ng*, khĂ¡c Ä‘Ăºng bá»‘n chá»—:
        //   Â· báº£ng **Ä‘á»‘i tÆ°á»£ng**: `Ser_Customer` / `Ser_Insurance` / `Ser_Mst_supplier`
        //   Â· **khoĂ¡ lá»c**: `d.CusID` / `d.InsNo` / `d.SupplierID`
        //   Â· **háº±ng loáº¡i**: `DebitType/PaymentType = '1'` / `'2'` / `'3'`
        //   Â· **khoĂ¡ ná»‘i chá»©ng tá»«**: loáº¡i 1 vĂ  2 ná»‘i `Ser_RO` qua `d.ROID`; loáº¡i **3** ná»‘i
        //     `Ser_Inv_StockIn` qua `d.**StockInID**` â‡’ **cĂ¹ng má»™t báº£ng cĂ´ng ná»£, hai khoĂ¡ ná»‘i khĂ¡c nhau**.
        // đŸ”´ **Cáº¢ BA LOáº I DĂ™NG CHUNG Báº¢NG `Ser_CusDebit`** â€” tĂªn báº£ng nĂ³i "Cus" nhÆ°ng chá»©a cáº£ ná»£ báº£o hiá»ƒm
        //   vĂ  ná»£ nhĂ  cung cáº¥p. â‡’ Báº¥t ká»³ truy váº¥n nĂ o **quĂªn `DebitType`** sáº½ **trá»™n ba loáº¡i ná»£** vĂ o má»™t.
        //   MiniHTC trÆ°á»›c nay chá»‰ cĂ³ loáº¡i 1 vĂ  **khĂ´ng cĂ³ cá»™t `DebitType`** â‡’ nay bá»• sung; endpoint cÅ©
        //   `/api/cusdebits` váº«n giá»¯ nguyĂªn hĂ nh vi vĂ¬ dá»¯ liá»‡u cÅ© máº·c Ä‘á»‹nh `'1'`.
        // đŸ”´ **Bá»™ lá»c láº¡i dĂ¹ng chung alias `d` cho cáº£ ba cĂ¢u** (nhÆ° #554): vá»›i loáº¡i 2 thĂ¬ `d.InsNo` pháº£i tá»“n táº¡i
        //   trĂªn **cáº£** `Ser_Insurance`, `Ser_CusDebit` **vĂ ** `Ser_Payment` â€” ba báº£ng báº¯t buá»™c cĂ³ cĂ¹ng tĂªn cá»™t,
        //   náº¿u má»™t báº£ng Ä‘á»•i tĂªn cá»™t lĂ  **SQL ná»•** (lá»›p lá»—i alias #537).
        // â ï¸ **Hai quy Æ°á»›c khoĂ¡ Ä‘á»c trong CĂ™NG má»™t file**: báº£n báº£o hiá»ƒm viáº¿t `with(nolock)` **tháº³ng**,
        //   báº£n khĂ¡ch vĂ  báº£n nhĂ  cung cáº¥p dĂ¹ng dáº¥u `--//[mylock]`. ChĂ©p nguyĂªn tráº¡ng, khĂ´ng "sá»­a cho Ä‘á»u".
        // â ï¸ Báº£n nhĂ  cung cáº¥p lá»c theo tham sá»‘ tĂªn `strSupplierIDConditionList` nhÆ°ng cá»™t select lĂ 
        //   `d.SupplierCode` â€” **tĂªn tham sá»‘ vĂ  tĂªn cá»™t lá»‡ch nhau** (ID vs Code).
        app.MapGet("/api/debits/detail", async (AppDbContext db, ITenantContext t,
            string? debitType, string? cusId, string? insNo, string? supplierCode, string? dealerCode) =>
        {
            var type = (debitType ?? "1").Trim();
            if (type is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "debitType chá»‰ nháº­n 1 (khĂ¡ch), 2 (báº£o hiá»ƒm), 3 (nhĂ  cung cáº¥p)." });

            // ===== đŸ”´ #574 DIFF BA Báº¢N `*DebitDetailGet` â€” CĂ™NG KHUNG, KHĂC Báº¢NG Ná»I VĂ€ KHĂC CHIáº¾N LÆ¯á»¢C KHOĂ =====
            // Ba hĂ m: `SerCusDebitDetailGet` (`:997`, #554) Â· `SerInsuranceDebitDetailGet` (`:1314`) Â·
            //   `SerSupplierDebitDetailGet` (`:1475`). Má»—i hĂ m tráº£ **BA báº£ng**: danh má»¥c Ä‘á»‘i tÆ°á»£ng Â· ná»£ Â· phiáº¿u thu.
            // đŸ“ KhĂ¡c biá»‡t tháº­t (luáº­t #414 â€” náº±m á»Ÿ **danh sĂ¡ch cá»™t** vĂ  **báº£ng ná»‘i**, khĂ´ng á»Ÿ `where`):
            //   Â· báº£o hiá»ƒm: danh má»¥c `Ser_Insurance` (`InsNo`, `InsVieName`, `Address`, `TelePhone`, `Email`),
            //     ná»£ ná»‘i `Ser_RO` **vĂ ** `ser_car` (3 Ä‘iá»u kiá»‡n) Ä‘á»ƒ láº¥y `RONo` + **`PlateNo`**;
            //   Â· nhĂ  cung cáº¥p: danh má»¥c `Ser_Mst_supplier` (`SupplierCode`, `SupplierName`, `Phone`,
            //     **`ContactName`**, **`ContactPhone`**), ná»£ ná»‘i `Ser_Inv_stockIn` Ä‘á»ƒ láº¥y `StockInNo`;
            //   Â· háº±ng lá»c: `DebitType='2'`/`PaymentType='2'` so vá»›i `'3'`/`'3'`.
            // đŸ”´ **Má»˜T CHUá»–I Má»†NH Äá»€ CHĂˆN VĂ€O Cáº¢ BA CĂ‚U `SELECT` KHĂC Báº¢NG**: `zzzzClauseWhere_strInsNoConditionList`
            //   (vĂ  báº£n NCC lĂ  `â€¦strSupplierIDConditionList`) xuáº¥t hiá»‡n **ba láº§n** â€” trong cĂ¢u danh má»¥c, cĂ¢u ná»£, vĂ 
            //   cĂ¢u phiáº¿u thu â€” mĂ  **cáº£ ba báº£ng Ä‘á»u Ä‘áº·t alias `d`**. Chá»‰ cáº§n má»™t báº£ng thiáº¿u cá»™t Ä‘Ă³ lĂ  **há»ng cáº£ cĂ¢u**.
            //   CĂ¹ng dáº¡ng vá»›i cáº£nh bĂ¡o alias dĂ¹ng chung Ä‘Ă£ ghi á»Ÿ #554.
            // đŸ”´ **HAI Báº¢N SINH ÄĂ”I DĂ™NG HAI CHIáº¾N LÆ¯á»¢C KHOĂ KHĂC NHAU**: báº£n **báº£o hiá»ƒm** viáº¿t `with(nolock)` trĂªn
            //   **má»i** báº£ng (Ä‘á»c báº©n); báº£n **nhĂ  cung cáº¥p** viáº¿t `--//[mylock]` (chuáº©n khoĂ¡ cá»§a há»‡). CĂ¹ng chá»©c nÄƒng,
            //   cĂ¹ng tĂ¡c giáº£, hai kiá»ƒu â€” nĂªn sá»‘ dÆ° hai mĂ n cĂ³ thá»ƒ "sáº¡ch" khĂ¡c nhau khi há»‡ Ä‘ang ghi.
            // â ï¸ Báº£n NCC cĂ²n thá»«a biáº¿n `int nTidSeq = 0;` (báº£n báº£o hiá»ƒm khĂ´ng cĂ³) â€” dáº¥u váº¿t chĂ©p hĂ m.
            // â ï¸ Báº£n NCC lá»c theo `d.**SupplierID**` trong khi cĂ¢u danh má»¥c chá»n `d.**SupplierCode**` â€” hai tĂªn cá»™t
            //   khĂ¡c nhau trĂªn cĂ¹ng báº£ng; MiniHTC chá»‰ mĂ´ hĂ¬nh hoĂ¡ `SupplierCode` nĂªn lá»c theo mĂ£, nĂªu cá».
            //
            // ===== đŸ”´đŸ”´ #558 Sá»¬A Láº I #555: MiniHTC **ÄĂƒ CĂ“ BA Báº¢NG RIĂNG**, khĂ´ng pháº£i má»™t báº£ng ba loáº¡i =====
            // #555 Ä‘á»c `db.CusDebits` cho **cáº£ ba** loáº¡i vĂ¬ nguá»“n dĂ¹ng chung `Ser_CusDebit`. NhÆ°ng grep route
            //   (`/api/debits/search`, `:27235` â€” cá»¥m #213/#214/#215) cho tháº¥y MiniHTC **tá»« trÆ°á»›c** Ä‘Ă£ tĂ¡ch:
            //   `CusDebits` (khĂ¡ch) Â· `InsDebits` (báº£o hiá»ƒm) Â· `SupplierDebits` (nhĂ  cung cáº¥p).
            // â‡’ Náº¿u giá»¯ nguyĂªn #555 thĂ¬ `debitType=2|3` **luĂ´n tráº£ rá»—ng** â€” dá»¯ liá»‡u náº±m á»Ÿ hai báº£ng kia.
            //   Nay Ä‘á»c **Ä‘Ăºng báº£ng theo loáº¡i**; cá»™t `DebitType` thĂªm á»Ÿ #555 váº«n giá»¯ Ä‘á»ƒ Ä‘Ă¡nh dáº¥u nguá»“n gá»‘c
            //   dá»¯ liá»‡u nháº­p tá»« há»‡ cÅ© (nÆ¡i cáº£ ba loáº¡i náº±m chung má»™t báº£ng).
            // đŸ“Œ BĂ i há»c quy trĂ¬nh: BÆ¯á»C 2 pháº£i grep **cáº£ ROUTE** (`MapGet("/api/â€¦")`), khĂ´ng chá»‰ tĂªn hĂ m nguá»“n â€”
            //   á»Ÿ Ä‘Ă¢y tĂªn hĂ m `SerCusDebitSearch` chá»‰ xuáº¥t hiá»‡n trong **chĂº thĂ­ch** nĂªn grep tĂªn trÆ°á»£t,
            //   vĂ  lá»—i lá»™ ra á»Ÿ **cáº£nh bĂ¡o route trĂ¹ng** lĂºc build chá»© khĂ´ng pháº£i lĂºc Ä‘á»c.
            object? party = null;
            var debits = new List<object>();
            var debitIds = new List<long>();
            if (type == "1")
            {
                var cus = (cusId ?? "").Trim();
                if (cus.Length == 0) return Results.BadRequest(new { error = "Loáº¡i 1 cáº§n cusId." });
                var c = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cus);
                party = c is null ? null : new { c.CusCode, c.CusName, c.Address, c.ContName };
                var rows1 = await db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == cus)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, x.DebitNo, key = x.CusId, name = x.CusName, doc = x.RONo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.DealerCode, x.CreatedAt }).ToListAsync();   // #1457 Â§12
                debits.AddRange(rows1);
                debitIds.AddRange(rows1.Select(x => x.Id));
            }
            else if (type == "2")
            {
                var ins = (insNo ?? "").Trim();
                if (ins.Length == 0) return Results.BadRequest(new { error = "Loáº¡i 2 cáº§n insNo." });
                // MiniHTC lÆ°u danh má»¥c báº£o hiá»ƒm theo InsCompanyCode (nguá»“n dĂ¹ng Ser_Insurance.InsNo).
                var i = await db.MstInsuranceCompanies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsCompanyCode == ins);
                // #574 Â§12: nguá»“n chá»n thĂªm Address/TelePhone/Email á»Ÿ báº£ng danh má»¥c báº£o hiá»ƒm.
                party = i is null ? null : new { i.InsCompanyCode, i.InsCompanyName, i.FlagActive,
                    i.Address, tel = i.Tel, i.Fax, i.Website };
                var rows2 = await db.InsDebits.Where(x => x.OrgId == t.OrgId && x.InsNo == ins)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, x.DebitNo, key = x.InsNo, name = x.InsName, doc = x.RONo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1457 Â§12
                debits.AddRange(rows2);
                debitIds.AddRange(rows2.Select(x => x.Id));
            }
            else
            {
                var sup = (supplierCode ?? "").Trim();
                if (sup.Length == 0) return Results.BadRequest(new { error = "Loáº¡i 3 cáº§n supplierCode." });
                var sp = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == sup);
                // #574 Â§12: nguá»“n chá»n thĂªm ContactName/ContactPhone á»Ÿ báº£ng danh má»¥c nhĂ  cung cáº¥p.
                party = sp is null ? null : new { sp.SupplierCode, sp.SupplierName, sp.Address, sp.Phone,
                    sp.ContactName, sp.ContactPhone };
                var rows3 = await db.SupplierDebits.Where(x => x.OrgId == t.OrgId && x.SupplierCode == sup)
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, DebitNo = (string?)null, key = x.SupplierCode, name = (string?)null, doc = x.StockInNo,
                        x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount,
                        x.DebitDate, x.Status, x.Note, x.CreatedAt }).ToListAsync();   // #1457 Â§12
                debits.AddRange(rows3);
                debitIds.AddRange(rows3.Select(x => x.Id));
            }


            // Má»—i loáº¡i ná»£ cĂ³ báº£ng phiáº¿u thu RIĂNG trong MiniHTC (nguá»“n dĂ¹ng chung Ser_Payment + PaymentType).
            List<object> payments = new();
            if (type == "1")
            {
                var pq = db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.CusDebitId));
                if (!string.IsNullOrWhiteSpace(dealerCode)) pq = pq.Where(x => x.DealerCode == dealerCode!.Trim());
                payments.AddRange((await pq.OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.CusDebitId, x.PaymentNo, x.DealerCode, x.PayPersonName,
                        x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt }).ToListAsync()).Cast<object>());   // #1457 Â§12
            }
            else if (type == "2")
            {
                payments.AddRange((await db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.InsDebitId))
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.InsDebitId, x.PaymentNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1457 Â§12
                    .ToListAsync()).Cast<object>());
            }
            else
            {
                payments.AddRange((await db.SupplierDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.SupplierDebitId))
                    .OrderByDescending(x => x.Id)
                    .Select(x => new { x.Id, debitId = x.SupplierDebitId, x.PaymentNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1457 Â§12
                    .ToListAsync()).Cast<object>());
            }

            return Results.Ok(new
            {
                debitType = type, party, partyFound = party is not null,
                debits, debitCount = debits.Count,
                payments, paymentCount = payments.Count,
                oneTableThreeDebitTypesInSource = "Ser_CusDebit chua ca no khach (1), bao hiem (2), nha cung cap (3)",
                miniHtcUsesThreeSeparateTables = "CusDebits / InsDebits / SupplierDebits â€” sua lai #555",
                // ===== #574 =====
                catalogColumnsPerType = "bao hiem: Address/TelePhone/Email; NCC: Phone/ContactName/ContactPhone",
                docTableJoinedPerType = "1,2 -> Ser_RO (ban bao hiem noi them ser_car lay PlateNo); 3 -> Ser_Inv_stockIn (StockInNo)",
                oneClauseInjectedIntoThreeSelects = "zzzzClauseWhere_str...ConditionList xuat hien o CA BA cau (danh muc, no, phieu thu) va ca ba deu dat alias d",
                // ===== #790 PARITY báº£n kho `SerInsuranceDebitDetailGet_WH` (`BizCarSv.WH.cs:4814`) =====
                insurancePairIsNotClean = "#790: cap BAO HIEM KHONG lanh nhu cap NCC (#625). Ban dai ly dung with(nolock) THO tren ca 5 bang, ban kho dung marker --//[mylock] => chay o dai ly thi LUON doc ban, chay o kho thi khong",
                insurancePaymentTableFromDifferentDb = "#790: ban dai ly doc [@strDBName_CommonCenter].[dbo].Ser_Payment (= _strConfig_DBName_Main â€” lan thu SAU sau #745/#750/#763/#768/#779), ban kho doc Ser_Payment CUC BO => so tien DA THU co the lech nhau giua man dai ly va man kho",
                insuranceCarJoinIsLeftNotInner = "#790 AM TINH: left join ser_car ... and r.CusID = car.CusID â€” cung khuon join xe theo chu xe (#752/#788) NHUNG la LEFT => khong nuot dong no, chi mat thong tin xe khi xe doi chu",
                insurancePaymentTypeConstantVerified = "#790: and PaymentType = 2 khop hang InsurancePayment = 2",
                // ===== #625 PARITY báº£n kho `SerSupplierDebitDetailGet_WH` (`BizCarSv.WH.cs:4661`) =====
                whVariantMd5Verified = "3B: ban _WH md5 2b9b2746 va ban dai ly md5 e38039b0 â€” CA HAI khop 2 may",
                fourthEvidenceOfPerGatewayCatalogSplit = "DIFF hai ban: ban dai ly doc [CommonCenter].[dbo].Ser_Payment, ban _WH doc Ser_Payment CUC BO; ngoai ra khong con khac biet nghia nao (chi khac hoa/thuong SELECT/select va khoang trang) => ca thu TU sau #619 sys_user, #621 ser_mst_Model, #624 Ser_GroupRepair",
                filterOnColumnNeverReturned = "cau DANH MUC loc bang d.SupplierID nhung danh sach cot chi tra SupplierCode/SupplierName/Address/Phone/ContactName/ContactPhone â€” KHONG tra SupplierID => client loc duoc bang mot khoa ma no KHONG BAO GIO nhin thay; hai cau con lai dung select d.* / select * nen CO tra SupplierID => ba cau, hai hop dong khac nhau",
                supplierIdColumnDoesExist = "KIEM TRA AM TINH: da nghi d.SupplierID tren bang danh muc la cot khong ton tai (cau do chi liet ke SupplierCode); truy tiep thay ser_mst_supplier sup â€¦ sup.SupplierID o BizCarSv.WH.cs => cot CO that => KHONG phai loi Invalid column name. Ghi lai de luot sau khong bao nham",
                tableNameCasingInconsistent = "cung mot bang viet ba kieu trong cung tang biz: Ser_Mst_supplier / Ser_Mst_Supplier / ser_mst_supplier â€” vo hai tren collation CI, nhung la bay khi doi chieu bang grep phan biet hoa thuong",
                debitTypeAndPaymentTypeAreLiterals = "no NCC = DebitType 3 tren Ser_CusDebit, phieu thu = PaymentType 3 tren Ser_Payment â€” hai hang literal roi rac, khong qua TConst",
                stockInLeftJoinAlive = "left join Ser_Inv_stockIn r on d.StockInID = r.StockInID â€” WHERE khong co dieu kien nao tren r (ba menh de zzzz deu dat alias d) => LEFT con song, no chua gan phieu nhap van ra (am tinh #414)",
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


        // ===== đŸ”´ #554 CHI TIáº¾T CĂ”NG Ná»¢ KHĂCH â€” BA Báº¢NG, Má»˜T Bá»˜ Lá»ŒC DĂ™NG CHUNG QUA **ALIAS** =====
        // Nguá»“n: `BizCarSv.Debit.cs:997 SerCusDebitDetailGet`. Endpoint: `GET /api/cusdebits/{cusId}/detail`.
        // Nguá»“n tráº£ **ba báº£ng** trong má»™t lá»i gá»i: `Ser_Customer` Â· `Ser_CusDebit` Â· `Ser_Payment`.
        //
        // đŸ”´ **`JOIN Ser_Car` (INNER) á» CĂ‚U KHĂCH HĂ€NG â€” HAI Háº¬U QUáº¢ CĂ™NG LĂC**:
        //     `FROM Ser_Customer d JOIN Ser_Car car ON d.CusID = car.CusID`
        //   Â· KhĂ¡ch **chÆ°a cĂ³ xe** â‡’ **khĂ´ng ra dĂ²ng nĂ o** â‡’ mĂ n cĂ´ng ná»£ **khĂ´ng hiá»‡n Ä‘Æ°á»£c tĂªn khĂ¡ch**
        //     dĂ¹ báº£ng cĂ´ng ná»£ bĂªn dÆ°á»›i váº«n cĂ³ sá»‘ (luáº­t #410).
        //   Â· KhĂ¡ch cĂ³ **nhiá»u xe** â‡’ báº£ng "khĂ¡ch hĂ ng" tráº£ **nhiá»u dĂ²ng cho má»™t khĂ¡ch** (má»—i xe má»™t dĂ²ng)
        //     â‡’ hĂ¬nh dáº¡ng káº¿t quáº£ **khĂ´ng pháº£i má»™t-khĂ¡ch-má»™t-dĂ²ng** nhÆ° tĂªn báº£ng gá»£i Ă½ (Â§12: "má»™t báº£n ghi lĂ  gĂ¬?").
        //   Port: láº¥y khĂ¡ch **má»™t dĂ²ng**, kĂ¨m **danh sĂ¡ch biá»ƒn sá»‘**, vĂ  Ä‘áº¿m `plateCount`.
        // đŸ”´ **Má»˜T Cáº¶P Má»†NH Äá»€ Lá»ŒC DĂ™NG Láº I CHO Cáº¢ BA CĂ‚U QUA ALIAS `d`**:
        //   `BuildClause("and", "**d**.DealerCode", â€¦)` Â· `BuildClause("and", "**d**.CusID", â€¦)` â€” mĂ  `d` láº§n lÆ°á»£t lĂ 
        //   `Ser_Customer` Â· `Ser_CusDebit` Â· `Ser_Payment`. Tiáº¿t kiá»‡m nhÆ°ng **giĂ²n**: Ä‘á»•i alias á»Ÿ **má»™t** cĂ¢u lĂ 
        //   má»‡nh Ä‘á» bĂ¡m sang báº£ng khĂ¡c hoáº·c **SQL ná»•** (Ä‘Ăºng lá»›p lá»—i alias cá»§a #537).
        // â ï¸ **CĂ¢u thá»© nháº¥t KHĂ”NG cĂ³ dáº¥u `;`** káº¿t thĂºc (hai cĂ¢u sau Ä‘á»u cĂ³) â€” há»£p lá»‡ vá»›i SQL Server nĂªn chá»‰ lĂ 
        //   báº¥t nháº¥t vá» hĂ¬nh thá»©c; ghi láº¡i Ä‘á»ƒ lÆ°á»£t sau khá»i tÆ°á»Ÿng thiáº¿u cĂ¢u.
        // â ï¸ Háº°NG literal: `DebitType = '1'` (cĂ´ng ná»£ **khĂ¡ch hĂ ng**) vĂ  `PaymentType = '1'` (thu **cá»§a khĂ¡ch**)
        //   â€” hai báº£ng dĂ¹ng **hai tĂªn cá»™t khĂ¡c nhau** cho cĂ¹ng Ă½ "loáº¡i 1".
        // â ï¸ **Pháº¡m vi dá»¯ liá»‡u khĂ¡c nhau**: `Ser_Payment` náº±m á»Ÿ `[@strDBName_CommonCenter].[dbo]` (**dĂ¹ng chung**
        //   toĂ n há»‡) cĂ²n `Ser_Customer`/`Ser_CusDebit` á»Ÿ **DB hiá»‡n hĂ nh** â€” cĂ¹ng lá»›p phĂ¡t hiá»‡n vá»›i #541.
        // âª Hai `left join` á»Ÿ cĂ¢u cĂ´ng ná»£ (`Ser_RO`, `ser_car`) **cĂ²n sá»‘ng**: khĂ´ng Ä‘iá»u kiá»‡n WHERE nĂ o trĂªn chĂºng
        //   â‡’ cĂ´ng ná»£ **khĂ´ng gáº¯n lá»‡nh sá»­a chá»¯a** váº«n ra dĂ²ng, chá»‰ trá»‘ng `RONo`/`PlateNo` (kiá»ƒm tra Ă¢m tĂ­nh).
        // ===== đŸ”´đŸ”´ #561 API TVO: KHĂCH ÄĂƒ LĂ€M Dá»CH Vá»¤ (Má»œI KHáº¢O SĂT) â€” **Bá»N Lá»–I SQL á» NGUá»’N** =====
        // Nguá»“n: `BizCarSv.TVO.cs:159-425 HTCMobileTVO_GetCustomersUsedService` (má»™t hĂ m, khĂ´ng sinh Ä‘Ă´i).
        // Chuá»—i ba báº£ng táº¡m `_Draft_01` â†’ `_Draft` (Ä‘Ă¡nh `identity`) â†’ `_Filter` (cáº¯t trang), rá»“i cĂ¢u tráº£ vá».
        // TiĂªu chĂ­ nghiá»‡p vá»¥ (chĂ©p tá»« chĂº thĂ­ch nguá»“n): lĂ m dá»‹ch vá»¥ táº¡i Ä‘áº¡i lĂ½ + cĂ³ bĂ¡o giĂ¡ Â· loáº¡i viá»‡c BDD/SCC/SCD/SCS
        //   Â· Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n lĂ  khĂ¡ch Â· phĂ¡t sinh phĂ­ > 0 Â· tráº¡ng thĂ¡i bĂ¡o giĂ¡ `FNS` (Ä‘Ă£ giao xe).
        //
        // đŸ”´đŸ”´ **Lá»–I 1 â€” `left join` VIáº¾T SAI ÄIá»€U KIá»†N, THĂ€NH TĂCH Äá»€-CĂC**:
        //     `left join TVO_Ser_RO_RollbackStatus tvo_ro on **t.ROID = ro.ROID**`
        //   Äiá»u kiá»‡n **khĂ´ng há» nháº¯c alias `tvo_ro`** â€” nĂ³ so hai báº£ng **khĂ¡c** (vĂ  luĂ´n Ä‘Ăºng, vĂ¬ `ro` Ä‘Ă£ ná»‘i theo
        //   `t.ROID`) â‡’ má»—i dĂ²ng káº¿t quáº£ **nhĂ¢n vá»›i TOĂ€N Bá»˜ sá»‘ dĂ²ng** cá»§a `TVO_Ser_RO_RollbackStatus`.
        //   CĂ¢u tráº£ vá» **khĂ´ng cĂ³ `distinct`** â‡’ **ná»Ÿ dĂ²ng tháº­t**. MĂ  khĂ´ng cá»™t nĂ o cá»§a `tvo_ro` Ä‘Æ°á»£c chá»n
        //   â‡’ phĂ©p ná»‘i vá»«a **thá»«a** vá»«a **phĂ¡ káº¿t quáº£**. ChĂ­nh lĂ  cĂ¢u há»i thá»© ba cá»§a luáº­t #414.
        // đŸ”´ **Lá»–I 2 â€” `left join` bá»‹ Ä‘iá»u kiá»‡n `where` biáº¿n thĂ nh `inner`**: `rosi` (`Ser_ROServiceItems`) ná»‘i
        //   `left` nhÆ°ng `where` cĂ³ `and rosi.ROType in (...)` **vĂ ** `and rosi.ExpenseType in (...)` â‡’ RO nĂ o
        //   **chá»‰ cĂ³ phá»¥ tĂ¹ng** (khĂ´ng cĂ³ dĂ²ng cĂ´ng) **rÆ¡i háº¿t**, dĂ¹ khá»‘i `or` phĂ­a trĂªn cĂ³ nhĂ¡nh tĂ­nh riĂªng `ropi`.
        //   â ï¸ ChĂº thĂ­ch *"-- Äá»‘i tÆ°á»£ng thanh toĂ¡n: KhĂ¡ch hĂ ng"* Ä‘áº·t **trĂªn** dĂ²ng `rosi.ExpenseType` nhÆ°ng thá»±c ra
        //     náº±m **giá»¯a** hai Ä‘iá»u kiá»‡n khĂ¡c â€” chĂº thĂ­ch vĂ  Ä‘iá»u kiá»‡n **lá»‡ch nhau**.
        // đŸ”´ **Lá»–I 3 â€” `Convert(nvarchar, â€¦, N)` Cáº®T Cá»¤T CHUá»–I á» 30 KĂ Tá»°**: trong SQL Server, tham sá»‘ thá»© ba cá»§a
        //   `CONVERT` lĂ  **style**, **khĂ´ng pháº£i Ä‘á»™ dĂ i**; `nvarchar` **khĂ´ng ghi Ä‘á»™ dĂ i** â‡’ máº·c Ä‘á»‹nh **30**.
        //   â‡’ `Convert(nvarchar, ro.CusAddress, **200**) CustomerAddress` **váº«n chá»‰ tráº£ 30 kĂ½ tá»±** â€” con sá»‘ 200
        //     trĂ´ng nhÆ° "cho rá»™ng hÆ¡n" nhÆ°ng **khĂ´ng cĂ³ tĂ¡c dá»¥ng gĂ¬**. TĂªn khĂ¡ch, Ä‘á»‹a chá»‰ dĂ i **bá»‹ cáº¯t cĂ¢m**.
        //   â ï¸ RiĂªng `Left(Convert(nvarchar, ro.ActualDeliveryDate, 120), 19)` thĂ¬ **Ä‘Ăºng**: vá»›i ngĂ y, 120 **lĂ **
        //     mĂ£ style tháº­t (`yyyy-mm-dd hh:mi:ss`) â€” cĂ¹ng má»™t cĂ¡ch viáº¿t, chá»— Ä‘Ăºng chá»— sai.
        // đŸ”´ **Lá»–I 4 â€” `<= @strToDate` máº¥t ngĂ y cuá»‘i** (#415): `ro.LogLUDateTime <= @strToDate`; náº¿u client gá»­i
        //   `00:00:00` thĂ¬ **cáº£ ngĂ y cuá»‘i biáº¿n máº¥t**. Port dĂ¹ng **< ngĂ y-káº¿-tiáº¿p** vĂ  nĂªu cá».
        // â ï¸ PhĂ¢n trang: `nFilterRecordEnd = 0 + Convert.ToInt64(strCount) - 1` â‡’ `strCount` **rá»—ng thĂ¬ nĂ©m lá»—i**,
        //   `"0"` thĂ¬ `end = -1` â‡’ **rá»—ng**; vĂ  luĂ´n báº¯t Ä‘áº§u tá»« **0**, **khĂ´ng cĂ³ tham sá»‘ trang**.
        // âª Kiá»ƒm tra Ă¢m tĂ­nh: `union all` vá»›i `TVO_Ser_RO_RollbackStatus` (Ä‘Æ¡n hĂ ng bá»‹ thu há»“i tráº¡ng thĂ¡i) lĂ  **cá»‘ Ă½**
        //   â€” `AutoId = 0` â‡’ `IsDeleted='0'`; khĂ¡c 0 â‡’ `IsDeleted='1'` + `DeletionTime`. ÄĂ¢y lĂ  cÆ¡ cháº¿ bĂ¡o **xoĂ¡**
        //   cho phĂ­a TVO, **khĂ´ng** pháº£i rĂ¡c. MiniHTC chÆ°a cĂ³ báº£ng thu há»“i â‡’ má»i dĂ²ng `isDeleted="0"`, nĂªu cá».
        app.MapGet("/api/tvo/customers-used-service", async (AppDbContext db, ITenantContext t,
            string? fromDate, string? toDate, int? count) =>
        {
            if (!DateTime.TryParse(fromDate, out var f) || !DateTime.TryParse(toDate, out var to))
                return Results.BadRequest(new { error = "fromDate/toDate khĂ´ng há»£p lá»‡." });
            var n = count ?? 0;
            if (n <= 0)
                return Results.BadRequest(new { error = "count pháº£i > 0 (nguá»“n: count=0 â‡’ end=-1 â‡’ rá»—ng cĂ¢m)." });
            var toEx = to.Date == to ? to.AddDays(1) : to;   // #415 â€” nguá»“n dĂ¹ng <=, máº¥t ngĂ y cuá»‘i

            var ROTYPES = new[] { "BDD", "SCC", "SCD", "SCS" };
            var EXPENSES = new[] { "ROREPAIR", "ROINSURANCE" };

            // BÆ°á»›c 1: RO Ä‘á»§ Ä‘iá»u kiá»‡n. Nguá»“n lá»c rosi.ROType + rosi.ExpenseType trong WHERE trĂªn báº£ng left join
            //   â‡’ hoĂ¡ inner. Port GIá»® Ä‘Ăºng pháº¡m vi Ä‘Ă³ (RO pháº£i cĂ³ dĂ²ng cĂ´ng há»£p lá»‡) nhÆ°ng Äáº¾M sá»‘ RO bá»‹ loáº¡i.
            var baseQ = db.RepairOrders.Where(r => r.OrgId == t.OrgId
                && r.Status == "Finished" && (r.IsReRepair == null || r.IsReRepair == "0")
                && r.LogLUDateTime != null && r.LogLUDateTime >= f && r.LogLUDateTime < toEx);

            var withSer = await (from r in baseQ
                                 join si in db.RoServiceItems.Where(x => x.OrgId == t.OrgId) on r.Id equals si.RoId
                                 where si.ROType != null && ROTYPES.Contains(si.ROType)
                                       && si.ExpenseType != null && EXPENSES.Contains(si.ExpenseType)
                                       && (si.Price * si.Factor) * (si.Vat / 100m + 1m) - (si.InsurancePrice ?? 0m) > 0m
                                 select r.Id).Distinct().ToListAsync();

            // Sá»‘ RO chá»‰ cĂ³ phá»¥ tĂ¹ng (Ä‘á»§ phĂ­) mĂ  nguá»“n LĂ€M RÆ I vĂ¬ left join hoĂ¡ inner.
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
                                  customerAddress = r.CusAddress,          // KHĂ”NG cáº¯t 30 kĂ½ tá»± nhÆ° nguá»“n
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
                sourceCartesianJoinOnRollbackTable = "left join TVO_Ser_RO_RollbackStatus tvo_ro ON t.ROID = ro.ROID â€” dieu kien KHONG nhac tvo_ro => no dong, va khong cot nao cua no duoc chon",
                sourceLeftJoinTurnedInnerByWhere = "rosi.ROType/ExpenseType nam trong WHERE tren bang left join",
                droppedByThatBug_partOnlyRoCount = partOnly,
                sourceTruncatesStringsAt30 = "Convert(nvarchar, x, N): N la STYLE khong phai do dai; nvarchar khong ghi do dai => mac dinh 30 ky tu",
                sourceCusAddressDeclared200ButGets30 = true,
                dateUpperBoundFixed = "nguon <= @strToDate (mat ngay cuoi); port dung < ngay ke tiep",
                pagingAlwaysFromZero = "nguon: nFilterRecordStart = 0 co dinh, khong co tham so trang",
                rollbackRowsNotModelled = "TVO_Ser_RO_RollbackStatus chua co trong MiniHTC => moi dong isDeleted=0",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #560 Báº¢N `_WH` Cá»¦A CHI TIáº¾T CĂ”NG Ná»¢ â€” **BA NGUá»’N Dá»® LIá»†U TUá»² HĂ€M** =====
        // Nguá»“n: `BizCarSv.Debit.cs:1155 SerCusDebitDetailGet_WH` â€” sinh Ä‘Ă´i cá»§a `:997` (Ä‘Ă£ port #554).
        // đŸ“ **DIFF hai báº£n** (luáº­t #414) â€” khĂ¡c Ä‘Ăºng **hai** chá»—, vĂ  cáº£ hai Ä‘á»u vá» **NGUá»’N Dá»® LIá»†U**:
        //   1) Báº£n chĂ­nh Ä‘á»c báº±ng `_dbDealer.ExecQuery(...)`; báº£n `_WH` Ä‘á»c báº±ng `_dbWH.ExecQuery(...)`.
        //   2) Báº£n chĂ­nh láº¥y phiáº¿u thu tá»« `[@strDBName_CommonCenter].[dbo].**Ser_Payment**` (**cross-DB**);
        //      báº£n `_WH` láº¥y `Ser_Payment` **táº¡i chá»—** (khĂ´ng tiá»n tá»‘) â‡’ Ä‘á»c báº£ng thu **cá»§a DB kho**.
        //   â‡’ **CĂ¹ng má»™t cĂ¢u há»i nghiá»‡p vá»¥ ("khĂ¡ch nĂ y ná»£ bao nhiĂªu?"), ba nguá»“n dá»¯ liá»‡u khĂ¡c nhau**:
        //     ná»£ á»Ÿ **DB Ä‘áº¡i lĂ½** hoáº·c **DB kho**; thu á»Ÿ **CommonCenter** hoáº·c **DB kho**.
        //     Hai mĂ n cĂ³ thá»ƒ cho **hai con sá»‘ khĂ¡c nhau** mĂ  khĂ´ng mĂ n nĂ o sai theo Ä‘á»‹nh nghÄ©a cá»§a nĂ³.
        // â ï¸ CĂ¢u SQL cĂ²n láº¡i **giá»‘ng há»‡t** â€” ká»ƒ cáº£ `JOIN Ser_Car` (INNER) lĂ m rÆ¡i khĂ¡ch chÆ°a cĂ³ xe (#554)
        //   vĂ  cáº·p má»‡nh Ä‘á» lá»c dĂ¹ng chung alias `d`. Sai sĂ³t cá»§a báº£n chĂ­nh **Ä‘Æ°á»£c sao y** sang báº£n kho.
        // đŸ“Œ MiniHTC **má»™t DB** â‡’ khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c sá»± lá»‡ch; thĂªm tham sá»‘ `scope=main|wh` Ä‘á»ƒ **Ä‘Ă¡nh dáº¥u**
        //   ngÆ°á»i gá»i Ä‘ang há»i theo pháº¡m vi nĂ o, vĂ  tráº£ cá» nĂªu rĂµ nguá»“n dá»¯ liá»‡u cá»§a tá»«ng báº£n.
        app.MapGet("/api/cusdebits/{cusId}/detail", async (string cusId, AppDbContext db, ITenantContext t,
            string? dealerCode, string? scope) =>
        {
            const string kDebitTypeCustomer = "1";     // DebitType = '1'
            const string kPaymentTypeCustomer = "1";   // PaymentType = '1'
            var cus = (cusId ?? "").Trim();
            if (cus.Length == 0) return Results.BadRequest(new { error = "Cáº§n cusId." });

            // Báº£ng 1 â€” khĂ¡ch hĂ ng. Nguá»“n INNER JOIN xe â‡’ á»Ÿ Ä‘Ă¢y láº¥y Má»˜T dĂ²ng + danh sĂ¡ch biá»ƒn sá»‘.
            var customer = await db.ServiceCustomers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CusCode == cus);
            var plates = await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.CusID == cus)
                .Select(x => x.PlateNo).ToListAsync();

            // Báº£ng 2 â€” cĂ´ng ná»£ khĂ¡ch (DebitType = 1).
            var debitQuery = db.CusDebits.Where(x => x.OrgId == t.OrgId && x.CusId == cus);
            var debits = await debitQuery.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.DebitNo, x.CusId, x.CusName, x.RONo, x.DebitAmount, x.PaidAmount,
                    balance = x.DebitAmount - x.PaidAmount, x.DebitDate, x.Status, x.Note, x.DealerCode, x.CreatedAt })   // #1456 Â§12
                .ToListAsync();
            var debitIds = debits.Select(x => x.Id).ToList();

            // Báº£ng 3 â€” phiáº¿u thu cá»§a khĂ¡ch (PaymentType = 1).
            var payQuery = db.CusDebitPayments.Where(x => x.OrgId == t.OrgId && debitIds.Contains(x.CusDebitId));
            if (!string.IsNullOrWhiteSpace(dealerCode)) payQuery = payQuery.Where(x => x.DealerCode == dealerCode!.Trim());
            var payments = await payQuery.OrderByDescending(x => x.Id)
                .Select(x => new { x.Id, x.CusDebitId, x.PaymentNo, x.DealerCode, x.PayPersonName,
                    x.PayPersonIDCardNo, x.PaymentAmount, x.PayDate, x.Note, x.CreatedAt })   // #1456 Â§12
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
                // Nguá»“n INNER JOIN xe â‡’ khĂ¡ch chÆ°a cĂ³ xe thĂ¬ Báº¢NG KHĂCH Rá»–NG dĂ¹ cĂ´ng ná»£ váº«n cĂ³.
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
                whVariantCopiesSameInnerJoinFlaw = "JOIN Ser_Car (INNER) va alias dung chung â€” sao y ban chinh",
                filterAliasSharedAcrossThreeTables = "d.DealerCode / d.CusID â€” alias d lan luot la Ser_Customer, Ser_CusDebit, Ser_Payment",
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
            // #1684 Â§12 FrmCusDebitSearch/FrmInsDebitSearch/FrmSupplierDebitSearch chkIsDebit (mac dinh Checked):
            // nguon `strIsDebit.Equals(TConst.Flag.Active)` => loc "db.Deb > 0" (BizCarSv.Debit.cs:1923-1928);
            // khong tick => khong loc (ca da tat toan). Deb = DebitAmount - PaidAmount.
            if (isDebit == true) query = query.Where(x => x.DebitAmount - x.PaidAmount > 0);
            var items = await query.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.DebitNo, x.DealerCode, x.CusId, x.CusName, x.RONo, x.DebitAmount, x.PaidAmount, balance = x.DebitAmount - x.PaidAmount, x.Status, x.Note,
                debitDate = x.DebitDate.HasValue ? x.DebitDate.Value.ToString("yyyy-MM-dd") : "", x.CreatedAt   // #1409 Â§12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalDebit = items.Sum(i => i.DebitAmount), totalPaid = items.Sum(i => i.PaidAmount), totalBalance = items.Sum(i => i.balance), items });
        }).RequireAuthorization();


        // Táº¡o cĂ´ng ná»£ (theo RO/khĂ¡ch). DebitAmount > 0.
        // ===== đŸ”´ #557 XOĂ CĂ”NG Ná»¢ â€” **GUARD Äá»ŒC Má»˜T DB, THAO TĂC BA DB** =====
        // Nguá»“n: `BizCarSv.Debit.cs:850 SerCusDebitDelete`. Endpoint: `POST /api/cusdebits/{id}/delete`.
        //
        // đŸ”´đŸ”´ **GUARD KIá»‚M TRĂN `_dbDealer` NHÆ¯NG XOĂ á» Cáº¢ BA DB**:
        //     `this.CheckExistCusDebit(**_dbDealer**, â€¦)`
        //     rá»“i `_dbMain.ExecQuery(delete â€¦)` Â· `_dbWH.ExecQuery(â€¦)` Â· `_dbDealer.ExecQuery(â€¦)` (náº¿u cáº§n).
        //   â‡’ Náº¿u DB **Ä‘áº¡i lĂ½** chÆ°a cĂ³ báº£n ghi (mĂ  Main/WH thĂ¬ cĂ³ â€” chuyá»‡n thÆ°á»ng gáº·p khi ba DB lá»‡ch nhau),
        //     hĂ m **bĂ¡o "khĂ´ng tá»“n táº¡i"** vĂ  **khĂ´ng xoĂ¡ Ä‘Æ°á»£c gĂ¬**, dĂ¹ dá»¯ liá»‡u váº«n náº±m á»Ÿ Main.
        //   â‡’ NgÆ°á»£c láº¡i, náº¿u chá»‰ Dealer cĂ³ thĂ¬ guard qua vĂ  ba lá»‡nh xoĂ¡ váº«n cháº¡y (hai lá»‡nh Ä‘áº§u xoĂ¡ 0 dĂ²ng).
        //   **Guard vĂ  thao tĂ¡c khĂ´ng cĂ¹ng pháº¡m vi** â€” lá»›p lá»—i má»›i, khĂ¡c há» #530 (guard sai toĂ¡n tá»­).
        // đŸ”´ **KHĂ”NG kiá»ƒm phiáº¿u thu trÆ°á»›c khi xoĂ¡**: cĂ´ng ná»£ Ä‘Ă£ cĂ³ `Ser_Payment` váº«n bá»‹ xoĂ¡ â‡’ **phiáº¿u thu má»“ cĂ´i**
        //   (cĂ¹ng lá»›p #541/#549). Port **Ä‘áº¿m vĂ  cháº·n** (lá»‡ch cá»‘ Ă½, cĂ³ cá») vĂ¬ tiá»n Ä‘Ă£ thu lĂ  dá»¯ liá»‡u káº¿ toĂ¡n.
        // âª **Äá»‘i chá»©ng lĂ nh thá»© hai vá» tham sá»‘ hoĂ¡** (sau #549): cĂ¢u xoĂ¡ dĂ¹ng `@CusDebitID` + `@DealerCode`,
        //   `ExecQuery` cĂ³ truyá»n tham sá»‘ â‡’ **khĂ´ng** bake (khĂ¡c #536/#538/#540).
        // â ï¸ Äiá»u kiá»‡n xoĂ¡ lĂ  **Cáº¶P** `(CusDebitID, DealerCode)` â€” khĂ´ng pháº£i riĂªng khoĂ¡ chĂ­nh â‡’ gá»i Ä‘Ăºng ID mĂ 
        //   sai `DealerCode` thĂ¬ **xoĂ¡ 0 dĂ²ng vĂ  KHĂ”NG bĂ¡o lá»—i** (nguá»“n khĂ´ng kiá»ƒm sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng).
        app.MapPost("/api/cusdebits/{id:long}/delete", async (long id, AppDbContext db, ITenantContext t,
            string? dealerCode, bool? force) =>
        {
            // CheckExistCusDebit â€” nguá»“n Ä‘á»c trĂªn _dbDealer; MiniHTC má»™t DB nĂªn khĂ´ng tĂ¡i hiá»‡n Ä‘Æ°á»£c sá»± lá»‡ch.
            var r = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { error = "CheckExistCusDebit: khĂ´ng tĂ¬m tháº¥y cĂ´ng ná»£.", id });

            // Nguá»“n xoĂ¡ theo Cáº¶P (ID, DealerCode) â€” sai DealerCode lĂ  xoĂ¡ 0 dĂ²ng, im láº·ng.
            var dealerMismatch = !string.IsNullOrWhiteSpace(dealerCode) && r.DealerCode != dealerCode!.Trim();
            if (dealerMismatch)
                return Results.BadRequest(new
                {
                    error = "DealerCode khĂ´ng khá»›p â€” nguá»“n sáº½ xoĂ¡ 0 dĂ²ng mĂ  KHĂ”NG bĂ¡o lá»—i.",
                    requested = dealerCode, actual = r.DealerCode,
                    sourceDeletesZeroRowsSilently = true,
                });

            // Lá»†CH Cá» Ă: nguá»“n KHĂ”NG kiá»ƒm phiáº¿u thu â‡’ má»“ cĂ´i. á» Ä‘Ă¢y cháº·n, trá»« khi force = true.
            var payCount = await db.CusDebitPayments.CountAsync(x => x.OrgId == t.OrgId && x.CusDebitId == id);
            if (payCount > 0 && force != true)
                return Results.BadRequest(new
                {
                    error = "CĂ´ng ná»£ Ä‘Ă£ cĂ³ phiáº¿u thu â€” xoĂ¡ sáº½ lĂ m phiáº¿u thu má»“ cĂ´i.",
                    paymentCount = payCount,
                    sourceHasNoPaymentGuard = true,
                    hint = "Gá»i láº¡i vá»›i force=true náº¿u thá»±c sá»± muá»‘n xoĂ¡ Ä‘Ăºng nhÆ° nguá»“n.",
                });

            var removedPayments = 0;
            if (payCount > 0 && force == true)
            {
                // Nguá»“n KHĂ”NG xoĂ¡ phiáº¿u thu; á»Ÿ Ä‘Ă¢y cÅ©ng KHĂ”NG xoĂ¡ â€” chá»‰ nĂªu rĂµ chĂºng thĂ nh má»“ cĂ´i.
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


        // ===== đŸ”´ #556 Táº O / Sá»¬A CĂ”NG Ná»¢ â€” **CREATE Báº®T BUá»˜C BA TRÆ¯á»œNG, UPDATE CHO XOĂ TRáº®NG CHĂNG** =====
        // Nguá»“n: `BizCarSv.Debit.cs:432 SerCusDebitCreate` Â· `:645 SerCusDebitUpdate`.
        // Endpoint: `POST /api/cusdebits` (vĂ¡ guard) + `POST /api/cusdebits/{id}/update` (má»›i).
        //
        // đŸ“ **DIFF Cáº¶P CREATE/UPDATE** (luáº­t #404) â€” khĂ¡c nhau á»Ÿ **guard** vĂ  á»Ÿ **nghÄ©a cá»§a rá»—ng**:
        //   Â· `Create`: `checkCusDebitFieldEmpty(strDealerCode, strDebitAmount, strDebitDate)` â‡’ **ba trÆ°á»ng
        //     Báº®T BUá»˜C**. KhuĂ´n ghi: `if (!IsEmpty) gĂ¡n` (rá»—ng â‡’ **bá» qua**, cá»™t giá»¯ máº·c Ä‘á»‹nh).
        //   Â· `Update`: **CHá»ˆ** `CheckExistCusDebit(ID)` â€” **KHĂ”NG cĂ³ `checkCusDebitFieldEmpty`**!
        //     KhuĂ´n ghi: `if (!IsEmpty) gĂ¡n **else DBNull**` (rá»—ng â‡’ **XOĂ**).
        //   đŸ”´ â‡’ **Ba trÆ°á»ng mĂ  Create báº¯t buá»™c thĂ¬ Update cho phĂ©p xoĂ¡ tráº¯ng**: gá»­i `DebitDate` rá»—ng khi sá»­a lĂ 
        //     cĂ´ng ná»£ **máº¥t ngĂ y**; `Note` cÅ©ng váº­y. Lá»— há»•ng náº±m á»Ÿ **guard thiáº¿u**, khĂ´ng á»Ÿ cĂ¢u ghi.
        //     Port: **kiá»ƒm cáº£ hai váº¿** (lá»‡ch cá»‘ Ă½, an toĂ n hÆ¡n) vĂ  nĂªu cá» `sourceUpdateSkipsFieldEmptyGuard`.
        // â ï¸ `DebitDate` á»Ÿ nhĂ¡nh sá»­a cĂ²n bá»‹ chuáº©n hoĂ¡ `Convert.ToDateTime(x).ToString("yyyy-MM-dd **HH:mm**")`
        //   â‡’ **máº¥t giĂ¢y**, vĂ  **chá»‰ á»Ÿ nhĂ¡nh sá»­a** â€” táº¡o má»›i ghi tháº³ng chuá»—i ngÆ°á»i dĂ¹ng gá»­i.
        //   â‡’ CĂ¹ng má»™t cá»™t, hai Ä‘á»™ chĂ­nh xĂ¡c tuá»³ Ä‘Æ°á»ng ghi.
        // â ï¸ `DebitAmount` / `Note` á»Ÿ nhĂ¡nh **táº¡o** gĂ¡n **tháº³ng, khĂ´ng guard rá»—ng** (chá»‰ cĂ³ guard tá»•ng á»Ÿ
        //   `checkCusDebitFieldEmpty`) â€” nĂªn sá»‘ tiá»n rá»—ng bá»‹ cháº·n á»Ÿ guard chá»© khĂ´ng á»Ÿ cĂ¢u gĂ¡n.
        // â ï¸ Cá»™t `SupplierID` (khĂ´ng pháº£i `SupplierCode`) má»›i lĂ  tĂªn cá»™t tháº­t trĂªn `Ser_CusDebit` á»Ÿ hĂ m ghi â€”
        //   trong khi cĂ¢u Äá»ŒC cá»§a #555 select `d.SupplierCode`. **Hai tĂªn cho má»™t khĂ¡i niá»‡m**; MiniHTC dĂ¹ng
        //   `SupplierCode` (theo cĂ¢u Ä‘á»c) vĂ  nĂªu cá».
        app.MapPost("/api/cusdebits", async (CusDebitDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // checkCusDebitFieldEmpty(DealerCode, DebitAmount, DebitDate) â€” BA trÆ°á»ng báº¯t buá»™c cá»§a nguá»“n.
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { error = "checkCusDebitFieldEmpty: thiáº¿u DealerCode." });
            if (dto.DebitAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n cĂ´ng ná»£ pháº£i lá»›n hÆ¡n 0." });
            if (dto.DebitDate is null)
                return Results.BadRequest(new { error = "checkCusDebitFieldEmpty: thiáº¿u DebitDate." });

            var type = string.IsNullOrWhiteSpace(dto.DebitType) ? "1" : dto.DebitType!.Trim();
            if (type is not ("1" or "2" or "3"))
                return Results.BadRequest(new { error = "DebitType chá»‰ nháº­n 1 (khĂ¡ch), 2 (báº£o hiá»ƒm), 3 (nhĂ  cung cáº¥p)." });

            var no = "CD" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new CusDebit
            {
                OrgId = t.OrgId, DebitNo = no, DebitType = type, DealerCode = dto.DealerCode!.Trim(),   // #557 Â§12
                CusId = dto.CusId, CusName = dto.CusName, RONo = dto.RONo,
                // Rá»—ng â‡’ Bá» QUA (Ä‘Ăºng khuĂ´n `if (!IsEmpty)` cá»§a nhĂ¡nh Táº O).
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


        // ===== đŸ”´đŸ”´ #575 Äá»I CHIáº¾U Láº I `SerCusDebitCreate` (`:432`) / `SerCusDebitUpdate` (`:645`) â€” BA PHĂT HIá»†N Má»I =====
        // (VĂ²ng parity: endpoint Ä‘Ă£ cĂ³ tá»« #557; dÆ°á»›i Ä‘Ă¢y lĂ  nhá»¯ng gĂ¬ DIFF hai hĂ m lá»™ ra mĂ  lÆ°á»£t trÆ°á»›c chÆ°a ghi.)
        //
        // đŸ”´đŸ”´ **NHĂNH Sá»¬A XOĂ TRáº®NG Cáº¢ `DebitType`** â€” trĂ­ch nguyĂªn vÄƒn:
        //     `if (!StringUtils.IsEmpty(strDebitType)) { dt_CusDebit.Rows[0]["DebitType"] = strDebitType; }`
        //     `else dt_CusDebit.Rows[0]["DebitType"] = **DBNull.Value**;`
        //   vĂ  `alColumnEffective.Add("DebitType")` **vĂ´ Ä‘iá»u kiá»‡n** â‡’ cá»™t **luĂ´n Ä‘Æ°á»£c ghi**.
        //   â‡’ Client sá»­a má»™t cĂ´ng ná»£ mĂ  **quĂªn gá»­i loáº¡i** â‡’ báº£n ghi **máº¥t `DebitType`**. GhĂ©p vá»›i hai káº¿t luáº­n trÆ°á»›c:
        //     Â· `SerCusDebitSearch` (#568) lá»c **`d.DebitType = @DebitType`** trong **cáº£ ba** nhĂ¡nh;
        //     Â· `SerPaymentGet` (#572) lá»c `p.PaymentType in ('1','2')`;
        //   â‡’ CĂ´ng ná»£ máº¥t loáº¡i **biáº¿n máº¥t khá»i Má»ŒI mĂ n tra cá»©u** â€” khĂ´ng xoĂ¡, khĂ´ng log, chá»‰ lĂ  **khĂ´ng tĂ¬m tháº¥y ná»¯a**.
        //     ÄĂ¢y lĂ  vĂ­ dá»¥ rĂµ nháº¥t vá» **há»‡ quáº£ chuá»—i**: má»™t lá»—i ghi cá»™ng má»™t bá»™ lá»c Ä‘á»c = dá»¯ liá»‡u bá»‘c hÆ¡i khá»i giao diá»‡n.
        //   đŸ“Œ MiniHTC **cá»‘ Ă½ lá»‡ch**: rá»—ng thĂ¬ **giá»¯ nguyĂªn** loáº¡i cÅ© (`if (!IsNullOrWhiteSpace(dto.DebitType))`).
        // đŸ”´ **NHĂNH Sá»¬A Äá»ŒC Báº¢N GHI Tá»ª `_dbDealer` Rá»’I GHI Cáº¢ BA DB** â€” `CheckExistCusDebit(**_dbDealer**, â€¦)` rá»“i
        //   `_dbMain.SaveData` / `_dbWH.SaveData` / `_dbDealer.SaveData`. **Y Há»†T `UpdateInsDebit` (#573)** â‡’ khĂ´ng
        //   pháº£i cĂ¡ biá»‡t mĂ  lĂ  **khuĂ´n cá»§a cáº£ cá»¥m cĂ´ng ná»£**: nguá»“n sá»± tháº­t khi Sá»¬A lĂ  **DB Ä‘áº¡i lĂ½**, ká»ƒ cáº£ khi lá»‡nh
        //   cháº¡y á»Ÿ trung tĂ¢m. Báº¥t ká»³ lá»‡ch nĂ o giá»¯a ba DB Ä‘á»u Ä‘Æ°á»£c "san pháº³ng theo phĂ­a Ä‘áº¡i lĂ½" á»Ÿ láº§n sá»­a káº¿ tiáº¿p.
        // đŸ”´ **NHĂNH Táº O GHI KHO Báº°NG CĂCH Dá»°NG Láº I Báº¢N GHI VĂ€ CHĂ‰P KHOĂ**:
        //     `string strSqlGet_CusDebitID = "select @@Identity CusDebitID";`
        //     `Int32 i_CusDebitID = Convert.ToInt32(_dbMain.ExecQuery(...).Tables[0].Rows[0][0]);`
        //     `dt_CusDebit_WH.Rows[0]["CusDebitID"] = i_CusDebitID; //pK`
        //   â‡’ KhoĂ¡ **Ä‘Æ°á»£c CHĂ‰P** sang kho chá»© khĂ´ng sinh láº¡i â€” Ä‘Ăºng nguyĂªn táº¯c, nhÆ°ng `@@IDENTITY` **khĂ´ng giá»›i háº¡n
        //     pháº¡m vi** (trigger á»Ÿ báº£ng khĂ¡c tráº£ nháº§m khoĂ¡) vĂ  `Int32` trĂªn khoĂ¡ **bigint**. CĂ¹ng lá»—i vá»›i #570.
        //   â ï¸ NhĂ¡nh **táº¡o** chĂ©p tay **tá»«ng cá»™t** sang `dt_CusDebit_WH`; nhĂ¡nh **sá»­a** thĂ¬ dĂ¹ng láº¡i **cĂ¹ng má»™t**
        //     `DataTable` cho cáº£ ba DB. Hai cĂ¡ch Ä‘á»“ng bá»™ kho khĂ¡c nhau **trong cĂ¹ng má»™t cáº·p hĂ m**.
        // â ï¸ NhĂ¡nh sá»­a gĂ¡n `DebitAmount` **vĂ´ Ä‘iá»u kiá»‡n** (khĂ´ng guard rá»—ng) trong khi `DebitDate`/`Note` thĂ¬ cĂ³
        //   nhĂ¡nh `else DBNull` â‡’ ba cá»™t sá»‘/ngĂ y/ghi chĂº, **ba cĂ¡ch xá»­ lĂ½ rá»—ng khĂ¡c nhau** trong cĂ¹ng má»™t khá»‘i lá»‡nh.
        app.MapPost("/api/cusdebits/{id:long}/update", async (long id, CusDebitDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // CheckExistCusDebit(ID) â€” guard DUY NHáº¤T cá»§a nguá»“n á»Ÿ nhĂ¡nh sá»­a.
            var r = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { error = "CheckExistCusDebit: khĂ´ng tĂ¬m tháº¥y cĂ´ng ná»£.", id });

            // Lá»†CH Cá» Ă: nguá»“n KHĂ”NG kiá»ƒm ba trÆ°á»ng báº¯t buá»™c á»Ÿ nhĂ¡nh sá»­a â‡’ cho xoĂ¡ tráº¯ng. á» Ä‘Ă¢y kiá»ƒm.
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || dto.DebitAmount <= 0 || dto.DebitDate is null)
                return Results.BadRequest(new
                {
                    error = "checkCusDebitFieldEmpty (bo sung o nhanh SUA): can DealerCode, DebitAmount > 0, DebitDate.",
                    sourceUpdateSkipsFieldEmptyGuard = true,
                });

            // Rá»—ng â‡’ DBNull (Ä‘Ăºng khuĂ´n nhĂ¡nh Sá»¬A â€” ngÆ°á»£c nhĂ¡nh Táº O).
            r.DealerCode = dto.DealerCode!.Trim();   // #557 Â§12 â€” nguá»“n ghi tháº³ng, khĂ´ng guard rá»—ng á»Ÿ cĂ¢u gĂ¡n
            r.CusId = string.IsNullOrWhiteSpace(dto.CusId) ? null : dto.CusId;
            r.CusName = string.IsNullOrWhiteSpace(dto.CusName) ? null : dto.CusName;
            r.RONo = string.IsNullOrWhiteSpace(dto.RONo) ? null : dto.RONo;
            r.InsNo = string.IsNullOrWhiteSpace(dto.InsNo) ? null : dto.InsNo;
            r.SupplierCode = string.IsNullOrWhiteSpace(dto.SupplierCode) ? null : dto.SupplierCode;
            r.StockInID = string.IsNullOrWhiteSpace(dto.StockInID) ? null : dto.StockInID;
            r.DebitAmount = dto.DebitAmount;
            // Nguá»“n chuáº©n hoĂ¡ "yyyy-MM-dd HH:mm" â‡’ Máº¤T GIĂ‚Y, vĂ  chá»‰ á»Ÿ nhĂ¡nh sá»­a.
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
                updateReadsDealerDbWritesAllThree = "CheckExistCusDebit(_dbDealer) roi SaveData len Main/WH/Dealer â€” y het UpdateInsDebit (#573)",
                createCopiesPrimaryKeyToWh = "select @@Identity roi gan dt_CusDebit_WH[CusDebitID] â€” khoa duoc CHEP, nhung @@IDENTITY khong gioi han pham vi va ep Int32 tren khoa bigint",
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
                .Select(p => new { p.PaymentAmount, p.Note, p.PaymentNo, p.DealerCode, p.PayPersonName, p.PayPersonIDCardNo, p.CreatedAt, payDate = p.PayDate.HasValue ? p.PayDate.Value.ToString("yyyy-MM-dd") : "" }).ToListAsync();   // #1408 Â§12
            return Results.Ok(new { h.DebitNo, h.DealerCode, h.DebitAmount, h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, h.Status, count = pays.Count, payments = pays });   // #1410 Â§12
        }).RequireAuthorization();


        // Thu tiá»n cĂ´ng ná»£ (khĂ´ng vÆ°á»£t sá»‘ dÆ°; Ä‘á»§ tiá»n -> Paid).
        app.MapPost("/api/cusdebits/{no}/payments", async (string no, CusDebitPaymentDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DebitNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n thu pháº£i lá»›n hÆ¡n 0." });
            // ===== đŸ”´ #570 Sá»¬A CHĂ THĂCH SAI á» TRĂN â€” Äá»ŒC TRá»ŒN `checkPaymentFieldEmpty` (`Debit.cs`) =====
            // ChĂº thĂ­ch cÅ© ghi *"ngÆ°á»i ná»™p + CMND/CCCD ... Ä‘á»u Báº®T BUá»˜C"* â€” **sai**. Trong thĂ¢n hĂ m check,
            //   **cáº£ hai** guard Ä‘Ă³ náº±m trong má»™t khá»‘i `/* â€¦ */` **bá»‹ comment**:
            //     `/*  if (IsEmpty(strPayPersonName)) throw â€¦ Ser_CusDebit_PayPersonEmpty;`
            //     `    if (IsEmpty(strPayPersonIDCardNo)) throw â€¦ Ser_CusDebit_PayPersonIDEmpty;  */`
            //   â‡’ Nguá»“n hiá»‡n chá»‰ báº¯t buá»™c **ba** thá»©: `DealerCode` Â· `PaymentAmount` Â· `PayDate`.
            //   Hai tham sá»‘ kia **váº«n náº±m trong chá»¯ kĂ½ hĂ m** nĂªn Ä‘á»c chá»¯ kĂ½ sáº½ tÆ°á»Ÿng cĂ²n kiá»ƒm.
            //   đŸ“Œ MiniHTC **giá»¯** cháº·t hÆ¡n nguá»“n (váº«n báº¯t buá»™c) vĂ¬ phiáº¿u thu tiá»n máº·t cáº§n danh tĂ­nh ngÆ°á»i ná»™p â€”
            //     nhÆ°ng nay nĂ³i **Ä‘Ăºng** ráº±ng Ä‘Ă³ lĂ  **lá»±a chá»n cá»§a port**, khĂ´ng pháº£i guard cá»§a nguá»“n.
            // đŸ”´ **GUARD Sá» TIá»€N Cá»¦A NGUá»’N KHĂ”NG BAO GIá»œ CHáº Y ÄĂNG**:
            //     `if (!double.TryParse(strPaymentAmount, out result) && !double.IsPositiveInfinity(float.Parse(strPaymentAmount)))`
            //   Â· Chuá»—i **há»£p lá»‡** â‡’ `TryParse` true â‡’ váº¿ Ä‘áº§u **false** â‡’ bá» qua kiá»ƒm â‡’ sá»‘ **Ă¢m** váº«n lá»t.
            //   Â· Chuá»—i **khĂ´ng pháº£i sá»‘** â‡’ váº¿ Ä‘áº§u true â‡’ cháº¡y tiáº¿p `float.Parse(...)` â‡’ **nĂ©m `FormatException` thĂ´**,
            //     **khĂ´ng** pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ `Ser_CusDebit_ReceptAmountNotNumber` mĂ  dĂ²ng nĂ y Ä‘á»‹nh nĂ©m.
            //   â‡’ MĂ£ lá»—i "sá»‘ tiá»n khĂ´ng pháº£i sá»‘" **khĂ´ng bao giá» tá»›i tay ngÆ°á»i dĂ¹ng**. Port kiá»ƒm sá»‘ Ă¢m/khĂ´ng pháº£i sá»‘ tá»­ táº¿.
            // â ï¸ `//, strCusID` â€” lá»i gá»i cĂ³ comment **Ä‘Ăºng tham sá»‘ nĂ y**, vĂ  hĂ m check cÅ©ng **khĂ´ng cĂ²n** tham sá»‘ Ä‘Ă³.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn ngÆ°á»i ná»™p tiá»n." });
            if (string.IsNullOrWhiteSpace(dto.PayPersonIDCardNo)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ CMND/CCCD ngÆ°á»i ná»™p tiá»n." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y thu tiá»n." });
            var balance = h.DebitAmount - h.PaidAmount;
            if (dto.PaymentAmount > balance) return Results.BadRequest(new { error = $"Sá»‘ tiá»n thu vÆ°á»£t sá»‘ dÆ° cĂ´ng ná»£ ({balance})." });
            db.CusDebitPayments.Add(new CusDebitPayment { OrgId = t.OrgId, CusDebitId = h.Id, PaymentAmount = dto.PaymentAmount, PayDate = dto.PayDate ?? DateTime.Now, Note = dto.Note,
                PaymentNo = "PM" + DateTime.Now.ToString("yyMMddHHmmss"), DealerCode = dto.DealerCode, PayPersonName = dto.PayPersonName, PayPersonIDCardNo = dto.PayPersonIDCardNo });
            h.PaidAmount += dto.PaymentAmount;
            if (h.PaidAmount >= h.DebitAmount) h.Status = "Paid";
            await db.SaveChangesAsync();
            return Results.Ok(new { h.DebitNo, paidAmount = h.PaidAmount, balance = h.DebitAmount - h.PaidAmount, status = h.Status });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #573 Cáº¬P NHáº¬T Ná»¢ Báº¢O HIá»‚M THEO Lá»†NH Sá»¬A (`UpdateInsDebit`, `Debit.cs:2609`) =====
        // HĂ m tĂ­nh láº¡i **sá»‘ ná»£ báº£o hiá»ƒm** cá»§a má»™t lá»‡nh sá»­a chá»¯a (`ROID`) tá»« pháº§n tiá»n do báº£o hiá»ƒm chi tráº£.
        //
        // đŸ”´đŸ”´ **Äá»ŒC Tá»ª DB Äáº I LĂ, GHI ÄĂˆ LĂN Cáº¢ BA DB**:
        //     `this.CheckExistInsDebit(**_dbDealer**, ref â€¦, strROID, out dtCusDebit);`   â† Ä‘á»c báº£n ghi á»Ÿ **Ä‘áº¡i lĂ½**
        //     `_dbMain.SaveData("Ser_CusDebit", dtCusDebit, alColumnEffectiveâ€¦);`
        //     `_dbWH.SaveData(â€¦)` Â· `_dbDealer.SaveData(â€¦)`
        //   â‡’ Báº£n ghi láº¥y tá»« **má»™t** DB rá»“i ghi lĂªn **ba**. Náº¿u Main/WH Ä‘ang giá»¯ giĂ¡ trá»‹ khĂ¡c (Ä‘Ă£ lá»‡ch tá»« trÆ°á»›c),
        //     láº§n cháº¡y nĂ y **ghi Ä‘Ă¨ báº±ng dá»¯ liá»‡u cá»§a Ä‘áº¡i lĂ½** â€” ká»ƒ cáº£ nhá»¯ng cá»™t hĂ m **khĂ´ng** Ä‘á»‹nh sá»­a (xem gáº¡ch dÆ°á»›i).
        //   â‡’ NgÆ°á»£c láº¡i, náº¿u DB Ä‘áº¡i lĂ½ **khĂ´ng cĂ³** dĂ²ng Ä‘Ă³ (mĂ  Main cĂ³), guard nĂ©m *"khĂ´ng tá»“n táº¡i"* â‡’ **khĂ´ng sá»­a
        //     Ä‘Æ°á»£c** dĂ¹ dá»¯ liá»‡u á»Ÿ trung tĂ¢m váº«n cĂ²n. CĂ¹ng há» #571 (ba DB) nhÆ°ng chiá»u **ghi**.
        // đŸ”´ **`_dbDealer.SaveData` Gá»ŒI VĂ” ÄIá»€U KIá»†N, TRONG KHI GIAO Dá»CH Äáº I LĂ CHá»ˆ Má» CĂ“ ÄIá»€U KIá»†N**:
        //     `if (bIsWSMain) bNeedTransaction_Dealer = false;` â€¦ `if (bNeedTransaction_Dealer) _dbDealer.BeginTransaction();`
        //     nhÆ°ng `_dbDealer.SaveData(...)` vĂ  `CommitSafety(_dbDealer)` **khĂ´ng** bá»c Ä‘iá»u kiá»‡n nĂ o.
        //   â‡’ Khi cháº¡y á»Ÿ WS Main, dá»¯ liá»‡u **váº«n ghi xuá»‘ng Ä‘áº¡i lĂ½ nhÆ°ng NGOĂ€I giao dá»‹ch** â‡’ Main lá»—i sau Ä‘Ă³ thĂ¬
        //     Main/WH quay lui, **Ä‘áº¡i lĂ½ thĂ¬ khĂ´ng** â‡’ lá»‡ch vÄ©nh viá»…n. Äá»‘i xá»©ng ngÆ°á»£c vá»›i #571: á»Ÿ Ä‘Ă³ **quĂªn ghi**
        //     Ä‘áº¡i lĂ½, á»Ÿ Ä‘Ă¢y **ghi mĂ  khĂ´ng báº£o vá»‡**.
        // đŸ”´ **"Rá»–NG THĂŒ KHĂ”NG GĂN" NHÆ¯NG Cá»˜T VáºªN Náº°M TRONG DANH SĂCH GHI** â€” chĂ­nh lĂ  kĂªnh ghi Ä‘Ă¨ chĂ©o á»Ÿ trĂªn:
        //     `if (!IsEmpty(strCusID)) dtCusDebit.Rows[0]["CusID"] = strCusID;`   (tÆ°Æ¡ng tá»± `InsNo`, `DebitAmount`)
        //     `alColumnEffective.Add("InsNo"); Add("CusID"); Add("DebitAmount"); â€¦`   â† **thĂªm vĂ´ Ä‘iá»u kiá»‡n**
        //   â‡’ KhĂ´ng gĂ¡n má»›i **khĂ´ng cĂ³ nghÄ©a lĂ  khĂ´ng ghi**: cá»™t váº«n Ä‘Æ°á»£c ghi báº±ng **giĂ¡ trá»‹ Ä‘á»c tá»« DB Ä‘áº¡i lĂ½**.
        //     ÄĂ¢y lĂ  biáº¿n thá»ƒ thá»© ba cá»§a "rá»—ng nghÄ©a lĂ  gĂ¬" (so vá»›i #570: táº¡o = bá» qua, sá»­a = xoĂ¡ tráº¯ng).
        // đŸ”´ **GUARD MĂ‚U THUáºªN Ná»¬A Vá»œI** giá»¯a hai báº£ng káº¿t quáº£ cá»§a `ProcessGetInsuranceDebit`:
        //   Â· cĂ³ `AmountInsurance` mĂ  **khĂ´ng** cĂ³ `Insurance` â‡’ **nĂ©m** `SerROInsuranceNotFound`.
        //   Â· cĂ³ `Insurance` mĂ  **khĂ´ng** cĂ³ `AmountInsurance` â‡’ **im láº·ng bá» qua**: `strDebitAmount` rá»—ng â‡’ sá»‘ ná»£
        //     **khĂ´ng** Ä‘Æ°á»£c cáº­p nháº­t, nhÆ°ng `LogLUDateTime`/`LogLUBy` **váº«n** Ä‘Æ°á»£c ghi â‡’ báº£n ghi mang dáº¥u váº¿t
        //     *"vá»«a sá»­a"* mĂ  **khĂ´ng cĂ³ gĂ¬ Ä‘á»•i**. NgÆ°á»i Ä‘á»‘i soĂ¡t sau nĂ y tin nháº§m lĂ  Ä‘Ă£ tĂ­nh láº¡i.
        // â ï¸ `strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")` â€” giá» cá»§a **mĂ¡y á»©ng dá»¥ng**, khĂ´ng pháº£i giá» DB;
        //   ba DB cĂ³ thá»ƒ náº±m ba mĂ¡y, nĂªn má»‘c sá»­a Ä‘á»•i ghi vĂ o cáº£ ba lĂ  má»‘c cá»§a **má»™t** mĂ¡y.
        // đŸ“Œ MiniHTC má»™t DB â‡’ endpoint dÆ°á»›i tĂ­nh láº¡i sá»‘ ná»£ báº£o hiá»ƒm tá»« dĂ²ng dá»‹ch vá»¥/phá»¥ tĂ¹ng cĂ³ pháº§n báº£o hiá»ƒm chi tráº£,
        //   vĂ  **khĂ´ng** ghi má»‘c sá»­a khi khĂ´ng cĂ³ gĂ¬ Ä‘á»•i (nĂªu cá» Ä‘á»ƒ tháº¥y chá»— lá»‡ch vá»›i nguá»“n).
        app.MapPost("/api/insdebits/recalc-from-ro/{roNo}", async (string roNo, AppDbContext db, ITenantContext t,
            string? cusId) =>
        {
            var no = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var d = await db.InsDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (d is null) return Results.NotFound(new { error = "ChÆ°a cĂ³ cĂ´ng ná»£ báº£o hiá»ƒm cho lá»‡nh sá»­a nĂ y." });

            // ProcessGetInsuranceDebit: pháº§n tiá»n báº£o hiá»ƒm chi tráº£ trĂªn dĂ²ng dá»‹ch vá»¥ + phá»¥ tĂ¹ng.
            var serIns = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .SumAsync(x => (decimal?)x.InsurancePrice) ?? 0m;
            var partIns = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .SumAsync(x => (decimal?)x.InsurancePrice) ?? 0m;
            var amount = serIns + partIns;
            var insNo = ro.InsNo;

            // Nguá»“n: cĂ³ tiá»n mĂ  KHĂ”NG cĂ³ hĂ£ng báº£o hiá»ƒm â‡’ nĂ©m lá»—i.
            if (amount > 0m && string.IsNullOrWhiteSpace(insNo))
                return Results.BadRequest(new { error = "Lá»‡nh sá»­a cĂ³ tiá»n báº£o hiá»ƒm nhÆ°ng chÆ°a gáº¯n hĂ£ng báº£o hiá»ƒm (SerROInsuranceNotFound)." });

            // Nguá»“n: cĂ³ hĂ£ng mĂ  KHĂ”NG cĂ³ tiá»n â‡’ im láº·ng, váº«n Ä‘Ă³ng dáº¥u Ä‘Ă£ sá»­a. Port KHĂ”NG Ä‘Ă³ng dáº¥u, nĂªu cá».
            var nothingToUpdate = amount <= 0m;
            var changed = false;
            // Nguá»“n gĂ¡n thĂªm CusID vĂ o báº£n ghi ná»£; MiniHTC tĂ¡ch báº£ng nĂªn InsDebit KHĂ”NG cĂ³ cá»™t khĂ¡ch â€” ghi ná»£, khĂ´ng bá»‹a.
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


        // ===== đŸ”´đŸ”´đŸ”´ #662 CHÄ‚M SĂ“C KHĂCH SINH NHáº¬T `Ser_CustomerCareBth_Get_WH` (`WH.cs:26174-26393`) =====
        // 3B: laptop `:26174` md5 `61486e41` **KHá»P** mĂ¡y 150 `:26174`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        //
        // đŸ”´đŸ”´đŸ”´ **Lá»ŒC SINH NHáº¬T Láº I Lá»ŒC THEO NGĂ€Y CHÄ‚M SĂ“C â€” VĂ€ Cá»˜T ÄĂNG CĂ“ Sáº´N NGAY TRONG CĂ‚U**:
        //     `BuildClause("and", "**t.Date**", **strDOBConditionList**, "@p", ref alParamsCoupleSql)`
        //   `t` á»Ÿ Ä‘Ă¢y lĂ  **`Ser_CustomerCare`** â‡’ `t.Date` lĂ  **ngĂ y chÄƒm sĂ³c**, khĂ´ng pháº£i ngĂ y sinh.
        //   đŸ“Œ Báº±ng chá»©ng cá»™t Ä‘Ăºng tá»“n táº¡i: `Ser_Customer` **cĂ³** cá»™t `DOB` â€” dĂ¹ng á»Ÿ **3 site** khĂ¡c
        //     (`Inventory.StockOut.cs` Ă—2 dÆ°á»›i tĂªn `scus.DOB CustomerDateOfBirth`, `Service.cs` Ă—1 `cus.DOB`).
        //     VĂ  báº£ng `cus` **Ä‘Ă£ Ä‘Æ°á»£c `inner join`** ngay trong chĂ­nh cĂ¢u nĂ y â‡’ chá»‰ cáº§n Ä‘á»•i `t.Date` â†’ `cus.DOB`.
        //   â‡’ ÄĂ¢y lĂ  mĂ n **"chÄƒm sĂ³c khĂ¡ch SINH NHáº¬T"** (`Bth` = Birthday) mĂ  bá»™ lá»c sinh nháº­t **khĂ´ng cháº¡m** tá»›i ngĂ y
        //     sinh. CĂ¹ng loáº¡i "Lá»ŒC SAI Cá»˜T" vá»›i #637, nhÆ°ng láº§n nĂ y **chá»©ng minh Ä‘Æ°á»£c cá»™t Ä‘Ăºng cĂ³ tháº­t vĂ  á»Ÿ ngay Ä‘Ă³**.
        // đŸ”´ KĂ¨m theo: `and t.Date is not null` á»Ÿ `WHERE` â€” lá»c "cĂ³ ngĂ y chÄƒm sĂ³c", tá»©c báº£n ghi **chÆ°a chÄƒm sĂ³c láº§n nĂ o**
        //   bá»‹ loáº¡i khá»i mĂ n *láº­p káº¿ hoáº¡ch* chÄƒm sĂ³c.
        //
        // đŸ”´đŸ”´đŸ”´ **`min(t.CarId)` â€” CHá»ŒN Äáº I Má»˜T CHIáº¾C XE Cá»¦A KHĂCH, Rá»’I Lá»ŒC BIá»‚N Sá» TRĂN CHĂNH CHIáº¾C ÄĂ“**:
        //     `left join (select t.CusID, **min(t.CarId) CarId** from ser_car t where â€¦ group by t.CusId) tt`
        //     `  on cus.CusID = tt.cusId` Â· `left join Ser_Car car on tt.CarId = car.CarId`
        //   â‡’ KhĂ¡ch cĂ³ **nhiá»u xe** thĂ¬ mĂ n chá»‰ hiá»‡n **má»™t** chiáº¿c (mĂ£ nhá» nháº¥t). NghiĂªm trá»ng hÆ¡n: hai bá»™ lá»c
        //     `FrameNo`/`PlateNo` Ă¡p lĂªn `car` â‡’ **chá»‰ khá»›p Ä‘Æ°á»£c Ä‘Ăºng chiáº¿c Ä‘Ă£ bá»‹ `min()` chá»n** â‡’ tĂ¬m theo biá»ƒn sá»‘
        //     **chiáº¿c xe thá»© hai** cá»§a khĂ¡ch â‡’ **0 dĂ²ng**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        // đŸ”´đŸ”´ **Má»˜T Má»†NH Äá»€ CHáº Y TRĂN HAI Báº¢NG NHá»œ TRĂ™NG ALIAS `t`** (há» #617/#620): `zzzzClauseWhereDealerCodeConditionList`
        //   Ä‘Æ°á»£c chĂ¨n **cáº£ trong subquery** (`t` = `ser_car`) **láº«n á»Ÿ `WHERE` chĂ­nh** (`t` = `Ser_CustomerCare`).
        //   âª á» Ä‘Ă¢y **cá»‘ Ă½ vĂ  cháº¡y Ä‘Æ°á»£c** vĂ¬ cáº£ hai báº£ng Ä‘á»u cĂ³ `DealerCode` â€” nhÆ°ng váº«n lĂ  phá»¥ thuá»™c vĂ o trĂ¹ng alias.
        // đŸ”´đŸ”´ **PHĂ‚N TRANG KHĂ”NG á»”N Äá»NH â€” `Row_Number()` THIáº¾U TIE-BREAKER**:
        //     `Row_Number() over (order by **cus.CusID desc**) MyRowIdx`
        //   `#tblCustomerCare` lĂ  báº£ng **chÄƒm sĂ³c**: má»™t khĂ¡ch cĂ³ **nhiá»u** báº£n ghi â‡’ cĂ¡c dĂ²ng cĂ¹ng `CusID` Ä‘Æ°á»£c Ä‘Ă¡nh sá»‘
        //   theo thá»© tá»± **báº¥t Ä‘á»‹nh** â‡’ giá»¯a hai láº§n gá»i, má»™t báº£n ghi cĂ³ thá»ƒ **xuáº¥t hiá»‡n hai láº§n** hoáº·c **rÆ¡i máº¥t** giá»¯a
        //   hai trang. ÄĂ¢y lĂ  báº£n chĂ­nh xĂ¡c hÆ¡n cá»§a báº«y Ä‘Ă£ ghi á»Ÿ #533/#542.
        // âª **NhÆ°ng phĂ¢n trang á»Ÿ Ä‘Ă¢y CĂ“ CHáº Y THáº¬T** (`and t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End`) â€” khĂ¡c
        //   **12/40** site Ä‘Ă£ Ä‘áº¿m á»Ÿ #626 nÆ¡i hai dĂ²ng nĂ y bá»‹ comment. VĂ  dĂ¹ng `Row_Number()` lĂ  cĂ¡ch **Ä‘Ăºng hÆ¡n**
        //   `identity()` trĂªn `SELECT â€¦ INTO` (#415).
        // đŸ”´ `Convert.ToInt32(strResultRecordStart)` **khĂ´ng guard rá»—ng** â‡’ FormatException (há» #626/#627).
        // đŸ”´ Cá»™t tĂªn **`Date`** (tá»« khoĂ¡ SQL) **khĂ´ng Ä‘Æ°á»£c bá»c ngoáº·c vuĂ´ng** â€” cháº¡y Ä‘Æ°á»£c nhÆ°ng lĂ  báº«y khi ai Ä‘Ă³ Ä‘á»•i
        //   má»©c tÆ°Æ¡ng thĂ­ch hoáº·c chĂ©p sang ngá»¯ cáº£nh khĂ¡c.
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
                // Nguá»“n láº¥y min(CarId) â€” Má»˜T xe duy nháº¥t cho má»—i khĂ¡ch. Port tráº£ Cáº¢ danh sĂ¡ch Ä‘á»ƒ tháº¥y pháº§n bá»‹ bá».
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
            // Nguá»“n lá»c biá»ƒn sá»‘ trĂªn CHIáº¾C ÄĂƒ ÄÆ¯á»¢C min() CHá»ŒN; port lá»c trĂªn Má»ŒI xe cá»§a khĂ¡ch vĂ  nĂªu cá».
            .Where(x => string.IsNullOrWhiteSpace(plateNo) || x.allPlateNos.Any(p => p == plateNo!.Trim()))
            .OrderByDescending(x => x.cusId).Skip(skip).Take(take).ToList();

            return Results.Ok(new
            {
                count = rows.Count, rows,
                carsHiddenTotal = rows.Sum(x => x.otherCarsHiddenBySource),
                // ===== #662 =====
                // đŸ”´đŸ”´đŸ”´ #664 RUT LAI PHAT HIEN CHINH CUA #662 â€” TOI DA DOC SAI TEN COT.
                retracted_dobFilterBoundToCareDate = "RUT LAI (#664). #662 ghi BuildClause(and, t.Date, strDOBConditionList, â€¦) va ket luan bo loc sinh nhat lai loc NGAY CHAM SOC. SAI. Doc lai nguon: FROM Ser_CustomerCareBth t va BuildClause(and, t.DateBth, strDOBConditionList, â€¦). Bang phieu cham soc sinh nhat CO cot rieng DateBth (dem 35 lan trong tang biz) va bo loc rang DUNG vao no. Dem quyet dinh: chuoi \"t.Date\" (dau nhay chinh xac, khong phai DateBth) xuat hien 0 lan trong toan bo TERP.BizCarSv => cot do KHONG TON TAI o day. KHONG co loi loc sai cot o man nay.",
                retracted_correctColumnExistsRightThere = "RUT LAI (#664) â€” he qua cua tren. Ser_Customer.DOB co that nhung KHONG lien quan: phieu sinh nhat luu ngay nhac o DateBth cua chinh phieu, khong doc DOB cua khach.",
                retracted_careDateNotNullFilter = "RUT LAI (#664). Dong that la AND t.DateBth is not null â€” loc phieu CO ngay sinh nhat, dung nghiep vu, khong phai loc ngay cham soc. Khop voi ghi chep #492 da co tu truoc (Sinh nhat: AND t.DateBth is not null + zzzzClauseWhereDateBthConditionList) â€” #662 mau thuan voi #492 ve CUNG MOT BANG ma toi khong doi chieu.",
                retractionLesson = "#662 mau thuan voi #492 da ghi truoc do ve CUNG MOT BANG (Ser_CustomerCareBth) va toi khong doi chieu => luat moi: phat hien moi mau thuan voi ghi chep cu ve CUNG bang/cot thi PHAI mo lai ghi chep cu truoc khi ket luan",
                survivingFindings662 = "CON DUNG sau khi ra soat lai: min(t.CarId) chon dai mot xe (da doc lai nguyen khoi left join subquery tai WH.cs:26271-26282), bo loc FrameNo/PlateNo ap len car nen chi khop chiec da chon, Row_Number() over (order by cus.CusID desc) thieu tie-breaker, va phan trang o day CO chay that",
                minCarIdPicksOneCarArbitrarily = "left join (select t.CusID, min(t.CarId) CarId from ser_car t â€¦ group by t.CusId) tt on cus.CusID = tt.cusId, roi left join Ser_Car car on tt.CarId = car.CarId => khach nhieu xe thi man chi hien MOT chiec (ma nho nhat)",
                plateFilterOnlyMatchesThePickedCar = "hai bo loc FrameNo/PlateNo ap len car => CHI khop duoc dung chiec da bi min() chon; tim theo bien so chiec xe THU HAI cua khach => 0 dong, khong loi khong canh bao",
                portFiltersAcrossAllCars = "port loc tren MOI xe cua khach va tra allPlateNos + otherCarsHiddenBySource de do phan bi bo",
                oneClauseTwoTablesViaSharedAlias = "zzzzClauseWhereDealerCodeConditionList duoc chen CA trong subquery (t = ser_car) LAN o WHERE chinh (t = Ser_CustomerCare) â€” chay duoc vi ca hai bang deu co DealerCode, nhung van la phu thuoc vao TRUNG ALIAS (ho #617/#620)",
                rowNumberHasNoTieBreaker = "Row_Number() over (order by cus.CusID desc) MyRowIdx tren bang CHAM SOC (mot khach nhieu ban ghi) => cac dong cung CusID duoc danh so theo thu tu BAT DINH => giua hai lan goi, mot ban ghi co the XUAT HIEN HAI LAN hoac ROI MAT giua hai trang (ban chinh xac hon cua bay #533/#542)",
                pagingActuallyRunsHere = "AM TINH: phan trang o day CO CHAY THAT (and t.MyRowIdx >= @MyRowIdx_Start and <= @MyRowIdx_End) â€” khac 12/40 site da dem o #626 noi hai dong nay bi comment; va Row_Number() la cach DUNG HON identity() tren SELECT â€¦ INTO (#415)",
                recordStartHasNoGuard = "Convert.ToInt32(strResultRecordStart) khong guard rong => FormatException (ho #626/#627)",
                dateKeywordNotBracketed = "cot ten Date (tu khoa SQL) khong duoc boc ngoac vuong â€” chay duoc nhung la bay khi doi muc tuong thich hoac chep sang ngu canh khac",
                careTableNotModelledInMini = "MiniHTC chua mo hinh hoa Ser_CustomerCare => port dung tu danh muc khach + xe, chua co cot ngay cham soc/trang thai; ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #661 TRA Cá»¨U YĂU Cáº¦U XUáº¤T KHO `SerStockOutOrderGetAll_WH` (`WH.cs:28259-28493`) =====
        // 3B: laptop `:28259` md5 `3347054f` **KHá»P** mĂ¡y 150 `:28259`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        //
        // đŸ”´ **ÄĂNH CHĂNH #643 â€” "TRá»ŒN Má»˜T TĂNH NÄ‚NG CHÆ¯A BAO GIá»œ CHáº Y" LĂ€ DIá»„N Äáº T SAI**:
        //   á» #643 tĂ´i Ä‘áº¿m Ä‘Æ°á»£c **9 hĂ m** `_New20240115` (thĂªm **MĂ£ kho**) vĂ  **khĂ´ng nÆ¡i nĂ o ngoĂ i táº§ng biz gá»i tá»›i**
        //   â€” **pháº§n Ä‘áº¿m Ä‘Ă³ váº«n Ä‘Ăºng**. NhÆ°ng káº¿t luáº­n "tĂ­nh nÄƒng chÆ°a bao giá» Ä‘Æ°á»£c báº­t" thĂ¬ **sai**: hĂ m nĂ y cho tháº¥y
        //   **bá»‘n ngĂ y sau** (19/01/2024) há» sá»­a **THáº²NG vĂ o hĂ m Ä‘ang cháº¡y**:
        //     `, siso.StockNo   -- 20240119. HuongTTT:` Â· `, sis.StockName -- 20240119. HuongTTT:`
        //     `left join Ser_Inv_StockOut siso â€¦ on si.StockOutID = siso.StockOutID`
        //     `left join Ser_Inv_Stock    sis  â€¦ on siso.StockNo   = sis.StockNo`
        //   đŸ“Œ Äáº¿m chĂº thĂ­ch `20240119`: **11 site** (`Inventory.Stock.cs` 1 Â· `Inventory.StockOut.cs` 5 Â· `WH.cs` 5).
        //   â‡’ **Äá»£t "thĂªm MĂ£ kho" Ä‘Æ°á»£c triá»ƒn khai theo HAI cĂ¡ch**: (A) 15/01 táº¡o 9 biáº¿n thá»ƒ `_New20240115` â€” **bá»‹ bá»**;
        //     (B) 19/01 sá»­a tháº³ng hĂ m Ä‘ang cháº¡y â€” **Ä‘Æ°á»£c dĂ¹ng**. TĂ­nh nÄƒng **CĂ“ cháº¡y**, chá»‰ lĂ  qua Ä‘Æ°á»ng khĂ¡c.
        //   â‡’ BĂ i há»c: "khĂ´ng ai gá»i báº£n má»›i" **khĂ´ng** Ä‘á»“ng nghÄ©a "tĂ­nh nÄƒng khĂ´ng tá»“n táº¡i" â€” pháº£i tĂ¬m xem **thay Ä‘á»•i
        //     tÆ°Æ¡ng Ä‘Æ°Æ¡ng cĂ³ Ä‘Æ°á»£c Ä‘Æ°a vĂ o báº£n Ä‘ang cháº¡y hay khĂ´ng**, vĂ  má»‘c thá»i gian gáº§n nhau lĂ  manh má»‘i.
        //
        // đŸ”´đŸ”´đŸ”´ **`INNER JOIN Ser_Customer` LĂ€M Máº¤T YĂU Cáº¦U XUáº¤T KHO Ná»˜I Bá»˜**:
        //     `FROM #tbl_Ser_Inv_StockOutOrder si INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID`
        //   â‡’ YĂªu cáº§u xuáº¥t kho **khĂ´ng gáº¯n khĂ¡ch hĂ ng** (xuáº¥t ná»™i bá»™, xuáº¥t sang kho khĂ¡c, xuáº¥t báº£o hĂ nh ná»™i bá»™)
        //     **biáº¿n máº¥t khá»i mĂ n tra cá»©u**. ÄĂ¢y lĂ  mĂ n tra **yĂªu cáº§u xuáº¥t kho**, nÆ¡i xuáº¥t ná»™i bá»™ lĂ  chuyá»‡n thÆ°á»ng.
        // đŸ”´đŸ”´ **`AND BackOrderIndex = 0` â€” Háº°NG Cá»¨NG LOáº I Háº¾T HĂ€NG ÄANG Vá»€**: bá»™ lá»c nghiá»‡p vá»¥ **khĂ´ng tham sá»‘ hoĂ¡**,
        //   náº±m cuá»‘i `WHERE` cá»§a báº£ng táº¡m â‡’ má»i dĂ²ng back-order (`BackOrderIndex > 0`) **khĂ´ng bao giá» tra Ä‘Æ°á»£c** qua
        //   hĂ m nĂ y, dĂ¹ giao diá»‡n khĂ´ng cĂ³ Ă´ nĂ o Ä‘á»ƒ báº­t/táº¯t.
        // âª **CA HIáº¾M â€” DĂ’NG Bá» COMMENT CHĂNH LĂ€ DĂ’NG SAI, VĂ€ Há»Œ ÄĂƒ Sá»¬A ÄĂNG**:
        //     `--left join ser_car car --//[mylock] on cus.CusID = car.**CarID**`  â† ná»‘i **mĂ£ KHĂCH** vá»›i **mĂ£ XE**
        //     `--, car.PlateNo`  â†’ thay báº±ng `, sr.PlateNo` (láº¥y biá»ƒn sá»‘ tá»« **lá»‡nh sá»­a chá»¯a**)
        //   â‡’ KhĂ¡c háº§u háº¿t cĂ¡c ca comment Ä‘Ă£ gáº·p (nÆ¡i dĂ²ng bá»‹ táº¯t lĂ  dĂ²ng **Ä‘Ăºng**), á»Ÿ Ä‘Ă¢y há» **táº¯t Ä‘Ăºng thá»© cáº§n táº¯t**.
        //     Ghi láº¡i Ä‘á»ƒ cĂ¢n báº±ng: khĂ´ng pháº£i má»i dĂ²ng comment Ä‘á»u lĂ  "chá»©c nÄƒng bá»‹ Ä‘Ă¡nh rÆ¡i".
        // đŸ”´ **CĂ™NG Má»˜T THAM Sá» SINH HAI Má»†NH Äá»€ TRĂN HAI Báº¢NG** (há» #624): `strStockOutOrderIDConditionList` vĂ 
        //   `strDealerCodeConditionList` má»—i cĂ¡i cĂ³ **hai** báº£n â€” háº­u tá»‘ `â€¦SOD` (Ă¡p trong subquery trĂªn
        //   `Ser_Inv_StockOutDetail`) vĂ  `â€¦SI` (Ă¡p trĂªn `Ser_Inv_StockOutOrder`).
        //   âª **NhÆ°ng á»Ÿ Ä‘Ă¢y an toĂ n hÆ¡n #624**: subquery Ä‘Æ°á»£c ná»‘i báº±ng `Left join` nĂªn lá»c bĂªn trong **khĂ´ng** lĂ m máº¥t
        //     yĂªu cáº§u xuáº¥t kho, chá»‰ lĂ m `StockOutID` vá» NULL. CĂ¹ng khuĂ´n, khĂ¡c háº­u quáº£ â€” pháº£i phĂ¢n biá»‡t.
        // đŸ”´ Khá»‘i chi tiáº¿t chá»‰ sinh khi `strIsGetDetail == TConst.Flag.Active` (= **"1"**), ngÆ°á»£c láº¡i `-- Nothing.`
        //   (khuĂ´n #582). **KhĂ´ng** cĂ¢u nĂ o cĂ³ `ORDER BY`.
        app.MapGet("/api/stockoutorders/search-wh", async (AppDbContext db, ITenantContext t,
            string? stockOutOrderNo, string? dealerCode, string? status, string? cusName, bool? isGetDetail) =>
        {
            var qy = db.SerStockOutOrders.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stockOutOrderNo)) qy = qy.Where(x => x.StockOutOrderNo == stockOutOrderNo!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.Status == status);
            // #1470 Â§12: entity SerStockOutOrder DA co cot DealerCode (#263) â€” nguon SerStockOutOrderGetWH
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
                correctionOfIssue643 = "DINH CHINH #643: phan dem 9 ham _New20240115 khong duoc dau day VAN DUNG, nhung ket luan tron mot tinh nang chua bao gio chay la SAI â€” bon ngay sau (19/01/2024) ho sua THANG vao ham dang chay, danh dau bang chu thich 20240119, dem duoc 11 site (Inventory.Stock.cs 1, Inventory.StockOut.cs 5, WH.cs 5)",
                twoRoutesForOneFeature = "dot them Ma kho trien khai theo HAI cach: (A) 15/01 tao 9 bien the _New20240115 â€” BI BO; (B) 19/01 sua thang ham dang chay â€” DUOC DUNG; tinh nang CO chay, chi la qua duong khac",
                methodLesson = "khong ai goi ban moi KHONG dong nghia tinh nang khong ton tai; phai tim xem thay doi tuong duong co duoc dua vao ban dang chay khong, va moc thoi gian gan nhau la manh moi",
                customerInnerJoinDropsInternalOrders = "FROM #tbl_Ser_Inv_StockOutOrder si INNER JOIN Ser_Customer cus ON si.CusID = cus.CusID => yeu cau xuat kho KHONG gan khach hang (xuat noi bo, xuat sang kho khac, xuat bao hanh noi bo) BIEN MAT khoi man tra cuu",
                backOrderIndexHardFilter = "AND BackOrderIndex = 0 â€” hang cung, khong tham so hoa, nam cuoi WHERE cua bang tam => moi dong back-order (BackOrderIndex > 0) KHONG BAO GIO tra duoc qua ham nay du giao dien khong co o nao de bat/tat",
                commentedLineWasTheWrongOne = "CA HIEM: --left join ser_car car on cus.CusID = car.CarID (noi MA KHACH voi MA XE) va --, car.PlateNo bi comment, thay bang , sr.PlateNo lay bien so tu LENH SUA CHUA => ho TAT DUNG thu can tat; khac hau het cac ca comment da gap noi dong bi tat la dong DUNG",
                sameParamTwoClausesButSafeHere = "strStockOutOrderIDConditionList va strDealerCodeConditionList moi cai co HAI ban: hau to â€¦SOD (ap trong subquery tren Ser_Inv_StockOutDetail) va â€¦SI (ap tren Ser_Inv_StockOutOrder) â€” ho #624; NHUNG o day an toan hon vi subquery duoc noi bang Left join nen loc ben trong KHONG lam mat yeu cau xuat kho, chi lam StockOutID ve NULL",
                detailGatedAndNoOrderBy = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (= 1), nguoc lai -- Nothing. (khuon #582); KHONG cau nao co ORDER BY",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #659 Tá»”NG Há»¢P CHIáº¾N Dá»CH HTC `Rpt_SerCamMarketingHTC_Summary_WH` (`WH.cs:18754-19247`) =====
        // 3B: laptop `:18754` md5 `bdb6ec88` **KHá»P** mĂ¡y 150 `:18754`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        //
        // đŸ”´đŸ”´đŸ”´ **Bá»˜ Lá»ŒC CHIáº¾N Dá»CH Gáº¦N NHÆ¯ KHĂ”NG Lá»ŒC GĂŒ â€” SĂU Váº¾ `OR` TRĂN HAI Báº¢NG `left join`**:
        //     `left join Ser_ROServiceItems sros on sro.ROID = sros.ROID`
        //     `left join Ser_ROPartItems  srop on sro.ROID = srop.ROID`
        //     `where â€¦ and ((sros.CamMarketingNo = '') **or** (sros.CamMarketingNo is null) **or** (sros.CamMarketingNo = f.CamMarketingNo)`
        //     `          **or** (srop.CamMarketingNo = '') **or** (srop.CamMarketingNo is null) **or** (srop.CamMarketingNo = f.CamMarketingNo))`
        //   â‡’ VĂ¬ `sros`/`srop` lĂ  **`left join`**, má»™t lá»‡nh **khĂ´ng cĂ³ dĂ²ng dá»‹ch vá»¥** Ä‘Ă£ cho `sros.CamMarketingNo IS NULL`
        //     â‡’ **váº¿ thá»© hai TRUE** â‡’ cáº£ Ä‘iá»u kiá»‡n TRUE â‡’ lá»‡nh Ä‘Æ°á»£c nháº­n **báº¥t ká»ƒ chiáº¿n dá»‹ch nĂ o**. TÆ°Æ¡ng tá»± cho phá»¥ tĂ¹ng.
        //   â‡’ Má»¥c Ä‘Ă­ch lĂ  "lá»‡nh **thuá»™c** chiáº¿n dá»‹ch Ä‘ang xĂ©t", nhÆ°ng cĂ´ng thá»©c nháº­n **cáº£ lá»‡nh khĂ´ng thuá»™c chiáº¿n dá»‹ch nĂ o**.
        //     Chá»‰ cáº§n **má»™t trong sĂ¡u** váº¿ Ä‘Ăºng â‡’ **háº§u nhÆ° má»i lá»‡nh Ä‘á»u lá»t**.
        // đŸ”´đŸ”´ **`inner join â€¦ ON (1=1)` â€” TĂCH DESCARTES TRĂ HĂŒNH**:
        //     `inner join #tbl_Ser_CampaignMarketing_Filter f --//[mylock] on (1=1)`
        //   â‡’ Má»—i lá»‡nh nhĂ¢n vá»›i **má»i** chiáº¿n dá»‹ch trong táº­p lá»c. âª `select distinct (ROID, DealerCode)` á»Ÿ trĂªn **cá»©u**
        //     báº£ng táº¡m khá»i ná»Ÿ dĂ²ng, nhÆ°ng tĂ­ch váº«n Ä‘Æ°á»£c **tĂ­nh Ä‘áº§y Ä‘á»§ trÆ°á»›c khi khá»­ trĂ¹ng** â‡’ chi phĂ­ O(lá»‡nh Ă— chiáº¿n dá»‹ch).
        //   â ï¸ VĂ  káº¿t há»£p vá»›i gáº¡ch Ä‘áº§u dĂ²ng trĂªn: vĂ¬ `f` lĂ  **má»i** chiáº¿n dá»‹ch, váº¿ `= f.CamMarketingNo` chá»‰ cáº§n khá»›p
        //     **má»™t chiáº¿n dá»‹ch báº¥t ká»³** trong táº­p â‡’ bá»™ lá»c "má»™t chiáº¿n dá»‹ch" thĂ nh **"khá»›p báº¥t ká»³ chiáº¿n dá»‹ch nĂ o"**.
        //
        // đŸ”´đŸ”´ **Má»˜T KĂ Tá»° THá»ªA TRONG 8607 MARKER TOĂ€N Há»†**:
        //     `left join Ser_ROPartItems srop --//**[[**mylock]`   â† thá»«a má»™t dáº¥u `[`
        //   đŸ“Œ Äáº¿m toĂ n táº§ng biz: `--//[mylock]` **Ä‘Ăºng 8606 láº§n**, `--//[[mylock]` **Ä‘Ăºng 1 láº§n** â€” chĂ­nh dĂ²ng nĂ y
        //     (mĂ¡y 150 Ä‘áº¿m láº¡i cÅ©ng **1**). â‡’ Marker cá»§a nhĂ  **khĂ´ng Ä‘Æ°á»£c nháº­n diá»‡n** á»Ÿ Ä‘Ăºng báº£ng Ä‘Ă³ â‡’ `Ser_ROPartItems`
        //     trong hĂ m nĂ y **náº±m ngoĂ i** cÆ¡ cháº¿ khoĂ¡ mĂ  cáº£ há»‡ Ä‘ang dĂ¹ng. Lá»—i **1/8607** â€” chá»‰ Ä‘áº¿m má»›i tháº¥y.
        //
        // đŸ”´ **BAKE THAM Sá» NGĂ€Y**: `Convert(char(10), sro.CheckInDate, 126) >= '@strCheckInDateFrom'` (vĂ  `<=` cho
        //   `@strCheckInDateTo`) â€” thay chuá»—i, khĂ´ng tham sá»‘ hoĂ¡ â‡’ **bá» máº·t tiĂªm SQL**. âª NhÆ°ng style **126** lĂ  ISO nĂªn
        //   phĂ©p so **chuá»—i** váº«n **Ä‘Ăºng thá»© tá»± thá»i gian**, vĂ  cáº£ hai má»‘c Ä‘á»u `Convert` cĂ¹ng kiá»ƒu â‡’ khĂ´ng lá»‡ch ngĂ y cuá»‘i.
        // âª **Ă‚m tĂ­nh vá» rá»§i ro chia nguyĂªn** (theo tiĂªu chĂ­ Ä‘Ă£ chá»‘t á»Ÿ #643): `(sros.Price * sros.Factor) + (sros.Price *`
        //   `sros.Factor) * sros.VAT / 100` â€” nhĂ¢n **trÆ°á»›c**, `Price` lĂ  kiá»ƒu tiá»n â‡’ cáº£ biá»ƒu thá»©c Ä‘Ă£ lĂ  decimal trÆ°á»›c khi
        //   chia â‡’ **an toĂ n**. TÆ°Æ¡ng tá»± á»Ÿ khá»‘i phá»¥ tĂ¹ng.
        // đŸ”´ **Cá»˜T "Sá» TIá»€N KHUYáº¾N MĂƒI" Bá» COMMENT á» Cáº¢ HAI KHá»I**: `--, (Price - Price * Factor) â€¦ as SoTienKM` â‡’ bĂ¡o cĂ¡o
        //   **tá»•ng há»£p chiáº¿n dá»‹ch** nhÆ°ng **khĂ´ng cĂ²n cá»™t nĂ o Ä‘o pháº§n khuyáº¿n mĂ£i**. Port dĂ²ng ACTIVE, nĂªu cá».
        // đŸ”´ `MixCode = Convert(varchar, SerID) + 'SERVICE'` / `+ 'PART'` â€” khoĂ¡ ghĂ©p chuá»—i, vĂ  `convert(varchar, â€¦)`
        //   **khĂ´ng nĂªu Ä‘á»™ dĂ i** (máº·c Ä‘á»‹nh 30).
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

            // Nguá»“n: (Price * Factor) + (Price * Factor) * VAT / 100 â€” nhĂ¢n trÆ°á»›c nĂªn lĂ  phĂ©p chia decimal.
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
                campaignFilterBarelyFilters = "where â€¦ and ((sros.CamMarketingNo = rong) or (sros.CamMarketingNo is null) or (sros.CamMarketingNo = f.CamMarketingNo) or (srop.CamMarketingNo = rong) or (srop.CamMarketingNo is null) or (srop.CamMarketingNo = f.CamMarketingNo)) â€” vi sros/srop la LEFT JOIN, mot lenh khong co dong dich vu da cho sros.CamMarketingNo IS NULL => ve thu hai TRUE => ca dieu kien TRUE => lenh duoc nhan BAT KE chien dich nao",
                purposeVsFormula = "muc dich la lenh THUOC chien dich dang xet, nhung cong thuc nhan CA lenh khong thuoc chien dich nao; chi can MOT trong SAU ve dung => hau nhu moi lenh deu lot",
                crossJoinInDisguise = "inner join #tbl_Ser_CampaignMarketing_Filter f on (1=1) => moi lenh nhan voi MOI chien dich trong tap loc; select distinct (ROID, DealerCode) cuu bang tam khoi no dong nhung tich VAN duoc tinh day du truoc khi khu trung => chi phi O(lenh x chien dich)",
                crossJoinMakesFilterAny = "vi f la MOI chien dich, ve = f.CamMarketingNo chi can khop MOT chien dich bat ky trong tap => bo loc mot chien dich thanh khop bat ky chien dich nao",
                oneTypoInEightThousandMarkers = "left join Ser_ROPartItems srop --//[[mylock] â€” thua mot dau ngoac vuong; dem toan tang biz: --//[mylock] dung 8606 lan, --//[[mylock] dung 1 lan (may 150 dem lai cung 1) => marker cua nha KHONG duoc nhan dien o dung bang do, Ser_ROPartItems trong ham nay nam NGOAI co che khoa ma ca he dang dung; loi 1/8607, chi dem moi thay",
                dateParamsAreBaked = "Convert(char(10), sro.CheckInDate, 126) >= @strCheckInDateFrom (va <= cho ToDate) â€” thay chuoi, khong tham so hoa => be mat tiem SQL",
                dateComparisonItselfIsFine = "AM TINH: style 126 la ISO nen phep so CHUOI van dung thu tu thoi gian, va ca hai moc deu Convert cung kieu => khong lech ngay cuoi",
                integerDivisionRiskAbsent = "AM TINH theo tieu chi #643: (Price * Factor) + (Price * Factor) * VAT / 100 â€” nhan TRUOC, Price la kieu tien nen ca bieu thuc da la decimal truoc khi chia => an toan; tuong tu o khoi phu tung",
                promotionAmountColumnCommentedOut = "--, (Price - Price * Factor) â€¦ as SoTienKM bi comment o CA HAI khoi => bao cao TONG HOP CHIEN DICH nhung KHONG con cot nao do phan khuyen mai; port dong ACTIVE",
                mixCodeIsConcatenatedKey = "MixCode = Convert(varchar, SerID) + SERVICE / + PART â€” khoa ghep chuoi, va convert(varchar, â€¦) khong neu do dai (mac dinh 30)",
                campaignLinkNotModelledInMini = "MiniHTC chua mo hinh hoa CamMarketingNo tren dong dich vu/phu tung => port KHONG ap bo loc chien dich (ghi NO), chi tong hop theo dai ly va ky",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #657 XE CĂ’N Háº N Báº¢O HĂ€NH `Rpt_DMSSer_XeConHanBaoHanh_WH` (`WH.cs:14423-14722`) =====
        // 3B: laptop `:14423` md5 `5cf4ea5f` **KHá»P** mĂ¡y 150 `:14423`. CĂ¹ng khuĂ´n liĂªn há»‡ thá»‘ng vá»›i #651/#654.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI BĂO CĂO, HAI CHĂNH SĂCH Báº¢O HĂ€NH KHĂC NHAU CHO CĂ™NG Má»˜T CHIáº¾C XE**:
        //   DIFF khá»‘i `case` tĂ­nh háº¡n cá»§a hĂ m nĂ y vá»›i hĂ m á»Ÿ #654 (`Rpt_DMSSer_ThongKeBaoHanhTheoModel_WH`):
        //     #654: `when t.OrginalCode = 'HTMV' then CONVERT(â€¦, dateadd(year, **3**, DeliveryDate), 126)`
        //     #657: `when t.OrginalCode = 'HTMV' then (case`
        //           `   when t.Model_CarSv in ('TUCSON','SANTAFE','KONA')`
        //           `   and t.DeliveryDate >= '2020-07-15' and t.DeliveryDate <= '2020-12-31'`
        //           `   then CONVERT(â€¦, dateadd(year, **5**, DeliveryDate), 126)`
        //           `   else CONVERT(â€¦, dateadd(year, 3, DeliveryDate), 126) end)`
        //   â‡’ Xe **TUCSON/SANTAFE/KONA** giao trong khoáº£ng **15/07/2020 â€“ 31/12/2020** Ä‘Æ°á»£c tĂ­nh **5 nÄƒm** á»Ÿ bĂ¡o cĂ¡o
        //     "xe cĂ²n háº¡n báº£o hĂ nh" nhÆ°ng chá»‰ **3 nÄƒm** á»Ÿ bĂ¡o cĂ¡o "thá»‘ng kĂª báº£o hĂ nh theo model".
        //   đŸ“Œ Kiá»ƒm chá»©ng: grep `TUCSON` trong thĂ¢n hĂ m #654 â‡’ **0 láº§n**. Hai bĂ¡o cĂ¡o **khĂ´ng cĂ¹ng má»™t Ä‘á»‹nh nghÄ©a háº¡n**.
        //   đŸ”´ Ba má»‘c ngĂ y `'2016-03-01'`, `'2020-07-15'`, `'2020-12-31'` Ä‘á»u lĂ  **háº±ng cá»©ng trong SQL** (há» #413):
        //     má»™t chÆ°Æ¡ng trĂ¬nh khuyáº¿n mĂ£i báº£o hĂ nh 5 nÄƒm Ä‘Æ°á»£c **nhĂºng vÄ©nh viá»…n** vĂ o mĂ£ nguá»“n cá»§a **má»™t** bĂ¡o cĂ¡o.
        //
        // âª **HĂ€M NĂ€Y CĂ“ GUARD MĂ€ #654 THIáº¾U** (xĂ¡c nháº­n káº¿t quáº£ rĂ  ná»£ á»Ÿ #656):
        //     `where (1=1) and t.ExpiredDateWarranty **not in ('Unknown')**` á»Ÿ cĂ¢u cuá»‘i.
        //   â ï¸ NhÆ°ng guard chá»‰ náº±m á»Ÿ **cĂ¢u cuá»‘i**: báº£ng táº¡m `#tbl_XeConHanBaoHanh_Final` **váº«n chá»©a** dĂ²ng `'Unknown'`
        //     â‡’ ai dĂ¹ng láº¡i báº£ng táº¡m Ä‘Ă³ á»Ÿ chá»— khĂ¡c thĂ¬ **váº«n dĂ­nh** lá»—i so chuá»—i cá»§a #654.
        //
        // âª **Má»˜T CA LĂ€M ÄĂNG ÄĂNG GHI**: `left join Ser_RO sr on sc.CarId = sr.CarId **and sr.Status = 'FNS'**` â€”
        //   Ä‘iá»u kiá»‡n lá»c tráº¡ng thĂ¡i Ä‘áº·t **TRONG `ON`**, khĂ´ng pháº£i trong `WHERE` â‡’ **LEFT váº«n sá»‘ng**: xe chÆ°a tá»«ng cĂ³
        //   lá»‡nh hoĂ n thĂ nh váº«n ra vá»›i `KM = 0` (nhá» `isnull(max(sr.KM),0)`). TÆ°Æ¡ng pháº£n vá»›i hĂ ng loáº¡t ca trÆ°á»›c
        //   (#619/#624/#638/#647) nÆ¡i cĂ¹ng kiá»ƒu Ä‘iá»u kiá»‡n Ä‘áº·t vĂ o `WHERE` vĂ  **giáº¿t** `left join`.
        // đŸ”´ `order by max(sr.KM) desc` náº±m trĂªn `SELECT â€¦ INTO` â‡’ **vĂ´ nghÄ©a** (#415) â€” báº£ng táº¡m khĂ´ng giá»¯ thá»© tá»±, vĂ 
        //   cĂ¢u **káº¿t quáº£ cuá»‘i cĂ¹ng khĂ´ng cĂ³ `ORDER BY`** â‡’ thá»© tá»± tráº£ vá» lĂ  báº¥t ká»³.
        // đŸ”´ `left join Mst_VINModelOrginal on (left(t.VIN,4) = mvo.VINCode or left(t.VIN,5) = mvo.VINCode)` + `group by`
        //   **cĂ³** `mvo.OrginalCode`/`mvo.ModelCode` â‡’ **má»™t xe ra hai dĂ²ng** náº¿u danh má»¥c cĂ³ cáº£ mĂ£ 4 vĂ  5 kĂ½ tá»± khá»›p
        //   (giá»‘ng #655; khĂ¡c #651/#654 vá»‘n dĂ¹ng `inner join` nĂªn **máº¥t xe**).
        // đŸ”´ `t.DeliveryDate` Ä‘áº¿n tá»« báº£ng táº¡m khai **`nvarchar`** â‡’ `< '2016-03-01'` lĂ  so **chuá»—i vá»›i chuá»—i** vĂ 
        //   `dateadd(year, n, â€¦)` Ă©p **varchar â†’ datetime** â‡’ phá»¥ thuá»™c Ä‘á»‹nh dáº¡ng DMS Sale tráº£ vá» (nhÆ° #654).
        app.MapGet("/api/report/xe-con-han-bao-hanh", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? orginal, string? modelCode, string? vin) =>
        {
            var today = DateTime.Today;
            var qy = db.ServiceCars.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qy = qy.Where(c => c.FrameNo == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(c => c.ModelCode == modelCode!.Trim());
            var cars = await qy.Select(c => new { c.FrameNo, c.PlateNo, c.ModelCode, c.TradeMark,
                                                  c.WarrantyRegistrationDate, c.WarrantyExpiresDate }).ToListAsync();

            // Km lá»›n nháº¥t tá»« cĂ¡c lá»‡nh Ä‘Ă£ hoĂ n thĂ nh â€” nguá»“n Ä‘áº·t Ä‘iá»u kiá»‡n Status trong ON nĂªn LEFT cĂ²n sá»‘ng.
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Status == "Finished")
                .Select(r => new { r.Vin, r.Km }).ToListAsync();

            // Hai chĂ­nh sĂ¡ch háº¡n báº£o hĂ nh cá»§a nguá»“n â€” port tĂ­nh Cáº¢ HAI Ä‘á»ƒ tháº¥y chĂªnh lá»‡ch.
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
            // Nguá»“n: and t.ExpiredDateWarranty not in ('Unknown') â€” loáº¡i báº£n ghi khĂ´ng xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c háº¡n.
            .Where(x => !x.unknownExpiry)
            .Where(x => x.expiredDateWarranty!.Value.Date >= today)
            .OrderByDescending(x => x.km).ToList();

            return Results.Ok(new
            {
                asOf = today, count = rows.Count, rows,
                policyDiffCount = rows.Count(x => x.policyDiffers == true),
                // ===== #657 =====
                twoReportsTwoWarrantyPolicies = "DIFF khoi case tinh han giua ham nay va #654: #654 chi co when OrginalCode = HTMV then 3 nam; ham nay co case LONG â€” when Model_CarSv in (TUCSON, SANTAFE, KONA) and DeliveryDate >= 2020-07-15 and <= 2020-12-31 then 5 NAM else 3 nam => cung mot chiec xe co HAI han bao hanh khac nhau tuy bao cao nao doc",
                verifiedByGrep = "grep TUCSON trong than ham #654 => 0 lan; hai bao cao KHONG cung mot dinh nghia han",
                threeHardcodedPolicyDates = "2016-03-01, 2020-07-15, 2020-12-31 deu la hang cung trong SQL (ho #413): mot chuong trinh khuyen mai bao hanh 5 nam duoc NHUNG VINH VIEN vao ma nguon cua MOT bao cao",
                portComputesBothPolicies = "port tra expiredDateWarranty (chinh sach cua bao cao nay) VA expiredDateWarrantyAsOtherReport (chinh sach cua #654) kem co policyDiffers de DO so xe bi lech",
                thisFunctionHasTheGuardThat654Lacks = "where (1=1) and t.ExpiredDateWarranty not in (Unknown) o cau cuoi â€” xac nhan ket qua ra no o #656",
                butGuardIsOnlyOnTheFinalSelect = "guard chi nam o CAU CUOI; bang tam #tbl_XeConHanBaoHanh_Final VAN CHUA dong Unknown => ai dung lai bang tam do o cho khac thi VAN DINH loi so chuoi cua #654",
                statusConditionInOnNotWhere = "CA LAM DUNG dang ghi: left join Ser_RO sr on sc.CarId = sr.CarId AND sr.Status = FNS â€” dieu kien loc trang thai dat TRONG ON chu khong phai WHERE => LEFT VAN SONG, xe chua tung co lenh hoan thanh van ra voi KM = 0 (nho isnull(max(sr.KM),0)); tuong phan voi #619/#624/#638/#647 noi cung kieu dieu kien dat vao WHERE va GIET left join",
                orderByOnSelectIntoIsMeaningless = "order by max(sr.KM) desc nam tren SELECT â€¦ INTO => vo nghia (#415); cau ket qua cuoi cung KHONG co ORDER BY nen thu tu tra ve la bat ky â€” port sap tuong minh theo km giam dan",
                vinPrefixJoinDuplicatesRows = "left join Mst_VINModelOrginal on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) + group by co mvo.OrginalCode/ModelCode => mot xe ra HAI DONG neu danh muc co ca ma 4 va 5 ky tu khop (giong #655; khac #651/#654 von dung inner join nen MAT xe)",
                deliveryDateIsNvarchar = "t.DeliveryDate den tu bang tam khai nvarchar => < 2016-03-01 la so CHUOI voi CHUOI va dateadd(year, n, â€¦) ep varchar sang datetime => phu thuoc dinh dang DMS Sale tra ve (nhu #654)",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale => port dung tu du lieu xe cuc bo; phan goi lien he thong ghi NO (nhu #651/#654)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #655 BIá»‚U Äá»’ THá»NG KĂ Báº¢O HĂ€NH â€” TĂŒM RA *CÆ  CHáº¾* Äá»¨NG SAU CHUYá»†N "CommonCenter" =====
        // TRACE: WS gá»i `Rpt_DMSSer_Chart_ThongKeBaoHanh_WH_New20180807` (`WH.cs:13055-13156`, md5 `0ddcabd6`) â€”
        //   **vá» bá»c**, thĂ¢n tháº­t lĂ  `Rpt_DMSSer_Chart_ThongKeBaoHanhX` (`ZTemp.cs:910-1203`, md5 `9b571d4d`
        //   **KHá»P** mĂ¡y 150 `:910`). Tráº£ **bá»‘n** báº£ng: `â€¦_ByDealer` Â· `â€¦_ByMonth` Â· `â€¦_ByArea` Â· `â€¦_ByModelB`.
        //
        // đŸ”´đŸ”´đŸ”´ **TĂŒM RA CÆ  CHáº¾ â€” Má»˜T DĂ’NG TERNARY QUYáº¾T Äá»NH Äá»ŒC DB NĂ€O**:
        //     `strSqlGetData = StringUtils.Replace(strSqlGetData,`
        //     `  "@strDBName_CommonCenter.", dbAction == **_dbDealer** ? "[" + _strConfig_DBName_Main + "].[dbo]." : **""**);`
        //   â‡’ Cháº¡y trĂªn **`_dbDealer`** â‡’ thay báº±ng `[<DBName_Main>].[dbo].` (**gá»i chĂ©o sang Main**);
        //     cháº¡y trĂªn **`_dbWH`/`_dbMain`** â‡’ thay báº±ng **chuá»—i Rá»–NG** â‡’ **Ä‘á»c cá»¥c bá»™**.
        //   đŸ“Œ ÄĂ¢y chĂ­nh lĂ  **lá»i giáº£i thĂ­ch** cho toĂ n bá»™ chuá»—i quan sĂ¡t #619 Â· #621 Â· #624 Â· #625 Â· #636 Â· #652:
        //     cĂ¹ng má»™t cĂ¢u SQL, hai cá»•ng â‡’ hai Ä‘Ă­ch DB. á» cĂ¡c hĂ m kia há» **viáº¿t cá»©ng hai báº£n**; á»Ÿ Ä‘Ă¢y há» lĂ m **Ä‘á»™ng**.
        //   â‡’ Cá»§ng cá»‘ thĂªm pháº§n **RĂT Láº I á»Ÿ #619**: chá»— giá»¯ chá»— `@strDBName_CommonCenter` **khĂ´ng há» lĂ  má»™t DB riĂªng** â€”
        //     nĂ³ chá»‰ lĂ  **tiá»n tá»‘ tuá»³ chá»n**, vĂ  giĂ¡ trá»‹ duy nháº¥t tá»«ng Ä‘Æ°á»£c gĂ¡n lĂ  **tĂªn DB Main**.
        //   đŸ“Œ Äáº¿m cÆ¡ cháº¿ Ä‘á»™ng nĂ y: `dbAction == _dbDealer ?` cĂ³ **7** site (`ZTemp.cs` 3 Â· `Inventory.Stock.cs` 2 Â·
        //     `SendMail.cs` 1 Â· `Tab.cs` 1) â‡’ **thiá»ƒu sá»‘**: pháº§n lá»›n cá»¥m váº«n nhĂ¢n báº£n hai hĂ m thay vĂ¬ dĂ¹ng cĂ¡ch nĂ y.
        //
        // đŸ”´đŸ”´ **JOIN TIá»€N Tá» VIN 4-HOáº¶C-5 â€” CA THá»¨ BA, Láº¦N NĂ€Y LĂ€ `left join` NĂN Háº¬U QUáº¢ KHĂC**:
        //     `left join @strDBName_CommonCenter.Mst_VINModelOrginal mvo on (mvo.VINCode = left(sc.FrameNo,4)`
        //     `or mvo.VINCode = left(sc.FrameNo,5))`
        //   â‡’ KhĂ¡c #651/#654 (dĂ¹ng `inner join` â‡’ **máº¥t xe**): á»Ÿ Ä‘Ă¢y lĂ  `left join` nĂªn **khĂ´ng máº¥t**, **nhÆ°ng** `or`
        //     hai Ä‘á»™ dĂ i váº«n **ná»Ÿ dĂ²ng**, vĂ  `group by` **cĂ³** `mvo.ModelCode` + `mvo.OrginalCode` â‡’ hai dĂ²ng váº«n lĂ 
        //     **hai nhĂ³m** â‡’ **má»™t BCBH bá»‹ Ä‘áº¿m HAI Láº¦N** trong biá»ƒu Ä‘á»“ thá»‘ng kĂª. CĂ¹ng má»™t máº«u join, **ba hĂ m, hai loáº¡i**
        //     **háº­u quáº£** â€” pháº£i phĂ¢n biá»‡t khi bĂ¡o.
        // đŸ”´ **BA Táº¦NG `left join` PHá»¤ THUá»˜C NHAU**: `left join Ser_ROWarrantyReport srr` â†’ `left join ser_car sc on`
        //   `**srr**.CarID = sc.CarID` â†’ `left join Ser_MST_Model smm on smm.ModelID = **sc**.ModelID` â‡’ khoĂ¡ ná»‘i láº¥y tá»«
        //   báº£ng LEFT phĂ­a trÆ°á»›c (luáº­t #414 cĂ¢u 1). Hiá»‡n khĂ´ng há»ng vĂ¬ `srr` luĂ´n khá»›p báº£ng táº¡m Ä‘Ă£ lá»c, nhÆ°ng lĂ 
        //   **phá»¥ thuá»™c ngáº§m**.
        // âª **KHá»I `case` PHĂ‚N LOáº I THEO TIá»€N Tá» VIN Láº I Bá» COMMENT** (`--when sc.FrameNo like 'KMJW%' then 'HMC'` â€¦)
        //   â€” **ca thá»© hai** sau #646. â‡’ Cá»§ng cá»‘ Ä‘Ă­nh chĂ­nh #645/#646: cĂ¡c báº£ng phĂ¢n loáº¡i VIN trong há»‡ nĂ y **Ä‘á»u Ä‘Ă£ táº¯t**,
        //   nĂªn **khĂ´ng Ä‘Æ°á»£c** dĂ¹ng chĂºng lĂ m báº±ng chá»©ng vá» phĂ¢n loáº¡i Ä‘ang cháº¡y.
        // âª **DĂ’NG DEBUG á» ÄĂ‚Y ÄĂƒ ÄÆ¯á»¢C COMMENT** (`-- select '' #tbl_x,* from #tbl_x`) â€” **ngÆ°á»£c vá»›i #654** nÆ¡i dĂ²ng
        //   tÆ°Æ¡ng tá»± **cĂ²n ACTIVE** vĂ  váº«n tráº£ vá» client. CĂ¹ng má»™t thĂ³i quen debug, hai káº¿t cá»¥c.
        // âª Ă‚m tĂ­nh: khá»‘i `union all` gá»™p tiá»n phá»¥ tĂ¹ng vĂ  tiá»n cĂ´ng rá»“i `sum()` theo `ROWID` â€” há»£p lá»‡, khĂ´ng nhĂ¢n Ä‘Ă´i
        //   (má»—i nhĂ¡nh chá»‰ Ä‘Ă³ng gĂ³p cá»™t cá»§a mĂ¬nh). `CONVERT(varchar(10)/(7), CreatedDate, 126)` Ä‘á»ƒ gom ngĂ y/thĂ¡ng â€”
        //   style 126 ISO nĂªn **thá»© tá»± chuá»—i = thá»© tá»± thá»i gian**.
        app.MapGet("/api/report/warranty-chart", async (AppDbContext db, ITenantContext t,
            string? dealerCode, DateTime? reportDateFrom, DateTime? reportDateTo) =>
        {
            var from = (reportDateFrom ?? DateTime.Today.AddMonths(-3)).Date;
            var to = (reportDateTo ?? DateTime.Today).Date;

            // #5742: from/to duoc tinh nhung CHUA TUNG duoc ap dung loc â€” route tra ve TOAN BO claim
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
            // #5742: dong no "_ByMonth" (nguon: CONVERT(varchar(7),srr.CreatedDate,126) â€” nhom theo thang,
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
                reinforcesRetractionInIssue619 = "cung co them phan RUT LAI o #619: @strDBName_CommonCenter KHONG he la mot DB rieng â€” no chi la TIEN TO TUY CHON, va gia tri duy nhat tung duoc gan la ten DB Main",
                dynamicMechanismIsTheMinority = "dem dbAction == _dbDealer ? tren toan tang biz: 7 site (ZTemp.cs 3, Inventory.Stock.cs 2, SendMail.cs 1, Tab.cs 1) => THIEU SO; phan lon cum van nhan ban HAI HAM thay vi dung cach dong nay",
                vinPrefixJoinThirdCaseButLeftJoin = "left join Mst_VINModelOrginal on (VINCode = left(FrameNo,4) or VINCode = left(FrameNo,5)) â€” khac #651/#654 (inner join => MAT xe): o day left join nen KHONG mat, NHUNG or hai do dai van NO DONG va group by co mvo.ModelCode + mvo.OrginalCode nen hai dong van la HAI NHOM => mot BCBH bi DEM HAI LAN trong bieu do",
                sameJoinPatternTwoKindsOfDamage = "cung mot mau join, ba ham, HAI loai hau qua (mat dong vs dem trung) â€” phai phan biet khi bao",
                threeLevelChainedLeftJoins = "left join Ser_ROWarrantyReport srr -> left join ser_car sc on srr.CarID = sc.CarID -> left join Ser_MST_Model smm on smm.ModelID = sc.ModelID => khoa noi lay tu bang LEFT phia truoc (#414 cau 1); hien khong hong vi srr luon khop bang tam da loc, nhung la PHU THUOC NGAM",
                vinClassifierCaseCommentedAgain = "khoi case phan loai theo tien to VIN (--when sc.FrameNo like KMJW% then HMC â€¦) LAI BI COMMENT â€” ca thu hai sau #646 => cung co dinh chinh #645/#646: cac bang phan loai VIN trong he nay DEU DA TAT, khong duoc dung lam bang chung ve phan loai dang chay",
                debugLinesAreCommentedHere = "AM TINH: dong -- select \"\" #tbl_x,* from #tbl_x o day DA duoc comment â€” NGUOC voi #654 noi dong tuong tu con ACTIVE va van tra ve client",
                unionAllAggregationIsCorrect = "AM TINH: khoi union all gop tien phu tung va tien cong roi sum() theo ROWID â€” hop le, khong nhan doi (moi nhanh chi dong gop cot cua minh)",
                dateGroupingUsesIso = "CONVERT(varchar(10)/(7), CreatedDate, 126) de gom ngay/thang â€” style 126 ISO nen thu tu chuoi = thu tu thoi gian",
                sourceReturnsFourTables = "nguon tra BON bang: â€¦_ByDealer, â€¦_ByMonth, â€¦_ByArea, â€¦_ByModelB; port du CA BON (xem byArea/byModelB duoi day, bo sung #5776)",
                // #5742 SUA LAI LY DO NO (ban ghi cu "_ByArea thieu vi MiniHTC chua mo hinh hoa VUNG" SAI â€”
                // doc toan van BizCarSv.ZTemp.cs:910-1199 (V20.2023.Release.V2) xac nhan "_ByArea" KHONG phai
                // dia ly/Mst_Area: la "t.Orginal" = mvo.OrginalCode lay qua left join Mst_VINModelOrginal (bang
                // tra cuu XUAT XU theo tien to VIN â€” vd HMC/HMI/HTMV). "_ByModelB" dung CUNG join nay
                // (mvo.ModelCode) nen chung 1 nguyen nhan chan.
                // #5776 MO NO: ly do chan cu da STALE â€” entity nay DA TON TAI tu #726 (`VinModelOrginalMst`,
                // `/api/vinmodelorginalmsts`, Program.cs:44299) duoi dang danh muc quan tri rieng, chi la bao
                // cao nay chua tung noi (JOIN) toi. Port duoi day dung dung VinModelOrginalMst, va SUA loi dem
                // trung cua nguon (left join voi "or" 2 do dai tien to VIN => 1 BCBH bi dem HAI LAN, xem #655
                // vinPrefixJoinThirdCaseButLeftJoin): uu tien khop tien to 5 ky tu truoc, chi lay DUNG MOT dong
                // moi VIN (khong port y nguyen loi nguon).
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #654 THá»NG KĂ Báº¢O HĂ€NH THEO MODEL `Rpt_DMSSer_ThongKeBaoHanhTheoModel_WH` (`WH.cs:13620-14159`) =====
        // 3B: laptop `:13620` md5 `229429a2` **KHá»P** mĂ¡y 150 `:13620`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        // CĂ¹ng khuĂ´n **liĂªn há»‡ thá»‘ng** vá»›i #651: gá»i WS DMS Sale â†’ `InsertHuge` vĂ o `#tbl_Rpt_FromSale` â†’ ná»‘i cá»¥c bá»™.
        //
        // đŸ”´đŸ”´đŸ”´ **`'Unknown'` Äá»¨NG SAU Má»ŒI NGĂ€Y KHI SO CHUá»–I â‡’ XE KHĂ”NG XĂC Äá»NH Háº N Bá» TĂNH LĂ€ *CĂ’N Háº N***:
        //   Cá»™t háº¡n báº£o hĂ nh Ä‘Æ°á»£c dá»±ng báº±ng `case` tráº£ **CHUá»–I**:
        //     `CONVERT(varchar(10), dateadd(year, 2|3, t.DeliveryDate), 126) â€¦ **else 'Unknown'** end as ExpiredDateWarranty`
        //   rá»“i lá»c "cĂ²n háº¡n" báº±ng `and t.ExpiredDateWarranty **>= @strToday**`.
        //   âª Style **126** = `yyyy-mm-dd` nĂªn vá»›i ngĂ y tháº­t, so chuá»—i **cĂ¹ng thá»© tá»±** vá»›i so ngĂ y â€” pháº§n Ä‘Ă³ **Ä‘Ăºng**.
        //   đŸ”´ **NhÆ°ng** `'Unknown'` báº¯t Ä‘áº§u báº±ng chá»¯ **`U`**, mĂ  `'U' > '2'` trong báº£ng mĂ£ â‡’ `'Unknown' >= '2026-â€¦'`
        //     lĂ  **TRUE** â‡’ **má»i xe khĂ´ng khá»›p quy táº¯c nĂ o Ä‘á»u bá»‹ Ä‘áº¿m vĂ o "cĂ²n háº¡n báº£o hĂ nh"**.
        //   đŸ“Œ Chá»©ng minh **hoĂ n toĂ n báº±ng thá»© tá»± kĂ½ tá»±**, khĂ´ng cáº§n dá»¯ liá»‡u. Äáº¿m: `else 'Unknown'` cĂ³ **8** site toĂ n
        //     táº§ng biz (`WH.cs` 3 Â· `Report.Special.Warranty.cs` 3 Â· `Inventory.Report.cs` 1 Â· `ZTemp.cs` 1) â‡’ cáº§n soi
        //     tá»«ng chá»— xem nĂ³ cĂ³ bá»‹ Ä‘em Ä‘i **so sĂ¡nh** hay chá»‰ Ä‘á»ƒ **hiá»ƒn thá»‹**.
        //
        // đŸ”´đŸ”´ **QUY Táº®C Háº N Báº¢O HĂ€NH PHá»¤ THUá»˜C THá»¨ Tá»° `case` VĂ€ CĂ“ Má»C NGĂ€Y Cá»¨NG**:
        //     `when mvo.ModelCode = 'HR-CKD' â†’ 2 nÄƒm` Â· `when mvo.ModelCode = 'HR' â†’ 2 nÄƒm`
        //     `when OrginalCode in ('HMC','HMI') and DeliveryDate **< '2016-03-01'** â†’ 2 nÄƒm`
        //     `when OrginalCode in ('HMC','HMI') and DeliveryDate **>= '2016-03-01'** â†’ 3 nÄƒm`
        //     `when OrginalCode = 'HTMV' â†’ 3 nÄƒm` Â· else `'Unknown'`
        //   â‡’ Hai nhĂ¡nh `HR` Ä‘á»©ng **trÆ°á»›c** nĂªn xe `HR` do `HMC` sáº£n xuáº¥t **sau 2016 váº«n chá»‰ 2 nÄƒm** â€” káº¿t quáº£ phá»¥
        //     thuá»™c **thá»© tá»±** cĂ¡c `when`, khĂ´ng pháº£i má»©c Ä‘á»™ cá»¥ thá»ƒ cá»§a Ä‘iá»u kiá»‡n. Ghi rĂµ, khĂ´ng káº¿t luáº­n Ä‘Ăºng/sai.
        //   đŸ”´ `'2016-03-01'` lĂ  **háº±ng ngĂ y cá»©ng trong SQL** (há» #413 â€” ná»£ dá»¯ liá»‡u Ä‘Ă³ng bÄƒng): Ä‘á»•i chĂ­nh sĂ¡ch báº£o hĂ nh
        //     pháº£i sá»­a **mĂ£ nguá»“n**, vĂ  má»i bĂ¡o cĂ¡o cháº¡y láº¡i quĂ¡ khá»© váº«n dĂ¹ng má»‘c má»›i.
        //
        // đŸ”´đŸ”´ **CHUá»–I HOĂ TOĂ€N Bá»˜: NGĂ€Y VĂ€ Sá» THá»¨ Tá»° Äá»€U LĂ€ `nvarchar`** (báº£ng táº¡m nháº­n tá»« DMS Sale):
        //     `Cast(null as nvarchar(100)) **MyRowIdx**` Â· `Cast(null as nvarchar(50)) **DeliveryDate**`
        //   â‡’ â‘  PhĂ¢n trang so `t.MyRowIdx >= @MyRowIdx_Start` vá»›i **tham sá»‘ kiá»ƒu sá»‘** â‡’ SQL Server Ă©p **varchar â†’ int**
        //        (int Æ°u tiĂªn cao hÆ¡n) â‡’ **sá»‘ há»c Ä‘Ăºng**, nhÆ°ng **vá»¡ ngay** náº¿u DMS Sale gá»­i giĂ¡ trá»‹ phi sá»‘/rá»—ng.
        //     â‘¡ `dateadd(year, 2, t.DeliveryDate)` Ă©p **varchar â†’ datetime** â‡’ **phá»¥ thuá»™c Ä‘á»‹nh dáº¡ng**;
        //        vĂ  `t.DeliveryDate < '2016-03-01'` lĂ  so **chuá»—i vá»›i chuá»—i** â‡’ chá»‰ Ä‘Ăºng náº¿u DMS Sale tráº£ `yyyy-mm-dd`.
        //        Tráº£ `dd/MM/yyyy` thĂ¬ má»‘c 2016 so **sai Ă¢m tháº§m** cĂ²n `dateadd` cĂ³ thá»ƒ parse lá»‡ch.
        //   â‡’ CĂ¹ng há» "phá»¥ thuá»™c dá»¯ liá»‡u" vá»›i #615 (`isnull(chuá»—i,0)`) vĂ  #652 (`case` so chuá»—i vá»›i sá»‘).
        // đŸ”´ **CĂ™NG BáºªY JOIN TIá»€N Tá» VIN Vá»I #651**: `inner join Mst_VINModelOrginal mvo on (left(t.VIN,4) = mvo.VINCode`
        //   `or left(t.VIN,5) = mvo.VINCode)` â‡’ xe tiá»n tá»‘ láº¡ **máº¥t**, vĂ  `or` hai Ä‘á»™ dĂ i cĂ³ thá»ƒ **nhĂ¢n Ä‘Ă´i dĂ²ng** â€”
        //   á»Ÿ Ä‘Ă¢y háº­u quáº£ náº·ng hÆ¡n vĂ¬ hai báº£ng Ä‘áº¿m (`CountVINBan`, `CountVINConHanBH`) dĂ¹ng `count(t.VIN)`.
        // đŸ”´ **DĂ’NG Gá»  Lá»–I CĂ’N TRONG Báº¢N CHáº Y**: `select ''#tbl_Dls_DealDetail_Filter_Sale_Final, * From â€¦` â€” má»™t cá»™t
        //   háº±ng rá»—ng mang **alias lĂ  tĂªn báº£ng táº¡m**, kiá»ƒu Ä‘Ă¡nh dáº¥u khi debug, nhÆ°ng **váº«n tráº£ vá» cho client**.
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
                    // Port so NGĂ€Y tháº­t, khĂ´ng so chuá»—i; xe KHĂ”NG xĂ¡c Ä‘á»‹nh Ä‘Æ°á»£c háº¡n KHĂ”NG bá»‹ tĂ­nh lĂ  cĂ²n háº¡n.
                    countVinConHanBH = g.Count(x => x.WarrantyExpiresDate.HasValue && x.WarrantyExpiresDate.Value.Date >= today),
                    countVinKhongXacDinhHan = g.Count(x => !x.WarrantyExpiresDate.HasValue),
                })
                .OrderBy(x => x.modelCarSv).ToList();

            return Results.Ok(new
            {
                asOf = today, count = rows.Count, rows,
                // ===== #654 =====
                unknownSortsAfterAnyDate = "cot han bao hanh la CHUOI (CONVERT(varchar(10), â€¦, 126)) voi nhanh else Unknown, roi loc con han bang and t.ExpiredDateWarranty >= @strToday; Unknown bat dau bang chu U ma U > 2 trong bang ma => Unknown >= 2026-â€¦ la TRUE => MOI XE khong khop quy tac nao deu bi dem vao con han bao hanh",
                provableByCharacterOrderOnly = "chung minh hoan toan bang thu tu ky tu, khong can du lieu",
                style126ComparisonItselfIsFine = "AM TINH: style 126 = yyyy-mm-dd nen voi NGAY THAT, so chuoi cung thu tu voi so ngay â€” phan do dung; chi rieng gia tri Unknown pha vo",
                unknownLiteralCountedInBiz = "else Unknown co 8 site toan tang biz (WH.cs 3, Report.Special.Warranty.cs 3, Inventory.Report.cs 1, ZTemp.cs 1)",
                // ===== #656: ÄĂƒ RĂ€ XONG Ná»¢ Äáº¶T RA á» #654 =====
                unknownSweepCompleted = "ra du 8/8 site: 3 BI COMMENT (Report.Special.Warranty.cs:2916, WH.cs:12882, ZTemp.cs:1067) va 5 ACTIVE",
                unknownSweepHarmlessSite = "1/5 site ACTIVE la VO HAI: Inventory.Report.cs:7730 co alias TypeOrderText â€” cot NHAN HIEN THI loai don hang, khong bi dem di so sanh",
                unknownSweepFourDateSites = "4/5 site ACTIVE con lai deu la cot ExpiredDateWarranty (ngay dang chuoi): Report.Special.Warranty.cs:539, Report.Special.Warranty.cs:1991, WH.cs:13806 (chinh la ham nay), WH.cs:14626",
                unknownSweepTwoHaveTheGuard = "HAI trong bon CO guard tuong minh: Report.Special.Warranty.cs:551 va WH.cs:14638 deu co and t.ExpiredDateWarranty not in (Unknown) â€” do la cap ban thuong + ban _WH cua bao cao Rpt_DMSSer_XeConHanBaoHanh",
                unknownSweepTwoAreBuggy = "HAI cai KHONG co guard: Report.Special.Warranty.cs:1991 va WH.cs:13806 â€” do la cap ban thuong + ban _WH cua bao cao Rpt_DMSSer_ThongKeBaoHanhTheoModel (chinh cum nay)",
                guardExistsInCodebaseSoThisIsARealBug = "KET LUAN: guard dung TON TAI trong chinh codebase va duoc ap o bao cao Xe con han bao hanh, nhung BO SOT o bao cao Thong ke bao hanh theo model => #654 la LOI THAT, khong phai quy uoc; ty le dinh loi la 2/8 site",
                unknownAlsoGuardedOnAnotherColumn = "ngoai ra con 3 site guard t.Orginal not in (Unknown) (Report.Special.Warranty.cs:2998, WH.cs:12964, ZTemp.cs:1149) => cot Orginal cung dung sentinel Unknown va DUOC guard day du",
                warrantyRuleDependsOnCaseOrder = "hai nhanh HR-CKD/HR dung TRUOC nen xe HR do HMC san xuat SAU 2016 van chi 2 nam â€” ket qua phu thuoc THU TU cac when, khong phai muc do cu the cua dieu kien; ghi ro, khong ket luan dung/sai",
                hardcodedPolicyDate = "2016-03-01 la hang ngay CUNG trong SQL (ho #413): doi chinh sach bao hanh phai sua MA NGUON, va moi bao cao chay lai qua khu van dung moc moi",
                everythingArrivesAsNvarchar = "bang tam nhan tu DMS Sale khai Cast(null as nvarchar(100)) MyRowIdx va Cast(null as nvarchar(50)) DeliveryDate",
                pagingComparesVarcharToIntParam = "t.MyRowIdx >= @MyRowIdx_Start voi tham so kieu SO => SQL Server ep varchar sang int (int uu tien cao hon) => so hoc DUNG, nhung VO NGAY neu DMS Sale gui gia tri phi so hoac rong",
                dateArithmeticOnStringIsFormatDependent = "dateadd(year, 2, t.DeliveryDate) ep varchar sang datetime => phu thuoc dinh dang; va t.DeliveryDate < 2016-03-01 la so CHUOI voi CHUOI => chi dung neu DMS Sale tra yyyy-mm-dd; tra dd/MM/yyyy thi moc 2016 so SAI AM THAM con dateadd co the parse lech",
                sameDataDependentFamily = "cung ho phu thuoc du lieu voi #615 (isnull(chuoi,0)) va #652 (case so chuoi voi so)",
                sameVinPrefixJoinTrapAsIssue651 = "inner join Mst_VINModelOrginal on (left(VIN,4) = VINCode or left(VIN,5) = VINCode) => xe tien to la MAT, va or hai do dai co the NHAN DOI dong; o day hau qua nang hon vi hai bang dem (CountVINBan, CountVINConHanBH) dung count(t.VIN)",
                debugLineShippedToProduction = "select (hai nhay don)#tbl_Dls_DealDetail_Filter_Sale_Final, * From â€¦ â€” mot cot hang rong mang ALIAS la ten bang tam, kieu danh dau khi debug, nhung VAN TRA VE cho client",
                portComparesRealDates = "port so NGAY that va tra rieng countVinKhongXacDinhHan thay vi gop chung vao con han nhu nguon",
                crossSystemCallNotSimulated = "MiniHTC khong co he DMS Sale => port dung tu du lieu xe cuc bo; phan goi lien he thong ghi NO (nhu #651)",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #653 BĂO CĂO KPI `Report_KPIGet_WH` â€” Cá»˜NG NGĂ€Y Vá»I GIá»œ, Cá»˜NG ÄÆ N GIĂ Vá»I ÄÆ N GIĂ =====
        // 3B: vá» bá»c `WH.cs:23301-23332` md5 `4ab7c563`; **thĂ¢n tháº­t** `Report_KPIGet_WithParams_WH_New20221101`
        //   (`:22972-23300`) md5 `1668a1fc` **KHá»P** mĂ¡y 150 `:22972`.
        // đŸ”´ **ÄĂNG KHUĂ”N "Vá» Bá»ŒC Gá»ŒI â€¦WithParams"**: `Report_KPIGet_WH` chá»‰ **32 dĂ²ng**, khĂ´ng cĂ³ SQL â€” nĂ³ gá»i
        //   `this.Report_KPIGet_WithParams_WH_New20221101(â€¦, strFunctionName, strErrorCodeDefault)`.
        //   âª **Äiá»ƒm Tá»T hiáº¿m gáº·p**: vá» bá»c **truyá»n tĂªn hĂ m vĂ  mĂ£ lá»—i cá»§a chĂ­nh nĂ³ xuá»‘ng** thĂ¢n dĂ¹ng chung â‡’ nháº­t kĂ½
        //     ghi Ä‘Ăºng danh tĂ­nh ngÆ°á»i gá»i. **NgÆ°á»£c háº³n #636/#645** (nÆ¡i má»i biáº¿n thá»ƒ tá»± ghi Ä‘Ă¨ `strFunctionName` báº±ng
        //     má»™t tĂªn chung nĂªn log khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c). CĂ¹ng má»™t codebase, hai cĂ¡ch lĂ m trĂ¡i ngÆ°á»£c.
        //
        // DIFF `â€¦WithParams_WH` (cÅ©) â†’ `â€¦_New20221101` (LIVE) â€” báº£n má»›i **má»Ÿ rá»™ng cĂ´ng thá»©c tá»•ng**:
        // đŸ”´đŸ”´đŸ”´ **Cá»˜NG Sá» NGĂ€Y VĂ€O Tá»”NG Sá» GIá»œ** (lá»—i Ä‘Æ¡n vá»‹ Ä‘o, chá»©ng minh báº±ng chĂ­nh chĂº thĂ­ch cá»§a nguá»“n):
        //     `isnull(rk.**WorkDayQty**,0) + isnull(rk.WorkHourQty,0) + isnull(rk.WorkHourFeeQty,0)`
        //     `+ isnull(rk.WorkHourActualQty,0) **WorkHourKTV** -- IV.Sá»‘ giá» lĂ m viá»‡c cá»§a KTV: Tá»•ng 1+2+3+4`
        //   mĂ  má»¥c 1 Ä‘Æ°á»£c chĂº thĂ­ch lĂ  `-- 1. **Tá»•ng sá»‘ ngĂ y lĂ m viá»‡c**: Báº±ng tá»•ng sá»‘ ngĂ y táº¡o RO trong thĂ¡ng`.
        //   â‡’ Má»™t **sá»‘ ngĂ y** bá»‹ cá»™ng tháº³ng vĂ o **tá»•ng sá»‘ giá»**. KhĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o â€” chá»‰ sai Ä‘Æ¡n vá»‹.
        // đŸ”´đŸ”´đŸ”´ **Cá»˜NG Bá»N ÄÆ N GIĂ Äá»‚ RA "ÄÆ N GIĂ"**:
        //     `isnull(rk.UnitPriceBDN,0) + isnull(rk.UnitPriceSCC,0) + isnull(rk.UnitPriceSCD,0)`
        //     `+ isnull(rk.UnitPriceSCS,0) **UnitPrice** -- III. ÄÆ¡n giĂ¡ nhĂ¢n cĂ´ng: Tá»•ng 1+2+3+4`
        //   Bá»‘n má»¥c con Ä‘á»u lĂ  **VND/giá»** cá»§a bá»‘n loáº¡i cĂ´ng â‡’ tá»•ng cá»§a chĂºng **khĂ´ng pháº£i má»™t Ä‘Æ¡n giĂ¡** nĂ o cáº£.
        // đŸ”´đŸ”´ **Cá»˜NG HAI Tá»¶ Lá»† PHáº¦N TRÄ‚M**: `isnull(rk.SerProfitRate,0) + isnull(rk.PartProfitRate,0) **ProfitRate**`
        //   `-- V.Tá»· lá»‡ lá»£i nhuáº­n gá»™p: Tá»•ng 1+2` â€” hai má»¥c con Ä‘á»u ghi rĂµ **(%)** â‡’ tá»•ng hai tá»· lá»‡ **khĂ´ng pháº£i** tá»· lá»‡
        //   lá»£i nhuáº­n gá»™p chung (pháº£i tĂ­nh láº¡i tá»« tá»­ sá»‘/máº«u sá»‘).
        //   â‡’ Ba cá»™t `WorkHourKTV` Â· `UnitPrice` Â· `ProfitRate` Ä‘á»u lĂ  **"Sá» ÄĂƒ Bá» NHĂ€O"** Ä‘Ăºng nghÄ©a Â§12, vĂ  cáº£ ba
        //     **chá»©ng minh Ä‘Æ°á»£c chá»‰ báº±ng chĂº thĂ­ch cá»§a chĂ­nh nguá»“n**, khĂ´ng cáº§n dá»¯ liá»‡u.
        //
        // đŸ”´đŸ”´ **HAI CHá»ˆ TIĂU Äá»”I Äá»NH NGHÄ¨A GIá»®A HAI PHIĂN Báº¢N** â‡’ sá»‘ liá»‡u trÆ°á»›c/sau nĂ¢ng cáº¥p **khĂ´ng cĂ¹ng thÆ°á»›c Ä‘o**:
        //     `EmployeeNumber`: cÅ© = `Advisory + Enginer + EnginerBP + StaffOrther` (4 háº¡ng);
        //                       má»›i = **+ `ServiceTechnicianQty` + `PaintingTechnicianQty` + `SparePartsStaff`** (7 háº¡ng)
        //     `CavityNumber`  : cÅ© = `CavityRO + CavityBP + CavityParking` (3 háº¡ng);
        //                       má»›i = **+ `CavityMaintainNumber` + `CavityOtherNumber` + `CavityCopperNumber`
        //                       **+ `CabinetPaintNumber`** (7 háº¡ng)
        //   âª Nguá»“n tá»± ghi chĂº cĂ¡c cá»™t nĂ y lĂ  `-- TrÆ°á»ng thĂªm má»›i` vĂ  má»™t cá»™t nĂ³i rĂµ `-- DL lá»‹ch sá»­ = 0` â‡’ **giáº£ Ä‘á»‹nh**
        //     **cá»§a chĂ­nh tĂ¡c giáº£** lĂ  dá»¯ liá»‡u cÅ© báº±ng 0 nĂªn chuá»—i thá»i gian váº«n liá»n máº¡ch. ÄĂ³ lĂ  **giáº£ Ä‘á»‹nh**, khĂ´ng
        //     pháº£i báº£o Ä‘áº£m â€” náº¿u báº£ng KPI cÅ© cĂ³ giĂ¡ trá»‹ khĂ¡c 0 á»Ÿ cĂ¡c cá»™t Ä‘Ă³ thĂ¬ biá»ƒu Ä‘á»“ **nháº£y báº­c** táº¡i thĂ¡ng nĂ¢ng cáº¥p.
        // đŸ”´ Báº£n cÅ© cĂ³ khá»‘i `-- ,(isnull(rk.CountBDDRoRepair,0) + â€¦ ) CountCarService` **bá»‹ comment nguyĂªn khá»‘i** â€”
        //   port theo **dĂ²ng ACTIVE**, tá»©c báº£n má»›i khĂ´ng cĂ²n cá»™t Ä‘Ă³.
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
                wrapperDelegatesToWithParams = "Report_KPIGet_WH chi 32 dong, khong co SQL â€” no goi this.Report_KPIGet_WithParams_WH_New20221101(â€¦, strFunctionName, strErrorCodeDefault); than that o WH.cs:22972-23300",
                wrapperPassesItsOwnIdentityDown = "DIEM TOT hiem gap: vo boc truyen TEN HAM va MA LOI cua chinh no xuong than dung chung => nhat ky ghi dung danh tinh nguoi goi; NGUOC HAN #636/#645 noi moi bien the tu ghi de strFunctionName bang mot ten chung",
                sumsMixDaysAndHours = "WorkHourKTV = WorkDayQty + WorkHourQty + WorkHourFeeQty + WorkHourActualQty, chu thich nguon ghi IV. So gio lam viec cua KTV: Tong 1+2+3+4 â€” nhung muc 1 duoc chu thich la 1. Tong so NGAY lam viec => mot so NGAY bi cong thang vao TONG SO GIO",
                sumsUnitPricesToMakeAUnitPrice = "UnitPrice = UnitPriceBDN + UnitPriceSCC + UnitPriceSCD + UnitPriceSCS, chu thich III. Don gia nhan cong: Tong 1+2+3+4 â€” bon muc con deu la VND/gio cua bon loai cong nen tong cua chung KHONG PHAI mot don gia nao ca",
                sumsTwoPercentages = "ProfitRate = SerProfitRate + PartProfitRate, chu thich V. Ty le loi nhuan gop: Tong 1+2 â€” hai muc con deu ghi ro (%) nen tong hai ty le khong phai ty le loi nhuan gop chung (phai tinh lai tu tu so/mau so)",
                allThreeProvableFromSourceComments = "ba cot WorkHourKTV / UnitPrice / ProfitRate deu la SO DA BI NHAO dung nghia Â§12, va ca ba chung minh duoc CHI BANG chu thich cua chinh nguon, khong can du lieu",
                employeeNumberDefinitionChanged = "cu = Advisory + Enginer + EnginerBP + StaffOrther (4 hang); moi = them ServiceTechnicianQty + PaintingTechnicianQty + SparePartsStaff (7 hang)",
                cavityNumberDefinitionChanged = "cu = CavityRO + CavityBP + CavityParking (3 hang); moi = them CavityMaintainNumber + CavityOtherNumber + CavityCopperNumber + CabinetPaintNumber (7 hang)",
                historicalComparabilityIsAnAssumption = "nguon tu ghi chu cac cot nay la Truong them moi va mot cot noi ro DL lich su = 0 => GIA DINH cua chinh tac gia la du lieu cu bang 0 nen chuoi thoi gian van lien mach; day la GIA DINH chu khong phai bao dam â€” neu bang KPI cu co gia tri khac 0 o cac cot do thi bieu do NHAY BAC tai thang nang cap",
                countCarServiceBlockIsCommentedOut = "ban cu co khoi -- ,(isnull(rk.CountBDDRoRepair,0) + â€¦ ) CountCarService BI COMMENT NGUYEN KHOI; port theo dong ACTIVE nen ban moi khong con cot do",
                miniKpiTableIsFlat = "MiniHTC luu KPI o bang phang ReportKpis (#329); cac cot thanh phan (WorkDayQty, UnitPriceBDN, SerProfitRate, â€¦) chua duoc mo hinh hoa day du => KHONG tu tinh lai ba cot tong o day, chi ghi ro cong thuc cua nguon va vi sao no sai don vi",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #652 PARITY Báº¢N KHO `SerPaymentGet_WH` (`WH.cs:9165-9315`) =====
        // 3B: laptop `:9165` md5 `713a5e18` **KHá»P** mĂ¡y 150 `:9165`. DIFF vá»›i báº£n dealer (`Debit.cs:3628`) ráº¥t gá»n â€”
        //   **toĂ n bá»™ pháº§n nghiá»‡p vá»¥ giá»‘ng há»‡t** (hai bá»™ lá»c loáº¡i phiáº¿u triá»‡t tiĂªu nhau, `else ''`, BAKE-PARAM-MIX,
        //   `#region // Check` rá»—ng, ba `left join` chá»‰ hai cĂ¡i ná»‘i theo Ä‘áº¡i lĂ½ â€” táº¥t cáº£ Ä‘Ă£ ghi á»Ÿ #572, khĂ´ng láº·p láº¡i).
        //   Chá»‰ cĂ³ **hai** khĂ¡c biá»‡t tháº­t, cá»™ng **má»™t** Ä‘iá»ƒm má»›i mĂ  #572 chÆ°a nĂªu:
        //
        // đŸ”´ **(1) HAI Cá»”NG Äá»ŒC `ser_payment` á» HAI DB** â€” xĂ¡c nháº­n láº¡i #625, nay lĂ  **hĂ m thá»© hai** cĂ¹ng káº¿t luáº­n:
        //     dealer: `from **[@strDBName_CommonCenter].[dbo]**.ser_payment p`   (chá»— giá»¯ chá»— nĂ y = **DB Main**, xem #619)
        //     `_WH` : `from **ser_payment** p`                                    (**cá»¥c bá»™**)
        //   â‡’ á» #625 tĂ´i tháº¥y Ä‘Ăºng cáº·p nĂ y trĂªn `SerSupplierDebitDetailGet`; nay `SerPaymentGet` **láº·p láº¡i y há»‡t**
        //     â‡’ vá»›i báº£ng `Ser_Payment`, phĂ¢n ká»³ theo cá»•ng lĂ  **nháº¥t quĂ¡n qua hai hĂ m Ä‘á»™c láº­p**, khĂ´ng pháº£i ca láº».
        // đŸ”´ **(2) CHIáº¾N LÆ¯á»¢C KHOĂ NGÆ¯á»¢C NHAU**: báº£n dealer dĂ¹ng `with(nolock)` cho **má»i** báº£ng; báº£n `_WH` dĂ¹ng
        //   `--//[mylock]` cho **má»i** báº£ng. â‡’ **NgÆ°á»£c chiá»u #648** (á»Ÿ cá»¥m `Ser_Count_Customer*` thĂ¬ báº£n `_ToHTC` dĂ¹ng
        //   `mylock` cĂ²n hai báº£n kia dĂ¹ng `nolock`). â‡’ KhĂ´ng suy Ä‘Æ°á»£c "cá»•ng nĂ o thĂ¬ dĂ¹ng khoĂ¡ nĂ o".
        //
        // đŸ”´ **(3) ÄIá»‚M Má»I #572 CHÆ¯A NĂU â€” `case` SO Cá»˜T CHUá»–I Vá»I Háº°NG Sá»**:
        //     `case p.PaymentType when **1** then N'KhĂ¡ch hĂ ng' when **2** then N'Báº£o hiá»ƒm' else '' end`
        //   Háº±ng viáº¿t **khĂ´ng cĂ³ nhĂ¡y** (sá»‘), trong khi cá»™t chá»©a **chuá»—i**: `TConst.SerPaymentType.CusPayment = **"1"**`
        //   Â· `InsurancePayment = **"2"**` Â· `SupplierPayment = **"3"**` (`Const.Main.cs:379-384`).
        //   â‡’ SQL Server **Ă©p kiá»ƒu ngáº§m varchar â†’ int** (int cĂ³ Ä‘á»™ Æ°u tiĂªn cao hÆ¡n) â‡’ chá»‰ cháº¡y Ä‘Æ°á»£c **vĂ¬ má»i giĂ¡ trá»‹
        //     hiá»‡n cĂ³ Ä‘á»u lĂ  chuá»—i sá»‘**. Má»™t giĂ¡ trá»‹ phi sá»‘ trong cá»™t lĂ  **lá»—i conversion cáº£ cĂ¢u** â€” cĂ¹ng há» lá»—i
        //     **phá»¥ thuá»™c dá»¯ liá»‡u** vá»›i #615 (`isnull(cá»™t chuá»—i, 0)`).
        //   âª VĂ  nhĂ¡nh `else ''` lĂ  **NHĂNH CHáº¾T**: dĂ²ng `PaymentType = '3'` Ä‘Ă£ bá»‹ `and p.PaymentType in ('1','2')`
        //     loáº¡i tá»« trÆ°á»›c â‡’ `else` **khĂ´ng bao giá» cháº¡y**. Má»™t guard cháº¿t Ä‘Æ°á»£c chá»©ng minh báº±ng **Ä‘iá»u kiá»‡n á»Ÿ nÆ¡i khĂ¡c**.
        // đŸ“Œ LÆ°á»£t PARITY â€” vĂ¡ endpoint `/api/payments/search` Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n.

        // ===== đŸ”´đŸ”´ #572 TRA PHIáº¾U THU THEO Ká»² (`SerPaymentGet`, `Debit.cs:3628`) =====
        //
        // đŸ”´đŸ”´ **HAI Bá»˜ Lá»ŒC LOáº I PHIáº¾U CHá»’NG NHAU VĂ€ LOáº I TRá»ª NHAU**:
        //     `and p.PaymentType in ('1','2')`            â† **cá»©ng trong SQL**
        //     `zzzzClauseWhere_strPaymentTypeConditionList` â† do **client** chá»n
        //   â‡’ Client chá»n loáº¡i **3 (nhĂ  cung cáº¥p)** thĂ¬ hai Ä‘iá»u kiá»‡n **triá»‡t tiĂªu nhau** â‡’ **luĂ´n rá»—ng**, khĂ´ng lá»—i.
        //     MĂ  cĂ¢u váº«n `left join ser_mst_supplier spp` vĂ  **chá»n ba cá»™t** `SupplierCode` / `SupplierName` /
        //     `SppPhone` â‡’ **ba cá»™t khĂ´ng bao giá» cĂ³ dá»¯ liá»‡u**. Giao diá»‡n cĂ³ Ă´ "nhĂ  cung cáº¥p" nhÆ°ng Ă´ Ä‘Ă³ **cháº¿t**.
        //   â ï¸ NhĂ£n cÅ©ng khá»›p: `case p.PaymentType when 1 then N'KhĂ¡ch hĂ ng' when 2 then N'Báº£o hiá»ƒm' **else ''** end`
        //     â€” **khĂ´ng cĂ³ nhĂ¡nh cho loáº¡i 3**; náº¿u ai gá»¡ dĂ²ng lá»c cá»©ng thĂ¬ nhĂ£n ra **chuá»—i rá»—ng**, khĂ´ng pháº£i NULL,
        //     nĂªn khĂ´ng cĂ¡ch nĂ o phĂ¢n biá»‡t "chÆ°a cĂ³ nhĂ£n" vá»›i "nhĂ£n rá»—ng".
        // đŸ”´ **[BAKE-PARAM-MIX] â€” TRá»˜N CHUá»–I DĂN VĂ€ THAM Sá» RUNTIME TRONG CĂ™NG Má»˜T CĂ‚U**:
        //     dĂ¡n chuá»—i: `convert(datetime, '**@FromDate**', 20)` vĂ  `'**@ToDate**'` â† thay báº±ng `StringUtils.Replace`
        //     tham sá»‘:   `BuildClause("and", "p.DealerCode", â€¦, **"@p"**, ref alParamsCoupleSql)` â† `@p0` runtime
        //   â‡’ ÄĂºng cĂ¡i báº«y Ä‘Ă£ ghi trong sá»•: má»™t cĂ¢u **hai cÆ¡ cháº¿**. NgĂ y do client gá»­i Ä‘Æ°á»£c **dĂ¡n tháº³ng vĂ o chuá»—i
        //     trong dáº¥u nhĂ¡y** â‡’ chá»‰ cáº§n má»™t dáº¥u nhĂ¡y lĂ  **há»ng cĂ¢m hoáº·c chĂ¨n SQL**.
        //   â ï¸ ThĂªm: chuá»—i ngĂ y **rá»—ng** â‡’ `convert(datetime, '', 20)` = **1900-01-01** â‡’ Ä‘iá»u kiá»‡n luĂ´n Ä‘Ăºng â‡’
        //     **khĂ´ng lá»c ká»³ nĂ o cáº£**, vĂ  **khĂ´ng** bĂ¡o lá»—i. Port báº¯t buá»™c pháº£i cĂ³ cáº£ hai má»‘c.
        // đŸ”´ `BuildClauseConditionList("and", "p.PaymentType", strPaymentType, "|")` â€” biáº¿n thá»ƒ nĂ y **khĂ´ng nháº­n**
        //   `ref alParamsCoupleSql` nĂªn **nÆ°á»›ng tháº³ng giĂ¡ trá»‹ vĂ o chuá»—i SQL** â‡’ **bá» máº·t SQL injection** ngay trĂªn
        //   Ä‘Æ°á»ng Äá»ŒC (trÆ°á»›c nay ghi nháº­n á»Ÿ Ä‘Æ°á»ng XOĂ).
        // đŸ”´ **`#region // Check` Rá»–NG** (trĂ­ch theo luáº­t #403): giá»¯a `#region // Check` vĂ  `#endregion` **khĂ´ng cĂ³
        //   dĂ²ng nĂ o**. KhĂ´ng cháº·n ngĂ y rá»—ng, khĂ´ng cháº·n Ä‘áº¡i lĂ½ rá»—ng â€” cá»™ng vá»›i gáº¡ch Ä‘áº§u dĂ²ng trĂªn lĂ  **tráº£ cáº£ há»‡**.
        // đŸ”´ **BA `left join`, CHá»ˆ HAI CĂI Ná»I THEO Äáº I LĂ**:
        //     `left join ser_insurance ins on p.insno=ins.insno **and p.DealerCode = ins.DealerCode**`
        //     `left join ser_mst_supplier spp on p.SupplierID=spp.SupplierID **and p.DealerCode = spp.DealerCode**`
        //     `left join ser_customer cus on p.cusid=cus.cusid`   â† **thiáº¿u váº¿ Ä‘áº¡i lĂ½**
        //   â‡’ MĂ£ khĂ¡ch trĂ¹ng nhau giá»¯a hai Ä‘áº¡i lĂ½ lĂ  **ná»Ÿ dĂ²ng** (cĂ¹ng dáº¡ng lá»—i vá»›i `sys_user` á»Ÿ #563).
        // â ï¸ `datediff(day, convert(datetime,â€¦), p.paydate) >= 0` â€” **hĂ m bá»c quanh cá»™t** â‡’ khĂ´ng dĂ¹ng Ä‘Æ°á»£c chá»‰ má»¥c;
        //   vá»›i báº£ng phiáº¿u thu toĂ n há»‡ thĂ¬ Ä‘Ă¢y lĂ  quĂ©t báº£ng. (CĂ¡ch viáº¿t `>= / <` vá»«a nhanh vá»«a khĂ´ng máº¥t ngĂ y cuá»‘i.)
        // â ï¸ `select p.*` + `with(nolock)` trĂªn **má»i** báº£ng â‡’ há»£p Ä‘á»“ng khĂ´ng xĂ¡c Ä‘á»‹nh + Ä‘á»c báº©n.
        // â ï¸ Äá»c báº±ng `_dbDealer` nhÆ°ng `ser_payment` láº¥y tá»« `[CommonCenter]` â€” láº¡i lĂ  **hai nguá»“n trong má»™t cĂ¢u** (#560).
        // #652: cĂ¡c cá» `whTwin*` bĂªn dÆ°á»›i mĂ´ táº£ báº£n `SerPaymentGet_WH` â€” cĂ¹ng nghiá»‡p vá»¥, khĂ¡c DB vĂ  khĂ¡c chiáº¿n lÆ°á»£c khoĂ¡.
        app.MapGet("/api/payments/search", async (AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? paymentType) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new
                {
                    error = "fromDate vĂ  toDate báº¯t buá»™c.",
                    sourceWouldNotFilterAtAll = "nguon dan chuoi rong vao convert(datetime,'',20) = 1900-01-01 nen dieu kien luon dung",
                });
            var f = fromDate!.Value.Date;
            var toEx = toDate!.Value.Date.AddDays(1);   // nguá»“n dĂ¹ng datediff(day,â€¦)>=0 â‡’ trá»n ngĂ y cuá»‘i

            // Nguá»“n Cá»¨NG in ('1','2') rá»“i Cá»˜NG THĂM bá»™ lá»c cá»§a client â‡’ loáº¡i 3 luĂ´n rá»—ng.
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
                        x.PayPersonName, paymentType = "1", paymentTypeText = "KhĂ¡ch hĂ ng",
                        partyCode = (string?)null, partyName = (string?)null })
                    .ToListAsync()).Cast<object>());
            }
            if (effective.Contains("2"))
            {
                var qi = db.InsDebitPayments.Where(x => x.OrgId == t.OrgId && x.PayDate >= f && x.PayDate < toEx);
                rows.AddRange((await qi.OrderByDescending(x => x.PayDate)
                    .Select(x => new { x.Id, x.PaymentNo, x.PaymentAmount, x.PayDate, dealerCode = (string?)null, x.Note,
                        payPersonName = (string?)null, paymentType = "2", paymentTypeText = "Báº£o hiá»ƒm",
                        partyCode = (string?)null, partyName = (string?)null })
                    .ToListAsync()).Cast<object>());
            }

            return Results.Ok(new
            {
                count = rows.Count, rows,
                effectivePaymentTypes = effective,
                hardCodedTypeFilterInSource = "and p.PaymentType in (1,2) â€” CONG THEM bo loc cua client",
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
                caseComparesVarcharColumnToIntLiteral = "case p.PaymentType when 1 â€¦ when 2 â€¦ â€” hang viet KHONG co nhay (so) trong khi cot chua CHUOI (TConst.SerPaymentType = 1/2/3 dang chuoi, Const.Main.cs:379-384) => SQL Server ep kieu ngam varchar sang int, chi chay duoc VI moi gia tri hien co deu la chuoi so; mot gia tri phi so la loi conversion CA CAU (cung ho phu thuoc du lieu voi #615)",
                elseBranchIsDeadProvenByAnotherCondition = "nhanh else rong KHONG BAO GIO chay: dong PaymentType = 3 da bi and p.PaymentType in (1,2) loai tu truoc => guard chet duoc chung minh bang dieu kien o NOI KHAC",
                nonSargableDateFilter = "datediff(day, convert(...), p.paydate) >= 0 â€” ham boc quanh cot, khong dung chi muc",
                selectStarWithNolock = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #571 XOĂ PHIáº¾U THU (`SerPaymentDelete`, `Debit.cs:3261`) â€” **BA DB, Má»˜T DĂ’NG GĂ• NHáº¦M** =====
        //
        // đŸ”´đŸ”´ **NHĂNH XOĂ á» DB Äáº I LĂ Gá»ŒI NHáº¦M Äá»I TÆ¯á»¢NG DAL** â€” trĂ­ch nguyĂªn vÄƒn:
        //     `// Delete in Data Dealer`
        //     `if (bNeedTransaction_Dealer)`
        //     `{`
        //     `    **_dbWH**.ExecQuery(strSqlDelete, "@PaymentID", strPaymentID, "@DealerCode", strDealerCode);`
        //     `}`
        //   ChĂº thĂ­ch nĂ³i *"Delete in Data Dealer"* nhÆ°ng lá»‡nh cháº¡y trĂªn **`_dbWH`** â€” cĂ¹ng Ä‘á»‘i tÆ°á»£ng vá»«a dĂ¹ng á»Ÿ
        //   dĂ²ng trĂªn. â‡’ **DB Ä‘áº¡i lĂ½ KHĂ”NG BAO GIá»œ bá»‹ xoĂ¡**; kho bá»‹ xoĂ¡ **hai láº§n** (vĂ´ háº¡i vĂ¬ `delete` luá»¹ Ä‘áº³ng).
        //   Tá»‡ hÆ¡n: giao dá»‹ch `_dbDealer` váº«n Ä‘Æ°á»£c **má»Ÿ** vĂ  **commit** â€” commit má»™t giao dá»‹ch **rá»—ng**, nĂªn má»i dáº¥u
        //   hiá»‡u bĂªn ngoĂ i Ä‘á»u bĂ¡o "Ä‘Ă£ xoĂ¡ Ä‘á»§ ba nÆ¡i". Phiáº¿u thu **á»Ÿ láº¡i DB Ä‘áº¡i lĂ½ vÄ©nh viá»…n**.
        //   đŸ“Œ ÄĂ¢y lĂ  dáº¡ng lá»—i mĂ  build, test khĂ³i, vĂ  cáº£ log Ä‘á»u **khĂ´ng** tháº¥y â€” chá»‰ lá»™ khi Ä‘á»‘i soĂ¡t sá»‘ dÆ° giá»¯a
        //     ba DB. CĂ¹ng há» vá»›i #560 (má»—i hĂ m Ä‘á»c má»™t DB) nhÆ°ng náº·ng hÆ¡n: á»Ÿ Ä‘Ă¢y lĂ  **ghi**.
        // đŸ”´ **CHI TIáº¾T VĂ€ Äáº¦U PHIáº¾U XOĂ TRĂN PHáº M VI KHĂC NHAU**: `ProcessDeletePaymentDetail` chá»‰ cháº¡y
        //   `_dbMain.ExecQuery(delete from Ser_PaymentDetail â€¦)` â€” **má»™t DB**; cĂ²n Ä‘áº§u phiáº¿u xoĂ¡ á»Ÿ **Main + WH**.
        //   â‡’ á» kho, **Ä‘áº§u phiáº¿u biáº¿n máº¥t nhÆ°ng dĂ²ng chi tiáº¿t á»Ÿ láº¡i** â‡’ chi tiáº¿t **má»“ cĂ´i**, khĂ´ng Ä‘Æ°á»ng nĂ o láº§n ra.
        // đŸ”´ **GUARD Äá»ŒC Má»˜T PHáº M VI, Lá»†NH GHI PHáº M VI KHĂC**: `CheckExistPayment` tra `Ser_Payment` **chá»‰ theo**
        //   `PaymentID`, **khĂ´ng** kiá»ƒm `DealerCode`; cĂ²n cĂ¢u xoĂ¡ láº¡i cĂ³ `and DealerCode = @DealerCode`.
        //   â‡’ NgÆ°á»i dĂ¹ng Ä‘áº¡i lĂ½ A truyá»n sá»‘ phiáº¿u cá»§a Ä‘áº¡i lĂ½ B: **guard Ä‘i qua** (phiáº¿u cĂ³ tá»“n táº¡i), cĂ¢u xoĂ¡ khá»›p
        //     **0 dĂ²ng**, vĂ  hĂ m **khĂ´ng kiá»ƒm sá»‘ dĂ²ng áº£nh hÆ°á»Ÿng** â‡’ tráº£ vá» **thĂ nh cĂ´ng** trong khi **khĂ´ng xoĂ¡ gĂ¬**.
        //     Má»™t cá»­a "xoĂ¡" bĂ¡o OK mĂ  khĂ´ng lĂ m gĂ¬ lĂ  mĂ¬n cho má»i quy trĂ¬nh Ä‘á»‘i soĂ¡t phĂ­a sau.
        // â ï¸ `CheckExistPayment` dĂ¹ng `GetTableContents(â€¦, "top 1 *", strClauseOrderBy = **""**, â€¦)` â€” `TOP` **khĂ´ng**
        //   `ORDER BY` (#415). á» Ä‘Ă¢y tra theo **khoĂ¡ chĂ­nh** nĂªn chá»‰ cĂ³ má»™t dĂ²ng â‡’ **Ă¢m tĂ­nh**, nhÆ°ng cĂ¹ng hĂ m dĂ¹ng
        //   láº¡i cho tra theo cá»™t khĂ´ng duy nháº¥t thĂ¬ sáº½ láº¥y **dĂ²ng báº¥t ká»³**.
        // â ï¸ `Convert.ToInt32(strPaymentID)` á»Ÿ lá»i gá»i `ProcessDeletePaymentDetail` â€” chuá»—i khĂ´ng pháº£i sá»‘ â‡’
        //   **`FormatException` thĂ´**, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥ (cĂ¹ng há» vá»›i guard sá»‘ tiá»n á»Ÿ #570).
        // â ï¸ **Má»™t biáº¿n hai vai**: `bNeedTransaction_Dealer` vá»«a lĂ  cá» *"cĂ³ má»Ÿ giao dá»‹ch khĂ´ng"* vá»«a lĂ  cá» nghiá»‡p vá»¥
        //   *"há»‡ nĂ y cĂ³ DB Ä‘áº¡i lĂ½ khĂ´ng"* (`if (bIsWSMain) bNeedTransaction_Dealer = false;`). Äá»•i Ă½ nghÄ©a má»™t vai lĂ 
        //   há»ng vai kia.
        // đŸ“Œ MiniHTC má»™t DB â‡’ xoĂ¡ Ä‘á»§ **Ä‘áº§u phiáº¿u + chi tiáº¿t + cáº­p nháº­t láº¡i sá»‘ Ä‘Ă£ thu**, vĂ  tráº£ cá» mĂ´ táº£ nhá»¯ng gĂ¬
        //   nguá»“n **khĂ´ng** lĂ m Ä‘Æ°á»£c, Ä‘á»ƒ chá»— Ä‘á»‘i soĂ¡t nhĂ¬n tháº¥y.
        app.MapPost("/api/cusdebits/payments/{paymentNo}/delete", async (string paymentNo, AppDbContext db,
            ITenantContext t, string? dealerCode) =>
        {
            var no = paymentNo.Trim().ToUpperInvariant();
            // Nguá»“n: CheckExistPayment tra CHá»ˆ theo PaymentID (khĂ´ng cĂ³ DealerCode).
            var p = await db.CusDebitPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { paymentNo = no });

            // Nguá»“n: cĂ¢u xoĂ¡ Láº I cĂ³ "and DealerCode = @DealerCode" â‡’ lá»‡ch pháº¡m vi vá»›i guard.
            var scopeMismatch = !string.IsNullOrWhiteSpace(dealerCode)
                && !string.Equals(p.DealerCode ?? "", dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase);
            if (scopeMismatch)
                return Results.BadRequest(new
                {
                    error = "Phiáº¿u thu khĂ´ng thuá»™c Ä‘áº¡i lĂ½ nĂ y.",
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
                topWithoutOrderByInGuard = "GetTableContents(top 1 *, orderBy rong) â€” o day tra theo khoa chinh nen vo hai",
                parseIntThrowsRawException = "Convert.ToInt32(strPaymentID) truoc khi goi ProcessDeletePaymentDetail",
                oneFlagTwoRoles = "bNeedTransaction_Dealer vua la co giao dich vua la co nghiep vu \"he nay co DB dai ly khong\"",
                miniHtcSingleDbSoAllThreeWritesCollapse = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #570 Sá»¬A PHIáº¾U THU (`SerPaymentUpdate`, `Debit.cs:3089`) â€” **"Rá»–NG" Äá»”I NGHÄ¨A GIá»®A Táº O VĂ€ Sá»¬A** =====
        // Äá»‘i chiáº¿u cáº·p create/update (luáº­t #404) â€” hai hĂ m **lá»‡ch nhau á»Ÿ cáº£ guard láº«n Ă½ nghÄ©a cá»§a chuá»—i rá»—ng**:
        //
        // đŸ”´đŸ”´ **UPDATE KHĂ”NG CĂ“ GUARD TRÆ¯á»œNG Báº®T BUá»˜C**: `SerPaymentCreate` gá»i `checkPaymentFieldEmpty(...)`;
        //   `SerPaymentUpdate` chá»‰ gá»i `CheckExistPayment(...)` â€” **kiá»ƒm phiáº¿u cĂ³ tá»“n táº¡i, háº¿t**.
        //   â‡’ Sá»­a má»™t phiáº¿u thu vá» **sá»‘ tiá»n rá»—ng**, **ngĂ y thu rá»—ng**, **Ä‘áº¡i lĂ½ rá»—ng** Ä‘á»u **lá»t**. Cá»­a táº¡o khoĂ¡,
        //     cá»­a sá»­a má»Ÿ toang â€” vĂ  cá»­a sá»­a ghi Ä‘Ă¨ **chĂ­nh báº£n ghi** mĂ  cá»­a táº¡o Ä‘Ă£ kiá»ƒm.
        // đŸ”´ **"Rá»–NG" NGHÄ¨A KHĂC NHAU** (Ä‘Ăºng cáº£nh bĂ¡o #404):
        //   Â· Create: `if (!IsEmpty(strCusID)) dt.Rows[0]["CusID"] = strCusID;` â€” rá»—ng â‡’ **khĂ´ng gĂ¡n** (giá»¯ máº·c Ä‘á»‹nh).
        //   Â· Update: `â€¦ else dt_Payment.Rows[0]["CusID"] = **DBNull.Value**;` â€” rá»—ng â‡’ **XOĂ TRáº®NG**.
        //     Ăp cho **bá»‘n** cá»™t: `CusID` Â· `InsNo` Â· `SupplierID` Â· `PayPersonName`; vĂ  cáº£ bá»‘n Ä‘á»u Ä‘Æ°á»£c thĂªm vĂ o
        //     `alColumnEffective` **sau** vĂ²ng gĂ¡n, nĂªn chĂºng **luĂ´n** náº±m trong danh sĂ¡ch cá»™t ghi.
        //   â‡’ Client gá»­i thiáº¿u má»™t trÆ°á»ng lĂºc **sá»­a** lĂ  **máº¥t dá»¯ liá»‡u**, trong khi lĂºc **táº¡o** thĂ¬ vĂ´ háº¡i.
        // đŸ”´ **HAI ÄÆ¯á»œNG GHI, HAI Äá»NH Dáº NG NGĂ€Y**: Update ghi `Convert.ToDateTime(strPayDate).ToString("yyyy-MM-dd HH:mm")`
        //   â‡’ **máº¥t giĂ¢y**; Create ghi tháº³ng chuá»—i client gá»­i. CĂ¹ng má»™t cá»™t `PayDate`, hai Ä‘á»™ chĂ­nh xĂ¡c.
        // â ï¸ Create láº¥y khoĂ¡ má»›i báº±ng `select @@Identity` rá»“i `Convert.ToInt32` â€” `@@IDENTITY` **khĂ´ng giá»›i háº¡n pháº¡m vi**
        //   (trigger á»Ÿ báº£ng khĂ¡c sáº½ tráº£ nháº§m khoĂ¡; Ä‘Ăºng ra dĂ¹ng `SCOPE_IDENTITY()`), vĂ  `Int32` trĂªn khoĂ¡ **bigint**.
        // â ï¸ Create ghi Main rá»“i **chĂ©p sang WH báº±ng cĂ¢u SQL**; Update gá»i `_dbMain.SaveData` **vĂ ** `_dbWH.SaveData`
        //   vá»›i cĂ¹ng `alColumnEffective` â€” **hai cÆ¡ cháº¿ Ä‘á»“ng bá»™ khĂ¡c nhau** cho cĂ¹ng má»™t báº£ng.
        // đŸ“Œ MiniHTC má»™t DB: endpoint dÆ°á»›i giá»¯ **ngá»¯ nghÄ©a xoĂ¡-tráº¯ng** cá»§a nguá»“n (Ä‘Ăºng 1:1) nhÆ°ng **thĂªm** guard
        //   báº¯t buá»™c mĂ  nguá»“n thiáº¿u, vĂ  nĂ³i rĂµ báº±ng cá» `guardsAddedByPort`.
        app.MapPost("/api/cusdebits/payments/{paymentNo}/update", async (string paymentNo, CusDebitPaymentDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var no = paymentNo.Trim().ToUpperInvariant();
            var p = await db.CusDebitPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (p is null) return Results.NotFound(new { paymentNo = no });   // nguá»“n: CheckExistPayment

            // Guard nguá»“n KHĂ”NG cĂ³ á»Ÿ nhĂ¡nh sá»­a â€” port thĂªm vĂ o (xem chĂº thĂ­ch trĂªn).
            if (dto.PaymentAmount <= 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n thu pháº£i lá»›n hÆ¡n 0." });
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (dto.PayDate is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p ngĂ y thu tiá»n." });

            var h = await db.CusDebits.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == p.CusDebitId);
            if (h is null) return Results.NotFound(new { error = "KhĂ´ng tháº¥y cĂ´ng ná»£ gá»‘c cá»§a phiáº¿u thu." });

            // Sá»‘ dÆ° cĂ²n láº¡i KHĂ”NG tĂ­nh phiáº¿u Ä‘ang sá»­a (nguá»“n khĂ´ng kiá»ƒm â€” port kiá»ƒm, nĂªu cá»).
            var otherPaid = await db.CusDebitPayments
                .Where(x => x.OrgId == t.OrgId && x.CusDebitId == h.Id && x.Id != p.Id)
                .SumAsync(x => (decimal?)x.PaymentAmount) ?? 0m;
            if (otherPaid + dto.PaymentAmount > h.DebitAmount)
                return Results.BadRequest(new { error = $"Tá»•ng thu vÆ°á»£t sá»‘ ná»£ ({h.DebitAmount})." });

            p.DealerCode = dto.DealerCode;
            p.PaymentAmount = dto.PaymentAmount;
            p.PayDate = dto.PayDate!.Value;
            p.Note = dto.Note;
            p.PayPersonIDCardNo = dto.PayPersonIDCardNo;
            // ÄĂNG NGUá»’N: rá»—ng = XOĂ TRáº®NG (khĂ¡c háº³n nhĂ¡nh táº¡o).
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


        // ===== đŸ”´ #302 CHI TIáº¾T PHIáº¾U Äá»€ NGHá» Báº¢O HĂ€NH â€” LUáº¬T Äá»ŒC cá»§a báº£n LIVE =====
        // ===== đŸ”´đŸ”´ #618 BĂO CĂO Sá»¬A CHá»®A Báº¢O HĂ€NH `SerWarrantyRepairRpt_WH_New20230417` (`BizCarSv.WH.cs:297`) =====
        // DIFF vá»›i báº£n tráº§n `SerWarrantyRepairRpt_WH` (`:27`). TRACE WS: `WSCarSv.asmx.cs:32955` gá»i báº£n
        //   `_New20230417`; hai file WS cÅ© gá»i báº£n tráº§n â‡’ **báº£n tráº§n cháº¿t**. Báº£n má»›i **viáº¿t láº¡i toĂ n bá»™** cĂ¢u SQL,
        //   khĂ´ng pháº£i sá»­a váº·t â€” ba khĂ¡c biá»‡t cĂ³ há»‡ quáº£:
        //
        // đŸ”´đŸ”´ **`Mst_Dealer` VĂ€ `Sys_User` CHUYá»‚N SANG CROSS-DB `[CommonCenter]`**:
        //     báº£n tráº§n: `SELECT * FROM **Mst_Dealer t**` Â· `FROM **sys_user t** with(nolock)`
        //     báº£n LIVE: `from **[@strDBName_CommonCenter].[dbo].Mst_Dealer t**` Â·
        //               `from **[@strDBName_CommonCenter].[dbo].Sys_User t**`
        //   â‡’ **Láº¦N THá»¨ BA** gáº·p Ä‘Ăºng kiá»ƒu chuyá»ƒn nĂ y: #581 (báº£n tin theo VIN), #611 (`Sys_User` cá»§a danh sĂ¡ch Ä‘Æ¡n
        //     hĂ ng), nay #618 (Ä‘áº¡i lĂ½ + ngÆ°á»i dĂ¹ng cá»§a bĂ¡o cĂ¡o báº£o hĂ nh). â‡’ ÄĂ¢y lĂ  **má»™t Ä‘á»£t di trĂº danh má»¥c dĂ¹ng**
        //     **chung sang DB trung tĂ¢m**, lĂ m dáº§n qua nhiá»u nÄƒm â€” má»—i hĂ m Ä‘Æ°á»£c chuyá»ƒn vĂ o má»™t thá»i Ä‘iá»ƒm khĂ¡c nhau.
        //   â ï¸ Há»‡ quáº£: hai báº£n cá»§a **cĂ¹ng má»™t bĂ¡o cĂ¡o** Ä‘á»c danh má»¥c tá»« **hai DB**; Ä‘áº¡i lĂ½/ngÆ°á»i dĂ¹ng chá»‰ cĂ³ á»Ÿ DB cá»¥c
        //     bá»™ mĂ  chÆ°a Ä‘á»“ng bá»™ lĂªn trung tĂ¢m sáº½ **máº¥t** á»Ÿ báº£n má»›i (cĂ¡c join nĂ y lĂ  `where`-lá»c, xem #611).
        // đŸ”´ **Äá»”I CHIáº¾N LÆ¯á»¢C KHOĂ THEO CHIá»€U NGÆ¯á»¢C #574**: báº£n tráº§n dĂ¹ng `with(nolock)` **kháº¯p nÆ¡i**; báº£n LIVE dĂ¹ng
        //   `--//[mylock]` (chuáº©n nhĂ ). á» #574 hai báº£n sinh Ä‘Ă´i *cĂ¹ng thá»i* lá»‡ch nhau; á»Ÿ Ä‘Ă¢y lĂ  **báº£n má»›i sá»­a vá»**
        //   **chuáº©n** â‡’ cĂ¹ng má»™t há»‡ cĂ³ cáº£ hai chiá»u, **khĂ´ng suy Ä‘Æ°á»£c** "báº£n má»›i thĂ¬ nolock" hay ngÆ°á»£c láº¡i.
        // đŸ”´ **Äá»”I TĂN Báº¢NG Táº M + THĂM Má»˜T Báº¢NG Táº M**: `#tbl_ser_ro` â†’ `#tbl_Ser_RO` (khĂ¡c **hoa/thÆ°á»ng**) vĂ  báº£n má»›i
        //   thĂªm `#tbl_Ser_Warranty` (gom `Ser_ROWarrantyReport` **inner join** `#tbl_Ser_RO`).
        //   â ï¸ TĂªn báº£ng táº¡m phĂ¢n biá»‡t hoa/thÆ°á»ng **tuá»³ collation** cá»§a tempdb â‡’ má»™t cĂ¢u vĂ¡ láº«n tĂªn cÅ© lĂ  **lá»—i cĂ¢m**
        //     trĂªn mĂ¡y chá»§ collation CS. Ghi láº¡i lĂ m báº«y khi ai Ä‘Ă³ merge hai báº£n.
        // âª Ă‚m tĂ­nh: `inner join #tbl_Ser_RO` á»Ÿ báº£ng báº£o hĂ nh lĂ  **Ä‘Ăºng Ă½** (chá»‰ láº¥y BCBH cá»§a cĂ¡c lá»‡nh Ä‘Ă£ lá»c).
        //
        // TRACE TWIN: `Ser_ROWarrantyReport` cĂ³ **Bá»N** báº£n Get (`_GetOld` :12318 Â· báº£n tráº§n :12605 Â·
        //   `_New20230220` :12973 Â· `_New20230417` :13388). WS `WSCarSv.asmx.cs:19855` gá»i **`_New20230417`**
        //   â‡’ ba báº£n kia CHáº¾T.
        //
        // đŸ”´ Báº¢N LIVE ÄĂƒ Äá»”I LUáº¬T Äá»ŒC â€” Ä‘iá»ƒm dá»… port sai nháº¥t á»Ÿ mĂ n nĂ y:
        //   Báº£n `_New20230220` (CHáº¾T) Ä‘á»c thĂ´ng tin xe qua `isnull(td.X, car.X)` â€” báº£n chá»¥p cá»§a PHIáº¾U, dá»± phĂ²ng
        //   lĂ  XE. Báº£n LIVE **bá» háº¿t chuá»—i isnull Ä‘Ă³** vĂ  láº¥y tháº³ng `ro.FrameNo` / `ro.PlateNo` / `ro.BatteryNo` /
        //   `ro.SerialNo` / `ro.WarrantyRegistrationDate` / `ro.WarrantyExpiresDate` â€” tá»©c **láº¥y Báº¢N CHá»¤P Cá»¦A Lá»†NH
        //   Sá»¬A CHá»®A**, khĂ´ng pháº£i cá»§a phiáº¿u, cÅ©ng khĂ´ng pháº£i cá»§a master xe.
        //   â‡’ Äi theo báº£n chá»¥p cá»§a phiáº¿u (nhÆ° sweep gá»£i Ă½) lĂ  port Ä‘Ăºng báº£n CHáº¾T. Nguá»“n sá»± tháº­t = `ro`.
        //   Cá»™t duy nháº¥t cĂ²n láº¥y tá»« master xe: `car.CusConfirmedWarrantyDate`.
        //
        // â ï¸ `WarrantyRegistrationDate` nguá»“n `convert(nvarchar, â€¦, 23)` â‡’ tráº£ **CHUá»–I yyyy-MM-dd**, trong khi
        //   `WarrantyExpiresDate` Ä‘á»ƒ nguyĂªn datetime. Báº¥t Ä‘á»‘i xá»©ng cĂ³ tháº­t, giá»¯ Ä‘Ăºng.
        //
        // â ï¸ QUYáº¾T Äá»NH NGHIá»†P Vá»¤ CĂ“ GHI LĂ DO (nĂªn Báº®T CHÆ¯á»C, theo lá»‡ #275): nguá»“n **cá»‘ Ă½ bá»** Ä‘iá»u kiá»‡n
        //   `and td.cusID = car.CusID` kĂ¨m chĂº thĂ­ch *"2022-05-23. Confirm vs Ms.ÄĂ´ng KH ko báº¯t buá»™c pháº£i giá»‘ng
        //   nhau"* â‡’ khĂ¡ch trĂªn phiáº¿u báº£o hĂ nh **KHĂ”NG báº¯t buá»™c** lĂ  chá»§ xe. GhĂ©p xe **CHá»ˆ theo `CarID`**.
        // ===== đŸ”´ #369 GUARD DUYá»†T BCBH theo "láº§n thay PHá»¤ TĂ™NG CHĂNH gáº§n nháº¥t" =====
        // Nguá»“n: `BizCarSv.WarrantyReport.cs` â€” `ROWarrantyReport_Approve_Check_CreatedDate_OtherROActualDeliveryDate`
        //   (7120) vĂ  biáº¿n thá»ƒ `â€¦DeliveryDate2` (7276). Báº£n á»Ÿ 7015 lĂ  **khá»‘i comment â‡’ luáº­t ÄĂƒ CHáº¾T** (lá»‡ #305).
        //
        // đŸ”´ HAI BIáº¾N THá»‚ Äá»€U LIVE, vĂ  Ä‘iá»u kiá»‡n **NGÆ¯á»¢C CHIá»€U NHAU** â€” chá»n theo loáº¡i BCBH:
        //   â€¢ `XM`/`W` (5839) vĂ  `SB`/`W` (6019) â†’ báº£n **2**: tá»« chá»‘i khi phá»¥ tĂ¹ng chĂ­nh Ä‘Æ°á»£c thay
        //     **TRONG VĂ’NG 6 thĂ¡ng** VĂ€ xe má»›i cháº¡y **DÆ¯á»I 10.000 km**. Ă nghÄ©a: láº§n thay trÆ°á»›c cĂ²n
        //     trong háº¡n báº£o hĂ nh cá»§a chĂ­nh nĂ³, khĂ´ng cho khai láº¡i.
        //   â€¢ `PT`/`S` (6065) â†’ báº£n **1**: tá»« chá»‘i khi phá»¥ tĂ¹ng chĂ­nh Ä‘Æ°á»£c thay **QUĂ 6 thĂ¡ng** hoáº·c xe Ä‘Ă£
        //     cháº¡y **TRĂN 10.000 km**. Ă nghÄ©a: báº£o hĂ nh PHá»¤ TĂ™NG chá»‰ cĂ²n hiá»‡u lá»±c trong háº¡n Ä‘Ă³.
        //   â‡’ ÄĂ¢y **khĂ´ng pháº£i mĂ¢u thuáº«n**: hai cháº¿ Ä‘á»™ báº£o hĂ nh khĂ¡c nhau trĂªn cĂ¹ng má»™t má»‘c 6 thĂ¡ng /
        //     10.000 km. **Port chung má»™t luáº­t cho cáº£ hai lĂ  sai Ä‘Ăºng má»™t ná»­a sá»‘ há»“ sÆ¡.**
        //
        // đŸ”´ NHĂNH CHáº¾T trong báº£n 2 (giá»¯ 1:1 nhÆ°ng pháº£i biáº¿t): nguá»“n viáº¿t
        //   `if (kmDiff < 10000 && trong6Thang) { if (trong6Thang) {â€¦throwâ€¦} if (kmDiff < 10000) {â€¦throwâ€¦} }`
        //   â‡’ `if` trong cĂ¹ng LUĂ”N Ä‘Ăºng nĂªn luĂ´n nĂ©m trÆ°á»›c; lá»—i *"Xe cháº¡y chÆ°a Ä‘Æ°á»£c 10.000 KMâ€¦"* cá»§a nhĂ¡nh
        //     thá»© hai **KHĂ”NG BAO GIá»œ hiá»‡n ra Ä‘Æ°á»£c**. NgÆ°á»i dĂ¹ng chá»‰ tháº¥y lĂ½ do 6 thĂ¡ng.
        //
        // â ï¸ Truy váº¥n tĂ¬m RO gáº§n nháº¥t cháº¡y trĂªn **DB Main** vĂ  **KHĂ”NG lá»c Ä‘áº¡i lĂ½** â€” cá»‘ Ă½: *"Check theo VIN
        //   khĂ´ng phĂ¢n biá»‡t Ä‘áº¡i lĂ½"*. Lá»c thĂªm Ä‘áº¡i lĂ½ sáº½ bá» sĂ³t láº§n thay á»Ÿ Ä‘áº¡i lĂ½ khĂ¡c.
        // â ï¸ NĂ³ lĂ  `select top 1 â€¦ order by sr.ActualDeliveryDate desc` â€” **cĂ³** `order by`, nĂªn KHĂ”NG thuá»™c
        //   nhĂ³m "top 1 khĂ´ng táº¥t Ä‘á»‹nh"; cá»™t `order` náº±m trong danh sĂ¡ch select, chá»‰ khĂ´ng Ä‘á»©ng Ä‘áº§u.
        // đŸ“Œ Äá»‘i chiáº¿u 2 mĂ¡y: md5 Cáº¢ FILE **khĂ¡c nhau** (laptop `ba1fb715` / 150 `19b741ca`) nhÆ°ng md5 **vĂ¹ng
        //   7120-7440** giá»‘ng há»‡t (`42a367f1`) â‡’ khĂ¡c biá»‡t náº±m ngoĂ i guard, port an toĂ n.
        // ===== đŸ”´đŸ”´đŸ”´ #776 BA Báº¢N `Ser_ROWarrantyReport_Update*` â€” Báº¢N Má»I NHáº¤T Láº I LĂ€ Báº¢N CHáº¾T =====
        // `BizCarSv.WarrantyReport.cs`: `_Update` `:3908-4173` md5 `3e19693a` (243 dĂ²ng, `Raise` = **0**) Â·
        // `_Update_V2` `:4174-4615` md5 `b2b65bbc` (405 dĂ²ng, `Raise` = 7) Â·
        // `_Update_V2_**New20230220**` `:4616-5101` md5 `1088d8d3` (**447 dĂ²ng**, `Raise` = 6).
        // WS gá»i **`_Update`** vĂ  **`_Update_V2`** â€” **KHĂ”NG gá»i** báº£n `_New20230220`.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N CĂ“ Háº¬U Tá» NGĂ€Y Má»I NHáº¤T (2023-02-20) KHĂ”NG ÄÆ¯á»¢C AI Gá»ŒI â‡’ CHáº¾T**
        //   ÄĂ¢y lĂ  **chiá»u ngÆ°á»£c** cá»§a bĂ i há»c á»Ÿ #372 (á»Ÿ Ä‘Ă³ `HTCMobileTVO_GetServiceReminders_**20210603**` má»›i lĂ  báº£n Sá»NG
        //   cĂ²n báº£n tráº§n Ä‘Ă£ cháº¿t). â‡’ **Háº­u tá»‘ ngĂ y KHĂ”NG cho biáº¿t báº£n nĂ o sá»‘ng** â€” chá»‰ `_biz.<tĂªn>(` trong WS má»›i cho biáº¿t.
        //   ÄĂ£ gáº·p cáº£ hai chiá»u nĂªn tá»« nay pháº£i coi háº­u tá»‘ ngĂ y lĂ  **thĂ´ng tin trung tĂ­nh**.
        // đŸ”´đŸ”´ **VĂ€ Báº¢N CHáº¾T KHAI TĂN Cá»¦A Báº¢N Sá»NG**: `strFunctionName = "Ser_ROWarrantyReport_Update_**V2**"` â€”
        //   **trĂ¹ng y há»‡t** báº£n `_V2` Ä‘ang cháº¡y. â‡’ Náº¿u mai nĂ y ai repoint WS sang báº£n má»›i, **log khĂ´ng há» thay Ä‘á»•i**
        //   â‡’ khĂ´ng cĂ³ cĂ¡ch nĂ o biáº¿t há»‡ Ä‘ang cháº¡y báº£n nĂ o. CĂ¹ng há» nhĂ£n-log-nĂ³i-dá»‘i á»Ÿ #741/#744/#755/#770/#775.
        //
        // đŸ•“đŸ•“ **Báº¢N CHáº¾T Äá»NH Má» 13 TRÆ¯á»œNG MĂ€ HIá»†N KHĂ”NG ÄÆ¯á»œNG NĂ€O GHI ÄÆ¯á»¢C**
        //   DIFF `_V2` â†’ `_V2_New20230220` cho tháº¥y báº£n má»›i thĂªm **13 tham sá»‘**, chia hai nhĂ³m cĂ³ chĂº thĂ­ch sáºµn:
        //     `// // KhĂ¡ch HĂ ng` : `strCusMobile` Â· `strCusTaxCode`
        //     `// // Xe`         : `strModelID` Â· `strPlateNo` Â· `strFrameNo` Â· `strEngineNo` Â· `strColorCode` Â·
        //                          `strTradeMarkCode` Â· `strBatteryNo` Â· `strSerialNo` Â·
        //                          `strWarrantyRegistrationDate` Â· `strWarrantyExpiresDate` Â· `strWarrantyKM`
        //   â‡’ Ă Ä‘á»‹nh rĂµ rĂ ng: cho phĂ©p **sá»­a thĂ´ng tin xe vĂ  khĂ¡ch ngay trĂªn bĂ¡o cĂ¡o báº£o hĂ nh**. TĂ­nh nÄƒng Ä‘Ă£ viáº¿t xong
        //     tá»« **2023-02-20** vĂ  **chÆ°a bao giá» Ä‘Æ°á»£c báº­t** â€” chá»‰ thiáº¿u Ä‘Ăºng má»™t dĂ²ng repoint á»Ÿ táº§ng WS.
        //   â‡’ Ghi thĂ nh **ná»£ cĂ³ Ä‘iá»u kiá»‡n kĂ­ch hoáº¡t** (cĂ¹ng loáº¡i vá»›i #757: hai khá»‘i `Table1` chá» hoĂ¡n Ä‘á»•i).
        //
        // đŸ”´đŸ”´ **Báº¢N `_Update` (KHĂ”NG V2) VáºªN LIVE VĂ€ VáºªN `Raise` = 0** â€” láº·p láº¡i Ä‘Ăºng khuĂ´n #774 (`_Create`) vĂ  #775
        //   (`_ItemStatus_Update`). Ba cáº·p liĂªn tiáº¿p trong **cĂ¹ng má»™t file**, cĂ¹ng má»™t hĂ¬nh dáº¡ng:
        //     báº£n tráº§n **khĂ´ng guard** + báº£n `_V2`/`_20220218` **cĂ³ guard**, vĂ  **cáº£ hai Ä‘á»u nháº­n lá»i gá»i**.
        //   đŸ“Œ Ba láº§n â‡’ theo luáº­t "láº§n thá»© ba thĂ¬ Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG": trong `WarrantyReport.cs`, hĂ m lĂ m Ä‘Ăºng lĂ 
        //     **báº£n `_V2` cá»§a chĂ­nh tá»«ng cáº·p** â€” tá»©c báº£n vĂ¡ Ä‘Ă£ tá»“n táº¡i Ä‘á»§ ba láº§n, **nhÆ°ng chÆ°a láº§n nĂ o táº¯t Ä‘Æ°á»ng cÅ©**.
        //     Váº­y váº¥n Ä‘á» cá»§a cá»¥m báº£o hĂ nh khĂ´ng pháº£i "thiáº¿u guard" mĂ  lĂ  **khĂ´ng cĂ³ ai Ä‘Ă³ng cá»­a sau**.
        // đŸ“Œ Mini: `PUT /api/warrantyclaims/{id}` port theo báº£n `_V2` (Ä‘Æ°á»ng Ä‘ang sá»‘ng, cĂ³ guard) vĂ  **má»Ÿ sáºµn 13 trÆ°á»ng**
        //   cá»§a báº£n `_New20230220` â€” Ä‘Ă¡nh dáº¥u rĂµ lĂ  **vÆ°á»£t trÆ°á»›c nguá»“n cĂ³ chá»§ Ă½**, kĂ¨m cá» giáº£i thĂ­ch.
        // ===== âªâªâª #777 `Ser_ROWarrantyReport_Delete_New20191121` â€” HĂ€M XOĂ LĂ€M ÄĂNG TOĂ€N DIá»†N =====
        // `BizCarSv.WarrantyReport.cs:12062-12317` md5 `387720ce` (233 dĂ²ng active). `Raise` = **3**, `this.Check*` = **1**.
        //
        // âªâªâª **PHáº¢N VĂ Dá»¤ Dá»¨T ÄIá»‚M CHO #754 VĂ€ #772: "XOĂ TRÆ¯á»C â€” KIá»‚M SAU" LĂ€ Lá»–I, KHĂ”NG PHáº¢I KHUĂ”N Cá»¦A Táº¦NG**
        //   Thá»© tá»± tháº­t trong hĂ m nĂ y: `this.CheckExistROWarrantyReport(...)` (**dĂ²ng 48**) â†’ ba `throw` (dĂ²ng 56/66/74)
        //   â†’ **rá»“i má»›i** nÄƒm cĂ¢u `delete` (dĂ²ng 123-151) â†’ ba `ExecQuery` trĂªn `_dbMain`/`_dbWH`/`_dbDealer` (170/175/182).
        //   â‡’ **Guard cháº¡y TRÆ¯á»C má»i thao tĂ¡c ghi.** CĂ¹ng táº§ng, cĂ¹ng file há» hĂ ng, cĂ¹ng kiá»ƒu "xoĂ¡ báº£n ghi cĂ³ rĂ ng buá»™c
        //     nghiá»‡p vá»¥" â€” mĂ  `Ser_ReceptionF_DeleteX` (#772) vĂ  `SP_SharePartUpdate` (#754) láº¡i **xoĂ¡ xong má»›i há»i**.
        //   â‡’ Ăp luáº­t "Ä‘i tĂ¬m má»™t hĂ m lĂ m ÄĂNG": **tĂ¬m Ä‘Æ°á»£c**, vĂ  nĂ³ náº±m ngay trong cĂ¹ng há»‡ â‡’ hai hĂ m kia lĂ  **Lá»–I**.
        //
        // âªâª **GUARD TRáº NG THĂI Äáº¦Y Äá»¦ â€” VĂ€ TĂ”I SUĂT BĂO THIáº¾U**
        //   Äá»c lÆ°á»›t danh sĂ¡ch mĂ£ lá»—i (`â€¦_NotDelete_**Sent**`, `â€¦_NotDelete_**Accept**`) thĂ¬ tÆ°á»Ÿng chá»‰ cháº·n hai tráº¡ng thĂ¡i,
        //   vĂ  `CONF` (*"Chá» duyá»‡t // ÄĂ£ gá»­i HMC, chá» HMC duyá»‡t"* â€” báº£ng háº±ng á»Ÿ #775) **bá»‹ bá» lá»t**. Äá»c Ä‘iá»u kiá»‡n tháº­t:
        //     `if (strStatus.Equals(â€¦Status.**Sent**) || strStatus.Equals(â€¦Status.**Confirmed**)) throw â€¦_NotDelete_Sent;`
        //     `if (strStatus.Equals(â€¦Status.**Accepted**)) throw â€¦_NotDelete_Accept;`
        //   â‡’ **CĂ“** cháº·n `CONF`. Ba tráº¡ng thĂ¡i bá»‹ cháº·n: `SENT` Â· `CONF` Â· `ACCE`. Hai tráº¡ng thĂ¡i cho xoĂ¡: `REJ` (bá»‹ HMC
        //     tá»« chá»‘i â€” xoĂ¡ Ä‘á»ƒ lĂ m láº¡i) vĂ  `REVERT` â‡’ **há»£p lĂ½ vá» nghiá»‡p vá»¥**.
        //   đŸ”´ Äiá»ƒm tháº­t cĂ²n láº¡i: **má»™t mĂ£ lá»—i gĂ¡nh hai tráº¡ng thĂ¡i** â€” `â€¦_NotDelete_**Sent**` nĂ©m cho cáº£ `CONF` â‡’ ngÆ°á»i dĂ¹ng
        //     á»Ÿ tráº¡ng thĂ¡i "Ä‘Ă£ gá»­i HMC chá» duyá»‡t" nháº­n thĂ´ng bĂ¡o nĂ³i lĂ  "Ä‘Ă£ gá»­i" â‡’ nhĂ£n **háº¹p hÆ¡n** Ä‘iá»u kiá»‡n (nháº¹ hÆ¡n
        //     #741/#755 nhÆ°ng cĂ¹ng há»).
        //
        // đŸ”´ **`strFunctionName = "Ser_ROWarrantyReport_Delete"` â€” Rá»¤NG Háº¬U Tá» `_New20191121`** (há» #772). Nháº¹: grep cho tháº¥y
        //   **khĂ´ng cĂ³** hĂ m nĂ o tĂªn tráº§n nhÆ° váº­y trong `TERP.BizCarSv` â‡’ log **má»** chá»© khĂ´ng láº«n (khĂ¡c #775 â€” á»Ÿ Ä‘Ă³ tĂªn
        //   trĂ¹ng má»™t hĂ m cĂ³ tháº­t).
        // âª **XOĂ Äá»¦ NÄ‚M Báº¢NG, TRĂN Cáº¢ BA CSDL**: `Ser_ROWarrantyReportTransaction` Â· `â€¦ServiceItems` Â· `â€¦PartItems` Â·
        //   `Ser_ROAttachment` (alias `swa`) Â· `Ser_ROWarrantyReport` â€” cĂ¹ng má»™t chuá»—i SQL cháº¡y láº§n lÆ°á»£t trĂªn `_dbMain`,
        //   `_dbWH`, `_dbDealer` â‡’ khĂ´ng sĂ³t báº£ng con, khĂ´ng lá»‡ch CSDL. KhuĂ´n sáº¡ch nháº¥t cá»§a cá»¥m báº£o hĂ nh.
        // đŸ“Œ Mini: `DELETE /api/warrantyclaims/{id}` giá»¯ **Ä‘Ăºng thá»© tá»± guard-trÆ°á»›c-xoĂ¡-sau** vĂ  xoĂ¡ Ä‘á»§ cĂ¡c báº£ng con.
        // ===== đŸ”´đŸ”´đŸ”´ #780 `Ser_ROWarrantyReport_HTCConfirm` vs `_HTCReject` â€” Cáº¶P DUYá»†T/Tá»ª CHá»I Lá»†CH PHáº M VI =====
        // `WarrantyReport.cs:8905-9148` md5 `d289dc02` (221 dĂ²ng) Â· `:11822-12061` md5 `d9e1d44f` (218 dĂ²ng).
        // Cáº£ hai: `Raise` = 1, `this.Check*` = 1 (`CheckExistROWarrantyReport(â€¦ //Nghiá»‡p vá»¥ HTC)`), ghi trĂªn **ba** CSDL.
        //
        // đŸ”´đŸ”´đŸ”´ **PHáº M VI TRáº NG THĂI Äáº¦U VĂ€O Lá»†CH NHAU â€” VĂ€ Lá»†CH THEO CHIá»€U KHĂ”NG QUAY Láº I ÄÆ¯á»¢C** (luáº­t #404)
        //   `_HTCConfirm`: `if (!StringEqual(strWarrantyStatus, Status.**Sent**)) throw â€¦_HTCConfirm_InvalidWarrantyStatus;`
        //     â‡’ **chá»‰** duyá»‡t Ä‘Æ°á»£c khi Ä‘ang `SENT`.
        //   `_HTCReject` : `if (!strStatus.Equals(Status.**Sent**) && !strStatus.Equals(Status.**Confirmed**)) throw â€¦;`
        //     â‡’ tá»« chá»‘i Ä‘Æ°á»£c khi `SENT` **hoáº·c** `CONF`.
        //   â‡’ GhĂ©p láº¡i thĂ nh sÆ¡ Ä‘á»“ chuyá»ƒn tráº¡ng thĂ¡i:
        //       `SENT â†’ CONF` (duyá»‡t)  Â·  `SENT â†’ REJ` (tá»« chá»‘i)  Â·  `CONF â†’ REJ` (**huá»· duyá»‡t** â€” cá»‘ Ă½ cho phĂ©p)
        //     nhÆ°ng **`REJ â†’ CONF` KHĂ”NG cĂ³**: `_HTCConfirm` khĂ´ng nháº­n `REJ`.
        //   â‡’ **Sau khi HTC tá»« chá»‘i, hai hĂ m nĂ y khĂ´ng cho quay láº¡i.** Náº¿u tá»« chá»‘i nháº§m thĂ¬ pháº£i Ä‘i Ä‘Æ°á»ng khĂ¡c
        //     (hoáº·c sá»­a tay CSDL) â€” vĂ  trong pháº¡m vi cáº·p hĂ m nĂ y thĂ¬ **khĂ´ng cĂ³ Ä‘Æ°á»ng nĂ o**.
        //   đŸ“Œ ÄĂ¢y lĂ  kiá»ƒu lá»‡ch pháº¡m vi **cĂ³ chá»§ Ă½ má»™t ná»­a**: má»Ÿ thĂªm `CONF` cho nhĂ¡nh tá»« chá»‘i lĂ  quyáº¿t Ä‘á»‹nh rĂµ rĂ ng,
        //     nhÆ°ng chiá»u ngÆ°á»£c láº¡i thĂ¬ khĂ´ng ai má»Ÿ â‡’ cáº§n Ä‘á»c **cáº£ cáº·p** má»›i tháº¥y, Ä‘á»c riĂªng tá»«ng hĂ m thĂ¬ cáº£ hai Ä‘á»u "há»£p lĂ½".
        //
        // âªâª **KIá»‚M TRA Ă‚M TĂNH â€” HAI Lá»I VIáº¾T SO SĂNH LĂ€ TÆ¯Æ NG ÄÆ¯Æ NG**
        //   `_HTCConfirm` dĂ¹ng `StringUtils.StringEqual(a, b)`, `_HTCReject` dĂ¹ng `strStatus.Equals(...)` â‡’ thoáº¡t nghÄ©
        //   má»™t bĂªn phĂ¢n biá»‡t hoa/thÆ°á»ng má»™t bĂªn khĂ´ng â‡’ dá»¯ liá»‡u lÆ°u `'sent'` thÆ°á»ng sáº½ lá»‡ch nhau.
        //   Má»Ÿ thĂ¢n (`CommonUtils/CommonUtils.cs:372`): `StringEqual(obj1, obj2)` = `string.Equals(Convert.ToString(obj1),
        //   Convert.ToString(obj2))` â‡’ **cÅ©ng phĂ¢n biá»‡t hoa/thÆ°á»ng**, chá»‰ khĂ¡c á»Ÿ chá»— an toĂ n vá»›i `DBNull`.
        //   â‡’ **TÆ°Æ¡ng Ä‘Æ°Æ¡ng**. (Báº£n cĂ³ `bIgnoreCase` lĂ  overload khĂ¡c, khĂ´ng Ä‘Æ°á»£c dĂ¹ng á»Ÿ Ä‘Ă¢y.) KhĂ´ng pháº£i bug.
        //
        // đŸ”´đŸ”´ **Cáº¢ HAI Äá»€U KHĂ”NG Cáº¬P NHáº¬T TRáº NG THĂI Háº NG Má»¤C CON**
        //   Trong cáº£ hai hĂ m, khá»‘i cáº­p nháº­t `Ser_ROWarrantyReportServiceItems` **bá»‹ comment trá»n**:
        //     `-- set WarrantyStatus = N'CONF'` / `-- update Ser_ROWarrantyReportServiceItems`   (báº£n Confirm)
        //     `--set WarrantyStatus = N'REJ'`  / `--update Ser_ROWarrantyReportServiceItems`     (báº£n Reject)
        //   â‡’ Duyá»‡t/tá»« chá»‘i **chá»‰ Ä‘á»•i tráº¡ng thĂ¡i á»Ÿ BĂO CĂO**, cĂ¡c **háº¡ng má»¥c dá»‹ch vá»¥ váº«n giá»¯ tráº¡ng thĂ¡i cÅ©**.
        //   âª Hai báº£n comment **giá»‘ng nhau** â‡’ theo láº­p luáº­n Ä‘á»‘i xá»©ng (#749) lĂ  **chá»§ Ă½**, khĂ´ng pháº£i bá» sĂ³t má»™t phĂ­a.
        //     NhÆ°ng nĂ³ giáº£i thĂ­ch má»™t Ä‘iá»u quan trá»ng: **tráº¡ng thĂ¡i háº¡ng má»¥c vĂ  tráº¡ng thĂ¡i bĂ¡o cĂ¡o cĂ³ thá»ƒ lá»‡ch nhau**,
        //     nĂªn má»i bĂ¡o cĂ¡o Ä‘á»c theo `WarrantyStatus` cá»§a **háº¡ng má»¥c** sáº½ khĂ´ng khá»›p vá»›i tráº¡ng thĂ¡i bĂ¡o cĂ¡o.
        // đŸ”´ Ghi chĂº `// Update in **DatA** WH` / `// Update in **DatA** Dealer` á»Ÿ báº£n Confirm (báº£n Reject viáº¿t `Data`)
        //   â€” chĂ©p tay, giá»¯ nguyĂªn vÄƒn.
        // đŸ“Œ Mini: hai endpoint dÆ°á»›i Ä‘Ă¢y giá»¯ **Ä‘Ăºng pháº¡m vi tráº¡ng thĂ¡i cá»§a tá»«ng nhĂ¡nh** vĂ  **nĂ³i rĂµ** ráº±ng `REJ` lĂ  ngĂµ cá»¥t.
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
            // Nguá»“n nháº­n Cáº¢ SENT láº«n CONF â€” rá»™ng hÆ¡n nhĂ¡nh duyá»‡t Ä‘Ăºng má»™t tráº¡ng thĂ¡i.
            // #1210: cĂ¹ng sá»­a nhÆ° htc-confirm â€” so/ghi theo tu vung tieng Anh duy nhat cua he thong.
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

        // merge: gá»¡ route trĂ¹ng: app.MapDelete("/api/warrantyclaims/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        app.MapPut("/api/warrantyclaims/{id:long}", async (long id, WarrantyClaimPutDto dto, AppDbContext db, ITenantContext t) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (claim is null) return Results.NotFound(new { id });
            // Guard tráº¡ng thĂ¡i: giá»‘ng #775 â€” báº£n cĂ³ guard chá»‰ cho sá»­a á»Ÿ PEND / REVERT.
            var st = (claim.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            if (st != "PEND" && st != "REVERT")
                return Results.BadRequest(new { error = "WarrantyStatus khĂ´ng cho phĂ©p sá»­a.", currentStatus = st, allowed = new[] { "PEND", "REVERT" } });
            if (dto.CusName != null) claim.CusName = dto.CusName;
            if (dto.CusAddress != null) claim.CusAddress = dto.CusAddress;
            if (dto.CusTel != null) claim.CusTel = dto.CusTel;
            if (dto.Description != null) claim.Description = dto.Description;
            if (dto.HtcNote != null) claim.HtcNote = dto.HtcNote;
            // đŸ•“ 13 trÆ°á»ng dÆ°á»›i Ä‘Ă¢y chá»‰ cĂ³ á»Ÿ báº£n `_V2_New20230220` â€” báº£n CHáº¾T. Mini má»Ÿ sáºµn, CĂ“ CHá»¦ Ă.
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
                deadVersionLogsLiveVersionName = "ban chet khai strFunctionName = Ser_ROWarrantyReport_Update_V2 â€” trung ten ban dang chay => repoint WS xong thi log KHONG doi, khong biet dang chay ban nao",
                deadVersionOpens13Fields = "ban chet them 13 tham so co chu thich san: // Khach Hang (CusMobile, CusTaxCode) va // Xe (ModelID, PlateNo, FrameNo, EngineNo, ColorCode, TradeMarkCode, BatteryNo, SerialNo, WarrantyRegistrationDate, WarrantyExpiresDate, WarrantyKM) => tinh nang viet xong tu 2023-02-20, chua bao gio duoc bat",
                thirdLegacyPathWithoutGuard = "ban _Update (khong V2) van LIVE va van Raise=0 â€” lan thu BA trong cung file sau #774 (_Create) va #775 (_ItemStatus_Update): ban va da co du ba lan nhung CHUA LAN NAO tat duong cu",
                miniOpensAhead = "Mini mo san cac truong cua ban chet â€” VUOT TRUOC nguon CO CHU Y, dem trong fieldsFromDeadVersionUsed",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyclaims/{id:long}/approve-check", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });

            var violations = new List<object>();
            void Deny(string code, string desc, object? ctx = null) => violations.Add(new { code, desc, ctx });

            if (string.IsNullOrWhiteSpace(c.Km)) Deny("InvalidKM", "Sá»‘ Km cá»§a BCBH trá»‘ng!");
            // `ROWarrantyReport_Approve_Check` (BizCarSv.WarrantyReport.cs:3979): VIN cá»§a BCBH rá»—ng â‡’ `DMSSer_ROWarrantyReport_Approve_Check_InvalidVIN`
            // (nguá»“n cháº·n ngay Ä‘áº§u hĂ m, trÆ°á»›c khi ráº½ nhĂ¡nh theo ROWTypeCode/ROWTypeDtlCode). Mini gom vi pháº¡m thay vĂ¬ nĂ©m ngay.
            if (string.IsNullOrWhiteSpace(c.Vin)) Deny("InvalidVIN", "VIN cá»§a BCBH trá»‘ng!");

            // CĂ¢y quyáº¿t Ä‘á»‹nh cá»§a nguá»“n (WARRANTY_APPROVE_CHECK_TREE.md): kiá»ƒm con theo (ROWTypeCode, ROWTypeDtlCode). Mini gom vi pháº¡m thay vĂ¬ nĂ©m ngay.
            var tc = c.ROWTypeCode; var dc = c.ROWTypeDtlCode;
            // FinishedDate (WarrantyReport.cs:4833) â€” nhĂ¡nh XM|SB Ă— A|B|P|W vĂ  PT Ă— S: BCBH pháº£i cĂ³ ngĂ y sá»­a xong; ngĂ y gá»­i BCBH khĂ´ng quĂ¡ 7 ngĂ y sau ngĂ y sá»­a xong.
            if ((tc is "XM" or "SB" && dc is "A" or "B" or "P" or "W") || (tc == "PT" && dc == "S"))
            {
                if (c.FinishedDate is null) Deny("InvalidRO_FinishedDate", "BCBH chÆ°a cĂ³ ngĂ y sá»­a xong!");
                else if (c.FinishedDate.Value.Date.AddDays(7) < c.CreatedAt.Date) Deny("InvalidRO_FinishedDate", "NgĂ y gá»­i BCBH-NgĂ y sá»­a xong <=7!");
            }
            // CVC (WarrantyReport.cs:4963) â€” má»i nhĂ¡nh trá»« TC: BCBH pháº£i cĂ³ ÄĂNG 1 cĂ´ng viá»‡c chĂ­nh (ROWSerType = CVC) vĂ  cĂ´ng viá»‡c Ä‘Ă³ thuá»™c danh má»¥c báº£o hĂ nh.
            if (tc is "XM" or "SB" or "PT" or "BT")
            {
                var cvcItems = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                if (cvcItems.Count == 0) Deny("InvalidCVC", "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh!");
                else if (cvcItems.Count > 1) Deny("InvalidCVC", "BCBH cĂ³ nhiá»u hÆ¡n cĂ´ng viá»‡c chĂ­nh!");
                else
                {
                    var cvcCode = cvcItems[0].SerCode;
                    var master = await db.ServiceItemMsts.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.SerCode == cvcCode && (m.DealerCode == c.DealerCode || m.DealerCode == null));
                    if (master is null || master.FlagWarranty != "1") Deny("InvalidCVC", $"{cvcCode} khĂ´ng thuá»™c Mst cĂ´ng viá»‡c báº£o hĂ nh!", new { serCode = cvcCode });
                }
            }
            // Bulletin (WarrantyReport.cs:6151) â€” BT Ă— C: cĂ´ng viá»‡c chĂ­nh (CVC) pháº£i thuá»™c má»™t báº£n tin ká»¹ thuáº­t ÄANG HOáº T Äá»˜NG cĂ³ VIN cá»§a xe á»Ÿ tráº¡ng thĂ¡i P,
            // báº£n tin liá»‡t kĂª Ä‘Ăºng mĂ£ cĂ´ng viá»‡c Ä‘Ă³ (Btl_BulletinDtl.SerCode) vĂ  chÆ°a háº¿t háº¡n. Äáº¿m dĂ²ng join nhÆ° nguá»“n: 0 â‡’ InvalidCVC, >1 â‡’ InvalidCVC.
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
                if (btRows.Count == 0) Deny("InvalidCVC", "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh hoáº·c chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh theo báº£n tin ká»¹ thuáº­t!");
                else if (btRows.Count > 1) Deny("InvalidCVC", "BCBH chá»‰ cĂ³ 1 cĂ´ng viá»‡c chĂ­nh!");
                else
                {
                    if (!btRows[0].SerInBulletin) Deny("InvalidCVC", "CĂ´ng viá»‡c chĂ­nh khĂ´ng cĂ³ trong báº£n tin ká»¹ thuáº­t!");
                    if (btRows[0].Bul.DateExpired is { } exp && exp.Date < DateTime.Today) Deny("InvalidBulletin", "Sá»‘ báº£n tin ká»¹ thuáº­t háº¿t háº¡n!");
                }
            }
            // SerialNo (WarrantyReport.cs:4699) â€” XM|SB Ă— A: BCBH pháº£i cĂ³ sá»‘ seri. BatteryNo (:4721) â€” XM|SB Ă— B: pháº£i cĂ³ mĂ£ áº¯c quy.
            if ((tc is "XM" or "SB") && dc == "A" && string.IsNullOrEmpty(c.SerialNo)) Deny("InvalidSerialNo", "BCBH chÆ°a cĂ³ sá»‘ seri!");
            if ((tc is "XM" or "SB") && dc == "B" && string.IsNullOrEmpty(c.BatteryNo)) Deny("InvalidBatteryNo", "BCBH chÆ°a cĂ³ mĂ£ áº¯c quy!");
            // WarrantyExpiresDateAndWarrantyKM (:6490) â€” SB Ă— A|P|W: ngĂ y sá»­a xong <= ngĂ y háº¿t háº¡n BH cá»§a xe vĂ  Km BCBH <= Km giá»›i háº¡n BH cá»§a xe (xe tra theo CarID cá»§a BCBH).
            if (tc == "SB" && dc is "A" or "P" or "W")
            {
                var carW = string.IsNullOrEmpty(c.CarID) ? null : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == c.CarID);
                if (carW is null) Deny("InvalidCarID", "KhĂ´ng tĂ¬m tháº¥y thĂ´ng tin xe cá»§a BCBH!");
                else if (carW.WarrantyExpiresDate is null) Deny("InvalidCarID", "KhĂ´ng tĂ¬m tháº¥y ngĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe!");
                else if (carW.WarrantyKM is null) Deny("InvalidCarID", "KhĂ´ng tĂ¬m tháº¥y Km giá»›i háº¡n BH cá»§a xe!");
                else
                {
                    if (c.FinishedDate is { } fin && fin.Date > carW.WarrantyExpiresDate.Value.Date)
                        Deny("InvalidFinishedDate", "NgĂ y sá»­a xong > NgĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!");
                    if (decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmW) && kmW > carW.WarrantyKM.Value)
                        Deny("InvalidKM", "Sá»‘ Km cá»§a BCBH > Sá»‘ KM giá»›i háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!");
                }
            }
            // ServiceROTypeBDD (WarrantyReport.cs:6066) â€” SB Ă— W: sá»‘ RO Ä‘Ă£ hoĂ n thĂ nh (FNS) khĂ¡c RO cá»§a BCBH, cĂ¹ng VIN (khĂ´ng phĂ¢n biá»‡t Ä‘áº¡i lĂ½), cĂ³ cĂ´ng viá»‡c báº£o dÆ°á»¡ng Ä‘á»‹nh ká»³
            // (ROType = BDD) pháº£i >= sá»‘ láº§n báº£o dÆ°á»¡ng yĂªu cáº§u theo Km (max Maintances cá»§a Ser_MST_ROMaintanceSetting vá»›i Km <= Km BCBH).
            if (tc == "SB" && dc == "W" && !string.IsNullOrWhiteSpace(c.Km) && !string.IsNullOrWhiteSpace(c.Vin)
                && decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmBdd))
            {
                var countBdd = await (from ro in db.RepairOrders
                                      join si in db.RoServiceItems on ro.Id equals si.RoId
                                      where ro.OrgId == t.OrgId && si.OrgId == t.OrgId && ro.Vin == c.Vin && ro.Status == "FNS" && ro.RONo != c.RONo && si.ROType == "BDD"
                                      select ro.Id).Distinct().CountAsync();
                var needBdd = (await db.RoMaintanceSettings.Where(m => m.OrgId == t.OrgId && m.Km != null && m.Km <= kmBdd).Select(m => m.Maintances).ToListAsync())
                    .Select(s => int.TryParse(s, out var n) ? n : 0).DefaultIfEmpty(0).Max();
                if (countBdd < needBdd) Deny("InvalidROMaintanceSetting", "Sá»‘ lÆ°á»£t báº£o dÆ°á»¡ng (sá»‘ RO cĂ³ chá»©a loáº¡i CV lĂ  báº£o dÆ°á»¡ng Ä‘á»‹nh ká»³) < sá»‘ láº§n báº£o dÆ°á»¡ng theo Km!", new { countBdd, needBdd });
            }
            // ComplaintDiagnosticError (WarrantyReport.cs:5886) â€” XM|SB Ă— A|B|P|W: mĂ£ lá»—i phĂ n nĂ n (PN) vĂ  mĂ£ lá»—i cháº©n Ä‘oĂ¡n (CD) cá»§a BCBH pháº£i tá»“n táº¡i trong danh má»¥c
            // Ä‘Ăºng loáº¡i vĂ  Ä‘ang hoáº¡t Ä‘á»™ng. (CĂ¡c luáº­t Km/ngĂ y báº£o hĂ nh theo mĂ£ lá»—i Ä‘Ă£ bá»‹ nguá»“n COMMENT bá» tá»« 20220402 â‡’ khĂ´ng port.)
            if ((tc is "XM" or "SB") && dc is "A" or "B" or "P" or "W")
            {
                if (string.IsNullOrEmpty(c.ErrorCodePN) || !await db.RoComplaintDiagnosticErrors.AnyAsync(e => e.OrgId == t.OrgId && e.ErrorCode == c.ErrorCodePN && e.ErrorTypeCode == "PN" && e.FlagActive == "1"))
                    Deny("InvalidComplaintDiagnosticError", "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i phĂ n nĂ n!");
                if (string.IsNullOrEmpty(c.ErrorCodeCD) || !await db.RoComplaintDiagnosticErrors.AnyAsync(e => e.OrgId == t.OrgId && e.ErrorCode == c.ErrorCodeCD && e.ErrorTypeCode == "CD" && e.FlagActive == "1"))
                    Deny("InvalidComplaintDiagnosticError", "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i chuáº©n Ä‘oĂ¡n!");
            }
            // WarrantyFile / _VIN / _KM (WarrantyReport.cs:4905, ~5060, ~5120) â€” má»i nhĂ¡nh trá»« TC: áº£nh Ä‘Ă­nh kĂ¨m cá»§a RO.
            if (tc is "XM" or "SB" or "PT" or "BT")
            {
                var atts = await db.RoAttachments.Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo).AsNoTracking().ToListAsync();
                // WarrantyFile: loáº¡i báº£o hĂ nh â†’ cĂ¡c loáº¡i áº£nh Báº®T BUá»˜C (trá»« 'KHAC') pháº£i cĂ³ Ă­t nháº¥t 1 áº£nh theo ROWPTCode.
                var wt = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWTypeCode == tc && x.ROWTypeDtlCode == dc);
                if (wt is not null)
                {
                    var required = await db.ROWarrantyTypePhotos.Where(x => x.OrgId == t.OrgId && x.ROWarrantyTypeId == wt.Id && x.ROWPTCode != "KHAC").AsNoTracking().ToListAsync();
                    var missingPhotos = required.Where(p => !atts.Any(a => a.ROWPTCode == p.ROWPTCode)).Select(p => p.ROWPTCode).ToList();
                    if (missingPhotos.Count > 0) Deny("InvalidWarrantyFile", "BCBH chÆ°a Ä‘á»§ loáº¡i áº£nh!", new { missing = missingPhotos });
                }
                // WarrantyFile_VIN: Ä‘Ăºng 1 áº£nh VIN vĂ  giĂ¡ trá»‹ nháº­p (Remark) trĂ¹ng VIN cá»§a BCBH.
                if (!string.IsNullOrWhiteSpace(c.Vin))
                {
                    var vinPhotos = atts.Where(a => a.ROWPTCode == "VIN").ToList();
                    if (vinPhotos.Count == 0) Deny("InvalidWarrantyFile_VIN", "BCBH chÆ°a cĂ³ áº£nh VIN!");
                    else if (vinPhotos.Count > 1) Deny("InvalidWarrantyFile_VIN", "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh VIN!");
                    else if (!string.Equals((vinPhotos[0].Remark ?? "").Trim(), c.Vin.Trim(), StringComparison.OrdinalIgnoreCase))
                        Deny("InvalidWarrantyFile_VIN", "GiĂ¡ trá»‹ cá»§a áº£nh VIN khĂ´ng trĂ¹ng vá»›i VIN cá»§a BCBH!");
                }
                // WarrantyFile_KM: Ä‘Ăºng 1 áº£nh KM vĂ  giĂ¡ trá»‹ nháº­p trĂ¹ng Km cá»§a BCBH (Km rá»—ng Ä‘Ă£ bĂ¡o InvalidKM á»Ÿ trĂªn).
                if (!string.IsNullOrWhiteSpace(c.Km))
                {
                    var kmPhotos = atts.Where(a => a.ROWPTCode == "KM").ToList();
                    if (kmPhotos.Count == 0) Deny("InvalidWarrantyFile_KM", "BCBH chÆ°a cĂ³ áº£nh KM!");
                    else if (kmPhotos.Count > 1) Deny("InvalidWarrantyFile_KM", "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh KM!");
                    else if ((kmPhotos[0].Remark ?? "").Trim() != c.Km.Trim())
                        Deny("InvalidWarrantyFile_KM", "GiĂ¡ trá»‹ cá»§a áº£nh KM khĂ´ng trĂ¹ng vá»›i sá»‘ Km cá»§a bĂ¡o giĂ¡!");
                }
            }
            // PartIDError (:6467) â€” XM|SB Ă— P|W, PT Ă— S, TC Ă— R: BCBH pháº£i cĂ³ phá»¥ tĂ¹ng lá»—i.
            if ((((tc is "XM" or "SB") && dc is "P" or "W") || (tc == "PT" && dc == "S") || (tc == "TC" && dc == "R")) && string.IsNullOrEmpty(c.PartIDError))
                Deny("InvalidPartIDError", "BĂ¡o cĂ¡o báº£o hĂ nh chÆ°a cĂ³ phá»¥ tĂ¹ng lá»—i!");
            // WarrantyRegistrationDate (:5198) â€” SB Ă— A|B|P|W: pháº£i cĂ³ ngĂ y Ä‘Äƒng kĂ½ báº£o hĂ nh.
            if (tc == "SB" && dc is "A" or "B" or "P" or "W" && c.WarrantyRegistrationDate is null) Deny("InvalidWarrantyRegisDate", "NgĂ y ÄKBH cá»§a BCBH trá»‘ng!");
            // CreatedDateAndWarrantyRegisDateAndKM (:5212) â€” SB Ă— B: Km < 20.000 vĂ  (ngĂ y gá»­i BCBH âˆ’ ngĂ y ÄKBH) khĂ´ng quĂ¡ 360 ngĂ y.
            if (tc == "SB" && dc == "B")
            {
                if (decimal.TryParse(c.Km, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var kmB) && kmB >= 20000m)
                    Deny("InvalidKM", "Sá»‘ Km cá»§a BCBH lá»›n hÆ¡n 20,000KM!");
                if (c.WarrantyRegistrationDate is { } regB && regB.Date.AddDays(360) < c.CreatedAt.Date)
                    Deny("InvalidCreatedDateAndWarrantyRegisDate", "NgĂ y gá»­i BCBH-NgĂ y báº£o hĂ nh > 12 thĂ¡ng!");
            }

            // Phá»¥ tĂ¹ng CHĂNH cá»§a há»“ sÆ¡ (PTC) â€” nguá»“n lá»c Ä‘Ăºng loáº¡i nĂ y, khĂ´ng pháº£i má»i dĂ²ng phá»¥ tĂ¹ng.
            var ptcCodes = await db.WarrantyClaimPartItems
                .Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.RowPartType == "PTC")
                .Select(x => x.PartCode).Distinct().ToListAsync();

            // RO gáº§n nháº¥t (theo NGĂ€Y GIAO XE) cá»§a cĂ¹ng VIN cĂ³ chá»©a má»™t trong cĂ¡c PTC Ä‘Ă³.
            // KHĂ”NG lá»c Ä‘áº¡i lĂ½ â€” chá»§ Ă½ cá»§a nguá»“n. Bá» RO hiá»‡n táº¡i vĂ  cĂ¡c RO Ä‘Ă£ tá»« chá»‘i.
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
            var rule = isPartWarranty ? "PT/S â€” báº£o hĂ nh PHá»¤ TĂ™NG (báº£n 1)" : "XM|SB + W â€” báº£o hĂ nh thÆ°á»ng (báº£n 2)";

            if (other is null)
            {
                Deny("InvalidPTC", "Phá»¥ tĂ¹ng chĂ­nh cá»§a BCBH khĂ´ng Ä‘Æ°á»£c sá»­a chá»¯a gáº§n Ä‘Ă¢y!");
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
                    Deny("InvalidOtherKM", "Sá»‘ KM cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t trá»‘ng!", ctx);

                if (isPartWarranty)
                {
                    // Báº¢N 1 â€” háº¿t háº¡n thĂ¬ tá»« chá»‘i.
                    if (!within6Months)
                        Deny("InvalidCreatedDate_OtherROActualDeliveryDate",
                             "Phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ Ä‘Æ°á»£c thay tháº¿ hÆ¡n 6 thĂ¡ng trÆ°á»›c!", ctx);
                    if (kmDiff > 10000m)
                        Deny("InvalidKM", "Xe Ä‘Ă£ cháº¡y Ä‘Æ°á»£c hÆ¡n 10,000 KM tá»« khi Phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ Ä‘Æ°á»£c thay tháº¿!", ctx);
                    // WarrantyFile_KM1 (WarrantyReport.cs:5779, gá»i cuá»‘i `CreatedDate_OtherROActualDeliveryDate`): Ä‘Ăºng 1 áº£nh KM1; giĂ¡ trá»‹ nháº­p (Remark) khĂ´ng rá»—ng,
                    // lĂ  sá»‘, vĂ  báº±ng Km cá»§a RO cĂ³ phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ giao xe gáº§n nháº¥t.
                    var km1Photos = await db.RoAttachments.Where(a => a.OrgId == t.OrgId && a.RONo == c.RONo && a.ROWPTCode == "KM1").AsNoTracking().ToListAsync();
                    if (km1Photos.Count == 0) Deny("InvalidWarrantyFile_KM1", "BCBH chÆ°a cĂ³ áº£nh KM1!");
                    else if (km1Photos.Count > 1) Deny("InvalidWarrantyFile_KM1", "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh KM1!");
                    else
                    {
                        var km1Text = (km1Photos[0].Remark ?? "").Trim();
                        if (km1Text.Length == 0) Deny("InvalidWarrantyFile_KM1", "GiĂ¡ trá»‹ cá»§a áº£nh KM1 khĂ´ng Ä‘Æ°á»£c trá»‘ng!");
                        else if (!decimal.TryParse(km1Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var km1Val))
                            Deny("InvalidWarrantyFile_KM1", "GiĂ¡ trá»‹ cá»§a áº£nh KM1 pháº£i lĂ  chá»¯ sá»‘!");
                        else if (!decimal.TryParse(other.Km, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var otherKmVal) || km1Val != otherKmVal)
                            Deny("InvalidWarrantyFile_KM1", "GiĂ¡ trá»‹ cá»§a áº£nh KM1 khĂ´ng trĂ¹ng vá»›i sá»‘ KM cá»§a bĂ¡o giĂ¡ cĂ³ chá»©a phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ giao xe gáº§n nháº¥t!", ctx);
                    }
                }
                else
                {
                    // Báº¢N 2 â€” CĂ’N trong háº¡n cá»§a láº§n thay trÆ°á»›c thĂ¬ tá»« chá»‘i. Äiá»u kiá»‡n lĂ  phĂ©p VĂ€.
                    if (!string.IsNullOrWhiteSpace(other.Km) && kmThen > kmNow)
                        Deny("InvalidOtherKM", "Sá»‘ KM cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t lá»›n hÆ¡n sá»‘ KM cá»§a BCBH!", ctx);

                    if (kmDiff < 10000m && within6Months)
                    {
                        // Nguá»“n cĂ²n má»™t nhĂ¡nh KM ngay sau Ä‘Ă¢y nhÆ°ng KHĂ”NG BAO GIá»œ tá»›i Ä‘Æ°á»£c (xem chĂº thĂ­ch trĂªn).
                        Deny("InvalidCreatedDate_OtherROActualDeliveryDate",
                             "Phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ Ä‘Æ°á»£c thay tháº¿ trong 6 thĂ¡ng gáº§n Ä‘Ă¢y!", ctx);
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
                ruleNote = "Hai luáº­t NGÆ¯á»¢C CHIá»€U: PT/S tá»« chá»‘i khi ÄĂƒ QUĂ 6 thĂ¡ng; XM|SB+W tá»« chá»‘i khi CĂ’N TRONG 6 thĂ¡ng.",
                deadBranchNote = "Báº£n 2 cá»§a nguá»“n cĂ³ nhĂ¡nh lá»—i KM khĂ´ng bao giá» cháº¡y tá»›i (if lá»“ng luĂ´n Ä‘Ăºng) â€” "
                    + "ngÆ°á»i dĂ¹ng chá»‰ nháº­n Ä‘Æ°á»£c lĂ½ do 6 thĂ¡ng.",
                dealerScopeNote = "TĂ¬m RO gáº§n nháº¥t theo VIN trĂªn toĂ n há»‡, KHĂ”NG lá»c Ä‘áº¡i lĂ½ â€” chá»§ Ă½ cá»§a nguá»“n.",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #894 â€” `Rpt_DMSSer_Warranty_MainPart_New20230417` (bĂ¡o cĂ¡o PT chĂ­nh Ä‘Ă£ duyá»‡t báº£o hĂ nh) â€” **1438/`2800 (51,5%)**
        // `BizCarSv.Report.Special.Warranty.cs:3550` (vá») + thĂ¢n tháº­t `â€¦MainPartX_New20230417` á»Ÿ
        // `BizCarSv.ZTemp.cs:719` (dĂ¹ng nhĂ¡nh dá»± phĂ²ng â€” khĂ´ng cĂ²n hĂ m cĂ¹ng tĂªn gáº§n Ä‘Ă³ Ä‘á»ƒ neo má»‘c cuá»‘i chuáº©n, Ä‘Ă£
        // xĂ¡c nháº­n qua khá»›p cáº¥u trĂºc vá»›i báº£n liá»n trÆ°á»›c `MainPartX` khĂ´ng háº­u tá»‘ táº¡i `:529`). HĂ ng Ä‘á»£i **29**.
        //
        // đŸ†đŸ”´ **TĂI XUáº¤T HIá»†N ÄĂNG NGUYĂN LĂ #301 á» Má»˜T BĂO CĂO KHĂC â€” "NĂ‚NG Cáº¤P 2023-04-17" = Äá»”I NGUá»’N
        // FrameNo/WarrantyRegistrationDate Tá»ª Báº¢NG XE (MASTER) SANG Lá»†NH Sá»¬A CHá»®A (Báº¢N CHá»¤P)**: so hai báº£n
        // (`MainPartX` cÅ© vs `â€¦_New20230417`, khĂ¡c NHAU Ä‘Ăºng hai chá»—):
        //     CÅ©:  `,sc.FrameNo` Â· `,sc.WarrantyRegistrationDate` (Ä‘á»c tháº³ng `ser_Car sc`)
        //     Má»›i: `,ro.FrameNo` Â· `,ro.WarrantyRegistrationDate` (thĂªm `left join Ser_RO ro on srr.ROID = ro.ROID`)
        //   â‡’ ÄĂºng nguyĂªn lĂ½ #301 (sá»­a há»“ sÆ¡ xe HĂ”M NAY khĂ´ng Ä‘Æ°á»£c lĂ m Ä‘á»•i bĂ¡o cĂ¡o báº£o hĂ nh Ä‘Ă£ duyá»‡t cá»§a NÄ‚M
        //   NGOĂI) â€” **xĂ¡c nháº­n Ä‘Ă¢y lĂ  máº«u láº·p láº¡i cĂ³ chá»§ Ä‘Ă­ch cá»§a tĂ¡c giáº£ nguá»“n qua Ä‘á»£t 2023-04-17**, khĂ´ng pháº£i
        //   má»™t láº§n chá»‰nh Ä‘Æ¡n láº» (chĂº thĂ­ch nguyĂªn vÄƒn táº¡i #874: háº­u tá»‘ nĂ y xuáº¥t hiá»‡n á»Ÿ **23 hĂ m** cĂ¹ng Ä‘á»£t).
        // â ï¸ **Rá»¦I RO CHO Äá»€ NGHá» CÅ¨**: `left join Ser_RO ro on srr.ROID = ro.ROID` â€” náº¿u `srr.ROID` rá»—ng/NULL á»Ÿ
        //   nhá»¯ng Ä‘á» nghá»‹ báº£o hĂ nh táº¡o TRÆ¯á»C KHI cá»™t `ROID` Ä‘Æ°á»£c ghi nháº­n Ä‘áº§y Ä‘á»§, `ro` lĂ  NULL â‡’ `FrameNo`/
        //   `WarrantyRegistrationDate` tráº¯ng trÆ¡n, trong khi báº£n CÅ¨ (Ä‘á»c `sc` qua `CarID`) váº«n cĂ²n hiá»ƒn thá»‹ Ä‘Æ°á»£c.
        //   â‡’ Báº£n má»›i ÄĂNG hÆ¡n cho Ä‘á» nghá»‹ má»›i nhÆ°ng CĂ“ THá»‚ kĂ©m hÆ¡n cho Ä‘á» nghá»‹ cÅ© thiáº¿u `ROID` â€” chÆ°a Ä‘o Ä‘Æ°á»£c tá»‰ lá»‡
        //   NULL tháº­t trĂªn dá»¯ liá»‡u sáº£n xuáº¥t nĂªn ghi Rá»¦I RO, khĂ´ng kháº³ng Ä‘á»‹nh lĂ  bug (#362/#364).
        // âª `Amount_Part = Factor*Price*Quantity + Factor*Price*Quantity*VAT*0.01` = Ä‘Ăºng cĂ´ng thá»©c VAT-gá»“m-thuáº¿
        //   (há» `*0.01` Ä‘Ăºng, khĂ´ng dĂ­nh bug `/100` cá»§a #860).
        // âª `(srrpi.FlagMainPart = '1' or srrpi.ROWPartType = 'PTC')` â€” lá»c Ä‘Ăºng PT CHĂNH, khá»›p taxonomy Ä‘Ă£ ghi á»Ÿ
        //   entity `WarrantyClaimPartItem` (`RowPartType`, `FlagMainPart`).
        // đŸ“Œ Mini: `GET /api/warrantyclaims/report/main-part` â€” Ä‘á»c snapshot RO nhÆ° báº£n `_New20230417`, vĂ  THĂM
        // (cáº£i tiáº¿n, khĂ´ng pháº£i nguá»“n) fallback sang `ServiceCar` qua `CarID` khi RO khĂ´ng tĂ¬m tháº¥y, Ä‘á»ƒ giáº£m rá»§i ro
        // vá»«a ghi á»Ÿ trĂªn â€” cĂ³ gáº¯n cá» `frameNoSource` Ä‘á»ƒ phĂ¢n biá»‡t rĂµ nguá»“n dá»¯ liá»‡u má»—i dĂ²ng.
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
            // #981: nguá»“n cĂ²n ná»‘i `Ser_MST_Model` theo `sc.ModelID` (Model/ProductionCode/ModelName) vĂ 
            // `Mst_VINModelOrginal` theo 4-5 kĂ½ tá»± Ä‘áº§u VIN (`Model_CarSv`/`OrginalCode`) â€” chÆ°a tá»«ng ghĂ©p.
            var modelIds = cars.Select(x => x.ModelCode).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var models = await db.ServiceModels.Where(x => x.OrgId == t.OrgId && modelIds.Contains(x.ModelCode)).AsNoTracking().ToListAsync();
            var vinModels = await db.MstVinModelOrginals.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var rows = items.GroupBy(x => new { x.ClaimId, x.PartCode }).Select(g =>
            {
                var first = g.First();
                var claim = claims.First(c => c.Id == g.Key.ClaimId);
                var ro = claim.RONo is null ? null : ros.FirstOrDefault(r => r.RONo == claim.RONo);
                // #894: RO SNAPSHOT truoc (dung nguon _New20230417); fallback ServiceCar khi RO khong tim thay
                // (cai tien cua Mini, giam rui ro ROID rong da ghi o tren) â€” KHONG phai hanh vi nguon.
                var car = claim.CarID is null ? null : cars.FirstOrDefault(x => x.CarID == claim.CarID);
                string? frameNo; DateTime? wrd; string frameSource;
                if (ro is not null) { frameNo = ro.Vin; wrd = ro.WarrantyRegistrationDate; frameSource = "RO_SNAPSHOT"; }
                else if (car is not null) { frameNo = car.FrameNo; wrd = car.WarrantyRegistrationDate; frameSource = "CAR_MASTER_FALLBACK"; }
                else { frameNo = null; wrd = null; frameSource = "NONE"; }
                var model = car?.ModelCode is null ? null : models.FirstOrDefault(x => x.ModelCode == car.ModelCode);
                // #981: nguá»“n `on (mvo.VINCode = left(sc.FrameNo,4) or mvo.VINCode = left(sc.FrameNo,5))` â€” thá»­ 4 rá»“i 5.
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
                onlyExistsOnBoth894 = "#894: Rpt_DMSSer_Warranty_MainPart_New20230417 â€” BizCarSv.Report.Special.Warranty.cs:3550 (vo) + BizCarSv.ZTemp.cs:719 (than that MainPartX_New20230417). Hang doi 29",
                confirms301PatternRecurring = "TAI XUAT HIEN DUNG NGUYEN LY #301 O MOT BAO CAO KHAC: ban _New20230417 doi nguon FrameNo/WarrantyRegistrationDate tu BANG XE MASTER (sc.*) sang LENH SUA CHUA (ro.*, qua left join Ser_RO ro on srr.ROID = ro.ROID) â€” dung nguyen ly #301, xac nhan la mau lap lai co chu dich cua dot nang cap 2023-04-17 (23 ham cung dot theo #874), khong phai chinh don le",
                romNullRiskForOldClaims = "RUI RO CHUA KHANG DINH: neu srr.ROID rong/NULL o de nghi TAO TRUOC KHI ROID duoc ghi nhan day du, ro la NULL => FrameNo/WarrantyRegistrationDate trang trong ban nguon, trong khi ban CU (doc qua CarID) van hien thi duoc. Chua do ty le NULL that tren du lieu san xuat nen ghi RUI RO, khong khang dinh loi (#362/#364)",
                miniAddsCarMasterFallback = "CAI TIEN CUA MINI (khong phai hanh vi nguon): fallback sang ServiceCar qua CarID khi RO khong tim thay, giam rui ro vua ghi â€” co gan co frameSource de phan biet ro nguon du lieu moi dong",
            });
        }).RequireAuthorization();

        // ===== đŸ†đŸ”´đŸ”´ #898 â€” `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_New20230417` (chi tiáº¿t 1 claim + tra "láº§n láº¯p trÆ°á»›c") â€” **1442/`2800 (51,5%)**
        // `BizCarSv.WarrantyReport.cs:18587` (382 dĂ²ng). So dĂ²ng-Ä‘á»‘i-dĂ²ng vá»›i `HTC_Get_New20230417` (#895): tham
        // sá»‘ nhá» hÆ¡n háº³n (chá»‰ `ROWID`+`IsGetDetail`), bá» cá»¥m CVC/PTC Ä‘áº¡i diá»‡n, nhÆ°ng THĂM má»™t khá»‘i logic má»›i THáº¬T
        // Sá»°, khĂ´ng pháº£i báº£n sao.
        //
        // đŸ†đŸ”´ **TRA "Láº¦N Láº®P PHá»¤ TĂ™NG NĂ€Y Gáº¦N NHáº¤T TRÆ¯á»C ÄĂ“" â€” CHá»ˆ ĂP Dá»¤NG CHO KHIáº¾U Náº I Báº¢O HĂ€NH PHá»¤ TĂ™NG
        // (`ROWTypeCode='PT'` + `ROWTypeDtlCode='S'` + dĂ²ng `ROWPartType='PTC'`)**: dá»±ng `#tblSer_RO...ServiceItems`
        // (car+part cá»§a claim hiá»‡n táº¡i) rá»“i `select top 1 â€¦ from â€¦ inner join Ser_RO sr on cc.CarID = sr.CarID and
        // t.ROID > sr.ROID -- Chá»‰ láº¥y nhá»¯ng bĂ¡o giĂ¡ TRÆ¯á»C ÄĂ“ â€¦ inner join Ser_ROPartItems srpart on â€¦ t.PartID =
        // srpart.PartID where sr.ActualDeliveryDate is not null and sr.Status not in ('REJ') order by
        // sr.ActualDeliveryDate desc` â‡’ tráº£ vá» ngĂ y GIAO XE THá»°C Táº¾ cá»§a láº§n sá»­a chá»¯a **gáº§n nháº¥t, trÆ°á»›c claim nĂ y**,
        // trĂªn CĂ™NG xe, CĂ™NG phá»¥ tĂ¹ng, Ä‘Ă£ giao thĂ nh cĂ´ng (khĂ´ng pháº£i phiáº¿u bá»‹ huá»·) â€” dĂ¹ng Ä‘á»ƒ xĂ©t "phá»¥ tĂ¹ng nĂ y má»›i
        // láº¯p cĂ¡ch Ä‘Ă¢y bao lĂ¢u thĂ¬ há»ng" khi HTC duyá»‡t claim.
        // â ï¸ **DĂ™NG THá»¨ Tá»° `ROID` LĂ€M Äáº I DIá»†N CHO THá»¨ Tá»° THá»œI GIAN, KHĂ”NG SO SĂNH NGĂ€Y** (`t.ROID > sr.ROID`,
        // khĂ´ng pháº£i `t.CreatedDate > sr.CheckInDate`) â€” chá»‰ Ä‘Ăºng náº¿u `ROID` lĂ  chuá»—i tÄƒng dáº§n NGHIĂM NGáº¶T theo
        // thá»i gian táº¡o, khĂ´ng bá»‹ chia theo Ä‘áº¡i lĂ½/nguá»“n táº¡o riĂªng. ChÆ°a xĂ¡c minh Ä‘Æ°á»£c tĂ­nh Ä‘Æ¡n Ä‘iá»‡u tháº­t cá»§a cá»™t
        // nĂ y trĂªn dá»¯ liá»‡u sáº£n xuáº¥t nĂªn ghi Rá»¦I RO, khĂ´ng kháº³ng Ä‘á»‹nh lĂ  lá»—i (#362/#364).
        // đŸ”´đŸ”´ **NGUá»’N CATALOG `Ser_MST_ROWarrantyType` Lá»†CH GIá»®A HAI ANH EM**: `HTC_Get` (#895) Ä‘á»c báº£ng LOCAL
        // (`Ser_MST_ROWarrantyType`, khĂ´ng tiá»n tá»‘ CSDL); `HTC_Get_OnlyOneROWID` Ä‘á»c Tá»ª TRUNG TĂ‚M
        // (`[@strDBName_CommonCenter].[dbo].Ser_MST_ROWarrantyType`) â€” CĂ™NG má»™t danh má»¥c loáº¡i báº£o hĂ nh, HAI hĂ m anh
        // em Ä‘á»c HAI NGUá»’N khĂ¡c nhau â‡’ náº¿u báº£n LOCAL vĂ  TRUNG TĂ‚M lá»‡ch nhau, hai mĂ n xem CĂ™NG má»™t ROWID cĂ³ thá»ƒ hiá»‡n
        // `ROWTypeName` khĂ¡c nhau. Há» #853 (Model Ä‘á»c tá»« DB trung tĂ¢m), láº§n nĂ y lĂ  danh má»¥c loáº¡i BCBH.
        // âª ThĂªm **`BulletinNoHMC`** (sá»‘ báº£n tin PHĂA HĂƒNG, khĂ¡c `BulletinNo` ná»™i bá»™) vĂ  **`PartOrderType`/
        // `PartOrderNo`** (nguá»“n gá»‘c phá»¥ tĂ¹ng: TST hay khĂ¡c) á»Ÿ khá»‘i chi tiáº¿t dĂ²ng phá»¥ tĂ¹ng â€” cá»™t tháº­t, khĂ´ng cĂ³ á»Ÿ
        // #895, khá»›p Ä‘Ăºng field Mini Ä‘Ă£ mĂ´ hĂ¬nh hoĂ¡ sáºµn (`WarrantyClaimPartItem.PartOrderType/PartOrderNo`).
        // đŸ“Œ Mini: `GET /api/warrantyclaims/{claimNo}/prior-part-delivery` â€” tra láº§n giao xe gáº§n nháº¥t trÆ°á»›c Ä‘Ă³ cĂ³
        // CĂ™NG xe + CĂ™NG phá»¥ tĂ¹ng + Ä‘Ă£ giao tháº­t, CHá»ˆ Ă¡p dá»¥ng Ä‘Ăºng Ä‘iá»u kiá»‡n `ROWTypeCode/ROWTypeDtlCode/ROWPartType`
        // nhÆ° nguá»“n; dĂ¹ng `CreatedAt`/`Id` cá»§a RO lĂ m khoĂ¡ thá»© tá»± (Mini `RepairOrder.Id` lĂ  auto-increment tuáº§n tá»±
        // tháº­t trong CĂ™NG má»™t CSDL Ä‘Æ¡n â€” khĂ´ng cĂ³ rá»§i ro chia Ä‘áº¡i lĂ½ nhÆ° nguá»“n multi-DB).
        app.MapGet("/api/warrantyclaims/{claimNo}/prior-part-delivery", async (string claimNo, AppDbContext db, ITenantContext t) =>
        {
            const string RowTypeCodePT = "PT"; const string RowTypeDtlCodeS = "S"; const string RowPartTypePTC = "PTC";
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWNo == claimNo);
            if (claim is null) return Results.NotFound(new { error = "Khong tim thay khieu nai." });
            if (claim.ROWTypeCode != RowTypeCodePT || claim.ROWTypeDtlCode != RowTypeDtlCodeS)
                return Results.Ok(new { applicable = false, reason = "Chi ap dung cho BCBH phu tung (ROWTypeCode=PT, ROWTypeDtlCode=S) â€” dung nguon" });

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
                onlyExistsOnBoth898 = "#898: Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_New20230417 â€” BizCarSv.WarrantyReport.cs:18587 (382 dong). So dong-doi-dong voi HTC_Get_New20230417 (#895): tham so nho hon han, bo cum CVC/PTC dai dien, THEM khoi logic moi that su",
                roidAsChronologyProxyRisk = "DUNG THU TU ROID LAM DAI DIEN THOI GIAN, KHONG SO SANH NGAY (t.ROID > sr.ROID, khong phai t.CreatedDate > sr.CheckInDate) â€” chi dung neu ROID la chuoi tang dan NGHIEM NGAT theo thoi gian tao, khong chia theo dai ly/nguon tao rieng. Chua xac minh tinh don dieu that tren du lieu san xuat nen ghi RUI RO, khong khang dinh loi",
                catalogSourceMismatchBetweenSiblings = "NGUON CATALOG Ser_MST_ROWarrantyType LECH GIUA HAI ANH EM: HTC_Get (#895) doc bang LOCAL, HTC_Get_OnlyOneROWID doc TU TRUNG TAM ([@strDBName_CommonCenter]) â€” CUNG mot danh muc loai bao hanh, HAI ham anh em doc HAI NGUON khac nhau => neu local va trung tam lech nhau, hai man xem CUNG mot ROWID co the hien ROWTypeName khac nhau. Ho #853, lan nay la danh muc loai BCBH",
                newRealColumnsVsHtc895 = "AM TINH: them BulletinNoHMC (so ban tin PHIA HANG, khac BulletinNo noi bo) va PartOrderType/PartOrderNo (nguon goc phu tung) o khoi chi tiet dong phu tung â€” cot THAT, khong co o #895, khop dung field Mini da mo hinh hoa san",
            });
        }).RequireAuthorization();

        app.MapGet("/api/warrantyclaims/{id:long}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { id });

            // Lá»‡nh sá»­a chá»¯a â€” nguá»“n INNER JOIN theo `td.ROID = ro.ROID`; MiniHTC chÆ°a cĂ³ ROID trĂªn má»i báº£n ghi cÅ©
            //   nĂªn tra theo ROID trÆ°á»›c, thiáº¿u thĂ¬ theo sá»‘ lá»‡nh (khai rĂµ, khĂ´ng im láº·ng).
            var ro = c.ROID is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id.ToString() == c.ROID)
                : null;
            ro ??= c.RONo is not null
                ? await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == c.RONo)
                : null;

            // Xe: ghĂ©p CHá»ˆ theo CarID (xem quyáº¿t Ä‘á»‹nh nghiá»‡p vá»¥ 2022-05-23 á»Ÿ trĂªn).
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
                c.ROWTypeCode, c.ROWTypeDtlCode, c.LogLUDateTime, c.LogLUBy, c.CreatedAt, c.UpdatedAt,   // #1447 Â§12
                c.WarrantyStatus,
                warrantyStatusText = warrantyClaimStatusNames.TryGetValue(c.WarrantyStatus, out var sn) ? sn : null,
                c.HMCApiStatus, c.SyncHMCDateTime, c.ClmRcptNo, c.HMCApiQtyA, c.ClmNoSrl,

                // --- thĂ´ng tin XE láº¥y Tá»ª Lá»†NH Sá»¬A CHá»®A (Ä‘Ăºng báº£n LIVE), KHĂ”NG tá»« master xe ---
                frameNo = ro?.Vin,
                plateNo = ro?.LicensePlate,
                batteryNo = ro?.BatteryNo,
                serialNo = ro?.SerialNo,
                // nguá»“n convert sang chuá»—i yyyy-MM-dd; cá»™t háº¿t háº¡n Ä‘á»ƒ nguyĂªn datetime
                warrantyRegistrationDate = ro?.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                warrantyExpiresDate = ro?.WarrantyExpiresDate,
                roCreator = ro?.Creator,

                // đŸ”´ #322 Báº¢N CHá»¤P TRĂN CHĂNH PHIáº¾U â€” ghi bá»Ÿi `_Update_V2` nhÆ°ng hĂ m Get LIVE KHĂ”NG Ä‘á»c.
                //   Tráº£ kĂ¨m Ä‘á»ƒ lá»™ nghá»‹ch lĂ½: náº¿u lá»‡ch vá»›i khá»‘i láº¥y tá»« Lá»†NH á»Ÿ trĂªn thĂ¬ dá»¯ liá»‡u hai nÆ¡i Ä‘Ă£ rá»i nhau.
                claimSnapshot = new
                {
                    c.CusName, c.CusAddress, c.CusTel, c.ModelID, c.BatteryNo, c.SerialNo,
                    c.WarrantyRegistrationDate, c.WarrantyExpiresDate, c.WarrantyKM, c.Note,
                },
                snapshotDiffersFromRo = (c.BatteryNo ?? "") != (ro?.BatteryNo ?? "")
                                     || (c.SerialNo ?? "") != (ro?.SerialNo ?? ""),

                // --- cá»™t DUY NHáº¤T cĂ²n láº¥y tá»« master xe ---
                cusConfirmedWarrantyDate = car?.WarrantyDate,
                ownerName = cus?.CusName,

                roResolvedBy = c.ROID is not null ? "ROID" : (c.RONo is not null ? "RONo (xáº¥p xá»‰)" : null),
                note = "ThĂ´ng tin xe láº¥y tá»« Lá»†NH Sá»¬A CHá»®A theo báº£n LIVE _New20230417; báº£n _New20230220 (Ä‘á»c tá»« phiáº¿u/master) Ä‘Ă£ CHáº¾T.",
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #466 `Ser_ROWarrantyReportGetByROID` â€” TRA Äá»€ NGHá» Báº¢O HĂ€NH THEO Lá»†NH =====
        // TRACE 4 Táº¦NG: `FrmQuotation` â†’ `SerROWarrantyReportSerivce.Ser_ROWarrantyReportGetByROID` (`:160`)
        //   â†’ WS `Ser_ROWarrantyReport_Get` (tĂªn KHĂC tĂªn hĂ m client) â†’ biz **`â€¦_Get_New20230417`**
        //   (`BizCarSv.WarrantyReport.cs:13388`; báº£n kho: `â€¦_Get_WH_New20230417`).
        // â ï¸ Táº§ng service **Ä‘Ă³ng cá»©ng 6 Ă´ Ä‘iá»u kiá»‡n thĂ nh `""`** vĂ  chá»‰ truyá»n ba thá»©: `"=" + strROWID`,
        //   `"=" + strROID`, `"=" + SystemGlobal.strDealerCode` (Ä‘áº¡i lĂ½ ÄANG Ä‘Äƒng nháº­p, khĂ´ng cho chá»n),
        //   cá»™ng `strIsGetDetail`. â‡’ Lá»‘i vĂ o nĂ y **luĂ´n bá»‹ giá»›i háº¡n trong Ä‘áº¡i lĂ½ cá»§a ngÆ°á»i dĂ¹ng**.
        //
        // đŸ”´đŸ”´ **HAI MĂ€N CĂ™NG Dá»® LIá»†U NHÆ¯NG Ná»I XE KHĂC NHAU** â€” mĂ¢u thuáº«n tháº­t giá»¯a hai nguá»“n:
        //   Â· #460 `Ser_RO_GetWarranty_V2_New20230417`: `inner join ser_car on ro.CarID=car.CarID`
        //     **`and ro.cusid = car.cusid`** (ÄANG CHáº Y) â‡’ xe sang tĂªn â‡’ **máº¥t dĂ²ng**.
        //   Â· #466 `Ser_ROWarrantyReport_Get_New20230417`: cĂ¹ng phĂ©p ná»‘i nhÆ°ng váº¿ thá»© hai **ÄĂƒ Bá» COMMENT**,
        //     kĂ¨m lĂ½ do ghi tháº³ng trong nguá»“n: `--and td.cusID=car.CusID // 2022-05-23. Confirm vs Ms.ÄĂ´ng`
        //     `KH ko báº¯t buá»™c pháº£i giá»‘ng nhau` â‡’ á»Ÿ Ä‘Ă¢y xe sang tĂªn **VáºªN ra dĂ²ng**.
        //   â‡’ CĂ¹ng má»™t cĂ¢u há»i nghiá»‡p vá»¥, hai mĂ n tráº£ **hai káº¿t quáº£ khĂ¡c nhau**. NgÆ°á»i ta Ä‘Ă£ sá»­a Má»˜T chá»—
        //     (2022-05-23) mĂ  quĂªn chá»— kia. Port giá»¯ Ä‘Ăºng tá»«ng bĂªn vĂ  **nĂªu tĂªn mĂ¢u thuáº«n** Ä‘á»ƒ nghiá»‡p vá»¥ chá»‘t.
        //     Cá» `carOwnerJoinInconsistentAcrossScreens`.
        // đŸ”´ Báº£ng lá»c Ä‘áº§u tiĂªn `left join Ser_MST_ROWarrantyType` nhÆ°ng WHERE cĂ³ `zzzzâ€¦ROWTypeCodeConditionList`
        //   **Ä‘áº·t trĂªn báº£ng LEFT** â‡’ LEFT **cháº¿t KHI VĂ€ CHá»ˆ KHI** ngÆ°á»i gá»i truyá»n bá»™ lá»c Ä‘Ă³ (luáº­t #414).
        //   Lá»‘i `â€¦GetByROID` truyá»n `""` â‡’ LEFT cĂ²n sá»‘ng; lá»‘i `Ser_ROWarrantyReportHTC_Get` truyá»n mĂ£ â‡’ LEFT cháº¿t.
        //   đŸ“Œ "LEFT cháº¿t" **khĂ´ng pháº£i thuá»™c tĂ­nh cá»§a cĂ¢u SQL**, mĂ  cá»§a **tá»«ng ngÆ°á»i gá»i**. Cá» `leftJoinDiesWhenRowTypeFiltered`.
        // â ï¸ Báº£ng káº¿t quáº£ thá»© hai cĂ²n **ba `inner join`** (Ser_RO Â· Ser_Customer Â· ser_car) â‡’ váº«n máº¥t dĂ²ng náº¿u
        //   thiáº¿u khĂ¡ch hoáº·c thiáº¿u xe. Äáº¿m vĂ  tráº£ `droppedByRequiredMaster`.
        // â ï¸ CĂ¹ng báº£ng dá»‹ch 6 mĂ£ tráº¡ng thĂ¡i, **khĂ´ng cĂ³ ELSE** â‡’ mĂ£ láº¡ ra **null** (Ä‘Ă£ cĂ³ á»Ÿ endpoint nĂ y).
        // ===== đŸ”´ #470 NHĂNH KHO `Ser_ROWarrantyReport_Get_WH` Lá»ŒC **SAI Cá»˜T** so vá»›i báº£n chĂ­nh =====
        // DIFF hai nhĂ¡nh (`_audit/diffwh.js`, 77 vs 50 dĂ²ng SQL) â€” khĂ¡c biá»‡t cá»‘t lĂµi náº±m á»Ÿ **cá»™t Ä‘Æ°á»£c lá»c**:
        //   Â· báº£n chĂ­nh `_New20230417`: `BuildClause("and", "**ro**.FrameNo", â€¦)` Â· `"**ro**.PlateNo"`
        //     â‡’ lá»c theo **áº¢NH CHá»¤P trĂªn lá»‡nh sá»­a chá»¯a** (Ä‘Ăºng tinh tháº§n Ä‘á»£t sá»­a 2023-04-17, xem #460).
        //   Â· báº£n kho `_WH`:            `BuildClause("and", "**car**.FrameNo", â€¦)` Â· `"**car**.PlateNo"`
        //     â‡’ lá»c theo **DANH Má»¤C XE HIá»†N Táº I**.
        //   â‡’ Xe **Ä‘á»•i biá»ƒn sá»‘** sau khi sá»­a: tra á»Ÿ mĂ n chĂ­nh pháº£i gĂµ biá»ƒn **lĂºc sá»­a**, tra á»Ÿ mĂ n kho pháº£i gĂµ biá»ƒn
        //     **hiá»‡n táº¡i** â€” cĂ¹ng má»™t cĂ¢u há»i, hai Ä‘Ă¡p Ă¡n. ÄĂ¢y Ä‘Ăºng lĂ  loáº¡i lá»—i "**Lá»ŒC SAI Cá»˜T**" mĂ  Â§12 khĂ´ng báº¯t.
        // đŸ”´ Báº£n kho cĂ²n **THIáº¾U Háº²N**: báº£ng lá»c trung gian `#Ser_ROWarrantyReportFilter` Â· hai bá»™ lá»c
        //   `ROWTypeCode`/`ROWTID` (nĂªn **khĂ´ng lá»c Ä‘Æ°á»£c theo loáº¡i Ä‘á» nghá»‹ báº£o hĂ nh**) Â· `left join Ser_MST_Part`
        //   (nĂªn **khĂ´ng cĂ³ tĂªn phá»¥ tĂ¹ng lá»—i**) Â· `order by rt.ROWRTransactionID` Â· ba `left join` dá»‹ch vá»¥/phá»¥ tĂ¹ng/
        //   `Btl_Bulletin`. â‡’ Khá»›p Ä‘Ăºng hĂ¬nh dáº¡ng "nhĂ¡nh kho tá»¥t háº­u" mĂ  #468 Ä‘o Ä‘Æ°á»£c trĂªn toĂ n cĂ¢y.
        // â‡’ Port cho tham sá»‘ `scope` chá»n **cá»™t lá»c**, máº·c Ä‘á»‹nh `main` (áº£nh chá»¥p). KhĂ´ng tá»± há»£p nháº¥t hai bĂªn.
        // ===== đŸ”´đŸ”´đŸ”´ #895 â€” `Ser_ROWarrantyReportHTC_Get_New20230417` (mĂ n HTC xem Ä‘á» nghá»‹ báº£o hĂ nh toĂ n há»‡ thá»‘ng) â€” **1439/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:17780` (426 dĂ²ng), LIVE. **3B**: chá»‰ Ä‘á»c trĂªn mĂ¡y 150 (chÆ°a xĂ¡c nháº­n laptop â€”
        // hĂ m náº±m trong nhĂ³m `_New20230417` #874 Ä‘Ă£ ghi lĂ  Ä‘á»£t nĂ¢ng cáº¥p riĂªng cá»§a cĂ¢y 150). HĂ ng Ä‘á»£i **29**.
        //
        // đŸ”´đŸ”´đŸ”´ **Tá»”NG TIá»€N Äáº¦U CLAIM (`TotalAmount`) THIáº¾U Báº¢O Vá»† `NULL VAT` MĂ€ CHI TIáº¾T DĂ’NG THĂŒ CĂ“**:
        //   `#tbl_rsv`/`#tbl_rsp` (dá»±ng `TotalAmount`): `Factor*Price**+**Factor*Price*VAT*0.01` â€” KHĂ”NG kiá»ƒm
        //   `VAT is null`. Khá»‘i "Detail" (`ServiceItems`/`PartItem`, cĂ¹ng hĂ m, phĂ­a dÆ°á»›i) tĂ­nh CĂ™NG khĂ¡i niá»‡m nhÆ°ng
        //   CĂ“ guard: `case when VAT is null or VAT=0 then Factor*Price else Factor*Price*(1+VAT/100) end`.
        //   â‡’ Má»™t dĂ²ng báº£o hĂ nh cĂ³ `VAT` NULL: dĂ²ng CHI TIáº¾T váº«n hiá»‡n Ä‘Ăºng sá»‘ tiá»n (nhá» guard), nhÆ°ng dĂ²ng Ä‘Ă³ bá»‹
        //   `SUM()` **loáº¡i khá»i tá»•ng** (SQL Server bá» qua NULL trong SUM, khĂ´ng cá»™ng dá»“n Ä‘Æ°á»£c) â‡’ **`TotalAmount` cá»§a
        //   claim bá»‹ THIáº¾U Ä‘Ăºng pháº§n cá»§a dĂ²ng NULL VAT Ä‘Ă³**, trong khi báº£ng chi tiáº¿t NGAY BĂN Cáº NH váº«n hiá»‡n Ä‘á»§ â€”
        //   ngÆ°á»i xem dá»… tháº¥y "cá»™ng dĂ²ng chi tiáº¿t ra khĂ´ng khá»›p tá»•ng Ä‘áº§u claim".
        // đŸ”´đŸ”´ **HAI `inner join` LĂ€M CLAIM CÅ¨ Cá»¦A Äáº I LĂ ÄĂƒ ÄĂ“NG BIáº¾N Máº¤T KHá»I MĂ€N HTC**:
        //   `inner join ser_car car on td.CarID = car.CarID and td.CusID = car.CusID` (xe bá»‹ xoĂ¡ â‡’ máº¥t claim) vĂ 
        //   `inner join Mst_Dealer dl on dl.DealerCode = td.DealerCode **and dl.DealerStatus = '1'**` (Ä‘áº¡i lĂ½ Ä‘Ă£
        //   NGÆ¯NG hoáº¡t Ä‘á»™ng â‡’ Má»ŒI claim lá»‹ch sá»­ cá»§a Ä‘áº¡i lĂ½ Ä‘Ă³ biáº¿n máº¥t khá»i mĂ n xem cá»§a HTC, ká»ƒ cáº£ claim Ä‘Ă£ duyá»‡t
        //   tá»« nhiá»u nÄƒm trÆ°á»›c). Há» #410, nhÆ°ng háº­u quáº£ náº·ng hÆ¡n thÆ°á»ng lá»‡ vĂ¬ Ä‘Ă¢y lĂ  **mĂ n tá»•ng há»£p cá»§a HĂƒNG**,
        //   khĂ´ng pháº£i mĂ n thao tĂ¡c cá»§a Ä‘áº¡i lĂ½ â€” máº¥t kháº£ nÄƒng tra cá»©u lá»‹ch sá»­ khi Ä‘áº¡i lĂ½ ngá»«ng há»£p tĂ¡c.
        // âª `zzB_tbl_Ser_ROWarrantyReport_HTCROWNo_zzE(...)` truyá»n cá»©ng `"ACCE"` â€” `HTCROWNo` chá»‰ tá»“n táº¡i cho
        //   claim Ä‘Ă£ CHáº¤P THUáº¬N, cĂ¡c tráº¡ng thĂ¡i khĂ¡c `NULL` lĂ  **Ä‘Ăºng thiáº¿t káº¿** (chÆ°a cĂ³ sá»‘ biĂªn nháº­n), khĂ´ng bug.
        // đŸ“Œ Mini: `GET /api/warrantyclaims/report/htc` â€” `LEFT JOIN` xe/Ä‘áº¡i lĂ½ (vĂ¡ #410, gáº¯n cá» `carMissing`/
        // `dealerInactive` thay vĂ¬ im láº·ng máº¥t dĂ²ng), vĂ  `TotalAmount` cá»™ng Ä‘Ăºng cáº£ dĂ²ng VAT rá»—ng (Mini dĂ¹ng
        // `decimal` khĂ´ng-null cho VAT nĂªn khĂ´ng tá»± dĂ­nh bug NULL â€” váº«n giá»¯ CĂ™NG Má»˜T cĂ´ng thá»©c cho tá»•ng láº«n chi
        // tiáº¿t, khĂ´ng tĂ¡ch hai cĂ´ng thá»©c nhÆ° nguá»“n).
        // ===== đŸ”´đŸ”´đŸ”´ #896 â€” `Ser_ROWarrantyReportHTC_RLU_Get_New20230417` (bĂ¡o cĂ¡o HTC riĂªng dĂ²ng xe VIN tiá»n tá»‘ "RLU") â€” **1440/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:19619` (401 dĂ²ng), LIVE trĂªn mĂ¡y 150. HĂ ng Ä‘á»£i **29**. Cáº¥u trĂºc gáº§n nhÆ°
        // SAO-DĂN cá»§a `HTC_Get_New20230417` (#895) â€” cĂ¹ng khá»‘i `#tbl_rsv`/`#tbl_rsp`/`#tbl_amount` â€” nhÆ°ng KHĂ”NG
        // pháº£i trĂ¹ng láº·p vĂ´ Ă­ch: Ä‘Ă¢y lĂ  bĂ¡o cĂ¡o RIĂNG cho Má»˜T DĂ’NG XE (VIN tiá»n tá»‘ cá»‘ Ä‘á»‹nh), tham sá»‘ nhá» hÆ¡n háº³n
        // (khĂ´ng cĂ³ `ROWTypeCode`/`ROWTID`/`HMCApiStatus`/`WarrantyStaffInCharge` nhÆ° #895), vĂ  thĂªm `ModelName`.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Háº°NG Sá» NĂ“I Cá»¨NG NGAY TRONG SQL, KHĂ”NG Äáº¶T TĂN, KHĂ”NG THAM Sá» HOĂ (Háº°NGâ‰ GIĂ TRá»)**:
        //     `and ro.FrameNo like 'RLU%'` â€” chá»‘t Cá»¨NG dĂ²ng xe theo tiá»n tá»‘ VIN, Ä‘Ă¢y chĂ­nh lĂ  ÄIá»‚M KHĂC BIá»†T DUY
        //     NHáº¤T so vá»›i #895 nhÆ°ng láº¡i náº±m trong THĂ‚N CĂ‚U Lá»†NH, khĂ´ng pháº£i tham sá»‘ WS â‡’ muá»‘n thĂªm dĂ²ng xe má»›i
        //     pháº£i Sá»¬A CODE, khĂ´ng cáº¥u hĂ¬nh Ä‘Æ°á»£c.
        //     `and srr.CreatedDate >= '2016-01-01'` â€” má»‘c ngĂ y Cá»¨NG khĂ´ng giáº£i thĂ­ch, kháº£ nÄƒng lĂ  ngĂ y dĂ²ng xe RLU
        //     ra máº¯t, nhÆ°ng **khĂ´ng cĂ³ háº±ng sá»‘ Ä‘áº·t tĂªn** nĂ o trong `TERP.Constants` ghi láº¡i Ă½ nghÄ©a má»‘c nĂ y.
        // đŸ”´đŸ”´đŸ”´ **XĂC NHáº¬N Láº¶P Láº I ÄĂNG HAI BUG Cá»¦A #895 â€” Láº¦N THá»¨ HAI, CHá»¨NG MINH ÄĂ‚Y LĂ€ Lá»–I Há»† THá»NG Cá»¦A Cáº¢
        // Há»Œ HĂ€M, KHĂ”NG PHáº¢I RIĂNG Má»˜T HĂ€M**:
        //   â“µ `#tbl_rsv`/`#tbl_rsp` tĂ­nh `Factor*Price+Factor*Price*VAT*0.01` KHĂ”NG kiá»ƒm `VAT is null`, trong khi
        //   khá»‘i Detail CĂ™NG HĂ€M cĂ³ guard `case when VAT is null or VAT=0 then â€¦` â€” Y Há»†T #895.
        //   â“¶ `inner join ser_car`/`inner join Mst_Dealer â€¦ DealerStatus='1'` xuáº¥t hiá»‡n **Bá»N Láº¦N** (Draft, Main,
        //   ServiceItems Detail, PartItem Detail) â€” NHIá»€U HÆ N #895 (hai láº§n) vĂ¬ khá»‘i Detail á»Ÿ Ä‘Ă¢y tá»± JOIN láº¡i xe/dealer
        //   má»™t láº§n ná»¯a thay vĂ¬ tĂ¡i dĂ¹ng tá»« báº£ng táº¡m.
        // âª Model xe (`smm.ModelName`) â€” cá»™t #895 khĂ´ng cĂ³, xĂ¡c nháº­n Ä‘Ă¢y lĂ  bĂ¡o cĂ¡o THáº¬T KHĂC, khĂ´ng pháº£i báº£n sao vĂ´
        //   nghÄ©a.
        // đŸ“Œ Mini: `GET /api/warrantyclaims/report/htc?vinPrefix=RLU&dateFrom=2016-01-01` â€” TĂI DĂ™NG endpoint #895,
        // thĂªm hai tham sá»‘ **cáº¥u hĂ¬nh Ä‘Æ°á»£c** (`vinPrefix`, `dateFrom`) thay vĂ¬ hai háº±ng cá»©ng trong SQL nguá»“n â€” vĂ¡
        // Ä‘Ăºng phĂ¡t hiá»‡n Háº°NGâ‰ GIĂ TRá» á»Ÿ trĂªn mĂ  khĂ´ng táº¡o endpoint trĂ¹ng láº·p logic.
        app.MapGet("/api/_meta/htc-rlu-report-audit", () => Results.Ok(new
        {
            scope896 = "#896: Ser_ROWarrantyReportHTC_RLU_Get_New20230417 â€” BizCarSv.WarrantyReport.cs:19619 (401 dong), LIVE tren may 150. Cau truc gan nhu sao-dan cua HTC_Get_New20230417 (#895) nhung la bao cao RIENG cho MOT DONG XE (VIN tien to co dinh), tham so nho hon han",
            hardcodedUnnamedConstants = "HAI HANG SO NOI CUNG NGAY TRONG SQL, KHONG DAT TEN, KHONG THAM SO HOA: and ro.FrameNo like RLU% (chot cung dong xe theo tien to VIN â€” DIEM KHAC BIET DUY NHAT so voi #895 nhung nam trong THAN cau lenh, khong phai tham so WS => them dong xe moi phai SUA CODE); and srr.CreatedDate >= 2016-01-01 (moc ngay cung khong giai thich, khong co hang so dat ten nao trong TERP.Constants ghi lai y nghia)",
            confirmsSameTwoBugsAsHtc895SecondOccurrence = "XAC NHAN LAP LAI DUNG HAI BUG CUA #895 LAN THU HAI â€” CHUNG MINH LA LOI HE THONG CUA CA HO HAM: (1) #tbl_rsv/#tbl_rsp khong kiem VAT is null trong khi Detail CUNG HAM co guard; (2) inner join ser_car/Mst_Dealer DealerStatus=1 xuat hien BON LAN (Draft, Main, ServiceItems Detail, PartItem Detail) â€” nhieu hon #895 (hai lan) vi khoi Detail tu JOIN lai xe/dealer thay vi tai dung tu bang tam",
            modelNameIsRealDifference = "AM TINH: cot smm.ModelName ma #895 KHONG co â€” xac nhan day la bao cao THAT KHAC, khong phai ban sao vo nghia",
            miniReusesEndpoint895WithConfigurableParams = "Mini KHONG tao endpoint trung logic: tai dung GET /api/warrantyclaims/report/htc (#895), them hai tham so CAU HINH DUOC (vinPrefix, dateFrom) thay vi hai hang cung trong SQL nguon â€” va dung phat hien HANG=GIA TRI o tren",
        })).RequireAuthorization();

        // ===== đŸ†đŸ”´đŸ”´ #897 â€” `Ser_ROWarrantyReportHTMV_Get_New20230417` (bĂ¡o cĂ¡o HTMV = RLU TRá»ª RLUU) + xĂ¡c nháº­n `HTC_RLUU_Get` lĂ  báº£n sao 100% cá»§a #896 â€” **1441/`2800 (51,4%)**
        // `BizCarSv.WarrantyReport.cs:22633` (425 dĂ²ng). `Ser_ROWarrantyReportHTC_RLUU_Get_New20230417` (:21215,
        // 425 dĂ²ng) â€” diff dĂ²ng-Ä‘á»‘i-dĂ²ng vá»›i `HTC_RLU_Get` (#896) cho tháº¥y **CHá»ˆ khĂ¡c Ä‘Ăºng má»™t literal**
        // (`'RLU%'` â†’ `'RLUU%'` vĂ  tĂªn hĂ m/mĂ£ lá»—i) â‡’ **khĂ´ng cáº§n code má»›i**, `vinPrefix=RLUU` trĂªn endpoint #896
        // Ä‘Ă£ phá»§ Ä‘Ăºng hĂ m nĂ y.
        //
        // đŸ†đŸ”´đŸ”´ **HTMV_Get PHĂ‚N VĂ™NG DĂ’NG XE Báº°NG PHĂ‰P TRá»ª Táº¬P Há»¢P, áº¨N TRONG HAI Háº°NG Sá» Cá»¤C Bá»˜**:
        //     `string strFrameNoFIXConditionList = "like RLU%";           //Chá»‰ láº¥y VIN báº¯t Ä‘áº§u RLU`
        //     `string strFrameNoFIX_RLUUConditionList = "not like RLUU%"; //trá»« RLUU`
        //   Cáº£ hai Ä‘i qua `SqlUtils.BuildClause("and", "car.FrameNo", â€¦, "@p", â€¦)` â€” **tham sá»‘ hoĂ¡ Ä‘Ăºng cĂº phĂ¡p SQL**
        //   (khĂ´ng injection) â€” nhÆ°ng **giĂ¡ trá»‹ KHĂ”NG Ä‘áº¿n tá»« tham sá»‘ WS nĂ o**, hai chuá»—i nĂ y lĂ  **háº±ng cá»¥c bá»™ khai
        //   ngay trong thĂ¢n hĂ m**, dĂ¹ chá»¯ kĂ½ hĂ m KHĂ”NG há» khai `strFrameNoFIXConditionList`/`_RLUUConditionList`.
        //   â‡’ Káº¿t há»£p AND: `FrameNo LIKE 'RLU%' AND FrameNo NOT LIKE 'RLUU%'` = **Ä‘Ăºng nghÄ©a "RLU trá»« RLUU"**.
        //   â‡’ XĂ¡c nháº­n **há» #413 (Háº°NGâ‰ GIĂ TRá»)** á»Ÿ dáº¡ng má»›i: tham sá»‘ hoĂ¡ Ä‘Ăºng Ká»¸ THUáº¬T (chá»‘ng injection) nhÆ°ng
        //   GIĂ TRá» váº«n bá»‹ khoĂ¡ cá»©ng â€” khĂ¡c #896 (literal tháº³ng trong SQL) chá»‰ á»Ÿ Lá»P Bá»ŒC, khĂ´ng á»Ÿ báº£n cháº¥t.
        // âª Viá»‡c `zzzzClauseWhere_FrameNoFix_RLUZConditionList` bá»‹ COMMENT (dĂ²ng #3, cĂ¹ng khá»‘i) cho tháº¥y Tá»ªNG cĂ³
        //   dĂ²ng xe thá»© ba "RLUZ" Ä‘á»‹nh Ä‘Æ°a vĂ o loáº¡i trá»« nhÆ°ng bá»‹ bá» dá»Ÿ â€” ná»£ ká»¹ thuáº­t CĂ“ CHá»¦ Ă, khĂ´ng pháº£i quĂªn.
        // đŸ“Œ Mini: thĂªm `excludeVinPrefix` (cáº¥u hĂ¬nh Ä‘Æ°á»£c) vĂ o CĂ™NG endpoint `GET /api/warrantyclaims/report/htc`
        // (#895/#896) â€” `vinPrefix=RLU&excludeVinPrefix=RLUU` tĂ¡i táº¡o Ä‘Ăºng HTMV_Get mĂ  khĂ´ng nhĂ¢n báº£n code, vĂ  WS
        // caller giá» CHá»ŒN ÄÆ¯á»¢C dĂ²ng xe cáº§n loáº¡i trá»« thay vĂ¬ pháº£i sá»­a nguá»“n nhÆ° #896/#897.
        // ===== đŸ†đŸ”´đŸ”´đŸ”´ #905 QUĂ‰T ÄĂ“NG Ná»T 2 SONG SINH `_WH` CUá»I CĂ™NG â€” `Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_WH_New20230417` + `â€¦RLUU_Get_WH_New20230417` (Ä‘á»u LIVE) â€” vĂ²ng parity, KHĂ”NG tÄƒng bá»™ Ä‘áº¿m =====
        // `BizCarSv.WH.cs:33646` (382 dĂ²ng) + `BizCarSv.WH.cs:18191` (395 dĂ²ng). HĂ ng Ä‘á»£i vĂ²ng quĂ©t má»›i ÄĂƒ ÄĂ“NG Háº¾T.
        //
        // đŸ†đŸ”´đŸ”´đŸ”´ **SONG SINH `_WH` LĂ€M Há»NG ÄĂNG LOGIC "Láº¦N Láº®P TRÆ¯á»C" MĂ€ #898 (Báº¢N MAIN/DEALER) LĂ€M ÄĂNG**:
        //     Báº£n Main/Dealer (`HTC_Get_OnlyOneROWID_New20230417`, #898): `and t.ROID **>** sr.ROID -- Chá»‰ láº¥y
        //     nhá»¯ng bĂ¡o giĂ¡ TRÆ¯á»C ÄĂ“`
        //     Báº£n `_WH` (Ä‘Ă¢y): `and t.ROID **<>** sr.ROID` â€” bá» háº³n rĂ ng buá»™c "trÆ°á»›c Ä‘Ă³", chá»‰ cĂ²n "khĂ¡c chĂ­nh nĂ³"
        //   â‡’ Báº£n `_WH` cĂ³ thá»ƒ tráº£ vá» `ActualDeliveryDate` cá»§a má»™t RO **Táº O SAU** claim hiá»‡n táº¡i â€” vĂ´ nghÄ©a vá»›i má»¥c
        //   Ä‘Ă­ch tháº­t cá»§a cá»™t nĂ y ("phá»¥ tĂ¹ng láº¯p cĂ¡ch Ä‘Ă¢y bao lĂ¢u thĂ¬ há»ng"). **Hai anh em cĂ¹ng tĂªn gáº§n giá»‘ng nhau
        //   triá»ƒn khai HAI PHIĂN Báº¢N khĂ¡c nhau cá»§a cĂ¹ng Má»˜T quy táº¯c nghiá»‡p vá»¥**, má»™t Ä‘Ăºng má»™t há»ng â€” khĂ´ng pháº£i lá»—i
        //   gĂµ nháº§m Ä‘Æ¡n láº» vĂ¬ #895/#896/#897/#898 Ä‘Ă£ cho tháº¥y cĂ¡c cáº·p `_WH` khĂ¡c Ä‘á»u CHá»¦ ÄĂCH khĂ¡c nhau vĂ i chá»— (tiá»n
        //   tá»‘ DB, `nolock`), nĂªn Ä‘Ă¢y nhiá»u kháº£ nÄƒng lĂ  **DIVERGENCE theo thá»i gian** (má»™t bĂªn Ä‘Æ°á»£c sá»­a sau, bĂªn kia
        //   bá»‹ bá» quĂªn) hÆ¡n lĂ  cá»‘ Ă½.
        // âª XĂ¡c nháº­n láº¡i pattern Ä‘Ă£ biáº¿t (#655/#663/#671/#900): tiá»n tá»‘ `[@strDBName_CommonCenter]` cho
        //   `Ser_MST_ROWarrantyType`/`Mst_Dealer` cĂ³ á»Ÿ báº£n Main/Dealer nhÆ°ng KHĂ”NG cĂ³ á»Ÿ báº£n `_WH` â€” váº«n Ä‘Ăºng luáº­t
        //   "phĂ¢n giáº£i theo Tá»ªNG HĂ€M, khĂ´ng theo Main-hay-WH" Ä‘Ă£ chá»‘t á»Ÿ #900.
        // đŸ“Œ Mini KHĂ”NG cĂ³ kiáº¿n trĂºc tĂ¡ch Main/WH (má»™t CSDL Ä‘Æ¡n) nĂªn KHĂ”NG cĂ³ "song sinh WH" Ä‘á»ƒ port riĂªng â€”
        //   endpoint `GET /api/warrantyclaims/{claimNo}/prior-part-delivery` (#898) Ä‘Ă£ dĂ¹ng ÄĂNG logic `Id < thisRo.Id`
        //   (khá»›p báº£n Main/Dealer Ä‘Ăºng), tá»± Ä‘á»™ng trĂ¡nh Ä‘Æ°á»£c lá»—i cá»§a báº£n `_WH`. `RLUU_Get_WH` khĂ´ng cĂ³ khá»‘i logic nĂ y
        //   nĂªn khĂ´ng Ă¡p dá»¥ng. Ghi log Ä‘á»ƒ Ä‘Ă³ng há»“ sÆ¡ vĂ²ng quĂ©t nguá»“n `_New202xxxxx` â€” **khĂ´ng cĂ²n hĂ m LIVE nĂ o khĂ¡c**
        //   trong danh sĂ¡ch 130 hĂ m háº­u tá»‘ ngĂ y Ä‘Ă£ quĂ©t.
        app.MapGet("/api/_meta/htc-wh-twins-final-audit", () => Results.Ok(new
        {
            scope905 = "#905: Ser_ROWarrantyReportHTC_Get_OnlyOneROWID_WH_New20230417 (BizCarSv.WH.cs:33646) + â€¦RLUU_Get_WH_New20230417 (BizCarSv.WH.cs:18191), ca hai LIVE. Vong quet nguon _New202xxxxx (130 ham) DA DONG HET",
            whTwinBreaksPriorDeliveryLogic = "SONG SINH _WH LAM HONG DUNG LOGIC LAN LAP TRUOC MA #898 (ban Main/Dealer) lam dung: Main dung t.ROID > sr.ROID (chi lay bao gia TRUOC DO); ban _WH dung t.ROID <> sr.ROID (bo han rang buoc truoc do, chi con khac chinh no) => ban _WH co the tra ve ActualDeliveryDate cua mot RO TAO SAU claim hien tai â€” vo nghia voi muc dich that. Nhieu kha nang la DIVERGENCE theo thoi gian (mot ben duoc sua sau, ben kia bi bo quen), khong phai loi go nham don le",
            confirmsKnownCommonCenterPrefixPattern = "AM TINH â€” xac nhan lai pattern da biet #655/#663/#671/#900: tien to [@strDBName_CommonCenter] cho Ser_MST_ROWarrantyType/Mst_Dealer co o ban Main/Dealer nhung KHONG co o ban _WH â€” van dung luat da chot o #900 (phan giai theo TUNG HAM, khong theo Main-hay-WH)",
            miniAvoidsWhBugByArchitecture = "Mini KHONG co kien truc tach Main/WH (mot CSDL don) nen KHONG co song sinh WH de port rieng â€” endpoint prior-part-delivery (#898) da dung DUNG logic Id < thisRo.Id (khop ban Main/Dealer dung), tu dong tranh duoc loi cua ban _WH. RLUU_Get_WH khong co khoi logic nay nen khong ap dung",
        })).RequireAuthorization();

        app.MapGet("/api/_meta/htmv-rluu-report-audit", () => Results.Ok(new
        {
            scope897 = "#897: Ser_ROWarrantyReportHTMV_Get_New20230417 â€” BizCarSv.WarrantyReport.cs:22633 (425 dong). Ser_ROWarrantyReportHTC_RLUU_Get_New20230417 (:21215) da doi chieu dong-doi-dong voi RLU_Get/#896 â€” CHI khac dung mot literal (RLU% -> RLUU%) => KHONG can code moi, vinPrefix=RLUU tren endpoint #896 da phu dung",
            htmvIsSetSubtraction = "HTMV_Get PHAN VUNG DONG XE BANG PHEP TRU TAP HOP, AN TRONG HAI HANG SO CUC BO: strFrameNoFIXConditionList = like RLU%, strFrameNoFIX_RLUUConditionList = not like RLUU% â€” ca hai qua SqlUtils.BuildClause (tham so hoa DUNG KY THUAT, khong injection) nhung GIA TRI khong den tu tham so WS nao, la hang cuc bo khai trong than ham dĂ¹ chu ky ham KHONG khai bao chung. Ket hop AND = FrameNo LIKE RLU% AND FrameNo NOT LIKE RLUU% = dung nghia RLU tru RLUU",
            confirmsHang413NewShape = "XAC NHAN HO #413 (HANG KHAC GIA TRI) O DANG MOI: tham so hoa dung KY THUAT (chong injection qua BuildClause) nhung GIA TRI van bi khoa cung â€” khac #896 (literal thang trong SQL) chi o LOP BOC, khong o ban chat",
            rluzCommentedOutIsIntentionalDebt = "AM TINH: zzzzClauseWhere_FrameNoFix_RLUZConditionList bi COMMENT (dong thu ba cung khoi) cho thay TUNG co dong xe thu ba RLUZ dinh dua vao loai tru nhung bi bo do â€” no ky thuat CO CHU Y, khong phai quen",
            miniAddsExcludeVinPrefixNoCodeDuplication = "Mini them excludeVinPrefix (cau hinh duoc) vao CUNG endpoint GET /api/warrantyclaims/report/htc (#895/#896) â€” vinPrefix=RLU&excludeVinPrefix=RLUU tai tao dung HTMV_Get ma khong nhan ban code, va WS caller gio CHON DUOC dong xe can loai tru thay vi phai sua nguon",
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
            // #978: nguá»“n `td.*, ro.RONo, ro.StartDate, ro.FinishedDate, ro.FrameNo, ro.PlateNo, ro.BatteryNo,
            // ro.SerialNo, ro.WarrantyExpiresDate, car.CusConfirmedWarrantyDate` â€” port cÅ© chá»‰ láº¥y FrameNo qua xe,
            // bá» sĂ³t toĂ n bá»™ cá»¥m ngĂ y/PT á»Ÿ cáº¥p Lá»†NH Sá»¬A (RepairOrder) nĂ y.
            var roNos = claims.Where(x => x.RONo != null).Select(x => x.RONo!).Distinct().ToList();
            var ros = await db.RepairOrders.Where(x => x.OrgId == t.OrgId && roNos.Contains(x.RONo)).AsNoTracking().ToListAsync();
            // #979: nguá»“n ná»‘i thĂªm `smstrwt` (tĂªn loáº¡i BCBH), `smpt` (mĂ£+tĂªn PT Lá»–I qua `td.PartIDError`),
            // vĂ  hai báº£ng táº¡m CVC/PTC (dĂ²ng CĂ”NG/PT Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u "chĂ­nh" cá»§a Ä‘á» nghá»‹) â€” 5 cá»¥m cá»™t port cÅ©
            // chÆ°a tá»«ng ghĂ©p dĂ¹ entity liĂªn quan Ä‘Ă£ cĂ³ sáºµn tá»« trÆ°á»›c (#369/#396).
            var rowTypeMasterList = await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var partIdsError = claims.Where(x => x.PartIDError != null).Select(x => x.PartIDError!).Distinct().ToList();
            var errorParts = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && partIdsError.Contains(x.PartID!)).AsNoTracking().ToListAsync();
            // #984: nguá»“n cĂ²n tráº£ riĂªng "Láº¥y ra log" (`Ser_ROWarrantyReportTransaction â€¦ and rt.CurrentStatus <> 'PEND'`)
            // trong CĂ™NG DataSet â€” port cÅ© cĂ³ endpoint riĂªng (`ServiceWarrantyClaimTransactions`) nhÆ°ng chÆ°a tá»«ng
            // nhĂºng vĂ o chĂ­nh #895 khi `includeDetail=true`.
            var claimTransactions = includeDetail
                // merge: doc tu bang THUC SU duoc ghi (ban twin ServiceWarrantyClaimTransaction chua tung co dong INSERT)
                ? await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && claimIds.Contains(x.ClaimId) && x.CurrentStatus != "PEND").AsNoTracking().ToListAsync()
                : new List<WarrantyClaimTransaction>();
            static string? WarrantyStatusText(string? code) => code switch
            {
                "SENT" => "Chá» xem xĂ©t", "PEND" => "ChÆ°a gá»­i", "CONF" => "Chá» duyá»‡t",
                "ACCE" => "Cháº¥p thuáº­n B.H", "REJ" => "KhĂ´ng duyá»‡t", "REVERT" => "HTC HoĂ n tráº£",
                _ => null,
            };

            var items = claims.Select(c =>
            {
                var car = c.CarID is null ? null : cars.FirstOrDefault(x => x.CarID == c.CarID);
                var dealer = c.DealerCode is null ? null : dealers.FirstOrDefault(x => x.DealerCode == c.DealerCode);
                var ro = c.RONo is null ? null : ros.FirstOrDefault(x => x.RONo == c.RONo);   // #978
                var svc = svcItems.Where(x => x.ClaimId == c.Id);
                var parts = partItems.Where(x => x.ClaimId == c.Id);
                // Vi FIX: CUNG MOT cong thuc cho tong lan chi tiet â€” Mini VAT la decimal khong-null nen khong
                // dinh bug NULL cua nguon, nhung van cong DU moi dong (khong dung SUM co the bo qua NULL nhu nguon).
                var totalAmount = svc.Sum(x => x.Factor * x.Price * (1 + x.VAT / 100m))
                    + parts.Sum(x => x.Factor * x.Price * x.Quantity * (1 + x.Vat / 100m));
                // #979: `rsvCVC`/`rspPTC` nguá»“n KHĂ”NG group theo dĂ²ng nĂ o lĂ  "chĂ­nh" â€” inner join theo ROWID nĂªn
                // náº¿u cĂ³ NHIá»€U dĂ²ng CVC/PTC thĂ¬ káº¿t quáº£ nhĂ¢n báº£n dĂ²ng claim (1 claim ra nhiá»u dĂ²ng SQL); port á»Ÿ
                // Ä‘Ă¢y láº¥y dĂ²ng Äáº¦U (tÆ°Æ¡ng Ä‘Æ°Æ¡ng hĂ nh vi hiá»ƒn thá»‹ "1 dĂ²ng Ä‘áº¡i diá»‡n" mĂ  bĂ¡o cĂ¡o cháº¥p thuáº­n Ä‘Ă£ dĂ¹ng).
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
                    partIdPtc = ptc?.PartCode,   // #979: nguá»“n PTC chá»‰ tráº£ PartID+PartCode, khĂ´ng cĂ³ tĂªn riĂªng
                    frameNo = car?.FrameNo, warrantyRegistrationDate = c.WarrantyRegistrationDate,
                    // #978: cá»¥m ngĂ y/PT cáº¥p Lá»†NH Sá»¬A â€” nguá»“n láº¥y tá»« `ro.*`, khĂ´ng pháº£i tá»« xe/claim.
                    roStartDate = ro?.StartDate, roFinishedDate = ro?.FinishedDate, roPlateNo = ro?.LicensePlate,
                    roBatteryNo = ro?.BatteryNo, roSerialNo = ro?.SerialNo, roWarrantyExpiresDate = ro?.WarrantyExpiresDate,
                    cusConfirmedWarrantyDate = car?.CusConfirmedWarrantyDate,
                    // #980: khá»‘i Detail nguá»“n (`zzzzClauseSelect_ROWarrantyDetail`) cĂ²n tráº£ `AMOUNTBEFOREVAT` (khĂ¡c
                    // `AMOUNT` Ä‘Ă£ cĂ³) + `BulletinID` (dĂ²ng cĂ´ng) + `FlagMainPart` (dĂ²ng PT, khĂ¡c `RowPartType`/PTC á»Ÿ #979).
                    // #984: "Láº¥y ra log" â€” nguá»“n loáº¡i CurrentStatus='PEND' (bÆ°á»›c táº¡o máº·c Ä‘á»‹nh, khĂ´ng Ä‘Ă¡ng xem láº¡i).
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
                onlyExistsOnMachine150_895 = "#895: Ser_ROWarrantyReportHTC_Get_New20230417 â€” BizCarSv.WarrantyReport.cs:17780 (426 dong). Hang doi 29",
                totalAmountMissesNullVatLines = "TONG TIEN THIEU BAO VE NULL VAT MA CHI TIET THI CO: #tbl_rsv/#tbl_rsp tinh Factor*Price+Factor*Price*VAT*0.01 KHONG kiem VAT is null; khoi Detail (ServiceItems/PartItem) tinh CUNG khai niem nhung CO guard (case when VAT is null or VAT=0 then Factor*Price else ...). Mot dong VAT NULL bi SUM() LOAI KHOI TONG (SQL Server bo qua NULL trong SUM) => TotalAmount THIEU dung phan dong do, trong khi bang chi tiet ngay ben canh van hien du",
                innerJoinsHideClosedDealerHistory = "HAI inner join LAM CLAIM CU CUA DAI LY DA DONG BIEN MAT KHOI MAN HTC: inner join ser_car (xe bi xoa => mat claim) va inner join Mst_Dealer ... and DealerStatus = 1 (dai ly NGUNG hoat dong => MOI claim lich su cua dai ly do bien mat khoi man xem cua HANG, ke ca claim da duyet tu nhieu nam truoc). Ho #410, hau qua nang hon vi day la man tong hop cua HANG",
                htcrownoAcceOnlyIsIntentional = "AM TINH: zzB_tbl_..._HTCROWNo truyen cung ACCE â€” HTCROWNo chi ton tai cho claim da CHAP THUAN, cac trang thai khac NULL la DUNG THIET KE, khong phai bug",
            });
        }).RequireAuthorization();

        // #5908 FrmWarrantyReportHTC_HTMV_Search/_RLU_Search/_RLUU_Search (Views/Warranty) gá»i cĂ¡c biáº¿n thá»ƒ
        //   `Ser_ROWarrantyReportHTMV_Get`/`_HTC_RLU_Get`/`_HTC_RLUU_Get` (BizCarSv.WarrantyReport.cs:15276+) â€”
        //   CĂ™NG báº£ng `Ser_ROWarrantyReport` Ä‘Ă£ port á»Ÿ Ä‘Ă¢y, chá»‰ khĂ¡c: (a) luĂ´n Ă©p cá»©ng `car.FrameNo like 'RLU%'`
        //   (khĂ´ng pháº£i tham sá»‘ ngÆ°á»i dĂ¹ng â€” khoĂ¡ cá»©ng theo dĂ²ng xe) + (b) lá»c khoáº£ng ngĂ y CreatedDate
        //   + (c) hiá»ƒn thá»‹ thĂªm DealerName/TotalAmount. ÄÆ¡n-giáº£n-hoĂ¡-cĂ³-chá»§-Ä‘Ă­ch: KHĂ”NG tĂ¡ch route riĂªng cho
        //   3 biáº¿n thá»ƒ VIN-prefix (RLU/RLUU/HTMV dĂ¹ng chung logic, chá»‰ khĂ¡c tiá»n tá»‘ Ă©p cá»©ng) â€” client gá»i
        //   `vin=RLU` (Contains, gáº§n Ä‘Ăºng LIKE 'RLU%') Ä‘á»ƒ mĂ´ phá»ng; Ä‘Ă£ thĂªm 2 gap THáº¬T dĂ¹ng chung cho má»i
        //   biáº¿n thá»ƒ: `fromDate`/`toDate` (lá»c CreatedDate, srr.CreatedDate nguá»“n) + `dealerName` trong output
        //   (join `db.Dealers`, nguá»“n join `Mst_Dealer dl`). TotalAmount Ä‘Ă£ cĂ³ sáºµn field `Amount` denorm.
        app.MapGet("/api/warrantyclaims", async (AppDbContext db, ITenantContext t, string? status, string? plate,
            string? vin, string? dealer, string? roId, string? rowId, string? isGetDetail, string? scope,
            DateTime? fromDate, DateTime? toDate) =>
        {
            var useMasterCar = string.Equals(scope?.Trim(), "wh", StringComparison.OrdinalIgnoreCase);
            var q = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId);
            // #466: hai bá»™ lá»c chĂ­nh cá»§a lá»‘i vĂ o theo lá»‡nh sá»­a chá»¯a (nguá»“n so Báº°NG, khĂ´ng LIKE).
            if (!string.IsNullOrWhiteSpace(roId)) q = q.Where(x => x.ROID == roId!.Trim());
            if (!string.IsNullOrWhiteSpace(rowId)) q = q.Where(x => x.ROWNo == rowId!.Trim());
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.WarrantyStatus == status);
            // #5908: khoáº£ng ngĂ y táº¡o (srr.CreatedDate nguá»“n, FrmWarrantyReportHTC_HTMV_Search/_RLU(U)_Search).
            if (fromDate is not null) q = q.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate is not null) q = q.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            // #470: nhĂ¡nh kho lá»c trĂªn DANH Má»¤C XE, nhĂ¡nh chĂ­nh lá»c trĂªn áº¢NH CHá»¤P cá»§a lá»‡nh.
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
                 
                // #302 Â§12: cá»™t má»›i cĂ³ máº·t á»Ÿ Cáº¢ GET láº«n POST
                x.ROID,
                // #369 Â§12: hai ma phan loai quyet dinh AP LUAT DUYET NAO
                x.ROWTypeCode, x.ROWTypeDtlCode,
                // #322 Â§12: báº£n chá»¥p khĂ¡ch + xe (ghi bá»Ÿi _Update_V2)
                x.ModelID, x.BatteryNo, x.SerialNo,
                x.WarrantyRegistrationDate, x.WarrantyExpiresDate, x.WarrantyKM, x.Note,
                x.UpdatedAt,   // #1306 Â§12
            }).ToListAsync();
            // #5908: tĂªn Ä‘áº¡i lĂ½ (nguá»“n `inner join Mst_Dealer dl on dl.DealerCode = td.DealerCode`).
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
                i.LogLUDateTime, i.LogLUBy, i.CreatedAt, i.UpdatedAt,   // #1440 Â§12
            }).ToList();
            // #466: ba báº£ng báº¯t buá»™c cá»§a nguá»“n (Ser_RO Â· Ser_Customer Â· ser_car) â€” Ä‘áº¿m dĂ²ng bá»‹ nuá»‘t.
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
                filterColumnNote = "scope=main lá»c PlateNo/Vin áº¢NH CHá»¤P trĂªn lá»‡nh (ro.*); scope=wh lá»c theo DANH "
                    + "Má»¤C XE hiá»‡n táº¡i (car.*) â€” Ä‘Ăºng nguá»“n Ser_ROWarrantyReport_Get_WH. Xe Ä‘á»•i biá»ƒn sá»‘ thĂ¬ hai "
                    + "pháº¡m vi cho káº¿t quáº£ khĂ¡c nhau.",
                whBranchMissing = new[] { "loc ROWTypeCode", "loc ROWTID", "ten phu tung loi (Ser_MST_Part)",
                    "order by ROWRTransactionID", "left join dich vu/phu tung/Btl_Bulletin" },
                carOwnerJoinInconsistentAcrossScreens = true,
                carOwnerJoinNote = "Ser_ROWarrantyReport_Get_New20230417 ÄĂƒ Bá» váº¿ `td.cusID = car.CusID` "
                    + "(comment 2022-05-23: khĂ¡ch khĂ´ng báº¯t buá»™c pháº£i giá»‘ng nhau), nhÆ°ng Ser_RO_GetWarranty_V2"
                    + "_New20230417 (#460) VáºªN GIá»® váº¿ Ä‘Ă³ â‡’ hai mĂ n cho káº¿t quáº£ khĂ¡c nhau khi xe Ä‘Ă£ sang tĂªn.",
                pending = items.Count(i => i.WarrantyStatus == "PEND"), sent = items.Count(i => i.WarrantyStatus == "SENT"),
                accepted = items.Count(i => i.WarrantyStatus == "ACCE"), rejected = items.Count(i => i.WarrantyStatus == "REJ"),
                confirmed = items.Count(i => i.WarrantyStatus == "Confirmed"), reverted = items.Count(i => i.WarrantyStatus == "Reverted"),
                items = withLabel });
        }).RequireAuthorization();


        // Äáº¡i lĂ½ táº¡o bĂ¡o cĂ¡o/Ä‘á» nghá»‹ báº£o hĂ nh = `Ser_ROWarrantyReport_Create_20220218` (BizCarSv.WarrantyReport.cs:2015; WS LIVE;
        //   client SerROWarrantyReportSerivce.Create_V2). Thá»© tá»± guard nguá»“n:
        //   (1) RO Ä‘Ă£ cĂ³ bĂ¡o cĂ¡o BH â‡’ Ser_WarrantyReportCode_Exist (CheckROExistROWarrantyReport :147);
        //   (2) ROWTID rá»—ng â‡’ _Create_InvalidROWTID; khĂ´ng cĂ³ trong Ser_MST_ROWarrantyType â‡’ _Update_InvalidROWTID (mĂ£ nguá»“n dĂ¹ng _Update_);
        //   (3) ErrorCodePN rá»—ng â‡’ _InvalidErrorCodePN; (4) ErrorCodeCD rá»—ng â‡’ _InvalidErrorCodeCD;
        //   (5) PartIDError cĂ³ â‡’ pháº£i lĂ  Ser_MST_Part FlagInTST='1'; rá»—ng CHá»ˆ Ä‘Æ°á»£c khi ROWTypeDtlCode âˆˆ {A,B,C} â‡’ _InvalidPartIDError.
        //   WarrantyStatus = PEND; StartDate cáº¯t vá» ngĂ y; chá»‰ ghi tham sá»‘ khĂ¡c rá»—ng; CreatedDate/By + LogLU*.
        //   ROWTID á»Ÿ MiniHTC: khá»›p ROWarrantyType.ROWTID hoáº·c Id (nguá»“n lĂ  khoĂ¡ identity). Guard cÅ© "cáº§n VIN hoáº·c biá»ƒn sá»‘" + Amount â‰¥ 0
        //   cá»§a MiniHTC giá»¯ láº¡i. đŸ“Œ Ná»¢: Note nguá»“n ghi vĂ o Ser_ROWarrantyReportTransaction (lá»‹ch sá»­) â€” chÆ°a cĂ³ báº£ng; dĂ²ng cĂ´ng viá»‡c
        //   (Ser_ROWarrantyReportServiceItems, luáº­t Ä‘Ăºng 1 CVC thuá»™c master BH) â€” cá»¥m sau.
        app.MapPost("/api/warrantyclaims", async (WarrantyClaimDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin) && string.IsNullOrWhiteSpace(dto.PlateNo))
                return Results.BadRequest(new { error = "Cáº§n sá»‘ khung (VIN) hoáº·c biá»ƒn sá»‘." });
            if (dto.Amount < 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n báº£o hĂ nh khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            var roNo = S(dto.RONo)?.ToUpperInvariant();
            if (roNo != null && await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.RONo == roNo))
                return Results.BadRequest(new { error = $"RO {roNo} Ä‘Ă£ cĂ³ bĂ¡o cĂ¡o báº£o hĂ nh.", code = "Ser_WarrantyReportCode_Exist" });
            var rowtid = S(dto.ROWTID);
            if (rowtid is null) return Results.BadRequest(new { error = "ChÆ°a chá»n loáº¡i bĂ¡o cĂ¡o báº£o hĂ nh (ROWTID).", code = "Ser_WarrantyReport_Create_InvalidROWTID" });
            var wtype = (await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).FirstOrDefault(x => x.ROWTID == rowtid || x.Id.ToString() == rowtid);
            if (wtype is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y loáº¡i BCBH hoáº·c loáº¡i chi tiáº¿t BH!", code = "Ser_WarrantyReport_Update_InvalidROWTID", ROWTID = rowtid });
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i PN.", code = "Ser_WarrantyReport_Create_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i CD.", code = "Ser_WarrantyReport_Create_InvalidErrorCodeCD" });
            var partErr = S(dto.PartIDError);
            if (partErr != null)
            {
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partErr && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y phá»¥ tĂ¹ng lá»—i hoáº·c phá»¥ tĂ¹ng lá»—i khĂ´ng pháº£i phá»¥ tĂ¹ng TST!", code = "Ser_WarrantyReport_Create_InvalidPartIDError", PartIDError = partErr });
            }
            else if (wtype.ROWTypeDtlCode is not ("A" or "B" or "C"))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p phá»¥ tĂ¹ng lá»—i (chá»‰ loáº¡i chi tiáº¿t A/B/C Ä‘Æ°á»£c bá» trá»‘ng).", code = "Ser_WarrantyReport_Create_InvalidPartIDError", wtype.ROWTypeDtlCode });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // #415 ROWNo nguá»“n = Sá» RO (FrmWarrantyReport.cs:1434 truyá»n `RONo // as ROWNo`; má»—i RO chá»‰ 1 bĂ¡o cĂ¡o â‡’ duy nháº¥t).
            //   KhĂ´ng cĂ³ RO (MiniHTC cho phĂ©p) â‡’ "BH-" + DealerCode + "-" + yyMMdd + "-" + NNN thay cho "WC"+giá» (trĂ¹ng cĂ¹ng giĂ¢y).
            var bhDealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var bhPat = CmSeq.Pattern("BH-", bhDealer);
            var no = S(dto.ROWNo) ?? roNo ?? CmSeq.Next(await db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId && x.ROWNo.StartsWith(bhPat)).Select(x => x.ROWNo).ToListAsync(), bhPat);
            if (await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.ROWNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ bĂ¡o cĂ¡o báº£o hĂ nh {no} Ä‘Ă£ tá»“n táº¡i.", code = "Ser_WarrantyReportCode_Exist" });
            var c = new ServiceWarrantyClaim { OrgId = t.OrgId, ROWNo = no, DealerCode = dto.DealerCode, RONo = roNo,
                ROWTypeCode = dto.ROWTypeCode, ROWTypeDtlCode = dto.ROWTypeDtlCode,   // #369 Â§12
                Vin = dto.Vin, PlateNo = dto.PlateNo, WarrantyType = dto.WarrantyType, PartCode = dto.PartCode, Description = dto.Description,
                Amount = dto.Amount, WarrantyStatus = "PEND", WarrantySerCode = dto.WarrantySerCode,
                Creator = S(dto.Creator), Assistant = S(dto.Assistant), CusID = S(dto.CusID), CusName = S(dto.CusName), CusAddress = S(dto.CusAddress), CusTel = S(dto.CusTel),
                CheckInDate = dto.CheckInDate, StartDate = dto.StartDate?.Date, FinishedDate = dto.FinishedDate, CusRequest = S(dto.CusRequest), CarStatus = S(dto.CarStatus),
                NaturalCode = S(dto.NaturalCode), CauseCode = S(dto.CauseCode), Km = S(dto.Km), CarID = S(dto.CarID), ROWTID = rowtid,
                ErrorCodePN = S(dto.ErrorCodePN), ErrorCodeCD = S(dto.ErrorCodeCD), PartIDError = partErr, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
                // merge session-a #302/#322: báº£n chá»¥p xe + ROID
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
            note = "Trá»¥c Äá»˜C Láº¬P vá»›i Status duyá»‡t ná»™i bá»™; nguá»“n set 'P' ngay khi táº¡o Ä‘á» nghá»‹."
        })).RequireAuthorization();


        // Ghi káº¿t quáº£ Ä‘á»“ng bá»™ HMC (bá»™ Ä‘áº©y API gá»i láº¡i sau khi cĂ³ pháº£n há»“i cá»§a hĂ£ng).
        // ===== đŸ”´đŸ”´đŸ”´ #778 `Ser_ROWarrantyReport_SendHMC` / `_SendHMC_Auto` â€” HAI MĂY CHáº Y HAI LOGIC KHĂC NHAU =====
        // Tráº£ ná»£ má»Ÿ á»Ÿ #695 ("cáº·p `Ser_ROWarrantyReport_*` KHĂ”NG dĂ¹ng cĂ¡ch bá» bá»™ lá»c ngĂ y â€” pháº£i kiá»ƒm riĂªng").
        // Vá» bá»c: `_SendHMC` `WarrantyReport.cs:22782-22911` md5 `6796f1ad` (119 dĂ²ng) Â· `_SendHMC_Auto` `:22912-23124`
        // md5 `7647e931` (191 dĂ²ng) â€” **hĂ m cuá»‘i file**, pháº£i dĂ¹ng cĂ´ng thá»©c cĂ³ fallback `[ -z "$E" ] && E=$((L+1))`
        // (khĂ´ng cĂ³ fallback thĂ¬ md5 ra `d41d8cd9` = md5 cá»§a chuá»—i rá»—ng â€” báº«y Ä‘Ă£ gáº·p á»Ÿ #724/#729).
        //
        // đŸ”´đŸ”´đŸ”´ **BÆ¯á»C 3B LĂ’I RA CHĂNH Lá»†CH NGHIá»†P Vá»¤ THáº¬T GIá»®A HAI MĂY â€” KHĂ”NG PHáº¢I KHOáº¢NG TRáº®NG**
        //   `BizCarSv.WarrantyReport.cs`: laptop **23124** dĂ²ng Â· mĂ¡y 150 **23646** dĂ²ng (chĂªnh **522**).
        //   Äá»‹nh vá»‹ theo TĂN trĂªn tá»«ng mĂ¡y:
        //     laptop: `Ser_ROWarrantyReport_SendHMCX` `:9149` â€” vĂ  **chá»‰ cĂ³ báº£n nĂ y**;
        //     150   : `â€¦SendHMCX` `:9149` **vĂ ** `â€¦SendHMCX_**20260227**` `:9659` â† **laptop KHĂ”NG cĂ³**.
        //   Quan trá»ng hÆ¡n lĂ  **ai gá»i báº£n nĂ o**:
        //     laptop `:22835` vĂ  `:23015` â†’ gá»i `Ser_ROWarrantyReport_SendHMCX(` (báº£n cÅ©)
        //     150    `:23356` vĂ  `:23537` â†’ gá»i `Ser_ROWarrantyReport_SendHMCX_**20260227**(` (báº£n má»›i)
        //   â‡’ **CĂ¹ng tĂªn hĂ m public, cĂ¹ng nghiá»‡p vá»¥ "Ä‘áº©y bĂ¡o cĂ¡o báº£o hĂ nh sang HMC", nhÆ°ng thĂ¢n tháº­t KHĂC NHAU tuá»³ mĂ¡y.**
        //     ÄĂ¢y lĂ  chĂªnh lá»‡ch **nghiá»‡p vá»¥**, vĂ  nĂ³ náº±m Ä‘Ăºng á»Ÿ Ä‘Æ°á»ng gá»­i dá»¯ liá»‡u sang **hĂ£ng**.
        //   â‡’ đŸ“Œ **Ná»¢**: chÆ°a biáº¿t báº£n nĂ o Ä‘ang cháº¡y trĂªn mĂ´i trÆ°á»ng tháº­t. Port dÆ°á»›i Ä‘Ă¢y theo báº£n **150** (má»›i hÆ¡n, vĂ 
        //     mĂ¡y 150 lĂ  mĂ¡y dev chĂ­nh), nhÆ°ng ghi cá» Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng Ä‘Ă£ chá»‘t.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N 150 (`â€¦_20260227`): GUARD NGÆ¯á»¢C Háº²N Vá»I COMMENT NGAY TRĂN NĂ“**
        //     `//Náº¿u BCBH Ä‘Ă£ gá»­i HMC thĂ nh cĂ´ng thĂ¬ **khĂ´ng cho gá»­i láº¡i**`
        //     `if (!StringUtils.StringEqual(strHMCApiStatus, TConst.HMCApiStatus.**Success**))`
        //     `{ â€¦ throw â€¦_SendHMCX_HMCApiStatusNotMatch; }`
        //   Äá»c Ä‘Ăºng: **nĂ©m lá»—i khi tráº¡ng thĂ¡i KHĂC `Success`** â‡’ **cháº·n Ä‘Ăºng nhá»¯ng ca cáº§n gá»­i** (`Pending` = chÆ°a gá»­i,
        //     `Fail` = gá»­i lá»—i cáº§n gá»­i láº¡i), vĂ  **cho gá»­i láº¡i** Ä‘Ăºng ca Ä‘Ă£ thĂ nh cĂ´ng â€” tá»©c **ngÆ°á»£c hoĂ n toĂ n** Ă½ Ä‘á»‹nh.
        //   âªâª **ChĂ­nh thĂ´ng bĂ¡o lá»—i cá»§a nĂ³ xĂ¡c nháº­n Ä‘iá»u Ä‘Ă³**: khá»‘i `alParamsCoupleError` ngay trĂªn `throw` ghi
        //     `"Check.HMCApiStatusListToCheck", string.Format("{0},{1}", TConst.HMCApiStatus.**Pending**, TConst.HMCApiStatus.**Fail**)`
        //     â‡’ **danh sĂ¡ch há»£p lá»‡ mĂ  tĂ¡c giáº£ tá»± khai lĂ  `{Pending, Fail}`** â‡’ Ä‘iá»u kiá»‡n Ä‘Ăºng pháº£i lĂ 
        //     `if (status NOT IN {Pending, Fail}) throw`. KhĂ´ng cáº§n suy Ä‘oĂ¡n: **guard vĂ  thĂ´ng bĂ¡o cá»§a chĂ­nh nĂ³ mĂ¢u thuáº«n nhau**.
        //
        // âªâª **Ă‚M TĂNH â€” `if (strHMCApiStatus != TConst.Stage.Approved)` á»Ÿ Báº¢N LAPTOP KHĂ”NG pháº£i bug hĂ nh vi**
        //   Thoáº¡t Ä‘á»c lĂ  so `HMCApiStatus` vá»›i háº±ng thuá»™c lá»›p **`Stage`** â€” hai miá»n giĂ¡ trá»‹ khĂ¡c nhau â‡’ tÆ°á»Ÿng Ä‘iá»u kiá»‡n luĂ´n Ä‘Ăºng.
        //   Má»Ÿ cáº£ hai lá»›p háº±ng (`Const.Main.cs`): `HMCApiStatus.Pending = "**P**"` Â· `Success = "**A**"` Â· `Fail = "**R**"`;
        //     `Stage.Approved = "**A**"` â‡’ **tĂ¬nh cá» CĂ™NG giĂ¡ trá»‹ "A"** â‡’ `!= Stage.Approved` **thá»±c cháº¥t** lĂ 
        //     `!= HMCApiStatus.Success` â‡’ **Ä‘Ăºng Ă½ nghiá»‡p vá»¥**.
        //   â‡’ KhĂ´ng pháº£i bug hĂ nh vi, mĂ  lĂ  **bug báº£o trĂ¬**: Ä‘á»•i `Stage.Approved` sang giĂ¡ trá»‹ khĂ¡c lĂ  logic HMC vá»¡ cĂ¢m.
        //     ÄĂºng tinh tháº§n "Háº°NG â‰  GIĂ TRá»" â€” má»Ÿ ra má»›i biáº¿t hai lá»›p háº±ng khĂ¡c nhau **tĂ¬nh cá» trĂ¹ng giĂ¡ trá»‹**.
        // đŸ”´ **Báº¢N CÅ¨ VĂ€ Báº¢N Má»I YĂU Cáº¦U HAI TRáº NG THĂI Äáº¦U VĂ€O KHĂC NHAU**:
        //     laptop: `CheckExistROWarrantyReport(â€¦, Ser_WarrantyReport_Status.**Accepted**, â€¦)`  (`ACCE`)
        //     150   : `CheckExistROWarrantyReport(â€¦, Ser_WarrantyReport_Status.**Confirmed**, â€¦)` (`CONF`)
        //   â‡’ CĂ¹ng má»™t nĂºt "gá»­i HMC": mĂ¡y nĂ y Ä‘Ă²i bĂ¡o cĂ¡o **Ä‘Ă£ Ä‘Æ°á»£c cháº¥p nháº­n**, mĂ¡y kia Ä‘Ă²i **Ä‘ang chá» duyá»‡t**.
        // âª Báº£n laptop **khĂ´ng cĂ³** guard cháº·n gá»­i trĂ¹ng â€” chá»‰ Ä‘á»c `strHMCApiStatus` rá»“i ghi chĂº
        //   `//Náº¿u Ä‘Ă£ duyá»‡t BCBH láº§n 1 vĂ  gá»­i thĂ nh cĂ´ng. thĂ¬ cĂ¡c láº§n duyá»‡t vĂ  gá»­i láº¡i BCBH váº«n lÆ°u thĂ´ng tin láº§n 1`
        //   â‡’ báº£n cÅ© **cá»‘ Ă½ cho gá»­i láº¡i**; báº£n má»›i Ä‘á»‹nh thĂªm guard nhÆ°ng **viáº¿t ngÆ°á»£c**.
        // TWIN: báº£n LIVE trĂªn mĂ¡y 150 lĂ  `Ser_ROWarrantyReport_SendHMCX_20260227` â€” báº£n laptop KHĂ”NG cĂ³ hĂ m nĂ y.
        // đŸ”´ JOB QUĂ‰T á»©ng viĂªn Ä‘áº©y HMC â€” port tá»« báº£n biz CHá»ˆ CĂ“ TRĂN MĂY 150 (WarrantyReport.cs:23477-23505).
        // Báº£n laptop lá»c `WarrantyStatus = 'ACCE'` (Accepted) vĂ  KHĂ”NG lá»c hĂ£ng báº£o hĂ nh; báº£n 150 Ä‘á»•i thĂ nh
        // tráº¡ng thĂ¡i Confirmed + CHá»ˆ hĂ£ng HMC/HTMV. Port cÅ© khĂ´ng cĂ³ job nĂ y â‡’ khĂ´ng cĂ³ cĂ¡ch láº¥y danh sĂ¡ch cáº§n Ä‘áº©y.
        app.MapGet("/api/warrantyclaims/hmc-pending", async (AppDbContext db, ITenantContext t, string? dealer) =>
        {
            // Cá»­a sá»• thá»i gian cá»§a nguá»“n: 3 ngĂ y gáº§n nháº¥t, LĂ™I THĂM 5 GIá»œ.
            // LĂ½ do ghi ngay trong nguá»“n: "trĂ¡nh job cháº¡y lĂ¢u cháº¡y vĂ o sĂ¡ng sá»›m hĂ´m sau ==> bá» sĂ³t BCBH".
            var fromDate = DateTime.Now.AddDays(-3).AddHours(-5).Date;

            var qy = db.ServiceWarrantyClaims.Where(x => x.OrgId == t.OrgId
                // Ä‘áº¡i lĂ½ test cá»§a idocNet â€” nguá»“n loáº¡i trá»« tháº³ng trong cĂ¢u SQL
                && x.DealerCode != "VN101"
                // chÆ°a Ä‘áº©y (P) hoáº·c chÆ°a cĂ³ tráº¡ng thĂ¡i Ä‘á»“ng bá»™
                && (x.HMCApiStatus == "P" || x.HMCApiStatus == "")
                // tráº¡ng thĂ¡i duyá»‡t: báº£n 150 Ä‘á»•i tá»« Accepted sang Confirmed
                && x.WarrantyStatus == "CONF"
                // chá»‰ hĂ£ng HMC/HTMV â€” Ä‘iá»u kiá»‡n Má»I cá»§a báº£n 150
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
                return Results.BadRequest(new { error = $"Tráº¡ng thĂ¡i há»£p lá»‡: {string.Join(", ", hmcApiStatusNames.Keys)}" });

            // đŸ”´ Guard Má»I cá»§a báº£n _20260227: chá»‰ Ä‘áº©y HMC khi Ä‘á» nghá»‹ Ä‘ang á»Ÿ tráº¡ng thĂ¡i duyá»‡t "CONF"
            // (`CheckExistROWarrantyReport(..., Ser_WarrantyReport_Status.Confirmed, ...)`).
            if (c.WarrantyStatus != "CONF")
                return Results.BadRequest(new { error = $"Chá»‰ Ä‘áº©y HMC khi Ä‘á» nghá»‹ á»Ÿ tráº¡ng thĂ¡i CONF (Ä‘ang: {c.WarrantyStatus})." });

            // Guard: Ä‘Ă£ gá»­i THĂ€NH CĂ”NG ("A") thĂ¬ KHĂ”NG gá»­i láº¡i.
            // â ï¸ á» nguá»“n, ÄIá»€U KIá»†N CODE vĂ  COMMENT/tham sá»‘ lá»—i MĂ‚U THUáºªN nhau:
            //    comment + `HMCApiStatusListToCheck` ghi há»£p lá»‡ = "Pending,Fail" (chá»‰ cho gá»­i khi P hoáº·c R),
            //    nhÆ°ng biá»ƒu thá»©c láº¡i lĂ  `if (status != Success) throw`.
            //    Port theo COMMENT + danh sĂ¡ch há»£p lá»‡ vĂ¬ Ä‘Ă³ má»›i khá»›p nghiá»‡p vá»¥ "Ä‘Ă£ gá»­i thĂ nh cĂ´ng thĂ¬ thĂ´i".
            //    ÄĂƒ FLAG trong sá»• theo dĂµi Ä‘á»ƒ ngÆ°á»i xĂ¡c nháº­n â€” khĂ´ng tá»± quyáº¿t lĂ  bug cá»§a nguá»“n.
            if (c.HMCApiStatus == "A")
                return Results.BadRequest(new { error = "Äá» nghá»‹ Ä‘Ă£ Ä‘á»“ng bá»™ thĂ nh cĂ´ng sang HMC, khĂ´ng gá»­i láº¡i." });

            c.HMCApiStatus = target;
            c.SyncHMCDateTime = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.ClmRcptNo)) c.ClmRcptNo = dto.ClmRcptNo.Trim();

            if (target == "A")
            {
                // Chá»‰ láº§n gá»­i THĂ€NH CĂ”NG má»›i tÄƒng Ä‘áº¿m (nguá»“n: `HMCApiQtyA = iHMCApiQtyACur`).
                var previousSuccess = c.HMCApiQtyA;   // sá»‘ láº§n Ä‘Ă£ gá»­i thĂ nh cĂ´ng TRÆ¯á»C láº§n nĂ y
                c.HMCApiQtyA = previousSuccess + 1;
                // Tá»« láº§n Ä‘áº©y THá»¨ 2 trá»Ÿ Ä‘i: Ä‘á»•i "-" trong sá»‘ serial claim thĂ nh chá»¯ cĂ¡i theo sá»‘ láº§n Ä‘Ă£ gá»­i.
                // Láº§n 1 giá»¯ nguyĂªn; láº§n 2 = A; láº§n 3 = Bâ€¦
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


        // #394: tráº£ báº£ng nhĂ£n tráº¡ng thĂ¡i theo MĂ€N. Máº·c Ä‘á»‹nh `biz`; `?screen=approve` cho há»™p thoáº¡i duyá»‡t.
        app.MapGet("/api/warrantyclaims/statusnames", (string? screen) =>
        {
            var key = string.IsNullOrWhiteSpace(screen) ? "biz" : screen!.Trim().ToLowerInvariant();
            if (!warrantyClaimStatusNamesByScreen.TryGetValue(key, out var map))
                return Results.BadRequest(new { error = "screen pháº£i lĂ  biz | approve.", screen = key });
            return Results.Ok(new
            {
                screen = key,
                names = map.Select(kv => new { code = kv.Key, name = kv.Value }),
                screens = warrantyClaimStatusNamesByScreen.Keys,
                note = "CĂ¹ng SĂU tráº¡ng thĂ¡i nhÆ°ng nguá»“n cĂ³ TĂM háº±ng nhĂ£n: Rejected vĂ  Reverted má»—i cĂ¡i hai cĂ¡ch gá»i "
                    + "(báº£n UI cá»§a mĂ n duyá»‡t vs báº£n nghiá»‡p vá»¥). Giá»¯ cáº£ hai, tĂ¡ch theo mĂ n.",
                divergentCodes = new[] { "Rejected", "Reverted" },
            });
        }).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/rowparttypes", () => Results.Ok(new
        {
            types = rowPartTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
            note = "Báº¯t buá»™c nháº­p cho má»—i dĂ²ng PT; má»—i Ä‘á» nghá»‹ chá»‰ Ä‘Æ°á»£c ÄĂNG 1 dĂ²ng PTC.",
            partOrderTypes = new[] { new { code = "TST", name = "Mua qua Ä‘Æ¡n Ä‘áº·t TST" }, new { code = "OTHER", name = "Nguá»“n khĂ¡c" } },
        })).RequireAuthorization();


        app.MapGet("/api/warrantyclaims/{id}/parts", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id)
                .OrderBy(x => x.Id).Select(x => new
                {
                    x.Id, x.ClaimId, x.PartCode, x.PartName, x.RowPartType, x.PartOrderType, x.PartOrderNo,
                    x.Quantity, x.Price, x.Factor, x.Vat, x.InsurancePrice, x.ExpenseType, x.WarrantyStatus,
                    x.FlagMainPart, x.Note, x.CreatedAt, x.UpdatedAt, x.ApprovedDate, x.ApprovedBy,   // #1448 Â§12
                    // #1485 Â§12: ba cot nguon `Ser_ROWarrantyReportPartItems` ma entity Mini thieu.
                    x.PartID, x.PartTypeID, x.PartGroupID,
                    // #1468 Â§12: nguá»“n ProcessSaveROWarrantyReportItems (WarrantyReport.cs:169) ghi Ä‘á»§ 4 cá»™t nháº­t kĂ½
                    // (= strPartnerUserCode) cho dĂ²ng PHá»¤ TĂ™NG; POST /parts Ä‘Ă£ ghi nhÆ°ng GET nĂ y chÆ°a echo ra.
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                    rowPartTypeName = rowPartTypeNames.ContainsKey(x.RowPartType) ? rowPartTypeNames[x.RowPartType] : x.RowPartType,
                    amount = x.Quantity * x.Price * x.Factor,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(i => i.amount), items });
        }).RequireAuthorization();


        // ThĂªm 1 dĂ²ng phá»¥ tĂ¹ng vĂ o Ä‘á» nghá»‹ báº£o hĂ nh â€” port Äá»¦ chuá»—i guard cá»§a nguá»“n.
        app.MapPost("/api/warrantyclaims/{id}/parts", async (
            long id, WarrantyClaimPartItemDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y Ä‘á» nghá»‹ báº£o hĂ nh." });

            var partCode = (dto.PartCode ?? "").Trim();
            if (partCode.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ phá»¥ tĂ¹ng." });

            // Guard 1 (nguá»“n): loáº¡i phá»¥ tĂ¹ng KHĂ”NG Ä‘Æ°á»£c trá»‘ng vĂ  pháº£i thuá»™c PTC/PTTT/VTP.
            var rowPartType = (dto.RowPartType ?? "").Trim().ToUpperInvariant();
            if (rowPartType.Length == 0)
                return Results.BadRequest(new { error = $"PT {partCode} loáº¡i phá»¥ tĂ¹ng khĂ´ng Ä‘Æ°á»£c trá»‘ng!" });
            if (!rowPartTypeNames.ContainsKey(rowPartType))
                return Results.BadRequest(new { error = $"Loáº¡i phá»¥ tĂ¹ng khĂ´ng há»£p lá»‡ (chá»‰ PTC/PTTT/VTP), nháº­n: {rowPartType}." });

            // Guard 2 (nguá»“n, biáº¿n bCheckPTC): má»—i Ä‘á» nghá»‹ chá»‰ Ä‘Æ°á»£c ÄĂNG 1 phá»¥ tĂ¹ng chĂ­nh.
            // â ï¸ Nguá»“n CĂ“ Ä‘oáº¡n báº¯t buá»™c pháº£i cĂ³ PTC nhÆ°ng Ä‘Ă£ COMMENT (dĂ²ng ~1285) â‡’ KHĂ”NG port thĂ nh rĂ ng buá»™c.
            if (rowPartType == "PTC")
            {
                var hasPtc = await db.WarrantyClaimPartItems
                    .AnyAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.RowPartType == "PTC");
                if (hasPtc) return Results.BadRequest(new { error = "BĂ¡o cĂ¡o báº£o hĂ nh chá»‰ cĂ³ 1 phá»¥ tĂ¹ng chĂ­nh!" });
                // #413 nguá»“n (:960): PTC pháº£i lĂ  Ser_MST_Part FlagInTST = '1' â‡’ "{mĂ£} khĂ´ng thuá»™c danh sĂ¡ch phá»¥ tĂ¹ng chĂ­nh!".
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partCode && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = $"{partCode} khĂ´ng thuá»™c danh sĂ¡ch phá»¥ tĂ¹ng chĂ­nh!", code = "Ser_WarrantyReport_Create_InvalidROWPartType" });
            }

            // Guard 3 (nguá»“n): nguá»“n gá»‘c phá»¥ tĂ¹ng báº¯t buá»™c vĂ  chá»‰ nháº­n TST/OTHER.
            var partOrderType = (dto.PartOrderType ?? "").Trim().ToUpperInvariant();
            if (partOrderType.Length == 0)
                return Results.BadRequest(new { error = "ChÆ°a cĂ³ nguá»“n gá»‘c phá»¥ tĂ¹ng!" });
            if (partOrderType != "TST" && partOrderType != "OTHER")
                return Results.BadRequest(new { error = "Nguá»“n gá»‘c phá»¥ tĂ¹ng khĂ´ng há»£p lá»‡!" });

            var partOrderNo = (dto.PartOrderNo ?? "").Trim();
            if (partOrderType == "TST")
            {
                // Guard 4 (nguá»“n): TST thĂ¬ sá»‘ Ä‘Æ¡n hĂ ng báº¯t buá»™c.
                if (partOrderNo.Length == 0) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ Ä‘Æ¡n hĂ ng!" });

                // Guard 5 (nguá»“n): Ä‘Æ¡n hĂ ng pháº£i Tá»’N Táº I vĂ  Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t/hoĂ n thĂ nh, cĂ³ Ä‘Ăºng dĂ²ng phá»¥ tĂ¹ng nĂ y.
                var order = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo == partOrderNo);
                // đŸ”´ #237 GUARD CHáº¾T CĂ‚M (do #234 Ä‘á»•i tá»« vá»±ng): guard nĂ y so vá»›i "Approved"/"Finished" trong khi
                //    #234 Ä‘Ă£ chuyá»ƒn `OrderPartStatus` sang mĂ£ 1 kĂ½ tá»± "A"/"F" â‡’ Ä‘iá»u kiá»‡n LUĂ”N ÄĂNG â‡’ **má»i sá»‘ Ä‘Æ¡n
                //    hĂ ng TST Ä‘á»u bá»‹ bĂ¡o "khĂ´ng há»£p lá»‡"**. Grep cá»§a #234 chá»‰ tĂ¬m `== "Finished"` nĂªn trÆ°á»£t dáº¡ng `!=`.
                if (order is null || (order.OrderPartStatus != "A" && order.OrderPartStatus != "F"))
                    return Results.BadRequest(new { error = "Sá»‘ Ä‘Æ¡n hĂ ng khĂ´ng há»£p lá»‡!" });
                var line = await db.OrderPartLines
                    .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartId == order.Id && x.PartCode == partCode);
                if (line is null) return Results.BadRequest(new { error = "Sá»‘ Ä‘Æ¡n hĂ ng khĂ´ng há»£p lá»‡!" });

                // Guard 6 (nguá»“n): tá»•ng SL trĂªn Má»ŒI Ä‘á» nghá»‹ báº£o hĂ nh (trá»« Ä‘á» nghá»‹ bá»‹ tá»« chá»‘i) pháº£i <= SL duyá»‡t cá»§a Ä‘Æ¡n.
                var usedQty = await db.WarrantyClaimPartItems
                    .Where(x => x.OrgId == t.OrgId && x.ClaimId != id && x.PartOrderType == "TST"
                                && x.PartOrderNo == partOrderNo && x.PartCode == partCode)
                    .Join(db.ServiceWarrantyClaims.Where(w => w.OrgId == t.OrgId && w.WarrantyStatus != "REJ"),
                          x => x.ClaimId, w => w.Id, (x, w) => x.Quantity)
                    .SumAsync();
                if (line.OrderQty < usedQty + dto.Quantity)
                    return Results.BadRequest(new { error = $"Sá»‘ lÆ°á»£ng phá»¥ tĂ¹ng BCBH pháº£i <= sá»‘ lÆ°á»£ng duyá»‡t cá»§a Ä‘Æ¡n hĂ ng (duyá»‡t {line.OrderQty}, Ä‘Ă£ dĂ¹ng {usedQty})." });

                // Guard 7 (nguá»“n): Ä‘Æ¡n giĂ¡ BCBH pháº£i Báº°NG Ä‘Æ¡n giĂ¡ cá»§a Ä‘Æ¡n hĂ ng.
                if (line.Price != dto.Price)
                    return Results.BadRequest(new { error = $"ÄÆ¡n giĂ¡ BCBH vĂ  Ä‘Æ¡n giĂ¡ cá»§a Ä‘Æ¡n hĂ ng pháº£i báº±ng nhau (Ä‘Æ¡n hĂ ng {line.Price})." });
            }

            if (dto.Quantity <= 0) return Results.BadRequest(new { error = "Sá»‘ lÆ°á»£ng pháº£i lá»›n hÆ¡n 0." });
            if (dto.Price < 0) return Results.BadRequest(new { error = "ÄÆ¡n giĂ¡ khĂ´ng Ä‘Æ°á»£c Ă¢m." });

            var row = new WarrantyClaimPartItem
            {
                OrgId = t.OrgId, ClaimId = id, PartCode = partCode, PartName = dto.PartName,
                RowPartType = rowPartType, PartOrderType = partOrderType,
                PartOrderNo = partOrderNo.Length == 0 ? null : partOrderNo,
                Quantity = dto.Quantity, Price = dto.Price, Factor = dto.Factor <= 0 ? 1 : dto.Factor,
                Vat = dto.Vat, InsurancePrice = dto.InsurancePrice, ExpenseType = dto.ExpenseType,
                WarrantyStatus = dto.WarrantyStatus, FlagMainPart = rowPartType == "PTC" ? "1" : dto.FlagMainPart,
                Note = dto.Note,
                // #1485 Â§12: ba cot nguon `Ser_ROWarrantyReportPartItems` ma entity Mini thieu.
                PartID = dto.PartID, PartTypeID = dto.PartTypeID, PartGroupID = dto.PartGroupID,
                // #1116 Â§12: ProcessSaveROWarrantyReportItems ghi Ä‘á»§ 4 cá»™t nháº­t kĂ½ = strPartnerUserCode.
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
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y dĂ²ng phá»¥ tĂ¹ng." });
            db.WarrantyClaimPartItems.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = lineId });
        }).RequireAuthorization();


        // ===== #413 DĂ’NG CĂ”NG VIá»†C bĂ¡o cĂ¡o báº£o hĂ nh (Ser_ROWarrantyReportServiceItems) â€” `ProcessSaveROWarrantyReportItems_20220218` (:738) =====
        //   Má»—i dĂ²ng: ROWSerType Báº®T BUá»˜C ("CV{mĂ£} loáº¡i cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c trá»‘ng!") âˆˆ {CVC, CVPSN}; CVC chá»‰ ÄĂNG 1 ("chá»‰ cĂ³ 1 cĂ´ng viá»‡c chĂ­nh!")
        //   vĂ  pháº£i thuá»™c master cĂ´ng viá»‡c BH (Ser_MST_Service.FlagWarranty = 1 â‡’ ServiceItemMst.FlagWarranty, #397) â‡’ _InvalidROWSerType.
        //   Luáº­t "cĂ³ dĂ²ng cĂ´ng viá»‡c thĂ¬ PHáº¢I cĂ³ 1 CVC" nguá»“n kiá»ƒm lĂºc Create (gá»­i cáº£ báº£ng); MiniHTC thĂªm tá»«ng dĂ²ng â‡’ kiá»ƒm á»Ÿ bÆ°á»›c Gá»­i (submit).
        //   BulletinID rá»—ng hoáº·c "0" â‡’ khĂ´ng ghi. Factor/Price/VAT/Note/WarrantyStatus chá»‰ ghi khi cĂ³; CreatedDate/By + LogLU*.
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
            if (c is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y bĂ¡o cĂ¡o báº£o hĂ nh." });
            var serId = (dto.SerID ?? "").Trim().ToUpperInvariant();
            if (serId.Length == 0) return Results.BadRequest(new { error = "ChÆ°a chá»n cĂ´ng viá»‡c." });
            var st = (dto.ROWSerType ?? "").Trim().ToUpperInvariant();
            if (st.Length == 0) return Results.BadRequest(new { error = $"CV{serId} loáº¡i cĂ´ng viá»‡c khĂ´ng Ä‘Æ°á»£c trá»‘ng!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            if (st is not ("CVC" or "CVPSN")) return Results.BadRequest(new { error = $"Loáº¡i cĂ´ng viá»‡c khĂ´ng há»£p lá»‡ (CVC/CVPSN), nháº­n: {st}.", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            if (st == "CVC")
            {
                if (await db.WarrantyClaimServiceItems.AnyAsync(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC"))
                    return Results.BadRequest(new { error = "BĂ¡o cĂ¡o báº£o hĂ nh chá»‰ cĂ³ 1 cĂ´ng viá»‡c chĂ­nh!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
                if (!await db.ServiceItemMsts.AnyAsync(x => x.OrgId == t.OrgId && x.SerCode == serId && x.FlagWarranty == "1"))
                    return Results.BadRequest(new { error = $"{serId} khĂ´ng thuá»™c Mst cĂ´ng viá»‡c báº£o hĂ nh!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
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


        // #413 Lá»CH Sá»¬ ghi chĂº/tráº¡ng thĂ¡i (Ser_ROWarrantyReportTransaction).
        app.MapGet("/api/warrantyclaims/{id}/transactions", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var items = await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).OrderBy(x => x.Id)
                .Select(x => new { x.Id, ROWRTransactionID = x.Id, x.ClaimId, x.Creator, x.Note, x.CurrentStatus, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #414 LUá»’NG TRáº NG THĂI bĂ¡o cĂ¡o báº£o hĂ nh â€” map 1:1 vá» cĂ¡c hĂ m nguá»“n (BizCarSv.WarrantyReport.cs):
        //   submit  â‡’ `Ser_ROWarrantyReportUpdateStatus` (:6998) NewStatus = SENT (Ä‘áº¡i lĂ½ gá»­i HTC)
        //   revert  â‡’ `Ser_ROWarrantyReportUpdateStatus` NewStatus = REVERT (HTC tráº£ láº¡i â€” TConst HTCRevert)
        //   review  â‡’ `Ser_ROWarrantyReport_HTCConfirm` (:7230) â‡’ CONF
        //   reject  â‡’ `Ser_ROWarrantyReport_HTCReject` (:9670) â‡’ REJ
        //   approve â‡’ `Ser_ROWarrantyReport_HTCApproved_New20230112` (:7458): WarrantyStatus = tham sá»‘ (máº·c Ä‘á»‹nh ACCE; CONF = "Ä‘Ă£ gá»­i HMC, chá» duyá»‡t"),
        //             ApprovedDate (pháº£i â‰¥ CreatedDate â‡’ _HTCApproved_InvalidApproved; rá»—ng â‡’ nguá»“n Convert.ToDateTime(null)=MinValue â‡’ cÅ©ng lá»—i) +
        //             ApprovedBy cho Ä‘áº§u phiáº¿u VĂ€ tá»«ng dĂ²ng cĂ´ng viá»‡c/phá»¥ tĂ¹ng; DealerCode/CusRequest/CarStatus/NaturalCode/CauseCode ghi Ä‘Ă¨ khi cĂ³.
        //   đŸ”´ Nguá»“n KHĂ”NG cháº·n theo tráº¡ng thĂ¡i hiá»‡n táº¡i (má»i hĂ m chá»‰ `CheckExistROWarrantyReport` = tá»“n táº¡i) vĂ  Note KHĂ”NG báº¯t buá»™c â‡’ Bá» báº£ng
        //      chuyá»ƒn tiáº¿p + "pháº£i ghi lĂ½ do" tá»± Ä‘áº·t cá»§a port cÅ© (guard cháº·t hÆ¡n nguá»“n). Giá»¯ luáº­t nguá»“n "pháº£i cĂ³ 1 CVC" á»Ÿ submit (#413).
        //   Má»i hĂ nh Ä‘á»™ng: LogLU*; cĂ³ Note â‡’ 1 dĂ²ng Ser_ROWarrantyReportTransaction (CurrentStatus = tráº¡ng thĂ¡i má»›i).
        //   #424 submit/revert (= Ser_ROWarrantyReportUpdateStatus:6998) â‡’ `ProcessUpdateStatusItem` (:3689): WarrantyStatus cá»§a Má»ŒI dĂ²ng
        //        cĂ´ng viá»‡c + phá»¥ tĂ¹ng = tráº¡ng thĂ¡i má»›i (chá»‰ cá»™t nĂ y). review/reject/approve KHĂ”NG gá»i hĂ m Ä‘Ă³ (dĂ²ng giá»¯ tráº¡ng thĂ¡i riĂªng).
        //   #424 Btl_Bulletin_VIN (`UpdateBulletinDetail`, BizCarSv.Bulletin.cs:4227) cho má»—i báº£n tin (BulletinID â‰  NULL) trĂªn dĂ²ng cĂ´ng viá»‡c,
        //        khoĂ¡ (báº£n tin, sá»‘ khung xe cá»§a RO):
        //        Â· SENT (UpdateStatus:7120): dĂ²ng VIN pháº£i cĂ³ â‡’ Blt_Bulletin_NotFound; Status = P, DealerCode = NULL (nguá»“n truyá»n strDealer rá»—ng).
        //        Â· approve vá»›i tráº¡ng thĂ¡i ACCE (HTCApproved_New20230112:7665): pháº£i cĂ³ â‡’ Blt_Bulletin_NotFound; Ä‘Ă£ F â‡’ Blt_Bulletin_HTCApproved;
        //          Status = F, DealerCode = Ä‘áº¡i lĂ½ cá»§a xe. Ghi LogLU* cho dĂ²ng VIN.
        app.MapPost("/api/warrantyclaims/{id}/action", async (long id, WarrantyClaimActionDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y bĂ¡o cĂ¡o báº£o hĂ nh.", code = "Ser_WarrantyReport_NotFound" });
            var act = (dto.Action ?? "").Trim().ToLowerInvariant();
            var to = act switch { "submit" => "SENT", "revert" => "REVERT", "review" => "CONF", "reject" => "REJ",
                "approve" => string.IsNullOrWhiteSpace(dto.WarrantyStatus) ? "ACCE" : dto.WarrantyStatus.Trim().ToUpperInvariant(), _ => "" };
            if (to == "") return Results.BadRequest(new { error = "HĂ nh Ä‘á»™ng khĂ´ng há»£p lá»‡ (submit/revert/review/reject/approve)." });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            if (act == "submit")
            {
                var svcs = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).Select(x => x.ROWSerType).ToListAsync();
                if (svcs.Count > 0 && !svcs.Contains("CVC"))
                    return Results.BadRequest(new { error = "BĂ¡o cĂ¡o báº£o hĂ nh pháº£i cĂ³ 1 cĂ´ng viá»‡c chĂ­nh!", code = "Ser_WarrantyReport_Create_InvalidROWSerType" });
            }
            if (act is "submit" or "revert")
            {
                // #424 ProcessUpdateStatusItem: má»i dĂ²ng cĂ´ng viá»‡c + phá»¥ tĂ¹ng nháº­n tráº¡ng thĂ¡i má»›i.
                foreach (var sv in await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) sv.WarrantyStatus = to;
                foreach (var pt in await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync()) pt.WarrantyStatus = to;
            }
            if (to == "SENT" && act == "submit" || to == "ACCE" && act == "approve")
            {
                // #424 Btl_Bulletin_VIN theo báº£n tin trĂªn dĂ²ng cĂ´ng viá»‡c Ă— sá»‘ khung xe cá»§a RO.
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
                        if (bv is null) return Results.BadRequest(new { error = $"Báº£n tin {bno ?? bid.ToString()} khĂ´ng Ă¡p dá»¥ng cho xe {frameNo}.", code = "Blt_Bulletin_NotFound", bulletinID = bid, vinNo = frameNo });
                        if (to == "ACCE" && bv.Status == "F")
                            return Results.BadRequest(new { error = $"Xe {frameNo} Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t thá»±c hiá»‡n báº£n tin {bno}.", code = "Blt_Bulletin_HTCApproved", bulletinID = bid, vinNo = frameNo });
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
                    return Results.BadRequest(new { error = $"NgĂ y duyá»‡t pháº£i â‰¥ ngĂ y láº­p bĂ¡o cĂ¡o ({created:yyyy-MM-dd}).", code = "Ser_ROWarrantyReport_HTCApproved_InvalidApproved" });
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


        // #425 Sá»¬A Ä‘áº§u bĂ¡o cĂ¡o BH = `Ser_ROWarrantyReport_Update_V2` (BizCarSv.WarrantyReport.cs:3257). Thá»© tá»± nguá»“n:
        //   CheckExistROWarrantyReport â‡’ ROWTID rá»—ng/khĂ´ng cĂ³ â‡’ Ser_WarrantyReport_Update_InvalidROWTID â‡’ ErrorCodePN/CD rá»—ng â‡’ _Update_InvalidErrorCodePN/CD
        //   â‡’ PartIDError cĂ³ thĂ¬ pháº£i TST, rá»—ng chá»‰ khi ROWTypeDtlCode âˆˆ {A,B,C} â‡’ _Update_InvalidPartIDError.
        //   Ghi: DealerCode + ROID(RONo) LUĂ”N gĂ¡n (ká»ƒ cáº£ rá»—ng); cĂ¡c cá»™t cĂ²n láº¡i chá»‰ khi khĂ¡c rá»—ng (ROWNo, Creator, CreatedDate, Assistant, Cus*, CheckInDate,
        //   FinishedDate, CusRequest, CarStatus, NaturalCode, CauseCode, Km, CreatedBy, CarID, ROWTID, ErrorCodePN/CD, PartIDError, FlagReadySend).
        //   Nguá»“n KHĂ”NG ghi LogLU*, KHĂ”NG cháº·n theo tráº¡ng thĂ¡i, KHĂ”NG dĂ¹ng Note; khá»‘i xoĂ¡/táº¡o láº¡i dĂ²ng CV/PT Ä‘Ă£ comment â‡’ dĂ²ng sá»­a qua /services, /parts.
        app.MapPost("/api/warrantyclaims/{id}/update", async (long id, WarrantyClaimUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y bĂ¡o cĂ¡o báº£o hĂ nh.", code = "Ser_WarrantyReport_NotFound" });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            var rowtid = S(dto.ROWTID);
            var wtype = rowtid is null ? null : (await db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync()).FirstOrDefault(x => x.ROWTID == rowtid || x.Id.ToString() == rowtid);
            if (wtype is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y loáº¡i BCBH hoáº·c loáº¡i chi tiáº¿t BH!", code = "Ser_WarrantyReport_Update_InvalidROWTID", ROWTID = rowtid });
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i PN.", code = "Ser_WarrantyReport_Update_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i CD.", code = "Ser_WarrantyReport_Update_InvalidErrorCodeCD" });
            var partErr = S(dto.PartIDError);
            if (partErr != null)
            {
                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == t.OrgId && x.PartCode == partErr && x.FlagInTST == "1"))
                    return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y phá»¥ tĂ¹ng lá»—i hoáº·c phá»¥ tĂ¹ng lá»—i khĂ´ng pháº£i phá»¥ tĂ¹ng TST!", code = "Ser_WarrantyReport_Update_InvalidPartIDError", PartIDError = partErr });
            }
            else if (wtype.ROWTypeDtlCode is not ("A" or "B" or "C"))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p phá»¥ tĂ¹ng lá»—i (chá»‰ loáº¡i chi tiáº¿t A/B/C Ä‘Æ°á»£c bá» trá»‘ng).", code = "Ser_WarrantyReport_Update_InvalidPartIDError", wtype.ROWTypeDtlCode });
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


        // #425 Cáº¬P NHáº¬T TRáº NG THĂI theo lÆ°á»›i = `Ser_ROWarrantyReport_ItemStatus_Update_V2` (:6638):
        //   CheckExist â‡’ ErrorCodePN/CD rá»—ng â‡’ Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodePN/CD (nguá»“n gĂ¡n vĂ o hĂ ng nhÆ°ng KHĂ”NG Ä‘Æ°a
        //   vĂ o alColumnEffective â‡’ hai mĂ£ lá»—i CHá»ˆ lĂ  guard, khĂ´ng Ä‘Æ°á»£c lÆ°u). DealerCode luĂ´n gĂ¡n; CusRequest/CarStatus/FinishedDate/WarrantyStatus
        //   khi khĂ¡c rá»—ng; StartDate cáº¯t vá» ngĂ y; LogLU*. Sau Ä‘Ă³ ProcessUpdateStatusItem(ROWID, WarrantyStatus) â€” nguá»“n truyá»n nguyĂªn tham sá»‘ ká»ƒ cáº£
        //   rá»—ng â‡’ má»i dĂ²ng CV/PT nháº­n Ä‘Ăºng giĂ¡ trá»‹ Ä‘Ă³; Note â‡’ 1 dĂ²ng Ser_ROWarrantyReportTransaction (CurrentStatus = WarrantyStatus).
        //   â›” Má»˜T guard con BLOCKED: `ROWarrantyReport_Approve_Check` (:3979) gá»i `DMSSale_ROWarrantyReport_Approve_Check` (:4538)
        //   TRÆ¯á»C Háº¾T á»Ÿ Má»ŒI nhĂ¡nh (WS ngoĂ i DMS.Sales WSHTC64 kiá»ƒm há»£p Ä‘á»“ng/VIN/háº¡n giao 6 thĂ¡ng) â€” MiniHTC khĂ´ng cĂ³ kĂªnh tĂ­ch há»£p Ä‘Ă³,
        //   giá»¯ BLOCKED cho riĂªng máº£nh nĂ y.
        // ===== đŸ”´đŸ”´đŸ”´ [há»£p nháº¥t twin-port, queue sau #551] CHĂN guard con CĂ’N Láº I cá»§a cascade KHĂ”NG phá»¥ thuá»™c WS â€” port sang tá»«
        // `POST /api/warrantyclaims/{claimId}/items/{itemId}/status` (route #775/#1016-#1025, cĂ³ Ä‘á»§ 9 guard nhÆ°ng KHĂ”NG trang nĂ o
        // gá»i â€” xem log) â€” vĂ¬ route NĂ€Y (`/item-status`) má»›i lĂ  route THáº¬T `wwwroot/warrantyclaim.html:121` gá»i, vĂ  tham sá»‘ hĂ m
        // nguá»“n `Ser_ROWarrantyReport_ItemStatus_Update_V2` thá»±c ra KHĂ”NG cĂ³ `itemId` (chá»‰ `strROWID` = khoĂ¡ CLAIM) â€” route song
        // sinh kia tá»± thĂªm `itemId` khĂ´ng cĂ³ trong nguá»“n. Nguá»“n gá»i `ROWarrantyReport_Approve_Check` SAU khi save + SAU
        // `ProcessUpdateStatusItem` nhÆ°ng TRONG CĂ™NG transaction â€” guard lá»—i thĂ¬ rollback toĂ n bá»™ â‡’ hĂ nh vi quan sĂ¡t Ä‘Æ°á»£c TÆ¯Æ NG
        // ÄÆ¯Æ NG cháº¡y guard TRÆ¯á»C SaveChangesAsync (Ä‘á»c giĂ¡ trá»‹ ÄĂƒ patch cá»§a chĂ­nh lÆ°á»£t gá»i nĂ y, vd FinishedDate vá»«a gá»­i lĂªn).
        app.MapPost("/api/warrantyclaims/{id}/item-status", async (long id, WarrantyClaimItemStatusDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y bĂ¡o cĂ¡o báº£o hĂ nh.", code = "Ser_WarrantyReport_NotFound" });
            static string? S(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();
            if (S(dto.ErrorCodePN) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i PN.", code = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodePN" });
            if (S(dto.ErrorCodeCD) is null) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ lá»—i CD.", code = "Ser_ROWarrantyReport_ItemStatus_Update_V2_InvalidErrorCodeCD" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var st = (dto.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            c.DealerCode = S(dto.DealerCode);
            if (S(dto.CusRequest) is { } rq) c.CusRequest = rq;
            if (S(dto.CarStatus) is { } cs) c.CarStatus = cs;
            if (dto.StartDate is { } sd) c.StartDate = sd.Date;
            if (dto.FinishedDate is { } fd) c.FinishedDate = fd;
            if (st == "SENT")
            {
                // ===== #1016 `â€¦_CreatedDateAndWarrantyRegisDateAndKM` (WarrantyReport.cs:5220) =====
                if (c.WarrantyKM is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
                if (c.WarrantyKM >= 20000)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Sá»‘ Km cá»§a BCBH lá»›n hÆ¡n 20,000KM!" });
                if (c.WarrantyRegistrationDate is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyRegisDate", message = "NgĂ y ÄKBH cá»§a BCBH trá»‘ng!" });
                if (c.WarrantyRegistrationDate.Value.AddDays(360) < c.CreatedAt)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDateAndWarrantyRegisDate",
                        message = "NgĂ y gá»­i BCBH - NgĂ y báº£o hĂ nh > 12 thĂ¡ng!" });

                // ===== #1017 `â€¦_WarrantyFile` (WarrantyReport.cs:4905) =====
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
                                    message = "BCBH chÆ°a Ä‘á»§ loáº¡i áº£nh!", missingPhotoTypes });
                        }
                    }
                }

                // ===== #1018 `â€¦_WarrantyFile_VIN` / `_KM` (WarrantyReport.cs:6289/6378) =====
                var vinAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo && x.ROWPTCode == "VIN").AsNoTracking().ToListAsync();
                if (vinAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = vinAttachments.Count == 0 ? "BCBH chÆ°a cĂ³ áº£nh VIN!" : "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh VIN!" });
                if (!string.Equals((vinAttachments[0].Remark ?? "").Trim(), (c.Vin ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = "GiĂ¡ trá»‹ cá»§a áº£nh VIN khĂ´ng trĂ¹ng vá»›i sá»‘ VIN cá»§a xe!" });

                var kmAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == c.RONo && x.ROWPTCode == "KM").AsNoTracking().ToListAsync();
                if (kmAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = kmAttachments.Count == 0 ? "BCBH chÆ°a cĂ³ áº£nh KM!" : "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh KM!" });
                if (!string.Equals((kmAttachments[0].Remark ?? "").Trim(), c.WarrantyKM!.Value.ToString(), StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = "GiĂ¡ trá»‹ cá»§a áº£nh KM khĂ´ng trĂ¹ng vá»›i sá»‘ Km cá»§a bĂ¡o giĂ¡!" });

                // ===== #1019 `â€¦_FinishedDate` / `_BatteryNo` (WarrantyReport.cs:4833/4721) =====
                var rowType = (c.ROWTypeCode ?? "").Trim().ToUpperInvariant();
                var rowTypeDtl = (c.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
                var isBTC = rowType == "BT" && rowTypeDtl == "C";
                var isTCR = rowType == "TC" && rowTypeDtl == "R";
                if (!isBTC && !isTCR)
                {
                    if (c.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "BCBH chÆ°a cĂ³ ngĂ y sá»­a xong!" });
                    if (c.FinishedDate.Value.AddDays(7) < c.CreatedAt)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "NgĂ y gá»­i BCBH - NgĂ y sá»­a xong <= 7!" });
                }
                if (rowTypeDtl == "B" && string.IsNullOrWhiteSpace(c.BatteryNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBatteryNo",
                        message = "VIN khĂ´ng cĂ³ mĂ£ áº®c quy!" });

                // ===== #1021 `â€¦_CVC` (WarrantyReport.cs:4963) =====
                if (!isTCR)
                {
                    var cvcItems = await db.WarrantyClaimServiceItems
                        .Where(x => x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                    if (cvcItems.Count != 1)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = cvcItems.Count == 0 ? "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh!" : "BCBH cĂ³ nhiá»u hÆ¡n cĂ´ng viá»‡c chĂ­nh!" });
                    var cvcCode = (cvcItems[0].SerCode ?? "").Trim().ToUpperInvariant();
                    var cvcMst = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == cvcCode);
                    if (cvcMst is null || cvcMst.FlagWarranty != "1")
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = $"{cvcCode} khĂ´ng thuá»™c Mst cĂ´ng viá»‡c báº£o hĂ nh!" });
                }

                // ===== #1025 `â€¦_CreatedDate_OtherROActualDeliveryDate` (WarrantyReport.cs:5483) â€” CHá»ˆ (PT,S) =====
                if (rowType == "PT" && rowTypeDtl == "S")
                {
                    if (c.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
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
                                    message = "Phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ Ä‘Æ°á»£c thay tháº¿ hÆ¡n 6 thĂ¡ng trÆ°á»›c!", otherRO.RONo });
                            if (string.IsNullOrWhiteSpace(otherRO.Km))
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Sá»‘ KM cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t trá»‘ng!", otherRO.RONo });
                            if (Convert.ToDouble(otherRO.Km) > (double)c.WarrantyKM.Value)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Sá»‘ Km cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t lá»›n hÆ¡n Km cá»§a BCBH!", otherRO.RONo, otherRO.Km });
                        }
                    }
                }

                // ===== #1022 `â€¦_WarrantyExpiresDateAndWarrantyKM` (WarrantyReport.cs:6490) â€” CHá»ˆ (SB,A)/(SB,P)/(SB,W) =====
                if (rowType == "SB" && (rowTypeDtl == "A" || rowTypeDtl == "P" || rowTypeDtl == "W"))
                {
                    if (string.IsNullOrWhiteSpace(c.CarID))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y thĂ´ng tin xe cá»§a BCBH!" });
                    if (c.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "NgĂ y sá»­a xong cá»§a BCBH trá»‘ng!" });
                    if (c.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
                    var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == c.CarID);
                    if (car is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y thĂ´ng tin xe cá»§a BCBH!" });
                    if (car.WarrantyExpiresDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y ngĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe!" });
                    if (car.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y Km giá»›i háº¡n BH cá»§a xe!" });
                    if (c.FinishedDate.Value.Date > car.WarrantyExpiresDate.Value.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "NgĂ y sá»­a xong > NgĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!" });
                    if (c.WarrantyKM.Value > car.WarrantyKM.Value)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH > Sá»‘ KM giá»›i háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!" });
                }

                // ===== `â€¦_SerialNo` (WarrantyReport.cs:4699) â€” CHá»ˆ *,A =====
                if (rowTypeDtl == "A" && string.IsNullOrWhiteSpace(c.SerialNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidSerialNo",
                        message = "VIN khĂ´ng cĂ³ mĂ£ AVN!" });
                // ===== `â€¦_PartIDError` (WarrantyReport.cs:6467) â€” CHá»ˆ (PT,S)/(TC,R) =====
                if ((rowType == "PT" && rowTypeDtl == "S") || (rowType == "TC" && rowTypeDtl == "R"))
                {
                    if (string.IsNullOrWhiteSpace(c.PartIDError))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidPartIDError",
                            message = "BĂ¡o cĂ¡o báº£o hĂ nh chÆ°a cĂ³ phá»¥ tĂ¹ng lá»—i!" });
                }

                // ===== #1024 `â€¦_Bulletin` (WarrantyReport.cs:6151) â€” CHá»ˆ (BT,C) =====
                if (rowType == "BT" && rowTypeDtl == "C")
                {
                    var cvc = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == id && x.ROWSerType == "CVC");
                    if (cvc is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh hoáº·c chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh theo báº£n tin ká»¹ thuáº­t!" });
                    var bulletinNo = cvc.BulletinID is { } bidc ? (await db.Bulletins.Where(x => x.OrgId == t.OrgId && x.Id == bidc).Select(x => x.BulletinNo).FirstOrDefaultAsync()) ?? "" : "";
                    if (bulletinNo.Length == 0)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "CĂ´ng viá»‡c chĂ­nh chÆ°a chá»n báº£n tin ká»¹ thuáº­t!" });
                    var bulletin = await db.Bulletins.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.FlagActive == "1");
                    if (bulletin is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh hoáº·c chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh theo báº£n tin ká»¹ thuáº­t!" });
                    var dtlOk = await db.BulletinDtls.AnyAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bulletinNo
                        && x.SerCode == cvc.SerCode);
                    if (!dtlOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "CĂ´ng viá»‡c chĂ­nh khĂ´ng cĂ³ trong báº£n tin ká»¹ thuáº­t!" });
                    var vinOk = !string.IsNullOrWhiteSpace(c.Vin) && await db.BulletinVins.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.VinNo == c.Vin && x.Status == "P");
                    if (!vinOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "KhĂ´ng tĂ¬m tháº¥y báº£n tin ká»¹ thuáº­t cá»§a VIN!" });
                    if (bulletin.DateExpired is null || bulletin.DateExpired.Value.Date < DateTime.Now.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBulletin",
                            message = "Sá»‘ báº£n tin ká»¹ thuáº­t háº¿t háº¡n!" });
                }

                // ===== #1020 `â€¦_ComplaintDiagnosticError` (WarrantyReport.cs:5886) â€” CHá»ˆ (XM,*)/(SB,*) =====
                if (rowType == "XM" || rowType == "SB")
                {
                    var pnCode = (c.ErrorCodePN ?? "").Trim().ToUpperInvariant();
                    var cdCode = (c.ErrorCodeCD ?? "").Trim().ToUpperInvariant();
                    var pnOk = pnCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == pnCode && x.ErrorTypeCode == "PN" && x.FlagActive == "1");
                    if (!pnOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i phĂ n nĂ n!" });
                    var cdOk = cdCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == cdCode && x.ErrorTypeCode == "CD" && x.FlagActive == "1");
                    if (!cdOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i cháº©n Ä‘oĂ¡n!" });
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


        // ===== MERGE session-a: hai endpoint báº£o hĂ nh chá»‰ cĂ³ á»Ÿ session-a (#397 approve-auto, #775 items/{itemId}/status) â€” chá»‰nh theo cá»™t master =====
        // ===== đŸ”´ #397 DUYá»†T HĂ€NG LOáº T (`â€¦_HTCApproved_ForAuto`, `:10797`) â€” GOM THEO Äáº I LĂ =====
        // NhĂ¡nh tá»± Ä‘á»™ng cá»§a cĂ¹ng cá»¥m #395/#396. KhĂ¡c báº£n thá»§ cĂ´ng á»Ÿ **chá»¯ kĂ½**: thay 11 tham sá»‘ láº»
        // + 2 DataSet chi tiáº¿t báº±ng **Má»˜T DataSet lĂ´ há»“ sÆ¡** (`ds_Ser_ROWarrantyReport`).
        //
        // đŸ”´ **HAI VĂ’NG Láº¶P TĂCH BIá»†T**, vĂ  Ä‘Ă³ lĂ  luáº­t:
        //   Â· VĂ²ng 1 â€” **kiá»ƒm TOĂ€N Bá»˜** dĂ²ng: `ROWID` há»£p lá»‡ (`â€¦ForAuto_InvalidROWID`) vĂ  cĂ³ `DealerCode`
        //     (`â€¦ForAuto_DealerCode_NotFound`).
        //   Â· VĂ²ng 2 â€” má»›i lÆ°u. â‡’ Má»™t dĂ²ng há»ng lĂ  **cáº£ lĂ´ khĂ´ng ghi gĂ¬**, khĂ´ng pháº£i 'ghi Ä‘Æ°á»£c dĂ²ng nĂ o hay dĂ²ng Ä‘Ă³'.
        // đŸ”´ **Má»˜T Lá»œI Gá»ŒI WS CHO Má»–I Äáº I LĂ, KHĂ”NG PHáº¢I Má»–I Há»’ SÆ **: vĂ²ng 2 giá»¯ `listDealer`; gáº·p Ä‘áº¡i lĂ½
        //   Ä‘Ă£ xá»­ lĂ½ thĂ¬ `continue`, gáº·p Ä‘áº¡i lĂ½ má»›i thĂ¬ `Select("DealerCode = 'â€¦'")` **gom háº¿t há»“ sÆ¡ cá»§a Ä‘áº¡i lĂ½
        //   Ä‘Ă³** rá»“i Ä‘áº©y sang WS cá»§a há» má»™t láº§n.
        // â ï¸ **Báº¤T Äá»I Xá»¨NG khi lá»—i**: trĂ¹ng Ä‘áº¡i lĂ½ thĂ¬ `continue` (bá» qua Ăªm), nhÆ°ng thiáº¿u báº£n ghi máº¡ng lÆ°á»›i
        //   hoáº·c thiáº¿u `WSUrlAddr` thĂ¬ **`throw`** â‡’ **huá»· cáº£ lĂ´ ngay giá»¯a chá»«ng**, ká»ƒ cáº£ cĂ¡c Ä‘áº¡i lĂ½ Ä‘Ă£ Ä‘áº©y xong.
        // â ï¸ Bá»™ lá»c gom theo Ä‘áº¡i lĂ½ dá»±ng báº±ng `string.Format("DealerCode = '{0}'")` â€” mĂ£ Ä‘áº¡i lĂ½ chá»©a dáº¥u nhĂ¡y
        //   sáº½ lĂ m há»ng biá»ƒu thá»©c lá»c.
        // đŸ“Œ MiniHTC chÆ°a cĂ³ táº§ng gá»i WS â‡’ gom nhĂ³m + guard Ä‘áº§y Ä‘á»§, tráº£ `dealerBatches` Ä‘á»ƒ tháº¥y rĂµ sá»‘ lá»i gá»i
        // ===== đŸ”´đŸ”´đŸ”´ #775 `Ser_ROWarrantyReport_ItemStatus_Update` vs `â€¦_V2` â€” Sá»¬A TRáº NG THĂI Háº NG Má»¤C Báº¢O HĂ€NH =====
        // `BizCarSv.WarrantyReport.cs`: báº£n cÅ© `:5192-5391` md5 `2f57074d` (176 dĂ²ng, `Raise` = **0**) Â·
        // báº£n `_V2` `:8297-8544` md5 `3e9ca064` (222 dĂ²ng, `Raise` = **3**). **WS gá»i Cáº¢ HAI** â€” láº·p Ä‘Ăºng khuĂ´n #774.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢N CÅ¨ GHI TĂN HĂ€M KHĂC VĂ€O LOG â€” VĂ€ HĂ€M ÄĂ“ CĂ“ THáº¬T**
        //   Báº£n cÅ© khai `string strFunctionName = "**Ser_WarrantyReport_UpdateStatus**";` vĂ 
        //   `strErrorCodeDefault = TError.ErrCarSv.**Ser_WarrantyReport_UpdateStatus**` â€” trong khi tĂªn tháº­t cá»§a nĂ³ lĂ 
        //   `Ser_ROWarrantyReport_ItemStatus_Update`. MĂ  `Ser_ROWarrantyReport**UpdateStatus**` lĂ  **má»™t hĂ m khĂ¡c cĂ³ tháº­t**
        //   (`:8671-8904` md5 `7a5944cc`, 219 dĂ²ng).
        //   â‡’ Hai hĂ m khĂ¡c nhau ghi **cĂ¹ng má»™t tĂªn** vĂ o log request/log lá»—i â‡’ tra sá»± cá»‘ **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c**
        //     "sá»­a tráº¡ng thĂ¡i Háº NG Má»¤C" vá»›i "sá»­a tráº¡ng thĂ¡i BĂO CĂO". Náº·ng Ä‘Ăºng báº±ng #755 (`OS_Ser_CustomerCareMace_Update`).
        //   âª Báº£n `_V2` thĂ¬ khai Ä‘Ăºng tĂªn cá»§a chĂ­nh nĂ³ â‡’ **báº£n má»›i Ä‘Ă£ sá»­a, báº£n cÅ© váº«n sai vĂ  váº«n LIVE**.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Bá»˜ MĂƒ Lá»–I KHĂC NHAU CHO CĂ™NG Má»˜T NGHIá»†P Vá»¤**
        //   báº£n cÅ© nháº­n `strNaturalCode` + `strCauseCode`; báº£n `_V2` nháº­n `str**ErrorCodePN**` + `str**ErrorCodeCD**`.
        //   â‡’ Khá»›p Ä‘Ăºng phĂ¡t hiá»‡n #774: báº£n `_Create_20220218` cÅ©ng lĂ  báº£n **thĂªm** `ErrorCodePN`/`ErrorCodeCD`.
        //     â‡’ Há»‡ Ä‘ang **chuyá»ƒn tá»« cáº·p `NaturalCode`/`CauseCode` sang cáº·p `ErrorCodePN`/`ErrorCodeCD`**, nhÆ°ng Ä‘Æ°á»ng cÅ©
        //     **chÆ°a bá»‹ táº¯t** â‡’ cĂ¹ng má»™t háº¡ng má»¥c cĂ³ thá»ƒ Ä‘Æ°á»£c cáº­p nháº­t báº±ng **hai há»‡ mĂ£ lá»—i khĂ¡c nhau**, tuá»³ mĂ n hĂ¬nh nĂ o gá»i.
        //   đŸ“Œ ÄĂ¢y lĂ  lĂ½ do Ä‘á»c riĂªng má»™t hĂ m khĂ´ng Ä‘á»§: chá»‰ khi Ä‘áº·t `_Create` (#774) vĂ  `_ItemStatus_Update` (Ä‘Ă¢y) cáº¡nh nhau
        //     má»›i tháº¥y Ä‘Ă³ lĂ  **má»™t cuá»™c di trĂº dá»Ÿ dang**, khĂ´ng pháº£i hai hĂ m lá»‡ch nhau ngáº«u nhiĂªn.
        //
        // đŸ”´đŸ”´ **Báº¢N CÅ¨ KHĂ”NG KIá»‚M TRáº NG THĂI TRÆ¯á»C KHI Sá»¬A**
        //   Báº£n `_V2` cĂ³ guard:
        //     `if (!Equals(dt_Warranty.Rows[0]["WarrantyStatus"], TConst.Ser_WarrantyReport_Status.**Pending**)`
        //     ` && !Equals(â€¦, TConst.Ser_WarrantyReport_Status.**HTCRevert**)) { â€¦ throw â€¦ }`
        //   Báº£n cÅ©: `Raise` = 0, `this.Check*` = 1 (chá»‰ tra tá»“n táº¡i) â‡’ **sá»­a Ä‘Æ°á»£c háº¡ng má»¥c á»Ÿ Báº¤T Ká»² tráº¡ng thĂ¡i nĂ o**,
        //     ká»ƒ cáº£ bĂ¡o cĂ¡o **Ä‘Ă£ gá»­i HMC** hoáº·c **Ä‘Ă£ Ä‘Æ°á»£c cháº¥p nháº­n**.
        //   đŸ”´ **Háº°NG â‰  GIĂ TRá»** (`TERP.Constants/Const.Main.cs:298-306`, nguyĂªn vÄƒn cáº£ chĂº thĂ­ch tiáº¿ng Viá»‡t):
        //     `Pending = "**PEND**"` Â· `Sent = "**SENT**"` *(Chá» xem xĂ©t)* Â· `Confirmed = "**CONF**"` *(Chá» duyá»‡t // ÄĂ£ gá»­i HMC,
        //     chá» HMC duyá»‡t)* Â· `Accepted = "**ACCE**"` Â· `Rejected = "**REJ**"` Â· `HTCRevert = "**REVERT**"`.
        //     â‡’ SĂ¡u tráº¡ng thĂ¡i; guard cá»§a `_V2` chá»‰ cho sá»­a á»Ÿ **hai** (`PEND`, `REVERT`) â‡’ bá»‘n tráº¡ng thĂ¡i cĂ²n láº¡i bá»‹ cháº·n
        //       á»Ÿ Ä‘Æ°á»ng má»›i nhÆ°ng **má»Ÿ toang á»Ÿ Ä‘Æ°á»ng cÅ©**.
        // đŸ“Œ Mini: `POST /api/warrantyclaims/{claimId}/items/{itemId}/status` port theo **báº£n `_V2`** (cĂ³ guard tráº¡ng thĂ¡i,
        //   dĂ¹ng cáº·p mĂ£ lá»—i má»›i) vĂ  nĂªu rĂµ Ä‘Æ°á»ng cÅ© váº«n sá»‘ng.
        app.MapPost("/api/warrantyclaims/{claimId:long}/items/{itemId:long}/status", async (long claimId, long itemId,
            WarrantyItemStatusDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == claimId);
            if (claim is null) return Results.NotFound(new { claimId });
            var item = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == itemId && x.ClaimId == claimId);
            if (item is null) return Results.NotFound(new { claimId, itemId });
            // Guard cá»§a báº£n _V2: chá»‰ sá»­a Ä‘Æ°á»£c khi bĂ¡o cĂ¡o á»Ÿ PEND hoáº·c REVERT.
            var st = (claim.WarrantyStatus ?? "").Trim().ToUpperInvariant();
            if (st != "PEND" && st != "REVERT")
                return Results.BadRequest(new
                {
                    error = "Ser_ROWarrantyReport_ItemStatus_Update_V2: WarrantyStatus khĂ´ng cho phĂ©p sá»­a.",
                    currentStatus = st,
                    allowed = new[] { "PEND", "REVERT" },
                    allStatuses = new { PEND = "Pending", SENT = "Chá» xem xĂ©t", CONF = "Chá» duyá»‡t / Ä‘Ă£ gá»­i HMC", ACCE = "Accepted", REJ = "Rejected", REVERT = "HTCRevert" },
                    sourceLegacyPathHasNoStatusGuard = "duong cu Ser_ROWarrantyReport_ItemStatus_Update (Raise=0) van LIVE va sua duoc o BAT KY trang thai nao",
                });
            var newItemStatus = string.IsNullOrWhiteSpace(dto.WarrantyStatus) ? null : dto.WarrantyStatus!.Trim().ToUpperInvariant();
            // ===== #1016 `ROWarrantyReport_Approve_Check` (WarrantyReport.cs:3979, gá»i tá»« CHĂNH `_ItemStatus_Update_V2`
            // mĂ  Mini Ä‘Ă£ chá»n port theo #775) â€” CHá»ˆ cháº¡y khi chuyá»ƒn sang "SENT" (Ä‘áº¡i lĂ½ ná»™p há»“ sÆ¡ cho HTC xem xĂ©t).
            // Port ÄĂNG Má»˜T trong mÆ°á»i guard con cá»§a cascade â€” `â€¦_CreatedDateAndWarrantyRegisDateAndKM`
            // (`WarrantyReport.cs:5220`, dá»… Ä‘á»c/kiá»ƒm chá»©ng nháº¥t): Km báº¯t buá»™c vĂ  pháº£i < 20.000; CreatedDate (ngĂ y láº­p)
            // vĂ  WarrantyRegistrationDate (ngĂ y ÄKBH) Ä‘á»u báº¯t buá»™c; vĂ  khoáº£ng cĂ¡ch CreatedDate âˆ’ WarrantyRegistrationDate
            // khĂ´ng Ä‘Æ°á»£c vÆ°á»£t quĂ¡ 360 ngĂ y (~12 thĂ¡ng). Nguá»“n Ä‘á»c Km/CreatedDate/WarrantyRegistrationDate tá»« Má»˜T dĂ²ng
            // `Ser_ROWarrantyReport` â€” Mini Ä‘Ă£ Ä‘Æ°a ba cá»™t nĂ y vá» Cáº¤P CLAIM (khĂ´ng cĂ³ báº£n sao cáº¥p item) nĂªn dĂ¹ng tháº³ng
            // `claim.WarrantyKM`/`claim.CreatedAt`/`claim.WarrantyRegistrationDate`.
            // đŸ“Œ CHĂN guard con cĂ²n láº¡i (WarrantyFile tá»“n táº¡i, VIN khá»›p, KM khá»›p, BatteryNo, CVC, FinishedDate,
            // ComplaintDiagnosticError, WarrantyRegistrationDate riĂªng, WarrantyExpiresDateAndWarrantyKM) CHÆ¯A port
            // â€” ghi ná»£ á»Ÿ manifest, khĂ´ng bá»‹a Ä‘á»ƒ trĂ¡nh cháº·n sai cĂ¡c lÆ°á»£t chuyá»ƒn tráº¡ng thĂ¡i há»£p lá»‡.
            if (newItemStatus == "SENT")
            {
                if (claim.WarrantyKM is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
                if (claim.WarrantyKM >= 20000)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM", message = "Sá»‘ Km cá»§a BCBH lá»›n hÆ¡n 20,000KM!" });
                if (claim.WarrantyRegistrationDate is null)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyRegisDate", message = "NgĂ y ÄKBH cá»§a BCBH trá»‘ng!" });
                if (claim.WarrantyRegistrationDate.Value.AddDays(360) < claim.CreatedAt)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCreatedDateAndWarrantyRegisDate",
                        message = "NgĂ y gá»­i BCBH - NgĂ y báº£o hĂ nh > 12 thĂ¡ng!" });

                // ===== #1017 `ROWarrantyReport_Approve_Check_WarrantyFile` (WarrantyReport.cs:4905) =====
                // Nguá»“n: má»—i loáº¡i báº£o hĂ nh (`Ser_MST_ROWarrantyType`) Ä‘Ă²i má»™t danh sĂ¡ch loáº¡i áº£nh chá»©ng minh báº¯t buá»™c
                // (`Ser_MST_ROWarrantyType_PhotoType`, trá»« mĂ£ "KHAC"); left join `Ser_ROAttachment` theo `ROWPTCode`,
                // loáº¡i nĂ o CHÆ¯A cĂ³ áº£nh (`roam.ROWPTCode is null`) thĂ¬ BCBH bá»‹ cháº·n khĂ´ng cho chuyá»ƒn sang "SENT".
                // Mini Ä‘Ă£ cĂ³ sáºµn cáº£ ba máº£nh (Â§12 tá»« #850/#910): `ROWarrantyType`, `ROWarrantyTypePhoto`
                // (loáº¡i áº£nh báº¯t buá»™c theo loáº¡i BH), `RoAttachment.ROWPTCode` (áº£nh Ä‘Ă£ táº£i theo RONo).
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
                                    message = "BCBH chÆ°a Ä‘á»§ loáº¡i áº£nh!", missingPhotoTypes });
                        }
                    }
                }

                // ===== #1018 `ROWarrantyReport_Approve_Check_WarrantyFile_VIN` / `_KM` (WarrantyReport.cs:6289/6378) =====
                // Nguá»“n: PHáº¢I cĂ³ ÄĂNG Má»˜T áº£nh mang mĂ£ "VIN"/"KM" cho RO, vĂ  giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng gĂµ vĂ o Ă´ `Remark` lĂºc
                // táº£i áº£nh lĂªn pháº£i KHá»P CHĂNH XĂC vá»›i `claim.Vin`/`claim.WarrantyKM` (so chuá»—i, giá»¯ nguyĂªn khuĂ´n nguá»“n).
                var vinAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == claim.RONo && x.ROWPTCode == "VIN").AsNoTracking().ToListAsync();
                if (vinAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = vinAttachments.Count == 0 ? "BCBH chÆ°a cĂ³ áº£nh VIN!" : "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh VIN!" });
                if (!string.Equals((vinAttachments[0].Remark ?? "").Trim(), (claim.Vin ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_VIN",
                        message = "GiĂ¡ trá»‹ cá»§a áº£nh VIN khĂ´ng trĂ¹ng vá»›i sá»‘ VIN cá»§a xe!" });

                var kmAttachments = await db.RoAttachments
                    .Where(x => x.OrgId == t.OrgId && x.RONo == claim.RONo && x.ROWPTCode == "KM").AsNoTracking().ToListAsync();
                if (kmAttachments.Count != 1)
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = kmAttachments.Count == 0 ? "BCBH chÆ°a cĂ³ áº£nh KM!" : "BCBH cĂ³ nhiá»u hÆ¡n 1 áº£nh KM!" });
                if (!string.Equals((kmAttachments[0].Remark ?? "").Trim(), claim.WarrantyKM!.Value.ToString(), StringComparison.Ordinal))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidWarrantyFile_KM",
                        message = "GiĂ¡ trá»‹ cá»§a áº£nh KM khĂ´ng trĂ¹ng vá»›i sá»‘ Km cá»§a bĂ¡o giĂ¡!" });

                // ===== #1019 `ROWarrantyReport_Approve_Check_FinishedDate` / `_BatteryNo` (WarrantyReport.cs:4833/4721) =====
                // Nguá»“n nhĂ¡nh hoĂ¡ theo (ROWTypeCode, ROWTypeDtlCode) â€” báº£n Ä‘á»“ Ä‘á»§ 11 nhĂ¡nh lĂ¡ Ä‘Ă£ Ä‘á»c trá»n:
                //   `FinishedDate` gá»i á»Ÿ 9/11 nhĂ¡nh, trá»« (BT, C) VĂ€ (TC, R) â€” nhĂ¡nh "Báº£o hĂ nh thiá»‡n chĂ­" (TC,R) chá»‰
                //   gá»i `PartIDError`, khĂ´ng há» gá»i `FinishedDate`/`CVC`. đŸ”´ #1021 Sá»¬A Lá»–I Tá»° GĂ‚Y á» #1019: báº£n trÆ°á»›c
                //   chá»‰ loáº¡i trá»« (BT,C), THIáº¾U (TC,R) â€” Ä‘Ăºng lá»—i over-generalize mĂ  #428/#430 Ä‘Ă£ cáº£nh bĂ¡o, tá»± dáº«m láº¡i.
                //   `BatteryNo` CHá»ˆ gá»i á»Ÿ (XM,B) vĂ  (SB,B) â€” tá»©c khi `ROWTypeDtlCode == "B"` (áº®c quy), báº¥t ká»ƒ ROWTypeCode.
                var rowType = (claim.ROWTypeCode ?? "").Trim().ToUpperInvariant();
                var rowTypeDtl = (claim.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
                var isBTC = rowType == "BT" && rowTypeDtl == "C";
                var isTCR = rowType == "TC" && rowTypeDtl == "R";
                if (!isBTC && !isTCR)
                {
                    if (claim.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "BCBH chÆ°a cĂ³ ngĂ y sá»­a xong!" });
                    if (claim.FinishedDate.Value.AddDays(7) < claim.CreatedAt)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidRO_FinishedDate",
                            message = "NgĂ y gá»­i BCBH - NgĂ y sá»­a xong <= 7!" });
                }
                if (rowTypeDtl == "B" && string.IsNullOrWhiteSpace(claim.BatteryNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBatteryNo",
                        message = "VIN khĂ´ng cĂ³ mĂ£ áº®c quy!" });

                // ===== #1021 `ROWarrantyReport_Approve_Check_CVC` (WarrantyReport.cs:4963) =====
                // Gá»i á»Ÿ 10/11 nhĂ¡nh â€” CHá»ˆ trá»« (TC, R) (nhĂ¡nh "Báº£o hĂ nh thiá»‡n chĂ­" chá»‰ gá»i `PartIDError`).
                // Nguá»“n: ÄĂNG Má»˜T dĂ²ng cĂ´ng viá»‡c trĂªn claim cĂ³ `ROWSerType = "CVC"` (cĂ´ng viá»‡c chĂ­nh); mĂ£ dá»‹ch vá»¥ Ä‘Ă³
                // pháº£i thuá»™c danh má»¥c cĂ³ `FlagWarranty` báº­t (`Ser_MST_Service` â†’ Mini `ServiceItemMst`).
                if (!isTCR)
                {
                    var cvcItems = await db.WarrantyClaimServiceItems
                        .Where(x => x.OrgId == t.OrgId && x.ClaimId == claimId && x.ROWSerType == "CVC").AsNoTracking().ToListAsync();
                    if (cvcItems.Count != 1)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = cvcItems.Count == 0 ? "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh!" : "BCBH cĂ³ nhiá»u hÆ¡n cĂ´ng viá»‡c chĂ­nh!" });
                    var cvcCode = (cvcItems[0].SerCode ?? "").Trim().ToUpperInvariant();
                    var cvcMst = await db.ServiceItemMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SerCode == cvcCode);
                    if (cvcMst is null || cvcMst.FlagWarranty != "1")
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = $"{cvcCode} khĂ´ng thuá»™c Mst cĂ´ng viá»‡c báº£o hĂ nh!" });
                }

                // ===== #1025 `ROWarrantyReport_Approve_Check_CreatedDate_OtherROActualDeliveryDate` (WarrantyReport.cs:5483)
                // â€” CHá»ˆ (PT,S) (Báº£o hĂ nh phá»¥ tĂ¹ng) =====
                // Nguá»“n: tĂ¬m RO Gáº¦N NHáº¤T (khĂ¡c RO hiá»‡n táº¡i, CĂ™NG VIN, Ä‘Ă£ giao xe, chÆ°a Reject) cĂ³ dĂ¹ng CĂ™NG phá»¥ tĂ¹ng
                // CHĂNH (RowPartType="PTC") cá»§a claim. Náº¿u cĂ³: (a) RO Ä‘Ă³ pháº£i giao xe trong vĂ²ng 6 thĂ¡ng trÆ°á»›c ngĂ y
                // gá»­i BCBH (cháº·n "phá»¥ tĂ¹ng Ä‘Ă£ thay hÆ¡n 6 thĂ¡ng trÆ°á»›c"), (b) RO Ä‘Ă³ pháº£i cĂ³ Km, (c) Km cá»§a RO Ä‘Ă³ KHĂ”NG
                // Ä‘Æ°á»£c vÆ°á»£t quĂ¡ Km cá»§a BCBH hiá»‡n táº¡i (logic ngÆ°á»£c Ä‘á»i cĂ³ chá»§ Ä‘Ă­ch cá»§a nguá»“n â€” Km RO CÅ¨ khĂ´ng Ä‘Æ°á»£c
                // CAO HÆ N Km RO hiá»‡n táº¡i Ä‘ang xin báº£o hĂ nh, vĂ¬ Km luĂ´n tÄƒng theo thá»i gian).
                if (rowType == "PT" && rowTypeDtl == "S")
                {
                    if (claim.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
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
                                    message = "Phá»¥ tĂ¹ng chĂ­nh Ä‘Ă£ Ä‘Æ°á»£c thay tháº¿ hÆ¡n 6 thĂ¡ng trÆ°á»›c!", otherRO.RONo });
                            if (string.IsNullOrWhiteSpace(otherRO.Km))
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Sá»‘ KM cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t trá»‘ng!", otherRO.RONo });
                            if (Convert.ToDouble(otherRO.Km) > (double)claim.WarrantyKM.Value)
                                return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidOtherKM",
                                    message = "Sá»‘ Km cá»§a bĂ¡o giĂ¡ cĂ³ phá»¥ tĂ¹ng chĂ­nh gáº§n nháº¥t lá»›n hÆ¡n Km cá»§a BCBH!", otherRO.RONo, otherRO.Km });
                        }
                    }
                }

                // ===== #1022 `ROWarrantyReport_Approve_Check_WarrantyExpiresDateAndWarrantyKM` (WarrantyReport.cs:6490) =====
                // Gá»i á»Ÿ ÄĂNG 3/11 nhĂ¡nh â€” (SB,A)/(SB,P)/(SB,W) (báº£o hĂ nh xe SAU BĂN, trá»« nhĂ¡nh áº®c quy SB.B Ä‘Ă£ cĂ³
                // guard riĂªng á»Ÿ #1019). Äá»‘i chiáº¿u vá»›i háº¡n báº£o hĂ nh THáº¬T cá»§a XE (`Ser_Car.WarrantyExpiresDate`/
                // `.WarrantyKM` â€” má»‘c gá»‘c khi Ä‘Äƒng kĂ½, KHĂC `claim.WarrantyExpiresDate`/`WarrantyKM` lĂ  báº£n chá»¥p
                // trĂªn claim) â€” Mini cĂ³ sáºµn `ServiceCar.CarID`/`WarrantyExpiresDate`/`WarrantyKM`.
                if (rowType == "SB" && (rowTypeDtl == "A" || rowTypeDtl == "P" || rowTypeDtl == "W"))
                {
                    if (string.IsNullOrWhiteSpace(claim.CarID))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y thĂ´ng tin xe cá»§a BCBH!" });
                    if (claim.FinishedDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "NgĂ y sá»­a xong cá»§a BCBH trá»‘ng!" });
                    if (claim.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH trá»‘ng!" });
                    var car = await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CarID == claim.CarID);
                    if (car is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y thĂ´ng tin xe cá»§a BCBH!" });
                    if (car.WarrantyExpiresDate is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y ngĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe!" });
                    if (car.WarrantyKM is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCarID",
                            message = "KhĂ´ng tĂ¬m tháº¥y Km giá»›i háº¡n BH cá»§a xe!" });
                    if (claim.FinishedDate.Value.Date > car.WarrantyExpiresDate.Value.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidFinishedDate",
                            message = "NgĂ y sá»­a xong > NgĂ y háº¿t háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!" });
                    if (claim.WarrantyKM.Value > car.WarrantyKM.Value)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidKM",
                            message = "Sá»‘ Km cá»§a BCBH > Sá»‘ KM giá»›i háº¡n báº£o hĂ nh cá»§a xe táº¡o BCBH!" });
                }

                // ===== #1023 `ROWarrantyReport_Approve_Check_SerialNo` (WarrantyReport.cs:4699) â€” CHá»ˆ (XM,A)/(SB,A) =====
                if (rowTypeDtl == "A" && string.IsNullOrWhiteSpace(claim.SerialNo))
                    return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidSerialNo",
                        message = "VIN khĂ´ng cĂ³ mĂ£ AVN!" });
                // ===== `ROWarrantyReport_Approve_Check_PartIDError` (WarrantyReport.cs:6467) â€” CHá»ˆ (PT,S)/(TC,R) =====
                if ((rowType == "PT" && rowTypeDtl == "S") || (rowType == "TC" && rowTypeDtl == "R"))
                {
                    if (string.IsNullOrWhiteSpace(claim.PartIDError))
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidPartIDError",
                            message = "BĂ¡o cĂ¡o báº£o hĂ nh chÆ°a cĂ³ phá»¥ tĂ¹ng lá»—i!" });
                }

                // ===== #1024 `ROWarrantyReport_Approve_Check_Bulletin` (WarrantyReport.cs:6151) â€” CHá»ˆ (BT,C) =====
                // Nguá»“n: dĂ²ng cĂ´ng CVC cá»§a claim pháº£i gáº¯n `BulletinID` (Mini lÆ°u BulletinNo vĂ o field cĂ¹ng tĂªn, khá»›p
                // quy Æ°á»›c Ä‘Ă£ cĂ³ á»Ÿ #396); báº£n tin Ä‘Ă³ pháº£i ÄANG HOáº T Äá»˜NG, cĂ³ dĂ²ng chi tiáº¿t (`BulletinDtl`) cĂ¹ng mĂ£ dá»‹ch
                // vá»¥ vá»›i dĂ²ng CVC, cĂ³ dĂ²ng VIN (`BulletinVin`) khá»›p VIN xe vá»›i Status="P" (chÆ°a xá»­ lĂ½), vĂ  CHÆ¯A Háº¾T Háº N
                // (`DateExpired`).
                if (rowType == "BT" && rowTypeDtl == "C")
                {
                    var cvc = await db.WarrantyClaimServiceItems.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.ClaimId == claimId && x.ROWSerType == "CVC");
                    if (cvc is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh hoáº·c chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh theo báº£n tin ká»¹ thuáº­t!" });
                    var bulletinNo = cvc.BulletinID is { } bidc ? (await db.Bulletins.Where(x => x.OrgId == t.OrgId && x.Id == bidc).Select(x => x.BulletinNo).FirstOrDefaultAsync()) ?? "" : "";   // merge: BulletinID = khoĂ¡ sá»‘
                    if (bulletinNo.Length == 0)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "CĂ´ng viá»‡c chĂ­nh chÆ°a chá»n báº£n tin ká»¹ thuáº­t!" });
                    var bulletin = await db.Bulletins.FirstOrDefaultAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.FlagActive == "1");
                    if (bulletin is null)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "BCBH chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh hoáº·c chÆ°a cĂ³ cĂ´ng viá»‡c chĂ­nh theo báº£n tin ká»¹ thuáº­t!" });
                    var dtlOk = await db.BulletinDtls.AnyAsync(x => x.OrgId == t.OrgId && x.BulletinNo == bulletinNo
                        && x.SerCode == cvc.SerCode);
                    if (!dtlOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "CĂ´ng viá»‡c chĂ­nh khĂ´ng cĂ³ trong báº£n tin ká»¹ thuáº­t!" });
                    var vinOk = !string.IsNullOrWhiteSpace(claim.Vin) && await db.BulletinVins.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.BulletinNo == bulletinNo && x.VinNo == claim.Vin && x.Status == "P");
                    if (!vinOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidCVC",
                            message = "KhĂ´ng tĂ¬m tháº¥y báº£n tin ká»¹ thuáº­t cá»§a VIN!" });
                    if (bulletin.DateExpired is null || bulletin.DateExpired.Value.Date < DateTime.Now.Date)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidBulletin",
                            message = "Sá»‘ báº£n tin ká»¹ thuáº­t háº¿t háº¡n!" });
                }

                // ===== #1020 `ROWarrantyReport_Approve_Check_ComplaintDiagnosticError` (WarrantyReport.cs:5886) =====
                // Gá»i á»Ÿ 8/11 nhĂ¡nh â€” CHá»ˆ trong (XM,*)/(SB,*) (cáº£ bá»‘n ROWTypeDtlCode A/B/P/W), loáº¡i trá»« (PT,S)/(TC,R)/(BT,C).
                // Nguá»“n: mĂ£ lá»—i phĂ n nĂ n (`ErrorCodePN`) vĂ  mĂ£ lá»—i cháº©n Ä‘oĂ¡n (`ErrorCodeCD`) cá»§a claim Ä‘á»u PHáº¢I tá»“n táº¡i
                // vĂ  ÄANG HOáº T Äá»˜NG trong danh má»¥c `Ser_MST_ROComplaintDiagnosticError`, Ä‘Ăºng `ErrorTypeCode` tÆ°Æ¡ng á»©ng
                // ("PN"/"CD") â€” dĂ¹ng láº¡i Ä‘Ăºng master `RoComplaintDiagnosticError` Ä‘Ă£ cĂ³ tá»« #784. Bá»‘n luáº­t KM/ngĂ y cĂ²n
                // láº¡i trong hĂ m nguá»“n Ä‘Ă£ bá»‹ COMMENT ("20220402 bá» luáº­t check KM"/"â€¦NgĂ y gá»­i BCBHâ€¦") â€” port dĂ²ng ACTIVE,
                // khĂ´ng port pháº§n Ä‘Ă£ táº¯t.
                if (rowType == "XM" || rowType == "SB")
                {
                    var pnCode = (claim.ErrorCodePN ?? "").Trim().ToUpperInvariant();
                    var cdCode = (claim.ErrorCodeCD ?? "").Trim().ToUpperInvariant();
                    var pnOk = pnCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == pnCode && x.ErrorTypeCode == "PN" && x.FlagActive == "1");
                    if (!pnOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i phĂ n nĂ n!" });
                    var cdOk = cdCode.Length > 0 && await db.RoComplaintDiagnosticErrors.AnyAsync(x =>
                        x.OrgId == t.OrgId && x.ErrorCode == cdCode && x.ErrorTypeCode == "CD" && x.FlagActive == "1");
                    if (!cdOk)
                        return Results.BadRequest(new { error = "DMSSer_ROWarrantyReport_Approve_Check_InvalidComplaintDiagnosticError",
                            message = "KhĂ´ng tĂ¬m tháº¥y mĂ£ lá»—i cháº©n Ä‘oĂ¡n!" });
                }
            }
            if (newItemStatus != null) item.WarrantyStatus = newItemStatus;
            if (dto.Note != null) item.Note = dto.Note;
            // Báº£n _V2 dĂ¹ng cáº·p mĂ£ lá»—i Má»I (ErrorCodePN/ErrorCodeCD); báº£n cÅ© dĂ¹ng NaturalCode/CauseCode.
            if (!string.IsNullOrWhiteSpace(dto.ErrorCodePN)) claim.ErrorCodePN = dto.ErrorCodePN;
            if (!string.IsNullOrWhiteSpace(dto.ErrorCodeCD)) claim.ErrorCodeCD = dto.ErrorCodeCD;
            // #1146 SUA BUG THAT: nguon Ser_ROWarrantyReport_ItemStatus_Update_V2 ghi LogLUBy = strPartnerUserCode
            // (actor server) â€” port cu hard-code chuoi "api" thay vi dung actor thuc su.
            item.LogLUDateTime = DateTime.Now; item.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                claimId, itemId, item.WarrantyStatus, claim.ErrorCodePN, claim.ErrorCodeCD,
                sourceHasTwoLivePaths = "WS goi CA HAI ban: ban cu (Raise=0, khong kiem trang thai) va _V2 (3 Raise + guard PEND/REVERT)",
                sourceLegacyLogsAnotherFunctionName = "ban cu khai strFunctionName = Ser_WarrantyReport_UpdateStatus â€” trung ten voi ham Ser_ROWarrantyReportUpdateStatus CO THAT (:8671) => log khong phan biet duoc sua trang thai HANG MUC voi sua trang thai BAO CAO",
                sourceMigratesErrorCodePair = "ban cu nhan NaturalCode + CauseCode, ban _V2 nhan ErrorCodePN + ErrorCodeCD; #774 cho thay _Create_20220218 cung la ban THEM cap moi => mot cuoc di tru DO DANG, duong cu chua tat",
                sourceSixStatusesOnlyTwoEditable = "Const.Main.cs:298-306 co SAU trang thai (PEND/SENT/CONF/ACCE/REJ/REVERT); _V2 chi cho sua o PEND va REVERT",
            });
        }).RequireAuthorization();

        app.MapPost("/api/warrantyclaims/approve-auto", async (WarrantyClaimAutoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Claims ?? new();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAutoTableNotBlank",
                    message = "Báº£ng há»“ sÆ¡ Ä‘áº§u vĂ o rá»—ng." });

            // --- VĂ’NG 1: kiá»ƒm TOĂ€N Bá»˜ trÆ°á»›c khi ghi báº¥t cá»© gĂ¬.
            var claims = new List<ServiceWarrantyClaim>();
            foreach (var r in rows)
            {
                var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == r.ClaimId);
                if (c is null)
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_InvalidROWID",
                        message = "KhĂ´ng tĂ¬m tháº¥y Ä‘á» nghá»‹.", claimId = r.ClaimId });
                if (string.IsNullOrWhiteSpace(c.DealerCode))
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_DealerCode_NotFound",
                        message = "Äá» nghá»‹ khĂ´ng cĂ³ mĂ£ Ä‘áº¡i lĂ½.", claimId = r.ClaimId });
                claims.Add(c);
            }

            // --- VĂ’NG 2: GOM THEO Äáº I LĂ, má»—i Ä‘áº¡i lĂ½ Má»˜T lá»i gá»i.
            var batches = new List<object>();
            // đŸ”´ #398 ÄĂNH CHĂNH #397: nhĂ¡nh LĂ” **khĂ´ng nháº­n ngĂ y duyá»‡t tá»« ngÆ°á»i gá»i**.
            //   Äáº§u nháº­n `â€¦_HTCApproved_ForDealerAuto` (`:11433`) gĂ¡n tháº³ng
            //     `string objApprovedDate = dtimeSys.ToString("yyyy-MM-dd")`
            //   â‡’ **ngĂ y Há»† THá»NG, vĂ  CHá»ˆ NGĂ€Y â€” bá» giá»** (cĂ¹ng lá»‡ cáº¯t giá» á»Ÿ #391).
            //   â‡’ VĂ¬ luĂ´n lĂ  hĂ´m nay nĂªn nhĂ¡nh lĂ´ **khĂ´ng cáº§n** guard 'ngĂ y duyá»‡t < ngĂ y táº¡o' mĂ  nhĂ¡nh thá»§ cĂ´ng
            //     cĂ³ (#396) â€” **thiáº¿u guard á»Ÿ Ä‘Ă¢y lĂ  NHáº¤T QUĂN, khĂ´ng pháº£i sĂ³t**.
            //   #397 cá»§a tĂ´i nháº­n `dto.ApprovedDate` lĂ  **sai 1:1**; nay bá», giá»¯ trÆ°á»ng trong DTO cho tÆ°Æ¡ng thĂ­ch.
            var apprAt = DateTime.Today;
            foreach (var g in claims.GroupBy(c => c.DealerCode!))
            {
                var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == g.Key);
                if (dealer is null)
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_NetworkID_NotFound",
                        message = "Äáº¡i lĂ½ chÆ°a khai trong master máº¡ng lÆ°á»›i â€” nguá»“n HUá»¶ Cáº¢ LĂ” táº¡i Ä‘Ă¢y.",
                        dealerCode = g.Key, batchesAlreadyPushed = batches.Count });
                if (string.IsNullOrWhiteSpace(dealer.WsUrlAddr))
                    return Results.BadRequest(new { error = "Ser_ROWarrantyReport_HTCApproved_ForAuto_WSUrlAddr_NotFound",
                        message = "Äáº¡i lĂ½ chÆ°a cĂ³ Ä‘á»‹a chá»‰ web service â€” nguá»“n HUá»¶ Cáº¢ LĂ” táº¡i Ä‘Ă¢y.",
                        dealerCode = g.Key, batchesAlreadyPushed = batches.Count });

                foreach (var c in g)
                {
                    c.WarrantyStatus = "ACCE";   // merge: mĂ£ nguá»“n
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
                approvedDateNote = "NhĂ¡nh LĂ” Ä‘Ă³ng dáº¥u NGĂ€Y Há»† THá»NG (bá» giá») vĂ  Bá» QUA ngĂ y do client gá»­i â€” Ä‘Ăºng nguá»“n; "
                    + "vĂ¬ tháº¿ nhĂ¡nh nĂ y khĂ´ng cĂ³ guard 'ngĂ y duyá»‡t < ngĂ y táº¡o' nhÆ° nhĂ¡nh thá»§ cĂ´ng.",
                receiverParityNote = "Äáº§u nháº­n lĂ´ (â€¦_ForDealerAuto) lĂ m y há»‡t Ä‘áº§u nháº­n Ä‘Æ¡n (â€¦_ForDealer): ghi 3 báº£ng "
                    + "Ă— 3 CSDL vĂ  cáº­p nháº­t Btl_Bulletin_VIN; khĂ¡c biá»‡t DUY NHáº¤T lĂ  nguá»“n cá»§a ApprovedDate.",
                twoPassNote = "Nguá»“n kiá»ƒm TOĂ€N Bá»˜ dĂ²ng á»Ÿ vĂ²ng 1 rá»“i má»›i ghi á»Ÿ vĂ²ng 2 â‡’ má»™t dĂ²ng há»ng lĂ  cáº£ lĂ´ khĂ´ng ghi gĂ¬.",
                oneCallPerDealerNote = "Má»˜T lá»i gá»i WS cho Má»–I Äáº I LĂ, khĂ´ng pháº£i má»—i há»“ sÆ¡ â€” nguá»“n gom há»“ sÆ¡ theo DealerCode.",
                asymmetryNote = "TrĂ¹ng Ä‘áº¡i lĂ½ thĂ¬ bá» qua Ăªm, nhÆ°ng thiáº¿u máº¡ng lÆ°á»›i/WSUrlAddr thĂ¬ THROW â‡’ huá»· cáº£ lĂ´ "
                    + "giá»¯a chá»«ng, ká»ƒ cáº£ cĂ¡c Ä‘áº¡i lĂ½ Ä‘Ă£ Ä‘áº©y xong.",
                filterInjectionNote = "Nguá»“n gom báº±ng string.Format(\"DealerCode = '{0}'\") â€” mĂ£ Ä‘áº¡i lĂ½ cĂ³ dáº¥u nhĂ¡y sáº½ há»ng bá»™ lá»c.",
                dealerPushPending = true,
            });
        }).RequireAuthorization();


        // ===== Wave 2 â€” `Ser_ROWarrantyReport_HTCApproved_ForDealerAuto` (LIVE, `BizCarSv.WarrantyReport.cs:9325-9665`, WS `WSCarSv.asmx.cs:18532`, callers: `WarrantyReport.cs:8896` + `SerROWarrantyReportSerivce.cs:1159`) =====
        // Äáº§u nháº­n phĂ­a Ä‘áº¡i lĂ½ cho luá»“ng duyá»‡t lĂ´ tá»± Ä‘á»™ng tá»« HTC:
        //   Â· Báº£ng Ä‘áº§u vĂ o rá»—ng â‡’ `ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAutoTableNotBlank`
        //   Â· DĂ²ng cĂ³ ROWID <= 0 â‡’ `ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAuto_InvalidROWID`
        //   Â· Láº·p tá»«ng dĂ²ng (try/catch bá» qua dĂ²ng lá»—i, duyá»‡t tiáº¿p â€” nguá»“n :9417):
        //     cáº­p nháº­t `Ser_ROWarrantyReport` + `Ser_ROWarrantyReportServiceItems` + `Ser_ROWarrantyReportPartItems`
        //     sang `WarrantyStatus = 'ACCE'`, `ApprovedDate = yyyy-MM-dd` (ngĂ y server, cáº¯t giá»), `ApprovedBy`/`LogLU*`;
        //     náº¿u dĂ²ng cĂ´ng viá»‡c cĂ³ `BulletinID` thĂ¬ cáº­p nháº­t `Btl_Bulletin_VIN` sang `Status = 'F'`.
        app.MapPost("/api/warrantyclaims/approve-dealer-auto", async (
            WarrantyDealerAutoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Claims ?? new List<WarrantyDealerAutoItemDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Báº£ng há»“ sÆ¡ Ä‘áº§u vĂ o rá»—ng.", code = "ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAutoTableNotBlank" });
            foreach (var r in rows)
            {
                if (r.RowId <= 0)
                    return Results.BadRequest(new { error = "ROWID khĂ´ng há»£p lá»‡.", code = "ErrCarSv.Ser_ROWarrantyReport_HTCApproved_ForDealerAuto_InvalidROWID", rowId = r.RowId });
            }

            var who = !string.IsNullOrWhiteSpace(dto.PartnerUserCode)
                ? dto.PartnerUserCode!.Trim()
                : (user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system");
            var now = DateTime.Now;
            var apprDate = DateTime.Today;   // nguá»“n: objApprovedDate = dtimeSys.ToString("yyyy-MM-dd")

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
                    // Fallback sang r.RoId khi c.RONo rá»—ng (theo V20.2023.Release.V2)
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
                        // Nguá»“n BizCarSv.Bulletin.cs:581-607: náº¿u Btl_Bulletin_VIN Ä‘Ă£ Status='F' â‡’ nĂ©m Blt_Bulletin_HTCApproved, khĂ´ng Ă¢m tháº§m ghi Ä‘Ă¨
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
                // Nguá»“n V20.2023.Release.V2/TERP.BizCarSv/BizCarSv.WarrantyReport.cs:11542-11554:
                // Náº¿u gá»­i HMC tháº¥t báº¡i nhÆ°ng duyá»‡t láº¡i BCBH thĂ¬ Ä‘áº·t láº¡i HMCApiStatus='P' Ä‘á»ƒ job Ä‘áº©y láº¡i (chá»‰ bá» qua khi Ä‘Ă£ 'A' hoáº·c 'P')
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



        // #414 XOĂ bĂ¡o cĂ¡o báº£o hĂ nh â€” `Ser_ROWarrantyReport_Delete_New20191121`: khĂ´ng cĂ³ â‡’ _ROWID_NotFound; SENT/CONF â‡’ _NotDelete_Sent;
        //   ACCE â‡’ _NotDelete_Accept; cĂ²n láº¡i (PEND/REJ/REVERT) xoĂ¡ lá»‹ch sá»­ â†’ dĂ²ng cĂ´ng viá»‡c â†’ dĂ²ng phá»¥ tĂ¹ng â†’ Ä‘Ă­nh kĂ¨m â†’ Ä‘áº§u phiáº¿u.
        app.MapDelete("/api/warrantyclaims/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var c = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y bĂ¡o cĂ¡o báº£o hĂ nh.", code = "Ser_WarrantyReport_ROWID_NotFound" });
            if (c.WarrantyStatus is "SENT" or "CONF") return Results.BadRequest(new { error = "BĂ¡o cĂ¡o Ä‘Ă£ gá»­i HTC, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", code = "Ser_WarrantyReport_NotDelete_Sent" });
            if (c.WarrantyStatus == "ACCE") return Results.BadRequest(new { error = "BĂ¡o cĂ¡o Ä‘Ă£ Ä‘Æ°á»£c cháº¥p nháº­n, khĂ´ng xoĂ¡ Ä‘Æ°á»£c.", code = "Ser_WarrantyReport_NotDelete_Accept" });
            db.WarrantyClaimTransactions.RemoveRange(await db.WarrantyClaimTransactions.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyClaimServiceItems.RemoveRange(await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyClaimPartItems.RemoveRange(await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == id).ToListAsync());
            db.WarrantyAttachments.RemoveRange(await db.WarrantyAttachments.Where(x => x.OrgId == t.OrgId && x.ServiceWarrantyClaimId == id).ToListAsync());
            db.ServiceWarrantyClaims.Remove(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id, c.ROWNo });
        }).RequireAuthorization();


        // ===== GĂ³i dá»‹ch vá»¥ (ServicePackage â€” port 1:1 FrmServicePackageCreate/Search, TCMotor/Services) =====
        // ===== đŸ”´ #550 VĂ TRA Cá»¨U GĂ“I Dá»CH Vá»¤ THEO `SerServicePackageGet` â€” **KHĂC MĂ€N, KHĂC Lá»ŒC** =====
        // Nguá»“n: `BizCarSv.ServicePackage.cs:1329 SerServicePackageGet`. **Endpoint**: `GET /api/servicepackages` (vĂ¡).
        //
        // đŸ“ **DIFF `SerServicePackageGet` â†” `SerServicePackageGetSearchCreateRO`** (#546) â€” hai hĂ m gáº§n **giá»‘ng há»‡t**,
        //   khĂ¡c Ä‘Ăºng **ba** Ä‘iá»ƒm, vĂ  cáº£ ba Ä‘á»u nĂ³i lĂªn **hai mĂ n khĂ¡c nhau**:
        //   1) đŸ”´ Báº£n nĂ y lá»c `Creator` vĂ  `IsPublicFlag` **THáº²NG trong má»‡nh Ä‘á» chĂ­nh**;
        //      báº£n kia **comment cáº£ hai** á»Ÿ Ä‘Ă³ rá»“i Ă¡p láº¡i trong **hai nhĂ¡nh `Union`** (cĂ´ng khai âˆª riĂªng cá»§a mĂ¬nh).
        //      â‡’ MĂ n **quáº£n lĂ½ gĂ³i** (Ä‘Ă¢y) xem theo Ä‘Ăºng bá»™ lá»c ngÆ°á»i dĂ¹ng chá»n; mĂ n **táº¡o lá»‡nh sá»­a chá»¯a** (#546)
        //        luĂ´n há»£p hai táº­p. **KhĂ´ng** dĂ¹ng chung má»™t endpoint.
        //   2) đŸ”´ Báº£n nĂ y **cĂ³ thĂªm** bá»™ lá»c `TakingTime` (thá»i gian thá»±c hiá»‡n gĂ³i) â€” báº£n kia **khĂ´ng cĂ³**.
        //   3) â ï¸ Báº£n kia cĂ³ thĂªm `IsPrivateFlag` vĂ  **khĂ´ng** cĂ³ `TakingTime`; mĂ£ lá»—i máº·c Ä‘á»‹nh cÅ©ng khĂ¡c
        //      (`SerServicePackageGet` vs `Ser_ServicePackage_GetRO` â€” **tĂªn háº±ng lá»—i khĂ´ng theo tĂªn hĂ m**).
        //   â‡’ ÄĂ¢y lĂ  **cáº·p sinh Ä‘Ă´i** Ä‘Ăºng nghÄ©a: khĂ¡c biá»‡t tháº­t náº±m á»Ÿ **danh sĂ¡ch má»‡nh Ä‘á» lá»c**, khĂ´ng á»Ÿ WHERE
        //     tá»•ng thá»ƒ â€” Ä‘Ăºng cáº£nh bĂ¡o cá»§a luáº­t #414.
        // â ï¸ TĂ¡m bá»™ lá»c cá»§a nguá»“n Ä‘á»u qua `BuildClause` (báº«y #410) vĂ  **khĂ´ng cĂ³ `order by`** á»Ÿ cĂ¢u cuá»‘i.
        // â ï¸ Hai cá» `strIsGetService`/`strIsGetPart` quyáº¿t Ä‘á»‹nh cĂ³ ghĂ©p hai khá»‘i báº£ng con hay khĂ´ng â€”
        //   MiniHTC luĂ´n tráº£ **sá»‘ Ä‘áº¿m** dĂ²ng con (ráº» hÆ¡n) vĂ  cĂ³ endpoint `/detail` riĂªng (#546) cho chi tiáº¿t.
        app.MapGet("/api/servicepackages", async (AppDbContext db, ITenantContext t, string? q, string? active,
            string? dealerCode, string? packageNo, string? packageName, string? takingTime,
            string? creator, DateTime? createdDate, string? isPublicFlag) =>
        {
            var query = db.ServicePackages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ServicePackageNo.Contains(q!) || (x.ServicePackageName != null && x.ServicePackageName.Contains(q!)));
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            // #550 sĂ¡u bá»™ lá»c cĂ²n thiáº¿u cá»§a nguá»“n (lá»c THáº²NG, khĂ´ng qua Union).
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


        // ===== đŸ”´ #5900 ÄĂ“NG GAP #546 â€” TĂŒM GĂ“I Dá»CH Vá»¤ Äá»‚ Táº O RO (`FrmROServicePackageSearchCreate`, cháº¿ Ä‘á»™ tĂ¬m) =====
        // `#550` Ä‘Ă£ ghi: route `/api/servicepackages` ngay trĂªn lá»c THáº²NG, KHĂ”NG replicate Ä‘Ăºng mĂ n nĂ y â€”
        // `SerServicePackageGetSearchCreateRO` (`BizCarSv.ServicePackage.cs:1794`, nhĂ¡nh tĂ¬m-kiáº¿m khi
        // `ServicePackageID` rá»—ng) UNION hai nhĂ¡nh: â‘  `IsPublicFlag='1'` (gĂ³i DĂ™NG CHUNG â€” má»i ngÆ°á»i tháº¥y) âˆª
        // â‘¡ `Creator=<user hiá»‡n táº¡i> AND IsPublicFlag='0'` (gĂ³i RIĂNG cá»§a CHĂNH ngÆ°á»i táº¡o). đŸ”´ TĂªn tham sá»‘ client
        // `strIsPrivateFlagConditionList` ÄĂNH Láº C HÆ¯á»NG â€” code Ă¡p Ä‘áº·t NĂ“ LĂN CHĂNH Cá»˜T `sp.IsPublicFlag`
        // (`BizCarSv.ServicePackage.cs:1797`), KHĂ”NG PHáº¢I má»™t cá»™t "IsPrivateFlag" riĂªng â€” "riĂªng tÆ°" chá»‰ lĂ 
        // `IsPublicFlag='0'` + Ä‘Ăºng ngÆ°á»i táº¡o. KHĂ”NG cĂ³ bá»™ lá»c `TakingTime` á»Ÿ hĂ m nĂ y (khĂ¡c #550).
        // ÄĂ£ Ä‘Ă³ng ná»£ báº±ng route riĂªng, Union Ä‘Ăºng 2 nhĂ¡nh, khĂ´ng dĂ¹ng chung endpoint vá»›i #550 (Ä‘Ăºng káº¿t luáº­n #550).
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
            // #5900: UNION 2 nhanh cua nguon â€” cong khai HOAC rieng cua chinh nguoi tao.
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


        // #308 Táº¡o (ServicePackageID rá»—ng â†’ SerServicePackageCreate) / sá»­a (cĂ³ ID â†’ SerServicePackageUpdate), BizCarSv.ServicePackage.cs:179/546.
        // Thay toĂ n bá»™ dĂ²ng CV + PT, tĂ­nh tá»•ng (PriceĂ—Factor má»—i dĂ²ng).
        app.MapPost("/api/servicepackages", async (ServicePackageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // GiĂ¡ trá»‹ háº±ng â€” chĂ©p tá»« Const.Main.cs, KHĂ”NG chĂ©p tĂªn lá»›p.
            const string kROTypeBDD = "BDD";                 // Ser_ROType_New.BDD (loáº¡i cĂ´ng viá»‡c)
            string[] kExpenseAllowedForBDD = { "ROREPAIR", "LOCAL" };   // Ser_ROType.RORepair / .ROLocal

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            var isCreate = dto.ServicePackageID is null;
            var no = (dto.ServicePackageNo ?? "").Trim();
            var name = (dto.ServicePackageName ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            ServicePackage? h = null;
            if (!isCreate)
            {
                // CheckExistServicePackage â†’ Ser_ServicePackageNo_NotFound
                h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == dto.ServicePackageID);
                if (h is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y gĂ³i dá»‹ch vá»¥ (Ser_ServicePackageNo_NotFound).", dto.ServicePackageID });
            }
            // Create: CheckExistServicePackageNo cháº¡y TRÆ¯á»C CheckServicePackageFieldEmpty; Update: ngÆ°á»£c láº¡i (giá»¯ thá»© tá»± nguá»“n).
            async Task<bool> NoExists() => await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer
                && x.ServicePackageNo.ToUpper() == no.ToUpper() && (isCreate || x.Id != dto.ServicePackageID));
            if (isCreate && no != "" && await NoExists()) return Results.BadRequest(new { error = "MĂ£ gĂ³i dá»‹ch vá»¥ Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ (Ser_ServicePackageNo_Exist).", servicePackageNo = no });
            // CheckServicePackageFieldEmpty
            if (no == "") return Results.BadRequest(new { error = "Thiáº¿u mĂ£ gĂ³i dá»‹ch vá»¥ (Ser_ServicePackage_ServicePackageNoEmpty)." });
            if (dealer == "") return Results.BadRequest(new { error = "Thiáº¿u mĂ£ Ä‘áº¡i lĂ½ (Ser_ServicePackage_DealerEmpty)." });
            if (name == "") return Results.BadRequest(new { error = "Thiáº¿u tĂªn gĂ³i dá»‹ch vá»¥ (Ser_ServicePackage_ServicePackageNameEmpty)." });
            if (!isCreate && await NoExists()) return Results.BadRequest(new { error = "MĂ£ gĂ³i dá»‹ch vá»¥ Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ (Ser_ServicePackageNo_Exist).", servicePackageNo = no });
            // Guard form (FrmServicePackageCreate.CheckFieldEmpty/CheckFieldLength:770-830).
            if (dto.TakingTime is null) return Results.BadRequest(new { error = "Thiáº¿u thá»i gian thá»±c hiá»‡n (TakingTime)." });
            if (dto.TakingTime < 0) return Results.BadRequest(new { error = "Thá»i gian thá»±c hiá»‡n pháº£i trong khoáº£ng 0..2147483647." });
            if (no.Length > 50) return Results.BadRequest(new { error = "MĂ£ gĂ³i dá»‹ch vá»¥ tá»‘i Ä‘a 50 kĂ½ tá»±." });
            if (name.Length > 200) return Results.BadRequest(new { error = "TĂªn gĂ³i dá»‹ch vá»¥ tá»‘i Ä‘a 200 kĂ½ tá»±." });
            if ((dto.Description ?? "").Length > 500) return Results.BadRequest(new { error = "MĂ´ táº£ tá»‘i Ä‘a 500 kĂ½ tá»±." });
            var svcs = dto.Services ?? new(); var parts = dto.Parts ?? new();
            // SerServicePackageCreate_ServiceTableNotBlank â€” CHá»ˆ cĂ³ á»Ÿ Create (Update nguá»“n khĂ´ng cháº·n).
            if (isCreate && svcs.Count == 0) return Results.BadRequest(new { error = "Pháº§n cĂ´ng lao Ä‘á»™ng khĂ´ng Ä‘Æ°á»£c trá»‘ng! (SerServicePackageCreate_ServiceTableNotBlank)" });
            decimal svcTotal = 0, partTotal = 0;
            var svcRows = new List<ServicePackageService>();
            // #309 Guard dĂ²ng (biz:378-475) â€” CHá»ˆ á»Ÿ Create; SerServicePackageUpdate KHĂ”NG kiá»ƒm dĂ²ng (0 hit ExpenseType/Raise trong 546-788).
            static bool Eq(string? a, string b) => string.Equals((a ?? "").Trim(), b, StringComparison.OrdinalIgnoreCase);
            foreach (var s in svcs)
            {
                if (string.IsNullOrWhiteSpace(s.SerCode)) return Results.BadRequest(new { error = "CĂ³ dĂ²ng cĂ´ng thiáº¿u mĂ£ (SerServicePackageCreate_ServiceNotInList)." });
                if (isCreate)
                {
                    if (string.IsNullOrWhiteSpace(s.ExpenseType)) return Results.BadRequest(new { error = "DĂ²ng cĂ´ng thiáº¿u Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n (SerServicePackageCreate_Invalid_ExpenseType).", s.SerCode });
                    if (string.IsNullOrWhiteSpace(s.ROType)) return Results.BadRequest(new { error = "DĂ²ng cĂ´ng thiáº¿u loáº¡i cĂ´ng viá»‡c (SerServicePackageCreate_Invalid_ROType).", s.SerCode });
                    // ROType=BDD (báº£o dÆ°á»¡ng) chá»‰ cho ExpenseType ROREPAIR hoáº·c LOCAL.
                    if (Eq(s.ROType, "BDD") && !Eq(s.ExpenseType, "ROREPAIR") && !Eq(s.ExpenseType, "LOCAL"))
                        return Results.BadRequest(new { error = "CĂ´ng BDD chá»‰ cho Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n ROREPAIR/LOCAL (SerServicePackageCreate_Invalid_ExpenseType).", s.SerCode, s.ROType, s.ExpenseType });
                }
                var f = s.Factor <= 0 ? 1 : s.Factor; var amt = Math.Round(s.Price * f, 2);
                svcTotal += amt;
                // Nguá»“n ProcessSaveServicePackageServiceItem KHĂ”NG gĂ¡n LogLU* cho dĂ²ng cĂ´ng (chá»‰ dĂ²ng PT cĂ³) â‡’ Ä‘á»ƒ NULL.
                svcRows.Add(new ServicePackageService { OrgId = t.OrgId, SerCode = s.SerCode.Trim(), SerName = s.SerName, Price = s.Price, Factor = f, Amount = amt,
                    ActManHour = s.ActManHour, VAT = s.VAT, Note = N(s.Note), ExpenseType = N(s.ExpenseType), ROType = N(s.ROType) });
            }
            var partRows = new List<ServicePackagePart>();
            var seenP = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in parts)
            {
                if (string.IsNullOrWhiteSpace(p.PartCode)) return Results.BadRequest(new { error = "CĂ³ dĂ²ng PT thiáº¿u mĂ£ (SerServicePackageCreate_PartNotInStock)." });
                if (!seenP.Add(p.PartCode.Trim())) return Results.BadRequest(new { error = "TrĂ¹ng mĂ£ PT trong gĂ³i: " + p.PartCode });
                if (isCreate)
                {
                    if (string.IsNullOrWhiteSpace(p.ExpenseType)) return Results.BadRequest(new { error = "DĂ²ng PT thiáº¿u Ä‘á»‘i tÆ°á»£ng thanh toĂ¡n (SerServicePackageCreate_Part_InvalidExpenseType).", p.PartCode });
                    if (!Eq(p.ExpenseType, "ROREPAIR") && !Eq(p.ExpenseType, "LOCAL") && !Eq(p.ExpenseType, "ROINSURANCE") && !Eq(p.ExpenseType, "ROWARRANTY"))
                        return Results.BadRequest(new { error = "Äá»‘i tÆ°á»£ng thanh toĂ¡n PT pháº£i lĂ  ROREPAIR/LOCAL/ROINSURANCE/ROWARRANTY (SerServicePackageCreate_InvalidPart_ExpenseType).", p.PartCode, p.ExpenseType });
                }
                // ThĂ nh tiá»n PT = Price Ă— Factor Ă— Quantity (Frm:1022); Quantity rá»—ng coi nhÆ° 1 (dĂ²ng má»›i Frm:491 Amount = Price).
                var f = p.Factor <= 0 ? 1 : p.Factor; var qty = p.Quantity ?? 1; var amt = Math.Round(p.Price * f * qty, 2);
                partTotal += amt;
                partRows.Add(new ServicePackagePart { OrgId = t.OrgId, PartCode = p.PartCode.Trim(), PartName = p.PartName, Price = p.Price, Factor = f, Amount = amt,
                    Quantity = p.Quantity, VAT = p.VAT, Note = N(p.Note), ExpenseType = N(p.ExpenseType), LogLUDateTime = now, LogLUBy = who });
            }
            static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
            if (isCreate)
            {
                // Create: CreatedDate = ngĂ y server (bá» qua strCreatedDate client), CreatedBy = user; cá»™t rá»—ng thĂ¬ khĂ´ng gĂ¡n.
                h = new ServicePackage { OrgId = t.OrgId, CreatedDate = now.Date, CreatedBy = who };
                db.ServicePackages.Add(h);
            }
            else
            {
                // Update: CreatedDate láº¥y tá»« client, rá»—ng â‡’ NULL (má»i cá»™t tuá»³ chá»n rá»—ng Ä‘á»u vá» NULL).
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


        // #308 SerServicePackageDelete (BizCarSv.ServicePackage.cs:1165): xoĂ¡ Cá»¨NG dĂ²ng CV + PT rá»“i header.
        app.MapPost("/api/servicepackages/{id}/delete", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y gĂ³i dá»‹ch vá»¥ (Ser_ServicePackageNo_NotFound).", id });
            db.ServicePackageServices.RemoveRange(db.ServicePackageServices.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id));
            db.ServicePackageParts.RemoveRange(db.ServicePackageParts.Where(x => x.OrgId == t.OrgId && x.ServicePackageId == id));
            db.ServicePackages.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { id, deleted = true });
        }).RequireAuthorization();


        // merge: gá»¡ route trĂ¹ng: app.MapPost("/api/servicepackages/{id:long}/delete", async (long id, AppDbContext db, ITenantContext

        // ===== đŸ”´ #548 Sá»¬A GĂ“I Dá»CH Vá»¤ â€” `SerServicePackageUpdate`, VĂ€ Má»˜T Lá»œI Gá»ŒI GUARD **Láº¶P THá»ªA** =====
        // Nguá»“n: `BizCarSv.ServicePackage.cs:546 SerServicePackageUpdate`. Endpoint: `POST /api/servicepackages/{id}/update`.
        // **Â§12**: thĂªm 7 cá»™t `DealerCode Â· TakingTime Â· Description Â· Creator Â· CreatedDate Â· IsPublicFlag Â· IsUserBasePrice`.
        //
        // đŸ“ **DIFF `Create` â†” `Update`** (luáº­t #404) â€” khĂ¡c á»Ÿ **guard**, khĂ´ng á»Ÿ pháº§n ghi:
        //   Â· `Create`: `CheckExistServicePackageNo` (cháº·n trĂ¹ng mĂ£).
        //   Â· `Update`: `CheckExistServicePackage(ID)` Â· `CheckServicePackageFieldEmpty(No, DealerCode, Name)`
        //     Â· `CheckExistServicePackage(ID)` **Láº¦N HAI** Â· `CheckExistServicePackageNoModify(No, DealerCode, ID)`.
        // đŸ”´ **`CheckExistServicePackage` ÄÆ¯á»¢C Gá»ŒI HAI Láº¦N, CĂ™NG THAM Sá», CĂCH NHAU Má»˜T Lá»œI Gá»ŒI** â€”
        //   láº§n thá»© hai **thá»«a hoĂ n toĂ n** (cĂ¹ng há» `SetDataRowStateOfAllRows` gá»i hai láº§n á»Ÿ #528).
        //   VĂ´ háº¡i vá» káº¿t quáº£, nhÆ°ng lĂ  **má»™t truy váº¥n DB thá»«a má»—i láº§n sá»­a gĂ³i**.
        // đŸ”´ **Chá»‘ng trĂ¹ng khi Sá»¬A dĂ¹ng hĂ m KHĂC**: `â€¦NoModify(No, DealerCode, **ID**)` â€” cĂ³ thĂªm `ID` Ä‘á»ƒ
        //   **loáº¡i trá»« chĂ­nh báº£n ghi Ä‘ang sá»­a**; náº¿u port dĂ¹ng nháº§m hĂ m cá»§a `Create` thĂ¬ **khĂ´ng sá»­a Ä‘Æ°á»£c**
        //   chĂ­nh gĂ³i Ä‘Ă³ (tá»± bĂ¡o trĂ¹ng vá»›i chĂ­nh mĂ¬nh). â ï¸ KhoĂ¡ chá»‘ng trĂ¹ng lĂ  **cáº·p** `(No, DealerCode)`,
        //   khĂ´ng pháº£i riĂªng `No` â€” nghÄ©a lĂ  **hai Ä‘áº¡i lĂ½ Ä‘Æ°á»£c dĂ¹ng chung má»™t mĂ£ gĂ³i**.
        // đŸ”´ **Rá»—ng â‡’ `DBNull`** cho **nÄƒm** cá»™t (`TakingTime Â· Description Â· Creator Â· CreatedDate Â· IsPublicFlag`
        //   Â· `IsUserBasePrice`): á»Ÿ Ä‘Ă¢y gá»­i rá»—ng lĂ  **XOĂ** â€” ngÆ°á»£c háº³n #528 (rá»—ng = giá»¯ nguyĂªn).
        //   Ba cá»™t báº¯t buá»™c (`No Â· DealerCode Â· Name`) Ä‘Æ°á»£c `CheckServicePackageFieldEmpty` cháº·n tá»« trÆ°á»›c.
        // â ï¸ `ServicePackageNo` Ä‘Æ°á»£c `.ToUpper()` trÆ°á»›c khi ghi (chuáº©n hoĂ¡ **chá»‰ á»Ÿ nhĂ¡nh sá»­a**).
        app.MapPost("/api/servicepackages/{id:long}/update", async (long id, ServicePackageUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // CheckExistServicePackage(ID) â€” nguá»“n gá»i HAI láº§n; á»Ÿ Ä‘Ă¢y má»™t láº§n lĂ  Ä‘á»§ (nĂªu cá»).
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { error = "CheckExistServicePackage: khĂ´ng tĂ¬m tháº¥y gĂ³i.", id });

            // CheckServicePackageFieldEmpty(No, DealerCode, Name) â€” ba trÆ°á»ng Báº®T BUá»˜C.
            var no = (dto.PackageNo ?? "").Trim();
            var dealer = (dto.DealerCode ?? "").Trim();
            var name = (dto.PackageName ?? "").Trim();
            if (no.Length == 0 || dealer.Length == 0 || name.Length == 0)
                return Results.BadRequest(new
                {
                    error = "CheckServicePackageFieldEmpty: thiáº¿u ServicePackageNo / DealerCode / ServicePackageName.",
                    packageNo = no, dealerCode = dealer, packageName = name,
                });

            // CheckExistServicePackageNoModify(No, DealerCode, ID) â€” trĂ¹ng theo Cáº¶P (No, DealerCode), TRá»ª chĂ­nh mĂ¬nh.
            var dup = await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.Id != id
                && x.ServicePackageNo == no.ToUpperInvariant() && x.DealerCode == dealer);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "CheckExistServicePackageNoModify: mĂ£ gĂ³i Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ nĂ y.",
                    packageNo = no, dealerCode = dealer,
                    uniqueKeyIsPair = "(ServicePackageNo, DealerCode)",
                });

            h.ServicePackageNo = no.ToUpperInvariant();          // nguá»“n .ToUpper() CHá»ˆ á»Ÿ nhĂ¡nh sá»­a
            h.DealerCode = dealer;
            h.ServicePackageName = name;
            // Rá»—ng â‡’ null (khuĂ´n DBNull cá»§a nguá»“n: gá»­i rá»—ng XOĂ).
            h.TakingTime = int.TryParse(dto.TakingTime?.ToString(), out var tt2) ? tt2 : null;
            h.Description = string.IsNullOrWhiteSpace(dto.Description) ? null : dto.Description;
            h.Creator = string.IsNullOrWhiteSpace(dto.Creator) ? null : dto.Creator;
            h.CreatedDate = dto.CreatedDate;
            h.IsPublicFlag = string.IsNullOrWhiteSpace(dto.IsPublicFlag) ? null : dto.IsPublicFlag;
            h.IsUserBasePrice = string.IsNullOrWhiteSpace(dto.IsUserBasePrice) ? null : dto.IsUserBasePrice;
            h.UpdatedAt = DateTime.Now;
            // #1050: SerServicePackageUpdate ghi LogLUDateTime/LogLUBy (alColumnEffective, khĂ´ng guard rá»—ng).
            h.LogLUDateTime = DateTime.Now; h.LogLUBy = (partnerUserCode ?? "system").Trim();

            // #1011: chá»‰ Ä‘á»¥ng vĂ o hai báº£ng con khi client THáº¬T Sá»° gá»­i danh sĂ¡ch (khĂ¡c `null`) â€” nguá»“n luĂ´n nháº­n
            // dsFull (khĂ´ng cĂ³ null) nĂªn XOĂ-Rá»’I-CHĂˆN-Láº I vĂ´ Ä‘iá»u kiá»‡n; Mini thĂªm láº±n ranh "null = khĂ´ng Ä‘á»¥ng"
            // Ä‘á»ƒ trĂ¡nh xoĂ¡ tráº¯ng khi client chá»‰ gá»­i 9 trÆ°á»ng Ä‘áº§u phiáº¿u (payload rĂºt gá»n), giá»‘ng #1010.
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
                uniqueKeyIsPair = "(ServicePackageNo, DealerCode) â€” hai dai ly duoc trung ma goi",
                emptyMeansClear = "5 cot: TakingTime/Description/Creator/CreatedDate/IsPublicFlag/IsUserBasePrice",
                duplicateGuardCallInSource = "CheckExistServicePackage(ID) goi HAI lan cung tham so â€” lan hai thua",
                packageNoUpperCasedOnUpdateOnly = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´ #546 VĂ CHI TIáº¾T GĂ“I Dá»CH Vá»¤ THEO `SerServicePackageGetSearchCreateRO` =====
        // Nguá»“n: `BizCarSv.ServicePackage.cs:1582 SerServicePackageGetSearchCreateRO` (kĂªnh ClientService).
        // Báº£n port cÅ© tráº£ gĂ³i + hai báº£ng con **giĂ¡ cá»‘ Ä‘á»‹nh trĂªn dĂ²ng**; nguá»“n cĂ²n kĂ¨m **giĂ¡ hiá»‡u lá»±c** vĂ  **tá»“n kho**.
        //
        // đŸ”´ **GIĂ PHá»¤ TĂ™NG Láº¤Y THEO NGĂ€Y HIá»†U Lá»°C** (Ä‘Ăºng luáº­t #412 â€” danh má»¥c CĂ“ hiá»‡u lá»±c vĂ  CĂ“ dĂ¹ng):
        //     `left join (SELECT PartPriceID, PartId, Price, DateEffect,`
        //     `   RANK() OVER(PARTITION BY PartId ORDER BY DateEffect DESC) AS rn`
        //     ` FROM Ser_Inv_Partprice WHERE DateEffect <= <hĂ´m nay> and IsActive = '1') tmpprice WHERE rn = 1`
        //   â‡’ GiĂ¡ **má»›i nháº¥t cĂ²n hiá»‡u lá»±c tĂ­nh Ä‘áº¿n hĂ´m nay**, chá»‰ láº¥y dĂ²ng `IsActive = '1'`.
        //   đŸ”´ **DĂ™NG `RANK()` CHá»¨ KHĂ”NG PHáº¢I `ROW_NUMBER()`**: hai báº£ng giĂ¡ **cĂ¹ng `DateEffect`** cho cĂ¹ng mĂ£
        //     â‡’ **cáº£ hai Ä‘á»u cĂ³ `rn = 1`** â‡’ `left join` **NHĂ‚N ÄĂ”I dĂ²ng phá»¥ tĂ¹ng** cá»§a gĂ³i, vĂ  tá»•ng tiá»n
        //     hiá»ƒn thá»‹ bá»‹ Ä‘áº¿m láº·p. Port láº¥y **má»™t** dĂ²ng (má»›i nháº¥t, rá»“i tá»›i Id lá»›n nháº¥t) + Ä‘áº¿m `priceTies`
        //     Ä‘á»ƒ nĂªu Ä‘Ăºng chá»— nguá»“n sáº½ nhĂ¢n dĂ²ng.
        //   â ï¸ Má»‘c so lĂ  **CHUá»–I**: `Replace(CONVERT(VARCHAR, Getdate(), 111), '/', '-')` â‡’ `yyyy-mm-dd`.
        // đŸ”´ **`InventoryQuantity` á» ÄĂ‚Y CHá»ˆ LĂ€ Tá»’N KHO**: `(isnull(sb.TotalInStock, 0))` â€” **khĂ´ng** cá»™ng
        //   "hĂ ng Ä‘ang vá»" nhÆ° mĂ n háº¹n (#544). XĂ¡c nháº­n láº§n thá»© hai ráº±ng **hai cĂ´ng thá»©c lĂ  chá»§ Ä‘Ă­ch**,
        //   khĂ´ng há»£p nháº¥t (Ä‘Ă£ ghi á»Ÿ `/api/serviceparts/{code}/inventory`).
        // â ï¸ Báº£ng con ná»‘i `INNER JOIN Ser_Mst_Part` â‡’ phá»¥ tĂ¹ng **Ä‘Ă£ xoĂ¡ khá»i danh má»¥c** thĂ¬ **rÆ¡i khá»i gĂ³i**
        //   (luáº­t #410) â€” khĂ¡c cĂ¡c báº£ng con cá»§a lá»‹ch háº¹n (#544) vá»‘n `left join`.
        // â ï¸ á» cĂ¢u lá»c gĂ³i: hai má»‡nh Ä‘á» bá»‹ **comment trong báº£ng lá»c Ä‘áº§u** rá»“i Ă¡p láº¡i á»Ÿ **hai nhĂ¡nh `Union`** â€”
        //   nhĂ¡nh 1 lá»c `IsPublicFlag`, nhĂ¡nh 2 lá»c `Creator` + `IsPrivateFlag` â‡’ *gĂ³i cĂ´ng khai* **há»£p** *gĂ³i riĂªng
        //   cá»§a ngÆ°á»i táº¡o*. `Union` (khĂ´ng `ALL`) nĂªn gĂ³i vá»«a cĂ´ng khai vá»«a cá»§a mĂ¬nh **chá»‰ ra má»™t láº§n**.
        // â ï¸ `case sp.IsUserBasePrice when 1 then N'GiĂ¡ chung' when 0 then N'GiĂ¡ theo gĂ³i dá»‹ch vá»¥'
        //   else N'GiĂ¡ theo gĂ³i dá»‹ch vá»¥' end` â€” **nhĂ¡nh `else` trĂ¹ng nhĂ¡nh `0`** â‡’ NULL cÅ©ng hiá»‡n *"GiĂ¡ theo gĂ³i"*.
        app.MapGet("/api/servicepackages/{id}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.ServicePackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (h is null) return Results.NotFound(new { id });
            // ===== đŸ”´ #551 HAI Bá»˜ GIĂ SONG SONG â€” nguá»“n `SerServicePackageGetSearchCreateRO`
            // (`BizCarSv.ServicePackage.cs:1707` pháº§n/`:1758` dá»‹ch vá»¥). Port cÅ© chá»‰ tráº£ giĂ¡ CHá»T trĂªn gĂ³i
            // (Price/Amount) â€” thiáº¿u bá»™ giĂ¡ HIá»†N HĂ€NH trong danh má»¥c (NewPrice/NewVAT/NewAmount) Ä‘á»ƒ mĂ n táº¡o
            // lá»‡nh sá»­a chá»¯a tá»« gĂ³i cho ngÆ°á»i dĂ¹ng tháº¥y chĂªnh lá»‡ch giĂ¡ tá»« lĂºc láº­p gĂ³i Ä‘áº¿n hĂ´m nay.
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
                    // Ba cá»™t nguá»“n ghi Háº°NG Sá» Cá»¨NG (khĂ´ng Ä‘á»c tá»« Ä‘Ă¢u) â€” giá»¯ Ä‘á»ƒ khá»›p hĂ¬nh dáº¡ng khi táº¡o RO tá»« gĂ³i.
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


        // ===== Master hĂ£ng báº£o hiá»ƒm DV (SerInsurance â€” port 1:1 FrmInsuranceCreate/Search, TCMotor DMSCarSv) =====
        // #381 báº£n CHUáº¨N cá»§a Ser_Insurance (song sinh ServiceInsurance Ä‘Ă£ gá»™p vĂ o). Cá»™t theo TblInsurance (Telephone/Taxcode/Website/DealerCode);
        //   ValidateInput báº¯t buá»™c InsNo + InsVieName + Address (nguyĂªn vÄƒn thĂ´ng bĂ¡o form gá»‘c). MĂ n nĂ y táº¡o + sá»­a (FrmInsuranceModify) â‡’ upsert.
        app.MapGet("/api/serinsurances", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerInsurances.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.InsNo.Contains(q!) || x.InsVieName!.Contains(q!));
            var items = await qry.OrderBy(x => x.InsNo).Take(500).Select(x => new { x.Id, x.InsNo, x.InsVieName, x.InsEngName, x.Address, x.Email, x.Telephone, x.Fax, x.Website, x.Taxcode, x.Description, x.DealerCode, x.FlagActive,  x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1272 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/serinsurances", async (SerInsuranceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (dto.InsNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Pháº£i nháº­p vĂ o mĂ£ hĂ£ng báº£o hiá»ƒm." });
            if (string.IsNullOrWhiteSpace(dto.InsVieName)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Pháº£i nháº­p vĂ o tĂªn tiáº¿ng viá»‡t." });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Pháº£i nháº­p vĂ o Ä‘á»‹a chá»‰." });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email!.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_INVALID_EMAIL", message = "Email khĂ´ng há»£p lá»‡." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var dealerCode = dto.DealerCode?.Trim().ToUpperInvariant();
            // #1199 SUA BUG THAT: nguon checkExistSerIns/checkCreateExistSerIns (BizCarSv.Service.cs:8868/8925)
            // khoa TON TAI theo BO DOI (InsNo, DealerCode) â€” port cu khoa InsNo TOAN CUC (cung lop bug #1008 da
            // vĂ¡ cho ServiceInsurance/api/insurances, bang nay la BAN PORT THU HAI cua CUNG mot nguon).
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
            // #1199: nháº¥t quĂ¡n vá»›i POST cĂ¹ng báº£ng (LogLUBy Ä‘Ă£ Ä‘Ă³ng á»Ÿ nhĂ¡nh sá»­a cá»§a SerInsuranceUpdate).
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.InsNo, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt,
                sourceActuallyHardDeletesNotToggle = "SerInsuranceDelete (BizCarSv.Service.cs:9475) la XOA CUNG (delete Ser_InsuranceCustomer + Ser_Insurance theo InsNo+DealerCode), KHONG co ham doi FlagActive nao trong nguon â€” toggle o day la thiet ke rieng cua Mini, giu nguyen vi doi sang xoa cung se mat du lieu; chua co bang con SerInsuranceCustomer tuong ung o bang nay (khac /api/insurances da co)." });
        }).RequireAuthorization();


        // `SerInsuranceDelete` (BizCarSv.Service.cs:9475): xoĂ¡ Cá»¨NG báº£n ghi theo mĂ£/id, guard 404 `ErrCarSv.Ser_Insurance_NotExist`.
        app.MapDelete("/api/serinsurances/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Insurance_NotExist" });
            db.SerInsurances.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== Master thÆ°Æ¡ng hiá»‡u xe dá»‹ch vá»¥ (ServiceTradeMark â€” port 1:1 FrmTradeMarkCreate/Search, TCMotor DMSCarSv/Admin) =====
        // #915 Â§12: nguá»“n Ser_Mst_TradeMark_Create/_Update Ä‘á»u ghi DealerCode â€” trÆ°á»›c Ä‘Ă¢y pháº£i lĂ¡ch báº±ng cĂ¡ch
        // láº¥y DealerCode cá»§a RO á»Ÿ /api/osveloca/ro/{roNo}/catalogs, nay Ä‘Ă£ cĂ³ cá»™t tháº­t trĂªn chĂ­nh báº£n ghi.
        app.MapGet("/api/servicetrademarks", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TradeMarkCode.Contains(q!) || x.TradeMarkName!.Contains(q!));
            var items = await qry.OrderBy(x => x.TradeMarkCode).Take(500).Select(x => new { x.Id, x.TradeMarkCode, x.TradeMarkName, x.DealerCode, x.FlagActive,
                x.Logo, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1343 Â§12 + #1508 echo Logo (nguon t.*)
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
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_TradeMarkCodeNotEmty", message = "ChÆ°a nháº­p mĂ£ thÆ°Æ¡ng hiá»‡u." });
            if (string.IsNullOrWhiteSpace((dto.TradeMarkName ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn thÆ°Æ¡ng hiá»‡u." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == code && x.DealerCode == dto.DealerCode);
            // #1049: Ser_Mst_TradeMark_Create ghi CreatedDate/CreatedBy lĂºc Táº O.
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
            // #1128 Â§12: nguá»“n `Ser_Mst_TradeMark_Create` LáºªN `_Update` Ä‘á»u ghi `LogLUDateTime`/`LogLUBy` =
            // strPartnerUserCode (thĂªm 2 cá»™t vĂ o entity, chÆ°a tá»«ng cĂ³) â€” endpoint nĂ y gá»™p cáº£ hai nhĂ¡nh nĂªn ghi vĂ´ Ä‘iá»u kiá»‡n.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TradeMarkCode, row.TradeMarkName, row.DealerCode, row.FlagActive, row.Logo, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/servicetrademarks/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Mst_TradeMark_NotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1128: toggle = gá»i Ser_Mst_TradeMark_Update Ä‘á»•i IsActive â€” hĂ m nguá»“n luĂ´n ghi 2 cá»™t nháº­t kĂ½.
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


        // ===== đŸ”´đŸ”´ #965 `Ser_Mst_TradeMark_Delete` (LIVE, `BizCarSv.Master.cs:1778`) â€” XOĂ Cá»¨NG CĂ“ GUARD THAM CHIáº¾U
        //   THáº¬T, CHÆ¯A CĂ“ =====
        // KhĂ¡c #963/#964 (PartType/ServiceType â€” Delete KHĂ”NG kiá»ƒm tham chiáº¿u): TradeMark cĂ³ guard THáº¬T
        // `CheckTrademarkForDelete` â€” cháº·n xoĂ¡ náº¿u cĂ²n `Ser_MST_Model` (dĂ²ng xe) nĂ o Ä‘ang gĂ¡n TradeMarkCode nĂ y
        // (cĂ¹ng DealerCode). Chá»‰ cĂ³ `toggle` (soft) tá»« trÆ°á»›c, chÆ°a cĂ³ xoĂ¡ cá»©ng tháº­t.
        app.MapDelete("/api/servicetrademarks/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.ServiceTradeMarks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_Mst_TradeMark_NotFound" });
            var inUse = await db.ServiceModels.AnyAsync(x => x.OrgId == t.OrgId && x.TradeMarkCode == row.TradeMarkCode && x.DealerCode == row.DealerCode);
            if (inUse) return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_TradeMark_Delete_UserAnother",
                message = "CĂ²n dĂ²ng xe (Ser_MST_Model) Ä‘ang dĂ¹ng thÆ°Æ¡ng hiá»‡u nĂ y á»Ÿ cĂ¹ng Ä‘áº¡i lĂ½ â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c." });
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
                message = "CĂ²n dĂ²ng xe (Ser_MST_Model) Ä‘ang dĂ¹ng thÆ°Æ¡ng hiá»‡u nĂ y á»Ÿ cĂ¹ng Ä‘áº¡i lĂ½ â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c." });
            db.ServiceTradeMarks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c, dealerCode = d });
        }).RequireAuthorization();


        // ===== đŸ”´ #1519 `Ser_Mst_TradeMark_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:2113`) â€” GET DANH Má»¤C THÆ¯Æ NG HIá»†U =====
        // Nguá»“n `BizCarSv.Master.cs:1515` â€” `select t.* from Ser_Mst_TradeMark t` vá»›i 4 bá»™ lá»c:
        //   `t.TradeMarkCode` (list `|`, `BuildClauseConditionList`) Â· `t.TradeMarkName` **LIKE**
        //   (`BuildClauseConditionSingle`) Â· `t.DealerCode` (list `|`) Â· `t.IsActive` (list `|`).
        // â ï¸ Route `/api/servicetrademarks` (POST) + `/{id}/toggle` + DELETE Ä‘Ă£ cĂ³, nhÆ°ng KHĂ”NG cĂ³ GET nĂ o
        //   theo bá»™ lá»c nguá»“n â‡’ Ä‘Ă¢y lĂ  GAP tháº­t (grep `Ser_Mst_TradeMark_Get` = 0 hit).
        // đŸ“Œ Â§12: entity `ServiceTradeMark` Ä‘Ă£ Ä‘á»§ cá»™t (t.* = cáº£ báº£ng, ká»ƒ cáº£ `Logo` #1508) â€” khĂ´ng thĂªm field má»›i.
        // 3B: hai cĂ¢y nguá»“n (V20 vs V20.2023.Release) â€” thĂ¢n hĂ m `Ser_Mst_TradeMark_Get` md5 KHá»P (1050e6fd).
        app.MapGet("/api/servicetrademarks/get", async (AppDbContext db, ITenantContext t,
            string? tradeMarkCodeList, string? tradeMarkNamePattern, string? dealerCodeList, string? isActiveList) =>
        {
            var qry = db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId);
            // BuildClauseConditionList("and", "t.TradeMarkCode", strTradeMarkCodeList, "|") â€” danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(tradeMarkCodeList))
            {
                var codes = tradeMarkCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => codes.Contains(x.TradeMarkCode));
            }
            // BuildClauseConditionSingle("and", "t.TradeMarkName", "like", â€¦) â€” LIKE, khĂ´ng pháº£i khá»›p chĂ­nh xĂ¡c.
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
                onlyLiveConfirmed1519 = "#1519: Ser_Mst_TradeMark_Get â€” BizCarSv.Master.cs:1515, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:2113",
                echoAllColumnsFromStar = "#1519: nguon SELECT t.* => moi cot Ser_Mst_TradeMark phai co o GET (bai hoc #539)",
                twoTreesMatch = "3B: than ham Ser_Mst_TradeMark_Get md5 KHOP giua V20 va V20.2023.Release (1050e6fd)" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1486 `Ser_MST_ROWarrantyWork` â€” DANH Má»¤C CĂ”NG Báº¢O HĂ€NH HĂƒNG (CRUD 1:1) =====
        // Nguá»“n: `BizCarSv.AssignmentOfWork.cs` â€” `_Get` (:3388, SELECT `smroww.*`), `_Save` (:4036, insert/update),
        // `_Delete` (:5378, xoĂ¡ Cá»¨NG theo `ROWWorkCode`). Ba `[WebMethod]` LIVE á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs`
        // (:36048/:36082/:36238) gá»i tháº³ng báº£n tráº§n â‡’ Ä‘Ă¢y lĂ  báº£n LIVE. Báº£ng á»Ÿ DB CommonCenter (dĂ¹ng chung).
        // `_Get` lá»c theo `ROWWorkCode`/`ROWWorkName`/`Model`/`FlagActive` (bĂ i há»c #540: Ă¡p Ä‘á»§ tham sá»‘).
        app.MapGet("/api/rowwarrantyworks", async (AppDbContext db, ITenantContext t, string? rowWorkCode, string? rowWorkName, string? model, string? flagActive) =>
        {
            var qry = db.ROWarrantyWorks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(rowWorkCode)) qry = qry.Where(x => x.ROWWorkCode == rowWorkCode);
            if (!string.IsNullOrWhiteSpace(rowWorkName)) qry = qry.Where(x => x.ROWWorkName != null && x.ROWWorkName.Contains(rowWorkName!));
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(flagActive)) qry = qry.Where(x => x.FlagActive == flagActive);
            var items = await qry.OrderBy(x => x.ROWWorkCode).Take(500).Select(x => new { x.Id, x.ROWWorkCode, x.ROWWorkName, x.Model,
                x.RateHour, x.Price, x.RatePrice, x.VAT, x.Remark, x.AppTypeCode, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1486 Â§12 â€” echo Ä‘á»§ cá»™t (nguá»“n SELECT smroww.*)
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();
    }
}

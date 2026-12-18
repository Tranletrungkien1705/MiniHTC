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
    internal static void MapLegacyPart11(this WebApplication app)
    {

        app.MapPost("/api/tstparts/dealer-net-price/send-hmc", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var userCode = user.Identity?.Name ?? "system";
            var cache = await db.TstMstPartDnps.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var cacheByCode = cache.ToDictionary(x => x.TSTPartCode, x => x);
            var parts = await db.TstParts.Where(x => x.OrgId == t.OrgId && x.TSTWarrantyPrice != null && x.TSTWarrantyPrice > 0).ToListAsync();
            var eligible = parts.Where(p => !cacheByCode.TryGetValue(p.TSTPartCode, out var c) || c.TSTWarrantyPrice != p.TSTWarrantyPrice).ToList();
            // #982: nguon nem loi "Danh sach Part day trong!" khi khong co PT nao du dieu kien.
            if (eligible.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_DealerNetPrice_SendHMC_TablePartSendEmty" });

            var now = DateTime.Now;
            var maxRptId = await db.RptDealerNetPrices.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.RptID).MaxAsync() ?? 0;
            var rptId = maxRptId + 1;
            var fileName = $"A26AX_DNP_{now:yyyyMMdd}.txt";
            var fileContent = string.Join("\n", eligible.Select(p => $"{p.TSTPartCode}\t{(int)Math.Round((p.TSTWarrantyPrice ?? 0) / 100m, 0)}"));

            db.RptDealerNetPrices.Add(new RptDealerNetPrice
            {
                OrgId = t.OrgId, RptID = rptId, CreatedDateTime = now, CreatedBy = userCode, FilePath = fileName,
                LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var p in eligible)
            {
                cacheByCode.TryGetValue(p.TSTPartCode, out var old);
                db.RptDealerNetPriceDetails.Add(new RptDealerNetPriceDetail
                {
                    OrgId = t.OrgId, RptID = rptId, TSTPartCode = p.TSTPartCode, UpdateDateTime = p.LUDTime,
                    TSTPrice = (int)Math.Round((p.TSTWarrantyPrice ?? 0) / 100m, 0), TSTWarrantyPrice = p.TSTWarrantyPrice,
                    TSTWarrantyPriceOld = old?.TSTWarrantyPrice, EngName = p.EngName, VieName = p.VieName,
                    LogLUDateTime = now, LogLUBy = userCode,
                });
                if (old is not null) { old.TSTWarrantyPrice = p.TSTWarrantyPrice; old.LogLUDateTime = now; old.LogLUBy = userCode; }
                else db.TstMstPartDnps.Add(new TstMstPartDnp { OrgId = t.OrgId, TSTPartCode = p.TSTPartCode, TSTWarrantyPrice = p.TSTWarrantyPrice, LogLUDateTime = now, LogLUBy = userCode });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                rptId, fileName, fileContent, partsCount = eligible.Count,
                sftpNotSimulated = true,
                onlyExistsOnMachine150_982 = "#982: Rpt_DMSSer_DealerNetPrice_SendHMC(X) â€” BizCarSv.Report.Special.Warranty.cs:4700",
                sftpSkippedReason = "Nguon SftpClient.UploadFile(...) len server HMC qua cau hinh FTP trien khai rieng (_str_HOST_FTP_*), khong co trong MiniHTC â€” DB (RptDealerNetPrice/Detail + cache TstMstPartDnp) ghi DU theo nguon, chi KHONG goi SFTP that. fileContent tra ve de caller tu tai neu can gui tay",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #983 Cá»¤M Má»I `Rpt_DMSSer_PartsOrderDetail_{LastGet,PartGet,SendHMC,SendHMC_Auto}` =====
        // `BizCarSv.Report.Special.Warranty.cs:5179-5877` trĂªn mĂ¡y 150. LIVE xĂ¡c nháº­n qua
        // `HTCWSCarSv/WSCarSv.asmx.cs:33961/33990/34020/34099`. Song song #982 (DNP â€” theo dĂµi GIĂ Ä‘á»•i) nhÆ°ng khĂ¡c
        // TIĂU CHĂ chá»n dĂ²ng: Ä‘Æ¡n Ä‘áº·t PT (`Ser_Order_Part`/`Ser_Order_PartDtl`) Ä‘Ă£ DUYá»†T Äá»¦ Sá» LÆ¯á»¢NG
        // (`QtyAppr = QtyOrd`), giao qua NCC (`DeliveryFormCode='2'`), NCC xĂ¡c nháº­n (`SupplierStatus in ('2','4')`),
        // loáº¡i `TST`, vĂ  CHÆ¯A Tá»ªNG gá»­i (khoĂ¡ (OrderPartNo, PartID) trĂªn `Rpt_PartsOrderDetail_Part` â€” theo dĂµi
        // "Ä‘Ă£ gá»­i" chá»© KHĂ”NG theo dĂµi giĂ¡ nhÆ° #982, vĂ¬ Ä‘Æ¡n hĂ ng khĂ´ng Ä‘á»•i giĂ¡ sau khi NCC Ä‘Ă£ duyá»‡t).
        // â ï¸ KHĂ”NG SFTP THáº¬T â€” cĂ¹ng lĂ½ do Ä‘Ă£ ghi á»Ÿ #982 (cáº¥u hĂ¬nh FTP triá»ƒn khai riĂªng, khĂ´ng cĂ³ trong MiniHTC).
        // #988: xoĂ¡ GET `.../eligible` â€” TRĂ™NG `#695` (`GET /api/report/parts-order-detail-to-hmc`, Ä‘Ă£ port TRÆ¯á»C
        // #983, cĂ³ ghi ná»£ rĂµ `miniModelGap`: "Mini chÆ°a mĂ´ hĂ¬nh hoĂ¡ Rpt_PartsOrderDetail_Part nĂªn chÆ°a lá»c Ä‘Æ°á»£c
        // chÆ°a-tá»«ng-gá»­i"). Tráº£ ná»£ THáº¬T táº¡i `#695` báº±ng báº£ng `RptPartsOrderDetailPart` vá»«a thĂªm â€” xem sá»­a bĂªn dÆ°á»›i.
        app.MapGet("/api/orderparts/hmc-report/last-batch", async (AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptPartsOrderDetails.Where(x => x.OrgId == t.OrgId).OrderByDescending(x => x.RptID).FirstOrDefaultAsync();
            if (header is null) return Results.Ok(new { header = (object?)null, lines = Array.Empty<object>() });
            var lines = await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId && x.RptID == header.RptID).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                header = new { header.RptID, header.CreatedDateTime, header.CreatedBy, header.FilePath },
                lines = lines.Select(l => new { l.OrderPartNo, l.PartID }),
                onlyExistsOnMachine150_983 = "#983: Rpt_DMSSer_PartsOrderDetail_LastGet â€” BizCarSv.Report.Special.Warranty.cs:5218 (MAX(RptID))",
            });
        }).RequireAuthorization();


        app.MapPost("/api/orderparts/hmc-report/send-hmc", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var userCode = user.Identity?.Name ?? "system";
            var sentKeys = (await db.RptPartsOrderDetailParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Select(x => (x.OrderPartNo, x.PartID)).ToHashSet();
            var orders = await db.OrderParts.Where(x => x.OrgId == t.OrgId && x.OrderPartType == "TST"
                && x.DeliveryFormCode == "2" && x.SupplierStatus != null && (x.SupplierStatus == "2" || x.SupplierStatus == "4")).ToListAsync();
            var orderIds = orders.Select(x => x.Id).ToList();
            var lines = await db.OrderPartLines.Where(x => x.OrgId == t.OrgId && orderIds.Contains(x.OrderPartId)
                && x.PartID != null && x.QtyAppr == x.OrderQty).ToListAsync();
            var eligiblePairs = new List<(long orderId, string orderSuppierNo, OrderPartLine line)>();
            foreach (var o in orders)
            foreach (var l in lines.Where(x => x.OrderPartId == o.Id))
            {
                var key = (o.OrderSuppierNo ?? "", l.PartID!);
                if (!sentKeys.Contains(key)) eligiblePairs.Add((o.Id, o.OrderSuppierNo ?? "", l));
            }
            // #983: nguon nem loi "Danh sach Part day trong!" khi khong co dong nao du dieu kien.
            if (eligiblePairs.Count == 0) return Results.BadRequest(new { error = "Rpt_DMSSer_PartsOrderDetail_SendHMC_TablePartSendEmty" });

            var now = DateTime.Now;
            var maxRptId = await db.RptPartsOrderDetails.Where(x => x.OrgId == t.OrgId).Select(x => (long?)x.RptID).MaxAsync() ?? 0;
            var rptId = maxRptId + 1;
            var fileName = $"A26AX_POD_{now:yyyyMMdd}.txt";
            var fileContent = string.Join("\n", eligiblePairs.Select(p => $"{p.orderSuppierNo}\t{p.line.PartID}\t{p.line.QtyAppr}"));

            db.RptPartsOrderDetails.Add(new RptPartsOrderDetail
            {
                OrgId = t.OrgId, RptID = rptId, CreatedDateTime = now, CreatedBy = userCode, FilePath = fileName,
                LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var p in eligiblePairs)
                db.RptPartsOrderDetailParts.Add(new RptPartsOrderDetailPart
                {
                    OrgId = t.OrgId, RptID = rptId, OrderPartNo = p.orderSuppierNo, PartID = p.line.PartID!,
                    LogLUDateTime = now, LogLUBy = userCode,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                rptId, fileName, fileContent, partsCount = eligiblePairs.Count,
                sftpNotSimulated = true,
                onlyExistsOnMachine150_983 = "#983: Rpt_DMSSer_PartsOrderDetail_SendHMC(X) â€” BizCarSv.Report.Special.Warranty.cs:5487",
                sftpSkippedReason = "Giong #982: SftpClient.UploadFile(...) khong co trong MiniHTC â€” DB ghi du, chi khong goi SFTP that.",
            });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´đŸ”´ #30076 Cá»¤M Má»I `Rpt_DuBaoDatHang5THTMV{_Get,_Save,_UpdateMulti}` =====
        // ===== đŸ†đŸ”´ #Round148 #541 GAP THáº¬T (0 hit `DuBaoDatHang5THTMV`/`RptDBDH5TCode` trÆ°á»›c fire nĂ y â€” `FlagIsMonth` cĂ³ hit khĂ¡c á»Ÿ
        // `Ord_OrderPlan_HTMV`, khĂ´ng liĂªn quan). Nguá»“n WinForms `FrmRptDatHangHTMV5ThangTiepTheo(Detail).cs`, biz tháº­t
        // `zTemp.Report.cs:14420` (Ä‘á»c), `:14710` (táº¡o), `:15342` (sá»­a káº¿ hoáº¡ch). Xem comment Ä‘áº§y Ä‘á»§ á»Ÿ entity
        // `RptDuBaoDatHang5THTMV`/`RptDuBaoDatHang5THTMVDetail` (Models/Entities.cs) â€” khĂ´ng táº¡o báº£ng riĂªng cho
        // `...DetailForModel` (chá»‰ lĂ  DataTable group-by táº¡i thá»i Ä‘iá»ƒm Ä‘á»c, khĂ´ng cĂ³ INSERT/CREATE TABLE á»Ÿ nguá»“n).
        // `Rpt_DuBaoDatHang5THTMV_SaveX` gá»i WS ngoĂ i `MMS_Rpt_Statistic_MnfPlOrder` Ä‘á»ƒ láº¥y avg bĂ¡n hĂ ng/tá»“n kho â€”
        // khĂ´ng model hoĂ¡ á»Ÿ Mini (khĂ´ng cĂ³ há»‡ thá»‘ng MMS), nĂªn POST create nháº­n trá»±c tiáº¿p cĂ¡c Qty* Ä‘áº§u vĂ o tÆ°Æ¡ng á»©ng.
        app.MapGet("/api/reports/dubaodathang-5t-htmv", async (AppDbContext db, ITenantContext t, string? flagIsMonth) =>
        {
            var q = db.RptDuBaoDatHang5THTMVs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(flagIsMonth)) q = q.Where(x => x.FlagIsMonth == flagIsMonth);
            var items = await q.OrderByDescending(x => x.RptDBDH5TCode).Take(500)
                .Select(x => new { x.RptDBDH5TCode, x.FlagIsMonth, x.CreatedDate, x.CreatedBy, x.UpdatedDate, x.UpdatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #541 GET chi tiáº¿t 1 báº£n ghi â€” port `Rpt_DuBaoDatHang5THTMVGetX` (`:14420-14709`): tráº£ header + Detail (theo
        // Spec/Model) + DetailForModel (group theo ModelCode, SUM cĂ¡c cá»™t rá»“i tĂ­nh láº¡i md_TotalBHTB/md_QtyTBBHMonthN..N4
        // â€” `:14582-14641`). Cáº£ 2 má»©c Ä‘á»u TĂNH Láº I QtyTBBHMonthN../TotalBHTB tá»« TotalStorage/QtyChoose/QtyPlanMonthN..N4
        // táº¡i thá»i Ä‘iá»ƒm Ä‘á»c (nguá»“n khĂ´ng tin cá»™t lÆ°u, xem comment entity Detail) â€” KHĂ”NG Ä‘á»c cá»™t stored tÆ°Æ¡ng á»©ng.
        app.MapGet("/api/reports/dubaodathang-5t-htmv/{rptDBDH5TCode}", async (string rptDBDH5TCode, AppDbContext db, ITenantContext t) =>
        {
            var header = await db.RptDuBaoDatHang5THTMVs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode);
            if (header is null) return Results.NotFound(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_NotFound", rptDBDH5TCode });
            var details = await db.RptDuBaoDatHang5THTMVDetails.Where(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode).AsNoTracking().ToListAsync();

            static decimal TBBH(decimal totalStorage, decimal qtyChoose, decimal qtyPlanMonth)
                => qtyChoose == 0 ? 0 : (totalStorage + qtyPlanMonth) / qtyChoose - 3;

            var detailOut = details.Select(d =>
            {
                var totalStorage = d.TotalStorage ?? 0; var qtyChoose = d.QtyChoose ?? 0;
                return new
                {
                    d.SpecCode, d.ModelCode,
                    d.QtySellCusMonth12, d.QtySellCusMonth6, d.QtySellCusMonth3, d.QtySellCusMonth1,
                    d.QtyChoose, d.QtyStorageDealer, d.QtyBODealer, d.QtyStorageHTV, d.QtyBOHTMV, d.TotalStorage,
                    d.QtyPlanMonthN, d.QtyPlanMonthN1, d.QtyPlanMonthN2, d.QtyPlanMonthN3, d.QtyPlanMonthN4,
                    QtyTBBHMonthN = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN ?? 0),
                    QtyTBBHMonthN1 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN1 ?? 0),
                    QtyTBBHMonthN2 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN2 ?? 0),
                    QtyTBBHMonthN3 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN3 ?? 0),
                    QtyTBBHMonthN4 = TBBH(totalStorage, qtyChoose, d.QtyPlanMonthN4 ?? 0),
                };
            }).ToList();

            var detailForModel = details.GroupBy(x => x.ModelCode).Select(g =>
            {
                var mdQtyChoose = g.Sum(x => x.QtyChoose ?? 0);
                var mdTotalStorage = g.Sum(x => x.TotalStorage ?? 0);
                decimal MdTBBH(decimal qtyPlanMonth) => mdQtyChoose == 0 ? 0 : (mdTotalStorage + qtyPlanMonth) / mdQtyChoose - 3;
                return new
                {
                    ModelCode = g.Key,
                    md_QtySellCusMonth12 = g.Sum(x => x.QtySellCusMonth12 ?? 0), md_QtySellCusMonth6 = g.Sum(x => x.QtySellCusMonth6 ?? 0),
                    md_QtySellCusMonth3 = g.Sum(x => x.QtySellCusMonth3 ?? 0), md_QtySellCusMonth1 = g.Sum(x => x.QtySellCusMonth1 ?? 0),
                    md_QtyChoose = mdQtyChoose,
                    md_QtyStorageDealer = g.Sum(x => x.QtyStorageDealer ?? 0), md_QtyBODealer = g.Sum(x => x.QtyBODealer ?? 0),
                    md_QtyStorageHTV = g.Sum(x => x.QtyStorageHTV ?? 0), md_QtyBOHTMV = g.Sum(x => x.QtyBOHTMV ?? 0),
                    md_TotalStorage = mdTotalStorage,
                    md_QtyPlanMonthN = g.Sum(x => x.QtyPlanMonthN ?? 0), md_QtyPlanMonthN1 = g.Sum(x => x.QtyPlanMonthN1 ?? 0),
                    md_QtyPlanMonthN2 = g.Sum(x => x.QtyPlanMonthN2 ?? 0), md_QtyPlanMonthN3 = g.Sum(x => x.QtyPlanMonthN3 ?? 0),
                    md_QtyPlanMonthN4 = g.Sum(x => x.QtyPlanMonthN4 ?? 0),
                    md_TotalBHTB = mdQtyChoose == 0 ? 0 : mdTotalStorage / mdQtyChoose,
                    md_QtyTBBHMonthN = MdTBBH(g.Sum(x => x.QtyPlanMonthN ?? 0)), md_QtyTBBHMonthN1 = MdTBBH(g.Sum(x => x.QtyPlanMonthN1 ?? 0)),
                    md_QtyTBBHMonthN2 = MdTBBH(g.Sum(x => x.QtyPlanMonthN2 ?? 0)), md_QtyTBBHMonthN3 = MdTBBH(g.Sum(x => x.QtyPlanMonthN3 ?? 0)),
                    md_QtyTBBHMonthN4 = MdTBBH(g.Sum(x => x.QtyPlanMonthN4 ?? 0)),
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new { header.RptDBDH5TCode, header.FlagIsMonth, header.CreatedDate, header.CreatedBy, header.UpdatedDate, header.UpdatedBy, header.LogLUDateTime, header.LogLUBy },
                detail = detailOut, detailForModel,
            });
        }).RequireAuthorization();


        // #541 POST táº¡o má»›i â€” port `Rpt_DuBaoDatHang5THTMV_SaveX` (`:14847-15340`). MĂ£ `RptDBDH5TCode` sinh tá»± Ä‘á»™ng náº¿u
        // khĂ´ng truyá»n (nguá»“n sinh qua `SequenceGetForDMS_New20210626` â€” Mini dĂ¹ng timestamp). Theo Ä‘Ăºng nguá»“n
        // (`:15282/15289-15298`), cĂ¡c dĂ²ng detail luĂ´n khá»Ÿi táº¡o `QtyChoose=0`/`QtyPlanMonthN..N4=0` â€” chá»‰ sá»­a Ä‘Æ°á»£c
        // qua route update-plan bĂªn dÆ°á»›i (`UpdateMulti`).
        app.MapPost("/api/reports/dubaodathang-5t-htmv", async (RptDuBaoDatHang5THTMVCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Details is null || dto.Details.Count == 0)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "Details", message = "Details khĂ´ng Ä‘Æ°á»£c rá»—ng." });
            var userCode = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(dto.RptDBDH5TCode) ? $"DBDH5T{now:yyyyMMddHHmmssfff}" : dto.RptDBDH5TCode!.Trim();
            if (await db.RptDuBaoDatHang5THTMVs.AnyAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == code))
                return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_SaveX_RptDBDH5TCodeExisted", rptDBDH5TCode = code });

            db.RptDuBaoDatHang5THTMVs.Add(new RptDuBaoDatHang5THTMV
            {
                OrgId = t.OrgId, RptDBDH5TCode = code, FlagIsMonth = dto.FlagIsMonth,
                CreatedDate = now, CreatedBy = userCode, LogLUDateTime = now, LogLUBy = userCode,
            });
            foreach (var d in dto.Details)
                db.RptDuBaoDatHang5THTMVDetails.Add(new RptDuBaoDatHang5THTMVDetail
            {
                OrgId = t.OrgId, RptDBDH5TCode = code, SpecCode = d.SpecCode, ModelCode = d.ModelCode,
                QtySellCusMonth12 = d.QtySellCusMonth12, QtySellCusMonth6 = d.QtySellCusMonth6,
                QtySellCusMonth3 = d.QtySellCusMonth3, QtySellCusMonth1 = d.QtySellCusMonth1,
                QtyChoose = 0, QtyStorageDealer = d.QtyStorageDealer, QtyBODealer = d.QtyBODealer,
                QtyStorageHTV = d.QtyStorageHTV, QtyBOHTMV = d.QtyBOHTMV, TotalStorage = d.TotalStorage,
                TotalBHTB = 0, QtyPlanMonthN = 0, QtyPlanMonthN1 = 0, QtyPlanMonthN2 = 0, QtyPlanMonthN3 = 0, QtyPlanMonthN4 = 0,
                QtyTBBHMonthN = 0, QtyTBBHMonthN1 = 0, QtyTBBHMonthN2 = 0, QtyTBBHMonthN3 = 0, QtyTBBHMonthN4 = 0,
                FlagIsMonth = dto.FlagIsMonth, LogLUDateTime = now, LogLUBy = userCode,
            });
            await db.SaveChangesAsync();
            return Results.Ok(new { rptDBDH5TCode = code, detailCount = dto.Details.Count });
        }).RequireAuthorization();


        // #541 POST sá»­a káº¿ hoáº¡ch â€” port `Rpt_DuBaoDatHang5THTMV_UpdateMulti` (`:15342-15671`): khoĂ¡ match
        // `(RptDBDH5TCode, SpecCode)` (`:15620-15621`), guard `QtyChoose`/`QtyPlanMonthN..N4` >= 0 (nguá»“n nĂ©m lá»—i náº¿u
        // Ă¢m, `:15474-15550`), vĂ  cáº­p nháº­t `UpdatedDate`/`UpdatedBy`/`LogLUDateTime`/`LogLUBy` trĂªn header (`:15625-15635`).
        app.MapPost("/api/reports/dubaodathang-5t-htmv/{rptDBDH5TCode}/update-plan", async (string rptDBDH5TCode, List<RptDuBaoDatHang5THTMVPlanDto> lines, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var header = await db.RptDuBaoDatHang5THTMVs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode);
            if (header is null) return Results.NotFound(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_NotFound", rptDBDH5TCode });
            if (lines is null || lines.Count == 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "Lines", message = "Danh sĂ¡ch dĂ²ng khĂ´ng Ä‘Æ°á»£c rá»—ng." });
            foreach (var l in lines)
            {
                if (l.QtyChoose < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyChoose", specCode = l.SpecCode });
                if (l.QtyPlanMonthN < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN", specCode = l.SpecCode });
                if (l.QtyPlanMonthN1 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN1", specCode = l.SpecCode });
                if (l.QtyPlanMonthN2 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN2", specCode = l.SpecCode });
                if (l.QtyPlanMonthN3 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN3", specCode = l.SpecCode });
                if (l.QtyPlanMonthN4 < 0) return Results.BadRequest(new { error = "ErrHTC.Rpt_DuBaoDatHang5THTMV_UpdateMulti_InvalidQtyPlanMonthN4", specCode = l.SpecCode });
            }
            var userCode = user.Identity?.Name ?? "WSHTC";
            var now = DateTime.Now;
            var updated = 0;
            foreach (var l in lines)
            {
                var row = await db.RptDuBaoDatHang5THTMVDetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RptDBDH5TCode == rptDBDH5TCode && x.SpecCode == l.SpecCode);
                if (row is null) continue;
                row.QtyChoose = l.QtyChoose; row.QtyPlanMonthN = l.QtyPlanMonthN; row.QtyPlanMonthN1 = l.QtyPlanMonthN1;
                row.QtyPlanMonthN2 = l.QtyPlanMonthN2; row.QtyPlanMonthN3 = l.QtyPlanMonthN3; row.QtyPlanMonthN4 = l.QtyPlanMonthN4;
                row.LogLUDateTime = now; row.LogLUBy = userCode;
                updated++;
            }
            header.UpdatedDate = now; header.UpdatedBy = userCode; header.LogLUDateTime = now; header.LogLUBy = userCode;
            await db.SaveChangesAsync();
            return Results.Ok(new { rptDBDH5TCode, updatedCount = updated });
        }).RequireAuthorization();


        // ===== đŸ†đŸ”´ #Round147 `TST_Mst_PartGroup_Get`/`TST_Mst_PartType_Get` (LIVE, `BizCarSv.Service.cs:18136/:17862`) =====
        app.MapGet("/api/tstmstpartgroups", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.TstMstPartGroups.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            var items = await qry.OrderBy(x => x.GroupCode).Take(500)
                .Select(x => new { x.Id, x.GroupCode, x.GroupName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstpartgroups/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups", async (TstMstPartGroupDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GroupCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartGroup_Create_InvalidGroupCode", field = "GroupCode", message = "ChÆ°a nháº­p mĂ£ nhĂ³m phá»¥ tĂ¹ng TST." });
            var name = (dto.GroupName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartGroup_Create_InvalidGroupName", field = "GroupName", message = "ChÆ°a nháº­p tĂªn nhĂ³m phá»¥ tĂ¹ng TST." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            if (row is null)
            {
                row = new TstMstPartGroup
                {
                    OrgId = t.OrgId,
                    GroupCode = code,
                    GroupName = name,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.TstMstPartGroups.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.GroupName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.GroupName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstpartgroups/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.GroupCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/tstmstpartgroups/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartGroup_NotFound", code = c });
            db.TstMstPartGroups.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstparttypes", async (AppDbContext db, ITenantContext t, bool? all) =>
        {
            var qry = db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            var items = await qry.OrderBy(x => x.TypeCode).Take(500)
                .Select(x => new { x.Id, x.TypeCode, x.TypeName, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/tstmstparttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes", async (TstMstPartTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TypeCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TypeCode", message = "ChÆ°a nháº­p mĂ£ loáº¡i phá»¥ tĂ¹ng TST." });
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrCarSv.Ser_MST_PartType_Create_InvalidTypeName", field = "TypeName", message = "ChÆ°a nháº­p tĂªn loáº¡i phá»¥ tĂ¹ng TST." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == code);
            if (row is null)
            {
                row = new TstMstPartType
                {
                    OrgId = t.OrgId,
                    TypeCode = code,
                    TypeName = name,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.TstMstPartTypes.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.TypeName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.FlagActive, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/tstmstparttypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/tstmstparttypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.TstMstPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_PartType_NotFound", code = c });
            db.TstMstPartTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== ThÆ° viá»‡n ká»¹ thuáº­t (TechnicalLibrary â€” port 1:1 FrmSer_Technical_Library, TCMotor DMSCarSv) =====
        app.MapGet("/api/technicallibraries", async (AppDbContext db, ITenantContext t, string? model, string? q, bool? all) =>
        {
            var qry = db.TechnicalLibraries.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.IsActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.Model == model);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TechnicalLibraryCode.Contains(q!) || x.ReRepairRemark!.Contains(q!) || x.ReRepairReason!.Contains(q!) || x.PlateNo!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.TechnicalLibraryCode, x.DealerCode, x.PlateNo, x.Model, x.Engine, x.Gear, x.Version, x.ReRepairType,
                x.ReRepairRemark, x.ReRepairFeedback, x.ReRepairReason, x.ReRepairSolution,  x.ExclusionTest, x.Type, x.IsActive, x.CreatedBy, x.CreatedAt
            }).ToListAsync();
            // #1513: nguá»“n `Ser_Technical_Library_GetWH` (BizCarSv.ZTemp.cs:25336) â†’ thĂ¢n tháº­t `Ser_Technical_Library_GetX`
            //   (:25044) SELECT `t.MyIdxSeq, srl.*, md.DealerName` (INNER JOIN Mst_Dealer md ON srl.DealerCode = md.DealerCode)
            //   â‡’ cá»™t ECHO `DealerName` LUĂ”N Ä‘Æ°á»£c tráº£ ra. Port cÅ© bá» sĂ³t (bĂ i há»c #542/#552).
            var dealerCodes = items.Where(x => !string.IsNullOrWhiteSpace(x.DealerCode)).Select(x => x.DealerCode!).Distinct().ToList();
            var dealerMap = (await db.Dealers.Where(x => x.OrgId == t.OrgId && dealerCodes.Contains(x.DealerCode))
                    .Select(x => new { x.DealerCode, x.DealerName }).ToListAsync())
                .GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var itemsEcho = items.Select(x => new {
                x.Id, x.TechnicalLibraryCode, x.DealerCode, x.PlateNo, x.Model, x.Engine, x.Gear, x.Version, x.ReRepairType,
                x.ReRepairRemark, x.ReRepairFeedback, x.ReRepairReason, x.ReRepairSolution, x.ExclusionTest, x.Type, x.IsActive, x.CreatedBy, x.CreatedAt,
                DealerName = dealerMap.TryGetValue(x.DealerCode ?? "", out var dn) ? dn : null }).ToList();
            return Results.Ok(new { count = itemsEcho.Count, items = itemsEcho });
        }).RequireAuthorization();


        app.MapPost("/api/technicallibraries", async (TechnicalLibraryDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Model)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Model." });
            if (string.IsNullOrWhiteSpace(dto.ReRepairRemark)) return Results.BadRequest(new { error = "ChÆ°a nháº­p triá»‡u chá»©ng." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = new TechnicalLibrary {
                OrgId = t.OrgId, TechnicalLibraryCode = "TLIB" + DateTime.Now.ToString("yyMMddHHmmss"),
                DealerCode = dto.DealerCode, PlateNo = dto.PlateNo, Model = dto.Model.Trim(), Engine = dto.Engine, Gear = dto.Gear, ReRepairType = dto.ReRepairType,
                ReRepairRemark = dto.ReRepairRemark, ReRepairReason = dto.ReRepairReason, ReRepairSolution = dto.ReRepairSolution, ReRepairFeedback = dto.ReRepairFeedback, ExclusionTest = dto.ExclusionTest,   // #395
                // #1029 Â§12: ba cá»™t nguá»“n `Ser_Technical_Library_Save` ghi mĂ  port cÅ© thiáº¿u hoĂ n toĂ n.
                Version = dto.Version, Type = dto.Type,
                // #926 Â§12: nguá»“n Ser_Technical_Library_Add ghi IsActive = Flag.Inactive ("0") khi táº¡o má»›i â€” bĂ i viáº¿t
                // chá» DUYá»†T (Ser_Technical_Library_Approve) má»›i hiá»ƒn thá»‹/dĂ¹ng Ä‘Æ°á»£c. Port cÅ© báº­t Active ngay, bá» qua
                // toĂ n bá»™ vĂ²ng duyá»‡t.
                IsActive = "0", CreatedBy = by, CreatedAt = DateTime.Now,
                // #1090: nguon con ghi CreatedDate + LogLUDateTime/LogLUBy (cung actor voi CreatedBy) khi TAO.
                CreatedDate = DateTime.Now, LogLUDateTime = DateTime.Now, LogLUBy = by,
            };
            db.TechnicalLibraries.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.Model, row.CreatedBy, row.IsActive,
                pendingApproval = "cho duyet qua POST /api/technicallibraries/{code}/approve" });
        }).RequireAuthorization();


        // #1029 `Ser_Technical_Library_Update` (LIVE, `BizCarSv.ZTemp.cs:26395`) â€” Tá»ªNG CHÆ¯A Tá»ªNG PORT (chá»‰ cĂ³
        // Add/Approve/Delete). Nguá»“n cáº­p nháº­t ÄĂNG 12 cá»™t (khĂ´ng Ä‘á»¥ng DealerCode/IsActive/CreatedBy/CreatedDate â€”
        // nhá»¯ng cá»™t Ä‘Ă³ thuá»™c nhĂ¡nh táº¡o/duyá»‡t riĂªng): PlateNo/Model/Engine/Gear/Version/ReRepairType/ReRepairRemark/
        // ReRepairFeedback/ReRepairReason/ReRepairSolution/ExclusionTest/Type.
        app.MapPut("/api/technicallibraries/{code}", async (string code, TechnicalLibraryDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TechnicalLibraryCode == libCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_Add_Ser_Technical_LibraryTblNotFound", code = libCode });
            row.PlateNo = dto.PlateNo; row.Model = dto.Model; row.Engine = dto.Engine; row.Gear = dto.Gear;
            row.Version = dto.Version; row.ReRepairType = dto.ReRepairType; row.ReRepairRemark = dto.ReRepairRemark;
            row.ReRepairFeedback = dto.ReRepairFeedback; row.ReRepairReason = dto.ReRepairReason;
            row.ReRepairSolution = dto.ReRepairSolution; row.ExclusionTest = dto.ExclusionTest; row.Type = dto.Type;
            // #1154: Ser_Technical_Library_Update (ZTemp.cs:26395) ghi LogLUDateTime/LogLUBy = strPartnerUserCode
            // (khong dung DealerCode/IsActive/CreatedBy nhu comment tren da xac nhan) â€” port cu bo sot 2 cot nay.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.Model, row.Version, row.Type,
                sourceDoesNotTouchDealerCodeOrIsActive = true });
        }).RequireAuthorization();


        // #926 `Ser_Technical_Library_Approve` (LIVE, `BizCarSv.ZTemp.cs:32420`) â€” guard nguá»“n CHá»ˆ duyá»‡t Ä‘Æ°á»£c bĂ i
        // Ä‘ang Inactive ("0"); tham sá»‘ Remark nguá»“n NHáº¬N nhÆ°ng KHĂ”NG GHI cá»™t nĂ o (dead input, giá»¯ nguyĂªn 1:1).
        app.MapPost("/api/technicallibraries/{code}/approve", async (string code, TechnicalLibraryApproveDto? dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TechnicalLibraryCode == libCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", code = libCode });
            if (row.IsActive != "0")
                return Results.BadRequest(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", detail = "Chá»‰ duyá»‡t Ä‘Æ°á»£c bĂ i Ä‘ang chá» duyá»‡t (Inactive)." });
            row.IsActive = "1";
            // #1155: nguá»“n Ser_Technical_Library_Approve (ZTemp.cs:26228) ghi IsActive/LogLUDateTime/LogLUBy
            // TRONG CĂ™NG má»™t cĂ¢u update â€” port cÅ© bá» sĂ³t 2 cá»™t nháº­t kĂ½.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.TechnicalLibraryCode, row.IsActive,
                remarkNotPersisted = "nguon nhan strRemark nhung khong ghi cot nao â€” giu dung 1:1, khong bia cot moi" });
        }).RequireAuthorization();


        app.MapPost("/api/technicallibraries/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.IsActive = row.IsActive == "1" ? "0" : "1";
            // #1155: chieu bat (0->1) khop dung Ser_Technical_Library_Approve (ghi kem LogLUBy); chieu tat chua
            // co ham nguon rieng â€” ap dung cung quy uoc (khong de trong dau vet) nhu #1153.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.IsActive });
        }).RequireAuthorization();


        // #927 `Ser_Technical_Library_Delete` (LIVE, `BizCarSv.ZTemp.cs:32847`) â€” XOĂ Cá»¨NG, chÆ°a tá»«ng cĂ³ Ä‘Æ°á»ng xoĂ¡.
        // Guard nguá»“n: báº£n ghi pháº£i tá»“n táº¡i Ä‘Ăºng theo (TechnicalLibraryCode, DealerCode) má»›i xoĂ¡ Ä‘Æ°á»£c.
        app.MapDelete("/api/technicallibraries/{code}", async (string code, string dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var libCode = code.Trim().ToUpperInvariant();
            var row = await db.TechnicalLibraries.FirstOrDefaultAsync(x => x.OrgId == t.OrgId
                && x.TechnicalLibraryCode == libCode && x.DealerCode == dealerCode);
            if (row is null) return Results.NotFound(new { error = "Ser_Technical_Library_CheckDB_TechnicalLibraryCodeNotFound", code = libCode, dealerCode });
            db.TechnicalLibraries.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = libCode });
        }).RequireAuthorization();


        // ===== Master nhĂ  cung cáº¥p phá»¥ tĂ¹ng (SerMstSupplier â€” port 1:1 FrmMstSupplierCreate/Search, TCMotor DMSCarSv) =====
        // #380 báº£n CHUáº¨N cá»§a Ser_MST_Supplier (song sinh ServiceSupplier Ä‘Ă£ gá»™p vĂ o). Nguá»“n: MstSupplierService.MstSupplierSearch/GetAll
        //   lá»c theo strDealerCode; ValidateInput (FrmMstSupplierCreate:80-99) báº¯t buá»™c MĂ£ + TĂªn + Äá»‹a chá»‰.
        // #5858 â€” bá»• sung supplierCode/supplierName/address cho Ä‘Ăºng `MstSupplierSearch` (`FrmMstSupplierSearch`,
        // `MstSupplierService.cs:63`): nguá»“n truyá»n BA bá»™ lá»c Äá»˜C Láº¬P (má»—i Ă´ nháº­p RIĂNG, AND vá»›i nhau qua
        // `like %â€¦%`), KHĂC háº³n `q` cÅ© (OR gá»™p code/name trong Má»˜T Ă´). Giá»¯ `q` Ä‘á»ƒ khĂ´ng phĂ¡ caller cÅ©.
        app.MapGet("/api/sersuppliers", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealer, string? dealerCode,
            string? supplierCode, string? supplierName, string? address) =>
        {
            var qry = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SupplierCode.Contains(q!) || x.SupplierName!.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(supplierCode)) qry = qry.Where(x => x.SupplierCode.Contains(supplierCode!));
            if (!string.IsNullOrWhiteSpace(supplierName)) qry = qry.Where(x => x.SupplierName != null && x.SupplierName.Contains(supplierName!));
            if (!string.IsNullOrWhiteSpace(address)) qry = qry.Where(x => x.Address != null && x.Address.Contains(address!));
            var items = await qry.OrderBy(x => x.SupplierCode).Take(500).Select(x => new { x.Id, x.SupplierCode, x.SupplierName, x.Address, x.Phone, x.Fax, x.ContactName, x.ContactPhone, x.DealerCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt, x.SupplierID /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // ===== đŸ”´ #1522 `SerSupplierGetForCode` (LIVE, `BizCarSv.Inventory.Master.cs:934`, WS `HTCWSCarSv/WSCarSv.asmx.cs:13840`) =====
        // Nguá»“n SELECT **CHá»ˆ 4 cá»™t** `sup.SupplierID, sup.SupplierName, sup.SupplierCode, sup.Address`
        //   tá»« `Ser_MST_Supplier sup` vá»›i HAI bá»™ lá»c dáº¡ng DANH SĂCH `|` (`BuildClause`):
        //   `sup.DealerCode` (strDealerCodeConditionList) Â· `sup.IsActive` (strIsActiveConditionList).
        // â ï¸ KHĂC `SerSupplierGet` (route `/api/sersuppliers` á»Ÿ trĂªn): hĂ m nĂ y KHĂ”NG `SELECT *`, KHĂ”NG lá»c `q`/`all`,
        //   vĂ  lá»c DealerCode/IsActive theo DANH SĂCH `|` (khĂ´ng pháº£i má»™t giĂ¡ trá»‹). ÄĂ¢y lĂ  GAP tháº­t (grep tĂªn = 0 hit).
        // 3B: hai cĂ¢y nguá»“n (V20 vs V20.2023.Release) â€” thĂ¢n hĂ m md5 KHá»P (a8fe4869).
        app.MapGet("/api/sersuppliers/getforcode", async (AppDbContext db, ITenantContext t,
            string? dealerCodeList, string? isActiveList) =>
        {
            var qry = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "sup.DealerCode", strDealerCodeConditionList, "@p") â€” danh sĂ¡ch phĂ¢n tĂ¡ch báº±ng '|'.
            if (!string.IsNullOrWhiteSpace(dealerCodeList))
            {
                var dl = dealerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => x.DealerCode != null && dl.Contains(x.DealerCode));
            }
            if (!string.IsNullOrWhiteSpace(isActiveList))
            {
                var act = isActiveList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                qry = qry.Where(x => act.Contains(x.FlagActive));
            }
            // Nguá»“n chá»‰ chiáº¿u 4 cá»™t â€” giá»¯ Ä‘Ăºng, KHĂ”NG echo thĂªm (khĂ¡c SerSupplierGet SELECT *).
            var items = await qry.OrderBy(x => x.SupplierCode)
                .Select(x => new { x.SupplierID, x.SupplierName, x.SupplierCode, x.Address })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1522 = "#1522: SerSupplierGetForCode â€” BizCarSv.Inventory.Master.cs:934, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:13840",
                sourceSelectsFourColumnsOnly = "#1522: nguon CHI chieu SupplierID/SupplierName/SupplierCode/Address (KHONG phai SELECT *) â€” khac SerSupplierGet",
                twoTreesMatch = "3B: than ham SerSupplierGetForCode md5 KHOP giua V20 va V20.2023.Release (a8fe4869)" });
        }).RequireAuthorization();


        // Chi tiáº¿t 1 nhĂ  cung cáº¥p theo mĂ£ NCC
        app.MapGet("/api/sersuppliers/{supplierCode}", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });
            return Results.Ok(new
            {
                row.Id, row.SupplierCode, row.SupplierName, row.Address, row.Phone, row.Fax,
                row.ContactName, row.ContactPhone, row.DealerCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, row.SupplierID
            });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers", async (SerSupplierDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (dto.SupplierCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_CodeEmpty" });
            if (string.IsNullOrWhiteSpace(dto.SupplierName)) return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(dto.Address)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘á»‹a chá»‰.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });
            if (!string.IsNullOrWhiteSpace(dto.Phone) && !dto.Phone!.All(c => char.IsDigit(c) || c is ' ' or '-' or '+' or '(' or ')')) return Results.BadRequest(new { error = "Sá»‘ Ä‘iá»‡n thoáº¡i khĂ´ng há»£p lá»‡." });
            // #911 Â§12: nguá»“n khoĂ¡ trĂ¹ng theo (SupplierCode, DealerCode, IsActive) â€” thiáº¿u DealerCode thĂ¬ hai Ä‘áº¡i lĂ½
            // khĂ´ng thá»ƒ cĂ¹ng dĂ¹ng má»™t mĂ£ NCC (Ä‘iá»u nguá»“n cho phĂ©p).
            // `SerSupplierCreate` (BizCarSv.Inventory.Master.cs:259): checkExistSupplierCode(SupplierCode, DealerCode, IsActive) â‡’ `Ser_Mst_Supplier_Exist`,
            // rá»“i checkSupplierFieldEmpty: Code â†’ Name â†’ Address â†’ DealerCode (`Ser_Mst_Supplier_DealerEmpty`). Sá»­a dá»¯ liá»‡u dĂ¹ng PUT /api/sersuppliers/{supplierCode}.
            // TrÆ°á»›c Ä‘Ă¢y POST lĂ  UPSERT (nuá»‘t guard trĂ¹ng mĂ£) vĂ  nháº­n DealerCode rá»—ng.
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n Ä‘áº¡i lĂ½.", code = "ErrCarSv.Ser_Mst_Supplier_DealerEmpty" });
            var activeNew = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            if (await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code.ToUpper() && x.DealerCode == dto.DealerCode && x.FlagActive == activeNew))
                return Results.BadRequest(new { error = "MĂ£ nhĂ  cung cáº¥p Ä‘Ă£ tá»“n táº¡i.", code = "ErrCarSv.Ser_Mst_Supplier_Exist", supplierCode = code, dealerCode = dto.DealerCode });
            SerMstSupplier? row = null;
            var by1073 = (partnerUserCode ?? "system").Trim(); var now1073 = DateTime.Now;
            // #1073: Create ghi VĂ” ÄIá»€U KIá»†N cáº£ 4 cá»™t nháº­t kĂ½; Update chá»‰ ghi láº¡i LogLU*.
            if (row is null) { row = new SerMstSupplier { OrgId = t.OrgId, SupplierCode = code, DealerCode = dto.DealerCode, CreatedDate = dto.CreatedDate ?? now1073, CreatedBy = dto.CreatedBy ?? by1073, CreatedAt = dto.CreatedAt ?? now1073, UpdatedAt = now1073 }; db.SerMstSuppliers.Add(row); }
            row.SupplierName = dto.SupplierName; row.Address = dto.Address; row.Phone = dto.Phone; row.Fax = dto.Fax; row.UpdatedAt = now1073;
            row.ContactName = dto.ContactName; row.ContactPhone = dto.ContactPhone; row.DealerCode = dto.DealerCode;
            row.LogLUDateTime = now1073; row.LogLUBy = by1073;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.SupplierName, row.DealerCode, row.FlagActive, row.ContactName, row.ContactPhone, row.Address, row.Phone, row.Fax, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #818 PARITY NHĂ€ CUNG Cáº¤P PHá»¤ TĂ™NG â€” `SerSupplier{Create,Update,Delete,Get,GetForCode}` =====
        // Mini port khá»‘i nĂ y **tá»« FORM** (`FrmMstSupplierCreate/Search`) chá»© chÆ°a Ä‘á»‘i chiáº¿u **biz**. NÄƒm hĂ m trong
        // `BizCarSv.Inventory.Master.cs`, **cáº£ nÄƒm LIVE** qua web WS:
        //   `:259 Create` md5 `c17495d0` (183 dĂ²ng, `Raise`=0, `SaveData`=**3**) â€” `WS:14181`
        //   `:451 Update` md5 `2480a044` (170, `Raise`=0, `SaveData`=**3**)      â€” `WS:14227`
        //   `:629 Delete` md5 `1587e0a9` (151, `Raise`=**1**)                     â€” `WS:14266`
        //   `:787 Get`    md5 `e385fb2c` (137)                                    â€” `WS:14301`
        //   `:934 GetForCode` md5 `05332814` (119)                                â€” `WS:14336`
        //   **BÆ¯á»C 3B**: `Inventory.Master.cs` **2104** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 `Update` trĂªn 150 = `2480a044` **KHá»P**.
        //
        // âª **`Raise`=0 KHĂ”NG cĂ³ nghÄ©a lĂ  khĂ´ng guard** (#403, khuĂ´n #747/#760): trĂ­ch trá»n `#region // Check`:
        //   Create â†’ `checkExistSupplierCode(...)` + `checkSupplierFieldEmpty(...)`
        //   Update â†’ `checkExistSupplier(...)` + `checkExistSupplierCodeModify(...)`
        //   Delete â†’ `Ser_Inv_StockIn_Exist_NotDelete_Supplier` (khĂ´ng xoĂ¡ Ä‘Æ°á»£c NCC **Ä‘Ă£ cĂ³ phiáº¿u nháº­p**).
        //
        // đŸ”´đŸ”´đŸ”´ **GAP 1 â€” PHáº M VI Lá»ŒC Cá»¦A GUARD TRĂ™NG MĂƒ Lá»†CH GIá»®A CREATE VĂ€ UPDATE** (Ä‘Ăºng chá»— #404 cáº£nh bĂ¡o)
        //   `checkExistSupplierCode` (dĂ¹ng khi **Táº O**):
        //     `GetTableContents(dbAction, "Ser_MST_Supplier", "top 1 *", "",`
        //     `    "SupplierCode","=",strSupplierCode, "DealerCode","=",strDealerCode, "IsActive","=",**strIsActive**)`
        //   `checkExistSupplierCodeModify` (dĂ¹ng khi **Sá»¬A**):
        //     `â€¦ "SupplierID","<>",strSupplierID, "SupplierCode","=",â€¦, "DealerCode","=",â€¦, "IsActive","=",**"1"**)`
        //   â‡’ Báº£n **Táº O** kiá»ƒm trĂ¹ng **trong cĂ¹ng nhĂ³m `IsActive` cá»§a báº£n ghi sáº¯p táº¡o** (lá»i gá»i truyá»n tháº³ng
        //     `strIsActive`), cĂ²n báº£n **Sá»¬A** kiá»ƒm cá»©ng `"1"`.
        //   â‡’ **Há»‡ quáº£**: táº¡o NCC má»›i vá»›i `IsActive = "0"` thĂ¬ guard **chá»‰ tĂ¬m trong nhĂ³m Ä‘Ă£ vĂ´ hiá»‡u hoĂ¡** â‡’ **trĂ¹ng mĂ£
        //     vá»›i má»™t NCC ÄANG HOáº T Äá»˜NG váº«n táº¡o Ä‘Æ°á»£c**. Chiá»u ngÆ°á»£c láº¡i cÅ©ng váº­y.
        //     â‡’ `Ser_MST_Supplier` cĂ³ thá»ƒ cĂ³ **nhiá»u dĂ²ng cĂ¹ng `SupplierCode` + `DealerCode`**, khĂ¡c nhau `IsActive`.
        //   âª Pháº§n **Ä‘Ăºng** cá»§a báº£n sá»­a: `"SupplierID","<>",strSupplierID` â‡’ **loáº¡i chĂ­nh nĂ³ ra** (cĂ¹ng khuĂ´n Ä‘Ăºng á»Ÿ #807).
        //
        // đŸ”´đŸ”´đŸ”´ **GAP 2 â€” Sá»¬A KHĂ”NG KIá»‚M TRÆ¯á»œNG Báº®T BUá»˜C**
        //   Create gá»i `checkSupplierFieldEmpty(ref alParamsCoupleError, strSupplierCode, strDealerCode,`
        //   `strSupplierName, strAddress, strIsActive)`. **Update KHĂ”NG gá»i hĂ m nĂ y.**
        //   â‡’ **Sá»­a má»™t NCC cĂ³ thá»ƒ xoĂ¡ tráº¯ng tĂªn vĂ  Ä‘á»‹a chá»‰** trong khi **táº¡o má»›i** thĂ¬ báº¯t buá»™c pháº£i nháº­p.
        //   đŸ“Œ ÄĂ¢y Ä‘Ăºng dáº¡ng #404: "cáº·p create/update â€” pháº¡m vi lá»c lá»‡ch nhau lĂ  lá»— há»•ng hay gáº·p nháº¥t", á»Ÿ Ä‘Ă¢y lá»‡ch
        //     **cáº£ hai** chiá»u: má»™t guard **khĂ¡c pháº¡m vi**, má»™t guard **váº¯ng háº³n**.
        //
        // đŸ”´ **GHI BA CSDL**: `_dbMain.SaveData("Ser_MST_Supplier", â€¦)` Â· `_dbWH.SaveData(â€¦)` Â·
        //   `if (bNeedTransaction_Dealer) _dbDealer.SaveData(â€¦)` â‡’ ba láº§n ghi Ä‘á»™c láº­p (khuĂ´n #812; nhĂ¡nh `_dbDealer`
        //   cĂ³ gĂ¡c cá» nĂªn **Ä‘Ăºng** theo #748).
        // đŸ”´ **TĂªn cá»™t nguá»“n lĂ  `IsActive`, Mini Ä‘ang dĂ¹ng `FlagActive`** trĂªn entity `SerMstSupplier` â‡’ khi Ä‘á»‘i chiáº¿u
        //   dá»¯ liá»‡u tháº­t pháº£i nhá»› Ă¡nh xáº¡ nĂ y (nguá»“n cÅ©ng cĂ³ chá»— dĂ¹ng `FlagActive` cho báº£ng khĂ¡c â€” dá»… láº«n).
        // đŸ“Œ Mini: bá»• sung `PUT /api/sersuppliers/{supplierCode}` â€” **Ă¡p Cáº¢ HAI** guard mĂ  nguá»“n thiáº¿u á»Ÿ nhĂ¡nh sá»­a,
        //   vĂ  kiá»ƒm trĂ¹ng mĂ£ **khĂ´ng phĂ¢n biá»‡t `IsActive`**.
        // ===== đŸ”´đŸ”´đŸ”´ #819 PARITY Ká»¸ THUáº¬T VIĂN â€” `SerEngineer*`: Sá»¬A/XOĂ KHĂ”NG CHáº M CSDL Äáº I LĂ =====
        // **TĂ¡m** hĂ m trong `BizCarSv.Service.cs` (+1 á»Ÿ `ZTemp.cs`), **cáº£ tĂ¡m LIVE**. CĂ³ **hai bá»™ song song**:
        //   bá»™ thÆ°á»ng: `:11072 Create` md5 `362087d3` Â· `:11272 Update` `408853bf` Â· `:11453 Delete` `117de396` Â· `:11601 Get`
        //   bá»™ `01`:   `:11773 Create01` `6da03fad` Â· `:11995 Update01` `558df1f5` Â· `:12189 Get01`
        //   thĂªm `SerEngineerGet_New20190625` (`ZTemp.cs:28186`) â€” **2** lá»i gá»i.
        //   **BÆ¯á»C 3B**: `Service.cs` **19588** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 `Update` trĂªn 150 = `408853bf` **KHá»P**.
        //
        // âª **NGÆ¯á»¢C Vá»I #818 â€” ÄĂ‚Y LĂ€ CHá»– NGUá»’N LĂ€M ÄĂNG Cáº¶P CREATE/UPDATE (#404)**
        //   Create   â†’ `CheckEngineerFieldEmpty` + `CheckExistEngineerNo`
        //   Update   â†’ `CheckEngineerFieldEmpty` + `CheckExistEngineer` + `CheckExistEngineerNoModify`
        //   Create01 â†’ `CheckEngineerFieldEmpty` + `CheckExistEngineerNo`
        //   Update01 â†’ `CheckEngineerFieldEmpty` + `CheckExistEngineer` + `CheckExistEngineerNoModify`
        //   â‡’ **Cáº£ bá»‘n** Ä‘á»u kiá»ƒm trÆ°á»ng báº¯t buá»™c; nhĂ¡nh sá»­a cĂ²n **thĂªm** guard tá»“n táº¡i. ÄĂºng Ä‘á»‘i xá»©ng â€”
        //     trĂ¡i háº³n `SerSupplierUpdate` á»Ÿ #818 (bá» háº³n `checkSupplierFieldEmpty`). â‡’ **KhĂ´ng pháº£i cáº£ táº§ng Ä‘á»u lá»‡ch.**
        //
        // đŸ”´đŸ”´đŸ”´ **GAP THáº¬T: `Update` VĂ€ `Delete` Bá» Háº²N NHĂNH CSDL Äáº I LĂ**
        //   Äáº¿m `SaveData` theo handle:
        //     `Create`    â†’ `_dbMain` Â· `_dbWH` Â· **`_dbDealer`**   (3)
        //     `Create01`  â†’ `_dbMain` Â· `_dbWH` Â· **`_dbDealer`**   (3)
        //     `Update01`  â†’ `_dbMain` Â· `_dbWH` Â· **`_dbDealer`**   (3)  â€” cĂ³ Ä‘á»§ `bNeedTransaction_Dealer`,
        //                   `_dbDealer.BeginTransaction()`, `CommitSafety/RollbackSafety(_dbDealer)`
        //     `Update`    â†’ `_dbMain` Â· `_dbWH`                      (**2**) â€” **khĂ´ng cĂ³** `bNeedTransaction_Dealer`,
        //                   **khĂ´ng cĂ³** `_dbDealer.SaveData`; `_dbDealer` chá»‰ xuáº¥t hiá»‡n lĂ m **tham sá»‘ cho guard**
        //     `Delete`    â†’ cĂ¢u `delete from Ser_Engineer where EngineerID = @EngineerID` cháº¡y qua
        //                   `_dbMain.ExecQuery(...)` vĂ  `_dbWH.ExecQuery(...)` â€” **khĂ´ng cĂ³** nhĂ¡nh `_dbDealer`
        //   â‡’ **Sá»­a hoáº·c xoĂ¡ ká»¹ thuáº­t viĂªn qua bá»™ khĂ´ng-`01` thĂ¬ CSDL Ä‘áº¡i lĂ½ KHĂ”NG Ä‘á»•i**: tĂªn KTV á»Ÿ Ä‘áº¡i lĂ½ **Ä‘á»©ng yĂªn**,
        //     vĂ  **KTV Ä‘Ă£ xoĂ¡ váº«n cĂ²n** á»Ÿ Ä‘áº¡i lĂ½ â‡’ váº«n chá»n Ä‘Æ°á»£c khi giao viá»‡c.
        //   đŸ“Œ ÄĂ¢y **khĂ´ng pháº£i** khuĂ´n `bNeedTransaction_Dealer = false` á»Ÿ WS Main (#748) â€” á»Ÿ Ä‘Ă³ cá» **cĂ³ tá»“n táº¡i**
        //     vĂ  dĂ²ng `SaveData` **cĂ³ máº·t**, chá»‰ khĂ´ng cháº¡y. á» `Update`/`Delete` thĂ¬ **dĂ²ng Ä‘Ă³ khĂ´ng Ä‘Æ°á»£c viáº¿t ra**.
        //     Báº±ng chá»©ng nĂ³ lĂ  **thiáº¿u sĂ³t** chá»© khĂ´ng pháº£i chá»§ Ă½: `Create` **cĂ¹ng bá»™** vĂ  `Update01` **Ä‘á»u cĂ³**.
        //
        // đŸ”´đŸ”´ **`Delete` XOĂ Cá»¨NG VĂ€ KHĂ”NG KIá»‚M RĂ€NG BUá»˜C**: guard duy nháº¥t lĂ  `CheckExistEngineer` (tá»“n táº¡i).
        //   So vá»›i `SerSupplierDelete` (#818) **cĂ³** `Ser_Inv_StockIn_Exist_NotDelete_Supplier` (khĂ´ng xoĂ¡ NCC Ä‘Ă£ cĂ³
        //   phiáº¿u nháº­p) â‡’ **hai mĂ n master, hai má»©c báº£o vá»‡ khĂ¡c nhau**: KTV **Ä‘ang gáº¯n lá»‡nh sá»­a chá»¯a / phiáº¿u giao viá»‡c**
        //   váº«n xoĂ¡ Ä‘Æ°á»£c, Ä‘á»ƒ láº¡i khoĂ¡ má»“ cĂ´i.
        // âª CĂ¢u `delete` cháº¡y báº±ng **`ExecQuery`** chá»© khĂ´ng pháº£i `ExecNonQuery` â€” Ä‘Ăºng bĂ i há»c #742
        //   (`ExecQuery` **khĂ´ng** read-only, nĂ³ chá»‰ nghÄ©a lĂ  "cháº¡y SQL, tráº£ DataSet").
        // đŸ“Œ Mini: `PUT /api/engineers/{engineerNo}` â€” cáº­p nháº­t **Ä‘á»§ cáº£ ba pháº¡m vi** nhÆ° bá»™ `01`, vĂ  **cháº·n xoĂ¡** khi
        //   KTV cĂ²n Ä‘Æ°á»£c tham chiáº¿u (Ä‘iá»u nguá»“n khĂ´ng lĂ m).
        // ===== âªđŸ”´ #820 QUĂ‰T KHUĂ”N "HĂ€M GHI Bá» NHĂNH `_dbDealer`" (#819) â€” CHá»ˆ CĂ’N **Má»˜T** CA LIVE =====
        // #819 tĂ¬m ra `SerEngineerUpdate`/`Delete` bá» háº³n nhĂ¡nh CSDL Ä‘áº¡i lĂ½. TrÆ°á»›c khi coi Ä‘Ă³ lĂ  **khuĂ´n**, Ä‘o cho háº¿t
        // trĂªn `TERP.BizCarSv/*.cs`.
        //
        // **BÆ°á»›c 1 â€” tá»• há»£p handle cá»§a má»i hĂ m cĂ³ `SaveData`** (`M` = `_dbMain`, `W` = `_dbWH`, `D` = `_dbDealer`):
        //   **367** hĂ m â€” `MWD` **203** Â· `MW-` **91** Â· `M--` **67** Â· `M-D` 2 Â· `-W-` 2 Â· `-WD` 1 Â· `--D` 1.
        //   â ï¸ `MW-` **tá»± nĂ³ khĂ´ng pháº£i lá»—i**: ráº¥t nhiá»u báº£ng chá»‰ sá»‘ng á»Ÿ Main+WH. Cáº§n tiĂªu chĂ­ cháº·t hÆ¡n.
        //
        // **BÆ°á»›c 2 â€” so theo Báº¢NG**: báº£ng nĂ o cĂ³ **cáº£** hĂ m ghi `_dbDealer` **láº«n** hĂ m khĂ´ng ghi? Ra má»™t loáº¡t
        //   (`Ser_RO` 23/20 Â· `Ser_Customer` 27/4 Â· `Ser_Car` 22/3 Â· `Ser_ROWarrantyReport` 15/4 Â· `Ser_Engineer` **3/1** â€¦).
        //   Ba báº£ng cĂ³ tá»‰ lá»‡ lá»‡ch rĂµ nháº¥t (`Ser_Car`, `Ser_Customer`, `Ser_Engineer`) cho **tĂ¡m** hĂ m "thiáº¿u `D`":
        //     `ProcessSaveCar01` Â· `ProcessUpdateCar` Â· `HTCMobileTVO_Ser_App_Create` Â· `SerCustomerCarSalesCreate` Â·
        //     `Ser_Customer_Update01` Â· `CarSv_Ser_CustomerCar_Create` Â· `SerEngineerUpdate`.
        //
        // **BÆ°á»›c 3 â€” lá»c LIVE/CHáº¾T (bÆ°á»›c quyáº¿t Ä‘á»‹nh)**: Ä‘áº¿m lá»i gá»i tá»« **cáº£ ba** Ä‘Æ°á»ng vĂ o:
        //     `SerEngineerUpdate`            â†’ **WS gá»i 1** â‡’ **LIVE**
        //     `HTCMobileTVO_Ser_App_Create`  â†’ WS gá»i 0, ná»™i bá»™ 1 (**chá»‰ khai bĂ¡o**) â‡’ **CHáº¾T**
        //       (cáº£ hai WS gá»i `â€¦_Create_**New20210423**`, khĂ´ng gá»i báº£n tráº§n)
        //     `SerCustomerCarSalesCreate` Â· `Ser_Customer_Update01` Â· `CarSv_Ser_CustomerCar_Create` â†’ **CHáº¾T** (y há»‡t)
        //     `ProcessSaveCar01` â†’ chá»‰ Ä‘Æ°á»£c gá»i tá»« `SerCustomerCarSalesCreate` (**cháº¿t**) â‡’ **náº±m trong nhĂ¡nh cháº¿t**
        //     `ProcessUpdateCar` â†’ chá»‰ Ä‘Æ°á»£c gá»i tá»« `Ser_Customer_Update01` (**cháº¿t**) â‡’ **náº±m trong nhĂ¡nh cháº¿t**
        //
        // âª **Káº¾T LUáº¬N: khuĂ´n nĂ y chá»‰ cĂ²n ÄĂNG Má»˜T ca LIVE â€” `SerEngineerUpdate`** (cá»™ng `SerEngineerDelete`, mĂ  phĂ©p
        //   quĂ©t **khĂ´ng** báº¯t Ä‘Æ°á»£c vĂ¬ nĂ³ xoĂ¡ báº±ng `ExecQuery` chá»© khĂ´ng `SaveData`). â‡’ #819 lĂ  **cĂ¡ biá»‡t**, khĂ´ng pháº£i
        //   bá»‡nh cá»§a táº§ng â‡’ **cĂ ng Ä‘Ă¡ng vĂ¡ dá»©t Ä‘iá»ƒm**, vĂ  **khĂ´ng** Ä‘Æ°á»£c suy rá»™ng.
        // đŸ“Œ **Danh sĂ¡ch tá»± kiá»ƒm chá»©ng**: phĂ©p quĂ©t Ä‘á»™c láº­p tĂ¬m ra Ä‘Ăºng `Ser_Engineer` 3-cĂ³/1-khĂ´ng vĂ  Ä‘Ăºng tĂªn
        //   `SerEngineerUpdate` â€” ca Ä‘Ă£ biáº¿t tá»« #819.
        // đŸ“Œ **BĂ i há»c Ä‘o lÆ°á»ng**: "thiáº¿u nhĂ¡nh ghi" **pháº£i lá»c LIVE/CHáº¾T trÆ°á»›c khi bĂ¡o**. Náº¿u dá»«ng á»Ÿ bÆ°á»›c 2 thĂ¬ Ä‘Ă£ bĂ¡o
        //   **8 lá»—i** trong khi tháº­t sá»± chá»‰ cĂ³ **1** â€” báº£y cĂ¡i kia náº±m trong khá»‘i hĂ m cháº¿t Ä‘Ă£ Ä‘o á»Ÿ #795/#800.
        // ===== đŸ”´đŸ”´đŸ”´ #821 MĂ€N Má»I: XOĂ Tá»†P ÄĂNH KĂˆM Äá»¢T Gá»¬I MAIL â€” `Ser_Email_Attachment_Delete` =====
        // `BizCarSv.SendMail.cs:5137-5249` md5 `48642cf5` (105 dĂ²ng, `Raise`=**0**, `SaveData`=1). LIVE qua web WS.
        // **BÆ¯á»C 3B**: md5 chuáº©n hoĂ¡ trĂªn mĂ¡y 150 = `48642cf5` **KHá»P** (file 5631 dĂ²ng cáº£ hai mĂ¡y, Ä‘Ă£ Ä‘o á»Ÿ #813).
        // Chá»n tá»« **44 site `Rows[0]` tráº§n trá»¥i** cá»§a #814 â€” `SendMail.cs` Ä‘á»©ng Ä‘áº§u vá»›i **10** site; lá»c LIVE:
        //   **8/9** site trong file nĂ y thuá»™c hĂ m **Ä‘ang LIVE** (`Email_SendEmail_Update` Â· `EmailSendEmailUpdateStatus` Â·
        //   `Email_ConfigSendAuto_Update` Â· `Email_ConfigSendAuto_Cancel` Â· `Email_Config_Update` Â· `Email_TempEmail_Cancel` Â·
        //   `Email_SendEmailAutoTemp_Update` Â· `Ser_Email_Attachment_Delete`), chá»‰ `ProcessSaveSendEmail` lĂ  helper ná»™i bá»™.
        //   â‡’ **KhĂ¡c háº³n #820**: á»• nĂ y **khĂ´ng** náº±m trong nhĂ¡nh cháº¿t.
        //
        // đŸ”´đŸ”´đŸ”´ **BA Lá»–I CHá»’NG NHAU TRONG ÄĂNG BA DĂ’NG** â€” nguyĂªn vÄƒn:
        //     `DataTable dt_Email_BatchSendEmail = TDALUtils.DBUtils.GetTableContents(`
        //     `    _dbMain, "Email_BatchSendEmail", **"Attachment"**, "", "BatchId", "=", strBatchSendEmailId);`
        //     `dt_Email_BatchSendEmail.**Rows[0]**["Attachment"] = DBNull.Value; alEffectiveColumn.Add(**"AppStatus"**);`
        //     `_dbMain.SaveData("Email_BatchSendEmail", dt_Email_BatchSendEmail, alEffectiveColumn.ToArray());`
        //   â‘  **`strColumnList = "Attachment"`** â‡’ `DataTable` tráº£ vá» **chá»‰ má»™t cá»™t**, **khĂ´ng cĂ³ khoĂ¡ `BatchId`**
        //      â‡’ `SaveData` khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ Ä‘á»‹nh danh dĂ²ng cáº§n cáº­p nháº­t.
        //   â‘¡ **`alEffectiveColumn.Add("AppStatus")`** trong khi cá»™t vá»«a gĂ¡n lĂ  **`Attachment`** â‡’ danh sĂ¡ch cá»™t Ä‘Æ°á»£c ghi
        //      trá» vĂ o **má»™t cá»™t KHĂC**, vĂ  cá»™t Ä‘Ă³ **tháº­m chĂ­ khĂ´ng cĂ³** trong `DataTable` (vĂ¬ â‘  chá»‰ láº¥y `Attachment`).
        //   â‘¢ **`Rows[0]` khĂ´ng guard** â‡’ `BatchId` khĂ´ng tá»“n táº¡i â‡’ **`IndexOutOfRangeException` thĂ´**.
        //   â‡’ **HĂ m "xoĂ¡ tá»‡p Ä‘Ă­nh kĂ¨m" gáº§n nhÆ° cháº¯c cháº¯n khĂ´ng xoĂ¡ Ä‘Æ°á»£c gĂ¬**: hoáº·c nĂ©m lá»—i á»Ÿ â‘¡/â‘¢, hoáº·c `SaveData`
        //     khĂ´ng tĂ¬m tháº¥y cá»™t/khoĂ¡ nĂªn **im láº·ng khĂ´ng lĂ m gĂ¬**. Trong cáº£ hai trÆ°á»ng há»£p, **tá»‡p Ä‘Ă­nh kĂ¨m váº«n cĂ²n**.
        //
        // đŸ“Œ **CĂ™NG Há»Œ #813 NHÆ¯NG Náº¶NG HÆ N**: á»Ÿ #813 (`Email_TempEmail_Update`) cá»™t `IsActive` Ä‘Æ°á»£c gĂ¡n mĂ  **quĂªn** Ä‘Æ°a
        //   vĂ o `alEffectiveColumn`; á»Ÿ Ä‘Ă¢y thĂ¬ **cĂ³** Ä‘Æ°a vĂ o â€” nhÆ°ng **Ä‘Æ°a nháº§m tĂªn cá»™t**. â‡’ ÄĂ¢y lĂ  **láº§n thá»© hai**
        //   trong **cĂ¹ng má»™t file** `SendMail.cs` mĂ  danh sĂ¡ch `alEffectiveColumn` lá»‡ch khá»i cá»™t thá»±c sá»± Ä‘Æ°á»£c gĂ¡n.
        //   â‡’ Dáº¡ng lá»—i nĂ y **Â§12 khĂ´ng báº¯t Ä‘Æ°á»£c**: cá»™t cĂ³ trong báº£ng, cĂ³ trong entity, cĂ³ trong DTO â€” chá»‰ **danh sĂ¡ch
        //     cá»™t Ä‘Æ°á»£c ghi** lĂ  sai.
        // đŸ”´ HĂ m chá»‰ ghi `_dbMain` (`M--`), khĂ´ng cĂ³ `_dbWH`/`_dbDealer` â€” náº±m trong nhĂ³m **67** hĂ m `M--` Ä‘Ă£ Ä‘áº¿m á»Ÿ #820.
        //   âª á» Ä‘Ă¢y **khĂ´ng káº¿t luáº­n** lĂ  thiáº¿u: `Email_BatchSendEmail` lĂ  báº£ng cáº¥u hĂ¬nh gá»­i mail, cĂ³ thá»ƒ chá»‰ sá»‘ng á»Ÿ Main.
        // đŸ“Œ Mini: `DELETE /api/emailbatches/{batchNo}/attachment` â€” xoĂ¡ **Ä‘Ăºng cá»™t Ä‘Ă£ gĂ¡n**, tra cá»©u **cĂ³ khoĂ¡**,
        //   vĂ  guard káº¿t quáº£ trÆ°á»›c khi ghi.
        // ===== đŸ”´đŸ”´đŸ”´ #822 QUĂ‰T KHUĂ”N "Cá»˜T ÄÆ¯á»¢C GĂN NHÆ¯NG KHĂ”NG Náº°M TRONG DANH SĂCH GHI" (#813, #821) =====
        // Hai lÆ°á»£t Ä‘Ă£ gáº·p cĂ¹ng khuĂ´n trong **cĂ¹ng file** `SendMail.cs` â‡’ Ä‘o cho háº¿t `TERP.BizCarSv/*.cs`.
        // **PhÆ°Æ¡ng phĂ¡p**: vá»›i má»—i hĂ m, dá»±ng hai táº­p â€” táº­p cá»™t Ä‘Æ°á»£c gĂ¡n (`Rows[0]["X"] = â€¦`) vĂ  táº­p cá»™t trong
        // `alEffectiveColumn.Add("Y")` / `alColumnEffective.Add("Y")` â€” rá»“i so hai táº­p.
        //   Â· **82** hĂ m cĂ³ lá»‡ch; bá» nhĂ³m `assigned=0` (hĂ m gĂ¡n cá»™t báº±ng cĂ¡ch khĂ¡c, heuristic khĂ´ng tháº¥y) â‡’ **50** hĂ m
        //     cĂ³ **cá»™t Ä‘Æ°á»£c gĂ¡n mĂ  KHĂ”NG náº±m trong danh sĂ¡ch ghi**.
        //
        // â ï¸ **50 KHĂ”NG PHáº¢I 50 Lá»–I** â€” ba táº§ng lá»c tay Ä‘Ă£ loáº¡i gáº§n háº¿t:
        //   â‘  **Cá»™t chá»‰ gĂ¡n khi Táº O Má»I** (`CreatedBy`, `CreatedDate`, `<Báº£ng>ID` lĂ  khoĂ¡) â€” cĂ¡c hĂ m `*_Import`,
        //      `*_Create`, `Ser_Customer_Update`â€¦ â‡’ `SaveData` báº£n insert **khĂ´ng cáº§n** danh sĂ¡ch cá»™t â‡’ **khĂ´ng pháº£i lá»—i**.
        //   â‘¡ **Cá»™t Ä‘Æ°á»£c ghi bá»Ÿi Má»˜T HĂ€M KHĂC gá»i kĂ¨m**. Ca Ä‘iá»ƒn hĂ¬nh: `UpdateStockOut` gĂ¡n `Status` mĂ  khĂ´ng `Add`,
        //      nhÆ°ng **7/8** caller cá»§a nĂ³ **Ä‘á»u gá»i kĂ¨m** `UpdateStockOutStatus` â€” vĂ  hĂ m Ä‘Ă³ **CĂ“** `Add("Status")`.
        //      â‡’ Náº¿u dá»«ng á»Ÿ phĂ©p quĂ©t thĂ¬ Ä‘Ă£ bĂ¡o oan cáº£ 8 nhĂ¡nh.
        //   â‘¢ **NhĂ¡nh CHáº¾T**: `UpdateStockOut_New20240115` chá»‰ Ä‘Æ°á»£c gá»i tá»« `SerStockOutUpdate_New20240115` â€” WS gá»i **0**.
        //
        // âœ… **CĂ’N Láº I HAI CA LIVE THáº¬T** (cá»™ng hai ca Ä‘Ă£ biáº¿t á»Ÿ #813 vĂ  #821 â‡’ **bá»‘n**):
        //
        // đŸ”´đŸ”´đŸ”´ **CA 1 â€” `SerStockInStatusUpdateToFinishedAdjustment` (`Inventory.StockIn.cs:6857-7092` md5 `2a39949a`)**
        //   LIVE qua `WS:15108`. NguyĂªn vÄƒn:
        //     `dt_Inv_StockIn**Old**.Rows[0]["Status"] = TConst.Ser_Inv_StockIn.Adjustment;`   â† **khĂ´ng** `.Add("Status")`
        //     `â€¦Rows[0]["AdjustmentBy"] = â€¦; alColumnEffective.Add("AdjustmentBy");`           â† bá»‘n dĂ²ng dÆ°á»›i **Ä‘á»u cĂ³**
        //     `â€¦["AdjustmentDate"] â€¦ ["AdjustmentNote"] â€¦ ["OldStockInID"] â€¦`
        //     `_dbMain.SaveData("Ser_Inv_StockIn", dt_Inv_StockInOld, alColumnEffective.ToArray());`
        //   VĂ  hĂ m `UpdateStockInStatus` gá»i á»Ÿ dÆ°á»›i **KHĂ”NG cá»©u** Ä‘Æ°á»£c: nĂ³ nháº­n `str**StockInNo**` (phiáº¿u **Má»I**) vá»›i
        //   `TConst.Ser_Inv_StockIn.**Finished**`, chá»© khĂ´ng pháº£i phiáº¿u cÅ©.
        //   â‡’ **Phiáº¿u nháº­p CÅ¨ khĂ´ng bao giá» Ä‘Æ°á»£c Ä‘Ă¡nh dáº¥u `Adjustment` ("4")** â‡’ nĂ³ **váº«n á»Ÿ `Finished` ("3")**
        //     â‡’ â‘  cĂ³ thá»ƒ bá»‹ Ä‘iá»u chá»‰nh **láº¡i nhiá»u láº§n**; â‘¡ má»i bĂ¡o cĂ¡o lá»c `Status = '3'` sáº½ tĂ­nh **cáº£ phiáº¿u cÅ© láº«n
        //     phiáº¿u má»›i** â‡’ **nhĂ¢n Ä‘Ă´i sá»‘ liá»‡u nháº­p kho**.
        //
        // đŸ”´đŸ”´đŸ”´ **CA 2 â€” `UpdateStockOut` qua Ä‘Æ°á»ng `SerStockOutUpdate`** (`Inventory.StockOut.cs:2183-2364`)
        //   `dt_Inv_StockOut.Rows[0]["Status"] = strStatus;` â€” **khĂ´ng** `Add("Status")`; rá»“i
        //   `_dbMain.SaveData(â€¦, alColumnEffective.ToArray())` + `_dbWH.SaveData(â€¦)`.
        //   Trong **8** caller, **duy nháº¥t `SerStockOutUpdate`** (LIVE, WS gá»i 1) **khĂ´ng** gá»i kĂ¨m `UpdateStockOutStatus`
        //   â€” mĂ  nĂ³ **cĂ³** truyá»n `strStatus` xuá»‘ng. â‡’ **Sá»­a phiáº¿u xuáº¥t kho thĂ¬ tráº¡ng thĂ¡i ngÆ°á»i dĂ¹ng chá»n KHĂ”NG Ä‘Æ°á»£c lÆ°u.**
        //
        // âª **HĂ€M LĂ€M ÄĂNG (Ä‘á»‘i chá»©ng báº¯t buá»™c)**: `UpdateStockOutStatus` â€” cĂ¹ng file â€” viáº¿t
        //   `dt_Inv_StockOut.Rows[0]["Status"] = strStatus; alColumnEffective.Add("Status");` â‡’ chá»©ng minh hai ca trĂªn
        //   lĂ  **thiáº¿u sĂ³t**, khĂ´ng pháº£i quy Æ°á»›c nhĂ .
        // đŸ“Œ **BĂ i há»c Ä‘o lÆ°á»ng**: khuĂ´n nĂ y cáº§n **ba** táº§ng lá»c (cá»™t-táº¡o-má»›i Â· helper-ghi-kĂ¨m Â· nhĂ¡nh-cháº¿t). Dá»«ng á»Ÿ
        //   phĂ©p quĂ©t thĂ´ sáº½ bĂ¡o **50**; lá»c Ä‘á»§ cĂ²n **2**.
        // ===== đŸ”´đŸ”´đŸ”´ #823 MĂ€N Má»I: VĂ HAI CA LIVE Cá»¦A #822 â€” Sá»¬A PHIáº¾U XUáº¤T & ÄIá»€U CHá»ˆNH PHIáº¾U NHáº¬P =====
        // #822 quĂ©t ra **hai** ca LIVE cá»§a khuĂ´n "cá»™t Ä‘Æ°á»£c gĂ¡n nhÆ°ng khĂ´ng náº±m trong danh sĂ¡ch ghi"; Mini **chÆ°a cĂ³**
        // endpoint cho cáº£ hai (grep: `SerStockOutUpdate` chá»‰ xuáº¥t hiá»‡n trong chĂº thĂ­ch #822). VĂ²ng nĂ y **port + vĂ¡**.
        //
        // đŸ”´ **CA 1 â€” Ä‘iá»u chá»‰nh phiáº¿u nháº­p** (`SerStockInStatusUpdateToFinishedAdjustment`, `WS:15108`):
        //   nguá»“n gĂ¡n `Status = Adjustment ("4")` cho phiáº¿u **CÅ¨** nhÆ°ng **khĂ´ng** Ä‘Æ°a `"Status"` vĂ o `alColumnEffective`
        //   â‡’ phiáº¿u cÅ© **váº«n á»Ÿ `Finished` ("3")**. Mini Ä‘Ă¡nh dáº¥u **tháº­t**, vĂ  tráº£ vá» **cáº£ hai** phiáº¿u Ä‘á»ƒ Ä‘á»‘i chiáº¿u.
        //   Háº±ng (`Const.Main.cs:203-210`): `Pending="1"` Â· `Executing="2"` Â· `Finished="3"` Â· **`Adjustment="4"`** Â·
        //   `Reject="5"` (chĂº thĂ­ch `// Káº¿t thĂºc` â€” **sai**, Ä‘Ă£ ghi á»Ÿ #817).
        //
        // đŸ”´ **CA 2 â€” sá»­a phiáº¿u xuáº¥t** (`SerStockOutUpdate` â†’ `UpdateStockOut`): nguá»“n gĂ¡n `Status = strStatus` nhÆ°ng
        //   **khĂ´ng** `Add("Status")`, vĂ  Ä‘Ă¢y lĂ  caller **duy nháº¥t** khĂ´ng gá»i kĂ¨m `UpdateStockOutStatus`
        //   â‡’ **tráº¡ng thĂ¡i ngÆ°á»i dĂ¹ng chá»n khĂ´ng Ä‘Æ°á»£c lÆ°u**. Mini lÆ°u **Ä‘Ăºng** cá»™t Ä‘Ă³.
        //   â ï¸ NhÆ°ng **giá»¯ mĂ¡y tráº¡ng thĂ¡i cá»§a #816**: chá»‰ cho `1â†’2`, `2â†’3`, `2â†’1` (revert). Nguá»“n á»Ÿ nhĂ¡nh nĂ y
        //     **khĂ´ng** Ä‘i qua `UpdateStockOutStatus` nĂªn **cÅ©ng khĂ´ng cĂ³ guard nĂ o** â€” Mini **thĂªm** guard vĂ  nĂ³i rĂµ.
        // ===== đŸ”´đŸ”´đŸ”´ #824 MĂ€N Má»I: Sá»¬A / XOĂ HĂƒNG Báº¢O HIá»‚M â€” `SerInsurance{Get,Create,Update,Delete}` =====
        // Bá»‘n hĂ m trong `BizCarSv.Service.cs`, **cáº£ bá»‘n LIVE** qua web WS (Mini má»›i cĂ³ `GET`/`POST /api/insurances`
        // port **tá»« FORM**, chÆ°a cĂ³ sá»­a/xoĂ¡ vĂ  chÆ°a Ä‘á»‘i chiáº¿u biz):
        //   `:8180 Get`    md5 `80a591a8` (181 dĂ²ng, `Raise`=0, `SaveData`=0)
        //   `:8371 Update` md5 `22ff2fe7` (151, `SaveData`=**3**) â†’ guard `this.checkExistSerIns(...)`
        //   `:8532 Create` md5 `cdaa23dc` (155, `SaveData`=**3**) â†’ guard `this.checkCreateExistSerIns(...)`
        //   `:8699 Delete` md5 `30a4282d` (134, `SaveData`=0)     â†’ **KHĂ”NG guard nĂ o**
        //   **BÆ¯á»C 3B**: md5 `Delete` trĂªn mĂ¡y 150 = `30a4282d` **KHá»P** (`Service.cs` 19588 dĂ²ng cáº£ hai mĂ¡y, Ä‘o á»Ÿ #819).
        //
        // âª **Äá»I CHá»¨NG Vá»I #818 â€” á» ÄĂ‚Y PHáº M VI Lá»ŒC NHáº¤T QUĂN**: cáº£ hai guard Ä‘á»u tra
        //     `GetTableContents(dbAction, "Ser_Insurance", "top 1 *", "", "InsNo","=",â€¦, "DealerCode","=",â€¦, "IsActive","=",**"1"**)`
        //   â€” **cĂ¹ng** `IsActive = "1"` cá»©ng; chá»‰ khĂ¡c **chiá»u kiá»ƒm**: `checkCreateExistSerIns` nĂ©m `Ser_Insurance_**Exist**`
        //   khi **tĂ¬m tháº¥y**, `checkExistSerIns` nĂ©m `Ser_Insurance_**NotExist**` khi **khĂ´ng** tĂ¬m tháº¥y.
        //   â‡’ ÄĂºng khuĂ´n cáº·p create/update (#404). **KhĂ´ng** láº·p láº¡i lá»—i lá»‡ch pháº¡m vi cá»§a `SerSupplier*` (#818).
        //
        // đŸ”´đŸ”´đŸ”´ **`SerInsuranceDelete` KHĂ”NG CĂ“ GUARD NĂ€O â€” VĂ€ NĂ“ XOĂ CASCADE THá»¦ CĂ”NG**
        //   Ăp **#403**, trĂ­ch **trá»n** danh sĂ¡ch region cá»§a hĂ m: `#region // temp` Â· `#region // Init:` Â·
        //   `#region // Save data` â€” **khĂ´ng cĂ³** `#region Check`; `CMyException.Raise` = 0, `this.Check*` = 0,
        //   `my*_Check*` = 0. â‡’ **KhĂ´ng guard tháº­t.**
        //   ThĂ¢n hĂ m lĂ  **hai cĂ¢u `delete` liá»n nhau** (nguyĂªn vÄƒn):
        //     `delete from **Ser_InsuranceCustomer** where (1=1) and InsNo = @InsNo and DealerCode=@DealerCode ;`
        //     `delete from **Ser_Insurance**         where (1=1) and InsNo = @InsNo and DealerCode=@DealerCode ;`
        //   cháº¡y trĂªn **BA** CSDL: `_dbMain.ExecQuery(...)` Â· `_dbWH.ExecQuery(...)` Â· `_dbDealer.ExecQuery(...)`.
        //   â‡’ â‘  **XoĂ¡ má»™t hĂ£ng báº£o hiá»ƒm lĂ  xoĂ¡ luĂ´n TOĂ€N Bá»˜ danh sĂ¡ch khĂ¡ch hĂ ng Ä‘Ă£ mua** cá»§a hĂ£ng Ä‘Ă³ â€”
        //      khĂ´ng Ä‘áº¿m, khĂ´ng cáº£nh bĂ¡o, khĂ´ng há»i láº¡i.
        //   â‡’ â‘¡ **KhĂ´ng kiá»ƒm tá»“n táº¡i** (trong khi `Update` **cĂ³** `checkExistSerIns`) â‡’ xoĂ¡ mĂ£ khĂ´ng cĂ³ tháº­t thĂ¬
        //      **im láº·ng thĂ nh cĂ´ng** (`delete` khá»›p 0 dĂ²ng).
        //   â‡’ â‘¢ **KhĂ´ng kiá»ƒm rĂ ng buá»™c cĂ´ng ná»£**: #790 Ä‘Ă£ Ä‘á»c `SerInsuranceDebitDetailGet` â€” **cĂ³** cĂ´ng ná»£ báº£o hiá»ƒm
        //      (`Ser_CusDebit` + `Ser_Payment` vá»›i `PaymentType = '2'`) â‡’ xoĂ¡ hĂ£ng Ä‘á»ƒ láº¡i **dĂ²ng cĂ´ng ná»£ má»“ cĂ´i**.
        //   đŸ“Œ CĂ¹ng khuĂ´n `SerEngineerDelete` (#819, cÅ©ng khĂ´ng kiá»ƒm rĂ ng buá»™c) nhÆ°ng **náº·ng hÆ¡n**: á»Ÿ Ä‘Ă¢y thiáº¿u **cáº£**
        //     guard tá»“n táº¡i **láº«n** guard rĂ ng buá»™c, **vĂ ** cĂ³ cascade.
        // âª `ExecQuery` cháº¡y cĂ¢u `delete` â€” láº¡i má»™t láº§n ná»¯a Ä‘Ăºng **#742** (`ExecQuery` **khĂ´ng** read-only).
        // đŸ“Œ Mini: `PUT /api/insurances/{insNo}` (kiá»ƒm tá»“n táº¡i + trĂ¹ng mĂ£) vĂ  `DELETE /api/insurances/{insNo}`
        //   (**Ä‘áº¿m** khĂ¡ch hĂ ng sáº½ bá»‹ xoĂ¡ theo vĂ  **báº¯t xĂ¡c nháº­n** thay vĂ¬ cascade im láº·ng).
        // ===== đŸ”´đŸ”´ #825 QUĂ‰T GUARD Cá»¦A Má»ŒI HĂ€M `Delete` LIVE â€” VĂ€ Má»˜T Dáº NG GUARD Má»I: **CĂ“ NHÆ¯NG IM Láº¶NG** =====
        // KhuĂ´n "Delete khĂ´ng kiá»ƒm rĂ ng buá»™c" Ä‘Ă£ gáº·p **ba** láº§n (#818 `SerSupplierDelete` **CĂ“** guard Â· #819
        // `SerEngineerDelete` **khĂ´ng** Â· #824 `SerInsuranceDelete` **khĂ´ng**) â‡’ Ä‘o cho háº¿t.
        //
        // **BÆ°á»›c 1** â€” liá»‡t kĂª má»i hĂ m `*Delete*`/`*Remove*` Ä‘Æ°á»£c gá»i tá»« **cáº£ ba** Ä‘Æ°á»ng vĂ o: **60** tĂªn; tĂ¬m Ä‘Æ°á»£c
        //   khai bĂ¡o `public DataSet` cho **56**.
        // **BÆ°á»›c 2** â€” Ä‘áº¿m guard (`CMyException.Raise` + `this.*Check*` + `my*_Check*`):
        //   Â· **24/56** cĂ³ Ă­t nháº¥t má»™t `Raise`;
        //   Â· **16/56** cĂ³ **cáº£ hai Ä‘áº¿m = 0**: `Email_ConfigSendAuto_Delete` Â· `Email_Config_Delete` Â·
        //     `Email_SendEmailAutoTemp_Delete` Â· `Email_TempEmail_Delete` Â· `JDPowerTerm_Delete` Â· `Mst_BOM_Delete` Â·
        //     `Mst_DeliveryLocation_Delete` Â· `Mst_Param_Delete` Â· `SerCustomerGroupDelete` Â· **`SerInsuranceDelete`** Â·
        //     `Ser_CustomerCareBth_Delete` Â· **`Ser_Email_Attachment_Delete`** Â· `Ser_MST_PartGroup_Delete` Â·
        //     `Ser_MST_ROWarrantyWork_Delete_Dealer` Â· **`Ser_Mst_Service_Delete`** Â· `Ser_ReceptionF_Delete_New20180921`.
        //   â ï¸ Hai cĂ¡i in Ä‘áº­m Ä‘Ă£ xĂ¡c thá»±c á»Ÿ #824/#821; cĂ¡i thá»© ba thĂ¬ **KHĂ”NG** nhÆ° phĂ©p Ä‘áº¿m nĂ³i â€”
        //
        // âªđŸ”´ **`Ser_Mst_Service_Delete` (`Service.cs:1613-1814` md5 `ad306357`) â€” SUĂT BĂO OAN**
        //   PhĂ©p Ä‘áº¿m ra `Raise`=0, `Check*`=0. NhÆ°ng má»Ÿ ra thĂ¬ **CĂ“** `#region // Check` vĂ  nĂ³ tra **ba** báº£ng:
        //     `select t.SerID into #tbl_Temp from ser_mst_Service t where t.SerID = @SerID ;`
        //     `select t.SerID from **Ser_ROServiceItems** t join #tbl_Temp tp on t.SerID = tp.SerID ;`
        //     `select t.SerID from **Ser_ServicePackageServiceItems** t join #tbl_Temp tp with(nolock) on â€¦ ;`
        //   rá»“i:
        //     `if ((dtROServiceItems == null || dtROServiceItems.Rows.Count == 0)`
        //     `    && (dtROServicePackageServiceItems == null || dtROServicePackageServiceItems.Rows.Count == 0))`
        //     `{ #region // Delete: â€¦ }`
        //   â‡’ **Guard CĂ“ THáº¬T** vĂ  Ä‘Ăºng nghiá»‡p vá»¥ (chá»‰ xoĂ¡ khi khĂ´ng cĂ²n dĂ²ng dá»‹ch vá»¥ nĂ o tham chiáº¿u).
        //
        // đŸ”´đŸ”´ **NHÆ¯NG ÄĂ“ LĂ€ "GUARD IM Láº¶NG"**: náº¿u **cĂ³** rĂ ng buá»™c thĂ¬ hĂ m **chá»‰ khĂ´ng xoĂ¡** â€” **khĂ´ng** `Raise`,
        //   **khĂ´ng** tráº£ mĂ£ lá»—i, **khĂ´ng** bĂ¡o gĂ¬. NgÆ°á»i dĂ¹ng báº¥m XoĂ¡, há»‡ thá»‘ng **im láº·ng khĂ´ng lĂ m gĂ¬**, mĂ n hĂ¬nh
        //   khĂ´ng cĂ³ thĂ´ng bĂ¡o â‡’ **tÆ°á»Ÿng Ä‘Ă£ xoĂ¡**, Ä‘áº¿n khi má»Ÿ láº¡i má»›i tháº¥y cĂ²n.
        //   â‡’ ÄĂ¢y lĂ  **dáº¡ng riĂªng**, khĂ¡c háº³n tĂ¡m dáº¡ng "guard váº¯ng máº·t" Ä‘Ă£ ghi (#728/#736/#743/#747/#760/#774):
        //     guard **hiá»‡n diá»‡n vĂ  cháº¡y Ä‘Ăºng**, chá»‰ **khĂ´ng pháº£n há»“i**.
        //   đŸ“Œ **Há»‡ quáº£ cho phĂ©p Ä‘o**: `Raise`=0 + `Check*`=0 **khĂ´ng káº¿t luáº­n Ä‘Æ°á»£c gĂ¬** â€” pháº£i **má»Ÿ ra Ä‘á»c**.
        //     Trong 16 hĂ m trĂªn, Ă­t nháº¥t **má»™t** cĂ¡i lĂ  guard-im-láº·ng chá»© khĂ´ng pháº£i khĂ´ng-guard.
        //
        // âª **HĂ€M LĂ€M ÄĂNG (cĂ³ guard VĂ€ cĂ³ bĂ¡o lá»—i)** â€” 9 mĂ£ `*NotDelete*` trong `TERP.Constants`:
        //     `Ser_Part_NotDelete` â† `Ser_Mst_Part_Delete` Â· `Ser_Inv_StockOut_NotDelete` â† `CheckStockOutForDelete` Â·
        //     `Blt_Bulletin_NotDelete` â† `Blt_Bullentin_Delete` (**sai chĂ­nh táº£ `Bullentin` á»Ÿ tĂªn hĂ m**) Â·
        //     `Ser_Inv_Quote_SOONotDelete` â† `Ser_Inv_Quote_Delete` Â· `Ser_Inv_StockIn_Exist_NotDelete_Supplier` â†
        //     `SerSupplierDelete` (#818) Â· `Ser_Inv_Stock_NotDeleteOnlyOneStock` Â· `Ser_Part_NotDelete` Â·
        //     `Ser_ReceptionF_DeleteX_ExistRONotDeleter` (**sai chĂ­nh táº£ `NotDeleter`**) Â·
        //     `Ser_WarrantyReport_NotDelete_Accept` Â· `Ser_WarrantyReport_NotDelete_Sent`.
        //   â‡’ **KhĂ´ng pháº£i cáº£ táº§ng Ä‘á»u thiáº¿u** â€” cĂ³ háº³n má»™t quy Æ°á»›c Ä‘áº·t tĂªn mĂ£ lá»—i cho viá»‡c nĂ y.
        //
        // đŸ”— **CHUá»–I NHĂ‚N QUáº¢ Ná»I Vá»I #788**: #788 Ä‘Ă£ ghi `Ser_RO_Statistic_Service_ByGroup` dĂ¹ng `**inner join**
        //   Ser_Mst_Service` â‡’ **dá»‹ch vá»¥ bá»‹ xoĂ¡ khá»i danh má»¥c thĂ¬ dĂ²ng RO biáº¿n máº¥t khá»i thá»‘ng kĂª, im láº·ng**.
        //   Nay tháº¥y Ä‘áº§u kia: `Ser_Mst_Service_Delete` **cĂ³** cháº·n xoĂ¡ khi cĂ²n `Ser_ROServiceItems` â‡’ âª **hai Ä‘áº§u khá»›p nhau**,
        //   dá»¯ liá»‡u cÅ© khĂ³ rÆ¡i vĂ o cáº£nh Ä‘Ă³ â€” **trá»« khi** ai xoĂ¡ tháº³ng báº±ng SQL, hoáº·c `Ser_ROServiceItems` Ä‘Ă£ bá»‹ dá»n trÆ°á»›c.
        // ===== đŸ”´đŸ”´đŸ”´ #827 MĂ€N Má»I: Lá»CH Sá»¬ Lá»†NH Sá»¬A CHá»®A â€” `SerROHistoryGet` (`Service01.cs:14298-14417`) =====
        // md5 `19ebdca7` (108 dĂ²ng, `Raise`=**0**). LIVE qua web WS. **BÆ¯á»C 3B**: md5 trĂªn mĂ¡y 150 = `19ebdca7` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **THAM Sá» `strStatus` LĂ€ THAM Sá» CHáº¾T â€” TRáº NG THĂI Bá» HARD-CODE**
        //   Chá»¯ kĂ½ nháº­n `string strStatus`, nhÆ°ng SQL viáº¿t **cá»©ng**:
        //     `select * FROM [@strDBName_CommonCenter].[dbo].Ser_ROHistory td --//[mylock]`
        //     `WHERE (1=1) AND td.Status in(**'REJ'**) zzzzClauseWhere_strROIDConditionList ;`
        //   `grep -c strStatus` trĂªn **trá»n** thĂ¢n hĂ m = **1** â€” Ä‘Ăºng **má»™t** láº§n, á»Ÿ **chá»¯ kĂ½**. NĂ³ **khĂ´ng** vĂ o
        //   `alParamsCoupleError`, **khĂ´ng** vĂ o `BuildClause`, **khĂ´ng** vĂ o `Replace`.
        //   â‡’ MĂ n "lá»‹ch sá»­ lá»‡nh sá»­a chá»¯a" **chá»‰ tráº£ vá» báº£n ghi bá»‹ Tá»ª CHá»I**, báº¥t ká»ƒ ngÆ°á»i dĂ¹ng chá»n tráº¡ng thĂ¡i nĂ o.
        //   **Háº°NG â‰  GIĂ TRá»**: `REJ` = `TConst.Ser_RO_Stage.RejectRO` â€” chĂº thĂ­ch nguyĂªn vÄƒn á»Ÿ `Const.Main.cs:179`
        //   lĂ  `// Há»§y // Láº­p lá»‡nh sá»­a chá»¯a` (**hai** lá»i chĂº thĂ­ch dĂ­nh nhau, Ä‘Ă£ ghi á»Ÿ #815).
        //   đŸ“Œ KhĂ¡c `#806` (`strROIDList` **cĂ³** vĂ o SQL nhÆ°ng sai toĂ¡n tá»­): á»Ÿ Ä‘Ă¢y tham sá»‘ **khĂ´ng vĂ o SQL chĂºt nĂ o**.
        //
        // đŸ”´đŸ”´ **`"=" + strROID` â€” Ná»I TOĂN Tá»¬ VĂ€O GIĂ TRá»** (há» #779):
        //     `BuildClause("and", "td.ROID", **"=" + strROID**, "@p", ref alParamsCoupleSql)`
        //   â‡’ `strROID` rá»—ng thĂ¬ Ä‘á»‘i sá»‘ thĂ nh chuá»—i `"="` chá»© **khĂ´ng** pháº£i rá»—ng â‡’ hĂ nh vi "bá» lá»c" khĂ´ng cĂ²n lĂ  bá» lá»c.
        // đŸ”´ **`select *`** â‡’ kĂ©o toĂ n bá»™ cá»™t cá»§a `Ser_ROHistory` vá» client (há» #763).
        // đŸ”´ **Äá»c tá»« CSDL khĂ¡c qua tĂªn Ä‘áº§y Ä‘á»§**: `[@strDBName_CommonCenter].[dbo]` â† `_strConfig_DBName_**Main**`
        //   (**tĂªn háº±ng nĂ³i dá»‘i**, láº§n thá»© **báº£y** sau #745/#750/#763/#768/#779/#790) trong khi handle lĂ  `_dbDealer`.
        // đŸ”´ `bNeedTransaction_Dealer = true` + `RollbackSafety(_dbDealer)` cho má»™t hĂ m **chá»‰ Ä‘á»c** (khuĂ´n #803).
        // âª `Raise`=0 vĂ  **khĂ´ng** cĂ³ `#region Check` â€” hĂ m thuáº§n Ä‘á»c, Ä‘Ăºng báº£n cháº¥t (Ä‘Ă£ trĂ­ch trá»n theo #403).
        //
        // đŸ”´ **Cáº¦N XĂC MINH (ghi kĂ¨m, khĂ´ng káº¿t luáº­n)**: `Ser_RO_Delete` (`Service01.cs:5763`) xoĂ¡
        //   `Ser_ROServiceItemsEngineer` báº±ng `inner join #tbl â€¦ on t.EngineerID = q.EngineerID **and t.ItemID = q.ItemID**`
        //   â€” **khĂ´ng** cĂ³ `ROID` trong Ä‘iá»u kiá»‡n join. Náº¿u cĂ¹ng cáº·p (`EngineerID`,`ItemID`) xuáº¥t hiá»‡n á»Ÿ RO khĂ¡c thĂ¬
        //   **xoĂ¡ nháº§m**. ChÆ°a cĂ³ DB Ä‘á»ƒ Ä‘o tĂ­nh duy nháº¥t cá»§a `ItemID` â‡’ **khĂ´ng káº¿t luáº­n**.
        // đŸ“Œ Â§12: `RoHistory` Ä‘á»§ **4 chá»—** â€” entity + DbSet + Seeder `CREATE TABLE IF NOT EXISTS` + **cáº£ GET láº«n POST**.
        // ===== đŸ”´đŸ”´đŸ”´ #828 QUĂ‰T "THAM Sá» CHáº¾T" TOĂ€N Táº¦NG (#806, #808, #827) â€” **18 CA THáº¬T** =====
        // KhuĂ´n "hĂ m nháº­n tham sá»‘ rá»“i khĂ´ng dĂ¹ng" Ä‘Ă£ gáº·p **ba** láº§n â‡’ Ä‘o cho háº¿t `TERP.BizCarSv/*.cs`.
        // **PhÆ°Æ¡ng phĂ¡p**: vá»›i má»—i `public DataSet`, Ä‘á»c **trá»n chá»¯ kĂ½ nhiá»u dĂ²ng** (tá»›i dáº¥u `)`), láº¥y táº­p tham sá»‘ `str*`,
        // rá»“i Ä‘áº¿m sá»‘ láº§n má»—i tham sá»‘ xuáº¥t hiá»‡n **trong thĂ¢n**; báº±ng **0** â‡’ á»©ng viĂªn.
        //   Â· thĂ´: **2532** ca â‡’ bá» tham sá»‘ **háº¡ táº§ng** (`strGwUserCode`/`strGwPassword`/`strTid`/`strPartnerCode`/
        //     `strPartnerUserCode`/`strLanguageCode` â€” WS Ä‘Ă£ xĂ¡c thá»±c nĂªn biz khĂ´ng dĂ¹ng) â‡’ **53**;
        //   Â· bá» `strFOSUserCode`/`strFOSPassword` vĂ  nhiá»…u regex â‡’ **24**;
        //   Â· â ï¸ **bá» tham sá»‘ ÄĂƒ Bá» COMMENT ngay trong chá»¯ kĂ½** (`//, string strTotalActHours`) â€” **6** ca:
        //     `CarSv_SerCarUpdate_KeyPlateNo`/`_KeyVIN`/`CarSv_Ser_CustomerCar_SalesCreate_New20180622`/`â€¦_MBSCreate`
        //     (`strPrjCode`) Â· `SerStockInStatusUpdateToFinishedAdjustment` (`strIsAdjustment`) Â·
        //     `SerROToRepaireStatus` (`strTotalActHours`). â‡’ ÄĂ³ lĂ  tham sá»‘ **Ä‘Ă£ gá»¡**, khĂ´ng pháº£i **cháº¿t**.
        //   â‡’ **CĂ’N 18 CA THáº¬T.**
        //
        // đŸ”´đŸ”´đŸ”´ **NHĂ“M RBAC / Há»† THá»NG â€” `strDealerCodeList` CHáº¾T á» BA HĂ€M**
        //   `Ser_SysGetPartner` Â· `Ser_SysGetObjectType` Â· `Ser_SysGetMapSysUserSysObjectForCurrentUser` (`System.cs`)
        //   â‡’ Ă” lá»c **Ä‘áº¡i lĂ½** Ä‘Æ°á»£c truyá»n vĂ o nhÆ°ng **khĂ´ng bao giá» vĂ o SQL** â‡’ ba mĂ n há»‡ thá»‘ng tráº£ vá» **toĂ n bá»™**
        //     Ä‘á»‘i tĂ¡c / loáº¡i Ä‘á»‘i tÆ°á»£ng / Ă¡nh xáº¡ ngÆ°á»i dĂ¹ng-Ä‘á»‘i tÆ°á»£ng. Ná»‘i tháº³ng chuá»—i **#761/#764/#765** (rĂ² dá»¯ liá»‡u
        //     chĂ©o Ä‘áº¡i lĂ½ á»Ÿ táº§ng phĂ¢n quyá»n) â€” nay cĂ³ thĂªm **cÆ¡ cháº¿ thá»© tÆ°**: tham sá»‘ lá»c **cháº¿t ngay á»Ÿ biz**.
        //
        // đŸ”´đŸ”´đŸ”´ **`SP_SharePartCreate` (`PartOrder.cs`) â€” Bá»N tham sá»‘ vĂ´ hÆ°á»›ng bá»‹ bá»**
        //   Chá»¯ kĂ½ (nguyĂªn vÄƒn): `â€¦ , string strDealerCode , string **strCreatedDate** , string **strCreatedBy** ,`
        //   `string **strPartID** , string **strQuantityShare** , **DataSet dsSPDetail** )`
        //   â‡’ Dá»¯ liá»‡u tháº­t láº¥y **hoĂ n toĂ n** tá»« `dsSPDetail`; bá»‘n tham sá»‘ vĂ´ hÆ°á»›ng **bá»‹ lá»**.
        //   â‡’ Client gá»­i `strPartID`/`strQuantityShare` mĂ  **khĂ´ng** gá»­i `dsSPDetail` thĂ¬ **khĂ´ng táº¡o gĂ¬** â€” vĂ 
        //     `strCreatedBy`/`strCreatedDate` gá»­i lĂªn cÅ©ng **khĂ´ng Ä‘Æ°á»£c dĂ¹ng** (ngÆ°á»i táº¡o thá»±c táº¿ láº¥y tá»« nÆ¡i khĂ¡c).
        //
        // đŸ”´đŸ”´ **ÄÆ N Äáº¶T PHá»¤ TĂ™NG â€” lá»c NGÆ¯á»œI Táº O cháº¿t á»Ÿ Cáº¢ HAI nhĂ¡nh**:
        //   `Ser_Part_OrderGet_StatusList` (`PartOrder.cs`) **vĂ ** `Ser_Part_OrderGet_StatusList_WH` (`WH.cs`) Ä‘á»u cĂ³
        //   `strOrderCreatorCodeConditionList` **khĂ´ng vĂ o thĂ¢n** â‡’ Ă´ "ngÆ°á»i táº¡o Ä‘Æ¡n" **vĂ´ tĂ¡c dá»¥ng** á»Ÿ cáº£ Ä‘áº¡i lĂ½ láº«n kho.
        //   âª ÄĂ¢y lĂ  cáº·p `_WH` **lá»‡ch giá»‘ng nhau** â€” khĂ¡c #801 (má»™t báº£n Ä‘Ăºng má»™t báº£n sai).
        //
        // đŸ”´đŸ”´ **BĂO CĂO Báº¢O HĂ€NH â€” 4 ca**: `Ser_ROWarrantyReport_Create_20230220` vĂ  `â€¦_Update_V2_New20230220` bá»
        //   `strModelID`; `Ser_ROWarrantyReport_ItemStatus_Update` vĂ  `â€¦_V2` bá» `strROID`.
        //   đŸ“Œ `strModelID` náº±m Ä‘Ăºng trong **13 cá»™t chá»¥p áº£nh** mĂ  #798 phĂ¡t hiá»‡n báº£n `_20230220` thĂªm vĂ o â€”
        //     nghÄ©a lĂ  cá»™t Ä‘Ă³ **cĂ³** trong danh sĂ¡ch ghi nhÆ°ng **giĂ¡ trá»‹ láº¥y tá»« nÆ¡i khĂ¡c**, khĂ´ng pháº£i tham sá»‘.
        //
        // đŸ”´ **CĂ²n láº¡i (5)**: `Ser_Inv_Quote_Create` bá» `strIsActive` Â· `SerAverageCost` bá» `strPartId` Â·
        //   `Ser_Inv_StockIn_Save` bá» `strOrderPartId` Â· `SerStockOutStatusUpdateToFinished` bá» `strOldStockOutID` Â·
        //   `SerROHistoryGet` bá» `strStatus` (#827).
        //   â ï¸ `SerAverageCost` bá» `strPartId` Ä‘Ă¡ng soi nháº¥t trong nhĂ³m nĂ y â€” **giĂ¡ vá»‘n bĂ¬nh quĂ¢n** mĂ  khĂ´ng nháº­n mĂ£
        //     phá»¥ tĂ¹ng thĂ¬ tĂ­nh cho **cĂ¡i gĂ¬**? ChÆ°a Ä‘á»c thĂ¢n hĂ m â‡’ ghi lĂ  **cáº§n Ä‘á»c tiáº¿p**, khĂ´ng káº¿t luáº­n.
        // đŸ“Œ **BĂ i há»c Ä‘o lÆ°á»ng**: khuĂ´n nĂ y cáº§n **ba** táº§ng lá»c (tham sá»‘ háº¡ táº§ng Â· nhiá»…u regex Â· **tham sá»‘ Ä‘Ă£ comment**).
        //   ThĂ´ **2532** â†’ lá»c Ä‘á»§ **18**. RiĂªng táº§ng "Ä‘Ă£ comment" loáº¡i **6/24** â€” náº¿u bá» qua sáº½ bĂ¡o oan 25%.
        // ===== đŸ”´đŸ”´đŸ”´ #832 MĂ€N Má»I: BĂO CĂO PHá»¤ TĂ™NG THEO BĂO GIĂ â€” `SerQuotePartRpt` =====
        // `BizCarSv.Inventory.Quote.cs:1990-2151` md5 `936def49` (152 dĂ²ng, `Raise`=**0**), LIVE qua web WS `:20645`.
        // â ï¸ ÄĂ¢y lĂ  **hĂ m CUá»I FILE** â‡’ pháº£i dĂ¹ng nhĂ¡nh dá»± phĂ²ng `[ -z "$E" ] && E=$((L+1))` khi trĂ­ch, náº¿u khĂ´ng md5
        //   ra `d41d8cd9` (md5 chuá»—i rá»—ng) â€” Ä‘Ăºng báº«y Ä‘Ă£ ghi á»Ÿ **C0-310**. Láº§n nĂ y Ä‘Ă£ váº¥p vĂ  tá»± sá»­a ngay.
        // **BÆ¯á»C 3B**: file **2151** dĂ²ng trĂªn **cáº£ hai** mĂ¡y; md5 trĂªn 150 = `936def49` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **HAI Bá»˜ Lá»ŒC BIáº¾N Máº¤T IM Láº¶NG â€” VĂ€ NAY CĂ“ Báº°NG CHá»¨NG MĂƒ NGUá»’N CHO #410**
        //   HĂ m gá»i: `BuildClause("and", "t.DealerCode", **strDealerCode**, "@p", ref alParamsCoupleSql)` vĂ 
        //            `BuildClause("and", "t.QuoteID",    **strQuoteID**,    "@p", ref alParamsCoupleSql)`
        //   â€” **khĂ´ng** cĂ³ tiá»n tá»‘ toĂ¡n tá»­ (khĂ¡c `"=" + strX` á»Ÿ #779/#827/#830).
        //   Má»Ÿ `CommonUtils/DataUtils.cs:1074 BuildClause`: nĂ³ `Split('|')` rá»“i vá»›i má»—i Ä‘iá»u kiá»‡n chá»‰ Ä‘áº·t `nCase`
        //   khi chuá»—i **báº¯t Ä‘áº§u báº±ng** `=` Â· `!=` Â· `>=` Â· `<=` Â· `LIKE` Â· `NOT LIKE` Â· `IS NULL` Â· `IS NOT NULL` Â·
        //   `IN` Â· `NOT IN`. KhĂ´ng khá»›p cĂ¡i nĂ o â‡’ `nCase` **giá»¯ 0** â‡’ **khĂ´ng nhĂ¡nh `if` nĂ o cháº¡y** â‡’ `strbdResult`
        //   rá»—ng â‡’ `if (strbdResult.Length < 1) **return ""**`.
        //   â‡’ Client gá»­i `"D01"` (mĂ£ Ä‘áº¡i lĂ½ thuáº§n) thĂ¬ **cáº£ hai** má»‡nh Ä‘á» **biáº¿n máº¥t** â‡’ bĂ¡o cĂ¡o tráº£ vá» **Táº¤T Cáº¢ bĂ¡o giĂ¡
        //     cá»§a Má»ŒI Ä‘áº¡i lĂ½**. Chá»‰ khi client tá»± gá»­i `"=D01"` thĂ¬ má»›i lá»c.
        //   đŸ”´ VĂ  WS (`WSCarSv.asmx.cs:20645`) truyá»n **tháº³ng** `strDealerCode`/`strQuoteID` tá»« client xuá»‘ng â€” **khĂ´ng**
        //     thĂªm toĂ¡n tá»­ â‡’ toĂ n bá»™ viá»‡c lá»c phá»¥ thuá»™c vĂ o **há»£p Ä‘á»“ng ngáº§m** ráº±ng client tá»± ghĂ©p dáº¥u `=`.
        //   đŸ“Œ ÄĂ¢y lĂ  **rĂ² dá»¯ liá»‡u chĂ©o Ä‘áº¡i lĂ½**, cĂ¹ng há» vá»›i chuá»—i #761/#764/#765/#828 nhÆ°ng **cÆ¡ cháº¿ thá»© NÄ‚M**:
        //     tham sá»‘ **cĂ³** vĂ o `BuildClause` nhÆ°ng **thiáº¿u toĂ¡n tá»­** nĂªn bá»‹ hĂ m Ä‘Ă³ nuá»‘t.
        //
        // đŸ”´đŸ”´ **TĂN Cá»˜T NĂ“I Dá»I**: `isnull(cus.Tel, cus.mobile) **cusMobile**` â€” cá»™t tĂªn "mobile" nhÆ°ng **Æ°u tiĂªn `Tel`**
        //   (Ä‘iá»‡n thoáº¡i bĂ n), chá»‰ rÆ¡i vá» `mobile` khi `Tel` NULL. MĂ  `cus.Mobile` **cÅ©ng** Ä‘Æ°á»£c tráº£ riĂªng á»Ÿ dĂ²ng trĂªn
        //   â‡’ hai cá»™t cĂ¹ng nĂ³i vá» Ä‘iá»‡n thoáº¡i, **má»™t cĂ¡i mang tĂªn sai**. Máº«u in ra "di Ä‘á»™ng" thá»±c cháº¥t lĂ  **sá»‘ bĂ n**.
        //
        // đŸ”´ **`left join sys_user su on t.Creator = su.UserCode AND t.DealerCode = su.DealerCode`** (Ä‘á»c tá»«
        //   `[@strDBName_CommonCenter]`) â‡’ âª lĂ  `left join` nĂªn **khĂ´ng nuá»‘t dĂ²ng**, nhÆ°ng ngÆ°á»i táº¡o bĂ¡o giĂ¡ Ä‘Ă£ **chuyá»ƒn
        //   Ä‘áº¡i lĂ½** thĂ¬ `UserName` tráº£ vá» **rá»—ng** â€” bĂ¡o cĂ¡o máº¥t tĂªn ngÆ°á»i láº­p.
        //
        // âª **Ă‚M TĂNH â€” cĂ´ng thá»©c tiá»n ÄĂNG**: `Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor`
        //   `= Qty*Price*Factor*(1 + VAT/100)` â‡’ VAT tĂ­nh trĂªn giĂ¡ **Ä‘Ă£** nhĂ¢n há»‡ sá»‘, Ä‘Ăºng Ă½; vĂ  `0.01*VAT` lĂ  **nhĂ¢n**
        //   sá»‘ thá»±c nĂªn **khĂ´ng** dĂ­nh báº«y chia nguyĂªn `VAT/100` cá»§a **#408**. `AmountBeforeVAT` cÅ©ng nháº¥t quĂ¡n.
        //   (ChĂº thĂ­ch nguyĂªn vÄƒn cáº¡nh hai dĂ²ng Ä‘Ă³: `-------20121226 - issue 813`.)
        // đŸ”´ `SELECT t.*` **hai láº§n** + `select * from #tbl_Inv_Quote` â‡’ tráº£ toĂ n bá»™ cá»™t (há» #763).
        // âª `drop table #tbl_Inv_Quote` á»Ÿ cuá»‘i â€” vĂ  `select` láº¥y dá»¯ liá»‡u **trÆ°á»›c** khi drop â‡’ Ä‘Ăºng thá»© tá»±, khĂ´ng lá»—i.
        // đŸ“Œ Mini: `GET /api/partquotes/part-report` â€” lá»c **tháº­t sá»± cĂ³ tĂ¡c dá»¥ng** vĂ  **Ä‘áº¿m** sá»‘ dĂ²ng mĂ  nguá»“n sáº½ tráº£ thá»«a.
        // ===== đŸ”´đŸ”´đŸ”´ #833 QUĂ‰T "BUILDCLAUSE THIáº¾U TOĂN Tá»¬" TOĂ€N Táº¦NG (#832 / #410) â€” **161 SITE** =====
        // #832 chá»©ng minh báº±ng mĂ£ nguá»“n: `BuildClause` **tráº£ chuá»—i rá»—ng** náº¿u giĂ¡ trá»‹ khĂ´ng báº¯t Ä‘áº§u báº±ng toĂ¡n tá»­.
        // QuĂ©t `TERP.BizCarSv/*.cs`: **1812** site `SqlUtils.BuildClause(` + **579** site `BuildClauseConditionList(`.
        //
        // **Há»£p Ä‘á»“ng ngáº§m lá»™ ra khi phĂ¢n loáº¡i Ä‘á»‘i sá»‘ thá»© ba**: Ä‘áº¡i Ä‘a sá»‘ mang háº­u tá»‘ **`â€¦ConditionList`**
        //   (`strDealerCodeConditionList` **226** Â· `strStatusConditionList` **83** Â· `strROIDConditionList` **66** Â·
        //   `strPlateNoConditionList` **59** Â· `strFrameNoConditionList` **47** Â· `strCreatedDateConditionList` **47** â€¦)
        //   â‡’ háº­u tá»‘ Ä‘Ă³ **chĂ­nh lĂ  lá»i há»©a** "chuá»—i nĂ y Ä‘Ă£ mang toĂ¡n tá»­" (`=D01`, `>=2024-01-01|<=2024-01-31`, `like %x%`).
        //   VĂ  **17** site viáº¿t tháº³ng `"=" + strDealerCode` â€” cĂ¡ch **cháº¯c cháº¯n Ä‘Ăºng**.
        //
        // đŸ”´ **NHÆ¯NG CĂ“ 161 SITE DĂ™NG BIáº¾N TRáº¦N** â€” khĂ´ng háº­u tá»‘ `ConditionList`/`List`/`Pattern`, cÅ©ng khĂ´ng `"=" +`:
        //   `strCheckInDate` **29** Â· `strDealerCode` **13** Â· `strROExpenseType` 8 Â· `strCusName` 8 Â· `strCreator` 7 Â·
        //   `strRemark` 6 Â· `strAppDateTime` 6 Â· `strUserCode` 4 Â· `strPartId` 4 Â· `strPartCode` 4 Â· `strModel` 4 Â·
        //   `strIsDebit` 4 Â· `strSupplierID` 3 Â· `strRoNo` 3 Â· â€¦
        //   â‡’ Vá»›i nhá»¯ng site nĂ y, **viá»‡c lá»c cĂ³ sá»‘ng hay khĂ´ng phá»¥ thuá»™c hoĂ n toĂ n vĂ o client tá»± ghĂ©p toĂ¡n tá»­** â€”
        //     mĂ  **tĂªn tham sá»‘ khĂ´ng há» nĂ³i ra Ä‘iá»u Ä‘Ă³**.
        //   â ï¸ **KHĂ”NG káº¿t luáº­n cáº£ 161 Ä‘á»u há»ng**: nhiá»u mĂ n cĂ³ thá»ƒ luĂ´n gá»­i kĂ¨m `=`. NhÆ°ng Ä‘Ă¢y lĂ  **bá» máº·t rá»§i ro**
        //     Ä‘Ă£ Ä‘á»‹nh lÆ°á»£ng, vĂ  **ba** ca dÆ°á»›i Ä‘Ă¢y Ä‘Ă£ **kiá»ƒm LIVE**:
        //
        // âœ… **BA CA LIVE ÄĂƒ XĂC THá»°C**
        //   Â· `SerQuotePartRpt` (#832) â€” `t.DealerCode` **vĂ ** `t.QuoteID` Ä‘á»u tráº§n; WS truyá»n tháº³ng giĂ¡ trá»‹ client.
        //   Â· `Ser_AssignmentWork_Get` (`AssignmentOfWork.cs:2016`, WS gá»i **1**) â€” `BuildClause("and", "ro.DealerCode",`
        //     `**strDealerCode**, â€¦)`; WS truyá»n tháº³ng `strDealerCode` â‡’ **mĂ n giao viá»‡c** cĂ¹ng rá»§i ro rĂ² chĂ©o Ä‘áº¡i lĂ½.
        //   Â· `Email_SendEmail_Get` (`SendMail.cs:698`, WS gá»i **1**) â€” y há»‡t.
        //   âª `BuildGetAverageCost01**xxx**` (`Inventory.Stock.cs:3833`) cÅ©ng trong danh sĂ¡ch nhÆ°ng **WS gá»i 0** â€”
        //     Ä‘Ăºng khuĂ´n háº­u tá»‘ `xxx` **cháº¿t** (#802), nĂªn **loáº¡i**.
        //
        // đŸ”´đŸ”´ **TĂN BIáº¾N CLAUSE Tá»° MĂ‚U THUáºªN â€” NGÆ¯á»œI VIáº¾T NHáº¦M CHĂNH QUY Æ¯á»C Cá»¦A MĂŒNH**
        //   `Inventory.Stock.cs:3833` vĂ  `SendMail.cs:698` Ä‘áº·t tĂªn biáº¿n lĂ 
        //     `string zzzzClauseWhere**DealerCodeConditionList** = SqlUtils.BuildClause("and", "t.DealerCode", **strDealerCode**, â€¦)`
        //   â‡’ **tĂªn biáº¿n há»©a "ConditionList" (cĂ³ toĂ¡n tá»­) nhÆ°ng giĂ¡ trá»‹ truyá»n vĂ o lĂ  biáº¿n TRáº¦N**. NgÆ°á»i Ä‘á»c sau sáº½ tin
        //     tĂªn biáº¿n vĂ  bá» qua. ÄĂ¢y lĂ  dáº¡ng "tĂªn nĂ³i dá»‘i" á»Ÿ **cáº¥p biáº¿n cá»¥c bá»™**, khĂ¡c cĂ¡c ca trÆ°á»›c (tĂªn hĂ m/tĂªn cá»™t).
        //
        // đŸ”´ **NHĂƒN LOG SAI KĂˆM THEO**: `BizCarSv.Service.RO.cs:57` viáº¿t `, "strCheckInDate", **strFrameNoList**`
        //   trong `alParamsCoupleError` â‡’ nháº­t kĂ½ lá»—i ghi **sá»‘ khung** dÆ°á»›i nhĂ£n **ngĂ y tiáº¿p nháº­n** (há» #741/#744).
        // đŸ“Œ **Luáº­t quĂ©t Ä‘á»ƒ láº¡i**: `grep -noE "SqlUtils\.BuildClause\([^;]{0,200}"` rá»“i láº¥y **Ä‘á»‘i sá»‘ thá»© ba**; náº¿u nĂ³ lĂ 
        //   biáº¿n `str*` **khĂ´ng** cĂ³ háº­u tá»‘ `ConditionList`/`List`/`Pattern` vĂ  **khĂ´ng** báº¯t Ä‘áº§u báº±ng `"=" +` â‡’ **nghi ngay**,
        //   rá»“i lá»c tiáº¿p báº±ng **LIVE/CHáº¾T** (bĂ i há»c #820) trÆ°á»›c khi bĂ¡o.
        // ===== đŸ”´đŸ”´đŸ”´ #834 MĂ€N Má»I: TRA PHIáº¾U GIAO VIá»†C (báº£n WEB) â€” `Ser_AssignmentWork_Get` =====
        // `BizCarSv.AssignmentOfWork.cs:1908-2117` md5 `6d69608a` (194 dĂ²ng, `Raise`=**0**), LIVE qua web WS.
        // Mini Ä‘Ă£ port báº£n **tablet** `â€¦_Get_**ForTab**` (`:2118-2472` md5 `0c8da630`, 332 dĂ²ng, **2** `Raise`) nhÆ°ng
        // **chÆ°a** cĂ³ báº£n web â‡’ Ä‘Ă¢y lĂ  cáº·p "hai Ä‘Æ°á»ng, hai hĂ m" quen thuá»™c.
        // **BÆ¯á»C 3B**: md5 trĂªn mĂ¡y 150 = `6d69608a` **KHá»P**.
        //
        // âª **NGÆ¯á»¢C KHUĂ”N THÆ¯á»œNG Gáº¶P: Báº¢N TABLET GIĂ€U HÆ N Báº¢N WEB**
        //   `_ForTab` cĂ³ **phĂ¢n trang** (`strFt_RecordStart`/`strFt_RecordCount`) vĂ  **sĂ¡u** bá»™ lá»c mĂ  báº£n web khĂ´ng cĂ³:
        //   `strROCreator` Â· `strROCreatedBy` Â· `strEngineerID` Â· `strROStatusList` Â· `strWorkTypeStart` Â· `strWorkTypeFinish`;
        //   nĂ³ cÅ©ng cĂ³ **2** `Raise` trong khi báº£n web cĂ³ **0**. â‡’ KhĂ´ng pháº£i lĂºc nĂ o "tablet cÅ©ng lĂ  báº£n cÅ©" (#794/#796).
        //   đŸ”´ NhÆ°ng `_ForTab` dĂ¹ng `Convert.ToInt64(strFt_RecordStart)` â€” **khĂ´ng `TryParse`** â‡’ chuá»—i rá»—ng/chá»¯ nĂ©m
        //     **`FormatException` thĂ´** (khuĂ´n #802).
        //
        // đŸ”´đŸ”´đŸ”´ **`select top 500 â€¦ INTO #tmpsaw` KHĂ”NG CĂ“ `ORDER BY`** (#415)
        //   CĂ¢u Ä‘áº§u gom `Ser_AssignmentWork` + `Ser_RO` + `ser_car` + `Ser_MST_Model` vĂ o báº£ng táº¡m vá»›i `top 500`.
        //   â‡’ QuĂ¡ 500 phiáº¿u thĂ¬ **cáº¯t 500 dĂ²ng Báº¤T Ká»²** â€” vĂ  vĂ¬ lĂ  `SELECT â€¦ INTO`, thĂªm `ORDER BY` cÅ©ng **vĂ´ nghÄ©a**.
        //   â‡’ MĂ n giao viá»‡c **máº¥t dá»¯ liá»‡u im láº·ng** á»Ÿ Ä‘áº¡i lĂ½ Ä‘Ă´ng viá»‡c; khĂ´ng cĂ³ tham sá»‘ phĂ¢n trang nĂ o Ä‘á»ƒ láº¥y pháº§n cĂ²n láº¡i
        //     (báº£n `_ForTab` **cĂ³**, báº£n web **khĂ´ng**).
        //
        // đŸ”´đŸ”´ **`inner join ser_car car on ro.CarID=car.CarID AND ro.CusID=car.CusID AND ro.DealerCode=car.DealerCode`**
        //   â‡’ Ä‘Ăºng khuĂ´n Ä‘Ă£ báº¯t á»Ÿ **#752** (`DMSWROGet`) vĂ  **#788** (thá»‘ng kĂª dá»‹ch vá»¥): **xe Ä‘á»•i chá»§** thĂ¬ `ro.CusID`
        //     (chá»§ lĂºc láº­p lá»‡nh) â‰  `car.CusID` (chá»§ hiá»‡n táº¡i) â‡’ **phiáº¿u giao viá»‡c biáº¿n máº¥t khá»i mĂ n tra**. Láº§n thá»© **ba**.
        //
        // đŸ”´đŸ”´đŸ”´ **`inner join Ser_Engineer se` â€” Ná»I THáº²NG Vá»I #819**
        //   CĂ¢u thá»© ba láº¥y danh sĂ¡ch ká»¹ thuáº­t viĂªn cá»§a phiáº¿u:
        //     `from Ser_AssignmentWorkEngineer sawe inner join #tmpsaw â€¦ **inner join Ser_Engineer se** on sawe.EngineerID = se.EngineerID`
        //   â‡’ **Ká»¹ thuáº­t viĂªn bá»‹ xoĂ¡ khá»i danh má»¥c thĂ¬ dĂ²ng phĂ¢n cĂ´ng biáº¿n máº¥t** khá»i mĂ n.
        //   đŸ”— MĂ  **#819** Ä‘Ă£ chá»©ng minh `SerEngineerDelete` **xoĂ¡ cá»©ng** (`delete from Ser_Engineer`), guard duy nháº¥t lĂ 
        //     `CheckExistEngineer` (**tá»“n táº¡i**), **khĂ´ng** kiá»ƒm rĂ ng buá»™c â€” vĂ  nĂ³ **khĂ´ng xoĂ¡** á»Ÿ CSDL Ä‘áº¡i lĂ½.
        //   â‡’ **Chuá»—i nhĂ¢n quáº£ hoĂ n chá»‰nh**: xoĂ¡ KTV â‡’ `inner join` nuá»‘t dĂ²ng â‡’ phiáº¿u giao viá»‡c **máº¥t ngÆ°á»i thá»±c hiá»‡n**
        //     mĂ  **khĂ´ng cĂ³ lá»—i nĂ o bĂ¡o**. ÄĂ¢y lĂ  cáº·p "Ä‘áº§u ghi thiáº¿u guard + Ä‘áº§u Ä‘á»c dĂ¹ng inner join" thá»© **hai**
        //     sau cáº·p `Ser_Mst_Service_Delete` â†” #788 (á»Ÿ Ä‘Ă³ Ä‘áº§u ghi **cĂ³** guard nĂªn hai Ä‘áº§u khá»›p â€” xem #825).
        //
        // đŸ”´ `zzzzClauseWhere_str**DealerCode**` â€” biáº¿n **tráº§n**, Ä‘Ăºng **161 site** Ä‘Ă£ Ä‘áº¿m á»Ÿ #833 â‡’ lá»c Ä‘áº¡i lĂ½ chá»‰ sá»‘ng
        //   náº¿u client tá»± ghĂ©p toĂ¡n tá»­.
        // đŸ”´ **Join chĂ©o CSDL**: `Ser_AssignmentWork` vĂ  `Ser_AssignmentWorkEngineer` Ä‘á»c tá»« `[@strDBName_CommonCenter]`
        //   cĂ²n `Ser_RO` / `ser_car` / `Ser_Engineer` Ä‘á»c **cá»¥c bá»™** â‡’ má»™t cĂ¢u `inner join` báº¯c qua **hai CSDL**.
        // âª `left join Ser_MST_Model` vĂ  `left join Ser_GroupRepair` â‡’ **khĂ´ng** nuá»‘t dĂ²ng khi thiáº¿u model/nhĂ³m thá»£.
        // đŸ“Œ Mini: `GET /api/assignmentworks/search` â€” **Ä‘áº¿m riĂªng** ba nguyĂªn nhĂ¢n máº¥t dĂ²ng thay vĂ¬ Ä‘á»ƒ im láº·ng, vĂ 
        //   **cĂ³ phĂ¢n trang** (Ä‘iá»u báº£n web thiáº¿u).
        // ===== đŸ”´đŸ”´đŸ”´ #835 QUĂ‰T KHUĂ”N "JOIN XE THEO CHá»¦ XE" TOĂ€N Táº¦NG (#752, #788, #834) â€” **59 HĂ€M LIVE** =====
        // KhuĂ´n `join ser_car â€¦ on ro.CarID = car.CarID **AND ro.CusID = car.CusID**` Ä‘Ă£ gáº·p **ba** láº§n â‡’ Ä‘o cho háº¿t.
        //   Â· **390** site `join â€¦ ser_car` trong `TERP.BizCarSv/*.cs`; **114** trong Ä‘Ă³ lĂ  `left join`.
        //   Â· Lá»c nhá»¯ng site cĂ³ Ä‘iá»u kiá»‡n `CusID = car.CusID` (quĂ©t 3 dĂ²ng sau má»‡nh Ä‘á» join): **251** site â€”
        //     **201 `INNER`** Â· **50 `LEFT`**.
        //   Â· Gom theo hĂ m: **124** hĂ m phĂ¢n biá»‡t cĂ³ `INNER` kiá»ƒu nĂ y; lá»c **LIVE/CHáº¾T** (#820) â‡’ **59 hĂ m LIVE**.
        //
        // đŸ”´ **59 hĂ m LIVE Ä‘Ă³ tráº£i kháº¯p nghiá»‡p vá»¥ chĂ­nh** (trĂ­ch): `DMSWROGet` (#752) Â· `Ser_AssignmentWork_Get` +
        //   `â€¦_ForTab` (#834) Â· `Ser_App_GetStatusList` + `â€¦01_New20201230` + `â€¦01_WH_New20201230` + `â€¦_Get_New20190621`
        //   (lá»‹ch háº¹n) Â· `Ser_CustomerCare_GetNew` + `â€¦_All` + hai báº£n `_WH` (chÄƒm sĂ³c khĂ¡ch) Â· `Ser_CustomerCareMace_Get` Â·
        //   `Ser_ROInvoice_Get_New20230220` + `â€¦_WH_New20220926` (hoĂ¡ Ä‘Æ¡n) Â· **tĂ¡m** hĂ m `Ser_ROWarrantyReportHTC_*_New20230417`
        //   (bĂ¡o cĂ¡o báº£o hĂ nh HTC/RLU/RLUU/OnlyOneROWID, cáº£ `_WH`) Â· `Ser_CampaignDealerRpt(_WH)` Â·
        //   `Ser_Customer_GetByJDPowerTerm_New20210618` Â· ba hĂ m `HTCMobileTVO_*` (app di Ä‘á»™ng).
        //   â‡’ **Xe Ä‘á»•i chá»§** (`ro.CusID` = chá»§ lĂºc láº­p lá»‡nh â‰  `car.CusID` = chá»§ hiá»‡n táº¡i) â‡’ dĂ²ng **biáº¿n máº¥t im láº·ng**
        //     khá»i táº¥t cáº£ nhá»¯ng mĂ n nĂ y. ÄĂ¢y lĂ  **má»™t lá»—i, 59 máº·t**.
        //
        // âª **CĂ“ HĂ€M LĂ€M ÄĂNG â€” DĂ™NG `LEFT`** (luáº­t "tĂ¬m báº£n lĂ m Ä‘Ăºng"): `SerInsuranceDebitDetailGet(_WH)` (#790 Ä‘Ă£ ghi) Â·
        //   `CarSv_Ser_CustomerCar_Get` Â· `SerStockOutOrderGet` / `â€¦GetQuote` / `â€¦GetWH` Â· `SerStockOutPaperRpt` Â·
        //   `SerStockOutSearch` / `â€¦_New20180623` / `â€¦_New20240115`.
        //   â‡’ KhuĂ´n `LEFT` **tá»“n táº¡i vĂ  Ä‘Æ°á»£c dĂ¹ng cĂ³ Ă½ thá»©c** â‡’ 201 site `INNER` kia **khĂ´ng** pháº£i "quy Æ°á»›c nhĂ ".
        //
        // đŸ”´đŸ”´ **VĂ€ CĂ“ HĂ€M DĂ™NG Cáº¢ HAI TRONG CĂ™NG Má»˜T THĂ‚N**: `SerCusDebitDetailGet` (`Debit.cs`) â€”
        //     dĂ²ng `1052: JOIN Ser_Car car` (viáº¿t **tráº§n** â‡’ **INNER**) vĂ  `1066: left join ser_car car`;
        //     láº·p láº¡i y há»‡t á»Ÿ `1210` / `1224`; thĂªm `1383: left join ser_car car with(nolock)`.
        //   â‡’ Trong **cĂ¹ng má»™t hĂ m**, hai cĂ¢u truy váº¥n cĂ¹ng ná»‘i `ser_car` nhÆ°ng **má»™t cĂ¢u nuá»‘t dĂ²ng, má»™t cĂ¢u khĂ´ng**
        //     â‡’ **hai báº£ng káº¿t quáº£ cá»§a cĂ¹ng má»™t mĂ n cĂ³ pháº¡m vi dá»¯ liá»‡u khĂ¡c nhau**. NgÆ°á»i dĂ¹ng tháº¥y dĂ²ng cĂ´ng ná»£ á»Ÿ
        //     báº£ng nĂ y mĂ  khĂ´ng tháº¥y á»Ÿ báº£ng kia, **khĂ´ng cĂ³ gĂ¬ giáº£i thĂ­ch**.
        //   â ï¸ `JOIN` viáº¿t tráº§n chĂ­nh lĂ  `INNER JOIN` â€” Ä‘Ă£ cáº£nh bĂ¡o á»Ÿ #788, nay lĂ  báº±ng chá»©ng thá»© hai ráº±ng nĂ³ **dá»… Ä‘á»c lÆ°á»›t**.
        // đŸ“Œ **KhĂ´ng over-claim**: 59 lĂ  sá»‘ hĂ m **LIVE cĂ³ khuĂ´n Ä‘Ă³**, khĂ´ng pháº£i 59 lá»—i Ä‘Ă£ chá»©ng minh â€” má»©c Ä‘á»™ áº£nh hÆ°á»Ÿng
        //   tuá»³ táº§n suáº¥t xe Ä‘á»•i chá»§ trong dá»¯ liá»‡u tháº­t, thá»© **chÆ°a Ä‘o Ä‘Æ°á»£c** vĂ¬ khĂ´ng cĂ³ DB.
        // ===== đŸ”´đŸ”´đŸ”´ #836 MĂ€N Má»I: NHáº¬P TEM PHá»¤ TĂ™NG Tá»ª FILE â€” `SerImpPartInstance` =====
        // `BizCarSv.Inventory.Stock.cs:1038-1167` md5 `414678c1` (120 dĂ²ng, `Raise`=**0**, `SaveData`=0 â€” uá»· quyá»n cho
        // `ProcessStockIn`, chĂ­nh hĂ m Ä‘Ă£ Ä‘á»c á»Ÿ **#802**). LIVE qua web WS. **3B**: md5 trĂªn 150 = `414678c1` **KHá»P**.
        // Äáº§u vĂ o lĂ  **`DataSet dsPartInstance`**, láº¥y báº£ng theo **tĂªn cá»©ng** `dsPartInstance.Tables["Ser_Inv_StockInDetail"]`.
        //
        // âª **KIá»‚M TRÆ¯á»C KHI BĂO â€” `Rows[0]` á» ÄĂ‚Y AN TOĂ€N** (trĂ¡nh láº·p báº«y #818 vá» **chiá»u** kiá»ƒm):
        //   `this.CheckExistPart(...)` vĂ  `this.CheckExistLocation(...)` Ä‘á»u nĂ©m khi **KHĂ”NG** tĂ¬m tháº¥y
        //   (`TError.ErrCarSv.**Ser_Part_NotFound**` / `**Ser_Location_NotFound**`, máº«u `if (dt == null || dt.Rows.Count == 0) throw`)
        //   â‡’ `dtPart.Rows[0]` / `dtLocation.Rows[0]` ngay sau Ä‘Ă³ **cĂ³ báº£o Ä‘áº£m**. ÄĂ¢y lĂ  nhĂ³m **25 site cĂ³ guard giĂ¡n tiáº¿p**
        //   cá»§a #814, **khĂ´ng** thuá»™c nhĂ³m 44 ca tráº§n trá»¥i. `CheckExistLocation` cĂ²n lá»c thĂªm `IsActive = Flag.Active`.
        //
        // đŸ”´đŸ”´đŸ”´ **Cá»˜T `STOCKNO` Vá»ªA ÄÆ¯á»¢C THĂM Má»I, Vá»ªA ÄÆ¯á»¢C Äá»ŒC â€” Rá»’I Bá» GHI ÄĂˆ**
        //   Ba viá»‡c xáº£y ra trong **cĂ¹ng má»™t khá»‘i** `#region // Add ID fields` (nguyĂªn vÄƒn):
        //     `dtPartInstance.Columns.AddRange(new DataColumn[]{ new DataColumn("PARTID",â€¦), new DataColumn("LOCATIONID",â€¦),`
        //     `                                                  new DataColumn(**"STOCKNO"**, typeof(System.String)) });`
        //     `foreach (DataRow row in dtPartInstance.Rows) {`
        //     `    â€¦ string strStockNo = row[**"STOCKNO"**].ToString();`      â† Ä‘á»c **chĂ­nh cá»™t vá»«a thĂªm**
        //     `    â€¦ row[**"STOCKNO"**] = dtLocation.Rows[0]["STOCKNO"]; }`   â† rá»“i **ghi Ä‘Ă¨** báº±ng kho cá»§a **Vá» TRĂ**
        //   â‡’ â‘  Náº¿u `DataSet` client **chÆ°a cĂ³** cá»™t `STOCKNO`: `AddRange` táº¡o cá»™t **rá»—ng**, nĂªn `strStockNo` **luĂ´n rá»—ng**
        //      â‡’ **biáº¿n cháº¿t** (khai bĂ¡o, gĂ¡n, khĂ´ng ai dĂ¹ng).
        //   â‡’ â‘¡ Náº¿u client **Ä‘Ă£ cĂ³** cá»™t `STOCKNO` trong file nháº­p: `Columns.AddRange` nĂ©m **`DuplicateNameException`**
        //      â‡’ **toĂ n bá»™ láº§n nháº­p há»ng** vá»›i lá»—i .NET thĂ´, khĂ´ng pháº£i mĂ£ lá»—i nghiá»‡p vá»¥.
        //   â‡’ â‘¢ Trong **cáº£ hai** trÆ°á»ng há»£p, giĂ¡ trá»‹ cuá»‘i cĂ¹ng ghi xuá»‘ng lĂ  `dtLocation.Rows[0]["STOCKNO"]` â€”
        //      **kho suy ra tá»« Vá» TRĂ**, khĂ´ng pháº£i kho ngÆ°á»i dĂ¹ng khai trong file. Náº¿u file nháº­p cĂ³ cá»™t kho thĂ¬
        //      **giĂ¡ trá»‹ Ä‘Ă³ bá»‹ bá», im láº·ng**.
        //   đŸ“Œ ÄĂ¢y lĂ  biáº¿n thá»ƒ má»›i cá»§a há» "cá»™t bá»‹ ghi Ä‘Ă¨": #813 (`TempFileAttachment` nháº­n hai kiá»ƒu) vĂ  #821
        //     (`alEffectiveColumn` trá» nháº§m cá»™t) Ä‘á»u á»Ÿ táº§ng **ghi**; ca nĂ y á»Ÿ táº§ng **chuáº©n bá»‹ dá»¯ liá»‡u Ä‘áº§u vĂ o**.
        //
        // đŸ”´ **TĂN Báº¢NG Cá»¨NG TRONG DATASET**: `dsPartInstance.Tables["Ser_Inv_StockInDetail"]` â€” client gá»­i sai tĂªn báº£ng
        //   â‡’ `dtPartInstance` lĂ  **null** â‡’ `NullReferenceException` á»Ÿ dĂ²ng `Columns.AddRange` ngay sau Ä‘Ă³, **khĂ´ng guard**.
        // đŸ”´ **ChĂº thĂ­ch nghi ngá» cá»§a chĂ­nh tĂ¡c giáº£**: `alParamsCoupleError = ProcessStockIn(_dbDealer, **//Check láº¡i**`
        //   â€” vĂ  `ProcessStockIn` chĂ­nh lĂ  Ä‘Æ°á»ng nháº­p kho chĂ­nh Ä‘Ă£ Ä‘á»c á»Ÿ #802 (guard sá»‘ lÆ°á»£ng Ă¢m sá»‘ng á»Ÿ
        //   `ProcessSaveStockInPb`, khĂ´ng á»Ÿ Ä‘Ă¢y).
        // âª MĂ´ hĂ¬nh giao dá»‹ch **nháº¥t quĂ¡n**: `bNeedTransaction_Main/WH/Dealer` Ä‘á»§ ba, `if (bIsWSMain) bNeedTransaction_Dealer = false`
        //   (khuĂ´n #748) vĂ  `CommitSafety` cho cáº£ ba â‡’ khĂ´ng thuá»™c nhĂ³m lá»‡ch handle cá»§a #803.
        // đŸ“Œ Mini: `POST /api/stockins/import-partinstance` â€” **giá»¯** kho ngÆ°á»i dĂ¹ng khai náº¿u cĂ³, **bĂ¡o rĂµ** khi nĂ³ khĂ¡c
        //   kho suy tá»« vá»‹ trĂ­ (nguá»“n ghi Ä‘Ă¨ im láº·ng), vĂ  guard tĂªn báº£ng/khoĂ¡ tra cá»©u.
        // ===== đŸ”´đŸ”´đŸ”´ #837 MĂ€N Má»I: DANH SĂCH KHĂCH Cá»¦A CHIáº¾N Dá»CH â€” `SerCampaign_ListCustomerGet` =====
        // `BizCarSv.Service.cs:9721-9916` md5 `836f094c` (186 dĂ²ng, `Raise`=**0**), LIVE qua web WS.
        // Mini Ä‘Ă£ cĂ³ `/api/campaigns` (CRUD chiáº¿n dá»‹ch) nhÆ°ng **chÆ°a** cĂ³ mĂ n danh sĂ¡ch khĂ¡ch. **3B**: md5 trĂªn 150
        // = `836f094c` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **Báº¢NG Gá»C LĂ€ *XE*, KHĂ”NG PHáº¢I CHIáº¾N Dá»CH â€” VĂ€ WHERE GIáº¾T `LEFT JOIN`**
        //   `FROM **ser_car car** LEFT JOIN ser_customer cus ON car.cusid = cus.cusid`
        //   `LEFT JOIN [â€¦].ser_camContact cc ON car.cusid = cc.cusid AND cc.carid = car.carid`
        //   `LEFT JOIN [â€¦].Ser_Campaign cam ON cc.Camid = cam.camid`
        //   `LEFT JOIN [â€¦].ser_mst_model md ON car.modelid = md.modelid`
        //   `WHERE (1=1) **and cus.Isactive = '1' and car.isactive = '1'** zzzzClauseWhere_strCamIDConditionList â€¦`
        //   â‡’ â‘  Äiá»u kiá»‡n `cus.Isactive = '1'` Ä‘áº·t á»Ÿ **WHERE** trĂªn báº£ng **LEFT JOIN** â‡’ **giáº¿t `left join`**:
        //     xe **khĂ´ng cĂ³** báº£n ghi khĂ¡ch tÆ°Æ¡ng á»©ng bá»‹ **loáº¡i háº³n** (NULL khĂ´ng thoáº£ `= '1'`). ÄĂºng tráº¡ng thĂ¡i
        //     **"cháº¿t cĂ³ Ä‘iá»u kiá»‡n"** cá»§a #414 â€” muá»‘n giá»¯ thĂ¬ pháº£i chuyá»ƒn Ä‘iá»u kiá»‡n lĂªn `ON`.
        //   â‡’ â‘¡ Má»i má»‡nh Ä‘á» lá»c chiáº¿n dá»‹ch (`cam.CamID`, `cam.CamNo`, `cam.CamName`, `cam.IsActive`) cÅ©ng náº±m á»Ÿ
        //     **WHERE** trĂªn báº£ng `cam` (LEFT JOIN) â‡’ khi ngÆ°á»i dĂ¹ng **cĂ³** chá»n chiáº¿n dá»‹ch thĂ¬ ba `left join`
        //     `cc`/`cam` **hoĂ¡ thĂ nh inner**; khi **khĂ´ng** chá»n thĂ¬ cĂ¢u tráº£ vá» **Má»ŒI XE** cá»§a Ä‘áº¡i lĂ½ â€” ká»ƒ cáº£ xe
        //     chÆ°a tá»«ng thuá»™c chiáº¿n dá»‹ch nĂ o. **Má»™t mĂ n, hai hĂ nh vi hoĂ n toĂ n khĂ¡c nhau** tuá»³ Ă´ lá»c.
        //
        // đŸ”´đŸ”´ **BA Má»†NH Äá»€ Äáº I LĂ DĂ™NG CHUNG Má»˜T BIáº¾N â€” VĂ€ CHĂNG `AND` Vá»I NHAU**
        //     `â€¦DealerCode**01**â€¦ = BuildClause("and", "**cam**.DealerCode", strDealerCodeConditionList, â€¦)`
        //     `â€¦DealerCode**02**â€¦ = BuildClause("and", "**cus**.DealerCode", strDealerCodeConditionList, â€¦)`
        //     `â€¦DealerCode**03**â€¦ = BuildClause("and", "**car**.DealerCode", strDealerCodeConditionList, â€¦)`
        //   â‡’ CĂ¹ng má»™t giĂ¡ trá»‹ Ă¡p cho **ba** báº£ng trong **cĂ¹ng má»™t `WHERE`** â‡’ **AND cáº£ ba**.
        //   đŸ“Œ Thoáº¡t nhĂ¬n giá»‘ng ca **#809** (`strContactDateConditionList` dĂ¹ng cho ba cá»™t) nhÆ°ng á»Ÿ #809 ba placeholder
        //     náº±m á»Ÿ **ba báº£ng táº¡m khĂ¡c nhau** nĂªn vĂ´ háº¡i; **á»Ÿ Ä‘Ă¢y chĂºng cĂ¹ng má»™t cĂ¢u** â‡’ **chiáº¿n dá»‹ch toĂ n quá»‘c**
        //     (`cam.DealerCode` lĂ  mĂ£ hĂ£ng/rá»—ng, khĂ¡c mĂ£ Ä‘áº¡i lĂ½) sáº½ **loáº¡i sáº¡ch** danh sĂ¡ch khĂ¡ch.
        //     â‡’ CĂ¹ng má»™t cĂ¡ch viáº¿t, **hai káº¿t cá»¥c khĂ¡c nhau** â€” pháº£i Ä‘á»c **vá»‹ trĂ­** placeholder, khĂ´ng chá»‰ Ä‘áº¿m sá»‘ láº§n dĂ¹ng biáº¿n.
        //
        // đŸ”´đŸ”´ **`CASE` TRáº NG THĂI KHĂ”NG CĂ“ `ELSE` â€” VĂ€ THá»¨ Tá»° NGÆ¯á»¢C TRá»°C GIĂC**
        //     `case cc.Status when '1' then N'ÄĂ£ liĂªn há»‡' when '2' then N'ChÆ°a liĂªn há»‡'`
        //     `                when '3' then N'KhĂ´ng liĂªn há»‡' end as NewStatus`
        //   â‡’ â‘  **KhĂ´ng `ELSE`** â‡’ tráº¡ng thĂ¡i ngoĂ i {1,2,3} â‡’ `NewStatus` = **NULL**; vĂ  xe khĂ´ng thuá»™c chiáº¿n dá»‹ch
        //     (`cc.Status` NULL) cÅ©ng ra **NULL** â‡’ hai nguyĂªn nhĂ¢n khĂ¡c háº³n nhau cho **cĂ¹ng má»™t Ă´ trá»‘ng**.
        //   â‡’ â‘¡ **`'1' = ÄĂ£ liĂªn há»‡`, `'2' = ChÆ°a liĂªn há»‡`** â€” **ngÆ°á»£c** thĂ³i quen (thÆ°á»ng `1` = chÆ°a lĂ m).
        //     Tra `TERP.Constants` **khĂ´ng** tháº¥y lá»›p háº±ng nĂ o cho tráº¡ng thĂ¡i `ser_camContact` â‡’ **ba chuá»—i nĂ y lĂ 
        //     literal viáº¿t tháº³ng trong SQL**, khĂ´ng cĂ³ háº±ng Ä‘á»ƒ Ä‘á»‘i chiáº¿u â‡’ nÆ¡i khĂ¡c ráº¥t dá»… hiá»ƒu ngÆ°á»£c.
        // đŸ”´ CĂ¢u thá»© nháº¥t `SELECT * FROM â€¦Ser_Campaign` â‡’ tráº£ toĂ n bá»™ cá»™t (há» #763).
        // đŸ“Œ Mini: `GET /api/campaigns/{camId}/customers` â€” giá»¯ **Ä‘Ăºng** ngá»¯ nghÄ©a `left join` (khĂ´ng giáº¿t báº±ng WHERE),
        //   **Ä‘áº¿m riĂªng** sá»‘ dĂ²ng mĂ  nguá»“n sáº½ loáº¡i, vĂ  tráº£ `statusText` **cĂ³ nhĂ¡nh máº·c Ä‘á»‹nh**.
        app.MapGet("/api/campaigns/{camId}/customers", async (string camId, AppDbContext db, ITenantContext t,
            string? dealerCode) =>
        {
            var cid = (camId ?? "").Trim();
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Where(c => dl.Length == 0 || c.DealerCode == dl)
                .Select(c => new { c.Id, c.CarID, c.CusID, c.PlateNo, c.FrameNo, c.TradeMark, c.DealerCode, c.FlagActive })
                .ToListAsync();
            var cusList = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CusCode, c.CusName, c.Mobile, c.Address, c.FlagActive }).ToListAsync();
            var cusMap = cusList.GroupBy(x => x.CusCode).ToDictionary(g => g.Key, g => g.First());
            var rows = cars.Select(c =>
            {
                cusMap.TryGetValue(c.CusID ?? "", out var cus);
                // Nguon dat cus.Isactive = 1 va car.isactive = 1 o WHERE tren bang LEFT JOIN => GIET left join.
                var sourceWouldDrop = cus == null || cus.FlagActive != "1" || c.FlagActive != "1";
                return new { c.CarID, c.PlateNo, c.FrameNo, c.TradeMark, c.DealerCode,
                    cusId = c.CusID, cusName = cus?.CusName, mobile = cus?.Mobile, address = cus?.Address,
                    sourceWouldDrop };
            }).ToList();
            return Results.Ok(new
            {
                camId = cid, dealerCode = dl.Length > 0 ? dl : null,
                count = rows.Count, items = rows,
                rowsSourceWouldDrop = rows.Count(r => r.sourceWouldDrop),
                statusTextMap = new { _1 = "ÄĂ£ liĂªn há»‡", _2 = "ChÆ°a liĂªn há»‡", _3 = "KhĂ´ng liĂªn há»‡", other = "(khong xac dinh)" },
                sourceBaseTableIsCarNotCampaign = "NGUON: FROM ser_car car LEFT JOIN ser_customer / ser_camContact / Ser_Campaign / ser_mst_model => BANG GOC la XE, khong phai chien dich. Khi nguoi dung KHONG chon chien dich thi cau tra ve MOI XE cua dai ly, ke ca xe chua tung thuoc chien dich nao; khi CO chon thi cac menh de tren cam.* nam o WHERE lam ba left join hoa thanh INNER => MOT MAN, HAI HANH VI hoan toan khac nhau tuy o loc",
                sourceWhereKillsLeftJoin = "and cus.Isactive = 1 va car.isactive = 1 dat o WHERE tren bang LEFT JOIN => GIET left join: xe khong co ban ghi khach tuong ung bi LOAI HAN (NULL khong thoa = 1). Dung trang thai CHET CO DIEU KIEN cua #414 â€” muon giu thi phai chuyen dieu kien len ON",
                threeDealerClausesShareOneVariable = "DealerCode01/02/03 deu dung strDealerCodeConditionList cho ba bang cam/cus/car trong CUNG MOT WHERE => AND ca ba. Thoat nhin giong #809 (mot bien cho ba cot) nhung o #809 ba placeholder nam o BA BANG TAM khac nhau nen vo hai; o day chung CUNG MOT CAU => chien dich TOAN QUOC (cam.DealerCode khac ma dai ly) se LOAI SACH danh sach khach. Cung mot cach viet, HAI ket cuc â€” phai doc VI TRI placeholder, khong chi dem so lan dung bien",
                sourceCaseHasNoElse = "case cc.Status when 1 then Da lien he when 2 then Chua lien he when 3 then Khong lien he end as NewStatus â€” KHONG co ELSE => trang thai ngoai {1,2,3} ra NULL; va xe khong thuoc chien dich (cc.Status NULL) cung ra NULL => HAI nguyen nhan khac han nhau cho CUNG MOT o trong",
                sourceStatusOrderIsCounterintuitive = "1 = Da lien he, 2 = Chua lien he â€” NGUOC thoi quen (thuong 1 = chua lam). Tra TERP.Constants KHONG thay lop hang nao cho trang thai ser_camContact => ba chuoi nay la LITERAL viet thang trong SQL, khong co hang de doi chieu => noi khac rat de hieu nguoc",
                sourceSelectsStar = "cau thu nhat SELECT * FROM ...Ser_Campaign => tra toan bo cot (ho #763)",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 836f094c KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPost("/api/stockins/import-partinstance", async (PartInstanceImportDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Lines ?? new List<PartInstanceImportLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "khong co dong nao de nhap" });
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var partCodes = lines.Select(l => (l.PartCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var locCodes = lines.Select(l => (l.LocationCode ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode))
                .Select(p => p.PartCode).ToListAsync();
            // Nguon loc them IsActive = Flag.Active trong CheckExistLocation â€” Mini giu dung.
            var locs = await db.SerMstLocations
                .Where(l => l.OrgId == t.OrgId && l.IsActive == "1" && l.LocationCode != null && locCodes.Contains(l.LocationCode))
                .Select(l => new { l.LocationCode, l.StockNo }).ToListAsync();
            var locMap = locs.GroupBy(x => x.LocationCode!).ToDictionary(g => g.Key, g => g.First().StockNo);
            var rows = lines.Select((l, i) =>
            {
                var pc = (l.PartCode ?? "").Trim();
                var lc = (l.LocationCode ?? "").Trim();
                var partOk = parts.Contains(pc);
                var locOk = locMap.ContainsKey(lc);
                var stockFromLocation = locOk ? locMap[lc] : null;
                var declared = (l.StockNo ?? "").Trim();
                return new
                {
                    rowIndex = i, partCode = pc, locationCode = lc,
                    partFound = partOk, locationFound = locOk,
                    stockNoDeclared = declared.Length > 0 ? declared : null,
                    stockNoFromLocation = stockFromLocation,
                    stockNoOverwritten = declared.Length > 0 && stockFromLocation != null && declared != stockFromLocation,
                    error = !partOk ? "Ser_Part_NotFound" : (!locOk ? "Ser_Location_NotFound" : null),
                };
            }).ToList();
            var bad = rows.Where(r => r.error != null).ToList();
            var overwritten = rows.Count(r => r.stockNoOverwritten);
            return Results.Ok(new
            {
                lineCount = rows.Count, invalidCount = bad.Count, invalid = bad,
                stockNoOverwrittenCount = overwritten, items = rows,
                canImport = bad.Count == 0,
                sourceAddsAndReadsSameColumn = "NGUON: trong cung mot khoi #region // Add ID fields, Columns.AddRange them cot STOCKNO roi vong lap doc chinh cot do (string strStockNo = row[STOCKNO].ToString()) va sau do GHI DE bang dtLocation.Rows[0][STOCKNO]. (1) Neu client CHUA co cot STOCKNO: cot vua them RONG nen strStockNo LUON RONG => bien chet. (2) Neu client DA co cot do: Columns.AddRange nem DuplicateNameException => toan bo lan nhap hong voi loi .NET tho",
                sourceOverwritesDeclaredStockNo = "trong CA HAI truong hop, gia tri cuoi cung ghi xuong la kho suy ra tu VI TRI (dtLocation.Rows[0][STOCKNO]) chu khong phai kho nguoi dung khai trong file => neu file nhap co cot kho thi gia tri do bi BO IM LANG. Mini GIU kho nguoi dung khai va BAO RO khi no khac kho suy tu vi tri (stockNoOverwritten)",
                newVariantOfOverwriteFamily = "bien the moi cua ho cot-bi-ghi-de: #813 (TempFileAttachment nhan hai kieu) va #821 (alEffectiveColumn tro nham cot) deu o tang GHI; ca nay o tang CHUAN BI DU LIEU DAU VAO",
                rows0IsSafeHere = "AM TINH (tranh lap bay #818 ve CHIEU kiem): CheckExistPart va CheckExistLocation deu nem khi KHONG tim thay (Ser_Part_NotFound / Ser_Location_NotFound, mau if (dt == null || dt.Rows.Count == 0) throw) => dtPart.Rows[0] / dtLocation.Rows[0] ngay sau do CO bao dam. Thuoc nhom 25 site co guard gian tiep cua #814, KHONG phai nhom 44 ca tran trui. CheckExistLocation con loc them IsActive = Flag.Active",
                sourceHardcodesTableName = "dsPartInstance.Tables[\"Ser_Inv_StockInDetail\"] â€” client gui sai ten bang thi dtPartInstance la NULL => NullReferenceException ngay o dong Columns.AddRange, KHONG guard",
                authorsOwnDoubtComment = "alParamsCoupleError = ProcessStockIn(_dbDealer, //Check lai â€” chu thich nghi ngo cua chinh tac gia; va ProcessStockIn chinh la duong nhap kho chinh da doc o #802 (guard so luong am song o ProcessSaveStockInPb, khong o day)",
                transactionModelIsConsistent = "AM TINH: bNeedTransaction_Main/WH/Dealer du ba, if (bIsWSMain) bNeedTransaction_Dealer = false (khuon #748), CommitSafety cho ca ba => khong thuoc nhom lech handle cua #803",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 414678c1 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/car-owner-join-sweep", () => Results.Ok(new
        {
            trigger = "khuon join ser_car ... on ro.CarID = car.CarID AND ro.CusID = car.CusID gap BA lan: #752 (DMSWROGet), #788 (thong ke dich vu), #834 (phieu giao viec)",
            joinSerCarSites = 390,
            ofWhichLeftJoin = 114,
            sitesWithOwnerCondition = 251,
            innerWithOwnerCondition = 201,
            leftWithOwnerCondition = 50,
            distinctFunctionsWithInner = 124,
            liveFunctionsWithInner = 59,
            liveExamples = new[] { "DMSWROGet (#752)", "Ser_AssignmentWork_Get + _ForTab (#834)",
                "Ser_App_GetStatusList / _01_New20201230 / _01_WH_New20201230 / _Get_New20190621 (lich hen)",
                "Ser_CustomerCare_GetNew / _All / hai ban _WH (cham soc khach)", "Ser_CustomerCareMace_Get",
                "Ser_ROInvoice_Get_New20230220 / _WH_New20220926 (hoa don)",
                "TAM ham Ser_ROWarrantyReportHTC_*_New20230417 (HTC/RLU/RLUU/OnlyOneROWID, ca _WH)",
                "Ser_CampaignDealerRpt(_WH)", "Ser_Customer_GetByJDPowerTerm_New20210618",
                "ba ham HTCMobileTVO_* (app di dong)" },
            consequence = "xe DOI CHU (ro.CusID = chu luc lap lenh khac car.CusID = chu hien tai) => dong BIEN MAT IM LANG khoi tat ca nhung man nay. MOT loi, 59 mat",
            functionsDoingItRight = new[] { "SerInsuranceDebitDetailGet(_WH) (#790)", "CarSv_Ser_CustomerCar_Get",
                "SerStockOutOrderGet / _GetQuote / _GetWH", "SerStockOutPaperRpt",
                "SerStockOutSearch / _New20180623 / _New20240115" },
            leftPatternExists = "khuon LEFT TON TAI va duoc dung co y thuc => 201 site INNER kia KHONG phai quy uoc nha",
            bothInOneFunction = "SerCusDebitDetailGet (Debit.cs) co CA HAI trong cung mot than: dong 1052 JOIN Ser_Car car (viet TRAN => INNER) va dong 1066 left join ser_car car; lap lai y het o 1210/1224; them 1383 left join ser_car car with(nolock) => trong CUNG MOT HAM, hai cau truy van cung noi ser_car nhung MOT CAU NUOT DONG, mot cau khong => hai bang ket qua cua cung mot man co PHAM VI DU LIEU KHAC NHAU",
            bareJoinIsInnerJoin = "JOIN viet tran chinh la INNER JOIN â€” da canh bao o #788, nay la bang chung thu hai rang no DE DOC LUOT",
            notOverclaimed = "59 la so ham LIVE CO KHUON do, khong phai 59 loi da chung minh â€” muc do anh huong tuy tan suat xe doi chu trong du lieu that, thu CHUA DO DUOC vi khong co DB",
        })).RequireAuthorization();

        app.MapGet("/api/assignmentworks/search", async (AppDbContext db, ITenantContext t,
            string? roId, string? roNo, string? dealerCode, int? skip, int? take) =>
        {
            var qy = db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId);
            var rid = (roId ?? "").Trim();
            if (rid.Length > 0) qy = qy.Where(x => x.ROID == rid);
            var rno = (roNo ?? "").Trim();
            if (rno.Length > 0) qy = qy.Where(x => x.RONo == rno);
            // #1467 Â§12: nguon Ser_AssignmentWork_Get loc that theo ro.DealerCode (join Ser_RO qua ROID) â€” tham so
            //   dealerCode o day truoc day NHAN vao nhung KHONG BAO GIO duoc ap dung (dieu kien bien mat, ho #410).
            var dc = (dealerCode ?? "").Trim();
            if (dc.Length > 0) qy = qy.Where(x => db.RepairOrders.Any(r => r.OrgId == t.OrgId && r.RONo == x.RONo && r.DealerCode == dc));
            var totalBeforeTop = await qy.CountAsync();
            var rows = await qy.OrderBy(x => x.Id).Skip(skip ?? 0).Take(Math.Min(take ?? 500, 2000))
                .Select(x => new { x.Id, x.ROID, x.RONo, x.WorkTypeStart, x.WorkTypeFinish,
                    x.SCCPlanStartDTime, x.SCCPlanFinishDTime, x.SCCActualStartDTime, x.SCCActualFinishDTime,
                    x.CreateDTime, x.CreateBy })
                .ToListAsync();
            var awIds = rows.Select(r => r.Id).ToList();
            var roNos = rows.Select(r => r.RONo).Distinct().ToList();
            var engs = await db.SerAssignmentWorkEngineers
                .Where(e => e.OrgId == t.OrgId && awIds.Contains(e.AssignmentWorkId)).AsNoTracking().ToListAsync();
            // Ba nguyen nhan mat dong cua nguon â€” Mini DEM thay vi bo im lang.
            var engineerNos = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId)
                .Select(e => e.EngineerNo).ToListAsync();
            var droppedEngineerNotInCatalog = engs.Count(e => !engineerNos.Contains(e.EngineerNo));
            var carPairs = await db.ServiceCars.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.CarID, c.CusID }).ToListAsync();
            var roList = await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                .Select(r => new { r.RONo, r.CarID, r.CusID }).ToListAsync();
            var carSet = carPairs.Where(c => c.CarID != null).Select(c => c.CarID + "|" + (c.CusID ?? "")).ToHashSet();
            var droppedCarOwnerChanged = roList.Count(r => r.CarID != null && !carSet.Contains(r.CarID + "|" + (r.CusID ?? "")));
            return Results.Ok(new
            {
                count = rows.Count, items = rows, engineerRowCount = engs.Count,
                totalBeforeTop, skip = skip ?? 0, take = Math.Min(take ?? 500, 2000),
                rowsSourceWouldCutOff = Math.Max(0, totalBeforeTop - 500),
                droppedEngineerNotInCatalog, droppedCarOwnerChanged,
                sourceTopFiveHundredWithoutOrderBy = "select top 500 ... INTO #tmpsaw KHONG co ORDER BY (#415): qua 500 phieu thi cat 500 dong BAT KY, va vi la SELECT ... INTO nen them ORDER BY cung VO NGHIA. Ban web KHONG co tham so phan trang de lay phan con lai (ban _ForTab thi CO)",
                sourceInnerJoinCarByOwner = "inner join ser_car car on ro.CarID=car.CarID AND ro.CusID=car.CusID AND ro.DealerCode=car.DealerCode => xe DOI CHU thi ro.CusID (chu luc lap lenh) khac car.CusID (chu hien tai) => phieu giao viec BIEN MAT khoi man tra. Khuon da bat o #752 va #788 â€” lan thu BA",
                sourceInnerJoinEngineerChainsWith819 = "cau thu ba: from Ser_AssignmentWorkEngineer sawe inner join #tmpsaw ... INNER JOIN Ser_Engineer se on sawe.EngineerID = se.EngineerID => ky thuat vien bi XOA khoi danh muc thi dong phan cong bien mat. Ma #819 da chung minh SerEngineerDelete XOA CUNG (delete from Ser_Engineer), guard duy nhat la CheckExistEngineer (ton tai), KHONG kiem rang buoc => CHUOI NHAN QUA HOAN CHINH: xoa KTV => inner join nuot dong => phieu giao viec mat nguoi thuc hien ma KHONG co loi nao bao",
                secondPairOfWriteGuardAndReadJoin = "day la cap (dau ghi thieu guard + dau doc dung inner join) thu HAI, sau cap Ser_Mst_Service_Delete <-> #788 â€” o do dau ghi CO guard nen hai dau khop (xem #825)",
                sourceDealerFilterIsBareVariable = "zzzzClauseWhere_strDealerCode dung bien TRAN â€” dung 161 site da dem o #833 => loc dai ly chi song neu client tu ghep toan tu",
                sourceJoinsAcrossTwoDatabases = "Ser_AssignmentWork va Ser_AssignmentWorkEngineer doc tu [@strDBName_CommonCenter] con Ser_RO / ser_car / Ser_Engineer doc CUC BO => mot cau inner join bac qua HAI CSDL",
                tabletVersionIsRicherThanWeb = "AM TINH â€” NGUOC khuon #794/#796: ban _ForTab co PHAN TRANG (strFt_RecordStart/strFt_RecordCount) va SAU bo loc ma ban web khong co (strROCreator, strROCreatedBy, strEngineerID, strROStatusList, strWorkTypeStart, strWorkTypeFinish), lai co 2 Raise trong khi ban web co 0",
                tabletUsesConvertNotTryParse = "ban _ForTab dung Convert.ToInt64(strFt_RecordStart) â€” khong TryParse => chuoi rong/chu nem FormatException THO (khuon #802)",
                leftJoinsAreSafe = "AM TINH: left join Ser_MST_Model va left join Ser_GroupRepair => khong nuot dong khi thieu model / nhom tho",
                twoMachinesVerified = "md5 chuan hoa Ser_AssignmentWork_Get tren may 150 = 6d69608a KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/buildclause-missing-operator-sweep", () => Results.Ok(new
        {
            trigger = "#832 chung minh bang ma nguon: CommonUtils/DataUtils.cs:1074 BuildClause tra chuoi RONG neu gia tri khong bat dau bang toan tu (#410)",
            buildClauseSites = 1812,
            buildClauseConditionListSites = 579,
            contractRevealedByNaming = "dai da so doi so thu ba mang hau to â€¦ConditionList (strDealerCodeConditionList 226, strStatusConditionList 83, strROIDConditionList 66, strPlateNoConditionList 59, strFrameNoConditionList 47, strCreatedDateConditionList 47...) => hau to do CHINH LA loi hua chuoi da mang toan tu. Va 17 site viet thang \"=\" + strDealerCode â€” cach chac chan dung",
            sitesUsingBareVariable = 161,
            topBareVariables = new[] { "strCheckInDate 29", "strDealerCode 13", "strROExpenseType 8", "strCusName 8",
                "strCreator 7", "strRemark 6", "strAppDateTime 6", "strUserCode 4", "strPartId 4", "strPartCode 4",
                "strModel 4", "strIsDebit 4", "strSupplierID 3", "strRoNo 3" },
            notOverclaimed = "KHONG ket luan ca 161 deu hong: nhieu man co the luon gui kem dau =. Day la BE MAT RUI RO da dinh luong, va viec loc co song hay khong phu thuoc hoan toan vao client tu ghep toan tu â€” ma TEN THAM SO khong he noi ra dieu do",
            verifiedLiveCases = new[]
            {
                "SerQuotePartRpt (#832): t.DealerCode VA t.QuoteID deu tran; WS truyen thang gia tri client",
                "Ser_AssignmentWork_Get (AssignmentOfWork.cs:2016, WS goi 1): BuildClause(and, ro.DealerCode, strDealerCode, ...) â€” man GIAO VIEC, cung rui ro ro cheo dai ly",
                "Email_SendEmail_Get (SendMail.cs:698, WS goi 1): y het",
            },
            excludedDeadCase = "BuildGetAverageCost01xxx (Inventory.Stock.cs:3833) cung trong danh sach nhung WS goi 0 â€” dung khuon hau to xxx CHET (#802) nen LOAI",
            variableNameContradictsItsValue = "Inventory.Stock.cs:3833 va SendMail.cs:698 dat ten bien la zzzzClauseWhereDealerCodeConditionList = SqlUtils.BuildClause(and, t.DealerCode, strDealerCode, ...) => TEN BIEN hua ConditionList (co toan tu) nhung GIA TRI truyen vao la bien TRAN. Nguoi doc sau se tin ten bien va bo qua. Day la ten-noi-doi o CAP BIEN CUC BO, khac cac ca truoc (ten ham / ten cot)",
            mislabeledErrorParam = "BizCarSv.Service.RO.cs:57 viet , \"strCheckInDate\", strFrameNoList trong alParamsCoupleError => nhat ky loi ghi SO KHUNG duoi nhan NGAY TIEP NHAN (ho #741/#744)",
            sweepRule = "grep -noE SqlUtils.BuildClause\\([^;]{0,200} roi lay DOI SO THU BA; neu la bien str* KHONG co hau to ConditionList/List/Pattern va KHONG bat dau bang \"=\" + => NGHI NGAY, roi loc tiep bang LIVE/CHET (#820) truoc khi bao",
        })).RequireAuthorization();

        app.MapGet("/api/partquotes/part-report", async (AppDbContext db, ITenantContext t,
            string? dealerCode, string? quoteNo) =>
        {
            var all = await db.PartQuotes.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var qn = (quoteNo ?? "").Trim();
            var heads = all.Where(x => qn.Length == 0 || x.QuoteNo == qn).ToList();
            var ids = heads.Select(h => h.Id).ToList();
            var lines = await db.PartQuoteLines
                .Where(l => l.OrgId == t.OrgId && ids.Contains(l.PartQuoteId)).AsNoTracking().ToListAsync();
            var rows = lines.Select(l =>
            {
                var head = heads.First(h => h.Id == l.PartQuoteId);
                // Cong thuc nguon: Qty*Price*Factor + Qty*Price*0.01*VAT*Factor
                var beforeVat = l.Quantity * l.UnitPrice * l.Factor;
                var amount = beforeVat + l.Quantity * l.UnitPrice * 0.01m * l.Vat * l.Factor;
                return new { head.QuoteNo, head.CusId, head.CusName, head.Mobile, l.PartCode, l.PartName,
                    l.Unit, l.Quantity, l.UnitPrice, l.Vat, l.Factor,
                    amountBeforeVat = beforeVat, amount };
            }).ToList();
            return Results.Ok(new
            {
                count = rows.Count, items = rows,
                quoteHeadCount = heads.Count, quoteHeadCountIgnoringFilter = all.Count,
                headsSourceWouldReturnExtra = all.Count - heads.Count,
                sourceFiltersVanishSilently = "BUG THAT: ham goi BuildClause(and, t.DealerCode, strDealerCode, @p, ...) va BuildClause(and, t.QuoteID, strQuoteID, ...) â€” KHONG co tien to toan tu. Doc CommonUtils/DataUtils.cs:1074: BuildClause chi dat nCase khi chuoi BAT DAU BANG =, !=, >=, <=, LIKE, NOT LIKE, IS NULL, IS NOT NULL, IN, NOT IN. Khong khop thi nCase giu 0 => khong nhanh if nao chay => strbdResult rong => if (strbdResult.Length < 1) return \"\" => DIEU KIEN BIEN MAT IM LANG",
                consequenceCrossDealer = "client gui D01 (ma dai ly thuan) thi CA HAI menh de bien mat => bao cao tra ve TAT CA bao gia cua MOI dai ly. Chi khi client tu gui =D01 moi loc",
                wsPassesRawValue = "WSCarSv.asmx.cs:20645 truyen THANG strDealerCode/strQuoteID tu client xuong, KHONG them toan tu => viec loc phu thuoc vao HOP DONG NGAM rang client tu ghep dau =",
                fifthMechanismOfCrossDealerLeak = "co che thu NAM cua chuoi ro du lieu cheo dai ly (#761/#764/#765/#828): tham so CO vao BuildClause nhung THIEU TOAN TU nen bi ham do nuot. Day cung la BANG CHUNG MA NGUON cho #410",
                columnNameLies = "isnull(cus.Tel, cus.mobile) cusMobile â€” cot ten mobile nhung UU TIEN Tel (dien thoai ban), chi roi ve mobile khi Tel NULL; ma cus.Mobile CUNG duoc tra rieng => hai cot cung noi ve dien thoai, mot cai mang ten SAI",
                creatorNameLostIfUserMoved = "left join sys_user su on t.Creator = su.UserCode AND t.DealerCode = su.DealerCode (doc tu CommonCenter) â€” la LEFT join nen khong nuot dong, nhung nguoi tao bao gia da CHUYEN DAI LY thi UserName tra ve RONG",
                amountFormulaIsCorrect = "AM TINH: Amount = Qty*Price*Factor + Qty*Price*0.01*VAT*Factor = Qty*Price*Factor*(1 + VAT/100) => VAT tinh tren gia DA nhan he so, dung y; va 0.01*VAT la NHAN so thuc nen KHONG dinh bay chia nguyen VAT/100 cua #408. Chu thich nguyen van canh hai dong do: -------20121226 - issue 813",
                sourceSelectsStar = "SELECT t.* hai lan + select * from #tbl_Inv_Quote => tra toan bo cot (ho #763)",
                tempTableDropOrderIsFine = "AM TINH: drop table #tbl_Inv_Quote o cuoi, va select lay du lieu TRUOC khi drop => dung thu tu",
                lastFunctionInFileTrap = "day la HAM CUOI FILE => phai dung nhanh du phong [ -z $E ] && E=$((L+1)) khi trich, neu khong md5 ra d41d8cd9 (md5 chuoi rong) â€” dung bay C0-310. Lan nay da vap va tu sua ngay",
                twoMachinesVerified = "Inventory.Quote.cs 2151 dong tren CA HAI may; md5 chuan hoa tren 150 = 936def49 KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/dead-parameter-sweep", () => Results.Ok(new
        {
            trigger = "#806 (strROIDList sai toan tu), #808 (strModelCodeList bake nham bien), #827 (strStatus khong vao SQL)",
            method = "voi moi public DataSet, doc TRON chu ky nhieu dong (toi dau dong ngoac dong), lay tap tham so str*, roi dem so lan xuat hien trong THAN; bang 0 => ung vien",
            rawCandidates = 2532,
            afterDroppingInfraParams = 53,
            afterDroppingFosAndRegexNoise = 24,
            afterDroppingCommentedOutParams = 18,
            commentedOutNotDead = new[] { "CarSv_SerCarUpdate_KeyPlateNo/_KeyVIN/CarSv_Ser_CustomerCar_SalesCreate_New20180622/_MBSCreate: strPrjCode",
                "SerStockInStatusUpdateToFinishedAdjustment: strIsAdjustment", "SerROToRepaireStatus: strTotalActHours (//, string strTotalActHours)" },
            rbacGroup = "strDealerCodeList CHET o BA ham System.cs: Ser_SysGetPartner, Ser_SysGetObjectType, Ser_SysGetMapSysUserSysObjectForCurrentUser => o loc DAI LY khong bao gio vao SQL => ba man he thong tra ve TOAN BO doi tac / loai doi tuong / anh xa nguoi dung-doi tuong. Noi chuoi #761/#764/#765 (ro du lieu cheo dai ly o tang phan quyen) â€” CO CHE THU TU: tham so loc chet ngay o biz",
            sharePartCreate = "SP_SharePartCreate (PartOrder.cs) bo BON tham so vo huong: strCreatedDate, strCreatedBy, strPartID, strQuantityShare â€” du lieu that lay HOAN TOAN tu DataSet dsSPDetail => client gui strPartID/strQuantityShare ma khong gui dsSPDetail thi KHONG TAO GI; strCreatedBy/strCreatedDate gui len cung khong duoc dung",
            partOrderCreatorFilter = "Ser_Part_OrderGet_StatusList (PartOrder.cs) VA Ser_Part_OrderGet_StatusList_WH (WH.cs) deu co strOrderCreatorCodeConditionList khong vao than => o NGUOI TAO DON vo tac dung o CA dai ly lan kho. Cap _WH LECH GIONG NHAU â€” khac #801 (mot ban dung mot ban sai)",
            warrantyReportGroup = "Ser_ROWarrantyReport_Create_20230220 va _Update_V2_New20230220 bo strModelID; Ser_ROWarrantyReport_ItemStatus_Update va _V2 bo strROID. strModelID nam dung trong 13 cot chup anh ma #798 phat hien ban _20230220 them vao => cot CO trong danh sach ghi nhung GIA TRI lay tu noi khac, khong phai tham so",
            remainingFive = new[] { "Ser_Inv_Quote_Create: strIsActive", "SerAverageCost: strPartId", "Ser_Inv_StockIn_Save: strOrderPartId",
                "SerStockOutStatusUpdateToFinished: strOldStockOutID", "SerROHistoryGet: strStatus (#827)" },
            needsReading = "SerAverageCost bo strPartId dang soi nhat: GIA VON BINH QUAN ma khong nhan ma phu tung thi tinh cho CAI GI? Chua doc than ham => CAN DOC TIEP, khong ket luan",
            measurementLesson = "khuon nay can BA tang loc (tham so ha tang / nhieu regex / THAM SO DA COMMENT trong chu ky). Tho 2532 -> loc du 18. Rieng tang da-comment loai 6/24 â€” bo qua se bao oan 25%",
        })).RequireAuthorization();

        app.MapGet("/api/rohistories", async (AppDbContext db, ITenantContext t, string? roId, string? status) =>
        {
            var qy = db.RoHistories.Where(x => x.OrgId == t.OrgId);
            var rid = (roId ?? "").Trim();
            if (rid.Length > 0) qy = qy.Where(x => x.ROID == rid);
            // Nguon hard-code in(REJ) va BO QUA tham so strStatus â€” Mini dung tham so that.
            var st = (status ?? "").Trim();
            var appliedStatus = st.Length > 0 ? st : "REJ";
            var rows = await qy.Where(x => x.Status == appliedStatus)
                .OrderByDescending(x => x.LogLUDateTime)
                .Select(x => new { x.Id, x.ROHID, x.ROID, x.Status, x.Reason, x.LogLUDateTime, x.LogLUBy })
                .Take(1000).ToListAsync();
            var allStatusCount = await qy.CountAsync();
            return Results.Ok(new
            {
                count = rows.Count, items = rows, roId = rid.Length > 0 ? rid : null,
                appliedStatus, rowCountIgnoringStatus = allStatusCount,
                rowsSourceWouldHide = allStatusCount - rows.Count,
                sourceIgnoresStatusParameter = "NGUON: chu ky nhan string strStatus nhung SQL viet cung AND td.Status in(REJ); grep -c strStatus tren TRON than ham = 1 â€” dung MOT lan, o CHU KY. No khong vao alParamsCoupleError, khong vao BuildClause, khong vao Replace => man lich su lenh sua chua CHI tra ve ban ghi bi TU CHOI, bat ke nguoi dung chon trang thai nao",
                rejConstantValue = "REJ = TConst.Ser_RO_Stage.RejectRO; chu thich nguyen van o Const.Main.cs:179 la // Huy // Lap lenh sua chua (HAI loi chu thich dinh nhau, da ghi o #815)",
                differsFrom806 = "khac #806 (strROIDList CO vao SQL nhung sai toan tu =): o day tham so KHONG vao SQL chut nao",
                sourceConcatenatesOperator = "BuildClause(and, td.ROID, \"=\" + strROID, @p, ref alParamsCoupleSql) â€” noi toan tu vao gia tri (ho #779): strROID rong thi doi so thanh chuoi = chu khong phai rong",
                sourceSelectsStar = "select * => keo toan bo cot cua Ser_ROHistory ve client (ho #763)",
                sourceReadsAnotherDbByFullName = "[@strDBName_CommonCenter].[dbo].Ser_ROHistory voi @strDBName_CommonCenter <- _strConfig_DBName_Main (TEN HANG NOI DOI, lan thu BAY sau #745/#750/#763/#768/#779/#790) trong khi handle la _dbDealer",
                sourceOpensTransactionForReadOnly = "bNeedTransaction_Dealer = true + RollbackSafety(_dbDealer) cho ham CHI DOC (khuon #803)",
                sourceHasNoGuardByNature = "AM TINH (#403): Raise=0 va KHONG co #region Check â€” ham thuan doc, dung ban chat",
                needsVerification = "CAN XAC MINH: Ser_RO_Delete (Service01.cs:5763) xoa Ser_ROServiceItemsEngineer bang inner join on t.EngineerID = q.EngineerID and t.ItemID = q.ItemID â€” KHONG co ROID trong dieu kien join. Neu cung cap (EngineerID, ItemID) xuat hien o RO khac thi XOA NHAM. Chua co DB de do tinh duy nhat cua ItemID => KHONG ket luan",
                miniModelNote = "Mini CHUA biet du cot cua Ser_ROHistory (nguon dung select *); entity RoHistory chi giu khoa doc duoc tu Ser_RO_Delete: ROHID + ROID, cong Status/Reason/LogLU*",
            });
        }).RequireAuthorization();


        app.MapPost("/api/rohistories", async (RoHistoryDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rohid = (dto.ROHID ?? "").Trim();
            if (rohid.Length == 0) return Results.BadRequest(new { error = "Chua nhap ROHID" });
            var row = await db.RoHistories.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROHID == rohid);
            if (row is null) { row = new RoHistory { OrgId = t.OrgId, ROHID = rohid }; db.RoHistories.Add(row); }
            row.ROID = (dto.ROID ?? row.ROID ?? "").Trim();
            row.Status = string.IsNullOrWhiteSpace(dto.Status) ? row.Status : dto.Status!.Trim();
            if (dto.Reason != null) row.Reason = dto.Reason;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = dto.LogLUBy;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROHID, row.ROID, row.Status, row.Reason, row.LogLUDateTime });
        }).RequireAuthorization();


        // ===== đŸ”´ #957 `Ser_ROHistory_Create` (LIVE â€” companion-scan #400 trong CĂ™NG FILE `Service01.cs:13280`) =====
        // Nguá»“n qua helper `InsertToROHistory` (`:13223`): LUĂ”N CHĂˆN DĂ’NG Má»I vĂ o `Ser_ROHistory` (ROHID sinh bá»Ÿi
        //   `select @@Identity`), ghi `ROID`/`Status`/`HistoryDate`/`UserCode`/`Note`, rá»“i nhĂ¢n báº£n dĂ²ng vá»«a chĂ¨n
        //   sang `_dbWH` (Data WH â€” khĂ´ng mĂ´ phá»ng, Mini khĂ´ng cĂ³ kho tĂ¡ch biá»‡t).
        // đŸ”´ KHĂC Háº²N `POST /api/rohistories` á» TRĂN (Ä‘Ă£ port cho má»™t hĂ m khĂ¡c â€” UPSERT theo `ROHID` cĂ³ sáºµn, dĂ¹ng
        //   cho viá»‡c Sá»¬A má»™t dĂ²ng lá»‹ch sá»­ Ä‘Ă£ cĂ³): hĂ m nĂ y KHĂ”NG nháº­n ROHID Ä‘áº§u vĂ o, má»—i láº§n gá»i luĂ´n táº¡o THĂM Má»˜T
        //   DĂ’NG Má»I â€” Ä‘Ăºng ngá»¯ nghÄ©a "ghi log", khĂ´ng pháº£i "cáº­p nháº­t tráº¡ng thĂ¡i hiá»‡n táº¡i".
        // XĂ¡c nháº­n LIVE: `_biz.Ser_ROHistory_Create(` cĂ³ á»Ÿ `HTCWSCarSv/WSCarSv.asmx.cs:11227`; Ä‘á»“ng thá»i cĂ³ DbService
        //   wrapper `TERP.HTCServiceClient/DbServices/SerROService.cs:1001` (cá»•ng Ä‘á»‘i tĂ¡c, khĂ´ng tháº¥y caller WinForm).
        // â ï¸ Entity `RoHistory` (Mini) khĂ´ng cĂ³ cá»™t `UserCode`/`Note`/`HistoryDate` riĂªng â€” tĂ¡i dĂ¹ng Ä‘Ăºng khuĂ´n hai
        //   cá»™t Ä‘Ă£ cĂ³ (`LogLUBy`â†”UserCode, `Reason`â†”Note) nhÆ° dĂ²ng port trÆ°á»›c; `LogLUDateTime` nháº­n `HistoryDate`
        //   náº¿u parse Ä‘Æ°á»£c, khĂ´ng thĂ¬ dĂ¹ng giá» há»‡ thá»‘ng (nguá»“n ghi tháº³ng chuá»—i tham sá»‘, khĂ´ng cĂ³ Ä‘á»‹nh dáº¡ng báº¯t buá»™c).
        // đŸ”´ Mini khĂ´ng cĂ³ IDENTITY tá»± tÄƒng dĂ¹ng chung â€” sinh `ROHID` báº±ng GUID rĂºt gá»n Ä‘á»ƒ Ä‘áº£m báº£o DUY NHáº¤T,
        //   khĂ¡c nguá»“n (sá»‘ nguyĂªn tÄƒng dáº§n) nhÆ°ng giá»¯ Ä‘Ăºng ngá»¯ nghÄ©a "khoĂ¡ má»›i cho má»—i láº§n chĂ¨n".
        app.MapPost("/api/repairorders/history-log", async (RoHistoryCreateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var roid = (dto.ROID ?? "").Trim();
            if (roid.Length == 0) return Results.BadRequest(new { error = "Cáº§n ROID." });
            var status = (dto.Status ?? "").Trim();
            DateTime? historyDate = DateTime.TryParse(dto.HistoryDate, out var hd) ? hd : null;
            var row = new RoHistory
            {
                OrgId = t.OrgId,
                ROHID = Guid.NewGuid().ToString("N").Substring(0, 12),
                ROID = roid,
                Status = status,
                Reason = dto.Note,
                LogLUBy = dto.UserCode,
                LogLUDateTime = historyDate ?? DateTime.Now,
            };
            db.RoHistories.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ROHID, row.ROID, row.Status, note = row.Reason, userCode = row.LogLUBy, row.LogLUDateTime,
                alwaysInsertsNewRowNote = "Khac /api/rohistories (upsert theo ROHID) - moi lan goi day LUON la MOT dong lich su moi, dung nhu nguon." });
        }).RequireAuthorization();


        app.MapGet("/api/_meta/delete-guard-sweep", () => Results.Ok(new
        {
            trigger = "khuon Delete khong kiem rang buoc gap BA lan: #818 (co guard), #819 (khong), #824 (khong)",
            deleteFunctionsCalledByAllThreePaths = 60,
            declarationsFound = 56,
            withAtLeastOneRaise = 24,
            withZeroRaiseAndZeroCheck = 16,
            zeroGuardList = new[] { "Email_ConfigSendAuto_Delete", "Email_Config_Delete", "Email_SendEmailAutoTemp_Delete",
                "Email_TempEmail_Delete", "JDPowerTerm_Delete", "Mst_BOM_Delete", "Mst_DeliveryLocation_Delete",
                "Mst_Param_Delete", "SerCustomerGroupDelete", "SerInsuranceDelete", "Ser_CustomerCareBth_Delete",
                "Ser_Email_Attachment_Delete", "Ser_MST_PartGroup_Delete", "Ser_MST_ROWarrantyWork_Delete_Dealer",
                "Ser_Mst_Service_Delete", "Ser_ReceptionF_Delete_New20180921" },
            silentGuardDiscovery = "Ser_Mst_Service_Delete (Service.cs:1613-1814 md5 ad306357) co Raise=0 va Check*=0 nhung MO RA thi CO #region // Check tra BA bang (ser_mst_Service -> #tbl_Temp, Ser_ROServiceItems, Ser_ServicePackageServiceItems) roi if (ca hai rong) { delete } => GUARD CO THAT va dung nghiep vu",
            silentGuardIsItsOwnShape = "NHUNG do la GUARD IM LANG: neu CO rang buoc thi ham CHI KHONG XOA â€” khong Raise, khong tra ma loi, khong bao gi => nguoi dung bam Xoa, he thong im lang khong lam gi, TUONG DA XOA. Day la dang RIENG, khac han tam dang guard-vang-mat da ghi (#728/#736/#743/#747/#760/#774): guard HIEN DIEN va CHAY DUNG, chi KHONG PHAN HOI",
            measurementConsequence = "Raise=0 + Check*=0 KHONG ket luan duoc gi â€” phai MO RA DOC. Trong 16 ham tren, it nhat MOT cai la guard-im-lang chu khong phai khong-guard",
            functionsDoingItRight = new[] { "Ser_Mst_Part_Delete -> Ser_Part_NotDelete", "CheckStockOutForDelete -> Ser_Inv_StockOut_NotDelete",
                "Blt_Bullentin_Delete -> Blt_Bulletin_NotDelete (sai chinh ta Bullentin o TEN HAM)", "Ser_Inv_Quote_Delete -> Ser_Inv_Quote_SOONotDelete",
                "SerSupplierDelete -> Ser_Inv_StockIn_Exist_NotDelete_Supplier (#818)", "Ser_Inv_Stock_NotDeleteOnlyOneStock",
                "Ser_ReceptionF_DeleteX_ExistRONotDeleter (sai chinh ta NotDeleter)", "Ser_WarrantyReport_NotDelete_Accept", "Ser_WarrantyReport_NotDelete_Sent" },
            notAllLayerIsMissingIt = "co han mot quy uoc dat ten ma loi cho viec nay (9 ma *NotDelete*) => KHONG phai ca tang deu thieu",
            causalChainWith788 = "#788 ghi Ser_RO_Statistic_Service_ByGroup dung INNER JOIN Ser_Mst_Service => dich vu bi xoa khoi danh muc thi dong RO bien mat khoi thong ke, IM LANG. Nay thay dau kia: Ser_Mst_Service_Delete CO chan xoa khi con Ser_ROServiceItems => HAI DAU KHOP NHAU, du lieu cu kho roi vao canh do â€” TRU KHI ai xoa thang bang SQL hoac Ser_ROServiceItems da bi don truoc",
        })).RequireAuthorization();

        app.MapPut("/api/insurances/{insNo}", async (string insNo, InsuranceEditDto dto,
            AppDbContext db, ITenantContext t, string? dealerCode, string? partnerUserCode) =>
        {
            var no = (insNo ?? "").Trim();
            // #1008: InsNo chi duy nhat TRONG CUNG dai ly â€” them dealerCode de phan biet khi hai dai ly cung ma.
            var dl = dealerCode?.Trim().ToUpperInvariant();
            var row = await db.ServiceInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == no && (dl == null || x.DealerCode == dl));
            if (row is null) return Results.NotFound(new { error = "Ser_Insurance_NotExist", insNo = no });
            var newNo = (dto.InsNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                var dup = await db.ServiceInsurances.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.InsNo == newNo && x.DealerCode == row.DealerCode);
                if (dup) return Results.Conflict(new { error = "Ser_Insurance_Exist", insNo = newNo });
                row.InsNo = newNo;
            }
            if (!string.IsNullOrWhiteSpace(dto.InsVieName)) row.InsVieName = dto.InsVieName!;
            if (dto.InsEngName != null) row.InsEngName = dto.InsEngName;
            if (!string.IsNullOrWhiteSpace(dto.Address)) row.Address = dto.Address!;
            if (dto.Email != null) row.Email = dto.Email;
            if (dto.Telephone != null) row.Telephone = dto.Telephone;
            if (dto.Taxcode != null) row.Taxcode = dto.Taxcode;
            // #1007 SUA BUG THAT: nguon SerInsuranceUpdate ghi CA Fax/Website/Description VO DIEU KIEN
            // (Service.cs:8371-8473) â€” ca ba cot da co tren entity ServiceInsurance va duoc POST /api/insurances
            // ghi khi TAO MOI, nhung PUT (sua) chua tung doc chung â€” cung ho bug #1005/#1006.
            if (dto.Fax != null) row.Fax = dto.Fax;
            if (dto.Website != null) row.Website = dto.Website;
            if (dto.Description != null) row.Description = dto.Description;
            if (!string.IsNullOrWhiteSpace(dto.Status)) row.Status = dto.Status!;
            // #1078: SerInsuranceUpdate (Service.cs:9146) chi ghi LogLUDateTime/LogLUBy khi SUA (KHONG dong CreatedDate/CreatedBy nhu #1077).
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.InsNo, row.InsVieName, row.Address, row.Status, row.Fax, row.Website, row.Description, row.DealerCode,
                sourceGuardScopesAreConsistent = "AM TINH (doi chung voi #818): checkCreateExistSerIns va checkExistSerIns deu tra GetTableContents(..., InsNo, =, ..., DealerCode, =, ..., IsActive, =, 1) â€” CUNG IsActive = 1 cung; chi khac CHIEU kiem (Exist khi tim thay vs NotExist khi khong tim thay) => dung khuon cap create/update (#404), KHONG lap lai loi lech pham vi cua SerSupplier* (#818)",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/insurances/{insNo}", async (string insNo, AppDbContext db, ITenantContext t,
            bool? confirmCascade) =>
        {
            var no = (insNo ?? "").Trim();
            var row = await db.ServiceInsurances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InsNo == no);
            if (row is null)
            {
                // Nguon KHONG kiem ton tai: delete khop 0 dong => IM LANG THANH CONG.
                return Results.NotFound(new { error = "Ser_Insurance_NotExist", insNo = no,
                    sourceWouldSilentlySucceed = true });
            }
            var cusCount = await db.ServiceInsuranceCustomers.CountAsync(x => x.OrgId == t.OrgId && x.ServiceInsuranceId == row.Id);
            if (cusCount > 0 && confirmCascade != true)
            {
                return Results.Conflict(new
                {
                    error = "xoa hang bao hiem se xoa luon danh sach khach hang da mua",
                    insNo = no, customerRowsToDelete = cusCount,
                    hint = "goi lai voi confirmCascade=true neu that su muon xoa",
                    sourceCascadesSilently = true,
                });
            }
            var cus = await db.ServiceInsuranceCustomers.Where(x => x.OrgId == t.OrgId && x.ServiceInsuranceId == row.Id).ToListAsync();
            db.ServiceInsuranceCustomers.RemoveRange(cus);
            db.ServiceInsurances.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                insNo = no, deletedCustomerRows = cus.Count,
                sourceDeleteHasNoGuardAtAll = "AP #403 â€” trich TRON danh sach region cua SerInsuranceDelete: #region // temp, #region // Init:, #region // Save data â€” KHONG co #region Check; CMyException.Raise = 0, this.Check* = 0, my*_Check* = 0 => KHONG guard that",
                sourceDeletesCascadeManually = "than ham la HAI cau delete lien nhau: delete from Ser_InsuranceCustomer where InsNo = @InsNo and DealerCode = @DealerCode; roi delete from Ser_Insurance ... â€” chay tren BA CSDL (_dbMain.ExecQuery, _dbWH.ExecQuery, _dbDealer.ExecQuery) => xoa mot hang bao hiem la xoa luon TOAN BO danh sach khach hang da mua, khong dem khong canh bao",
                sourceDeleteSkipsExistenceCheck = "Update CO checkExistSerIns nhung Delete KHONG => xoa ma khong co that thi delete khop 0 dong va IM LANG THANH CONG",
                sourceDeleteSkipsDebtCheck = "#790 da doc SerInsuranceDebitDetailGet â€” CO cong no bao hiem (Ser_CusDebit + Ser_Payment voi PaymentType = 2) => xoa hang de lai dong cong no MO COI",
                comparedToEngineerDelete = "cung khuon SerEngineerDelete (#819, cung khong kiem rang buoc) nhung NANG HON: o day thieu CA guard ton tai LAN guard rang buoc, VA co cascade",
                execQueryRunsDelete = "AM TINH: ExecQuery chay cau delete â€” lai dung #742 (ExecQuery KHONG read-only)",
                twoMachinesVerified = "md5 chuan hoa SerInsuranceDelete tren may 150 = 30a4282d KHOP laptop (Service.cs 19588 dong ca hai may, do o #819)",
            });
        }).RequireAuthorization();

        app.MapPut("/api/stockouts/{stockOutId}/edit", async (long stockOutId, StockOutEditDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var so = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == stockOutId);
            if (so == null) return Results.NotFound(new { error = "khong tim thay phieu xuat" });
            var cur = (so.Status ?? "").Trim();
            var next = (dto.Status ?? "").Trim();
            var statusChanged = next.Length > 0 && next != cur;
            if (statusChanged)
            {
                // Nguon o nhanh nay KHONG goi UpdateStockOutStatus nen KHONG co guard â€” Mini them, theo may trang thai #816.
                var ok = (cur == "1" && next == "2") || (cur == "2" && (next == "3" || next == "1"));
                if (!ok)
                {
                    return Results.BadRequest(new { error = "buoc chuyen trang thai khong hop le", currentStatus = cur,
                        newStatus = next, allowed = "1->2, 2->3, 2->1",
                        sourceHasNoGuardOnThisPath = true });
                }
            }
            if (dto.Description != null) so.Description = dto.Description;
            if (dto.TruckNo != null) so.TruckNo = dto.TruckNo;
            if (dto.DriverName != null) so.DriverName = dto.DriverName;
            if (statusChanged) so.Status = next;            // <- dong ma NGUON quen dua vao alColumnEffective
            // #1195 SUA BUG THAT: nguon UpdateStockOut (BizCarSv.Inventory.StockOut.cs:1653+103-105) ghi ca
            // LogLUDateTime lan LogLUBy â€” port cu chi co LogLUDateTime.
            so.LogLUDateTime = DateTime.Now; so.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockOutId, oldStatus = cur, status = so.Status, statusChanged,
                so.Description, so.TruckNo, so.DriverName,
                sourceDropsStatusFromEffectiveColumns = "NGUON UpdateStockOut (Inventory.StockOut.cs:2183-2364): dt_Inv_StockOut.Rows[0][Status] = strStatus NHUNG KHONG co alColumnEffective.Add(Status); roi _dbMain.SaveData + _dbWH.SaveData voi alColumnEffective.ToArray() => trang thai nguoi dung chon KHONG DUOC LUU",
                onlyThisCallerIsAffected = "trong 8 caller cua UpdateStockOut, DUY NHAT SerStockOutUpdate (LIVE, WS goi 1) khong goi kem UpdateStockOutStatus â€” bay caller kia co goi nen Status van duoc ghi (#822 tang loc â‘¡)",
                theFunctionDoingItRight = "UpdateStockOutStatus cung file viet Rows[0][Status] = strStatus; alColumnEffective.Add(Status) => chung minh day la THIEU SOT",
                miniAddsGuardSourceLacks = "nguon o nhanh nay khong di qua UpdateStockOutStatus nen KHONG co guard may trang thai; Mini them guard 1->2, 2->3, 2->1 theo #816 va noi ro",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockins/{oldStockInId}/finish-adjustment", async (long oldStockInId,
            StockInAdjustFinishDto dto, AppDbContext db, ITenantContext t) =>
        {
            var oldSi = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == oldStockInId);
            if (oldSi == null) return Results.NotFound(new { error = "khong tim thay phieu nhap cu", oldStockInId });
            var newNo = (dto.NewStockInNo ?? "").Trim();
            var newSi = newNo.Length > 0
                ? await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInNo == newNo)
                : null;
            if (newNo.Length > 0 && newSi == null)
            {
                return Results.NotFound(new { error = "khong tim thay phieu nhap moi", newStockInNo = newNo });
            }
            var oldStatusBefore = oldSi.Status;
            // <- BON dong duoi day NGUON co ghi; dong Status thi KHONG (thieu .Add("Status"))
            oldSi.AdjustmentBy = dto.AdjustmentBy;
            oldSi.AdjustmentDate = dto.AdjustmentDate ?? DateTime.Now;
            oldSi.AdjustmentNote = dto.AdjustmentNote;
            oldSi.OldStockInID = dto.OldStockInNo;
            oldSi.Status = "4";                    // Adjustment â€” dong ma NGUON KHONG ghi duoc
            oldSi.IsAdjustment = "1";
            if (newSi != null) newSi.Status = "3"; // Finished â€” nguon dat qua UpdateStockInStatus(strStockInNo, Finished)
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                oldStockInId, oldStatusBefore, oldStatusAfter = oldSi.Status,
                newStockInNo = newSi?.StockInNo, newStatus = newSi?.Status,
                statusConstants = new { Pending = "1", Executing = "2", Finished = "3", Adjustment = "4", Reject = "5" },
                sourceNeverMarksOldStockInAsAdjustment = "NGUON SerStockInStatusUpdateToFinishedAdjustment (Inventory.StockIn.cs:6857-7092 md5 2a39949a, LIVE WS:15108): dt_Inv_StockInOld.Rows[0][Status] = Adjustment KHONG co .Add(Status) trong khi BON dong duoi (AdjustmentBy/AdjustmentDate/AdjustmentNote/OldStockInID) deu co => phieu nhap CU van o Finished (3)",
                helperDoesNotRescueIt = "UpdateStockInStatus goi o duoi nhan strStockInNo (phieu MOI) voi TConst.Ser_Inv_StockIn.Finished â€” KHONG phai phieu cu",
                impactIfUnpatched = "(1) phieu cu co the bi dieu chinh LAI nhieu lan; (2) moi bao cao loc Status = 3 tinh CA phieu cu lan phieu moi => NHAN DOI so lieu nhap kho",
                rejectConstantCommentIsWrong = "Const.Main.cs:203-210: Reject = 5 mang chu thich // Ket thuc â€” trung chu thich cua Finished = 3 (da ghi o #817)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/effective-column-mismatch-sweep", () => Results.Ok(new
        {
            trigger = "#813 (IsActive khong duoc dua vao alEffectiveColumn) va #821 (dua NHAM ten cot) â€” hai lan trong cung file SendMail.cs",
            method = "voi moi ham, dung hai tap: cot duoc gan (Rows[0][X] = ...) va cot trong alEffectiveColumn.Add(Y) / alColumnEffective.Add(Y), roi so hai tap",
            functionsWithMismatch = 82,
            afterDroppingAssignedZero = 50,
            filtersApplied = new[]
            {
                "â‘  cot chi gan khi TAO MOI (CreatedBy, CreatedDate, <Bang>ID la khoa) â€” cac ham *_Import, *_Create: SaveData ban insert KHONG can danh sach cot => khong phai loi",
                "â‘¡ cot duoc ghi boi MOT HAM KHAC goi kem: UpdateStockOut gan Status ma khong Add, nhung 7/8 caller deu goi kem UpdateStockOutStatus â€” ham do CO Add(Status) => dung o phep quet thi da bao oan ca 8 nhanh",
                "â‘¢ nhanh CHET: UpdateStockOut_New20240115 chi duoc goi tu SerStockOutUpdate_New20240115 â€” WS goi 0",
            },
            liveCasesRemaining = 2,
            plusKnownCases = new[] { "#813 Email_TempEmail_Update â€” IsActive", "#821 Ser_Email_Attachment_Delete â€” Attachment/AppStatus" },
            case1 = new
            {
                fn = "SerStockInStatusUpdateToFinishedAdjustment",
                at = "Inventory.StockIn.cs:6857-7092", md5 = "2a39949a", live = "WS:15108",
                detail = "dt_Inv_StockInOld.Rows[0][Status] = TConst.Ser_Inv_StockIn.Adjustment KHONG co .Add(Status), trong khi BON dong duoi (AdjustmentBy/AdjustmentDate/AdjustmentNote/OldStockInID) deu co",
                notRescuedByHelper = "UpdateStockInStatus goi o duoi nhan strStockInNo (phieu MOI) voi TConst.Ser_Inv_StockIn.Finished, KHONG phai phieu cu",
                impact = "phieu nhap CU khong bao gio duoc danh dau Adjustment (4) => van o Finished (3) => (1) co the bi dieu chinh LAI nhieu lan; (2) moi bao cao loc Status = 3 se tinh CA phieu cu lan phieu moi => NHAN DOI so lieu nhap kho",
            },
            case2 = new
            {
                fn = "UpdateStockOut (qua duong SerStockOutUpdate)",
                at = "Inventory.StockOut.cs:2183-2364",
                detail = "Rows[0][Status] = strStatus KHONG co Add(Status); roi _dbMain.SaveData + _dbWH.SaveData voi alColumnEffective.ToArray()",
                onlyOneCallerAffected = "trong 8 caller, DUY NHAT SerStockOutUpdate (LIVE, WS goi 1) khong goi kem UpdateStockOutStatus â€” ma no CO truyen strStatus xuong",
                impact = "sua phieu xuat kho thi TRANG THAI nguoi dung chon KHONG DUOC LUU",
            },
            theFunctionDoingItRight = "UpdateStockOutStatus â€” cung file â€” viet dt_Inv_StockOut.Rows[0][Status] = strStatus; alColumnEffective.Add(Status); => chung minh hai ca tren la THIEU SOT, khong phai quy uoc nha",
            measurementLesson = "khuon nay can BA tang loc (cot-tao-moi / helper-ghi-kem / nhanh-chet). Dung o phep quet tho se bao 50; loc du con 2",
        })).RequireAuthorization();

        app.MapDelete("/api/emailbatches/{batchNo}/attachment", async (string batchNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (batchNo ?? "").Trim();
            var rows = await db.EmailBatches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).ToListAsync();
            if (rows.Count == 0)
            {
                return Results.NotFound(new { error = "khong tim thay dot gui mail", batchNo = no,
                    sourceWouldThrowIndexOutOfRange = true });
            }
            if (rows.Count > 1)
            {
                return Results.Conflict(new { error = "BatchNo khop nhieu hon mot dot", matchCount = rows.Count });
            }
            var batch = rows[0];
            var had = batch.AttachmentName;
            batch.AttachmentName = null;                       // nguon gan Attachment = DBNull.Value
            // Nguon chi dong den cot Attachment cua header; cac dong file dinh kem rieng thi Mini danh dau luon.
            var files = await db.EmailBatchFileAttaches.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).AsNoTracking().ToListAsync();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                batchNo = no, clearedAttachmentName = had, attachedFileRowCount = files.Count,
                sourceSelectsOnlyOneColumnWithoutKey = "NGUON: GetTableContents(_dbMain, Email_BatchSendEmail, \"Attachment\", \"\", BatchId, =, strBatchSendEmailId) â€” strColumnList chi la Attachment nen DataTable tra ve CHI MOT COT, KHONG co khoa BatchId => SaveData khong co gi de dinh danh dong can cap nhat",
                sourceAddsWrongColumnToEffectiveList = "NGUON: Rows[0][\"Attachment\"] = DBNull.Value; alEffectiveColumn.Add(\"AppStatus\") â€” gan cot Attachment nhung dua vao danh sach cot duoc ghi la AppStatus, va cot do THAM CHI KHONG CO trong DataTable => ham xoa tep dinh kem gan nhu chac chan KHONG XOA DUOC GI: hoac nem loi, hoac SaveData im lang khong lam gi. Ca hai truong hop tep dinh kem VAN CON",
                sourceUsesFirstRowWithoutGuard = "Rows[0] dung ngay sau GetTableContents, khong kiem Rows.Count => BatchId khong ton tai se nem IndexOutOfRangeException tho (site nam trong 44 ca tran trui cua #814)",
                sameFamilyAs813ButWorse = "CUNG HO #813 (Email_TempEmail_Update quen dua IsActive vao alEffectiveColumn) NHUNG NANG HON: o day CO dua vao â€” chi la DUA NHAM TEN COT. Lan thu HAI trong CUNG MOT FILE SendMail.cs ma alEffectiveColumn lech khoi cot thuc su duoc gan",
                section12CannotCatchThis = "cot co trong bang, co trong entity, co trong DTO â€” chi DANH SACH COT DUOC GHI la sai => Â§12 khong bat duoc",
                liveFilterOfSendMailSites = "SendMail.cs dung dau danh sach 44 site Rows[0] tran trui (#814) voi 10 site; loc LIVE: 8/9 thuoc ham DANG LIVE (Email_SendEmail_Update, EmailSendEmailUpdateStatus, Email_ConfigSendAuto_Update, Email_ConfigSendAuto_Cancel, Email_Config_Update, Email_TempEmail_Cancel, Email_SendEmailAutoTemp_Update, Ser_Email_Attachment_Delete), chi ProcessSaveSendEmail la helper noi bo => KHAC HAN #820, o nay KHONG nam trong nhanh chet",
                sourceWritesMainOnly = "ham chi ghi _dbMain (M--), nam trong nhom 67 ham M-- da dem o #820. KHONG ket luan la thieu: Email_BatchSendEmail la bang cau hinh gui mail, co the chi song o Main",
                twoMachinesVerified = "md5 chuan hoa tren may 150 = 48642cf5 KHOP laptop (SendMail.cs 5631 dong ca hai may, da do o #813)",
            });
        }).RequireAuthorization();

        app.MapGet("/api/_meta/missing-dealer-write-sweep", () => Results.Ok(new
        {
            trigger = "#819: SerEngineerUpdate va SerEngineerDelete bo han nhanh _dbDealer trong khi Create/Create01/Update01 deu co",
            scope = "TERP.BizCarSv/*.cs",
            functionsWithSaveData = 367,
            handleCombinations = new { MWD = 203, MW_ = 91, M__ = 67, M_D = 2, _W_ = 2, _WD = 1, __D = 1 },
            mwIsNotItselfABug = "MW- (91 ham) TU NO khong phai loi: rat nhieu bang chi song o Main+WH. Phai so THEO BANG: bang nao co CA ham ghi _dbDealer LAN ham khong ghi",
            tablesWithBothShapes = new[] { "Ser_RO 23/20", "Ser_Customer 27/4", "Ser_Car 22/3", "Ser_ROWarrantyReport 15/4", "Ser_Engineer 3/1", "Ser_Mst_Part 5/1", "Ser_Part_OrderDetail 4/1" },
            candidatesFromThreeSkewedTables = new[] { "ProcessSaveCar01", "ProcessUpdateCar", "HTCMobileTVO_Ser_App_Create",
                "SerCustomerCarSalesCreate", "Ser_Customer_Update01", "CarSv_Ser_CustomerCar_Create", "SerEngineerUpdate" },
            liveFilterResult = new[]
            {
                "SerEngineerUpdate: WS goi 1 => LIVE (dung ca #819)",
                "HTCMobileTVO_Ser_App_Create: WS goi 0, noi bo 1 (chi khai bao) => CHET â€” ca hai WS goi â€¦_Create_New20210423",
                "SerCustomerCarSalesCreate / Ser_Customer_Update01 / CarSv_Ser_CustomerCar_Create: CHET (y het)",
                "ProcessSaveCar01: chi duoc goi tu SerCustomerCarSalesCreate (chet) => nam trong nhanh chet",
                "ProcessUpdateCar: chi duoc goi tu Ser_Customer_Update01 (chet) => nam trong nhanh chet",
            },
            liveCasesRemaining = 1,
            conclusion = "khuon nay chi con DUNG MOT ca LIVE â€” SerEngineerUpdate (cong SerEngineerDelete, ma phep quet KHONG bat duoc vi no xoa bang ExecQuery chu khong SaveData) => #819 la CA BIET, khong phai benh cua tang => cang dang va dut diem va KHONG suy rong",
            selfValidating = "phep quet doc lap tim ra dung Ser_Engineer 3-co/1-khong va dung ten SerEngineerUpdate â€” ca da biet tu #819",
            measurementLesson = "thieu nhanh ghi PHAI loc LIVE/CHET truoc khi bao. Neu dung o buoc 2 thi da bao 8 loi trong khi that su chi co 1 â€” bay cai kia nam trong khoi ham chet da do o #795/#800",
        })).RequireAuthorization();

        app.MapPut("/api/engineers/{engineerNo}", async (string engineerNo, EngineerUpdateDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (engineerNo ?? "").Trim();
            var row = await db.ServiceEngineers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.EngineerNo == no);
            if (row is null) return Results.NotFound(new { error = "CheckExistEngineer: khong tim thay ky thuat vien", engineerNo = no });
            // CheckEngineerFieldEmpty â€” nguon CO kiem o CA Create lan Update (khac #818).
            var newName = dto.EngineerName ?? row.EngineerName;
            if (string.IsNullOrWhiteSpace(newName))
            {
                return Results.BadRequest(new { error = "CheckEngineerFieldEmpty: ten ky thuat vien bat buoc" });
            }
            // CheckExistEngineerNoModify â€” loai chinh no ra.
            var newNo = (dto.EngineerNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                var dup = await db.ServiceEngineers.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.EngineerNo == newNo);
                if (dup) return Results.Conflict(new { error = "CheckExistEngineerNoModify: trung ma ky thuat vien", engineerNo = newNo });
                row.EngineerNo = newNo;
            }
            row.EngineerName = newName;
            // #1006 SUA BUG THAT: nguon SerEngineerUpdate ghi CA strGroupRID lan strDealerCode vao CHINH HAI COT
            // do (Ser_Engineer.GroupRID/DealerCode) â€” entity ServiceEngineer.DealerCode DA CO tu #338, ghi chu cu
            // "entity Mini khong co DealerCode â€” giu o Note" la STALE, va GroupRID chua tung duoc doc o day.
            if (dto.DealerCode != null) row.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (dto.GroupRCode != null) row.GroupRID = string.IsNullOrWhiteSpace(dto.GroupRCode) ? null : await db.GroupRepairs.Where(g => g.OrgId == t.OrgId && g.GroupRNo == dto.GroupRCode.Trim().ToUpper()).Select(g => (long?)g.Id).FirstOrDefaultAsync();   // merge #421
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.IsActive = dto.FlagActive!;
            // #1132: nguá»“n `SerEngineerUpdate01` ghi `LogLUDateTime`/`LogLUBy` = strPartnerUserCode qua
            // `alColumnEffective` Má»–I Láº¦N sá»­a (ká»ƒ cáº£ chá»‰ Ä‘á»•i `IsActive`) â€” cá»™t Ä‘Ă£ cĂ³ sáºµn tá»« #1048 (theo POST táº¡o)
            // nhÆ°ng route PUT riĂªng nĂ y (sá»­a) chÆ°a tá»«ng wire.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.EngineerNo, row.EngineerName, row.GroupRID, row.DealerCode, row.IsActive,
                sourceUpdateSkipsDealerDatabase = "GAP THAT: dem SaveData theo handle â€” Create/Create01/Update01 deu ghi _dbMain + _dbWH + _dbDealer (3), rieng Update chi ghi _dbMain + _dbWH (2) va KHONG co bNeedTransaction_Dealer, KHONG co _dbDealer.SaveData (_dbDealer chi xuat hien lam THAM SO cho guard) => sua ky thuat vien qua bo khong-01 thi CSDL DAI LY KHONG DOI",
                sourceDeleteSkipsDealerDatabase = "cau delete from Ser_Engineer where EngineerID = @EngineerID chay qua _dbMain.ExecQuery va _dbWH.ExecQuery â€” KHONG co nhanh _dbDealer => KTV DA XOA VAN CON o dai ly, van chon duoc khi giao viec",
                notTheWsMainPattern = "KHONG phai khuon bNeedTransaction_Dealer = false o WS Main (#748): o do co TON TAI va dong SaveData CO MAT, chi khong chay. O Update/Delete thi dong do KHONG DUOC VIET RA. Bang chung la thieu sot: Create CUNG BO va Update01 deu co",
                createUpdatePairIsCorrectHere = "AM TINH â€” NGUOC VOI #818: ca bon ham Create/Update/Create01/Update01 deu goi CheckEngineerFieldEmpty; nhanh sua con THEM CheckExistEngineer + CheckExistEngineerNoModify => doi xung dung (#404). Trai han SerSupplierUpdate o #818 (bo han checkSupplierFieldEmpty) => KHONG phai ca tang deu lech",
                deleteHasNoReferentialGuard = "SerEngineerDelete guard duy nhat la CheckExistEngineer (ton tai). So voi SerSupplierDelete (#818) CO Ser_Inv_StockIn_Exist_NotDelete_Supplier => hai man master hai muc bao ve khac nhau: KTV dang gan lenh sua chua / phieu giao viec van xoa duoc, de lai khoa mo coi",
                deleteRunsThroughExecQuery = "AM TINH: cau delete chay bang ExecQuery chu khong phai ExecNonQuery â€” dung bai hoc #742 (ExecQuery KHONG read-only)",
                twoParallelSets = "hai bo song song cung LIVE: Create/Update/Get va Create01/Update01/Get01, cong SerEngineerGet_New20190625 (ZTemp.cs:28186, 2 loi goi)",
                twoMachinesVerified = "Service.cs 19588 dong tren CA HAI may; md5 chuan hoa SerEngineerUpdate tren 150 = 408853bf KHOP laptop",
            });
        }).RequireAuthorization();

        app.MapPut("/api/sersuppliers/{supplierCode}", async (string supplierCode, SerSupplierDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (supplierCode ?? "").Trim();
            var row = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SupplierCode == code);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code });
            // GAP 2 â€” nguon chi kiem o CREATE, Mini kiem ca o UPDATE.
            var newName = dto.SupplierName ?? row.SupplierName;
            var newAddr = dto.Address ?? row.Address;
            if (string.IsNullOrWhiteSpace(newName))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p tĂªn nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NameEmpty" });
            if (string.IsNullOrWhiteSpace(newAddr))
                return Results.BadRequest(new { error = "ChÆ°a nháº­p Ä‘á»‹a chá»‰.", code = "ErrCarSv.Ser_Mst_Supplier_AddressEmpty" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });

            // GAP 1 â€” kiem trung ma KHONG phan biet IsActive (nguon: Create theo strIsActive, Update cung '1').
            // #911: khoa trung PHAI ke ca DealerCode (nguon: checkExistSupplierCodeModify loc ca DealerCode).
            var newCode = (dto.SupplierCode ?? code).Trim();
            var newDealerCode = dto.DealerCode ?? row.DealerCode;
            if (!string.Equals(newCode, code, StringComparison.OrdinalIgnoreCase) || newDealerCode != row.DealerCode)
            {
                var dup = await db.SerMstSuppliers.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id
                    && x.SupplierCode == newCode && x.DealerCode == newDealerCode);
                if (dup) return Results.Conflict(new { error = "MĂ£ nhĂ  cung cáº¥p Ä‘Ă£ tá»“n táº¡i.", code = "ErrCarSv.Ser_Mst_Supplier_Exist", supplierCode = newCode, dealerCode = newDealerCode });
                row.SupplierCode = newCode; row.DealerCode = newDealerCode;
            }
            row.SupplierName = newName; row.Address = newAddr;
            if (dto.Phone != null) row.Phone = dto.Phone;
            if (dto.Fax != null) row.Fax = dto.Fax;
            // #1031: nguá»“n `SerSupplierUpdate` (Inventory.Master.cs:451) cÅ©ng gĂ¡n tháº³ng hai cá»™t nĂ y, cĂ¹ng khuĂ´n Create.
            if (dto.ContactName != null) row.ContactName = dto.ContactName;
            if (dto.ContactPhone != null) row.ContactPhone = dto.ContactPhone;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            // #1073: SerSupplierUpdate ghi láº¡i LogLUDateTime/LogLUBy.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.SupplierCode, row.SupplierName, row.Address, row.Phone, row.Fax, row.DealerCode, row.FlagActive,
                row.ContactName, row.ContactPhone, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                sourceDuplicateGuardScopeDiffers = "GAP 1 (#404): checkExistSupplierCode (TAO) loc IsActive = strIsActive â€” gia tri cua chinh ban ghi sap tao; checkExistSupplierCodeModify (SUA) loc IsActive = 1 CUNG. => tao NCC moi voi IsActive = 0 thi guard CHI tim trong nhom da vo hieu hoa => TRUNG MA voi mot NCC DANG HOAT DONG van tao duoc; chieu nguoc lai cung vay => Ser_MST_Supplier co the co NHIEU dong cung SupplierCode + DealerCode khac nhau IsActive",
                sourceUpdateSkipsFieldEmptyCheck = "GAP 2: Create goi checkSupplierFieldEmpty(..., strSupplierName, strAddress, strIsActive) nhung Update KHONG goi => SUA mot NCC co the XOA TRANG ten va dia chi trong khi TAO MOI thi bat buoc phai nhap",
                sourceModifyGuardExcludesItself = "AM TINH: checkExistSupplierCodeModify co SupplierID <> strSupplierID => loai chinh no ra, dung khuon da thay o #807",
                raiseZeroDoesNotMeanNoGuard = "AM TINH (#403): Create va Update deu co Raise=0 nhung guard nam trong helper â€” Create: checkExistSupplierCode + checkSupplierFieldEmpty; Update: checkExistSupplier + checkExistSupplierCodeModify; Delete: Ser_Inv_StockIn_Exist_NotDelete_Supplier (khong xoa duoc NCC da co phieu nhap)",
                sourceWritesThreeDatabases = "_dbMain.SaveData(Ser_MST_Supplier) + _dbWH.SaveData + if (bNeedTransaction_Dealer) _dbDealer.SaveData => ba lan ghi doc lap (khuon #812); nhanh _dbDealer co gac co nen DUNG theo #748",
                columnNameMapping = "nguon dung cot IsActive, Mini dung FlagActive tren entity SerMstSupplier â€” nho anh xa nay khi doi chieu du lieu that",
                twoMachinesVerified = "Inventory.Master.cs 2104 dong tren CA HAI may; md5 chuan hoa SerSupplierUpdate tren 150 = 2480a044 KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerMstSuppliers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/sersuppliers/{supplierCode}/toggle", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim());
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.SupplierCode, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== #5856 XOĂ NHĂ€ CUNG Cáº¤P â€” `FrmMstSupplierModify.btnDelete_Click` (2021.1.TCMotor/DMSCarSv) =====
        app.MapDelete("/api/sersuppliers/{supplierCode}", async (string supplierCode, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (supplierCode ?? "").Trim().ToUpperInvariant();
            var q = db.SerMstSuppliers.Where(x => x.OrgId == t.OrgId && x.SupplierCode.ToUpper() == code);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode);
            var row = await q.FirstOrDefaultAsync();
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y nhĂ  cung cáº¥p.", code = "ErrCarSv.Ser_Mst_Supplier_NotFound", supplierCode = code, dealerCode });

            var hasStockIn = await db.ServiceStockIns.AnyAsync(x => x.OrgId == t.OrgId
                && x.SupplierCode == row.SupplierCode && x.DealerCode == row.DealerCode);
            if (hasStockIn)
                return Results.BadRequest(new { error = "NhĂ  cung cáº¥p Ä‘Ă£ cĂ³ phiáº¿u nháº­p kho, khĂ´ng thá»ƒ xĂ³a.", code = "ErrCarSv.Ser_Inv_StockIn_Exist_NotDelete_Supplier", supplierCode = row.SupplierCode, dealerCode = row.DealerCode });

            db.SerMstSuppliers.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = row.SupplierCode, row.DealerCode });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #620 Báº¢NG KĂ THANH TOĂN Lá»†NH Sá»¬A CHá»®A `SerROInvoiceBill_WH` (`BizCarSv.WH.cs:726`) =====
        // 3B: laptop `V20.2023.Release.V2:726` md5 `10d1b0d5` **KHá»P** mĂ¡y 150 `V20.2023.Release:726` `10d1b0d5`.
        // TRACE WS: cá»•ng **kho** `WSCarSv.asmxâ€¦:44993` gá»i `_biz.SerROInvoiceBill_**WH**` (khĂ´ng háº­u tá»‘ ngĂ y);
        //   cá»•ng **Ä‘áº¡i lĂ½** `:18573` gá»i `_biz.SerROInvoiceBill_**New20180624**` â‡’ **láº¡i hai cá»•ng, hai hĂ m khĂ¡c nhau**
        //   (há» #604/#611/#613/#614) â€” khĂ´ng pháº£i cáº·p `_WH`/khĂ´ng-`_WH` cá»§a cĂ¹ng má»™t báº£n.
        // Káº¿t quáº£ **5 báº£ng**: Sys_User Â· Ser_RO Â· Ser_Customer (+Tá»‰nh/Huyá»‡n) Â· vĂ  báº£ng tiá»n cuá»‘i.
        //
        // đŸ”´đŸ”´ **`full outer join` Rá»’I Láº¤Y KHOĂ Tá»ª **Má»˜T** Váº¾ â€” Máº¤T KHOĂ Lá»†NH**:
        //     `select **rop.ROID**, (isnull(rpAmount,0)+isnull(rsAmount,0)) Amount into #tmpAmount`
        //     `from #tbl_rop rop **full outer join** #tbl_rsp rsp on rop.ROID = rsp.ROID`
        //   â‡’ Lá»‡nh sá»­a chá»¯a **chá»‰ cĂ³ cĂ´ng dá»‹ch vá»¥, khĂ´ng cĂ³ phá»¥ tĂ¹ng** thĂ¬ váº¿ `rop` **khĂ´ng tá»“n táº¡i** â‡’ `rop.ROID`
        //     lĂ  **NULL**, dĂ¹ `Amount` váº«n cá»™ng Ä‘Ăºng pháº§n dá»‹ch vá»¥. DĂ²ng tiá»n Ä‘Ă³ **máº¥t khoĂ¡**, vĂ  bÆ°á»›c sau
        //     `right join #tmpAmount am on am.ROID = debit.ROID` **khĂ´ng bao giá» khá»›p** â‡’ báº£ng kĂª tráº£ vá» má»™t dĂ²ng
        //     **ROID rá»—ng**, khĂ´ng gáº¯n Ä‘Æ°á»£c vĂ o lá»‡nh nĂ o. â‡’ ÄĂºng pháº£i lĂ  `isnull(rop.ROID, rsp.ROID)`.
        //   â ï¸ ChĂ­nh vĂ¬ tĂ¡c giáº£ *cĂ³ Ă½ thá»©c* dĂ¹ng `full outer join` (Ä‘á»ƒ khĂ´ng máº¥t lá»‡nh thiáº¿u má»™t váº¿) mĂ  lá»—i cĂ ng khĂ³
        //     tháº¥y: cáº¥u trĂºc join Ä‘Ăºng, **phĂ©p chá»n cá»™t thĂ¬ sai** â€” Ä‘Ăºng cáº£nh bĂ¡o #414 "khĂ¡c biá»‡t náº±m á»Ÿ DANH SĂCH Cá»˜T".
        // đŸ”´đŸ”´ **`case` TĂNH TIá»€N KHĂ”NG CĂ“ `else`, VĂ€ `VAT` KHĂ”NG ÄÆ¯á»¢C Bá»ŒC `isnull`**:
        //     `case when rp.VAT = 0 then sum(â€¦) when rp.VAT != 0 then sum(â€¦*(1+rp.VAT/100)) end`
        //   Quantity/Factor/Price **Ä‘á»u** Ä‘Æ°á»£c `isnull(...,0)` nhÆ°ng `rp.VAT` thĂ¬ **khĂ´ng**. VAT **NULL** â‡’ cáº£ hai váº¿
        //   so sĂ¡nh lĂ  UNKNOWN â‡’ `case` tráº£ **NULL** â‡’ nhĂ³m VAT Ä‘Ă³ cho `rpAmount = NULL` â‡’ bÆ°á»›c ngoĂ i `sum(rpAmount)`
        //   **bá» qua NULL** â‡’ **toĂ n bá»™ dĂ²ng phá»¥ tĂ¹ng cĂ³ VAT rá»—ng biáº¿n máº¥t khá»i tá»•ng tiá»n**, khĂ´ng lá»—i, khĂ´ng cáº£nh bĂ¡o.
        //   Y há»‡t cho khá»‘i dá»‹ch vá»¥ (`rs.VAT`).
        // đŸ”´ **CHIA CHO Háº°NG NGUYĂN `100`** â€” quĂ©t Ä‘áº¿m toĂ n táº§ng biz: **156/156** site viáº¿t `VAT/100` (16 `VAT / 100`,
        //   4 `VAT /100`, 136 `VAT/100`) vĂ  **khĂ´ng cĂ³ site nĂ o** viáº¿t `/100.0` hay `convert(...)`. â‡’ Náº¿u cá»™t `VAT`
        //   lĂ  kiá»ƒu **nguyĂªn** thĂ¬ `10/100 = 0` â‡’ `*(1+0)` â‡’ **VAT bá»‹ bá» sáº¡ch trĂªn toĂ n há»‡ cĂ¹ng lĂºc**. KhĂ´ng truy Ä‘Æ°á»£c
        //   kiá»ƒu cá»™t tá»« source â‡’ **ghi rá»§i ro cĂ³ Ä‘iá»u kiá»‡n**, khĂ´ng káº¿t luáº­n; nhÆ°ng náº¿u Ä‘Ăºng thĂ¬ Ä‘Ă¢y lĂ  lá»—i **há»‡ thá»‘ng**,
        //   khĂ´ng pháº£i lá»—i má»™t hĂ m. Port dĂ¹ng `decimal` nĂªn miá»…n nhiá»…m.
        // đŸ”´ **TIá»€N Dá»CH Vá»¤ KHĂ”NG NHĂ‚N Sá» LÆ¯á»¢NG**: phá»¥ tĂ¹ng `Quantity*Factor*Price` nhÆ°ng dá»‹ch vá»¥ chá»‰ `Factor*Price`
        //   â‡’ hai cĂ´ng thá»©c **báº¥t Ä‘á»‘i xá»©ng** trong cĂ¹ng má»™t báº£ng kĂª.
        // đŸ”´đŸ”´ **`#tbl_debit` GOM CĂ”NG Ná»¢ Cá»¦A *TOĂ€N Bá»˜* Báº¢NG, KHĂ”NG Lá»ŒC THEO Lá»†NH ÄANG XEM**:
        //     `select cdb.ROID, sum(isnull(cdb.DebitAmount,0)) â€¦ from ser_cusdebit cdb **with(nolock)** group by cdb.ROID`
        //   â€” khĂ´ng há» ná»‘i `#tbl_ser_ro` â‡’ quĂ©t vĂ  gom **má»i** cĂ´ng ná»£ trong há»‡ chá»‰ Ä‘á»ƒ láº¥y **má»™t** lá»‡nh. MĂ¬n hiá»‡u nÄƒng.
        //   â ï¸ VĂ  Ä‘Ă¢y lĂ  **cĂ¢u duy nháº¥t** trong hĂ m dĂ¹ng `with(nolock)` giá»¯a má»™t rá»«ng `--//[mylock]` â‡’ **trá»™n hai chiáº¿n**
        //     **lÆ°á»£c khoĂ¡ trong CĂ™NG má»™t batch** (ná»‘i tiáº¿p #574/#618: há»‡ cĂ³ cáº£ hai chiá»u, khĂ´ng suy Ä‘Æ°á»£c quy luáº­t).
        // đŸ”´ `INNER JOIN #tbl_ser_ro` á»Ÿ báº£ng khĂ¡ch hĂ ng â‡’ lá»‡nh **chÆ°a gáº¯n khĂ¡ch** rÆ¡i khá»i báº£ng 3 (#410).
        // âª Ă‚m tĂ­nh: hai `left join Mst_Province/Mst_District` giá»¯ Ä‘Æ°á»£c khĂ¡ch thiáº¿u mĂ£ tá»‰nh/huyá»‡n; `District` ná»‘i
        //   báº±ng **cáº·p** (ProvinceCode, DistrictCode) â€” **Ä‘Ăºng**, vĂ¬ mĂ£ huyá»‡n chá»‰ duy nháº¥t trong má»™t tá»‰nh.
        // âª Ă‚m tĂ­nh: cĂ¢u `sys_user` á»Ÿ Ä‘Ă¢y **khĂ´ng** ná»‘i `#tbl_ser_ro` (khĂ¡c #617) â‡’ tráº£ **cáº£ danh má»¥c** ngÆ°á»i dĂ¹ng theo
        //   bá»™ lá»c Ä‘áº¡i lĂ½ â€” Ä‘Ăºng Ă½ cho Ă´ chá»n ngÆ°á»i thu tiá»n, khĂ´ng pháº£i bug.
        // đŸ”´ `#region //Check` **Rá»–NG** (trĂ­ch theo #403) vĂ  **ba** `BuildClause` (`t.DealerCode`, `r.ROID`,
        //   `t.UserCode`) Ä‘á»u rÆ¡i vĂ o báº«y #410 náº¿u client gá»­i giĂ¡ trá»‹ tráº§n.
        // â ï¸ HĂ m **chá»‰ Ä‘á»c** nhÆ°ng `bNeedTransaction_WH = **true**` â‡’ má»Ÿ transaction trĂªn `_dbWH`, trong khi
        //   `_dbMain.LogUserId` má»›i lĂ  chá»— gĂ¡n ngÆ°á»i dĂ¹ng â‡’ **má»Ÿ giao dá»‹ch má»™t DB, gĂ¡n log DB khĂ¡c**.
        app.MapGet("/api/ro-invoice-bill/{roNo}", async (AppDbContext db, ITenantContext t, string? roNo) =>
        {
            var no = (roNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "roNo bat buoc." });
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == no);
            if (ro is null) return Results.NotFound(new { roNo = no });

            var cus = ro.CusID == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == ro.CusID);

            // Nguá»“n: Quantity*Factor*Price*(1+VAT/100) â€” VAT KHĂ”NG bá»c isnull â‡’ dĂ²ng VAT rá»—ng bá»‹ nuá»‘t.
            var pRows = await db.RoPartItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.NeedQty, x.UnitPrice, x.Factor, x.Vat }).ToListAsync();
            var sRows = await db.RoServiceItems.Where(x => x.OrgId == t.OrgId && x.RoId == ro.Id)
                .Select(x => new { x.Price, x.Factor, x.Vat }).ToListAsync();

            var partAmount = pRows.Sum(x => x.NeedQty * x.Factor * x.UnitPrice * (1m + x.Vat / 100m));
            // Nguá»“n KHĂ”NG nhĂ¢n sá»‘ lÆ°á»£ng á»Ÿ khá»‘i dá»‹ch vá»¥ â€” giá»¯ 1:1.
            var serviceAmount = sRows.Sum(x => x.Price * x.Factor * (1m + x.Vat / 100m));
            var totalAmount = partAmount + serviceAmount;

            var debitAmount = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.RONo == no)
                .SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;

            return Results.Ok(new
            {
                roNo = no, ro.Status, ro.CheckInDate, ro.DealerCode, ro.Creator,
                customer = cus is null ? null : new { cus.CusCode, cus.CusName, cus.Address, cus.Mobile, cus.ProvinceCode, cus.DistrictCode },
                partAmount, serviceAmount, totalAmount,
                debitAmount,
                paymentAmount = totalAmount - debitAmount,
                // ===== #620 =====
                fullOuterJoinLosesKey = "nguon: select rop.ROID â€¦ from #tbl_rop rop FULL OUTER JOIN #tbl_rsp rsp on rop.ROID = rsp.ROID => lenh chi co cong dich vu (khong co phu tung) thi rop.ROID la NULL, Amount van cong dung nhung dong tien MAT KHOA; buoc sau right join on am.ROID = debit.ROID khong bao gio khop => bang ke tra ve mot dong ROID rong. Dung phai la isnull(rop.ROID, rsp.ROID)",
                errorIsInColumnListNotJoinShape = "cau truc full outer join la DUNG Y (de khong mat lenh thieu mot ve); sai o PHEP CHON COT â€” dung canh bao #414",
                caseHasNoElseAndVatNotNullGuarded = "Quantity/Factor/Price deu duoc isnull(...,0) nhung rp.VAT (va rs.VAT) thi KHONG; VAT NULL => ca hai ve so sanh UNKNOWN => case tra NULL => sum(rpAmount) bo qua NULL => TOAN BO dong co VAT rong bien mat khoi tong tien, khong loi khong canh bao",
                vatDividedByIntegerLiteralEverywhere = "quet dem toan tang biz: 156/156 site viet VAT/100 (16 VAT / 100, 4 VAT /100, 136 VAT/100), KHONG site nao viet /100.0 hay convert; neu cot VAT la kieu NGUYEN thi 10/100 = 0 => VAT bi bo sach TREN TOAN HE cung luc â€” rui ro CO DIEU KIEN, khong ket luan vi khong truy duoc kieu cot tu source; port dung decimal nen mien nhiem",
                serviceFormulaOmitsQuantity = "phu tung Quantity*Factor*Price nhung dich vu chi Factor*Price â€” hai cong thuc BAT DOI XUNG trong cung mot bang ke; port GIU 1:1",
                debitAggregatesWholeTable = "nguon: from ser_cusdebit cdb with(nolock) group by cdb.ROID â€” KHONG noi #tbl_ser_ro => gom moi cong no trong he chi de lay MOT lenh (min hieu nang)",
                mixedLockingInOneBatch = "day la cau DUY NHAT dung with(nolock) giua mot rung --//[mylock] trong cung mot batch (noi tiep #574/#618)",
                customerInnerJoinDropsRo = "INNER JOIN #tbl_ser_ro o bang khach hang => lenh chua gan khach roi khoi bang 3",
                districtJoinedByPairIsCorrect = "left join Mst_District theo CAP (ProvinceCode, DistrictCode) â€” dung, vi ma huyen chi duy nhat trong mot tinh (am tinh)",
                sysUserNotJoinedToRoHere = "khac #617: cau sys_user o day KHONG noi #tbl_ser_ro => tra ca danh muc nguoi dung theo bo loc dai ly â€” dung y cho o chon nguoi thu tien, khong phai bug",
                checkRegionIsEmptyInSource = true,
                twoGatewaysCallDifferentFunctions = "cong kho goi _biz.SerROInvoiceBill_WH (khong hau to ngay), cong dai ly goi _biz.SerROInvoiceBill_New20180624 => KHONG phai cap _WH/khong-_WH cua cung mot ban",
                readOnlyButOpensTransaction = "bNeedTransaction_WH = true => mo transaction tren _dbWH trong khi _dbMain.LogUserId moi la cho gan nguoi dung",
                // ===== đŸ”´ #801 TRáº¢ Ná»¢ #800 + TRUY RA NGUá»’N Gá»C CĂI Báº¤T THÆ¯á»œNG MĂ€ #620 CHá»ˆ MĂ” Táº¢ =====
                remeasuredWithCorrectFormula = "#801 (tra no #800): SerROInvoiceBill nam trong 41 ten rui ro thut-TAB. Do lai bang cong thuc dung: ban TRAN Service01.cs:13639-13875 md5 fdba352c (217 dong) | ban LIVE dai ly _New20180624 :13876-14118 md5 c3791085 (222 dong) | ban LIVE kho _WH WH.cs:726-974 md5 2a432677 (229 dong). Ca ba deu Raise=0, SaveData=0, ExecQuery=1",
                plainVariantIsDeadAndIsTheCopySource = "#801: ban TRAN SerROInvoiceBill (Service01.cs:13639) KHONG duong nao goi => CHET. Va no chinh la NGUON CHEP: no dung _dbMain NHAT QUAN (_dbMain.LogUserId VA _dbMain.BeginTransaction) cung voi _log.WriteLogAsync. Ban _WH chep tu no, doi cac thao tac sang _dbWH (6 cho) nhung QUEN doi dong _dbMain.LogUserId => day la LY DO cua cai bat thuong #620 ghi nhan",
                logUserIdOnWrongHandle = "#801 hau qua that: _dbMain.LogUserId duoc gan trong khi CA 6 thao tac (BeginTransaction + ExecQuery) deu tren _dbWH => ket noi THUC SU chay truy van khong co danh tinh nguoi dung; nhat ky DAL cua _dbWH mat user, con _dbMain thi duoc gan user ma khong dung",
                dealerLiveUsesAnotherFunctionsErrorCode = "#801 khuon #792 lap lai: ban LIVE dai ly co strFunctionName = SerROInvoiceBill nhung strErrorCodeDefault = TError.ErrCarSv.Ser_RO_ReportInvoiceBill â€” MA LOI CUA HAM KHAC. Ban _WH dung DUNG (ErrCarSv_WH.SerROInvoiceBill_WH)",
                whVariantIsTheOneDoingItRight = "#801: day la ca BAN KHO LAM DUNG con ban dai ly sai â€” nguoc voi #792 (ca hai cung sai). Ghi lai de khong tong quat hoa nhanh kho luon tut hau",
                dealerLiveRewrittenNotCopied = "#801: ban LIVE dai ly _New20180624 dung ProcessBizReq + _dbDealer (6 cho, nhat quan) thay vi _log.WriteLogAsync + _dbMain => no duoc VIET LAI theo khuon moi, khong phai chep tu ban tran nhu ban _WH",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #619 PARITY `Ser_StockAdj_Get_WH` (`BizCarSv.WH.cs`) â€” **RĂT Láº I Káº¾T LUáº¬N #581/#611/#618** =====
        // 3B: laptop `V20.2023.Release.V2:1408` md5 `965736f3` **KHá»P** mĂ¡y 150 `V20.2023.Release:1408` `965736f3`.
        //     CĂ¢y cÅ© `V20:1104` md5 `fb2ee4e8` â‡’ **hai cĂ¢y, hai báº£n** cá»§a cĂ¹ng má»™t hĂ m.
        //
        // đŸ”´đŸ”´đŸ”´ **RĂT Láº I: `[@strDBName_CommonCenter]` KHĂ”NG PHáº¢I Má»˜T DB RIĂNG.**
        //   Äáº¿m tháº­t toĂ n táº§ng biz: `"@strDBName_CommonCenter", **_strConfig_DBName_Main**` = **180/180** site trĂªn
        //   laptop, **233/233** trĂªn mĂ¡y 150, vĂ  `_strConfig_DBName_Main` lĂ  **config DBName DUY NHáº¤T** tá»“n táº¡i
        //   (199 láº§n dĂ¹ng, khĂ´ng cĂ³ `_strConfig_DBName_CommonCenter` nĂ o). â‡’ Chá»— giá»¯ chá»— mang tĂªn "CommonCenter"
        //   nhÆ°ng **giĂ¡ trá»‹ luĂ´n lĂ  tĂªn DB Main**. ÄĂ¢y Ä‘Ăºng lĂ  báº«y **Háº°NG â‰  GIĂ TRá»**: ba lÆ°á»£t trÆ°á»›c (#581, #611,
        //   #618) tĂ´i Ä‘á»c *tĂªn* rá»“i káº¿t luáº­n cĂ³ "Ä‘á»£t di trĂº danh má»¥c sang DB trung tĂ¢m" â€” **sai vá» báº£n cháº¥t**.
        //   â‡’ PhĂ¡t biá»ƒu ÄĂNG: cĂ¡c hĂ m cháº¡y trĂªn `_dbWH`/`_dbDealer` **gá»i chĂ©o sang DB Main báº±ng tĂªn tÆ°á»ng minh**
        //     Ä‘á»ƒ láº¥y danh má»¥c dĂ¹ng chung. Váº«n lĂ  phĂ¡t hiá»‡n ba-DB tháº­t, nhÆ°ng **khĂ´ng cĂ³ DB thá»© tÆ°** nĂ o tĂªn
        //     CommonCenter, vĂ  **khĂ´ng suy ra Ä‘Æ°á»£c** chiá»u "di trĂº".
        // đŸ”´đŸ”´ **CHIá»€U ÄI CĂ’N NGÆ¯á»¢C Láº I**: DIFF hai cĂ¢y cá»§a chĂ­nh hĂ m nĂ y chá»‰ **2 dĂ²ng**, vĂ  cĂ¢y **Má»I** (báº£n live
        //   trĂªn mĂ¡y 150) **Bá»** tiá»n tá»‘ chĂ©o:
        //     cÅ© : `join [@strDBName_CommonCenter].[dbo].sys_user u` Â· `, "@strDBName_CommonCenter", _strConfig_DBName_Main`
        //     má»›i: `join **sys_user** u`                              Â· `**//**, "@strDBName_CommonCenter", â€¦` (**bá»‹ comment**)
        //   â‡’ Báº£n má»›i Ä‘á»c `sys_user` **cá»¥c bá»™ trong DB WH**, báº£n cÅ© Ä‘á»c á»Ÿ **Main**. Náº¿u `sys_user` cá»§a WH khĂ´ng pháº£i
        //     báº£n sao Ä‘á»“ng bá»™ cá»§a Main thĂ¬ **hai cĂ¢y loáº¡i Ä‘i hai táº­p dĂ²ng khĂ¡c nhau** (xem inner join dÆ°á»›i).
        //   â ï¸ DĂ²ng thay tháº¿ bá»‹ **comment chá»© khĂ´ng xoĂ¡**: chiá»u hiá»‡n táº¡i vĂ´ háº¡i (SQL khĂ´ng cĂ²n chuá»—i cáº§n thay), nhÆ°ng
        //     ai khĂ´i phá»¥c tiá»n tá»‘ mĂ  quĂªn bá» comment thĂ¬ **tĂªn DB khĂ´ng Ä‘Æ°á»£c thay** â‡’ **lá»—i cĂº phĂ¡p SQL**.
        // đŸ”´đŸ”´ **INNER JOIN SANG Báº¢NG NGÆ¯á»œI DĂ™NG Báº°NG *HAI* KHOĂ** (#410 â€” máº¥t dĂ²ng lĂºc Äá»ŒC):
        //     `join sys_user u on tt.UserCreate = u.UserCode **and tt.DealerCode = u.DealerCode**`
        //   â‡’ Phiáº¿u Ä‘iá»u chá»‰nh **biáº¿n máº¥t khá»i danh sĂ¡ch** náº¿u ngÆ°á»i táº¡o Ä‘Ă£ bá»‹ xoĂ¡, **hoáº·c** Ä‘Ă£ Ä‘Æ°á»£c chuyá»ƒn sang
        //     Ä‘áº¡i lĂ½ khĂ¡c (khoĂ¡ thá»© hai lá»‡ch). NgÆ°á»i dĂ¹ng chuyá»ƒn Ä‘áº¡i lĂ½ lĂ  viá»‡c **bĂ¬nh thÆ°á»ng** â‡’ phiáº¿u cÅ© cá»§a há»
        //     rá»¥ng dáº§n theo thá»i gian, **khĂ´ng cĂ³ thĂ´ng bĂ¡o nĂ o**.
        // đŸ”´ **`case tt.status when 0 â€¦ when 1 â€¦ end` KHĂ”NG CĂ“ `else`** â‡’ tráº¡ng thĂ¡i ngoĂ i {0,1} â‡’ `StatusText` **NULL**.
        // đŸ”´đŸ”´ **KHá»I CHI TIáº¾T NUá»T DĂ’NG Báº°NG `inner join ser_inv_stockbalance`**:
        //     `inner join ser_inv_stockbalance sb on td.partid = sb.partid **and** td.BalanceLocationId = sb.LocationId`
        //   â‡’ DĂ²ng phá»¥ tĂ¹ng **chÆ°a cĂ³ báº£n ghi tá»“n** á»Ÿ kho cĂ¢n Ä‘á»‘i Ä‘Ă³ bá»‹ **loáº¡i khá»i chi tiáº¿t phiáº¿u**. Vá»›i chá»©ng tá»«
        //     **Ä‘iá»u chá»‰nh tá»“n kho**, Ä‘Ă¢y chĂ­nh lĂ  **trÆ°á»ng há»£p cáº§n Ä‘iá»u chá»‰nh nháº¥t** (phá»¥ tĂ¹ng má»›i, kho má»›i) â‡’
        //     phiáº¿u hiá»ƒn thá»‹ **Ă­t dĂ²ng hÆ¡n** sá»‘ dĂ²ng Ä‘Ă£ lÆ°u â‡’ **lá»‡ch cĂ¢m**.
        //   âª Ă‚m tĂ­nh: `inner join Ser_MST_part` vĂ  `inner join #Ser_Inv_StockAdj` lĂ  **Ä‘Ăºng Ă½**.
        // đŸ”´ Khá»‘i chi tiáº¿t chá»‰ sinh khi `strIsGetDetail == TConst.Flag.**Active**`; má»Ÿ háº±ng láº¥y GIĂ TRá» = **"1"**
        //   (`Const.Main.cs:28`), ngÆ°á»£c láº¡i thay báº±ng `-- Nothing.` (khuĂ´n #582) â‡’ chá»— gá»i pháº£i tá»± kiá»ƒm `Tables.Count > 1`.
        // â ï¸ **KhĂ´ng cĂ³ `ORDER BY`** á»Ÿ cáº£ hai cĂ¢u; báº£ng táº¡m chá»‰ giá»¯ `StockAdjId` rá»“i ná»‘i láº¡i báº£ng gá»‘c.
        // đŸ“Œ LÆ°á»£t PARITY â€” vĂ¡ endpoint `/api/stockadjs` Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n.

        // ===== Phiáº¿u Ä‘iá»u chá»‰nh tá»“n kho (StockAdj â€” port 1:1 FrmStockAdjCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/stockadjs", async (AppDbContext db, ITenantContext t, string? status, string? no, bool? isPending, bool? isFinished, DateTime? fromDate, DateTime? toDate) =>
        {
            var q = db.StockAdjs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(x => x.StockAdjNo.Contains(no!));
            // FrmStockAdjSearch: isPending/isFinished KHĂ”NG loáº¡i trá»« nhau â€” cáº£ hai hoáº·c cáº£ hai false = khĂ´ng lá»c.
            if (isPending == true && isFinished != true) q = q.Where(x => x.Status == "0");
            else if (isFinished == true && isPending != true) q = q.Where(x => x.Status == "1");
            if (fromDate is not null) q = q.Where(x => x.StockAdjDate != null && x.StockAdjDate >= fromDate);
            if (toDate is not null) q = q.Where(x => x.StockAdjDate != null && x.StockAdjDate <= toDate);
            var rows = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.UserCreate, x.Remark, x.Status, x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy,   // #1228 Â§12
                lines = db.StockAdjLines.Count(l => l.OrgId == t.OrgId && l.StockAdjId == x.Id)
            }).ToListAsync();
            // #619: nguá»“n ná»‘i sys_user báº±ng HAI khoĂ¡ (UserCode + DealerCode) vĂ  lĂ  INNER â‡’ nuá»‘t phiáº¿u.
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();
            var items = rows.Select(x => new
            {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.Remark, x.Status,
                x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy, x.lines,
                userName = users.FirstOrDefault(u => u.UserCode == x.CreatedBy && u.DealerCode == x.DealerCode)?.UserName,
                // Nguá»“n: case status when 0 / when 1 â€” KHĂ”NG cĂ³ else â‡’ ngoĂ i {0,1} lĂ  NULL.
                statusText = x.Status == "0" ? "Má»›i táº¡o" : x.Status == "1" ? "Káº¿t thĂºc" : null,
            }).ToList();
            var droppedByUserJoin = items.Count(x => x.userName is null);
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #619 =====
                droppedByInnerJoinSysUser = droppedByUserJoin,
                sysUserJoinIsInnerOnTwoKeys = "nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode => phieu BIEN MAT khoi danh sach neu nguoi tao bi xoa HOAC da chuyen sang dai ly khac; port GIU phieu va dem so bi nuot",
                statusTextHasNoElse = "case tt.status when 0 then Moi tao when 1 then Ket thuc end â€” khong co else => trang thai ngoai {0,1} tra NULL",
                commonCenterPlaceholderIsActuallyMainDb = "RUT LAI #581/#611/#618: @strDBName_CommonCenter luon duoc thay bang _strConfig_DBName_Main (180/180 site laptop, 233/233 may 150) va _strConfig_DBName_Main la config DBName DUY NHAT => KHONG co DB rieng ten CommonCenter, chi la goi cheo sang DB Main bang ten tuong minh",
                migrationDirectionIsNotOneWay = "DIFF hai cay cua chinh ham nay: cay MOI (live tren may 150) BO tien to cheo, doc sys_user CUC BO trong DB WH; dong Replace bi COMMENT chu khong xoa",
                twoTreesReadSysUserFromDifferentDbs = "cay cu doc sys_user o Main, cay moi doc o WH => neu sys_user cua WH khong phai ban sao dong bo thi hai cay loai di hai tap dong khac nhau",
                noOrderByInSource = true,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #1542 â€” `Ser_StockAdj_Get` (báº£n Äáº I LĂ, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:16829` goi THANG) =====
        // Nguon `BizCarSv.Inventory.Stock.cs:4427-4600` (md5 than ham KHOP giua V20 va V20.2023.Release).
        // GREP TRUOC: Mini co `GET /api/stockadjs` (port `Ser_StockAdj_Get_WH` #619) nhung **KHONG** co route nao port
        //   ban DAI LY `Ser_StockAdj_Get` (grep `Ser_StockAdj_Get\b` = 0 hit ngoai `_WH`) â‡’ GAP that. đŸ”´ BAN ANH EM cua
        //   #619: cung khuon phieu dieu chinh ton kho nhung chay tren `_dbDealer`; MiniHTC mot CSDL â‡’ giu HAI route
        //   rieng (bai hoc #560).
        // đŸ”´đŸ”´ INNER JOIN SANG BANG NGUOI DUNG BANG *HAI* KHOA (#410 â€” mat dong luc DOC):
        //   `join sys_user u on tt.UserCreate = u.UserCode and tt.DealerCode = u.DealerCode` â‡’ phieu BIEN MAT neu nguoi
        //   tao bi xoa HOAC da chuyen dai ly. Port GIU phieu va dem so bi nuot (giong #619).
        // đŸ”´ `case tt.status when 0 then N'Moi tao' when 1 then N'Ket thuc' end` KHONG CO `else` â‡’ ngoai {0,1} â‡’ NULL.
        // đŸ”´đŸ”´ KHOI CHI TIET NUOT DONG BANG `inner join ser_inv_stockbalance sb on td.partid = sb.partid and
        //   td.BalanceLocationId = sb.LocationId` â‡’ dong phu tung CHUA co ban ghi ton o kho can doi do bi LOAI.
        //   âª Am tinh: `inner join Ser_MST_part` va `inner join #Ser_Inv_StockAdj` la DUNG Y.
        // đŸ”´ Khoi chi tiet chi sinh khi `strIsGetDetail == TConst.Flag.Active` (gia tri "1"); nguoc lai thay bang
        //   `-- Nothing.` â‡’ cho goi phai tu kiem `Tables.Count > 1`.
        // â ï¸ `[@strDBName_CommonCenter]` luon = `_strConfig_DBName_Main` (bai hoc #619) â‡’ Mini mot CSDL.
        // â ï¸ **Khong co `ORDER BY`** o ca hai cau; bang tam chi giu `StockAdjId` roi noi lai bang goc.
        // â ï¸ `Ser_Inv_StockAdj` â†’ Mini `StockAdj`; `Ser_Inv_StockAdjDetail` â†’ Mini `StockAdjLine`;
        //   `Ser_MST_part` â†’ Mini `ServicePart`; `ser_inv_stockbalance` â†’ Mini `SerInvStockBalance`; `sys_user` â†’ Mini `SysUser`.
        //   Entity `StockAdj`/`StockAdjLine`/`ServicePart`/`SerInvStockBalance`/`SysUser` da du cot â‡’ KHONG can Â§12.
        app.MapGet("/api/stockadjs/dealer", async (AppDbContext db, ITenantContext t,
            string? stockAdjIdList, string? dealerCodeList, string? stockAdjNoList, string? stockAdjDateList,
            string? statusList, string? userCreateList, string? isGetDetail) =>
        {
            var idList = (stockAdjIdList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dealerCodes = (dealerCodeList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var noList = (stockAdjNoList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var dateList = (stockAdjDateList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var statusListV = (statusList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var userList = (userCreateList ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            var q = db.StockAdjs.Where(x => x.OrgId == t.OrgId);
            if (idList.Count > 0) q = q.Where(x => idList.Contains(x.Id.ToString()));
            if (dealerCodes.Count > 0) q = q.Where(x => x.DealerCode != null && dealerCodes.Contains(x.DealerCode));
            if (noList.Count > 0) q = q.Where(x => noList.Contains(x.StockAdjNo));
            if (dateList.Count > 0) q = q.Where(x => x.StockAdjDate != null && dateList.Contains(x.StockAdjDate.Value.ToString("yyyy-MM-dd")));
            if (statusListV.Count > 0) q = q.Where(x => statusListV.Contains(x.Status));
            if (userList.Count > 0) q = q.Where(x => x.CreatedBy != null && userList.Contains(x.CreatedBy));
            var rows = await q.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();

            // Nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode (INNER â‡’ nuot phieu).
            var users = await db.SysUsers.Where(u => u.OrgId == t.OrgId)
                .Select(u => new { u.UserCode, u.UserName, u.DealerCode }).ToListAsync();

            // Khoi chi tiet: chi sinh khi strIsGetDetail == "1" (TConst.Flag.Active).
            var wantDetail = (isGetDetail ?? "").Trim() == "1";
            List<object>? detail = null;
            if (wantDetail)
            {
                var adjIds = rows.Select(x => x.Id).ToList();
                var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && adjIds.Contains(l.StockAdjId)).AsNoTracking().ToListAsync();
                // inner join Ser_MST_part p on td.partid = p.partId â‡’ chi giu dong co phu tung trong danh muc.
                var partCodes = lines.Select(l => l.PartCode).Distinct().ToList();
                var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode))
                    .Select(p => new { p.PartCode, p.PartID, p.PartName, p.Unit }).ToListAsync();
                var partByCode = parts.ToDictionary(p => p.PartCode, p => p);
                // inner join ser_inv_stockbalance sb on td.partid = sb.partid and td.BalanceLocationId = sb.LocationId â‡’ nuot dong.
                var balances = await db.SerInvStockBalances.Where(b => b.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                detail = lines
                    .Where(l => partByCode.ContainsKey(l.PartCode))
                    .Select(l =>
                    {
                        var part = partByCode[l.PartCode];
                        var bal = balances.FirstOrDefault(b => b.PartID == part.PartID && b.LocationID == l.BalanceLocation);
                        return new { l, part, bal };
                    })
                    .Where(x => x.bal is not null)   // inner join ser_inv_stockbalance â‡’ loai dong khong co ban ghi ton
                    .Select(x => (object)new
                    {
                        x.l.StockAdjId, x.l.PartCode, partName = x.part.PartName, unit = x.part.Unit,
                        x.l.QtyBalance, x.l.QtyAdjust, x.l.BalanceLocation, x.l.InStockLocation,
                        balanceQuantity = x.bal!.InStockQuantity,
                    })
                    .ToList();
            }

            var items = rows.Select(x => new
            {
                x.Id, x.StockAdjNo, x.StorageCode, x.DealerCode, x.StockAdjDate, x.Remark, x.Status,
                x.CreatedBy, x.CreatedAt, x.ApprovedAt, x.LogLUDateTime, x.LogLUBy,
                userName = users.FirstOrDefault(u => u.UserCode == x.CreatedBy && u.DealerCode == x.DealerCode)?.UserName,
                // Nguon: case status when 0 / when 1 â€” KHONG co else â‡’ ngoai {0,1} la NULL.
                statusText = x.Status == "0" ? "Má»›i táº¡o" : x.Status == "1" ? "Káº¿t thĂºc" : null,
            }).ToList();
            var droppedByUserJoin = items.Count(x => x.userName is null);
            return Results.Ok(new
            {
                count = items.Count, items, detail,
                onlyLiveConfirmed1542 = "#1542: Ser_StockAdj_Get â€” BizCarSv.Inventory.Stock.cs:4427, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:16829 (WS goi THANG)",
                siblingOf619 = "BAN ANH EM cua #619 (Ser_StockAdj_Get_WH): cung khuon phieu dieu chinh ton kho nhung chay tren _dbDealer; MiniHTC mot CSDL => giu HAI route rieng (bai hoc #560)",
                droppedByInnerJoinSysUser = droppedByUserJoin,
                sysUserJoinIsInnerOnTwoKeys = "nguon: join sys_user u on tt.UserCreate = u.UserCode AND tt.DealerCode = u.DealerCode => phieu BIEN MAT neu nguoi tao bi xoa HOAC da chuyen dai ly; port GIU phieu va dem so bi nuot",
                statusTextHasNoElse = "case tt.status when 0 then Moi tao when 1 then Ket thuc end â€” khong co else => trang thai ngoai {0,1} tra NULL",
                detailBlockDropsRowsByBalanceJoin = "khoi chi tiet: inner join ser_inv_stockbalance sb on td.partid = sb.partid and td.BalanceLocationId = sb.LocationId => dong phu tung CHUA co ban ghi ton o kho can doi do bi LOAI (am tinh: inner join Ser_MST_part va #Ser_Inv_StockAdj la dung y)",
                detailOnlyWhenIsGetDetailActive = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active (gia tri 1); nguoc lai thay bang -- Nothing. => cho goi phai tu kiem Tables.Count > 1",
                noOrderByInSource = true,
                twoTreesMatch = "3B: than ham Ser_StockAdj_Get md5 KHOP giua V20 va V20.2023.Release (ddb9a50a)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/stockadjs", async (StockAdjDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });
            var dup = lines.GroupBy(l => l.PartCode!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"MĂ£ phá»¥ tĂ¹ng {dup.Key} bá»‹ trĂ¹ng!" });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            // đŸ”´ Sá»‘ phiáº¿u do CLIENT truyá»n rá»“i `.ToUpper()` (nguá»“n `StockOutAdjCreate`: tham sá»‘ `strStockOutAdjNo`),
            //    KHĂ”NG pháº£i server tá»± sinh â€” port cÅ© tá»± bá»‹a "ADJyyMMddHHmmss" â‡’ khĂ´ng khá»›p sá»‘ phiáº¿u há»‡ nguá»“n.
            var no = (dto.StockAdjNo ?? "").Trim().ToUpperInvariant();
            if (no.Length == 0) return Results.BadRequest(new { error = "Báº¡n chÆ°a nháº­p sá»‘ phiáº¿u Ä‘iá»u chá»‰nh." });
            if (await db.StockAdjs.AnyAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ phiáº¿u {no} Ä‘Ă£ tá»“n táº¡i!" });
            var h = new StockAdj { OrgId = t.OrgId, StockAdjNo = no, StorageCode = dto.StorageCode, DealerCode = dto.DealerCode, StockAdjDate = dto.StockAdjDate ?? DateTime.Now, Remark = dto.Remark, Status = "0", CreatedBy = by, CreatedAt = DateTime.Now, UserCreate = dto.UserCreate, LogLUDateTime = DateTime.Now, LogLUBy = by };   // #1075   // #395 UserCreate
            db.StockAdjs.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.StockAdjLines.Add(new StockAdjLine { OrgId = t.OrgId, StockAdjId = h.Id, PartCode = l.PartCode!.Trim(), PartName = l.PartName, Unit = l.Unit, QtyBalance = l.QtyBalance, QtyAdjust = l.QtyAdjust, BalanceLocation = l.BalanceLocation, InStockLocation = l.InStockLocation, PartID = l.PartID, LogLUBy = by, LogLUDateTime = DateTime.Now });   // #1554
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/stockadjs/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id)
                .Select(l => new { l.PartCode, l.PartName, l.Unit, l.QtyBalance, l.QtyAdjust, l.BalanceLocation, l.InStockLocation, l.PartID, l.LogLUBy, l.LogLUDateTime }).ToListAsync();   // #1554
            // #619: khá»‘i chi tiáº¿t cá»§a nguá»“n dĂ¹ng `inner join ser_inv_stockbalance sb on td.partid = sb.partid
            //       and td.BalanceLocationId = sb.LocationId` â‡’ dĂ²ng chÆ°a cĂ³ báº£n ghi tá»“n á»Ÿ kho cĂ¢n Ä‘á»‘i bá»‹ LOáº I.
            var droppedByBalanceJoin = lines.Count(l => string.IsNullOrWhiteSpace(l.BalanceLocation));
            return Results.Ok(new
            {
                h.StockAdjNo, h.StorageCode, h.DealerCode, h.StockAdjDate, h.Remark, h.Status, h.CreatedBy, h.CreatedAt, h.ApprovedAt, h.LogLUDateTime, h.LogLUBy,   // #1392 Â§12
                count = lines.Count, totalAdjust = lines.Sum(x => x.QtyAdjust), lines,
                // ===== #619 =====
                droppedByInnerJoinStockBalance = droppedByBalanceJoin,
                detailJoinDropsPartsWithoutBalance = "nguon: inner join ser_inv_stockbalance theo (partid, BalanceLocationId) => dong phu tung CHUA CO ban ghi ton o kho can doi bi loai khoi chi tiet; voi chung tu DIEU CHINH TON KHO day chinh la truong hop can dieu chinh nhat (phu tung moi, kho moi) => phieu hien thi IT DONG hon so dong da luu",
                detailOnlyWhenFlagActive = "khoi chi tiet chi sinh khi strIsGetDetail == TConst.Flag.Active, mo hang lay GIA TRI = 1 (Const.Main.cs:28); nguoc lai thay bang -- Nothing. (khuon #582) => cho goi phai tu kiem Tables.Count > 1",
                portReturnsAllLines = true,
            });
        }).RequireAuthorization();


        // đŸ”´ Káº¾T THĂC phiáº¿u Ä‘iá»u chá»‰nh â€” port `ProcessFinishStockOutAdj` (BizCarSv.Inventory.StockAdj.cs:240-378).
        // Port cÅ© chá»‰ Äá»”I Cá»œ approve/reject mĂ  **KHĂ”NG há» Ä‘á»™ng vĂ o tá»“n kho** â‡’ "Ä‘iá»u chá»‰nh tá»“n kho" khĂ´ng Ä‘iá»u chá»‰nh gĂ¬.
        // Nguá»“n khi káº¿t thĂºc: má»—i dĂ²ng TRá»ª tá»“n á»Ÿ kho CĂ‚N Äá»I rá»“i CHUYá»‚N sang kho ÄĂCH, cĂ³ guard tá»“n táº¡i tá»“n kho trÆ°á»›c.
        // â ï¸ NhĂ¡nh "reject" Ä‘Ă£ Bá»: nguá»“n khĂ´ng cĂ³ huá»· phiáº¿u Ä‘iá»u chá»‰nh (`Ser_StockAdj` chá»‰ "0"/"1").
        // ===== #176 Sá»¬A vĂ  XOĂ phiáº¿u Ä‘iá»u chá»‰nh tá»“n â€” `Ser_StockAdj_Update` (5300) / `_Delete` (4829) =====
        // Nguá»“n: TCMotor `DMSCarSv/TERP.BizCarSv/BizCarSv.Inventory.Stock.cs` â€” BÆ¯á»C 3B: md5 cáº£ file `d91ec639`
        //   KHá»P 2 mĂ¡y (laptop `V20.2023.Release.V2`, mĂ¡y 150 `V20.2023.Release` â€” hai tĂªn, má»™t ná»™i dung, xem #174).
        // TWIN: `TERP.WSCarSv/App_Code/WSCarSv.cs` gá»i `_biz.Ser_StockAdj_Create/_Update/_Delete/_Get` â€”
        //   bá»‘n lá»‡nh, MiniHTC má»›i cĂ³ Create + Get + finish â‡’ lÆ°á»£t nĂ y bĂ¹ ná»‘t Update vĂ  Delete.
        //
        // â ï¸ LÆ¯U Ă Báº¢NG: cá»¥m nĂ y ghi **`Ser_Inv_StockAdj`**, KHĂC báº£ng `Ser_Inv_StockOutAdj` cá»§a
        //    `StockOutAdjCreate` (`BizCarSv.Inventory.StockAdj.cs`). Hai báº£ng, hai cá»¥m â€” dá»… láº«n vĂ¬ tĂªn gáº§n giá»‘ng.
        app.MapPost("/api/stockadjs/{no}/update", async (string no, StockAdjDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });

            // đŸ”´ `Ser_StockAdj_NotAllowFinish`: phiáº¿u Ä‘Ă£ káº¿t thĂºc ("1") thĂ¬ khĂ´ng sá»­a Ä‘Æ°á»£c ná»¯a.
            if (h.Status != "0")
                return Results.BadRequest(new { error = $"Phiáº¿u Ä‘ang á»Ÿ tráº¡ng thĂ¡i '{h.Status}' â€” chá»‰ sá»­a Ä‘Æ°á»£c phiáº¿u Má»›i táº¡o (0)." });

            var lines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dĂ²ng phá»¥ tĂ¹ng." });

            var wh = dto.StorageCode ?? h.StorageCode ?? "";
            var seen = new HashSet<string>();
            foreach (var l in lines)
            {
                var part = l.PartCode!.Trim().ToUpperInvariant();
                var bal = (l.BalanceLocation ?? "").Trim();
                var dst = (l.InStockLocation ?? "").Trim();

                // đŸ”´ `Ser_StockAdj_LocationNotChange`: vá»‹ trĂ­ CĂ‚N Äá»I vĂ  vá»‹ trĂ­ ÄĂCH khĂ´ng Ä‘Æ°á»£c trĂ¹ng nhau â€”
                //    Ä‘iá»u chá»‰nh mĂ  khĂ´ng Ä‘á»•i vá»‹ trĂ­ thĂ¬ vĂ´ nghÄ©a. Guard nĂ y chá»‰ cĂ³ á»Ÿ `_Update`, `_Create` KHĂ”NG cĂ³.
                if (bal.Equals(dst, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"{part}: vá»‹ trĂ­ cĂ¢n Ä‘á»‘i vĂ  vá»‹ trĂ­ Ä‘Ă­ch trĂ¹ng nhau ('{bal}').", partCode = part });

                // đŸ”´ `Ser_StockAdj_QtyChangeOverBalance`: sá»‘ lÆ°á»£ng Ä‘iá»u chá»‰nh khĂ´ng Ä‘Æ°á»£c vÆ°á»£t Tá»’N THá»°C táº¡i vá»‹ trĂ­ cĂ¢n Ä‘á»‘i.
                // â ï¸ Nguá»“n chá»‰ kiá»ƒm KHI TĂŒM THáº¤Y dĂ²ng tá»“n (`if (dtStockBalance != null && Rows.Count > 0)`);
                //    khĂ´ng cĂ³ tá»“n thĂ¬ **bá» qua**, khĂ´ng bĂ¡o lá»—i. Giá»¯ Ä‘Ăºng â€” khĂ¡c `/finish` vá»‘n báº¯t buá»™c pháº£i cĂ³ tá»“n.
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh
                    && x.PartCode == part && (x.Location ?? "") == bal);
                if (st is not null && st.OnHand < l.QtyAdjust)
                    return Results.BadRequest(new { error = $"{part}@{bal}: sá»‘ lÆ°á»£ng Ä‘iá»u chá»‰nh {l.QtyAdjust} vÆ°á»£t tá»“n {st.OnHand}.", partCode = part });

                // `Ser_StockAdj_PartDuplicate`
                if (!seen.Add(part))
                    return Results.BadRequest(new { error = $"MĂ£ phá»¥ tĂ¹ng {part} bá»‹ trĂ¹ng!", partCode = part });
            }

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            if (dto.StorageCode is not null) h.StorageCode = dto.StorageCode;
            if (dto.DealerCode is not null) h.DealerCode = dto.DealerCode;
            if (dto.StockAdjDate is not null) h.StockAdjDate = dto.StockAdjDate;
            if (dto.UserCreate is not null) h.UserCreate = dto.UserCreate;   // #395 Ser_StockAdj_Update ghi UserCreate
            h.Remark = dto.Remark;
            h.LogLUDateTime = now; h.LogLUBy = who;

            // Nguá»“n dá»±ng láº¡i trá»n bá»™ dĂ²ng theo báº£ng Ä‘áº§u vĂ o.
            var old = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            db.StockAdjLines.RemoveRange(old);
            foreach (var l in lines)
                db.StockAdjLines.Add(new StockAdjLine
                {
                    OrgId = t.OrgId, StockAdjId = h.Id, PartCode = l.PartCode!.Trim().ToUpperInvariant(),
                    PartName = l.PartName, Unit = l.Unit, QtyBalance = l.QtyBalance, QtyAdjust = l.QtyAdjust,
                    BalanceLocation = l.BalanceLocation, InStockLocation = l.InStockLocation
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, h.Status, replaced = old.Count, lines = lines.Count, h.LogLUDateTime, h.LogLUBy });
        }).RequireAuthorization();


        // đŸ”´ `Ser_StockAdj_Delete` (4829): guard DUY NHáº¤T lĂ  **`Status == Finished` thĂ¬ cháº·n**
        //    (`Ser_StockAdj_DeleteNotAllow`) â€” tá»©c phiáº¿u Má»›i táº¡o xoĂ¡ Ä‘Æ°á»£c, phiáº¿u Ä‘Ă£ káº¿t thĂºc thĂ¬ khĂ´ng.
        app.MapDelete("/api/stockadjs/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status == "1")
                return Results.BadRequest(new { error = "Phiáº¿u Ä‘Ă£ káº¿t thĂºc â€” khĂ´ng xoĂ¡ Ä‘Æ°á»£c." });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            db.StockAdjLines.RemoveRange(lines);
            db.StockAdjs.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, linesDeleted = lines.Count });
        }).RequireAuthorization();


        app.MapPost("/api/stockadjs/{no}/finish", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.StockAdjs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockAdjNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "0") return Results.BadRequest(new { error = "Chá»‰ káº¿t thĂºc Ä‘Æ°á»£c phiáº¿u á»Ÿ tráº¡ng thĂ¡i Má»›i táº¡o." });
            var lines = await db.StockAdjLines.Where(l => l.OrgId == t.OrgId && l.StockAdjId == h.Id).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Phiáº¿u khĂ´ng cĂ³ dĂ²ng phá»¥ tĂ¹ng." });

            var wh = h.StorageCode ?? "";
            // Guard theo nguá»“n: CheckNotExistStockBalance / CheckNotFoundPartInstance â€” thiáº¿u tá»“n á»Ÿ kho cĂ¢n Ä‘á»‘i lĂ  Lá»–I, khĂ´ng Ă¢m tháº§m bá» qua.
            foreach (var l in lines)
            {
                var bal = l.BalanceLocation ?? "";
                var st = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == bal);
                if (st is null) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y tá»“n kho cá»§a {l.PartCode} táº¡i vá»‹ trĂ­ cĂ¢n Ä‘á»‘i '{bal}'." });
                if (st.OnHand < l.QtyAdjust) return Results.BadRequest(new { error = $"Tá»“n khĂ´ng Ä‘á»§ cho {l.PartCode}@{bal}: cáº§n {l.QtyAdjust}, cĂ²n {st.OnHand}." });
            }
            foreach (var l in lines)
            {
                var bal = l.BalanceLocation ?? "";
                var src = await db.PartStocks.FirstAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == bal);
                src.OnHand -= l.QtyAdjust; src.UpdatedAt = DateTime.Now;

                // â ï¸ MĂ‚U THUáºªN NGUá»’N (Ä‘Ă£ ghi C0-bug3, KHĂ”NG tá»± sá»­a nguá»“n): nhĂ¡nh "chÆ°a cĂ³ báº£n ghi kho Ä‘Ă­ch" nguá»“n GĂN
                //    `= dActualQuantity` (cá»™ng vĂ o) cĂ²n nhĂ¡nh "Ä‘Ă£ cĂ³" láº¡i viáº¿t `- dActualQuantity` (trá»« tiáº¿p).
                //    Port theo nhĂ¡nh insert + Ä‘Ăºng ngá»¯ nghÄ©a comment nguá»“n "Chuyá»ƒn sá»‘ lÆ°á»£ng" â‡’ Cá»˜NG vĂ o kho Ä‘Ă­ch.
                var dst0 = l.InStockLocation ?? "";
                var dst = await db.PartStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WarehouseCode == wh && x.PartCode == l.PartCode && (x.Location ?? "") == dst0);
                if (dst is null)
                {
                    dst = new PartStock { OrgId = t.OrgId, WarehouseCode = wh, PartCode = l.PartCode, PartName = l.PartName, Location = l.InStockLocation, OnHand = 0 };
                    db.PartStocks.Add(dst);
                }
                dst.OnHand += l.QtyAdjust; dst.UpdatedAt = DateTime.Now;
            }
            h.Status = "1"; h.ApprovedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StockAdjNo, status = h.Status, statusName = "Káº¿t thĂºc", adjustedLines = lines.Count });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #906 Master loáº¡i cĂ´ng viá»‡c DV (`Ser_MST_ServiceType`) â€” VĂ khoĂ¡ upsert + `DealerCode` =====
        // Nguá»“n LIVE `Ser_Mst_ServiceType_{Get,Create,Update,Delete}` (`BizCarSv.Master.cs:5045/:5171/:5326/:5471`,
        // xĂ¡c nháº­n qua `HTCWSCarSv/WSCarSv.asmx.cs`). Báº£ng `Ser_MST_ServiceType` â€” cĂ¹ng nghi ngá» ban Ä‘áº§u báº±ng
        // case-insensitive grep, thoáº¡t tÆ°á»Ÿng "chÆ°a port", nhÆ°ng Ä‘Ă£ cĂ³ port Tá»ª NGUá»’N WINFORM khĂ¡c (`FrmServiceTypeCreate`,
        // entity `SerServiceType`) â€” cĂ¹ng báº«y Ä‘áº·t tĂªn nhÆ° #389.
        // đŸ”´đŸ”´đŸ”´ **`Ser_Mst_ServiceType_Update` GHI THIáº¾U Cáº¢ HAI Cá»˜T NHáº¬T KĂ, DĂ™ ÄĂƒ TĂNH Sáº´N `strTDate`**:
        //     `//dt_ServiceType.Rows[0]["LogLUDateTime"] = strTDate; alColumnEffective.Add("LogLUDateTime");`
        //     `//dt_ServiceType.Rows[0]["LogLuBy"] = strPartnerUserCode; alColumnEffective.Add("LogLuBy");`
        //   Cáº£ hai dĂ²ng ghi nháº­t kĂ½ Ä‘á»u bá»‹ COMMENT â€” cáº­p nháº­t tĂªn/Ä‘áº¡i lĂ½ cá»§a loáº¡i dá»‹ch vá»¥ khĂ´ng Ä‘á»ƒ láº¡i váº¿t ngÆ°á»i sá»­a.
        //   Mini KHĂ”NG port láº¡i lá»—i nĂ y: `UpdatedAt` váº«n Ä‘Æ°á»£c ghi (hĂ nh vi tá»‘t hÆ¡n nguá»“n, giá»¯ nguyĂªn).
        // đŸ”´đŸ”´ **PORT CÅ¨ THIáº¾U `DealerCode` â€” LĂ€M SAI KHOĂ UPSERT**: nguá»“n `Create`/`Update`/`Delete` Ä‘á»u nháº­n/lÆ°u',
        // `DealerCode` (má»—i Ä‘áº¡i lĂ½ cĂ³ DANH SĂCH LOáº I Dá»CH Vá»¤ RIĂNG, khoĂ¡ tháº­t lĂ  `TypeID` tá»± tÄƒng, KHĂ”NG pháº£i',
        // `TypeName`). Port cÅ© upsert theo `TypeName` TOĂ€N Cá»¤C (khĂ´ng cĂ³ `DealerCode`) â‡’ hai Ä‘áº¡i lĂ½ cĂ¹ng Ä‘áº·t tĂªn',
        // loáº¡i DV giá»‘ng nhau sáº½ VĂ” TĂŒNH DĂ™NG CHUNG má»™t dĂ²ng thay vĂ¬ cĂ³ hai dĂ²ng riĂªng theo nguá»“n.',
        // âª `Create` nguá»“n KHĂ”NG kiá»ƒm trĂ¹ng tĂªn (khĂ´ng guard) â€” Mini upsert theo tĂªn váº«n AN TOĂ€N HÆ N, giá»¯ nguyĂªn.
        // ===== #149: Master loáº¡i dá»‹ch vá»¥/cĂ´ng viá»‡c (SerServiceType â€” port 1:1 FrmServiceTypeCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/serservicetypes", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerServiceTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TypeName.Contains(q!));
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            var items = await qry.OrderBy(x => x.TypeName).Take(500)
                .Select(x => new { x.Id, x.TypeName, x.FlagActive, x.DealerCode, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #149 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serservicetypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/serservicetypes", async (SerServiceTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "TypeName", message = "ChÆ°a nháº­p tĂªn loáº¡i cĂ´ng viá»‡c." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0 hoáº·c 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dto.DealerCode);
            if (row is null)
            {
                row = new SerServiceType
                {
                    OrgId = t.OrgId,
                    TypeName = name,
                    DealerCode = dto.DealerCode,
                    FlagActive = fa,
                    CreatedAt = now,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.SerServiceTypes.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false, saved = true });
            }
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true, saved = true });
        }).RequireAuthorization();


        app.MapPost("/api/serservicetypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeName, row.FlagActive, row.DealerCode, row.CreatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/serservicetypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound", id });
            db.SerServiceTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== đŸ”´ #1520 `Ser_Mst_ServiceType_Get` (LIVE, `HTCWSCarSv/WSCarSv.asmx.cs:4507`) â€” GET DANH Má»¤C LOáº I Dá»CH Vá»¤ =====
        // Nguá»“n `BizCarSv.Master.cs:5098` â€” `select t.* from Ser_MST_ServiceType t` vá»›i 3 bá»™ lá»c qua `SqlUtils.BuildClause`
        //   (KHĂC `BuildClauseConditionList`): `t.TypeID` Â· `t.DealerCode` Â· `t.TypeName` â€” má»—i bá»™ lĂ  danh sĂ¡ch `|`,
        //   má»—i pháº§n tá»­ cĂ³ thá»ƒ mang TIá»€N Tá» TOĂN Tá»¬ (`=`, `!=`, `>`, `<`, `>=`, `<=`, `LIKE`, `NOT LIKE`, `IS NULL`,
        //   `IS NOT NULL`, `IN`, `NOT IN`); thiáº¿u toĂ¡n tá»­ â‡’ `nCase = 0` â‡’ má»‡nh Ä‘á» **Bá» Bá» IM Láº¶NG** (#410).
        //   `BuildClause` cĂ²n `.ToUpper()` Cáº¢ chuá»—i Ä‘iá»u kiá»‡n LáºªN giĂ¡ trá»‹ â‡’ so sĂ¡nh luĂ´n á»Ÿ dáº¡ng HOA.
        // â ï¸ Route `/api/serservicetypes` (POST) + `/{id}/toggle` + DELETE Ä‘Ă£ cĂ³, nhÆ°ng KHĂ”NG cĂ³ GET nĂ o
        //   theo bá»™ lá»c nguá»“n â‡’ Ä‘Ă¢y lĂ  GAP tháº­t (grep `Ser_Mst_ServiceType_Get` = 0 hit).
        // đŸ“Œ Â§12: entity `SerServiceType` Ä‘Ă£ Ä‘á»§ cá»™t (t.* = cáº£ báº£ng, ká»ƒ cáº£ `LogLU*` #1508) â€” khĂ´ng thĂªm field má»›i.
        // 3B: hai cĂ¢y nguá»“n â€” thĂ¢n hĂ m `Ser_Mst_ServiceType_Get` md5 KHá»P (3b6a1a2d).
        app.MapGet("/api/serservicetypes/get", async (AppDbContext db, ITenantContext t,
            string? typeIdConditionList, string? dealerCodeConditionList, string? typeNameConditionList) =>
        {
            var qry = db.SerServiceTypes.Where(x => x.OrgId == t.OrgId);
            // BuildClause("and", "t.TypeID", strTypeIDConditionList, "@p", â€¦) â€” danh sĂ¡ch `|`, má»—i pháº§n tá»­ cĂ³ thá»ƒ cĂ³ toĂ¡n tá»­.
            if (!string.IsNullOrWhiteSpace(typeIdConditionList))
            {
                var conds = typeIdConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.TypeName == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.TypeName != null); continue; }
                    // TypeID lĂ  khoĂ¡ sá»‘ tá»± tÄƒng â€” nguá»“n so sĂ¡nh dáº¡ng chuá»—i; Mini so theo Id (long).
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id == n); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id != n); continue; }
                    if (c.StartsWith(">=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id >= n); continue; }
                    if (c.StartsWith("<=")) { var v = c.Substring(2).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id <= n); continue; }
                    if (c.StartsWith(">")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id > n); continue; }
                    if (c.StartsWith("<")) { var v = c.Substring(1).Trim(); if (long.TryParse(v, out var n)) qry = qry.Where(x => x.Id < n); continue; }
                    // GiĂ¡ trá»‹ TRáº¦N (khĂ´ng toĂ¡n tá»­) â‡’ nCase = 0 â‡’ nguá»“n Bá» IM Láº¶NG má»‡nh Ä‘á» (#410) â€” giá»¯ Ä‘Ăºng, khĂ´ng lá»c.
                }
            }
            if (!string.IsNullOrWhiteSpace(dealerCodeConditionList))
            {
                var conds = dealerCodeConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.DealerCode == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.DealerCode != null); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); qry = qry.Where(x => x.DealerCode != v); continue; }
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); qry = qry.Where(x => x.DealerCode == v); continue; }
                    if (c.StartsWith("LIKE")) { var v = c.Substring(4).Trim().Replace("%", ""); qry = qry.Where(x => x.DealerCode != null && x.DealerCode.ToUpper().Contains(v)); continue; }
                    if (c.StartsWith("NOT LIKE")) { var v = c.Substring(8).Trim().Replace("%", ""); qry = qry.Where(x => x.DealerCode == null || !x.DealerCode.ToUpper().Contains(v)); continue; }
                    // GiĂ¡ trá»‹ TRáº¦N â‡’ nguá»“n bá» im láº·ng má»‡nh Ä‘á» (#410).
                }
            }
            if (!string.IsNullOrWhiteSpace(typeNameConditionList))
            {
                var conds = typeNameConditionList!.Split('|', StringSplitOptions.RemoveEmptyEntries);
                foreach (var raw in conds)
                {
                    var c = raw.Trim().ToUpper();
                    if (c.Length < 1) continue;
                    if (c.StartsWith("IS NULL")) { qry = qry.Where(x => x.TypeName == null); continue; }
                    if (c.StartsWith("IS NOT NULL")) { qry = qry.Where(x => x.TypeName != null); continue; }
                    if (c.StartsWith("!=")) { var v = c.Substring(2).Trim(); qry = qry.Where(x => x.TypeName != v); continue; }
                    if (c.StartsWith("=")) { var v = c.Substring(1).Trim(); qry = qry.Where(x => x.TypeName == v); continue; }
                    if (c.StartsWith("LIKE")) { var v = c.Substring(4).Trim().Replace("%", ""); qry = qry.Where(x => x.TypeName != null && x.TypeName.ToUpper().Contains(v)); continue; }
                    if (c.StartsWith("NOT LIKE")) { var v = c.Substring(8).Trim().Replace("%", ""); qry = qry.Where(x => x.TypeName == null || !x.TypeName.ToUpper().Contains(v)); continue; }
                    // GiĂ¡ trá»‹ TRáº¦N â‡’ nguá»“n bá» im láº·ng má»‡nh Ä‘á» (#410).
                }
            }
            var items = await qry.OrderBy(x => x.TypeName)
                .Select(x => new { x.Id, x.TypeName, x.DealerCode, x.FlagActive, x.CreatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items,
                onlyLiveConfirmed1520 = "#1520: Ser_Mst_ServiceType_Get â€” BizCarSv.Master.cs:5098, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:4507",
                echoAllColumnsFromStar = "#1520: nguon SELECT t.* => moi cot Ser_MST_ServiceType phai co o GET (bai hoc #539)",
                buildClauseSilentDrop = "#410: nguon dung SqlUtils.BuildClause (doi toan tu o dau chuoi); gia tri TRAN khong toan tu => nCase=0 => menh de BI BO IM LANG â€” Mini giu dung, khong loc",
                buildClauseUppercasesBothSides = "BuildClause .ToUpper() CA chuoi dieu kien LAN gia tri => so sanh luon o dang HOA; Mini giu dung",
                twoTreesMatch = "3B: than ham Ser_Mst_ServiceType_Get md5 KHOP giua V20 va V20.2023.Release (3b6a1a2d)" });
        }).RequireAuthorization();


        // ===== đŸ”´ #1058 MĂ€N: `Mst_Ser_AppType` (loáº¡i lá»‹ch háº¹n dá»‹ch vá»¥) =====
        // #Round161: 1:1 error codes & guards, GET by code/id, PUT, toggle, DELETE, port Â§12 fields.
        app.MapGet("/api/serapptypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerAppTypeMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.AppTypeCode.Contains(q!) || (x.AppTypeName != null && x.AppTypeName.Contains(q!)));
            var items = await qry.OrderBy(x => x.AppTypeCode).Take(500)
                .Select(x => new
                {
                    x.Id, x.AppTypeCode, x.AppTypeName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serapptypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serapptypes", async (SerAppTypeMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var code = (dto.AppTypeCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeCode báº¯t buá»™c." });
            var name = (dto.AppTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeName báº¯t buá»™c." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

            var existing = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == code);
            if (existing is not null)
                return Results.Conflict(new { error = "ErrHTC.MSG_WARNING_DUPLICATE_VALUE", message = "AppTypeCode Ä‘Ă£ tá»“n táº¡i." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            var row = new SerAppTypeMst
            {
                OrgId = t.OrgId,
                AppTypeCode = code,
                AppTypeName = name,
                FlagActive = fa,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = dto.CreatedBy ?? actor,
                LogLUDateTime = dto.LogLUDateTime ?? now,
                LogLUBy = dto.LogLUBy ?? actor,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.SerAppTypeMsts.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt,
                isNew = true
            });
        }).RequireAuthorization();


        app.MapPut("/api/serapptypes/{code}", async (string code, SerAppTypeMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            var name = (dto.AppTypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name))
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "AppTypeName báº¯t buá»™c." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.AppTypeName = name;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.AppTypeName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serapptypes/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? (partnerUserCode ?? "system").Trim();
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now;
            row.LogLUBy = actor;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.AppTypeCode, row.FlagActive,
                row.LogLUDateTime, row.LogLUBy, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapDelete("/api/serapptypes/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim();
            var row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.AppTypeCode == c);
            if (row is null && long.TryParse(c, out var idVal))
                row = await db.SerAppTypeMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == idVal);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_Ser_AppType_NotFound", appTypeCode = c });

            db.SerAppTypeMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== đŸ”´ #1059 MĂ€N CHÆ¯A Tá»ªNG PORT: `Mst_Staff` (danh má»¥c nhĂ¢n viĂªn chung) =====
        app.MapGet("/api/mststaffs", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.MstStaffs.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StaffCode.Contains(q!) || (x.StaffName != null && x.StaffName.Contains(q!)));
            var items = await qry.OrderBy(x => x.StaffCode).Take(500)
                .Select(x => new
                {
                    x.Id, x.StaffCode, x.StaffName, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/mststaffs/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var scode = (code ?? "").Trim();
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == scode);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", staffCode = scode });
            return Results.Ok(new
            {
                row.Id, row.StaffCode, row.StaffName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy
            });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs", async (MstStaffDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.StaffCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Cáº§n StaffCode." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1")) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstStaffNotMatch", message = "FlagActive chá»‰ nháº­n 0/1." });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == code);
            var isNew = row is null;
            if (isNew)
            {
                row = new MstStaff
                {
                    OrgId = t.OrgId,
                    StaffCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? actor
                };
                db.MstStaffs.Add(row);
            }
            row!.StaffName = dto.StaffName;
            row.FlagActive = fa;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.StaffCode, row.StaffName, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, isNew
            });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", id });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/mststaffs/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var scode = (code ?? "").Trim();
            var row = await db.MstStaffs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == scode);
            if (row is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_MstStaffNotFound", staffCode = scode });
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = actor;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== Master kho dá»‹ch vá»¥ (SerStock â€” port 1:1 FrmStockCreate/Search, TCMotor DMSCarSv) =====
        app.MapGet("/api/serstocks", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.SerStocks.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StockNo.Contains(q!) || x.StockName!.Contains(q!));
            var items = await qry.OrderBy(x => x.StockNo).Take(500).Select(x => new { x.Id, x.StockNo, x.StockName, x.Contact, x.Address, x.Email, x.FlagActive,
                x.TelePhone, x.Fax, x.Mobi, x.Manager, x.Description, x.DealerCode, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1347 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Chi tiáº¿t 1 kho dá»‹ch vá»¥ theo mĂ£ kho
        app.MapGet("/api/serstocks/{stockNo}", async (string stockNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            return Results.Ok(new
            {
                row.Id, row.StockNo, row.StockName, row.Contact, row.Address, row.Email, row.FlagActive,
                row.TelePhone, row.Fax, row.Mobi, row.Manager, row.Description, row.DealerCode,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks", async (SerStockDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (dto.StockNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist" });
            if (!string.IsNullOrWhiteSpace(dto.Email) && !(dto.Email!.Contains('@') && dto.Email.Contains('.'))) return Results.BadRequest(new { error = "Email khĂ´ng há»£p lá»‡.", code = "ErrHTC.CommonAppData_EmailInvalid" });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1") return Results.BadRequest(new { error = "Tráº¡ng thĂ¡i hoáº¡t Ä‘á»™ng khĂ´ng há»£p lá»‡.", code = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch" });
            var by1074 = (partnerUserCode ?? "system").Trim(); var now1074 = DateTime.Now;
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            // #1074: SerStockCreate ghi VĂ” ÄIá»€U KIá»†N 6 cá»™t nghiá»‡p vá»¥ + 4 cá»™t nháº­t kĂ½ (DealerCode/CreatedDate/
            // CreatedBy chá»‰ set lĂºc Táº O â€” Update khĂ´ng Ä‘á»¥ng láº¡i).
            if (row is null) { row = new SerStock { OrgId = t.OrgId, StockNo = no, DealerCode = dto.DealerCode, CreatedDate = dto.CreatedDate ?? now1074, CreatedBy = dto.CreatedBy ?? by1074, CreatedAt = dto.CreatedAt ?? now1074, UpdatedAt = now1074 }; db.SerStocks.Add(row); }
            row.StockName = dto.StockName; row.Contact = dto.Contact; row.Address = dto.Address; row.Email = dto.Email; row.UpdatedAt = now1074;
            row.TelePhone = dto.TelePhone; row.Fax = dto.Fax; row.Mobi = dto.Mobi; row.Manager = dto.Manager; row.Description = dto.Description;
            row.LogLUDateTime = now1074; row.LogLUBy = by1074;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.StockName, row.FlagActive, row.TelePhone, row.Fax, row.Mobi, row.Manager, row.Description, row.DealerCode, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #838 MĂ€N Má»I: Sá»¬A / XOĂ KHO â€” `SerStock{Get,Create,Update,Delete}` (`Inventory.Master.cs`) =====
        // Bá»‘n hĂ m, **cáº£ bá»‘n LIVE** qua web WS (Mini má»›i cĂ³ `GET`/`POST /api/serstocks` + `/toggle`, port **tá»« FORM**):
        //   `:1483 Get`    md5 `3ee77869` (129 dĂ²ng, `Raise`=0)
        //   `:1622 Update` md5 `06c994ad` (148, `SaveData`=**3**) â†’ guard `this.checkExistStockCode(...)`
        //   `:1779 Create` md5 `30ad7f6c` (147, `SaveData`=**3**) â†’ **KHĂ”NG guard nĂ o**
        //   `:1933 Delete` md5 `abeb16f7` (163, `Raise`=**2**)
        //   â ï¸ `Delete` lĂ  **hĂ m cuá»‘i file** (file 2104 dĂ²ng) â‡’ láº¡i pháº£i dĂ¹ng nhĂ¡nh dá»± phĂ²ng `E=$((L+1))` â€” báº«y **C0-310**
        //     váº¥p láº§n thá»© **hai** (sau #832). **3B**: md5 `Delete` trĂªn 150 = `abeb16f7` **KHá»P**.
        //
        // đŸ”´đŸ”´đŸ”´ **Cáº¢ `Create` LáºªN `Update` Äá»€U KHĂ”NG CHá»NG TRĂ™NG MĂƒ KHO**
        //   Ăp **#403**, trĂ­ch **trá»n** danh sĂ¡ch region cá»§a `SerStockCreate`: `#region // temp` Â· `#region // Init:` Â·
        //   `#region // Save data` Â· catch Â· finally â€” **khĂ´ng cĂ³ `#region Check`**; `Raise`=0, `this.Check*`=0.
        //   CĂ²n `SerStockUpdate` **cĂ³** gá»i `checkExistStockCode`, nhÆ°ng má»Ÿ helper ra thĂ¬ nĂ³ tra
        //     `GetTableContents(â€¦, "StockNo","=",strStockNo, "DealerCode","=",strDealerCode, "IsActive","=","1")`
        //     `if (dtStock == null || dtStock.Rows.Count == 0) throw â€¦ **Ser_Inv_Stock_NotExist**`
        //   â‡’ NĂ³ lĂ  guard **"pháº£i Tá»’N Táº I"** cho nhĂ¡nh sá»­a, **KHĂ”NG** pháº£i guard chá»‘ng trĂ¹ng.
        //   â‡’ **KhĂ´ng nhĂ¡nh nĂ o cháº·n táº¡o hai kho cĂ¹ng `StockNo` trong má»™t Ä‘áº¡i lĂ½.**
        //   đŸ“Œ **Äá»«ng Ä‘á»c vá»™i thĂ nh "ngÆ°á»£c chiá»u #818"**: á»Ÿ #818 (`SerSupplier*`) Create **cĂ³** `checkExistSupplierCode`
        //     (nĂ©m khi **tĂ¬m tháº¥y**) cĂ²n Update lá»c sai pháº¡m vi; á»Ÿ #824 (`SerInsurance*`) **cáº£ hai** Ä‘á»u cĂ³ vĂ  nháº¥t quĂ¡n.
        //     á» Ä‘Ă¢y lĂ  trÆ°á»ng há»£p **thá»© ba**: **cáº£ hai Ä‘á»u thiáº¿u**. â‡’ Ba mĂ n master **trong cĂ¹ng má»™t file**
        //     `Inventory.Master.cs` + `Service.cs` cĂ³ **ba má»©c báº£o vá»‡ khĂ¡c nhau** cho cĂ¹ng má»™t loáº¡i nghiá»‡p vá»¥.
        //
        // âªđŸ”´ **NGHá»CH LĂ: `Delete` ÄÆ¯á»¢C Báº¢O Vá»† Tá»T HÆ N `Create`**
        //   `SerStockDelete` cĂ³ **2** `Raise`: `Ser_Inv_Stock_**NotExist**` vĂ 
        //   `Ser_Inv_Stock_**NotDeleteOnlyOneStock**` â€” **khĂ´ng cho xoĂ¡ kho cuá»‘i cĂ¹ng** cá»§a Ä‘áº¡i lĂ½.
        //   â‡’ Thuá»™c nhĂ³m **9 mĂ£ `*NotDelete*`** Ä‘Ă£ Ä‘áº¿m á»Ÿ **#825** (cĂ¡c hĂ m `Delete` lĂ m Ä‘Ăºng).
        //   â‡’ Tá»©c lĂ : **xoĂ¡ thĂ¬ cĂ³ hai lá»›p cháº·n, cĂ²n táº¡o thĂ¬ khĂ´ng cĂ³ lá»›p nĂ o** â€” trĂ¡i háº³n trá»±c giĂ¡c vá» rá»§i ro.
        //   ThĂ¢n xoĂ¡: `delete from Ser_Inv_Stock â€¦` cháº¡y trĂªn **ba** CSDL (`_dbMain` Â· `_dbWH` Â· `_dbDealer`, Ä‘á»u qua
        //   `ExecQuery` â€” láº¡i Ä‘Ăºng **#742**).
        // đŸ“Œ Mini: `PUT /api/serstocks/{stockNo}` vĂ  `DELETE /api/serstocks/{stockNo}` â€” **thĂªm** guard chá»‘ng trĂ¹ng mĂ£
        //   (nguá»“n thiáº¿u á»Ÿ cáº£ hai nhĂ¡nh) vĂ  **giá»¯** guard "khĂ´ng xoĂ¡ kho cuá»‘i cĂ¹ng" cá»§a nguá»“n.
        app.MapPut("/api/serstocks/{stockNo}", async (string stockNo, SerStockDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            var newNo = (dto.StockNo ?? no).Trim();
            if (!string.Equals(newNo, no, StringComparison.OrdinalIgnoreCase))
            {
                // Guard NGUON THIEU o ca hai nhanh â€” Mini them.
                var dup = await db.SerStocks.AnyAsync(x => x.OrgId == t.OrgId && x.Id != row.Id && x.StockNo == newNo);
                if (dup) return Results.Conflict(new { error = "MĂ£ kho Ä‘Ă£ tá»“n táº¡i.", code = "ErrCarSv.Ser_Inv_StockNoInLocation_Exist", stockNo = newNo, sourceHasNoSuchGuard = true });
                row.StockNo = newNo;
            }
            if (dto.StockName != null) row.StockName = dto.StockName;
            if (dto.Contact != null) row.Contact = dto.Contact;
            if (dto.Address != null) row.Address = dto.Address;
            // #1074: SerStockUpdate ghi láº¡i Email/TelePhone/Fax/Mobi/Manager/Description + LogLU* â€” Email bá»‹
            // bá» sĂ³t á»Ÿ port cÅ© dĂ¹ DTO Ä‘Ă£ cĂ³ sáºµn field tá»« trÆ°á»›c; DealerCode/Created* KHĂ”NG ghi láº¡i (Ä‘Ăºng nguá»“n).
            if (dto.Email != null) row.Email = dto.Email;
            if (dto.TelePhone != null) row.TelePhone = dto.TelePhone;
            if (dto.Fax != null) row.Fax = dto.Fax;
            if (dto.Mobi != null) row.Mobi = dto.Mobi;
            if (dto.Manager != null) row.Manager = dto.Manager;
            if (dto.Description != null) row.Description = dto.Description;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.StockNo, row.StockName, row.FlagActive, row.CreatedAt, row.UpdatedAt, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy,
                sourceNeitherBranchGuardsDuplicate = "NGUON: SerStockCreate KHONG co #region Check nao (trich TRON danh sach region theo #403: temp / Init / Save data / catch / finally), Raise=0, Check*=0. SerStockUpdate CO goi checkExistStockCode nhung helper do nem khi KHONG tim thay (Ser_Inv_Stock_NotExist) => guard PHAI TON TAI cho nhanh sua, KHONG phai chong trung => khong nhanh nao chan tao hai kho cung StockNo trong mot dai ly",
                threeMasterScreensThreeLevels = "KHONG doc voi thanh nguoc chieu #818: #818 (SerSupplier*) Create CO checkExistSupplierCode (nem khi TIM THAY) con Update loc sai pham vi; #824 (SerInsurance*) CA HAI deu co va nhat quan; day la truong hop THU BA â€” CA HAI deu thieu => ba man master co BA MUC BAO VE khac nhau cho cung mot loai nghiep vu",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/serstocks/{stockNo}", async (string stockNo, AppDbContext db, ITenantContext t) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            // Guard cua NGUON: Ser_Inv_Stock_NotDeleteOnlyOneStock â€” khong cho xoa kho CUOI CUNG.
            var total = await db.SerStocks.CountAsync(x => x.OrgId == t.OrgId);
            if (total <= 1)
            {
                return Results.Conflict(new { error = "KhĂ´ng thá»ƒ xĂ³a kho cuá»‘i cĂ¹ng.", code = "ErrCarSv.Ser_Inv_Stock_NotDeleteOnlyOneStock",
                    message = "khong duoc xoa kho cuoi cung", remaining = total });
            }
            db.SerStocks.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stockNo = no, remaining = total - 1,
                sourceDeleteIsBetterGuardedThanCreate = "NGHICH LY: SerStockDelete co HAI Raise (Ser_Inv_Stock_NotExist va Ser_Inv_Stock_NotDeleteOnlyOneStock â€” khong cho xoa kho CUOI CUNG cua dai ly) trong khi SerStockCreate khong co lop nao => XOA thi hai lop chan, TAO thi khong lop nao, trai han truc giac ve rui ro",
                deleteBelongsToNotDeleteFamily = "Ser_Inv_Stock_NotDeleteOnlyOneStock thuoc nhom 9 ma *NotDelete* da dem o #825 (cac ham Delete lam DUNG)",
                sourceDeletesThreeDatabases = "than xoa: delete from Ser_Inv_Stock ... chay tren BA CSDL (_dbMain, _dbWH, _dbDealer) deu qua ExecQuery â€” lai dung #742 (ExecQuery KHONG read-only)",
                lastFunctionInFileTrapAgain = "SerStockDelete la HAM CUOI FILE (file 2104 dong) => phai dung nhanh du phong E=L+1; bay C0-310 vap lan thu HAI sau #832",
                twoMachinesVerified = "md5 chuan hoa SerStockDelete tren may 150 = abeb16f7 KHOP laptop",
            });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/serstocks/{stockNo}/toggle", async (string stockNo, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var no = (stockNo ?? "").Trim();
            var row = await db.SerStocks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockNo == no);
            if (row is null) return Results.NotFound(new { error = "KhĂ´ng tĂ¬m tháº¥y kho.", code = "ErrCarSv.Ser_Inv_Stock_NotExist", stockNo = no });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StockNo, row.FlagActive, row.UpdatedAt, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // ===== Master loáº¡i phá»¥ tĂ¹ng DV (SerPartType â€” port 1:1 FrmPartTypeCreate/Search, TCMotor DMSCarSv) =====
        // ===== đŸ”´đŸ”´ #963 Â§12 `Ser_Mst_PartType_Get/_Create/_Update/_Delete` (LIVE cáº£ hai mĂ¡y, `BizCarSv.Master.cs:4400`) â€”
        //   ÄĂƒ CĂ“ ENDPOINT NHÆ¯NG THIáº¾U BA Cá»˜T NGUá»’N DĂ™NG THáº¬T =====
        // PhĂ¡t hiá»‡n qua #408 rá»“i #409 (route cĂ³ sáºµn nhÆ°ng khĂ´ng mang tĂªn hĂ m nguá»“n nĂ o, khĂ´ng Ä‘á»§ cá»™t).
        // Nguá»“n báº£ng `Ser_MST_PartType` cĂ³ `TypeCode` (mĂ£ nghiá»‡p vá»¥, KHĂC `TypeName`) + `DealerCode` (pháº¡m vi
        //   trĂ¹ng láº·p) + `CreatedDate`/`CreatedBy` â€” port cÅ© chá»‰ cĂ³ `TypeName`+`FlagActive` â‡’ (a) khĂ´ng cĂ³ mĂ£
        //   nghiá»‡p vá»¥ Ä‘á»ƒ tra chĂ©o mĂ n khĂ¡c dĂ¹ng `TypeCode`; (b) trĂ¹ng TĂN bá»‹ cháº·n TOĂ€N Há»† THá»NG thay vĂ¬ CHá»ˆ trong
        //   CĂ™NG Ä‘áº¡i lĂ½ (nguá»“n: `CheckExistTypePartName`/`CheckExistTypeCode` Ä‘á»u lá»c `DealerCode`).
        // đŸ”´ Báº¤T Äá»I Xá»¨NG GUARD CĂ“ THáº¬T: `_Create` kiá»ƒm Cáº¢ HAI (`CheckExistTypeCode` + `CheckExistTypePartName`);
        //   `_Update` CHá»ˆ kiá»ƒm trĂ¹ng TĂN (loáº¡i trá»« chĂ­nh nĂ³, `CheckExistTypePartNameWhenUpdate`) â€” KHĂ”NG kiá»ƒm láº¡i
        //   `TypeCode` â‡’ sá»­a cĂ³ thá»ƒ Ä‘á»•i `TypeCode` thĂ nh mĂ£ Ä‘Ă£ dĂ¹ng bá»Ÿi dĂ²ng khĂ¡c mĂ  khĂ´ng bá»‹ cháº·n. Giá»¯ Ä‘Ăºng.
        // đŸ”´ `_Delete` lĂ  XOĂ Cá»¨NG theo khoĂ¡ ná»™i bá»™ (PartTypeID), KHĂ”NG cĂ³ guard tham chiáº¿u (khĂ´ng kiá»ƒm phá»¥ tĂ¹ng
        //   nĂ o Ä‘ang dĂ¹ng loáº¡i nĂ y) â€” port giá»¯ Ä‘Ăºng, khĂ´ng tá»± thĂªm rĂ o cháº¯n nguá»“n khĂ´ng cĂ³.
        app.MapGet("/api/serparttypes", async (AppDbContext db, ITenantContext t, string? q, bool? all, string? dealerCode) =>
        {
            var qry = db.SerPartTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode)) qry = qry.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TypeName.Contains(q!) || (x.TypeCode != null && x.TypeCode.Contains(q!)));
            var items = await qry.OrderBy(x => x.TypeName).Take(500)
                .Select(x => new { x.Id, x.TypeCode, x.TypeName, x.DealerCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt }).ToListAsync();   // #1274 #Round156 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/serparttypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var x = await db.SerPartTypes.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.Id == id);
            if (x is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            return Results.Ok(new
            {
                x.Id, x.TypeCode, x.TypeName, x.DealerCode, x.FlagActive,
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.CreatedAt, x.UpdatedAt
            });
        }).RequireAuthorization();


        app.MapPost("/api/serparttypes", async (long? id, SerPartTypeDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var name = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "ChÆ°a nháº­p tĂªn loáº¡i phá»¥ tĂ¹ng." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chá»‰ Ä‘Æ°á»£c lĂ  0 hoáº·c 1." });
            var dealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : dto.DealerCode!.Trim();
            var typeCode = string.IsNullOrWhiteSpace(dto.TypeCode) ? null : dto.TypeCode!.Trim();
            var now = DateTime.Now;
            var who = (partnerUserCode ?? "system").Trim();

            SerPartType? row = id.HasValue
                ? await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id.Value)
                : null;

            if (row is null)
            {
                // _Create: kiá»ƒm Cáº¢ HAI, trong CĂ™NG Ä‘áº¡i lĂ½.
                if (typeCode is not null && await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeCode == typeCode && x.DealerCode == dealerCode))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "MĂ£ loáº¡i phá»¥ tĂ¹ng Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ nĂ y.", typeCode });
                if (await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dealerCode))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "TĂªn loáº¡i phá»¥ tĂ¹ng Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ nĂ y.", name });
                // #1053: strPartnerUserCode tháº­t cá»§a nguá»“n â€” sá»­a háº±ng "api" tá»± cháº¿ thĂ nh tham sá»‘ theo Ä‘Ăºng convention.
                row = new SerPartType
                {
                    OrgId = t.OrgId, TypeCode = typeCode, DealerCode = dealerCode, TypeName = name,
                    FlagActive = dto.FlagActive ?? "1",
                    CreatedDate = dto.CreatedDate ?? now, CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,
                    CreatedAt = now, UpdatedAt = now
                };
                db.SerPartTypes.Add(row);
            }
            else
            {
                // _Update: CHá»ˆ kiá»ƒm trĂ¹ng TĂN (loáº¡i trá»« chĂ­nh nĂ³) â€” KHĂ”NG kiá»ƒm láº¡i TypeCode, Ä‘Ăºng báº¥t Ä‘á»‘i xá»©ng nguá»“n.
                if (await db.SerPartTypes.AnyAsync(x => x.OrgId == t.OrgId && x.TypeName == name && x.DealerCode == dealerCode && x.Id != row.Id))
                    return Results.Conflict(new { error = "ErrCarSv.Ser_Mst_PartType_Exist", message = "TĂªn loáº¡i phá»¥ tĂ¹ng Ä‘Ă£ tá»“n táº¡i á»Ÿ Ä‘áº¡i lĂ½ nĂ y.", name });
                row.TypeCode = typeCode;
                row.DealerCode = dealerCode;
                row.TypeName = name;
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
                row.LogLUDateTime = dto.LogLUDateTime ?? now;
                row.LogLUBy = dto.LogLUBy ?? who;
                row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.TypeCode, row.TypeName, row.DealerCode, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.CreatedAt, row.UpdatedAt, updated = id.HasValue });
        }).RequireAuthorization();


        app.MapPost("/api/serparttypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = (partnerUserCode ?? "system").Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/serparttypes/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.SerPartTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_Mst_PartType_NotFound", id });
            db.SerPartTypes.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id,
                noReferenceGuardNote = "Nguon Ser_Mst_PartType_Delete xoa CUNG khong kiem phu tung nao dang dung loai nay â€” giu dung, khong tu them rao chan." });
        }).RequireAuthorization();


        // ===== đŸ”´ #355 KHĂCH Äá»¦ ÄIá»€U KIá»†N KHáº¢O SĂT J.D. POWER â€” `Ser_Customer_GetByJDPowerTerm` =====
        // (`BizCarSv.Service01.cs:16692`; WS `WSCarSv.asmx.cs` CĂ“ gá»i â‡’ LIVE). MiniHTC trÆ°á»›c nay má»›i port
        //   **master ká»³ kháº£o sĂ¡t** (CRUD), chÆ°a cĂ³ pháº§n **dĂ¹ng** cá»­a sá»• ká»³ Ä‘á»ƒ lá»c lá»‡nh.
        //
        // đŸ”´ Lá»–I TIá»€M áº¨N Cá»¦A NGUá»’N â€” cá»­a sá»• ká»³ láº¥y báº±ng **HAI truy váº¥n `TOP 1` Äá»˜C Láº¬P, Ä‘á»u KHĂ”NG `order by`**:
        //   `AND RO.CheckInDate >= (SELECT TOP 1 JDPStartDate FROM JDP_Mst_JDPowerTerm WHERE FlagActive='1')`
        //   `AND RO.CheckInDate <= (SELECT TOP 1 JPDEndDate   FROM JDP_Mst_JDPowerTerm WHERE FlagActive='1')`
        //   â‡’ Náº¿u cĂ³ **nhiá»u hÆ¡n má»™t** ká»³ Ä‘ang hiá»‡u lá»±c thĂ¬ ngĂ y Äáº¦U vĂ  ngĂ y CUá»I cĂ³ thá»ƒ Ä‘áº¿n tá»« **HAI Báº¢N GHI
        //     KHĂC NHAU** â€” cá»­a sá»• lai, khĂ´ng tÆ°Æ¡ng á»©ng ká»³ nĂ o cáº£. Náº·ng hÆ¡n "láº¥y dĂ²ng báº¥t ká»³" thĂ´ng thÆ°á»ng.
        //   â‡’ Port Ä‘á»c **Má»˜T** báº£n ghi ká»³ (thá»© tá»± xĂ¡c Ä‘á»‹nh) cho cáº£ hai Ä‘áº§u, vĂ  **bĂ¡o cá»** khi >1 ká»³ Ä‘ang hiá»‡u lá»±c.
        // â ï¸ ChĂ­nh táº£ nguá»“n: `JDPStartDate` nhÆ°ng `J**PD**EndDate` (Ä‘áº£o PD/DP) â€” giá»¯ nguyĂªn khi Ä‘á»‘i chiáº¿u.
        //
        // Bá»™ lá»c cá»§a nguá»“n:
        //   `RO.Status NOT IN ('CRE','PRT','HPA','NORE','REJ')` â€” **danh sĂ¡ch ÄEN**, mĂ£ láº¡ váº«n Ä‘Æ°á»£c tĂ­nh
        //   `cus.IsActive = '1'` Â· `CheckInDate` trong cá»­a sá»• ká»³
        //   `ltrim(rtrim(car.TradeMarkCode)) IN ('Hyundai','HYUNDAI')` â€” nguá»“n liá»‡t kĂª **hai biáº¿n thá»ƒ hoa/thÆ°á»ng**
        //     vĂ¬ Ä‘á»‘i chiáº¿u chuá»—i cĂ³ phĂ¢n biá»‡t; port dĂ¹ng so sĂ¡nh khĂ´ng phĂ¢n biá»‡t hoa thÆ°á»ng, káº¿t quáº£ bao trĂ¹m.
        // â ï¸ Nguá»“n tráº£ `TOP 1` (cÅ©ng khĂ´ng `order by`) â‡’ "má»™t khĂ¡ch báº¥t ká»³ Ä‘á»§ Ä‘iá»u kiá»‡n". Port giá»¯ 1 báº£n ghi
        //   nhÆ°ng sáº¯p xáº¿p xĂ¡c Ä‘á»‹nh Ä‘á»ƒ gá»i hai láº§n ra cĂ¹ng káº¿t quáº£.
        app.MapGet("/api/jdpowerterms/eligible", async (AppDbContext db, ITenantContext t,
            string? cusCode, string? dealerCode, string? roNo) =>
        {
            var terms = await db.JDPowerTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.Id).AsNoTracking().ToListAsync();
            if (terms.Count == 0)
                return Results.BadRequest(new { error = "ChÆ°a khai ká»³ kháº£o sĂ¡t J.D. Power nĂ o Ä‘ang hiá»‡u lá»±c." });

            var term = terms[0];
            if (term.StartDate is null || term.EndDate is null)
                return Results.BadRequest(new { error = "Ká»³ kháº£o sĂ¡t thiáº¿u ngĂ y báº¯t Ä‘áº§u hoáº·c ngĂ y káº¿t thĂºc.", term.JDPTermCode });

            // Danh sĂ¡ch ÄEN Ä‘Ăºng nguá»“n â€” dĂ¹ng mĂ£ cá»§a nguá»“n rá»“i Ä‘á»•i sang nhĂ£n MiniHTC.
            var blocked = new[] { "Created", "PrintedQuote", "HasPart", "NotResponding", "Rejected" };

            var qy = from r in db.RepairOrders
                     join c in db.ServiceCustomers on r.CusName equals c.CusName
                     where r.OrgId == t.OrgId && c.OrgId == t.OrgId
                        && !blocked.Contains(r.Status)
                        && c.FlagActive == "1"
                        && r.CheckInDate != null
                        && r.CheckInDate >= term.StartDate && r.CheckInDate <= term.EndDate
                     select new { r.RONo, r.Status, r.CheckInDate, c.CusCode, c.CusName, c.DealerCode, r.Vin };

            if (!string.IsNullOrWhiteSpace(cusCode)) qy = qy.Where(x => x.CusCode == cusCode!.Trim());
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(roNo)) qy = qy.Where(x => x.RONo == roNo!.Trim().ToUpperInvariant());

            // Nguá»“n lá»c hĂ£ng xe trĂªn `Ser_Car.TradeMarkCode`; MiniHTC ná»‘i xe qua sá»‘ khung cá»§a lá»‡nh.
            var rows = await qy.OrderBy(x => x.RONo).Take(50).AsNoTracking().ToListAsync();
            var vins = rows.Select(x => x.Vin).ToList();
            var hyundaiVins = (await db.ServiceCars
                    .Where(c => c.OrgId == t.OrgId && c.FrameNo != null && vins.Contains(c.FrameNo))
                    .Select(c => new { c.FrameNo, c.TradeMark }).ToListAsync())
                .Where(c => string.Equals((c.TradeMark ?? "").Trim(), "Hyundai", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.FrameNo).ToHashSet();
            var hit = rows.FirstOrDefault(x => x.Vin != null && hyundaiVins.Contains(x.Vin));

            return Results.Ok(new
            {
                term = new { term.JDPTermCode, term.JDPTermName, term.StartDate, term.EndDate },
                eligible = hit,
                found = hit is not null,
                // đŸ”´ Nguá»“n láº¥y ngĂ y Ä‘áº§u/cuá»‘i báº±ng HAI `TOP 1` Ä‘á»™c láº­p â‡’ nhiá»u ká»³ hiá»‡u lá»±c thĂ¬ cá»­a sá»• cĂ³ thá»ƒ LAI.
                activeTermCount = terms.Count,
                mixedWindowRisk = terms.Count > 1,
                mixedWindowNote = terms.Count > 1
                    ? "CĂ³ " + terms.Count + " ká»³ Ä‘ang hiá»‡u lá»±c. Nguá»“n láº¥y JDPStartDate vĂ  JPDEndDate báº±ng hai TOP 1 "
                      + "Äá»˜C Láº¬P khĂ´ng order by â‡’ cá»­a sá»• cá»§a nguá»“n cĂ³ thá»ƒ ghĂ©p tá»« hai ká»³ khĂ¡c nhau. Web dĂ¹ng Má»˜T ká»³."
                    : null,
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #757 `OSVeloca_Ser_Inv_StockIn_GetByStockInID_New20240606` â€” Cá»”NG Äá»’NG Bá»˜ PHIáº¾U NHáº¬P SANG VELOCA =====
        // `BizCarSv.Inventory.StockIn.cs:9167-9628` md5 `2673a035` (442 dĂ²ng active). Má»™t cĂ¢u SQL dĂ i cháº¡y trĂªn
        // **`_dbDealer`** (`_dbMain` = 0 láº§n), tráº£ vá» **nÄƒm** báº£ng: `Mst_Inventory` Â· `Mst_Product` Â· `Mst_Customer` Â·
        // `InvF_InventoryIn` Â· `InvF_InventoryInDtl` â€” tĂªn báº£ng lĂ  **tá»« vá»±ng cá»§a Veloca**, khĂ´ng pháº£i cá»§a DMSCarSv.
        //
        // đŸ”´đŸ”´ **Bá»˜ Lá»ŒC CHá»NG Äá»’NG Bá»˜ HAI Láº¦N Náº°M NGAY á» Báº¢NG Táº M Äáº¦U TIĂN**
        //     `and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = '0')`
        //     `-- 20240511. HuongTTT: Chá»‰ cho get thĂ´ng tin nhá»¯ng PN chÆ°a Ä‘á»“ng bá»™ (trÆ°á»›c phá»¥c vá»¥ test nĂªn má»Ÿ cho 1 PN
        //      Ä‘Æ°á»£c Ä‘á»“ng bá»™ nhiá»u láº§n)` â† nguyĂªn vÄƒn
        //   â‡’ Gá»i láº¡i cho má»™t phiáº¿u **Ä‘Ă£ Ä‘á»“ng bá»™** thĂ¬ tráº£ vá» **nÄƒm báº£ng Rá»–NG**, **khĂ´ng** bĂ¡o lá»—i.
        //   â‡’ Ngá»¯ nghÄ©a áº©n mĂ  bĂªn gá»i buá»™c pháº£i biáº¿t: **rá»—ng = "Ä‘Ă£ Ä‘á»“ng bá»™ rá»“i"**, khĂ´ng pháº£i "khĂ´ng tĂ¬m tháº¥y phiáº¿u".
        //   Hai tĂ¬nh huá»‘ng hoĂ n toĂ n khĂ¡c nhau cho ra **cĂ¹ng má»™t pháº£n há»“i** â€” Ä‘Ăºng há» #710/#743 (im láº·ng), nhÆ°ng á»Ÿ Ä‘Ă¢y
        //   lĂ  **cá»‘ Ă½** vĂ  cĂ³ ghi chĂº ngĂ y thĂ¡ng, nĂªn pháº£i port kĂ¨m lá»i giáº£i thĂ­ch chá»© khĂ´ng pháº£i "sá»­a cho Ä‘Ăºng".
        //
        // đŸ•“đŸ•“ **HAI PHIĂN Báº¢N Cá»¦A CĂ™NG `Table1` Náº°M Cáº NH NHAU, Má»˜T Bá» COMMENT â€” VĂ€ HAI GHI CHĂ CHá»ˆ NGÆ¯á»¢C NHAU**
        //   Khá»‘i A (bá»‹ comment, `----- Return Mst_Inventory: (Table1)`):
        //     `-- 20240401. HuongTTT: Code nĂ y lĂ  **Ä‘Ăºng** nhÆ°ng Ä‘á»ƒ bá»Ÿi vĂ¬ hiá»‡n pháº§n táº¡o PN Ä‘ang Ä‘á»ƒ mĂ£ kho lĂ  null nĂªn
        //      rem pháº§n nĂ y láº¡i. **Bao giá» PN truyá»n vĂ o mĂ£ kho thĂ¬ dĂ¹ng Ä‘oáº¡n nĂ y.**`
        //   Khá»‘i B (**Ä‘ang cháº¡y**, `--- Return Mst_Inventory: (Table1)`):
        //     `-- 20240401. HuongTTT: Code nĂ y xá»­ lĂ½ cho trÆ°á»ng há»£p PN **khĂ´ng** truyá»n vĂ o MĂ£ kho -> **Sau khi NC cho
        //      PN truyá»n vĂ o mĂ£ kho thĂ¬ rem Ä‘oáº¡n nĂ y láº¡i.**`
        //   â‡’ ÄĂ¢y lĂ  **ná»£ Ä‘Ă³ng bÄƒng cĂ³ Ä‘iá»u kiá»‡n kĂ­ch hoáº¡t viáº¿t sáºµn**: khi há»‡ cho phĂ©p phiáº¿u nháº­p mang mĂ£ kho, pháº£i
        //     **hoĂ¡n Ä‘á»•i hai khá»‘i**. KhĂ´ng lĂ m â‡’ `Mst_Inventory` tiáº¿p tá»¥c dá»±ng theo lá»‘i táº¡m.
        //   âªâª **KIá»‚M TRA Ă‚M TĂNH â€” TĂ”I SUĂT BĂO "Lá»†CH NHĂƒN NÄ‚M Báº¢NG"**: tháº¥y khá»‘i `Table1` bá»‹ comment trong khi
        //     `dsGetData.Tables[nIdxTable++].TableName = "Mst_Inventory"` váº«n gĂ¡n Ä‘á»§ **nÄƒm** tĂªn, pháº£n xáº¡ Ä‘áº§u tiĂªn lĂ 
        //     "SQL tráº£ 4 báº£ng mĂ  gĂ¡n 5 tĂªn â‡’ lá»‡ch háº¿t nhĂ£n hoáº·c `IndexOutOfRange`". Grep `^-+ *Return` trong trá»n hĂ m
        //     cho tháº¥y cĂ³ **HAI** khá»‘i `Return Mst_Inventory: (Table1)` â€” khá»‘i thá»© hai **Ä‘ang cháº¡y** â‡’ váº«n Ä‘á»§ nÄƒm báº£ng.
        //     ÄĂºng luáº­t #719 láº§n thá»© tÆ°: **grep tĂ¬m báº£n Ä‘ang cháº¡y TRÆ¯á»C khi bĂ¡o lá»— há»•ng**.
        // âª Guard: `CMyException.Raise` = 0 vĂ  `this.Check*` = 0 (luáº­t #747) â‡’ khĂ´ng guard â€” nhÆ°ng há»£p lĂ½ cho má»™t hĂ m Ä‘á»c
        //   mĂ  Ä‘iá»u kiá»‡n lá»c Ä‘Ă£ náº±m trong SQL.
        // đŸ“Œ Mini: `GET /api/osveloca/stockin/{stockInId}` giá»¯ **Ä‘Ăºng** bá»™ lá»c `FlagSyncVeloca` vĂ  phĂ¢n biá»‡t rĂµ ba tráº¡ng thĂ¡i
        //   (khĂ´ng tá»“n táº¡i Â· Ä‘Ă£ Ä‘á»“ng bá»™ Â· tráº£ dá»¯ liá»‡u) â€” **khĂ¡c nguá»“n CĂ“ CHá»¦ Ă** á»Ÿ chá»— tĂ¡ch "Ä‘Ă£ Ä‘á»“ng bá»™" khá»i "rá»—ng".
        // ===== đŸ”´đŸ”´đŸ”´ #759 `OSVeloca_Ser_Inv_StockOut_GetByStockOutID_New20240606` â€” SONG SINH Cá»¦A #757, Náº¶NG HÆ N =====
        // `BizCarSv.Inventory.StockOut.cs:19346-20057` md5 `a2a55d60` (**682 dĂ²ng active**, gáº¥p rÆ°á»¡i báº£n nháº­p).
        // BÆ¯á»C 3B: md5 file = `8e73ba77â€¦` â€” **giá»‘ng há»‡t mĂ¡y 150**. Cháº¡y trĂªn `_dbDealer`, tráº£ **SĂU** báº£ng
        // (`Mst_Inventory`/`Mst_Product`/`Mst_Customer`/`InvF_InventoryOut`/**`InvF_InventoryOutCover`**/`InvF_InventoryOutDtl`).
        // Hai Ä‘áº·c Ä‘iá»ƒm Ä‘Ă£ ghi á»Ÿ #757 láº·p láº¡i **y há»‡t**: guard `FlagSyncVeloca` (ghi chĂº `20240511. HuongTTT`, Ä‘á»•i "PN"â†’"PX")
        // vĂ  **hai phiĂªn báº£n `Return Mst_Inventory`** (má»™t comment, má»™t cháº¡y, hai ghi chĂº chá»‰ ngÆ°á»£c nhau).
        //
        // đŸ”´ **HAI HĂ€M SINH ÄĂ”I ÄĂNH Sá» Báº¢NG Lá»†CH NHAU Má»˜T ÄÆ N Vá»**: báº£n nháº­p (#757) chĂº thĂ­ch `(Table1)`â€¦`(Table5)`,
        //   báº£n xuáº¥t chĂº thĂ­ch `(**Table0**)`â€¦`(Table5)`. CĂ¹ng má»™t tĂ¡c giáº£, cĂ¹ng má»™t khuĂ´n, hai há»‡ Ä‘Ă¡nh sá»‘ â‡’ ai Ä‘á»‘i chiáº¿u
        //   tĂ i liá»‡u tĂ­ch há»£p giá»¯a hai chiá»u nháº­p/xuáº¥t sáº½ lá»‡ch Ä‘Ăºng má»™t báº£ng.
        //
        // đŸ”´đŸ”´đŸ”´ **BA `select top 1` KHĂ”NG `ORDER BY`, Äá»˜C Láº¬P NHAU, Láº¤Y BA Cá»˜T Tá»ª Báº¢NG CHÆ¯A Gá»˜P**
        //   Báº£ng `InvF_InventoryOutCover` Ä‘Æ°á»£c dá»±ng hai bÆ°á»›c:
        //     `#tbl_..._Cover_**Filter**`  â€” **má»™t dĂ²ng cho má»—i dĂ²ng chi tiáº¿t phiáº¿u xuáº¥t** (`Ser_Inv_StockOutDetail`),
        //        nĂªn **má»™t mĂ£ phá»¥ tĂ¹ng cĂ³ thá»ƒ cĂ³ NHIá»€U dĂ²ng** (khĂ¡c vá»‹ trĂ­ kho, khĂ¡c `StockOutDetailIndex`, vĂ  giĂ¡ cĂ³ thá»ƒ
        //        khĂ¡c nhau vĂ¬ `case when sisodro.PartID is not null then Factor*Price else sisod.Price end`).
        //     `#tbl_..._Cover_**GrpBy**` â€” `group by (IF_InvOutNo, ProductCodeRoot)` vá»›i `Sum(Qty)`, `Sum(ValOutAfterDesc)`, `Sum(ValVAT)`.
        //   Äáº¿n cĂ¢u tráº£ vá», nguá»“n láº¥y `Qty`/`ValOutAfterDesc`/`ValVAT` tá»« **GrpBy** (Ä‘Ă£ tá»•ng), nhÆ°ng láº¥y
        //     `VAT` Â· `UPOut` Â· `UnitCode` báº±ng **ba subquery `select top 1 â€¦ from #tbl_..._Cover_Filter`** â€” **báº£ng CHÆ¯A gá»™p**,
        //     cáº£ ba Ä‘á»u **khĂ´ng `ORDER BY`** vĂ  **Ä‘á»™c láº­p vá»›i nhau**.
        //   â‡’ Há»‡ quáº£ khĂ´ng pháº£i "thá»© tá»± khĂ´ng xĂ¡c Ä‘á»‹nh" mĂ  lĂ  **phĂ¡ vá»¡ tĂ­nh nháº¥t quĂ¡n cá»§a má»™t hĂ ng**:
        //     Â· `UPOut` lĂ  Ä‘Æ¡n giĂ¡ cá»§a **má»™t dĂ²ng báº¥t ká»³**, cĂ²n `ValOutAfterDesc` lĂ  **tá»•ng cá»§a cáº£ nhĂ³m**
        //       â‡’ Ä‘á»‘i tĂ¡c **khĂ´ng thá»ƒ kiá»ƒm `Qty Ă— UPOut â‰ˆ ValOutAfterDesc`** khi má»™t mĂ£ cĂ³ nhiá»u dĂ²ng khĂ¡c giĂ¡;
        //     Â· `VAT` cÅ©ng láº¥y má»™t dĂ²ng báº¥t ká»³, trong khi `ValVAT` lĂ  tá»•ng â‡’ hai dĂ²ng khĂ¡c thuáº¿ suáº¥t lĂ  sá»‘ khĂ´ng khá»›p;
        //     Â· ba subquery cháº¡y Ä‘á»™c láº­p â‡’ vá» lĂ½ thuyáº¿t cĂ³ thá»ƒ láº¥y tá»« **ba dĂ²ng khĂ¡c nhau** cá»§a cĂ¹ng nhĂ³m.
        //   đŸ“Œ ÄĂ¢y lĂ  biáº¿n thá»ƒ nguy hiá»ƒm nháº¥t cá»§a #415 gáº·p tá»›i giá»: `top 1` khĂ´ng pháº£i Ä‘á»ƒ "láº¥y dĂ²ng má»›i nháº¥t" mĂ  Ä‘á»ƒ
        //     **nhĂ©t má»™t giĂ¡ trá»‹ chi tiáº¿t vĂ o má»™t hĂ ng Ä‘Ă£ tá»•ng há»£p**. Chá»‰ vĂ´ háº¡i khi má»i dĂ²ng trong nhĂ³m trĂ¹ng giĂ¡/thuáº¿/Ä‘Æ¡n vá»‹.
        // đŸ”´ **HAI Cá»˜T ÄĂ“NG Cá»¨NG 0**: `, 0 UPOutDesc` vĂ  `, 0 UPInv` â‡’ Ä‘á»‘i tĂ¡c Veloca luĂ´n nháº­n **Ä‘Æ¡n giĂ¡ sau giáº£m = 0**
        //   vĂ  **Ä‘Æ¡n giĂ¡ tá»“n = 0**. KhĂ´ng cĂ³ nhĂ¡nh nĂ o gĂ¡n giĂ¡ trá»‹ tháº­t á»Ÿ nÆ¡i khĂ¡c.
        // â ï¸ `sisod.Quantity * sisod.Price * sisod.**VAT/100**` â€” náº¿u `VAT` lĂ  sá»‘ nguyĂªn thĂ¬ Ä‘Ă¢y lĂ  **chia nguyĂªn** (#408).
        //   Ná»£ "VAT int-or-decimal" Ä‘Ă£ má»Ÿ tá»« #705/#708 â‡’ **khĂ´ng má»Ÿ ná»£ má»›i**, chá»‰ ghi thĂªm má»™t Ä‘iá»ƒm phĂ¡t sinh.
        // đŸ“Œ Mini: `GET /api/osveloca/stockout/{stockOutId}` â€” tĂ¡ch rĂµ ba tráº¡ng thĂ¡i nhÆ° #757, vĂ  **tĂ­nh `UPOut`/`VAT` tá»«
        //   chĂ­nh nhĂ³m Ä‘Ă£ gá»™p** thay vĂ¬ bá»‘c má»™t dĂ²ng báº¥t ká»³ (khĂ¡c nguá»“n CĂ“ CHá»¦ Ă, nĂªu á»Ÿ cá»).
        app.MapGet("/api/osveloca/stockout/{stockOutId}", async (string stockOutId, AppDbContext db, ITenantContext t) =>
        {
            var id = stockOutId.Trim();
            var head = await db.PartStockOuts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockOutNo == id);
            if (head is null) return Results.NotFound(new { stockOutId = id, note = "Nguá»“n KHĂ”NG phĂ¢n biá»‡t ca nĂ y vá»›i ca Ä‘Ă£ Ä‘á»“ng bá»™ â€” cáº£ hai Ä‘á»u tráº£ rá»—ng." });
            var notSynced = string.IsNullOrEmpty(head.FlagSyncVeloca) || head.FlagSyncVeloca == "0";
            if (!notSynced)
                return Results.Ok(new { stockOutId = id, alreadySynced = true, tables = (object?)null,
                    sourceReturnsEmptyTablesHere = "nguon tra SAU bang RONG va KHONG bao loi" });
            var lines = await db.PartStockOutLines.Where(x => x.OrgId == t.OrgId && x.StockOutId == head.Id).AsNoTracking().ToListAsync();
            // Nguá»“n: Filter = 1 dĂ²ng/chi tiáº¿t; GrpBy = gá»™p theo (phiáº¿u, mĂ£ PT). Mini gá»™p tÆ°Æ¡ng Ä‘Æ°Æ¡ng.
            var cover = lines.GroupBy(l => l.PartCode).Select(g =>
            {
                var qty = g.Sum(x => x.Quantity);
                var valAfterDesc = g.Sum(x => x.Quantity * ((x.RoPrice ?? 0m) > 0m ? (x.RoFactor ?? 1m) * (x.RoPrice ?? 0m) : (x.Price ?? 0m)));
                var valVat = g.Sum(x => x.Quantity * ((x.RoPrice ?? 0m) > 0m ? (x.RoFactor ?? 1m) * (x.RoPrice ?? 0m) : (x.Price ?? 0m)) * (x.VAT) / 100m);
                var distinctVat = g.Select(x => x.VAT).Distinct().Count();
                var distinctUnit = g.Select(x => x.UnitCode ?? "").Distinct().Count();
                return new
                {
                    productCodeRoot = g.Key, qty, valOutAfterDesc = valAfterDesc, valVAT = valVat,
                    valOutAfterVAT = valAfterDesc + valVat,
                    // KHĂC NGUá»’N CĂ“ CHá»¦ Ă: Ä‘Æ¡n giĂ¡ suy ra Tá»ª NHĂ“M ÄĂƒ Gá»˜P, khĂ´ng bá»‘c má»™t dĂ²ng báº¥t ká»³ báº±ng top 1.
                    upOut = qty == 0m ? 0m : valAfterDesc / qty,
                    vat = distinctVat == 1 ? g.First().VAT : (decimal?)null,
                    unitCode = distinctUnit == 1 ? g.First().UnitCode : null,
                    rowsInGroup = g.Count(), vatIsAmbiguous = distinctVat > 1, unitIsAmbiguous = distinctUnit > 1,
                    upOutDesc = 0m, upInv = 0m,   // nguá»“n Ä‘Ă³ng cá»©ng 0
                };
            }).ToList();
            return Results.Ok(new
            {
                stockOutId = id, alreadySynced = false,
                InvF_InventoryOut = new { head.StockOutNo, head.StockOutDate, head.WarehouseCode, head.DealerCode, head.CusID, head.Status },
                InvF_InventoryOutCover = cover,
                InvF_InventoryOutDtl = lines,
                sourceUsesThreeIndependentTop1 = "nguon lay VAT/UPOut/UnitCode bang BA subquery select top 1 khong ORDER BY tren bang CHUA GOP, trong khi Qty/ValOutAfterDesc/ValVAT lay tu bang DA GOP => Qty x UPOut co the KHONG bang ValOutAfterDesc",
                sourceHardcodesTwoZeroColumns = "0 UPOutDesc va 0 UPInv dong cung trong SQL",
                sourceTableNumberingOffByOne = "ban xuat chu thich (Table0)..(Table5) con ban nhap #757 chu thich (Table1)..(Table5) => lech mot bang khi doi chieu tai lieu hai chieu",
                miniDerivesUnitPriceFromGroup = "Mini tinh upOut = valOutAfterDesc / qty va bao vatIsAmbiguous/unitIsAmbiguous khi nhom co nhieu gia tri khac nhau",
                vatIntDivisionDebt = "nguon: Quantity * Price * VAT/100 â€” neu VAT la int thi la CHIA NGUYEN; no da mo tu #705/#708",
            });
        }).RequireAuthorization();

        app.MapGet("/api/osveloca/stockin/{stockInId}", async (string stockInId, AppDbContext db, ITenantContext t) =>
        {
            var id = stockInId.Trim();
            var head = await db.PartStockIns.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StockInID == id);
            if (head is null) return Results.NotFound(new { stockInId = id, note = "Nguá»“n KHĂ”NG phĂ¢n biá»‡t Ä‘Æ°á»£c ca nĂ y vá»›i ca Ä‘Ă£ Ä‘á»“ng bá»™ â€” cáº£ hai Ä‘á»u tráº£ rá»—ng." });
            // Nguá»“n: and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = '0')
            var notSynced = string.IsNullOrEmpty(head.FlagSyncVeloca) || head.FlagSyncVeloca == "0";
            if (!notSynced)
                return Results.Ok(new
                {
                    stockInId = id, alreadySynced = true, tables = (object?)null,
                    sourceReturnsEmptyTablesHere = "nguon tra NAM bang RONG va KHONG bao loi => ben goi phai tu hieu rong = da dong bo",
                });
            var lines = await db.PartStockInLines.Where(x => x.OrgId == t.OrgId && x.StockInId == head.Id).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                stockInId = id, alreadySynced = false,
                InvF_InventoryIn = new { head.StockInNo, head.StockInDate, head.WarehouseCode, head.DealerCode, head.SupplierID, head.Status },
                InvF_InventoryInDtl = lines,
                sourceReadsOnDealerDbOnly = "nguon chay tren _dbDealer, _dbMain = 0 lan",
                sourceReturnsFiveVelocaTables = "Mst_Inventory / Mst_Product / Mst_Customer / InvF_InventoryIn / InvF_InventoryInDtl â€” tu vung cua Veloca, khong phai cua DMSCarSv",
                sourceHasTwoTable1Variants = "hai khoi Return Mst_Inventory (Table1): khoi bi comment la ban DUNG cho PN co ma kho, khoi dang chay la ban tam cho PN khong co ma kho; khi NC xong phai HOAN DOI hai khoi",
                sourceSyncGuardInFirstTempTable = "and (t.FlagSyncVeloca is null or t.FlagSyncVeloca = 0) â€” chong dong bo hai lan, ghi chu 20240511 HuongTTT",
            });
        }).RequireAuthorization();

        // ===== đŸ”´ #356 Lá»CH CĂ”NG ÄOáº N Cá»¦A Lá»†NH Gá»¬I SANG VELOCA â€” `OSVeloca_Ser_RO_GetByROID` =====
        // (`BizCarSv.ZTemp.cs:15373`). Há»‡ **Veloca CHá»ˆ cĂ³ trĂªn mĂ¡y 150** (Ä‘Ăºng cáº£nh bĂ¡o 3B).
        // ToĂ n bá»™ dá»¯ liá»‡u **DáºªN XUáº¤T**, khĂ´ng cĂ³ báº£ng lÆ°u riĂªng: loáº¡i cĂ´ng viá»‡c láº¥y tá»« dĂ²ng dá»‹ch vá»¥ cá»§a lá»‡nh,
        //   lá»‹ch cĂ´ng Ä‘oáº¡n láº¥y tá»« **phĂ¢n cĂ´ng cĂ´ng viá»‡c** (`Ser_AssignmentWork`).
        //
        // đŸ”´ Gá»˜P 6 LOáº I THĂ€NH 3 khi bĂ¡o sang Veloca (`case` trĂªn `srsi.ROType`):
        //   `BDD â†’ SCC` Â· `PDI â†’ SCC` Â· `SPK â†’ SCC` Â· `SCC â†’ SCC` Â· `SCD â†’ SCD` Â· `SCS â†’ SCS`
        //   â‡’ Veloca chá»‰ biáº¿t **BA** nhĂ³m; bá»‘n loáº¡i cĂ´ng viá»‡c khĂ¡c nhau bĂªn trong Ä‘á»u hiá»‡n ra lĂ  **SCC**.
        //     Äá»«ng dĂ¹ng sá»‘ liá»‡u Veloca Ä‘á»ƒ Ä‘á»‘i chiáº¿u KPI theo loáº¡i (#335 Ä‘áº¿m Ä‘á»§ 6 loáº¡i) â€” hai bĂªn khĂ¡c háº¡t.
        // â ï¸ `case` **KHĂ”NG cĂ³ `else`** â‡’ mĂ£ `ROType` láº¡ cho ra `GroupRepairType = NULL`, khĂ´ng pháº£i bá» dĂ²ng.
        //
        // â ï¸ Má»C THá»œI GIAN Ä‘á»•i sang UTC báº±ng `DateAdd(hh, -7, â€¦)` rá»“i `CONVERT(varchar, â€¦, 20)`
        //   â‡’ **trá»« cá»©ng 7 giá»** (VN = UTC+7) vĂ  Ä‘á»‹nh dáº¡ng `yyyy-MM-dd HH:mm:ss`. KhĂ´ng dĂ¹ng mĂºi giá» há»‡ thá»‘ng:
        //     mĂ¡y cháº¡y á»Ÿ mĂºi khĂ¡c váº«n pháº£i ra Ä‘Ăºng con sá»‘ nĂ y.
        //
        // đŸ”´ `top 1` KHĂ”NG `order by` á»Ÿ nhĂ¡nh "thay tháº¿": dĂ²ng cĂ´ng Ä‘oáº¡n cĂ³ `GroupRepairType` **khĂ´ng náº±m trong**
        //   báº£ng loáº¡i cĂ´ng viá»‡c cá»§a lá»‡nh sáº½ Ä‘Æ°á»£c thay báº±ng **má»™t loáº¡i Báº¤T Ká»²** trong táº­p cĂ²n láº¡i cá»§a cĂ¹ng lá»‡nh
        //   (`select top 1 g.GroupRepairType â€¦ where g.RONoSys = t.RONoSys`).
        //   â‡’ Port chá»n **xĂ¡c Ä‘á»‹nh** (thá»© tá»± báº£ng chá»¯ cĂ¡i) + tráº£ cá» `replacedType` Ä‘á»ƒ chá»— nĂ o lá»‡ch cĂ²n truy Ä‘Æ°á»£c.
        // ===== đŸ”´ #357 TIá»€N THEO NGUá»’N CHI TRáº¢ + CĂ”NG Ná»¢ cá»§a lá»‡nh (lĂ¡t thá»© hai cá»§a `OSVeloca_Ser_RO_GetByROID`) =====
        // Nguá»“n tĂ¡ch tiá»n tá»«ng dĂ²ng theo `ExpenseType` rá»“i cá»™ng láº¡i:
        //   `ROREPAIR`                      â†’ `RepairAmountAfterVAT`        = `FactorĂ—PriceĂ—QtyĂ—(1+VAT%)`
        //   `ROINSURANCE` + `InsurancePrice > 0` â†’ `PartialRepairAmountAfterVAT`   = **`InsurancePrice`**
        //                                     vĂ  `PartialInsuranceAmountAfterVAT` = **toĂ n dĂ²ng âˆ’ InsurancePrice**
        //   `ROINSURANCE` + `InsurancePrice` rá»—ng/0 â†’ `FullInsuranceAmountAfterVAT` = toĂ n dĂ²ng
        //   `ROWARRANTY` â†’ `WarrantyAmountAfterVAT` Â· `LOCAL` â†’ `LocalAmountAfterVAT`
        // Tá»•ng: `RepairAmountAfterVAT = Î£(Repair + PartialRepair)` Â· `InsuranceAmountAfterVAT = Î£(PartialIns + FullIns)`
        //
        // ===== đŸ”´ #435 ÄĂNH CHĂNH + CHá»T #357: mĂ¢u thuáº«n KHĂ”NG náº±m giá»¯a hai bĂ¡o cĂ¡o, mĂ  giá»¯a **HAI HĂ€M SINH ÄĂ”I**
        //        trong CĂ™NG má»™t file, cĂ¡ch nhau `700 dĂ²ng =====
        // Äá»c láº¡i **bĂ­ danh cá»™t** (khĂ´ng Ä‘á»c riĂªng biá»ƒu thá»©c) á»Ÿ `BizCarSv.ZTemp.cs`:
        //   Â· `OSVeloca_Ser_RO_Get` (`:15002`), quanh `:15199`:
        //       `PartialRepairAmountAfterVAT`    = **InsurancePrice**
        //       `PartialInsuranceAmountAfterVAT` = **toĂ n dĂ²ng âˆ’ InsurancePrice**
        //   Â· `OSVeloca_Ser_RO_GetByROID` (`:15373`), quanh `:15938`:
        //       `PartialRepairAmountAfterVAT`    = **toĂ n dĂ²ng âˆ’ InsurancePrice**
        //       `PartialInsuranceAmountAfterVAT` = **InsurancePrice**
        //   â‡’ **CĂ¹ng má»™t Ä‘iá»u kiá»‡n, cĂ¹ng má»™t cá»™t, hai bĂ­ danh HOĂN Äá»”I cho nhau.** Vá»›i má»™t dĂ²ng cĂ³
        //     `InsurancePrice = X` vĂ  tá»•ng dĂ²ng `Y`: hĂ m nĂ y nĂ³i báº£o hiá»ƒm chá»‹u `X`, hĂ m kia nĂ³i báº£o hiá»ƒm chá»‹u `Y âˆ’ X`.
        //     Hai hĂ m **khĂ´ng thá»ƒ cĂ¹ng Ä‘Ăºng**.
        //
        // đŸ”´ **ÄĂNH CHĂNH ghi chĂº #357 cá»§a chĂ­nh tĂ´i**: nĂ³ mĂ´ táº£ `InsurancePrice` náº±m á»Ÿ phĂ­a **Sá»¬A CHá»®A** â€”
        //   Ä‘iá»u Ä‘Ă³ Ä‘Ăºng vá»›i `OSVeloca_Ser_RO_Get`, nhÆ°ng **hĂ m Ä‘ang port á»Ÿ Ä‘Ă¢y lĂ  `_GetByROID`**, vĂ  á»Ÿ hĂ m Ä‘Ă³
        //   `InsurancePrice` náº±m á»Ÿ phĂ­a **Báº¢O HIá»‚M**. TĂ´i Ä‘Ă£ gĂ¡n nháº§m quy Æ°á»›c cá»§a hĂ m nĂ y cho hĂ m kia.
        //
        // đŸ“Œ **BA Báº°NG CHá»¨NG Äá»˜C Láº¬P Ä‘á»u nĂ³i `InsurancePrice` = pháº§n Báº¢O HIá»‚M chá»‹u**:
        //   â‘  `OSVeloca_Ser_RO_GetByROID` Ä‘áº·t nĂ³ vĂ o `PartialInsuranceAmountAfterVAT`;
        //   â‘¡ `ProcessGetInsuranceDebit` (`BizCarSv.Service01.cs:11856` â€” hĂ m GHI CĂ”NG Ná»¢ hĂ£ng báº£o hiá»ƒm):
        //      `when rsi.InsurancePrice > 0 then InsurancePrice` â€¦ cá»™ng vĂ o `InsuranceAmount`;
        //   â‘¢ **NhĂ£n trĂªn giao diá»‡n**: `CAPTION_INSURANCE = "GiĂ¡ báº£o hiá»ƒm"` (`FrmQuotationApp.cs:68`,
        //      `FrmInvoice.cs:75`) â€” cá»™t ngÆ°á»i dĂ¹ng nháº­p chĂ­nh lĂ  *giĂ¡ báº£o hiá»ƒm duyá»‡t cho dĂ²ng Ä‘Ă³*.
        //   â‡’ `OSVeloca_Ser_RO_Get` lĂ  **báº£n Láºº LOI**, nhiá»u kháº£ nÄƒng lĂ  bĂªn sai. NhÆ°ng nĂ³ váº«n Ä‘ang cháº¡y,
        //     nĂªn **KHĂ”NG tá»± sá»­a**: giá»¯ Ä‘Ăºng cĂ´ng thá»©c cá»§a Tá»ªNG hĂ m, vĂ  cá» dÆ°á»›i Ä‘Ă¢y nay chá»‰ **Ä‘Ă­ch danh hĂ m lá»‡ch**
        //     thay vĂ¬ nĂ³i chung chung "hai bĂ¡o cĂ¡o hiá»ƒu ngÆ°á»£c nhau".
        //
        // đŸ”´ CĂ”NG THá»¨C CÅ¨ Bá» COMMENT kĂ¨m ghi chĂº cá»§a chĂ­nh tĂ¡c giáº£:
        //   `//, (ServiceAmountAfterVAT + PartAmountAfterVAT - TotalDebitAmount) TotalValCusPmt -- 20231209. HuongTTT: Sai`
        //   Báº£n ÄANG CHáº Y: `(RepairAmountAfterVAT - TotalCusDebitAmount) TotalValCusPmt`
        //   â‡’ KhĂ¡c hai chá»—: dĂ¹ng **RepairAmountAfterVAT** (khĂ´ng pháº£i tá»•ng dá»‹ch vá»¥+phá»¥ tĂ¹ng) vĂ  trá»« **CHá»ˆ ná»£
        //     KHĂCH** (khĂ´ng pháº£i tá»•ng ná»£). Port báº£n active (lá»‡ "port dĂ²ng Ä‘ang cháº¡y, khĂ´ng port dĂ²ng comment").
        //
        // â ï¸ `Ser_CusDebit` cá»§a nguá»“n lĂ  **Má»˜T báº£ng** phĂ¢n biá»‡t báº±ng `DebitType` (**'1'** = ná»£ khĂ¡ch Â· **'2'** = ná»£
        //   báº£o hiá»ƒm â€” khá»›p háº±ng `TConst.SerDebitType.InsuranceDebit` tĂ¬m á»Ÿ #342). MiniHTC tĂ¡ch thĂ nh **HAI**
        //   entity `CusDebit` vĂ  `InsDebit` â‡’ á»Ÿ Ä‘Ă¢y pháº£i cá»™ng tá»« hai nguá»“n má»›i ra Ä‘Ăºng `TotalDebitAmount`.
        // ===== đŸ”´ #359 DĂ’NG CĂ”NG VIá»†C Cá»¦A BĂO GIĂ gá»­i Veloca (`Table 9` cá»§a `OSVeloca_Ser_RO_GetByROID`) =====
        // đŸ”´ ÄĂNH CHĂNH #356: á»Ÿ **cáº¥p DĂ’NG** Veloca nháº­n **Äá»¦ SĂU** loáº¡i cĂ´ng viá»‡c, KHĂ”NG gá»™p:
        //   `BDD â†’ BAODUONG` Â· `SCC â†’ SUACHUA` Â· `SCD â†’ SUACHUADONG` Â· `SCS â†’ SUACHUASON`
        //   `PDI â†’ PDI` Â· `SPK â†’ PHUKIEN`
        //   PhĂ©p gá»™p 6â†’3 á»Ÿ #356 **chá»‰ Ă¡p cho `Table 12` (loáº¡i cĂ´ng viá»‡c/lá»‹ch cĂ´ng Ä‘oáº¡n)**. Hai cáº¥p, hai háº¡t â€”
        //   nĂ³i "Veloca chá»‰ biáº¿t 3 nhĂ³m" lĂ  **thiáº¿u chĂ­nh xĂ¡c**; Ä‘Ăºng lĂ  *lá»‹ch cĂ´ng Ä‘oáº¡n* chá»‰ cĂ³ 3 nhĂ³m.
        //
        // Äá»‘i tÆ°á»£ng chi tráº£: `ROWARRANTY â†’ BAOHANH` Â· `ROINSURANCE â†’ BAOHIEM` Â· `ROREPAIR â†’ KHACHHANG`
        //   Â· `LOCAL â†’ NOIBO`. Cáº£ hai báº£ng mĂ£ Ä‘á»u **KHĂ”NG cĂ³ nhĂ¡nh `else`** â‡’ mĂ£ láº¡ ra NULL.
        //
        // đŸ”´ `Factor` MANG HAI NGHÄ¨A tuá»³ khoáº£ng giĂ¡ trá»‹:
        //   `Factor â‰¤ 1`  â‡’ **há»‡ sá»‘ CHIáº¾T KHáº¤U**: `UP = Price` (giĂ¡ gá»‘c), `DiscountRate = (1 âˆ’ Factor)Ă—100`
        //   `Factor > 1`  â‡’ **há»‡ sá»‘ NHĂ‚N GIĂ**:   `UP = Price Ă— Factor`, `DiscountRate = 0`
        //   `Factor < 0`  â‡’ `DiscountRate = 0` (cháº·n Ă¢m)
        //   â‡’ Veloca nháº­n **giĂ¡ Gá»C + tá»‰ lá»‡ chiáº¿t kháº¥u**, khĂ´ng pháº£i giĂ¡ Ä‘Ă£ chiáº¿t kháº¥u. Tiá»n thá»±c váº«n lĂ 
        //     `Factor Ă— Price` nĂªn khá»›p cĂ´ng thá»©c KPI (#336) â€” chá»‰ khĂ¡c cĂ¡ch TRĂŒNH BĂ€Y.
        //
        // â ï¸ Cáº¶P COMMENT/ACTIVE: `ValInsAfterVATService` báº£n cÅ© (bá»‹ comment) tĂ­nh
        //   `(FactorĂ—Price)Ă—(1+VAT) khi ExpenseType = ROINSURANCE`; báº£n **Ä‘ang cháº¡y** dĂ¹ng
        //   `PartialInsuranceAmountAfterVAT + FullInsuranceAmountAfterVAT` â€” chĂ­nh phĂ©p tĂ¡ch Ä‘Ă£ port á»Ÿ #357.
        // ===== đŸ”´ #360 DĂ’NG PHá»¤ TĂ™NG cá»§a bĂ¡o giĂ¡ gá»­i Veloca (`Table 10`) =====
        // đŸ”´ `RepairType` cá»§a dĂ²ng PHá»¤ TĂ™NG **KHĂ”NG láº¥y tá»« chĂ­nh dĂ²ng Ä‘Ă³** mĂ  tá»« **dĂ²ng Dá»CH Vá»¤ Äáº¦U TIĂN**
        //   cá»§a lá»‡nh â€” nguá»“n ghi rĂµ trong chĂº thĂ­ch:
        //   `select top 1 (case â€¦ end) from Ser_ROServiceItems where t.ROID = srsi.ROID order by srsi.ItemID asc`
        //   `-- 20240521. HuongTTT: Láº¥y Loáº¡i sá»­a chá»¯a Ä‘áº§u tiĂªn cá»§a Dá»‹ch vá»¥`
        //   â‡’ Lá»‡nh vá»«a cĂ³ báº£o dÆ°á»¡ng vá»«a cĂ³ sá»­a chá»¯a sÆ¡n thĂ¬ **Má»ŒI dĂ²ng phá»¥ tĂ¹ng** Ä‘á»u mang loáº¡i cá»§a dĂ²ng dá»‹ch vá»¥
        //     cĂ³ `ItemID` nhá» nháº¥t. ÄĂ¢y lĂ  **Ä‘Æ¡n giáº£n hoĂ¡ cĂ³ chá»§ Ä‘Ă­ch cá»§a nguá»“n**, khĂ´ng pháº£i lá»—i â€” nhÆ°ng náº¿u bĂªn
        //     Veloca thá»‘ng kĂª phá»¥ tĂ¹ng theo loáº¡i sá»­a chá»¯a thĂ¬ sá»‘ Ä‘Ă³ **khĂ´ng pháº£n Ă¡nh phá»¥ tĂ¹ng thá»±c dĂ¹ng cho loáº¡i nĂ o**.
        //   âœ… `top 1` nĂ y **CĂ“ `order by`** (khĂ¡c 21 chá»— thiáº¿u order by Ä‘Ă£ ghi á»Ÿ sá»•) â‡’ káº¿t quáº£ **xĂ¡c Ä‘á»‹nh**.
        //
        // KhĂ¡c dĂ²ng dá»‹ch vá»¥ (#359): cĂ³ thĂªm `Qty`, vĂ  **má»i cĂ´ng thá»©c tiá»n Ä‘á»u nhĂ¢n thĂªm `Quantity`**
        //   (`ValBeforeVATPart = Price Ă— Factor Ă— Quantity` â€¦) â€” cĂ¹ng lá»‡ #337: phá»¥ tĂ¹ng cĂ³ bá»‘n thá»«a sá»‘.
        // `Factor` váº«n mang hai nghÄ©a nhÆ° #359 (â‰¤1 chiáº¿t kháº¥u, >1 nhĂ¢n giĂ¡).
        // â ï¸ Láº¡i má»™t Cáº¶P COMMENT/ACTIVE: `ValInsAfterVATPart` báº£n cÅ© tĂ­nh tháº³ng theo `ROINSURANCE`; báº£n Ä‘ang
        //   cháº¡y dĂ¹ng `PartialInsuranceAmountAfterVAT + FullInsuranceAmountAfterVAT` (phĂ©p tĂ¡ch #357).
        // ===== đŸ”´ #361 Ká»¸ THUáº¬T VIĂN cá»§a bĂ¡o giĂ¡ gá»­i Veloca (`Table 11`) =====
        // Hai dĂ²ng **bá»‹ comment kĂ¨m ngĂ y** á»Ÿ Ä‘Ă¢y mang **quyáº¿t Ä‘á»‹nh tĂ­ch há»£p**, khĂ´ng pháº£i rĂ¡c:
        //   `--, sawe.EngineerID EngineerNo   --20241204. KhĂ´ng dĂ¹ng mĂ£ há»‡ thá»‘ng Ä‘á»ƒ Ä‘á»“ng bá»™`
        //     â‡’ **KHĂ”NG gá»­i mĂ£ ná»™i bá»™** (`EngineerID`) sang Veloca; pháº£i gá»­i `EngineerNo` (mĂ£ nghiá»‡p vá»¥).
        //     MiniHTC vá»‘n Ä‘Ă£ lÆ°u `EngineerNo` trĂªn `SerAssignmentWorkEngineer` nĂªn khá»›p sáºµn.
        //   `--inner join Ser_ROServiceItemsEngineer srsie  -- 20240215.`
        //     â‡’ nguá»“n **Äá»”I Báº¢NG NGUá»’N**: trÆ°á»›c láº¥y KTV gĂ¡n theo **dĂ²ng dá»‹ch vá»¥**, nay láº¥y KTV theo **PHĂ‚N CĂ”NG**
        //       (`Ser_AssignmentWorkEngineer`), ná»‘i báº±ng `WorkType`. Port báº£ng nĂ o lĂ  khĂ¡c biá»‡t tháº­t vá» dá»¯ liá»‡u.
        //
        // đŸ”´ Ná»I THEO `WorkType` â‡’ **TĂCH CHĂ‰O**: má»™t KTV Ä‘Æ°á»£c phĂ¢n cĂ´ng loáº¡i SCC sáº½ xuáº¥t hiá»‡n cáº¡nh **Má»ŒI** dĂ²ng
        //   dá»‹ch vá»¥ cĂ³ `WorkType = SCC`. Lá»‡nh cĂ³ 3 dĂ²ng SCC vĂ  2 KTV SCC â‡’ **6 dĂ²ng**. ÄĂ¢y lĂ  Ă½ Ä‘á»“ cá»§a nguá»“n
        //   (Veloca cáº§n biáº¿t ai lĂ m viá»‡c gĂ¬), nhÆ°ng **Ä‘á»«ng Ä‘áº¿m sá»‘ dĂ²ng nĂ y ra "sá»‘ KTV"**.
        // â ï¸ `WorkType` dĂ¹ng á»Ÿ Ä‘Ă¢y lĂ  báº£n **ÄĂƒ Gá»˜P 6â†’3** (`#tbl_Ser_ROServiceItems_WorkType`, chĂº thĂ­ch 20240215)
        //   â€” cĂ¹ng phĂ©p gá»™p cá»§a `Table 12`, KHĂC `RepairType` cáº¥p dĂ²ng vá»‘n giá»¯ Ä‘á»§ 6 (#359).
        // ===== đŸ”´ #362 Äáº¦U Lá»†NH gá»­i Veloca (`Table 8` â€” báº£ng trung tĂ¢m cá»§a `OSVeloca_Ser_RO_GetByROID`) =====
        // đŸ”´ `CustomerCode` â€” quyáº¿t Ä‘á»‹nh há»£p nháº¥t mĂ£ khĂ¡ch (`20240401`):
        //   `case when sc.SalesCusID is not null and sc.SalesCusID <> '' then sc.SalesCusID else CusID end`
        //   *"DĂ¹ng mĂ£ KH Sales Ä‘á»ƒ Ä‘á»“ng bá»™â€¦ Má»¥c Ä‘Ă­ch: 1 KH á»Ÿ cáº£ DMS vĂ  Veloca Ä‘á»u cĂ³ 1 mĂ£ KH duy nháº¥t"*
        //   â‡’ DĂ¹ng tháº³ng `CusID` lĂ  **táº¡o trĂ¹ng khĂ¡ch bĂªn Veloca**. ÄĂ£ thĂªm cá»™t `SalesCusID` (Â§12).
        // đŸ”´ `InsCode` (`20240205`): Ä‘á»•i tá»« `sr.InsNo` (sá»‘ báº£o hiá»ƒm trĂªn **Lá»†NH**) sang `scar.InsNo` (trĂªn **XE**).
        //   Láº¡i má»™t cáº·p comment/active Ä‘á»•i **nguá»“n dá»¯ liá»‡u**, khĂ´ng pháº£i dá»n code.
        // â ï¸ `TotalValAfterVATRO` (`20240124`): báº£n cÅ© **trá»«** `AmountDiscountOther`, báº£n Ä‘ang cháº¡y **KHĂ”NG trá»«**.
        //   Giáº£m trá»« Ä‘Ă³ chá»‰ vĂ o `TotalValEnd` vĂ  `TotalValCusROAfterVAT`.
        // đŸ”´ MIá»„N THÆ¯á»œNG (`InsuranceDeductible`) lĂ  pháº§n **KHĂCH chá»‹u**:
        //   `TotalValCusROAfterVAT = RepairAmountAfterVAT + InsuranceDeductible âˆ’ AmountDiscountOther âˆ’ AmountFromMC`
        //   `TotalValInsROAfterVAT = InsuranceAmountAfterVAT âˆ’ InsuranceDeductible` â€” **khá»›p Ä‘Ăºng** cĂ´ng thá»©c ghi
        //   cĂ´ng ná»£ báº£o hiá»ƒm á»Ÿ #342 (ná»£ = tiá»n báº£o hiá»ƒm âˆ’ miá»…n thÆ°á»ng).
        // â ï¸ `FinishDTimeUTC` láº¥y `sr.FinishedDate` = lĂºc **Sá»¬A XONG** (xem #340), KHĂ”NG pháº£i lĂºc giao xe.
        // â ï¸ `CusPmtDateUTC` vĂ  `PaidDTimeUTC` **cĂ¹ng láº¥y** `PaidCreatedDate` â€” nguá»“n tráº£ hai tĂªn cho má»™t má»‘c.
        // â ï¸ `FlagRetry = sr.IsReRepair` â€” chĂ­nh cá»™t port á»Ÿ #343; náº¿u khĂ´ng vĂ¡ lÆ°á»£t Ä‘Ă³ thĂ¬ trÆ°á»ng nĂ y luĂ´n rá»—ng.
        // ===== đŸ”´ #363 CHÄ‚M SĂ“C 72h + NHáº®C Báº¢O DÆ¯á» NG gá»­i Veloca (`Table 18` & `Table 19`) =====
        // đŸ”´ HAI Báº¢NG MĂƒ TRáº NG THĂI KHĂC NHAU cho **cĂ¹ng ba tráº¡ng thĂ¡i** â€” trong cĂ¹ng má»™t API:
        //   `Table 18` (chÄƒm sĂ³c 72h) dĂ¹ng mĂ£ CHá»®:  `PEND â†’ PENDING` Â· `CINFB â†’ CONTACTED`
        //                                            `CIFB â†’ CONTACTED` Â· `REJ â†’ CANCEL`
        //   `Table 19` (nháº¯c báº£o dÆ°á»¡ng) dĂ¹ng mĂ£ Sá»: `'0' â†’ PENDING` Â· `'1' â†’ CONTACTED` Â· `'2' â†’ CANCEL`
        //   â‡’ Äá»«ng dĂ¹ng chung má»™t hĂ m Ä‘á»•i mĂ£ cho hai báº£ng.
        // đŸ”´ `CINFB` vĂ  `CIFB` (Ä‘Ă£ liĂªn há»‡ CĂ“ / KHĂ”NG pháº£n há»“i) **gá»™p lĂ m má»™t** `CONTACTED`
        //   â‡’ bĂªn Veloca **khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c** khĂ¡ch cĂ³ pháº£n há»“i hay khĂ´ng.
        // đŸ”´ TrÆ°á»ng tĂªn `ContactDateUTC`/`ContactDTimeUTC` **KHĂ”NG há» Ä‘á»•i sang UTC**: nguá»“n gĂ¡n tháº³ng
        //   `scc.ContactDate`, khĂ¡c háº³n cĂ¡c má»‘c khĂ¡c vá»‘n dĂ¹ng `DateAdd(hh, -7, â€¦)` (#356).
        //   â‡’ **TĂªn trÆ°á»ng nĂ³i dá»‘i**: háº­u tá»‘ `UTC` nhÆ°ng giĂ¡ trá»‹ lĂ  giá» Äá»A PHÆ¯Æ NG. Giá»¯ 1:1 vĂ  bĂ¡o cá»,
        //     vĂ¬ "sá»­a cho Ä‘Ăºng tĂªn" sáº½ lá»‡ch 7 giá» so vá»›i dá»¯ liá»‡u Veloca Ä‘ang cĂ³.
        // â ï¸ Nguá»“n tráº£ **hai tĂªn cho má»™t giĂ¡ trá»‹** á»Ÿ cáº£ hai báº£ng (`ContactDateUTC` = `ContactDTimeUTC`;
        //   `Note` = `CusCare72hRemark`) â€” cĂ¹ng thĂ³i quen Ä‘Ă£ tháº¥y á»Ÿ `Table 8` (#362).
        // â ï¸ ChĂ­nh táº£ nguá»“n: `CusCare72hSatus` (thiáº¿u chá»¯ "t"). Giá»¯ nguyĂªn tĂªn trÆ°á»ng theo nguá»“n.
        // ===== đŸ”´ #364 Cá»¤M Báº¢O HIá»‚M gá»­i Veloca (`Table 15/16/17`) =====
        // đŸ”´ `Table 15`: **hĂ£ng báº£o hiá»ƒm Ä‘Æ°á»£c gá»­i sang Veloca NHÆ¯ Má»˜T KHĂCH HĂ€NG** â€” cĂ¡c trÆ°á»ng Ä‘á»u mang tiá»n tá»‘
        //   `Customer*` (`CustomerCode = InsNo`, `CustomerName = InsVieName`â€¦) vĂ  `CustomerGender` Ä‘Ă³ng cá»©ng
        //   **`'TOCHUC'`** (tá»• chá»©c). â‡’ BĂªn Veloca, hĂ£ng báº£o hiá»ƒm náº±m chung danh má»¥c KHĂCH HĂ€NG, khĂ´ng pháº£i
        //   danh má»¥c riĂªng. Äá»«ng port thĂ nh má»™t master tĂ¡ch biá»‡t.
        // â ï¸ Nguá»“n Ä‘Ă³ng cá»©ng Rá»–NG/NULL **khĂ´ng nháº¥t quĂ¡n trong cĂ¹ng má»™t cĂ¢u lá»‡nh**:
        //   `CustomerMobilePhone = ''` Â· `ContactPhone = ''` nhÆ°ng `CustomerDateOfBirth = null` Â·
        //   `ContactName = null` Â· `ContactEmail = null`. Giá»¯ Ä‘Ăºng tá»«ng loáº¡i â€” chuá»—i rá»—ng vĂ  NULL khĂ¡c nhau
        //   á»Ÿ phĂ­a nháº­n.
        //
        // `Table 16` (há»£p Ä‘á»“ng báº£o hiá»ƒm) vĂ  `Table 17` (ghĂ©p HÄBHâ€“hĂ£ngâ€“xe) **cĂ¹ng dĂ¹ng láº¡i quy táº¯c há»£p nháº¥t mĂ£
        //   khĂ¡ch `SalesCusID`** cá»§a #362 (chĂº thĂ­ch `20240401`) â‡’ ba báº£ng, má»™t quy táº¯c; sá»­a má»™t chá»— pháº£i sá»­a cáº£ ba.
        // â ï¸ `Table 16` tráº£ **BA TĂN cho Má»˜T giĂ¡ trá»‹**: `InsContractNoSys` = `InsContractNo` = `SealNo`
        //   (Ä‘á»u lĂ  `sc.InsContractNo`) â€” má»©c trĂ¹ng láº·p cao hÆ¡n cáº£ `Table 8`/`Table 18` (hai tĂªn).
        // Bá»™ lá»c chung cá»§a 16/17: `InsContractNo is not null and <> ''` â‡’ xe chÆ°a cĂ³ sá»‘ há»£p Ä‘á»“ng thĂ¬ **khĂ´ng gá»­i**.
        // ===== đŸ”´ #365 MASTER XE + KHĂCH + MAP gá»­i Veloca (`Table 4/5/6`) =====
        // đŸ”´ `ContactPhone` â€” **WORKAROUND cho rĂ ng buá»™c cá»§a Há»† NHáº¬N**:
        //   `case when sc.ContMobile = sc.Mobile then '' else sc.ContMobile end`
        //   `-- 20240203. HuongTTT: VĂ¬ luáº­t check trĂ¹ng sdt á»Ÿ CustomerCenter`
        //   â‡’ SÄT ngÆ°á»i liĂªn há»‡ **TRĂ™NG** SÄT khĂ¡ch thĂ¬ gá»­i **Rá»–NG**, vĂ¬ bĂªn CustomerCenter cĂ³ luáº­t chá»‘ng
        //     trĂ¹ng sá»‘ Ä‘iá»‡n thoáº¡i. Bá» qua bÆ°á»›c nĂ y â‡’ **báº£n ghi bá»‹ há»‡ nháº­n tá»« chá»‘i**. Ráº¥t dá»… port sĂ³t vĂ¬
        //     nhĂ¬n vĂ o chá»‰ tháº¥y "gĂ¡n ContMobile".
        // đŸ”´ `CustomerGender`: `Sex = '0' â†’ FEMALE` Â· `'1' â†’ MALE` Â· **else `OTHER`** â€” báº£ng mĂ£ nĂ y CĂ“ nhĂ¡nh
        //   `else` (khĂ¡c cĂ¡c báº£ng mĂ£ khĂ¡c trong cĂ¹ng API vá»‘n ra NULL). â‡’ Nay Ä‘Ă£ biáº¿t nghÄ©a cá»§a guard giá»›i tĂ­nh
        //   á»Ÿ #332 (chá»‰ nháº­n rá»—ng/"0"/"1"): **1 = NAM, 0 = Ná»®**.
        // đŸ”´ `CustomerType` (`20240206`): `CusTypeID` rá»—ng/null **HOáº¶C** loáº¡i ngÆ°á»i = cĂ¡ nhĂ¢n â‡’ `CANHAN`, cĂ²n láº¡i
        //   `TOCHUC` â€” **thiáº¿u thĂ´ng tin cÅ©ng thĂ nh CĂ NHĂ‚N**, khĂ´ng pháº£i Ä‘á»ƒ trá»‘ng.
        // â ï¸ `BHInvoiceCTMCode = 'HTV'` Ä‘Ă³ng cá»©ng (`20240220`: *"Xe con máº·c Ä‘á»‹nh Ä‘Æ¡n vá»‹ báº£o hĂ nh mĂ£ lĂ  HTV"*).
        // â ï¸ `BankCode` vĂ  `BankName` **cĂ¹ng láº¥y** `sc.Bank` â€” láº¡i hai tĂªn má»™t giĂ¡ trá»‹ (#362/#363/#364).
        // â ï¸ `CustomerPhoneNo = Isnull(Tel, '')` â‡’ NULL hoĂ¡ **chuá»—i rá»—ng**, trong khi `CustomerMobilePhone`
        //   giá»¯ nguyĂªn NULL. CĂ¹ng cĂ¢u lá»‡nh, hai cĂ¡ch xá»­ lĂ½ NULL (cĂ¹ng lá»‡ #364).
        // â ï¸ `Table 4`: `ProductGrpCode` = `'OTHER'` khi `ModelID` null **hoáº·c báº±ng 0**; `WarrantyDate` láº¥y
        //   `WarrantyRegistrationDate` â€” chĂ­nh cá»™t Ä‘Ă£ vĂ¡ á»Ÿ #334, khĂ´ng cĂ³ nĂ³ thĂ¬ trÆ°á»ng nĂ y luĂ´n rá»—ng.
        // đŸ“Œ Quy táº¯c mĂ£ khĂ¡ch `SalesCusID` (#362) xuáº¥t hiá»‡n á»Ÿ **bá»‘n** báº£ng: 5 Â· 6 Â· 8 Â· 16/17.
        // ===== đŸ”´ #366 DANH Má»¤C gá»­i kĂ¨m lá»‡nh sang Veloca (`Table 0/1/2/3`) =====
        // Nguá»“n gá»­i **danh má»¥c ÄI KĂˆM tá»«ng lá»‡nh** (khĂ´ng pháº£i Ä‘á»“ng bá»™ master toĂ n bá»™): chá»‰ hiá»‡u xe/model/khoang/KTV
        //   **liĂªn quan tá»›i lá»‡nh Ä‘Ă³**. â‡’ Veloca tá»± dá»±ng danh má»¥c tá»« dá»¯ liá»‡u Ä‘i kĂ¨m, nĂªn **thiáº¿u má»™t dĂ²ng danh má»¥c
        //   lĂ  há»ng báº£n ghi tham chiáº¿u tá»›i nĂ³**.
        //
        // đŸ”´ `Table 1` (model) lĂ  **UNION BA NHĂNH**, khĂ´ng pháº£i má»™t truy váº¥n:
        //   (1) model cá»§a **XE**  (2) model cá»§a **Lá»†NH** â€” hai chá»— cĂ³ thá»ƒ KHĂC nhau nĂªn pháº£i láº¥y cáº£ hai
        //   (3) má»™t dĂ²ng **`'OTHER'` tá»± sinh**, chá»‰ khi `ModelID` cá»§a xe `null` hoáº·c `= 0`
        //   â‡’ NhĂ¡nh (3) tá»“n táº¡i Ä‘á»ƒ khá»›p vá»›i `ProductGrpCode = 'OTHER'` mĂ  `Table 4` gĂ¡n cho xe khĂ´ng cĂ³ model
        //     (#365). **Bá» nhĂ¡nh nĂ y â‡’ Veloca nháº­n xe trá» tá»›i nhĂ³m sáº£n pháº©m KHĂ”NG Tá»’N Táº I.**
        // â ï¸ `ProductGrpCode` = `ProductGrpBUCode` (cĂ¹ng `ModelID`) vĂ  `ProductGrpName` = `ProductGrpDesc`
        //   (cĂ¹ng `ModelName`) â€” hai cáº·p "hai tĂªn má»™t giĂ¡ trá»‹" ná»¯a. `ProductGrpBUPattern` = `ModelID + '%'`
        //   (máº«u LIKE, khĂ´ng pháº£i mĂ£).
        //
        // đŸ”´ `Table 2` (khoang): `CavityType` Ä‘á»•i sang **mĂ£ cĂ³ cáº¥u trĂºc cá»§a Veloca**:
        //   `BDN â†’ CABTYPNO.A01.00001` Â· `SCC â†’ â€¦00002` Â· `KHAC â†’ â€¦00003`
        //   `KD â†’ â€¦00004` Â· `KS â†’ â€¦00005` Â· `BS â†’ â€¦00006`
        //   â‡’ KhĂ´ng gá»­i mĂ£ ná»™i bá»™; Veloca cĂ³ danh má»¥c loáº¡i khoang riĂªng Ä‘Ă¡nh sá»‘ sáºµn.
        // â ï¸ `Table 3` (KTV): dĂ¹ng `EngineerNo` (quyáº¿t Ä‘á»‹nh `20241204`, cĂ¹ng #361) vĂ  **`Remark` cÅ©ng gĂ¡n
        //   `EngineerNo`** â€” trĂ¹ng giĂ¡ trá»‹ vá»›i chĂ­nh khoĂ¡, giá»¯ 1:1.
        // ===== đŸ”´ #367 DANH Má»¤C Sáº¢N PHáº¨M + KHUYáº¾N Máº I gá»­i Veloca (`Table 7` & `Table 20`) â€” HAI Báº¢NG CUá»I =====
        // đŸ”´ `Table 7` (`Ser_Mst_Part` â€” tĂªn báº£ng nĂ³i "phá»¥ tĂ¹ng") thá»±c ra lĂ  **UNION phá»¥ tĂ¹ng + dá»‹ch vá»¥ vĂ o Má»˜T
        //   danh má»¥c Sáº¢N PHáº¨M duy nháº¥t**, phĂ¢n biá»‡t báº±ng `ProductType`: `'PRODUCT'` / `'SERVICE'`.
        //   â‡’ BĂªn Veloca **khĂ´ng cĂ³ danh má»¥c dá»‹ch vá»¥ riĂªng**; port thĂ nh hai master tĂ¡ch biá»‡t lĂ  sai mĂ´ hĂ¬nh.
        //   â ï¸ ÄÆ¡n vá»‹ tĂ­nh cá»§a nhĂ¡nh dá»‹ch vá»¥ Ä‘Ă³ng cá»©ng `N'Láº§n'` (dá»‹ch vá»¥ khĂ´ng cĂ³ cá»™t Ä‘Æ¡n vá»‹).
        // đŸ”´ `ProductNameEN` **KHĂ”NG pháº£i tĂªn tiáº¿ng Anh** â€” cáº£ hai nhĂ¡nh Ä‘á»u gĂ¡n **MĂƒ** (`PartCode` / `SerCode`),
        //   vĂ  `Remark` gĂ¡n **láº¡i chĂ­nh mĂ£ Ä‘Ă³**. TĂªn trÆ°á»ng nĂ³i dá»‘i láº§n ná»¯a (cĂ¹ng lá»‡ `â€¦UTC` á»Ÿ #363):
        //   "sá»­a cho Ä‘Ăºng nghÄ©a" báº±ng cĂ¡ch Ä‘Æ°a tĂªn tiáº¿ng Anh tháº­t vĂ o sáº½ lá»‡ch dá»¯ liá»‡u Veloca Ä‘ang cĂ³.
        //   â‡’ Má»™t dĂ²ng gá»­i Ä‘i mang mĂ£ á»Ÿ BA Ă´: `ProductCodeUser` Â· `ProductNameEN` Â· `Remark`.
        // đŸ”´ `Table 20` (`Ser_Campaign`) Ä‘á»c tá»« **CSDL CommonCenter** (`[@strDBName_CommonCenter]`), khĂ´ng pháº£i DB
        //   Ä‘áº¡i lĂ½ â€” khuyáº¿n máº¡i lĂ  danh má»¥c DĂ™NG CHUNG toĂ n há»‡. Lá»c `CamID is not null and CamID <> ''` trĂªn
        //   **cáº£ dĂ²ng dá»‹ch vá»¥ láº«n dĂ²ng phá»¥ tĂ¹ng** (UNION hai nhĂ¡nh, `distinct`).
        //   â‡’ Â§12: Ä‘Ă£ thĂªm cá»™t `CamID` vĂ o Cáº¢ HAI báº£ng dĂ²ng RO â€” trÆ°á»›c lÆ°á»£t nĂ y MiniHTC khĂ´ng cĂ³ Ă´ nĂ o ghi mĂ£
        //     khuyáº¿n máº¡i, nĂªn báº£ng 20 gá»­i sang Veloca sáº½ **luĂ´n rá»—ng mĂ  khĂ´ng bĂ¡o lá»—i**.
        // â ï¸ `EffDateEnd` láº¥y `FinishedDate` cá»§a chiáº¿n dá»‹ch (ngĂ y Káº¾T THĂC chÆ°Æ¡ng trĂ¬nh) â€” trĂ¹ng TĂN cá»™t vá»›i
        //   `FinishedDate` cá»§a Lá»†NH Sá»¬A CHá»®A vá»‘n lĂ  "lĂºc sá»­a xong" (#340/#362). CĂ¹ng tĂªn, hai nghÄ©a, hai báº£ng.
        app.MapGet("/api/osveloca/ro/{roNo}/products", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var partCodes = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .Select(p => p.PartCode).Distinct().ToListAsync();
            var serCodes = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => s.SerCode).Distinct().ToListAsync();

            // NhĂ¡nh PRODUCT â€” phá»¥ tĂ¹ng. MĂ£ náº±m á»Ÿ BA Ă´, Ä‘Ăºng nguá»“n.
            var products = (await db.ServiceParts.Where(x => x.OrgId == t.OrgId && partCodes.Contains(x.PartCode)).AsNoTracking().ToListAsync())
                .Select(x => new
                {
                    roNo, x.DealerCode,
                    productCodeUser = x.PartCode,
                    productType = "PRODUCT",
                    productName = x.PartName,
                    productNameEN = x.PartCode,      // â ï¸ lĂ  MĂƒ, khĂ´ng pháº£i tĂªn tiáº¿ng Anh
                    productBarCode = x.PartID,
                    unitCode = x.Unit,
                    remark = x.PartCode,             // â ï¸ láº¡i lĂ  MĂƒ
                }).ToList<object>();

            // NhĂ¡nh SERVICE â€” dá»‹ch vá»¥, Ä‘Æ¡n vá»‹ Ä‘Ă³ng cá»©ng "Láº§n".
            var services = (await db.ServiceItemMsts.Where(x => x.OrgId == t.OrgId && serCodes.Contains(x.SerCode)).AsNoTracking().ToListAsync())
                .Select(x => new
                {
                    roNo, x.DealerCode,
                    productCodeUser = x.SerCode,
                    productType = "SERVICE",
                    productName = x.SerName,
                    productNameEN = x.SerCode,
                    productBarCode = x.Id.ToString(),
                    unitCode = "Láº§n",                // nguá»“n Ä‘Ă³ng cá»©ng
                    remark = x.SerCode,
                }).ToList<object>();

            var all = products.Concat(services).ToList();
            var foundPart = products.Count; var foundSer = services.Count;

            return Results.Ok(new
            {
                roNo, count = all.Count, products = all,
                oneCatalogNote = "Veloca dĂ¹ng Má»˜T danh má»¥c sáº£n pháº©m chung; phá»¥ tĂ¹ng vĂ  dá»‹ch vá»¥ phĂ¢n biá»‡t báº±ng ProductType.",
                codeInThreeFieldsNote = "ProductCodeUser = ProductNameEN = Remark (Ä‘á»u lĂ  MĂƒ). TĂªn trÆ°á»ng ProductNameEN nĂ³i dá»‘i.",
                // Thiáº¿u má»™t dĂ²ng danh má»¥c â‡’ Veloca cĂ³ dĂ²ng RO trá» tá»›i sáº£n pháº©m khĂ´ng tá»“n táº¡i (cĂ¹ng lá»‡ #366).
                missingPartCodes = partCodes.Except(products.Select(p => (string)p.GetType().GetProperty("productCodeUser")!.GetValue(p)!)).ToList(),
                missingSerCodes = serCodes.Except(services.Select(s => (string)s.GetType().GetProperty("productCodeUser")!.GetValue(s)!)).ToList(),
                joinedByCodeNote = "Nguá»“n ghĂ©p theo PartID/SerID; MiniHTC lÆ°u MĂƒ trĂªn dĂ²ng RO nĂªn ghĂ©p theo mĂ£.",
                serviceBarCodeNote = foundSer == 0 ? null
                    : "ProductBarCode cá»§a dá»‹ch vá»¥ dĂ¹ng khoĂ¡ ná»™i bá»™ (MiniHTC chÆ°a cĂ³ cá»™t SerID riĂªng).",
                resolved = new { parts = foundPart, services = foundSer },
            });
        }).RequireAuthorization();


        // Khuyáº¿n máº¡i (Table 20) â€” danh má»¥c DĂ™NG CHUNG, nguá»“n Ä‘á»c tá»« CSDL CommonCenter.
        app.MapGet("/api/osveloca/ro/{roNo}/campaigns", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            // UNION hai nhĂ¡nh: mĂ£ khuyáº¿n máº¡i trĂªn dĂ²ng Dá»CH Vá»¤ vĂ  trĂªn dĂ²ng PHá»¤ TĂ™NG.
            var fromSvc = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id && s.CamID != null && s.CamID != "")
                .Select(s => s.CamID!).ToListAsync();
            var fromPrt = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id && p.CamID != null && p.CamID != "")
                .Select(p => p.CamID!).ToListAsync();
            var camIds = fromSvc.Concat(fromPrt).Distinct().ToList();

            var cams = await db.Campaigns.Where(c => c.OrgId == t.OrgId && camIds.Contains(c.CamNo))
                .Select(c => new
                {
                    prmCode = c.CamNo,
                    prmName = c.CamName,
                    prmDescription = c.Content,
                    effDateStart = c.StartDate,
                    effDateEnd = c.FinishDate,   // ngĂ y Káº¾T THĂC chiáº¿n dá»‹ch â€” KHĂC FinishedDate cá»§a lá»‡nh (#340)
                }).ToListAsync();

            return Results.Ok(new
            {
                roNo, count = cams.Count, campaigns = cams,
                sourceNote = "Nguá»“n Ä‘á»c chiáº¿n dá»‹ch tá»« CSDL CommonCenter â€” danh má»¥c dĂ¹ng chung, khĂ´ng thuá»™c DB Ä‘áº¡i lĂ½.",
                fromServiceLines = fromSvc.Distinct().Count(), fromPartLines = fromPrt.Distinct().Count(),
                missingCamIds = camIds.Except(cams.Select(c => c.prmCode)).ToList(),
                effDateEndNote = "EffDateEnd = FinishedDate cá»§a CHIáº¾N Dá»CH; Ä‘á»«ng nháº§m vá»›i FinishedDate cá»§a lá»‡nh (= lĂºc sá»­a xong).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/catalogs", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var car = r.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == r.Vin);

            // Table 0 â€” hiá»‡u xe cá»§a lá»‡nh.
            var brandCode = car?.TradeMark ?? r.TradeMarkCode;
            var brands = brandCode == null ? new List<object>()
                // ServiceTradeMark cua MiniHTC KHONG co DealerCode (nguon Table 0 co) => lay cua LENH.
                : (await db.ServiceTradeMarks.Where(x => x.OrgId == t.OrgId && x.TradeMarkCode == brandCode)
                    .Select(x => new { brandCode = x.TradeMarkCode, dealerCode = r.DealerCode, brandName = x.TradeMarkName })
                    .ToListAsync()).Cast<object>().ToList();

            // Table 1 â€” model: UNION ba nhĂ¡nh (model cá»§a XE, model cá»§a Lá»†NH, vĂ  dĂ²ng OTHER tá»± sinh).
            var modelCodes = new List<string>();
            if (!string.IsNullOrWhiteSpace(car?.ModelCode)) modelCodes.Add(car!.ModelCode!);
            if (!string.IsNullOrWhiteSpace(r.ModelID)) modelCodes.Add(r.ModelID!);
            modelCodes = modelCodes.Distinct().ToList();

            var models = (await db.ServiceModels.Where(m => m.OrgId == t.OrgId && modelCodes.Contains(m.ModelCode))
                    .Select(m => new { m.ModelCode, m.ModelName, m.TradeMarkCode }).ToListAsync())
                .Select(m => new
                {
                    productGrpCode = m.ModelCode, productGrpBUCode = m.ModelCode,
                    productGrpBUPattern = m.ModelCode + "%",
                    dealerCode = r.DealerCode, brandCode = m.TradeMarkCode,
                    productGrpName = m.ModelName, productGrpDesc = m.ModelName,
                    synthetic = false,
                }).ToList();

            // NhĂ¡nh (3): xe KHĂ”NG cĂ³ model â‡’ tá»± sinh dĂ²ng OTHER Ä‘á»ƒ khá»›p ProductGrpCode = "OTHER" á»Ÿ Table 4.
            var carHasNoModel = string.IsNullOrWhiteSpace(car?.ModelCode) || car!.ModelCode == "0";
            if (carHasNoModel && car is not null)
                models.Add(new
                {
                    productGrpCode = "OTHER", productGrpBUCode = "OTHER",
                    productGrpBUPattern = "OTHER%",
                    dealerCode = car.DealerCode, brandCode = car.TradeMark,
                    productGrpName = "OTHER", productGrpDesc = "OTHER",
                    synthetic = true,
                });

            // Table 2 â€” khoang cá»§a cĂ¡c cĂ´ng Ä‘oáº¡n trong lá»‡nh; CavityType Ä‘á»•i sang mĂ£ cĂ³ cáº¥u trĂºc cá»§a Veloca.
            static string? CabinTypeOf(string? ct) => ct switch
            {
                "BDN" => "CABTYPNO.A01.00001", "SCC" => "CABTYPNO.A01.00002",
                "KHAC" => "CABTYPNO.A01.00003", "KD" => "CABTYPNO.A01.00004",
                "KS" => "CABTYPNO.A01.00005", "BS" => "CABTYPNO.A01.00006",
                _ => null,
            };
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var cavityIds = aw is null ? new List<string>()
                : (await db.SerAssignmentWorkStages.Where(s => s.OrgId == t.OrgId && s.AssignmentWorkId == aw.Id)
                    .Select(s => s.CavityId).ToListAsync()).Where(x => x != null).Select(x => x!).Distinct().ToList();
            var cavities = (await db.Cavities.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(c => cavityIds.Contains(c.Id.ToString()))
                .Select(c => new
                {
                    repairCabinCode = c.CavityNo, c.DealerCode,
                    repairCabinName = c.CavityName, description = c.Note,
                    repairCabinTypeCode = CabinTypeOf(c.CavityType),
                    sourceCavityType = c.CavityType,
                }).ToList();

            // Table 3 â€” KTV Ä‘Æ°á»£c phĂ¢n cĂ´ng trong lá»‡nh. Gá»­i EngineerNo (khĂ´ng pháº£i mĂ£ ná»™i bá»™).
            var engNos = aw is null ? new List<string>()
                : await db.SerAssignmentWorkEngineers.Where(e => e.OrgId == t.OrgId && e.AssignmentWorkId == aw.Id)
                    .Select(e => e.EngineerNo).Distinct().ToListAsync();
            var engineers = await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && engNos.Contains(e.EngineerNo))
                .Select(e => new { e.EngineerNo, e.DealerCode, remark = e.EngineerNo, e.EngineerName })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo, brands, models, cavities, engineers,
                syntheticOtherModel = carHasNoModel,
                syntheticOtherNote = carHasNoModel
                    ? "Xe khĂ´ng cĂ³ model â‡’ tá»± sinh dĂ²ng nhĂ³m sáº£n pháº©m OTHER; bá» dĂ²ng nĂ y thĂ¬ xe trá» tá»›i nhĂ³m KHĂ”NG Tá»’N Táº I."
                    : null,
                unmappedCavityTypes = cavities.Where(c => c.repairCabinTypeCode is null)
                    .Select(c => c.sourceCavityType).Distinct().ToList(),
                catalogScopeNote = "Danh má»¥c gá»­i ÄI KĂˆM lá»‡nh (chá»‰ pháº§n liĂªn quan), khĂ´ng pháº£i Ä‘á»“ng bá»™ master toĂ n bá»™.",
            });
        }).RequireAuthorization();
    }
}

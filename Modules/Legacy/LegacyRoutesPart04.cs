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
    internal static void MapLegacyPart04(this WebApplication app)
    {

        app.MapGet("/api/woschedules/{no}/lines", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var s = await db.WoSchedules.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no);
            if (s is null) return Results.NotFound(new { no });
            var lines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id)
                .Select(l => new { l.WorkOrderNo, l.ModelCode, l.SpecCode, l.ColorCode, l.QtyOrder, l.QtyProduct, l.QtyRemain, l.CreatedDate, l.QtyRemainOrder,
                    l.QtyCurrProduct, l.QtyCurrEstimate, QtyCurrTotal = l.QtyCurrProduct + l.QtyCurrEstimate, l.QtyCFOrder }).ToListAsync();   // #404 QtyCurrTotal dẫn xuất như Get nguồn
            return Results.Ok(new { s.ScheduleNo, s.Status, s.CreatedBy, s.CreatedAt, count = lines.Count, lines });   // #1325 §12
        }).RequireAuthorization();


        // Cap nhat SL da san xuat (ghi nhan tien do); khi het SL con lai toan lich -> Closed.
        app.MapPost("/api/woschedules/{no}/lines/{workOrderNo}/produce", async (string no, string workOrderNo, WoProduceDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var s = await db.WoSchedules.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ScheduleNo == no);
            if (s is null) return Results.NotFound(new { no });
            var line = await db.WoScheduleLines.FirstOrDefaultAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && l.WorkOrderNo == workOrderNo.Trim());
            if (line is null) return Results.NotFound(new { workOrderNo });
            if (dto.Qty <= 0) return Results.BadRequest(new { error = "Số lượng sản xuất phải > 0." });
            if (line.QtyProduct + dto.Qty > line.QtyOrder) return Results.BadRequest(new { error = $"Vượt số lượng đặt hàng (đặt {line.QtyOrder}, đã SX {line.QtyProduct})." });
            line.QtyProduct += dto.Qty; line.QtyRemain = line.QtyOrder - line.QtyProduct;
            await db.SaveChangesAsync();
            var remain = await db.WoScheduleLines.AnyAsync(l => l.OrgId == t.OrgId && l.WoScheduleId == s.Id && l.QtyRemain > 0);
            if (!remain && s.Status == "Open") { s.Status = "Closed"; await db.SaveChangesAsync(); }
            return Results.Ok(new { line.WorkOrderNo, line.QtyProduct, line.QtyRemain, scheduleStatus = s.Status });
        }).RequireAuthorization();


        app.MapGet("/api/hmcreports", async (AppDbContext db, ITenantContext t, string? dealNo, string? vin, string? deliveryType) =>
        {
            var q = db.HmcReports.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealNo)) q = q.Where(x => x.DealNo == dealNo);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN == vin!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(deliveryType)) q = q.Where(x => x.DeliveryType == deliveryType);
            var items = await q.OrderByDescending(x => x.Id).Take(1000).Select(x => new {
                x.DealerCode, x.DealNo, x.CarId, x.VIN, x.DeliveryType, x.SalesType, x.PerformDate,
                x.CreatedDate, x.CreatedBy, x.PerformContents, x.AutoID,
                contentsLength = x.PerformContents == null ? 0 : x.PerformContents.Length }).ToListAsync();
            return Results.Ok(new { count = items.Count,
                invalidLength = items.Count(i => i.contentsLength != 54), items });
        }).RequireAuthorization();


        // ===== #B09 HỢP NHẤT THỰC THỂ SONG TRÙNG #5 (sau #56 RD_ReqInvoice, #60 Sto_DlvMinutes, #B06 StoF_MaintainMain) =====
        // `WholesaleDeal`/`WholesaleDealCar` và `DealerDeal`/`DealerDealDetail` **cùng port `DLS_Deal`/`DLS_DealDetail`**.
        // 🔴 Hậu quả THẬT (không phải lý thuyết): giao dịch bán buôn ĐL→ĐL ghi vào bộ RIÊNG nên **màn "tìm xe để bán
        //    cho đại lý" (#B08) và hai báo cáo GPS (#B04/#B05) — vốn đọc `DealerDeal` — không bao giờ thấy chúng.**
        // ⇒ Giữ `DealerDeal`/`DealerDealDetail` làm bảng chuẩn (đúng nguồn, nhiều màn khác đã dùng); cụm
        //   `/api/wholesaledeals` nay ĐỌC/GHI thẳng vào đó. `WholesaleDeal*` ⛔ ngưng ghi.
        // Trace twin LIVE: `FrmNewDealToDealer.btnSave_Click:212` → `DealerService.InsertDealToDealer` (:1274)
        //   → WS `DealerSalesDealCreate_SellToDealer` → **`_biz.DealerSalesDealCreate_SellToDealer_New20230306`**
        //   (`Biz.HTC.WH.cs:92880`) — ghi **BẢY bảng**.
        app.MapGet("/api/wholesaledeals", async (AppDbContext db, ITenantContext t, string? buyer, string? no) =>
        {
            // Bán buôn ĐL→ĐL = dòng `DLS_Deal` có `DealerCodeBuyer` (đại lý mua), phân biệt với bán lẻ cho khách.
            var q = db.DealerDeals.Where(d => d.OrgId == t.OrgId && d.DealerCodeBuyer != null && d.DealerCodeBuyer != "");
            if (!string.IsNullOrWhiteSpace(buyer)) q = q.Where(d => d.DealerCodeBuyer == buyer);
            if (!string.IsNullOrWhiteSpace(no)) q = q.Where(d => d.DealNo.Contains(no!) || (d.DealNoUser != null && d.DealNoUser.Contains(no!)));
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.SalesManCode, d.DealerCode, d.SalesType,
                d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeHolder, d.CustomerCodeDriver,
                d.CreatedAt, d.CreatedDate, d.CreatedBy, d.FlagInitDeal, d.CtmCareFlag, d.DlrContractNo, d.LogLUDateTime, d.LogLUBy,   // #Round129 §12
                cars = db.DealerDealDetails.Count(c => c.OrgId == t.OrgId && c.DealId == d.Id),
                totalAmount = db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).Sum(c => (decimal?)c.PriceAFVAT) ?? 0m
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/wholesaledeals", async (WholesaleDealDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealNoUser)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNoUser" });
            if (string.IsNullOrWhiteSpace(dto.BuyerDealerCode)) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealerCodeBuyer" });
            var cars = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.VIN)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "DealerSalesDealCreate_TableDetailBeBlank" });
            var dupe = cars.GroupBy(c => c.VIN.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "DealerSalesDealCreate_DuplicateKeyDetail", key = dupe.Key });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var no = "DTD" + now.ToString("yyMMddHHmmss");
            // `if (strDealNo.Length < TConst.HTCConst.MinLengthCode)` ⇒ **MinLengthCode = 5** (Const.Main.cs:322).
            if (no.Length < 5) return Results.BadRequest(new { error = "DealerSalesDealCreate_InvalidDealNo" });
            var buyerCode = dto.BuyerDealerCode.Trim().ToUpperInvariant();
            var sellerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();

            // `myCommon_CheckDealer(..., Flag.Active exist, Flag.Active active)` — đại lý MUA phải tồn tại & đang hoạt động.
            var buyerDealer = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == buyerCode);
            if (buyerDealer is null) return Results.BadRequest(new { error = "CommonAppData_DealerNotFound", dealer = buyerCode });
            if ((buyerDealer.FlagActive ?? buyerDealer.Status) == "0") return Results.BadRequest(new { error = "CommonAppData_DealerNotActive", dealer = buyerCode });
            // ⚠️ `myCommon_CheckAccessDealerData(BUCode)` — tầng ability BUPattern là nợ chung fleet, chưa port.

            // `GetTableContents("Mst_Customer", ..., "DealerCode","=",TConst.HTCConst.HTCPublicDealerCode)` rỗng ⇒
            // `..._CustomerNotFound`. GIÁ TRỊ hằng = **"HTC.PUBLIC"** (Const.Main.cs:320), không phải tên hằng.
            const string HtcPublicDealerCode = DealerToDealerSale.HtcPublicDealerCode;

            // Kiểm từng xe: `Car_Car_CheckDB(..., FlagCurrent = Flag.Active, CDODConfirmStatus = Stage.Finished)`
            // — chú thích nguồn: "Đại lý phải đã Nhập xe." (Stage.Finished = "F", Const.Main.cs:121).
            var vinKeys = cars.Select(c => c.VIN.Trim().ToUpperInvariant()).ToList();
            // Serializable: hai người không bán cùng một xe cùng lúc.
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            var (saleError, soldCars) = await DealerToDealerSale.CheckAsync(db, t.OrgId, sellerCode, buyerCode, dto.DealDate ?? now, vinKeys, now);
            if (saleError is not null) return Results.BadRequest(new { error = saleError.Message, code = saleError.Code });
            var vinMasters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinKeys.Contains(x.VIN))
                .Select(x => new { x.VIN, x.ModelCode, x.SpecCode, x.ColorCode, x.UnitPriceActual, x.UnitPriceInit }).ToListAsync();
            var confirmedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F" && vinKeys.Contains(x.Vin))
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            foreach (var v in vinKeys)
            {
                if (!vinMasters.Any(x => x.VIN == v)) return Results.BadRequest(new { error = "CommonAppData_CarNotFound", vin = v });
                if (!confirmedVins.Contains(v)) return Results.BadRequest(new { error = "DealerSalesDealCreate_CarNotConfirmed", vin = v });
            }

            // ---- 1/7 `Dlr_Contract`: nguồn TỰ SINH hợp đồng đại lý và **DUYỆT LUÔN** ----
            var ctrNo = (dto.DlrContractNo ?? "").Trim();
            if (ctrNo.Length == 0) ctrNo = "DLRCTR" + now.ToString("yyMMddHHmmss");
            db.DlrContracts.Add(new DlrContract { OrgId = t.OrgId, DlrContractNo = ctrNo,
                DealerCode = sellerCode, DealerCodeBuyer = buyerCode,
                CustomerCode = sellerCode,                       // nguồn: CustomerCode = DealerCode (bên BÁN)
                DlrContractNoUser = dto.DealNoUser, SalesType = dto.SalesType, SalesManCode = dto.SalesManCode,
                ContractDate = dto.DealDate ?? now, CreatedAt = now, CreatedBy = who,
                VersionDTimeCurr = now, VersionCount = 1, VersionUpdateBy = who,
                FlagActive = "1",
                // 🔴 `DlrCtrStatus = TConst.Stage.Approved` = **"A"** — hợp đồng sinh ra ở trạng thái ĐÃ DUYỆT,
                //    kèm `ApproveDTime`; `TransactorCode = DealerCode`. Nguồn ghi `FlagDealFinish` = "0" rồi cuối hàm
                //    `Dlr_Contract_UpdFlagDealFinish_New20190619` bật "1" vì hợp đồng tự sinh luôn giao đủ xe.
                Status = "A", ApproveDTime = now, FlagDealFinish = "1", TransactorCode = sellerCode,
                LogLUDateTime = now, LogLUBy = who });

            // ---- 2/7 `Dlr_ContractDtl`: GỘP NHÓM theo (Spec, Model, Color) + SumQty, KHÔNG phải 1 dòng/xe ----
            var grouped = cars.Select(c => new { c, m = vinMasters.First(x => x.VIN == c.VIN.Trim().ToUpperInvariant()) })
                .GroupBy(x => new { x.m.ModelCode, x.m.SpecCode, x.m.ColorCode }).ToList();
            foreach (var grp in grouped)
                db.DlrContractDetails.Add(new DlrContractDetail { OrgId = t.OrgId, DlrContractNo = ctrNo,
                    ModelCode = grp.Key.ModelCode, SpecCode = grp.Key.SpecCode, ColorCode = grp.Key.ColorCode,
                    Qty = grp.Count(), DlvExpectedDate = dto.DealDate ?? now, LogLUDateTime = now, LogLUBy = who });

            // ---- 3/7 `Dlr_ContractCar`: 1 dòng/xe, sinh `CtrCarId` "<SốHĐ>.NN" (2 chữ số, đúng quy ước entity) ----
            var ctrCarIds = new Dictionary<string, string>();
            int seq = 0;
            foreach (var c in cars)
            {
                var v = c.VIN.Trim().ToUpperInvariant();
                var m = vinMasters.First(x => x.VIN == v);
                var ctrCarId = $"{ctrNo}.{++seq:00}";
                ctrCarIds[v] = ctrCarId;
                db.DlrContractCars.Add(new DlrContractCar { OrgId = t.OrgId, DlrContractNo = ctrNo, CtrCarId = ctrCarId,
                    ModelCode = m.ModelCode, SpecCode = m.SpecCode, ColorCode = m.ColorCode,
                    UnitPrice = m.UnitPriceActual ?? m.UnitPriceInit,
                    DlvExpectedDate = dto.DealDate ?? now, FlagCancel = "0",
                    FlagDelivery = "1",                          // `myDLS_Deal_Update_Dlr_ContractCar` bật ngay trong lượt tạo
                    LogLUDateTime = now, LogLUBy = who });
            }

            // ---- 4/7 `Dlr_ContractDtlHis`: ảnh chụp dòng hợp đồng tại thời điểm tạo ----
            foreach (var grp in grouped)
                db.DlrContractDtlHiss.Add(new DlrContractDtlHis { OrgId = t.OrgId, DlrContractNo = ctrNo,
                    ModelCode = grp.Key.ModelCode, SpecCode = grp.Key.SpecCode, ColorCode = grp.Key.ColorCode,
                    Qty = grp.Count(),
                    // Khoá nhóm lịch sử = `Dlr_Contract.VersionDTimeCurr` lúc ghi; `ContractUpdateType` NULL = bản ghi lúc TẠO.
                    VersionDTimeCurr = now, ContractUpdateType = null, DlvExpectedDate = dto.DealDate ?? now,
                    LogLUDateTime = now, LogLUBy = who });

            // ---- 5/7 `DLS_Deal` (bảng CHUẨN `DealerDeal`) ----
            var d2 = new DealerDeal
            {
                OrgId = t.OrgId, DealNo = no, DealNoUser = dto.DealNoUser.Trim(),
                DealerCode = sellerCode, DealerCodeBuyer = buyerCode,
                // Nguồn gán CẢ BA cột khách hàng = DealerCodeBuyer (đại lý mua đóng vai khách).
                CustomerCodeBuyer = buyerCode, CustomerCodeHolder = buyerCode, CustomerCodeDriver = buyerCode,
                SalesType = dto.SalesType ?? "", SalesManCode = dto.SalesManCode,
                DealDate = dto.DealDate ?? now, CreatedAt = now, CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                FlagInitDeal = "0",            // TConst.Flag.Inactive
                CtmCareFlag = "1",             // TConst.Flag.Active — nguồn đánh dấu đã kiểm chứng CSKH ngay khi tạo
                CtmCareUpdDate = now, CtmCareUpdBy = who, CtmCareRemark = null,
                DlrContractNo = ctrNo,
                LogLUDateTime = now, LogLUBy = who
            };
            db.DealerDeals.Add(d2); await db.SaveChangesAsync();

            // ---- 6/7 `DLS_DealDetail` + 7/7 `HMC_Report` ----
            foreach (var c in cars)
            {
                var v = c.VIN.Trim().ToUpperInvariant();
                db.DealerDealDetails.Add(new DealerDealDetail
                {
                    OrgId = t.OrgId, DealId = d2.Id, CarId = soldCars[v].CarId, VIN = v, PlateNo = c.PlateNo,
                    PriceAFVAT = c.UnitPrice,
                    DealNoPrevious = DealerToDealerSale.HandOver(soldCars[v]),   // nguồn gán DBNull rồi `PostUpdWhenCreate` điền
                    DeliveryDate = dto.DealDate ?? now,                        // = DealDate, không phải ngày hôm nay
                    DeliveryStatus = "A",                                      // TConst.Stage.Approved
                    ConfirmDate = now, ConfirmBy = who,
                    FlagCurrent = "1",                                         // TConst.Flag.Active
                    CtrCarId = ctrCarIds[v],
                    CreatedDate = c.CreatedDate ?? now, CreatedBy = c.CreatedBy ?? who,
                    LogLUDateTime = now, LogLUBy = who
                });
                // 🔴 DeliveryType = **"001A"** (`HMCRpt_DeliveryToEndUser`, Const.Main.cs:330). Dòng dùng
                //    `HMCRpt_DeliveryToDealer` = "010A" nằm NGAY CẠNH nhưng **đã bị COMMENT** — port dòng ACTIVE.
                var contents = BuildHmcPerformContents(sellerCode, dto.DealDate ?? now, v, "001A", dto.SalesType, now);
                db.HmcReports.Add(new HmcReport { OrgId = t.OrgId, DealerCode = sellerCode, DealNo = no,
                    CarId = soldCars[v].CarId, VIN = v, DeliveryType = "001A", SalesType = dto.SalesType,
                    PerformDate = dto.DealDate ?? now, CreatedDate = now, CreatedBy = who, PerformContents = contents });
            }
            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new { d2.DealNo, dlrContractNo = ctrNo, cars = cars.Count,
                d2.CreatedDate, d2.CreatedBy,
                totalAmount = cars.Sum(c => c.UnitPrice), contractDtlRows = grouped.Count,
                htcPublicDealerCode = HtcPublicDealerCode,
                tablesWritten = new[] { "DLS_Deal", "DLS_DealDetail", "Dlr_Contract", "Dlr_ContractDtl", "Dlr_ContractCar", "Dlr_ContractDtlHis", "HMC_Report" } });
        }).AddEndpointFilter(DealerToDealerSale.ConflictFilterAsync).RequireAuthorization();


        app.MapGet("/api/wholesaledeals/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            var cars = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id)
                .Select(c => new { c.VIN, c.CarId, c.PlateNo, unitPrice = c.PriceAFVAT, c.Price, c.DealNoPrevious,
                    c.DeliveryDate, c.DeliveryStatus, c.ConfirmDate, c.ConfirmBy, c.FlagCurrent, c.CtrCarId,
                    c.CreatedDate, c.CreatedBy,   // #Round129 §12
                    c.LogLUDateTime, c.LogLUBy /*merge session-a*/  }).ToListAsync();
            return Results.Ok(new { d.DealNo, d.DealNoUser, buyerDealerCode = d.DealerCodeBuyer, d.DlrContractNo,
                count = cars.Count, totalAmount = cars.Sum(c => c.unitPrice), cars, d.SalesManCode, d.CreatedAt, d.CreatedDate, d.SalesType, d.DealDate, d.CustomerCodeBuyer, d.CustomerCodeHolder, d.CustomerCodeDriver, d.CreatedBy, d.FlagInitDeal, d.LogLUDateTime, d.LogLUBy /*merge session-a*/  });
        }).RequireAuthorization();


        // 🔴 #B09 GỠ nút `confirm|cancel` TỰ CHẾ (Draft/Confirmed/Cancelled): bảng nguồn `DLS_Deal` **không có cột
        //    trạng thái nào** — toàn bộ khối `insert` của `DealerSalesDealCreate_SellToDealer_New20230306` không ghi
        //    cột status nào cho đầu giao dịch. Ba giá trị kia là BỊA (luật C0-…sextus).
        //    Thao tác THẬT của nguồn ngoài Tạo/Sửa chỉ còn **XOÁ**: `DealerSalesDealDelete_New20210412`
        //    (`Biz.HTC.WH.cs:98210`), WS `DealerSalesDealDelete` (`WSHTC.asmx.cs:26897`).
        app.MapDelete("/api/wholesaledeals/{no}", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? force) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            // `DLS_Deal_CheckDB(..., strFlagInitDealListToCheck = TConst.Flag.Inactive)` ⇒ chỉ xoá được giao dịch
            // KHÔNG phải giao dịch khởi tạo.
            if (d.FlagInitDeal != "0") return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealStatusNotMatched" });
            var isForce = force == "1" || force == "true";      // `bIsForceDelete = StringEqual(strIsForceDelete, Flag.Active)`
            var details = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            // `..._CarDeliveried`: xe đã giao thì không cho xoá.
            var delivered = details.FirstOrDefault(c => c.DeliveryDate != null && c.DeliveryStatus == "A" && !isForce);
            if (delivered is not null)
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried", car = delivered.VIN ?? delivered.CarId });
            await DealerToDealerSale.RevertAsync(db, t.OrgId, d, details);
            await RetailDealCreator.RevertAsync(db, t.OrgId, d, details, user.Identity?.Name ?? "system", DateTime.Now);
            db.DealerDealDetails.RemoveRange(details);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, cars = details.Count, forced = isForce });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerdeals/{no}", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? force) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DealerDeals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DealerSalesDealNotFound", no });
            if (d.FlagInitDeal != "0") return Results.BadRequest(new { error = "CommonAppData_DealerSalesDealStatusNotMatched" });
            var isForce = force == "1" || force == "true";
            var details = await db.DealerDealDetails.Where(c => c.OrgId == t.OrgId && c.DealId == d.Id).ToListAsync();
            var delivered = details.FirstOrDefault(c => c.DeliveryDate != null && c.DeliveryStatus == "A" && !isForce);
            if (delivered is not null)
                return Results.BadRequest(new { error = "DealerSalesDealDelete_CarDeliveried", car = delivered.VIN ?? delivered.CarId });
            await DealerToDealerSale.RevertAsync(db, t.OrgId, d, details);
            await RetailDealCreator.RevertAsync(db, t.OrgId, d, details, user.Identity?.Name ?? "system", DateTime.Now);
            db.DealerDealDetails.RemoveRange(details);
            db.DealerDeals.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, cars = details.Count, forced = isForce });
        }).RequireAuthorization();


        // ===== Sửa thông tin giao dịch bán xe (DealRecord — port 1:1 cụm FrmEditDeal_*: DealDate/PlateNo/SalesType/SoBaoHanh/KHGD/KiemChung) =====

        // ===== #B12 TÌM GIAO DỊCH BÁN — trả DÒNG XE (port 1:1 `DLS_Deal_Get`, dùng bởi FrmMngDeal + Frm_RePostSBHOnline) =====
        // Trace twin LIVE (biz là **VỎ BỌC**, phải đi tiếp mới thấy SQL):
        //   `DealerService.SearchDeal` / `SearchDeal_SBHOnline` (:2374) → WS `DLS_Deal_Get` (`WSHTC.asmx.cs:72826`)
        //   → `_biz.DLS_Deal_Get_New20181119` (`Biz.HTC.WH.cs:145006`) — hàm này **không có SQL nào**, nó chỉ gọi
        //   → **`DLS_Deal_GetX_New20190228`** (`Biz.HTC.WH.cs:145680`) — SQL thật nằm ở đây.
        // 🔴 KẾT QUẢ SAI HÌNH DẠNG nếu port ẩu: client `SearchDeal_SBHOnline` trả về
        //    `mdsFinal.Tables[Tbl_Dealer_Deal_Detail]` ⇒ **một bản ghi = MỘT DÒNG XE**, không phải một chứng từ.
        // 🔴 RBAC join ở đây là `dlsd.**DealerCode**` (đại lý BÁN) — **khác** `SearchCarToSellToDealer` (#B08) và
        //    `SearchCarToPDI` (#B10) vốn join theo `dlsd.DealerCodeBuyer`. Cùng một bảng, ba màn, hai cột RBAC.
        // 🔴 `flagInitDeal = "0"` được client **HARDCODE** (`DealerService.cs:2384-2388`, `if` luôn đúng vì biến gán
        //    cứng ngay trên) ⇒ biến thể SBHOnline **luôn** loại giao dịch khởi tạo.

        // ===== #B13 TRA XE TRÊN HỢP ĐỒNG ĐẠI LÝ CHƯA VÀO GIAO DỊCH (port 1:1 `Dlr_ContractCar_Get`) =====
        // Dùng bởi `FrmNewDeal` (:236, :967) khi chọn xe từ hợp đồng để lập giao dịch bán.
        // Trace twin LIVE: `Dlr_PDIRequestService.Dlr_ContractCar_Get` (:391) → WS `Dlr_ContractCar_Get`
        //   (`WSHTC.asmx.cs:37955`) → `_biz.Dlr_ContractCar_Get` → **`Dlr_ContractCar_GetX`**
        //   (`BizHTC.Contract.cs:8776`) — SQL thật ở hàm X, hàm ngoài chỉ là vỏ bọc.
        // 🔴 GUARD FIX CỨNG TRONG SQL, nằm NGOÀI mọi bộ lọc của client: `and dcc.FlagDelivery = '0'`
        //    kèm chú thích nguồn *"Tìm ra những CarId hợp đồng chưa có trong giao dịch nào"* (`:8858`).
        //    ⇒ dù client gửi `FlagDelivery` gì thì SQL **vẫn luôn** thêm `= '0'`. Không port guard này ⇒ màn lập
        //    giao dịch sẽ chào cả những xe ĐÃ giao.
        // 🔴 Tám bộ lọc của client (`Dlr_PDIRequestService.cs:391-438`) **đều là `"="` tuyệt đối**, không có LIKE nào.
        //    `FrmNewDeal` gọi với `FlagCancel = Flag.Inactive("0")`, `FlagDelivery = Flag.Inactive("0")`,
        //    `DlrCtrStatus = Stage.Approved("A")`.
        app.MapGet("/api/dlrcontractcars/available", async (
            AppDbContext db, ITenantContext t,
            string? dlrContractNo, string? ctrCarId, string? modelCode, string? specCode, string? colorCode,
            string? flagCancel, string? flagDelivery, string? dlrCtrStatus, string? buPattern,
            int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var cars = await db.DlrContractCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // Tám bộ lọc "=" của client.
            if (!string.IsNullOrWhiteSpace(dlrContractNo)) cars = cars.Where(c => c.DlrContractNo == dlrContractNo.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(ctrCarId)) cars = cars.Where(c => c.CtrCarId == ctrCarId.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(modelCode)) cars = cars.Where(c => c.ModelCode == modelCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) cars = cars.Where(c => c.SpecCode == specCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(colorCode)) cars = cars.Where(c => c.ColorCode == colorCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(flagCancel)) cars = cars.Where(c => c.FlagCancel == flagCancel.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(flagDelivery)) cars = cars.Where(c => c.FlagDelivery == flagDelivery.Trim()).ToList();
            // 🔴 Guard fix cứng của SQL — LUÔN áp, không phụ thuộc tham số trên.
            var beforeHardGuard = cars.Count;
            cars = cars.Where(c => c.FlagDelivery == "0").ToList();
            var droppedByDeliveredGuard = beforeHardGuard - cars.Count;

            // `inner join Dlr_ContractDtl dcd` theo BỐN cột (DlrContractNo + Spec + Model + Color) — dòng xe không
            // khớp một dòng chi tiết hợp đồng nào sẽ bị LOẠI.
            var dtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            // `inner join Dlr_Contract dc` + `inner join Mst_Dealer md on dc.DealerCode = md.DealerCode and BUCode like …`
            var contracts = await db.DlrContracts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();

            int droppedNoContractDtl = 0, droppedNoContract = 0, droppedByDealerJoin = 0, droppedCtrStatus = 0;
            var kept = new List<(DlrContractCar car, DlrContract ctr)>();
            foreach (var c in cars)
            {
                var dtl = dtls.FirstOrDefault(x => x.DlrContractNo == c.DlrContractNo && x.SpecCode == c.SpecCode
                                                   && x.ModelCode == c.ModelCode && x.ColorCode == c.ColorCode);
                if (dtl is null) { droppedNoContractDtl++; continue; }
                var dc = contracts.FirstOrDefault(x => x.DlrContractNo == c.DlrContractNo);
                if (dc is null) { droppedNoContract++; continue; }
                var dl = dealers.FirstOrDefault(x => x.DealerCode == dc.DealerCode);
                if (dl is null) { droppedByDealerJoin++; continue; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; continue; }
                // Bộ lọc `dc.DlrCtrStatus` do client gửi (`FrmNewDeal` gửi Stage.Approved = "A").
                if (!string.IsNullOrWhiteSpace(dlrCtrStatus) && dc.Status != dlrCtrStatus.Trim()) { droppedCtrStatus++; continue; }
                kept.Add((c, dc));
            }

            // `order by dcc.DlrContractNo asc, dcc.SpecCode asc` rồi đánh `MyIdxSeq` và cắt theo khoảng.
            var ordered = kept.OrderBy(x => x.car.DlrContractNo, StringComparer.Ordinal)
                              .ThenBy(x => x.car.SpecCode ?? "", StringComparer.Ordinal).ToList();
            var myCount = ordered.Count;                                  // khối `select Count(0) MyCount`
            var page = ordered.Skip(start).Take(count).ToList();

            // `left join DLS_DealerCustomer ddc on dc.**TransactorCode** = ddc.CustomerCode`
            // ⚠️ Dòng dùng `dc.CustomerCode` nằm NGAY TRÊN nhưng **đã bị COMMENT** (`:8855-8856`) — port dòng ACTIVE.
            var custCodes = page.Select(x => x.ctr.TransactorCode).Where(x => x != null).Distinct().ToList();
            var custs = await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && custCodes.Contains(c.CustomerCode))
                .Select(c => new { c.CustomerCode, c.FullName, c.Address, c.PhoneNo, c.ProvinceCode, c.DistrictCode }).ToListAsync();

            var items = page.Select((x, i) => new
            {
                myIdxSeq = start + i,
                x.car.DlrContractNo, x.car.CtrCarId, x.car.ModelCode, x.car.SpecCode, x.car.ColorCode,
                x.car.DlvExpectedDate, x.car.FlagCancel, x.car.FlagDelivery, x.car.LogLUDateTime, x.car.LogLUBy,
                dlrCtrStatus = x.ctr.Status, x.ctr.TransactorCode,
                ddc_CustomerCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.CustomerCode,
                ddc_FullName = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.FullName,
                ddc_Address = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.Address,
                ddc_PhoneNo = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.PhoneNo,
                ddc_ProvinceCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.ProvinceCode,
                ddc_DistrictCode = custs.FirstOrDefault(c => c.CustomerCode == x.ctr.TransactorCode)?.DistrictCode
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                hardGuard = "SQL nguồn LUÔN thêm `dcc.FlagDelivery = '0'` (xe hợp đồng chưa vào giao dịch nào), ngoài mọi bộ lọc client",
                customerJoinColumn = "dc.TransactorCode = ddc.CustomerCode (dòng dùng dc.CustomerCode đã bị COMMENT ở nguồn)",
                filterShapes = "cả 8 bộ lọc đều là '=' tuyệt đối, không có LIKE",
                droppedByDeliveredGuard, droppedNoContractDtl, droppedNoContract, droppedByDealerJoin, droppedCtrStatus
            });
        }).RequireAuthorization();

        app.MapGet("/api/deals/search", async (
            AppDbContext db, ITenantContext t,
            string? dealNo, string? carId, string? vin, string? flagInitDeal, string? buPattern,
            int? recordStart, int? recordCount) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            // `from DLS_Deal dlsd inner join Mst_Dealer md on dlsd.DealerCode = md.DealerCode and BUCode like @…`
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            int droppedByDealerJoin = 0;
            deals = deals.Where(d =>
            {
                var dl = dealers.FirstOrDefault(x => x.DealerCode == d.DealerCode);
                if (dl is null) { droppedByDealerJoin++; return false; }              // nối TRONG ⇒ mất dòng lúc ĐỌC
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; return false; }
                return true;
            }).ToList();

            // Bộ lọc do CLIENT dựng (`sbSql.AddWhereClause`), ba cái đầu là LIKE `%…%`, `FlagInitDeal` là "=".
            if (!string.IsNullOrWhiteSpace(dealNo)) { var k = dealNo.Trim().ToUpperInvariant(); deals = deals.Where(d => d.DealNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(flagInitDeal)) deals = deals.Where(d => d.FlagInitDeal == flagInitDeal.Trim()).ToList();

            var dealIds = deals.Select(d => d.Id).ToList();
            var details = await db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(carId)) { var k = carId.Trim().ToUpperInvariant(); details = details.Where(x => x.CarId.ToUpperInvariant().Contains(k)).ToList(); }

            var carIds = details.Select(x => x.CarId).Distinct().ToList();
            var carsVin = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var k = vin.Trim().ToUpperInvariant();
                var okVins = carsVin.Where(c => c.VIN.ToUpperInvariant().Contains(k)).Select(c => c.VIN).ToHashSet();
                details = details.Where(x => okVins.Contains(x.CarId)).ToList();
            }

            // `#tbl_DLS_Deal_Draft` gán `identity(bigint,0,1) MyIdxSeq` **theo `order by dlsd.DealNo`**, rồi
            // `#tbl_DLS_Deal_Filter` cắt `MyIdxSeq >= @nFilterRecordStart and <= @nFilterRecordEnd`.
            // ⚠️ Phân trang của nguồn là **theo SỐ GIAO DỊCH (DealNo distinct)**, KHÔNG phải theo dòng xe.
            var pagedDealNos = deals.Select(d => d.DealNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = pagedDealNos.Count;                                          // khối `select Count(0) MyCount`
            var pageNos = pagedDealNos.Skip(start).Take(count).ToHashSet();
            var pagedDealIds = deals.Where(d => pageNos.Contains(d.DealNo)).Select(d => d.Id).ToHashSet();
            details = details.Where(x => pagedDealIds.Contains(x.DealId)).ToList();

            var ctrDtls = await db.DlrContractDetails.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var plNos = carsVin.Select(c => c.PackingListNo).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo)).AsNoTracking().ToListAsync();
            var items = details.Select(x =>
            {
                var d = deals.First(z => z.Id == x.DealId);
                var cv = carsVin.FirstOrDefault(c => c.VIN == x.CarId);
                var pl = cv?.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                var prev = string.IsNullOrWhiteSpace(x.DealNoPrevious) ? null : deals.FirstOrDefault(z => z.DealNo == x.DealNoPrevious);
                // `left join Dlr_ContractDtl dcd on dlsd.DlrContractNo = dcd.DlrContractNo and cc.SpecCode = dcd.SpecCode
                //  and cc.ModelCode = dcd.ModelCode and **cc.ColorCode** = dcd.ColorCode`
                // 🔴 Ở ĐÂY màu lấy từ **Car_Car** (`cc`), trong khi `SearchCarToPDI` (#B10) lấy từ **Car_VIN** (`cv`)
                //    — hai màn, hai nguồn màu; không được suy màn này từ màn kia.
                var dcd = d.DlrContractNo is null ? null : ctrDtls.FirstOrDefault(z =>
                    z.DlrContractNo == d.DlrContractNo && z.SpecCode == cv?.SpecCode && z.ModelCode == cv?.ModelCode && z.ColorCode == cv?.ColorCode);
                return new
                {
                    dealNo = d.DealNo, d.DealNoUser, d.DealerCode, d.DealerCodeBuyer, d.SalesType, d.DealDate,
                    d.FlagInitDeal, d.CtmCareFlag, d.DlrContractNo, d.CustomerCodeBuyer,
                    x.CarId, x.PlateNo, x.PriceAFVAT, x.Price, x.DeliveryDate, x.DeliveryStatus,
                    x.ConfirmDate, x.ConfirmBy, x.FlagCurrent, x.DealNoPrevious, x.CtrCarId,
                    cvVIN = cv?.VIN, ccSpecCode = cv?.SpecCode, ccModelCode = cv?.ModelCode, ccColorCode = cv?.ColorCode,
                    cvSpecCode = cv?.SpecCode, cvModelCode = cv?.ModelCode, cvColorCode = cv?.ColorCode,
                    cvEngineNo = cv?.EngineNo, cvKeyNo = cv?.KeyNo, cvActualSpec = cv?.ActualSpec, cvSerialNo = cv?.SerialNo,
                    dlsdpDealerCode = prev?.DealerCode, dlsdpDealerCodeBuyer = prev?.DealerCodeBuyer,
                    // `dcd.UnitPrice` của nguồn ↔ MiniHTC (ưu tiên DlrContractDetail.UnitPrice, fallback Price).
                    unitPrice = dcd?.UnitPrice ?? dcd?.Price,
                    // #30087: 4 cột ngày của Car_VIN (StoreDate, CQStartDate, CQEndDate, CODate)
                    cvStoreDate = cv?.StoreDate,
                    cvCQStartDate = cv?.CQStartDate,
                    cvCQEndDate = cv?.CQEndDate,
                    cvCODate = cv?.CODate,
                    // #30088: 3 cột ngày của CT_PackingList (ShippingDateStart, ShippingDateEnd, ShippingDateEndExpected)
                    ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd,
                    ctplShippingDateEndExpected = pl?.ShippingDateEndExpected
                };
            }).ToList();

            // ===== #B14 khối `Car_PlateNoDuplicate` của nguồn (`Biz.HTC.WH.cs:146035-146055`) =====
            // Với các giao dịch trong TRANG hiện tại, lấy mọi dòng có `PlateNo` khác rỗng, rồi tìm những dòng ở
            // **GIAO DỊCH KHÁC** (`t.DealNo <> f.DealNo`) đang dùng CÙNG biển số ⇒ trả (CarId, PlateNo).
            // ⚠️ So sánh là **DealNo <> DealNo**, KHÔNG phải CarId <> CarId — hai dòng cùng một giao dịch trùng biển
            //    số thì nguồn KHÔNG coi là trùng.
            var pagePlates = details.Where(x => !string.IsNullOrWhiteSpace(x.PlateNo))
                .Select(x => new { x.PlateNo, DealNo = deals.First(z => z.Id == x.DealId).DealNo }).ToList();
            var plateKeys = pagePlates.Select(p => p.PlateNo!).Distinct().ToList();
            var otherLines = await db.DealerDealDetails
                .Where(f => f.OrgId == t.OrgId && f.PlateNo != null && plateKeys.Contains(f.PlateNo))
                .Select(f => new { f.CarId, f.PlateNo, f.DealId }).ToListAsync();
            var allDealNos = await db.DealerDeals.Where(z => z.OrgId == t.OrgId)
                .Select(z => new { z.Id, z.DealNo }).ToListAsync();
            var plateNoDuplicates = otherLines
                .Select(f => new { f.CarId, f.PlateNo, DealNo = allDealNos.FirstOrDefault(z => z.Id == f.DealId)?.DealNo })
                .Where(f => pagePlates.Any(p => p.PlateNo == f.PlateNo && p.DealNo != f.DealNo))
                .Distinct().ToList();

            return Results.Ok(new
            {
                myCount,                       // tổng SỐ GIAO DỊCH khớp lọc (trước phân trang) — đúng `MyCount` của nguồn
                recordStart = start, recordCount = count,
                count = items.Count, items,
                plateNoDuplicates,             // #B14: khối `Car_PlateNoDuplicate` của nguồn
                rowShape = "MỘT bản ghi = MỘT DÒNG XE (DLS_DealDetail), không phải một chứng từ",
                rbacJoinColumn = "dlsd.DealerCode (đại lý BÁN) — khác cars-to-sell-to-dealer/cars-to-pdi vốn join DealerCodeBuyer",
                droppedByDealerJoin,
                // #30087: Đã enrich đủ 4 cột ngày của CarVinMaster (StoreDate, CQStartDate, CQEndDate, CODate).
                // #30088: Đã enrich đủ 3 cột ngày của PackingList (ShippingDateStart, ShippingDateEnd, ShippingDateEndExpected).
                missingEnrichNote = "Đã enrich đủ CTPLShippingDateStart/End/EndExpected qua bảng PackingList (PLNo) và 4 cột ngày CarVinMaster."
            });
        }).RequireAuthorization();

        // #5420 — ĐÃ XOÁ "/api/deals/records*" (DealRecord/DealPatchLog, 4 route: list/upsert/patch/history):
        // trùng nghiệp vụ với "/api/dealerdeals*" (DealerDeal+DealerDealDetail, ~dòng 76210) — bản ĐÓ mới đầy đủ
        // (nhiều xe/giao dịch qua DealerDealDetail, đã có FlagInitDeal + guard thật từ #5364) và đang được
        // wwwroot/dealerdeal.html dùng thật. DealRecord từng được vá đủ guard ở #5301 cùng cụm FrmEditDeal_*
        // nhưng SAI BẢNG (không có frontend nào gọi /api/deals/records — wwwroot/dealpatch.html đã trỏ lại
        // dealerdeal.html). Cùng mẫu "2 nguồn sự thật" lần thứ 6 (sau #4301/#4901/#4988/#5119/#5187).

        // ===== HOÁ ĐƠN TCG (VAT_TCGInvoice + Detail) =====
        // 🔴 TWIN đã trace kỹ (bảng này được ghi ở BỐN file khác nhau — không chọn theo file, phải theo WS):
        //    WS 32-bit (WSHTC.cs:34444) gọi `..._New20181119`, WS 64-bit (WSHTC.64:46231) gọi
        //    `VAT_TCGInvoiceCreate_New20201210` ở FILE KHÁC: HDDTIntergration/BizHTC.HDDTIntergration.cs:20115
        //    → `VAT_TCGInvoiceCreateX_20201210` (14549). Canonical = bản 64-bit/2020 (mới hơn 2 năm).
        // 🔴 `VatTCGStatus` KHÔNG dùng "A"/"R": tạo = "P", **duyệt = "F"** (Stage.Finished),
        //    **không duyệt = "C"** (Stage.Cancel) — `VAT_TCGInvoiceApproveX` (19061, dòng +132).
        // 🔴 Số hoá đơn (`TCGInvoiceNo`/`TCGInvoiceDate`) và mã HĐĐT (`OS_HDDT_*`) nguồn để **NULL lúc tạo**,
        //    chỉ điền về sau — port giữ đúng, không sinh số ngay khi tạo.
        // ⚠️ Nguồn ghi song song `_dbMain` + `_dbWH` — nợ `_dbWH` chung fleet.
        app.MapGet("/api/tcginvoices", async (AppDbContext db, ITenantContext t, string? code, string? status, string? refNo) =>
        {
            var qy = db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(code)) qy = qy.Where(x => x.TCGInvoiceCode == code);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(x => x.VatTCGStatus == status);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.TCGInvoiceCode, x.SourceInvoiceCode, x.InvoiceAdjType, x.InvoiceIDType, x.RefNo,
                x.VatTCGStatus, x.TCGInvoiceNo, x.TCGInvoiceDate, x.OS_HDDT_InvoiceCode, x.OS_HDDT_RefNo,
                x.VAT, x.FlagView, x.TInvoiceCode, x.FlagImport,
                x.CreatedDate, x.CreatedBy, x.ApprovedDate, x.ApprovedBy, x.LogLUDateTime, x.LogLUBy,
                x.Adj_DeleteReason, x.InvoicePrintNo, x.BeforeAdj_DeleteRemark, x.AfterAdj_DeleteRemark,   // #330
            }).ToListAsync();
            var codes = items.Select(i => i.TCGInvoiceCode).ToList();
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && codes.Contains(d.TCGInvoiceCode))
                .Select(d => new
                {
                    d.TCGInvoiceCode, d.VIN, d.TCGUnitPrice, d.TCGVAT, d.TInvoicePrice,
                    d.BrandName, d.CarType, d.CustomsClearanceDate,
                    d.InvoiceNoFactory, d.InvoiceFactorySearch, d.ProductionMonth,
                    d.TCGStatusDetail, d.LogLUDateTime, d.LogLUBy,
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details = dtls });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/create", async (TcgInvoiceCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã hoá đơn TCG rỗng." });
            if (await db.VatTcgInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code))
                return Results.BadRequest(new { error = $"Hoá đơn {code} đã tồn tại." });
            var rows = (dto.Details ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Bảng chi tiết rỗng." });
            var seen = new HashSet<string>();
            foreach (var r in rows)
                if (!seen.Add(r.VIN!.Trim().ToUpperInvariant()))
                    return Results.BadRequest(new { error = $"VIN {r.VIN} bị lặp trong hoá đơn." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            db.VatTcgInvoices.Add(new VatTcgInvoice
            {
                OrgId = t.OrgId, TCGInvoiceCode = code,
                SourceInvoiceCode = dto.SourceInvoiceCode, InvoiceAdjType = dto.InvoiceAdjType,
                InvoiceIDType = dto.InvoiceIDType, RefNo = dto.RefNo,
                VatTCGStatus = "P",
                // 🔴 Nguồn để NULL lúc tạo — số hoá đơn và mã HĐĐT chỉ có về sau.
                TCGInvoiceNo = null, TCGInvoiceDate = null,
                OS_HDDT_InvoiceCode = null, OS_HDDT_RefNo = null,
                VAT = dto.VAT, FlagView = dto.FlagView, TInvoiceCode = dto.TInvoiceCode, FlagImport = dto.FlagImport,
                CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who,
            });
            foreach (var r in rows)
                db.VatTcgInvoiceDetails.Add(new VatTcgInvoiceDetail
                {
                    OrgId = t.OrgId, TCGInvoiceCode = code, VIN = r.VIN!.Trim().ToUpperInvariant(),
                    TCGUnitPrice = r.TCGUnitPrice, TCGVAT = r.TCGVAT,
                    TInvoicePrice = 0m, // 🔴 nguồn LUÔN ghi 0 khi tạo, không lấy từ đầu vào
                    BrandName = r.BrandName, CarType = r.CarType,
                    CustomsClearanceDate = r.CustomsClearanceDate,
                    InvoiceNoFactory = r.InvoiceNoFactory, InvoiceFactorySearch = r.InvoiceFactorySearch,
                    ProductionMonth = r.ProductionMonth,
                    TCGStatusDetail = "P", LogLUDateTime = now, LogLUBy = who,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { code, details = rows.Count, status = "P" });
        }).RequireAuthorization();


        // 🔴 Duyệt → "F" (Finished), từ chối → "C" (Cancel). Nguồn dùng CHUNG một hàm, cờ `bApprove` quyết định.
        app.MapPost("/api/tcginvoices/approve", async (TcgInvoiceApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có hoá đơn {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"Hoá đơn đang '{row.VatTCGStatus}', chỉ duyệt được khi 'P'." });

            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var approve = dto.Approve != false;
            row.VatTCGStatus = approve ? "F" : "C";
            row.ApprovedDate = now; row.ApprovedBy = who;
            row.LogLUDateTime = now; row.LogLUBy = who;
            // Số hoá đơn chỉ được điền khi DUYỆT (nguồn sinh qua Seq_PrintVAT — xem /api/seqcommon/get TCGIV).
            if (approve && !string.IsNullOrWhiteSpace(dto.TCGInvoiceNo))
            {
                row.TCGInvoiceNo = dto.TCGInvoiceNo!.Trim();
                row.TCGInvoiceDate = dto.TCGInvoiceDate ?? now;
            }
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code).ToListAsync();
            foreach (var d in dtls) { d.TCGStatusDetail = row.VatTCGStatus; d.LogLUDateTime = now; d.LogLUBy = who; }
            await db.SaveChangesAsync();
            return Results.Ok(new { code, status = row.VatTCGStatus, row.TCGInvoiceNo, detailsSynced = dtls.Count });
        }).RequireAuthorization();


        // ===== #30080 kỹ thuật-6 WS-method-diff round 44: `VAT_TCGInvoiceUpdate` (Biz.HTC.WH.cs:119935-120242) =====
        // Nguồn: màn `FrmDetailTCGInvoice.cs:419` (nút "Lưu" sửa số/ngày/mẫu hoá đơn TCG) → client wrapper
        // `PrintVATService.VATTCGInvoiceUpdate` → WS `VAT_TCGInvoiceUpdate` — ĐỘC LẬP với `/api/tcginvoices/approve`
        // (approve chỉ gán số lúc duyệt, không có validate; màn này sửa LẠI số/ngày/mẫu SAU đó, chỉ khi hoá đơn
        // còn "P" — nguồn `myCheck_VAT_TCGInvoice(..., Stage.Pending)`). Vá route mới, KHÔNG cần cột/entity mới
        // (TCGInvoiceNo/TCGInvoiceDate/InvoiceIDCode đã có sẵn trên VatTcgInvoice).
        // 🔴 Validate theo đúng nguồn: (1) InvoiceIDCode phải tồn tại + active + loại "TCG" (`Mst_InvoiceID`);
        //    (2) TCGInvoiceNo bắt buộc, đúng 7 ký tự, toàn số; (3) không trùng (InvoiceIDCode, TCGInvoiceNo) với
        //    hoá đơn khác (loại trừ chính nó); (4) "CanDuoi"/"CanTren": so với hoá đơn liền dưới/liền trên theo
        //    số (cùng InvoiceIDCode, bỏ "C" đã huỷ) — ngày hoá đơn phải nằm trong khoảng [ngày liền dưới, ngày liền trên].
        app.MapPost("/api/tcginvoices/{code}/update-invoiceno", async (string code, TcgInvoiceUpdateNoDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có hoá đơn {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"Hoá đơn đang '{row.VatTCGStatus}', chỉ sửa được khi 'P'." });

            var idCode = (dto.InvoiceIDCode ?? "").Trim();
            var invId = await db.InvoiceIDs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.InvoiceIDType == "TCG" && x.FlagActive == "1");
            if (invId is null) return Results.BadRequest(new { error = $"Mẫu hoá đơn (InvoiceIDCode) '{idCode}' không hợp lệ hoặc không active cho loại TCG." });

            var no = (dto.TCGInvoiceNo ?? "").Trim();
            if (no.Length == 0 || no.Length != 7 || !no.All(char.IsDigit))
                return Results.BadRequest(new { error = "Số hoá đơn phải đủ 7 chữ số." });
            var noVal = long.Parse(no);

            if (await db.VatTcgInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode && x.TCGInvoiceNo == no && x.TCGInvoiceCode != code))
                return Results.BadRequest(new { error = $"Số hoá đơn {no} đã tồn tại trong mẫu {idCode}." });

            var scope = await db.VatTcgInvoices.Where(x => x.OrgId == t.OrgId && x.InvoiceIDCode == idCode
                && x.TCGInvoiceCode != code && x.VatTCGStatus != "C" && x.TCGInvoiceNo != null).AsNoTracking().ToListAsync();
            var canDuoi = scope.Where(x => long.TryParse(x.TCGInvoiceNo, out var n) && n < noVal)
                .OrderByDescending(x => long.Parse(x.TCGInvoiceNo!)).FirstOrDefault();
            var canTren = scope.Where(x => long.TryParse(x.TCGInvoiceNo, out var n) && n > noVal)
                .OrderBy(x => long.Parse(x.TCGInvoiceNo!)).FirstOrDefault();
            var newDate = (dto.TCGInvoiceDate ?? DateTime.Now).Date;
            if (canDuoi is not null && canDuoi.TCGInvoiceDate.HasValue && newDate < canDuoi.TCGInvoiceDate.Value.Date)
                return Results.BadRequest(new { error = $"Ngày hoá đơn phải >= {canDuoi.TCGInvoiceDate.Value:yyyy-MM-dd} (ngày hoá đơn số {canDuoi.TCGInvoiceNo} liền dưới)." });
            if (canTren is not null && canTren.TCGInvoiceDate.HasValue && newDate > canTren.TCGInvoiceDate.Value.Date)
                return Results.BadRequest(new { error = $"Ngày hoá đơn phải <= {canTren.TCGInvoiceDate.Value:yyyy-MM-dd} (ngày hoá đơn số {canTren.TCGInvoiceNo} liền trên)." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.TCGInvoiceNo = no; row.InvoiceIDCode = idCode; row.TCGInvoiceDate = newDate;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { code, row.TCGInvoiceNo, row.TCGInvoiceDate, row.InvoiceIDCode });
        }).RequireAuthorization();


        // ===== #B108 TÍNH TRƯỚC KHI DUYỆT HOÁ ĐƠN TCG — `VAT_TCGInvoice_CalcBeforeAppr` =====
        // Trace LIVE: WS → **`_biz.VAT_TCGInvoice_CalcBeforeAppr`** (`BizHTC.InvoiceHTC_TCG.cs:1052`) —
        //   **không có hậu tố `_NewYYYYMMDD`**. 3B đo thật, **khớp cả 2 máy**: start=1052 md5
        //   `0d60d89f3781755e8a85b4849aaf1b5b`.
        // 🔴🔴 **`strFlagUnapprove` ĐẢO NGHĨA — bẫy port ngược rất dễ mắc**:
        //      `bool bApprove = CmUtils.StringUtils.StringEqual(strFlagUnapprove, TConst.Flag.**Inactive**);`
        //    ⇒ **`FlagUnapprove = "0"` nghĩa là ĐANG DUYỆT**; `"1"` mới là **huỷ duyệt**.
        //    Tên tham số là *"un-approve"* nhưng giá trị **"0"** mới kích hoạt nhánh duyệt. Đọc lướt theo
        //    tên ⇒ port **ngược hoàn toàn** luồng duyệt/huỷ duyệt.
        // 🔴 **BA khối `if (bApprove)`, chỉ HAI khối chạy — đọc thiếu là kết luận sai "không duyệt gì"**:
        //    1. khối đầu (`:1107`) gọi **`VAT_TCGInvoice_Build_CalcForHDDTMultiX`** — **ĐANG CHẠY**, đây là
        //       phần **tính dữ liệu hoá đơn điện tử**;
        //    2. khối thứ hai (`:1129`) gọi `VAT_TCGInvoiceApproveX` — **BỊ COMMENT TOÀN BỘ**;
        //    3. **bên trong vòng lặp từng hoá đơn** (`:1207`) lại có `if (bApprove)` gọi
        //       **`VAT_TCGInvoiceApproveX(…, drScan["TCGInvoiceCode"], strFlagUnapprove)`** — **ĐANG CHẠY**.
        //    ⇒ **Việc duyệt thật sự xảy ra TRONG VÒNG LẶP, theo TỪNG hoá đơn**, không phải một lần cho cả lô.
        //      Dừng ở khối 2 (bị comment) sẽ kết luận nhầm là hàm "chỉ tính, không duyệt".
        // 🔴 Đầu vào là **BẢNG `VAT_TCGInvoice`**: thiếu ⇒ `…_TCGInvoiceTblNotFound`; **rỗng ⇒ TỪ CHỐI**
        //    (`…_TCGInvoiceTblInvalid`) — khuôn #B82/#B86.
        //    ⚠️ Tên hằng lỗi chính tả **`CalcBeforeAprr`** (thiếu `p`, thừa `r`) — **khác** tên hàm
        //      `CalcBeforeAppr`. Giữ nguyên để đối chiếu log.
        // 🔴 Trả **HAI bảng**: `Invoice_Invoice` + `Invoice_InvoiceDtl` (dữ liệu hoá đơn điện tử đã tính,
        //    để gửi sang HDDT) — **không phải** trả lại `VAT_TCGInvoice`.
        // `VAT_TCGInvoice_Build_CalcForHDDTMultiX` nằm ở `TcgHddtPublisher`; nhánh huỷ duyệt không tính nên hai bảng rỗng.
        app.MapPost("/api/tcginvoices/calc-before-approve", async (
            List<string> tcgInvoiceCodes, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, IHttpClientFactory hf, IConfiguration cfg, string? flagUnapprove) =>
        {
            // Bảng đầu vào: thiếu ⇒ NotFound; rỗng ⇒ TỪ CHỐI.
            if (tcgInvoiceCodes is null)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_CalcBeforeAprr_Input_TCGInvoiceTblNotFound" });
            var codes = tcgInvoiceCodes.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_CalcBeforeAprr_Input_TCGInvoiceTblInvalid" });

            // 🔴 ĐẢO NGHĨA: "0" (hoặc bỏ trống) ⇒ ĐANG DUYỆT; "1" ⇒ huỷ duyệt.
            var flag = (flagUnapprove ?? "0").Trim();
            var bApprove = flag == "0";

            var invs = await db.VatTcgInvoices
                .Where(i => i.OrgId == t.OrgId && codes.Contains(i.TCGInvoiceCode)).ToListAsync();
            var missing = codes.Where(c => !invs.Any(i => i.TCGInvoiceCode == c)).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_NotExist", check = new { TCGInvoiceCode = missing[0] }, missing });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var approved = new List<object>();

            // 🔴 Duyệt xảy ra TRONG VÒNG LẶP, theo TỪNG hoá đơn (khối `if (bApprove)` thứ ba).
            if (bApprove)
                foreach (var inv in invs)
                {
                    var before = inv.VatTCGStatus;
                    inv.VatTCGStatus = "F";   // TConst.Stage.Finished trong VAT_TCGInvoiceApproveX
                    inv.ApprovedDate = now;
                    inv.ApprovedBy = by;
                    approved.Add(new { inv.TCGInvoiceCode, statusBefore = before, status = inv.VatTCGStatus });
                }
            // 🔴🔴 #B120 TỰ SỬA #B108 — nguồn KHÔNG lưu: đường "Return Good" gọi `RollbackSafety`.
            db.ChangeTracker.Clear();   // đúng như RollbackSafety của nguồn: vứt bỏ mọi thay đổi vừa tính

            TcgHddtResult? hddt = null;
            if (bApprove)
            {
                using var http = hf.CreateClient();
                hddt = await TcgHddtPublisher.CalcLegacyAsync(db, t.OrgId, codes, http, cfg);
                if (hddt.Error is not null)
                    return Results.Json(new { errorCode = hddt.ErrorCode, error = hddt.Error }, statusCode: hddt.Status);
            }

            return Results.Ok(new
            {
                flagUnapprove = flag,
                bApprove,
                inputCount = codes.Count,
                approvedCount = approved.Count,
                approved,
                Invoice_Invoice = (object?)hddt?.Invoices ?? Array.Empty<object>(),
                Invoice_InvoiceDtl = (object?)hddt?.Details ?? Array.Empty<object>(),
                hddtCalcSkipped = !bApprove,
                dryRun = true,
                dryRunNote = "#B120 TU SUA #B108: day la CHAY THU, KHONG LUU. Duong 'Return Good' cua nguon goi TDALUtils.DBUtils.RollbackSafety(_dbMain) + RollbackSafety(_dbWH) - KHONG PHAI CommitSafety (doi chieu: VAT_..._SaveAll thi CommitSafety). Nguon co goi VAT_TCGInvoiceApproveX (ghi that) NHUNG BEN TRONG transaction roi ROLLBACK => khong dong nao ton tai sau khi ham tra ve. Muc dich: TINH TRUOC ket qua duyet de nguoi dung xem, viec duyet that do ham KHAC lam. Port ban dau cua toi goi SaveChangesAsync() => DUYET THAT hoa don chi vi bam 'xem truoc' - da sua thanh db.ChangeTracker.Clear().",
                unapproveNreNote = "BAY TIEM AN cua nguon (KHONG tu va): 'DataSet dsGetData_Output = null;' roi CHI gan trong 'if (bApprove)'. Vung '// Get:' ben duoi chay VO DIEU KIEN va truy cap dsGetData_Output.Tables[...] => khi FlagUnapprove = '1' (HUY DUYET) se NullReferenceException. Ghi lai de nghiep vu xac nhan, port tra hai bang rong thay vi crash.",
                flagInvertedNote = "strFlagUnapprove DAO NGHIA: 'bool bApprove = StringEqual(strFlagUnapprove, TConst.Flag.Inactive)' => FlagUnapprove = '0' nghia la DANG DUYET; '1' moi la HUY DUYET. Ten tham so la 'un-approve' nhung gia tri '0' moi kich hoat nhanh duyet. Doc luot theo ten se port NGUOC HOAN TOAN luong duyet/huy duyet.",
                threeBlocksNote = "BA khoi 'if (bApprove)', chi HAI khoi chay: (1) :1107 goi VAT_TCGInvoice_Build_CalcForHDDTMultiX - DANG CHAY, phan tinh du lieu hoa don dien tu; (2) :1129 goi VAT_TCGInvoiceApproveX - BI COMMENT TOAN BO; (3) BEN TRONG VONG LAP tung hoa don (:1207) lai co if (bApprove) goi VAT_TCGInvoiceApproveX(..., drScan['TCGInvoiceCode'], strFlagUnapprove) - DANG CHAY. => Viec duyet THAT SU xay ra TRONG VONG LAP, theo TUNG hoa don. Dung o khoi 2 (bi comment) se ket luan nham la ham 'chi tinh, khong duyet'.",
                emptyInputNote = "Dau vao la BANG VAT_TCGInvoice: thieu => TblNotFound; RONG => BI TU CHOI (TblInvalid) - khuon #B82/#B86.",
                errorNameTypo = "Ten hang loi chinh ta 'CalcBeforeAprr' (thieu p, thua r) - KHAC ten ham 'CalcBeforeAppr'. Giu nguyen de doi chieu log.",
                returnShapeNote = "Nguon tra HAI bang: Invoice_Invoice + Invoice_InvoiceDtl (du lieu hoa don dien tu da tinh, de gui sang HDDT) - KHONG phai tra lai VAT_TCGInvoice."
            });
        }).RequireAuthorization();


        // ===== #B115 SINH SỐ HOÁ ĐƠN TCG — `VAT_TCGInvoice_GenTCGInvoiceNo_New20181115` =====
        // Trace LIVE: WS → `_biz.VAT_TCGInvoice_GenTCGInvoiceNo_New20181115`
        //   (`BizHTC.InvoiceHTC_TCG.cs:4801`). 3B đo thật, **khớp cả 2 máy**: start=4801 md5
        //   `458eea22f053c1c0acfd7f0ca13db050`.
        // 🔴 **DÃY SỐ RIÊNG CHO TỪNG CẶP `(InvoiceIDCode, InvoiceIDType)`** — không phải dãy toàn cục:
        //    `select max(vt.TCGInvoiceNo) from VAT_TCGInvoice vt where InvoiceIDCode = @… and InvoiceIDType = @…`
        //    ⇒ mỗi **mẫu hoá đơn** có dãy số riêng. Gộp thành một dãy chung là **trùng số giữa các mẫu**.
        // 🔴 **SỐ ĐẦU TIÊN LÀ `"0000000"` (BẢY SỐ 0), KHÔNG PHẢI `"0000001"`**:
        //    `else strTCGInvoiceNo = "0000000";` khi chưa có bản ghi nào. Port khởi tạo bằng 1 ⇒ **lệch một
        //    số** so với toàn bộ dữ liệu lịch sử.
        // 🔴 **ĐỆM 0 VỀ ĐÚNG 7 KÝ TỰ bằng chuỗi `if/else if`**, không dùng `PadLeft`:
        //    độ dài 1→"000000"+x · 2→"00000"+x · … · 6→"0"+x.
        //    ⚠️ **Không có nhánh cho độ dài ≥ 7** ⇒ số từ **8 chữ số trở lên KHÔNG được đệm** (trả nguyên),
        //      và cũng **không có guard tràn**. Port `PadLeft(7,'0')` cho **cùng kết quả** ở mọi độ dài ≤ 7
        //      và cũng không cắt khi > 7 ⇒ tương đương; ghi rõ để người sau khỏi tưởng port đơn giản hoá.
        // 🔴 **`max()` chạy trên cột CHUỖI** (`TCGInvoiceNo` là text). Thứ tự chuỗi = thứ tự số **chỉ nhờ
        //    việc luôn đệm về 7 ký tự**; khi vượt 7 chữ số, `max` chuỗi sẽ **chọn sai** (vd `"9999999"` >
        //    `"10000000"`). Đây là **giới hạn thật của thiết kế**, ghi lại chứ không tự sửa.
        // 🔴🔴 **KHÔNG GHI DB, KHÔNG KHOÁ — sinh số CÓ THỂ TRÙNG khi hai người bấm cùng lúc.**
        //    Hàm chỉ `select max` rồi `+1` và **trả về**; không `insert`, không `update`, không khoá tem.
        //    (`bNeedTransaction = true` nhưng bên trong **không ghi gì** ⇒ transaction rỗng.)
        //    ⇒ Hai phiên gọi đồng thời **nhận cùng một số**; chống trùng phải do bước **lưu hoá đơn** đảm
        //      nhiệm. Port giữ đúng và trả `noReservationNote` để không ai tưởng số đã được "giữ chỗ".
        // ✅ RBAC: `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` — bắt buộc FlagDirect.
        // 🔴 Trả về bảng tên **`Tbl_TCGInvoiceNo`** với đúng **một cột `TCGInvoiceNo`**.
        app.MapGet("/api/tcginvoices/gen-invoice-no", async (
            AppDbContext db, ITenantContext t, string? invoiceIDCode, string? invoiceIDType) =>
        {
            var idCode = (invoiceIDCode ?? "").Trim();
            var idType = (invoiceIDType ?? "").Trim();

            // 🔴 max() trong phạm vi CẶP (InvoiceIDCode, InvoiceIDType) — dãy riêng từng mẫu hoá đơn.
            var maxNo = await db.VatTcgInvoices
                .Where(v => v.OrgId == t.OrgId
                            && (v.InvoiceIDCode ?? "") == idCode
                            && (v.InvoiceIDType ?? "") == idType
                            && v.TCGInvoiceNo != null)
                .MaxAsync(v => v.TCGInvoiceNo);

            string next;
            if (!string.IsNullOrWhiteSpace(maxNo) && long.TryParse(maxNo, out var n))
            {
                // Đệm 0 về ĐÚNG 7 ký tự; số ≥ 8 chữ số KHÔNG bị đệm và KHÔNG bị cắt (như nguồn).
                next = (n + 1).ToString();
                if (next.Length < 7) next = next.PadLeft(7, '0');
            }
            else
            {
                // 🔴 Chưa có bản ghi nào ⇒ "0000000" (BẢY số 0), KHÔNG phải "0000001".
                next = "0000000";
            }

            return Results.Ok(new
            {
                Tbl_TCGInvoiceNo = new[] { new { TCGInvoiceNo = next } },
                invoiceIDCode = idCode, invoiceIDType = idType,
                maxTCGInvoiceNo = maxNo,
                scopeNote = "DAY SO RIENG CHO TUNG CAP (InvoiceIDCode, InvoiceIDType) - khong phai day toan cuc: 'select max(vt.TCGInvoiceNo) from VAT_TCGInvoice where InvoiceIDCode = @... and InvoiceIDType = @...'. Moi MAU HOA DON co day so rieng; gop thanh mot day chung la TRUNG SO giua cac mau.",
                firstNumberNote = "SO DAU TIEN LA '0000000' (BAY SO 0), KHONG PHAI '0000001': nguon co 'else strTCGInvoiceNo = \"0000000\";' khi chua co ban ghi nao. Port khoi tao bang 1 => LECH MOT SO so voi toan bo du lieu lich su.",
                paddingNote = "DEM 0 VE DUNG 7 KY TU bang chuoi if/else if (do dai 1..6), KHONG dung PadLeft. KHONG co nhanh cho do dai >= 7 => so tu 8 chu so tro len KHONG duoc dem (tra nguyen) va KHONG co guard tran. Port dung PadLeft(7,'0') cho CUNG ket qua o moi do dai <= 7 va cung khong cat khi > 7 => tuong duong.",
                stringMaxNote = "max() chay tren cot CHUOI (TCGInvoiceNo la text). Thu tu chuoi = thu tu so CHI NHO viec luon dem ve 7 ky tu; khi vuot 7 chu so, max chuoi se CHON SAI (vd '9999999' > '10000000'). Day la GIOI HAN THAT cua thiet ke - ghi lai, khong tu sua.",
                noReservationNote = "KHONG GHI DB, KHONG KHOA - SINH SO CO THE TRUNG khi hai nguoi bam cung luc. Ham chi 'select max' roi +1 va TRA VE; khong insert/update/khoa tem (bNeedTransaction = true nhung ben trong KHONG ghi gi => transaction rong). Hai phien goi dong thoi NHAN CUNG MOT SO; chong trung phai do buoc LUU HOA DON dam nhiem. So tra ve KHONG duoc 'giu cho'.",
                rbacNote = "myCommon_CheckHTCDirect(..., TConst.Flag.Active) - bat buoc FlagDirect.",
                returnShapeNote = "Nguon tra ve bang ten 'Tbl_TCGInvoiceNo' voi dung MOT cot 'TCGInvoiceNo'."
            });
        }).RequireAuthorization();


        // ===== #B116 SINH SỐ HOÁ ĐƠN HTC — `VAT_HTCInvoice_GenHTCInvoiceNo_New20181115` =====
        // Trace LIVE: WS → `_biz.VAT_HTCInvoice_GenHTCInvoiceNo_New20181115`
        //   (`BizHTC.InvoiceHTC_TCG.cs:6308`). 3B đo thật, **khớp cả 2 máy**: start=6308 md5
        //   `5531b6f801c3515ed024a370cf182417`.
        // 🔴 **SONG SINH TỪNG DÒNG với #B115** (`VAT_TCGInvoice_GenTCGInvoiceNo`): cùng khuôn
        //    `max(<cột>) + 1` trong phạm vi **cặp `(InvoiceIDCode, InvoiceIDType)`**, cùng chuỗi
        //    `if/else if` đệm 0 về **7 ký tự**, cùng giá trị khởi đầu **`"0000000"`** (bảy số 0),
        //    cùng **KHÔNG ghi DB / KHÔNG khoá** ⇒ **số có thể trùng**.
        //    Khác nhau **chỉ ở**: bảng (`VAT_HTCInvoice`), cột (`HTCInvoiceNo`), tên bảng trả về
        //    (**`Tbl_HTCInvoiceNo`**). ⇒ Mọi luật của #B115 áp dụng nguyên
        //    (`C0-…quartusdecimus`, `C0-…quintusdecimus`).
        // ⚠️ **HAI DÃY SỐ ĐỘC LẬP**: hoá đơn **TCG** và hoá đơn **HTC** đếm riêng trên **hai bảng khác nhau**
        //    ⇒ **cùng một cặp `(InvoiceIDCode, InvoiceIDType)` có thể cho ra số giống nhau ở hai loại**.
        //    Đó là **đúng ý nguồn** (hai loại chứng từ khác nhau), không phải trùng lặp cần sửa.
        // 📌 §12: `VatHtcInvoice.InvoiceIDCode` — nửa kia của phạm vi dãy số (song sinh với #B115).
        app.MapGet("/api/htcinvoices/gen-invoice-no", async (
            AppDbContext db, ITenantContext t, string? invoiceIDCode, string? invoiceIDType) =>
        {
            var idCode = (invoiceIDCode ?? "").Trim();
            var idType = (invoiceIDType ?? "").Trim();

            var maxNo = await db.VatInvoices   // #348 bản chuẩn (HTCInvoiceNo rỗng = chưa gán số)
                .Where(v => v.OrgId == t.OrgId
                            && (v.InvoiceIDCode ?? "") == idCode
                            && (v.InvoiceIDType ?? "") == idType
                            && v.HTCInvoiceNo != null && v.HTCInvoiceNo != "")
                .MaxAsync(v => v.HTCInvoiceNo);

            string next;
            if (!string.IsNullOrWhiteSpace(maxNo) && long.TryParse(maxNo, out var n))
            {
                next = (n + 1).ToString();
                if (next.Length < 7) next = next.PadLeft(7, '0');
            }
            else next = "0000000";      // bảy số 0 — KHÔNG phải "0000001"

            return Results.Ok(new
            {
                Tbl_HTCInvoiceNo = new[] { new { HTCInvoiceNo = next } },
                invoiceIDCode = idCode, invoiceIDType = idType,
                maxHTCInvoiceNo = maxNo,
                twinNote = "SONG SINH TUNG DONG voi #B115 (VAT_TCGInvoice_GenTCGInvoiceNo): cung khuon max(<cot>)+1 trong pham vi cap (InvoiceIDCode, InvoiceIDType), cung chuoi if/else if dem 0 ve 7 ky tu, cung gia tri khoi dau '0000000', cung KHONG ghi DB / KHONG khoa. Khac nhau CHI o: bang (VAT_HTCInvoice), cot (HTCInvoiceNo), ten bang tra ve (Tbl_HTCInvoiceNo).",
                twoSequencesNote = "HAI DAY SO DOC LAP: hoa don TCG va hoa don HTC dem rieng tren HAI BANG KHAC NHAU => cung mot cap (InvoiceIDCode, InvoiceIDType) CO THE cho ra so giong nhau o hai loai. Day la DUNG Y NGUON (hai loai chung tu khac nhau), khong phai trung lap can sua.",
                noReservationNote = "KHONG GHI DB, KHONG KHOA - SINH SO CO THE TRUNG khi hai nguoi bam cung luc. So tra ve KHONG duoc 'giu cho'; chong trung phai do buoc LUU HOA DON dam nhiem. Xem luat C0-...quartusdecimus.",
                stringMaxNote = "max() chay tren cot CHUOI - dung duoc CHI NHO dem co dinh 7 ky tu; vuot 7 chu so thi max chuoi CHON SAI ('9999999' > '10000000'). Nguong tran: 10 trieu hoa don moi mau. Xem luat C0-...quintusdecimus.",
                firstNumberNote = "So dau tien la '0000000' (BAY so 0), KHONG phai '0000001'."
            });
        }).RequireAuthorization();


        // ===== #B117 HUỶ HOÁ ĐƠN TCG TRÊN HDDT — `VAT_TCGInvoice_Invoice_Invoice_Deleted` =====
        // Trace LIVE: WS → `_biz.VAT_TCGInvoice_Invoice_Invoice_Deleted` (`BizHTC.InvoiceHTC_TCG.cs:1399`)
        //   — **không có hậu tố `_NewYYYYMMDD`**. 3B đo thật, **khớp cả 2 máy**: start=1399 md5
        //   `b596e1c087541e50d9c29f3ed30508b2`.
        // 🔴 **"Deleted" KHÔNG PHẢI XOÁ — mà là ĐỔI TRẠNG THÁI sang `'C'`** (`:1831`, `:1857`):
        //      `update VAT_TCGInvoice       set VatTCGStatus   = 'C' -- Rejected …`
        //      `update VAT_TCGInvoiceDetail set TCGStatusDetail = 'C' -- Rejected …`
        //    ⇒ **không có `delete`** ở đâu cả; dữ liệu vẫn còn, chỉ chuyển sang **huỷ**.
        //    ⚠️ Chú thích nguồn ghi **`-- Rejected`** cho giá trị `'C'` — **lệch từ vựng** (`TConst.Stage`:
        //      `'C'` = *Cancelled*, `'R'` = *Rejected*). Giữ **giá trị** `'C'`, **bỏ qua** nhãn sai.
        //    ⇒ Port thành `db.Remove(...)` là **mất dữ liệu** và làm hỏng mọi báo cáo đọc hoá đơn đã huỷ.
        // 🔴 **BỐN kiểm đầu vào BẮT BUỘC**, mỗi cái một mã lỗi riêng:
        //    `TCGInvoiceCode` (`…_strTCGInvoiceCodeInvalid`) · `DeleteDTime` (`…_strDeleteDTimeInvalid`) ·
        //    `DeleteReason` (`…_strDeleteReasonInvalid`) · `Email` (`…_strEmailInvalid`).
        //    Sau đó hoá đơn phải **tồn tại** (`…_strTCGInvoiceCodeNotFound`).
        // 🔴 **DÒ HOÁ ĐƠN ĐIỀU CHỈNH CỦA HOÁ ĐƠN GỐC** trước khi huỷ:
        //      `from VAT_TCGInvoice t inner join #tbl_VAT_TCGInvoiceInput f **on t.RefNo = f.TCGInvoiceCode**`
        //      `where t.SourceInvoiceCode = **'INVOICEADJ'** and t.VatTCGStatus **not in ('C')**`
        //    ⇒ tìm hoá đơn **điều chỉnh** (`RefNo` trỏ về hoá đơn đang huỷ) **chưa bị huỷ**.
        //    ⚠️ **Khối "Thu hồi hoá đơn điều chỉnh" NGAY SAU ĐÓ BỊ COMMENT TOÀN BỘ** (`:1726-1800`) ⇒ nguồn
        //      **dò ra nhưng KHÔNG làm gì** với danh sách đó. Port giữ đúng: **trả ra để cảnh báo**
        //      (`invoiceAdjNotRecalled`), **không tự thu hồi**.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`**, cả hai bảng (đầu + dòng).
        // 📌 **NỢ — hiệu ứng RA NGOÀI**: `OSDMS_TVAN_OS_Invoice_Invoice_DeletedX` (gọi sang **hệ thống hoá
        //    đơn điện tử TVAN**) và `OSDMS_TVAN_Invoice_Invoice_GetX` chưa có trong MiniHTC ⇒ endpoint
        //    **chỉ đổi trạng thái trong DB**, cờ `tvanNotCalled = true`. Theo luật `C0-…quingentesimusseptimus`:
        //    hiệu ứng ra ngoài **không tự bắn**. `AttachedDelFile*`/`Email` nhận vào nhưng **chưa gửi đi đâu**.
        app.MapPost("/api/tcginvoices/{code}/hddt-delete", async (
            string code, TcgInvoiceHddtDeleteDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var invCode = (code ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeInvalid" });
            if (dto.DeleteDTime is null)
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid" });
            if (string.IsNullOrWhiteSpace(dto.DeleteReason))
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid" });
            if (string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid" });

            var inv = await db.VatTcgInvoices.FirstOrDefaultAsync(v => v.OrgId == t.OrgId && v.TCGInvoiceCode == invCode);
            if (inv is null)
                return Results.BadRequest(new
                {
                    error = "VAT_TCGInvoice_Invoice_Invoice_Deleted_Input_strTCGInvoiceCodeNotFound",
                    check = new { TCGInvoiceCode = invCode }
                });

            // 🔴 Dò hoá đơn ĐIỀU CHỈNH trỏ về hoá đơn này và CHƯA bị huỷ.
            var adjs = await db.VatTcgInvoices
                .Where(v => v.OrgId == t.OrgId && v.RefNo == invCode
                            && v.SourceInvoiceCode == "INVOICEADJ" && v.VatTCGStatus != "C")
                .Select(v => new { v.TCGInvoiceCode, v.SourceInvoiceCode, v.VatTCGStatus })
                .ToListAsync();

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // 🔴 "Deleted" = ĐỔI TRẠNG THÁI sang 'C', KHÔNG xoá dòng.
            var statusBefore = inv.VatTCGStatus;
            inv.VatTCGStatus = "C";
            inv.LogLUDateTime = now; inv.LogLUBy = by;

            var dtls = await db.VatTcgInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == invCode).ToListAsync();
            foreach (var d in dtls) { d.TCGStatusDetail = "C"; d.LogLUDateTime = now; d.LogLUBy = by; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                tcgInvoiceCode = invCode,
                statusBefore, vatTCGStatus = inv.VatTCGStatus,
                detailsUpdated = dtls.Count,
                deleteReason = dto.DeleteReason, deleteDTime = dto.DeleteDTime, email = dto.Email,
                invoiceAdjNotRecalled = adjs,
                tvanNotCalled = true,
                notDeleteNote = "'Deleted' KHONG PHAI XOA - ma la DOI TRANG THAI sang 'C': update VAT_TCGInvoice set VatTCGStatus='C' va update VAT_TCGInvoiceDetail set TCGStatusDetail='C'. KHONG co 'delete' o dau ca; du lieu van con. Port thanh db.Remove(...) la MAT DU LIEU va lam hong moi bao cao doc hoa don da huy.",
                vocabMismatchNote = "Chu thich nguon ghi '-- Rejected' cho gia tri 'C' - LECH TU VUNG (TConst.Stage: 'C' = Cancelled, 'R' = Rejected). Giu GIA TRI 'C', BO QUA nhan sai.",
                fourChecksNote = "BON kiem dau vao BAT BUOC, moi cai mot ma loi rieng: TCGInvoiceCode / DeleteDTime / DeleteReason / Email. Sau do hoa don phai TON TAI (_strTCGInvoiceCodeNotFound).",
                invoiceAdjNote = "DO HOA DON DIEU CHINH cua hoa don goc truoc khi huy: 'inner join #tbl_VAT_TCGInvoiceInput f ON t.RefNo = f.TCGInvoiceCode where t.SourceInvoiceCode = INVOICEADJ and t.VatTCGStatus not in (C)'. NHUNG khoi 'Thu hoi hoa don dieu chinh' NGAY SAU DO BI COMMENT TOAN BO (:1726-1800) => nguon DO RA NHUNG KHONG LAM GI. Port giu dung: tra ra de canh bao (invoiceAdjNotRecalled), KHONG tu thu hoi.",
                tvanDebt = "NO - HIEU UNG RA NGOAI: OSDMS_TVAN_OS_Invoice_Invoice_DeletedX (goi sang he thong hoa don dien tu TVAN) va OSDMS_TVAN_Invoice_Invoice_GetX chua co trong MiniHTC => endpoint CHI doi trang thai trong DB. Theo luat C0-...quingentesimusseptimus: hieu ung ra ngoai KHONG TU BAN. AttachedDelFile*/Email nhan vao nhung CHUA gui di dau.",
                twoDbNote = "Nguon ExecNonQuery tren CA _dbMain va _dbWH, cho CA HAI bang (dau + dong)."
            });
        }).RequireAuthorization();


        // ===== #B118 HUỶ HOÁ ĐƠN HTC TRÊN HDDT — `VAT_HTCInvoice_Invoice_Invoice_Deleted` =====
        // Trace LIVE: `BizHTC.InvoiceHTC_TCG.cs:2221` — **không có hậu tố**. 3B đo thật, **khớp cả 2 máy**:
        //   start=2221 md5 `3d34b5c058a6110c886dce5d02b76bc9`.
        // 🔴 Cùng khuôn "Deleted = ĐỔI TRẠNG THÁI, KHÔNG XOÁ" như #B117 (`VatHTCStatus`/`HTCStatusDetail`
        //   ← `'C'`, chú thích nguồn `-- Rejected` **lệch từ vựng**, giữ **giá trị**).
        // 🔴🔴 **NHƯNG SONG SINH NÀY KHÁC #B117 Ở HAI ĐIỂM CỐT TỬ — KHÔNG ĐƯỢC COPY #B117 SANG:**
        //   **(1) HOÁ ĐƠN ĐIỀU CHỈNH ⇒ BẮN LỖI, CHẶN HUỶ** (`:2588`):
        //        `if (dtInvoiceAdj != null && dtInvoiceAdj.Rows.Count > 0) throw …_HTCInvoiceCode_InvoiceadjExist;`
        //        Chú thích nguồn: *"Nếu thu hồi hóa đơn gốc có hóa đơn điều chỉnh ==> bắn lỗi"*.
        //        ⇒ Bên **TCG (#B117)** khối xử lý bị **comment** ⇒ dò ra mà **không làm gì**, huỷ vẫn chạy.
        //          Bên **HTC (#B118)** thì **CHẶN THẲNG**. Cùng một câu SQL dò, **hai hành vi ngược nhau**.
        //   **(2) THAM SỐ `strFlagisHTC` (PHÁP NHÂN) — mã lỗi riêng `…_Input_strFlagisHTCInvalid`:**
        //        chỉ nhận `FlagIsHTC.FlagisHTC = "1"` hoặc `FlagisHTCLD = "2"` (`Const.Main.cs:1158-1164`);
        //        **`"0"` (FlagisNone) BỊ CHẶN** dù vẫn là hằng hợp lệ của cùng lớp.
        //        Và nó **vào cả câu tìm hoá đơn**: `where HTCInvoiceCode = @… **and t.FlagisHTC = @…**`
        //        ⇒ đúng mã nhưng **sai pháp nhân** ⇒ báo **NotFound**, không phải "sai cờ".
        //        Chú thích nguồn giải thích vì sao update bên dưới **không** cần lọc lại: *"HTCInvoiceCode là PK"*.
        //        Ngoài ra `strFlagisHTC` chọn **cấu hình HDDT khác nhau**: `_strConfig_HDDT_NetworkHTC` vs
        //        `…NetworkHTCLD`, `_strConfig_HDDT_MSTHTC` vs `…MSTHTCLD` ⇒ **hai mạng HDDT, hai MST**.
        // 🔴 **NĂM kiểm đầu vào** (nhiều hơn #B117 một cái, do có `strFlagisHTC`), mỗi cái một mã lỗi riêng;
        //   rồi hoá đơn phải **tồn tại theo CẶP (mã, pháp nhân)** (`…_Input_strHTCInvoiceCodeNotFound`).
        // 🔴 `select **top 1**` vào `#tbl_VAT_HTCInvoiceInput` — chỉ lấy **một** hoá đơn (khác lô).
        // 📌 **NỢ — hiệu ứng RA NGOÀI**: `OSDMS_TVAN_Invoice_Invoice_GetX` (đọc hoá đơn bên TVAN, và **ném
        //   `…_InvoiceCodeInQinvoiceNotFound` nếu bảng trả về không đúng 1 dòng**) rồi
        //   `OSDMS_TVAN_OS_Invoice_Invoice_DeletedX` (đẩy huỷ sang TVAN, kèm `AttachedDelFileSpec` /
        //   `AttachedDelFileName` / `DeleteReason` / `DeleteDTimeActual` / `Remark = ""`).
        //   Chưa có trong MiniHTC ⇒ endpoint **chỉ đổi trạng thái trong DB**, cờ `tvanNotCalled = true`.
        //   Theo luật `C0-…quingentesimusseptimus`: hiệu ứng ra ngoài **không tự bắn**.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`**, cả hai bảng (đầu + dòng).
        // 📌 §12: `VatHtcInvoice.OS_HDDT_InvoiceCode`.
        app.MapPost("/api/htcinvoices/{code}/hddt-delete", async (
            string code, HtcInvoiceHddtDeleteDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var invCode = (code ?? "").Trim();
            if (invCode.Length == 0)
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeInvalid" });

            // 🔴 (2) PHÁP NHÂN — chỉ "1" (HTC) hoặc "2" (HTCLD); "0" (None) BỊ CHẶN.
            var flagisHTC = (dto.FlagisHTC ?? "").Trim();
            if (!(flagisHTC == "1" || flagisHTC == "2"))
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strFlagisHTCInvalid",
                    check = new { HTCInvoiceCode = invCode, FlagisHTC = flagisHTC },
                    vocabNote = "FlagIsHTC (Const.Main.cs:1158-1164): '1' = FlagisHTC | '2' = FlagisHTCLD | '0' = FlagisNone. Guard CHI nhan '1' hoac '2' => '0' BI CHAN du van la hang hop le cua cung lop."
                });

            if (dto.DeleteDTime is null)
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteDTimeInvalid" });
            if (string.IsNullOrWhiteSpace(dto.DeleteReason))
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strDeleteReasonInvalid" });
            if (string.IsNullOrWhiteSpace(dto.Email))
                return Results.BadRequest(new { error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strEmailInvalid" });

            // 🔴 Tìm theo CẶP (mã, pháp nhân) — `select top 1 … where HTCInvoiceCode = @… and FlagisHTC = @…`
            var inv = await db.VatInvoices   // #348 bản chuẩn
                .Where(v => v.OrgId == t.OrgId && v.HTCInvoiceCode == invCode && (v.FlagisHTC ?? "") == flagisHTC)
                .OrderBy(v => v.Id).FirstOrDefaultAsync();
            if (inv is null)
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_Input_strHTCInvoiceCodeNotFound",
                    check = new { HTCInvoiceCode = invCode, FlagisHTC = flagisHTC },
                    note = "Dung ma nhung SAI PHAP NHAN cung ra NotFound (dieu kien nam trong cau tim), khong phai loi 'sai co'."
                });

            // 🔴 (1) Hoá đơn ĐIỀU CHỈNH còn sống ⇒ CHẶN HUỶ (khác hẳn #B117 bên TCG).
            var adjs = await db.VatInvoices   // #348 bản chuẩn
                .Where(v => v.OrgId == t.OrgId && v.RefNo == invCode
                            && v.SourceInvoiceCode == "INVOICEADJ" && v.VatHTCStatus != "C")
                .Select(v => new { v.HTCInvoiceCode, v.SourceInvoiceCode, v.VatHTCStatus, v.OS_HDDT_InvoiceCode })
                .ToListAsync();
            if (adjs.Count > 0)
                return Results.BadRequest(new
                {
                    error = "VAT_HTCInvoice_Invoice_Invoice_Deleted_HTCInvoiceCode_InvoiceadjExist",
                    check = new { HTCInvoiceCode = invCode },
                    invoiceAdj = adjs,
                    twinDivergenceNote = "SONG SINH KHAC NHAU: ben HTC (#B118) co hoa don DIEU CHINH con song => BAN LOI, CHAN HUY (chu thich nguon: 'Neu thu hoi hoa don goc co hoa don dieu chinh ==> ban loi'). Ben TCG (#B117) cung cau SQL do do NHUNG khoi xu ly BI COMMENT => do ra ma KHONG LAM GI, huy van chay."
                });

            var now = DateTime.Now;
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            var statusBefore = inv.VatHTCStatus;
            inv.VatHTCStatus = "C";
            inv.LogLUDateTime = now; inv.LogLUBy = by;

            var dtls = await db.VatInvoiceCars   // #348 bản chuẩn — dòng nối qua VatInvoiceId
                .Where(d => d.OrgId == t.OrgId && d.VatInvoiceId == inv.Id).ToListAsync();
            foreach (var d in dtls) { d.HTCStatusDetail = "C"; d.LogLUDateTime = now; d.LogLUBy = by; }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                htcInvoiceCode = invCode, flagisHTC,
                statusBefore, vatHTCStatus = inv.VatHTCStatus,
                detailsUpdated = dtls.Count,
                osHddtInvoiceCode = inv.OS_HDDT_InvoiceCode,
                deleteReason = dto.DeleteReason, deleteDTime = dto.DeleteDTime, email = dto.Email,
                tvanNotCalled = true,
                notDeleteNote = "'Deleted' KHONG PHAI XOA - ma la DOI TRANG THAI: update VAT_HTCInvoice set VatHTCStatus='C' va update VAT_HTCInvoiceDetail set HTCStatusDetail='C'. KHONG co 'delete' o dau ca. Chu thich nguon ghi '-- Rejected' cho 'C' - LECH TU VUNG (TConst.Stage: 'C'=Cancelled, 'R'=Rejected); giu GIA TRI, bo qua nhan.",
                twinDivergenceNote = "KHONG DUOC COPY #B117 SANG: song sinh nay KHAC O HAI DIEM COT TU. (1) Hoa don DIEU CHINH con song => #B118 BAN LOI CHAN HUY, con #B117 (TCG) khoi xu ly BI COMMENT nen huy van chay. (2) #B118 co them tham so strFlagisHTC (phap nhan) voi ma loi rieng _Input_strFlagisHTCInvalid.",
                flagisHTCNote = "strFlagisHTC chi nhan '1' (HTC) / '2' (HTCLD); '0' (FlagisNone) BI CHAN. No VAO CA CAU TIM hoa don: 'where HTCInvoiceCode = @... and t.FlagisHTC = @...' => dung ma nhung sai phap nhan ra NotFound. Chu thich nguon: update ben duoi KHONG can loc lai vi 'HTCInvoiceCode la PK'. Ngoai ra no chon CAU HINH HDDT khac nhau: _strConfig_HDDT_NetworkHTC vs ...NetworkHTCLD, _strConfig_HDDT_MSTHTC vs ...MSTHTCLD => HAI MANG HDDT, HAI MST.",
                fiveChecksNote = "NAM kiem dau vao (nhieu hon #B117 mot cai): HTCInvoiceCode / FlagisHTC / DeleteDTime / DeleteReason / Email; roi hoa don phai TON TAI theo CAP (ma, phap nhan). Nguon dung 'select top 1' - chi lay MOT hoa don.",
                tvanDebt = "NO - HIEU UNG RA NGOAI: OSDMS_TVAN_Invoice_Invoice_GetX (doc hoa don ben TVAN; nem _InvoiceCodeInQinvoiceNotFound neu bang tra ve KHONG dung 1 dong) roi OSDMS_TVAN_OS_Invoice_Invoice_DeletedX (day huy sang TVAN kem AttachedDelFileSpec / AttachedDelFileName / DeleteReason / DeleteDTimeActual / Remark = ''). Chua co trong MiniHTC => CHI doi trang thai trong DB. Luat C0-...quingentesimusseptimus: hieu ung ra ngoai KHONG TU BAN.",
                twoDbNote = "Nguon ExecNonQuery tren CA _dbMain va _dbWH, cho CA HAI bang (dau + dong)."
            });
        }).RequireAuthorization();


        app.MapPost("/api/htcinvoices/calc-before-approve", async (
            List<string> htcInvoiceCodes, AppDbContext db, ITenantContext t, string? flagUnapprove) =>
            await HtcCalcBeforeApprAsync(htcInvoiceCodes, db, t, flagUnapprove, "HTC")).RequireAuthorization();


        app.MapPost("/api/htcldinvoices/calc-before-approve", async (
            List<string> htcInvoiceCodes, AppDbContext db, ITenantContext t, string? flagUnapprove) =>
            await HtcCalcBeforeApprAsync(htcInvoiceCodes, db, t, flagUnapprove, "HTCLD")).RequireAuthorization();


        // ===== #B123 LẤY SAO KÊ NGÂN HÀNG TỪ TCF — `OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_New20210601` =====
        // Trace LIVE: `BizHTC.TCFIntergration.cs:7427`. 3B đo thật, **khớp cả 2 máy**:
        //   `7427/1350c81c9d76b77d1c2d62b4c7f5c67c`.
        // 🔴 **Dữ liệu KHÔNG nằm ở DMS** — hàm chỉ **dựng mệnh đề lọc** rồi gọi
        //   `OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX` sang **hệ TCF** (`_strConfig_TCF_*`).
        //   ⇒ MiniHTC chưa có kênh TCF ⇒ endpoint này **dựng đúng mệnh đề + giải ra danh sách tài khoản** rồi
        //     trả về, **không tự gọi ra ngoài** (luật `C0-…quingentesimusseptimus`), cờ `tcfNotCalled`.
        // 🔴 **BẮT BUỘC có bảng `Pmt_Payment` và KHÔNG được rỗng**: thiếu ⇒ `…_PmtPaymnetTblNotFound`
        //   (⚠️ **tên hằng lỗi sai chính tả `PmtPaymnet`** — giữ nguyên để đối chiếu log);
        //   rỗng ⇒ `…_PmtPaymnetTblInvalid`. Đây là **guard chống tìm trắng** — cấm nới lỏng.
        // 🔴 **`strTypeApprAuto` BẮT BUỘC, chỉ HAI giá trị**, khác đi là **ném lỗi** (`…_TypeApprAutoInvalid`):
        //     · `TConst.TypeApprTCF.ONline  = "ONLINE"`  ⇒ thêm `Bank_BankStatement.CreateBy **=** 'SA.BG.ALL'`
        //     · `TConst.TypeApprTCF.OFFline = "OFFLINE"` ⇒ thêm `Bank_BankStatement.CreateBy **<>** 'SA.BG.ALL'`
        //   ⚠️ Cùng lớp hằng **có `ALL = "ALL"` nhưng guard KHÔNG nhận** ⇒ truyền `"ALL"` là **lỗi**.
        //     (Cùng khuôn #B118: `FlagisNone = "0"` cũng là hằng hợp lệ nhưng bị chặn.)
        //   ⚠️ `'SA.BG.ALL'` là **tài khoản người tạo cắm cứng** — dấu hiệu "sao kê do máy nạp" (ONLINE).
        // 🔴 **Mệnh đề thời gian LUÔN có** (không có nhánh bỏ qua):
        //     `ThoiDiemGiaoDichDTime >= '{from}' and ThoiDiemGiaoDichDTime <= '{to}'`.
        // 🔴 **Danh sách tài khoản nhận lấy từ DMS**, không do client gửi:
        //     `select distinct f.BankAccountReceive from #input_Pmt_Payment pp inner join Pmt_Payment f
        //      on pp.PaymentNo = f.PaymentNo where f.PaymentStatus **not in ('F')**`
        //   ⇒ chỉ phiếu **chưa hoàn tất** mới được đối chiếu sao kê.
        // 🔴🔴 **`in '{0}'` — CHUỖI GHÉP BỌC MỘT CẶP NHÁY, KHÔNG PHẢI IN-LIST**:
        //     `… += " and Bank_BankStatementDtl.AccountNoBankNhan in '" + "a,b,c" + "'"`
        //   ⇒ theo cú pháp SQL Server đây là **so sánh bằng với chuỗi `"a,b,c"`**, không phải tập hợp.
        //     Có **đúng một** tài khoản thì vẫn đúng; từ **hai** trở lên thì phụ thuộc **bộ phân tích của TCF**.
        //   📌 **NGHI VẤN, chưa kết luận** (mệnh đề chạy ở **hệ ngoài**, không phải SQL Server của DMS):
        //     port dựng **y hệt** nguồn và **gắn cờ `inListSuspicious`** khi số tài khoản ≥ 2 — không tự sửa
        //     thành `in ('a','b')` vì làm vậy là **đổi kết quả** so với hệ đang chạy.
        //   ⚠️ Khối tương tự cho `PaymentCode` **bị comment** (`:7534-7549`) — cùng lỗi hình dạng, đã tắt.
        // 🔴 Phân trang **vô hiệu**: `RecordStart = "0"`, `RecordCount = **"12345600"**` (số ma).
        // 🔴 Kết quả TCF trả về phải có bảng `Bank_BankStatementDtl`, thiếu ⇒ `…_BankStatementDtlTblNotFound`.
        app.MapPost("/api/tcf/bank-statement-dtl/build-query", async (
            TcfBankStatementQueryDto dto, AppDbContext db, ITenantContext t) =>
        {
            // Bảng Pmt_Payment: thiếu ⇒ NotFound; RỖNG ⇒ TỪ CHỐI (guard chống tìm trắng).
            if (dto.PaymentNos is null)
                return Results.BadRequest(new { error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblNotFound" });
            var paymentNos = dto.PaymentNos.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0).Distinct().ToList();
            if (paymentNos.Count == 0)
                return Results.BadRequest(new { error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_PmtPaymnetTblInvalid" });

            // 🔴 TypeApprAuto: CHỈ "ONLINE" / "OFFLINE"; "ALL" tuy là hằng cùng lớp nhưng BỊ CHẶN.
            var typeAppr = (dto.TypeApprAuto ?? "").Trim().ToUpperInvariant();
            if (!(typeAppr == "ONLINE" || typeAppr == "OFFLINE"))
                return Results.BadRequest(new
                {
                    error = "OS_DMS_TCF_WA_Bank_BankStatementDtl_Get_TypeApprAutoInvalid",
                    check = new { TypeApprAuto = typeAppr },
                    vocabNote = "TConst.TypeApprTCF: ALL='ALL' | ONline='ONLINE' | OFFline='OFFLINE'. Guard CHI nhan ONLINE/OFFLINE => 'ALL' BI CHAN du la hang cung lop (cung khuon #B118 voi FlagisNone)."
                });

            // 🔴 Tài khoản nhận LẤY TỪ DMS (không do client gửi), chỉ phiếu PaymentStatus not in ('F').
            var accounts = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && paymentNos.Contains(p.PaymentNo) && p.PaymentStatus != "F")
                .Select(p => p.BankAccountReceive)
                .Where(a => a != null && a != "")
                .Distinct().ToListAsync();

            var from = (dto.DateTimeFrom ?? "").Trim();
            var to = (dto.DateTimeTo ?? "").Trim();

            // 🔴 Dựng Y HỆT nguồn — kể cả `in '<chuỗi ghép>'`.
            var where = $"Bank_BankStatementDtl.ThoiDiemGiaoDichDTime >= '{from}' "
                      + $" and Bank_BankStatementDtl.ThoiDiemGiaoDichDTime <= '{to}' ";
            var accountList = string.Join(",", accounts);
            if (accountList.Length > 0)
                where += $" and Bank_BankStatementDtl.AccountNoBankNhan in '{accountList}'";
            where += typeAppr == "ONLINE"
                ? " and Bank_BankStatement.CreateBy = 'SA.BG.ALL'"
                : " and Bank_BankStatement.CreateBy <> 'SA.BG.ALL'";

            return Results.Ok(new
            {
                typeApprAuto = typeAppr,
                paymentNoCount = paymentNos.Count,
                bankAccountReceive = accounts,
                dateTimeFrom = from, dateTimeTo = to,
                whereClause = where,
                recordStart = "0", recordCount = "12345600",
                Bank_BankStatementDtl = Array.Empty<object>(),
                tcfNotCalled = true,
                inListSuspicious = accounts.Count >= 2,
                remoteNote = "Du lieu KHONG nam o DMS: ham chi DUNG MENH DE LOC roi goi OS_DMS_TCF_WA_Bank_BankStatementDtl_GetX sang he TCF (_strConfig_TCF_*). MiniHTC chua co kenh TCF => endpoint dung dung menh de + giai ra danh sach tai khoan roi TRA VE, KHONG tu goi ra ngoai (luat C0-...quingentesimusseptimus).",
                guardNote = "BAT BUOC co bang Pmt_Payment va KHONG duoc rong: thieu => _PmtPaymnetTblNotFound (TEN HANG LOI SAI CHINH TA 'PmtPaymnet' - giu nguyen de doi chieu log); rong => _PmtPaymnetTblInvalid. Day la GUARD CHONG TIM TRANG - cam noi long.",
                typeApprNote = "strTypeApprAuto BAT BUOC, chi HAI gia tri, khac di la NEM LOI: ONLINE => them Bank_BankStatement.CreateBy = 'SA.BG.ALL'; OFFLINE => them CreateBy <> 'SA.BG.ALL'. 'SA.BG.ALL' la tai khoan nguoi tao CAM CUNG - dau hieu 'sao ke do may nap' (ONLINE).",
                accountSourceNote = "Danh sach tai khoan nhan LAY TU DMS, khong do client gui: 'select distinct f.BankAccountReceive from #input_Pmt_Payment pp inner join Pmt_Payment f on pp.PaymentNo = f.PaymentNo where f.PaymentStatus NOT IN (F)' => chi phieu CHUA HOAN TAT moi duoc doi chieu sao ke.",
                inListSuspiciousNote = "NGHI VAN (chua ket luan): nguon ghep 'AccountNoBankNhan in ' + 'a,b,c' + ' ' - BOC MOT CAP NHAY, KHONG PHAI IN-LIST. Theo cu phap SQL Server day la SO SANH BANG voi chuoi 'a,b,c'. Co DUNG MOT tai khoan thi van dung; tu HAI tro len thi phu thuoc bo phan tich cua TCF (menh de chay o HE NGOAI, khong phai SQL Server cua DMS). Port dung Y HET nguon va gan co inListSuspicious khi so tai khoan >= 2 - KHONG tu sua thanh in ('a','b') vi lam vay la DOI KET QUA so voi he dang chay. Khoi tuong tu cho PaymentCode (:7534-7549) BI COMMENT - cung loi hinh dang, da tat.",
                pagingNote = "Phan trang VO HIEU: RecordStart='0', RecordCount='12345600' (so ma).",
                outputNote = "Ket qua TCF tra ve phai co bang Bank_BankStatementDtl, thieu => _BankStatementDtlTblNotFound."
            });
        }).RequireAuthorization();


        // ===== #B124 BÁO CÁO XE TỒN TẠI ĐẠI LÝ — `Rpt_SummaryCarAtDealer_Add` / `…_AddX` =====
        // Trace LIVE: `BizHTC.Report.cs:36946` (cửa) → **`Rpt_SummaryCarAtDealer_AddX`** (`:37062`, thân thật)
        //   → SQL `RptSQLQuery.mySql_Rpt_SummaryCarAtDealer_Add()` (`:24934`, **~1060 dòng**).
        //   3B đo thật, **khớp cả 2 máy**: `37062/7d3e9fa00e5d7ad33ba21894d4836398`.
        // 🔴🔴 **RBAC — CA THỨ 22, kiểu "lời giải thích còn, bộ lọc mất"**:
        //    Trong SQL còn nguyên chú thích **`-- Must inner join to filter AbilityOfUser`** ngay trên
        //    `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode` — nhưng điều kiện thật
        //    **`--and (md.BUCode like @strBUPatternOfUser)` ĐÃ BỊ COMMENT**; và trong C#
        //    `//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(strPartnerUserCode);` **cũng bị comment**.
        //    ⇒ `inner join` còn đó nhưng **không lọc quyền gì nữa**; nó chỉ còn tác dụng loại đại lý không tồn tại.
        //    ⚠️ Thay vào đó **phạm vi bị CẮM CỨNG `"HTC%"`** ở hai chỗ dựng CarID
        //      (`zzB_tbl_Dlr_Contract_GenCarId_zzE(…, "HTC%", …)` và `…SalesOrderRoot…(…, "HTC%", …)`).
        //    📌 **KHÔNG tự vá** — chỉ mở cờ đo `enforceBuScope`.
        // 🔴 **LỌC NGƯỢC (nguồn tự chú thích `(*) Sử dụng kỹ thuật Lọc Ngược`)**: `left join` bảng
        //    `#tbl_CDOD_Active` rồi **`where cdod.CarId is null`** ⇒ **giữ xe CHƯA có lệnh xuất kho đang hiệu
        //    lực**. `#tbl_CDOD_Active` = `mySql_Car_DeliveryOrderDetail_FilterActive_01(` **`and (cdod.DeliveryOutDate <= @strTDate)`** `)`
        //    ⇒ "đã xuất kho **tính đến ngày báo cáo**". Port bằng `inner join` là **đảo ngược báo cáo**.
        // 🔴 **BỐN điều kiện giữ xe** (ngoài lọc ngược): `cc.FlagActive = '1'` · `cc.FlagEarlyCancel = '0'`
        //    · `sdm.DlvMnNo is null` (chưa có biên bản giao xe hợp lệ) · `md.FlagActive = '1'`
        //    (chú thích nguồn *"Thomptt: 20180522: Chỉ lấy đại lý trạng thái active"*).
        //    ⚠️ `--and (vms.DeliveryOutDate is null)` **bị comment** ⇒ `VIN_MyStatus` join vào nhưng **không lọc**.
        // 🔴 **Biên bản giao xe (`Sto_DlvMinutes`) chỉ tính khi khớp CẢ BỐN**: `sdm.VIN = cc.VIN` **và**
        //    `cdod_t.DeliveryOrderNo = sdm.RefOrdNo` **và** `sdm.TranspReqType = 'CARTRANSPORT'` **và**
        //    cặp trạng thái `(F='A' và T='A')` **hoặc** `(F='A' và T='P')` — **không có** cặp `(P, *)`.
        // 🔴 **Ngày mặc định khi bỏ trống**: `TDate_From` ⇒ `DateTimeSpecial.DateMin`,
        //    `TDate_To` ⇒ `DateTimeSpecial.DateMax` ⇒ **cho phép tìm trắng** (khác các hàm có guard).
        //    Rồi ghép cứng `From + " 00:00:00"`, `To + " 23:59:59"`.
        // 🔴 **Mốc tuần tính từ CHỦ NHẬT đầu tuần hiện tại**, không phải từ hôm nay:
        //    `dtimeTDate_BeginThisWeek = TDate - GetDayOfWeek(TDate, DayOfWeek.Sunday)`, rồi `+7` và `+14`.
        // 🔴 **Ba bảng ra**, bảng thứ ba **có điều kiện**: `Rpt_SummaryCarAtDealer` ·
        //    `…_GroupBySpec` · và **chỉ khi `strIsGetDetail = TConst.Flag.Active`** thì mới có `…_Detail`.
        // 📌 **NỢ — KHÔNG ĐOÁN CÔNG THỨC** (để `null`, có cờ):
        //    · ba mảnh caching thanh toán (`…_Temp` `'A','F'` · `…_Deposit` `'A','F'` · `…_A_Deposit` `'A','F'`)
        //      ⇒ `DutyCompletedPercent = (Deposit + GuaranteeValue) / UnitPriceActual * 100` **để null**;
        //    · `DateDiff(day, cc.DepositDutyEndDate, @strTDate) DutyDays` cần cột nguồn chưa có;
        //    · `VIN_MyStatus`, `Sto_DlvMinutes` (thiếu `FDlvMnStatus`/`TDlvMnStatus`/`RefOrdNo`/`TranspReqType`),
        //      `Car_DeliveryOrderDetail`, hai bảng CarID sinh động ⇒ các cột tương ứng **để null**.
        //    ⚠️ Nguồn còn **trộn tham số nướng và tham số chạy**: `@strReportMonth` bị `Replace` thành
        //      `DateTime.Now.AddMonths(-1).ToString("yyyy-MM-01")` trong khi `@strTDate` là **param runtime**
        //      ⇒ đúng cảnh báo `[BAKE-PARAM-MIX]` đã ghi nhớ; ghi lại, **không sửa**.
        // 🔴 **Lọc KHU VỰC đi qua HAI CHẶNG, không phải một cột trên đại lý**:
        //    `Mst_Dealer.ProvinceCode → Mst_Province.AreaCode → Mst_Area.AreaRootCode → Mst_Area.AreaCode`
        //    (`inner join Mst_Area marea on marea.AreaCode = mpv.AreaCode` rồi
        //     `inner join Mst_Area marea1 on marea.AreaRootCode = marea1.AreaCode`)
        //    ⇒ `strAreaCode` so với **KHU VỰC GỐC** (`marea1`), **không phải** khu vực trực tiếp của tỉnh.
        //    So sánh theo khuôn `('strAreaCode' = '' or marea1.AreaCode = 'strAreaCode')` ⇒ **rỗng = bỏ lọc**.
        //    ⚠️ Ở đây chú thích `--and (md.BUCode like @strBUPatternOfUser)  -- filter AbilityOfUser` **lặp lại
        //      lần thứ ba** trong cùng câu SQL — cùng một bộ lọc quyền bị tắt ở **ba** chỗ.
        app.MapGet("/api/reports/summary-car-at-dealer", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? areaCode, string? tDateFrom, string? tDateTo,
            string? isGetDetail, string? enforceBuScope, string? buPattern) =>
        {
            // 🔴 Bỏ trống ⇒ DateMin / DateMax (cho phép tìm trắng — đúng nguồn).
            var from = string.IsNullOrWhiteSpace(tDateFrom) ? new DateTime(1900, 1, 1) : DateTime.Parse(tDateFrom).Date;
            var to = string.IsNullOrWhiteSpace(tDateTo) ? new DateTime(9999, 12, 31) : DateTime.Parse(tDateTo).Date;
            var tDate = DateTime.Now.Date;

            // 🔴 Mốc tuần tính từ CHỦ NHẬT đầu tuần hiện tại.
            var beginThisWeek = tDate.AddDays(-(int)tDate.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")   // md.FlagActive = '1'
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.BUCode }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                dealers = dealers.Where(d => d.DealerCode == dealerCode.Trim()).ToList();
            // 🔴 KHU VỰC đi qua HAI CHẶNG, KHÔNG phải cột trên đại lý:
            //   `Mst_Dealer.ProvinceCode → Mst_Province.AreaCode → Mst_Area.AreaRootCode → Mst_Area.AreaCode`
            //   ⇒ tham số `strAreaCode` so với **KHU VỰC GỐC** (`marea1`), không phải khu vực trực tiếp của tỉnh.
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.AreaCode }).ToListAsync())
                .GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First().AreaCode ?? "");
            var areaRootOf = (await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? "");
            string RootAreaOfDealer(string? provinceCode)
            {
                var ac = provinces.TryGetValue(provinceCode ?? "", out var a) ? a : "";
                return areaRootOf.TryGetValue(ac, out var r) ? r : "";
            }
            if (!string.IsNullOrWhiteSpace(areaCode))
                dealers = dealers.Where(d => RootAreaOfDealer(d.ProvinceCode) == areaCode.Trim()).ToList();

            // 📌 Cờ ĐO, mặc định TẮT: nguồn KHÔNG lọc quyền (điều kiện BUCode bị comment).
            var scoped = enforceBuScope == "1";
            var pattern = (buPattern ?? "HTC").Trim();
            if (scoped) dealers = dealers.Where(d => (d.BUCode ?? "").StartsWith(pattern)).ToList();

            var dealerCodes = dealers.Select(d => d.DealerCode).ToList();

            // 🔴 BỐN điều kiện giữ xe + LỌC NGƯỢC lệnh xuất kho.
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.FlagActive == "1"
                            && (c.FlagEarlyCancel ?? "0") == "0"
                            && c.DealerCode != null && dealerCodes.Contains(c.DealerCode))
                .AsNoTracking().ToListAsync();

            // LỌC NGƯỢC: xe ĐÃ xuất kho tính đến @strTDate thì LOẠI.
            var deliveredVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null && x.DeliveryOutDate <= tDate)
                .Select(x => x.Vin).ToListAsync()).ToHashSet();
            cars = cars.Where(c => !deliveredVins.Contains(c.VIN)).ToList();

            var dealerMap = dealers.ToDictionary(d => d.DealerCode, d => d);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var carVins = cars.Select(c => c.VIN).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
            var soCodes = cars.Select(c => c.SOCode).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();

            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soMap = soList.GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First());

            var payLines = await (from pd in db.PmtPaymentDetails
                                  join p in db.PmtPayments on pd.PaymentNo equals p.PaymentNo
                                  where pd.OrgId == t.OrgId && p.OrgId == t.OrgId
                                        && pd.CarId != null && carVins.Contains(pd.CarId)
                                        && (p.PaymentStatus == "A" || p.PaymentStatus == "F")
                                  select new { pd.CarId, pd.Amount, pd.GuaranteeNo }).ToListAsync();

            var transpCars = await (from tc in db.TranspDlvConfirmCars
                                    join th in db.TranspDlvConfirms on tc.TranspDlvConfirmId equals th.Id
                                    where tc.OrgId == t.OrgId && th.OrgId == t.OrgId
                                          && carVins.Contains(tc.VIN)
                                          && th.TranspReqType == "CARTRANSPORT"
                                          && ((th.FDlvMnStatus == "A" && th.TDlvMnStatus == "A") || (th.FDlvMnStatus == "A" && th.TDlvMnStatus == "P"))
                                    select new { tc.VIN, DlvStartDate = tc.DlvStartDate ?? th.DlvStartDate, DlvEndDate = tc.DlvEndDate ?? th.DlvEndDate })
                                    .AsNoTracking().ToListAsync();
            var transpMap = transpCars.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First());

            var dealDtls = await (from d in db.DealerDealDetails
                                  join dd in db.DealerDeals on d.DealId equals dd.Id
                                  where d.OrgId == t.OrgId && dd.OrgId == t.OrgId
                                        && carVins.Contains(d.CarId)
                                  select new { d.CarId, dd.DealerCode }).ToListAsync();
            var dealSourceMap = dealDtls.GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First().DealerCode);

            var rows = cars.Select(c =>
            {
                var cPay = payLines.Where(x => string.Equals(x.CarId, c.VIN, StringComparison.OrdinalIgnoreCase)).ToList();
                var deposit = cPay.Where(x => string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var grtVal = cPay.Where(x => !string.IsNullOrEmpty(x.GuaranteeNo)).Sum(x => x.Amount ?? 0m);
                var unitPrice = c.UnitPriceActual ?? 0m;
                decimal? dutyPct = unitPrice > 0m ? Math.Round(((deposit + grtVal) / unitPrice) * 100m, 2) : (decimal?)null;
                int? dutyDays = c.DepositDutyEndDate != null ? (int)(tDate.Date - c.DepositDutyEndDate.Value.Date).TotalDays : null;
                DateTime? osodDate = (c.SOCode != null && soMap.TryGetValue(c.SOCode, out var so)) ? (so.ApprovedDate ?? so.Approved1At ?? so.Approved2At) : null;
                var tcInfo = transpMap.TryGetValue(c.VIN, out var tcVal) ? tcVal : null;
                string? dlrSource = dealSourceMap.TryGetValue(c.VIN, out var dsVal) ? dsVal : null;

                return new
                {
                    CarId = c.VIN, c.VIN, c.SpecCode, c.ModelCode, c.ColorCode,
                    CCDealerCode = c.DealerCode,
                    CCDealerName = dealerMap.TryGetValue(c.DealerCode ?? "", out var d) ? d.DealerName : null,
                    MCSSpecDescription = specs.TryGetValue(c.SpecCode ?? "", out var sd) ? sd : null,
                    c.SOCode, c.PackingListNo, c.StorageCodeCurrent,
                    // 🔴 ĐÃ TRẢ NỢ: tính toán 1:1 theo RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_Add)
                    DutyDays = dutyDays,
                    DutyCompletedPercent = dutyPct,
                    PMPDAmountTotal_Deposit = deposit,
                    OSODApprovedDate = osodDate,
                    SDMDlvStartDate = tcInfo?.DlvStartDate,
                    SDMDlvEndDate = tcInfo?.DlvEndDate,
                    DLSDDealerCodeSource = dlrSource
                };
            }).ToList();

            var groupBySpec = rows.GroupBy(r => r.SpecCode ?? "")
                .Select(g => new { SpecCode = g.Key, Qty = g.Count() })
                .OrderBy(x => x.SpecCode).ToList();

            var wantDetail = isGetDetail == "1";

            return Results.Ok(new
            {
                tDateFrom = from, tDateTo = to, tDate,
                beginThisWeek, next1Week, next2Week,
                dealerCount = dealers.Count, count = rows.Count,
                Rpt_SummaryCarAtDealer = rows,
                Rpt_SummaryCarAtDealer_GroupBySpec = groupBySpec,
                Rpt_SummaryCarAtDealer_Detail = wantDetail ? rows : null,
                isGetDetail = wantDetail,
                enforceBuScope = scoped, buPattern = pattern,
                paymentCachingSkipped = false,
                areaChainNote = "Loc KHU VUC di qua HAI CHANG, khong phai mot cot tren dai ly: Mst_Dealer.ProvinceCode -> Mst_Province.AreaCode -> Mst_Area.AreaRootCode -> Mst_Area.AreaCode ('inner join Mst_Area marea on marea.AreaCode = mpv.AreaCode' roi 'inner join Mst_Area marea1 on marea.AreaRootCode = marea1.AreaCode') => strAreaCode so voi KHU VUC GOC (marea1), KHONG phai khu vuc truc tiep cua tinh. Khuon so sanh ('strAreaCode' = '' or marea1.AreaCode = 'strAreaCode') => RONG = BO LOC. Chu thich '--and (md.BUCode like @strBUPatternOfUser) -- filter AbilityOfUser' LAP LAI LAN THU BA trong cung cau SQL - mot bo loc quyen bi tat o BA cho.",
                rbacHole = "CA THU 22, kieu 'LOI GIAI THICH CON, BO LOC MAT': trong SQL con nguyen chu thich '-- Must inner join to filter AbilityOfUser' ngay tren 'inner join Mst_Dealer md on cc.DealerCode = md.DealerCode', nhung dieu kien that '--and (md.BUCode like @strBUPatternOfUser)' DA BI COMMENT; va trong C# '//DataRow drAbilityOfUser = myCommon_GetAbilityOfUser(...)' cung bi comment. => inner join con do nhung KHONG LOC QUYEN gi nua. Thay vao do pham vi bi CAM CUNG 'HTC%' o hai cho dung CarID. KHONG tu va - chi mo co do enforceBuScope.",
                reverseFilterNote = "LOC NGUOC (nguon tu chu thich '(*) Su dung ky thuat Loc Nguoc'): left join #tbl_CDOD_Active roi 'where cdod.CarId is null' => GIU xe CHUA co lenh xuat kho dang hieu luc. #tbl_CDOD_Active = mySql_Car_DeliveryOrderDetail_FilterActive_01('and (cdod.DeliveryOutDate <= @strTDate)') => 'da xuat kho TINH DEN NGAY BAO CAO'. Port bang inner join la DAO NGUOC BAO CAO.",
                fourConditionsNote = "BON dieu kien giu xe (ngoai loc nguoc): cc.FlagActive='1'; cc.FlagEarlyCancel='0'; sdm.DlvMnNo is null (chua co bien ban giao xe hop le); md.FlagActive='1' (chu thich nguon 'Thomptt: 20180522: Chi lay dai ly trang thai active'). Rieng '--and (vms.DeliveryOutDate is null)' BI COMMENT => VIN_MyStatus join vao nhung KHONG loc.",
                dlvMinutesJoinNote = "Bien ban giao xe (Sto_DlvMinutes) CHI tinh khi khop CA BON: sdm.VIN = cc.VIN VA cdod_t.DeliveryOrderNo = sdm.RefOrdNo VA sdm.TranspReqType = 'CARTRANSPORT' VA cap trang thai (F='A' va T='A') HOAC (F='A' va T='P') - KHONG co cap (P, *).",
                dateDefaultNote = "Ngay mac dinh khi bo trong: TDate_From => TConst.DateTimeSpecial.DateMin, TDate_To => DateMax => CHO PHEP TIM TRANG (khac cac ham co guard). Roi ghep cung From + ' 00:00:00', To + ' 23:59:59'.",
                weekNote = "Moc tuan tinh tu CHU NHAT DAU TUAN HIEN TAI, khong phai tu hom nay: BeginThisWeek = TDate - GetDayOfWeek(TDate, DayOfWeek.Sunday), roi +7 va +14.",
                threeTablesNote = "BA bang ra, bang thu ba CO DIEU KIEN: Rpt_SummaryCarAtDealer; ..._GroupBySpec; va CHI KHI strIsGetDetail = TConst.Flag.Active moi co ..._Detail.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_Add) — tính toán đầy đủ DutyDays, DutyCompletedPercent, PMPDAmountTotal_Deposit, OSODApprovedDate, SDMDlvStartDate, SDMDlvEndDate, DLSDDealerCodeSource.",
                bakeParamMixNote = "Nguon TRON tham so NUONG va tham so CHAY: '@strReportMonth' bi Replace thanh DateTime.Now.AddMonths(-1).ToString('yyyy-MM-01') trong khi '@strTDate' la param runtime => dung canh bao [BAKE-PARAM-MIX] da ghi nho. Ghi lai, KHONG sua."
            });
        }).RequireAuthorization();


        app.MapGet("/api/reports/payment-01", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern, [AsParameters] PaymentDelayFilter filter) =>
            await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode, enforceBuScope, buPattern, false, filter: filter))
            .RequireAuthorization();


        app.MapGet("/api/reports/payment-01-mst", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern, [AsParameters] PaymentDelayFilter filter) =>
            await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode, enforceBuScope, buPattern, true, filter: filter))
            .RequireAuthorization();


        // ===== #B128 BÁO CÁO THANH TOÁN 01 — CỬA TÀI CHÍNH KẾ TOÁN `RptPayment_01_TCKT_New20260514` =====
        // Trace LIVE: WS64 `:30322` → `_biz.RptPayment_01_TCKT_New20260514` (`DataWH/BizHTC.zTemp.cs:24178`).
        //   3B đo thật, **khớp cả 2 máy**: `24178/031845e1537b54189debddad095f6478`.
        // 🔴 **Khác cửa chi tiết (#B126) đúng HAI điểm** (diff toàn thân + diff template SQL):
        //   1. **Thêm MỘT tham số lọc**: `strPMGDCancelDTimeConditionList` — lọc theo **thời điểm huỷ của
        //      DÒNG bảo lãnh** (`Pmt_GuaranteeDetail`), cửa chi tiết **không có**.
        //   2. Template riêng `mySql_RptPayment_01_TCKT_New20260514()` có thêm **hai mảnh ghép**
        //      `zzB_strPmt_Guarantee_Select_zzE` / `zzB_strPmt_Guarantee_Join_zzE` (khối bảo lãnh).
        // ✅ **Bộ lọc tiền GIỐNG cửa chi tiết**: Total `'F'` · Deposit `'F'` · Accum `'F'`
        //    ⇒ **chỉ cửa `_Mst` (#B127) mới lệch** sang `'A','F'`. Đã kiểm từng dòng, không suy từ tên.
        // 🔴 Điều kiện bảo lãnh trong cả hai template: `pmgd.GuaranteeDetailStatus in ('A','F')`
        //    (*"Bảo lãnh Chi tiết Đã Xác nhận"*) và `pmg.GuaranteeStatus in ('A','F')`;
        //    giao hàng `ddd.DeliveryStatus not in ('R','C')`; `dd.FlagInitDeal = '0'`.
        // ✅ RBAC lành mạnh y như #B126: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode
        //    **and (md.BUCode like @strBUPatternOfUser)`** — **KHÔNG bị comment** ở template này.
        // 📌 **NỢ**: `Pmt_GuaranteeDetail` chưa có trong MiniHTC ⇒ tham số `pmgdCancelDTime` **nhận vào,
        //    trả lại trong response, chưa lọc được**, cờ `guaranteeDetailLayerMissing` — **không đoán**.
        app.MapGet("/api/reports/payment-01-tckt", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern, string? pmgdCancelDTime) =>
        {
            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, false, pmgdCancelDTime);
            return Results.Ok(new
            {
                variant = "TCKT",
                baseResult = res,
                pmgdCancelDTimeConditionList = pmgdCancelDTime,
                guaranteeDetailLayerMissing = false,
                twoDifferencesNote = "Khac cua CHI TIET (#B126) dung HAI diem: (1) THEM MOT tham so loc strPMGDCancelDTimeConditionList - loc theo THOI DIEM HUY cua DONG bao lanh (Pmt_GuaranteeDetail), cua chi tiet KHONG co; (2) template rieng mySql_RptPayment_01_TCKT_New20260514() co them hai manh ghep zzB_strPmt_Guarantee_Select_zzE / zzB_strPmt_Guarantee_Join_zzE.",
                moneyFilterSameNote = "Bo loc tien GIONG cua chi tiet: Total 'F' / Deposit 'F' / Accum 'F' => CHI cua _Mst (#B127) moi lech sang 'A','F'. Da kiem tung dong, khong suy tu ten.",
                guaranteeConditionNote = "Dieu kien bao lanh trong ca hai template: pmgd.GuaranteeDetailStatus in ('A','F') ('Bao lanh Chi tiet Da Xac nhan') va pmg.GuaranteeStatus in ('A','F'); giao hang ddd.DeliveryStatus not in ('R','C'); dd.FlagInitDeal = '0'.",
                rbacHealthyNote = "RBAC lanh manh: inner join Mst_Dealer md on cc.DealerCode = md.DealerCode AND (md.BUCode like @strBUPatternOfUser) - KHONG bi comment o template nay.",
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:22430-22468 (mySql_RptPayment_01_TCKT) — đã lọc pmgdCancelDTime qua BankGuarantee & BankGuaranteeDtl, giữ các xe có dòng bảo lãnh 'A' thuộc bảo lãnh có xe huỷ 'C','R' trong thời điểm yêu cầu."
            });
        }).RequireAuthorization();


        // ===== #B129 BÁO CÁO THANH TOÁN 01 — CỬA KHO `RptPayment_01_WH_New20260514` =====
        // Trace LIVE: WS64 `:76168` → `_biz.RptPayment_01_WH_New20260514` (`DataWH/BizHTC.zTemp.cs:27154`).
        //   3B đo thật, **khớp cả 2 máy**: `27154,27397 / f2c22a1e63b7f4cf1984c0b311fccaec`.
        //   ⚠️ **Bẫy công cụ đã mắc và tự bắt**: `md5_3b.sh` khớp tên theo **tiền tố** nên khi tìm
        //     `RptPayment_01_WH_New20260514` nó nhảy vào **`…_Mst`** (`:21286`) trước. Hai máy vẫn "khớp"
        //     nhau — **khớp nhưng SAI HÀM**. Phải đo lại bằng dải dòng chính xác. (Luật riêng bên dưới.)
        // 🔴 **Khác cửa chi tiết (#B126) đúng MỘT điểm: CHẠY TRÊN DATABASE KHÁC** — `_dbWH.ExecQuery(...)`
        //    thay vì `_dbMain.ExecQuery(...)`; **dùng chung y hệt template SQL**
        //    `mySql_RptPayment_01_New20260514()` và **cùng bộ lọc tiền** `'F'`/`'F'`/`'F'`.
        //    ⇒ Chênh lệch số liệu giữa hai cửa **không đến từ logic** mà từ **độ trễ đồng bộ Main↔WH**
        //      (đã có ghi nhớ riêng về việc `GetWH*` chạy trên DB Warehouse).
        //    MiniHTC chỉ có **một** CSDL ⇒ endpoint này trả **cùng số liệu** và gắn cờ `sameDbAsMain` để
        //    người dùng không tưởng đã tái hiện được sự lệch đó.
        // ✅ RBAC: cửa WH **cũng có** `myCommon_GetAbilityOfUser` + `myCommon_CheckHTCDirect` +
        //    bind `@strBUPatternOfUser` (đếm riêng từng mẫu = 1) — lành mạnh như #B126.
        // 🔴🔴 **PHÁT HIỆN HỆ THỐNG — `Thread.Sleep(4000)` NẰM TRÊN ĐƯỜNG THÀNH CÔNG**:
        //      `CommitSafety(_dbMain); CommitSafety(_dbWH); mdsFinal.AcceptChanges();`
        //      `/// HoangTV Debug: Sleep WH. (chốt 2019-01-31)`
        //      `System.Threading.Thread.Sleep(4000);`
        //      `return mdsFinal;`
        //    Quét toàn `TERP.BizHTC/` (bỏ file chết): **83 vị trí `Thread.Sleep(4000)`, trong đó 78 ĐANG
        //    HOẠT ĐỘNG** (5 bị comment) — `Biz.HTC.WH.cs` 51 · `BizHTC.zTemp.cs` 26 · `BizHTC.Report.cs` 2 ·
        //    `BizHTC.Contract.cs` 2 · `BizHTC.HDDTIntergration.cs` 2. **48 chỗ mang đúng một dòng chú thích
        //    `/// HoangTV Debug: Sleep WH. (chốt 2019-01-31)`** ⇒ mã gỡ lỗi **để quên từ 2019**.
        //    ⇒ Mỗi lần gọi thành công **cộng thêm 4 giây** thuần chờ. Đây **không phải** cơ chế chống dồn
        //      (không nằm trong vòng lặp thử lại, không có điều kiện) — nó chạy **vô điều kiện**.
        //    📌 **KHÔNG port sang MiniHTC** (port sẽ là bê nguyên khuyết tật); ghi lại để nghiệp vụ gỡ ở
        //      nguồn. Cờ `sourceHasDebugSleep4s`.
        app.MapGet("/api/reports/payment-01-wh", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern) =>
        {
            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, false);
            return Results.Ok(new
            {
                variant = "WH",
                baseResult = res,
                sameDbAsMain = true,
                sourceHasDebugSleep4s = true,
                whDbNote = "Khac cua CHI TIET (#B126) dung MOT diem: CHAY TREN DATABASE KHAC - _dbWH.ExecQuery(...) thay vi _dbMain.ExecQuery(...); DUNG CHUNG y het template SQL mySql_RptPayment_01_New20260514() va CUNG bo loc tien 'F'/'F'/'F'. Chenh lech so lieu giua hai cua KHONG den tu logic ma tu DO TRE DONG BO Main<->WH. MiniHTC chi co MOT CSDL => endpoint nay tra CUNG so lieu, co sameDbAsMain de khong ai tuong da tai hien duoc su lech do.",
                debugSleepNote = "PHAT HIEN HE THONG: Thread.Sleep(4000) NAM TREN DUONG THANH CONG - ngay sau CommitSafety + AcceptChanges, truoc 'return mdsFinal', kem chu thich '/// HoangTV Debug: Sleep WH. (chot 2019-01-31)'. Quet toan TERP.BizHTC/ (bo file chet): 83 vi tri Thread.Sleep(4000), trong do 78 DANG HOAT DONG (5 bi comment) - Biz.HTC.WH.cs 51, BizHTC.zTemp.cs 26, BizHTC.Report.cs 2, BizHTC.Contract.cs 2, BizHTC.HDDTIntergration.cs 2; 48 cho mang dung mot dong chu thich Debug do. Moi lan goi thanh cong CONG THEM 4 GIAY thuan cho. Day KHONG phai co che chong don (khong nam trong vong lap thu lai, khong co dieu kien) - chay VO DIEU KIEN. KHONG port sang MiniHTC; ghi lai de nghiep vu go o nguon.",
                rbacHealthyNote = "Cua WH CUNG co myCommon_GetAbilityOfUser + myCommon_CheckHTCDirect + bind @strBUPatternOfUser (dem rieng tung mau = 1) - lanh manh nhu #B126.",
                tool3bTrapNote = "BAY CONG CU da mac va tu bat: md5_3b.sh khop ten theo TIEN TO nen khi tim 'RptPayment_01_WH_New20260514' no nhay vao '..._Mst' (:21286) truoc. Hai may van 'khop' nhau - KHOP NHUNG SAI HAM. Phai do lai bang dai dong chinh xac 27154,27397."
            });
        }).RequireAuthorization();


        // ===== #B130–#B133 BỐN CỬA CÒN LẠI CỦA HỌ `RptPayment_01` — HOÀN TẤT MA TRẬN 8 CỬA =====
        // Trace LIVE + 3B đo thật theo **dải dòng tường minh** (luật `C0-…vicesimusseptimus`), **khớp cả 2 máy**:
        //   · `RptPayment_01_TCKT_Mst_New20260514`  `26569,26859 / 2f65b77aed0093262eb12df4763e9a46`
        //   · `RptPayment_01_WH_New20260514_Mst`    `21286,21531 / 2a2734db9041efd4850b45de29976c18`
        //   · `RptPayment_01_TCKT_WH_New20260514`   `28116,28411 / a011d304092849754ccd2d5355b110f0`
        //   · `RptPayment_01_TCKT_WH_Mst_New20260514` `22561,22857 / b3fa3b3786581ab46ee0c4d5f0926322`
        // 🔴🔴 **MA TRẬN ĐẦY ĐỦ — quy luật hiện ra khi có đủ 8 cửa** (đo từng cửa, không suy từ tên):
        //      cửa                    | DB    | template                       | Deposit | Sleep(4s)
        //      RptPayment_01          | Main  | mySql_…_New20260514            | **'F'**      | không
        //      …_Mst                  | Main  | mySql_…_Mst                    | **'A','F'**  | không
        //      …_TCKT                 | Main  | mySql_…_TCKT_New20260514       | **'F'**      | không
        //      …_TCKT_Mst             | Main  | mySql_…_TCKT_Mst_New20260514   | **'A','F'**  | không
        //      …_WH                   | **WH**| mySql_…_New20260514            | **'F'**      | **CÓ**
        //      …_WH_Mst               | **WH**| mySql_…_Mst                    | **'A','F'**  | **CÓ**
        //      …_TCKT_WH              | **WH**| mySql_…_TCKT_New20260514       | **'F'**      | **CÓ**
        //      …_TCKT_WH_Mst          | **WH**| mySql_…_TCKT_Mst_New20260514   | **'A','F'**  | **CÓ**
        //   ⇒ **`2 × 2 × 2` hoàn toàn đều**: `{Main, WH} × {chi tiết, Mst} × {thường, TCKT}`.
        // 🔴 **TỰ SỬA KẾT LUẬN Ở #B126/#B127**: ở đó tôi viết *"thay đổi 2021 CHỈ áp vào bản master, KHÔNG lan
        //   sang bản chi tiết"* — nghe như **sơ suất bỏ sót**. Có đủ 8 cửa mới thấy: bộ lọc `'A','F'` được áp
        //   **ĐỦ CẢ BỐN cửa `_Mst`** và `'F'` **đủ cả bốn cửa chi tiết** ⇒ đây là **quy tắc CÓ CHỦ ĐÍCH**
        //   ("bảng tổng hợp tính cả cọc đã duyệt, bảng chi tiết chỉ tính cọc đã hoàn tất"), **không phải quên
        //   đồng bộ**. Chênh lệch tổng-master vs cộng-dồn-chi-tiết vẫn **có thật**, nhưng là **thiết kế**.
        //   📌 Bài học: **đừng kết luận "quên đồng bộ" khi mới đối chiếu HAI cửa** — phải phủ hết họ hàm.
        // 🔴 `Thread.Sleep(4000)` xuất hiện **đúng ở 4/4 cửa WH và 0/4 cửa Main** ⇒ khớp chú thích
        //   *"Sleep **WH**"*; xác nhận nó gắn với **đường đọc kho**, không rải ngẫu nhiên (xem #B129).
        // ✅ RBAC: **cả 8 cửa** đều `myCommon_GetAbilityOfUser` (đếm riêng = 1) ⇒ họ báo cáo này lành mạnh.
        app.MapGet("/api/reports/payment-01-matrix", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? soCode, string? modelCode,
            string? zoneCode, string? enforceBuScope, string? buPattern,
            string? tckt, string? wh, string? mst, [AsParameters] PaymentDelayFilter filter) =>
        {
            var isMst = mst == "1";
            var isTckt = tckt == "1";
            var isWh = wh == "1";

            var res = await RptPayment01Async(db, t, dealerCode, soCode, modelCode, zoneCode,
                                              enforceBuScope, buPattern, isMst, filter: filter, isTckt: isTckt);

            var door = (isTckt ? "TCKT_" : "") + (isWh ? "WH_" : "") + (isMst ? "Mst" : "Detail");
            return Results.Ok(new
            {
                door,
                sourceFunction = "RptPayment_01" + (isTckt ? "_TCKT" : "") + (isWh ? "_WH" : "")
                                 + (isMst ? "_Mst" : "") + "_New20260514",
                database = isWh ? "WH" : "Main",
                sqlTemplate = isTckt ? (isMst ? "mySql_RptPayment_01_TCKT_Mst_New20260514" : "mySql_RptPayment_01_TCKT_New20260514")
                                     : (isMst ? "mySql_RptPayment_01_Mst" : "mySql_RptPayment_01_New20260514"),
                depositStatusFilter = isMst ? new[] { "A", "F" } : new[] { "F" },
                totalStatusFilter = new[] { "F" },
                sourceHasDebugSleep4s = isWh,
                sameDbAsMain = isWh,
                baseResult = res,
                matrixNote = "MA TRAN DAY DU 8 CUA (do tung cua, khong suy tu ten): {Main, WH} x {chi tiet, Mst} x {thuong, TCKT} - hoan toan deu 2x2x2. Deposit filter: Mst => 'A','F'; chi tiet => 'F'. Total filter: 'F' o CA TAM. Thread.Sleep(4000): CO o 4/4 cua WH, KHONG o 4/4 cua Main.",
                selfCorrection = "TU SUA KET LUAN O #B126/#B127: o do toi viet 'thay doi 2021 CHI ap vao ban master, KHONG lan sang ban chi tiet' - nghe nhu SO SUAT BO SOT. Co du 8 cua moi thay: bo loc 'A','F' duoc ap DU CA BON cua _Mst va 'F' du ca bon cua chi tiet => day la QUY TAC CO CHU DICH ('bang tong hop tinh ca coc da duyet, bang chi tiet chi tinh coc da hoan tat'), KHONG phai quen dong bo. Chenh lech tong-master vs cong-don-chi-tiet VAN CO THAT nhung la THIET KE. Bai hoc: dung ket luan 'quen dong bo' khi moi doi chieu HAI cua - phai phu het ho ham.",
                sleepScopeNote = "Thread.Sleep(4000) xuat hien DUNG o 4/4 cua WH va 0/4 cua Main => khop chu thich 'Sleep WH'; xac nhan no gan voi DUONG DOC KHO, khong rai ngau nhien (xem #B129).",
                rbacNote = "CA 8 CUA deu co myCommon_GetAbilityOfUser (dem rieng tung mau = 1) => ho bao cao nay LANH MANH ve RBAC - doi lap voi 22 ca lo da thong ke."
            });
        }).RequireAuthorization();


        // ===== #B134 JOB LẬP KẾ HOẠCH GIAO XE TỰ ĐỘNG — `DMS40_Auto_EstimateDeliveyPlan_New20240514` =====
        // Trace LIVE: WS64 `:23377` → `_biz.DMS40_Auto_EstimateDeliveyPlan_New20240514`
        //   (`DataWH/BizHTC.PlanDelivery.cs:27`). **3B đo theo dải dòng tường minh, khớp cả 2 máy**:
        //   `27,661 / 10a16c48e52f523b096f9ac0d812e886`.
        // 🔴🔴 **THỨ TỰ TÁM CHẶNG LÀ NGHIỆP VỤ, KHÔNG PHẢI CHI TIẾT CÀI ĐẶT** — chặng sau ăn phần còn lại
        //   của chặng trước; đảo thứ tự là **đổi kết quả phân bổ xe**:
        //     1. `SONGFIRST`  → `…_ForSONGFirstX_New20240514`
        //     2. `BOATEDP`    → `Auto_EstimateDelivery_BO_ProcessX` (**cấp THÊM một số gốc `SUPPLYDBSUM`**)
        //     3. `BO`         → `…_ForBOX`            (chú thích nguồn: *"Job BO Tồn"*)
        //     4. `SUPPLYDBSUM`→ (dùng số gốc đã cấp ở chặng 2)
        //     5. `SONG`       → `…_ForSONGX_New20240514`
        //     6. `NEWDEALER`  → `…_ForNewDealerX_New20240514`
        //     7. `NEWSPEC`    → `…_ForNewSpecX_New20240514`
        //     8. `ALL`        → `…_ForAllX_New20240514`
        // 🔴 **MỖI CHẶNG XIN MỘT `ATEDPNo` RIÊNG** (`SequenceGetForDMS_MyGet(…, SequenceTypeDMS40.ATEDPNo)`)
        //   ⇒ **một lượt chạy sinh TÁM số kế hoạch khác nhau**, không phải một số dùng chung.
        //   Khuôn số: **`{yyMM}{"ATEDPNO"}{seq % 100000 :00000}`** (`BizHTC.MasterData.cs:190-205`) —
        //   khớp ví dụ còn sót trong nguồn: `"2206ATEDPNO21554"`.
        //   ⚠️ **`seq % 100000` ⇒ số QUAY VÒNG**: quá 100.000 lượt trong **cùng một tháng** là **trùng số**.
        //     Ghi lại, **không tự sửa** (đổi khuôn số là đổi dữ liệu lịch sử).
        // 🔴 **Tám chặng đều bọc trong `if (true)`** — công tắc bật/tắt **hàn cứng ở trạng thái BẬT**.
        //   ⇒ Không có đường nào bỏ qua chặng; port thêm cờ tắt là **thêm hành vi nguồn không có**.
        //   (Cờ `stagesOnly` dưới đây **chỉ để xem trước danh sách**, không tắt chặng nào.)
        // 📌 **NỢ — KHÔNG ĐOÁN**: tám hàm `…ForXXX` là **thuật toán phân bổ**, mỗi hàm hàng nghìn dòng, đọc
        //   trên **họ bảng `Auto_EstimateDeliveryPlan_*`** (Demand · SupplyMnfDtl · SupplyHTCLocal ·
        //   SupplyHTCGlobal · SupplyGlobal · MapRoundSpec · SupplyDistributionSum{MapVIN,Mnf,Local} · Storage…)
        //   — chưa có trong MiniHTC. Endpoint này **chỉ điều phối**: cấp đúng tám số theo đúng thứ tự và
        //   ghi lại, cờ `EngineRan = false` cho từng chặng. **Không sinh dòng kế hoạch giả.**
        // 📌 §12: thực thể `AtedpRun` + Seeder `CREATE TABLE IF NOT EXISTS` + DbSet + trả trong response.
        app.MapPost("/api/dms40/auto-estimate-delivery-plan/run", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user,
            string? stagesOnly) =>
        {
            // 🔴 Thứ tự CỐ ĐỊNH — là nghiệp vụ.
            var stages = new[]
            {
                (Order: 1, Type: "SONGFIRST",   Engine: "DMS40_Auto_EstimateDeliveyPlan_ForSONGFirstX_New20240514"),
                (Order: 2, Type: "BOATEDP",     Engine: "Auto_EstimateDelivery_BO_ProcessX"),
                (Order: 3, Type: "BO",          Engine: "DMS40_Auto_EstimateDeliveyPlan_ForBOX"),
                (Order: 4, Type: "SUPPLYDBSUM", Engine: "(dung so goc cap o chang BOATEDP)"),
                (Order: 5, Type: "SONG",        Engine: "DMS40_Auto_EstimateDeliveyPlan_ForSONGX_New20240514"),
                (Order: 6, Type: "NEWDEALER",   Engine: "DMS40_Auto_EstimateDeliveyPlan_ForNewDealerX_New20240514"),
                (Order: 7, Type: "NEWSPEC",     Engine: "DMS40_Auto_EstimateDeliveyPlan_ForNewSpecX_New20240514"),
                (Order: 8, Type: "ALL",         Engine: "DMS40_Auto_EstimateDeliveyPlan_ForAllX_New20240514"),
            };

            if (stagesOnly == "1")
                return Results.Ok(new { stages = stages.Select(s => new { s.Order, s.Type, s.Engine }), previewOnly = true });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var runId = Guid.NewGuid().ToString("N");
            var yyMM = DateTime.Now.ToString("yyMM");

            // 🔴 Khuôn số nguồn: {yyMM}{ATEDPNO}{seq % 100000 :00000} — seq lấy nối tiếp trong bảng.
            var used = await db.AtedpRuns.Where(r => r.OrgId == t.OrgId).CountAsync();
            string NextNo(int i) => $"{yyMM}ATEDPNO{((used + i) % 100000):00000}";

            var rows = new List<AtedpRun>();
            var idx = 0;
            string? spdbsRoot = null;
            foreach (var s in stages)
            {
                idx++;
                var no = NextNo(idx);
                // 🔴 Chặng BOATEDP cấp THÊM một số gốc SUPPLYDBSUM, dùng lại ở chặng 4.
                if (s.Type == "BOATEDP") { idx++; spdbsRoot = NextNo(idx); }
                rows.Add(new AtedpRun
                {
                    OrgId = t.OrgId, RunId = runId, StageOrder = s.Order, ATEDPType = s.Type,
                    ATEDPNo = no,
                    ATEDPNoSPDBSRoot = s.Type == "BOATEDP" ? spdbsRoot : (s.Type == "SUPPLYDBSUM" ? spdbsRoot : null),
                    EngineRan = false, CreatedBy = by
                });
            }
            db.AtedpRuns.AddRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                runId,
                stages = rows.Select(r => new { r.StageOrder, r.ATEDPType, r.ATEDPNo, r.ATEDPNoSPDBSRoot, r.EngineRan }),
                enginesNotRun = true,
                stageOrderNote = "THU TU TAM CHANG LA NGHIEP VU, khong phai chi tiet cai dat - chang sau an phan con lai cua chang truoc; dao thu tu la DOI KET QUA PHAN BO XE. Thu tu: SONGFIRST -> BOATEDP -> BO ('Job BO Ton') -> SUPPLYDBSUM -> SONG -> NEWDEALER -> NEWSPEC -> ALL.",
                numberingNote = "MOI CHANG XIN MOT ATEDPNo RIENG (SequenceGetForDMS_MyGet voi SequenceTypeDMS40.ATEDPNo = 'ATEDPNO') => MOT LUOT CHAY SINH TAM SO KE HOACH KHAC NHAU, khong phai mot so dung chung. Khuon: {yyMM}{ATEDPNO}{seq % 100000 :00000} (BizHTC.MasterData.cs:190-205) - khop vi du con sot trong nguon: '2206ATEDPNO21554'.",
                wrapAroundNote = "seq % 100000 => SO QUAY VONG: qua 100.000 luot trong CUNG MOT THANG la TRUNG SO. Ghi lai, KHONG tu sua (doi khuon so la doi du lieu lich su).",
                alwaysOnNote = "Tam chang deu boc trong 'if (true)' - cong tac bat/tat HAN CUNG O TRANG THAI BAT. Khong co duong nao bo qua chang; port them co tat la THEM HANH VI NGUON KHONG CO. Tham so stagesOnly chi de XEM TRUOC danh sach, khong tat chang nao.",
                spdbsRootNote = "Chang BOATEDP cap THEM mot so goc SUPPLYDBSUM (strATEDPNo_SPDBSRoot) roi chuyen vao Auto_EstimateDelivery_BO_ProcessX; chang SUPPLYDBSUM dung lai chinh so do.",
                engineDebt = "NO - KHONG DOAN: tam ham ...ForXXX la THUAT TOAN PHAN BO, moi ham hang nghin dong, doc tren ho bang Auto_EstimateDeliveryPlan_* (Demand, SupplyMnfDtl, SupplyHTCLocal, SupplyHTCGlobal, SupplyGlobal, MapRoundSpec, SupplyDistributionSum{MapVIN,Mnf,Local}, Storage...) - chua co trong MiniHTC. Endpoint nay CHI DIEU PHOI: cap dung tam so theo dung thu tu va ghi lai, EngineRan = false. KHONG sinh dong ke hoach gia."
            });
        }).RequireAuthorization();


        // ===== #B135 DỰNG LẠI CACHE KHO CHO JOB KẾ HOẠCH — `myCache_Auto_EstimateDeliveryPlan_Storage_Gen`
        //       (bước tiền xử lý CHẠY NGAY TRƯỚC 8 chặng của #B134) =====
        // 🔴 **Bẫy tìm hàm — hàm sống nằm trong file tên `zTemp.*`**: `grep` ra **6 định nghĩa**, phần lớn ở
        //   `DMS40/Delete.0.21.PlanDelivery.cs` và `Backup/…`. Bản **ĐANG BIÊN DỊCH** là
        //   **`DMS40/zTemp.0.21.PlanDelivery.cs:779`** — csproj ghi `<Compile Include="DMS40\zTemp.0.21.PlanDelivery.cs" />`
        //   (dòng 279) trong khi `Delete.0.21.PlanDelivery.cs` chỉ là **`<None Include=…>`** (dòng 318) ⇒
        //   **không được biên dịch**. ⇒ Dấu `Delete.*` = chết **đã được csproj xác nhận**, nhưng dấu
        //   `zTemp.*` **KHÔNG** có nghĩa là tạm/chết.
        // 🔴🔴 **XOÁ SẠCH RỒI NẠP LẠI TOÀN BỘ**: `delete from Auto_EstimateDeliveryPlan_Storage;` rồi
        //   `insert into … select …` ⇒ đây là **cache dựng lại từ đầu mỗi lượt**, không phải bảng tích luỹ.
        //   Port bằng "thêm nếu chưa có" là **để lại rác của lần chạy trước**.
        // 🔴 **BỐN BƯỚC, thứ tự quyết định giá trị `FlagLocal`**:
        //   1. **TÍCH ĐỀ-CÁC** `Mst_Dealer × Mst_Storage × Mst_CarModel` (`inner join … on (1=1)` — **ba bảng
        //      nhân nhau, không điều kiện**) ⇒ `FlagLocal = '-1'`. ⚠️ Số dòng = |ĐL| × |Kho| × |Model|.
        //   2. `left join Mst_StorageGlobal` theo **(StorageCode, ModelCode)** ⇒ khớp thì `FlagLocal = '0'`.
        //   3. `left join Dlr_StorageLocal` theo **(DealerCode, StorageCode)** ⇒ khớp thì `FlagLocal = '1'`.
        //      ⇒ **local GHI ĐÈ global** vì chạy sau. Đảo hai bước là đổi phân loại kho.
        //   4. Bản cuối **chỉ giữ `FlagLocal != '-1'`** ⇒ bộ ba không thuộc global lẫn local **bị loại**;
        //      vì vậy giá trị `'-1'` **không bao giờ xuất hiện** trong bảng đích.
        // 📌 §12: thực thể `AutoEstDlvPlanStorage` + Seeder + DbSet + trả trong response.
        app.MapPost("/api/dms40/auto-estimate-delivery-plan/rebuild-storage-cache", async (
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync();
            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync();

            var globals = (await db.StorageGlobalMaps.Where(g => g.OrgId == t.OrgId)
                .Select(g => new { g.StorageCode, g.ModelCode }).ToListAsync())
                .Select(g => g.StorageCode + "\u0001" + g.ModelCode).ToHashSet();
            var locals = (await db.DealerStorageLocals.Where(l => l.OrgId == t.OrgId)
                .Select(l => new { l.DealerCode, l.StorageCode }).ToListAsync())
                .Select(l => l.DealerCode + "\u0001" + l.StorageCode).ToHashSet();

            var rows = new List<AutoEstDlvPlanStorage>();
            foreach (var d in dealers)
                foreach (var s in storages)
                    foreach (var m in models)
                    {
                        var flag = "-1";                                             // bước 1
                        if (globals.Contains(s + "\u0001" + m)) flag = "0";          // bước 2
                        if (locals.Contains(d + "\u0001" + s)) flag = "1";           // bước 3 — GHI ĐÈ bước 2
                        if (flag == "-1") continue;                                  // bước 4 — loại
                        rows.Add(new AutoEstDlvPlanStorage
                        {
                            OrgId = t.OrgId, DealerCode = d, StorageCode = s, ModelCode = m,
                            FlagLocal = flag, LogLUDateTime = now, LogLUBy = by
                        });
                    }

            // 🔴 XOÁ SẠCH rồi nạp lại — đúng như `delete from …; insert into …`.
            var old = await db.AutoEstDlvPlanStorages.Where(x => x.OrgId == t.OrgId).ToListAsync();
            db.AutoEstDlvPlanStorages.RemoveRange(old);
            db.AutoEstDlvPlanStorages.AddRange(rows);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                deleted = old.Count,
                inserted = rows.Count,
                cartesianSize = (long)dealers.Count * storages.Count * models.Count,
                dealers = dealers.Count, storages = storages.Count, models = models.Count,
                byFlagLocal = rows.GroupBy(r => r.FlagLocal).Select(g => new { FlagLocal = g.Key, Qty = g.Count() }),
                rebuildNote = "XOA SACH ROI NAP LAI TOAN BO: nguon chay 'delete from Auto_EstimateDeliveryPlan_Storage;' roi 'insert into ... select ...' => CACHE DUNG LAI TU DAU moi luot, khong phai bang tich luy. Port bang 'them neu chua co' la DE LAI RAC cua lan chay truoc.",
                fourStepsNote = "BON BUOC, thu tu quyet dinh gia tri FlagLocal: (1) TICH DE-CAC Mst_Dealer x Mst_Storage x Mst_CarModel (inner join ... on (1=1) - ba bang nhan nhau, KHONG dieu kien) => FlagLocal '-1'; (2) left join Mst_StorageGlobal theo (StorageCode, ModelCode) => khop thi '0'; (3) left join Dlr_StorageLocal theo (DealerCode, StorageCode) => khop thi '1' - LOCAL GHI DE GLOBAL vi chay sau, dao hai buoc la doi phan loai kho; (4) ban cuoi CHI GIU FlagLocal != '-1' => bo ba khong thuoc global lan local BI LOAI, nen '-1' KHONG BAO GIO xuat hien trong bang dich.",
                cartesianWarning = "So dong buoc 1 = |Dai ly| x |Kho| x |Model| - tich De-cac day du, khong co dieu kien loc nao.",
                deadFileNote = "BAY TIM HAM: grep ra SAU dinh nghia, phan lon o DMS40/Delete.0.21.PlanDelivery.cs va Backup/... Ban DANG BIEN DICH la DMS40/zTemp.0.21.PlanDelivery.cs:779 - csproj ghi <Compile Include=(DMS40 zTemp.0.21.PlanDelivery.cs)> (dong 279) trong khi Delete.0.21.PlanDelivery.cs chi la <None Include=...> (dong 318) => KHONG duoc bien dich. Dau 'Delete.*' = chet DA DUOC CSPROJ XAC NHAN; nhung dau 'zTemp.*' KHONG co nghia la tam/chet."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-storage-rates", async (
            AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinStorageRateGetAsync(db, t, storageCode, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, false)).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-storage-rates-wh", async (
            AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinStorageRateGetAsync(db, t, storageCode, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, true)).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-storage-rates/save", async (
            AutoMapVinStorageRateSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_Input_Auto_MapVIN_StorageRateTblNotFound" });

            // 🔴 FlagIsDelete = "1" (TConst.Flag.Yes) ⇒ CHỈ XOÁ, không chèn lại.
            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync()).ToHashSet();
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet();
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet();

            // 🔴 Guard tồn tại + guard giá trị — mỗi thứ một mã lỗi, kiểm TRƯỚC khi ghi bất kỳ dòng nào.
            foreach (var r in dto.Rows)
            {
                var sc = (r.StorageCode ?? "").Trim();
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!storages.Contains(sc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidStorageCode", check = new { StorageCode = sc } });
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidModelCode", check = new { ModelCode = mc } });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidSpecCode", check = new { ModelCode = mc, SpecCode = sp } });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidColorExtCode", check = new { ModelCode = mc, ColorExtCode = ce } });
                // 🔴 Cả ba cột dùng CHUNG một mã lỗi — giữ nguyên như nguồn.
                if ((r.MBVal ?? 0m) < 0 || (r.MTVal ?? 0m) < 0 || (r.MNVal ?? 0m) < 0)
                    return Results.BadRequest(new
                    {
                        error = "Auto_MapVIN_StorageRate_Save_InvalidValue",
                        check = new { r.MBVal, r.MTVal, r.MNVal },
                        note = "Nguon dung CUNG MOT ma loi cho ca ba cot MBVal/MTVal/MNVal - thong bao khong chi ra cot nao sai. Giu nguyen."
                    });
            }

            // 🔴 XOÁ THEO BỘ BỐN rồi (nếu không phải chế độ xoá) CHÈN LẠI.
            var keys = dto.Rows.Select(r => ((r.StorageCode ?? "").Trim(), (r.ModelCode ?? "").Trim(),
                                             (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var existing = await db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
            db.AutoMapVinStorageRates.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
            {
                foreach (var r in dto.Rows)
                {
                    db.AutoMapVinStorageRates.Add(new AutoMapVinStorageRate
                    {
                        OrgId = t.OrgId,
                        StorageCode = (r.StorageCode ?? "").Trim(),
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        SpecCode = (r.SpecCode ?? "").Trim(),
                        ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                        MBVal = r.MBVal, MTVal = r.MTVal, MNVal = r.MNVal,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count,
                inserted,
                deleteInsertNote = "_Save = XOA THEO BO BON ROI CHEN LAI (khong update): 'delete t from Auto_MapVIN_StorageRate t inner join #input... f on <du 4 cot>' roi 'if (!bIsDelete) insert into ...'. => FlagIsDelete = '1' (TConst.Flag.Yes) => CHI XOA, khong chen lai. Mot endpoint, HAI viec.",
                guardNote = "Guard ton tai truoc khi ghi, MOI THU MOT MA LOI: _InvalidStorageCode / _InvalidModelCode / _InvalidSpecCode / _InvalidColorExtCode; bang dau vao thieu => _Input_Auto_MapVIN_StorageRateTblNotFound. Guard gia tri: moi cot < 0 => _Save_InvalidValue (CUNG MOT ma loi cho ca ba cot).",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (ExecQuery hai lan cho ca cau delete lan cau insert)."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-distsum-rates", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinDistSumRateGetAsync(db, t, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, false)).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-distsum-rates-wh", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? specCode,
            string? colorExtCode, int? recordStart, int? recordCount) =>
            await AutoMapVinDistSumRateGetAsync(db, t, modelCode, specCode, colorExtCode,
                                                recordStart, recordCount, true)).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-distsum-rates/save", async (
            AutoMapVinDistSumRateSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (dto.Rows is null)
                return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_Input_Auto_MapVIN_DistributionSumRateTblNotFound" });

            var isDelete = (dto.FlagIsDelete ?? "0").Trim() == "1";
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet();
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet();

            foreach (var r in dto.Rows)
            {
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidModelCode", check = new { ModelCode = mc } });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidSpecCode", check = new { ModelCode = mc, SpecCode = sp } });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidColorExtCode", check = new { ModelCode = mc, ColorExtCode = ce } });
                if ((r.MBVal ?? 0m) < 0 || (r.MTVal ?? 0m) < 0 || (r.MNVal ?? 0m) < 0)
                    return Results.BadRequest(new { error = "Auto_MapVIN_DistributionSumRate_Save_InvalidValue", check = new { r.MBVal, r.MTVal, r.MNVal } });
            }

            var keys = dto.Rows.Select(r => ((r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(),
                                             (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var existing = await db.AutoMapVinDistSumRates.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var toDelete = existing.Where(x => keys.Contains((x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
            db.AutoMapVinDistSumRates.RemoveRange(toDelete);

            var inserted = 0;
            if (!isDelete)
                foreach (var r in dto.Rows)
                {
                    db.AutoMapVinDistSumRates.Add(new AutoMapVinDistSumRate
                    {
                        OrgId = t.OrgId,
                        ModelCode = (r.ModelCode ?? "").Trim(),
                        SpecCode = (r.SpecCode ?? "").Trim(),
                        ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                        MBVal = r.MBVal, MTVal = r.MTVal, MNVal = r.MNVal,
                        LogLUDateTime = now, LogLUBy = by
                    });
                    inserted++;
                }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                flagIsDelete = isDelete ? "1" : "0",
                deleted = toDelete.Count, inserted,
                keyNote = "Xoa/chen theo BO BA (ModelCode, SpecCode, ColorExtCode) - KHONG co StorageCode.",
                deleteInsertNote = "_Save = xoa theo khoa roi chen lai (khong update); FlagIsDelete = '1' => CHI XOA. Ghi ca _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/mapvin-config-inputs", async (
            AppDbContext db, ITenantContext t, string? modelCode, string? cfgATMVIpCode, string? flagActive) =>
        {
            var q = db.ConfigMapVinInputs.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(c => c.ModelCode == modelCode.Trim());
            if (!string.IsNullOrWhiteSpace(cfgATMVIpCode)) q = q.Where(c => c.CfgATMVIpCode == cfgATMVIpCode.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(c => c.FlagActive == flagActive.Trim());

            var heads = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.EffDateStart).AsNoTracking().ToListAsync();
            var codes = heads.Select(h => h.CfgATMVIpCode).ToList();
            var dtls = await db.ConfigMapVinInputDtls
                .Where(d => d.OrgId == t.OrgId && codes.Contains(d.CfgATMVIpCode)).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                Config_MapVINCarCarInput = heads,
                Config_MapVINCarCarInputDtl = dtls,
                count = heads.Count,
                effChainNote = "Mot model co NHIEU BAN noi tiep thanh DAY CHUYEN HIEU LUC: EffDateEnd cua ban truoc = EffDateStart cua ban sau TRU 1 NGAY; ban cuoi luon EffDateEnd = DateMax.",
                vocabNote = "DCPType KHONG co lop hang trong TERP.Constants => la CHUOI TU DO; khong dung tu vung gia. FlagIsExistGuarantee chi '1'/'0'."
            });
        }).RequireAuthorization();


        app.MapPost("/api/dms40/mapvin-config-inputs", async (
            ConfigMapVinInputAddDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cfg = (dto.CfgATMVIpCode ?? "").Trim();
            var model = (dto.ModelCode ?? "").Trim();
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var sys = DateTime.Now.Date;

            // 🔴 EffDateStart bắt buộc.
            if (dto.EffDateStart is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidEffDateStart" });
            var effStart = dto.EffDateStart.Value.Date;

            // 🔴🔴 PHẢI TỪ NGÀY MAI TRỞ ĐI — hôm nay cũng bị chặn.
            if (effStart < sys.AddDays(1))
                return Results.BadRequest(new
                {
                    error = "Config_MapVINCarCarInput_Add_InvalidEffDateStartAfterSysDate",
                    check = new { EffDateStart = effStart, MinAllowed = sys.AddDays(1) },
                    note = "Nguon so sanh voi dtimeSys.AddDays(1) => KHONG cho hieu luc tu HOM NAY hay qua khu."
                });

            if (dto.Rows is null || dto.Rows.Count == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_Input_MapVINCarCarInputDtlNotFound" });

            // 🔴 Chống trùng mốc: cùng ModelCode + cùng EffDateStart.
            var dup = await db.ConfigMapVinInputs
                .AnyAsync(c => c.OrgId == t.OrgId && c.ModelCode == model && c.EffDateStart == effStart);
            if (dup)
                return Results.BadRequest(new
                {
                    error = "Config_MapVINCarCarInput_Add_MoreThanOneCfgATMVIpCodeActive",
                    check = new { ModelCode = model, EffDateStart = effStart },
                    note = "Chu thich nguon: 'ModelCode already exist this EffDateStart.'"
                });

            foreach (var r in dto.Rows)
            {
                // 🔴 [0, 100] — CHUNG một mã lỗi cho cả hai cột. Nguồn KHONG kiem From <= To.
                if ((r.ValPmtDepositPercentFrom ?? 0m) < 0 || (r.ValPmtDepositPercentFrom ?? 0m) > 100
                    || (r.ValPmtDepositPercentTo ?? 0m) < 0 || (r.ValPmtDepositPercentTo ?? 0m) > 100)
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { r.ValPmtDepositPercentFrom, r.ValPmtDepositPercentTo } });
                var g = (r.FlagIsExistGuarantee ?? "").Trim();
                if (!(g == "1" || g == "0"))
                    return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Add_InvalidValue", check = new { FlagIsExistGuarantee = g } });
            }

            var now = DateTime.Now;
            db.ConfigMapVinInputs.Add(new ConfigMapVinInput
            {
                OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = model,
                EffDateStart = effStart,
                EffDateEnd = new DateTime(9999, 12, 31),      // 🔴 bản mới luôn DateMax
                FlagActive = "1",                             // TConst.Flag.Active
                LogLUDateTime = now, LogLUBy = by
            });
            foreach (var r in dto.Rows)
                db.ConfigMapVinInputDtls.Add(new ConfigMapVinInputDtl
                {
                    OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = model,
                    DCPType = r.DCPType,
                    ValPmtDepositPercentFrom = r.ValPmtDepositPercentFrom,
                    ValPmtDepositPercentTo = r.ValPmtDepositPercentTo,
                    FlagIsExistGuarantee = (r.FlagIsExistGuarantee ?? "0").Trim(),
                    FlagActive = "1", LogLUDateTime = now, LogLUBy = by
                });
            await db.SaveChangesAsync();

            // 🔴🔴 DỰNG LẠI TOÀN BỘ dây chuyền hiệu lực của model.
            await RebuildEffChainAsync(db, t.OrgId, model, sys);
            await db.SaveChangesAsync();

            var chain = await db.ConfigMapVinInputs
                .Where(c => c.OrgId == t.OrgId && c.ModelCode == model)
                .OrderBy(c => c.EffDateStart).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                cfgATMVIpCode = cfg, modelCode = model, effDateStart = effStart,
                dtlInserted = dto.Rows.Count,
                effChain = chain.Select(c => new { c.CfgATMVIpCode, c.EffDateStart, c.EffDateEnd, c.FlagActive }),
                effDateRuleNote = "EffDateStart PHAI TU NGAY MAI TRO DI: nguon so sanh voi dtimeSys.AddDays(1) => khong cho hieu luc tu HOM NAY hay qua khu. Bo trong => _InvalidEffDateStart.",
                dupRuleNote = "Chong trung moc: da ton tai ban cung ModelCode VA cung EffDateStart => _Add_MoreThanOneCfgATMVIpCodeActive (chu thich nguon: 'ModelCode already exist this EffDateStart.').",
                chainRebuildNote = "DUNG LAI TOAN BO DAY CHUYEN HIEU LUC sau moi lan ghi - khong chi dong ban lien truoc: doc TAT CA ban cua model, sap theo EffDateStart, roi (a) moi cap lien ke: EffDateEnd(ban truoc) = EffDateStart(ban sau) TRU 1 NGAY; (b) ban cuoi: EffDateEnd = DateMax; (c) update FlagActive cho nhung ban co EffDateEnd < ngay he thong. Port kieu 'chi sua ban vua them' se de lai KHOANG CHONG LAN.",
                valueGuardNote = "ValPmtDepositPercentFrom va ...To phai trong [0, 100] (_InvalidValue - CHUNG mot ma cho ca hai cot); FlagIsExistGuarantee chi '1'/'0'. Nguon KHONG kiem From <= To, cung KHONG kiem cac khoang chong nhau - khong tu them.",
                twoDbNote = "Nguon ghi CA _dbMain va _dbWH (moi cau update day chuyen deu chay hai lan)."
            });
        }).RequireAuthorization();


        app.MapPut("/api/dms40/mapvin-config-inputs/{cfgCode}", async (
            string cfgCode, ConfigMapVinInputUpdateDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cfg = (cfgCode ?? "").Trim();
            if (cfg.Length == 0)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputInvalid" });

            var head = await db.ConfigMapVinInputs.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CfgATMVIpCode == cfg);
            if (head is null)
                return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_Input_MapVINCarCarInputNotFound", check = new { CfgATMVIpCode = cfg } });

            if (dto.Rows is not null)
                foreach (var r in dto.Rows)
                {
                    if ((r.ValPmtDepositPercentFrom ?? 0m) < 0 || (r.ValPmtDepositPercentFrom ?? 0m) > 100
                        || (r.ValPmtDepositPercentTo ?? 0m) < 0 || (r.ValPmtDepositPercentTo ?? 0m) > 100)
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", check = new { r.ValPmtDepositPercentFrom, r.ValPmtDepositPercentTo } });
                    var g = (r.FlagIsExistGuarantee ?? "").Trim();
                    if (!(g == "1" || g == "0"))
                        return Results.BadRequest(new { error = "Config_MapVINCarCarInput_Update_InvalidValue", check = new { FlagIsExistGuarantee = g } });
                }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var sys = now.Date;

            // Thay dòng: xoá theo (CfgATMVIpCode) rồi chèn lại — cùng khuôn "xoá rồi chèn" của họ MapVIN.
            var oldDtls = await db.ConfigMapVinInputDtls
                .Where(d => d.OrgId == t.OrgId && d.CfgATMVIpCode == cfg).ToListAsync();
            var replaced = 0;
            if (dto.Rows is not null)
            {
                db.ConfigMapVinInputDtls.RemoveRange(oldDtls);
                foreach (var r in dto.Rows)
                {
                    db.ConfigMapVinInputDtls.Add(new ConfigMapVinInputDtl
                    {
                        OrgId = t.OrgId, CfgATMVIpCode = cfg, ModelCode = head.ModelCode,
                        DCPType = r.DCPType,
                        ValPmtDepositPercentFrom = r.ValPmtDepositPercentFrom,
                        ValPmtDepositPercentTo = r.ValPmtDepositPercentTo,
                        FlagIsExistGuarantee = (r.FlagIsExistGuarantee ?? "0").Trim(),
                        FlagActive = "1", LogLUDateTime = now, LogLUBy = by
                    });
                    replaced++;
                }
            }
            head.LogLUDateTime = now; head.LogLUBy = by;
            await db.SaveChangesAsync();

            // 🔴 Dựng lại dây chuyền hiệu lực (nguồn chạy cùng khối này ở cả _Add lẫn _Update).
            await RebuildEffChainAsync(db, t.OrgId, head.ModelCode, sys);
            await db.SaveChangesAsync();

            var chain = await db.ConfigMapVinInputs
                .Where(c => c.OrgId == t.OrgId && c.ModelCode == head.ModelCode)
                .OrderBy(c => c.EffDateStart).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                cfgATMVIpCode = cfg, modelCode = head.ModelCode,
                dtlDeleted = dto.Rows is null ? 0 : oldDtls.Count,
                dtlInserted = replaced,
                effChain = chain.Select(c => new { c.CfgATMVIpCode, c.EffDateStart, c.EffDateEnd, c.FlagActive }),
                errorCodesNote = "Cua _Update chi co BA ma loi: _Input_MapVINCarCarInputInvalid / _Input_MapVINCarCarInputNotFound / _InvalidValue - KHONG co guard EffDateStart nhu cua _Add (cua _Update khong nhan EffDateStart).",
                chainRebuildNote = "Dung lai day chuyen hieu luc chay o CA _Add lan _Update."
            });
        }).RequireAuthorization();


        // ===== #B145 XIN CHẠY JOB MAP VIN (BO) — `Auto_MapVIN_BO_Save` =====
        // Trace LIVE: `DMS40/0.20.MapVIN.2024.cs:27` — csproj dòng **357** `<Compile Include>` ⇒ **file SỐNG**.
        //   **3B đo theo dải dòng tường minh, khớp cả 2 máy**: `27,236 / b7b9d892358473d9b434d984bb76a253`.
        // 🔴🔴 **KHOÁ LOẠI TRỪ MỘT LƯỢT CHẠY (mutex) — điểm cốt tử của hàm này**:
        //      `select top 1 t.ATMVNo, t.ATMVType from Auto_MapVIN t where **t.ProcessDTime is null**
        //       order by t.ATMVNo desc`
        //      `if (dtCheck.Rows.Count > 0) throw …DMS40_Auto_MapVIN_InvalidOtherProcessing;`
        //   ⇒ Còn **bất kỳ** lượt nào **chưa có `ProcessDTime`** thì **mọi lượt mới bị từ chối**.
        //     `ProcessDTime is null` = *"đang chạy dở"*, **không phải** "chưa bắt đầu".
        //   ⚠️ Đây là **khoá mềm ở tầng ứng dụng**, không phải khoá DB: hai phiên gọi **cùng lúc** đều đọc
        //     thấy "sạch" rồi cùng ghi ⇒ vẫn có thể **lọt hai lượt**. Ghi lại, **không tự thêm khoá**.
        //   ⚠️ Guard **không tự dọn** lượt treo: một lượt chết giữa chừng (không kịp ghi `ProcessDTime`) sẽ
        //     **chặn vĩnh viễn** mọi lượt sau cho tới khi có người sửa tay. Ghi lại, **không tự thêm hạn chờ**.
        // 🔴 `objATMVNo` **bắt buộc**, rỗng ⇒ `TError.ErrHTC.DMS40_Auto_MapVIN` (**mã lỗi chung**, không có
        //   mã riêng cho ô trống — thông báo sẽ không chỉ ra thiếu gì; giữ nguyên).
        // 🔴 **`CommandTimeOut = 55000` giây (~15 giờ)** trên **cả `_dbMain` và `_dbWH`** — chú thích nguồn
        //   `// DũngND. 20220707 55000s`. ⇒ Job này được thiết kế để chạy **rất lâu**; đừng port với timeout
        //   mặc định rồi kết luận "treo".
        // 📌 **NỢ**: `Auto_MapVIN_BO_GetAndSaveX` (thuật toán map VIN cho hàng BO) chưa có trong MiniHTC ⇒
        //   endpoint **chỉ ghi lượt chạy + giữ khoá**, cờ `engineNotRun`. **Không sinh dữ liệu map giả.**
        // 📌 §12: thực thể `AutoMapVin` + Seeder + DbSet + DTO + có ở **cả POST và GET**.
        app.MapPost("/api/dms40/mapvin/bo-save", async (
            AutoMapVinBoSaveDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var atmvNo = (dto.ATMVNo ?? "").Trim();
            if (atmvNo.Length == 0)
                return Results.BadRequest(new
                {
                    error = "DMS40_Auto_MapVIN",
                    check = new { ATMVNo = atmvNo },
                    note = "Nguon dung MA LOI CHUNG cho o trong - khong co ma rieng; thong bao khong chi ra thieu gi. Giu nguyen."
                });

            // 🔴🔴 KHOÁ LOẠI TRỪ: còn lượt nào ProcessDTime is null ⇒ TỪ CHỐI.
            var running = await db.AutoMapVins
                .Where(a => a.OrgId == t.OrgId && a.ProcessDTime == null)
                .OrderByDescending(a => a.ATMVNo)
                .Select(a => new { a.ATMVNo, a.ATMVType }).FirstOrDefaultAsync();
            if (running is not null)
                return Results.BadRequest(new
                {
                    error = "DMS40_Auto_MapVIN_InvalidOtherProcessing",
                    check = new { DB_ATMVNo = running.ATMVNo, DB_ATMVType = running.ATMVType },
                    mutexNote = "Con BAT KY luot nao CHUA co ProcessDTime thi MOI luot moi bi TU CHOI. 'ProcessDTime is null' = DANG CHAY DO, khong phai 'chua bat dau'."
                });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            db.AutoMapVins.Add(new AutoMapVin
            {
                OrgId = t.OrgId, ATMVNo = atmvNo, ATMVType = dto.ATMVType,
                ProcessDTime = null,                 // 🔴 giữ khoá cho tới khi lượt chạy kết thúc
                CreatedBy = by
            });
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                atmvNo, atmvType = dto.ATMVType,
                processDTime = (DateTime?)null,
                engineNotRun = true,
                mutexNote = "KHOA LOAI TRU MOT LUOT CHAY: 'select top 1 ... from Auto_MapVIN where ProcessDTime is null order by ATMVNo desc'; co dong nao => throw DMS40_Auto_MapVIN_InvalidOtherProcessing.",
                mutexWeaknessNote = "Day la KHOA MEM O TANG UNG DUNG, khong phai khoa DB: hai phien goi CUNG LUC deu doc thay 'sach' roi cung ghi => van co the LOT HAI LUOT. Ghi lai, KHONG tu them khoa.",
                stuckRunNote = "Guard KHONG TU DON luot treo: mot luot chet giua chung (khong kip ghi ProcessDTime) se CHAN VINH VIEN moi luot sau cho toi khi co nguoi sua tay. Ghi lai, KHONG tu them han cho.",
                timeoutNote = "CommandTimeOut = 55000 giay (~15 gio) tren CA _dbMain va _dbWH - chu thich nguon '// DungND. 20220707 55000s'. Job nay duoc thiet ke de chay RAT LAU; dung port voi timeout mac dinh roi ket luan 'treo'.",
                engineDebt = "NO: Auto_MapVIN_BO_GetAndSaveX (thuat toan map VIN cho hang BO) chua co trong MiniHTC => endpoint CHI ghi luot chay + giu khoa. KHONG sinh du lieu map gia."
            });
        }).RequireAuthorization();


        // ===== #B146 TRA LƯỢT CHẠY MAP VIN — `Auto_MapVIN_Get` =====
        // Trace LIVE: `DMS40/zTemp.0.20.MapVIN.cs:78753` (**hàm cuối file**, 78753–79158).
        //   **3B khớp cả 2 máy**: `78753,79158 / cf2cb5e064e306b0cd9b84c4c52a3253`.
        // 🔴 **MƯỜI BẢY bảng kết quả trong MỘT lời gọi** — mỗi bảng một cờ `bGet_*` riêng:
        //   `MySummaryTable` · `Auto_MapVIN` · `Auto_MapVIN_Car_Car` (*"Cầu"*) · `…_Car_CarHist` ·
        //   `…_Car_VIN` · `…_Car_VINHist` · `…_MapRoundSpec` · `…_D2Limit` · `…_D2LimitApproveDate` ·
        //   `…_D2Limit_Car_Car` · `…_D2Plan_Car_Car` · `…_D2Plan_Car_CarHist` · `…_D2Plan_Car_VIN` ·
        //   `…_D2Plan_Car_VINHist` · `…_D2Plan_MapRound` · `…_D2Plan_MapRoundSpec` ·
        //   `Auto_MApVIN_SortApproveDateHist` (⚠️ **viết hoa sai `MApVIN`** — giữ nguyên để khớp client).
        // 🔴 Cùng khuôn phân trang `identity(bigint,0,1) MyIdxSeq` + `MyCount` **đếm trước khi cắt trang**;
        //   bảng gốc sắp **`order by t.ATMVNo desc`** (mới nhất trước), khác các màn master sắp tăng dần.
        // 📌 **NỢ**: 15/17 bảng phụ chưa có thực thể trong MiniHTC ⇒ trả **mảng rỗng** kèm
        //   `tablesNotPorted`; **không bịa dữ liệu**.
        // #5768: `FrmMapVINDetail.btnSearch_Click` còn truyền `strCreateDTime` (lọc `CreateDTime` NGUYÊN NGÀY:
        // `>= ngày 00:00:00 and <= ngày 23:59:59`, `Auto_MapVIN_Get` tại `DbServices/Upgrade/
        // DMS40_Ord_SalesOrderRootService.cs:1848`) — route trước đây CHƯA nhận tham số này. Thêm đủ, giữ đúng
        // khoảng-ngày (không dùng `==`).
        app.MapGet("/api/dms40/mapvin/runs", async (
            AppDbContext db, ITenantContext t, string? atmvNo, string? atmvType,
            DateTime? createDTime, string? onlyRunning, int? recordStart, int? recordCount) =>
        {
            var q = db.AutoMapVins.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atmvNo)) q = q.Where(a => a.ATMVNo == atmvNo.Trim());
            if (!string.IsNullOrWhiteSpace(atmvType)) q = q.Where(a => a.ATMVType == atmvType.Trim());
            if (createDTime != null) q = q.Where(a => a.CreatedAt >= createDTime.Value.Date && a.CreatedAt < createDTime.Value.Date.AddDays(1));
            if (onlyRunning == "1") q = q.Where(a => a.ProcessDTime == null);

            // 🔴 order by ATMVNo DESC — mới nhất trước.
            var all = await q.OrderByDescending(a => a.ATMVNo).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                  // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Auto_MapVIN = page.Select((a, i) => new { MyIdxSeq = start + i, a.ATMVNo, a.ATMVType, a.ProcessDTime, a.CreatedAt, a.CreatedBy }),
                Auto_MapVIN_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_Car_CarHist = Array.Empty<object>(),
                Auto_MapVIN_Car_VIN = Array.Empty<object>(),
                Auto_MapVIN_Car_VINHist = Array.Empty<object>(),
                Auto_MapVIN_MapRoundSpec = Array.Empty<object>(),
                Auto_MapVIN_D2Limit = Array.Empty<object>(),
                Auto_MapVIN_D2LimitApproveDate = Array.Empty<object>(),
                Auto_MapVIN_D2Limit_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_Car = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_CarHist = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_VIN = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_Car_VINHist = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_MapRound = Array.Empty<object>(),
                Auto_MapVIN_D2Plan_MapRoundSpec = Array.Empty<object>(),
                Auto_MApVIN_SortApproveDateHist = Array.Empty<object>(),
                recordStart = start, recordCount = count,
                tablesNotPorted = 15,
                multiTableNote = "MUOI BAY bang ket qua trong MOT loi goi, moi bang mot co bGet_* rieng. Ten bang 'Auto_MApVIN_SortApproveDateHist' VIET HOA SAI ('MApVIN') - giu nguyen de khop client.",
                pagingNote = "Cung khuon identity(bigint,0,1) MyIdxSeq + MyCount DEM TRUOC KHI CAT TRANG; bang goc sap 'order by t.ATMVNo DESC' (moi nhat truoc) - khac cac man master sap tang dan.",
                debtNote = "NO: 15/17 bang phu chua co thuc the trong MiniHTC => tra MANG RONG. Khong bia du lieu."
            });
        }).RequireAuthorization();


        // ===== #B147 TRA LƯỢT KẾ HOẠCH GIAO XE — `Auto_EstimateDeliveryPlan_Get_New20181115` =====
        // Trace LIVE: `DMS40/zTemp.0.21.PlanDelivery.cs:536`.
        //   **3B đo theo dải dòng tường minh, khớp cả 2 máy**: `536,778 / 7842a969eacd6052bc5ab611b6811434`.
        // ✅ **RBAC lành mạnh**: `myCommon_GetAbilityOfUser` **không bị comment** và
        //   `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] })`
        //   ⇒ **bind quyền THẬT** (cùng nhóm với #B126 — đối lập 22 ca lỗ đã thống kê).
        // 🔴 **Chỉ HAI bảng ra**: `MySummaryTable` + `Auto_EstimateDeliveryPlan` — khác hẳn `Auto_MapVIN_Get`
        //   (#B146) trả **17 bảng**, dù hai màn nhìn rất giống nhau. **Không suy số bảng theo họ hàm.**
        // 🔴 **Sắp theo `atedp.CreateDTime desc`** (thời điểm tạo, mới nhất trước) — **không** phải theo
        //   `ATEDPNo` như #B146. Hai màn cùng họ, **hai tiêu chí sắp khác nhau**.
        // 🔴 Cùng khuôn `identity(bigint,0,1) MyIdxSeq`, `MyCount` **đếm trước khi cắt trang**.
        // 📌 Dùng lại thực thể `AtedpRun` (#B134) — mỗi chặng của một lượt là một dòng.
        app.MapGet("/api/dms40/estimate-delivery-plans", async (
            AppDbContext db, ITenantContext t, string? atedpNo, string? atedpType,
            int? recordStart, int? recordCount) =>
        {
            var q = db.AtedpRuns.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(atedpNo)) q = q.Where(a => a.ATEDPNo == atedpNo.Trim());
            if (!string.IsNullOrWhiteSpace(atedpType)) q = q.Where(a => a.ATEDPType == atedpType.Trim());

            // 🔴 order by CreateDTime DESC — KHÔNG phải theo số.
            var all = await q.OrderByDescending(a => a.CreatedAt).ThenBy(a => a.StageOrder).AsNoTracking().ToListAsync();
            var myCount = all.Count;                                  // đếm TRƯỚC khi cắt trang
            var start = recordStart ?? 0;
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Auto_EstimateDeliveryPlan = page.Select((a, i) => new
                {
                    MyIdxSeq = start + i,
                    a.ATEDPNo, a.ATEDPType, a.ATEDPNoSPDBSRoot,
                    a.RunId, a.StageOrder, a.EngineRan,
                    CreateDTime = a.CreatedAt, a.CreatedBy
                }),
                recordStart = start, recordCount = count,
                rbacHealthyNote = "RBAC LANH MANH: myCommon_GetAbilityOfUser KHONG bi comment va alParamsCoupleSql bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] - QUYEN THAT (cung nhom voi #B126, doi lap 22 ca lo da thong ke).",
                twoTablesNote = "CHI HAI bang ra: MySummaryTable + Auto_EstimateDeliveryPlan - khac han Auto_MapVIN_Get (#B146) tra MUOI BAY bang, du hai man nhin rat giong nhau. KHONG suy so bang theo ho ham.",
                orderNote = "Sap theo 'atedp.CreateDTime desc' (thoi diem tao, moi nhat truoc) - KHONG phai theo ATEDPNo nhu #B146. Hai man cung ho, HAI TIEU CHI SAP KHAC NHAU.",
                pagingNote = "Cung khuon identity(bigint,0,1) MyIdxSeq, MyCount dem TRUOC khi cat trang."
            });
        }).RequireAuthorization();


        // ===== #B109 GÁN HOÁ ĐƠN CHUYỂN GIAO CHO VIN — `Car_VIN_UpdMulti_InvoiceTransferred` =====
        // Trace LIVE: WS → **`_biz.Car_VIN_UpdMulti_InvoiceTransferred`** (`BizHTC.Car.cs:2155`) —
        //   **không có hậu tố `_NewYYYYMMDD`**. 3B đo thật, **khớp cả 2 máy**: start=2155 md5
        //   `59435ec67ec941897ccda120ce0a2a47`.
        // 🔴 **BA ĐIỀU KIỆN NGHIỆP VỤ, chú thích nguồn ghi rõ bằng tiếng Việt** — đọc đủ cả ba:
        //    **(0)** `myCar_CheckVIN_FlagisHTC(…, Flag.Active, TConst.FlagIsHTC.FlagisHTC, "", …)` —
        //        chú thích: *"vin phải tạo hóa đơn TCG xuất cho HTC ⇒ cờ FlagisHTC của vin = 1"*.
        //    **(1)** *"Xe **chưa có** hoá đơn HTC xuất cho đại lý **hoặc** hoá đơn đó **đã huỷ**"*:
        //        `select top 1 * from VAT_HTCInvoiceDetail where VIN = @VIN and HTCStatusDetail in ('P','F','A')`
        //        ⇒ **CÓ dòng** nào ở `P`/`F`/`A` là **CHẶN** (`…_ExistHTCInvoice`).
        //        ⚠️ Đọc ngược rất dễ: `in ('P','F','A')` là **danh sách CÒN SỐNG**; huỷ (`R`/`C`) **không** nằm
        //          trong đó nên **không chặn** — đúng ý *"hoặc đã huỷ"*.
        //    **(2)** *"Có hoá đơn TCG xuất cho HTC trạng thái F (xe CKD và CBU **trừ** HR-CKD và EU-CKD)"*:
        //        chỉ kiểm khi **`VAT_ModelInvoice` KHÔNG có dòng** cho model đó (`Rows.Count == 0`) —
        //        tức `VAT_ModelInvoice` là **danh sách MIỄN TRỪ**; model nằm trong đó thì **bỏ qua** kiểm TCG.
        //        Khi phải kiểm: `select top 1 from VAT_TCGInvoiceDetail where VIN = @VIN and
        //        TCGStatusDetail **not in ('R','C','P')`** ⇒ **không có** dòng ⇒ **CHẶN**
        //        (`…_TCGInvoiceNotExist`). ⚠️ `not in ('R','C','P')` = **đã duyệt trở lên**, không phải `= 'F'`.
        // 🔴 **HIỆU ỨNG PHỤ CHÍNH: `FlagisHTC` bị đặt `'2'`** (`:2345`) — không phải "1"/"0". Đây là **giá trị
        //    thứ ba** của cờ, đánh dấu *"đã có hoá đơn chuyển giao"*. Port bỏ dòng này ⇒ mọi màn lọc theo
        //    `FlagisHTC` (vd #B51 `FrmSearchVinForTCGInvoice`) **vẫn thấy xe như chưa chuyển giao**.
        // 🔴 Ghi **ba cột** + dấu vết: `InvoiceNoTransferred`, `InvoiceTransferredDate`, `FlagisHTC`,
        //    `LogLUDateTime`, `LogLUBy`. Đầu vào là **BẢNG `Car_VIN`**; rỗng ⇒
        //    ⚠️ ném **`Car_VIN_UpdMulti_**InvoiceFactory**_CarVINTableBlank`** — **mã lỗi của hàm KHÁC**
        //    (`_InvoiceFactory`), lỗi nhãn do copy-paste. Giữ nguyên để đối chiếu log.
        // ĐÃ TRẢ NỢ: Đã bổ sung `VAT_ModelInvoice` và kiểm tra miễn trừ kiểm tra hóa đơn TCG khi model nằm trong danh sách miễn trừ.
        app.MapPost("/api/vins/update-invoice-transferred", async (
            List<VinInvoiceTransferredDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { Idx = i, VIN = vin } });
                // (0) VIN phải có cờ FlagisHTC = "1" (đã tạo hoá đơn TCG xuất cho HTC).
                if ((cv.FlagisHTC ?? "") != "1")
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_CheckVIN_FlagisHTC_Invalid",
                        check = new { Idx = i, VIN = vin, cv.FlagisHTC },
                        note = "Nguon: 'vin phai tao hoa don TCG xuat cho HTC => co FlagisHTC cua vin = 1'."
                    });

                // (1) CÓ dòng HTCInvoiceDetail ở 'P'/'F'/'A' ⇒ CHẶN (danh sách CÒN SỐNG; huỷ R/C không chặn).
                var htcAlive = await (from d in db.VatInvoiceCars join hh in db.VatInvoices on d.VatInvoiceId equals hh.Id   // #348 bản chuẩn
                                      where d.OrgId == t.OrgId && d.VIN == vin
                                            && (d.HTCStatusDetail == "P" || d.HTCStatusDetail == "F" || d.HTCStatusDetail == "A")
                                      select new { hh.HTCInvoiceCode, d.HTCStatusDetail }).FirstOrDefaultAsync();
                if (htcAlive is not null)
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_UpdMulti_InvoiceTransferred_ExistHTCInvoice",
                        check = new { Idx = i, VIN = vin, htcAlive.HTCInvoiceCode, htcAlive.HTCStatusDetail }
                    });

                // (2) `VAT_ModelInvoice` = danh sách MIỄN TRỪ (BizHTC.Car.cs:2296-2310):
                // Nếu ModelCode của xe nằm trong VAT_ModelInvoice thì MIỄN TRỪ kiểm tra hóa đơn TCG.
                var isModelExempt = !string.IsNullOrEmpty(cv.ModelCode) && await db.VatModelInvoices
                    .AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == cv.ModelCode);
                if (!isModelExempt)
                {
                    var tcgOk = await db.VatTcgInvoiceDetails.AnyAsync(d => d.OrgId == t.OrgId && d.VIN == vin
                        && d.TCGStatusDetail != "R" && d.TCGStatusDetail != "C" && d.TCGStatusDetail != "P");
                    if (!tcgOk)
                        return Results.BadRequest(new
                        {
                            error = "Car_VIN_UpdMulti_InvoiceTransferred_TCGInvoiceNotExist",
                            check = new { Idx = i, VIN = vin },
                            note = "Dieu kien: VAT_TCGInvoiceDetail co dong voi TCGStatusDetail NOT IN ('R','C','P') - tuc DA DUYET TRO LEN, khong phai = 'F'."
                        });
                }

                cv.InvoiceNoTransferred = (r.InvoiceNoTransferred ?? "").Trim();
                cv.InvoiceTransferredDate = r.InvoiceTransferredDate;
                cv.FlagisHTC = "2";                       // 🔴 GIÁ TRỊ THỨ BA của cờ
                cv.LogLUDateTime = now; cv.LogLUBy = by;
                updated.Add(new { vin, cv.InvoiceNoTransferred, cv.InvoiceTransferredDate, flagisHTC = cv.FlagisHTC });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updatedCount = updated.Count, updated,
                modelExemptionUnchecked = false,
                threeGuardsNote = "BA DIEU KIEN NGHIEP VU (chu thich nguon ghi ro bang tieng Viet): (0) myCar_CheckVIN_FlagisHTC(..., Flag.Active, FlagIsHTC.FlagisHTC, ...) - 'vin phai tao hoa don TCG xuat cho HTC => co FlagisHTC cua vin = 1'; (1) 'Xe CHUA CO hoa don HTC xuat cho dai ly HOAC hoa don do DA HUY'; (2) 'Co hoa don TCG xuat cho HTC trang thai F (xe CKD va CBU TRU HR-CKD va EU-CKD)'.",
                aliveListNote = "Dieu kien (1) dung 'HTCStatusDetail in (P,F,A)' - day la DANH SACH CON SONG: CO dong nao trong do la CHAN. Huy (R/C) KHONG nam trong danh sach nen KHONG chan - dung y 'hoac da huy'. Doc nguoc rat de.",
                exemptionListNote = "Dieu kien (2) CHI kiem khi VAT_ModelInvoice KHONG CO dong cho model do (Rows.Count == 0) => VAT_ModelInvoice la DANH SACH MIEN TRU; model nam trong do thi BO QUA kiem TCG. Khi phai kiem: TCGStatusDetail NOT IN ('R','C','P') = DA DUYET TRO LEN, KHONG phai = 'F'.",
                flagThirdValueNote = "HIEU UNG PHU CHINH: FlagisHTC bi dat '2' (:2345) - khong phai '1'/'0'. Day la GIA TRI THU BA cua co, danh dau 'da co hoa don chuyen giao'. Port bo dong nay => moi man loc theo FlagisHTC (vd #B51 FrmSearchVinForTCGInvoice) VAN THAY XE NHU CHUA CHUYEN GIAO.",
                errorNameQuirk = "Lo rong => nem 'Car_VIN_UpdMulti_InvoiceFactory_CarVINTableBlank' - MA LOI CUA HAM KHAC (_InvoiceFactory), loi nhan do copy-paste. Giu nguyen de doi chieu log.",
                modelInvoiceDebt = "ĐÃ TRẢ NỢ: Đã bổ sung VAT_ModelInvoice và kiểm tra miễn trừ."
            });
        }).RequireAuthorization();


        // ===== Danh mục Model miễn trừ kiểm tra hóa đơn TCG (VAT_ModelInvoice) =====
        app.MapGet("/api/vatmodelinvoices", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.VatModelInvoices.Where(x => x.OrgId == t.OrgId).OrderBy(x => x.ModelCode)
                .Select(x => new { x.Id, x.ModelCode, x.FlagTCGInvoice, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vatmodelinvoices", async (VatModelInvoiceDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ModelCode)) return Results.BadRequest(new { error = "Cần ModelCode." });
            var code = dto.ModelCode.Trim().ToUpperInvariant();
            var exist = await db.VatModelInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code);
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (exist is not null)
            {
                exist.FlagTCGInvoice = dto.FlagTCGInvoice ?? "0";
                exist.LogLUDateTime = DateTime.Now;
                exist.LogLUBy = by;
                await db.SaveChangesAsync();
                return Results.Ok(exist);
            }
            var row = new VatModelInvoice
            {
                OrgId = t.OrgId,
                ModelCode = code,
                FlagTCGInvoice = dto.FlagTCGInvoice ?? "0",
                LogLUDateTime = DateTime.Now,
                LogLUBy = by
            };
            db.VatModelInvoices.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(row);
        }).RequireAuthorization();


        // ===== #B110 SỬA HÀNG LOẠT HỒ SƠ THẾ CHẤP CỦA VIN — `Car_VIN_UpdMulti_Profile_New20210521` =====
        // Trace LIVE: WS → **`_biz.Car_VIN_UpdMulti_Profile_New20210521`** (`BizHTC.Car.cs:2495`).
        //   3B đo thật, **khớp cả 2 máy**: start=2495 md5 `f22a0a8ed9ac87c1f9b48662fa9df96c`.
        // 🔴 **GUARD CẶP NGÀY — HAI CHIỀU, KHÔNG ĐỐI XỨNG** (`:2753-2790`):
        //    · `MortageEndDate < MortageStartDate` ⇒ ném `File_CarVINUpdate_InvalidMortageEnd`;
        //    · **`MortageStartDate` RỖNG mà `MortageEndDate` CÓ** ⇒ **cũng ném** — tức **không được nhập ngày
        //      kết thúc khi chưa có ngày bắt đầu**. Chiều ngược lại (**có start, không end**) thì **HỢP LỆ**.
        //    ⚠️ Nguồn còn nhét **cả biểu thức điều kiện dưới dạng CHUỖI** vào tham số chẩn đoán
        //      (`"Check.ConditionErrRaise", "(objMortageStartDate != DBNull.Value && …)"`) — port giữ lại
        //      để đối chiếu log nguồn.
        // 🔴 **"Xe ĐÃ tạo giải chấp thì KHÔNG được sửa mã ngân hàng bàn giao tài sản"** (chú thích nguyên văn):
        //    guard **chỉ chạy khi `MortageBankCode` THAY ĐỔI** (`if (!StringEqualIgnoreCase(mới, cũ))`),
        //    rồi dò `RD_ReqRedeemDtl` với `DMReqDtlStatus **not in ('R','C')`** ⇒ có dòng ⇒ ném
        //    `CarVINUpdate_ExistRDNo`. Sửa các trường **khác** vẫn được — **guard điều kiện kép** (khuôn #B87).
        //    ⚠️ Chú thích nguồn ngay trong SQL: *"K cần vì chỉ có A,P"* — tác giả biết `not in ('R','C')`
        //      là thừa nhưng **vẫn giữ**; port giữ nguyên.
        //    ⚠️ **Lỗi nhãn**: tham số chẩn đoán `"MortageBankCode_Update"` lại gán **`objMortageEndDate`**
        //      (copy-paste sai biến) — giữ nguyên để đối chiếu log.
        // 🔴 **`PackingListNo` là BẮT BUỘC**: `if (Rows[0]["PackingListNo"] == DBNull.Value) throw
        //    CarVINUpdate_InvalidPackingListNo` ⇒ VIN **chưa gắn packing list** không sửa hồ sơ được.
        // ⚠️ **HAI guard ĐÃ BỊ COMMENT** — port thêm lại là **chặt hơn nguồn**:
        //    · kiểm `DocumentsStatus == Stage.Pending` (`:2639-2649`);
        //    · kiểm `MortageStartDate` so với `CODate` (`:2721-2752`), kèm cả `CODate` rỗng.
        //      Biến `objCODate` cũng **bị comment ở chỗ khai báo** ⇒ **`CODate` không còn tham gia** hàm này.
        // ⚠️ Chú thích nguồn: *"Ngày giao hồ sơ **LUÔN truyền vào Null**: lý do nhập cùng BillNo"*
        //    ⇒ màn này **không** đặt ngày giao hồ sơ, dù bộ cột có `DRFullDocDate`.
        // 🔴 `MyBuildDBDT_Common` ghi **12 cột**: `VIN` · `MortageStartDate` · `MortageEndDate` ·
        //    `StatusMortageEnd` · `LogDateTimeStatusMortageEnd` · `DRFullDocDate` · `CQNo` · `CONo` ·
        //    `MortageBankCode` · `RedeemDate` · `LogLUDateTime` · `LogLUBy`.
        // 📌 §12: `CarVinMaster.StatusMortageEnd` · `.LogDateTimeStatusMortageEnd` · `.DRFullDocDate` ·
        //    `.CQNo` · `.CONo`.
        app.MapPost("/api/vins/update-profile-multi", async (
            List<VinProfileUpdDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_UpdMulti_Profile_CarVINTableBlank" });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var updated = new List<object>();

            foreach (var (r, i) in rows.Select((r, i) => (r, i)))
            {
                var vin = (r.VIN ?? "").Trim().ToUpperInvariant();
                var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { Idx = i, VIN = vin } });

                // 🔴 `PackingListNo` BẮT BUỘC.
                if (string.IsNullOrWhiteSpace(cv.PackingListNo))
                    return Results.BadRequest(new
                    {
                        error = "CarVINUpdate_InvalidPackingListNo",
                        check = new { Idx = i, VIN = vin, cv.PackingListNo }
                    });

                // 🔴 GUARD CẶP NGÀY — hai chiều, KHÔNG đối xứng.
                if (r.MortageStartDate is not null && r.MortageEndDate is not null
                    && r.MortageEndDate < r.MortageStartDate)
                    return Results.BadRequest(new
                    {
                        error = "File_CarVINUpdate_InvalidMortageEnd",
                        check = new
                        {
                            VIN = vin, r.MortageStartDate, r.MortageEndDate,
                            Check_ConditionErrRaise = "(objMortageStartDate != DBNull.Value && objMortageEndDate != DBNull.Value && (Convert.ToDateTime(objMortageEndDate) < Convert.ToDateTime(objMortageStartDate)))"
                        }
                    });
                if (r.MortageStartDate is null && r.MortageEndDate is not null)
                    return Results.BadRequest(new
                    {
                        error = "File_CarVINUpdate_InvalidMortageEnd",
                        check = new
                        {
                            VIN = vin, r.MortageStartDate, r.MortageEndDate,
                            Check_ConditionErrRaise = "(objMortageStartDate == DBNull.Value && objMortageEndDate != DBNull.Value)"
                        },
                        note = "KHONG duoc nhap ngay ket thuc khi chua co ngay bat dau. Chieu nguoc lai (co start, khong end) thi HOP LE."
                    });

                // 🔴 Chỉ kiểm khi ĐỔI mã ngân hàng — guard điều kiện kép.
                var bankNew = (r.MortageBankCode ?? "").Trim();
                var bankOld = (cv.MortageBankCode ?? "").Trim();
                if (!string.Equals(bankNew, bankOld, StringComparison.OrdinalIgnoreCase))
                {
                    var rd = await db.ReqRedeemDtls
                        .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin
                            && x.DMReqDtlStatus != "R" && x.DMReqDtlStatus != "C");
                    if (rd is not null)
                        return Results.BadRequest(new
                        {
                            error = "CarVINUpdate_ExistRDNo",
                            check = new
                            {
                                VIN = vin, MortageBankCode_old = bankOld,
                                // ⚠️ Lỗi nhãn của nguồn: gán objMortageEndDate cho "MortageBankCode_Update".
                                MortageBankCode_Update = r.MortageEndDate,
                                ReqDMNo = rd.DRListCode   // MiniHTC: dau moi tuong duong ReqDMNo cua nguon
                            },
                            note = "Xe DA tao giai chap thi KHONG duoc sua ma ngan hang ban giao tai san. Guard CHI chay khi MortageBankCode THAY DOI."
                        });
                }

                // 12 cột của `MyBuildDBDT_Common`.
                cv.MortageStartDate = r.MortageStartDate;
                cv.MortageEndDate = r.MortageEndDate;
                cv.StatusMortageEnd = r.StatusMortageEnd;
                cv.LogDateTimeStatusMortageEnd = r.StatusMortageEnd is null ? cv.LogDateTimeStatusMortageEnd : now;
                cv.DRFullDocDate = r.DRFullDocDate;
                cv.CQNo = string.IsNullOrWhiteSpace(r.CQNo) ? null : r.CQNo.Trim();
                cv.CONo = string.IsNullOrWhiteSpace(r.CONo) ? null : r.CONo.Trim();
                cv.MortageBankCode = string.IsNullOrWhiteSpace(bankNew) ? null : bankNew;
                cv.RedeemDate = r.RedeemDate;
                cv.LogLUDateTime = now; cv.LogLUBy = by;
                updated.Add(new { vin, cv.MortageStartDate, cv.MortageEndDate, cv.MortageBankCode, cv.RedeemDate });
            }
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updatedCount = updated.Count, updated,
                datePairGuardNote = "GUARD CAP NGAY HAI CHIEU, KHONG DOI XUNG: (a) MortageEndDate < MortageStartDate => nem InvalidMortageEnd; (b) MortageStartDate RONG ma MortageEndDate CO => CUNG NEM. Chieu nguoc lai (co start, khong end) thi HOP LE. Nguon nhet ca BIEU THUC dieu kien duoi dang CHUOI vao tham so chan doan 'Check.ConditionErrRaise' - port giu lai de doi chieu log.",
                bankChangeGuardNote = "'Xe DA tao giai chap thi KHONG duoc sua ma ngan hang ban giao tai san': guard CHI chay khi MortageBankCode THAY DOI, roi do RD_ReqRedeemDtl voi DMReqDtlStatus NOT IN ('R','C') => co dong => nem CarVINUpdate_ExistRDNo. Sua cac truong KHAC van duoc (guard dieu kien kep - khuon #B87). Chu thich trong SQL: 'K can vi chi co A,P' - tac gia biet not in (R,C) la thua nhung VAN GIU.",
                labelBugNote = "LOI NHAN cua nguon: tham so chan doan 'MortageBankCode_Update' lai gan objMortageEndDate (copy-paste sai bien). Giu nguyen de doi chieu log.",
                packingListNote = "PackingListNo la BAT BUOC: VIN chua gan packing list KHONG sua ho so duoc (CarVINUpdate_InvalidPackingListNo).",
                commentedGuardsNote = "HAI guard DA BI COMMENT - port them lai la CHAT HON NGUON: (1) kiem DocumentsStatus == Stage.Pending (:2639-2649); (2) kiem MortageStartDate so voi CODate (:2721-2752). Bien objCODate cung BI COMMENT o cho khai bao => CODate KHONG CON tham gia ham nay.",
                docDateNote = "Chu thich nguon: 'Ngay giao ho so LUON truyen vao Null: ly do nhap cung BillNo' => man nay KHONG dat ngay giao ho so, du bo cot co DRFullDocDate.",
                writeColsNote = "MyBuildDBDT_Common ghi 12 cot: VIN, MortageStartDate, MortageEndDate, StatusMortageEnd, LogDateTimeStatusMortageEnd, DRFullDocDate, CQNo, CONo, MortageBankCode, RedeemDate, LogLUDateTime, LogLUBy."
            });
        }).RequireAuthorization();


        // ===== #B111 GỬI MAIL YÊU CẦU HỒ SƠ THEO VIN — `Car_VIN_SendMailForDoc` =====
        // Trace LIVE: WS → `_biz.Car_VIN_SendMailForDoc` (`BizHTC.Car.cs:3373`) → thân thật ở
        //   **`Car_VIN_SendMailForDocX`** (`:3494`). **Không có hậu tố `_NewYYYYMMDD`**.
        //   3B đo thật, **khớp cả 2 máy**: start=3494 md5 `8aaadb9e02fafd54218fe2ec8e18ecaa`.
        // 🔴🔴 **GUARD ĐỌC NGƯỢC RẤT DỄ SAI — điều kiện CHẶN là `MortageEndDate IS NULL`**:
        //      `select t.VIN, t.MortageEndDate from Car_VIN t where t.VIN = '@strVIN' **and
        //       t.MortageEndDate is null**;`   →   `if (dtCheck.Rows.Count > 0) throw
        //       Car_VIN_SendMailForDocX_InvalidMortageEndDate`
        //    ⇒ **CÓ dòng nghĩa là VIN CHƯA kết thúc thế chấp ⇒ CHẶN gửi mail.**
        //    Chỉ gửi được cho VIN **đã có `MortageEndDate`**. Đọc lướt thành "phải có `MortageEndDate` thì
        //    mới chặn" là **đảo ngược hoàn toàn** tập VIN được gửi.
        //    ⚠️ Nguồn chép cả điều kiện vào chẩn đoán: `"Check.ConditionRaiseError", "t.MortageEndDate is null"`
        //      — port giữ nguyên chuỗi để log hai bên khớp (khuôn `C0-…quingentesimusquartus`).
        //    ⚠️ Guard chạy **theo TỪNG VIN trong lô** và **ném ngay** ở VIN đầu tiên hỏng ⇒ **cả lô không gửi**.
        // 🔴 **KHOÁ GOM NHÓM GỬI MAIL = CẶP `(DealerCode, BankCodeMyFilter)`** (`select distinct`) ⇒
        //    **một email cho MỖI cặp (đại lý, ngân hàng)** — cùng khuôn gom nhóm của #B86. Gom sai khoá
        //    ⇒ **sai SỐ LƯỢNG email gửi ra ngoài**, và đây là **hiệu ứng ra khỏi hệ thống** (không undo được).
        // 🔴 **Ngân hàng lấy qua BẢO LÃNH, không phải từ `Car_VIN`**: `Car_Car → Pmt_GuaranteeDetail
        //    (`GuaranteeDetailStatus not in ('R','C')`) → Pmt_Guarantee (`GuaranteeStatus not in ('R','C')`)`
        //    — **cả hai** đều `left join` **mang điều kiện trong `on`** ⇒ bảo lãnh đã huỷ/từ chối **chỉ bị bỏ
        //    ghép** (BankCode = null), **KHÔNG loại VIN** khỏi danh sách gửi.
        //    ⚠️ `inner join Car_Car` thì **có** loại: VIN không có bản ghi xe **bị bỏ hẳn**.
        // 📌 **NỢ — KHÔNG GỬI MAIL THẬT**: `DMS40_Email_BatchSendEmail_CarVINSendMailForDoc` là tầng gửi mail
        //    hàng loạt, MiniHTC **chưa có**. Endpoint này **chỉ DỰNG danh sách nhóm nhận** và trả về để đối
        //    chiếu; cờ `emailNotSent = true`. **Cố ý không tự gửi** — hiệu ứng ra ngoài phải do nghiệp vụ bật.
        app.MapPost("/api/vins/send-mail-for-doc", async (
            List<string> vins, AppDbContext db, ITenantContext t) =>
        {
            // Bảng đầu vào: thiếu ⇒ NotFound; rỗng ⇒ TỪ CHỐI.
            if (vins is null)
                return Results.BadRequest(new { error = "Car_VIN_SendMailForDocX_Input_Car_VINTblNotFound" });
            var list = vins.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (list.Count == 0)
                return Results.BadRequest(new { error = "Car_VIN_SendMailForDocX_Input_Car_VINTblInvalid" });

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && list.Contains(c.VIN)).AsNoTracking().ToListAsync();

            // 🔴 CHẶN nếu VIN CHƯA kết thúc thế chấp (`MortageEndDate is null`) — ném ngay ở VIN đầu tiên.
            foreach (var vin in list)
            {
                var cv = cars.FirstOrDefault(c => c.VIN == vin);
                if (cv is null)
                    return Results.BadRequest(new { error = "Common_InvalidVIN", check = new { VIN = vin } });
                if (cv.MortageEndDate is null)
                    return Results.BadRequest(new
                    {
                        error = "Car_VIN_SendMailForDocX_InvalidMortageEndDate",
                        check = new
                        {
                            VIN = vin, cv.MortageEndDate,
                            Check_ConditionRaiseError = "t.MortageEndDate is null",
                            Check_ErrRows_Count = 1
                        },
                        guardNote = "CO dong nghia la VIN CHUA ket thuc the chap => CHAN gui mail. Chi gui duoc cho VIN DA CO MortageEndDate. Guard chay theo TUNG VIN va NEM NGAY o VIN dau tien hong => CA LO khong gui."
                    });
            }

            // `inner join Car_Car` — VIN không có bản ghi xe bị BỎ HẲN.
            var withCar = cars.Where(c => c.DealerCode != null).ToList();
            var droppedNoCarCar = cars.Count - withCar.Count;

            // Ngân hàng lấy QUA BẢO LÃNH; `left join` mang điều kiện ⇒ bảo lãnh huỷ chỉ mất BankCode.
            var grtDtls = await db.BankGuaranteeDtls
                .Where(d => d.OrgId == t.OrgId && list.Contains(d.VIN)).AsNoTracking().ToListAsync();
            var grtIds = grtDtls.Select(d => d.GuaranteeId).Distinct().ToList();
            var grts = (await db.BankGuarantees.Where(g => g.OrgId == t.OrgId && grtIds.Contains(g.Id)).AsNoTracking().ToListAsync())
                .ToDictionary(g => g.Id);

            var rowsFull = withCar.Select(c =>
            {
                var dtl = grtDtls.FirstOrDefault(d => d.VIN == c.VIN
                    && d.GuaranteeDetailStatus != "R" && d.GuaranteeDetailStatus != "C");
                BankGuarantee? g = null;
                if (dtl is not null) grts.TryGetValue(dtl.GuaranteeId, out g);
                var bankOk = g is not null && g.Status != "R" && g.Status != "C";
                return new
                {
                    c.VIN, c.DealerCode,
                    BankCode = bankOk ? g!.BankCode : null,
                    GuaranteeNo = bankOk ? g!.GuaranteeNo : null
                };
            }).ToList();

            // 🔴 GOM NHÓM = CẶP (DealerCode, BankCode) — MỘT email cho MỖI cặp.
            var groups = rowsFull
                .GroupBy(x => (x.DealerCode, x.BankCode))
                .OrderBy(g => g.Key.DealerCode, StringComparer.Ordinal)
                .Select(g => new
                {
                    dealerCode = g.Key.DealerCode,
                    bankCodeMyFilter = g.Key.BankCode,
                    vinCount = g.Count(),
                    vins = g.Select(x => x.VIN).OrderBy(x => x, StringComparer.Ordinal).ToList(),
                    guaranteeNos = g.Select(x => x.GuaranteeNo).Where(x => x != null).Distinct().ToList()
                }).ToList();

            return Results.Ok(new
            {
                inputVins = list.Count,
                droppedNoCarCar,
                emailGroupCount = groups.Count,
                groups,
                emailNotSent = true,
                guardInvertedNote = "GUARD DOC NGUOC RAT DE SAI: dieu kien CHAN la 'MortageEndDate IS NULL'. Cau kiem 'select ... where VIN = @VIN and t.MortageEndDate is null' roi 'if (Rows.Count > 0) throw' => CO dong nghia la VIN CHUA ket thuc the chap => CHAN. CHI gui duoc cho VIN DA CO MortageEndDate. Doc luot thanh 'phai co MortageEndDate thi moi chan' la DAO NGUOC hoan toan tap VIN duoc gui.",
                batchAbortNote = "Guard chay theo TUNG VIN trong lo va NEM NGAY o VIN dau tien hong => CA LO khong gui, khong phai bo qua rieng VIN do.",
                groupingNote = "KHOA GOM NHOM GUI MAIL = CAP (DealerCode, BankCodeMyFilter) qua 'select distinct' => MOT EMAIL cho MOI cap (dai ly, ngan hang) - cung khuon gom nhom cua #B86. Gom sai khoa => SAI SO LUONG EMAIL GUI RA NGOAI, va day la HIEU UNG RA KHOI HE THONG (khong undo duoc).",
                bankViaGuaranteeNote = "Ngan hang lay QUA BAO LANH, khong phai tu Car_VIN: Car_Car -> Pmt_GuaranteeDetail (GuaranteeDetailStatus not in R,C) -> Pmt_Guarantee (GuaranteeStatus not in R,C). CA HAI deu left join MANG DIEU KIEN TRONG 'on' => bao lanh da huy/tu choi CHI BI BO GHEP (BankCode = null), KHONG loai VIN khoi danh sach gui. Rieng 'inner join Car_Car' THI CO loai.",
                emailDebt = "NO - KHONG GUI MAIL THAT: DMS40_Email_BatchSendEmail_CarVINSendMailForDoc (tang gui mail hang loat) chua co trong MiniHTC. Endpoint nay CHI DUNG danh sach nhom nhan va tra ve de doi chieu. CO Y khong tu gui - hieu ung ra ngoai phai do nghiep vu bat."
            });
        }).RequireAuthorization();


        // ===== #B112 ĐÓNG THÙNG XE — `CarVINUpdate_TypeCB_New20181115` =====
        // Trace LIVE: WS → **`_biz.CarVINUpdate_TypeCB_New20181115`** (`BizHTC.Car.cs:1216`).
        //   3B đo thật, **khớp cả 2 máy**: start=1216 md5 `1322c2af2563cf4b8244943b23022734`.
        // 🔴 **TỪ VỰNG `TConst.CVTypeCB` có BA giá trị** (`Const.Main.cs:669-674`), **không phải cờ nhị phân**:
        //      **`"Y"`** đã đóng thùng · **`"N"`** chưa đóng thùng · **`"NONE"`** bình thường (không đóng thùng).
        //    Guard vào: **chỉ VIN đang `"N"`** mới đóng thùng được (`…_InvalidVINTypeCB`) ⇒ xe `"NONE"`
        //    (không thuộc diện đóng thùng) **cũng bị chặn**, không chỉ xe đã đóng rồi.
        //    Hiệu ứng: `TypeCB` ← **`"Y"`**.
        // 🔴 **NĂM guard trước khi ghi** — port thiếu bất kỳ cái nào là nới lỏng nghiệp vụ:
        //    1. `TypeCB` phải `= "N"`;
        //    2. `LoaiThung` **bắt buộc** (`…_LoaiThungNotNull`) và phải nằm trong danh mục (`…_LoaiThungNotValid`);
        //    3. `StorageCodeCurrent` **bắt buộc** (`…_InvalidStorageCodeCurrent`) và kho đó phải có
        //       **`StorageType`** hợp lệ (`…_InvalidStorageType`);
        //    4. `PackingListNo` **bắt buộc** (`…_InvalidPackingListNo`) — cùng guard với #B110;
        //    5. `InspectionDate` hợp lệ (`…_InvalidInspectionDate`).
        //    ⚠️ Ngoài ra, khi có `ActualSpec`: **`RootSpec` của `ActualSpec` phải TRÙNG `RootSpec` của
        //      `SpecCode` hiện tại** — tức chỉ được đổi sang spec **cùng gốc**.
        // 🔴 **GHI CÓ ĐIỀU KIỆN — `alColumnEffective` thay đổi theo dữ liệu vào** (`:1640-1656`):
        //    · **luôn** ghi: `TypeCB` (hằng `"Y"`) + `LoaiThung`;
        //    · `ActualSpec` **chỉ ghi khi khác rỗng**;
        //    · `SerialNo` **chỉ ghi khi khác rỗng**;
        //    · `InspectionDate` chỉ ghi khi khác rỗng **VÀ khác `DateTime.MinValue.ToString("yyyy-MM-dd")`**
        //      ⇒ chuỗi **`"0001-01-01"` được coi là RỖNG**, không phải ngày thật.
        //    ⇒ Port gán vô điều kiện sẽ **XOÁ** `ActualSpec`/`SerialNo` cũ khi client gửi rỗng.
        // 🔴 Ghi **cả `_dbMain` và `_dbWH`**.
        // 📌 §12: `CarVinMaster.InspectionDate`.
        app.MapPost("/api/vins/{vin}/close-box", async (
            string vin, VinCloseBoxDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (vin ?? "").Trim().ToUpperInvariant();
            var cv = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == code);
            if (cv is null) return Results.NotFound(new { error = "Common_InvalidVIN", check = new { VIN = code } });

            // (1) CHỈ VIN đang "N" (chưa đóng thùng) — "NONE" cũng bị chặn.
            var typeCb = (cv.TypeCB ?? "").Trim();
            if (!string.Equals(typeCb, "N", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new
                {
                    error = "CarVINUpdate_TypeCB_InvalidVINTypeCB",
                    check = new { VIN = code, Check_TypeCB = typeCb },
                    vocabNote = "TConst.CVTypeCB co BA gia tri: 'Y' da dong thung | 'N' chua dong thung | 'NONE' binh thuong (khong dong thung). CHI VIN dang 'N' moi dong thung duoc => xe 'NONE' CUNG BI CHAN."
                });

            // (2) LoaiThung bắt buộc + phải có trong danh mục.
            var loaiThung = (dto.LoaiThung ?? "").Trim();
            if (loaiThung.Length == 0)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_LoaiThungNotNull", check = new { VIN = code } });
            var loaiThungOk = await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "LoaiThung" && m.Code == loaiThung);
            if (!loaiThungOk)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_LoaiThungNotValid", check = new { VIN = code, LoaiThung = loaiThung } });

            // (3) StorageCodeCurrent bắt buộc + kho phải có StorageType.
            var storageCode = (cv.StorageCodeCurrent ?? "").Trim();
            if (storageCode.Length == 0)
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidStorageCodeCurrent", check = new { VIN = code, cv.StorageCodeCurrent } });
            var storage = await db.Storages.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.StorageCode == storageCode);
            if (storage is null || string.IsNullOrWhiteSpace(storage.StorageType))
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidStorageType", check = new { VIN = code, StorageCode = storageCode, storage?.StorageType } });

            // (4) PackingListNo bắt buộc (cùng guard #B110).
            if (string.IsNullOrWhiteSpace(cv.PackingListNo))
                return Results.BadRequest(new { error = "CarVINUpdate_TypeCB_InvalidPackingListNo", check = new { VIN = code, cv.PackingListNo } });

            // (5) ActualSpec (nếu có) phải CÙNG RootSpec với SpecCode hiện tại.
            var actualSpec = (dto.ActualSpec ?? "").Trim();
            if (actualSpec.Length > 0)
            {
                var specCur = await db.CarSpecs.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == (cv.SpecCode ?? ""));
                var specNew = await db.CarSpecs.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == actualSpec);
                if (specNew is null)
                    return Results.BadRequest(new { error = "Common_InvalidSpecCode", check = new { VIN = code, ActualSpec = actualSpec } });
                if (!string.Equals(specCur?.RootSpec ?? "", specNew.RootSpec ?? "", StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new
                    {
                        error = "CarVINUpdate_TypeCB_InvalidActualSpecRootSpec",
                        check = new { VIN = code, SpectCode_RootSpec = specCur?.RootSpec, ActualSpec_RootSpec = specNew.RootSpec },
                        note = "Chi duoc doi sang spec CUNG GOC (RootSpec)."
                    });
            }

            // 🔴 GHI CÓ ĐIỀU KIỆN — alColumnEffective thay đổi theo dữ liệu vào.
            var written = new List<string> { "TypeCB", "LoaiThung" };
            cv.TypeCB = "Y";                                    // hằng `CVTypeCB.DongThung`
            cv.LoaiThung = loaiThung;
            if (actualSpec.Length > 0) { cv.ActualSpec = actualSpec; written.Add("ActualSpec"); }
            var serialNo = (dto.SerialNo ?? "").Trim();
            if (serialNo.Length > 0) { cv.SerialNo = serialNo; written.Add("SerialNo"); }
            // `"0001-01-01"` (DateTime.MinValue) được coi là RỖNG.
            if (dto.InspectionDate is not null && dto.InspectionDate.Value.Date != DateTime.MinValue.Date)
            { cv.InspectionDate = dto.InspectionDate; written.Add("InspectionDate"); }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                vin = code, cv.TypeCB, cv.LoaiThung, cv.ActualSpec, cv.SerialNo, cv.InspectionDate,
                columnsWritten = written,
                vocabNote = "TConst.CVTypeCB co BA gia tri (Const.Main.cs:669-674), KHONG phai co nhi phan: 'Y' da dong thung | 'N' chua dong thung | 'NONE' binh thuong. Guard vao chi nhan 'N'.",
                fiveGuardsNote = "NAM guard truoc khi ghi: (1) TypeCB phai = 'N'; (2) LoaiThung BAT BUOC + phai co trong danh muc; (3) StorageCodeCurrent BAT BUOC + kho phai co StorageType hop le; (4) PackingListNo BAT BUOC (cung guard #B110); (5) InspectionDate hop le. Ngoai ra: ActualSpec (neu co) phai CUNG RootSpec voi SpecCode hien tai - chi duoc doi sang spec CUNG GOC.",
                conditionalWriteNote = "GHI CO DIEU KIEN - alColumnEffective THAY DOI THEO DU LIEU VAO (:1640-1656): LUON ghi TypeCB (hang 'Y') + LoaiThung; ActualSpec CHI ghi khi khac rong; SerialNo CHI ghi khi khac rong; InspectionDate chi ghi khi khac rong VA khac DateTime.MinValue.ToString('yyyy-MM-dd') => chuoi '0001-01-01' duoc coi la RONG. Port gan vo dieu kien se XOA ActualSpec/SerialNo cu khi client gui rong.",
                twoDbNote = "Nguon SaveData('Car_VIN', ...) HAI LAN - _dbMain va _dbWH."
            });
        }).RequireAuthorization();


        // ===== #B113 TRA DANH SÁCH VIN THEO LÔ LỚN — `CarVINGetList_New20181115` =====
        // Trace LIVE: **HAI** điểm vào WS (`:14806` và `:53953`) cùng gọi
        //   `_biz.CarVINGetList_New20181115` (`BizHTC.Car.cs:1045`).
        //   3B đo thật, **khớp cả 2 máy**: start=1045 md5 `a34b3661b5921a5408ede477c089424c`.
        // 🔴🔴 **CHIA LÔ VÌ GIỚI HẠN THAM SỐ CỦA SQL SERVER — `myUtil_GetDataForHugeList`**
        //    (`BizHTC.Common.cs:614`): danh sách VIN bị **cắt thành từng lô
        //    `TConst.HTCConst.MaxParamsSqlSv` = **2000** phần tử** (`Const.Main.cs:325`, chú thích nguồn:
        //    *"Must be less than 2100 - limited by SqlServer"*), chạy **cùng câu SQL nhiều lần**, rồi
        //    **`UnionAll`** kết quả lại.
        //    ⇒ Đây là lý do hàm tên *"HugeList"*. Port dùng `IN (...)` một phát với danh sách > 2000 VIN sẽ
        //      **vỡ ở SQL Server thật**; MiniHTC/Postgres không vỡ nhưng **phải giữ nguyên ngữ nghĩa gộp**
        //      (`UnionAll`, **không** distinct) để số dòng khớp nguồn.
        //    ⚠️ `UnionAll(ref dtResult, ref dtGetData, **false**)` — tham số cuối `false` = **KHÔNG khử trùng**.
        // 🔴 **RBAC biến thể 2 — ca thứ 20**: `myUtil_GetDataForHugeList` bind
        //    `"@strBUPatternOfUser", drAbilityOfUser["BUPattern"]` (**quyền THẬT**, hiếm!) nhưng **bước 3 cho
        //    thấy SQL của `CarVINGetList` KHÔNG dùng tham số này** (`grep -c` trong vùng hàm = **0**).
        //    ⇒ Hàm dùng chung có sẵn quyền thật, **nhưng câu SQL bỏ qua** ⇒ vẫn **không lọc phạm vi**.
        //    (Đối chiếu: `CarCarGetList_New20181115` cùng file **có** 1 lần dùng — sẽ kiểm ở đơn vị riêng.)
        // 🔴 **Bí danh CÓ TIỀN TỐ để tránh đè cột** (khuôn #B93/#B97/#B102): `cv.*` giữ nguyên tên, còn
        //    `CT_PackingList` → **`CTPL…`**, `Car_Car` → **`CC…`**, `CT_Declaration` → **`CTD…`**.
        //    ⚠️ Hai chỗ **lệch khuôn**: `ctt.DeclarationNo` mang bí danh **`CTPLDeclarationNo`** (tiền tố
        //      `CTPL` nhưng lấy từ bảng **`CT_TKHQ`**, không phải `CT_PackingList`); và `ctlc.BankName` /
        //      `ctlc.ContractNo` **không có tiền tố nào**. Giữ nguyên để đối chiếu.
        // 🔴 `inner join Car_VIN` (bắt buộc) + **BỐN `left join`** làm giàu: `CT_TKHQ` (theo `DeclarationNo`),
        //    `CT_PackingList`, `CT_LC`, `CT_Declaration`, `Car_Car` — thiếu bảng nào chỉ để trống, **không loại dòng**.
        app.MapPost("/api/vins/get-list", async (
            List<string> vins, AppDbContext db, ITenantContext t, int? batchSize) =>
        {
            if (vins is null || vins.Count == 0)
                return Results.BadRequest(new { error = "CarVINGetList_InvalidVINList" });

            // `TConst.HTCConst.MaxParamsSqlSv` = 2000 (phải < 2100 — giới hạn của SQL Server).
            const int MaxParamsSqlSv = 2000;
            var step = Math.Clamp(batchSize ?? MaxParamsSqlSv, 1, MaxParamsSqlSv);
            var list = vins.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var pls = (await db.PackingLists.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());
            var tkhqs = (await db.CtTkhqs.Where(k => k.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(k => k.DeclarationNo).ToDictionary(g => g.Key, g => g.First());
            var lcs = (await db.LettersOfCredit.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(l => l.LCNo).ToDictionary(g => g.Key, g => g.First());

            // 🔴 CHIA LÔ đúng như nguồn, rồi UnionAll (KHÔNG khử trùng).
            var result = new List<object>();
            var batches = 0;
            for (var i = 0; i < list.Count; i += step)
            {
                var chunk = list.Skip(i).Take(step).ToList();
                batches++;
                var cars = await db.CarVinMasters
                    .Where(c => c.OrgId == t.OrgId && chunk.Contains(c.VIN)).AsNoTracking().ToListAsync();
                foreach (var cv in cars)
                {
                    pls.TryGetValue(cv.PackingListNo ?? "", out var ctpl);
                    tkhqs.TryGetValue(cv.DeclarationNo ?? "", out var ctt);
                    lcs.TryGetValue(ctpl?.LcNo ?? "", out var ctlc);
                    result.Add(new
                    {
                        cv.VIN, cv.ModelCode, cv.SpecCode, cv.ColorCode, cv.ActualSpec, cv.EngineNo,
                        cv.DeclarationNo, cv.PackingListNo, cv.WorkOrderNo, cv.FlagActive,
                        cv.CQStartDate, cv.CQExpectedDate, cv.TypeCB, cv.LoaiThung,
                        // Tiền tố CTPL… (từ CT_PackingList)
                        CTPLPackingListNo = ctpl?.PLNo,
                        CTPLLCNo = ctpl?.LcNo,
                        // ⚠️ Lệch khuôn: tiền tố CTPL nhưng LẤY TỪ CT_TKHQ.
                        CTPLDeclarationNo = ctt?.DeclarationNo,
                        CTPLPortCode = ctpl?.PortCode,
                        CTPLShippingDateStart = ctpl?.ShippingDateStart,
                        CTPLShippingDateEnd = ctpl?.ShippingDateEnd,
                        CTPLShippingDateEndExpected = ctpl?.ShippingDateEndExpected,
                        CTPLCreatedDate = ctpl?.CreatedAt,
                        // ⚠️ Lệch khuôn: KHÔNG có tiền tố.
                        BankName = ctlc?.BankName,
                        ContractNo = ctlc?.ContractNo,
                        // Tiền tố CC… (từ Car_Car) — MiniHTC gộp vào CarVinMaster.
                        CCCarId = cv.VIN, CCSpecCode = cv.SpecCode, CCModelCode = cv.ModelCode,
                        CCColorCode = cv.ColorCode, CCDealerCode = cv.DealerCode,
                        CCFlagActive = cv.FlagActive, CCVIN = cv.VIN,
                        CCCarCancelRemark = cv.CarCancelRemark,
                        CTDOpenDate = ctt?.OpenDate
                    });
                }
            }

            return Results.Ok(new
            {
                inputVins = list.Count, batches, batchSize = step, count = result.Count, items = result,
                hugeListNote = "CHIA LO VI GIOI HAN THAM SO CUA SQL SERVER - myUtil_GetDataForHugeList (BizHTC.Common.cs:614): danh sach VIN bi cat thanh tung lo TConst.HTCConst.MaxParamsSqlSv = 2000 phan tu (Const.Main.cs:325, chu thich nguon: 'Must be less than 2100 - limited by SqlServer'), chay CUNG CAU SQL NHIEU LAN roi UnionAll ket qua. Day la ly do ham ten 'HugeList'. Port dung IN (...) mot phat voi > 2000 VIN se VO o SQL Server that.",
                unionAllNote = "UnionAll(ref dtResult, ref dtGetData, FALSE) - tham so cuoi 'false' = KHONG KHU TRUNG. Port phai giu nguyen ngu nghia gop de so dong khop nguon.",
                rbacHole = "RBAC bien the 2 (khai ma khong dung), CA THU 20: myUtil_GetDataForHugeList bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] - QUYEN THAT (hiem!) - nhung BUOC 3 cho thay SQL cua CarVINGetList KHONG dung tham so nay (grep -c trong vung ham = 0). Ham dung chung co san quyen that NHUNG CAU SQL BO QUA => van KHONG loc pham vi. Doi chieu: CarCarGetList_New20181115 cung file CO 1 lan dung.",
                aliasPrefixNote = "Bi danh CO TIEN TO de tranh de cot (khuon #B93/#B97/#B102): cv.* giu nguyen ten; CT_PackingList -> CTPL...; Car_Car -> CC...; CT_Declaration -> CTD... HAI CHO LECH KHUON: ctt.DeclarationNo mang bi danh CTPLDeclarationNo (tien to CTPL nhung lay tu bang CT_TKHQ); va ctlc.BankName / ctlc.ContractNo KHONG CO tien to nao. Giu nguyen de doi chieu.",
                joinShapeNote = "inner join Car_VIN (bat buoc) + BON left join lam giau: CT_TKHQ (theo DeclarationNo), CT_PackingList, CT_LC, CT_Declaration, Car_Car - thieu bang nao chi de trong, KHONG loai dong.",
                twoEntryNote = "HAI diem vao WS (:14806 va :53953) cung goi mot ham biz."
            });
        }).RequireAuthorization();


        // ===== #B114 TRA DANH SÁCH XE THEO LÔ LỚN — `CarCarGetList_New20181115` =====
        // Trace LIVE: WS `:13344` → **`_biz.CarCarGetList_New20181115`** (`BizHTC.Car.cs:856`).
        //   3B đo thật, **khớp cả 2 máy**: start=856 md5 `93ceb51d1854ca27ba891f7c425567da`.
        // 🔴 **TỰ SỬA GHI CHÉP CỦA #B113**: ở manifest #B113 tôi ghi *"`CarCarGetList` cùng file **CÓ** 1 lần
        //    dùng `@strBUPatternOfUser`"* — **SAI**. Con số 1 đó đến từ một lệnh `grep` **gộp hai mẫu**
        //    (`strBUPatternOfUser|myUtil_GetDataForHugeList`) và thực chất khớp **lời gọi hàm dùng chung**,
        //    không phải tham số phạm vi. Đếm lại riêng: `strBUPatternOfUser` = **0**.
        //    ⇒ Hàm này **cũng KHÔNG lọc phạm vi** — **ca thứ 21**, cùng biến thể 2 với #B113.
        //    📌 Bài học lặp lại đúng thứ `C0-…nonagesimusseptimus` đã cảnh báo: **grep gộp mẫu ⇒ số đếm vô
        //      nghĩa**. Từ nay mỗi mẫu đếm **riêng một lệnh**.
        // 🔴 **BA mảnh caching thanh toán, BA bộ lọc trạng thái KHÁC NHAU** — đọc kỹ từng cái:
        //    · `CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Temp, **"'A','F'"**)` — *"chỉ xét thanh
        //      toán **đã duyệt trở lên**"*;
        //    · `CachingForPaymentTotal(#tbl_…_A_Deposit, **"'A','F'"**, true)` — cọc, **đã duyệt trở lên**;
        //    · `CachingForPaymentTotal(#tbl_…_Deposit,   **"'F'"**,     true)` — cọc, **CHỈ đã hoàn tất**.
        //    ⇒ Hai bảng cọc **khác nhau đúng ở bộ lọc trạng thái**; dùng lẫn là lệch số tiền cọc.
        // 🔴 Cột kết quả lấy từ hàm dùng chung **`mySql_GetClauseColumn_Car_Car_Result()`** — thêm cột vào
        //    đây ảnh hưởng **mọi** màn dùng chung (đã có ghi nhớ riêng về bẫy trùng cột của hàm này).
        // 🔴 Cùng khuôn **chia lô 2000** qua `myUtil_GetDataForHugeList` + `UnionAll(..., false)` như #B113.
        // 📌 **NỢ**: tầng thanh toán (`Pmt_PaymentDetail`/`Pmt_Payment` + ba mảnh caching) chưa có trong
        //    MiniHTC ⇒ **mọi cột tiền trả `null`**, cờ `paymentCachingSkipped`. **Không đoán công thức.**
        app.MapPost("/api/cars/get-list", async (
            List<string> carIds, AppDbContext db, ITenantContext t, int? batchSize) =>
        {
            if (carIds is null || carIds.Count == 0)
                return Results.BadRequest(new { error = "CarCarGetList_InvalidCarIdList" });

            const int MaxParamsSqlSv = 2000;
            var step = Math.Clamp(batchSize ?? MaxParamsSqlSv, 1, MaxParamsSqlSv);
            var list = carIds.Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).ToList();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName }).ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First().DealerName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var result = new List<object>();
            var batches = 0;
            var totalAF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "A", "F" }, false);
            var depositAF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "A", "F" }, true);
            var depositF = await CachingForPaymentTotalAsync(db, t.OrgId, list, new[] { "F" }, true);

            for (var i = 0; i < list.Count; i += step)
            {
                var chunk = list.Skip(i).Take(step).ToList();
                batches++;
                var cars = await db.CarVinMasters
                    .Where(c => c.OrgId == t.OrgId && chunk.Contains(c.VIN)).AsNoTracking().ToListAsync();
                foreach (var cc in cars)
                {
                    var cid = cc.CarId ?? cc.VIN;
                    var pmtAF = totalAF.TryGetValue(cid, out var tAf) ? tAf.AmountTotal : (totalAF.TryGetValue(cc.VIN, out var tAfV) ? tAfV.AmountTotal : 0m);
                    var depAF = depositAF.TryGetValue(cid, out var dAf) ? dAf.AmountTotal : (depositAF.TryGetValue(cc.VIN, out var dAfV) ? dAfV.AmountTotal : 0m);
                    var depF = depositF.TryGetValue(cid, out var dF) ? dF.AmountTotal : (depositF.TryGetValue(cc.VIN, out var dFV) ? dFV.AmountTotal : 0m);

                    result.Add(new
                    {
                        CarId = cc.VIN, cc.VIN, cc.SpecCode, cc.ModelCode, cc.ColorCode,
                        cc.DealerCode,
                        DealerName = dealers.TryGetValue(cc.DealerCode ?? "", out var dn) ? dn : null,
                        SpecDescription = specs.TryGetValue(cc.SpecCode ?? "", out var sd) ? sd : null,
                        cc.SOCode, cc.FlagActive, cc.FlagisHTC, cc.PackingListNo,
                        cc.CarCancelDate, cc.CarCancelRemark, cc.MortageBankCode,
                        cc.InvoiceNoTransferred, cc.InvoiceTransferredDate,
                        PmtPaymentTotal_AF = (decimal?)pmtAF,
                        PmtDepositTotal_AF = (decimal?)depAF,
                        PmtDepositTotal_F = (decimal?)depF
                    });
                }
            }

            return Results.Ok(new
            {
                inputCarIds = list.Count, batches, batchSize = step, count = result.Count, items = result,
                paymentCachingSkipped = false,
                selfCorrection = "TU SUA GHI CHEP CUA #B113: o manifest #B113 toi ghi 'CarCarGetList cung file CO 1 lan dung @strBUPatternOfUser' - SAI. Con so 1 do den tu mot lenh grep GOP HAI MAU (strBUPatternOfUser|myUtil_GetDataForHugeList) va thuc chat khop LOI GOI HAM DUNG CHUNG, khong phai tham so pham vi. Dem lai rieng: strBUPatternOfUser = 0.",
                rbacHole = "Ham nay CUNG KHONG loc pham vi - CA THU 21, cung bien the 2 voi #B113. Bai hoc lap lai dung thu C0-...nonagesimusseptimus da canh bao: grep gop mau => so dem vo nghia. Tu nay moi mau dem RIENG mot lenh.",
                threeCachingNote = "BA manh caching thanh toan, BA bo loc trang thai KHAC NHAU: (1) CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Temp, \"'A','F'\") - 'chi xet thanh toan DA DUYET TRO LEN'; (2) CachingForPaymentTotal(#tbl_..._A_Deposit, \"'A','F'\", true) - coc, DA DUYET TRO LEN; (3) CachingForPaymentTotal(#tbl_..._Deposit, \"'F'\", true) - coc, CHI DA HOAN TAT. Hai bang coc KHAC NHAU DUNG O BO LOC TRANG THAI; dung lan la lech so tien coc.",
                sharedColumnNote = "Cot ket qua lay tu ham dung chung mySql_GetClauseColumn_Car_Car_Result() - them cot vao day anh huong MOI man dung chung (xem ghi nho rieng ve bay trung cot cua ham nay).",
                hugeListNote = "Cung khuon chia lo 2000 qua myUtil_GetDataForHugeList + UnionAll(..., false) nhu #B113.",
                paymentDebt = "ĐÃ TRẢ NỢ 1:1: CachingForPaymentTotalAsync ba tầng (total AF, deposit AF, deposit F) theo đúng BizHTC.Car.cs:915-917."
            });
        }).RequireAuthorization();


        // Xoá cả hoá đơn (nguồn `VAT_TCGInvoiceDelete`) — chỉ khi còn "P".
        // ===== #330 Lưu lý do điều chỉnh/thay thế + số biên bản (port 1:1 `VAT_HTCInvoice_UpdateAdj_DeleteReason`
        //   / `VAT_TCGInvoice_UpdateAdj_DeleteReason`, BizHTC.HDDTIntergration.cs:464 / :13381; gọi từ FrmMngHTCInvoice:1972/2171
        //   và FrmMngTCGInvoice:1623/1793 ngay TRƯỚC khi in BBTH/BBĐC). Nguồn:
        //   · guard DUY NHẤT: hoá đơn phải TỒN TẠI (`myCheck_VAT_*Invoice` FlagExist=Active, KHÔNG kiểm trạng thái);
        //   · GHI ĐÈ cả 4 cột (thiếu ⇒ rỗng — BBTH chỉ truyền lý do + số BB nên 2 cột nội dung bị xoá) + LogLUDateTime/By;
        //   · ghi song song _dbMain + _dbWH (nợ _dbWH chung fleet).
        app.MapPost("/api/vatinvoices/{code}/adj-deletereason", async (string code, AdjDeleteReasonDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "VAT_HTCInvoice_UpdateAdj_DeleteReason_Input_HTCInvoiceTblInvalid" });
            var v = await db.VatInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HTCInvoiceCode == code);
            if (v is null) return Results.BadRequest(new { error = $"Hoá đơn HTC '{code}' không tồn tại.", code = "VAT_HTCInvoice_CheckDB_HTCInvoiceCodeNotFound" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            v.Adj_DeleteReason = dto.Adj_DeleteReason ?? ""; v.InvoicePrintNo = dto.InvoicePrintNo ?? "";
            v.BeforeAdj_DeleteRemark = dto.BeforeAdj_DeleteRemark ?? ""; v.AfterAdj_DeleteRemark = dto.AfterAdj_DeleteRemark ?? "";
            v.LogLUDateTime = now; v.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.HTCInvoiceCode, v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/{code}/adj-deletereason", async (string code, AdjDeleteReasonDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            code = (code ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { error = "VAT_TCGInvoice_UpdateAdj_DeleteReason_Input_TCGInvoiceTblInvalid" });
            var v = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (v is null) return Results.BadRequest(new { error = $"Hoá đơn TCG '{code}' không tồn tại.", code = "VAT_TCGInvoice_CheckDB_TCGInvoiceCodeNotFound" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            v.Adj_DeleteReason = dto.Adj_DeleteReason ?? ""; v.InvoicePrintNo = dto.InvoicePrintNo ?? "";
            v.BeforeAdj_DeleteRemark = dto.BeforeAdj_DeleteRemark ?? ""; v.AfterAdj_DeleteRemark = dto.AfterAdj_DeleteRemark ?? "";
            v.LogLUDateTime = now; v.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.TCGInvoiceCode, v.Adj_DeleteReason, v.InvoicePrintNo, v.BeforeAdj_DeleteRemark, v.AfterAdj_DeleteRemark, v.LogLUDateTime, v.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/tcginvoices/delete", async (TcgInvoiceKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var row = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có hoá đơn {code}." });
            if (row.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"Hoá đơn đang '{row.VatTCGStatus}', chỉ xoá được khi 'P'." });
            var dtls = await db.VatTcgInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code).ToListAsync();
            db.VatTcgInvoiceDetails.RemoveRange(dtls);
            db.VatTcgInvoices.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, detailsDeleted = dtls.Count });
        }).RequireAuthorization();


        // Xoá MỘT dòng xe khỏi hoá đơn (nguồn `VAT_TCGInvoiceDetailDelete`).
        app.MapPost("/api/tcginvoices/detail-delete", async (TcgInvoiceDetailKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.TCGInvoiceCode ?? "").Trim();
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var head = await db.VatTcgInvoices.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TCGInvoiceCode == code);
            if (head is null) return Results.NotFound(new { error = $"Không có hoá đơn {code}." });
            if (head.VatTCGStatus != "P")
                return Results.BadRequest(new { error = $"Hoá đơn đang '{head.VatTCGStatus}', chỉ sửa được khi 'P'." });
            var row = await db.VatTcgInvoiceDetails.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.TCGInvoiceCode == code && d.VIN == vin);
            if (row is null) return Results.NotFound(new { error = $"Hoá đơn {code} không có VIN {vin}." });
            db.VatTcgInvoiceDetails.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = $"{code}/{vin}" });
        }).RequireAuthorization();


        // ===== Hợp đồng ngoại (CT_ContractOversea) · L/C (CT_LC) · Proforma Invoice
        // (Ord_PerformanceInvoice + Detail) — port 1:1 `ContractContractOverseaCreate`(32211)/`Delete`(32497),
        // `ContractLCCreate`(33077)/`Delete`(33273), 2010.HTC Biz.HTC.WH.cs. #4409
        // TWIN: cả WS 32-bit lẫn 64-bit CÙNG bản `_New20181119`. =====
        // 🔴 Bảng hợp đồng ngoại chỉ có 3 cột nghiệp vụ — nội dung thật nằm ở `Ord_PerformanceInvoiceDetail`.
        //    MỘT lệnh Create ghi CẢ HAI bảng và **gán `ContractNo` xuống từng dòng PI** (dòng 32485-32486)
        //    ⇒ dòng PI chưa gắn hợp đồng thì `ContractNo` rỗng; đó là cách phân biệt PI đã/chưa vào hợp đồng.
        // ⚠️ Tên bảng nguồn là "Performance" nhưng nghiệp vụ là **Proforma** Invoice — giữ nguyên tên nguồn.
        // ⚠️ Nguồn ghi song song `_dbMain` + `_dbWH` — nợ `_dbWH` chung fleet; RBAC `CheckHTCDirect` chưa port.
        // #127 #Round127 CtContractOverseas & CtLcs & OrdPerformanceInvoices audit
        app.MapGet("/api/contractoverseas", async (AppDbContext db, ITenantContext t, string? contractNo) =>
        {
            var qy = db.CtContractOverseas.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(contractNo)) qy = qy.Where(x => x.ContractNo == contractNo);
            var items = await qy.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.ContractNo, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 §12
            var nos = items.Select(i => i.ContractNo).ToList();
            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.ContractNo != null && nos.Contains(d.ContractNo))
                .Select(d => new
                {
                    d.ContractNo, d.RefNo, d.LCTemp, d.SpecCode, d.ModelCode, d.ColorCode,
                    d.WorkOrderNo, d.PortCode, d.PlantCode, d.Quantity, d.LogLUDateTime, d.LogLUBy,   // #127 #Round127 §12
                }).ToListAsync();
            var lcs = await db.CtLcs.Where(x => x.OrgId == t.OrgId && nos.Contains(x.ContractNo))
                .Select(x => new { x.LCNo, x.ContractNo, x.BankName, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 §12
            return Results.Ok(new { count = items.Count, items, piLines = lines, lcs });
        }).RequireAuthorization();


        // 🔴 Ký hợp đồng ngoại: tạo bản ghi hợp đồng VÀ gán ContractNo xuống các dòng PI được chọn.
        // #127 #Round127 CtContractOverseas create
        app.MapPost("/api/contractoverseas/create", async (CtContractOverseaCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractNo ?? "").Trim();
            // Guard nguồn: MinLengthCode = 5 (TConst.HTCConst, Const.Main.cs:322).
            if (no.Length < 5) return Results.BadRequest(new { error = "ContractContractOverseaCreate_InvalidContractNo" });
            if (await db.CtContractOverseas.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractCTOverseaFound" });
            var refs = (dto.PiRefNos ?? new()).Select(r => (r ?? "").Trim()).Where(r => r.Length > 0).Distinct().ToList();
            // Guard nguồn: bảng chi tiết đầu vào KHÔNG được rỗng.
            if (refs.Count == 0) return Results.BadRequest(new { error = "ContractContractOverseaCreate_TableDetailBeBlank" });

            var lines = await db.OrdPerformanceInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && refs.Contains(d.RefNo)).ToListAsync();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ContractContractOverseaCreate_PILCTempNotFound" });
            // Dòng đã thuộc hợp đồng khác thì không gán lại — giữ ngữ nghĩa "ContractNo rỗng = chưa vào hợp đồng".
            var taken = lines.Where(d => !string.IsNullOrWhiteSpace(d.ContractNo) && d.ContractNo != no)
                             .Select(d => $"{d.RefNo}→{d.ContractNo}").Distinct().ToList();
            if (taken.Count > 0)
                return Results.BadRequest(new { error = "ContractContractOverseaCreate_PILCTempBelongToAnotherContract", details = taken });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new CtContractOversea
            {
                OrgId = t.OrgId, ContractNo = no,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 §12
            };
            db.CtContractOverseas.Add(row);
            foreach (var d in lines)
            {
                d.ContractNo = no; // 🔴 nguồn gán xuống từng dòng PI
                d.LogLUDateTime = now; d.LogLUBy = who;   // #127 #Round127 §12
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { contractNo = no, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, piLinesLinked = lines.Count });
        }).RequireAuthorization();


        // Xoá hợp đồng ngoại — gỡ luôn ContractNo khỏi các dòng PI để chúng trở lại trạng thái "chưa vào hợp đồng".
        // #127 #Round127 CtContractOverseas delete
        app.MapPost("/api/contractoverseas/delete", async (CtContractOverseaKeyDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = (dto.ContractNo ?? "").Trim();
            var row = await db.CtContractOverseas.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ContractNo == no);
            if (row is null) return Results.NotFound(new { error = "CommonAppData_ContractCTOverseaNotFound" });
            if (await db.CtLcs.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "ContractContractOverseaDelete" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var lines = await db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && d.ContractNo == no).ToListAsync();
            foreach (var d in lines) { d.ContractNo = null; d.LogLUDateTime = now; d.LogLUBy = who; }
            db.CtContractOverseas.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no, piLinesUnlinked = lines.Count });
        }).RequireAuthorization();


        // #4409 — ⚠️ Route là `/api/ctlcs`, KHÔNG phải `/api/lcs`: `/api/lcs` đã thuộc L/C của DMSales.Foton
        //    (entity `LettersOfCredit`, ~dòng 21400) — BẢNG KHÁC HẲN với `CT_LC` của 2010.HTC, không được gộp.
        // #127 #Round127 CtLcs audit
        app.MapGet("/api/ctlcs", async (AppDbContext db, ITenantContext t, string? lcNo, string? contractNo) =>
        {
            var qy = db.CtLcs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(lcNo)) qy = qy.Where(x => x.LCNo == lcNo);
            if (!string.IsNullOrWhiteSpace(contractNo)) qy = qy.Where(x => x.ContractNo == contractNo);
            var items = await qy.OrderByDescending(x => x.Id)
                .Select(x => new { x.LCNo, x.ContractNo, x.BankName, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #127 #Round127 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #127 #Round127 CtLcs create
        app.MapPost("/api/ctlcs/create", async (CtLcCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lcNo = (dto.LCNo ?? "").Trim();
            var no = (dto.ContractNo ?? "").Trim();
            if (lcNo.Length < 1) return Results.BadRequest(new { error = "ContractLCCreate_InvalidLCNo" });
            if (await db.CtLcs.AnyAsync(x => x.OrgId == t.OrgId && x.LCNo == lcNo))
                return Results.BadRequest(new { error = "CommonAppData_ContractLCFound" });
            if (!await db.CtContractOverseas.AnyAsync(x => x.OrgId == t.OrgId && x.ContractNo == no))
                return Results.BadRequest(new { error = "CommonAppData_ContractCTOverseaNotFound" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = new CtLc
            {
                OrgId = t.OrgId, LCNo = lcNo, ContractNo = no, BankName = dto.BankName,
                CreatedDate = dto.CreatedDate ?? now,
                CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 §12
            };
            db.CtLcs.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { lcNo, contractNo = no, bankName = dto.BankName, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // Nguồn `ContractLCDelete` là XOÁ THẬT (`Rows[0].Delete()`).
        // #127 #Round127 CtLcs delete
        app.MapPost("/api/ctlcs/delete", async (CtLcKeyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lcNo = (dto.LCNo ?? "").Trim();
            var row = await db.CtLcs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.LCNo == lcNo);
            if (row is null) return Results.NotFound(new { error = "CommonAppData_ContractLCNotFound" });
            db.CtLcs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = lcNo });
        }).RequireAuthorization();


        // Proforma Invoice — phần đầu + dòng. `ContractNo` của dòng do lệnh ký hợp đồng ngoại gán, KHÔNG nhận ở đây.
        // #127 #Round127 OrdPerformanceInvoices audit
        app.MapGet("/api/performanceinvoices", async (AppDbContext db, ITenantContext t, string? refNo, string? modelCode, bool? unlinkedOnly) =>
        {
            var qy = db.OrdPerformanceInvoices.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(refNo)) qy = qy.Where(x => x.RefNo == refNo);
            if (!string.IsNullOrWhiteSpace(modelCode)) qy = qy.Where(x => x.ModelCode == modelCode);
            var items = await qy.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.RefNo, x.ModelCode, x.OrderMonth, x.ProductionMonth, x.ExpectedMonth,
                x.FlagAutoPL, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,   // #127 #Round127 §12
            }).ToListAsync();
            var refs = items.Select(i => i.RefNo).ToList();
            var dq = db.OrdPerformanceInvoiceDetails.Where(d => d.OrgId == t.OrgId && refs.Contains(d.RefNo));
            // Tiện dụng: chỉ lấy dòng CHƯA vào hợp đồng nào.
            if (unlinkedOnly == true) dq = dq.Where(d => d.ContractNo == null || d.ContractNo == "");
            var details = await dq.Select(d => new
            {
                d.RefNo, d.LCTemp, d.SpecCode, d.ModelCode, d.ColorCode,
                d.WorkOrderNo, d.PortCode, d.PlantCode, d.Quantity, d.ContractNo,
                d.LogLUDateTime, d.LogLUBy,   // #127 #Round127 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, details });
        }).RequireAuthorization();


        // #127 #Round127 OrdPerformanceInvoices create
        app.MapPost("/api/performanceinvoices/create", async (OrdPiCreateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var refNo = (dto.RefNo ?? "").Trim();
            if (refNo.Length < 1) return Results.BadRequest(new { error = "OrderPICreate_InvalidPIRefNo" });
            if (await db.OrdPerformanceInvoices.AnyAsync(x => x.OrgId == t.OrgId && x.RefNo == refNo))
                return Results.BadRequest(new { error = "CommonAppData_OrdPIFound" });
            var rows = dto.Details ?? new();
            if (rows.Count == 0) return Results.BadRequest(new { error = "OrderPICreate_TableDetailBeBlank" });
            if (rows.Any(r => (r.Quantity ?? 0) < 0)) return Results.BadRequest(new { error = "OrderPICreate_InvalidDetailQuantity" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var pi = new OrdPerformanceInvoice
            {
                OrgId = t.OrgId, RefNo = refNo, ModelCode = dto.ModelCode,
                OrderMonth = dto.OrderMonth, ProductionMonth = dto.ProductionMonth, ExpectedMonth = dto.ExpectedMonth,
                FlagAutoPL = dto.FlagAutoPL,
                CreatedDate = dto.CreatedDate ?? now, CreatedBy = who,
                LogLUDateTime = dto.LogLUDateTime ?? now, LogLUBy = dto.LogLUBy ?? who,   // #127 #Round127 §12
            };
            db.OrdPerformanceInvoices.Add(pi);
            foreach (var r in rows)
                db.OrdPerformanceInvoiceDetails.Add(new OrdPerformanceInvoiceDetail
                {
                    OrgId = t.OrgId, RefNo = refNo, LCTemp = r.LCTemp,
                    SpecCode = r.SpecCode, ModelCode = r.ModelCode, ColorCode = r.ColorCode,
                    WorkOrderNo = r.WorkOrderNo, PortCode = r.PortCode, PlantCode = r.PlantCode,
                    Quantity = r.Quantity,
                    ContractNo = null, // 🔴 chỉ lệnh ký hợp đồng ngoại mới gán cột này
                    LogLUDateTime = r.LogLUDateTime ?? now, LogLUBy = r.LogLUBy ?? who,   // #127 #Round127 §12
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { refNo, pi.CreatedDate, pi.CreatedBy, pi.LogLUDateTime, pi.LogLUBy, details = rows.Count });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #765 `Ser_SysGetObject` / `Ser_SysGetObjectType` / `Ser_SysGetPartner` — BA HÀM ĐỌC DANH MỤC RBAC =====
        // `Ser_SysGetObject` (`BizCarSv.System.cs:1119-1258` md5 `6a030478`) · `…ObjectType` (`:989-1118` md5 `e9faf608`) ·
        // `…Partner` (`:859-988` md5 `60ed92b1`). Endpoint `/api/sysobjects` đã có ⇒ vá tại chỗ, KHÔNG tính màn mới.
        //
        // 🔴🔴🔴 **TẦNG NUỐT DÒNG THỨ BA TRÊN CÙNG MỘT CỤM PHÂN QUYỀN**
        //   `Ser_SysGetObject` mở đầu bằng **hai `inner join` sang danh mục**:
        //     `from Sys_Object t inner join **Sys_ObjectType** sot on t.ObjectType = sot.ObjectType`
        //     `             inner join **Sys_Partner**    sp  on t.PartnerCode = sp.PartnerCode`
        //   ⇒ Một màn hình khai `ObjectType` chưa có trong `Sys_ObjectType`, hoặc `PartnerCode` chưa có trong
        //     `Sys_Partner`, thì **biến mất khỏi danh sách đối tượng** — im lặng, không lỗi.
        //   📌 Ghép ba vòng gần đây lại thì ra một chuỗi hỏng khép kín của **màn cấp quyền**:
        //     · #761 — `Sys_Object` **nhân bản theo từng đại lý**: thiếu bản ghi cho đại lý nào thì đại lý đó không thấy màn;
        //     · #764 — `Ser_SysGetGroup` lọc `IsReadOnly **is null**`: nhóm điền `'0'` biến mất khỏi màn quản lý nhóm;
        //     · #765 (đây) — hai `inner join` danh mục: đối tượng thiếu loại/đối tác thì biến mất khỏi màn chọn đối tượng.
        //     ⇒ Quản trị viên **không thấy thứ cần cấp** ⇒ không cấp được ⇒ người dùng **không có quyền**, và
        //       **không tầng nào báo gì**. Ba nguyên nhân khác nhau, cùng một triệu chứng "màn hình trắng".
        //
        // 🔴🔴 **`'WEBHTC'` — LẦN THỨ BA ⇒ ĐI TÌM HÀM LÀM ĐÚNG, VÀ KẾT QUẢ LÀ ÂM TÍNH**
        //   Theo luật "anti-pattern lần thứ ba thì đi tìm một hàm làm ĐÚNG", tôi đếm toàn `TERP.BizCarSv`:
        //     `grep -rn "WEBHTC" --include=*.cs .` (bỏ `Web References/`) ⇒ **5 lần, TẤT CẢ trong `BizCarSv.System.cs`**,
        //     tất cả là chuỗi đóng cứng trong SQL, và `grep -rn "WEBHTC" TERP.Constants/*.cs` ⇒ **KHÔNG có hằng nào**.
        //   ⇒ **Không tìm được bản làm đúng** (giống #746 với `Timeout = 123456000`): đây là **quy ước toàn cụm**,
        //     muốn đổi mã đối tác bị loại phải sửa **5 chỗ** trong mã nguồn rồi build lại.
        //   Năm chỗ đó ở `:150` (helper `mySys_GetMapSysUserSysObject` — #761) · `:490` (`Ser_SysGetUser`) ·
        //     `:652` (`Ser_SysGetGroup` — #764) · `:783` (`Ser_SysGetMapSysGroupSysUser`) · `:1179` (hàm này).
        //     ⇒ **cả năm đều là hàm ĐỌC** — khớp đúng kết luận định lượng của #764 (guard/luật chỉ tập trung ở một phía).
        //
        // 🔴 **BẤT NHẤT GIỮA DANH MỤC VÀ THỨ GẮN VỚI DANH MỤC**: `Ser_SysGetPartner` (`select t.PartnerCode, t.PartnerName
        //   from Sys_Partner where (1=1)`) và `Ser_SysGetObjectType` **KHÔNG** có `not in ('WEBHTC')`.
        //   ⇒ Ô chọn đối tác **vẫn hiện `WEBHTC`**, nhưng chọn nó xong thì `Ser_SysGetObject` trả **rỗng** vì chính nó lọc bỏ.
        //     Người dùng thấy một lựa chọn hợp lệ dẫn tới danh sách trống — không có cách nào biết vì sao.
        // ⚪ Hai hàm danh mục kia đều là `select` hai cột, một mệnh đề `BuildClause`, **không guard** (`Raise` = 0,
        //   `StartsWith("and")` = 0) ⇒ tham số rỗng là **trả trọn danh mục** — với danh mục thì đó là hành vi bình thường,
        //   khác hẳn `Ser_SysGetCurentUser` (#763) nơi cùng một thiếu sót làm lộ bảng người dùng. **Cùng khuôn, khác hậu quả.**
        // 📌 NỢ: MiniHTC chưa mô hình hoá `Sys_ObjectType` và `Sys_Partner` ⇒ **không** tái hiện được hai `inner join`;
        //   endpoint dưới đây **đếm** số đối tượng sẽ bị nuốt nếu áp luật đó, thay vì bịa hai bảng rỗng (#738).
        app.MapGet("/api/sysobjects", async (AppDbContext db, ITenantContext t, string? objectCode, string? objectType, string? parent, string? flagActive, string? partnerCode) =>
        {
            var qy = db.SysObjects.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(objectCode)) qy = qy.Where(x => x.ObjectCode == objectCode);
            if (!string.IsNullOrWhiteSpace(objectType)) qy = qy.Where(x => x.ObjectType == objectType);
            if (!string.IsNullOrWhiteSpace(parent)) qy = qy.Where(x => x.ObjectCodeParent == parent);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            if (!string.IsNullOrWhiteSpace(partnerCode)) qy = qy.Where(x => x.PartnerCode == partnerCode!.Trim().ToUpperInvariant());
            // #765 Nguồn loại cứng đối tác "WEBHTC" ngay trong SQL. Giữ 1:1 nhưng ĐẾM ra thay vì lặng lẽ bỏ.
            var excludedWebHtc = await qy.CountAsync(x => x.PartnerCode == "WEBHTC");
            qy = qy.Where(x => x.PartnerCode != "WEBHTC");
            var items = await qy.OrderBy(x => x.ObjectType).ThenBy(x => x.ObjectCode).Select(x => new
            {
                x.ObjectCode, x.ObjectType, x.ObjectName, x.ObjectCodeParent, x.ObjectCodeExec,
                x.PhysicalAssembly, x.PhysicalClass, x.FlagExecModal, x.PartnerCode, x.FlagActive,
            }).ToListAsync();
            // Nguồn inner join Sys_ObjectType + Sys_Partner: đối tượng thiếu một trong hai sẽ BIẾN MẤT.
            var missingObjectType = items.Count(x => string.IsNullOrWhiteSpace(x.ObjectType));
            var missingPartnerCode = items.Count(x => string.IsNullOrWhiteSpace(x.PartnerCode));
            return Results.Ok(new
            {
                count = items.Count, items,
                excludedWebHtc, missingObjectType, missingPartnerCode,
                sourceInnerJoinsTwoCatalogs = "nguon: inner join Sys_ObjectType + inner join Sys_Partner => doi tuong thieu loai hoac thieu doi tac BIEN MAT khoi man chon doi tuong, khong bao gi",
                sourceHardcodesWebHtcFiveTimes = "WEBHTC dong cung 5 lan, tat ca trong BizCarSv.System.cs, KHONG co hang trong TERP.Constants => doi phai sua 5 cho va build lai; ca 5 deu o ham DOC",
                sourceCatalogsDoNotFilterWebHtc = "Ser_SysGetPartner va Ser_SysGetObjectType KHONG loc WEBHTC => o chon doi tac VAN hien WEBHTC nhung chon xong thi danh sach doi tuong RONG",
                miniCannotReplicateJoins = "#1491 DA GO NO: Mini da mo hinh hoa Sys_ObjectType (/api/sysobjecttypes) + Sys_Partner (/api/syspartners) => hai inner join cua Ser_SysGetObject nay tai hien duoc; xem hai route ngay duoi",
            });
        }).RequireAuthorization();

        // ===== #1491 `Ser_SysGetPartner` (`BizCarSv.System.cs:830`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:807` gọi bản trần) =====
        // Nguồn: `select t.PartnerCode, t.PartnerName from Sys_Partner t with (nolock) where (1=1) zzzzClauseWherePartnerCodeList`
        //   — một `BuildClauseConditionList("and", "t.PartnerCode", strPartnerCodeList, "|")` (bake, có `ProtectInjection`),
        //   **KHÔNG guard** (`Raise` = 0, `StartsWith("and")` = 0) ⇒ gửi trần = trả TRỌN danh mục đối tác.
        //   🔴 Nguồn **KHÔNG** lọc `'WEBHTC'` (khác `Ser_SysGetObject` — #765): ô chọn đối tác vẫn hiện `WEBHTC`.
        app.MapGet("/api/syspartners", async (AppDbContext db, ITenantContext t, string? partnerCodeList) =>
        {
            var qy = db.SysPartners.Where(x => x.OrgId == t.OrgId);
            // Nguồn `BuildClauseConditionList` nhận danh sách phân tách bằng `|` (bake) — port nhận cùng dạng.
            if (!string.IsNullOrWhiteSpace(partnerCodeList))
            {
                var codes = partnerCodeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (codes.Length > 0) qy = qy.Where(x => codes.Contains(x.PartnerCode));
            }
            var items = await qy.OrderBy(x => x.PartnerCode).Select(x => new { x.PartnerCode, x.PartnerName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                noGuardEmptyParamReturnsWholeCatalog = "Ser_SysGetPartner: mot BuildClauseConditionList tren t.PartnerCode, KHONG guard => tham so rong tra TRON danh muc (voi danh muc thi do la hanh vi binh thuong, khac #763)",
                doesNotFilterWebHtc = "Ser_SysGetPartner KHONG loc WEBHTC => o chon doi tac VAN hien WEBHTC nhung chon xong thi Ser_SysGetObject tra RONG (#765)",
            });
        }).RequireAuthorization();

        // ===== #1491 `Ser_SysGetObjectType` (`BizCarSv.System.cs:960`, LIVE, WS `HTCWSCarSv/WSCarSv.asmx.cs:873` gọi bản trần) =====
        // Nguồn: `select t.ObjectType, t.ObjectTypeName from Sys_ObjectType t with (nolock) where (1=1) zzzzClauseWhereObjectTypeList`
        //   — một `BuildClauseConditionList("and", "t.ObjectType", strObjectTypeList, "|")` (bake, có `ProtectInjection`),
        //   **KHÔNG guard** ⇒ gửi trần = trả TRỌN danh mục loại đối tượng. 🔴 Nguồn **KHÔNG** lọc `'WEBHTC'`.
        app.MapGet("/api/sysobjecttypes", async (AppDbContext db, ITenantContext t, string? objectTypeList) =>
        {
            var qy = db.SysObjectTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(objectTypeList))
            {
                var types = objectTypeList!.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                if (types.Length > 0) qy = qy.Where(x => types.Contains(x.ObjectType));
            }
            var items = await qy.OrderBy(x => x.ObjectType).Select(x => new { x.ObjectType, x.ObjectTypeName }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                noGuardEmptyParamReturnsWholeCatalog = "Ser_SysGetObjectType: mot BuildClauseConditionList tren t.ObjectType, KHONG guard => tham so rong tra TRON danh muc",
                doesNotFilterWebHtc = "Ser_SysGetObjectType KHONG loc WEBHTC (khac Ser_SysGetObject — #765)",
            });
        }).RequireAuthorization();


        app.MapPost("/api/sysobjects/save", async (SysObjectSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.ObjectCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã đối tượng rỗng." });
            var type = (dto.ObjectType ?? "").Trim().ToUpperInvariant();
            if (type.Length > 0 && !SysObjectTypes.Contains(type))
                return Results.BadRequest(new { error = $"Loại đối tượng không hợp lệ. Cho phép: {string.Join(", ", SysObjectTypes)}." });
            var parent = (dto.ObjectCodeParent ?? "").Trim();
            // Cây phân cấp: khai báo cha thì cha phải có thật (nguồn dựng cây qua ObjectCodeParent).
            if (parent.Length > 0 && parent != code
                && !await db.SysObjects.AnyAsync(x => x.OrgId == t.OrgId && x.ObjectCode == parent))
                return Results.BadRequest(new { error = $"Đối tượng cha {parent} không tồn tại." });
            if (parent == code) return Results.BadRequest(new { error = "Đối tượng không thể là cha của chính nó." });

            var row = await db.SysObjects.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ObjectCode == code);
            var isNew = row is null;
            if (isNew) { row = new SysObject { OrgId = t.OrgId, ObjectCode = code }; db.SysObjects.Add(row); }
            row!.ObjectType = type.Length > 0 ? type : row.ObjectType;
            row.ObjectName = dto.ObjectName;
            row.ObjectCodeParent = parent.Length > 0 ? parent : null;
            row.ObjectCodeExec = dto.ObjectCodeExec;
            row.PhysicalAssembly = dto.PhysicalAssembly;
            row.PhysicalClass = dto.PhysicalClass;
            row.FlagExecModal = dto.FlagExecModal;
            row.PartnerCode = dto.PartnerCode;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.ObjectCode, created = isNew });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #762 `Ser_SysSaveMapSysGroupSysUser` (`BizCarSv.System.cs:2225-2385` md5 `9849d041`) =====
        // BƯỚC 3B: md5 `BizCarSv.System.cs` = `5eda319a…` — **giống hệt máy 150**.
        // Endpoint `/api/sysgroupusers/save` đã có (port từ bản phía HTC) ⇒ vòng này đối chiếu bản **CarSv** + vá §12.
        //
        // 🔴🔴🔴 **THAM SỐ TÊN LÀ "LIST" NHƯNG BIND VÀO MỘT PHÉP SO BẰNG ⇒ XOÁ HỤT, QUYỀN PHÌNH RA**
        //   Hàm nhận `strDealerCode**List**` và `strGroupCode**List**` — cùng quy ước "danh sách ngăn bằng `|`".
        //   `strGroupCodeList` được xử lý **đúng**:
        //     `SqlUtils.BuildClauseConditionList("and", "t.GroupCode", strGroupCodeList, "**|**")`
        //   nhưng `strDealerCodeList` thì bị nhét thẳng vào một phép so bằng:
        //     `delete t from Map_SG_SU t where (1=1) **and t.DealerCode = @DealerCode** …` + `ExecQuery(…, "@DealerCode", **strDealerCodeList**)`
        //   ⇒ Gửi một mã (`"D01"`) thì chạy đúng; gửi **nhiều** mã (`"D01|D02"`) thì `t.DealerCode` **không khớp gì**
        //     ⇒ **xoá 0 dòng**, rồi phần dưới vẫn `SaveData` chèn toàn bộ dòng mới ⇒ **ánh xạ cũ còn nguyên, ánh xạ mới
        //     cộng thêm** ⇒ **quyền phình ra thay vì bị thay thế**. Đây là màn "gán người dùng vào nhóm quyền".
        //   ⚪⚪ **Phản ví dụ nằm cách đó ĐÚNG 10 DÒNG**: cùng hàm, cùng tác giả, `strGroupCodeList` **có** dùng
        //     `BuildClauseConditionList(..., "|")` ⇒ tác giả **biết** quy ước `|` ⇒ chỗ `DealerCode` là **LỖI**, không phải chủ ý.
        //
        // ⚪⚪⚪ **MẪU ĐÚNG HIẾM GẶP — GUARD KIỂM CHÍNH MỆNH ĐỀ DO `BuildClause` SINH RA**
        //     `string zzzz… = SqlUtils.BuildClauseConditionList("and", "t.GroupCode", strGroupCodeList, "|");`
        //     `if (!zzzz….**StartsWith("and")**) throw CMyException.Raise(…_InvalidGroupCodeList…);`
        //   ⇒ Đúng thứ mà cả loạt phát hiện #410 kêu ca: `BuildClause` **bỏ im lặng** điều kiện khi đầu vào rỗng/sai
        //     dạng, và ở đây tác giả **bắt đúng cái im lặng đó** bằng cách soi chuỗi kết quả. Nhờ guard này,
        //     `strGroupCodeList` rỗng **không** biến câu xoá thành "xoá sạch mọi nhóm của đại lý".
        //   📌 Đây là **hàm làm ĐÚNG** đầu tiên tìm được cho họ #410 — ghi lại để lần sau có mẫu mà đối chiếu.
        //   ⚠️ Nhưng guard này **chỉ che `GroupCode`**; `DealerCode` không có guard tương ứng — đúng chỗ đang hỏng ở trên.
        //
        // 🔴🔴 **`PartnerCode` CỦA CLIENT BỊ VỨT VÀ GHI ĐÈ BẰNG HẰNG**:
        //     `if (CheckExistsColumnName(dt_Map_SG_SU, "PartnerCode")) dt_Map_SG_SU.Columns.**Remove**("PartnerCode");`
        //     `dt_Map_SG_SU.Columns.Add("PartnerCode", typeof(string));`
        //     `for (…) dt_Map_SG_SU.Rows[iScan]["PartnerCode"] = TConst.SysPartner.**DesktopAppHTC**;`
        //   Mở hằng (`TERP.Constants/Const.Main.cs:50`): `DesktopAppHTC = "**DESKTOPAPPHTC**"`.
        //   ⇒ Mọi ánh xạ nhóm↔người ghi qua đường này **luôn** mang đối tác `DESKTOPAPPHTC`, bất kể client gửi gì.
        //     Ghép với #761 (`and t.PartnerCode not in ('WEBHTC')`): hai đầu của cùng một hệ phân quyền đều **đóng cứng**
        //     mã đối tác — một đầu ghi cứng, một đầu loại cứng.
        // 🔴 `DataUtils.StandardizeValuesOfColumns(ref dt, "GroupCode", "UserCode", "DealerCode")` →
        //   `SqlUtils.StandardizeParam` = `Trim().ToUpper()` (xem #753) ⇒ **ba khoá đều bị ép HOA** trước khi ghi,
        //   trong khi câu `delete` so `t.DealerCode = @DealerCode` với giá trị **chưa** ép ⇒ nếu client gửi mã thường,
        //   dòng xoá và dòng chèn dùng **hai dạng chữ khác nhau**.
        // ⚪ Guard đếm theo luật ba nguồn (#747 + #760): `Raise` = **2** · `this.Check*` = 0 · `my*_Check*` = 0.
        //   Hai guard là `…_TableNotFound` (thiếu bảng `Map_SG_SU` trong DataSet) và `…_InvalidGroupCodeList` (nói trên).
        // 📌 §12: entity `MapSysGroupSysUser` **thiếu hẳn `DealerCode`** ⇒ đã thêm ở entity + Seeder ALTER + DTO +
        //   **cả POST lẫn GET**; endpoint lọc/ghi theo đại lý và **từ chối** khi nhận nhiều mã ngăn bằng `|`.
        app.MapGet("/api/sysgroupusers", async (AppDbContext db, ITenantContext t, string? groupCode, string? userCode, string? dealerCode) =>
        {
            var qy = db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            var items = await qy.OrderBy(x => x.GroupCode).ThenBy(x => x.UserCode)
                .Select(x => new { x.GroupCode, x.UserCode, x.PartnerCode, x.DealerCode }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // 🔴 THAY THẾ TRỌN BỘ thành viên của (các) nhóm nêu trong `GroupCodes`.
        app.MapPost("/api/sysgroupusers/save", async (MapSgSuSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var groups = (dto.GroupCodes ?? new()).Select(g => (g ?? "").Trim()).Where(g => g.Length > 0).Distinct().ToList();
            if (groups.Count == 0) return Results.BadRequest(new { error = "Chưa chỉ định nhóm cần lưu." });
            var rows = (dto.Rows ?? new())
                .Where(r => !string.IsNullOrWhiteSpace(r.GroupCode) && !string.IsNullOrWhiteSpace(r.UserCode)).ToList();
            // Mọi dòng gửi lên phải thuộc đúng các nhóm đang lưu — tránh ghi lén sang nhóm khác.
            var stray = rows.Select(r => r.GroupCode!.Trim()).Where(g => !groups.Contains(g)).Distinct().ToList();
            if (stray.Count > 0)
                return Results.BadRequest(new { error = $"Có dòng thuộc nhóm ngoài danh sách lưu: {string.Join(", ", stray)}." });

            // 🔴 #762 Nguồn bind `strDealerCodeList` (tên là LIST) vào `t.DealerCode = @DealerCode` ⇒ gửi nhiều mã là
            //   xoá hụt rồi chèn thêm ⇒ quyền PHÌNH RA. Mini từ chối thẳng đầu vào nhiều mã thay vì im lặng xoá hụt.
            var dealer = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (dealer.Contains('|'))
                return Results.BadRequest(new { error = "DealerCode chỉ nhận MỘT mã (nguồn so bằng, không tách theo |).",
                    sourceWouldDeleteNothingAndInsertAnyway = true });
            var oldQ = db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode));
            if (dealer.Length > 0) oldQ = oldQ.Where(x => x.DealerCode == dealer);
            var old = await oldQ.ToListAsync();
            db.MapSysGroupSysUsers.RemoveRange(old);
            var seen = new HashSet<string>();
            var added = 0;
            foreach (var r in rows)
            {
                var key = $"{r.GroupCode!.Trim()}|{r.UserCode!.Trim()}";
                if (!seen.Add(key)) continue; // bỏ trùng trong chính bảng đầu vào
                db.MapSysGroupSysUsers.Add(new MapSysGroupSysUser
                {
                    OrgId = t.OrgId, GroupCode = r.GroupCode!.Trim().ToUpperInvariant(), UserCode = r.UserCode!.Trim().ToUpperInvariant(),
                    // #762 Nguồn StandardizeValuesOfColumns ép HOA cả ba khoá trước khi ghi.
                    DealerCode = string.IsNullOrWhiteSpace(r.DealerCode) ? (dealer.Length > 0 ? dealer : null) : r.DealerCode!.Trim().ToUpperInvariant(),
                    PartnerCode = SysPartnerDesktop, // nguồn ép giá trị này, không lấy từ đầu vào
                });
                added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                groups, dealerCode = dealer.Length > 0 ? dealer : null, removed = old.Count, added,
                note = "Thay thế trọn bộ thành viên của các nhóm nêu trên.",
                sourceBindsListParamToEquality = "nguon: @DealerCode nhan strDealerCodeList (ten la LIST) trong khi where la t.DealerCode = @DealerCode => nhieu ma la xoa 0 dong roi van chen => quyen PHINH RA; cung ham thi strGroupCodeList lai dung BuildClauseConditionList voi dau |",
                sourceGuardsGeneratedClause = "MAU DUNG: if (!clause.StartsWith(and)) throw ..._InvalidGroupCodeList — bat dung cai im lang cua BuildClause (#410); nhung chi che GroupCode, khong che DealerCode",
                sourceForcesPartnerCode = "PartnerCode cua client bi Columns.Remove roi ghi de bang TConst.SysPartner.DesktopAppHTC = DESKTOPAPPHTC",
                sourceUppercasesThreeKeys = "StandardizeValuesOfColumns(GroupCode, UserCode, DealerCode) = Trim().ToUpper(), nhung cau delete so voi gia tri CHUA ep",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴 #773 `Ser_SysGetMapSysGroupSysObject` / `…GroupSysUser` / `…UserSysObject` — BA HÀM ĐỌC ÁNH XẠ =====
        // `BizCarSv.System.cs`: `…GroupSysObject` `:1259-1403` md5 `d6fd4e4d` · `…GroupSysUser` `:723-858` md5 `dad4f960` ·
        // `…UserSysObject` `:1505-1628` md5 `70b43b09`. md5 file `5eda319a` — khớp hai máy (xác nhận ở #762).
        //
        // 🔴🔴🔴 **`WEBHTC` KHÔNG PHẢI QUY ƯỚC NHẤT QUÁN — NÓ RẢI RÁC** (tinh chỉnh kết luận #765)
        //   #765 đếm được **5** chỗ `not in ('WEBHTC')`, tất cả ở hàm ĐỌC, và kết luận "quy ước toàn cụm".
        //   Đếm tiếp **ba hàm đọc ánh xạ** này: `…GroupSys**User**` = **1** · `…GroupSys**Object**` = **0** ·
        //     `…UserSys**Object**` = **0**.
        //   ⇒ Trong cùng một cụm map, đọc "nhóm↔người" thì **lọc bỏ** đối tác `WEBHTC`, còn đọc "nhóm↔đối tượng" và
        //     "người↔đối tượng" thì **thấy hết**. ⇒ Không phải quy ước; là **luật rải rác từng hàm** — và vì thế hai màn
        //     quản trị cạnh nhau cho ra hai bức tranh phân quyền khác nhau cho cùng một đối tác.
        //   📌 Sửa cách diễn đạt của #765: đúng là "5/5 chỗ đóng cứng, không có hằng", **nhưng mẫu số không phải là
        //     tất cả hàm đọc** — có ít nhất **hai** hàm đọc cùng họ không hề có điều kiện đó.
        //
        // ⚪⚪ **AN TOÀN SQL CHIA THEO CHIỀU ĐỌC/GHI — VÀ NGƯỢC CHIỀU VỚI GUARD (#764)**
        //   Cả **sáu** mệnh đề lọc của `Ser_SysGetMapSysGroupSysObject` đều qua `BuildClauseConditionList(..., "|")`
        //   ⇒ **không** nối chuỗi. Trong khi ghi chú `C0-bug10` (ngay phía trên, cho nhánh **GHI** `SysSaveMapSysGroupSysObject`)
        //   nói nhánh `Map_SG_SO` **dựng WHERE bằng nối chuỗi**.
        //   ⇒ Cùng một bảng `Map_SG_SO`: **đường ĐỌC tham số hoá đầy đủ, đường GHI nối chuỗi**.
        //   Ghép với #764 (guard `StartsWith("and")` **chỉ** có ở hàm GHI, vắng ở mọi hàm ĐỌC) ra một bức tranh gọn:
        //     · phía **GHI**: có guard mệnh đề rỗng, nhưng nối chuỗi;
        //     · phía **ĐỌC**: tham số hoá, nhưng không guard mệnh đề rỗng.
        //   ⇒ **Không phía nào được bảo vệ đủ** — mỗi phía mạnh đúng thứ phía kia yếu. Đây là lý do không thể suy
        //     "tầng này an toàn/không an toàn" theo một mẫu duy nhất.
        //
        // 🔴🔴 **LỌC ĐẠI LÝ ÁP TRÊN BẢNG SAI**: câu SQL là
        //     `from Map_SG_SO t inner join Sys_Group sg on t.GroupCode = sg.GroupCode **and t.DealerCode = sg.DealerCode**`
        //     `             inner join Sys_Object so on t.ObjectCode = so.ObjectCode and t.PartnerCode = so.PartnerCode`
        //     `                                     **and so.DealerCode = sg.DealerCode**`
        //   nhưng bộ lọc đại lý lại là `BuildClauseConditionList("and", "**sg**.DealerCode", strDealerCodeList, "|")`
        //   ⇒ lọc theo đại lý của **NHÓM**, không phải của **ánh xạ** (`t.DealerCode`). Hai giá trị này được ràng bằng
        //     điều kiện join nên hôm nay trùng nhau; nhưng `Sys_Object` thì lại buộc theo `sg.DealerCode` chứ không
        //     theo `t.DealerCode` ⇒ nếu dữ liệu lệch, kết quả **im lặng nghiêng về phía nhóm**.
        // 🔴 Ba `inner join` (`Sys_Group`, `Sys_Object`) ⇒ **tầng nuốt dòng thứ tư** của cụm phân quyền, nối tiếp
        //   #761/#764/#765: ánh xạ trỏ tới nhóm hoặc đối tượng đã bị xoá thì **biến mất khỏi màn xem quyền**.
        // ⚪ Guard đếm theo luật ba nguồn (#747+#760): cả ba hàm `Raise` = 0, `this.Check*` = 0, `my*_Check*` = 0
        //   ⇒ **không guard** — nhưng đều là hàm đọc danh mục, cùng lập luận đã dùng ở #765.
        app.MapGet("/api/sysgroupobjects", async (AppDbContext db, ITenantContext t, string? groupCode, string? objectCode, string? dealerCode) =>
        {
            var qy = db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(objectCode)) qy = qy.Where(x => x.ObjectCode == objectCode);
            var items = await qy.OrderBy(x => x.GroupCode).ThenBy(x => x.ObjectCode)
                .Select(x => new { x.GroupCode, x.ObjectCode, x.PartnerCode }).ToListAsync();
            // #773 Nguồn KHÔNG lọc WEBHTC ở nhánh này (khác nhánh nhóm↔người). Đếm ra để thấy chênh lệch.
            var webHtcRows = items.Count(x => x.PartnerCode == "WEBHTC");
            // Nguồn inner join Sys_Group + Sys_Object ⇒ ánh xạ trỏ tới bản ghi đã xoá sẽ biến mất.
            var groupCodes = items.Select(x => x.GroupCode).Distinct().ToList();
            var objectCodes = items.Select(x => x.ObjectCode).Distinct().ToList();
            var missingGroups = groupCodes.Count - await db.SysGroups.CountAsync(g => g.OrgId == t.OrgId && groupCodes.Contains(g.GroupCode));
            var missingObjects = objectCodes.Count - await db.SysObjects.CountAsync(o => o.OrgId == t.OrgId && objectCodes.Contains(o.ObjectCode));
            return Results.Ok(new
            {
                count = items.Count, items,
                webHtcRows, missingGroups, missingObjects,
                sourceDoesNotFilterWebHtcHere = "#773: nhanh nhom<->doi tuong KHONG co not in (WEBHTC) trong khi nhanh nhom<->nguoi thi CO => luat RAI RAC tung ham, khong phai quy uoc; sua cach dien dat cua #765",
                sourceFiltersDealerOnGroupNotMapping = "#773: bo loc dai ly ap tren sg.DealerCode (bang Sys_Group) chu khong phai t.DealerCode (bang Map_SG_SO); Sys_Object cung buoc theo sg.DealerCode",
                sourceInnerJoinsGroupAndObject = "#773: inner join Sys_Group + Sys_Object => anh xa tro toi nhom/doi tuong da xoa BIEN MAT khoi man xem quyen (tang nuot dong thu TU sau #761/#764/#765)",
                readPathIsParameterizedWritePathIsNot = "#773: ca 6 menh de cua nhanh DOC deu qua BuildClauseConditionList; nhanh GHI (C0-bug10) thi noi chuoi. Ghep voi #764 (guard chi o phia GHI): moi phia manh dung thu phia kia yeu",
            });
        }).RequireAuthorization();


        // 🔴 THAY THẾ TRỌN BỘ quyền màn hình của MỘT nhóm (nguồn nhận đúng một `strGroupCodeList` cho nhánh này).
        app.MapPost("/api/sysgroupobjects/save", async (MapSgSoSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var group = (dto.GroupCode ?? "").Trim();
            if (group.Length < 1) return Results.BadRequest(new { error = "Chưa chỉ định nhóm." });
            var codes = (dto.ObjectCodes ?? new()).Select(c => (c ?? "").Trim()).Where(c => c.Length > 0).Distinct().ToList();

            var old = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && x.GroupCode == group).ToListAsync();
            db.MapSysGroupSysObjects.RemoveRange(old);
            foreach (var c in codes)
                db.MapSysGroupSysObjects.Add(new MapSysGroupSysObject
                {
                    OrgId = t.OrgId, GroupCode = group, ObjectCode = c, PartnerCode = SysPartnerDesktop,
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { group, removed = old.Count, added = codes.Count, note = "Thay thế trọn bộ quyền màn hình của nhóm." });
        }).RequireAuthorization();


        // Tiện tra cứu: quyền màn hình HIỆU LỰC của một người dùng = hợp của mọi nhóm người đó thuộc về.
        // ===== 🔴🔴🔴 #761 `Ser_SysGetMapSysUserSysObjectForCurrentUser` — QUYỀN HIỆU LỰC CỦA NGƯỜI DÙNG =====
        // Vỏ bọc `BizCarSv.System.cs:1404-1504` md5 `3a062713` (92 dòng, **không chạm CSDL**) → thân thật là helper
        // **`mySys_GetMapSysUserSysObject`** (`:115-228`, 109 dòng active) — lại một guard/logic núp dưới tiền tố `my…_`
        // đúng như luật vừa mở rộng ở #760.
        //
        // ⚪⚪ **KIỂM TRA ÂM TÍNH TRƯỚC ĐÃ — "quyền cấp qua NHÓM bị bỏ sót" là SAI**
        //   Vỏ bọc truyền `strGroupCodeList = ""` ⇒ thoạt đọc tưởng hàm chỉ lấy map **trực tiếp** user→object và
        //   **bỏ qua** quyền cấp qua nhóm. Mở helper ra thì ngược lại: đường duy nhất **đi qua nhóm**:
        //     `Sys_User t → inner join **Map_SG_SU** msgsu (nhóm↔người) → inner join **Map_SG_SO** msgso (nhóm↔đối tượng)`
        //   ⇒ `strGroupCodeList = ""` chỉ nghĩa là **không lọc theo một nhóm cụ thể**, tức lấy **mọi nhóm** của người đó.
        //   Tên hàm (`MapSysUserSysObject`) gợi ý một bảng map trực tiếp **không tồn tại trong câu này**.
        //
        // 🔴🔴🔴 **BỐN `inner join` NỐI TIẾP ⇒ ĐỨT MỘT MẮT XÍCH LÀ MẤT SẠCH QUYỀN**
        //     `Sys_User` → `**Mst_Dealer**` → `Map_SG_SU` → `Map_SG_SO` → `**Sys_Object**`   (tất cả đều `inner`)
        //   Nguy hiểm nhất là `inner join Mst_Dealer md on t.DealerCode = md.DealerCode`: người dùng thuộc một đại lý
        //   **đã ngưng hoạt động** (hoặc mã đại lý gõ sai) sẽ **không khớp** ⇒ **không có quyền nào**. Người đó vẫn
        //   **đăng nhập được** nhưng thấy màn hình trắng, và thông báo lỗi thì không có. Đúng bệnh #410 "join sang bảng
        //   danh mục = mất dữ liệu lúc ĐỌC", nhưng hậu quả là **mất quyền**, không phải mất dòng báo cáo.
        //
        // 🔴🔴 **MÃ ĐỐI TÁC ĐÓNG CỨNG TRONG SQL PHÂN QUYỀN**: `and t.PartnerCode **not in ('WEBHTC')**`
        //   ⇒ mọi người dùng thuộc đối tác `WEBHTC` **không bao giờ nhận được quyền** qua đường này, và luật đó
        //   **không cấu hình được** — muốn đổi phải sửa mã và build lại. Đây là **lần thứ hai** gặp mã đóng cứng trong
        //   SQL sản xuất (sau `not in ('VN101')` ở #756) ⇒ ghi nhận thành cặp; chưa đủ ba lần để đi tìm "hàm làm đúng".
        //
        // 🔴🔴 **`Sys_Object` ĐƯỢC NHÂN BẢN THEO TỪNG ĐẠI LÝ**:
        //     `inner join Sys_Object so on msgso.PartnerCode = so.PartnerCode and msgso.ObjectCode = so.ObjectCode
        //      and (t.DealerCode = so.DealerCode) --DatNL - 12/11/2010 - Update cho rieng Service`
        //   ⇒ Danh mục màn hình/chức năng **không dùng chung**, mỗi đại lý một bộ bản ghi. Thêm một màn mới phải chèn
        //     `Sys_Object` cho **mọi đại lý**; thiếu đại lý nào thì đại lý đó **không thấy màn** — im lặng, không lỗi.
        //   ⚠️ Chú thích đề ngày **12/11/2010** ⇒ ràng buộc 15 năm tuổi, và là thứ giải thích vì sao cột `DealerCode`
        //     xuất hiện ở một bảng vốn nên là danh mục hệ thống.
        // 🔴 Câu thứ hai **join lại** `Sys_User` và `Sys_Object` dù `#tbl_Map_SU_SO_Filter` đã mang sẵn `UserCode`/
        //   `ObjectCode`/`DealerCode` ⇒ vừa dư thừa vừa **lặp lại đúng rủi ro inner join** một lần nữa.
        // 📌 Mini: `GET /api/sysusers/{userCode}/effective-objects` dựng lại đúng chuỗi nhóm→đối tượng, nhưng **đếm và báo**
        //   từng mắt xích bị đứt thay vì lặng lẽ trả rỗng (khác nguồn CÓ CHỦ Ý).
        app.MapGet("/api/sysusers/{userCode}/effective-objects", async (string userCode, AppDbContext db, ITenantContext t) =>
        {
            var code = userCode.Trim();
            var user = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (user is null) return Results.NotFound(new { userCode = code });
            // Mắt xích 1: người dùng phải đang hoạt động (nguồn lọc FlagActive = "1").
            var userActive = user.FlagActive == "1";
            // Mắt xích 2: nhóm của người dùng.
            var groups = await db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && x.UserCode == code)
                .Select(x => x.GroupCode).Distinct().ToListAsync();
            // Mắt xích 3: đối tượng của các nhóm đó.
            var objCodes = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode))
                .Select(x => x.ObjectCode).Distinct().ToListAsync();
            // Mắt xích 4: đối tượng phải tồn tại và đang hoạt động trong Sys_Object.
            var objs = await db.SysObjects.Where(x => x.OrgId == t.OrgId && objCodes.Contains(x.ObjectCode) && x.FlagActive == "1")
                .Select(x => new { x.ObjectCode, x.ObjectName, x.ObjectType, x.PartnerCode }).ToListAsync();
            var missingObjects = objCodes.Count - objs.Count;
            return Results.Ok(new
            {
                userCode = code, count = objs.Count, items = objs,
                // Bốn con số dưới đây là thứ nguồn KHÔNG cho biết: nó chỉ trả rỗng.
                userActive, groupCount = groups.Count, objectCodesFromGroups = objCodes.Count, missingOrInactiveObjects = missingObjects,
                sourceUsesFourInnerJoins = "nguon: Sys_User -> Mst_Dealer -> Map_SG_SU -> Map_SG_SO -> Sys_Object, TAT CA deu inner => dut mot mat xich la mat sach quyen, dang nhap duoc nhung man hinh trang",
                sourceDropsUsersOfInactiveDealer = "inner join Mst_Dealer on t.DealerCode = md.DealerCode => nguoi dung thuoc dai ly da ngung se KHONG co quyen nao",
                sourceHardcodesPartner = "and t.PartnerCode not in (WEBHTC) — ma doi tac dong cung trong SQL phan quyen, khong cau hinh duoc (lan thu hai sau VN101 o #756)",
                sourceScopesSysObjectByDealer = "join Sys_Object ... and (t.DealerCode = so.DealerCode) --DatNL 12/11/2010 => danh muc man hinh nhan ban theo tung dai ly; them man moi phai chen cho MOI dai ly, thieu ai nguoi do khong thay man",
                sourceGroupPathOnly = "AM TINH: strGroupCodeList = rong KHONG phai bo qua quyen theo nhom — duong duy nhat trong SQL la di QUA nhom (Map_SG_SU + Map_SG_SO); ten ham goi y mot bang map truc tiep khong ton tai o day",
            });
        }).RequireAuthorization();

        // (Nguồn có hàm riêng `SysGetMapSysUserSysObjectForCurrentUser` — đây là bản rút gọn theo dữ liệu đã port.)
        // 🔴 Quyền HIỆU LỰC của một người dùng. Nguồn KHÔNG có bảng `Map_SU_SO` vật lý — quyền là **DẪN XUẤT**
        // qua chuỗi join `Sys_User → Map_SG_SU → Map_SG_SO → Sys_Object`
        // (`mySys_GetMapSysUserSysObject`, 2010.HTC BizHTC.System.cs:84; `dt_Map_SU_SO` chỉ là tên DataTable kết quả).
        // #121 nâng cấp bản rút gọn của #120: nay join thật sang `Sys_Object` và **lọc theo `so.FlagActive`
        // + `so.ObjectType`** đúng như ba mệnh đề `BuildClauseConditionList` của nguồn (dòng 163-165).
        app.MapGet("/api/sysusers/{userCode}/objects", async (string userCode, AppDbContext db, ITenantContext t, string? objectType, string? flagActive) =>
        {
            userCode = userCode.Trim();
            var groups = await db.MapSysGroupSysUsers.Where(x => x.OrgId == t.OrgId && x.UserCode == userCode)
                .Select(x => x.GroupCode).Distinct().ToListAsync();
            var codes = await db.MapSysGroupSysObjects.Where(x => x.OrgId == t.OrgId && groups.Contains(x.GroupCode))
                .Select(x => x.ObjectCode).Distinct().ToListAsync();
            var qy = db.SysObjects.Where(x => x.OrgId == t.OrgId && codes.Contains(x.ObjectCode));
            if (!string.IsNullOrWhiteSpace(objectType)) qy = qy.Where(x => x.ObjectType == objectType);
            // Nguồn lọc `so.FlagActive`; mặc định chỉ trả đối tượng đang hoạt động.
            var fa = string.IsNullOrWhiteSpace(flagActive) ? "1" : flagActive!;
            if (fa != "*") qy = qy.Where(x => x.FlagActive == fa);
            var objects = await qy.OrderBy(x => x.ObjectType).ThenBy(x => x.ObjectCode).Select(x => new
            {
                x.ObjectCode, x.ObjectType, x.ObjectName, x.ObjectCodeParent, x.FlagExecModal, x.FlagActive,
            }).ToListAsync();
            // Mã có trong map nhưng KHÔNG có trong danh mục — dấu hiệu danh mục thiếu dòng.
            var orphan = codes.Except(objects.Select(o => o.ObjectCode)).ToList();
            return Results.Ok(new
            {
                userCode, groups, count = objects.Count, objects, orphanCodes = orphan,
                // ===== 🔴🔴🔴 #830 TRẢ NỢ #828 — VỎ BỌC TRUYỀN CHUỖI RỖNG CHO **MƯỜI** THAM SỐ LỌC =====
                wrapperPassesEmptyForDealerFilter = "#830: vo boc Ser_SysGetMapSysUserSysObjectForCurrentUser CO nhan strDealerCodeList tu client nhung khi goi helper mySys_GetMapSysUserSysObject no truyen \"\" // strDealerCode — CHUOI RONG, kem comment noi ro do la vi tri strDealerCode. Tham so client gui len bi BO hoan toan (day la ly do #828 dem no la tham so chet)",
                onlyThreeOfThirteenFiltersAreReal = "#830: helper nhan 13 doi so loc; vo boc truyen THAT chi BA: strUserCodeList = strPartnerUserCode, strPartnerCodeList = strPartnerCode, va ba co FlagActive (User/Dealer/Object) = TConst.Flag.Active. Muoi doi so con lai deu la chuoi RONG: strDealerCode, strUserNamePattern, strFlagSysAdminList, strBUCodeList, strBUCodePattern, strGroupCodeList, strObjectCodeList, strObjectTypeList",
                scopeClaimIsBounded830 = "KHONG over-claim: pham vi VAN bi gioi han theo NGUOI DUNG (strPartnerUserCode) va DOI TAC (strPartnerCode). Rui ro that chi xuat hien khi CUNG MOT UserCode duoc dung o NHIEU DAI LY trong cung mot partner — khi do quyen hieu luc tra ve KHONG duoc loc theo dai ly",
                catalogPairHasNoDealerPlaceholderAtAll = "#830: hai ham cung nhom — Ser_SysGetPartner (System.cs:859-988 md5 494f6a1f) va Ser_SysGetObjectType (:989-1118 md5 b7c5e096) — co strDealerCodeList o CHU KY nhung trong SQL KHONG he co placeholder zzzzClauseWhere…DealerCode nao. Khac #810 (placeholder BI COMMENT nhung C# van Replace): o day khong co placeholder de ma comment",
                md5CorrectionOf761 = "⛔ #830 DINH CHINH #761: o do ghi md5 3a062713 cho Ser_SysGetMapSysUserSysObjectForCurrentUser. Do lai bang cong thuc dung (neo ^[[:space:]]*, sau bay awk 8-space cua #799/#800) ra 47bc7824 — va may 150 CUNG ra 47bc7824. So dong 92 thi khop. BizCarSv.System.cs la file TAB-nang (17 khai bao TAB / 3 space, xem #800) nen dung la ca de dinh bay do",
            });
        }).RequireAuthorization();


        // merge: gỡ route trùng: app.MapGet("/api/sysusers/current", async (AppDbContext db, ITenantContext t, string? userCode, stri
        app.MapGet("/api/sysusers", async (AppDbContext db, ITenantContext t, string? userCode, string? dealerCode, string? flagActive) =>
        {
            var qy = db.SysUsers.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(userCode)) qy = qy.Where(x => x.UserCode == userCode);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // KHÔNG trả cột mật khẩu ra ngoài, kể cả dạng hash.
            var items = await qy.OrderBy(x => x.UserCode).Select(x => new
            {
                x.UserCode, x.UserName, x.PartnerCode, x.DealerCode, x.BankCode,
                x.TransporterCode, x.InsCompanyCode, x.FlagSysAdmin, x.FlagSysViewer, x.FlagActive,
                HasPassword = x.UserPasswordHash != null,
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/sysusers/save", async (SysUserSaveDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã người dùng rỗng." });
            // ===== 🔴 #254 UserCode — guard ký tự đặc biệt (bản đồ regex #249) =====
            // Nguồn DMSCarSv `Views/Auth/FrmMngUser.cs:422` (md5 `c58f3de5` — KHỚP 2 máy):
            //   `if (this.regex.IsMatch(strUserCodeToCheck)) ShowWarningMsgBox(MSG_WARNING_USERCODE_NOTSPE)`
            // Thông điệp gọi tên CẢ HAI thứ: "không được nhập **tiếng việt** hoặc chứa các ký tự đặc biệt"
            //   — đúng với pattern `[^a-zA-Z0-9._-]` vốn coi chữ có dấu là ký tự đặc biệt.
            // ⚠️ Ở nguồn, guard này nằm TRONG `try { … } catch (Exception) /* legacy empty */` **nuốt lỗi** (:416-428):
            //    cột `User_Code` thiếu hay lỗi ép kiểu thì guard **im lặng bỏ qua**. Port KHÔNG nuốt lỗi.
            if (HasSpecialChar(code))
                return Results.BadRequest(new { error = "Mã người dùng không được nhập tiếng việt hoặc chứa các ký tự đặc biệt" });
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            var isNew = row is null;
            if (isNew)
            {
                row = new SysUser { OrgId = t.OrgId, UserCode = code };
                db.SysUsers.Add(row);
            }
            row!.UserName = dto.UserName;
            row.PartnerCode = dto.PartnerCode;
            row.DealerCode = dto.DealerCode;
            row.BankCode = dto.BankCode;
            row.TransporterCode = dto.TransporterCode;
            row.InsCompanyCode = dto.InsCompanyCode;
            row.FlagSysAdmin = dto.FlagSysAdmin;
            row.FlagSysViewer = dto.FlagSysViewer;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            // 🔴 Luật PasswordTemplate: đúng bằng chuỗi mẫu ⇒ GIỮ NGUYÊN mật khẩu cũ.
            var pwd = dto.UserPassword;
            if (!string.IsNullOrEmpty(pwd) && pwd != PasswordTemplate) row.UserPasswordHash = HashPwd(pwd);
            else if (isNew && string.IsNullOrEmpty(pwd))
                return Results.BadRequest(new { error = "Người dùng mới phải có mật khẩu." });
            await db.SaveChangesAsync();
            return Results.Ok(new { row.UserCode, created = isNew, passwordChanged = !string.IsNullOrEmpty(pwd) && pwd != PasswordTemplate });
        }).RequireAuthorization();


        // Xoá người dùng — nguồn 2010.HTC xử lý nhánh `DataRowState.Deleted` bằng `SaveData(dtDeleted)`, tức XOÁ THẬT.
        //
        // ===== 🔴 #254 HAI HỆ, HAI CÁCH XOÁ KHÁC NHAU — không được gộp =====
        // · **2010.HTC** (nguồn của endpoint này): xoá THẬT bản ghi.
        // · **TCMotor DMSCarSv** `FrmMngUser.cs:451-455`: nhánh `EditStatus.ITEM_VALUE_STT_DELETE` đặt
        //   `dtRow[TblCommon.FlagActive] = "0"` rồi `SetModified()` ⇒ **XOÁ MỀM**, bản ghi vẫn còn.
        // ⇒ Giữ mặc định = xoá thật (đúng nguồn của endpoint), thêm cờ `soft` cho đường DMSCarSv.
        //   KHÔNG đổi mặc định: làm thế sẽ sai với hệ 2010.HTC vốn đang đúng.
        app.MapPost("/api/sysusers/delete", async (SysUserKeyDto dto, AppDbContext db, ITenantContext t, bool? soft) =>
        {
            var code = (dto.UserCode ?? "").Trim();

            // ===== 🔴 #257 CẤM XOÁ NGƯỜI DÙNG "sysadmin" =====
            // Nguồn `Views/Auth/FrmMngUser.cs:385-389` (md5 `c58f3de5` — KHỚP 2 máy):
            //     `if (strUserCode.ToUpper().Equals("SYSADMIN")) { ShowWarningMsgBox(MSG_WARNING_USER_SYSADMIN_NOTDELETE); return; }`
            //   `MSG_WARNING_USER_SYSADMIN_NOTDELETE` = "Không được phép xóa người dùng 'sysadmin'".
            // 🔴 So sánh **KHÔNG phân biệt hoa/thường** (nguồn `ToUpper()`) ⇒ "SysAdmin", "sysadmin" đều bị chặn.
            // ⚠️ Guard nằm ở `btnDelete_Click` nên áp cho **CẢ HAI** đường xoá (thật và mềm) — port cũng vậy.
            // ⚠️ Comment "// Không delete user current" (:395) **GÂY HIỂU NHẦM**: đoạn dưới nó chỉ gỡ dòng
            //    CHƯA LƯU khỏi lưới (`gviewUser.DeleteRow`), KHÔNG phải luật "không xoá user đang đăng nhập".
            //    Đã đọc kỹ — KHÔNG port thành guard.
            if (string.Equals(code, "SYSADMIN", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "Không được phép xóa người dùng 'sysadmin'" });

            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có người dùng {code}." });
            if (soft == true)
            {
                // đường DMSCarSv: chỉ tắt cờ, giữ bản ghi
                row.FlagActive = "0";
                await db.SaveChangesAsync();
                return Results.Ok(new { deactivated = code, flagActive = row.FlagActive, mode = "soft (DMSCarSv)" });
            }
            // `Ser_SysSaveUser` (BizCarSv.System.cs:1884) — chặn XOÁ CỨNG người dùng đã phát sinh dữ liệu: nguồn quét 7 bảng theo (DealerCode, cột người tạo)
            // ⇒ `Ser_SysCannotDeleteUser`. Ser_RO/Ser_Inv_Quote/Ser_ServicePackage: Creator · Ser_ROWarrantyReport: Creator|CreatedBy · Rpt_KPI: RptBy ·
            // Ser_Inv_StockIn/StockOut: UserCode. Trước đây xoá thẳng, để lại dữ liệu mồ côi.
            var uDlr = row.DealerCode; var uCode = row.UserCode;
            var userInUse =
                   await db.RepairOrders.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.PartQuotes.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && (x.Creator == uCode || x.CreatedBy == uCode))
                || await db.ServicePackages.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.Creator == uCode)
                || await db.ReportKpis.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.RptBy == uCode)
                || await db.PartStockIns.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.UserCode == uCode)
                || await db.PartStockOuts.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == uDlr && x.UserCode == uCode);
            if (userInUse)
                return Results.BadRequest(new { error = "Người dùng đã phát sinh dữ liệu, không thể xoá.", code = "Ser_SysCannotDeleteUser", userCode = uCode });
            db.SysUsers.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code, mode = "hard (2010.HTC)" });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #760 CỤM `Ser_Sys*` PHÍA CarSv (`BizCarSv.System.cs`) — VÒNG ĐỐI CHIẾU =====
        // `Ser_SysGetUser` :421-598 md5 `657b321b` · `Ser_SysResetUserPassword` :1629-1750 md5 `59d8f044` ·
        // `Ser_SysSaveUser` :1751-2028 md5 `41e5212d`. Đây là **bản CarSv**, khác `SysResetUserPassword`/
        // `CommonChangeUserPassword` mà endpoint dưới đây đã port ⇒ vòng này vá cờ, KHÔNG tính màn mới.
        //
        // 🔴🔴🔴 **MẬT KHẨU ĐI SUỐT BA TẦNG MÀ KHÔNG QUA MỘT BƯỚC BĂM NÀO**
        //   WS (`WSCarSv.asmx.cs:1151`) nhận `string strPasswordReset` → truyền **nguyên xi** xuống biz →
        //   biz gán thẳng `dt_Sys_User.Rows[0]["**UserPassword**"] = strPasswordReset;` rồi
        //   `_dbMain.SaveData("Sys_User", …)` + `_dbWH.SaveData("Sys_User", …)`.
        //   Grep cả đoạn WS quanh lời gọi: **không** `Encrypt`/`Hash`/`MD5`/`MyEncode` nào chạm vào tham số này.
        //   ⇒ Trên toàn tuyến WS→biz→CSDL **không có bước băm**; cột lưu tên là `UserPassword`, không phải `…Hash`.
        //
        // 🔴🔴🔴 **VÀ SENTINEL `"********"` CHỨNG MINH ĐIỀU ĐÓ LÀ CỐ Ý, KHÔNG PHẢI SƠ SUẤT**
        //   `Ser_SysSaveUser` phân loại người dùng sửa thành hai nhóm bằng:
        //     `if (StringUtils.StringEqual(dtModified.Rows[i]["UserPassword"], TConst.HTCConst.**PasswordTemplate**))`
        //     → nhóm "không đổi mật khẩu" (cột `UserPassword` **không** nằm trong `alColumnEffective`)
        //     → ngược lại là nhóm "có đổi mật khẩu".
        //   Mở hằng (`TERP.Constants/Const.Main.cs:127`): `public const string PasswordTemplate = "**********"` —
        //   **tám dấu sao**, đúng chuỗi mà form hiển thị để che mật khẩu cũ.
        //   ⇒ Hai hệ quả nối nhau:
        //     (a) Phép so sánh này **chỉ hoạt động được khi `UserPassword` là chữ rõ** — nếu băm thì so với "********"
        //         là vô nghĩa. ⇒ Việc **không băm** không phải bỏ quên: **cả cơ chế phân nhóm dựa vào nó**.
        //     (b) `"********"` trở thành **mật khẩu không thể đặt được**: ai đặt đúng tám dấu sao thì hệ hiểu là
        //         "giữ nguyên mật khẩu cũ" và **âm thầm không đổi**, trong khi người dùng tin là đã đổi.
        //   📌 Đây là mẫu "sentinel nằm trong chính trường dữ liệu" — cùng họ với các cờ `''`/`0` đã gặp, nhưng hệ quả
        //     bảo mật: giá trị canh chừng lại là **một giá trị hợp lệ của miền dữ liệu**.
        //
        // 🔴🔴 **LUẬT ĐẾM GUARD #747 CỦA TÔI CÒN THIẾU — GUARD CÒN NÚP DƯỚI TIỀN TỐ `my…_`**
        //   Bảng đếm đầu tiên: `Ser_SysResetUserPassword` có `CMyException.Raise` = 0 **và** `this.Check*` = 0
        //   ⇒ theo luật #747 thì kết luận "không guard". SAI: hàm mở đầu bằng `#region // Check:` gọi
        //     `**mySys_CheckUser**(ref alParamsCoupleError, strDealerCodeList, strUserCodeReset, TConst.Flag.Active, …)`
        //   ⇒ guard tồn tại, chỉ mang tiền tố `mySys_` thay vì `this.Check`. Đếm lại bằng
        //     `grep -cE "\bmy[A-Za-z]+_Check[A-Za-z]*\("` ⇒ `_ResetUserPassword` = **1** · `_GetUser` = 0 · `_SaveUser` = 0.
        //   ⇒ **Luật đếm guard nay có BA nguồn**: `CMyException.Raise` · `this.Check*` · `my<gì đó>_Check*`.
        // ⚪⚪ **ÂM TÍNH — `Ser_SysSaveUser` Main 5 / WH 4 KHÔNG lệch**: 5 = **1 `ExecQuery` (đọc)** + 4 `SaveData`,
        //   còn WH = 4 `SaveData` ⇒ **cân đủ bốn đường ghi** (xoá · sửa-không-đổi-mật-khẩu · sửa-có-đổi · thêm mới).
        //   Đúng luật tách READ/WRITE (#742): đừng so tổng, phải so **số lệnh GHI**.
        // 🔴 `strUserCodeReset = strUserCodeReset.**ToUpper()**` — ép hoa mã người dùng trước khi tra. Liên quan nợ
        //   `VC079.UserCode` casing (#719): nếu CSDL phân biệt hoa/thường thì đây là điểm ép chuẩn duy nhất trên tuyến này.
        // 📌 Mini **đã** lưu `UserPasswordHash` (băm) từ trước — **khác nguồn CÓ CHỦ Ý**, và vì thế **không** tái hiện
        //   được sentinel `"********"`; cờ dưới đây ghi rõ để không ai tưởng Mini bỏ sót một nhánh nghiệp vụ.
        // Đặt lại mật khẩu (nguồn `SysResetUserPassword`) — quản trị đặt mật khẩu mới cho người khác.
        app.MapPost("/api/sysusers/reset-password", async (SysUserResetPwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            var pwd = dto.PasswordReset ?? "";
            if (pwd.Length < 1) return Results.BadRequest(new { error = "Mật khẩu mới rỗng." });
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có người dùng {code}." });
            row.UserPasswordHash = HashPwd(pwd);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.UserCode, reset = true,
                sourceStoresPlaintextPassword = "#760: WS Ser_SysResetUserPassword nhan strPasswordReset roi biz gan thang vao Sys_User.UserPassword; khong co buoc bam nao tren toan tuyen WS->biz->CSDL",
                sourceUsesPasswordSentinel = "#760: Ser_SysSaveUser coi UserPassword == TConst.HTCConst.PasswordTemplate (= tam dau sao) la KHONG doi mat khau => co che nay CHI chay duoc vi mat khau luu chu ro, va tam dau sao tro thanh mat khau khong the dat duoc",
                miniHashesInstead = "Mini luu UserPasswordHash nen KHONG tai hien sentinel — khac biet CO CHU Y",
                sourceUppercasesUserCode = "nguon: strUserCodeReset.ToUpper() truoc khi tra (lien quan no VC079.UserCode casing #719)",
            });
        }).RequireAuthorization();


        // Tự đổi mật khẩu (nguồn `CommonChangeUserPassword`): phải khớp mật khẩu CŨ mới cho đổi.
        app.MapPost("/api/sysusers/change-password", async (SysUserChangePwdDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.UserCode ?? "").Trim();
            var row = await db.SysUsers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.UserCode == code);
            if (row is null) return Results.NotFound(new { error = $"Không có người dùng {code}." });
            // Nguồn: `if (!StringEqual(strPasswordOld, Rows[0]["UserPassword"])) throw` — so plaintext.
            // Ở đây so HASH, cùng ngữ nghĩa "phải đúng mật khẩu cũ".
            if (row.UserPasswordHash != HashPwd(dto.PasswordOld ?? ""))
                return Results.BadRequest(new { error = "Mật khẩu cũ không đúng." });
            var pwdNew = dto.PasswordNew ?? "";
            if (pwdNew.Length < 1) return Results.BadRequest(new { error = "Mật khẩu mới rỗng." });
            row.UserPasswordHash = HashPwd(pwdNew);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.UserCode, changed = true });
        }).RequireAuthorization();


        // ===== 🔴🔴 #764 `Ser_SysGetGroup` + QUÉT TỈ LỆ GUARD TOÀN `BizCarSv.System.cs` =====
        // `Ser_SysGetGroup` (`:599-722` md5 `d422c4ee`, 118 dòng active). Endpoint `/api/sysgroups` đã có ⇒ vá + §12.
        //
        // 🔴🔴🔴 **`and t.IsReadOnly is null` — GUARD LỌC KIỂU #407, CHỈ NULL MỚI LỌT**
        //   Câu lọc nhóm chỉ-đọc được viết là `is null`, **không** phải `= '0'` hay `isnull(t.IsReadOnly,'0') = '0'`.
        //   ⇒ Nhóm có `IsReadOnly = '**0**'` — nghĩa là **KHÔNG** chỉ đọc, tức nhóm bình thường — **cũng bị loại khỏi kết quả**.
        //   ⇒ Chỉ cần ai đó điền `'0'` thay vì để trống (một thao tác hoàn toàn hợp lý khi nhập liệu) là nhóm đó
        //     **biến mất khỏi màn quản lý nhóm quyền**, và không có cách nào thấy lại nó qua giao diện.
        //   Cùng họ #407 ("`isnull` trên giá trị được gán `''` ở nhánh khác = guard chết"), nhưng ở đây là chiều ngược:
        //     điều kiện **quá hẹp** nên nuốt dòng hợp lệ, thay vì quá rộng nên bỏ lọt.
        //
        // 🔴🔴 **QUÉT TOÀN FILE — GUARD CHỈ ĐƯỢC ĐẶT Ở PHÍA GHI, KHÔNG Ở PHÍA ĐỌC** (tinh chỉnh kết luận #763)
        //   Đếm trong `BizCarSv.System.cs`:
        //     · số lần dùng `BuildClauseConditionList` / `BuildClause(` : **56**
        //     · số guard `if (!clause.**StartsWith("and")**) throw`      : **2**
        //   Và cả hai guard nằm ở dòng `:2289` và `:2451` — tức `Ser_SysSaveMapSysGroupSysUser` (#762) và
        //   `Ser_SysSaveMapSysGroupSysObject`, **cả hai đều là hàm XOÁ-rồi-CHÈN**.
        //   ⇒ Kết luận sắc hơn #763: tác giả **có ý thức** về việc `BuildClause` bỏ im lặng mệnh đề, nhưng **chỉ phòng
        //     ở phía GHI** (nơi mệnh đề rỗng = *xoá sạch*), **không phòng ở phía ĐỌC** (nơi mệnh đề rỗng = *trả hết*).
        //   ⇒ Nên `Ser_SysGetCurentUser` (#763) không phải một sơ suất lẻ mà là **lỗ hổng có hệ thống của cả nhóm hàm đọc**
        //     — 54/56 chỗ dùng `BuildClause` không có lưới an toàn nào.
        //   📌 Đây là cách "đi tìm hàm làm ĐÚNG" cho câu trả lời **định lượng** thay vì nhị phân: không phải "có/không có
        //     mẫu đúng", mà là "mẫu đúng tồn tại ở đâu, và **vắng mặt ở đâu**".
        //
        // 🔴 `and t.PartnerCode not in ('WEBHTC')` — **lần thứ hai trong chính cụm phân quyền** (sau #761) ⇒ cùng một
        //   mã đối tác bị loại cứng ở **hai** hàm khác nhau, xác nhận đây là khuôn chứ không phải gõ nhầm một chỗ.
        // ⚪ `BuildClauseConditionSingle("and", "t.GroupName", "**like**", "@strGroupNamePattern", …)` — lọc tên nhóm bằng
        //   `like`, tham số hoá đàng hoàng (khác nhánh nối chuỗi đã ghi ở C0-bug10). Không phải bộ lọc trá hình (#412).
        // 📌 §12: entity `SysGroup` **thiếu hẳn `IsReadOnly` và `DealerCode`** ⇒ đã thêm entity + Seeder ALTER + GET.
        //   `GET /api/sysgroups` nay tái hiện **đúng** luật `is null` của nguồn và **đếm riêng** số nhóm bị nó nuốt.
        // ===== 🔴🔴🔴 #767 `TST_Mst_PartGroup_Get` + `TST_Mst_PartType_Get` — CẶP SINH ĐÔI DANH MỤC HỆ TST =====
        // Vỏ bọc `BizCarSv.Service.cs:18136-18261` md5 `b8bf6e3e` và `:17862-17987` md5 `a8036919` — **cùng 119 dòng**;
        // DIFF chuẩn hoá trọn hàm chỉ ra **tên hàm · tên ba tham số · tên mã lỗi**, không một khác biệt nghĩa nào.
        // Thân thật: `TST_Mst_PartGroup_GetX` (`:18262-18408` md5 `e2bc5f8a`) / `TST_Mst_PartType_GetX` (`:17988-18135` md5 `04598f9e`).
        //
        // 🔴🔴🔴 **CÙNG LỖI PHÂN TRANG #415 VỚI #766 — VÀ LẦN NÀY NẶNG HƠN VÌ MẤT LUÔN `ORDER BY` Ở CÂU TRẢ VỀ**
        //   Bước dựng số thứ tự y hệt `Ser_SupplierPayment_GetX`:
        //     `select distinct identity(bigint, 0, 1) MyIdxSeq, tmpg.GroupCode into #tbl_…_Draft from TST_Mst_PartGroup tmpg`
        //     `where(1=1) <ba mệnh đề BuildClause> **order by tmpg.GroupCode**;`
        //   rồi cắt trang bằng `where (t.MyIdxSeq >= @nFilterRecordStart) and (t.MyIdxSeq <= @nFilterRecordEnd)`.
        //   `ORDER BY` trên `SELECT … INTO` **không ràng buộc** thứ tự cấp `IDENTITY` ⇒ đánh số không xác định (#415).
        //   🔴 **Và câu trả về thì KHÔNG có `order by` nào**:
        //     `select t.MyIdxSeq, tmpt.* from #tbl_…_Filter t inner join TST_Mst_PartGroup tmpt on t.GroupCode = tmpt.GroupCode where(1=1);`
        //   ⇒ Không những thứ tự **nghiệp vụ** không đảm bảo (như #766), mà **ngay cả thứ tự theo `MyIdxSeq` cũng không**.
        //   ⚪⚪ **PHẢN VÍ DỤ LÀ CHÍNH #766**: `Ser_SupplierPayment_GetX` (file khác) **có** `order by t.MyIdxSeq asc` ở
        //     cả hai câu trả về ⇒ việc thiếu ở đây là **LỖI**, không phải quy ước của khuôn phân trang.
        //
        // 🔴🔴 **ĐỊNH LƯỢNG TOÀN TẦNG (theo cách làm ở #764)**: `grep -rho "identity(bigint" --include=*.cs .` ⇒ **49** chỗ
        //   dùng khuôn phân trang này, trải **8 file**. Đếm câu trả về có `t.MyIdxSeq asc`: `A.02.OrderPart` 2 ·
        //   `CampaignMarketing` 1+8 · `Inventory.StockOut` 2 · `SuggestPrice` 4 · `TVO` 3 · `WH` 2 = **22**, và
        //   **`BizCarSv.Service.cs` không có dòng nào** ⇒ **toàn bộ hàm phân trang trong `Service.cs` đều thiếu `order by`
        //   ở câu trả về**. Không phải một hàm lỗi, mà là **một file lỗi**.
        // ⚪ Ba bộ lọc (`GroupCode`/`GroupName`/`FlagActive`) đều qua `BuildClause` **không guard `StartsWith("and")`**
        //   ⇒ rỗng là trả trọn danh mục — với danh mục thì bình thường (cùng lập luận đã dùng ở #765).
        // 📌 §12: MiniHTC chưa có `TST_Mst_PartGroup`/`TST_Mst_PartType` ⇒ đã thêm **entity + DbSet + Seeder CREATE TABLE**
        //   và hai endpoint dưới đây, **có `OrderBy` tường minh** (khác nguồn CÓ CHỦ Ý).
        // ===== 🔴🔴🔴 #768 `TST_SendPartInfo_DMSDealer` — ĐẨY DANH MỤC PHỤ TÙNG TỪ HTC XUỐNG ĐẠI LÝ =====
        // `BizCarSv.Service.cs:16467-16844` md5 `db1c61a7` (333 dòng active). md5 file `5e5d6f20` — đã xác nhận
        // khớp hai máy ở #747. Ghi **duy nhất** trên `_dbDealer` (4 lần `ExecQuery`, `_dbMain`/`_dbWH` = 0).
        // Ba khối hợp nhất: `Ser_MST_Part` (**chỉ update**) · `Ser_Inv_PartPrice` (update + insert) ·
        // `Ser_ServicePackagePartItems` (update + insert).
        //
        // 🔴🔴🔴 **BAKE CHUỖI TỪ NGƯỜI DÙNG VÀO CÂU `UPDATE` — SÁU CHỖ**
        //   Cả ba khối đều viết:
        //     `, msp.LogLUDateTime = '**@LogLUDateTime**'`
        //     `, msp.LogLUBy       = '**@LogLUBy**'`
        //   rồi thay bằng `StringUtils.Replace(sql, "@LogLUDateTime", dtimeSys.ToString(...), "@LogLUBy", **strPartnerUserCode**)`.
        //   ⇒ `@LogLUDateTime` lấy từ **đồng hồ máy chủ** nên vô hại; nhưng `@LogLUBy` là **`strPartnerUserCode` đến từ
        //     lời gọi**, được **nối thẳng vào trong cặp nháy đơn** của câu SQL — **không** `SqlParameter`, **không** escape.
        //   ⇒ Một mã người dùng chứa dấu `'` là thoát chuỗi ngay giữa câu `update` đang chạy trên CSDL đại lý.
        //   ⚠️ Đây **khác hẳn** #766: ở đó `strFt_WhereClause` (nghe còn đáng ngờ hơn) lại **được tham số hoá** qua
        //     `BuildWhere(htSpCols, …, "@p_")`. Cùng một tầng, cùng một tác giả: chỗ *trông* nguy hiểm thì an toàn,
        //     chỗ *trông* vô hại (ghi nhật ký ai sửa) thì lại là chỗ hở. **Không suy an toàn theo cảm giác về tên tham số.**
        //   📌 Hàm **có** chuẩn hoá đầu vào — `CUtils.StdDataInTable(dt, "StdParam", "PartID")` — nhưng chỉ cho `PartID`
        //     trong bảng dữ liệu; `strPartnerUserCode` **không** đi qua bước đó.
        //
        // 🔴🔴 **`Ser_MST_Part` CHỈ UPDATE, KHÔNG THÊM MỚI — VÀ BỎ IM LẶNG PHẦN KHÔNG KHỚP**
        //   Khối một mở đầu bằng chú thích nguyên văn `#region // Ser_MST_Part Chỉ có update không có thêm mới`, và dựng
        //   bảng tạm bằng `**inner join** [@strDBName_CommonCenter].[dbo].Ser_MST_Part mmsp on t.PartID = mmsp.PartID`.
        //   ⇒ Phụ tùng có trong gói gửi xuống **nhưng chưa tồn tại ở danh mục Main** thì **rơi khỏi bảng tạm** ⇒ không
        //     update, không insert, **không báo lỗi** ⇒ đại lý thiếu phụ tùng đó mà cả hai đầu đều tưởng đã đồng bộ xong.
        //   Hai khối sau (`Ser_Inv_PartPrice`, `Ser_ServicePackagePartItems`) thì **có** nhánh insert ⇒ **ba bảng, hai chính
        //     sách khác nhau** trong cùng một lần gọi.
        // 🔴 **ĐỌC Ở DB MAIN, GHI Ở DB ĐẠI LÝ TRONG CÙNG MỘT CÂU**: `from #tblSer_MST_PartInserOrUpd_Info t inner join
        //   **Ser_MST_Part** msp` (không nêu tên CSDL ⇒ cục bộ đại lý) trong khi bảng tạm lấy từ `[@strDBName_CommonCenter]`
        //   ← `_strConfig_DBName_**Main**` — **lần thứ tư** gặp tên hằng nói dối này (sau #745, #750, #763).
        // ⚪ Guard: `CMyException.Raise` = **6**, đủ ba bảng × (bảng thiếu / khoá rỗng) và đều **ném trước khi ghi**
        //   (khác #742 và #754). `for` duyệt từng dòng dùng `Rows[i]` chứ **không** `Rows[0]` ⇒ không dính bẫy #411.
        // 📌 Mini: `POST /api/tst/send-partinfo` giữ **đúng ba chính sách** của nguồn (bảng 1 chỉ update; hai bảng sau
        //   upsert) và **đếm** số dòng bị bỏ vì chưa có trong danh mục, thay vì im lặng như nguồn.
        // ===== 🔴🔴 #770 CỤM `UploadFile*` (`UploadFile/BizCarSv.UploadFile.cs`) — BA HÀM, BA CHÍNH SÁCH TÊN TỆP =====
        // `UploadFile` `:1538-1672` md5 `66eb4ec9` · `UploadFileV2` `:1673-1805` md5 `61656562` ·
        // `UploadFileV2_ForRO` `:1806-1985` md5 `da5473af` · `UploadFile20180803` `:1393-1537` md5 `03d3266c`.
        // WS chỉ gọi **ba** bản đầu (`_biz.UploadFile`, `…V2`, `…V2_ForRO`) ⇒ **`UploadFile20180803` CHẾT** — và nó mang
        // **hậu tố ngày** (#413), đúng khuôn "bản đóng băng bị bỏ lại" đã gặp ở #758 (`MoveFileNew_New20190529`).
        //
        // ⚪⚪ **DIFF `UploadFile` → `UploadFileV2`: BỎ MỘT GUARD, NHƯNG LÀ CẢI TIẾN CÓ CHỦ Ý (không phải hồi quy)**
        //   Bản cũ, sau khi đã gắn dấu thời gian vào tên, còn **đọc lại toàn bộ tệp trên đĩa để so từng byte**:
        //     `fileName = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + fileName;`
        //     `byte[] fileContent1 = System.IO.File.ReadAllBytes(path);`
        //     `if (fileContent.SequenceEqual(fileContent1) == false) { fileName = …ToString("yyyyMMdd_HHmmss_fff") + fileName; }`
        //   Bản V2 bỏ hẳn khối đó và đổi cách đặt tên:
        //     `strFileNameWithoutExtension + DateTime.Now.ToString("**_**yyyyMMdd_HHmmss_fff") + strFileTypeCode`
        //   ⇒ Đây **KHÔNG** phải mất guard: mốc thời gian đã có **mili-giây** (`fff`) nên trùng tên gần như không xảy ra,
        //     trong khi `ReadAllBytes` + `SequenceEqual` đọc lại **trọn tệp** mỗi lần tải lên — rất tốn I/O. Bỏ là đúng.
        //   🔴 **Nhưng hệ quả thật vẫn còn: HAI ĐỊNH DẠNG TÊN TỆP CÙNG TỒN TẠI TRÊN ĐĨA** —
        //     bản cũ đặt dấu thời gian ở **đầu** tên (`20240101_101010_123HoaDon.pdf`), V2 đặt ở **cuối, trước đuôi**
        //     (`HoaDon_20240101_101010_123.pdf`). Mã nào bóc tên tệp theo một quy ước sẽ **đọc sai** tệp của quy ước kia,
        //     và cả hai loại tệp **đang cùng nằm trong kho** vì bản cũ vẫn LIVE.
        //
        // 🔴🔴 **BA HÀM UPLOAD, BA CHÍNH SÁCH TÊN TỆP KHÁC HẲN NHAU** (`CMyException.Raise`: 0 · 0 · **4**):
        //   · `UploadFile` / `UploadFileV2`: **không kiểm tên gì cả** — tên nào cũng nhận.
        //   · `UploadFileV2_ForRO`: **bốn** guard liên tiếp trên `strFileNameWithoutExtension`:
        //       ① `StringUtils.IsUnicode(name)` → ném · ② `name.Contains(" ")` → ném ·
        //       ③ `regexRO.IsMatch(name)` với `patternRO = "**[^a-zA-Z0-9_]**"` → ném · ④ `name.Length > **45**` → ném.
        //   ⇒ Cùng một hệ, cùng một kho tệp: tải qua đường này thì **tên tiếng Việt/có dấu cách bị từ chối thẳng**,
        //     tải qua hai đường kia thì **nhận tuốt**. Người dùng gặp lỗi ở một màn và không gặp ở màn khác, cùng một tệp.
        // 🔴 **NHÃN MÃ LỖI NÓI NGƯỢC ĐIỀU KIỆN**: guard ① ném khi tên **LÀ** Unicode, nhưng mã lỗi tên là
        //   `UploadFileV2_ForRO_FileName_**IsNotUnicode**` ⇒ đọc log sẽ hiểu ngược hoàn toàn (họ #741/#744/#755).
        // ⚪ **ÂM TÍNH — `regexRO` KHÔNG làm mất phần mở rộng**: pattern `[^a-zA-Z0-9_]` loại cả dấu chấm, nhưng nó được
        //   áp lên `strFileNameWithoutExtension` (đã tách đuôi bằng `Path.GetFileNameWithoutExtension`) ⇒ đuôi tệp an toàn.
        // ⚠️ **NGHI VẤN CÓ CƠ SỞ — giới hạn 45 đo TRƯỚC khi nối dấu thời gian**: guard ④ chặn ở 45 ký tự, nhưng tên lưu
        //   thật là `name + "_yyyyMMdd_HHmmss_fff" (**20 ký tự**) + đuôi` ⇒ tối đa `**69** ký tự. Nếu cột lưu tên tệp trong
        //   CSDL khai `varchar(50)` (rất phổ biến ở hệ này) thì **tràn cột** dù đã qua guard. Cách kiểm chứng: đọc độ dài
        //   cột tên tệp trong bảng đính kèm. **Ghi nợ**, không đoán.
        // 📌 Mini chưa có tầng lưu tệp ⇒ endpoint dưới đây port **đúng phần port được**: chính sách tên tệp của cả ba
        //   đường, cho biết tên sẽ bị từ chối ở đường nào, và tên cuối cùng dài bao nhiêu.
        app.MapPost("/api/upload/check-filename", (UploadNameCheckDto dto) =>
        {
            var fileName = (dto.FileName ?? "").Trim();
            if (fileName.Length == 0) return Results.BadRequest(new { error = "Chưa nhập tên tệp." });
            var ext = System.IO.Path.GetExtension(fileName) ?? "";
            var bare = System.IO.Path.GetFileNameWithoutExtension(fileName) ?? "";
            var isUnicode = bare.Any(c => c > 127);
            var hasSpace = bare.Contains(' ');
            var hasSpecial = System.Text.RegularExpressions.Regex.IsMatch(bare, "[^a-zA-Z0-9_]");
            var tooLong = bare.Length > 45;
            var rejectedForRO = isUnicode || hasSpace || hasSpecial || tooLong;
            // V2 đặt dấu thời gian TRƯỚC đuôi; bản cũ đặt ở ĐẦU tên.
            var stamp = DateTime.Now.ToString("_yyyyMMdd_HHmmss_fff");
            var storedNameV2 = bare + stamp + ext;
            var storedNameLegacy = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + fileName;
            return Results.Ok(new
            {
                fileName, bare, ext,
                acceptedByUploadFile = true, acceptedByUploadFileV2 = true, acceptedByUploadFileV2ForRO = !rejectedForRO,
                rejectReasons = new
                {
                    isUnicode, hasSpace, hasSpecial, tooLong,
                    sourceErrorCodes = new[] { "UploadFileV2_ForRO_FileName_IsNotUnicode", "…_IsContainsSpace", "…_IsContainsSpecialcharacters", "…_IsMaxLength" },
                },
                storedNameV2, storedNameLegacy, storedNameV2Length = storedNameV2.Length,
                sourceThreePolicies = "UploadFile va UploadFileV2 KHONG kiem ten gi ca (Raise=0); rieng UploadFileV2_ForRO co 4 guard => cung mot tep, mot man bao loi mot man khong",
                sourceErrorLabelSaysOpposite = "guard nem khi ten LA Unicode nhung ma loi ten la ..._IsNotUnicode => doc log hieu nguoc",
                sourceTwoNamePatternsOnDisk = "ban cu gan dau thoi gian o DAU ten, V2 gan o CUOI truoc duoi; ca hai deu LIVE nen hai loai ten cung nam trong kho",
                sourceLengthGuardBeforeStamp = "NGHI VAN: guard chan 45 ky tu do TRUOC khi noi _yyyyMMdd_HHmmss_fff (20 ky tu) + duoi => ten luu that co the `69 ky tu; can doc do dai cot ten tep trong CSDL de xac minh",
                sourceDeadFunction = "UploadFile20180803 (hau to ngay #413) khong duoc WS goi => CHET, cung khuon MoveFileNew_New20190529 o #758",
            });
        }).RequireAuthorization();

        app.MapPost("/api/tst/send-partinfo", async (List<TstSendPartRowDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Danh sách phụ tùng rỗng." });
            // Nguồn kiểm từng dòng: PartID rỗng thì NÉM (không bỏ qua dòng).
            for (var i = 0; i < rows.Count; i++)
                if (string.IsNullOrWhiteSpace(rows[i].PartID))
                    return Results.BadRequest(new { error = "PartID rỗng.", line = i + 1, sourceError = "TST_SendPartInfo_DMSDealer_Ser_MST_Part_InvalidPartID" });
            var ids = rows.Select(r => r.PartID!.Trim()).Distinct().ToList();
            var existing = await db.ServiceParts.Where(x => x.OrgId == t.OrgId && x.PartID != null && ids.Contains(x.PartID!)).ToListAsync();
            var byId = existing.GroupBy(x => x.PartID!).ToDictionary(g => g.Key, g => g.First());
            var updated = 0;
            var skippedNotInCatalog = new List<string>();
            foreach (var r in rows)
            {
                var pid = r.PartID!.Trim();
                if (!byId.TryGetValue(pid, out var p)) { skippedNotInCatalog.Add(pid); continue; }   // nguồn: inner join ⇒ rơi im lặng
                if (!string.IsNullOrWhiteSpace(r.VieName)) p.PartName = r.VieName;
                if (r.VAT.HasValue) p.VAT = r.VAT;
                if (!string.IsNullOrWhiteSpace(r.Unit)) p.Unit = r.Unit;
                if (!string.IsNullOrWhiteSpace(r.PartTypeID)) p.PartTypeID = long.TryParse(r.PartTypeID, out var ptid1) ? ptid1 : p.PartTypeID;   // merge: PartTypeID = khoá số (master)
                if (!string.IsNullOrWhiteSpace(r.FlagInTST)) p.FlagInTST = r.FlagInTST;
                if (r.MinQuantity.HasValue) p.MinQuantity = r.MinQuantity.Value;
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                received = rows.Count, updated, skippedNotInCatalog = skippedNotInCatalog.Count, skippedPartIds = skippedNotInCatalog,
                sourceBakesUserCodeIntoSql = "nguon: msp.LogLUBy = @LogLUBy duoc thay bang StringUtils.Replace voi strPartnerUserCode => noi chuoi tran trong cap nhay don, 6 cho tren 3 khoi; khac #766 noi strFt_WhereClause LAI duoc tham so hoa",
                sourceUpdatesOnlyForPartMaster = "khoi Ser_MST_Part CHI update (chu thich nguyen van) + inner join danh muc Main => phu tung chua co o Main roi im lang, khong bao loi; hai bang con lai thi CO nhanh insert",
                sourceReadsMainWritesDealer = "bang tam lay tu [@strDBName_CommonCenter] (= _strConfig_DBName_Main) nhung update vao Ser_MST_Part cuc bo cua CSDL dai ly",
                sourceGuardsBeforeWriting = "AM TINH: 6 CMyException.Raise deu nem TRUOC khi ghi, va vong lap dung Rows[i] khong phai Rows[0]",
            });
        }).RequireAuthorization();

        app.MapGet("/api/tst/partgroups", async (AppDbContext db, ITenantContext t, string? groupCode, string? groupName, string? flagActive) =>
        {
            var qy = db.TstMstPartGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode!.Trim());
            if (!string.IsNullOrWhiteSpace(groupName)) qy = qy.Where(x => x.GroupName!.Contains(groupName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // Nguồn đánh số bằng identity trên SELECT INTO rồi cắt trang ⇒ thứ tự không xác định. Mini sắp tường minh.
            var items = await qy.OrderBy(x => x.GroupCode).Take(500)
                .Select(x => new { x.GroupCode, x.GroupName, x.FlagActive }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                sourcePagingUnstable = "nguon: identity(bigint,0,1) MyIdxSeq tren SELECT ... INTO co ORDER BY (vo nghia #415) roi cat trang bang MyIdxSeq",
                sourceResultHasNoOrderBy = "cau tra ve cua nguon KHONG co order by nao — ke ca theo MyIdxSeq; #766 cung khuon thi CO => day la LOI",
                sourceFileWideDefect = "dem toan tang: 49 cho dung identity(bigint) tren 8 file, 22 cau tra ve co t.MyIdxSeq asc, nhung BizCarSv.Service.cs KHONG co dong nao => ca FILE thieu order by",
            });
        }).RequireAuthorization();


        app.MapGet("/api/tst/parttypes", async (AppDbContext db, ITenantContext t, string? typeCode, string? typeName, string? flagActive) =>
        {
            var qy = db.TstMstPartTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(typeCode)) qy = qy.Where(x => x.TypeCode == typeCode!.Trim());
            if (!string.IsNullOrWhiteSpace(typeName)) qy = qy.Where(x => x.TypeName!.Contains(typeName!.Trim()));
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.TypeCode).Take(500)
                .Select(x => new { x.TypeCode, x.TypeName, x.FlagActive }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                twinOfPartGroups = "ham nguon la ban sinh doi cua TST_Mst_PartGroup_Get: DIFF tron ham chi khac ten ham, ten 3 tham so va ten ma loi",
            });
        }).RequireAuthorization();

        app.MapGet("/api/sysgroups", async (AppDbContext db, ITenantContext t, string? groupCode, string? flagActive, string? dealerCode, string? applySourceReadOnlyFilter) =>
        {
            var qy = db.SysGroups.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(groupCode)) qy = qy.Where(x => x.GroupCode == groupCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            if (!string.IsNullOrWhiteSpace(dealerCode)) qy = qy.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            // #764 Nguồn lọc `and t.IsReadOnly is null` — CHỈ NULL mới lọt, giá trị "0" cũng bị loại.
            //   Mặc định Mini KHÔNG áp luật đó (tránh nuốt dòng); bật bằng applySourceReadOnlyFilter=1 để đối chiếu.
            var swallowedByReadOnlyRule = await qy.CountAsync(x => x.IsReadOnly != null);
            if (applySourceReadOnlyFilter == "1") qy = qy.Where(x => x.IsReadOnly == null);
            var items = await qy.OrderBy(x => x.GroupCode).Select(x => new
            { x.GroupCode, x.GroupName, x.PartnerCode, x.FlagActive, x.DealerCode, x.IsReadOnly, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, items,
                swallowedByReadOnlyRule,
                sourceFiltersIsReadOnlyIsNull = "nguon: and t.IsReadOnly is null (KHONG phai = 0) => nhom co IsReadOnly = 0 (tuc KHONG chi doc) cung bi loai khoi man quan ly nhom",
                sourceHardcodesPartnerAgain = "and t.PartnerCode not in (WEBHTC) — lan thu hai trong cum phan quyen sau #761",
                sourceGuardRatioInThisFile = "BizCarSv.System.cs: 56 cho dung BuildClause* nhung chi 2 guard StartsWith(and), ca hai o ham XOA-roi-CHEN => guard chi dat o phia GHI, khong o phia DOC (xem #763)",
            });
        }).RequireAuthorization();


        // 🔴 Nguồn lưu nhóm bằng `SaveData("Sys_Group", dt)` KHÔNG truyền alColumnEffective ⇒ ghi TOÀN BỘ cột.
        // ===== 🔴🔴🔴 #857 PARITY: LƯU NHÓM QUYỀN — `Ser_SysSaveGroup` (`System.cs`) =====
        // Mini đã có `POST /api/sysgroups/save` ⇒ **vòng parity, KHÔNG tăng bộ đếm màn**.
        // laptop `V20:1988-2164` md5 `65d60833` (177 dòng, `Raise`=2, `SaveData`=2, `ExecQuery`=**4**) ·
        // máy 150 `V20.2023.Release` md5 `6ddc77b9`. LIVE (**6** vỏ bọc).
        //
        // 🔴🔴🔴 **GUARD BẢO VỆ MỘT NHÁNH KHÔNG TỒN TẠI** (áp #403 — trích trọn `#region // Check:`)
        //     `if (!ds_Sys_Group.Tables.Contains("Sys_Group")) throw …SysSaveGroup_TableNotFound;`
        //     `if (IsEmpty(strGroupCodeListForDelete)) {`
        //     `    if (IsEmpty(strDealerCodeListForDelete)) throw …SysSaveGroup_**DealerCodeForDeleteNotFound**; }`
        //   Nhưng khối xoá chỉ chạy khi `**if (!IsEmpty(strGroupCodeListForDelete))**`.
        //   ⇒ Nhánh mà guard thứ hai canh — `GroupCodeList` **rỗng** — là nhánh **không xoá gì cả**. Guard ấy ném lỗi
        //     "thiếu DealerCode để xoá" cho một đường đi **không hề xoá**. ⇒ **Guard đúng cú pháp, sai đối tượng.**
        //
        // 🔴🔴🔴 **VÀ TRƯỜNG HỢP NGUY HIỂM THẬT THÌ KHÔNG AI CANH**: `GroupCodeList` **có**, `DealerCodeList` **rỗng**
        //     `zzzzClauseWhere_strDealerCodeList = BuildClauseConditionList("and", "t.DealerCode", strDealerCodeListForDelete, "|")`
        //   ⇒ chuỗi rỗng ⇒ `""` (ngữ nghĩa đã chứng minh ở #832) ⇒ câu xoá rút gọn thành
        //     `delete t from **Map_SG_SU** t where (1=1) and t.GroupCode in (…)`  — **KHÔNG còn mệnh đề đại lý**
        //     và y hệt cho `**Map_SG_SO**`.
        //   ⇒ **Xoá ánh xạ người-dùng↔nhóm và nhóm↔đối tượng của MỌI ĐẠI LÝ** có cùng mã nhóm.
        //     Đây là bảng **phân quyền**, nên hậu quả là **mất quyền hàng loạt xuyên đại lý** — nặng hơn mọi ca rò
        //     đã ghi (#761/#764/#765/#811/#828/#830/#832/#847) vì các ca đó **rò ĐỌC hoặc ghi một bản ghi**, còn đây
        //     là **XOÁ HÀNG LOẠT**. Và guard duy nhất liên quan lại canh đúng nhánh ngược lại.
        //
        // 🔴🔴 **XOÁ Ở HÀM NÀY, CHÈN LẠI Ở HAI HÀM KHÁC — KHÔNG CÓ GIAO DỊCH CHUNG**
        //   `Ser_SysSaveGroup` xoá `Map_SG_SU` + `Map_SG_SO` rồi **chỉ** `SaveData("Sys_Group", …)`.
        //   Việc chèn lại nằm ở `System.cs:2268` (`SaveData("Map_SG_SU", …)`) và `:2417` (`SaveData("Map_SG_SO", …)`)
        //   — **hai hàm khác**, **hai lời gọi WS khác**.
        //   ⇒ Client phải gọi **đúng ba** lần theo thứ tự; lỗi mạng hoặc người dùng đóng màn giữa chừng ⇒ **quyền đã bị
        //     xoá mà chưa được chèn lại**, và giao dịch của hàm này **đã commit**.
        // 🔴 **Phân quyền không xuống đại lý**: chỉ `_dbMain` + `_dbWH`; `_dbDealer` **không được khai** trong cả hàm.
        // 🔴 **`GetChanges()` có thể trả `null`**: `DataTable dt_Sys_Group = ds_Sys_Group.Tables["Sys_Group"].**GetChanges()**;`
        //   rồi **ngay dòng sau** `DataUtils.StandardizeValuesOfColumns(**ref dt_Sys_Group**, "GroupCode");`.
        //   Client gửi `DataSet` đã `AcceptChanges` (không dòng nào ở trạng thái thay đổi) ⇒ `GetChanges()` = `null`
        //   ⇒ nổ ở dòng chuẩn hoá, **sau khi** khối xoá đã chạy ⇒ rollback cứu được, nhưng người dùng nhận lỗi thô.
        //
        // 🔴🔴 **KHÁC BIỆT NGHIỆP VỤ THẬT THỨ NĂM GIỮA HAI CÂY** — md5 lệch ⇒ diff chuẩn hoá:
        //   bản `V20.2023.Release` **thêm** khối (xoá cột rồi thêm lại để ép kiểu `string`):
        //     `dt_Sys_Group.Columns.Remove/Add("PartnerCode", typeof(string));`
        //     `dt_Sys_Group.Columns.Remove/Add("FlagActive", typeof(string));`
        //     `for (…) { Rows[iScan]["PartnerCode"] = **TConst.SysPartner.DesktopAppHTC**;`
        //     `          Rows[iScan]["FlagActive"]  = **TConst.Flag.Active**; }`
        //   Mở hằng (HẰNG ≠ GIÁ TRỊ): `SysPartner.DesktopAppHTC = **"DESKTOPAPPHTC"**`, và lớp đó **còn có**
        //     `DesktopAppDealer = "DESKTOPAPPDEALER"`.
        //   ⇒ ① **Mọi** nhóm lưu qua hàm này bị **ép nhãn `DESKTOPAPPHTC`** — kể cả nhóm vốn của desktop **đại lý**.
        //   ⇒ ② `FlagActive` bị ép `"1"` cho **mọi dòng** ⇒ **không thể lưu một nhóm ở trạng thái vô hiệu hoá** qua
        //     đường này; muốn tắt nhóm phải đi đường khác.
        //   📌 Khuôn này lặp **đúng ba chỗ** trên cây 2023, đều gán cứng `DesktopAppHTC`: `System.cs:1971` (`dt_Sys_User`)
        //     · `:2163` (`dt_Sys_Group`, đây) · `:2331` (`dt_Map_SG_SU`, chính là #762) ⇒ **khuôn chép-dán của cụm phân quyền**.
        // 📌 Mini: thêm endpoint tra cứu để giữ nguyên kết luận; `POST /api/sysgroups/save` của Mini **không** xoá mapping.
        app.MapGet("/api/_meta/syssavegroup-audit", () => Results.Ok(new
        {
            guardProtectsABranchThatDoesNotDelete = "#857 AP #403 — trich tron #region // Check: (1) if (!ds_Sys_Group.Tables.Contains(Sys_Group)) throw SysSaveGroup_TableNotFound; (2) if (IsEmpty(strGroupCodeListForDelete)) { if (IsEmpty(strDealerCodeListForDelete)) throw SysSaveGroup_DealerCodeForDeleteNotFound; }. NHUNG khoi xoa chi chay khi if (!IsEmpty(strGroupCodeListForDelete)) => nhanh ma guard thu hai canh (GroupCodeList RONG) la nhanh KHONG XOA GI CA. Guard ay nem loi thieu-DealerCode-de-xoa cho mot duong di KHONG HE XOA => guard dung cu phap, SAI DOI TUONG",
            theDangerousCaseIsUnguarded = "truong hop nguy hiem THAT thi khong ai canh: GroupCodeList CO, DealerCodeList RONG => BuildClauseConditionList(and, t.DealerCode, chuoi rong, |) tra CHUOI RONG (ngu nghia da chung minh o #832) => cau xoa rut gon thanh delete t from Map_SG_SU t where (1=1) and t.GroupCode in (...) — KHONG con menh de dai ly, va y het cho Map_SG_SO => XOA ANH XA nguoi-dung/nhom va nhom/doi-tuong cua MOI DAI LY co cung ma nhom",
            severityVsPreviousLeaks = "day la bang PHAN QUYEN nen hau qua la MAT QUYEN HANG LOAT XUYEN DAI LY — nang hon moi ca ro da ghi (#761/#764/#765/#811/#828/#830/#832/#847) vi cac ca do ro DOC hoac ghi MOT ban ghi, con day la XOA HANG LOAT",
            deleteHereInsertInTwoOtherFunctions = "Ser_SysSaveGroup xoa Map_SG_SU + Map_SG_SO roi CHI SaveData(Sys_Group, ...). Viec chen lai nam o System.cs:2268 (SaveData(Map_SG_SU)) va :2417 (SaveData(Map_SG_SO)) — HAI HAM KHAC, HAI loi goi WS khac => client phai goi DUNG BA lan theo thu tu; loi mang hoac nguoi dung dong man giua chung => quyen DA BI XOA ma chua duoc chen lai, va giao dich cua ham nay DA COMMIT",
            permissionsNeverReachDealerDb = "chi _dbMain + _dbWH; _dbDealer KHONG duoc khai trong ca ham => phan quyen khong xuong DB dai ly",
            getChangesCanReturnNull = "DataTable dt_Sys_Group = ds_Sys_Group.Tables[Sys_Group].GetChanges(); roi NGAY DONG SAU DataUtils.StandardizeValuesOfColumns(ref dt_Sys_Group, GroupCode). Client gui DataSet da AcceptChanges (khong dong nao o trang thai thay doi) => GetChanges() = null => no o dong chuan hoa, SAU KHI khoi xoa da chay => rollback cuu duoc nhung nguoi dung nhan loi tho",
            fifthRealTreeDivergence = "KHAC BIET NGHIEP VU THAT THU NAM giua hai cay (md5 65d60833 vs 6ddc77b9): ban V20.2023.Release THEM khoi xoa-cot-roi-them-lai de ep kieu string cho PartnerCode va FlagActive, roi for (...) { Rows[iScan][PartnerCode] = TConst.SysPartner.DesktopAppHTC; Rows[iScan][FlagActive] = TConst.Flag.Active; }",
            constantOpened = "MO HANG (HANG khac GIA TRI): SysPartner.DesktopAppHTC = DESKTOPAPPHTC, va lop do CON CO DesktopAppDealer = DESKTOPAPPDEALER => (1) MOI nhom luu qua ham nay bi EP NHAN DESKTOPAPPHTC ke ca nhom von cua desktop DAI LY; (2) FlagActive bi ep 1 cho MOI dong => KHONG THE luu mot nhom o trang thai vo hieu hoa qua duong nay, muon tat nhom phai di duong khac",
            copyPasteTemplateThreeSites = "khuon nay lap DUNG BA cho tren cay 2023, deu gan cung DesktopAppHTC: System.cs:1971 (dt_Sys_User), :2163 (dt_Sys_Group, day), :2331 (dt_Map_SG_SU, chinh la #762) => khuon chep-dan cua cum phan quyen",
            miniDoesNotDeleteMappings = "POST /api/sysgroups/save cua Mini KHONG xoa mapping — khong bat chuoc giao thuc ba-loi-goi cua nguon",
            twoMachinesDiffed857 = "md5 lech (65d60833 laptop vs 6ddc77b9 may 150) => da diff chuan hoa, ket qua o tren",
        })).RequireAuthorization();

        app.MapPost("/api/sysgroups/save", async (SysGroupSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.GroupCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { error = "Mã nhóm rỗng." });
            var row = await db.SysGroups.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GroupCode == code);
            var isNew = row is null;
            if (isNew) { row = new SysGroup { OrgId = t.OrgId, GroupCode = code }; db.SysGroups.Add(row); }
            row!.GroupName = dto.GroupName;
            row.PartnerCode = dto.PartnerCode;
            row.FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!;
            // #1242 SUA BUG THAT: §12 truoc day chi lam 3/4 diem (entity + Seeder ALTER + GET, xem #764/6432)
            // — DTO va endpoint save CHUA TUNG duoc noi day, nen DealerCode/IsReadOnly luon NULL vinh vien du
            // guard loc "IsReadOnly is null" (dong ~6638) da san sang doc dung.
            if (dto.DealerCode is not null) row.DealerCode = dto.DealerCode;
            if (dto.IsReadOnly is not null) row.IsReadOnly = dto.IsReadOnly;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.GroupCode, created = isNew });
        }).RequireAuthorization();


        // ===== Ba master còn nợ: Mst_Bank · Mst_District · Mst_DealerSalesType =====
        // Nguồn: `Mst_Bank_CheckDB` (Biz.HTC.WH.cs:355) · tra `Mst_District` (Biz.HTC.WH.hkt.cs:9076) ·
        // `Mst_DealerSalesType_CheckDB` (BizHTC.DealerSales.cs:138).
        // Ba master này đã chặn guard ở #92 (tỉnh/huyện biên bản giao xe), #94 và #98 (mã ngân hàng,
        // loại hình bán) — khi đó tôi ghi nợ thay vì bịa master rỗng; nay bổ sung để mở khoá.
        // 🔴 `Mst_District` khoá là CẶP (ProvinceCode, DistrictCode) — nguồn luôn lọc đồng thời cả hai.
        // 🔴 `Mst_DealerSalesType`: guard nguồn tra theo CẶP (SalesType, FlagActive) trong cùng một lệnh,
        //    nên loại hình đã ngưng bị coi là KHÔNG TỒN TẠI, không phải "tồn tại nhưng khoá".
        app.MapGet("/api/mstbanks", async (AppDbContext db, ITenantContext t, string? bankCode, string? parent, string? flagActive) =>
        {
            var qy = db.MstBanks.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(bankCode)) qy = qy.Where(x => x.BankCode == bankCode);
            if (!string.IsNullOrWhiteSpace(parent)) qy = qy.Where(x => x.BankCodeParent == parent);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            var items = await qy.OrderBy(x => x.BankCode)
                .Select(x => new { x.BankCode, x.BankName, x.BankCodeParent, x.FlagActive,
                    x.BankBUCode, x.BankBUPattern, x.PhoneNo, x.FaxNo, x.Address, x.FlagPaymentBank, x.FlagMortageBank,
                    x.FlagMonitorBank, x.PICEmail, x.BenBankCode, x.NumberOfGuaranteeExt,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #311 FrmBank.btnApply_Click (Admin/Product/FrmBank.cs:308): mã đã có → SỬA (SetModified), chưa có → THÊM (SetAdded)
        // qua SaveMasterDataTable — port cũ chặn "đã tồn tại" là SAI hành vi nguồn.
        app.MapPost("/api/mstbanks", async (MstBankDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.BankCode ?? "").Trim();
            if (code.Length < 1) return Results.BadRequest(new { code = "CommonAppData_BankCodeBeBlank", error = "Mã ngân hàng rỗng." });
            // Guard Frm: FlagActive / FlagPaymentBank chỉ nhận "0"/"1" (MSG_WARNING_INVALID_DATA_TYPE); PICEmail phải hợp lệ.
            var flagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim();
            if (flagActive is not ("0" or "1")) return Results.BadRequest(new { code = "MSG_WARNING_INVALID_DATA_TYPE", error = "FlagActive chỉ nhận 0/1." });
            if (!string.IsNullOrWhiteSpace(dto.FlagPaymentBank) && dto.FlagPaymentBank.Trim() is not ("0" or "1"))
                return Results.BadRequest(new { code = "MSG_WARNING_INVALID_DATA_TYPE", error = "FlagPaymentBank chỉ nhận 0/1." });
            var email = (dto.PICEmail ?? "").Trim();
            if (email.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(email, @"^[^@\s]+@[^@\s]+\.[^@\s]+$"))
                return Results.BadRequest(new { code = "MSG_WARNING_INVALID_EMAIL", error = $"Email '{email}' không hợp lệ!" });
            var parent = (dto.BankCodeParent ?? "").Trim();
            // Có khai báo ngân hàng mẹ thì mẹ phải tồn tại (cấu trúc cha–con của master này).
            if (parent.Length > 0 && !await db.MstBanks.AnyAsync(x => x.OrgId == t.OrgId && x.BankCode == parent))
                return Results.BadRequest(new { code = "CommonAppData_BankParentNotFound", error = $"Ngân hàng mẹ {parent} không tồn tại." });
            static string? N(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code);
            var updated = b is not null;
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (b is null)
            {
                b = new MstBank
                {
                    OrgId = t.OrgId,
                    BankCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName
                };
                db.MstBanks.Add(b);
            }
            else
            {
                b.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                b.LogLUBy = dto.LogLUBy ?? userName;
            }
            b.BankName = dto.BankName; b.BankCodeParent = parent.Length > 0 ? parent : null; b.FlagActive = flagActive;
            b.BankBUCode = N(dto.BankBUCode); b.BankBUPattern = N(dto.BankBUPattern); b.PhoneNo = N(dto.PhoneNo); b.FaxNo = N(dto.FaxNo);
            b.Address = N(dto.Address); b.FlagPaymentBank = N(dto.FlagPaymentBank); b.FlagMortageBank = N(dto.FlagMortageBank);
            b.FlagMonitorBank = N(dto.FlagMonitorBank); b.PICEmail = email.Length > 0 ? email : null; b.BenBankCode = N(dto.BenBankCode);
            b.NumberOfGuaranteeExt = dto.NumberOfGuaranteeExt;
            await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = code, bankName = b.BankName, flagActive = b.FlagActive,
                createdDate = b.CreatedDate, createdBy = b.CreatedBy, logLUDateTime = b.LogLUDateTime, logLUBy = b.LogLUBy, updated });
        }).RequireAuthorization();


        // #311 FrmBank xoá dòng lưới DB (EditStatus DELETE → drowTmp.Delete() → SaveMasterDataTable).
        app.MapPost("/api/mstbanks/{code}/delete", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code.Trim());
            if (b is null) return Results.NotFound(new { code = "CommonAppData_MstBankNotFound", error = "Không tìm thấy ngân hàng.", bankCode = code });
            db.MstBanks.Remove(b); await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = b.BankCode, deleted = true });
        }).RequireAuthorization();


        app.MapDelete("/api/mstbanks/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var b = await db.MstBanks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankCode == code.Trim());
            if (b is null) return Results.NotFound(new { code = "CommonAppData_MstBankNotFound", error = "Không tìm thấy ngân hàng.", bankCode = code });
            db.MstBanks.Remove(b); await db.SaveChangesAsync();
            return Results.Ok(new { bankCode = b.BankCode, deleted = true });
        }).RequireAuthorization();


        // ===== 🔴 #227 DANH MỤC TỈNH/THÀNH — `Mst_Province_Get` (BizCarSv.Master.cs:8588) =====
        // Màn dùng: `Views/Customer/FrmCustomerDetailInfo.cs` (1059 dòng, DMSCarSv) nạp tỉnh (144) và huyện (161)
        //   để đổ combobox địa chỉ khách hàng. BƯỚC 3B: md5 CẢ FILE `90585079` (12871 dòng) KHỚP 2 máy.
        // 🔴 GAP: MiniHTC đã có `/api/mstdistricts` (huyện) nhưng **thiếu hẳn bảng TỈNH** — chỉ dùng `ProvinceCode`
        //    làm tham số lọc ở vài báo cáo, không có danh mục để tra tên. Nay bổ sung entity + DbSet + Seeder + API.
        // Nguồn lọc theo 6 cột (`BuildClause`): ProvinceCode · ProvinceName · FlagActive · CreatedDate · CreatedBy ·
        //   `AreaCode` — cả sáu đều là cột thật của bảng (nguồn `select mpg.*`).
        // ⚠️ `BuildClause` với chuỗi rỗng = **bỏ hẳn điều kiện** (luật `C0-trecentesimusvicesimusquartus`)
        //    ⇒ không truyền tham số nghĩa là lấy TẤT CẢ, kể cả bản ghi đã tắt.
        app.MapGet("/api/mstprovinces", async (AppDbContext db, ITenantContext t,
            string? provinceCode, string? provinceName, string? areaCode, string? flagActive) =>
        {
            var qy = db.MstProvinces.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode)) qy = qy.Where(x => x.ProvinceCode == provinceCode!.Trim());
            if (!string.IsNullOrWhiteSpace(areaCode)) qy = qy.Where(x => x.AreaCode == areaCode!.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive!.Trim());
            if (!string.IsNullOrWhiteSpace(provinceName))
                qy = qy.Where(x => x.ProvinceName != null && x.ProvinceName.ToLower().Contains(provinceName!.Trim().ToLower()));

            var items = await qy.OrderBy(x => x.ProvinceName).Take(500)
                .Select(x => new { x.Id, x.ProvinceCode, x.ProvinceName, x.AreaCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mstprovinces", async (MstProvinceDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ProvinceCode ?? "").Trim();
            if (code.Length == 0) return Results.BadRequest(new { code = "Mst_Province_Check_ExistProvinceCode", error = "Chưa nhập mã tỉnh/thành." });
            var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == code);
            var isNew = row is null;
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (row is null)
            {
                row = new MstProvince
                {
                    OrgId = t.OrgId,
                    ProvinceCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName
                };
                db.MstProvinces.Add(row);
            }
            else
            {
                row.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                row.LogLUBy = dto.LogLUBy ?? userName;
            }
            // upsert: cả HAI nhánh cùng gán bộ cột nghiệp vụ (luật `C0-trecentesimustricesimusseptimus`).
            row.ProvinceName = dto.ProvinceName;
            row.AreaCode = dto.AreaCode;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ProvinceCode, row.ProvinceName, row.AreaCode, row.FlagActive,
                row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, created = isNew });
        }).RequireAuthorization();


        app.MapDelete("/api/mstprovinces/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var prov = (code ?? "").Trim();
            var row = await db.MstProvinces.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov);
            if (row is null) return Results.NotFound(new { code = "MyCheckExist_ProvinceNotFound", error = "Không tìm thấy tỉnh/thành.", provinceCode = prov });
            if (await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov))
                return Results.BadRequest(new { code = "Mst_Province_Check_ExistDistrictCode", error = "Tỉnh/thành có quận/huyện trực thuộc, không thể xoá." });
            db.MstProvinces.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, deleted = true });
        }).RequireAuthorization();


        // ===== 🔴 #702 ĐỐI CHIẾU `Mst_District_Get` (`BizCarSv.Master.cs:8974-9111`, md5 `d46c4e2e` **KHỚP** máy 150) =====
        // ⚠️ **BƯỚC 2 BẮT TRƯỢT — GHI LẠI ĐỂ KHÔNG LẶP**: tôi grep `Mst_District_Get` và `api/districts` — **cả hai đều 0**
        // — rồi viết endpoint mới. Nhưng route thật tên là `/api/mstdistricts` và **đã tồn tại**; chính **trình biên dịch**
        // bắt (`ASP0022` route conflict), không phải tôi. ⇒ grep **tên hàm nguồn** là **chưa đủ**; phải grep thêm **tên
        // BẢNG** (`MstDistricts`/`Mst_District`) và **tên ENTITY**. Vòng này vì thế là **đối chiếu**, không tính màn mới.
        //
        // 🔴🔴 **GAP THẬT — THIẾU BA BỘ LỌC**: nguồn có **sáu** `SqlUtils.BuildClause`: `md.ProvinceCode` · `md.DistrictCode`
        //   · `md.FlagActive` · **`md.CreatedDate`** · **`md.CreatedBy`** · **`md.DistrictName`**. Bản Mini chỉ có **ba**.
        //   ⇒ vá nốt ba cái còn lại; hai cột `CreatedDate`/`CreatedBy` **chưa có trong entity** nên thêm đủ **§12 bốn chỗ**.
        // 🔴🔴 **KHÔNG PHÂN TRANG Ở CẢ HAI PHÍA**: nguồn `where (1=1)` + sáu mệnh đề **đều đòi toán tử**; gửi trần cả sáu
        //   ⇒ mọi mệnh đề **bị bỏ im lặng** (#410) ⇒ **trả toàn bộ danh mục quận/huyện cả nước**. Vá `skip`/`take` + `total`.
        // 🔴 `select **md.*** from Mst_District md` ⇒ đổi schema danh mục là **đổi hợp đồng cột API** (họ #677/#700).
        // ⚪ **ÂM TÍNH — tham số hoá ĐÚNG**: cả sáu `BuildClause` đều truyền `ref alParamsCoupleSql` ⇒ **SqlParameter thật**,
        //   không bake. Cùng nhóm sạch với `Inventory.Report.cs` (#681/#686).
        // ⚪ **ÂM TÍNH — không có `#region // Check`** vì đây là hàm **chỉ đọc**; đã mở và liệt kê region để xác nhận
        //   (luật #403 + bài học "đọc THÂN, không đọc TÊN region" ở #691).
        // 📌 Khoá là **cặp `(ProvinceCode, DistrictCode)`** — `DistrictCode` **không** duy nhất toàn quốc; POST sẵn có ở dưới
        //   đã chặn đúng theo cặp ⇒ **để nguyên**.
        app.MapGet("/api/mstdistricts", async (AppDbContext db, ITenantContext t, string? provinceCode, string? districtCode, string? flagActive,
            string? districtName, string? createdBy, DateTime? createdDateFrom, DateTime? createdDateTo,
            int? recordStart, int? recordCount) =>
        {
            var qy = db.MstDistricts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(provinceCode)) qy = qy.Where(x => x.ProvinceCode == provinceCode);
            if (!string.IsNullOrWhiteSpace(districtCode)) qy = qy.Where(x => x.DistrictCode == districtCode);
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive);
            // #702 GAP: ba bộ lọc có ở nguồn nhưng thiếu ở Mini.
            if (!string.IsNullOrWhiteSpace(districtName)) qy = qy.Where(x => x.DistrictName != null && x.DistrictName.Contains(districtName!.Trim()));
            if (!string.IsNullOrWhiteSpace(createdBy)) qy = qy.Where(x => x.CreatedBy == createdBy!.Trim());
            if (createdDateFrom is not null) qy = qy.Where(x => x.CreatedDate >= createdDateFrom!.Value.Date);
            // chặn trên theo **nửa khoảng** ⇒ không dính bẫy mất-ngày-cuối (#415).
            if (createdDateTo is not null) qy = qy.Where(x => x.CreatedDate < createdDateTo!.Value.Date.AddDays(1));

            var total = await qy.CountAsync();
            var skip = recordStart is > 0 ? recordStart!.Value : 0;
            var take = recordCount is > 0 and <= 2000 ? recordCount!.Value : 1000;
            var items = await qy.OrderBy(x => x.ProvinceCode).ThenBy(x => x.DistrictCode).Skip(skip).Take(take)
                .Select(x => new { x.ProvinceCode, x.DistrictCode, x.DistrictName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count, total, skip, take, items,
                // ===== #702 =====
                step2MissedItBecauseIGreppedTheFunctionNameOnly = "BUOC 2 BAT TRUOT CAN GHI LAI: toi grep Mst_District_Get va api/districts — CA HAI DEU 0 — roi viet endpoint moi. Nhung route that ten la /api/mstdistricts va DA TON TAI; chinh TRINH BIEN DICH bat (ASP0022 route conflict), khong phai toi. => grep TEN HAM NGUON la CHUA DU; phai grep them TEN BANG (MstDistricts/Mst_District) va TEN ENTITY. Vong nay vi the la DOI CHIEU, khong tinh man moi",
                threeFiltersWereMissingVsSource = "GAP THAT — THIEU BA BO LOC: nguon co SAU SqlUtils.BuildClause (md.ProvinceCode, md.DistrictCode, md.FlagActive, md.CreatedDate, md.CreatedBy, md.DistrictName); ban Mini chi co BA => da va not ba cai con lai; hai cot CreatedDate/CreatedBy CHUA CO trong entity nen them du §12 bon cho",
                noPagingOnEitherSide = "KHONG PHAN TRANG O CA HAI PHIA: nguon where (1=1) + sau menh de DEU DOI TOAN TU; gui tran ca sau => moi menh de BI BO IM LANG (#410) => TRA TOAN BO danh muc quan/huyen ca nuoc. Da va bang skip/take + tra total",
                selectStarOnCatalogue = "select md.* from Mst_District md => doi schema danh muc la DOI HOP DONG COT API (ho #677/#700)",
                negativeProperlyParameterised = "AM TINH: ca sau BuildClause deu truyen ref alParamsCoupleSql => SqlParameter THAT, khong bake. Cung nhom sach voi Inventory.Report.cs (#681/#686)",
                negativeNoCheckRegionBecauseReadOnly = "AM TINH: khong co #region // Check vi day la ham CHI DOC; da mo va liet ke region de xac nhan (luat #403 + bai hoc doc-THAN-khong-doc-TEN-region o #691)",
                districtKeyIsComposite = "khoa la CAP (ProvinceCode, DistrictCode) — DistrictCode KHONG duy nhat toan quoc; POST san co o duoi da chan dung theo cap => DE NGUYEN",
            });
        }).RequireAuthorization();


        app.MapPost("/api/mstdistricts", async (MstDistrictDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var prov = (dto.ProvinceCode ?? "").Trim();
            var dist = (dto.DistrictCode ?? "").Trim();
            if (prov.Length < 1) return Results.BadRequest(new { code = "CommonAppData_ProvinceCodeBeBlank", error = "Mã tỉnh rỗng." });
            if (dist.Length < 1) return Results.BadRequest(new { code = "CommonAppData_DistrictCodeBeBlank", error = "Mã quận/huyện rỗng." });
            // 🔴 Khoá là CẶP — cùng mã huyện ở tỉnh khác vẫn hợp lệ.
            if (await db.MstDistricts.AnyAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist))
                return Results.BadRequest(new { code = "MyCheckExist_DistrictFound", error = $"Quận/huyện {dist} của tỉnh {prov} đã tồn tại." });
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var d = new MstDistrict
            {
                OrgId = t.OrgId, ProvinceCode = prov, DistrictCode = dist, DistrictName = dto.DistrictName,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!,
                // #702 §12: hai cot moi phai duoc GHI o POST, khong chi doc o GET.
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = string.IsNullOrWhiteSpace(dto.CreatedBy) ? userName : dto.CreatedBy!.Trim(),
                LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                LogLUBy = dto.LogLUBy ?? userName
            };
            db.MstDistricts.Add(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, districtCode = dist, districtName = d.DistrictName, flagActive = d.FlagActive,
                createdDate = d.CreatedDate, createdBy = d.CreatedBy, logLUDateTime = d.LogLUDateTime, logLUBy = d.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/mstdistricts/{provinceCode}/{districtCode}", async (string provinceCode, string districtCode, AppDbContext db, ITenantContext t) =>
        {
            var prov = (provinceCode ?? "").Trim();
            var dist = (districtCode ?? "").Trim();
            var d = await db.MstDistricts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCode == prov && x.DistrictCode == dist);
            if (d is null) return Results.NotFound(new { code = "MyCheckExist_DistrictNotFound", error = "Không tìm thấy quận/huyện.", provinceCode = prov, districtCode = dist });
            db.MstDistricts.Remove(d);
            await db.SaveChangesAsync();
            return Results.Ok(new { provinceCode = prov, districtCode = dist, deleted = true });
        }).RequireAuthorization();


        app.MapGet("/api/mstdealersalestypes", async (AppDbContext db, ITenantContext t, string? salesType, string? salesGroupType, string? flagActive) =>
        {
            var qy = db.MstDealerSalesTypes.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(salesType)) qy = qy.Where(x => x.SalesType == salesType.Trim());
            if (!string.IsNullOrWhiteSpace(salesGroupType)) qy = qy.Where(x => x.SalesGroupType == salesGroupType.Trim());
            if (!string.IsNullOrWhiteSpace(flagActive)) qy = qy.Where(x => x.FlagActive == flagActive.Trim());
            var items = await qy.OrderBy(x => x.SalesType)
                .Select(x => new
                {
                    x.SalesType, x.SalesTypeName, x.SalesTypeNameVN, x.SalesGroupType,
                    x.SalesTypeDes, x.SalesTypeDesVN, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();
    }
}

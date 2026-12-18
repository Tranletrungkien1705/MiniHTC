using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Service độc lập (tránh conflict khi merge vào master) — port 1:1 3 màn hình lõi CHUA_CO:
/// 1. FrmSer_Order_Part_Detail.cs (71 cột) → /ser_order_part_detail.html + /api/mod-service/order-parts/{no}*
/// 2. FrmSer_Order_PartMng.cs (46 cột)     → /ser_order_part_mng.html    + /api/mod-service/order-parts*
/// 3. FrmSerReceptionFMngHTC.cs (31 cột)   → /ser_reception_mng_htc.html + /api/mod-service/receptions-htc*
///
/// Trace 4 tầng:
/// - Form → Ser_Order_PartService / Ser_ReceptionFService → HTCWSCarSv/WSCarSv.asmx.cs (LIVE)
///   → TERP.BizCarSv/BizCarSv.A.02.OrderPart.cs (Ser_Order_Part_GetX / Ser_Order_Part_SaveX / Ser_Order_Part_ApprX)
///   → TERP.BizCarSv/BizCarSv.Tab.cs (Ser_ReceptionF_GetX_New20180921) + BizCarSv.ZTemp.cs (ReceptionX / DeliveryX)
/// </summary>
public static class ServiceModuleEndpoints
{
    public static void MapModuleService(this WebApplication app)
    {
        // Đảm bảo các cột cần thiết tồn tại idempotent (PostgreSQL DB cũ) mà không đụng Data/Seeder.cs
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            ServiceModuleSeeder.EnsureSchemaAsync(db).GetAwaiter().GetResult();
        }

        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 1. DANH MỤC TRA CỨU DÙNG CHUNG CHO 3 MÀN HÌNH
        // =========================================================================
        g.MapGet("/lookups", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();

            var suppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1"
                    && (dl.Length == 0 || s.DealerCode == null || s.DealerCode == "" || s.DealerCode == dl))
                .OrderBy(s => s.SupplierCode)
                .Select(s => new
                {
                    supplierID = string.IsNullOrWhiteSpace(s.SupplierID) ? s.SupplierCode : s.SupplierID,
                    supplierCode = s.SupplierCode,
                    supplierName = s.SupplierName ?? s.SupplierCode,
                    isTST = s.SupplierCode.ToUpper() == "TST",
                    s.DealerCode
                }).ToListAsync();

            var deliveryForms = await db.MstDeliveryForms
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.DeliveryFormCode)
                .Select(x => new { deliveryFormCode = x.DeliveryFormCode, deliveryFormName = x.DeliveryFormName ?? x.DeliveryFormCode })
                .ToListAsync();

            // Dự phòng từ bảng Masters nếu MstDeliveryForms trống (như luồng cũ trong Program.cs)
            if (deliveryForms.Count == 0)
            {
                deliveryForms = await db.Masters
                    .Where(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Status == "1")
                    .OrderBy(m => m.Code)
                    .Select(m => new { deliveryFormCode = m.Code, deliveryFormName = m.Name ?? m.Code })
                    .ToListAsync();
            }

            var deliveryLocations = await db.DeliveryLocations
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1"
                    && (dl.Length == 0 || x.DealerCode == dl))
                .OrderBy(x => x.DeliveryLocationCode)
                .Select(x => new
                {
                    deliveryLocationCode = x.DeliveryLocationCode,
                    deliveryLocationName = x.DeliveryLocationName,
                    x.DealerCode
                }).ToListAsync();

            // Nguồn FrmSer_Order_Part_Detail.InitControl (dòng 308-338): lấy từ Ser_MST_PartType (ISACTIVE = 1),
            // kết hợp dự phòng TstMstPartGroups để luôn có lựa chọn nhóm vật tư.
            var partTypes = await db.SerPartTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.TypeCode).ThenBy(x => x.Id)
                .Select(x => new
                {
                    partGroupID = string.IsNullOrWhiteSpace(x.TypeCode) ? x.Id.ToString() : x.TypeCode!,
                    groupCode = string.IsNullOrWhiteSpace(x.TypeCode) ? x.Id.ToString() : x.TypeCode!,
                    groupName = x.TypeName
                }).ToListAsync();

            if (partTypes.Count == 0)
            {
                partTypes = await db.TstMstPartGroups
                    .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                    .OrderBy(x => x.GroupCode)
                    .Select(x => new
                    {
                        partGroupID = x.GroupCode,
                        groupCode = x.GroupCode,
                        groupName = x.GroupName ?? x.GroupCode
                    }).ToListAsync();
            }

            // Nguồn FrmSerReceptionFMngHTC.ShowDealer (dòng 124-129):
            // DealerCode <> 'HTC' AND DealerCode <> 'FL001' AND FlagDealerHTC = '1'
            var allActiveDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();

            var htcDealers = allActiveDealers
                .Where(d => !string.Equals(d.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.DealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                    && (d.FlagDealerHTC == "1" || allActiveDealers.All(x => string.IsNullOrWhiteSpace(x.FlagDealerHTC))))
                .Select(d => new
                {
                    dealerCode = d.DealerCode,
                    dealerName = d.DealerName,
                    flagDealerHTC = d.FlagDealerHTC
                }).ToList();

            var auditNames = await db.ReceptionFAuditMsts
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .AsNoTracking().ToListAsync();
            var auditNameMap = auditNames
                .GroupBy(x => x.ReceptionFAudCode.ToUpperInvariant())
                .ToDictionary(gg => gg.Key, gg => gg.First().ReceptionFAudName);

            var auditChecklist = ServiceModuleConst.ReceptionAuditChecklist.Select(item => new
            {
                item.SectionCode,
                item.SectionName,
                audCode = item.AudCode,
                audType = item.AudType,
                audName = auditNameMap.TryGetValue(item.AudCode.ToUpperInvariant(), out var nm) && !string.IsNullOrWhiteSpace(nm)
                    ? nm
                    : item.DefaultName
            }).ToList();

            var parts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.PartCode)
                .Take(300)
                .Select(p => new
                {
                    partID = string.IsNullOrWhiteSpace(p.PartID) ? p.Id.ToString() : p.PartID,
                    p.PartCode,
                    vieName = p.PartName ?? p.PartCode,
                    p.Unit,
                    p.MinQuantity,
                    p.Price,
                    p.Cost,
                    vat = p.VAT ?? 10m
                }).ToListAsync();

            return Results.Ok(new
            {
                suppliers,
                deliveryForms,
                deliveryLocations,
                partGroups = partTypes,
                htcDealers,
                allDealers = allActiveDealers.Select(d => new { dealerCode = d.DealerCode, dealerName = d.DealerName, d.FlagDealerHTC }),
                orderPartStatuses = ServiceModuleConst.OrderPartStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                supplierStatuses = ServiceModuleConst.SupplierStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                receptionStatuses = ServiceModuleConst.ReceptionFStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                auditChecklist,
                parts
            });
        });

        // =========================================================================
        // 2. QUẢN LÝ ĐƠN ĐẶT HÀNG NCC (FrmSer_Order_PartMng.cs → Ser_Order_Part_Get)
        // =========================================================================
        g.MapGet("/order-parts", async (
            AppDbContext db, ITenantContext t,
            string? orderPartNo,
            string? orderSuppierNo,
            string? createDTimeFrom,
            string? createDTimeTo,
            string? supplierID,
            string? orderPartStatus,
            string? supplierStatus,
            string? partCodes,
            string? dealerCode) =>
        {
            var q = db.OrderParts.Where(o => o.OrgId == t.OrgId);

            if (!string.IsNullOrWhiteSpace(orderPartNo))
            {
                var k = orderPartNo.Trim().ToUpperInvariant();
                q = q.Where(o => o.OrderPartNo.ToUpper().Contains(k));
            }
            if (!string.IsNullOrWhiteSpace(orderSuppierNo))
            {
                var k = orderSuppierNo.Trim().ToUpperInvariant();
                q = q.Where(o => o.OrderSuppierNo != null && o.OrderSuppierNo.ToUpper().Contains(k));
            }
            if (TryParseDate(createDTimeFrom, out var dFrom))
            {
                var fromStart = dFrom.Date;
                q = q.Where(o => o.CreatedAt >= fromStart);
            }
            if (TryParseDate(createDTimeTo, out var dTo))
            {
                var toEnd = dTo.Date.AddDays(1).AddTicks(-1);
                q = q.Where(o => o.CreatedAt <= toEnd);
            }
            if (!string.IsNullOrWhiteSpace(supplierID) && supplierID.Trim() != "0")
            {
                var sid = supplierID.Trim();
                q = q.Where(o => o.SupplierID == sid || o.SupplierCode == sid);
            }
            if (!string.IsNullOrWhiteSpace(orderPartStatus))
            {
                var st = orderPartStatus.Trim().ToUpperInvariant();
                q = q.Where(o => o.OrderPartStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(supplierStatus))
            {
                var sst = supplierStatus.Trim();
                q = q.Where(o => o.SupplierStatus == sst);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim();
                q = q.Where(o => o.DealerCode == dl);
            }

            // Nguồn FrmSer_Order_PartMng.strPartCode() (dòng 454-478, 1268):
            // "Mã PT nhập chính xác - Các mã PT cách nhau bằng dấu ','" → Ser_MST_Part.PartCode IN (...)
            if (!string.IsNullOrWhiteSpace(partCodes))
            {
                var exactCodes = partCodes.Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim().ToUpperInvariant())
                    .Where(x => x.Length > 0)
                    .Distinct()
                    .ToList();
                if (exactCodes.Count > 0)
                {
                    var matchingOrderIds = await db.OrderPartLines
                        .Where(l => l.OrgId == t.OrgId && exactCodes.Contains(l.PartCode.ToUpper()))
                        .Select(l => l.OrderPartId)
                        .Distinct()
                        .ToListAsync();
                    q = q.Where(o => matchingOrderIds.Contains(o.Id));
                }
            }

            var orders = await q.OrderBy(o => o.OrderPartNo).Take(500).AsNoTracking().ToListAsync();

            var suppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId)
                .AsNoTracking().ToListAsync();

            var deliveryFormMap = (await db.MstDeliveryForms
                    .Where(x => x.OrgId == t.OrgId)
                    .AsNoTracking().ToListAsync())
                .GroupBy(x => x.DeliveryFormCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gg => gg.Key, gg => gg.First().DeliveryFormName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

            var orderIds = orders.Select(o => o.Id).ToList();
            var lineTotalsByOrder = orderIds.Count == 0
                ? new Dictionary<long, (int Count, decimal SumBeforeDc, decimal SumAfterDc, decimal SumAfterVat)>()
                : (await db.OrderPartLines
                        .Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderPartId))
                        .AsNoTracking().ToListAsync())
                    .GroupBy(l => l.OrderPartId)
                    .ToDictionary(
                        gg => gg.Key,
                        gg => (
                            Count: gg.Count(),
                            SumBeforeDc: gg.Sum(x => x.TPBeforeDc ?? ((x.QtyAppr ?? x.OrderQty) * (x.UPBeforeDc ?? x.Price))),
                            SumAfterDc: gg.Sum(x => x.TPAfterDc ?? ((x.QtyAppr ?? x.OrderQty) * (x.UPBeforeDc ?? x.Price))),
                            SumAfterVat: gg.Sum(x => x.TPAfterVAT ?? ((x.QtyAppr ?? x.OrderQty) * (x.UPBeforeDc ?? x.Price)))
                        ));

            var idx = 0;
            var items = orders.Select(o =>
            {
                idx++;
                var sup = FindSupplier(suppliers, o.SupplierID, o.SupplierCode);
                var mspCode = sup?.SupplierCode ?? o.SupplierCode;
                var mspName = sup?.SupplierName ?? o.SupplierCode;
                var mspId = sup?.SupplierID ?? o.SupplierID ?? o.SupplierCode;
                var isTST = string.Equals(mspCode, "TST", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(o.OrderPartType, "TST", StringComparison.OrdinalIgnoreCase);

                var lt = lineTotalsByOrder.TryGetValue(o.Id, out var agg) ? agg : (Count: 0, SumBeforeDc: 0m, SumAfterDc: 0m, SumAfterVat: 0m);
                var totalAfterVat = o.TotalValOrderAfterVAT ?? lt.SumAfterVat;

                return new
                {
                    index = idx,
                    o.DealerCode,
                    o.OrderPartNo,
                    o.OrderSuppierNo,
                    supplierID = o.SupplierID ?? mspId,
                    msp_SupplierID = mspId,
                    msp_SupplierCode = mspCode,
                    msp_SupplierName = mspName,
                    isTST,
                    orderPartType = o.OrderPartType ?? (isTST ? "TST" : "OTHER"),
                    createDTime = o.CreatedAt,
                    createDate = o.CreatedAt.ToString("yyyy-MM-dd"),
                    o.RequestSuppierDate,
                    o.ResponseSuppierDate,
                    o.EstimatedDeliverDate,
                    o.CreateBy,
                    o.OrderPartStatus,
                    orderPartStatusName = ServiceModuleConst.GetOrderPartStatusName(o.OrderPartStatus),
                    o.SupplierStatus,
                    supplierStatusName = ServiceModuleConst.GetSupplierStatusName(o.SupplierStatus),
                    o.DeliveryFormCode,
                    mdf_DeliveryFormName = !string.IsNullOrWhiteSpace(o.DeliveryFormCode) && deliveryFormMap.TryGetValue(o.DeliveryFormCode, out var dfName)
                        ? dfName
                        : (o.DeliveryFormCode ?? ""),
                    o.DeliveryLocationCode,
                    o.PartGroupID,
                    o.VIN,
                    o.Remark,
                    totalValOrderBeforeDc = o.TotalValOrderBeforeDc ?? lt.SumBeforeDc,
                    totalValOrderAfterDc = o.TotalValOrderAfterDc ?? lt.SumAfterDc,
                    totalValOrderAfterVAT = totalAfterVat,
                    lineCount = lt.Count,
                    o.ApprBy,
                    apprDTime = o.SentAt,
                    o.FinishBy,
                    finishDTime = o.FinishedAt,
                    o.LUDTime,
                    o.LUBy,
                    o.LogLUDateTime,
                    o.LogLUBy
                };
            }).ToList();

            return Results.Ok(new { myCount = items.Count, count = items.Count, items });
        });

        // =========================================================================
        // 3. CHI TIẾT / DUYỆT ĐƠN ĐẶT HÀNG NCC (FrmSer_Order_Part_Detail.cs → Ser_Order_Part_Get_ViewDetail)
        //    Trả đủ 100% 71 cột header + Band 1 (Thông tin đặt hàng) + Band 2 (Thông tin hàng về kho)
        // =========================================================================
        g.MapGet("/order-parts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo.ToUpper() == key);
            if (o is null)
            {
                return Results.NotFound(new
                {
                    error = $"Không tìm thấy đơn đặt hàng {key}.",
                    code = "Ser_Order_Part_CheckDB_Order_PartNotFound",
                    orderPartNo = key
                });
            }

            var (header, details) = await BuildOrderPartDetailPayloadAsync(db, t.OrgId, o);
            return Results.Ok(new { header, details, count = details.Count });
        });

        // =========================================================================
        // 4. TẠO / SỬA / XOÁ ĐƠN ĐẶT HÀNG NCC (Ser_Order_Part_Save / Ser_Order_Part_SaveTST)
        //    Đủ toàn bộ guard & mã lỗi nguồn từ BizCarSv.A.02.OrderPart.cs:257-595
        // =========================================================================
        g.MapPost("/order-parts/save", async (ModOrderPartSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var isDelete = string.Equals(dto.FlagIsDelete, "Y", StringComparison.OrdinalIgnoreCase);
            var reqNo = (dto.OrderPartNo ?? "").Trim().ToUpperInvariant();

            OrderPart? existing = reqNo.Length == 0
                ? null
                : await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo.ToUpper() == reqNo);

            if (existing is null && isDelete)
                return Results.Ok(new { orderPartNo = reqNo, deleted = true, note = "Đơn không tồn tại — xoá thành công im lặng (đúng nguồn SaveX)." });

            if (existing is not null && !string.Equals(existing.OrderPartStatus, "P", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new
                {
                    error = "Chỉ sửa/xoá được đơn đặt hàng ở trạng thái Mới tạo (P).",
                    code = "Ser_Order_Part_Save_InvalidOrderPartStatus",
                    orderPartStatus = existing.OrderPartStatus
                });

            if (isDelete)
            {
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing!.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);
                db.OrderParts.Remove(existing!);
                await db.SaveChangesAsync();
                return Results.Ok(new { orderPartNo = existing!.OrderPartNo, deleted = true, removedLines = oldLines.Count });
            }

            // Guard 1: PartGroupID rỗng
            if (string.IsNullOrWhiteSpace(dto.PartGroupID) || dto.PartGroupID.Trim() == "0")
                return Results.BadRequest(new
                {
                    error = "Phân nhóm vật tư không được để trống!",
                    code = "Ser_Order_Part_Save_InvalidPartGroupID"
                });

            // Guard 2 & 3: SupplierID rỗng hoặc không tồn tại (nguồn dùng CÙNG thông điệp!)
            var supInput = (dto.SupplierID ?? dto.SupplierCode ?? "").Trim();
            if (supInput.Length == 0 || supInput == "0")
                return Results.BadRequest(new
                {
                    error = "Nhà cung cấp không được để trống!",
                    code = "Ser_Order_Part_Save_InvalidSupplierID"
                });

            var suppliers = await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sup = FindSupplier(suppliers, supInput, dto.SupplierCode);
            if (sup is null)
                return Results.BadRequest(new
                {
                    error = "Nhà cung cấp không được để trống!",
                    code = "Ser_Order_Part_Save_InvalidSupplierID",
                    supplierID = supInput
                });

            var isTST = string.Equals(sup.SupplierCode, "TST", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(dto.OrderPartType, "TST", StringComparison.OrdinalIgnoreCase);
            var opType = isTST ? "TST" : "OTHER";

            if (isTST)
            {
                var dfCode = (dto.DeliveryFormCode ?? "").Trim().ToUpperInvariant();
                if (dfCode.Length == 0)
                    return Results.BadRequest(new { error = "Chưa chọn hình thức đặt hàng (DeliveryFormCode).", code = "Mst_DeliveryForm_CheckDB" });

                var dfActive = await db.MstDeliveryForms.AnyAsync(x => x.OrgId == t.OrgId && x.DeliveryFormCode.ToUpper() == dfCode && x.FlagActive == "1")
                    || await db.Masters.AnyAsync(m => m.OrgId == t.OrgId && m.Category == "DeliveryForm" && m.Code.ToUpper() == dfCode && m.Status == "1");
                if (!dfActive)
                    return Results.BadRequest(new { error = $"Hình thức đặt hàng {dfCode} không tồn tại hoặc ngừng hoạt động.", code = "Mst_DeliveryForm_CheckDB" });

                // Guard 6: TConst.DeliveryFormCode.BAOHANH == "2" ⇒ bắt buộc nhập VIN
                if (dfCode == "2" && string.IsNullOrWhiteSpace(dto.VIN))
                    return Results.BadRequest(new { error = "Hình thức Bảo hành VIN bắt buộc nhập!", code = "Ser_Order_Part_Save_InvalidVIN" });
            }

            // Guard 7: Dòng vật tư
            var rawLines = (dto.Lines ?? new()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if (rawLines.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Lưới thông tin vật tư trống",
                    code = "Ser_Order_Part_Save_Input_Ser_Order_PartDtlTblNotFound"
                });

            foreach (var l in rawLines)
            {
                if (l.QtyOrd <= 0)
                    return Results.BadRequest(new
                    {
                        error = "Số lượng đặt phải > 0",
                        code = "Ser_Order_Part_Save_Input_InvalidQtyOrd",
                        partCode = l.PartCode
                    });
                if (!string.IsNullOrEmpty(l.Remark) && l.Remark.Length > 1000)
                    return Results.BadRequest(new
                    {
                        error = "Ghi chú không được > 1000 ký tự",
                        code = "Ser_Order_Part_Save_Input_InvalidRemark",
                        partCode = l.PartCode
                    });
            }

            // Kiểm tra phân nhóm vật tư (PartTypeID == PartGroupID) & luật TypeCodeTST == "2" → QtyOrd == 1 (LIVE V20.2023.Release.V2)
            var partCodesCheck = rawLines.Select(l => l.PartCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var masterPartsCheck = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && partCodesCheck.Contains(p.PartCode.ToUpper()))
                .ToListAsync();
            var partByCodeCheck = masterPartsCheck.GroupBy(p => p.PartCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());
            var partTypesAll = await db.SerPartTypes.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var reqGroup = dto.PartGroupID!.Trim();
            var matchedPartType = partTypesAll.FirstOrDefault(x =>
                string.Equals(x.Id.ToString(), reqGroup, StringComparison.OrdinalIgnoreCase)
                || string.Equals(x.TypeCode ?? "", reqGroup, StringComparison.OrdinalIgnoreCase));
            var isTstType2 = isTST && (
                string.Equals((dto.DeliveryFormCode ?? "").Trim(), "2", StringComparison.OrdinalIgnoreCase)
                || string.Equals(matchedPartType?.TypeCode ?? "", "2", StringComparison.OrdinalIgnoreCase));

            foreach (var l in rawLines)
            {
                var pc = l.PartCode.Trim().ToUpperInvariant();
                if (partByCodeCheck.TryGetValue(pc, out var mpChk) && mpChk.PartTypeID.HasValue)
                {
                    var ptOfPart = partTypesAll.FirstOrDefault(x => x.Id == mpChk.PartTypeID.Value);
                    var matchById = string.Equals(mpChk.PartTypeID.Value.ToString(), reqGroup, StringComparison.OrdinalIgnoreCase);
                    var matchByCode = ptOfPart is not null && string.Equals(ptOfPart.TypeCode ?? "", reqGroup, StringComparison.OrdinalIgnoreCase);
                    var matchByMatchedId = matchedPartType is not null && mpChk.PartTypeID.Value == matchedPartType.Id;
                    if (!matchById && !matchByCode && !matchByMatchedId)
                    {
                        return Results.BadRequest(new
                        {
                            error = $"Mã vật tư '{pc}' không thuộc phân nhóm vật tư '{reqGroup}'!",
                            code = "Ser_Order_Part_Save_Input_InvalidPartGroup",
                            partCode = pc
                        });
                    }
                }
                if (isTstType2 && l.QtyOrd != 1m)
                {
                    return Results.BadRequest(new
                    {
                        error = $"Đơn hàng TST loại 2 (TypeCodeTST = 2) yêu cầu số lượng đặt = 1 (vật tư '{pc}' đang đặt {l.QtyOrd})!",
                        code = "Ser_Order_Part_Save_Input_InvalidQtyOrd",
                        partCode = pc
                    });
                }
            }

            var orderNo = existing?.OrderPartNo ?? (reqNo.Length > 0 ? reqNo : $"OP{(isTST ? "T" : "")}{now:yyMMddHHmmss}");
            var entity = existing ?? new OrderPart { OrgId = t.OrgId, OrderPartNo = orderNo, CreatedAt = now, CreateBy = who };

            entity.DealerCode = (dto.DealerCode ?? existing?.DealerCode ?? "").Trim();
            entity.SupplierID = string.IsNullOrWhiteSpace(sup.SupplierID) ? sup.SupplierCode : sup.SupplierID;
            entity.SupplierCode = sup.SupplierCode;
            entity.PartGroupID = dto.PartGroupID!.Trim();
            entity.DeliveryFormCode = (dto.DeliveryFormCode ?? "").Trim();
            entity.DeliveryLocationCode = (dto.DeliveryLocationCode ?? "").Trim();
            entity.EstimatedDeliverDate = dto.EstimatedDeliverDate;
            entity.VIN = ServiceModuleConst.StandardizeString(dto.VIN);
            entity.Remark = ServiceModuleConst.StandardizeString(dto.Remark);
            entity.OrderPartType = opType;
            entity.WarehouseCode = dto.WarehouseCode ?? existing?.WarehouseCode;
            entity.OrderPartStatus = "P";
            entity.SupplierStatus = "1";
            entity.LUDTime = now;
            entity.LUBy = who;
            entity.LogLUDateTime = now;
            entity.LogLUBy = who;

            if (existing is null)
            {
                db.OrderParts.Add(entity);
                await db.SaveChangesAsync();
            }
            else
            {
                var oldLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == existing.Id).ToListAsync();
                db.OrderPartLines.RemoveRange(oldLines);
                await db.SaveChangesAsync();
            }

            var partCodesUpper = rawLines.Select(l => l.PartCode.Trim().ToUpperInvariant()).Distinct().ToList();
            var masterParts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && partCodesUpper.Contains(p.PartCode.ToUpper()))
                .ToListAsync();
            var partByCode = masterParts.GroupBy(p => p.PartCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());

            var tstUnits = isTST
                ? (await db.TstExchangeUnits
                        .Where(u => u.OrgId == t.OrgId && partCodesUpper.Contains(u.TSTPartCode.ToUpper()) && u.FlagActive == "1")
                        .AsNoTracking().ToListAsync())
                    .GroupBy(u => u.TSTPartCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First())
                : new Dictionary<string, TstExchangeUnit>();

            var savedLines = new List<OrderPartLine>();
            foreach (var l in rawLines)
            {
                var pc = l.PartCode.Trim().ToUpperInvariant();
                partByCode.TryGetValue(pc, out var mp);
                tstUnits.TryGetValue(pc, out var tmeu);

                // Nguồn Ser_Order_Part_SaveX: ép QtyAppr = QtyOrd lúc lưu đơn mới tạo
                var qtyAppr = l.QtyOrd;
                var upBeforeDc = l.UPBeforeDc ?? l.Price ?? mp?.Price ?? 0m;
                var discountRate = l.DiscountRate ?? 0m;
                var vat = l.VAT ?? mp?.VAT ?? 10m;

                var line = new OrderPartLine
                {
                    OrgId = t.OrgId,
                    OrderPartId = entity.Id,
                    PartID = !string.IsNullOrWhiteSpace(l.PartID) ? l.PartID.Trim() : (mp?.PartID ?? mp?.Id.ToString() ?? pc),
                    PartCode = pc,
                    PartName = !string.IsNullOrWhiteSpace(l.PartName) ? l.PartName.Trim() : (mp?.PartName ?? pc),
                    Unit = !string.IsNullOrWhiteSpace(l.Unit) ? l.Unit.Trim() : mp?.Unit,
                    UnitStockIn = tmeu?.DMSUnit ?? mp?.Unit,
                    ExchangeRate = isTST ? (tmeu?.ExchangeRate ?? 1.0m) : 1.0m,
                    MinQuantity = l.MinQuantity ?? mp?.MinQuantity ?? 0m,
                    OrderQty = l.QtyOrd,
                    QtyAppr = qtyAppr,
                    Price = l.Price ?? mp?.Price ?? upBeforeDc,
                    UPBeforeDc = upBeforeDc,
                    DiscountRate = discountRate,
                    VAT = vat,
                    Remark = ServiceModuleConst.StandardizeString(l.Remark),
                    OrderPartStatusDtl = "P",
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                RecalcLine(line);
                db.OrderPartLines.Add(line);
                savedLines.Add(line);
            }

            RecalcHeaderTotals(entity, savedLines);
            await db.SaveChangesAsync();

            var (header, details) = await BuildOrderPartDetailPayloadAsync(db, t.OrgId, entity);
            return Results.Ok(new { saved = true, header, details });
        });

        // =========================================================================
        // 5. DUYỆT ĐƠN ĐẶT HÀNG NCC (FrmSer_Order_Part_Detail.btnApprove_Click → Ser_Order_Part_ApprX)
        //    BizCarSv.A.02.OrderPart.cs:2521-3237:
        //    - Guard OrderPart tồn tại & OrderPartStatus == "P"
        //    - Guard OrderSuppierNo != empty (Ser_Order_Part_Appr_InvalidOrderSuppierNo)
        //    - Guard RequestSuppierDate != empty && >= Today (Ser_Order_Part_Appr_InvalidRequestSuppierDate)
        //    - Guard ResponseSuppierDate != empty (Ser_Order_Part_Appr_InvalidRequestSuppierDate)
        //    - Guard Lines != empty (Ser_Order_Part_Appr_Input_Ser_Order_PartDtlTblNotFound)
        //    - Guard QtyAppr >= 0, QtyOrd >= QtyAppr (Ser_Order_Part_Appr_Input_InvalidQtyAppr),
        //            UPBeforeDc >= 0, DiscountRate in [0,100], Remark <= 1000
        //    - Công thức server-side: TPBeforeDc = QtyAppr*UPBeforeDc, UPAfterDc = UPBeforeDc*(1-DiscountRate/100),
        //            TPAfterDc = QtyAppr*UPAfterDc, ValVAT = TPAfterDc*(VAT/100), TPAfterVAT = TPAfterDc+ValVAT
        //    - Chuyển trạng thái theo đúng nguồn:
        //      + NCC khác TST (Ser_Order_Part_ApprX:2692-2693): OrderPartStatus = "F", SupplierStatus = "4",
        //        ghi đồng thời ApprDTime/ApprBy và FinishDTime/FinishBy!
        //      + NCC TST (Ser_Order_Part_ApprTST): kiểm SyncStatus (Ser_Order_Part_Appr_SentTST_SyncFail),
        //        chuyển OrderPartStatus = "A", SupplierStatus = "2".
        // =========================================================================
        g.MapPost("/order-parts/{no}/approve", async (string no, ModOrderPartApproveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo.ToUpper() == key);
            if (o is null)
            {
                return Results.NotFound(new
                {
                    error = $"Không tìm thấy đơn đặt hàng {key}.",
                    code = "Ser_Order_Part_CheckDB_Order_PartNotFound",
                    orderPartNo = key
                });
            }

            if (!string.Equals(o.OrderPartStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    error = "Trạng thái đơn hàng không hợp lệ — chỉ duyệt được đơn đang Mới tạo (P).",
                    code = "Ser_Order_Part_CheckDB_OrderPartStatusNotMatched",
                    orderPartStatus = o.OrderPartStatus
                });
            }

            var isTST = string.Equals(o.SupplierCode, "TST", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(o.OrderPartType, "TST", StringComparison.OrdinalIgnoreCase);

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (isTST)
            {
                var syncOk = string.IsNullOrWhiteSpace(dto.SyncStatus)
                             || string.Equals(dto.SyncStatus, "OK", StringComparison.OrdinalIgnoreCase);
                if (!syncOk)
                {
                    return Results.BadRequest(new
                    {
                        error = "Gửi đơn hàng sang TST/Bravo thất bại — đơn KHÔNG được duyệt.",
                        code = "Ser_Order_Part_Appr_SentTST_SyncFail",
                        syncStatus = dto.SyncStatus,
                        description = dto.SyncDescription
                    });
                }

                // Nguồn V20.2023.Release.V2 BizCarSv.A.02.OrderPart.cs:2944-2945, 3078-3091:
                // Duyệt TST set OrderPartStatus = "A", SupplierStatus = "1" (SS_1), KHÔNG update OrderPartStatusDtl = "A".
                o.OrderPartStatus = "A";
                o.SupplierStatus = "1";
                o.SentAt = now;
                o.ApprBy = who;
                o.SupplierLUDTime = now;
                o.LUDTime = now;
                o.LUBy = who;
                o.LogLUDateTime = now;
                o.LogLUBy = who;
                if (!string.IsNullOrWhiteSpace(dto.Remark)) o.Remark = ServiceModuleConst.StandardizeString(dto.Remark);

                await db.SaveChangesAsync();
                var (hdrTst, dtlTst) = await BuildOrderPartDetailPayloadAsync(db, t.OrgId, o);
                return Results.Ok(new { approved = true, mode = "TST", header = hdrTst, details = dtlTst });
            }

            // === Luồng duyệt NCC ngoài TST: Ser_Order_Part_ApprX (BizCarSv.A.02.OrderPart.cs:2594-3189) ===
            var orderSuppierNo = (dto.OrderSuppierNo ?? "").Trim();
            if (orderSuppierNo.Length == 0)
                return Results.BadRequest(new
                {
                    error = "Số đơn hàng NCC không được để trống",
                    code = "Ser_Order_Part_Appr_InvalidOrderSuppierNo"
                });

            if (dto.RequestSuppierDate is null)
                return Results.BadRequest(new
                {
                    error = "Ngày gửi NCC không được để trống",
                    code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate"
                });

            if (dto.RequestSuppierDate.Value.Date < DateTime.Today)
                return Results.BadRequest(new
                {
                    error = "Ngày gửi NCC >= ngày hiện tại",
                    code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate"
                });

            if (dto.ResponseSuppierDate is null)
                return Results.BadRequest(new
                {
                    error = "Ngày xác nhận không được để trống",
                    code = "Ser_Order_Part_Appr_InvalidRequestSuppierDate"
                });

            var existingLines = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && l.OrderPartId == o.Id).ToListAsync();
            if (dto.Lines is null || dto.Lines.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Lưới thông tin vật tư trống",
                    code = "Ser_Order_Part_Appr_Input_Ser_Order_PartDtlTblNotFound"
                });

            // Kiểm tra từng dòng đúng thứ tự nguồn (FrmSer_Order_Part_Detail.ValidatingEditor + Ser_Order_Part_ApprX:2863-2877)
            foreach (var dl in dto.Lines)
            {
                var lineMatch = FindLine(existingLines, dl.PartCode, dl.PartID);
                var qtyOrd = dl.QtyOrd ?? lineMatch?.OrderQty ?? 0m;
                var qtyAppr = dl.QtyAppr ?? lineMatch?.QtyAppr ?? qtyOrd;
                var upBeforeDc = dl.UPBeforeDc ?? lineMatch?.UPBeforeDc ?? 0m;
                var discRate = dl.DiscountRate ?? lineMatch?.DiscountRate ?? 0m;

                if (qtyAppr <= 0)
                    return Results.BadRequest(new
                    {
                        error = "Số lượng duyệt phải > 0",
                        code = "Ser_Order_Part_Appr_Input_InvalidQtyAppr",
                        partCode = dl.PartCode ?? lineMatch?.PartCode
                    });

                if (qtyOrd < qtyAppr)
                    return Results.BadRequest(new
                    {
                        error = "Số lượng đặt < Số lượng duyệt",
                        code = "Ser_Order_Part_Appr_Input_InvalidQtyAppr",
                        partCode = dl.PartCode ?? lineMatch?.PartCode,
                        qtyOrd,
                        qtyAppr
                    });

                if (upBeforeDc < 0)
                    return Results.BadRequest(new
                    {
                        error = "Đơn giá trước CK phải >= 0",
                        code = "Ser_Order_Part_Appr_Input_InvalidUPBeforeDc",
                        partCode = dl.PartCode ?? lineMatch?.PartCode
                    });

                if (discRate < 0 || discRate > 100)
                    return Results.BadRequest(new
                    {
                        error = "% chiết khấu (CK) phải >= 0 và <= 100",
                        code = "Ser_Order_Part_Appr_Input_InvalidDiscountRate",
                        partCode = dl.PartCode ?? lineMatch?.PartCode
                    });

                if (!string.IsNullOrEmpty(dl.Remark) && dl.Remark.Length > 1000)
                    return Results.BadRequest(new
                    {
                        error = "Ghi chú không được > 1000 ký tự",
                        code = "Ser_Order_Part_Appr_Input_InvalidRemark",
                        partCode = dl.PartCode ?? lineMatch?.PartCode
                    });
            }

            // Cập nhật từng dòng được tick chọn & xóa dòng không chọn (LIVE V20.2023.Release.V2: chỉ duyệt dòng được tick, set OrderPartStatusDtl = "A")
            var approvedLines = new List<OrderPartLine>();
            var approvedLineIds = new HashSet<long>();
            foreach (var dl in dto.Lines)
            {
                var line = FindLine(existingLines, dl.PartCode, dl.PartID);
                if (line is null) continue;

                if (dl.QtyAppr is not null) line.QtyAppr = dl.QtyAppr.Value;
                if (dl.UPBeforeDc is not null) line.UPBeforeDc = dl.UPBeforeDc.Value;
                if (dl.DiscountRate is not null) line.DiscountRate = dl.DiscountRate.Value;
                if (dl.VAT is not null) line.VAT = dl.VAT.Value;
                if (dl.Price is not null) line.Price = dl.Price.Value;
                if (dl.Remark is not null) line.Remark = ServiceModuleConst.StandardizeString(dl.Remark);
                line.OrderSuppierNo = orderSuppierNo;
                line.OrderPartStatusDtl = "A";
                line.LogLUDateTime = now;
                line.LogLUBy = who;
                RecalcLine(line);
                approvedLines.Add(line);
                approvedLineIds.Add(line.Id);
            }

            var unselectedLines = existingLines.Where(x => !approvedLineIds.Contains(x.Id)).ToList();
            if (unselectedLines.Count > 0)
            {
                db.OrderPartLines.RemoveRange(unselectedLines);
                existingLines = approvedLines;
            }

            // Cập nhật header theo đúng Ser_Order_Part_ApprX (dòng 2682-2697, 3026-3041)
            if (dto.EstimatedDeliverDate is not null) o.EstimatedDeliverDate = dto.EstimatedDeliverDate;
            o.RequestSuppierDate = dto.RequestSuppierDate;
            o.ResponseSuppierDate = dto.ResponseSuppierDate;
            o.OrderSuppierNo = orderSuppierNo;
            if (!string.IsNullOrWhiteSpace(dto.Remark)) o.Remark = ServiceModuleConst.StandardizeString(dto.Remark);
            o.OrderPartStatus = "F";      // TConst.OrderPartStatus.Finished (nguồn :2693)
            o.SupplierStatus = "4";       // TConst.SupplierStatus.SS_4 — Đã hoàn thiện (nguồn :2692)
            o.SentAt = now;               // ApprDTime
            o.ApprBy = who;
            o.FinishedAt = now;           // FinishDTime
            o.FinishBy = who;
            o.SupplierLUDTime = now;
            o.LUDTime = now;
            o.LUBy = who;
            o.LogLUDateTime = now;
            o.LogLUBy = who;

            RecalcHeaderTotals(o, existingLines);
            await db.SaveChangesAsync();

            var (header, details) = await BuildOrderPartDetailPayloadAsync(db, t.OrgId, o);
            return Results.Ok(new
            {
                approved = true,
                mode = "NON_TST",
                message = "Duyệt đơn đặt hàng NCC thành công.",
                header,
                details
            });
        });

        // =========================================================================
        // 6. TẠO PHIẾU NHẬP KHO TỪ CHI TIẾT ĐƠN ĐẶT HÀNG (FrmSer_Order_Part_Detail.btnTaoPNKho_Click)
        //    loaiNhapKho = "4", map Quantity = TotalQuantityRemainExchangeRate, Price = UPAfterDc,
        //    BeforeTax = UPBeforeDc, AfterTax = part_PriceAfterVAT, Description = Remark
        // =========================================================================
        g.MapPost("/order-parts/{no}/create-stockin", async (string no, ModOrderPartCreateStockInDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var o = await db.OrderParts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderPartNo.ToUpper() == key);
            if (o is null)
                return Results.NotFound(new
                {
                    error = $"Không tìm thấy đơn đặt hàng {key}.",
                    code = "Ser_Order_Part_CheckDB_Order_PartNotFound"
                });

            var selected = (dto.Lines ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.PartCode)).ToList();
            if (selected.Count == 0)
                return Results.BadRequest(new
                {
                    error = "Chưa chọn vật tư",
                    code = "Ser_Order_Part_Detail_NoPartSelected"
                });

            var (_, detailRows) = await BuildOrderPartDetailPayloadAsync(db, t.OrgId, o);
            if (detailRows.Count == 0)
                return Results.BadRequest(new { error = "Lưới thông tin vật tư trống" });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var stockInNo = $"SI{now:yyMMddHHmmssfff}";

            var stockIn = new PartStockIn
            {
                OrgId = t.OrgId,
                StockInNo = stockInNo,
                StockInDate = now,
                StockInType = "4", // loaiNhapKho = "4" trong FrmSer_Order_Part_Detail.cs:1402
                WarehouseCode = string.IsNullOrWhiteSpace(dto.WarehouseCode) ? (o.WarehouseCode ?? "KHO-CHINH") : dto.WarehouseCode.Trim(),
                Staff = who,
                Status = "1",      // TConst.Ser_Inv_StockIn: "1" = Mới tạo
                DealerCode = o.DealerCode,
                SupplierID = o.SupplierID ?? o.SupplierCode,
                OrderPartNo = o.OrderPartNo,
                FlagOrderNCC = "1",
                Description = string.IsNullOrWhiteSpace(dto.Description) ? $"Nhập kho từ đơn đặt hàng {o.OrderPartNo}" : dto.Description.Trim(),
                CreatedAt = now,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            // Kiểm tra toàn bộ dòng nhập kho trước khi ghi header: chặn qty <= 0 (FrmSer_Order_Part_Detail.cs:1380-1403)
            var preparedLines = new List<(ModOrderPartStockInLineDto Sel, OrderPartDetailRowProjection Detail, decimal Qty, decimal SafeRate)>();
            foreach (var sel in selected)
            {
                var pc = sel.PartCode.Trim().ToUpperInvariant();
                var d = detailRows.FirstOrDefault(x => string.Equals(x.PartCode, pc, StringComparison.OrdinalIgnoreCase));
                if (d is null) continue;
                var qty = sel.Quantity ?? d.TotalQuantityRemainExchangeRate ?? 0m;
                if (qty <= 0m)
                {
                    return Results.BadRequest(new
                    {
                        error = $"Số lượng nhập kho của vật tư '{d.PartCode}' phải > 0!",
                        code = "Ser_Order_Part_CreateStockIn_InvalidQuantity",
                        partCode = d.PartCode
                    });
                }
                var safeRate = (d.ExchangeRate ?? 1.0m) == 0m ? 1.0m : (d.ExchangeRate ?? 1.0m);
                preparedLines.Add((sel, d, qty, safeRate));
            }
            if (preparedLines.Count == 0)
                return Results.BadRequest(new { error = "Không tìm thấy vật tư hợp lệ trong đơn hàng!", code = "Ser_Order_Part_CreateStockIn_NoValidItem" });

            db.PartStockIns.Add(stockIn);
            await db.SaveChangesAsync();

            var createdLines = new List<object>();
            foreach (var (sel, d, qty, safeRate) in preparedLines)
            {
                var stockInPrice = Math.Round((d.UPAfterDc ?? 0m) / safeRate, 0, MidpointRounding.AwayFromZero);
                var line = new PartStockInLine
                {
                    OrgId = t.OrgId,
                    StockInId = stockIn.Id,
                    StockInNo = stockInNo,
                    DealerCode = o.DealerCode,
                    PartID = d.PartID,
                    PartCode = d.PartCode,
                    PartName = d.PartVieName,
                    Unit = string.IsNullOrWhiteSpace(d.PartUnitStockIn) ? d.PartUnit : d.PartUnitStockIn,
                    Quantity = qty,
                    Price = stockInPrice,
                    VAT = d.VAT ?? 0m,
                    BeforeTax = d.UPBeforeDc ?? 0m,
                    AfterTax = d.PartPriceAfterVAT ?? d.TPAfterVAT ?? 0m,
                    Description = sel.Remark ?? d.Remark,
                    LogLUDateTime = now,
                    LogLUBy = who
                };
                db.PartStockInLines.Add(line);
                createdLines.Add(new
                {
                    line.PartID,
                    line.PartCode,
                    line.PartName,
                    line.Unit,
                    line.Quantity,
                    line.Price,
                    line.VAT,
                    line.BeforeTax,
                    line.AfterTax,
                    line.Description
                });
            }

            if (createdLines.Count == 0)
            {
                db.PartStockIns.Remove(stockIn);
                await db.SaveChangesAsync();
                return Results.BadRequest(new { error = "Không tìm thấy vật tư khớp trong đơn hàng." });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created = true,
                stockInNo,
                stockInType = "4",
                status = "1",
                orderPartNo = o.OrderPartNo,
                supplierID = stockIn.SupplierID,
                lineCount = createdLines.Count,
                lines = createdLines
            });
        });

        // =========================================================================
        // 7. XUẤT DỮ LIỆU 2 SHEET MASTER + DETAIL (FrmSer_Order_PartMng.btnExport_Click)
        //    10 cột Master (InitTableExport) + 16 cột Detail (InitTableDtlExport)
        // =========================================================================
        g.MapGet("/order-parts/export", async (
            AppDbContext db, ITenantContext t,
            string? orderPartNo,
            string? orderSuppierNo,
            string? createDTimeFrom,
            string? createDTimeTo,
            string? supplierID,
            string? orderPartStatus,
            string? supplierStatus,
            string? partCodes) =>
        {
            var q = db.OrderParts.Where(o => o.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(orderPartNo)) q = q.Where(o => o.OrderPartNo.ToUpper().Contains(orderPartNo.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(orderSuppierNo)) q = q.Where(o => o.OrderSuppierNo != null && o.OrderSuppierNo.ToUpper().Contains(orderSuppierNo.Trim().ToUpperInvariant()));
            if (TryParseDate(createDTimeFrom, out var dFrom)) q = q.Where(o => o.CreatedAt >= dFrom.Date);
            if (TryParseDate(createDTimeTo, out var dTo)) q = q.Where(o => o.CreatedAt <= dTo.Date.AddDays(1).AddTicks(-1));
            if (!string.IsNullOrWhiteSpace(supplierID) && supplierID.Trim() != "0") q = q.Where(o => o.SupplierID == supplierID.Trim() || o.SupplierCode == supplierID.Trim());
            if (!string.IsNullOrWhiteSpace(orderPartStatus)) q = q.Where(o => o.OrderPartStatus == orderPartStatus.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(supplierStatus)) q = q.Where(o => o.SupplierStatus == supplierStatus.Trim());
            if (!string.IsNullOrWhiteSpace(partCodes))
            {
                var exactCodes = partCodes.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToUpperInvariant()).Distinct().ToList();
                if (exactCodes.Count > 0)
                {
                    var ids = await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && exactCodes.Contains(l.PartCode.ToUpper())).Select(l => l.OrderPartId).Distinct().ToListAsync();
                    q = q.Where(o => ids.Contains(o.Id));
                }
            }

            var orders = await q.OrderBy(o => o.OrderPartNo).AsNoTracking().ToListAsync();
            var suppliers = await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var orderIds = orders.Select(o => o.Id).ToList();
            var allLines = orderIds.Count == 0
                ? new List<OrderPartLine>()
                : await db.OrderPartLines.Where(l => l.OrgId == t.OrgId && orderIds.Contains(l.OrderPartId)).OrderBy(l => l.OrderPartId).ThenBy(l => l.Id).AsNoTracking().ToListAsync();
            var orderNoById = orders.ToDictionary(o => o.Id, o => o.OrderPartNo);

            var masterRows = orders.Select(o =>
            {
                var sup = FindSupplier(suppliers, o.SupplierID, o.SupplierCode);
                return new
                {
                    o.OrderPartNo,
                    o.OrderSuppierNo,
                    msp_SupplierName = sup?.SupplierName ?? o.SupplierCode,
                    createDate = o.CreatedAt.ToString("yyyy-MM-dd"),
                    requestSuppierDate = o.RequestSuppierDate?.ToString("yyyy-MM-dd") ?? "",
                    responseSuppierDate = o.ResponseSuppierDate?.ToString("yyyy-MM-dd") ?? "",
                    o.CreateBy,
                    orderPartStatusName = ServiceModuleConst.GetOrderPartStatusName(o.OrderPartStatus),
                    supplierStatusName = ServiceModuleConst.GetSupplierStatusName(o.SupplierStatus),
                    totalValOrderAfterVAT = o.TotalValOrderAfterVAT ?? 0m
                };
            }).ToList();

            var detailRows = allLines.Select(l => new
            {
                orderPartNo = orderNoById.TryGetValue(l.OrderPartId, out var noVal) ? noVal : "",
                part_PartCode = l.PartCode,
                part_VieName = l.PartName ?? l.PartCode,
                part_Unit = l.Unit ?? "",
                part_MinQuantity = l.MinQuantity ?? 0m,
                qtyOrd = l.OrderQty,
                qtyAppr = l.QtyAppr ?? 0m,
                remark = l.Remark ?? "",
                upBeforeDc = l.UPBeforeDc ?? 0m,
                tpBeforeDc = l.TPBeforeDc ?? 0m,
                discountRate = l.DiscountRate ?? 0m,
                upAfterDc = l.UPAfterDc ?? 0m,
                tpAfterDc = l.TPAfterDc ?? 0m,
                vat = l.VAT ?? 0m,
                valVAT = l.ValVAT ?? 0m,
                tpAfterVAT = l.TPAfterVAT ?? 0m
            }).ToList();

            return Results.Ok(new
            {
                fileName = $"Ser_Order_Part_{DateTime.Now:yyyyMMdd.HHmmss.fff}.xls",
                masterCount = masterRows.Count,
                detailCount = detailRows.Count,
                master = masterRows,
                detail = detailRows
            });
        });

        // =========================================================================
        // 8. QUẢN LÝ PHIẾU TIẾP NHẬN / GIAO XE HTC (FrmSerReceptionFMngHTC.cs → Ser_ReceptionF_Get_New20180921)
        //    Đủ 31 cột (11 cột lưới + 20 cột chi tiết báo cáo)
        // =========================================================================
        g.MapGet("/receptions-htc", async (
            AppDbContext db, ITenantContext t,
            string? createdDateTimeFrom,
            string? createdDateTimeTo,
            string? plateNo,
            string? cusName,
            string? receptionFStatus,
            string? dealerCode,
            string? receptionFNo) =>
        {
            var q = db.Receptions.Where(r => r.OrgId == t.OrgId);

            if (!string.IsNullOrWhiteSpace(receptionFNo))
            {
                var k = receptionFNo.Trim().ToUpperInvariant();
                q = q.Where(r => r.ReceptionFNo.ToUpper() == k);
            }
            if (TryParseDate(createdDateTimeFrom, out var dFrom))
            {
                q = q.Where(r => r.CreatedDateTime >= dFrom.Date);
            }
            if (TryParseDate(createdDateTimeTo, out var dTo))
            {
                q = q.Where(r => r.CreatedDateTime <= dTo.Date.AddDays(1).AddTicks(-1));
            }
            if (!string.IsNullOrWhiteSpace(receptionFStatus))
            {
                var st = receptionFStatus.Trim().ToUpperInvariant();
                q = q.Where(r => r.ReceptionFStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim();
                q = q.Where(r => r.DealerCode == dl);
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = plateNo.Trim().ToUpperInvariant();
                q = q.Where(r => r.PlateNo.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToUpperInvariant();
                q = q.Where(r => r.CusName != null && r.CusName.ToUpper().Contains(cn));
            }

            // SQL nguồn BizCarSv.Tab.cs:7678: ORDER BY serrf.ReceptionFNo DESC
            var rows = await q.OrderByDescending(r => r.ReceptionFNo).Take(500).AsNoTracking().ToListAsync();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var tradeMarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.ProvinceCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());
            var districts = (await db.MstDistricts.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => $"{d.ProvinceCode}|{d.DistrictCode}".ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());

            var recNos = rows.Select(r => r.ReceptionFNo).ToList();
            var roByReception = recNos.Count == 0
                ? new Dictionary<string, string>()
                : (await db.RepairOrders
                        .Where(x => x.OrgId == t.OrgId && x.ReceptionFNo != null && recNos.Contains(x.ReceptionFNo))
                        .OrderByDescending(x => x.CreatedAt)
                        .Select(x => new { x.ReceptionFNo, x.RONo })
                        .ToListAsync())
                    .GroupBy(x => x.ReceptionFNo!)
                    .ToDictionary(gg => gg.Key, gg => gg.First().RONo);

            var idx = 0;
            var items = rows.Select(r =>
            {
                idx++;
                var car = FindCar(cars, r.CarID, r.PlateNo, r.DealerCode);
                var cus = FindCustomer(customers, r.CusID ?? car?.CusID, r.DealerCode);
                var mdl = car?.ModelCode == null ? null : models.FirstOrDefault(m =>
                    string.Equals(m.ModelID, car.ModelCode, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(m.ModelCode, car.ModelCode, StringComparison.OrdinalIgnoreCase));
                var tm = car?.TradeMark == null ? null : tradeMarks.FirstOrDefault(x =>
                    string.Equals(x.TradeMarkCode, car.TradeMark, StringComparison.OrdinalIgnoreCase));
                Dealer? dlObj = null;
                if (!string.IsNullOrWhiteSpace(r.DealerCode))
                    dealers.TryGetValue(r.DealerCode.ToUpperInvariant(), out dlObj);

                MstProvince? prov = null;
                MstDistrict? dist = null;
                if (!string.IsNullOrWhiteSpace(cus?.ProvinceCode))
                {
                    provinces.TryGetValue(cus.ProvinceCode.ToUpperInvariant(), out prov);
                    if (!string.IsNullOrWhiteSpace(cus.DistrictCode))
                        districts.TryGetValue($"{cus.ProvinceCode}|{cus.DistrictCode}".ToUpperInvariant(), out dist);
                }

                var roNo = roByReception.TryGetValue(r.ReceptionFNo, out var latestRo) ? latestRo : r.RONO;
                var cusTel = cus?.Tel ?? "";
                var cusMobile = cus?.Mobile ?? car?.CusMobile ?? "";
                var cusPhoneNo = ServiceModuleConst.CombineCusPhone(cusTel, cusMobile, r.CusPhoneNo);

                return new
                {
                    index = idx,
                    r.ReceptionFNo,
                    r.CreatedDateTime,
                    r.DeliveryDateTime,
                    plateNo = !string.IsNullOrWhiteSpace(car?.PlateNo) ? car.PlateNo : r.PlateNo,
                    modelName = mdl?.ModelName ?? r.ModelName ?? car?.ModelCode ?? "",
                    cusName = cus?.CusName ?? r.CusName ?? car?.CusName ?? "",
                    ownerName = cus?.CusName ?? r.CusName ?? car?.CusName ?? "",
                    cusAddress = cus?.Address ?? r.CusAddress ?? "",
                    cusTel,
                    cusMobile,
                    cusPhoneNo,
                    r.CusRequest,
                    rono = roNo ?? "",
                    r.ReceptionFStatus,
                    receptionFStatusName = ServiceModuleConst.GetReceptionFStatusName(r.ReceptionFStatus),
                    r.DealerCode,
                    mstd_DealerCode = dlObj?.DealerCode ?? r.DealerCode ?? "",
                    mstd_DealerName = dlObj?.DealerName ?? r.DealerCode ?? "",
                    // Thông tin xe mở rộng từ Ser_ReceptionF_GetX_New20180921 (dòng 7739-7778)
                    r.CarID,
                    r.CusID,
                    frameNo = car?.FrameNo ?? "",
                    engineNo = car?.EngineNo ?? "",
                    colorCode = car?.ColorCode ?? "",
                    productYear = car?.ProductYear,
                    tradeMarkCode = car?.TradeMark ?? "",
                    tradeMarkName = tm?.TradeMarkName ?? "",
                    memberCarID = car?.MemberCarID ?? "",
                    r.Km,
                    r.FuelLevel,
                    r.LevelOfInspection,
                    r.BodyPaintFilePath,
                    r.AppStatus,
                    r.BackRepairStatus,
                    r.WarrantlyStatus,
                    r.InsuaranceStatus,
                    r.Remark,
                    r.RemarkErrOrther,
                    r.AppNo,
                    r.CardNo,
                    r.MemberNo,
                    r.CardType,
                    r.CreatedBy,
                    r.DeliveryBy,
                    mp_ProvinceCode = prov?.ProvinceCode ?? cus?.ProvinceCode ?? "",
                    mp_ProvinceName = prov?.ProvinceName ?? "",
                    md_DistrictCode = dist?.DistrictCode ?? cus?.DistrictCode ?? "",
                    md_DistrictName = dist?.DistrictName ?? ""
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount = items.Count,
                count = items.Count,
                pendingCount = items.Count(x => x.ReceptionFStatus == "P"),
                deliveredCount = items.Count(x => x.ReceptionFStatus == "A"),
                items
            });
        });

        // =========================================================================
        // 9. CHI TIẾT & MẪU IN PHIẾU TIẾP NHẬN / GIAO XE (FrmSerReceptionFMngHTC.btnDetail_Click)
        //    Trả đủ 65 tham số REPORT_RECEPTIONF: thông tin phiếu + 24 hạng mục A..E + 5 ảnh chữ ký/vỏ xe
        // =========================================================================
        g.MapGet("/receptions-htc/{no}/report", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var r = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == key);
            if (r is null)
                return Results.NotFound(new
                {
                    error = $"Không tìm thấy phiếu tiếp nhận {key}.",
                    code = "Ser_ReceptionF_NotFound",
                    receptionFNo = key
                });

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var customers = await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var car = FindCar(cars, r.CarID, r.PlateNo, r.DealerCode);
            var cus = FindCustomer(customers, r.CusID ?? car?.CusID, r.DealerCode);
            var dealer = string.IsNullOrWhiteSpace(r.DealerCode)
                ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == r.DealerCode);

            var dtlRows = await db.ReceptionFDtls
                .Where(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == key)
                .AsNoTracking().ToListAsync();
            var attachRows = await db.ReceptionFAttachFiles
                .Where(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == key)
                .OrderBy(x => x.Id)
                .AsNoTracking().ToListAsync();
            var auditMstMap = (await db.ReceptionFAuditMsts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.ReceptionFAudCode.ToUpperInvariant())
                .ToDictionary(gg => gg.Key, gg => gg.First().ReceptionFAudName);

            var dtlByCode = dtlRows
                .GroupBy(x => x.ReceptionFAudCode.ToUpperInvariant())
                .ToDictionary(gg => gg.Key, gg => gg.First());

            // Đúng 24 hạng mục kiểm tra cố định của FrmSerReceptionFMngHTC.btnDetail_Click (dòng 311-390)
            var auditItems = ServiceModuleConst.ReceptionAuditChecklist.Select(spec =>
            {
                dtlByCode.TryGetValue(spec.AudCode.ToUpperInvariant(), out var row);
                var name = auditMstMap.TryGetValue(spec.AudCode.ToUpperInvariant(), out var nm) && !string.IsNullOrWhiteSpace(nm)
                    ? nm
                    : spec.DefaultName;
                return new
                {
                    spec.SectionCode,
                    spec.SectionName,
                    receptionFAudCode = spec.AudCode,
                    receptionFAudType = spec.AudType,
                    receptionFAudName = name,
                    receptionAudStatus = row?.ReceptionAudStatus ?? "",
                    deliveryAudStatus = row?.DeliveryAudStatus ?? "",
                    receptionFStatusDtl = row?.ReceptionFStatusDtl ?? "",
                    remark = row?.Remark ?? ""
                };
            }).ToList();

            string GetAttachPath(string type) =>
                attachRows.FirstOrDefault(a => string.Equals(a.ReceptionFileType, type, StringComparison.OrdinalIgnoreCase))?.ReceptionFilePath ?? "";

            var images = new
            {
                BODYPAINT = r.BodyPaintFilePath ?? "",
                RSIGNCUS = GetAttachPath("R_SIGNCUS"),
                RSIGNCVDV = GetAttachPath("R_SIGNCVDV"),
                DSIGNCUS = GetAttachPath("D_SIGNCUS"),
                DSIGNCVDV = GetAttachPath("D_SIGNCVDV")
            };

            var cusPhoneNo = ServiceModuleConst.CombineCusPhone(cus?.Tel, cus?.Mobile ?? car?.CusMobile, r.CusPhoneNo);

            return Results.Ok(new
            {
                header = new
                {
                    r.ReceptionFNo,
                    r.DealerCode,
                    mstd_DealerName = dealer?.DealerName ?? r.DealerCode ?? "",
                    cusName = cus?.CusName ?? r.CusName ?? car?.CusName ?? "",
                    cusAddress = cus?.Address ?? r.CusAddress ?? "",
                    cusTel = cus?.Tel ?? "",
                    cusMobile = cus?.Mobile ?? car?.CusMobile ?? "",
                    cusPhoneNo,
                    receptionDTime = r.CreatedDateTime,
                    deliveryDTime = r.DeliveryDateTime,
                    modelName = r.ModelName ?? car?.ModelCode ?? "",
                    plateNo = !string.IsNullOrWhiteSpace(car?.PlateNo) ? car.PlateNo : r.PlateNo,
                    km = r.Km,
                    vin = car?.FrameNo ?? "",
                    r.FuelLevel,
                    r.LevelOfInspection,
                    r.BodyPaintFilePath,
                    r.AppStatus,
                    r.BackRepairStatus,
                    r.WarrantlyStatus,
                    r.InsuaranceStatus,
                    r.CusRequest,
                    r.Remark,
                    r.RONO,
                    r.ReceptionFStatus,
                    receptionFStatusName = ServiceModuleConst.GetReceptionFStatusName(r.ReceptionFStatus),
                    r.CreatedBy,
                    r.DeliveryBy
                },
                auditItems,
                images,
                attachFiles = attachRows.Select(f => new
                {
                    f.FileIndex,
                    f.ReceptionFileType,
                    f.ReceptionFilePath,
                    f.ReceptionFileName,
                    f.Remark
                })
            });
        });

        // =========================================================================
        // 10. TIẾP NHẬN XE & GIAO XE (ROUND-TRIP CHO FrmSerReceptionFMngHTC)
        //     Giữ nguyên toàn bộ guard nguồn: Mst_Dealer_CheckDB, CheckExistCarID,
        //     Ser_ReceptionF_CheckInput_InvalidLevelOfInspection, Ser_ReceptionF_CheckDB_StatusNotMatched
        // =========================================================================
        g.MapPost("/receptions-htc", async (ModReceptionCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var no = string.IsNullOrWhiteSpace(dto.ReceptionFNo)
                ? $"RCP{now:yyMMddHHmmss}"
                : dto.ReceptionFNo.Trim().ToUpperInvariant();

            if (await db.Receptions.AnyAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == no))
                return Results.BadRequest(new { error = $"Phiếu tiếp nhận {no} đã tồn tại.", code = "Ser_ReceptionF_DuplicateNo", receptionFNo = no });

            var dealerCode = (dto.DealerCode ?? "").Trim();
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            if (dealer is null || (dealer.Status != "1" && dealer.FlagActive != "1"))
                return Results.BadRequest(new
                {
                    error = $"Đại lý '{dealerCode}' không tồn tại hoặc ngừng hoạt động.",
                    code = "Mst_Dealer_CheckDB",
                    dealerCode
                });

            var carId = (dto.CarID ?? "").Trim();
            var car = carId.Length == 0
                ? null
                : await db.ServiceCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && (x.CarID == carId || x.FrameNo == carId));
            if (car is null)
                return Results.BadRequest(new
                {
                    error = $"Xe '{carId}' không tồn tại trong Ser_Car.",
                    code = "CheckExistCarID",
                    carID = carId
                });

            var lvl = (dto.LevelOfInspection ?? "").Trim();
            if (lvl is not ("1" or "2" or "3"))
                return Results.BadRequest(new
                {
                    error = "Cấp kiểm tra phải là 1, 2 hoặc 3.",
                    code = "Ser_ReceptionF_CheckInput_InvalidLevelOfInspection",
                    levelOfInspection = lvl
                });

            decimal km = decimal.TryParse((dto.Km ?? "").Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsedKm) ? parsedKm : 0m;

            var rec = new Reception
            {
                OrgId = t.OrgId,
                ReceptionFNo = no,
                DealerCode = dealerCode,
                CusID = string.IsNullOrWhiteSpace(dto.CusID) ? car.CusID : dto.CusID.Trim(),
                CarID = car.CarID ?? carId,
                PlateNo = (string.IsNullOrWhiteSpace(dto.PlateNo) ? (car.PlateNo ?? "") : dto.PlateNo).Trim().ToUpperInvariant(),
                ModelName = string.IsNullOrWhiteSpace(dto.ModelName) ? car.ModelCode : dto.ModelName.Trim(),
                CusName = string.IsNullOrWhiteSpace(dto.CusName) ? car.CusName : dto.CusName.Trim(),
                CusAddress = dto.CusAddress?.Trim(),
                CusPhoneNo = string.IsNullOrWhiteSpace(dto.CusPhoneNo) ? car.CusMobile : dto.CusPhoneNo.Trim(),
                Km = km,
                FuelLevel = (dto.FuelLevel ?? "").Trim(),
                LevelOfInspection = lvl,
                AppStatus = ServiceModuleConst.StandardizeFlag(dto.AppStatus),
                BackRepairStatus = ServiceModuleConst.StandardizeFlag(dto.BackRepairStatus),
                WarrantlyStatus = ServiceModuleConst.StandardizeFlag(dto.WarrantlyStatus),
                InsuaranceStatus = ServiceModuleConst.StandardizeFlag(dto.InsuaranceStatus),
                CusRequest = (dto.CusRequest ?? "").Trim(),
                BodyPaintFilePath = (dto.BodyPaintFilePath ?? "").Trim(),
                Remark = (dto.Remark ?? "").Trim(),
                RemarkErrOrther = dto.RemarkErrOrther?.Trim(),
                AppNo = string.IsNullOrWhiteSpace(dto.AppNo) ? null : dto.AppNo.Trim(),
                CardNo = dto.CardNo,
                MemberNo = dto.MemberNo,
                CardType = dto.CardType,
                ReceptionFStatus = "P",
                CreatedDateTime = now,
                CreatedBy = who,
                LUDateTime = now,
                LUBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.Receptions.Add(rec);

            foreach (var d in dto.Ser_ReceptionFDtl ?? new())
            {
                if (string.IsNullOrWhiteSpace(d.ReceptionFAudCode)) continue;
                db.ReceptionFDtls.Add(new ReceptionFDtl
                {
                    OrgId = t.OrgId,
                    ReceptionFNo = no,
                    ReceptionFAudCode = d.ReceptionFAudCode.Trim().ToUpperInvariant(),
                    ReceptionFAudType = (d.ReceptionFAudType ?? d.ReceptionFAudCode.Split('.')[0]).Trim().ToUpperInvariant(),
                    ReceptionAudStatus = ServiceModuleConst.StandardizeFlag(d.ReceptionAudStatus),
                    DeliveryAudStatus = null,
                    ReceptionFStatusDtl = "P",
                    Remark = d.Remark,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            foreach (var f in dto.Ser_ReceptionFAttachFile ?? new())
            {
                if (string.IsNullOrWhiteSpace(f.ReceptionFileType)) continue;
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId,
                    ReceptionFNo = no,
                    FileIndex = (f.FileIndex ?? "1").Trim().ToUpperInvariant(),
                    ReceptionFileType = f.ReceptionFileType.Trim().ToUpperInvariant(),
                    ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName,
                    Remark = f.Remark,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                created = true,
                rec.ReceptionFNo,
                rec.DealerCode,
                rec.PlateNo,
                rec.ReceptionFStatus,
                receptionFStatusName = ServiceModuleConst.GetReceptionFStatusName(rec.ReceptionFStatus),
                rec.LevelOfInspection,
                rec.Km
            });
        });

        g.MapPost("/receptions-htc/{no}/deliver", async (string no, ModReceptionDeliverDto? dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var key = no.Trim().ToUpperInvariant();
            var rec = await db.Receptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == key);
            if (rec is null)
                return Results.NotFound(new { error = $"Không tìm thấy phiếu tiếp nhận {key}.", code = "Ser_ReceptionF_NotFound" });

            if (!string.Equals(rec.ReceptionFStatus, "P", StringComparison.OrdinalIgnoreCase))
                return Results.BadRequest(new
                {
                    error = "Chỉ giao xe cho phiếu đang Tiếp nhận (P).",
                    code = "Ser_ReceptionF_CheckDB_StatusNotMatched",
                    receptionFStatus = rec.ReceptionFStatus
                });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            rec.ReceptionFStatus = "A";
            rec.DeliveryDateTime = now;
            rec.DeliveryBy = who;
            if (!string.IsNullOrWhiteSpace(dto?.BodyPaintFilePath)) rec.BodyPaintFilePath = dto.BodyPaintFilePath.Trim();
            if (dto?.Remark is not null) rec.Remark = dto.Remark.Trim();
            rec.LUDateTime = now;
            rec.LUBy = who;
            rec.LogLUDateTime = now;
            rec.LogLUBy = who;

            var existingDtls = await db.ReceptionFDtls.Where(x => x.OrgId == t.OrgId && x.ReceptionFNo.ToUpper() == key).ToListAsync();
            var dtlUpdated = 0;
            foreach (var d in dto?.Ser_ReceptionFDtl ?? new())
            {
                if (string.IsNullOrWhiteSpace(d.ReceptionFAudCode)) continue;
                var code = d.ReceptionFAudCode.Trim().ToUpperInvariant();
                var matches = existingDtls.Where(x => x.ReceptionFAudCode.Equals(code, StringComparison.OrdinalIgnoreCase)).ToList();
                if (matches.Count > 0)
                {
                    foreach (var m in matches)
                    {
                        m.DeliveryAudStatus = ServiceModuleConst.StandardizeFlag(d.DeliveryAudStatus);
                        m.ReceptionFStatusDtl = "A";
                        if (d.Remark is not null) m.Remark = d.Remark;
                        m.LogLUDateTime = now;
                        m.LogLUBy = who;
                        dtlUpdated++;
                    }
                }
                else
                {
                    db.ReceptionFDtls.Add(new ReceptionFDtl
                    {
                        OrgId = t.OrgId,
                        ReceptionFNo = rec.ReceptionFNo,
                        ReceptionFAudCode = code,
                        ReceptionFAudType = (d.ReceptionFAudType ?? code.Split('.')[0]).Trim().ToUpperInvariant(),
                        ReceptionAudStatus = "0",
                        DeliveryAudStatus = ServiceModuleConst.StandardizeFlag(d.DeliveryAudStatus),
                        ReceptionFStatusDtl = "A",
                        Remark = d.Remark,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                    dtlUpdated++;
                }
            }

            foreach (var f in dto?.Ser_ReceptionFAttachFile ?? new())
            {
                if (string.IsNullOrWhiteSpace(f.ReceptionFileType)) continue;
                db.ReceptionFAttachFiles.Add(new ReceptionFAttachFile
                {
                    OrgId = t.OrgId,
                    ReceptionFNo = rec.ReceptionFNo,
                    FileIndex = (f.FileIndex ?? "1").Trim().ToUpperInvariant(),
                    ReceptionFileType = f.ReceptionFileType.Trim().ToUpperInvariant(),
                    ReceptionFilePath = f.ReceptionFilePath,
                    ReceptionFileName = f.ReceptionFileName,
                    Remark = f.Remark,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                delivered = true,
                rec.ReceptionFNo,
                rec.ReceptionFStatus,
                receptionFStatusName = ServiceModuleConst.GetReceptionFStatusName(rec.ReceptionFStatus),
                rec.DeliveryDateTime,
                rec.DeliveryBy,
                dtlUpdated
            });
        });

        // Wave 2: FrmSer_OrderComplain_Detail, FrmWarrantyReportHTCSearch,
        //         FrmWarrantyReportHTCView_CKD, FrmWarrantyReportHTCView_HTMV
        app.MapModuleServiceWave2();

        // Wave 3: 10 màn FrmSer* (AssignmentWorkEngineerList, ServiceStatus, ServiceHistory,
        //         Services, ServiceSearch, ServiceTypeSearch/Modify, OrderPart_SearchPart,
        //         SupplierPaymentMng, SupplierPayment_Part_Search)
        app.MapModuleServiceWave3();

        // Wave 4: 10 màn FrmSer* (OrderComplainMng, CampaignMarketingMng/Detail/DealerMng/DealerDetail,
        //         InventoryAccStockIn/Out01, FilePathVideoSearch, ModelAudImageSearch, ServiceReportListReport)
        app.MapModuleServiceWave4();

        // Wave 5: 10 màn Service (Technical_LibraryDetail, StatusService, StatusServiceAdmin,
        //         ROSearchInfo, StockOutOrder_SerROSearch, Support_Ser_App, PartSearchInfo_HTC,
        //         Rpt_InventoryBalance_StationInvQtyMin, Report_KPI, Report_KPI_RealHTC)
        app.MapServiceWave5Endpoints();

        // Wave 6: 12 màn Service (DealerHistoryShareDisplay, OnlyCarSearchPublic, SharePartHTC,
        //         PartInvSearch, ParamInventory, GroupRepairSearch, ReportInOutStockHTC,
        //         Rpt_InventoryBalance_GroupByPartHTC, ChartWarrantyArea/Model/Month, ListDealerUpdate)
        app.MapServiceWave6Endpoints();

        // Wave 6 FINAL: 6 màn Service cuối cùng (InvReportListReport, ReportCountCus_OnlyHTC,
        //               ReportCountCus_ToHTC, ReportROStatistic_Part, ReportWarranty_XeLuuKho, RptCarWarrantyInformation)
        app.MapServiceWave6FinalEndpoints();
    }

    // =========================================================================
    // HELPERS NỘI BỘ
    // =========================================================================

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
            || DateTime.TryParse(s.Trim(), out dt);
    }

    private static SerMstSupplier? FindSupplier(List<SerMstSupplier> list, string? supplierId, string? supplierCode)
    {
        var sid = (supplierId ?? "").Trim();
        var sc = (supplierCode ?? "").Trim();
        if (sid.Length > 0)
        {
            var byId = list.FirstOrDefault(s =>
                string.Equals(s.SupplierID, sid, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.SupplierCode, sid, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }
        if (sc.Length > 0)
        {
            return list.FirstOrDefault(s =>
                string.Equals(s.SupplierCode, sc, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s.SupplierID, sc, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static OrderPartLine? FindLine(List<OrderPartLine> lines, string? partCode, string? partId)
    {
        var pc = (partCode ?? "").Trim();
        if (pc.Length > 0)
        {
            var m = lines.FirstOrDefault(l => string.Equals(l.PartCode, pc, StringComparison.OrdinalIgnoreCase));
            if (m is not null) return m;
        }
        var pid = (partId ?? "").Trim();
        if (pid.Length > 0)
        {
            return lines.FirstOrDefault(l => string.Equals(l.PartID, pid, StringComparison.OrdinalIgnoreCase));
        }
        return null;
    }

    private static ServiceCar? FindCar(List<ServiceCar> cars, string? carId, string? plateNo, string? dealerCode)
    {
        var cid = (carId ?? "").Trim();
        if (cid.Length > 0)
        {
            var exact = cars.FirstOrDefault(c =>
                (string.Equals(c.CarID, cid, StringComparison.OrdinalIgnoreCase) || string.Equals(c.FrameNo, cid, StringComparison.OrdinalIgnoreCase))
                && (string.IsNullOrWhiteSpace(dealerCode) || string.Equals(c.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase)));
            if (exact is not null) return exact;
            var any = cars.FirstOrDefault(c =>
                string.Equals(c.CarID, cid, StringComparison.OrdinalIgnoreCase) || string.Equals(c.FrameNo, cid, StringComparison.OrdinalIgnoreCase));
            if (any is not null) return any;
        }
        var pl = (plateNo ?? "").Trim();
        if (pl.Length > 0)
            return cars.FirstOrDefault(c => string.Equals(c.PlateNo, pl, StringComparison.OrdinalIgnoreCase));
        return null;
    }

    private static ServiceCustomer? FindCustomer(List<ServiceCustomer> customers, string? cusId, string? dealerCode)
    {
        var cid = (cusId ?? "").Trim();
        if (cid.Length == 0) return null;
        var exact = customers.FirstOrDefault(c =>
            string.Equals(c.CusCode, cid, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(dealerCode) || string.Equals(c.DealerCode, dealerCode, StringComparison.OrdinalIgnoreCase)));
        return exact ?? customers.FirstOrDefault(c => string.Equals(c.CusCode, cid, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Công thức thành tiền dòng 1:1 từ FrmSer_Order_Part_Detail.UpdateRowData (dòng 1058-1075)
    /// và SQL Ser_Order_Part_ApprX (BizCarSv.A.02.OrderPart.cs:3153-3161):
    /// mọi thành tiền đều nhân theo QtyAppr (KHÔNG nhân theo QtyOrd).
    /// </summary>
    private static void RecalcLine(OrderPartLine l)
    {
        var qtyAppr = l.QtyAppr ?? 0m;
        var upBeforeDc = l.UPBeforeDc ?? 0m;
        var disc = l.DiscountRate ?? 0m;
        var vat = l.VAT ?? 0m;

        l.TPBeforeDc = qtyAppr * upBeforeDc;
        l.UPAfterDc = upBeforeDc * (1m - disc / 100m);
        l.TPAfterDc = qtyAppr * l.UPAfterDc.Value;
        l.ValVAT = l.TPAfterDc.Value * (vat / 100m);
        l.TPAfterVAT = l.TPAfterDc.Value + l.ValVAT.Value;
    }

    private static void RecalcHeaderTotals(OrderPart o, List<OrderPartLine> lines)
    {
        o.TotalValOrderBeforeDc = lines.Sum(x => x.TPBeforeDc ?? 0m);
        o.TotalValOrderAfterDc = lines.Sum(x => x.TPAfterDc ?? 0m);
        o.TotalValOrderAfterVAT = lines.Sum(x => x.TPAfterVAT ?? 0m);
    }

    private sealed record OrderPartDetailRowProjection(
        int Index,
        string OrderPartNo,
        string PartID,
        string PartCode,
        string PartVieName,
        string PartUnit,
        string PartUnitStockIn,
        decimal PartMinQuantity,
        decimal PartVAT,
        decimal PartQuantity,
        decimal PartPrice,
        decimal PartCost,
        decimal? PartPriceAfterVAT,
        decimal QtyOrd,
        decimal QtyAppr,
        string Remark,
        decimal Price,
        decimal? UPBeforeDc,
        decimal? TPBeforeDc,
        decimal? DiscountRate,
        decimal? UPAfterDc,
        decimal? TPAfterDc,
        decimal? VAT,
        decimal? ValVAT,
        decimal? TPAfterVAT,
        string OrderPartStatusDtl,
        decimal? ExchangeRate,
        decimal? TotalQuantityIn,
        decimal? TotalQuantityInExchangeRate,
        decimal? TotalQuantityRemain,
        decimal? TotalQuantityRemainExchangeRate,
        DateTime? StockInDateLastest,
        DateTime? StockInDateMaxFinished,
        DateTime? LogLUDateTime,
        string? LogLUBy
    );

    private static async Task<(object Header, List<OrderPartDetailRowProjection> Details)> BuildOrderPartDetailPayloadAsync(
        AppDbContext db, Guid orgId, OrderPart o)
    {
        var suppliers = await db.SerMstSuppliers.Where(s => s.OrgId == orgId).AsNoTracking().ToListAsync();
        var sup = FindSupplier(suppliers, o.SupplierID, o.SupplierCode);
        var mspCode = sup?.SupplierCode ?? o.SupplierCode;
        var mspName = sup?.SupplierName ?? o.SupplierCode;
        var mspId = sup?.SupplierID ?? o.SupplierID ?? o.SupplierCode;
        var isTST = string.Equals(mspCode, "TST", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(o.OrderPartType, "TST", StringComparison.OrdinalIgnoreCase);
        var opType = !string.IsNullOrWhiteSpace(o.OrderPartType) ? o.OrderPartType.Trim().ToUpperInvariant() : (isTST ? "TST" : "OTHER");

        var lineRows = await db.OrderPartLines
            .Where(l => l.OrgId == orgId && l.OrderPartId == o.Id)
            .OrderBy(l => l.Id)
            .AsNoTracking().ToListAsync();

        var partCodes = lineRows.Select(l => l.PartCode.ToUpperInvariant()).Distinct().ToList();
        var partByCode = partCodes.Count == 0
            ? new Dictionary<string, ServicePart>()
            : (await db.ServiceParts.Where(p => p.OrgId == orgId && partCodes.Contains(p.PartCode.ToUpper())).ToListAsync())
                .GroupBy(p => p.PartCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());

        var tmeuByCode = partCodes.Count == 0
            ? new Dictionary<string, TstExchangeUnit>()
            : (await db.TstExchangeUnits.Where(u => u.OrgId == orgId && partCodes.Contains(u.TSTPartCode.ToUpper()) && u.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(u => u.TSTPartCode.ToUpperInvariant()).ToDictionary(gg => gg.Key, gg => gg.First());

        // Tính Band 2 (Thông tin hàng về kho) trực tiếp từ Ser_Inv_StockIn + Ser_Inv_StockInDetail
        // đúng nguyên bản SQL Ser_Order_Part_GetX (BizCarSv.A.02.OrderPart.cs:2275-2403)
        var allStockIns = await db.PartStockIns
            .Where(s => s.OrgId == orgId && s.OrderPartNo != null && s.OrderPartNo.ToUpper() == o.OrderPartNo.ToUpper())
            .Select(s => new { s.Id, s.StockInDate, s.CreatedAt, s.Status })
            .ToListAsync();
        var allStockInIds = allStockIns.Select(s => s.Id).ToList();
        var stockInById = allStockIns.ToDictionary(s => s.Id, s => s);

        var allStockInLines = allStockInIds.Count == 0
            ? new List<(long StockInId, string PartCode, decimal Quantity)>()
            : (await db.PartStockInLines
                    .Where(l => l.OrgId == orgId && allStockInIds.Contains(l.StockInId))
                    .Select(l => new { l.StockInId, l.PartCode, l.Quantity })
                    .ToListAsync())
                .Select(x => (x.StockInId, PartCode: x.PartCode.ToUpperInvariant(), x.Quantity))
                .ToList();

        var finishedStockInIds = allStockIns.Where(s => s.Status == "3").Select(s => s.Id).ToHashSet();
        var finishedInByPart = allStockInLines
            .Where(x => finishedStockInIds.Contains(x.StockInId))
            .GroupBy(x => x.PartCode)
            .ToDictionary(gg => gg.Key, gg => gg.Sum(x => x.Quantity));

        var idx = 0;
        var details = new List<OrderPartDetailRowProjection>();
        foreach (var l in lineRows)
        {
            idx++;
            var pc = l.PartCode.ToUpperInvariant();
            partByCode.TryGetValue(pc, out var mp);
            tmeuByCode.TryGetValue(pc, out var tmeu);

            var rate = opType == "TST" ? (tmeu?.ExchangeRate ?? l.ExchangeRate ?? 1.0m)
                     : opType == "OTHER" ? 1.0m
                     : (decimal?)null;
            var safeRate = (rate ?? 1.0m) == 0m ? 1.0m : (rate ?? 1.0m);

            var partUnitOrder = opType == "TST" ? (tmeu?.TSTUnit ?? l.Unit ?? mp?.Unit ?? "")
                              : (l.Unit ?? mp?.Unit ?? "");
            var partUnitStockIn = l.UnitStockIn ?? mp?.Unit ?? l.Unit ?? "";

            var qtyAppr = l.QtyAppr ?? 0m;
            decimal? totalIn = finishedInByPart.TryGetValue(pc, out var sumIn) ? sumIn : l.TotalQuantityIn;
            // Cột L = N / ExchangeRate (TST) | N (OTHER)
            decimal? totalInExch = !totalIn.HasValue
                ? null
                : (opType == "TST" ? Math.Round(totalIn.Value / safeRate, 4)
                  : opType == "OTHER" ? totalIn.Value
                  : (decimal?)null);

            // Cột Q = QtyAppr - L
            var remainOrderUnit = qtyAppr - (totalInExch ?? 0m);
            // Cột M = khi chưa có nhập kho (!totalInExch): TST ⇒ QtyAppr * ExchangeRate, OTHER ⇒ QtyAppr (LIVE :1803-1810)
            decimal? remainSellUnit = !totalInExch.HasValue
                ? (opType == "TST" ? qtyAppr * safeRate : qtyAppr)
                : (opType == "TST" ? (qtyAppr - totalInExch.Value) * safeRate
                  : opType == "OTHER" ? (qtyAppr - totalInExch.Value)
                  : (decimal?)null);

            var partStockIns = allStockInLines
                .Where(x => x.PartCode == pc)
                .Select(x => stockInById.TryGetValue(x.StockInId, out var si) ? si : null)
                .Where(si => si is not null)
                .Select(si => si!)
                .ToList();

            // Nguồn SQL :2392-2402: TOP 1 StockInDate ORDER BY CreatedDate DESC (KHÔNG lọc Status='3')
            DateTime? stockInDateLastest = partStockIns
                .OrderByDescending(s => s.CreatedAt)
                .Select(s => (DateTime?)s.StockInDate)
                .FirstOrDefault();
            DateTime? stockInDateMaxFinished = partStockIns
                .Where(s => s.Status == "3")
                .Select(s => (DateTime?)s.StockInDate)
                .DefaultIfEmpty(null)
                .Max();

            var partPrice = mp?.Price ?? l.Price;
            var partVat = mp?.VAT ?? l.VAT ?? 10m;
            var partPriceAfterVat = partPrice + (partPrice * (partVat / 100m));

            details.Add(new OrderPartDetailRowProjection(
                Index: idx,
                OrderPartNo: o.OrderPartNo,
                PartID: l.PartID ?? mp?.PartID ?? pc,
                PartCode: l.PartCode,
                PartVieName: l.PartName ?? mp?.PartName ?? l.PartCode,
                PartUnit: partUnitOrder,
                PartUnitStockIn: partUnitStockIn,
                PartMinQuantity: l.MinQuantity ?? mp?.MinQuantity ?? 0m,
                PartVAT: partVat,
                PartQuantity: mp?.Quantity ?? 0m,
                PartPrice: partPrice,
                PartCost: mp?.Cost ?? 0m,
                PartPriceAfterVAT: partPriceAfterVat,
                QtyOrd: l.OrderQty,
                QtyAppr: qtyAppr,
                Remark: l.Remark ?? "",
                Price: l.Price,
                UPBeforeDc: l.UPBeforeDc,
                TPBeforeDc: l.TPBeforeDc,
                DiscountRate: l.DiscountRate,
                UPAfterDc: l.UPAfterDc,
                TPAfterDc: l.TPAfterDc,
                VAT: l.VAT,
                ValVAT: l.ValVAT,
                TPAfterVAT: l.TPAfterVAT,
                OrderPartStatusDtl: l.OrderPartStatusDtl,
                ExchangeRate: rate,
                TotalQuantityIn: totalIn,
                TotalQuantityInExchangeRate: totalInExch,
                TotalQuantityRemain: remainOrderUnit,
                TotalQuantityRemainExchangeRate: remainSellUnit,
                StockInDateLastest: stockInDateLastest,
                StockInDateMaxFinished: stockInDateMaxFinished,
                LogLUDateTime: l.LogLUDateTime,
                LogLUBy: l.LogLUBy
            ));
        }

        var header = new
        {
            o.OrderPartNo,
            o.DealerCode,
            supplierID = o.SupplierID ?? mspId,
            msp_SupplierID = mspId,
            msp_SupplierCode = mspCode,
            msp_SupplierName = mspName,
            isTST,
            orderPartType = opType,
            o.PartGroupID,
            o.DeliveryFormCode,
            o.DeliveryLocationCode,
            createDTime = o.CreatedAt,
            createDate = o.CreatedAt.ToString("yyyy-MM-dd"),
            o.EstimatedDeliverDate,
            o.RequestSuppierDate,
            o.ResponseSuppierDate,
            o.OrderSuppierNo,
            o.VIN,
            o.Remark,
            o.WarehouseCode,
            o.OrderPartStatus,
            orderPartStatusName = ServiceModuleConst.GetOrderPartStatusName(o.OrderPartStatus),
            o.SupplierStatus,
            supplierStatusName = ServiceModuleConst.GetSupplierStatusName(o.SupplierStatus),
            totalValOrderBeforeDc = o.TotalValOrderBeforeDc ?? details.Sum(x => x.TPBeforeDc ?? 0m),
            totalValOrderAfterDc = o.TotalValOrderAfterDc ?? details.Sum(x => x.TPAfterDc ?? 0m),
            totalValOrderAfterVAT = o.TotalValOrderAfterVAT ?? details.Sum(x => x.TPAfterVAT ?? 0m),
            o.CreateBy,
            o.ApprBy,
            apprDTime = o.SentAt,
            o.FinishBy,
            finishDTime = o.FinishedAt,
            o.LUDTime,
            o.LUBy,
            o.LogLUDateTime,
            o.LogLUBy,
            viewTypeHint = o.OrderPartStatus == "P" ? "approve" : "detail"
        };

        return (header, details);
    }
}

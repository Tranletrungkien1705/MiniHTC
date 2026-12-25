using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// MiniHTC Wave 4 — Cụm Operations Endpoints (6 màn nghiệp vụ Sales / Car Stock / DMS 4.0 / Dealer Finance):
/// 1. FrmApproveDO (Car_DeliveryOrder / Car_DeliveryOrderDetail)
/// 2. FrmChange_CarColor (Rpt_CarColorChangeHistory / Car_Car)
/// 3. Frm_DeNghiGDNganHang_ViewInvoice (Pmt_Payment_InvoiceList_Get / Pmt_Payment_ContractList_Get)
/// 4. Frm_OptionUpdatePmt (Pmt_Payment — UpdateCTKT & UpdateInterestLoan)
/// 5. Frm_St_MinInvBalance_Add (St_MinInvBalance / St_MinInvBalanceSpec / St_MinInvBalanceDealer)
/// 6. FrmAuto_MapVIN_StorageRate (Auto_MapVIN_StorageRate)
/// </summary>
public static class OperationsEndpoints
{
    private static string Actor(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static bool IsSelfFunded(string? funds)
    {
        if (string.IsNullOrWhiteSpace(funds)) return false;
        var f = funds.Trim();
        return string.Equals(f, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(f, "Vốn Tự có", StringComparison.OrdinalIgnoreCase)
            || string.Equals(f, "Von Tu co", StringComparison.OrdinalIgnoreCase);
    }

    // Kiểm tra guard nguồn DMS40/0.01.Master.cs:10554-10659 & 11886-12002:
    // Với 1 Spec + 1 đại lý active chỉ có duy nhất 1 Rule đang hiệu lực (FlagActive='1'),
    // tính cả luật FlagAllDealer='1' nở ra toàn bộ đại lý đang hoạt động.
    private static async Task<(string SpecCode, string DealerCode)?> FindActiveMinInvBalanceConflictAsync(
        AppDbContext db, Guid orgId, string? excludeStMinInvNo,
        List<string> candidateSpecs, bool candidateFlagAll, List<string> candidateDealers)
    {
        var specSet = candidateSpecs
            .Select(s => (s ?? "").Trim().ToUpperInvariant())
            .Where(s => s.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (specSet.Count == 0) return null;

        var activeRulesQuery = db.MinInvBalances.Where(x => x.OrgId == orgId && x.FlagActive == "1");
        if (!string.IsNullOrWhiteSpace(excludeStMinInvNo))
            activeRulesQuery = activeRulesQuery.Where(x => x.StMinInvNo != excludeStMinInvNo);

        var otherActiveRules = await activeRulesQuery
            .Select(x => new { x.StMinInvNo, x.FlagAllDealer })
            .ToListAsync();
        if (otherActiveRules.Count == 0) return null;

        var otherNos = otherActiveRules.Select(x => x.StMinInvNo).ToList();
        var otherSpecs = await db.StMinInvBalanceSpecs
            .Where(s => s.OrgId == orgId && otherNos.Contains(s.StMinInvNo))
            .Select(s => new { s.StMinInvNo, s.SpecCode })
            .ToListAsync();

        var overlappingByNo = otherSpecs
            .Where(s => specSet.Contains((s.SpecCode ?? "").Trim()))
            .GroupBy(s => s.StMinInvNo)
            .ToDictionary(g => g.Key, g => g.Select(x => x.SpecCode.Trim().ToUpperInvariant()).First());
        if (overlappingByNo.Count == 0) return null;

        var activeDealers = await db.Dealers
            .Where(d => d.OrgId == orgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")))
            .Select(d => d.DealerCode.Trim().ToUpperInvariant())
            .ToListAsync();
        var activeDealerSet = activeDealers.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidateDealerSet = candidateFlagAll
            ? activeDealerSet
            : candidateDealers.Select(d => (d ?? "").Trim().ToUpperInvariant()).Where(d => d.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var overlapNos = overlappingByNo.Keys.ToList();
        var otherDealersByNo = (await db.StMinInvBalanceDealers
            .Where(d => d.OrgId == orgId && overlapNos.Contains(d.StMinInvNo))
            .Select(d => new { d.StMinInvNo, d.DealerCode })
            .ToListAsync())
            .GroupBy(d => d.StMinInvNo)
            .ToDictionary(
                g => g.Key,
                g => g.Select(x => x.DealerCode.Trim().ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase));

        foreach (var rule in otherActiveRules)
        {
            if (!overlappingByNo.TryGetValue(rule.StMinInvNo, out var conflictSpec)) continue;
            var otherAll = string.Equals((rule.FlagAllDealer ?? "0").Trim(), "1", StringComparison.Ordinal);

            if (candidateFlagAll && otherAll)
                return (conflictSpec, activeDealers.FirstOrDefault() ?? "ALL");

            var otherSet = otherAll
                ? activeDealerSet
                : (otherDealersByNo.TryGetValue(rule.StMinInvNo, out var ds) ? ds : new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            var hit = candidateDealerSet.FirstOrDefault(d => otherSet.Contains(d));
            if (hit is not null)
                return (conflictSpec, hit);

            // Nếu một phía FlagAllDealer='1' nhưng bảng Dealers chưa seed đại lý nào, vẫn chặn xung đột đại lý chỉ định
            if (otherAll && candidateDealers.Count > 0 && activeDealers.Count == 0)
                return (conflictSpec, candidateDealers[0].Trim().ToUpperInvariant());
            if (candidateFlagAll && !otherAll && otherSet.Count > 0 && activeDealers.Count == 0)
                return (conflictSpec, otherSet.First());
        }

        return null;
    }

    public static WebApplication MapOperationsEndpoints(this WebApplication app)
    {
        // =====================================================================
        // 1. FrmApproveDO — Xác nhận / Phê duyệt Lệnh xuất xe (Car_DeliveryOrder)
        // Nguồn: TERP.HTCClient/Views/Sales/FrmApproveDO.cs + FrmMngDO.cs:518-596
        //        Biz.HTC.WH.cs:50318-50630 (CarDeliveryOrderApprove1/2_New20181119)
        // =====================================================================
        app.MapGet("/api/ops/approve-do", async (
            AppDbContext db, ITenantContext t, string? status, string? dealer, string? doNo, int? mode) =>
        {
            var q = db.DeliveryOrders.Where(o => o.OrgId == t.OrgId);
            if (mode == 1) q = q.Where(o => o.Status == "P");
            else if (mode == 2) q = q.Where(o => o.Status == "A1");
            else if (!string.IsNullOrWhiteSpace(status)) q = q.Where(o => o.Status == status.Trim().ToUpperInvariant());

            if (!string.IsNullOrWhiteSpace(dealer))
            {
                var d = dealer.Trim().ToUpperInvariant();
                q = q.Where(o => o.DealerCode.Contains(d));
            }
            if (!string.IsNullOrWhiteSpace(doNo))
            {
                var n = doNo.Trim().ToUpperInvariant();
                q = q.Where(o => o.DoNo.Contains(n));
            }

            var orders = await q.OrderByDescending(o => o.Id).Take(300).AsNoTracking().ToListAsync();
            var doIds = orders.Select(o => o.Id).ToList();
            var carCounts = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && doIds.Contains(c.DoId))
                .GroupBy(c => c.DoId)
                .Select(g => new { DoId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.DoId, x => x.Count);

            var dealerCodes = orders.Select(o => o.DealerCode).Distinct().ToList();
            var dealers = (await db.Dealers
                .Where(d => d.OrgId == t.OrgId && dealerCodes.Contains(d.DealerCode))
                .AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode)
                .ToDictionary(g => g.Key, g => g.First());

            var items = orders.Select(o =>
            {
                dealers.TryGetValue(o.DealerCode, out var dlr);
                return new
                {
                    o.DoNo,
                    o.DealerCode,
                    dealerName = o.DealerName ?? dlr?.DealerName,
                    deliveryAddress = o.DeliveryAddress ?? dlr?.DealerAddress01 ?? dlr?.Address,
                    dealerPhoneNo = dlr?.DealerPhoneNo ?? dlr?.Phone,
                    dealerFaxNo = dlr?.DealerFaxNo ?? dlr?.Fax,
                    o.TransportCompanyName,
                    o.TransportCompanyPhoneNo,
                    o.TransportCompanyFaxNo,
                    o.Status,
                    o.CreatedAt,
                    o.CreatedBy,
                    o.Approved1At,
                    o.ApprovedBy1,
                    o.Approved2At,
                    o.ApprovedBy2,
                    o.RejectedAt,
                    o.RejectReason,
                    o.D4CDONo,
                    o.D4CDOType,
                    o.LogLUDateTime,
                    o.LogLUBy,
                    cars = carCounts.TryGetValue(o.Id, out var cnt) ? cnt : 0
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Nạp đầy đủ header + đại lý (SĐT/Fax/Địa chỉ) + hãng vận tải + danh sách xe (kèm KeyNo, % TT, % BL)
        // đúng 1:1 FrmApproveDO.FillData(DO) & InitGrid()
        app.MapGet("/api/ops/approve-do/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var doNo = (no ?? "").Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == doNo);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no = doNo });

            var dlr = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == o.DealerCode);
            var rawCars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.DoId == o.Id)
                .OrderBy(c => c.Id)
                .AsNoTracking().ToListAsync();

            var vins = rawCars.Select(c => c.Vin).Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToList();
            var vinMap = (await db.CarVinMasters
                .Where(v => v.OrgId == t.OrgId && vins.Contains(v.VIN))
                .AsNoTracking().ToListAsync())
                .GroupBy(v => v.VIN)
                .ToDictionary(g => g.Key, g => g.First());

            var cars = rawCars.Select((c, idx) =>
            {
                vinMap.TryGetValue(c.Vin, out var vm);
                return new
                {
                    index = idx + 1,
                    c.Vin,
                    c.CarId,
                    c.ModelCode,
                    c.ColorCode,
                    keyNo = vm?.KeyNo,
                    engineNo = vm?.EngineNo,
                    c.StorageCode,
                    c.DeliveryStartDate,
                    c.DeliveryEndDate,
                    c.DeliveryExpectDate,
                    c.DeliveryOutDate,
                    c.DeliveryRemark,
                    c.PaymentPercent,
                    c.GrtPercent,
                    c.BankGrtNo,
                    c.UnitPriceActual,
                    c.ConfirmStatus,
                    c.ConfirmRemark,
                    c.DlrCtrNo,
                    flagAllowChangeVIN = vm?.FlagAllowChangeVIN,
                    c.LogLUDateTime,
                    c.LogLUBy
                };
            }).ToList();

            return Results.Ok(new
            {
                header = new
                {
                    o.DoNo,
                    o.Status,
                    o.CreatedAt,
                    o.CreatedBy,
                    o.DealerCode,
                    dealerName = o.DealerName ?? dlr?.DealerName,
                    deliveryAddress = o.DeliveryAddress ?? dlr?.DealerAddress01 ?? dlr?.Address,
                    dealerPhoneNo = dlr?.DealerPhoneNo ?? dlr?.Phone,
                    dealerFaxNo = dlr?.DealerFaxNo ?? dlr?.Fax,
                    o.TransportCompanyName,
                    o.TransportCompanyPhoneNo,
                    o.TransportCompanyFaxNo,
                    o.Approved1At,
                    o.ApprovedBy1,
                    o.Approved2At,
                    o.ApprovedBy2,
                    o.RejectedAt,
                    o.RejectReason,
                    o.LogLUDateTime,
                    o.LogLUBy
                },
                count = cars.Count,
                cars
            });
        }).RequireAuthorization();

        // Điền hàng loạt Ngày nhận xe (Delivery_End_Date) / Ghi chú (Delivery_Remark) trên các xe đã tích chọn
        // port 1:1 FrmApproveDO.barBtnMultiFill_ItemClick (chỉ cho phép 2 cột trong _lstAllowMultiFillField)
        app.MapPost("/api/ops/approve-do/{no}/multifill", async (
            string no, OpsApproveDoMultiFillDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var doNo = (no ?? "").Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == doNo);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no = doNo });

            var vins = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0)
                return Results.BadRequest(new { error = "Hãy chọn xe", message = "Hãy chọn xe" });

            if (!dto.DeliveryEndDate.HasValue && dto.DeliveryRemark is null)
                return Results.BadRequest(new { error = "Cần nhập Ngày nhận xe hoặc Ghi chú để điền hàng loạt.", message = "Cần nhập Ngày nhận xe hoặc Ghi chú để điền hàng loạt." });

            var cars = await db.DeliveryOrderCars
                .Where(c => c.OrgId == t.OrgId && c.DoId == o.Id && vins.Contains(c.Vin))
                .ToListAsync();
            if (cars.Count == 0)
                return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderDetailNotFound", no = doNo });

            foreach (var c in cars)
            {
                if (c.ConfirmStatus is not ("P" or "A"))
                    return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderDetailConfirmStatusNotMatched", vin = c.Vin, confirmStatus = c.ConfirmStatus });
                if (dto.DeliveryEndDate.HasValue && c.DeliveryStartDate.HasValue && dto.DeliveryEndDate.Value < c.DeliveryStartDate.Value)
                    return Results.BadRequest(new { error = "CarDeliveryOrderCreate_InvalidDetailDeliveryExpectedDate", vin = c.Vin });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            foreach (var c in cars)
            {
                // Anti-wipe: chỉ ghi cột nào có giá trị được truyền vào
                if (dto.DeliveryEndDate.HasValue) c.DeliveryEndDate = dto.DeliveryEndDate.Value;
                if (dto.DeliveryRemark is not null) c.DeliveryRemark = dto.DeliveryRemark.Trim();
                c.LogLUDateTime = now;
                c.LogLUBy = who;
            }
            o.LogLUDateTime = now;
            o.LogLUBy = who;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                doNo,
                updated = cars.Count,
                deliveryEndDate = dto.DeliveryEndDate,
                deliveryRemark = dto.DeliveryRemark
            });
        }).RequireAuthorization();

        // Xử lý duyệt / từ chối 2 cấp đúng 1:1 FrmApproveDO.ProcessDO(modeApprove, approved)
        // modeApprove = 1 (MODE_ACCOUNTING_APRV): P -> A1 (approved=true) | P -> R (approved=false + cascade ConfirmStatus='R' & FlagAllowChangeVIN='1')
        // modeApprove = 2 (MODE_PLANNING_APRV):   A1 -> A2 (approved=true) | A1 -> P (approved=false, bỏ duyệt trả về chờ duyệt)
        app.MapPost("/api/ops/approve-do/{no}/process", async (
            string no, OpsApproveDoProcessDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.ModeApprove is not (1 or 2))
                return Results.BadRequest(new { error = "ModeApprove phải là 1 (Kế toán) hoặc 2 (Kế hoạch).", message = "ModeApprove phải là 1 (Kế toán) hoặc 2 (Kế hoạch)." });

            var doNo = (no ?? "").Trim().ToUpperInvariant();
            var o = await db.DeliveryOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DoNo == doNo);
            if (o is null) return Results.NotFound(new { error = "CommonAppData_CarDeliveryOrderNotFound", no = doNo });

            var who = Actor(user);
            var now = DateTime.Now;
            var rejectedRows = 0;
            var vinsFreed = 0;
            var approvedCars = 0;

            if (dto.ModeApprove == 1)
            {
                if (o.Status != "P")
                    return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched", expected = "P", current = o.Status });

                o.Status = dto.Approved ? "A1" : "R";
                o.Approved1At = now;
                o.ApprovedBy1 = who;
                o.LogLUDateTime = now;
                o.LogLUBy = who;
                if (!dto.Approved)
                {
                    o.RejectReason = dto.Reason;
                    o.RejectedAt = now;
                    var doCars = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && x.DoId == o.Id).ToListAsync();
                    foreach (var dc in doCars)
                    {
                        dc.ConfirmStatus = "R";
                        dc.LogLUDateTime = now;
                        dc.LogLUBy = who;
                        rejectedRows++;
                    }
                    var vins = doCars.Select(x => x.Vin).ToList();
                    foreach (var cv in await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && (vins.Contains(x.VIN) || (x.MappedVin != null && vins.Contains(x.MappedVin)))).ToListAsync())
                    {
                        cv.FlagAllowChangeVIN = "1";
                        cv.LogLUDateTime = now;
                        cv.LogLUBy = who;
                        vinsFreed++;
                    }
                }
            }
            else
            {
                if (o.Status != "A1")
                    return Results.BadRequest(new { error = "CommonAppData_CarDeliveryOrderStatusNotMatched", expected = "A1", current = o.Status });

                if (dto.Approved)
                {
                    // Guard & cascade chuẩn Biz.HTC.WH.cs:48838-49031 (CarDeliveryOrderApprove2_New20181119):
                    // 1. Kiểm tra xe còn VIN (CarDeliveryOrderApprove2_InvalidVIN) và đang active + DeliveryStatus='P' (CarDeliveryOrderApprove2_InvalidDetailCarStatus)
                    // 2. Cascade DeliveryOrderCar (ConfirmStatus='A', DeliveryVIN=cc.VIN, DeliveryOutDate=now),
                    //    CarVinMaster (DeliveryStatus='A', FlagAllowChangeVIN='0'), VinMyStatus (DeliveryOutDate=now).
                    var doCars = await db.DeliveryOrderCars
                        .Where(x => x.OrgId == t.OrgId && x.DoId == o.Id)
                        .OrderBy(x => x.Id)
                        .ToListAsync();

                    var carIds = doCars.Select(x => x.CarId).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
                    var vins = doCars.Select(x => x.Vin).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();

                    var matchedCars = await db.CarVinMasters
                        .Where(c => c.OrgId == t.OrgId
                            && ((c.CarId != null && carIds.Contains(c.CarId)) || vins.Contains(c.VIN)))
                        .ToListAsync();

                    var byCarId = matchedCars
                        .Where(c => !string.IsNullOrWhiteSpace(c.CarId))
                        .GroupBy(c => c.CarId!, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    var byVin = matchedCars
                        .Where(c => !string.IsNullOrWhiteSpace(c.VIN))
                        .GroupBy(c => c.VIN, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    var pairs = new List<(DeliveryOrderCar Dc, CarVinMaster Cc)>();
                    foreach (var dc in doCars)
                    {
                        CarVinMaster? cc = null;
                        if (!string.IsNullOrWhiteSpace(dc.CarId) && byCarId.TryGetValue(dc.CarId, out var cById))
                            cc = cById;
                        else if (!string.IsNullOrWhiteSpace(dc.Vin) && byVin.TryGetValue(dc.Vin, out var cByVin))
                            cc = cByVin;

                        if (cc is null || string.IsNullOrWhiteSpace(cc.VIN))
                            return Results.BadRequest(new
                            {
                                error = "CarDeliveryOrderApprove2_InvalidVIN",
                                detailCarId = dc.CarId ?? dc.Vin,
                                detailVIN = cc?.VIN
                            });

                        var flagActive = (cc.FlagActive ?? "").Trim();
                        var dlvStatus = (cc.DeliveryStatus ?? "").Trim();
                        if (!string.Equals(flagActive, "1", StringComparison.Ordinal)
                            || !string.Equals(dlvStatus, "P", StringComparison.Ordinal))
                            return Results.BadRequest(new
                            {
                                error = "CarDeliveryOrderApprove2_InvalidDetailCarStatus",
                                detailCarId = cc.CarId ?? dc.CarId ?? dc.Vin,
                                detailFlagActive = cc.FlagActive,
                                detailDeliveryStatus = cc.DeliveryStatus
                            });

                        pairs.Add((dc, cc));
                    }

                    var vinSet = pairs.Select(p => p.Cc.VIN).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var vmsMap = (await db.VinMyStatuses
                        .Where(v => v.OrgId == t.OrgId && vinSet.Contains(v.VIN))
                        .ToListAsync())
                        .GroupBy(v => v.VIN, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    foreach (var (dc, cc) in pairs)
                    {
                        dc.ConfirmStatus = "A";
                        dc.DeliveryVIN = cc.VIN;
                        dc.DeliveryOutDate = now;
                        dc.LogLUDateTime = now;
                        dc.LogLUBy = who;

                        cc.DeliveryStatus = "A";
                        cc.FlagAllowChangeVIN = "0";
                        cc.LogLUDateTime = now;
                        cc.LogLUBy = who;

                        if (vmsMap.TryGetValue(cc.VIN, out var vms))
                        {
                            vms.DeliveryOutDate = now;
                            vms.LogLUDateTime = now;
                            vms.LogLUBy = who;
                        }
                        else
                        {
                            var newVms = new VinMyStatus
                            {
                                OrgId = t.OrgId,
                                VIN = cc.VIN,
                                DeliveryOutDate = now,
                                LogLUDateTime = now,
                                LogLUBy = who
                            };
                            db.VinMyStatuses.Add(newVms);
                            vmsMap[cc.VIN] = newVms;
                        }
                        approvedCars++;
                    }
                }

                o.Status = dto.Approved ? "A2" : "P";
                o.Approved2At = now;
                o.ApprovedBy2 = who;
                o.LogLUDateTime = now;
                o.LogLUBy = who;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                o.DoNo,
                modeApprove = dto.ModeApprove,
                approved = dto.Approved,
                status = o.Status,
                rejectedRows,
                vinsFreed,
                approvedCars
            });
        }).RequireAuthorization();

        // =====================================================================
        // 2. FrmChange_CarColor — Đổi màu xe (Rpt_CarColorChangeHistory / Car_Car)
        // Nguồn: TERP.HTCClient/Views/Sales/FrmChange_CarColor.cs + Biz.HTC.WH.cs:189139-189730
        // =====================================================================
        // Tìm xe hợp lệ để đổi màu (MAPPED_VIN_SEARCH = "0": xe active & chưa map VIN)
        app.MapGet("/api/ops/carcolor/eligible-cars", async (
            AppDbContext db, ITenantContext t, string? carId, string? dealer, string? model, string? soCode) =>
        {
            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && (c.FlagActive == null || c.FlagActive != "0")
                && (c.MappedVin == null || c.MappedVin == "")
                && c.VINFreeStatus != "0");

            if (!string.IsNullOrWhiteSpace(carId))
            {
                var cid = carId.Trim().ToUpperInvariant();
                q = q.Where(c => c.VIN.Contains(cid) || (c.CarId != null && c.CarId.Contains(cid)));
            }
            if (!string.IsNullOrWhiteSpace(dealer))
            {
                var d = dealer.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.Contains(d));
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                var m = model.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode != null && c.ModelCode.Contains(m));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var s = soCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.SOCode != null && c.SOCode.Contains(s));
            }

            var list = await q.OrderByDescending(c => c.Id).Take(300).AsNoTracking().ToListAsync();
            var modelMap = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specMap = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colorMap = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|" + c.ColorCode).ToDictionary(g => g.Key, g => g.First());

            var items = list.Select(c =>
            {
                var key = (c.ModelCode ?? "") + "|" + (c.ColorCode ?? "");
                colorMap.TryGetValue(key, out var col);
                var colorNameTv = col is not null ? $"{col.ColorExtNameVN ?? col.ColorExtName ?? ""}/{col.ColorIntNameVN ?? col.ColorIntName ?? ""}" : "";
                return new
                {
                    carId = string.IsNullOrWhiteSpace(c.CarId) ? c.VIN : c.CarId,
                    vin = c.VIN,
                    c.DealerCode,
                    soCode = c.SOCode,
                    c.ModelCode,
                    modelName = c.ModelCode != null && modelMap.TryGetValue(c.ModelCode, out var mn) ? mn : null,
                    c.SpecCode,
                    rootSpec = c.RootSpec ?? c.SpecCode,
                    specDescription = c.SpecCode != null && specMap.TryGetValue(c.SpecCode, out var sd) ? sd : null,
                    c.ColorCode,
                    colorNameTv
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Danh mục màu đang hiệu lực (FlagActive = '1') theo ModelCode cho repositoryLUEColorNew
        app.MapGet("/api/ops/carcolor/colors", async (AppDbContext db, ITenantContext t, string? modelCode) =>
        {
            var q = db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = modelCode.Trim();
                q = q.Where(c => c.ModelCode == mc);
            }
            var items = await q.OrderBy(c => c.ModelCode).ThenBy(c => c.ColorCode).Select(c => new
            {
                c.ModelCode,
                c.ColorCode,
                c.ColorExtCode,
                c.ColorExtName,
                c.ColorExtNameVN,
                c.ColorIntName,
                c.ColorIntNameVN,
                colorNameTv = (c.ColorExtNameVN ?? c.ColorExtName ?? "") + "/" + (c.ColorIntNameVN ?? c.ColorIntName ?? ""),
                colorNameEn = (c.ColorExtName ?? "") + "/" + (c.ColorIntName ?? "")
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Lịch sử đổi màu đầy đủ 12 cột Rpt_CarColorChangeHistory
        app.MapGet("/api/ops/carcolor/history", async (
            AppDbContext db, ITenantContext t, string? car, string? dealer, string? model, string? soCode, DateTime? from, DateTime? to) =>
        {
            var q = db.CarColorChanges.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(car))
            {
                var cid = car.Trim().ToUpperInvariant();
                q = q.Where(c => c.CarId.Contains(cid));
            }
            if (!string.IsNullOrWhiteSpace(dealer))
            {
                var d = dealer.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.Contains(d));
            }
            if (!string.IsNullOrWhiteSpace(model))
            {
                var m = model.Trim().ToUpperInvariant();
                q = q.Where(c => c.ModelCode != null && c.ModelCode.Contains(m));
            }
            if (!string.IsNullOrWhiteSpace(soCode))
            {
                var s = soCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.SOCode != null && c.SOCode.Contains(s));
            }
            if (from.HasValue) q = q.Where(c => c.ChangedAt >= from.Value.Date);
            if (to.HasValue) q = q.Where(c => c.ChangedAt < to.Value.Date.AddDays(1));

            var items = await q.OrderByDescending(c => c.Id).Take(500).Select(c => new
            {
                c.Id,
                c.CarId,
                c.DealerCode,
                c.SOCode,
                c.ModelCode,
                c.ModelName,
                c.SpecCode,
                c.RootSpec,
                c.SpecDescription,
                c.ColorCodeOld,
                c.ColorCodeNew,
                c.ChangeBy,
                c.ChangedAt
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Lưu đổi màu xe 1:1 ChangeCarColor_Save (Biz.HTC.WH.cs:189139-189730)
        app.MapPost("/api/ops/carcolor/save", async (
            OpsChangeCarColorSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.FlagDirect == "0")
                return Results.BadRequest(new { error = "CommonAppData_MstDealerInvalidFlagDirect", message = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được đổi màu xe." });

            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "ChangeCarColor_Save_Input_ChangeCarColorTblInvalid", message = "Lưới dữ liệu trống!" });

            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.ColorCodeNew))
                    return Results.BadRequest(new { error = "ChangeCarColor_Save_Input_ChangeCarColorTblInvalid", message = $"Xe {r.CarId} chưa nhập thông tin màu mới!" });
            }

            var dupe = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe is not null)
                return Results.BadRequest(new { error = "ChangeCarColor_Save_Input_ChangeCarColorTblInvalid", message = $"Xe {dupe.Key} bị trùng!" });

            var ids = rows.Select(r => r.CarId!.Trim().ToUpperInvariant()).ToList();
            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && (ids.Contains(c.VIN) || (c.CarId != null && ids.Contains(c.CarId))))
                .ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).ToListAsync();
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            // Kiểm toàn bộ lô trước khi ghi (transaction semantics)
            var matched = new List<(OpsChangeCarColorRowDto Row, CarVinMaster Car, string OldColor, string NewColor)>();
            foreach (var r in rows)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                var car = cars.FirstOrDefault(x => string.Equals(x.CarId, cid, StringComparison.OrdinalIgnoreCase)
                                                || string.Equals(x.VIN, cid, StringComparison.OrdinalIgnoreCase));
                if (car is null || car.FlagActive == "0")
                    return Results.BadRequest(new { error = "ChangeCarColor_CarInactiveOrNotFound", carId = cid, message = $"Xe {cid} không tồn tại hoặc đã ngưng hoạt động." });

                if (!string.IsNullOrWhiteSpace(car.MappedVin) || car.VINFreeStatus == "0")
                    return Results.BadRequest(new { error = "ChangeCarColor_VINMapped", carId = cid, message = $"Xe {cid} đã được map VIN — không đổi màu được." });

                var oldColor = (car.ColorCode ?? r.ColorCodeOld ?? "").Trim();
                var newColor = r.ColorCodeNew!.Trim();
                if (string.Equals(oldColor, newColor, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = "ChangeCarColor_Save_Input_ChangeCarColorTblInvalid", carId = cid, message = $"Xe {cid} nhập thông tin màu mới trùng với màu cũ!" });

                var col = colors.FirstOrDefault(x => x.ColorCode == newColor && (x.ModelCode == car.ModelCode || string.IsNullOrEmpty(car.ModelCode)));
                if (col is null)
                    return Results.BadRequest(new { error = "CommonAppData_CarColorNotFound", carId = cid, colorCodeNew = newColor, message = $"Màu {newColor} không tồn tại cho dòng xe {car.ModelCode}." });
                if (col.FlagActive == "0")
                    return Results.BadRequest(new { error = "CommonAppData_CarColorInvalidFlagActive", carId = cid, colorCodeNew = newColor, message = $"Màu {newColor} đang ngưng hoạt động." });

                matched.Add((r, car, oldColor, newColor));
            }

            var soCodes = matched.Select(x => x.Car.SOCode).Where(s => !string.IsNullOrEmpty(s)).Select(s => s!).Distinct().ToList();
            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).ToListAsync();
            var soIds = soList.Select(s => s.Id).ToList();
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && soIds.Contains(l.SalesOrderId)).ToListAsync();
            var sorCodes = soList.Where(s => !string.IsNullOrEmpty(s.SORCode)).Select(s => s.SORCode!).Distinct().ToList();
            var sorList = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId && sorCodes.Contains(r.SORCode)).ToListAsync();
            var sorIds = sorList.Select(r => r.Id).ToList();
            var sorDetails = await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && sorIds.Contains(d.SoRootId)).ToListAsync();

            var who = Actor(user);
            var now = DateTime.Now;
            int soLinesUpdated = 0, sorDetailsUpdated = 0;

            foreach (var (r, car, oldColor, newColor) in matched)
            {
                var cid = r.CarId!.Trim().ToUpperInvariant();
                car.ColorCode = newColor;
                car.LogLUDateTime = now;
                car.LogLUBy = who;

                var mc = r.ModelCode ?? car.ModelCode;
                var sp = r.SpecCode ?? car.SpecCode;
                db.CarColorChanges.Add(new CarColorChange
                {
                    OrgId = t.OrgId,
                    CarId = cid,
                    DealerCode = r.DealerCode ?? car.DealerCode,
                    SOCode = r.SOCode ?? car.SOCode,
                    ModelCode = mc,
                    ModelName = r.ModelName ?? (mc != null && models.TryGetValue(mc, out var mn) ? mn : null),
                    SpecCode = sp,
                    RootSpec = r.RootSpec ?? car.RootSpec ?? sp,
                    SpecDescription = r.SpecDescription ?? (sp != null && specs.TryGetValue(sp, out var sd) ? sd : null),
                    ColorCodeOld = oldColor,
                    ColorCodeNew = newColor,
                    ChangeBy = who,
                    ChangedAt = now
                });

                if (!string.IsNullOrEmpty(car.SOCode))
                {
                    var so = soList.FirstOrDefault(s => s.SoCode == car.SOCode);
                    if (so is not null)
                    {
                        var lineOld = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == oldColor);
                        if (lineOld is not null)
                        {
                            lineOld.RequestedQuantity = Math.Max(0, lineOld.RequestedQuantity - 1);
                            if (lineOld.ApprovedQuantity.HasValue) lineOld.ApprovedQuantity = Math.Max(0, lineOld.ApprovedQuantity.Value - 1);
                            soLinesUpdated++;
                        }
                        var lineNew = soLines.FirstOrDefault(l => l.SalesOrderId == so.Id && l.ModelCode == car.ModelCode && l.SpecCode == car.SpecCode && l.ColorCode == newColor);
                        if (lineNew is not null)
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

                        if (!string.IsNullOrEmpty(so.SORCode))
                        {
                            var sor = sorList.FirstOrDefault(x => x.SORCode == so.SORCode);
                            if (sor is not null)
                            {
                                var isUnPlan = string.Equals(so.OrderType, "U", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(so.OrderType, "UnPlan", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(sor.SOType, "U", StringComparison.OrdinalIgnoreCase);
                                var a2Delta = isUnPlan ? 1m : 0m;

                                var dtlOld = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == oldColor);
                                if (dtlOld is not null)
                                {
                                    dtlOld.RequestedQuantity = Math.Max(0, dtlOld.RequestedQuantity - 1m);
                                    dtlOld.Approved1Quantity = Math.Max(0, dtlOld.Approved1Quantity - 1m);
                                    dtlOld.Approved2Quantity = Math.Max(0, dtlOld.Approved2Quantity - a2Delta);
                                    sorDetailsUpdated++;
                                }
                                var dtlNew = sorDetails.FirstOrDefault(d => d.SoRootId == sor.Id && d.ModelCode == car.ModelCode && d.SpecCode == car.SpecCode && d.ColorCode == newColor);
                                if (dtlNew is not null)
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
                changed = matched.Count,
                message = "Lưu sửa màu thành công!",
                carColorUpdated = true,
                rebalanceSummary = new { soLinesUpdated, sorDetailsUpdated }
            });
        }).RequireAuthorization();

        // =====================================================================
        // 3. Frm_DeNghiGDNganHang_ViewInvoice — Xem Hóa đơn / PLHĐ theo Phiếu TT
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/Frm_DeNghiGDNganHang_ViewInvoice.cs
        //        Biz.HTC.WH.cs:46091-46580 (Pmt_Payment_InvoiceList_GetX & Pmt_Payment_ContractList_GetX)
        // =====================================================================
        static async Task<(bool Ok, IResult? Error, List<object> Rows)> BuildPaymentInvoiceListAsync(
            AppDbContext db, ITenantContext t, string? paymentNo)
        {
            var pmtNo = (paymentNo ?? "").Trim().ToUpperInvariant();
            if (pmtNo.Length == 0)
                return (false, Results.BadRequest(new { error = "Pmt_Payment_InvoiceList_Get_Input_strPaymentNoInvalid", message = "Chưa có thông tin thanh toán!" }), new());

            var pmtExists = await db.PmtPayments.AnyAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (!pmtExists)
                return (true, null, new());

            var details = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo)
                .AsNoTracking().ToListAsync();
            if (details.Count == 0)
                return (true, null, new());

            var carKeys = details.Where(d => !string.IsNullOrWhiteSpace(d.CarId))
                .Select(d => d.CarId!.Trim().ToUpperInvariant()).Distinct().ToList();

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId && (carKeys.Contains(c.VIN) || (c.CarId != null && carKeys.Contains(c.CarId))))
                .AsNoTracking().ToListAsync();

            // Tập VIN ứng với từng CarId trong Pmt_PaymentDetail
            var carIdToVins = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ck in carKeys)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ck };
                foreach (var c in cars.Where(x => string.Equals(x.CarId, ck, StringComparison.OrdinalIgnoreCase)
                                               || string.Equals(x.VIN, ck, StringComparison.OrdinalIgnoreCase)))
                {
                    if (!string.IsNullOrWhiteSpace(c.VIN)) set.Add(c.VIN.Trim());
                    if (!string.IsNullOrWhiteSpace(c.MappedVin)) set.Add(c.MappedVin.Trim());
                }
                carIdToVins[ck] = set;
            }
            var allVins = carIdToVins.Values.SelectMany(s => s).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            // Nguồn Biz.HTC.WH.cs:46166-46176: vhd.HTCStatusDetail='F', vh.VatHTCStatus='F', loại bỏ hóa đơn đã bị thay thế (vh2.RefNo = vh.HTCInvoiceCode), HTCInvoiceNo <> ''
            var invDtls = await db.VatHtcInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && d.HTCStatusDetail == "F" && allVins.Contains(d.VIN))
                .AsNoTracking().ToListAsync();
            var invCodes = invDtls.Select(d => d.HTCInvoiceCode).Distinct().ToList();

            var replacedCodes = (await db.VatHtcInvoices
                .Where(v => v.OrgId == t.OrgId && v.RefNo != null && invCodes.Contains(v.RefNo))
                .Select(v => v.RefNo!)
                .ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var validInvs = await db.VatHtcInvoices
                .Where(v => v.OrgId == t.OrgId
                    && invCodes.Contains(v.HTCInvoiceCode)
                    && v.VatHTCStatus == "F"
                    && v.HTCInvoiceNo != null && v.HTCInvoiceNo != "")
                .AsNoTracking().ToListAsync();
            validInvs = validInvs.Where(v => !replacedCodes.Contains(v.HTCInvoiceCode)).ToList();

            var validInvCodes = validInvs.Select(v => v.HTCInvoiceCode).Distinct().ToList();
            // Tổng tiền trên hóa đơn (#tblVAT_HTCInvoiceTotal): sum(f.HTCUnitPrice * (1 + f.HTCVAT * 0.00)) trên TẤT CẢ dòng của hóa đơn
            var allLinesOfValidInvs = await db.VatHtcInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && validInvCodes.Contains(d.HTCInvoiceCode))
                .AsNoTracking().ToListAsync();

            var rows = new List<object>();
            int idx = 1;
            foreach (var vh in validInvs.OrderBy(v => v.HTCInvoiceDate).ThenBy(v => v.HTCInvoiceNo))
            {
                var lines = allLinesOfValidInvs.Where(l => l.HTCInvoiceCode == vh.HTCInvoiceCode).ToList();
                // Công thức gốc Biz.HTC.WH.cs:46182: sum(f.HTCUnitPrice * (1 + f.HTCVAT * 0.00))
                var total = lines.Sum(l => (l.HTCUnitPrice ?? 0m) * (1m + (l.HTCVAT ?? 0m) * 0.00m));
                var invVinSet = lines.Select(l => l.VIN).ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Tổng tiền nhận nợ (#tblPayment_VAT_HTCInvoice): sum(pmpd.Amount) cho các xe thuộc hóa đơn này
                var totalPmt = details
                    .Where(d => !string.IsNullOrWhiteSpace(d.CarId)
                        && carIdToVins.TryGetValue(d.CarId!.Trim().ToUpperInvariant(), out var vset)
                        && vset.Any(v => invVinSet.Contains(v)))
                    .Sum(d => d.Amount ?? 0m);

                rows.Add(new
                {
                    index = idx++,
                    paymentNo = pmtNo,
                    htcInvoiceCode = vh.HTCInvoiceCode,
                    htcInvoiceNo = vh.HTCInvoiceNo,
                    htcInvoiceDate = vh.HTCInvoiceDate,
                    total,
                    totalPmt,
                    os_HDDT_InvoiceCode = vh.OS_HDDT_InvoiceCode
                });
            }

            return (true, null, rows);
        }

        static async Task<(bool Ok, IResult? Error, List<object> Rows)> BuildPaymentContractListAsync(
            AppDbContext db, ITenantContext t, string? paymentNo)
        {
            var pmtNo = (paymentNo ?? "").Trim().ToUpperInvariant();
            if (pmtNo.Length == 0)
                return (false, Results.BadRequest(new { error = "Pmt_Payment_ContractList_Get_Input_strPaymentNoInvalid", message = "Chưa có thông tin thanh toán!" }), new());

            var pmtExists = await db.PmtPayments.AnyAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
            if (!pmtExists)
                return (true, null, new());

            var details = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && d.PaymentNo == pmtNo)
                .AsNoTracking().ToListAsync();
            if (details.Count == 0)
                return (true, null, new());

            var dlrCtrNos = details
                .Where(d => !string.IsNullOrWhiteSpace(d.DlrCtrNo))
                .Select(d => d.DlrCtrNo!.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            var contracts = (await db.DmsDealerContracts
                .Where(c => c.OrgId == t.OrgId && dlrCtrNos.Contains(c.DlrCtrNo))
                .AsNoTracking().ToListAsync())
                .GroupBy(c => c.DlrCtrNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var contractDtls = await db.DmsDealerContractDtls
                .Where(d => d.OrgId == t.OrgId && dlrCtrNos.Contains(d.DlrCtrNo))
                .AsNoTracking().ToListAsync();

            var rows = new List<object>();
            int idx = 1;
            foreach (var ctrNo in dlrCtrNos.OrderBy(x => x))
            {
                contracts.TryGetValue(ctrNo, out var ctr);
                var total = contractDtls
                    .Where(d => string.Equals(d.DlrCtrNo, ctrNo, StringComparison.OrdinalIgnoreCase))
                    .Sum(d => d.UnitPrice);
                var totalPmt = details
                    .Where(d => string.Equals(d.DlrCtrNo, ctrNo, StringComparison.OrdinalIgnoreCase))
                    .Sum(d => d.Amount ?? 0m);
                var filePath = ctr?.FilePath ?? "";
                var fileName = string.IsNullOrWhiteSpace(filePath) ? "" : Path.GetFileName(filePath);

                rows.Add(new
                {
                    index = idx++,
                    paymentNo = pmtNo,
                    dlrCtrNo = ctrNo,
                    contractDate = ctr?.ContractDate,
                    total,
                    totalPmt,
                    filePath,
                    fileName
                });
            }

            return (true, null, rows);
        }

        app.MapGet("/api/ops/payments/invoice-list", async (AppDbContext db, ITenantContext t, string? paymentNo) =>
        {
            var (ok, err, rows) = await BuildPaymentInvoiceListAsync(db, t, paymentNo);
            if (!ok) return err!;
            return Results.Ok(new
            {
                paymentNo = (paymentNo ?? "").Trim().ToUpperInvariant(),
                paymentType = "INVOICE",
                count = rows.Count,
                Pmt_Payment_InvoiceList = rows,
                items = rows
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/payments/contract-list", async (AppDbContext db, ITenantContext t, string? paymentNo) =>
        {
            var (ok, err, rows) = await BuildPaymentContractListAsync(db, t, paymentNo);
            if (!ok) return err!;
            return Results.Ok(new
            {
                paymentNo = (paymentNo ?? "").Trim().ToUpperInvariant(),
                paymentType = "TTC",
                count = rows.Count,
                Pmt_Payment_ContractList = rows,
                items = rows
            });
        }).RequireAuthorization();

        // Dispatcher đúng 1:1 Frm_DeNghiGDNganHang_ViewInvoice.LoadTableInvoice()
        app.MapGet("/api/ops/payments/view-invoice", async (AppDbContext db, ITenantContext t, string? paymentNo, string? paymentType) =>
        {
            var pmtNo = (paymentNo ?? "").Trim().ToUpperInvariant();
            var pType = (paymentType ?? "").Trim().ToUpperInvariant();
            if (pType.Length == 0 && pmtNo.Length > 0)
            {
                var pmt = await db.PmtPayments.FirstOrDefaultAsync(p => p.OrgId == t.OrgId && p.PaymentNo == pmtNo);
                pType = (pmt?.PaymentType_TTCORTTBL ?? pmt?.PaymentType ?? "").Trim().ToUpperInvariant();
            }

            if (pType == "TTC")
            {
                var (ok, err, rows) = await BuildPaymentContractListAsync(db, t, pmtNo);
                if (!ok) return err!;
                return Results.Ok(new { paymentNo = pmtNo, paymentType = "TTC", mode = "CONTRACT", count = rows.Count, items = rows });
            }
            else
            {
                var (ok, err, rows) = await BuildPaymentInvoiceListAsync(db, t, pmtNo);
                if (!ok) return err!;
                return Results.Ok(new { paymentNo = pmtNo, paymentType = pType.Length == 0 ? "TTBL" : pType, mode = "INVOICE", count = rows.Count, items = rows });
            }
        }).RequireAuthorization();

        // =====================================================================
        // 4. Frm_OptionUpdatePmt — Tùy chọn cập nhật Phiếu Thanh toán
        // Nguồn: TERP.HTCClient/Views/Sales/Payment/Frm_OptionUpdatePmt.cs + FrmMngPM.cs:2485-2580
        //        - Option 1: UpdateCTKT (Pmt_Payment_UpdateFinancial — CHỈ cho PaymentStatus = 'F')
        //        - Option 2: UpdateInterestLoan (guard FrmMngPM.cs:2521 cấm Funds='Vốn Tự có'/'1' + Pmt_Payment_UpdateInterestRate_LoanPeriod không giới hạn status)
        // =====================================================================
        app.MapGet("/api/ops/pmt-update/payments", async (
            AppDbContext db, ITenantContext t, string? paymentNo, string? dealer, string? status, string? funds) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(paymentNo))
            {
                var no = paymentNo.Trim().ToUpperInvariant();
                q = q.Where(p => p.PaymentNo.Contains(no));
            }
            if (!string.IsNullOrWhiteSpace(dealer))
            {
                var d = dealer.Trim().ToUpperInvariant();
                q = q.Where(p => p.DealerCode.Contains(d));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var s = status.Trim().ToUpperInvariant();
                q = q.Where(p => p.PaymentStatus == s);
            }
            if (!string.IsNullOrWhiteSpace(funds))
            {
                var f = funds.Trim();
                q = q.Where(p => p.Funds != null && p.Funds.Contains(f));
            }

            var items = await q.OrderByDescending(p => p.Id).Take(300).Select(p => new
            {
                p.PaymentNo,
                p.DealerCode,
                p.PaymentType,
                p.PaymentType_TTCORTTBL,
                p.PaymentStatus,
                p.Funds,
                p.BankLending,
                p.TotalAmount,
                p.AccountingRecordNo,
                p.NewAccountingRecordNo,
                p.InterestRate,
                p.LoanPeriod,
                p.CreatedDate,
                p.LogLUDateTime,
                p.LogLUBy
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // Kiểm tra điều kiện mở form con từ Frm_OptionUpdatePmt (FrmMngPM.cs:2495-2553)
        app.MapPost("/api/ops/pmt-update/validate-option", async (
            OpsOptionUpdatePmtValidateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var opt = (dto.OptionSelect ?? "").Trim();
            if (opt is not ("UpdateCTKT" or "UpdateInterestLoan"))
                return Results.BadRequest(new { error = "Tùy chọn phải là UpdateCTKT hoặc UpdateInterestLoan.", message = "Tùy chọn phải là UpdateCTKT hoặc UpdateInterestLoan." });

            var nos = (dto.PaymentNos ?? new()).Select(x => (x ?? "").Trim().ToUpperInvariant()).Where(x => x.Length > 0).Distinct().ToList();
            if (nos.Count == 0)
                return Results.BadRequest(new { error = "Chưa có thanh toán nào được chọn!", message = "Chưa có thanh toán nào được chọn!" });

            var pmts = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && nos.Contains(p.PaymentNo))
                .AsNoTracking().ToListAsync();
            var byNo = pmts.ToDictionary(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            foreach (var no in nos)
            {
                if (!byNo.TryGetValue(no, out var pm))
                    return Results.BadRequest(new { error = "Pmt_Payment_CheckDB_PaymentNotFound", paymentNo = no, message = $"Không tìm thấy thanh toán {no}!" });

                if (opt == "UpdateCTKT" && pm.PaymentStatus != "F")
                    return Results.BadRequest(new { error = "Pmt_Payment_CheckDB_InvalidPaymentStatusNotMatch", paymentNo = no, current = pm.PaymentStatus, message = $"Phiếu {no} chưa ở trạng thái hoàn tất (F)." });

                if (opt == "UpdateInterestLoan" && IsSelfFunded(pm.Funds))
                    return Results.BadRequest(new { error = $"Nguồn tiền thanh toán {no} là vốn tự có!", paymentNo = no, message = $"Nguồn tiền thanh toán {no} là vốn tự có!" });
            }

            return Results.Ok(new
            {
                optionSelect = opt,
                count = nos.Count,
                items = nos.Select(no =>
                {
                    var p = byNo[no];
                    return new { p.PaymentNo, p.DealerCode, p.PaymentStatus, p.Funds, p.AccountingRecordNo, p.InterestRate, p.LoanPeriod };
                })
            });
        }).RequireAuthorization();

        // Cập nhật chứng từ kế toán theo lô — port 1:1 FrmUpdateChungTuKT → Pmt_Payment_UpdateFinancial
        app.MapPost("/api/ops/pmt-update/ctkt-batch", async (
            OpsPmtCtktBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PaymentNo)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Payment_UpdateFinancial_TableBlank", message = "Không có dữ liệu chứng từ để cập nhật." });

            var nos = rows.Select(r => r.PaymentNo!.Trim().ToUpperInvariant()).Distinct().ToList();
            var pmts = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && nos.Contains(p.PaymentNo))
                .ToDictionaryAsync(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            // Kiểm toàn lô trước khi ghi (giao dịch nguyên tử)
            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                if (!pmts.TryGetValue(no, out var p))
                    return Results.BadRequest(new { error = "Pmt_Payment_CheckDB_PaymentNotFound", paymentNo = no, message = $"Không tìm thấy thanh toán {no}!" });
                if (p.PaymentStatus != "F")
                    return Results.BadRequest(new { error = "Pmt_Payment_CheckDB_InvalidPaymentStatusNotMatch", paymentNo = no, current = p.PaymentStatus, message = $"Chỉ cập nhật chứng từ kế toán cho phiếu đã hoàn tất (F) — phiếu {no} đang là {p.PaymentStatus}." });
                if (string.IsNullOrWhiteSpace(r.NewAccountingRecordNo))
                    return Results.BadRequest(new { error = "Pmt_Payment_UpdateFinancial", paymentNo = no, message = $"Chưa nhập số chứng từ kế toán mới cho {no}." });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            var changes = new List<object>();
            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                var p = pmts[no];
                var oldNo = p.AccountingRecordNo;
                var newNo = r.NewAccountingRecordNo!.Trim();
                p.AccountingRecordNo = newNo;
                p.NewAccountingRecordNo = newNo;
                p.LogLUDateTime = now;
                p.LogLUBy = who;
                changes.Add(new { paymentNo = no, oldAccountingRecordNo = oldNo, newAccountingRecordNo = newNo });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = changes.Count, changes });
        }).RequireAuthorization();

        // Cập nhật lãi suất & kỳ hạn vay theo lô — port 1:1 FrmUpdate_Pmt_Payment + FrmMngPM.cs:2521 + Pmt_Payment_UpdateInterestRate_LoanPeriod
        app.MapPost("/api/ops/pmt-update/interest-loan-batch", async (
            OpsPmtInterestLoanBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PaymentNo)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_TableBlank", message = "Không có dữ liệu được thay đổi" });

            var nos = rows.Select(r => r.PaymentNo!.Trim().ToUpperInvariant()).Distinct().ToList();
            var pmts = await db.PmtPayments
                .Where(p => p.OrgId == t.OrgId && nos.Contains(p.PaymentNo))
                .ToDictionaryAsync(p => p.PaymentNo, StringComparer.OrdinalIgnoreCase);

            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                if (!pmts.TryGetValue(no, out var p))
                    return Results.BadRequest(new { error = "Pmt_Payment_CheckDB_PaymentNotFound", paymentNo = no, message = $"Không tìm thấy thanh toán {no}!" });
                if (IsSelfFunded(p.Funds))
                    return Results.BadRequest(new { error = $"Nguồn tiền thanh toán {no} là vốn tự có!", paymentNo = no, message = $"Nguồn tiền thanh toán {no} là vốn tự có!" });
                if (r.InterestRate is null || r.InterestRate < 0 || r.InterestRate > 100)
                    return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidInterestRate", paymentNo = no, message = $"Lãi suất thanh toán {no} phải từ 0 đến 100%!" });
                if (r.LoanPeriod is null || r.LoanPeriod <= 0)
                    return Results.BadRequest(new { error = "Pmt_Payment_UpdateInterestRate_LoanPeriod_InvalidLoanPeriod", paymentNo = no, message = $"Kỳ hạn vay thanh toán {no} phải lớn hơn 0!" });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            var allDtls = await db.PmtPaymentDetails
                .Where(d => d.OrgId == t.OrgId && nos.Contains(d.PaymentNo))
                .ToListAsync();

            var changes = new List<object>();
            foreach (var r in rows)
            {
                var no = r.PaymentNo!.Trim().ToUpperInvariant();
                var p = pmts[no];
                p.InterestRate = r.InterestRate;
                p.LoanPeriod = r.LoanPeriod;
                p.LogLUDateTime = now;
                p.LogLUBy = who;

                // Rót xuống bảng dòng khi không phải vốn tự có (BizHTC.MBBank.cs:3484)
                foreach (var d in allDtls.Where(x => string.Equals(x.PaymentNo, no, StringComparison.OrdinalIgnoreCase)))
                {
                    d.InterestRate = r.InterestRate;
                    d.LoanPeriod = r.LoanPeriod;
                }
                changes.Add(new { paymentNo = no, p.PaymentStatus, p.InterestRate, p.LoanPeriod });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = changes.Count, changes });
        }).RequireAuthorization();

        // =====================================================================
        // 5. Frm_St_MinInvBalance_Add — Thêm / Quản lý Định mức tồn kho tối thiểu
        // Nguồn: TERP.HTCClient/Views/Admin/Product/Frm_St_MinInvBalance_Add.cs
        //        DMS40/0.01.Master.cs:10130 (St_MinInvBalance_AddX / _UpdateX)
        // =====================================================================
        app.MapGet("/api/ops/mininvbalance/master", async (AppDbContext db, ITenantContext t) =>
        {
            var specs = await db.CarSpecs
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.SpecCode, specDescription = s.SpecDesc, s.ModelCode })
                .ToListAsync();

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();

            return Results.Ok(new
            {
                nextStMinInvNo = "STMIN" + DateTime.Now.ToString("yyMMddHHmmss"),
                specCount = specs.Count,
                dealerCount = dealers.Count,
                specs,
                dealers
            });
        }).RequireAuthorization();

        app.MapGet("/api/ops/mininvbalance", async (
            AppDbContext db, ITenantContext t, string? stMinInvNo, string? specCode, string? dealerCode, string? flagActive) =>
        {
            var q = db.MinInvBalances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(stMinInvNo))
            {
                var no = stMinInvNo.Trim().ToUpperInvariant();
                q = q.Where(x => x.StMinInvNo.Contains(no));
            }
            if (!string.IsNullOrWhiteSpace(flagActive))
                q = q.Where(x => x.FlagActive == flagActive.Trim());

            var specFilter = (specCode ?? "").Trim().ToUpperInvariant();
            var dealerFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            if (specFilter.Length > 0)
            {
                var matchSpecNos = db.StMinInvBalanceSpecs
                    .Where(s => s.OrgId == t.OrgId && s.SpecCode.ToUpper().Contains(specFilter))
                    .Select(s => s.StMinInvNo);
                q = q.Where(x => matchSpecNos.Contains(x.StMinInvNo));
            }
            if (dealerFilter.Length > 0)
            {
                var matchDealerNos = db.StMinInvBalanceDealers
                    .Where(d => d.OrgId == t.OrgId && d.DealerCode.ToUpper().Contains(dealerFilter))
                    .Select(d => d.StMinInvNo);
                q = q.Where(x => x.FlagAllDealer == "1" || matchDealerNos.Contains(x.StMinInvNo));
            }

            var headers = await q.OrderByDescending(x => x.Id).Take(300).AsNoTracking().ToListAsync();
            var nos = headers.Select(h => h.StMinInvNo).ToList();

            var allSpecs = await db.StMinInvBalanceSpecs
                .Where(s => s.OrgId == t.OrgId && nos.Contains(s.StMinInvNo))
                .AsNoTracking().ToListAsync();
            var allDealers = await db.StMinInvBalanceDealers
                .Where(d => d.OrgId == t.OrgId && nos.Contains(d.StMinInvNo))
                .AsNoTracking().ToListAsync();

            var specsByNo = allSpecs.GroupBy(s => s.StMinInvNo)
                .ToDictionary(g => g.Key, g => g.Select(x => x.SpecCode).OrderBy(x => x).ToList());
            var dealersByNo = allDealers.GroupBy(d => d.StMinInvNo)
                .ToDictionary(g => g.Key, g => g.Select(x => x.DealerCode).OrderBy(x => x).ToList());

            var items = headers.Select(h =>
            {
                var sp = specsByNo.TryGetValue(h.StMinInvNo, out var sl) ? sl : new List<string>();
                var dl = dealersByNo.TryGetValue(h.StMinInvNo, out var dlList) ? dlList : new List<string>();
                return new
                {
                    h.Id,
                    h.StMinInvNo,
                    h.TotalQty,
                    h.FlagAllDealer,
                    h.FlagActive,
                    h.Remark,
                    h.CreateDTime,
                    h.CreateBy,
                    h.InactiveDTime,
                    h.InactiveBy,
                    h.LogLUDateTime,
                    h.LogLUBy,
                    specCount = sp.Count,
                    dealerCount = dl.Count,
                    specs = sp,
                    dealers = dl
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapGet("/api/ops/mininvbalance/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var code = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == code);
            if (h is null) return Results.NotFound(new { error = "St_MinInvBalance_CheckDB_StMinInvNotFound", stMinInvNo = code });

            var specs = await db.StMinInvBalanceSpecs
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == code)
                .OrderBy(x => x.SpecCode)
                .Select(x => new { x.SpecCode, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();
            var dealers = await db.StMinInvBalanceDealers
                .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == code)
                .OrderBy(x => x.DealerCode)
                .Select(x => new { x.DealerCode, x.LogLUDateTime, x.LogLUBy })
                .ToListAsync();

            return Results.Ok(new { header = h, specs, dealers });
        }).RequireAuthorization();

        // Thêm định mức 3 bảng — port 1:1 Frm_St_MinInvBalance_Add.btnSave_Click + St_MinInvBalance_AddX
        app.MapPost("/api/ops/mininvbalance/add", async (
            OpsMinInvBalanceAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (!dto.TotalQty.HasValue || dto.TotalQty.Value <= 0)
                return Results.BadRequest(new { error = "St_MinInvBalance_Add_InvalidTotalQty", message = "Tổng số lượng tồn tối thiểu không hợp lệ" });

            var specs = (dto.Specs ?? new())
                .Select(s => (s ?? "").Trim().ToUpperInvariant())
                .Where(s => s.Length > 0).Distinct().ToList();
            if (specs.Count == 0)
                return Results.BadRequest(new { error = "St_MinInvBalance_Add_Input_MinInvBalanceSpecTblInvalid", message = "Không có Spec nào được chọn!" });

            var dealers = (dto.Dealers ?? new())
                .Select(d => (d ?? "").Trim().ToUpperInvariant())
                .Where(d => d.Length > 0).Distinct().ToList();

            var flagAll = (dto.FlagAllDealer ?? "0").Trim() == "1";

            // Quy tắc Frm_St_MinInvBalance_Add.cs:320-323: nếu chọn đủ tất cả đại lý đang hoạt động thì tự nâng lên FlagAllDealer='1'
            if (!flagAll && dealers.Count > 0)
            {
                var activeDealerCount = await db.Dealers
                    .CountAsync(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")));
                if (activeDealerCount > 0 && dealers.Count >= activeDealerCount)
                    flagAll = true;
            }

            if (!flagAll && dealers.Count == 0)
                return Results.BadRequest(new { error = "St_MinInvBalance_Add_Input_MinInvBalanceDealerTblInvalid", message = "Không có Đại lý nào được chọn!" });

            var who = Actor(user);
            var now = DateTime.Now;
            var stNo = string.IsNullOrWhiteSpace(dto.StMinInvNo)
                ? "STMIN" + now.ToString("yyMMddHHmmssfff")
                : dto.StMinInvNo.Trim().ToUpperInvariant();

            if (await db.MinInvBalances.AnyAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo))
                return Results.BadRequest(new { error = "St_MinInvBalance_CheckDB_StMinInvExist", stMinInvNo = stNo, message = $"Mã định mức {stNo} đã tồn tại!" });

            // Guard DMS40/0.01.Master.cs:10554-10659: 1 Spec + 1 đại lý active chỉ có 1 Rule đang hiệu lực
            var addConflict = await FindActiveMinInvBalanceConflictAsync(db, t.OrgId, null, specs, flagAll, dealers);
            if (addConflict is not null)
                return Results.BadRequest(new
                {
                    error = "St_MinInvBalance_Add_MapSpecCodeAndDealerExisted",
                    specCode = addConflict.Value.SpecCode,
                    dealerCode = addConflict.Value.DealerCode,
                    message = $"1 Spec ({addConflict.Value.SpecCode}) + 1 đại lý ({addConflict.Value.DealerCode}) chỉ được có 1 Rule đang hiệu lực!"
                });

            db.MinInvBalances.Add(new MinInvBalance
            {
                OrgId = t.OrgId,
                StMinInvNo = stNo,
                TotalQty = dto.TotalQty.Value,
                FlagAllDealer = flagAll ? "1" : "0",
                Remark = dto.Remark?.Trim(),
                CreateDTime = now,
                CreateBy = who,
                FlagActive = "1",
                LogLUDateTime = now,
                LogLUBy = who
            });

            foreach (var sp in specs)
            {
                db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec
                {
                    OrgId = t.OrgId,
                    StMinInvNo = stNo,
                    SpecCode = sp,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
            }

            // Guard nguồn 0.01.Master.cs:11767: FlagAllDealer='1' thì bảng St_MinInvBalanceDealer để rỗng
            if (!flagAll)
            {
                foreach (var dl in dealers)
                {
                    db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer
                    {
                        OrgId = t.OrgId,
                        StMinInvNo = stNo,
                        DealerCode = dl,
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stMinInvNo = stNo,
                totalQty = dto.TotalQty.Value,
                flagAllDealer = flagAll ? "1" : "0",
                specsCount = specs.Count,
                dealersCount = flagAll ? 0 : dealers.Count,
                message = "Tạo dữ liệu thành công!"
            });
        }).RequireAuthorization();

        // Cập nhật định mức (partial PUT anti-wipe: trường null giữ nguyên giá trị cũ; ghi lại bảng con khi được truyền)
        app.MapPut("/api/ops/mininvbalance/{no}", async (
            string no, OpsMinInvBalanceAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var stNo = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo);
            if (h is null) return Results.NotFound(new { error = "St_MinInvBalance_CheckDB_StMinInvNotFound", stMinInvNo = stNo });
            if (dto.TotalQty.HasValue && dto.TotalQty.Value <= 0)
                return Results.BadRequest(new { error = "St_MinInvBalance_Add_InvalidTotalQty", message = "Tổng số lượng tồn tối thiểu không hợp lệ" });

            List<string>? specs = null;
            if (dto.Specs is not null)
            {
                specs = dto.Specs.Select(s => (s ?? "").Trim().ToUpperInvariant()).Where(s => s.Length > 0).Distinct().ToList();
                if (specs.Count == 0)
                    return Results.BadRequest(new { error = "St_MinInvBalance_Add_Input_MinInvBalanceSpecTblInvalid", message = "Không có Spec nào được chọn!" });
            }

            var flagAll = (dto.FlagAllDealer ?? h.FlagAllDealer).Trim() == "1";
            List<string>? dealers = null;
            var updatingDealers = dto.Dealers is not null || dto.FlagAllDealer is not null;
            if (updatingDealers)
            {
                dealers = (dto.Dealers ?? new()).Select(d => (d ?? "").Trim().ToUpperInvariant()).Where(d => d.Length > 0).Distinct().ToList();
                if (!flagAll && dealers.Count > 0)
                {
                    var activeDealerCount = await db.Dealers
                        .CountAsync(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || (d.FlagActive == null && d.Status == "1")));
                    if (activeDealerCount > 0 && dealers.Count >= activeDealerCount)
                        flagAll = true;
                }
                if (!flagAll && dealers.Count == 0)
                {
                    var existingDealerCount = await db.StMinInvBalanceDealers.CountAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo);
                    if (dto.Dealers is not null || existingDealerCount == 0)
                        return Results.BadRequest(new { error = "St_MinInvBalance_Update_Input_MinInvBalanceDealerTblInvalid", message = "Không có Đại lý nào được chọn!" });
                }
            }

            // Guard DMS40/0.01.Master.cs:11886-12002: nếu rule đang hiệu lực, kiểm không trùng cặp (SpecCode, DealerCode) với rule active khác
            if (h.FlagActive == "1")
            {
                var effSpecs = specs ?? await db.StMinInvBalanceSpecs
                    .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo)
                    .Select(x => x.SpecCode)
                    .ToListAsync();
                var effDealers = flagAll
                    ? new List<string>()
                    : (updatingDealers && dto.Dealers is not null
                        ? dealers!
                        : await db.StMinInvBalanceDealers
                            .Where(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo)
                            .Select(x => x.DealerCode)
                            .ToListAsync());
                var putConflict = await FindActiveMinInvBalanceConflictAsync(db, t.OrgId, stNo, effSpecs, flagAll, effDealers);
                if (putConflict is not null)
                    return Results.BadRequest(new
                    {
                        error = "St_MinInvBalance_Add_MapSpecCodeAndDealerExisted",
                        specCode = putConflict.Value.SpecCode,
                        dealerCode = putConflict.Value.DealerCode,
                        message = $"1 Spec ({putConflict.Value.SpecCode}) + 1 đại lý ({putConflict.Value.DealerCode}) chỉ được có 1 Rule đang hiệu lực!"
                    });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            if (dto.TotalQty.HasValue) h.TotalQty = dto.TotalQty.Value;
            if (dto.FlagAllDealer is not null || (updatingDealers && flagAll)) h.FlagAllDealer = flagAll ? "1" : "0";
            if (dto.Remark is not null) h.Remark = dto.Remark.Trim(); // Anti-wipe
            h.LogLUDateTime = now;
            h.LogLUBy = who;

            int specsCount;
            if (specs is not null)
            {
                db.StMinInvBalanceSpecs.RemoveRange(await db.StMinInvBalanceSpecs.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo).ToListAsync());
                foreach (var sp in specs)
                    db.StMinInvBalanceSpecs.Add(new StMinInvBalanceSpec { OrgId = t.OrgId, StMinInvNo = stNo, SpecCode = sp, LogLUDateTime = now, LogLUBy = who });
                specsCount = specs.Count;
            }
            else
            {
                specsCount = await db.StMinInvBalanceSpecs.CountAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo);
            }

            int dealersCount;
            if (updatingDealers && (flagAll || dto.Dealers is not null))
            {
                db.StMinInvBalanceDealers.RemoveRange(await db.StMinInvBalanceDealers.Where(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo).ToListAsync());
                if (!flagAll && dealers is not null)
                    foreach (var dl in dealers)
                        db.StMinInvBalanceDealers.Add(new StMinInvBalanceDealer { OrgId = t.OrgId, StMinInvNo = stNo, DealerCode = dl, LogLUDateTime = now, LogLUBy = who });
                dealersCount = flagAll ? 0 : (dealers?.Count ?? 0);
            }
            else
            {
                dealersCount = h.FlagAllDealer == "1" ? 0 : await db.StMinInvBalanceDealers.CountAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo);
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                stMinInvNo = stNo,
                h.TotalQty,
                h.FlagAllDealer,
                h.Remark,
                specsCount,
                dealersCount
            });
        }).RequireAuthorization();

        app.MapPost("/api/ops/mininvbalance/{no}/inactivate", async (string no, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var stNo = (no ?? "").Trim().ToUpperInvariant();
            var h = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StMinInvNo == stNo);
            if (h is null) return Results.NotFound(new { error = "St_MinInvBalance_CheckDB_StMinInvNotFound", stMinInvNo = stNo });
            if (h.FlagActive == "0") return Results.BadRequest(new { error = "St_MinInvBalance_CheckDB_FlagActiveNotMatched", message = "Định mức đã ngừng hiệu lực." });

            var who = Actor(user);
            var now = DateTime.Now;
            h.FlagActive = "0";
            h.InactiveDTime = now;
            h.InactiveBy = who;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.StMinInvNo, h.FlagActive, h.InactiveDTime, h.InactiveBy });
        }).RequireAuthorization();

        // =====================================================================
        // 6. FrmAuto_MapVIN_StorageRate — Cấu hình Tỷ lệ phân bổ kho Map VIN tự động DMS 4.0
        // Nguồn: TERP.HTCClient/Views/Admin/DMS40/FrmAuto_MapVIN_StorageRate.cs
        //        DMS40/zTemp.0.20.MapVIN.cs:76743-77700 (Auto_MapVIN_StorageRate_Get/_GetWH/_Save)
        // =====================================================================
        app.MapGet("/api/ops/automapvin-storagerate/masters", async (AppDbContext db, ITenantContext t) =>
        {
            var storages = await db.Storages.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.StorageCode)
                .Select(s => new { s.StorageCode, s.StorageName })
                .ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelCode)
                .Select(m => new { m.ModelCode, m.ModelName })
                .ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1")
                .OrderBy(s => s.ModelCode).ThenBy(s => s.SpecCode)
                .Select(s => new { s.ModelCode, s.SpecCode, specDescription = s.SpecDesc })
                .ToListAsync();
            // Distinct theo (ModelCode, ColorExtCode) đúng #tblMst_CarColor trong nguồn
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.ColorExtCode != null && c.ColorExtCode != "")
                .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN })
                .ToListAsync())
                .GroupBy(c => c.ModelCode + "|#|" + c.ColorExtCode)
                .Select(g => g.First())
                .OrderBy(c => c.ModelCode).ThenBy(c => c.ColorExtCode)
                .ToList();

            return Results.Ok(new { storages, models, specs, colors });
        }).RequireAuthorization();

        app.MapGet("/api/ops/automapvin-storagerate", async (
            AppDbContext db, ITenantContext t, string? storageCode, string? modelCode, string? specCode, string? colorExtCode,
            int? recordStart, int? recordCount, string? source) =>
        {
            var q = db.AutoMapVinStorageRates.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storageCode)) q = q.Where(r => r.StorageCode == storageCode.Trim());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(r => r.ModelCode == modelCode.Trim());
            if (!string.IsNullOrWhiteSpace(specCode)) q = q.Where(r => r.SpecCode == specCode.Trim());
            if (!string.IsNullOrWhiteSpace(colorExtCode)) q = q.Where(r => r.ColorExtCode == colorExtCode.Trim());

            var all = await q.OrderBy(r => r.StorageCode).ThenBy(r => r.ModelCode)
                .ThenBy(r => r.SpecCode).ThenBy(r => r.ColorExtCode).AsNoTracking().ToListAsync();
            var myCount = all.Count;
            var start = Math.Max(0, recordStart ?? 0);
            var count = recordCount ?? myCount;
            var page = all.Skip(start).Take(count <= 0 ? myCount : count).ToList();

            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId)
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync())
                .GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First().ModelName);
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.ModelCode, s.SpecCode, s.SpecDesc }).ToListAsync())
                .GroupBy(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);
            var colors = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorExtCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync())
                .GroupBy(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            var items = page.Select((r, i) => new
            {
                myIdxSeq = start + i,
                r.StorageCode,
                r.ModelCode,
                mcm_ModelName = models.TryGetValue(r.ModelCode, out var mn) ? mn : null,
                r.SpecCode,
                mcs_SpecDescription = specs.TryGetValue(r.ModelCode + "|#|" + r.SpecCode, out var sd) ? sd : null,
                r.ColorExtCode,
                mcc_ColorExtName = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc) ? cc.ColorExtName : null,
                mcc_ColorExtNameVN = colors.TryGetValue(r.ModelCode + "|#|" + r.ColorExtCode, out var cc2) ? cc2.ColorExtNameVN : null,
                r.MBVal,
                r.MTVal,
                r.MNVal,
                r.LogLUDateTime,
                r.LogLUBy
            }).ToList();

            return Results.Ok(new
            {
                MySummaryTable = new[] { new { MyCount = myCount } },
                Auto_MapVIN_StorageRate = items,
                count = myCount,
                recordStart = start,
                recordCount = count,
                sameDbAsMain = string.Equals(source, "wh", StringComparison.OrdinalIgnoreCase),
                items
            });
        }).RequireAuthorization();

        // Lưu hàng loạt 2 pha đúng 1:1 FrmAuto_MapVIN_StorageRate.btnSave_Click (DeleteRows FlagIsDelete="1" trước, UpsertRows FlagIsDelete="0" sau)
        app.MapPost("/api/ops/automapvin-storagerate/batch-save", async (
            OpsAutoMapVinStorageRateBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var delRows = dto.DeleteRows ?? new();
            var upsertRows = dto.UpsertRows ?? new();
            if (delRows.Count == 0 && upsertRows.Count == 0)
                return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_Input_Auto_MapVIN_StorageRateTblNotFound", message = "Không có dòng dữ liệu thay đổi." });

            var storages = (await db.Storages.Where(s => s.OrgId == t.OrgId).Select(s => s.StorageCode).ToListAsync()).ToHashSet();
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => m.ModelCode).ToListAsync()).ToHashSet();
            var specKeys = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.ModelCode, s.SpecCode }).ToListAsync())
                .Select(s => (s.ModelCode ?? "") + "|#|" + s.SpecCode).ToHashSet();
            var colorKeys = (await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorExtCode }).ToListAsync())
                .Select(c => (c.ModelCode ?? "") + "|#|" + (c.ColorExtCode ?? "")).ToHashSet();

            // Kiểm toàn bộ dòng hợp lệ trước khi ghi (mã lỗi khớp 1:1 Auto_MapVIN_StorageRate_Save)
            foreach (var r in delRows.Concat(upsertRows))
            {
                var sc = (r.StorageCode ?? "").Trim();
                var mc = (r.ModelCode ?? "").Trim();
                var sp = (r.SpecCode ?? "").Trim();
                var ce = (r.ColorExtCode ?? "").Trim();
                if (!storages.Contains(sc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidStorageCode", storageCode = sc });
                if (!models.Contains(mc))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidModelCode", modelCode = mc });
                if (!specKeys.Contains(mc + "|#|" + sp))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidSpecCode", modelCode = mc, specCode = sp });
                if (!colorKeys.Contains(mc + "|#|" + ce))
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidColorExtCode", modelCode = mc, colorExtCode = ce });
                if ((r.MBVal ?? 0m) < 0 || (r.MTVal ?? 0m) < 0 || (r.MNVal ?? 0m) < 0)
                    return Results.BadRequest(new { error = "Auto_MapVIN_StorageRate_Save_InvalidValue", check = new { r.MBVal, r.MTVal, r.MNVal } });
            }

            // Guard nguồn DMS40/zTemp.0.20.MapVIN.cs:77525-77538: bắt buộc tổng MB + MT + MN == 100% trên mọi dòng thêm/sửa (không cho phép bypass)
            foreach (var r in upsertRows)
            {
                var mb = r.MBVal ?? 0m;
                var mt = r.MTVal ?? 0m;
                var mn = r.MNVal ?? 0m;
                if (mb < 0m || mb > 100m || mt < 0m || mt > 100m || mn < 0m || mn > 100m || (mb + mt + mn) != 100m)
                    return Results.BadRequest(new
                    {
                        error = "Auto_MapVIN_StorageRate_Save_InvalidValue",
                        message = "Tổng tỷ lệ Cầu map Miền Bắc(%) + Tỷ lệ Cầu map Miền Trung(%) + Tỷ lệ Cầu map Miền Nam(%) phải bằng đúng 100%!",
                        check = new { r.StorageCode, r.ModelCode, r.SpecCode, r.ColorExtCode, mb, mt, mn, totalVal = mb + mt + mn }
                    });
            }

            var who = Actor(user);
            var now = DateTime.Now;
            var existing = await db.AutoMapVinStorageRates.Where(x => x.OrgId == t.OrgId).ToListAsync();

            // Pha 1: DeleteRows (FlagIsDelete = "1")
            var delKeys = delRows.Select(r => ((r.StorageCode ?? "").Trim(), (r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var toDeletePhase1 = existing.Where(x => delKeys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode))).ToList();
            db.AutoMapVinStorageRates.RemoveRange(toDeletePhase1);

            // Pha 2: UpsertRows (FlagIsDelete = "0": xóa bộ bốn cũ rồi chèn lại)
            var upsertKeys = upsertRows.Select(r => ((r.StorageCode ?? "").Trim(), (r.ModelCode ?? "").Trim(), (r.SpecCode ?? "").Trim(), (r.ColorExtCode ?? "").Trim())).ToHashSet();
            var toReplacePhase2 = existing
                .Where(x => !delKeys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode))
                         && upsertKeys.Contains((x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode)))
                .ToList();
            db.AutoMapVinStorageRates.RemoveRange(toReplacePhase2);

            int inserted = 0;
            foreach (var r in upsertRows)
            {
                db.AutoMapVinStorageRates.Add(new AutoMapVinStorageRate
                {
                    OrgId = t.OrgId,
                    StorageCode = (r.StorageCode ?? "").Trim(),
                    ModelCode = (r.ModelCode ?? "").Trim(),
                    SpecCode = (r.SpecCode ?? "").Trim(),
                    ColorExtCode = (r.ColorExtCode ?? "").Trim(),
                    MBVal = r.MBVal ?? 0m,
                    MTVal = r.MTVal ?? 0m,
                    MNVal = r.MNVal ?? 0m,
                    LogLUDateTime = now,
                    LogLUBy = who
                });
                inserted++;
            }

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deleted = toDeletePhase1.Count,
                replaced = toReplacePhase2.Count,
                inserted,
                message = "Lưu thành công!"
            });
        }).RequireAuthorization();

        // Wave 5: đăng ký 8 màn hình 2010.HTC tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave5Endpoints();
        // Wave 6: đăng ký 12 màn hình Operations/Admin/System/Utility tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave6Endpoints();
        // Wave 7: đăng ký 12 màn hình Operations/Admin/System/Common/Portal/Utility tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave7Endpoints();
        // Wave 8: đăng ký 12 màn hình Operations/Admin/System/Common/Utility/Client Portals tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave8Endpoints();
        // Wave 9: đăng ký 12 màn hình Operations/Common/Utility/Bank/DMS40/ServiceClient tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave9Endpoints();
        // Wave 10: đăng ký 12 màn hình Operations/Common/Utility/Popup/Bank/DMS40/ServiceClient tách riêng (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave10Endpoints();
        // Wave 11: đăng ký 14 màn hình Operations/Common/Utility/Popup/Support còn lại trên master (0 dòng sửa thêm trong Program.cs)
        app.MapOperationsWave11Endpoints();

        return app;
    }
}

public sealed record OpsApproveDoMultiFillDto(List<string>? Vins, DateTime? DeliveryEndDate, string? DeliveryRemark);
public sealed record OpsApproveDoProcessDto(int ModeApprove, bool Approved, string? Reason = null);
public sealed record OpsChangeCarColorRowDto(string? CarId, string? DealerCode, string? SOCode, string? ModelCode, string? ModelName, string? SpecCode, string? RootSpec, string? SpecDescription, string? ColorCodeOld, string? ColorCodeNew);
public sealed record OpsChangeCarColorSaveDto(List<OpsChangeCarColorRowDto>? Rows, string? FlagDirect = "1");
public sealed record OpsOptionUpdatePmtValidateDto(string? OptionSelect, List<string>? PaymentNos);
public sealed record OpsPmtCtktRowDto(string? PaymentNo, string? NewAccountingRecordNo);
public sealed record OpsPmtCtktBatchDto(List<OpsPmtCtktRowDto>? Rows);
public sealed record OpsPmtInterestLoanRowDto(string? PaymentNo, decimal? InterestRate, decimal? LoanPeriod);
public sealed record OpsPmtInterestLoanBatchDto(List<OpsPmtInterestLoanRowDto>? Rows);
public sealed record OpsMinInvBalanceAddDto(string? StMinInvNo, int? TotalQty, string? FlagAllDealer, List<string>? Specs, List<string>? Dealers, string? Remark = null);
public sealed record OpsAutoMapVinStorageRateRowDto(string? StorageCode, string? ModelCode, string? SpecCode, string? ColorExtCode, decimal? MBVal, decimal? MTVal, decimal? MNVal);
public sealed record OpsAutoMapVinStorageRateBatchDto(List<OpsAutoMapVinStorageRateRowDto>? DeleteRows, List<OpsAutoMapVinStorageRateRowDto>? UpsertRows, bool? StrictWinFormCheck = true);

using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 6 của Module Service (tách độc lập hoàn toàn, KHÔNG chạm Program.cs) — port 1:1 12 màn hình Service:
/// 1.  FrmDealerHistoryShareDisplay.cs              → /ser_dealer_history_share_display.html      + /api/mod-service/dealer-history-share*
/// 2.  FrmOnlyCarSearchPublic.cs                    → /ser_only_car_search_public.html            + /api/mod-service/only-car-public*
/// 3.  FrmSharePartHTC.cs                           → /ser_share_part_htc.html                    + /api/mod-service/share-parts-htc*
/// 4.  FrmPartInvSearch.cs                          → /ser_part_inv_search.html                   + /api/mod-service/part-inv-search*
/// 5.  FrmParamInventory.cs                         → /ser_param_inventory.html                   + /api/mod-service/param-inventory*
/// 6.  FrmGroupRepairSearch.cs (+Create)            → /ser_group_repair_search.html               + /api/mod-service/group-repairs*
/// 7.  FrmReportInOutStockHTC.cs                    → /ser_report_in_out_stock_htc.html           + /api/mod-service/report-in-out-stock-htc*
/// 8.  FrmRpt_InventoryBalance_GroupByPartHTC.cs    → /ser_rpt_inv_balance_group_by_part_htc.html + /api/mod-service/rpt-inv-balance-group-by-part-htc*
/// 9.  FrmChartWarrantyArea.cs                      → /ser_chart_warranty_area.html                + /api/mod-service/chart-warranty/area*
/// 10. FrmChartWarrantyModel.cs                     → /ser_chart_warranty_model.html               + /api/mod-service/chart-warranty/model*
/// 11. FrmChartWarrantyMonth.cs                     → /ser_chart_warranty_month.html               + /api/mod-service/chart-warranty/month*
/// 12. FrmListDealerUpdate.cs                       → /ser_list_dealer_update.html                + /api/mod-service/campaign-marketing/dealers*
/// </summary>
public static class ServiceModuleWave6Endpoints
{
    private static readonly Regex GroupRNoSpecialRegex = new(@"[^a-zA-Z0-9_\-\.]", RegexOptions.Compiled);

    public static void MapServiceWave6Endpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 0. DANH MỤC TRA CỨU DÙNG CHUNG WAVE 6
        // =========================================================================
        g.MapGet("/wave6-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new
                {
                    dealerCode = d.DealerCode,
                    dealerName = d.DealerName,
                    flagDealerHTC = d.FlagDealerHTC
                })
                .ToListAsync();

            var htcDealers = dealers
                .Where(d => !string.Equals(d.dealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.dealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.dealerCode, "VNN040", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.dealerCode, "VNN054", StringComparison.OrdinalIgnoreCase)
                    && (d.flagDealerHTC == "1" || dealers.All(x => string.IsNullOrWhiteSpace(x.flagDealerHTC))))
                .ToList();

            var parts = await db.ServiceParts
                .Where(p => p.OrgId == t.OrgId && p.FlagActive == "1")
                .OrderBy(p => p.PartCode)
                .Select(p => new
                {
                    partCode = p.PartCode,
                    partName = p.PartName ?? p.PartCode,
                    unit = p.Unit ?? ""
                })
                .ToListAsync();

            var campaigns = await db.CampaignMarketings
                .Where(c => c.OrgId == t.OrgId)
                .OrderByDescending(c => c.CreateDTime)
                .Select(c => new
                {
                    camMarketingNo = c.CamMarketingNo,
                    camMarketingName = c.CamMarketingName,
                    camMarketingStatus = c.CamMarketingStatus,
                    conditionDealer = c.ConditionDealer ?? ""
                })
                .ToListAsync();

            return Results.Ok(new
            {
                dealers,
                htcDealers,
                parts,
                campaigns,
                mccMethods = new[]
                {
                    new { code = "FIFO", name = "Nhập trước xuất trước (FIFO)" },
                    new { code = "Average", name = "Bình quân gia quyền (Average)" }
                },
                dateMccOptions = new[]
                {
                    new { code = "ByInputStock", name = "Tự động tính sau mỗi lần nhập" },
                    new { code = "ByManual", name = "Người dùng chỉ định tính giá vốn" }
                }
            });
        });

        // =========================================================================
        // MÀN 1: FrmDealerHistoryShareDisplay.cs — Chi tiết lịch sử sửa chữa xe chia sẻ
        // =========================================================================
        g.MapGet("/dealer-history-share", async (
            AppDbContext db, ITenantContext t,
            long? roId, string? roNo, string? plateNo, string? frameNo, string? currentDealerCode) =>
        {
            var roNoClean = (roNo ?? "").Trim().ToUpperInvariant();
            if (roNoClean.StartsWith("LS-", StringComparison.OrdinalIgnoreCase))
                roNoClean = roNoClean[3..];
            var plateClean = (plateNo ?? "").Trim().ToUpperInvariant();
            var frameClean = (frameNo ?? "").Trim().ToUpperInvariant();

            if (!roId.HasValue && roNoClean.Length == 0 && plateClean.Length == 0 && frameClean.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Get",
                    message = "Chưa nhập thông tin tìm kiếm (ROID / Số lệnh / Biển số / Số khung)!"
                });
            }

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (roId.HasValue) q = q.Where(r => r.Id == roId.Value);
            if (roNoClean.Length > 0) q = q.Where(r => r.RONo.ToUpper() == roNoClean);
            if (plateClean.Length > 0) q = q.Where(r => r.LicensePlate.ToUpper() == plateClean);
            if (frameClean.Length > 0) q = q.Where(r => r.Vin != null && r.Vin.ToUpper() == frameClean);

            var ros = await q.OrderByDescending(r => r.CheckInDate ?? r.CreatedAt).Take(50).AsNoTracking().ToListAsync();
            var dealerMap = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gg => gg.Key, gg => gg.First().DealerName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

            var curDl = (currentDealerCode ?? "").Trim();
            var items = ros.Select(r =>
            {
                var dlCode = r.DealerCode ?? "";
                var sameDealer = curDl.Length == 0 || string.Equals(curDl, dlCode, StringComparison.OrdinalIgnoreCase);
                return new
                {
                    roId = r.Id,
                    roNo = sameDealer ? "LS-" + r.RONo : "",
                    rawRoNo = r.RONo,
                    dealerCode = dlCode,
                    dealerName = dealerMap.TryGetValue(dlCode, out var dn) ? dn : dlCode,
                    sameDealer,
                    advisor = sameDealer ? (r.Creator ?? r.Assistant ?? "") : "",
                    plateNo = r.LicensePlate,
                    frameNo = r.Vin ?? "",
                    engineNo = r.EngineNo ?? "",
                    modelName = r.TrademarkNameModel ?? r.ModelID ?? "",
                    colorCode = r.ColorCode ?? "",
                    tradeMarkCode = r.TradeMarkCode ?? "",
                    cusName = r.CusName ?? "",
                    cusPhone = ServiceModuleConst.CombineCusPhone(r.CusTel, r.CusMobile),
                    cusAddress = r.CusAddress ?? "",
                    km = r.Km ?? "",
                    cusRequest = r.CusRequest ?? "",
                    carStatus = r.CarStatus ?? "",
                    status = r.Status,
                    checkInDate = r.CheckInDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
                    actualDeliveryDate = r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? ""
                };
            }).ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/dealer-history-share/{roId:long}", async (
            long roId, AppDbContext db, ITenantContext t, string? currentDealerCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Get",
                    message = $"Không tìm thấy lệnh sửa chữa Id={roId}!"
                });
            }

            var payload = await BuildDealerHistoryShareDetailAsync(db, t.OrgId, ro, currentDealerCode);
            return Results.Ok(payload);
        });

        g.MapGet("/dealer-history-share/{roId:long}/export", async (
            long roId, AppDbContext db, ITenantContext t, string? currentDealerCode) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_RO_Get",
                    message = $"Không tìm thấy lệnh sửa chữa Id={roId}!"
                });
            }

            var detail = await BuildDealerHistoryShareDetailAsync(db, t.OrgId, ro, currentDealerCode);
            var sb = new StringBuilder();
            sb.AppendLine("Nhom,Ma,Ten,DVT/Doi tuong,So luong/KTV,To ky thuat,Ghi chu");
            foreach (var s in detail.ServiceItems)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc("Cong viec"),
                    CsvEsc(s.SerCode),
                    CsvEsc(s.SerName),
                    CsvEsc(s.ExpenseTypeValue),
                    CsvEsc(s.EngineerName),
                    CsvEsc(s.GroupRName),
                    CsvEsc(s.Result)));
            }
            foreach (var p in detail.PartItems)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc("Phu tung"),
                    CsvEsc(p.PartCode),
                    CsvEsc(p.VieName),
                    CsvEsc(p.Unit + " / " + p.ExpenseTypeValue),
                    p.Need.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(""),
                    CsvEsc(p.Note)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"DealerHistoryShare_{ro.RONo}.csv");
        });

        // =========================================================================
        // MÀN 2: FrmOnlyCarSearchPublic.cs — Tra cứu xe chia sẻ công khai giữa đại lý
        // =========================================================================
        g.MapGet("/only-car-public", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? frameNo,
            int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 200)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CustomerCar_Get",
                    message = "Thông số phân trang (page / pageSize) không hợp lệ!"
                });
            }

            var (total, items) = await BuildOnlyCarPublicQueryAsync(db, t.OrgId, cusName, plateNo, frameNo, page, pageSize);
            var pageCount = total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize);
            return Results.Ok(new { total, page, pageSize, pageCount, items });
        });

        g.MapGet("/only-car-public/export", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? frameNo) =>
        {
            var (_, items) = await BuildOnlyCarPublicQueryAsync(db, t.OrgId, cusName, plateNo, frameNo, 1, 0);
            var sb = new StringBuilder();
            sb.AppendLine("Bien so,So khung,So may,Model,Nhan hieu,Mau xe,Ngay DK bao hanh,Ngay het han BH,Ngay KH xac nhan BH,Dai ly");
            foreach (var x in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(x.PlateNo),
                    CsvEsc(x.FrameNo),
                    CsvEsc(x.EngineNo),
                    CsvEsc(x.ModelName),
                    CsvEsc(x.TradeMarkCode),
                    CsvEsc(x.ColorCode),
                    CsvEsc(x.WarrantyRegistrationDate),
                    CsvEsc(x.WarrantyExpiresDate),
                    CsvEsc(x.CusConfirmedWarrantyDate),
                    CsvEsc(x.DealerCode)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "OnlyCarSearchPublic.csv");
        });

        // =========================================================================
        // MÀN 3: FrmSharePartHTC.cs — Tra cứu tồn kho phụ tùng chia sẻ HTC
        // =========================================================================
        g.MapGet("/share-parts-htc", async (
            AppDbContext db, ITenantContext t,
            string? partCode, string? partName, string? dealerCode) =>
        {
            var dlF = (dealerCode ?? "").Trim();
            if (dlF is "HTC" or "FL001" or "VNN040" or "VNN054")
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SP_SharePart_Get",
                    message = $"Mã đại lý '{dlF}' không thuộc phạm vi chia sẻ phụ tùng đại lý HTC!"
                });
            }

            var items = await BuildSharePartsHtcAsync(db, t.OrgId, partCode, partName, dlF);
            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/share-parts-htc/export", async (
            AppDbContext db, ITenantContext t,
            string? partCode, string? partName, string? dealerCode) =>
        {
            var dlF = (dealerCode ?? "").Trim();
            if (dlF is "HTC" or "FL001" or "VNN040" or "VNN054")
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SP_SharePart_Get",
                    message = $"Mã đại lý '{dlF}' không thuộc phạm vi chia sẻ phụ tùng đại lý HTC!"
                });
            }

            var items = await BuildSharePartsHtcAsync(db, t.OrgId, partCode, partName, dlF);
            var sb = new StringBuilder();
            sb.AppendLine("Ma phu tung,Ten phu tung,DVT,SL ton,SL toi thieu,SL chia se,Ghi chu,Ma dai ly,Ten dai ly");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    CsvEsc(r.Unit),
                    r.InStockQuantity.ToString("0.##", CultureInfo.InvariantCulture),
                    r.MinQuantity.ToString("0.##", CultureInfo.InvariantCulture),
                    r.QuantityShare.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.Remark),
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.DealerName)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "SharePartHTC.csv");
        });

        // =========================================================================
        // MÀN 4: FrmPartInvSearch.cs — Tra cứu phụ tùng trong kho (InStockQuantity > 0)
        // =========================================================================
        g.MapGet("/part-inv-search", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? partCode, string? partName, string? dealerCode,
            int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 200)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_Part_Get_InvSearch",
                    message = "Thông số phân trang không hợp lệ!"
                });
            }

            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : dealerCode;
            var (total, items) = await BuildPartInvSearchAsync(db, t.OrgId, partCode, partName, effectiveDealer, page, pageSize);
            var pageCount = total == 0 ? 0 : (int)Math.Ceiling(total / (double)pageSize);
            return Results.Ok(new { total, page, pageSize, pageCount, items });
        });

        g.MapGet("/part-inv-search/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? partCode, string? partName, string? dealerCode) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : dealerCode;
            var (_, items) = await BuildPartInvSearchAsync(db, t.OrgId, partCode, partName, effectiveDealer, 1, 0);
            var sb = new StringBuilder();
            sb.AppendLine("Ma PT,Ten PT,Ten TA,DVT,Gia hieu luc,VAT %,Model,SL con,Vi tri,Ma vi tri,Nhom PT,Loai PT,Dai ly");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    CsvEsc(r.EngName),
                    CsvEsc(r.Unit),
                    r.PriceEffect.ToString("0.##", CultureInfo.InvariantCulture),
                    r.VAT.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.Model),
                    r.InStockQuantity.ToString("0.##", CultureInfo.InvariantCulture),
                    CsvEsc(r.LocationCode),
                    CsvEsc(r.LocationID),
                    CsvEsc(r.PartGroupName),
                    CsvEsc(r.PartTypeName),
                    CsvEsc(r.DealerCode)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "PartInvSearch.csv");
        });

        // =========================================================================
        // MÀN 5: FrmParamInventory.cs — Tham số phương pháp tính giá vốn (Mst_Param)
        // =========================================================================
        g.MapGet("/param-inventory", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealerCode) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = scope is not null ? scope : (dealerCode ?? "").Trim();
            if (dl.Length == 0 && scope is null)
            {
                dl = await db.Dealers.Where(d => d.OrgId == t.OrgId).OrderBy(d => d.DealerCode).Select(d => d.DealerCode).FirstOrDefaultAsync() ?? "HTC01";
            }

            var all = await db.MstParams
                .Where(x => x.OrgId == t.OrgId && x.ParamType == "MCC" && x.DealerCode.ToUpper() == dl.ToUpper())
                .AsNoTracking().ToListAsync();

            var mcc = all.FirstOrDefault(x => string.Equals(x.ParamCode, "MCC", StringComparison.OrdinalIgnoreCase));
            var dateMcc = all.FirstOrDefault(x => string.Equals(x.ParamCode, "DateMCC", StringComparison.OrdinalIgnoreCase));

            var method = mcc?.ParamValue;
            if (string.IsNullOrWhiteSpace(method)) method = "FIFO";
            var calcTime = string.Equals(method, "FIFO", StringComparison.OrdinalIgnoreCase)
                ? ""
                : (string.IsNullOrWhiteSpace(dateMcc?.ParamValue) ? "ByInputStock" : dateMcc!.ParamValue!);

            return Results.Ok(new
            {
                dealerCode = dl,
                methodCostCapital = method,
                dateMCC = calcTime,
                logLUDateTime = mcc?.LogLUDateTime ?? dateMcc?.LogLUDateTime,
                logLUBy = mcc?.LogLUBy ?? dateMcc?.LogLUBy ?? ""
            });
        });

        g.MapPut("/param-inventory", async (ModParamInventorySaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = (dto.DealerCode ?? "").Trim();
            if (dl.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Mst_Param_Update",
                    message = "Mã đại lý không được để trống!"
                });
            }
            if (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Mst_Param_Update",
                    message = $"Không có quyền cập nhật tham số của đại lý '{dl}' (phạm vi: '{scope}')!"
                });
            }

            var method = (dto.MethodCostCapital ?? "").Trim();
            if (!string.Equals(method, "FIFO", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(method, "Average", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Mst_Param_Update",
                    message = "Phương pháp tính giá vốn phải là 'FIFO' hoặc 'Average'!"
                });
            }

            var normalizedMethod = string.Equals(method, "FIFO", StringComparison.OrdinalIgnoreCase) ? "FIFO" : "Average";
            var dateMcc = (dto.DateMCC ?? "").Trim();
            if (normalizedMethod == "Average")
            {
                if (dateMcc.Length == 0)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Mst_Param_Update",
                        message = "Bạn chưa chọn thời điểm tính giá vốn!"
                    });
                }
                if (dateMcc is not ("ByInputStock" or "ByManual"))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Mst_Param_Update",
                        message = "Thời điểm tính giá vốn chỉ nhận 'ByInputStock' hoặc 'ByManual'!"
                    });
                }
            }
            else
            {
                dateMcc = "";
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = GetActor(user);
                var now = DateTime.Now;
                var existing = await db.MstParams
                    .Where(x => x.OrgId == t.OrgId && x.ParamType == "MCC" && x.DealerCode.ToUpper() == dl.ToUpper())
                    .ToListAsync();

                void UpsertParam(string code, string val, string desc)
                {
                    var row = existing.FirstOrDefault(x => string.Equals(x.ParamCode, code, StringComparison.OrdinalIgnoreCase));
                    if (row is null)
                    {
                        db.MstParams.Add(new MstParam
                        {
                            OrgId = t.OrgId,
                            DealerCode = dl,
                            ParamCode = code,
                            ParamType = "MCC",
                            ParamValue = val,
                            Description = desc,
                            LogLUDateTime = now,
                            LogLUBy = who
                        });
                    }
                    else
                    {
                        row.ParamValue = val;
                        row.LogLUDateTime = now;
                        row.LogLUBy = who;
                    }
                }

                UpsertParam("MCC", normalizedMethod, "Phương pháp tính giá vốn kho phụ tùng");
                UpsertParam("DateMCC", dateMcc, "Thời điểm tính giá vốn kho phụ tùng");

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    saved = true,
                    dealerCode = dl,
                    methodCostCapital = normalizedMethod,
                    dateMCC = dateMcc,
                    logLUDateTime = now,
                    logLUBy = who
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // MÀN 6: FrmGroupRepairSearch.cs (+Create) — Quản lý tổ kỹ thuật (Ser_GroupRepair)
        // =========================================================================
        g.MapGet("/group-repairs", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? groupRNo, string? groupRName, string? dealerCode, string? isActive) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : dealerCode;
            var items = await BuildGroupRepairQueryAsync(db, t.OrgId, groupRNo, groupRName, effectiveDealer, isActive);
            return Results.Ok(new { total = items.Count, items });
        });

        g.MapGet("/group-repairs/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? groupRNo, string? groupRName, string? dealerCode, string? isActive) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var effectiveDealer = scope is not null ? scope : dealerCode;
            var items = await BuildGroupRepairQueryAsync(db, t.OrgId, groupRNo, groupRName, effectiveDealer, isActive);
            var sb = new StringBuilder();
            sb.AppendLine("GroupRID,Ma to ky thuat,Ten to ky thuat,Dai ly,Ghi chu,Trang thai");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    r.Id.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(r.GroupRNo),
                    CsvEsc(r.GroupRName),
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.Note),
                    CsvEsc(r.IsActive == "1" ? "Hoat dong" : "Ngung")));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "GroupRepair.csv");
        });

        g.MapPost("/group-repairs", async (ModGroupRepairSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var rNo = (dto.GroupRNo ?? "").Trim().ToUpperInvariant();
            var rName = (dto.GroupRName ?? "").Trim();
            var dl = scope is not null ? (string.IsNullOrWhiteSpace(dto.DealerCode) ? scope : dto.DealerCode.Trim()) : (dto.DealerCode ?? "").Trim();
            if (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_DealerEmpty",
                    message = $"Không có quyền tạo tổ kỹ thuật cho đại lý '{dl}' (phạm vi: '{scope}')!"
                });
            }

            if (rNo.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty",
                    message = "Mã tổ kỹ thuật không được để trống!"
                });
            }
            if (GroupRNoSpecialRegex.IsMatch(rNo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty",
                    message = "Mã tổ kỹ thuật không được nhập ký tự đặc biệt!"
                });
            }
            if (dl.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_DealerEmpty",
                    message = "Mã đại lý không được để trống!"
                });
            }
            if (rName.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty",
                    message = "Tên tổ kỹ thuật không được để trống!"
                });
            }

            var dup = await db.GroupRepairs.AnyAsync(x =>
                x.OrgId == t.OrgId && x.GroupRNo.ToUpper() == rNo && (x.DealerCode ?? "").ToUpper() == dl.ToUpper());
            if (dup)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepairNo_Exist",
                    message = $"Mã tổ kỹ thuật '{rNo}' đã tồn tại ở đại lý '{dl}'!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = GetActor(user);
                var now = DateTime.Now;
                var entity = new GroupRepair
                {
                    OrgId = t.OrgId,
                    GroupRNo = rNo,
                    GroupRName = rName,
                    DealerCode = dl,
                    Note = dto.Note?.Trim(),
                    IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : ServiceModuleConst.StandardizeFlag(dto.IsActive),
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    CreatedAt = now,
                    UpdatedAt = now
                };
                db.GroupRepairs.Add(entity);
                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    saved = true,
                    id = entity.Id,
                    groupRID = entity.Id,
                    groupRNo = entity.GroupRNo,
                    groupRName = entity.GroupRName,
                    dealerCode = entity.DealerCode ?? "",
                    note = entity.Note ?? "",
                    isActive = entity.IsActive ?? "1"
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapPut("/group-repairs/{id:long}", async (long id, ModGroupRepairSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var entity = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null || (scope is not null && !string.Equals(entity.DealerCode, scope, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepairNo_NotFound",
                    message = $"Không tìm thấy tổ kỹ thuật Id={id}!"
                });
            }

            // Anti-wipe: giữ nguyên giá trị cũ nếu payload không gửi (null)
            var rNo = dto.GroupRNo is null ? entity.GroupRNo : dto.GroupRNo.Trim().ToUpperInvariant();
            var rName = dto.GroupRName is null ? entity.GroupRName : dto.GroupRName.Trim();
            var dl = dto.DealerCode is null ? (entity.DealerCode ?? "") : dto.DealerCode.Trim();
            if (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_DealerEmpty",
                    message = $"Không có quyền chuyển tổ kỹ thuật sang đại lý '{dl}'!"
                });
            }

            if (rNo.Length == 0 || GroupRNoSpecialRegex.IsMatch(rNo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_GroupRepairNoEmpty",
                    message = "Mã tổ kỹ thuật không hợp lệ hoặc bị trống!"
                });
            }
            if (dl.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_DealerEmpty",
                    message = "Mã đại lý không được để trống!"
                });
            }
            if (rName.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepair_GroupRepairNameEmpty",
                    message = "Tên tổ kỹ thuật không được để trống!"
                });
            }

            var dup = await db.GroupRepairs.AnyAsync(x =>
                x.OrgId == t.OrgId && x.Id != id && x.IsActive == "1"
                && x.GroupRNo.ToUpper() == rNo && (x.DealerCode ?? "").ToUpper() == dl.ToUpper());
            if (dup)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepairNo_Exist",
                    message = $"Mã tổ kỹ thuật '{rNo}' đã tồn tại ở đại lý '{dl}'!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var who = GetActor(user);
                var now = DateTime.Now;
                entity.GroupRNo = rNo;
                entity.GroupRName = rName;
                entity.DealerCode = dl;
                if (dto.Note is not null) entity.Note = dto.Note.Trim();
                if (dto.IsActive is not null) entity.IsActive = ServiceModuleConst.StandardizeFlag(dto.IsActive);
                entity.LogLUDateTime = now;
                entity.LogLUBy = who;
                entity.UpdatedAt = now;

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    saved = true,
                    id = entity.Id,
                    groupRID = entity.Id,
                    groupRNo = entity.GroupRNo,
                    groupRName = entity.GroupRName,
                    dealerCode = entity.DealerCode ?? "",
                    note = entity.Note ?? "",
                    isActive = entity.IsActive ?? "1"
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        g.MapDelete("/group-repairs/{id:long}", async (long id, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var entity = await db.GroupRepairs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null || (scope is not null && !string.Equals(entity.DealerCode, scope, StringComparison.OrdinalIgnoreCase)))
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_GroupRepairNo_NotFound",
                    message = $"Không tìm thấy tổ kỹ thuật Id={id}!"
                });
            }

            var hasEngineers = await db.ServiceEngineers.AnyAsync(e => e.OrgId == t.OrgId && e.GroupRID == id && e.IsActive == "1");
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (hasEngineers)
                {
                    entity.IsActive = "0";
                    entity.LogLUDateTime = DateTime.Now;
                    entity.LogLUBy = GetActor(user);
                    entity.UpdatedAt = DateTime.Now;
                }
                else
                {
                    db.GroupRepairs.Remove(entity);
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { deleted = true, softDeleted = hasEngineers, id });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // MÀN 7: FrmReportInOutStockHTC.cs — Báo cáo Nhập - Xuất - Tồn HTC theo đại lý
        // =========================================================================
        g.MapGet("/report-in-out-stock-htc", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate, string? partCode) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = (dealerCode ?? "").Trim();
            if (dl.Length == 0 && scope is not null) dl = scope;
            if (dl.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = "Chưa chọn đại lý!"
                });
            }
            if (scope is not null && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = $"Không có quyền xem báo cáo của đại lý '{dl}'!"
                });
            }
            if (!TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = "Ngày xem báo cáo không hợp lệ (Từ ngày phải <= Đến ngày)!"
                });
            }

            var items = await BuildReportInOutStockHtcAsync(db, t.OrgId, dl, dFrom.Date, dTo.Date, partCode);
            return Results.Ok(new
            {
                total = items.Count,
                dealerCode = dl,
                fromDate = dFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                toDate = dTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                sumSLD = items.Sum(x => x.SLD),
                sumTGD = items.Sum(x => x.TGD),
                sumSLN = items.Sum(x => x.SLN),
                sumTGN = items.Sum(x => x.TGN),
                sumSLX = items.Sum(x => x.SLX),
                sumTGX = items.Sum(x => x.TGX),
                sumSLC = items.Sum(x => x.SLC),
                sumTGC = items.Sum(x => x.TGC),
                items
            });
        });

        g.MapGet("/report-in-out-stock-htc/export", async (
            AppDbContext db, ITenantContext t, ClaimsPrincipal user,
            string? dealerCode, string? fromDate, string? toDate, string? partCode) =>
        {
            var scope = await ResolveDealerScopeAsync(db, t.OrgId, user);
            var dl = (dealerCode ?? "").Trim();
            if (dl.Length == 0 && scope is not null) dl = scope;
            if (scope is not null && dl.Length > 0 && !string.Equals(dl, scope, StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = $"Không có quyền xuất báo cáo của đại lý '{dl}'!"
                });
            }
            if (dl.Length == 0 || !TryParseDate(fromDate, out var dFrom) || !TryParseDate(toDate, out var dTo) || dFrom.Date > dTo.Date)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_InventoryReport_InOutBalance",
                    message = "Tham số đại lý hoặc khoảng ngày không hợp lệ!"
                });
            }

            var items = await BuildReportInOutStockHtcAsync(db, t.OrgId, dl, dFrom.Date, dTo.Date, partCode);
            var sb = new StringBuilder();
            sb.AppendLine("Ma phu tung,Ten hang,Don vi tinh,Kho-Vi tri,SL dau ky,Tri gia dau ky,SL nhap,Tri gia nhap,SL xuat,Tri gia xuat,SL cuoi ky,Tri gia cuoi ky");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.PartCode),
                    CsvEsc(r.VieName),
                    CsvEsc(r.Unit),
                    CsvEsc(r.Location),
                    r.SLD.ToString("0.##", CultureInfo.InvariantCulture),
                    r.TGD.ToString("0.##", CultureInfo.InvariantCulture),
                    r.SLN.ToString("0.##", CultureInfo.InvariantCulture),
                    r.TGN.ToString("0.##", CultureInfo.InvariantCulture),
                    r.SLX.ToString("0.##", CultureInfo.InvariantCulture),
                    r.TGX.ToString("0.##", CultureInfo.InvariantCulture),
                    r.SLC.ToString("0.##", CultureInfo.InvariantCulture),
                    r.TGC.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", "InOutStockHTC.csv");
        });

        // =========================================================================
        // MÀN 8: FrmRpt_InventoryBalance_GroupByPartHTC.cs — Tồn kho nhóm theo phụ tùng HTC
        // =========================================================================
        g.MapGet("/rpt-inv-balance-group-by-part-htc", async (
            AppDbContext db, ITenantContext t, string? partCode) =>
        {
            var pc = (partCode ?? "").Trim();
            if (pc.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Rpt_InventoryBalance_GroupByPart",
                    message = "Vui lòng nhập mã vật tư!"
                });
            }

            var items = await BuildInvBalanceGroupByPartHtcAsync(db, t.OrgId, pc);
            return Results.Ok(new
            {
                total = items.Count,
                partCode = pc.ToUpperInvariant(),
                totalInStock = items.Sum(x => x.TotalInStockQuantity),
                items
            });
        });

        g.MapGet("/rpt-inv-balance-group-by-part-htc/export", async (
            AppDbContext db, ITenantContext t, string? partCode) =>
        {
            var pc = (partCode ?? "").Trim();
            if (pc.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Rpt_InventoryBalance_GroupByPart",
                    message = "Vui lòng nhập mã vật tư!"
                });
            }

            var items = await BuildInvBalanceGroupByPartHtcAsync(db, t.OrgId, pc);
            var sb = new StringBuilder();
            sb.AppendLine("Ma dai ly,Ten dai ly,Dia chi,Dien thoai,Tong SL ton");
            foreach (var r in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.DealerName),
                    CsvEsc(r.Address),
                    CsvEsc(r.PhoneNo),
                    r.TotalInStockQuantity.ToString("0.##", CultureInfo.InvariantCulture)));
            }
            return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
                "text/csv; charset=utf-8", $"InventoryBalance_{pc.ToUpperInvariant()}.csv");
        });

        // =========================================================================
        // MÀN 9, 10, 11: FrmChartWarrantyArea / FrmChartWarrantyModel / FrmChartWarrantyMonth
        // =========================================================================
        g.MapGet("/chart-warranty/area", async (AppDbContext db, ITenantContext t, string? month, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(month, out var dFrom, out var dTo))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Tháng báo cáo bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }

            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, dFrom, dTo, queryFullHistory);
            var items = raw
                .Where(x => !string.IsNullOrWhiteSpace(x.Orginal) && !string.Equals(x.Orginal, "Unknown", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.Orginal!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return Results.Ok(new
            {
                month = dFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                queryFullHistory = queryFullHistory == true,
                total = items.Count,
                sumPart = items.Sum(x => x.TotalAmountPart),
                sumService = items.Sum(x => x.TotalAmountService),
                sumTotal = items.Sum(x => x.TotalAmount),
                items
            });
        });

        g.MapGet("/chart-warranty/area/export", async (AppDbContext db, ITenantContext t, string? month, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(month, out var dFrom, out var dTo))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Tháng báo cáo bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }
            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, dFrom, dTo, queryFullHistory);
            var items = raw
                .Where(x => !string.IsNullOrWhiteSpace(x.Orginal) && !string.Equals(x.Orginal, "Unknown", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.Orginal!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return BuildChartCsv(items, "Nguon goc", "Bao_cao_Thong_ke_theo_khu_vuc.csv");
        });

        g.MapGet("/chart-warranty/model", async (AppDbContext db, ITenantContext t, string? month, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(month, out var dFrom, out var dTo))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Tháng báo cáo bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }

            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, dFrom, dTo, queryFullHistory);
            var items = raw
                .Where(x => !string.IsNullOrWhiteSpace(x.ModelCarSv))
                .GroupBy(x => x.ModelCarSv!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return Results.Ok(new
            {
                month = dFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                queryFullHistory = queryFullHistory == true,
                total = items.Count,
                sumPart = items.Sum(x => x.TotalAmountPart),
                sumService = items.Sum(x => x.TotalAmountService),
                sumTotal = items.Sum(x => x.TotalAmount),
                items
            });
        });

        g.MapGet("/chart-warranty/model/export", async (AppDbContext db, ITenantContext t, string? month, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(month, out var dFrom, out var dTo))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Tháng báo cáo bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }
            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, dFrom, dTo, queryFullHistory);
            var items = raw
                .Where(x => !string.IsNullOrWhiteSpace(x.ModelCarSv))
                .GroupBy(x => x.ModelCarSv!, StringComparer.OrdinalIgnoreCase)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return BuildChartCsv(items, "Model", "Bao_cao_Thong_ke_theo_model.csv");
        });

        g.MapGet("/chart-warranty/month", async (AppDbContext db, ITenantContext t, string? fromMonth, string? toMonth, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(fromMonth, out var mFrom, out _) || !TryParseMonthRange(toMonth, out var mToStart, out var mToEnd))
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Từ tháng và Đến tháng bắt buộc nhập đúng định dạng yyyy-MM!"
                });
            }
            if (mToStart < mFrom)
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Từ tháng không được lớn hơn Đến tháng!"
                });
            }
            if ((mToEnd - mFrom).TotalDays > 367)
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Không xem báo cáo quá 12 tháng!"
                });
            }

            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, mFrom, mToEnd, queryFullHistory);
            var items = raw
                .GroupBy(x => x.CreatedMonth)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return Results.Ok(new
            {
                fromMonth = mFrom.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                toMonth = mToStart.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                queryFullHistory = queryFullHistory == true,
                total = items.Count,
                sumPart = items.Sum(x => x.TotalAmountPart),
                sumService = items.Sum(x => x.TotalAmountService),
                sumTotal = items.Sum(x => x.TotalAmount),
                items
            });
        });

        g.MapGet("/chart-warranty/month/export", async (AppDbContext db, ITenantContext t, string? fromMonth, string? toMonth, bool? queryFullHistory) =>
        {
            var errCode = queryFullHistory == true
                ? "ErrCarSv_WH.Rpt_DMSSer_Chart_ThongKeBaoHanh_WH"
                : "ErrCarSv.Rpt_DMSSer_Chart_ThongKeBaoHanh_InputReportDate";
            if (!TryParseMonthRange(fromMonth, out var mFrom, out _) || !TryParseMonthRange(toMonth, out var mToStart, out var mToEnd)
                || mToStart < mFrom || (mToEnd - mFrom).TotalDays > 367)
            {
                return Results.BadRequest(new
                {
                    errorCode = errCode,
                    message = "Khoảng tháng không hợp lệ hoặc vượt quá 12 tháng!"
                });
            }

            var raw = await BuildWarrantyChartBaseAsync(db, t.OrgId, mFrom, mToEnd, queryFullHistory);
            var items = raw
                .GroupBy(x => x.CreatedMonth)
                .OrderBy(gg => gg.Key)
                .Select(gg =>
                {
                    var p = Math.Round(gg.Sum(x => x.TotalAmountPart), 0, MidpointRounding.AwayFromZero);
                    var s = Math.Round(gg.Sum(x => x.TotalAmountService), 0, MidpointRounding.AwayFromZero);
                    return new ChartWarrantyRow(gg.Key, p, s, p + s);
                }).ToList();

            return BuildChartCsv(items, "Thang", "Bao_cao_Thong_ke_theo_thang.csv");
        });

        // =========================================================================
        // MÀN 12: FrmListDealerUpdate.cs — Chọn & cập nhật danh sách đại lý CampaignMarketing
        // =========================================================================
        g.MapGet("/campaign-marketing/dealers", async (
            AppDbContext db, ITenantContext t, string? camMarketingNo, string? dealerCode, string? selectedCsv) =>
        {
            var camNo = (camMarketingNo ?? "").Trim().ToUpperInvariant();
            var dlFilter = (dealerCode ?? "").Trim().ToUpperInvariant();

            var selectedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string camStatus = "";
            if (camNo.Length > 0)
            {
                var cam = await db.CampaignMarketings.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamMarketingNo == camNo);
                if (cam is null)
                {
                    return Results.NotFound(new
                    {
                        errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                        message = $"Không tìm thấy chiến dịch '{camNo}'!"
                    });
                }
                camStatus = cam.CamMarketingStatus;
                foreach (var raw in (cam.ConditionDealer ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    selectedSet.Add(raw);
                var camDealers = await db.CampaignMarketingDealers
                    .Where(d => d.OrgId == t.OrgId && d.CamNo == cam.CamMarketingNo)
                    .Select(d => d.DealerCode)
                    .ToListAsync();
                foreach (var d in camDealers) selectedSet.Add(d);
            }
            if (!string.IsNullOrWhiteSpace(selectedCsv))
            {
                foreach (var raw in selectedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    selectedSet.Add(raw);
            }

            var allDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .AsNoTracking().ToListAsync();

            var items = allDealers
                .Where(d => !string.Equals(d.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(d.DealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                    && (d.FlagDealerHTC == "1" || allDealers.All(x => string.IsNullOrWhiteSpace(x.FlagDealerHTC)))
                    && (dlFilter.Length == 0 || string.Equals(d.DealerCode, dlFilter, StringComparison.OrdinalIgnoreCase)))
                .Select(d => new
                {
                    checkedFlag = selectedSet.Contains(d.DealerCode),
                    dealerCode = d.DealerCode,
                    dealerName = d.DealerName
                })
                .ToList();

            return Results.Ok(new
            {
                camMarketingNo = camNo,
                camMarketingStatus = camStatus,
                total = items.Count,
                selectedCount = items.Count(x => x.checkedFlag),
                items
            });
        });

        g.MapPost("/campaign-marketing/dealers", async (ModCampaignListDealerUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var camNo = (dto.CamMarketingNo ?? "").Trim().ToUpperInvariant();
            if (camNo.Length == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = "Chưa chọn mã chiến dịch!"
                });
            }

            var cam = await db.CampaignMarketings.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamMarketingNo == camNo);
            if (cam is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound",
                    message = $"Không tìm thấy chiến dịch '{camNo}'!"
                });
            }
            if (!string.Equals(cam.CamMarketingStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingSatusNotMatched",
                    message = $"Chiến dịch '{camNo}' đang ở trạng thái '{cam.CamMarketingStatus}', chỉ được cập nhật đại lý khi Chờ duyệt (P)!"
                });
            }

            var rawList = dto.DealerCodes ?? new List<string>();
            var cleaned = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in rawList)
            {
                var dl = (raw ?? "").Trim().ToUpperInvariant();
                if (dl.Length == 0) continue;
                if (!seen.Add(dl))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_CampaignMarketing_Update_Input_CampaignMarketingDealerTbl_DuplicateKeyDetail",
                        message = $"Mã đại lý '{dl}' bị trùng trong danh sách!"
                    });
                }
                cleaned.Add(dl);
            }

            if (cleaned.Count == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.CommonAppData_MstDealerNotFound",
                    message = "Chưa chọn đại lý!"
                });
            }

            var knownDealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => d.DealerCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var invalid = cleaned.FirstOrDefault(dl => !knownDealers.Contains(dl));
            if (invalid is not null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.CommonAppData_MstDealerNotFound",
                    message = $"Không tìm thấy mã đại lý '{invalid}'!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                var who = GetActor(user);
                cam.ConditionDealer = string.Join(",", cleaned);
                cam.LogLUDateTime = now;
                cam.LogLUBy = who;

                var oldRows = await db.CampaignMarketingDealers
                    .Where(x => x.OrgId == t.OrgId && x.CamNo == cam.CamMarketingNo)
                    .ToListAsync();
                db.CampaignMarketingDealers.RemoveRange(oldRows);

                foreach (var dl in cleaned)
                {
                    db.CampaignMarketingDealers.Add(new CampaignMarketingDealer
                    {
                        OrgId = t.OrgId,
                        CamNo = cam.CamMarketingNo,
                        DealerCode = dl,
                        CamMarketingDealerStatus = cam.CamMarketingStatus
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();

                return Results.Ok(new
                {
                    saved = true,
                    camMarketingNo = cam.CamMarketingNo,
                    conditionDealer = cam.ConditionDealer,
                    dealerCount = cleaned.Count,
                    dealerCodes = cleaned
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });
    }

    // =========================================================================
    // HELPERS CHI TIẾT WAVE 6
    // =========================================================================

    private sealed record DealerHistoryServiceRow(
        long ItemID,
        string SerCode,
        string SerName,
        string ExpenseType,
        string ExpenseTypeValue,
        string EngineerName,
        string GroupRName,
        string Result
    );

    private sealed record DealerHistoryPartRow(
        string PartCode,
        string VieName,
        string Unit,
        string ExpenseType,
        string ExpenseTypeValue,
        decimal Need,
        string Note
    );

    private sealed record DealerHistoryShareDetailPayload(
        long RoId,
        string RoNo,
        string DealerCode,
        string DealerName,
        bool SameDealer,
        string Advisor,
        string PlateNo,
        string FrameNo,
        string EngineNo,
        string ModelName,
        string ColorCode,
        string TradeMarkCode,
        string CusName,
        string CusPhone,
        string CusAddress,
        string Km,
        string CheckInDate,
        string ActualDeliveryDate,
        string CusRequest,
        string CarStatus,
        List<DealerHistoryServiceRow> ServiceItems,
        List<DealerHistoryPartRow> PartItems
    );

    private static async Task<DealerHistoryShareDetailPayload> BuildDealerHistoryShareDetailAsync(
        AppDbContext db, Guid orgId, RepairOrder ro, string? currentDealerCode)
    {
        var dlCode = ro.DealerCode ?? "";
        var curDl = (currentDealerCode ?? "").Trim();
        var sameDealer = curDl.Length == 0 || string.Equals(curDl, dlCode, StringComparison.OrdinalIgnoreCase);

        var dealerName = await db.Dealers
            .Where(d => d.OrgId == orgId && d.DealerCode == dlCode)
            .Select(d => d.DealerName)
            .FirstOrDefaultAsync() ?? dlCode;

        var svcItems = await db.RoServiceItems
            .Where(s => s.OrgId == orgId && s.RoId == ro.Id)
            .OrderBy(s => s.Id)
            .AsNoTracking().ToListAsync();

        var svcIds = svcItems.Select(s => s.Id).ToList();
        var engLinks = svcIds.Count == 0
            ? new List<RoServiceItemEngineer>()
            : await db.RoServiceItemEngineers.Where(e => e.OrgId == orgId && svcIds.Contains(e.RoServiceItemId)).AsNoTracking().ToListAsync();

        var engineers = await db.ServiceEngineers.Where(e => e.OrgId == orgId).AsNoTracking().ToListAsync();
        var groups = await db.GroupRepairs.Where(g => g.OrgId == orgId).AsNoTracking().ToListAsync();
        var groupMap = groups.ToDictionary(g => g.Id, g => g.GroupRName);
        var engMap = engineers
            .GroupBy(e => e.EngineerNo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var svcRows = svcItems.Select(s =>
        {
            var links = engLinks.Where(l => l.RoServiceItemId == s.Id).ToList();
            var engNames = new List<string>();
            var grpNames = new List<string>();
            foreach (var l in links)
            {
                if (engMap.TryGetValue(l.EngineerNo, out var eng))
                {
                    engNames.Add(eng.EngineerName);
                    if (eng.GroupRID.HasValue && groupMap.TryGetValue(eng.GroupRID.Value, out var gn) && !grpNames.Contains(gn))
                        grpNames.Add(gn);
                }
                else
                {
                    engNames.Add(l.EngineerNo);
                }
            }
            var exp = (s.ExpenseType ?? "").Trim();
            return new DealerHistoryServiceRow(
                s.Id,
                s.SerCode,
                s.SerName ?? s.SerCode,
                exp,
                MapExpenseTypeName(exp),
                string.Join(", ", engNames),
                string.Join(", ", grpNames),
                s.Remark ?? s.Note ?? ""
            );
        }).ToList();

        var partItems = await db.RoPartItems
            .Where(p => p.OrgId == orgId && p.RoId == ro.Id)
            .OrderBy(p => p.Id)
            .AsNoTracking().ToListAsync();

        var partRows = partItems.Select(p =>
        {
            var exp = (p.ExpenseType ?? "").Trim();
            return new DealerHistoryPartRow(
                p.PartCode,
                p.PartName ?? p.PartCode,
                p.Unit ?? "",
                exp,
                MapExpenseTypeName(exp),
                p.NeedQty,
                p.Note ?? p.Remark ?? ""
            );
        }).ToList();

        return new DealerHistoryShareDetailPayload(
            ro.Id,
            sameDealer ? "LS-" + ro.RONo : "",
            dlCode,
            dealerName,
            sameDealer,
            sameDealer ? (ro.Creator ?? ro.Assistant ?? "") : "",
            ro.LicensePlate,
            ro.Vin ?? "",
            ro.EngineNo ?? "",
            ro.TrademarkNameModel ?? ro.ModelID ?? "",
            ro.ColorCode ?? "",
            ro.TradeMarkCode ?? "",
            ro.CusName ?? "",
            ServiceModuleConst.CombineCusPhone(ro.CusTel, ro.CusMobile),
            ro.CusAddress ?? "",
            ro.Km ?? "",
            ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
            ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? "",
            ro.CusRequest ?? "",
            ro.CarStatus ?? "",
            svcRows,
            partRows
        );
    }

    private sealed record OnlyCarPublicRow(
        long CarID,
        string PlateNo,
        string FrameNo,
        string EngineNo,
        string ModelName,
        string TradeMarkCode,
        string ColorCode,
        string WarrantyRegistrationDate,
        string WarrantyExpiresDate,
        string CusConfirmedWarrantyDate,
        string CusName,
        string DealerCode
    );

    private static async Task<(int Total, List<OnlyCarPublicRow> Items)> BuildOnlyCarPublicQueryAsync(
        AppDbContext db, Guid orgId, string? cusName, string? plateNo, string? frameNo, int page, int pageSize)
    {
        var q = db.ServiceCars.Where(c => c.OrgId == orgId && (c.FlagActive == null || c.FlagActive == "1"));

        if (!string.IsNullOrWhiteSpace(cusName))
        {
            var pat = "%" + EscapeLike(cusName.Trim()) + "%";
            q = q.Where(c => c.CusName != null && EF.Functions.Like(c.CusName, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(plateNo))
        {
            var pat = "%" + EscapeLike(plateNo.Trim()) + "%";
            q = q.Where(c => c.PlateNo != null && EF.Functions.Like(c.PlateNo, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(frameNo))
        {
            var pat = "%" + EscapeLike(frameNo.Trim()) + "%";
            q = q.Where(c => EF.Functions.Like(c.FrameNo, pat, "\\"));
        }

        var total = await q.CountAsync();
        var qOrdered = q.OrderBy(c => c.CusName ?? "").ThenBy(c => c.PlateNo ?? "").ThenBy(c => c.FrameNo);
        var cars = pageSize <= 0
            ? await qOrdered.AsNoTracking().ToListAsync()
            : await qOrdered.Skip((page - 1) * pageSize).Take(pageSize).ToListAsync();

        var modelMap = (await db.ServiceModels.Where(m => m.OrgId == orgId).ToListAsync())
            .GroupBy(m => m.ModelCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().ModelName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

        var items = cars.Select(c =>
        {
            var mCode = c.ModelCode ?? "";
            var mName = mCode.Length > 0 && modelMap.TryGetValue(mCode, out var mn) ? mn : mCode;
            return new OnlyCarPublicRow(
                c.Id,
                c.PlateNo ?? "",
                c.FrameNo,
                c.EngineNo ?? "",
                mName,
                c.TradeMark ?? "",
                c.ColorCode ?? "",
                c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                c.WarrantyExpiresDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                c.CusConfirmedWarrantyDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                c.CusName ?? "",
                c.DealerCode ?? ""
            );
        }).ToList();

        return (total, items);
    }

    private sealed record SharePartHtcRow(
        long Id,
        string ShareNo,
        string PartCode,
        string VieName,
        string Unit,
        decimal InStockQuantity,
        decimal MinQuantity,
        decimal QuantityShare,
        string Remark,
        string DealerCode,
        string DealerName,
        string Status
    );

    private static async Task<List<SharePartHtcRow>> BuildSharePartsHtcAsync(
        AppDbContext db, Guid orgId, string? partCode, string? partName, string? dealerCode)
    {
        var q = db.ShareParts.Where(s => s.OrgId == orgId && s.QuantityShare > 0m);

        if (!string.IsNullOrWhiteSpace(partCode))
        {
            var pat = "%" + EscapeLike(partCode.Trim()) + "%";
            q = q.Where(s => EF.Functions.Like(s.PartCode, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(partName))
        {
            var pat = "%" + EscapeLike(partName.Trim()) + "%";
            q = q.Where(s => s.PartName != null && EF.Functions.Like(s.PartName, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(s => s.DealerCode.ToUpper() == dl);
        }

        var rows = await q.OrderBy(s => s.DealerCode).ThenBy(s => s.PartCode).AsNoTracking().ToListAsync();
        var dealerMap = (await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync())
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().DealerName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

        return rows
            .Where(r => !string.Equals(r.DealerCode, "HTC", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.DealerCode, "FL001", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.DealerCode, "VNN040", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.DealerCode, "VNN054", StringComparison.OrdinalIgnoreCase))
            .Select(r => new SharePartHtcRow(
                r.Id,
                r.ShareNo,
                r.PartCode,
                r.PartName ?? r.PartCode,
                r.Unit ?? "",
                r.InStock,
                r.MinQuantity,
                r.QuantityShare,
                r.Remark ?? "",
                r.DealerCode,
                dealerMap.TryGetValue(r.DealerCode, out var dn) ? dn : r.DealerCode,
                r.Status
            )).ToList();
    }

    private sealed record PartInvSearchRow(
        long PartID,
        string PartCode,
        string VieName,
        string EngName,
        string Unit,
        decimal PriceEffect,
        decimal Cost,
        decimal VAT,
        string Model,
        decimal InStockQuantity,
        string LocationCode,
        string LocationID,
        string PartGroupName,
        string PartTypeName,
        string DealerCode
    );

    private static async Task<(int Total, List<PartInvSearchRow> Items)> BuildPartInvSearchAsync(
        AppDbContext db, Guid orgId, string? partCode, string? partName, string? dealerCode, int page, int pageSize)
    {
        var pcF = (partCode ?? "").Trim();
        var pnF = (partName ?? "").Trim();
        var dlF = (dealerCode ?? "").Trim();

        var q = db.ServiceParts.Where(p => p.OrgId == orgId && p.FlagActive == "1");
        if (pcF.Length > 0)
        {
            var pat = "%" + EscapeLike(pcF) + "%";
            q = q.Where(p => EF.Functions.Like(p.PartCode, pat, "\\"));
        }
        if (pnF.Length > 0)
        {
            var pat = "%" + EscapeLike(pnF) + "%";
            q = q.Where(p => (p.PartName != null && EF.Functions.Like(p.PartName, pat, "\\"))
                || (p.EngName != null && EF.Functions.Like(p.EngName, pat, "\\")));
        }

        if (dlF.Length > 0)
        {
            q = q.Where(p => p.DealerCode != null && p.DealerCode.ToUpper() == dlF.ToUpper());
        }

        var parts = await q.OrderByDescending(p => p.Id).AsNoTracking().ToListAsync();
        var balances = await db.SerInvStockBalances
            .Where(sb => sb.OrgId == orgId && sb.InStockQuantity > 0m)
            .ToListAsync();
        if (dlF.Length > 0)
        {
            balances = balances.Where(sb => string.Equals(sb.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var now = DateTime.Now;
        var prices = await db.PartPrices
            .Where(pp => pp.OrgId == orgId && pp.EffectiveDate <= now && (pp.IsActive == null || pp.IsActive == "1") && pp.Status == "1")
            .OrderByDescending(pp => pp.EffectiveDate).ThenByDescending(pp => pp.Id)
            .AsNoTracking().ToListAsync();
        var globalPriceMap = prices.GroupBy(pp => pp.PartCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().Price, StringComparer.OrdinalIgnoreCase);
        var priceMap = new Dictionary<(string DealerCode, string PartCode), decimal>();
        foreach (var p in parts)
        {
            var pk = ((p.DealerCode ?? "").Trim().ToUpperInvariant(), p.PartCode.Trim().ToUpperInvariant());
            if (!priceMap.ContainsKey(pk))
            {
                priceMap[pk] = globalPriceMap.TryGetValue(p.PartCode, out var ep) ? ep : p.Price;
            }
        }

        var groupMap = (await db.PartGroups.Where(g => g.OrgId == orgId).AsNoTracking().ToListAsync())
            .GroupBy(g => g.GroupCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First().GroupName ?? gg.Key, StringComparer.OrdinalIgnoreCase);

        var typeMap = (await db.SerPartTypes.Where(pt => pt.OrgId == orgId).ToListAsync())
            .ToDictionary(pt => pt.Id, pt => pt.TypeName);

        var allRows = new List<PartInvSearchRow>();
        foreach (var p in parts)
        {
            var pKey = p.PartID ?? p.Id.ToString(CultureInfo.InvariantCulture);
            var pDealer = (p.DealerCode ?? "").Trim();
            var matchedBals = balances.Where(sb =>
                string.Equals((sb.DealerCode ?? "").Trim(), pDealer, StringComparison.OrdinalIgnoreCase)
                && (string.Equals(sb.PartID, pKey, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(sb.PartID, p.PartCode, StringComparison.OrdinalIgnoreCase))).ToList();

            var effPrice = priceMap.TryGetValue((pDealer.ToUpperInvariant(), p.PartCode.Trim().ToUpperInvariant()), out var ep) ? ep : p.Price;
            var grpName = !string.IsNullOrWhiteSpace(p.PartGroupCode) && groupMap.TryGetValue(p.PartGroupCode, out var gn) ? gn : (p.PartGroupCode ?? "");
            var typName = p.PartTypeID.HasValue && typeMap.TryGetValue(p.PartTypeID.Value, out var tn) ? tn : "";

            if (matchedBals.Count > 0)
            {
                foreach (var sb in matchedBals)
                {
                    allRows.Add(new PartInvSearchRow(
                        p.Id,
                        p.PartCode,
                        p.PartName ?? p.PartCode,
                        p.EngName ?? "",
                        p.Unit ?? "",
                        effPrice,
                        p.Cost,
                        p.VAT ?? 10m,
                        p.Model ?? "",
                        sb.InStockQuantity,
                        sb.LocationCode ?? p.Location ?? "",
                        sb.LocationID ?? "",
                        grpName,
                        typName,
                        sb.DealerCode ?? p.DealerCode ?? ""
                    ));
                }
            }
            else if (p.Quantity > 0m && (dlF.Length == 0 || string.Equals(p.DealerCode, dlF, StringComparison.OrdinalIgnoreCase)))
            {
                allRows.Add(new PartInvSearchRow(
                    p.Id,
                    p.PartCode,
                    p.PartName ?? p.PartCode,
                    p.EngName ?? "",
                    p.Unit ?? "",
                    effPrice,
                    p.Cost,
                    p.VAT ?? 10m,
                    p.Model ?? "",
                    p.Quantity,
                    p.Location ?? "",
                    p.BalanceLocationId ?? "",
                    grpName,
                    typName,
                    p.DealerCode ?? ""
                ));
            }
        }

        var total = allRows.Count;
        var paged = pageSize <= 0 ? allRows : allRows.Skip((page - 1) * pageSize).Take(pageSize).ToList();
        return (total, paged);
    }

    private sealed record GroupRepairRow(
        long Id,
        string GroupRNo,
        string GroupRName,
        string DealerCode,
        string Note,
        string IsActive,
        DateTime? LogLUDateTime,
        string LogLUBy
    );

    private static async Task<List<GroupRepairRow>> BuildGroupRepairQueryAsync(
        AppDbContext db, Guid orgId, string? groupRNo, string? groupRName, string? dealerCode, string? isActive)
    {
        var q = db.GroupRepairs.Where(x => x.OrgId == orgId);

        if (!string.IsNullOrWhiteSpace(groupRNo))
        {
            var pat = "%" + EscapeLike(groupRNo.Trim()) + "%";
            q = q.Where(x => EF.Functions.Like(x.GroupRNo, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(groupRName))
        {
            var pat = "%" + EscapeLike(groupRName.Trim()) + "%";
            q = q.Where(x => EF.Functions.Like(x.GroupRName, pat, "\\"));
        }
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
        }
        if (!string.IsNullOrWhiteSpace(isActive))
        {
            var act = isActive.Trim();
            q = q.Where(x => x.IsActive == act);
        }

        return await q
            .OrderBy(x => x.DealerCode).ThenBy(x => x.GroupRNo)
            .Select(x => new GroupRepairRow(
                x.Id,
                x.GroupRNo,
                x.GroupRName,
                x.DealerCode ?? "",
                x.Note ?? "",
                x.IsActive ?? "1",
                x.LogLUDateTime,
                x.LogLUBy ?? ""
            ))
            .ToListAsync();
    }

    private sealed record ReportInOutStockHtcRow(
        string PartCode,
        string VieName,
        string Unit,
        string Location,
        decimal SLD,
        decimal TGD,
        decimal SLN,
        decimal TGN,
        decimal SLX,
        decimal TGX,
        decimal SLC,
        decimal TGC
    );

    private static async Task<List<ReportInOutStockHtcRow>> BuildReportInOutStockHtcAsync(
        AppDbContext db, Guid orgId, string dealerCode, DateTime fromDate, DateTime toDate, string? partCode)
    {
        var dl = dealerCode.Trim().ToUpperInvariant();
        var pcFilter = (partCode ?? "").Trim();
        var endBoundary = toDate.Date.AddDays(1).AddSeconds(-1);

        var parts = await db.ServiceParts.Where(p => p.OrgId == orgId).AsNoTracking().ToListAsync();
        if (pcFilter.Length > 0)
        {
            parts = parts.Where(p => p.PartCode.Contains(pcFilter, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        var partByCode = parts.GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var mccVal = await db.MstParams
            .Where(x => x.OrgId == orgId && x.DealerCode.ToUpper() == dl && x.ParamCode == "MCC" && x.ParamType == "MCC")
            .Select(x => x.ParamValue)
            .FirstOrDefaultAsync();
        var isFifo = string.IsNullOrWhiteSpace(mccVal) || string.Equals(mccVal, "FIFO", StringComparison.OrdinalIgnoreCase);

        var instances = await db.PartInstances
            .Where(pi => pi.OrgId == orgId && pi.Status != "4" && pi.Status != "5"
                && pi.DealerCode != null && pi.DealerCode.ToUpper() == dl)
            .AsNoTracking().ToListAsync();

        var siLines = await db.PartStockInLines.Where(l => l.OrgId == orgId).AsNoTracking().ToListAsync();
        var siPriceMap = siLines.GroupBy(l => (l.StockInId, l.PartCode.ToUpperInvariant()))
            .ToDictionary(gg => gg.Key, gg => gg.First());

        var soHeaders = (await db.PartStockOuts.Where(so => so.OrgId == orgId).AsNoTracking().ToListAsync())
            .ToDictionary(so => so.Id);
        var soLines = await db.PartStockOutLines.Where(l => l.OrgId == orgId).AsNoTracking().ToListAsync();
        var soLineMap = soLines.GroupBy(l => (l.StockOutId, l.PartCode.ToUpperInvariant()))
            .ToDictionary(gg => gg.Key, gg => gg.First());

        var keys = new HashSet<(string PartCode, string Location)>();
        foreach (var pi in instances)
        {
            if (pcFilter.Length > 0 && !pi.PartCode.Contains(pcFilter, StringComparison.OrdinalIgnoreCase)) continue;
            keys.Add((pi.PartCode.ToUpperInvariant(), pi.LocationID ?? ""));
        }

        // Bổ sung tồn từ SerInvStockBalances nếu chưa có PartInstance
        var balances = await db.SerInvStockBalances
            .Where(sb => sb.OrgId == orgId && sb.DealerCode != null && sb.DealerCode.ToUpper() == dl)
            .AsNoTracking().ToListAsync();
        foreach (var sb in balances)
        {
            var pMatch = parts.FirstOrDefault(p =>
                string.Equals(p.PartID, sb.PartID, StringComparison.OrdinalIgnoreCase)
                || string.Equals(p.PartCode, sb.PartID, StringComparison.OrdinalIgnoreCase));
            if (pMatch is null) continue;
            var loc = sb.LocationCode ?? sb.LocationID ?? "";
            if (!keys.Any(k => k.PartCode == pMatch.PartCode.ToUpperInvariant()))
                keys.Add((pMatch.PartCode.ToUpperInvariant(), loc));
        }

        decimal CalcInVal(PartInstance pi)
        {
            if (!isFifo) return 0m;
            var pCode = pi.PartCode.ToUpperInvariant();
            var siPrice = pi.StockInId.HasValue && siPriceMap.TryGetValue((pi.StockInId.Value, pCode), out var sil)
                ? sil.Price
                : (pi.SIPrice ?? 0m);
            var vat = pi.SIVAT ?? 0m;
            return siPrice * pi.Quantity * (1m + vat * 0.01m);
        }

        decimal CalcOutVal(PartInstance pi)
        {
            var pCode = pi.PartCode.ToUpperInvariant();
            var vat = pi.StockOutId.HasValue && soLineMap.TryGetValue((pi.StockOutId.Value, pCode), out var sol) ? sol.VAT : 0m;
            var soPrice = pi.SOPrice ?? (soLineMap.TryGetValue((pi.StockOutId ?? 0, pCode), out var sol2) ? (sol2.Price ?? 0m) : 0m);
            return pi.Quantity * soPrice * (1m + vat * 0.01m);
        }

        var result = new List<ReportInOutStockHtcRow>();
        foreach (var (pCode, loc) in keys.OrderBy(k => k.PartCode).ThenBy(k => k.Location))
        {
            var groupInst = instances.Where(pi =>
                string.Equals(pi.PartCode, pCode, StringComparison.OrdinalIgnoreCase)
                && string.Equals(pi.LocationID ?? "", loc, StringComparison.OrdinalIgnoreCase)).ToList();

            var inBefore = groupInst.Where(pi => pi.DateIn.HasValue && pi.DateIn.Value < fromDate).ToList();
            var outBefore = groupInst.Where(pi =>
                (pi.Status == "2" || string.Equals(pi.Status, "OUTSTOCK", StringComparison.OrdinalIgnoreCase))
                && pi.DateOut.HasValue && pi.DateOut.Value < fromDate
                && (!pi.StockOutId.HasValue || !soHeaders.TryGetValue(pi.StockOutId.Value, out var soh) || (soh.Status != "4" && soh.Status != "5"))).ToList();
            var sld = inBefore.Sum(x => x.Quantity) - outBefore.Sum(x => x.Quantity);
            var tgd = inBefore.Sum(CalcInVal) - outBefore.Sum(CalcInVal);

            var inPeriod = groupInst.Where(pi => pi.DateIn.HasValue && pi.DateIn.Value >= fromDate && pi.DateIn.Value <= endBoundary).ToList();
            var sln = inPeriod.Sum(x => x.Quantity);
            var tgn = inPeriod.Sum(CalcInVal);

            var outPeriod = groupInst.Where(pi =>
                (pi.Status == "2" || string.Equals(pi.Status, "OUTSTOCK", StringComparison.OrdinalIgnoreCase))
                && pi.DateOut.HasValue && pi.DateOut.Value >= fromDate && pi.DateOut.Value <= endBoundary
                && (!pi.StockOutId.HasValue || !soHeaders.TryGetValue(pi.StockOutId.Value, out var soh) || (soh.Status != "4" && soh.Status != "5"))).ToList();
            var slx = outPeriod.Sum(x => x.Quantity);
            var tgx = outPeriod.Sum(CalcOutVal);

            var slc = sld + sln - slx;
            var tgc = tgd + tgn - outPeriod.Sum(CalcInVal);

            if (groupInst.Count == 0)
            {
                var pMatch = partByCode.TryGetValue(pCode, out var mp0) ? mp0 : null;
                var balQty = balances.Where(sb => pMatch is not null && (string.Equals(sb.PartID, pMatch.PartID, StringComparison.OrdinalIgnoreCase) || string.Equals(sb.PartID, pCode, StringComparison.OrdinalIgnoreCase)))
                    .Sum(sb => sb.InStockQuantity);
                sld = balQty;
                slc = balQty;
                tgd = Math.Round(balQty * (pMatch?.Cost ?? 0m), 0, MidpointRounding.AwayFromZero);
                tgc = tgd;
            }

            partByCode.TryGetValue(pCode, out var mp);
            result.Add(new ReportInOutStockHtcRow(
                pCode,
                mp?.PartName ?? pCode,
                mp?.Unit ?? "",
                loc,
                Math.Round(sld, 2, MidpointRounding.AwayFromZero),
                Math.Round(tgd, 0, MidpointRounding.AwayFromZero),
                Math.Round(sln, 2, MidpointRounding.AwayFromZero),
                Math.Round(tgn, 0, MidpointRounding.AwayFromZero),
                Math.Round(slx, 2, MidpointRounding.AwayFromZero),
                Math.Round(tgx, 0, MidpointRounding.AwayFromZero),
                Math.Round(slc, 2, MidpointRounding.AwayFromZero),
                Math.Round(tgc, 0, MidpointRounding.AwayFromZero)
            ));
        }

        return result;
    }

    private sealed record InvBalanceGroupByPartHtcRow(
        string DealerCode,
        string DealerName,
        string Address,
        string PhoneNo,
        decimal TotalInStockQuantity
    );

    private static async Task<List<InvBalanceGroupByPartHtcRow>> BuildInvBalanceGroupByPartHtcAsync(
        AppDbContext db, Guid orgId, string partCode)
    {
        var pc = partCode.Trim().ToUpperInvariant();
        var matchingParts = await db.ServiceParts
            .Where(p => p.OrgId == orgId && p.PartCode.ToUpper() == pc)
            .AsNoTracking().ToListAsync();

        var partKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pc };
        foreach (var mp in matchingParts)
        {
            if (!string.IsNullOrWhiteSpace(mp.PartID)) partKeys.Add(mp.PartID);
            partKeys.Add(mp.Id.ToString(CultureInfo.InvariantCulture));
        }

        var balances = (await db.SerInvStockBalances.Where(sb => sb.OrgId == orgId).AsNoTracking().ToListAsync())
            .Where(sb => !string.IsNullOrWhiteSpace(sb.PartID) && partKeys.Contains(sb.PartID))
            .ToList();

        var dealers = (await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync())
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var grouped = balances
            .Where(sb => !string.IsNullOrWhiteSpace(sb.DealerCode))
            .GroupBy(sb => sb.DealerCode!, StringComparer.OrdinalIgnoreCase)
            .Select(gg => new
            {
                DealerCode = gg.Key,
                TotalQty = gg.Sum(x => x.InStockQuantity)
            })
            .Where(x => x.TotalQty != 0m)
            .OrderBy(x => x.DealerCode)
            .Select(x =>
            {
                dealers.TryGetValue(x.DealerCode, out var dl);
                return new InvBalanceGroupByPartHtcRow(
                    x.DealerCode,
                    dl?.DealerName ?? x.DealerCode,
                    dl?.Address ?? "",
                    dl?.Phone ?? "",
                    Math.Round(x.TotalQty, 2, MidpointRounding.AwayFromZero)
                );
            })
            .ToList();

        return grouped;
    }

    private sealed record ChartWarrantyBaseItem(
        string CreatedMonth,
        string? Orginal,
        string? ModelCarSv,
        decimal TotalAmountPart,
        decimal TotalAmountService
    );

    private sealed record ChartWarrantyRow(
        string Key,
        decimal TotalAmountPart,
        decimal TotalAmountService,
        decimal TotalAmount
    );

    private static async Task<List<ChartWarrantyBaseItem>> BuildWarrantyChartBaseAsync(
        AppDbContext db, Guid orgId, DateTime fromDate, DateTime toDate, bool? queryFullHistory = null)
    {
        var htcDealerCodes = (await db.Dealers
            .Where(d => d.OrgId == orgId && d.FlagDealerHTC == "1")
            .Select(d => d.DealerCode)
            .ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var effectiveFrom = fromDate;
        if (queryFullHistory == false)
        {
            var cutoff = DateTime.Today.AddYears(-1);
            if (cutoff > effectiveFrom) effectiveFrom = cutoff;
        }

        var claims = (await db.ServiceWarrantyClaims
            .Where(c => c.OrgId == orgId && c.CreatedAt >= effectiveFrom && c.CreatedAt <= toDate && c.DealerCode != null)
            .AsNoTracking().ToListAsync())
            .Where(c => htcDealerCodes.Contains(c.DealerCode!))
            .ToList();

        if (claims.Count == 0) return new List<ChartWarrantyBaseItem>();

        var claimIds = claims.Select(c => c.Id).ToList();
        var partItems = await db.WarrantyClaimPartItems
            .Where(p => p.OrgId == orgId && claimIds.Contains(p.ClaimId) && p.WarrantyStatus == "ACCE")
            .ToListAsync();
        var svcItems = await db.WarrantyClaimServiceItems
            .Where(s => s.OrgId == orgId && claimIds.Contains(s.ClaimId) && s.WarrantyStatus == "ACCE")
            .AsNoTracking().ToListAsync();

        var vinModels = await db.MstVinModelOrginals
            .Where(v => v.OrgId == orgId && v.FlagActive == "1")
            .ToListAsync();
        var vinMap = vinModels.GroupBy(v => v.VINCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(gg => gg.Key, gg => gg.First(), StringComparer.OrdinalIgnoreCase);

        var result = new List<ChartWarrantyBaseItem>();
        foreach (var c in claims)
        {
            var amtPart = partItems.Where(p => p.ClaimId == c.Id)
                .Sum(p => p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m));
            var amtSvc = svcItems.Where(s => s.ClaimId == c.Id)
                .Sum(s => (s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m));

            var vin = (c.Vin ?? "").Trim().ToUpperInvariant();
            MstVinModelOrginal? match = null;
            if (vin.Length >= 5 && vinMap.TryGetValue(vin[..5], out var m5)) match = m5;
            else if (vin.Length >= 4 && vinMap.TryGetValue(vin[..4], out var m4)) match = m4;

            var orginal = match?.OrginalCode;
            if (string.IsNullOrWhiteSpace(orginal))
            {
                if (vin.StartsWith("KMJ") || vin.StartsWith("KMH") || vin.StartsWith("KMF")) orginal = "HMC";
                else if (vin.StartsWith("MAL")) orginal = "HMI";
                else if (vin.StartsWith("RLU")) orginal = "HTMV";
            }

            var model = FirstNonEmpty(match?.ModelCode, c.ModelID);
            result.Add(new ChartWarrantyBaseItem(
                c.CreatedAt.ToString("yyyy-MM", CultureInfo.InvariantCulture),
                string.IsNullOrWhiteSpace(orginal) ? null : orginal,
                string.IsNullOrWhiteSpace(model) ? null : model,
                amtPart,
                amtSvc
            ));
        }

        return result;
    }

    private static IResult BuildChartCsv(List<ChartWarrantyRow> items, string keyHeader, string fileName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{keyHeader},Tong tien phu tung,Tong tien nhan cong,Tong tien bao cao bao hanh");
        foreach (var r in items)
        {
            sb.AppendLine(string.Join(",",
                CsvEsc(r.Key),
                r.TotalAmountPart.ToString("0", CultureInfo.InvariantCulture),
                r.TotalAmountService.ToString("0", CultureInfo.InvariantCulture),
                r.TotalAmount.ToString("0", CultureInfo.InvariantCulture)));
        }
        return Results.File(Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray(),
            "text/csv; charset=utf-8", fileName);
    }

    private static bool TryParseMonthRange(string? monthStr, out DateTime fromDate, out DateTime toDate)
    {
        fromDate = default;
        toDate = default;
        if (string.IsNullOrWhiteSpace(monthStr)) return false;
        var s = monthStr.Trim();
        if (!DateTime.TryParseExact(s, new[] { "yyyy-MM", "MM/yyyy", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return false;
        fromDate = new DateTime(dt.Year, dt.Month, 1, 0, 0, 0);
        toDate = fromDate.AddMonths(1).AddSeconds(-1);
        return true;
    }

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out dt)
            || DateTime.TryParse(s.Trim(), out dt);
    }

    private static string MapExpenseTypeName(string code) => code.ToUpperInvariant() switch
    {
        "ROREPAIR" => "Sửa chữa",
        "ROINSURANCE" => "Bảo hiểm",
        "ROWARRANTY" => "Bảo hành",
        "LOCAL" or "ROLOCAL" => "Nội bộ",
        "GENERAL" => "Chung",
        _ => code
    };

    private static string EscapeLike(string input)
        => input.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static string FirstNonEmpty(params string?[] vals)
        => vals.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim() ?? "";

    internal static async Task<string?> ResolveDealerScopeAsync(AppDbContext db, Guid orgId, ClaimsPrincipal user)
    {
        var claimDealer = FirstNonEmpty(user.FindFirst("dealer_code")?.Value, user.FindFirst("dealerCode")?.Value);
        var sub = FirstNonEmpty(user.FindFirst("sub")?.Value, user.Identity?.Name, user.FindFirst("name")?.Value);

        string? userDealer = claimDealer.Length > 0 ? claimDealer : null;
        string? flagSysAdmin = null;
        if (userDealer is null && sub.Length > 0)
        {
            var sysUser = await db.SysUsers
                .FirstOrDefaultAsync(u => u.OrgId == orgId && u.FlagActive == "1"
                    && (u.UserCode.ToUpper() == sub.ToUpper() || (u.UserName != null && u.UserName.ToUpper() == sub.ToUpper())));
            if (sysUser is not null)
            {
                userDealer = sysUser.DealerCode;
                flagSysAdmin = sysUser.FlagSysAdmin;
            }
        }

        if (string.IsNullOrWhiteSpace(userDealer))
        {
            if (flagSysAdmin == "1" || user.IsInRole("admin")) return null;
            return ""; // fail-closed nếu user không gắn đại lý và không phải admin
        }

        var dlTrim = userDealer.Trim();
        if (string.Equals(dlTrim, "HTC", StringComparison.OrdinalIgnoreCase)) return null;

        var dealer = await db.Dealers
            .FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode.ToUpper() == dlTrim.ToUpperInvariant());
        if (dealer is not null && dealer.FlagDirect == "1") return null;

        return dlTrim;
    }

    private static string GetActor(ClaimsPrincipal user)
        => FirstNonEmpty(user.FindFirst("name")?.Value, user.FindFirst("sub")?.Value, user.Identity?.Name, "SYSTEM");

    private static string CsvEsc(string? val)
    {
        var s = val ?? "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}

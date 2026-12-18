using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 3 của Module Service (tách độc lập, KHÔNG chạm Program.cs) — port 1:1 10 màn hình FrmSer* CHUA_CO:
/// 1. FrmSer_AssignmentWorkEngineerList.cs → /ser_assignment_work_engineer_list.html + /api/mod-service/assignment-engineers*
/// 2. FrmServiceStatus.cs                  → /ser_service_status.html                  + /api/mod-service/service-status*
/// 3. FrmServiceHistory.cs                 → /ser_service_history.html                 + /api/mod-service/service-history*
/// 4. FrmServices.cs                       → /ser_services.html                        + /api/mod-service/services*
/// 5. FrmServiceSearch.cs                  → /ser_service_search.html                  + /api/mod-service/services* (paging + quick-save)
/// 6. FrmServiceTypeSearch.cs              → /ser_service_type_search.html             + /api/mod-service/service-types*
/// 7. FrmServiceTypeModify.cs              → /ser_service_type_modify.html             + /api/mod-service/service-types/{id}
/// 8. FrmSer_Order_Part_SearchPart.cs      → /ser_order_part_search_part.html          + /api/mod-service/order-parts/search-parts
/// 9. FrmSer_SupplierPaymentMng.cs         → /ser_supplier_payment_mng.html            + /api/mod-service/supplier-payments*
/// 10. FrmSer_SupplierPayment_Part_Search.cs → /ser_supplier_payment_part_search.html  + /api/mod-service/supplier-payments/search-parts*
/// </summary>
public static class ServiceModuleWave3Endpoints
{
    private static readonly Regex SpecialCodeRegex = new(@"[^A-Za-z0-9\-_.]", RegexOptions.Compiled);

    private static readonly IReadOnlyDictionary<string, string> WorkTypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["SCC"] = "Sửa chữa chung",
        ["SCD"] = "Sửa chữa đồng",
        ["SCN"] = "Sửa chữa nhanh",
        ["SCS"] = "Sửa chữa sơn",
        ["SCDB"] = "Sửa chữa đặc biệt",
        ["SCLR"] = "Sửa chữa lắp ráp",
        ["SCKSC"] = "Sửa chữa khác / Kiểm tra",
    };

    private static readonly IReadOnlyDictionary<string, string> PaymentTypeNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["PMT"] = "Thanh toán",
        ["PMC"] = "Cấn trừ",
        ["PMA"] = "Điều chỉnh",
    };

    private static readonly HashSet<string> AllowedEngineerStaffTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "BDN", "SCC", "KTVD", "KTVS"
    };

    public static void MapModuleServiceWave3(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 0. DANH MỤC TRA CỨU WAVE 3
        // =========================================================================
        g.MapGet("/wave3-lookups", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim();

            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { dealerCode = d.DealerCode, dealerName = d.DealerName })
                .ToListAsync();

            var groupRepairs = await db.GroupRepairs
                .Where(gr => gr.OrgId == t.OrgId && (gr.IsActive == null || gr.IsActive == "1")
                    && (dl.Length == 0 || gr.DealerCode == null || gr.DealerCode == "" || gr.DealerCode == dl))
                .OrderBy(gr => gr.GroupRNo)
                .Select(gr => new { groupRID = gr.Id, groupRNo = gr.GroupRNo, groupRName = gr.GroupRName, dealerCode = gr.DealerCode ?? "" })
                .ToListAsync();

            var serviceTypes = await db.SerServiceTypes
                .Where(st => st.OrgId == t.OrgId && st.FlagActive == "1"
                    && (dl.Length == 0 || st.DealerCode == null || st.DealerCode == "" || st.DealerCode == dl))
                .OrderBy(st => st.Id)
                .Select(st => new { typeID = st.Id, typeName = st.TypeName, dealerCode = st.DealerCode ?? "" })
                .ToListAsync();

            var customerTypes = await db.CustomerTypes
                .Where(ct => ct.OrgId == t.OrgId && ct.FlagActive == "1"
                    && (dl.Length == 0 || ct.DealerCode == null || ct.DealerCode == "" || ct.DealerCode == dl))
                .OrderBy(ct => ct.Id)
                .Select(ct => new { cusTypeID = ct.Id.ToString(), cusTypeCode = ct.CusTypeCode, cusTypeName = ct.CusTypeName ?? ct.CusTypeCode, cusFactor = ct.CusFactor })
                .ToListAsync();

            var suppliers = await db.SerMstSuppliers
                .Where(s => s.OrgId == t.OrgId && s.FlagActive == "1"
                    && (dl.Length == 0 || s.DealerCode == null || s.DealerCode == "" || s.DealerCode == dl))
                .OrderBy(s => s.SupplierCode)
                .Select(s => new
                {
                    supplierID = string.IsNullOrWhiteSpace(s.SupplierID) ? s.Id.ToString() : s.SupplierID!,
                    supplierCode = s.SupplierCode,
                    supplierName = s.SupplierName ?? s.SupplierCode,
                    address = s.Address ?? ""
                }).ToListAsync();

            var partTypes = await db.SerPartTypes
                .Where(pt => pt.OrgId == t.OrgId && pt.FlagActive == "1")
                .OrderBy(pt => pt.TypeCode).ThenBy(pt => pt.Id)
                .Select(pt => new { partTypeID = pt.Id, typeCode = pt.TypeCode ?? pt.Id.ToString(), typeName = pt.TypeName })
                .ToListAsync();

            var repairOrders = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId)
                .OrderByDescending(r => r.CreatedAt)
                .Take(100)
                .Select(r => new { roId = r.Id, roNo = r.RONo, plateNo = r.LicensePlate, vin = r.Vin ?? "", status = r.Status, dealerCode = r.DealerCode ?? "" })
                .ToListAsync();

            return Results.Ok(new
            {
                dealers,
                groupRepairs,
                workTypes = WorkTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                serviceTypes,
                customerTypes,
                suppliers,
                partTypes,
                repairOrders,
                paymentTypes = PaymentTypeNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                supplierPaymentStatuses = new[]
                {
                    new { code = "P", name = "Mới tạo" },
                    new { code = "A", name = "Đã duyệt" },
                }
            });
        });

        // =========================================================================
        // 1. MÀN 1 — FrmSer_AssignmentWorkEngineerList.cs (Ser_Engineer / Ser_GroupRepair)
        // =========================================================================

        // 1.1. Tra cứu KTV theo tổ nhóm, loại KTV (BDN,SCC,KTVD,KTVS), ngày làm việc & RO đang phân công
        // 1:1 SerEngineerGet01 (BizCarSv.Service.cs:12189) + FrmSer_AssignmentWorkEngineerList.InitGrid/btnSearch
        g.MapGet("/assignment-engineers", async (
            AppDbContext db,
            ITenantContext t,
            string? groupRID,
            string? dealerCode,
            string? engineerNo,
            string? engineerName,
            long? roId,
            string? workType,
            bool? onlyServiceTypes) =>
        {
            var today = DateTime.Today;
            var q = db.ServiceEngineers.Where(e => e.OrgId == t.OrgId && e.IsActive == "1");

            // Exact `=` cho mã tổ sửa chữa & đại lý (nguồn groupRID="0" nghĩa là Tất cả)
            if (!string.IsNullOrWhiteSpace(groupRID) && groupRID.Trim() != "0" && long.TryParse(groupRID.Trim(), out var gid))
            {
                q = q.Where(e => e.GroupRID == gid);
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(e => e.DealerCode == null || e.DealerCode == "" || e.DealerCode.ToUpper() == dl);
            }

            var allActive = await q.OrderBy(e => e.GroupRID).ThenBy(e => e.EngineerNo).AsNoTracking().ToListAsync();

            // Lọc ngày công tác: StartWorkDate <= today && (FinishWorkDate == null || FinishWorkDate >= today)
            allActive = allActive.Where(e =>
                (e.StartWorkDate == null || e.StartWorkDate.Value.Date <= today)
                && (e.FinishWorkDate == null || e.FinishWorkDate.Value.Date >= today)).ToList();

            // Lọc cứng loại KTV nguồn FrmSer_AssignmentWorkEngineerList.GetStringType(): IN ('BDN','SCC','KTVD','KTVS')
            if (onlyServiceTypes != false)
            {
                allActive = allActive.Where(e =>
                    !string.IsNullOrWhiteSpace(e.IsEngineer) && AllowedEngineerStaffTypes.Contains(e.IsEngineer.Trim())).ToList();
            }

            // LIKE cho EngineerNo, EngineerName
            if (!string.IsNullOrWhiteSpace(engineerNo))
            {
                var kw = engineerNo.Trim();
                allActive = allActive.Where(e => e.EngineerNo.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(engineerName))
            {
                var kw = engineerName.Trim();
                allActive = allActive.Where(e => e.EngineerName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var grpMap = await db.GroupRepairs.Where(gr => gr.OrgId == t.OrgId)
                .ToDictionaryAsync(gr => gr.Id, gr => gr);
            var staffMap = (await db.MstStaffs.Where(ms => ms.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(ms => ms.StaffCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First().StaffName ?? gp.Key, StringComparer.OrdinalIgnoreCase);

            // Lấy danh sách đã phân công nếu truyền roId + workType
            var assignedSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (roId.HasValue && roId.Value > 0)
            {
                var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId.Value);
                if (ro is not null)
                {
                    var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(w =>
                        w.OrgId == t.OrgId && (w.RONo == ro.RONo || w.ROID == ro.Id.ToString()));
                    if (aw is not null)
                    {
                        var wt = (workType ?? "").Trim().ToUpperInvariant();
                        var assignedNos = await db.SerAssignmentWorkEngineers
                            .Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == aw.Id
                                && (wt.Length == 0 || x.WorkType.ToUpper() == wt))
                            .Select(x => x.EngineerNo)
                            .ToListAsync();
                        foreach (var n in assignedNos) assignedSet.Add(n);
                    }
                }
            }

            var available = new List<object>();
            var assigned = new List<object>();

            foreach (var e in allActive)
            {
                grpMap.TryGetValue(e.GroupRID ?? 0L, out var grp);
                var typeName = !string.IsNullOrWhiteSpace(e.IsEngineer) && staffMap.TryGetValue(e.IsEngineer.Trim(), out var sn)
                    ? sn
                    : (e.IsEngineer ?? "");

                var item = new
                {
                    engineerID = e.Id,
                    engineerNo = e.EngineerNo,
                    engineerName = e.EngineerName,
                    groupRID = e.GroupRID ?? 0L,
                    groupRNo = grp?.GroupRNo ?? "",
                    groupRName = grp?.GroupRName ?? "",
                    isEngineer = e.IsEngineer ?? "",
                    typeEngineer = typeName,
                    dealerCode = e.DealerCode ?? "",
                    startWorkDate = e.StartWorkDate?.ToString("yyyy-MM-dd") ?? "",
                    finishWorkDate = e.FinishWorkDate?.ToString("yyyy-MM-dd") ?? ""
                };

                if (assignedSet.Contains(e.EngineerNo)) assigned.Add(item);
                else available.Add(item);
            }

            return Results.Ok(new
            {
                totalAvailable = available.Count,
                totalAssigned = assigned.Count,
                availableEngineers = available,
                assignedEngineers = assigned
            });
        });

        // 1.2. Lưu danh sách KTV phân công (1:1 btnSave_Click → Update_Englist + đồng bộ Ser_AssignmentWorkEngineer & Ser_ROServiceItemsEngineer)
        g.MapPost("/assignment-engineers/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModAssignEngineerSaveDto dto) =>
        {
            var workType = (dto.WorkType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(workType) || !WorkTypeNames.ContainsKey(workType))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_AssignmentWork_Update",
                    message = "Loại công việc phân công không hợp lệ (chỉ nhận SCC, SCD, SCN, SCS, SCDB, SCLR, SCKSC)."
                });
            }

            RepairOrder? ro = null;
            if (dto.RoId.HasValue && dto.RoId.Value > 0)
                ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == dto.RoId.Value);
            else if (!string.IsNullOrWhiteSpace(dto.RONo))
                ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == dto.RONo.Trim());

            if (ro is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_AssignmentWork_Update_RONotFound",
                    message = "Không tìm thấy lệnh sửa chữa (RO) để gán danh sách kỹ thuật viên."
                });
            }

            var who = GetActor(user);
            var now = DateTime.Now;
            var engNos = (dto.EngineerNos ?? new List<string>())
                .Where(x => !string.IsNullOrWhiteSpace(x))
                .Select(x => x.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(w =>
                    w.OrgId == t.OrgId && (w.RONo == ro.RONo || w.ROID == ro.Id.ToString()));
                if (aw is null)
                {
                    aw = new SerAssignmentWork
                    {
                        OrgId = t.OrgId,
                        ROID = ro.Id.ToString(),
                        RONo = ro.RONo,
                        CreateDTime = now,
                        CreateBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who,
                        UpdatedAt = now
                    };
                    db.SerAssignmentWorks.Add(aw);
                    await db.SaveChangesAsync();
                }

                // Xoá danh sách cũ của loại công việc này rồi ghi lại 1:1 nguồn Ser_AssignmentWorkEngineer
                var oldRows = await db.SerAssignmentWorkEngineers
                    .Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == aw.Id && x.WorkType.ToUpper() == workType)
                    .ToListAsync();
                if (oldRows.Count > 0) db.SerAssignmentWorkEngineers.RemoveRange(oldRows);

                foreach (var eno in engNos)
                {
                    db.SerAssignmentWorkEngineers.Add(new SerAssignmentWorkEngineer
                    {
                        OrgId = t.OrgId,
                        AssignmentWorkId = aw.Id,
                        EngineerNo = eno,
                        WorkType = workType,
                        UpdatedAt = now,
                        UpdatedBy = who
                    });
                }

                // Side-effect 1:1 nguồn: đồng bộ RoServiceItemEngineer cho các hạng mục RO cùng loại công việc
                var roSvcItems = await db.RoServiceItems
                    .Where(s => s.OrgId == t.OrgId && s.RoId == ro.Id && (s.ROType == null || s.ROType.ToUpper() == workType))
                    .AsNoTracking().ToListAsync();
                var roSvcIds = roSvcItems.Select(s => s.Id).ToList();
                if (roSvcIds.Count > 0)
                {
                    var oldSvcEng = await db.RoServiceItemEngineers
                        .Where(x => x.OrgId == t.OrgId && roSvcIds.Contains(x.RoServiceItemId))
                        .ToListAsync();
                    if (oldSvcEng.Count > 0) db.RoServiceItemEngineers.RemoveRange(oldSvcEng);

                    foreach (var item in roSvcItems)
                    {
                        foreach (var eno in engNos)
                        {
                            db.RoServiceItemEngineers.Add(new RoServiceItemEngineer
                            {
                                OrgId = t.OrgId,
                                RoServiceItemId = item.Id,
                                SerCode = item.SerCode,
                                EngineerNo = eno
                            });
                        }
                    }
                }

                if (engNos.Count > 0)
                {
                    var engNames = await db.ServiceEngineers
                        .Where(e => e.OrgId == t.OrgId && engNos.Contains(e.EngineerNo))
                        .Select(e => e.EngineerName)
                        .ToListAsync();
                    ro.Engineer = engNames.Count > 0 ? string.Join(", ", engNames) : string.Join(", ", engNos);
                }
                aw.LogLUDateTime = now;
                aw.LogLUBy = who;
                aw.UpdatedAt = now;

                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                saved = true,
                message = $"Đã cập nhật {engNos.Count} kỹ thuật viên cho lệnh {ro.RONo} ({workType}).",
                roId = ro.Id,
                roNo = ro.RONo,
                workType,
                engineerNos = engNos
            });
        });

        // =========================================================================
        // 2. MÀN 2 — FrmServiceStatus.cs (Ser_RO / Ser_Customer / Ser_Car / Ser_Mst_Model)
        // =========================================================================

        // 2.1. Tra cứu trạng thái sửa chữa TOP 500 (1:1 Ser_RO_GetStatusList, BizCarSv.Service01.cs:579)
        g.MapGet("/service-status", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? checkInDate,
            string? statuses,
            string? frameNo,
            string? plateNo,
            string? quotationNo) =>
        {
            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId);

            // Exact `=` cho DealerCode
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dl);
            }

            // Strip "BG-" theo đúng BizCarSv.Service01.cs:709 trước khi exact `=`
            if (!string.IsNullOrWhiteSpace(quotationNo))
            {
                var cleanRo = quotationNo.Trim().Replace("BG-", "", StringComparison.OrdinalIgnoreCase);
                q = q.Where(r => r.RONo.ToUpper() == cleanRo.ToUpper());
            }

            // Lọc danh sách mã trạng thái TConst.Ser_RO_Stage
            var statusSet = (statuses ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .ToHashSet();
            if (statusSet.Count > 0)
            {
                q = q.Where(r => statusSet.Contains(r.Status.ToUpper()));
            }

            var ros = await q.OrderByDescending(r => r.CheckInDate ?? r.CreatedAt)
                .AsNoTracking().ToListAsync();

            // Join Car, Model, TradeMark để lấy PlateNo, FrameNo, ModelName, TradeMarkName, ColorCode
            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var trademarks = await db.ServiceTradeMarks.Where(tm => tm.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var result = new List<object>();
            var hasDateFilter = TryParseDate(checkInDate, out var dtCheckIn);

            foreach (var r in ros)
            {
                var car = cars.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(r.CarID) && c.CarID == r.CarID)
                    || (!string.IsNullOrWhiteSpace(r.Vin) && string.Equals(c.FrameNo, r.Vin, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(r.LicensePlate) && string.Equals(c.PlateNo, r.LicensePlate, StringComparison.OrdinalIgnoreCase)));

                var effectivePlate = FirstNonEmpty(r.LicensePlate, car?.PlateNo);
                var effectiveVin = FirstNonEmpty(r.Vin, car?.FrameNo);

                // Lọc frameNo / plateNo / checkInDate TRƯỚC Take(500) (1:1 BizCarSv.Service01.cs:714-715)
                if (!string.IsNullOrWhiteSpace(frameNo) && !effectiveVin.Contains(frameNo.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(plateNo) && !effectivePlate.Contains(plateNo.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                var effCheckIn = r.CheckInDate ?? r.CreatedAt;
                if (hasDateFilter && effCheckIn.Date != dtCheckIn.Date)
                    continue;

                if (result.Count >= 500) break;

                var mdlCode = FirstNonEmpty(r.ModelID, car?.ModelCode);
                var mdl = models.FirstOrDefault(m => string.Equals(m.ModelID, mdlCode, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(m.ModelCode, mdlCode, StringComparison.OrdinalIgnoreCase));
                var tmCode = FirstNonEmpty(r.TradeMarkCode, car?.TradeMark, mdl?.TradeMarkCode);
                var tm = trademarks.FirstOrDefault(x => string.Equals(x.TradeMarkCode, tmCode, StringComparison.OrdinalIgnoreCase));

                var tmModel = FirstNonEmpty(
                    r.TrademarkNameModel,
                    string.Join(" - ", new[] { tm?.TradeMarkName ?? tmCode, mdl?.ModelName ?? mdlCode }.Where(s => !string.IsNullOrWhiteSpace(s))));

                result.Add(new
                {
                    roId = r.Id,
                    roNo = r.RONo,
                    roroNo = "BG-" + r.RONo,
                    dealerCode = r.DealerCode ?? "",
                    plateNo = effectivePlate,
                    frameNo = effectiveVin,
                    modelName = mdl?.ModelName ?? mdlCode,
                    tradeMarkName = tm?.TradeMarkName ?? tmCode,
                    trademarkNameModel = tmModel,
                    colorCode = FirstNonEmpty(r.ColorCode, car?.ColorCode),
                    cusName = r.CusName ?? "",
                    cusRequest = r.CusRequest ?? "",
                    checkInDate = effCheckIn.ToString("yyyy-MM-dd HH:mm"),
                    planedDeliveryDate = r.PlanedDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    checkEndDate = r.CheckEndDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    paidCreatedDate = r.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    actualDeliveryDate = r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    creator = r.Creator ?? r.CreatedBy ?? "",
                    assistant = r.Assistant ?? "",
                    status = r.Status,
                    statusName = GetRoStatusName(r.Status)
                });
            }

            return Results.Ok(new { total = result.Count, items = result });
        });

        // 2.2. Chuyển trạng thái sửa chữa lệnh RO + ghi RoHistory (cắt giây tới phút 1:1 SerROStatusUpdate)
        g.MapPost("/service-status/{roId:long}/update-stage", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, long roId, ModServiceStatusUpdateDto dto) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
            {
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_RO_NotFound", message = $"Không tìm thấy lệnh sửa chữa ROID = {roId}." });
            }

            var target = (dto.Status ?? "").Trim().ToUpperInvariant();
            if (target is not ("CRE" or "PRT" or "HRO" or "INGA" or "CEND" or "RPRD" or "PAID" or "FNS" or "REJ" or "W4P" or "HPA" or "NORE"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_CheckDB_StatusNotMatch",
                    message = $"Mã trạng thái '{target}' không thuộc TConst.Ser_RO_Stage."
                });
            }

            // State machine 1:1 SerROStatusUpdate (BizCarSv.Service01.cs:9505-9736)
            var current = (ro.Status ?? "").Trim().ToUpperInvariant();
            if (target == "INGA" && current is not ("CRE" or "PRT" or "HRO"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidStatusInGarage",
                    message = $"Chỉ chuyển sang Đang sửa (INGA) từ CRE/PRT/HRO (hiện tại: '{current}')."
                });
            }
            if (target == "RPRD")
            {
                if (current != "INGA")
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidStatusRepaired",
                        message = $"Chỉ chuyển sang Sửa xong (RPRD) từ Đang sửa (INGA), hiện tại: '{current}'."
                    });
                }
                if (string.Equals(ro.FlagPause, "0", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidFlagPause",
                        message = "Không thể chuyển sang Sửa xong (RPRD) khi FlagPause = '0'!"
                    });
                }
            }
            if (target == "CEND" && current != "RPRD")
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidStatusCheckEnd",
                    message = $"Chỉ chuyển sang Kiểm tra cuối cùng (CEND) từ Sửa xong (RPRD), hiện tại: '{current}'."
                });
            }
            if (target == "PAID" && current != "CEND")
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidStatusPaid",
                    message = $"Chỉ chuyển sang Thanh toán xong (PAID) từ Kiểm tra cuối cùng (CEND), hiện tại: '{current}'."
                });
            }
            if (target == "FNS" && current != "PAID")
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_UpdateStatus_InvalidStatusFinished",
                    message = $"Chỉ chuyển sang Đã giao xe (FNS) từ Thanh toán xong (PAID), hiện tại: '{current}'."
                });
            }

            var now = DateTime.Now;
            var nowMinute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0);
            var who = GetActor(user);

            ro.Status = target;
            ro.LogLUDateTime = now;
            ro.LogLUBy = who;

            if (target == "INGA" && ro.StartDate is null) ro.StartDate = nowMinute;
            if (target == "RPRD")
            {
                ro.FinishedDate = nowMinute;
                if (dto.TotalActHours.HasValue) ro.TotalActHours = dto.TotalActHours.Value;
            }
            if (target == "CEND") ro.CheckEndDate = nowMinute;
            if (target == "PAID")
            {
                ro.PaidCreatedDate = nowMinute;
                if (!string.IsNullOrWhiteSpace(dto.IsCusPaymentAll)) ro.IsCusPaymentAll = dto.IsCusPaymentAll.Trim();
            }
            if (target == "FNS") ro.ActualDeliveryDate = nowMinute;
            if (target == "REJ")
            {
                ro.RejectedAt = nowMinute;
                ro.RejectNote = dto.Reason;
            }

            db.RoHistories.Add(new RoHistory
            {
                OrgId = t.OrgId,
                ROHID = $"ROH-{now:yyyyMMddHHmmssfff}",
                ROID = ro.Id.ToString(),
                Status = target,
                Reason = string.IsNullOrWhiteSpace(dto.Reason) ? GetRoStatusName(target) : dto.Reason.Trim(),
                LogLUDateTime = now,
                LogLUBy = who
            });

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated = true,
                roId = ro.Id,
                roNo = ro.RONo,
                status = ro.Status,
                statusName = GetRoStatusName(ro.Status),
                checkEndDate = ro.CheckEndDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                paidCreatedDate = ro.PaidCreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? ""
            });
        });

        // =========================================================================
        // 3. MÀN 3 — FrmServiceHistory.cs (Ser_ServiceHistory_Get / Ser_ROPart_Get)
        // =========================================================================

        // 3.1. Lịch sử dịch vụ xe theo Biển số / VIN (1:1 Ser_ServiceHistory_Get, BizCarSv.Service01.cs:432)
        g.MapGet("/service-history", async (
            AppDbContext db,
            ITenantContext t,
            string? plateNo,
            string? frameNo,
            string? dealerCode) =>
        {
            var callerDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var plateFilter = (plateNo ?? "").Trim().ToUpperInvariant();
            var vinFilter = (frameNo ?? "").Trim().ToUpperInvariant();

            var cars = await db.ServiceCars.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ros = await db.RepairOrders.Where(r => r.OrgId == t.OrgId)
                .OrderByDescending(r => r.FinishedDate ?? r.CreatedAt)
                .AsNoTracking().ToListAsync();

            var plateTokens = (plateNo ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vinTokens = (frameNo ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var items = new List<object>();
            foreach (var r in ros)
            {
                var car = cars.FirstOrDefault(c =>
                    (!string.IsNullOrWhiteSpace(r.CarID) && c.CarID == r.CarID)
                    || (!string.IsNullOrWhiteSpace(r.Vin) && string.Equals(c.FrameNo, r.Vin, StringComparison.OrdinalIgnoreCase))
                    || (!string.IsNullOrWhiteSpace(r.LicensePlate) && string.Equals(c.PlateNo, r.LicensePlate, StringComparison.OrdinalIgnoreCase)));

                var effPlate = FirstNonEmpty(r.LicensePlate, car?.PlateNo);
                var effVin = FirstNonEmpty(r.Vin, car?.FrameNo);

                // Exact `==` / IN theo danh sách '|' 1:1 SqlUtils.BuildClauseConditionList (BizCarSv.Service01.cs:513)
                if (plateTokens.Count > 0 && !plateTokens.Contains(effPlate))
                    continue;
                if (vinTokens.Count > 0 && !vinTokens.Contains(effVin))
                    continue;

                // Luật CanShowDetail 1:1 BizCarSv.Service01.cs:497: cùng đại lý mới mở báo giá chi tiết (=1), khác đại lý = 0 (chỉ xem phụ tùng)
                var canShowDetail = string.IsNullOrWhiteSpace(callerDealer)
                    || string.Equals(r.DealerCode ?? "", callerDealer, StringComparison.OrdinalIgnoreCase)
                    ? "1"
                    : "0";

                items.Add(new
                {
                    roId = r.Id,
                    roNo = r.RONo,
                    roroNo = "BG-" + r.RONo,
                    dealerCode = r.DealerCode ?? "",
                    plateNo = effPlate,
                    frameNo = effVin,
                    trademarkNameModel = r.TrademarkNameModel ?? car?.ModelCode ?? "",
                    colorCode = FirstNonEmpty(r.ColorCode, car?.ColorCode),
                    km = r.Km ?? "",
                    checkInDate = (r.CheckInDate ?? r.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    planedDeliveryDate = r.PlanedDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    actualDeliveryDate = r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    finishedDate = r.FinishedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    cusName = canShowDetail == "1" ? (r.CusName ?? "") : "******",
                    cusRequest = r.CusRequest ?? "",
                    assistant = r.Assistant ?? "",
                    creator = canShowDetail == "1" ? (r.Creator ?? "") : "******",
                    status = r.Status,
                    statusName = GetRoStatusName(r.Status),
                    canShowDetail
                });
            }

            return Results.Ok(new { total = items.Count, items });
        });

        // 3.2. Chi tiết phụ tùng & công việc trong lịch sử dịch vụ (1:1 Ser_ROPart_Get, BizCarSv.Service01.cs:3606)
        g.MapGet("/service-history/{roId:long}/parts", async (AppDbContext db, ITenantContext t, long roId) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
            {
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_RO_NotFound", message = $"Không tìm thấy ROID = {roId}." });
            }

            var partRows = await db.RoPartItems
                .Where(p => p.OrgId == t.OrgId && p.RoId == roId)
                .OrderBy(p => p.Id)
                .AsNoTracking().ToListAsync();

            var mstParts = (await db.ServiceParts.Where(mp => mp.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(mp => mp.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First(), StringComparer.OrdinalIgnoreCase);

            var parts = partRows.Select((p, idx) =>
            {
                mstParts.TryGetValue(p.PartCode, out var mp);
                return new
                {
                    index = idx + 1,
                    partID = mp?.PartID ?? p.PartCode,
                    partCode = p.PartCode,
                    engName = mp?.EngName ?? "",
                    vieName = FirstNonEmpty(p.PartName, mp?.PartName, p.PartCode),
                    unit = FirstNonEmpty(p.Unit, mp?.Unit, "Cái"),
                    stockQuantity = mp?.Quantity ?? 0m,
                    need = p.NeedQty,
                    price = p.UnitPrice,
                    factor = p.Factor,
                    vat = p.Vat,
                    amount = p.Amount,
                    note = p.Note ?? ""
                };
            }).ToList();

            var services = await db.RoServiceItems
                .Where(s => s.OrgId == t.OrgId && s.RoId == roId)
                .OrderBy(s => s.Id)
                .Select(s => new
                {
                    s.SerCode,
                    serName = s.SerName ?? "",
                    s.Factor,
                    s.Price,
                    s.Vat,
                    s.Amount,
                    engineer = s.Engineer ?? "",
                    cause = s.Cause ?? "",
                    result = s.Result ?? ""
                }).ToListAsync();

            return Results.Ok(new
            {
                roId = ro.Id,
                roNo = ro.RONo,
                plateNo = ro.LicensePlate,
                parts,
                services
            });
        });

        // =========================================================================
        // 4 & 5. MÀN 4 & 5 — FrmServices.cs & FrmServiceSearch.cs (Ser_Mst_Service)
        // =========================================================================

        // 4.1. Danh sách công việc dịch vụ có phân trang (1:1 Ser_Mst_Service_Get, BizCarSv.Service.cs:958)
        g.MapGet("/services", async (
            AppDbContext db,
            ITenantContext t,
            long? serId,
            string? dealerCode,
            string? serCode,
            string? serName,
            string? serTypeId,
            string? cusTypeId,
            string? isActive,
            int? page,
            int? pageSize) =>
        {
            var q = db.ServiceItemMsts.Where(s => s.OrgId == t.OrgId);

            if (serId.HasValue && serId.Value > 0)
                q = q.Where(s => s.Id == serId.Value);

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(s => s.DealerCode != null && s.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(serTypeId))
            {
                var stid = serTypeId.Trim();
                q = q.Where(s => s.SerTypeID == stid);
            }
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var act = isActive.Trim().ToUpperInvariant().Replace("TRUE", "1").Replace("FALSE", "0");
                q = q.Where(s => s.FlagActive == act);
            }

            var list = await q.OrderByDescending(s => s.Id).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(serCode))
            {
                var kw = serCode.Trim();
                list = list.Where(s => s.SerCode.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(serName))
            {
                var kw = serName.Trim();
                list = list.Where(s => (s.SerName ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var totalCount = list.Count;
            var ps = Math.Clamp(pageSize ?? 30, 1, 5000);
            var pg = Math.Max(page ?? 1, 1);
            var paged = list.Skip((pg - 1) * ps).Take(ps).ToList();

            var stMap = await db.SerServiceTypes.Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.Id.ToString(), x => x.TypeName);

            CustomerType? cusTypeObj = null;
            if (!string.IsNullOrWhiteSpace(cusTypeId) && long.TryParse(cusTypeId.Trim(), out var ctid))
                cusTypeObj = await db.CustomerTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == ctid);

            var factorMap = string.IsNullOrWhiteSpace(cusTypeId)
                ? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
                : (await db.CusServiceFactors.Where(f => f.OrgId == t.OrgId && f.CusTypeID == cusTypeId.Trim()).AsNoTracking().ToListAsync())
                    .Where(f => !string.IsNullOrWhiteSpace(f.SerID))
                    .GroupBy(f => f.SerID!, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(gp => gp.Key, gp => gp.First().Factor ?? 1m, StringComparer.OrdinalIgnoreCase);

            var items = paged.Select(s =>
            {
                var factor = factorMap.TryGetValue(s.Id.ToString(), out var cf) ? cf : (cusTypeObj?.CusFactor ?? s.Factor ?? 1m);
                var stName = !string.IsNullOrWhiteSpace(s.SerTypeID) && stMap.TryGetValue(s.SerTypeID, out var tn) ? tn : "";
                return new
                {
                    serID = s.Id,
                    s.SerCode,
                    serName = s.SerName ?? "",
                    dealerCode = s.DealerCode ?? "",
                    serTypeID = s.SerTypeID ?? "",
                    serTypeName = stName,
                    stdManHour = s.StdManHour ?? 0m,
                    s.Cost,
                    s.Price,
                    vat = s.Vat,
                    model = s.Model ?? "",
                    note = s.Note ?? "",
                    isActive = s.FlagActive,
                    flagWarranty = string.IsNullOrWhiteSpace(s.FlagWarranty) ? "0" : s.FlagWarranty,
                    factor
                };
            }).ToList();

            var pageCount = totalCount == 0 ? 1 : (int)Math.Ceiling(totalCount / (double)ps);
            return Results.Ok(new { totalCount, page = pg, pageSize = ps, pageCount, items });
        });

        // 4.2. Lấy lưới hệ số khách hàng cho 1 công việc dịch vụ (1:1 Ser_Mst_CusServiceFactor_Get, BizCarSv.Service.cs:6026)
        g.MapGet("/services/{id:long}/factors", async (AppDbContext db, ITenantContext t, long id, string? dealerCode) =>
        {
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(dl))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_CusServiceFactor_Get_WithoutDealerCode",
                    message = "Phải truyền mã đại lý khi lấy các hệ số khách hàng cho dịch vụ!"
                });
            }

            var svc = await db.ServiceItemMsts.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.Id == id);
            if (svc is null)
            {
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Mst_Service_Get", message = $"Không tìm thấy dịch vụ SerID = {id}." });
            }

            var cusTypes = await db.CustomerTypes
                .Where(ct => ct.OrgId == t.OrgId && ct.FlagActive == "1"
                    && (ct.DealerCode == null || ct.DealerCode == "" || ct.DealerCode.ToUpper() == dl))
                .OrderBy(ct => ct.Id)
                .AsNoTracking().ToListAsync();

            var factorRows = await db.CusServiceFactors
                .Where(f => f.OrgId == t.OrgId && f.SerID == id.ToString()
                    && (f.DealerCode == null || f.DealerCode == "" || f.DealerCode.ToUpper() == dl))
                .AsNoTracking().ToListAsync();

            var items = cusTypes.Select(ct =>
            {
                var match = factorRows.FirstOrDefault(f => f.CusTypeID == ct.Id.ToString());
                var fac = match?.Factor ?? ct.CusFactor;
                if (fac <= 0m) fac = 1m;
                return new
                {
                    serID = svc.Id,
                    cusTypeID = ct.Id.ToString(),
                    cusTypeCode = ct.CusTypeCode,
                    cusTypeName = ct.CusTypeName ?? ct.CusTypeCode,
                    factor = fac,
                    price = Math.Round(svc.Price * fac, 2, MidpointRounding.AwayFromZero)
                };
            }).ToList();

            return Results.Ok(new { serID = svc.Id, serCode = svc.SerCode, basePrice = svc.Price, items });
        });

        // 4.3. Tạo mới / Cập nhật công việc dịch vụ + hệ số khách hàng (1:1 Ser_Mst_Service_Create / _Update)
        g.MapPost("/services/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModServiceItemSaveDto dto) =>
        {
            var isUpdate = dto.Id.HasValue && dto.Id.Value > 0;
            var errSave = isUpdate ? "ErrCarSv.Ser_Mst_Service_Update" : "ErrCarSv.Ser_Mst_Service_Create";
            var who = GetActor(user);
            var now = DateTime.Now;

            ServiceItemMst? entity = null;
            if (isUpdate)
            {
                entity = await db.ServiceItemMsts.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.Id == dto.Id!.Value);
                if (entity is null)
                {
                    return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Mst_Service_Update", message = $"Không tìm thấy dịch vụ SerID = {dto.Id}." });
                }
                if (string.Equals(entity.FlagWarranty, "1", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_Mst_Service_Update",
                        message = "Công việc bảo hành của hãng (FlagWarranty = 1) không được phép sửa!"
                    });
                }
            }

            var serCode = dto.SerCode is not null ? dto.SerCode.Trim() : (entity?.SerCode ?? "");
            if (string.IsNullOrWhiteSpace(serCode))
            {
                return Results.BadRequest(new { errorCode = errSave, message = "Nhập Mã dịch vụ" });
            }
            if (SpecialCodeRegex.IsMatch(serCode))
            {
                return Results.BadRequest(new { errorCode = "MSG_WARNING_KEYSPE_PARTCODE", message = "Mã dịch vụ không được chứa ký tự đặc biệt!" });
            }
            var serName = dto.SerName is not null ? dto.SerName.Trim() : (entity?.SerName ?? "");
            if (string.IsNullOrWhiteSpace(serName))
            {
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Mst_Service_Import_SerNameNotEmty", message = "Nhập Tên dịch vụ" });
            }
            if (!isUpdate && !dto.StdManHour.HasValue)
            {
                return Results.BadRequest(new { errorCode = errSave, message = "Nhập giờ định mức" });
            }
            if (!isUpdate && !dto.Price.HasValue)
            {
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Mst_Service_Import_PriceNotEmty", message = "Nhập giá bán" });
            }
            if (!isUpdate && !dto.VAT.HasValue)
            {
                return Results.BadRequest(new { errorCode = errSave, message = "Nhập thuế VAT" });
            }

            var dealerCode = !string.IsNullOrWhiteSpace(dto.DealerCode)
                ? dto.DealerCode.Trim().ToUpperInvariant()
                : (entity?.DealerCode is { Length: > 0 } existingDc ? existingDc.ToUpperInvariant() : "HTC");

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (entity is not null)
                {
                    // CheckExistServiceCodeModify (BizCarSv.Service.cs:30)
                    var dupModify = await db.ServiceItemMsts.AnyAsync(s =>
                        s.OrgId == t.OrgId && s.Id != entity.Id && s.FlagActive == "1"
                        && s.SerCode.ToUpper() == serCode.ToUpper()
                        && (s.DealerCode ?? "").ToUpper() == dealerCode);
                    if (dupModify)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.Ser_ServiceCode_Exist",
                            message = $"Mã dịch vụ '{serCode}' đã tồn tại ở đại lý '{dealerCode}'!"
                        });
                    }

                    // Anti-wipe: chỉ cập nhật các trường khác null
                    entity.DealerCode = dealerCode;
                    if (dto.SerCode is not null) entity.SerCode = serCode;
                    if (dto.SerName is not null) entity.SerName = serName;
                    if (dto.SerTypeID is not null) entity.SerTypeID = string.IsNullOrWhiteSpace(dto.SerTypeID) ? null : dto.SerTypeID.Trim();
                    if (dto.StdManHour.HasValue) entity.StdManHour = dto.StdManHour.Value;
                    if (dto.Cost.HasValue) entity.Cost = dto.Cost.Value;
                    if (dto.Price.HasValue) entity.Price = dto.Price.Value;
                    if (dto.VAT.HasValue) entity.Vat = dto.VAT.Value;
                    if (dto.Model is not null) entity.Model = dto.Model.Trim();
                    if (dto.Note is not null) entity.Note = dto.Note.Trim();
                    if (!string.IsNullOrWhiteSpace(dto.IsActive)) entity.FlagActive = ServiceModuleConst.StandardizeFlag(dto.IsActive);
                    entity.LogLUDateTime = now;
                    entity.LogLUBy = who;
                }
                else
                {
                    // CheckExistSerCode (BizCarSv.Service.cs:92)
                    var dupCreate = await db.ServiceItemMsts.AnyAsync(s =>
                        s.OrgId == t.OrgId
                        && s.SerCode.ToUpper() == serCode.ToUpper()
                        && (s.DealerCode ?? "").ToUpper() == dealerCode);
                    if (dupCreate)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.Ser_ServiceCode_Exist",
                            message = $"Mã dịch vụ '{serCode}' đã tồn tại ở đại lý '{dealerCode}'!"
                        });
                    }

                    // Luật 1:1 BizCarSv.Service.cs:1438-1449: nếu SerCode trùng Ser_MST_ROWarrantyWork đang active thì ghi đè thông số bảo hành & FlagWarranty='1'
                    var warrWork = await db.ROWarrantyWorks.FirstOrDefaultAsync(w =>
                        w.OrgId == t.OrgId && w.FlagActive == "1" && w.ROWWorkCode.ToUpper() == serCode.ToUpper());

                    entity = new ServiceItemMst
                    {
                        OrgId = t.OrgId,
                        DealerCode = dealerCode,
                        SerCode = serCode,
                        SerName = warrWork is not null ? (warrWork.ROWWorkName ?? serName) : serName,
                        SerTypeID = warrWork is not null ? "1" : (string.IsNullOrWhiteSpace(dto.SerTypeID) ? null : dto.SerTypeID.Trim()),
                        StdManHour = warrWork?.RateHour ?? dto.StdManHour!.Value,
                        Cost = warrWork?.RatePrice ?? dto.Cost ?? 0m,
                        Price = warrWork?.Price ?? dto.Price!.Value,
                        Vat = warrWork?.VAT ?? dto.VAT!.Value,
                        Model = warrWork is not null ? (warrWork.Model ?? "") : (dto.Model ?? "").Trim(),
                        Note = warrWork is not null ? (warrWork.Remark ?? "") : (dto.Note ?? "").Trim(),
                        FlagActive = "1",
                        FlagWarranty = warrWork is not null ? "1" : "0",
                        CreatedDate = now,
                        CreatedBy = who,
                        LogLUDateTime = now,
                        LogLUBy = who,
                        CreatedAt = now
                    };
                    db.ServiceItemMsts.Add(entity);
                }

                await db.SaveChangesAsync();

                // Cập nhật hệ số theo loại khách hàng (Ser_Mst_CusServiceFactor_Update) nếu có gửi Factors
                if (dto.Factors is not null && dto.Factors.Count > 0)
                {
                    var oldFactors = await db.CusServiceFactors
                        .Where(f => f.OrgId == t.OrgId && f.SerID == entity.Id.ToString() && f.DealerCode == dealerCode)
                        .ToListAsync();
                    if (oldFactors.Count > 0) db.CusServiceFactors.RemoveRange(oldFactors);

                    foreach (var fac in dto.Factors)
                    {
                        db.CusServiceFactors.Add(new CusServiceFactor
                        {
                            OrgId = t.OrgId,
                            SerID = entity.Id.ToString(),
                            CusTypeID = fac.CusTypeID,
                            DealerCode = dealerCode,
                            Factor = fac.Factor
                        });
                    }
                    await db.SaveChangesAsync();
                }

                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                saved = true,
                message = "Cập nhật thông tin công việc dịch vụ thành công!",
                item = new
                {
                    serID = entity.Id,
                    entity.SerCode,
                    serName = entity.SerName ?? "",
                    entity.DealerCode,
                    entity.SerTypeID,
                    entity.StdManHour,
                    entity.Cost,
                    entity.Price,
                    vat = entity.Vat,
                    entity.Model,
                    entity.Note,
                    isActive = entity.FlagActive,
                    entity.FlagWarranty
                }
            });
        });

        // 4.4. Xoá công việc dịch vụ (1:1 Ser_Mst_Service_Delete, BizCarSv.Service.cs:1698-1762)
        g.MapDelete("/services/{id:long}", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, long id) =>
        {
            var entity = await db.ServiceItemMsts.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.Id == id);
            if (entity is null)
            {
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Mst_Service_Delete", message = $"Không tìm thấy dịch vụ SerID = {id}." });
            }
            if (string.Equals(entity.FlagWarranty, "1", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_Service_Delete",
                    message = "Không thể xóa công việc bảo hành của hãng!"
                });
            }

            var usedInRo = await db.RoServiceItems.AnyAsync(x => x.OrgId == t.OrgId && x.SerCode == entity.SerCode);
            var usedInPkg = await db.ServicePackageServices.AnyAsync(x => x.OrgId == t.OrgId && x.SerCode == entity.SerCode);
            if (usedInRo || usedInPkg)
            {
                // Khớp BizCarSv.Service.cs:1698-1762: dịch vụ đang có phát sinh => soft-delete FlagActive = "0"
                entity.FlagActive = "0";
                entity.LogLUDateTime = DateTime.Now;
                entity.LogLUBy = GetActor(user);
                await db.SaveChangesAsync();
                return Results.Ok(new
                {
                    deleted = true,
                    softDeleted = true,
                    flagActive = entity.FlagActive,
                    serID = id,
                    serCode = entity.SerCode,
                    message = $"Dịch vụ '{entity.SerCode}' đã có phát sinh nên được chuyển sang ngừng hoạt động (FlagActive = 0)."
                });
            }

            var oldFactors = await db.CusServiceFactors.Where(f => f.OrgId == t.OrgId && f.SerID == entity.Id.ToString()).ToListAsync();
            if (oldFactors.Count > 0) db.CusServiceFactors.RemoveRange(oldFactors);
            db.ServiceItemMsts.Remove(entity);
            await db.SaveChangesAsync();

            return Results.Ok(new { deleted = true, softDeleted = false, serID = id, serCode = entity.SerCode });
        });

        // 4.5. Xuất CSV danh sách công việc dịch vụ (1:1 FrmServices.btnExport_Click:781-786)
        g.MapGet("/services/export", async (AppDbContext db, ITenantContext t, string? dealerCode, string? serCode, string? serName) =>
        {
            var q = db.ServiceItemMsts.Where(s => s.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(s => s.DealerCode != null && s.DealerCode.ToUpper() == dl);
            }
            var list = await q.OrderByDescending(s => s.Id).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(serCode))
                list = list.Where(s => s.SerCode.Contains(serCode.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
            if (!string.IsNullOrWhiteSpace(serName))
                list = list.Where(s => (s.SerName ?? "").Contains(serName.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            var sb = new StringBuilder();
            sb.AppendLine("Giá_định_mức,Mã_đại_lý,Giá_bán,Mã_DV,Tên_DV,VAT");
            foreach (var s in list)
            {
                sb.AppendLine(string.Join(",",
                    s.Cost.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(s.DealerCode),
                    s.Price.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(s.SerCode),
                    CsvEsc(s.SerName),
                    s.Vat.ToString(CultureInfo.InvariantCulture)));
            }
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", "Service.csv");
        });

        // =========================================================================
        // 6 & 7. MÀN 6 & 7 — FrmServiceTypeSearch.cs & FrmServiceTypeModify.cs
        // =========================================================================

        // 6.1. Tra cứu loại hình dịch vụ (1:1 Ser_Mst_ServiceType_Get, BizCarSv.Master.cs:5045)
        g.MapGet("/service-types", async (AppDbContext db, ITenantContext t, long? typeId, string? dealerCode, string? typeName) =>
        {
            var q = db.SerServiceTypes.Where(st => st.OrgId == t.OrgId);
            if (typeId.HasValue && typeId.Value > 0) q = q.Where(st => st.Id == typeId.Value);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(st => st.DealerCode != null && st.DealerCode.ToUpper() == dl);
            }

            var list = await q.OrderBy(st => st.Id).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                var kw = typeName.Trim();
                list = list.Where(st => st.TypeName.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            return Results.Ok(new
            {
                total = list.Count,
                items = list.Select(st => new
                {
                    typeID = st.Id,
                    typeName = st.TypeName,
                    dealerCode = st.DealerCode ?? "",
                    flagActive = st.FlagActive,
                    createdDate = st.CreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? st.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
                    createdBy = st.CreatedBy ?? "",
                    logLUDateTime = st.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    logLUBy = st.LogLUBy ?? ""
                })
            });
        });

        // 6.2. Tạo mới loại hình dịch vụ (1:1 Ser_Mst_ServiceType_Create)
        g.MapPost("/service-types", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModServiceTypeSaveDto dto) =>
        {
            var typeName = (dto.TypeName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Mst_ServiceType_Create", message = "Tên loại công việc không được trống!" });
            }

            var dealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "HTC" : dto.DealerCode.Trim().ToUpperInvariant();
            var dup = await db.SerServiceTypes.AnyAsync(st =>
                st.OrgId == t.OrgId && st.TypeName.ToUpper() == typeName.ToUpper()
                && (st.DealerCode ?? "").ToUpper() == dealerCode);
            if (dup)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ServiceType_Create",
                    message = $"Loại công việc '{typeName}' đã tồn tại ở đại lý '{dealerCode}'!"
                });
            }

            var now = DateTime.Now;
            var who = GetActor(user);
            var st = new SerServiceType
            {
                OrgId = t.OrgId,
                DealerCode = dealerCode,
                TypeName = typeName,
                FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : ServiceModuleConst.StandardizeFlag(dto.FlagActive),
                CreatedAt = now,
                UpdatedAt = now,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            };
            db.SerServiceTypes.Add(st);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                created = true,
                typeID = st.Id,
                typeName = st.TypeName,
                dealerCode = st.DealerCode,
                flagActive = st.FlagActive
            });
        });

        // 7.1. Lấy chi tiết 1 loại hình dịch vụ (1:1 FrmServiceTypeModify.InitControl)
        g.MapGet("/service-types/{id:long}", async (AppDbContext db, ITenantContext t, long id) =>
        {
            var st = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (st is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound",
                    message = "Loại dịch vụ không tồn tại hoặc đã bị xóa!"
                });
            }
            return Results.Ok(new
            {
                typeID = st.Id,
                typeName = st.TypeName,
                dealerCode = st.DealerCode ?? "",
                flagActive = st.FlagActive,
                createdDate = st.CreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                createdBy = st.CreatedBy ?? "",
                logLUDateTime = st.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                logLUBy = st.LogLUBy ?? ""
            });
        });

        // 7.2. Cập nhật loại hình dịch vụ (1:1 Ser_Mst_ServiceType_Update, BizCarSv.Master.cs:5326)
        g.MapPut("/service-types/{id:long}", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, long id, ModServiceTypeSaveDto dto) =>
        {
            var st = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (st is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound",
                    message = "Loại dịch vụ không tồn tại hoặc đã bị xóa!"
                });
            }

            if (dto.TypeName is not null)
            {
                var typeName = dto.TypeName.Trim();
                if (string.IsNullOrWhiteSpace(typeName))
                {
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Mst_ServiceType_Update", message = "Tên loại công việc không được trống!" });
                }
                st.TypeName = typeName;
            }

            var now = DateTime.Now;
            var who = GetActor(user);
            if (!string.IsNullOrWhiteSpace(dto.DealerCode)) st.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) st.FlagActive = ServiceModuleConst.StandardizeFlag(dto.FlagActive);
            st.UpdatedAt = now;
            st.LogLUDateTime = now;
            st.LogLUBy = who;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                updated = true,
                message = "Cập nhật loại công việc thành công!",
                typeID = st.Id,
                typeName = st.TypeName,
                dealerCode = st.DealerCode ?? "",
                flagActive = st.FlagActive
            });
        });

        // 7.3. Xoá loại hình dịch vụ (1:1 Ser_Mst_ServiceType_Delete + CheckServiceTypeForDelete, BizCarSv.Master.cs:5471)
        g.MapDelete("/service-types/{id:long}", async (AppDbContext db, ITenantContext t, long id) =>
        {
            var st = await db.SerServiceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (st is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ServiceTypeID_NotFound",
                    message = "Loại dịch vụ không tồn tại hoặc đã bị xóa!"
                });
            }

            // CheckServiceTypeForDelete (BizCarSv.Master.cs:232)
            var inUse = await db.ServiceItemMsts.AnyAsync(s =>
                s.OrgId == t.OrgId
                && s.SerTypeID == id.ToString()
                && (string.IsNullOrWhiteSpace(st.DealerCode) || s.DealerCode == st.DealerCode));
            if (inUse)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Mst_ServiceType_Delete_UserAnother",
                    message = "Loại dịch vụ này đang được sử dụng trong danh mục công việc dịch vụ!"
                });
            }

            db.SerServiceTypes.Remove(st);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, typeID = id, message = "Xóa loại công việc thành công!" });
        });

        // =========================================================================
        // 8. MÀN 8 — FrmSer_Order_Part_SearchPart.cs (Ser_Mst_Part_Get02)
        // =========================================================================

        g.MapGet("/order-parts/search-parts", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? partGroupID,
            string? partCode,
            string? partName,
            bool? isTST) =>
        {
            var tstMode = isTST == true;
            var dl = (dealerCode ?? "").Trim().ToUpperInvariant();

            var q = db.ServiceParts.Where(p => p.OrgId == t.OrgId && p.FlagActive == "1");
            if (dl.Length > 0)
            {
                q = q.Where(p => p.DealerCode == null || p.DealerCode == "" || p.DealerCode.ToUpper() == dl);
            }
            if (tstMode)
            {
                q = q.Where(p => p.FlagInTST == "1");
            }
            if (!string.IsNullOrWhiteSpace(partGroupID) && partGroupID.Trim() != "0")
            {
                var pg = partGroupID.Trim();
                if (long.TryParse(pg, out var ptId))
                    q = q.Where(p => p.PartTypeID == ptId || p.PartGroupCode == pg);
                else
                    q = q.Where(p => p.PartGroupCode == pg);
            }

            var parts = await q.OrderBy(p => p.PartCode).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var kw = partCode.Trim();
                parts = parts.Where(p => p.PartCode.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(partName))
            {
                var kw = partName.Trim();
                parts = parts.Where(p =>
                    (p.PartName ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)
                    || (p.EngName ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var tstParts = (await db.TstParts.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First(), StringComparer.OrdinalIgnoreCase);

            var exchUnits = (await db.TstExchangeUnits.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(x => x.TSTPartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First(), StringComparer.OrdinalIgnoreCase);

            var stockBalances = await db.SerInvStockBalances
                .Where(sb => sb.OrgId == t.OrgId && (dl.Length == 0 || sb.DealerCode == null || sb.DealerCode == "" || sb.DealerCode.ToUpper() == dl))
                .AsNoTracking().ToListAsync();

            // Tra bảng giá hiệu lực thực từ Ser_Inv_PartPrice (1:1 BizCarSv.Service.cs:19152-19189 Ser_Mst_Part_Get02)
            var nowPriceDt = DateTime.Now;
            var activePrices = (await db.PartPrices
                .Where(pp => pp.OrgId == t.OrgId && pp.EffectiveDate <= nowPriceDt && (pp.IsActive == null || pp.IsActive == "1") && pp.Status == "1")
                .AsNoTracking().ToListAsync())
                .GroupBy(pp => pp.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.OrderByDescending(x => x.EffectiveDate).ThenByDescending(x => x.Id).First().Price, StringComparer.OrdinalIgnoreCase);

            var items = parts.Select((p, idx) =>
            {
                tstParts.TryGetValue(p.PartCode, out var tp);
                exchUnits.TryGetValue(p.PartCode, out var eu);
                var priceEffect = activePrices.TryGetValue(p.PartCode, out var pe) ? pe : p.Price;

                var sbRows = stockBalances.Where(sb =>
                    (!string.IsNullOrWhiteSpace(p.PartID) && sb.PartID == p.PartID)
                    || sb.PartID == p.Id.ToString()
                    || sb.PartID == p.PartCode).ToList();
                var inStock = sbRows.Count > 0 ? sbRows.Sum(sb => sb.InStockQuantity) : p.Quantity;
                var inShipment = sbRows.Sum(sb => sb.InShipmentQuantity);

                // Nguồn FrmSer_Order_Part_SearchPart.cs:301-304: isTST mà TSTUnit rỗng thì fallback sang Unit
                var unit = p.Unit ?? "Cái";
                var tstUnit = !string.IsNullOrWhiteSpace(eu?.TSTUnit)
                    ? eu!.TSTUnit!
                    : (!string.IsNullOrWhiteSpace(tp?.TSTUnit) ? tp!.TSTUnit! : unit);

                return new
                {
                    index = idx + 1,
                    partID = string.IsNullOrWhiteSpace(p.PartID) ? p.Id.ToString() : p.PartID!,
                    partCode = p.PartCode,
                    vieName = p.PartName ?? p.PartCode,
                    engName = p.EngName ?? "",
                    unit,
                    tstUnit = tstMode && string.IsNullOrWhiteSpace(tstUnit) ? unit : tstUnit,
                    vat = p.VAT ?? 10m,
                    minQuantity = p.MinQuantity,
                    cost = p.Cost,
                    price = p.Price,
                    priceEffect,
                    tstPrice = tp?.TSTPrice ?? p.TSTPrice ?? p.Price,
                    tstPriceBefore = tp?.TSTPriceBefore ?? p.TSTPriceBefore ?? 0m,
                    inStockQuantity = inStock,
                    inShipmentQuantity = inShipment,
                    couldUseQuantity = inStock - inShipment,
                    partTypeID = p.PartTypeID,
                    partGroupCode = p.PartGroupCode ?? "",
                    flagInTST = p.FlagInTST
                };
            }).ToList();

            return Results.Ok(new { total = items.Count, isTST = tstMode, items });
        });

        // =========================================================================
        // 9. MÀN 9 — FrmSer_SupplierPaymentMng.cs (Ser_SupplierPayment / Dtl)
        // =========================================================================

        // 9.1. Tra cứu danh sách phiếu thanh toán NCC (1:1 Ser_SupplierPayment_Get, BizCarSv.Inventory.StockOut.cs:15312)
        g.MapGet("/supplier-payments", async (
            AppDbContext db,
            ITenantContext t,
            string? supplierPaymentNo,
            string? createDTimeFrom,
            string? createDTimeTo,
            string? paymentDTimeFrom,
            string? paymentDTimeTo,
            string? supplierID,
            string? supplierPaymentStatus,
            string? partCode,
            string? dealerCode) =>
        {
            var q = db.SupplierPayments.Where(sp => sp.OrgId == t.OrgId);

            // Exact `=` cho DealerCode, SupplierID, SupplierPaymentStatus
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(sp => sp.DealerCode != null && sp.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(supplierID) && supplierID.Trim() != "0")
            {
                var sid = supplierID.Trim();
                q = q.Where(sp => sp.SupplierID == sid || sp.SupplierCode == sid);
            }
            if (!string.IsNullOrWhiteSpace(supplierPaymentStatus))
            {
                var st = supplierPaymentStatus.Trim().ToUpperInvariant();
                q = q.Where(sp => sp.Status.ToUpper() == st);
            }

            if (TryParseDate(createDTimeFrom, out var cFrom))
                q = q.Where(sp => sp.CreatedAt >= cFrom.Date);
            if (TryParseDate(createDTimeTo, out var cTo))
                q = q.Where(sp => sp.CreatedAt <= cTo.Date.AddDays(1).AddTicks(-1));

            if (TryParseDate(paymentDTimeFrom, out var pFrom))
                q = q.Where(sp => sp.PaymentDate != null && sp.PaymentDate >= pFrom.Date);
            if (TryParseDate(paymentDTimeTo, out var pTo))
                q = q.Where(sp => sp.PaymentDate != null && sp.PaymentDate <= pTo.Date.AddDays(1).AddTicks(-1));

            var headers = await q.OrderByDescending(sp => sp.CreatedAt).ThenBy(sp => sp.PaymentNo).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(supplierPaymentNo))
            {
                var kw = supplierPaymentNo.Trim();
                headers = headers.Where(sp => sp.PaymentNo.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var payNos = headers.Select(h => h.PaymentNo).ToList();
            var allLines = payNos.Count == 0
                ? new List<SupplierPaymentLine>()
                : await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && payNos.Contains(l.PaymentNo)).AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var kw = partCode.Trim();
                var matchedNos = allLines.Where(l => l.PartCode.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.PaymentNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
                headers = headers.Where(h => matchedNos.Contains(h.PaymentNo)).ToList();
            }

            var suppliers = (await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync());
            var linesByNo = allLines.GroupBy(l => l.PaymentNo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.ToList(), StringComparer.OrdinalIgnoreCase);

            var items = headers.Select((h, idx) =>
            {
                var sup = suppliers.FirstOrDefault(s =>
                    (!string.IsNullOrWhiteSpace(h.SupplierID) && (s.SupplierID == h.SupplierID || s.Id.ToString() == h.SupplierID))
                    || s.SupplierCode == h.SupplierCode);
                var lines = linesByNo.TryGetValue(h.PaymentNo, out var ls) ? ls : new List<SupplierPaymentLine>();
                var sumAmt = lines.Count > 0 ? lines.Sum(l => l.Amount) : h.Amount;

                return new
                {
                    index = idx + 1,
                    id = h.Id,
                    supplierPaymentNo = h.PaymentNo,
                    dealerCode = h.DealerCode ?? "",
                    orderPartNo = h.OrderPartNo ?? "",
                    tstRequestNo = h.TSTRequestNo ?? "",
                    supplierID = h.SupplierID ?? sup?.SupplierID ?? h.SupplierCode,
                    supplierCode = h.SupplierCode,
                    supplierName = sup?.SupplierName ?? h.SupplierCode,
                    paymentType = h.PaymentType ?? "PMT",
                    paymentTypeName = PaymentTypeNames.TryGetValue(h.PaymentType ?? "PMT", out var ptn) ? ptn : (h.PaymentType ?? "PMT"),
                    createDTime = h.CreatedAt,
                    createDate = h.CreatedAt.ToString("yyyy-MM-dd"),
                    paymentDTime = h.PaymentDate,
                    paymentDate = h.PaymentDate?.ToString("yyyy-MM-dd") ?? "",
                    supplierPaymentStatus = h.Status,
                    supplierPaymentStatusName = h.Status == "A" ? "Đã duyệt" : "Mới tạo",
                    description = h.Description ?? "",
                    address = h.Address ?? sup?.Address ?? "",
                    amount = sumAmt,
                    lineCount = lines.Count,
                    createBy = h.CreateBy ?? "",
                    apprBy = h.ApprBy ?? "",
                    logLUBy = h.LogLUBy ?? ""
                };
            }).ToList();

            return Results.Ok(new { total = items.Count, items });
        });

        // 9.2. Chi tiết 1 phiếu thanh toán NCC kèm danh sách dòng Ser_SupplierPaymentDtl
        g.MapGet("/supplier-payments/{paymentNo}", async (AppDbContext db, ITenantContext t, string paymentNo) =>
        {
            var no = paymentNo.Trim();
            var h = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (h is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_CheckDB_SupplierPaymentNotFound",
                    message = $"Không tìm thấy phiếu thanh toán NCC '{no}'."
                });
            }

            var lines = await db.SupplierPaymentLines
                .Where(l => l.OrgId == t.OrgId && l.PaymentNo == h.PaymentNo)
                .OrderBy(l => l.Id)
                .AsNoTracking().ToListAsync();

            var sup = await db.SerMstSuppliers.FirstOrDefaultAsync(s =>
                s.OrgId == t.OrgId && (s.SupplierID == h.SupplierID || s.SupplierCode == h.SupplierCode));

            return Results.Ok(new
            {
                header = new
                {
                    h.Id,
                    supplierPaymentNo = h.PaymentNo,
                    dealerCode = h.DealerCode ?? "",
                    supplierID = h.SupplierID ?? "",
                    supplierCode = h.SupplierCode,
                    supplierName = sup?.SupplierName ?? h.SupplierCode,
                    h.OrderPartNo,
                    h.TSTRequestNo,
                    paymentType = h.PaymentType ?? "PMT",
                    h.Address,
                    h.Description,
                    paymentDate = h.PaymentDate?.ToString("yyyy-MM-dd") ?? "",
                    createDate = h.CreatedAt.ToString("yyyy-MM-dd"),
                    supplierPaymentStatus = h.Status,
                    supplierPaymentStatusName = h.Status == "A" ? "Đã duyệt" : "Mới tạo",
                    amount = lines.Count > 0 ? lines.Sum(l => l.Amount) : h.Amount,
                    h.CreateBy,
                    h.ApprBy,
                    h.LogLUBy
                },
                details = lines.Select((l, idx) => new
                {
                    index = idx + 1,
                    l.Id,
                    partID = l.PartID ?? "",
                    partCode = l.PartCode,
                    partName = l.PartName ?? "",
                    unit = l.Unit ?? "",
                    stockInID = l.StockInID ?? "",
                    stockInNo = l.StockInNo ?? "",
                    qtyInventory = l.QtyInventory ?? 0m,
                    inStockQuantity = l.InStockQuantity ?? l.QtyInventory ?? 0m,
                    locationID = l.LocationID ?? "",
                    locationCode = l.LocationCode ?? "",
                    locationName = l.LocationName ?? "",
                    qtyPay = l.QtyPay,
                    price = l.Price,
                    vat = l.Vat,
                    amount = l.Amount,
                    l.SupplierPaymentDtlStatus
                })
            });
        });

        // 9.3. Tạo / Cập nhật / Xóa phiếu thanh toán NCC (1:1 Ser_SupplierPayment_Save)
        g.MapPost("/supplier-payments/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModSupplierPaymentSaveDto dto) =>
        {
            var who = GetActor(user);
            var now = DateTime.Now;
            var no = (dto.SupplierPaymentNo ?? "").Trim().ToUpperInvariant();
            var isDelete = string.Equals((dto.FlagIsDelete ?? "").Trim(), "1", StringComparison.Ordinal);

            var existing = string.IsNullOrWhiteSpace(no)
                ? null
                : await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);

            if (isDelete)
            {
                if (existing is null)
                {
                    return Results.NotFound(new
                    {
                        errorCode = "ErrCarSv.Ser_SupplierPayment_CheckDB_SupplierPaymentNotFound",
                        message = $"Không tìm thấy phiếu thanh toán '{no}'."
                    });
                }
                if (!string.Equals(existing.Status, "P", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_SupplierPayment_Save_InvalidSupplierPaymentStatus",
                        message = $"Phiếu thanh toán '{no}' đã duyệt ({existing.Status}), không thể xóa!"
                    });
                }
                var oldLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == existing.PaymentNo).ToListAsync();
                db.SupplierPaymentLines.RemoveRange(oldLines);
                db.SupplierPayments.Remove(existing);
                await db.SaveChangesAsync();
                return Results.Ok(new { deleted = true, supplierPaymentNo = existing.PaymentNo });
            }

            if (existing is not null && !string.Equals(existing.Status, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_Save_InvalidSupplierPaymentStatus",
                    message = $"Phiếu thanh toán '{no}' đang ở trạng thái '{existing.Status}', chỉ được sửa khi ở trạng thái 'P'!"
                });
            }

            if ((dto.Description ?? "").Trim().Length > 1000)
            {
                return Results.BadRequest(new { errorCode = "MSG_WARNING_REMARK", message = "Mô tả không được vượt quá 1000 ký tự!" });
            }

            var isUpdate = existing is not null;
            var lines = (dto.Lines ?? new List<ModSupplierPaymentLineSaveDto>()).Where(l => !string.IsNullOrWhiteSpace(l.PartCode)).ToList();
            if ((!isUpdate || dto.Lines is not null) && lines.Count == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_Ser_SupplierPaymentDtlTblNotFound",
                    message = "Phiếu thanh toán NCC phải có ít nhất 1 dòng phụ tùng!"
                });
            }

            foreach (var l in lines)
            {
                if (l.QtyPay <= 0m)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_InvaildQtyPay",
                        message = $"Số lượng thanh toán của phụ tùng '{l.PartCode}' phải lớn hơn 0!"
                    });
                }
            }

            var dealerCode = !string.IsNullOrWhiteSpace(dto.DealerCode)
                ? dto.DealerCode.Trim().ToUpperInvariant()
                : (existing?.DealerCode is { Length: > 0 } edc ? edc.ToUpperInvariant() : "HTC");
            var sup = await db.SerMstSuppliers.FirstOrDefaultAsync(s =>
                s.OrgId == t.OrgId && (s.SupplierID == dto.SupplierID || s.SupplierCode == dto.SupplierCode || s.Id.ToString() == dto.SupplierID));
            if (!isUpdate && sup is null && string.IsNullOrWhiteSpace(dto.SupplierCode) && string.IsNullOrWhiteSpace(dto.SupplierID))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_Save",
                    message = "Chưa chọn nhà cung cấp!"
                });
            }

            // Kiểm tra đối chiếu DB thật: NCC phiếu nhập + số lượng nhập còn được trả + tồn Ser_Inv_StockBalance
            if (!isUpdate || dto.Lines is not null)
            {
                var stockBalances = await db.SerInvStockBalances
                    .Where(sb => sb.OrgId == t.OrgId && (sb.DealerCode == null || sb.DealerCode == "" || sb.DealerCode.ToUpper() == dealerCode))
                    .AsNoTracking().ToListAsync();
                var partsMaster = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var stockInNos = lines.Where(x => !string.IsNullOrWhiteSpace(x.StockInNo))
                    .Select(x => x.StockInNo!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                var stockIns = stockInNos.Count == 0
                    ? new List<PartStockIn>()
                    : await db.PartStockIns.Where(si => si.OrgId == t.OrgId && stockInNos.Contains(si.StockInNo)).ToListAsync();
                var stockInIds = stockIns.Select(si => si.Id).ToList();
                var stockInLines = stockInIds.Count == 0
                    ? new List<PartStockInLine>()
                    : await db.PartStockInLines.Where(sl => sl.OrgId == t.OrgId && stockInIds.Contains(sl.StockInId)).ToListAsync();
                var otherPayLines = stockInNos.Count == 0
                    ? new List<SupplierPaymentLine>()
                    : await db.SupplierPaymentLines.Where(pl => pl.OrgId == t.OrgId && pl.StockInNo != null && stockInNos.Contains(pl.StockInNo) && pl.PaymentNo != no).AsNoTracking().ToListAsync();

                var supCode = sup?.SupplierCode ?? dto.SupplierCode ?? existing?.SupplierCode ?? "";
                var supId = sup?.SupplierID ?? dto.SupplierID ?? existing?.SupplierID ?? "";

                foreach (var grp in lines.GroupBy(x => new { StockInNo = (x.StockInNo ?? "").Trim().ToUpperInvariant(), PartCode = x.PartCode.Trim().ToUpperInvariant() }))
                {
                    if (grp.Key.StockInNo.Length > 0)
                    {
                        var si = stockIns.FirstOrDefault(s => string.Equals(s.StockInNo, grp.Key.StockInNo, StringComparison.OrdinalIgnoreCase));
                        if (si is not null)
                        {
                            if (!string.IsNullOrWhiteSpace(si.SupplierID)
                                && !string.Equals(si.SupplierID, supId, StringComparison.OrdinalIgnoreCase)
                                && !string.Equals(si.SupplierID, supCode, StringComparison.OrdinalIgnoreCase))
                            {
                                return Results.BadRequest(new
                                {
                                    errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_SupplierNotMatch",
                                    message = $"Phiếu nhập '{si.StockInNo}' thuộc NCC '{si.SupplierID}', không khớp NCC đang chọn!"
                                });
                            }

                            var siLine = stockInLines.FirstOrDefault(sl => sl.StockInId == si.Id && string.Equals(sl.PartCode, grp.Key.PartCode, StringComparison.OrdinalIgnoreCase));
                            if (siLine is not null)
                            {
                                var alreadyPaid = otherPayLines
                                    .Where(pl => string.Equals(pl.StockInNo, si.StockInNo, StringComparison.OrdinalIgnoreCase)
                                        && string.Equals(pl.PartCode, grp.Key.PartCode, StringComparison.OrdinalIgnoreCase))
                                    .Sum(pl => pl.QtyPay);
                                var sumRequest = grp.Sum(x => x.QtyPay);
                                if (alreadyPaid + sumRequest > siLine.Quantity)
                                {
                                    return Results.BadRequest(new
                                    {
                                        errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_QtyPayNotEnough",
                                        message = $"Tổng SL thanh toán ({alreadyPaid + sumRequest}) của '{grp.Key.PartCode}' trên phiếu '{si.StockInNo}' vượt quá SL nhập ({siLine.Quantity})!"
                                    });
                                }
                            }
                        }
                    }
                }

                foreach (var l in lines)
                {
                    var pCode = l.PartCode.Trim().ToUpperInvariant();
                    var mp = partsMaster.FirstOrDefault(p => string.Equals(p.PartCode, pCode, StringComparison.OrdinalIgnoreCase));
                    var partId = FirstNonEmpty(l.PartID, mp?.PartID, mp?.Id.ToString(), pCode);
                    var matchingBalances = stockBalances.Where(sb =>
                        (string.Equals(sb.PartID, partId, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(sb.PartID, pCode, StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(l.LocationID) || string.Equals(sb.LocationID, l.LocationID.Trim(), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(sb.LocationCode, l.LocationID.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
                    if (matchingBalances.Count > 0)
                    {
                        var realInStock = matchingBalances.Sum(sb => sb.InStockQuantity);
                        if (l.QtyPay > realInStock)
                        {
                            return Results.BadRequest(new
                            {
                                errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_QtyInventoryNotEnough",
                                message = $"Số lượng trả '{l.PartCode}' ({l.QtyPay}) vượt quá tồn thực tế trong kho ({realInStock})!"
                            });
                        }
                    }
                    else if (l.InStockQuantity.HasValue && l.QtyPay > l.InStockQuantity.Value)
                    {
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_QtyInventoryNotEnough",
                            message = $"Số lượng trả '{l.PartCode}' ({l.QtyPay}) không được vượt quá tồn vị trí ({l.InStockQuantity.Value})!"
                        });
                    }
                }
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                if (existing is null)
                {
                    if (string.IsNullOrWhiteSpace(no))
                    {
                        var prefix = $"SP-{dealerCode}-{now:yyyyMMdd}-";
                        var cnt = await db.SupplierPayments.CountAsync(x => x.OrgId == t.OrgId && x.PaymentNo.StartsWith(prefix));
                        no = $"{prefix}{cnt + 1:0000}";
                    }
                    existing = new SupplierPayment
                    {
                        OrgId = t.OrgId,
                        PaymentNo = no,
                        Status = "P",
                        CreatedAt = now,
                        CreateBy = who
                    };
                    db.SupplierPayments.Add(existing);
                }

                existing.DealerCode = dealerCode;
                if (!isUpdate || sup is not null || !string.IsNullOrWhiteSpace(dto.SupplierID))
                    existing.SupplierID = sup?.SupplierID ?? dto.SupplierID ?? sup?.Id.ToString() ?? existing.SupplierID ?? "";
                if (!isUpdate || sup is not null || !string.IsNullOrWhiteSpace(dto.SupplierCode))
                    existing.SupplierCode = sup?.SupplierCode ?? dto.SupplierCode ?? existing.SupplierCode ?? "";
                if (!isUpdate || dto.OrderPartNo is not null)
                    existing.OrderPartNo = dto.OrderPartNo;
                if (!isUpdate || dto.TSTRequestNo is not null)
                    existing.TSTRequestNo = dto.TSTRequestNo;
                if (!isUpdate || dto.PaymentType is not null)
                    existing.PaymentType = string.IsNullOrWhiteSpace(dto.PaymentType) ? "PMT" : dto.PaymentType.Trim().ToUpperInvariant();
                if (!isUpdate || dto.Address is not null)
                    existing.Address = dto.Address ?? sup?.Address;
                if (!isUpdate || dto.Description is not null)
                    existing.Description = ServiceModuleConst.StandardizeString(dto.Description);
                // Ở trạng thái Mới tạo (P): PaymentDate & PaymentBy để null; chỉ gán khi Duyệt (A)
                if (string.Equals(existing.Status, "P", StringComparison.OrdinalIgnoreCase))
                {
                    existing.PaymentDate = null;
                    existing.PaymentBy = null;
                }
                existing.LogLUDTime = now;
                existing.LogLUBy = who;

                if (!isUpdate || dto.Lines is not null)
                {
                    var prevLines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == existing.PaymentNo).ToListAsync();
                    if (prevLines.Count > 0) db.SupplierPaymentLines.RemoveRange(prevLines);

                    decimal total = 0m;
                    foreach (var l in lines)
                    {
                        var lineAmt = Math.Round(l.QtyPay * l.Price * (1m + l.Vat / 100m), 2, MidpointRounding.AwayFromZero);
                        total += lineAmt;
                        db.SupplierPaymentLines.Add(new SupplierPaymentLine
                        {
                            OrgId = t.OrgId,
                            PaymentNo = existing.PaymentNo,
                            PartID = l.PartID,
                            PartCode = l.PartCode.Trim().ToUpperInvariant(),
                            PartName = l.PartName,
                            Unit = l.Unit,
                            StockInID = l.StockInID,
                            StockInNo = l.StockInNo,
                            QtyInventory = l.QtyInventory,
                            InStockQuantity = l.InStockQuantity ?? l.QtyInventory,
                            LocationID = l.LocationID,
                            LocationCode = l.LocationCode,
                            LocationName = l.LocationName,
                            QtyPay = l.QtyPay,
                            Price = l.Price,
                            Vat = l.Vat,
                            Amount = lineAmt,
                            SupplierPaymentDtlStatus = "P",
                            LogLUDTime = now,
                            LogLUBy = who
                        });
                    }

                    existing.Amount = Math.Round(total, 2, MidpointRounding.AwayFromZero);
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }

            return Results.Ok(new
            {
                saved = true,
                message = $"Lưu phiếu thanh toán NCC '{existing.PaymentNo}' thành công!",
                supplierPaymentNo = existing.PaymentNo,
                amount = existing.Amount,
                status = existing.Status
            });
        });

        // 9.4. Duyệt phiếu thanh toán NCC (P -> A, 1:1 Ser_SupplierPayment_Appr: trừ tồn kho thật Ser_Inv_StockBalance + PartInstances)
        g.MapPost("/supplier-payments/{paymentNo}/approve", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string paymentNo) =>
        {
            var no = paymentNo.Trim();
            var h = await db.SupplierPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == no);
            if (h is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_CheckDB_SupplierPaymentNotFound",
                    message = $"Không tìm thấy phiếu thanh toán '{no}'."
                });
            }
            if (!string.Equals(h.Status, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_SupplierPayment_CheckDB_OrderPartStatusNotMatched",
                    message = $"Phiếu thanh toán '{no}' không ở trạng thái 'P' để duyệt!"
                });
            }

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var now = DateTime.Now;
                var who = GetActor(user);
                var lines = await db.SupplierPaymentLines.Where(l => l.OrgId == t.OrgId && l.PaymentNo == h.PaymentNo).ToListAsync();
                var dl = (h.DealerCode ?? "").Trim().ToUpperInvariant();

                var stockBalances = await db.SerInvStockBalances
                    .Where(sb => sb.OrgId == t.OrgId && (dl.Length == 0 || sb.DealerCode == null || sb.DealerCode == "" || sb.DealerCode.ToUpper() == dl))
                    .ToListAsync();
                var partsMaster = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                var partInstances = await db.PartInstances
                    .Where(pi => pi.OrgId == t.OrgId && pi.Status != "OUTSTOCK" && pi.Status != "2" && pi.Status != "4" && pi.Status != "5")
                    .OrderBy(pi => pi.DateIn ?? DateTime.MaxValue).ThenBy(pi => pi.Id)
                    .ToListAsync();

                foreach (var l in lines)
                {
                    var pCode = l.PartCode.Trim().ToUpperInvariant();
                    var mp = partsMaster.FirstOrDefault(p => string.Equals(p.PartCode, pCode, StringComparison.OrdinalIgnoreCase));
                    var partId = FirstNonEmpty(l.PartID, mp?.PartID, mp?.Id.ToString(), pCode);

                    var matchingBalances = stockBalances.Where(sb =>
                        (string.Equals(sb.PartID, partId, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(sb.PartID, pCode, StringComparison.OrdinalIgnoreCase))
                        && (string.IsNullOrWhiteSpace(l.LocationID) || string.Equals(sb.LocationID, l.LocationID.Trim(), StringComparison.OrdinalIgnoreCase)
                            || string.Equals(sb.LocationCode, l.LocationID.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();

                    if (matchingBalances.Count > 0)
                    {
                        var totalAvail = matchingBalances.Sum(sb => sb.InStockQuantity);
                        if (totalAvail < l.QtyPay)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new
                            {
                                errorCode = "ErrCarSv.Ser_SupplierPayment_Save_Input_QtyInventoryNotEnough",
                                message = $"Tồn kho hiện tại của '{l.PartCode}' ({totalAvail}) không đủ để duyệt xuất trả ({l.QtyPay})!"
                            });
                        }

                        var rem = l.QtyPay;
                        foreach (var sb in matchingBalances.Where(x => x.InStockQuantity > 0).OrderByDescending(x => x.InStockQuantity))
                        {
                            if (rem <= 0m) break;
                            var take = Math.Min(rem, sb.InStockQuantity);
                            sb.InStockQuantity -= take;
                            sb.LogLUDateTime = now;
                            sb.LogLUBy = who;
                            rem -= take;
                        }
                    }

                    // Cập nhật PartInstances sang OUTSTOCK khớp BizCarSv.Inventory.StockOut.cs:17006-17658
                    var matchingInst = partInstances.Where(pi =>
                        (string.Equals(pi.PartCode, pCode, StringComparison.OrdinalIgnoreCase)
                         || (!string.IsNullOrWhiteSpace(pi.PartID) && string.Equals(pi.PartID, partId, StringComparison.OrdinalIgnoreCase)))
                        && (string.IsNullOrWhiteSpace(l.StockInNo) || string.IsNullOrWhiteSpace(pi.StockInNo)
                            || string.Equals(pi.StockInNo, l.StockInNo.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
                    var remInst = l.QtyPay;
                    foreach (var pi in matchingInst)
                    {
                        if (remInst <= 0m) break;
                        pi.Status = "OUTSTOCK";
                        pi.StockOutNo = h.PaymentNo;
                        pi.DateOut = now;
                        remInst -= pi.Quantity > 0 ? pi.Quantity : remInst;
                    }

                    l.SupplierPaymentDtlStatus = "A";
                    l.LogLUDTime = now;
                    l.LogLUBy = who;
                }

                h.Status = "A";
                h.PaymentDate = now;
                h.PaymentBy = who;
                h.ApprovedAt = now;
                h.ApprBy = who;
                h.LogLUDTime = now;
                h.LogLUBy = who;

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    approved = true,
                    supplierPaymentNo = h.PaymentNo,
                    status = h.Status,
                    statusName = "Đã duyệt",
                    paymentDate = h.PaymentDate?.ToString("yyyy-MM-dd") ?? "",
                    paymentBy = h.PaymentBy
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // 9.5. Xuất CSV phiếu thanh toán NCC (1:1 FrmSer_SupplierPaymentMng.btnExport_Click:508-546 — đủ 6 bộ lọc)
        g.MapGet("/supplier-payments/export", async (
            AppDbContext db,
            ITenantContext t,
            string? supplierPaymentNo,
            string? createDTimeFrom,
            string? createDTimeTo,
            string? paymentDTimeFrom,
            string? paymentDTimeTo,
            string? supplierID,
            string? supplierPaymentStatus,
            string? partCode,
            string? dealerCode) =>
        {
            var q = db.SupplierPayments.Where(sp => sp.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(sp => sp.DealerCode != null && sp.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(supplierID) && supplierID.Trim() != "0")
            {
                var sid = supplierID.Trim();
                q = q.Where(sp => sp.SupplierID == sid || sp.SupplierCode == sid);
            }
            if (!string.IsNullOrWhiteSpace(supplierPaymentStatus))
                q = q.Where(sp => sp.Status.ToUpper() == supplierPaymentStatus.Trim().ToUpperInvariant());
            if (TryParseDate(createDTimeFrom, out var cFrom))
                q = q.Where(sp => sp.CreatedAt >= cFrom.Date);
            if (TryParseDate(createDTimeTo, out var cTo))
                q = q.Where(sp => sp.CreatedAt <= cTo.Date.AddDays(1).AddTicks(-1));
            if (TryParseDate(paymentDTimeFrom, out var pFrom))
                q = q.Where(sp => sp.PaymentDate != null && sp.PaymentDate >= pFrom.Date);
            if (TryParseDate(paymentDTimeTo, out var pTo))
                q = q.Where(sp => sp.PaymentDate != null && sp.PaymentDate <= pTo.Date.AddDays(1).AddTicks(-1));

            var list = await q.OrderByDescending(sp => sp.CreatedAt).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(supplierPaymentNo))
                list = list.Where(sp => sp.PaymentNo.Contains(supplierPaymentNo.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();

            if (!string.IsNullOrWhiteSpace(partCode))
            {
                var kw = partCode.Trim();
                var payNos = list.Select(h => h.PaymentNo).ToList();
                var matchedNos = (await db.SupplierPaymentLines
                        .Where(l => l.OrgId == t.OrgId && payNos.Contains(l.PaymentNo))
                        .AsNoTracking().ToListAsync())
                    .Where(l => l.PartCode.Contains(kw, StringComparison.OrdinalIgnoreCase))
                    .Select(l => l.PaymentNo)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                list = list.Where(h => matchedNos.Contains(h.PaymentNo)).ToList();
            }

            var supMap = (await db.SerMstSuppliers.Where(s => s.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(s => s.SupplierCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First().SupplierName ?? gp.Key, StringComparer.OrdinalIgnoreCase);

            var sb = new StringBuilder();
            sb.AppendLine("Số phiếu xuất trả hàng,Nhà cung cấp,Ngày tạo,Ngày xuất kho,Trạng thái,Mô tả,Người tạo,Người thao tác cuối");
            foreach (var h in list)
            {
                var sn = supMap.TryGetValue(h.SupplierCode, out var name) ? name : h.SupplierCode;
                sb.AppendLine(string.Join(",",
                    CsvEsc(h.PaymentNo),
                    CsvEsc(sn),
                    CsvEsc(h.CreatedAt.ToString("yyyy-MM-dd")),
                    CsvEsc(h.PaymentDate?.ToString("yyyy-MM-dd") ?? ""),
                    CsvEsc(h.Status == "A" ? "Đã duyệt" : "Mới tạo"),
                    CsvEsc(h.Description),
                    CsvEsc(h.CreateBy),
                    CsvEsc(h.LogLUBy)));
            }
            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"Ser_SupplierPayment_{DateTime.Now:yyyyMMdd}.csv");
        });

        // =========================================================================
        // 10. MÀN 10 — FrmSer_SupplierPayment_Part_Search.cs (Ser_Mst_Part_GetForSupplierPayment)
        // =========================================================================

        // 10.1. Tra cứu phụ tùng từ các phiếu nhập kho đã kết thúc (Status='3') để lập thanh toán NCC
        g.MapGet("/supplier-payments/search-parts", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? supplierID,
            string? partCode,
            string? stockInNo,
            string? stockInDateFrom,
            string? stockInDateTo) =>
        {
            // Nguồn BizCarSv.Inventory.StockOut.cs:14975: si.Status = '3' (Kết thúc)
            var q = db.PartStockIns.Where(si => si.OrgId == t.OrgId && si.Status == "3");

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(si => si.DealerCode == null || si.DealerCode == "" || si.DealerCode.ToUpper() == dl);
            }
            if (!string.IsNullOrWhiteSpace(supplierID) && supplierID.Trim() != "0")
            {
                var sid = supplierID.Trim();
                q = q.Where(si => si.SupplierID == sid);
            }
            if (TryParseDate(stockInDateFrom, out var dFrom))
                q = q.Where(si => si.StockInDate >= dFrom.Date);
            if (TryParseDate(stockInDateTo, out var dTo))
                q = q.Where(si => si.StockInDate <= dTo.Date.AddDays(1).AddTicks(-1));

            var stockIns = await q.OrderByDescending(si => si.StockInDate).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(stockInNo))
            {
                var kw = stockInNo.Trim();
                stockIns = stockIns.Where(si => si.StockInNo.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            var siIds = stockIns.Select(si => si.Id).ToList();
            var lines = siIds.Count == 0
                ? new List<PartStockInLine>()
                : await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && siIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();

            var mstParts = (await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(p => p.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(gp => gp.Key, gp => gp.First(), StringComparer.OrdinalIgnoreCase);

            var siById = stockIns.ToDictionary(si => si.Id);
            var items = new List<object>();
            var idx = 0;

            foreach (var l in lines)
            {
                if (!siById.TryGetValue(l.StockInId, out var si)) continue;
                if (!string.IsNullOrWhiteSpace(partCode) && !l.PartCode.Contains(partCode.Trim(), StringComparison.OrdinalIgnoreCase))
                    continue;

                mstParts.TryGetValue(l.PartCode, out var mp);
                idx++;
                items.Add(new
                {
                    index = idx,
                    dealerCode = si.DealerCode ?? "",
                    partID = l.PartID ?? mp?.PartID ?? mp?.Id.ToString() ?? l.PartCode,
                    partCode = l.PartCode,
                    vieName = FirstNonEmpty(l.PartName, mp?.PartName, l.PartCode),
                    unit = FirstNonEmpty(l.Unit, mp?.Unit, "Cái"),
                    quantity = l.Quantity,
                    price = l.Price,
                    vat = l.VAT,
                    stockInID = si.StockInID ?? si.Id.ToString(),
                    stockInNo = si.StockInNo,
                    stockInDate = si.StockInDate.ToString("yyyy-MM-dd"),
                    tstRequestNo = si.TSTRequestNo ?? "",
                    billNo = si.BillNo ?? ""
                });
            }

            return Results.Ok(new { total = items.Count, items });
        });

        // 10.2. Lấy thông tin tồn kho & vị trí cho các phụ tùng đã chọn đưa vào phiếu thanh toán (1:1 Ser_Mst_Part_GetForSupplierPaymentSave)
        g.MapPost("/supplier-payments/search-parts-for-save", async (AppDbContext db, ITenantContext t, ModSupplierPaymentPartSearchForSaveDto dto) =>
        {
            var keys = dto.Items ?? new List<ModSupplierPaymentPartKeyDto>();
            if (keys.Count == 0)
            {
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Mst_Part_GetForSupplierPaymentSave", message = "Chưa chọn vật tư!" });
            }

            var dl = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            var stockInNos = keys.Select(k => k.StockInNo).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var stockIns = await db.PartStockIns.Where(si => si.OrgId == t.OrgId && stockInNos.Contains(si.StockInNo)).AsNoTracking().ToListAsync();
            var siIds = stockIns.Select(si => si.Id).ToList();
            var siLines = await db.PartStockInLines.Where(l => l.OrgId == t.OrgId && siIds.Contains(l.StockInId)).AsNoTracking().ToListAsync();
            var balances = await db.SerInvStockBalances.Where(sb => sb.OrgId == t.OrgId && sb.InStockQuantity > 0).AsNoTracking().ToListAsync();
            var locations = await db.SerMstLocations.Where(loc => loc.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var parts = await db.ServiceParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var result = new List<object>();
            foreach (var k in keys)
            {
                var si = stockIns.FirstOrDefault(s => string.Equals(s.StockInNo, k.StockInNo, StringComparison.OrdinalIgnoreCase)
                    && (dl.Length == 0 || s.DealerCode == null || s.DealerCode == "" || s.DealerCode.ToUpper() == dl));
                if (si is null) continue;
                var sl = siLines.FirstOrDefault(l => l.StockInId == si.Id && string.Equals(l.PartCode, k.PartCode, StringComparison.OrdinalIgnoreCase));
                if (sl is null) continue;

                var mp = parts.FirstOrDefault(p => string.Equals(p.PartCode, sl.PartCode, StringComparison.OrdinalIgnoreCase));
                var partId = sl.PartID ?? mp?.PartID ?? mp?.Id.ToString() ?? sl.PartCode;

                var partBalances = balances.Where(b => b.PartID == partId || b.PartID == sl.PartCode).ToList();
                var qtyInv = partBalances.Count > 0 ? partBalances.Sum(b => b.InStockQuantity) : (mp?.Quantity ?? sl.Quantity);
                var locId = partBalances.OrderByDescending(b => b.InStockQuantity).FirstOrDefault()?.LocationID ?? sl.ActualLocationID ?? "";
                var loc = locations.FirstOrDefault(x => x.LocationID == locId || x.LocationCode == locId || x.Id.ToString() == locId);

                var priceAfterVat = Math.Round(sl.Price + sl.Price * (sl.VAT / 100m), 2, MidpointRounding.AwayFromZero);

                result.Add(new
                {
                    dealerCode = si.DealerCode ?? dl,
                    partID = partId,
                    partCode = sl.PartCode,
                    vieName = FirstNonEmpty(sl.PartName, mp?.PartName, sl.PartCode),
                    unit = FirstNonEmpty(sl.Unit, mp?.Unit, "Cái"),
                    stockInID = si.StockInID ?? si.Id.ToString(),
                    stockInNo = si.StockInNo,
                    price = sl.Price,
                    vat = sl.VAT,
                    priceAfterVAT = priceAfterVat,
                    qtyInventory = qtyInv,
                    inStockQuantity = qtyInv,
                    locationID = loc?.LocationID ?? locId,
                    locationCode = loc?.LocationCode ?? "",
                    locationName = loc?.LocationName ?? ""
                });
            }

            return Results.Ok(new { total = result.Count, items = result });
        });
    }

    // =========================================================================
    // HELPERS NỘI BỘ WAVE 3
    // =========================================================================

    private static string GetActor(ClaimsPrincipal user)
        => user.Identity?.Name ?? user.FindFirst("sub")?.Value ?? "admin";

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out dt);
    }

    private static string FirstNonEmpty(params string?[] vals)
    {
        foreach (var v in vals)
        {
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        }
        return "";
    }

    private static string CsvEsc(string? val)
    {
        var s = val ?? "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    private static string GetRoStatusName(string? status) => (status ?? "").Trim().ToUpperInvariant() switch
    {
        "CRE" or "PRT" or "HRO" => "Chờ sửa",
        "INGA" => "Đang sửa",
        "RPRD" => "Sửa xong",
        "CEND" => "Kiểm tra cuối cùng",
        "PAID" => "Thanh toán xong",
        "FNS" => "Đã giao xe",
        "REJ" => "Lệnh hủy",
        "W4P" or "HPA" or "NORE" => "Hủy, Hẹn lại",
        _ => "Không xác định"
    };
}

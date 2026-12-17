using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Wave 2 của Module Service (tách độc lập, KHÔNG chạm Program.cs):
/// 1. FrmSer_OrderComplain_Detail.cs     → /ser_order_complain_detail.html     + /api/mod-service/order-complains*
/// 2. FrmWarrantyReportHTCSearch.cs      → /warranty_report_htc_search.html    + /api/mod-service/warranty-reports-htc*
/// 3. FrmWarrantyReportHTCView_CKD.cs    → /warranty_report_htc_view_ckd.html  + /api/mod-service/warranty-reports-htc/ckd*
/// 4. FrmWarrantyReportHTCView_HTMV.cs   → /warranty_report_htc_view_htmv.html + /api/mod-service/warranty-reports-htc/htmv*
///
/// Trace 4 tầng canonical:
/// - TERP.BizCarSv/BizCarSv.SuggestPrice.cs: Ser_OrderComplain_GetX / Ser_OrderComplain_SaveX / Ser_OrderComplain_SentTST
/// - TERP.BizCarSv/BizCarSv.WarrantyReport.cs: Ser_ROWarrantyReportHTC_Get_New20191107 / OnlyOneROWID
///   / Ser_ROWarrantyReport_HTCApproved_ForAuto / _ForDealerAuto
///   / Ser_ROWarrantyReportHTC_RLU_Get (CKD: FrameNo LIKE 'RLU%')
///   / Ser_ROWarrantyReportHTMV_Get_New20191108 (HTMV: FrameNo LIKE 'RLU%' AND NOT LIKE 'RLUU%' AND CreatedDate >= '2016-01-01')
/// </summary>
public static class ServiceModuleWave2Endpoints
{
    public static void MapModuleServiceWave2(this WebApplication app)
    {
        var g = app.MapGroup("/api/mod-service").RequireAuthorization();

        // =========================================================================
        // 1. DANH MỤC TRA CỨU WAVE 2 (Mst_OrderComplainType / ImageType / ROWarrantyType)
        // =========================================================================
        g.MapGet("/wave2-lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.Status == "1" || d.FlagActive == "1"))
                .OrderBy(d => d.DealerCode)
                .Select(d => new { dealerCode = d.DealerCode, dealerName = d.DealerName, warrantyStaffInCharge = d.WarrantyStaffInCharge ?? "" })
                .ToListAsync();
            var warrantyStaffInCharges = dealers
                .Select(d => d.warrantyStaffInCharge)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(s => s)
                .Select(s => new { code = s, name = s })
                .ToList();

            var complainTypes = await db.MstOrderComplainTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.OrderComplainType)
                .Select(x => new
                {
                    orderComplainType = x.OrderComplainType,
                    orderComplainTypeName = x.OrderComplainTypeName ?? x.OrderComplainType
                })
                .ToListAsync();

            var imageTypes = await db.MstOrderComplainImageTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.OrderComplainImageType)
                .Select(x => new
                {
                    orderComplainImageType = x.OrderComplainImageType,
                    orderComplainImageName = x.OrderComplainImageName ?? x.OrderComplainImageType
                })
                .ToListAsync();

            var rowTypesAll = await db.ROWarrantyTypes
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.ROWTypeCode).ThenBy(x => x.ROWTypeDtlCode)
                .Select(x => new
                {
                    rowtId = string.IsNullOrWhiteSpace(x.ROWTID) ? x.Id.ToString() : x.ROWTID!,
                    rowTypeCode = x.ROWTypeCode,
                    rowTypeName = x.ROWTypeName ?? x.ROWTypeCode,
                    rowTypeDtlCode = x.ROWTypeDtlCode,
                    rowTypeDtlName = x.ROWTypeDtlName ?? x.ROWTypeDtlCode
                })
                .ToListAsync();

            var warrantyTypes = rowTypesAll
                .GroupBy(x => x.rowTypeCode, StringComparer.OrdinalIgnoreCase)
                .Select(grp => new { rowTypeCode = grp.First().rowTypeCode, rowTypeName = grp.First().rowTypeName })
                .OrderBy(x => x.rowTypeCode)
                .ToList();

            var deliveryLocations = await db.DeliveryLocations
                .Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .OrderBy(x => x.DeliveryLocationCode)
                .Select(x => new
                {
                    deliveryLocationCode = x.DeliveryLocationCode,
                    deliveryLocationName = x.DeliveryLocationName,
                    dealerCode = x.DealerCode
                })
                .ToListAsync();

            return Results.Ok(new
            {
                dealers,
                orderComplainTypes = complainTypes,
                orderComplainImageTypes = imageTypes,
                deliveryLocations,
                dmsOrderComplainStatuses = ServiceModuleConst.DMSOrderComplainStatusNames.Select(kv => new { code = kv.Key, name = kv.Value }),
                tstOrderComplainStatuses = new[]
                {
                    new { code = "1", name = "Chờ duyệt" },
                    new { code = "15", name = "Đang xử lý" },
                    new { code = "21", name = "Không chấp thuận khiếu nại" },
                    new { code = "31", name = "Chấp thuận khiếu nại" },
                },
                warrantyTypes,
                warrantyTypeDtls = rowTypesAll,
                warrantyStaffInCharges,
                hmcApiStatuses = new[]
                {
                    new { code = "P", name = "Chưa gửi" },
                    new { code = "A", name = "Đã gửi thành công" },
                    new { code = "R", name = "Gửi Không thành công" },
                },
                warrantyStatuses = new[]
                {
                    new { code = "SENT", name = "Chờ xem xét" },
                    new { code = "CONF", name = "Chờ duyệt" },
                    new { code = "ACCE", name = "Đã chấp thuận" },
                    new { code = "REVERT", name = "HTC Hoàn trả" },
                    new { code = "REJ", name = "Không chấp thuận" },
                    new { code = "PEND", name = "Chưa gửi" },
                }
            });
        });

        // =========================================================================
        // 2. MÀN 1 — FrmSer_OrderComplain_Detail.cs (Ser_OrderComplain / AttachFile)
        // =========================================================================

        // 2.1. Danh sách / Tra cứu khiếu nại đơn hàng NCC (1:1 strWhereClause_Ser_OrderComplain)
        g.MapGet("/order-complains", async (
            AppDbContext db,
            ITenantContext t,
            string? orderComplainNo,
            string? dealerCode,
            string? orderComplainType,
            string? dmsOrderComplainStatus,
            string? tstOrderComplainStatus,
            string? partCode,
            string? vinCode,
            string? createDTimeFrom,
            string? createDTimeTo) =>
        {
            var items = await QueryOrderComplainsAsync(
                db, t.OrgId,
                orderComplainNo, dealerCode, orderComplainType,
                dmsOrderComplainStatus, tstOrderComplainStatus,
                partCode, vinCode, createDTimeFrom, createDTimeTo);

            return Results.Ok(new { total = items.Count, items });
        });

        // 2.2. Xem chi tiết 1 phiếu khiếu nại + danh sách ảnh đính kèm (Ser_OrderComplain_Get_ViewDetail)
        g.MapGet("/order-complains/{orderComplainNo}", async (AppDbContext db, ITenantContext t, string orderComplainNo) =>
        {
            var no = orderComplainNo.Trim();
            var oc = await db.OrderComplains
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);

            if (oc is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_OrderComplain_NotFound",
                    message = $"Không tìm thấy khiếu nại đơn hàng '{no}'."
                });
            }

            var dealer = string.IsNullOrWhiteSpace(oc.DealerCode)
                ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == oc.DealerCode);

            var typeRow = string.IsNullOrWhiteSpace(oc.ComplainType)
                ? null
                : await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == oc.ComplainType);

            var imgTypes = await db.MstOrderComplainImageTypes
                .Where(x => x.OrgId == t.OrgId)
                .ToDictionaryAsync(x => x.OrderComplainImageType, x => x.OrderComplainImageName ?? x.OrderComplainImageType, StringComparer.OrdinalIgnoreCase);

            var attachRows = await db.OrderComplainAttachments
                .Where(x => x.OrgId == t.OrgId && x.OrderComplainNo == oc.OrderComplainNo)
                .OrderBy(x => x.Id)
                .AsNoTracking().ToListAsync();

            var warning = ComputeComplainDeliveryWarning(oc.ComplainType, oc.CreateDTime, oc.DeliveryDateTime);

            return Results.Ok(new
            {
                header = ProjectOrderComplain(oc, dealer?.DealerName, typeRow?.OrderComplainTypeName),
                attachments = attachRows.Select((a, idx) => new
                {
                    index = idx + 1,
                    id = a.Id,
                    orderComplainNo = a.OrderComplainNo,
                    orderComplainImageType = a.OrderComplainImageType ?? "",
                    orderComplainImageName = !string.IsNullOrWhiteSpace(a.OrderComplainImageType) && imgTypes.TryGetValue(a.OrderComplainImageType, out var nm)
                        ? nm
                        : (a.OrderComplainImageType ?? ""),
                    imageName = a.ImageName,
                    imagePath = a.ImagePath ?? "",
                    fileNote = a.FileNote ?? "",
                    logLUDTime = a.LogLUDTime,
                    logLUBy = a.LogLUBy
                }),
                canEdit = string.Equals(oc.DMSStatus, "P", StringComparison.OrdinalIgnoreCase),
                warning
            });
        });

        // 2.3. Lưu / Cập nhật / Xóa khiếu nại đơn hàng NCC (1:1 checkForm + Ser_OrderComplain_SaveX)
        g.MapPost("/order-complains/save", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModOrderComplainSaveDto dto) =>
        {
            var who = GetActor(user);
            var now = DateTime.Now;
            var isDelete = string.Equals((dto.FlagIsDelete ?? "0").Trim(), "1", StringComparison.OrdinalIgnoreCase);

            var no = (dto.OrderComplainNo ?? "").Trim().ToUpperInvariant();
            OrderComplain? existing = string.IsNullOrEmpty(no)
                ? null
                : await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);

            // Nguồn BizCarSv.SuggestPrice.cs:3856-3865: chưa tồn tại mà FlagIsDelete = "1" → thoát thành công
            if (existing is null && isDelete)
            {
                return Results.Ok(new { deleted = true, orderComplainNo = no, message = "Xóa khiếu nại đơn hàng thành công" });
            }

            // Guard nguồn BizCarSv.SuggestPrice.cs:3869-3879: đã gửi (DMSStatus != 'P') → không cho sửa/xóa
            if (existing is not null && !string.Equals(existing.DMSStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDMSOrderComplainStatus",
                    message = $"Khiếu nại '{existing.OrderComplainNo}' đang ở trạng thái '{existing.DMSStatus}' ({ServiceModuleConst.GetDMSOrderComplainStatusName(existing.DMSStatus)}), chỉ được sửa/xóa khi ở trạng thái Mới tạo (P)!"
                });
            }

            if (isDelete && existing is not null)
            {
                var oldFiles = await db.OrderComplainAttachments
                    .Where(x => x.OrgId == t.OrgId && x.OrderComplainNo == existing.OrderComplainNo)
                    .ToListAsync();
                db.OrderComplainAttachments.RemoveRange(oldFiles);
                db.OrderComplains.Remove(existing);
                await db.SaveChangesAsync();

                return Results.Ok(new
                {
                    deleted = true,
                    orderComplainNo = existing.OrderComplainNo,
                    message = "Xóa khiếu nại đơn hàng thành công"
                });
            }

            // Guard 1: Phân loại khiếu nại (FrmSer_OrderComplain_Detail.cs:376-381)
            var complainType = (dto.OrderComplainType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(complainType))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidOrderComplainType",
                    message = "Chưa chọn phân loại khiếu nại"
                });
            }

            // Guard 2: Đại lý tồn tại & đang hoạt động (BizCarSv.SuggestPrice.cs:3895-3901 Mst_Dealer_CheckDB)
            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(dealerCode))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Mst_Dealer_NotFound",
                    message = "Mã đại lý không được trống!"
                });
            }
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode && (d.Status == "1" || d.FlagActive == "1"));
            if (dealer is null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Mst_Dealer_NotFound",
                    message = $"Mã đại lý '{dealerCode}' không tồn tại hoặc không hoạt động!"
                });
            }

            // Guard 3: Mã vật tư & tên vật tư (FrmSer_OrderComplain_Detail.cs:397-408)
            var partCode = (dto.PartCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(partCode))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidPartCode",
                    message = "Mã vật tư không được trống"
                });
            }
            var vieName = (dto.VieName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(vieName))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidVieName",
                    message = "Tên vật tư không được trống"
                });
            }

            // Guard 4: Số lượng >= 1 (V20.2023.Release.V2 BizCarSv.SuggestPrice.cs:2846)
            if (dto.Quantity is null || dto.Quantity < 1m)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidQuantity",
                    message = "Số lượng vật tư phải lớn hơn hoặc bằng 1!"
                });
            }

            // Guard 5: VIN không được trống (FrmSer_OrderComplain_Detail.cs:432-437 & BizCarSv.SuggestPrice.cs:3918-3929)
            var vinCode = (dto.VINCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vinCode))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidVINCode",
                    message = "Số VIN không được để trống!"
                });
            }

            // Guard 6: Số yêu cầu giao hàng & Đơn hàng đặt hàng (FrmSer_OrderComplain_Detail.cs:439-450)
            var requestOrderNo = (dto.RequestOrderNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(requestOrderNo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidRequestOrderNo",
                    message = "Số yêu cầu giao hàng không được trống"
                });
            }
            var orderNo = (dto.OrderNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(orderNo))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidOrderNo",
                    message = "Đơn hàng đặt hàng không được trống"
                });
            }

            // Guard 7: Mô tả tình trạng hỏng & nguyên nhân ban đầu bắt buộc và <= 256 ký tự (FrmSer_OrderComplain_Detail.cs:451-465)
            var description = (dto.Description ?? "").Trim();
            if (string.IsNullOrWhiteSpace(description))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDescription",
                    message = "Tình trạng hỏng và NN ban đầu không được trống"
                });
            }
            if (description.Length > 256)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDescription",
                    message = "Tình trạng hỏng và NN ban đầu không được > 256 ký tự"
                });
            }

            // Guard 8: Ngày giao nhận, Người giao nhận, Đơn vị vận tải bắt buộc (FrmSer_OrderComplain_Detail.cs:467-493)
            if (dto.DeliveryDateTime is null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDeliveryDateTime",
                    message = "Ngày giao nhận không được trống"
                });
            }
            var deliveryBy = (dto.DeliveryBy ?? "").Trim();
            if (string.IsNullOrWhiteSpace(deliveryBy))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDeliveryBy",
                    message = "Người giao nhận không được trống"
                });
            }
            var transportUnit = (dto.TransportUnit ?? "").Trim();
            if (string.IsNullOrWhiteSpace(transportUnit))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidTransportUnit",
                    message = "Đơn vị vận tải không được trống"
                });
            }

            // Guard 9 (BizCarSv.SuggestPrice.cs:4431-4505): nếu mã vật tư có trong Ser_MST_Part của đại lý thì kiểm FlagInTST = '1'
            var partRow = await db.ServiceParts.FirstOrDefaultAsync(p =>
                p.OrgId == t.OrgId && p.PartCode == partCode
                && (p.DealerCode == null || p.DealerCode == "" || p.DealerCode == dealerCode));
            if (partRow is not null && !string.Equals(partRow.FlagInTST, "1", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidPartCode",
                    message = $"Mã vật tư '{partCode}' không thuộc kho TST!"
                });
            }

            // Guard 10 (V20.2023.Release.V2 BizCarSv.SuggestPrice.cs:3418): đối chiếu theo OrderPartNo hoặc OrderSuppierNo
            var orderRow = await db.OrderParts.FirstOrDefaultAsync(o =>
                o.OrgId == t.OrgId && (o.OrderPartNo == orderNo || o.OrderSuppierNo == orderNo)
                && (o.DealerCode == null || o.DealerCode == "" || o.DealerCode == dealerCode));
            if (orderRow is not null)
            {
                var orderType = (orderRow.OrderPartType ?? "").Trim().ToUpperInvariant();
                var hasLine = await db.OrderPartLines.AnyAsync(l =>
                    l.OrgId == t.OrgId && l.OrderPartId == orderRow.Id && l.PartCode == partCode);
                if (orderType != "TST" || !hasLine)
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "Ser_OrderComplain_Save_InvalidPartCode",
                        message = $"Mã vật tư '{partCode}' phải thuộc đơn hàng TST '{orderNo}'!"
                    });
                }
            }

            // Guard 11 (BizCarSv.SuggestPrice.cs:4508-4552): mỗi loại ảnh tối đa 5 ảnh
            var attachList = (dto.Attachments ?? new List<ModOrderComplainAttachDto>())
                .Where(a => !string.IsNullOrWhiteSpace(a.ImageName) || !string.IsNullOrWhiteSpace(a.ImagePath))
                .ToList();

            var overLimitGroup = attachList
                .GroupBy(a => (a.OrderComplainImageType ?? "OTHER").Trim().ToUpperInvariant())
                .FirstOrDefault(grp => grp.Count() > 5);
            if (overLimitGroup is not null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_QuantityImageNotMatch",
                    message = $"Mỗi loại ảnh tối đa 5 ảnh! Loại ảnh '{overLimitGroup.Key}' đang có {overLimitGroup.Count()} ảnh."
                });
            }

            var isUpdate = existing is not null;
            // Tạo mới hoặc cập nhật header (giữ CreateDTime/CreateBy cũ nếu sửa)
            if (existing is null)
            {
                if (string.IsNullOrWhiteSpace(no))
                {
                    var prefix = $"OC-{dealerCode}-{now:yyyyMMdd}-";
                    var cnt = await db.OrderComplains.CountAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo.StartsWith(prefix));
                    no = $"{prefix}{cnt + 1:0000}";
                }

                existing = new OrderComplain
                {
                    OrgId = t.OrgId,
                    OrderComplainNo = no,
                    DMSStatus = "P",
                    TSTStatus = "1", // TConst.TSTOrderComplainStatus.Processing — nguồn set ngay khi tạo
                    CreateDTime = dto.CreateDTime ?? now,
                    CreateBy = who
                };
                db.OrderComplains.Add(existing);
            }

            existing.DealerCode = dealerCode;
            existing.ComplainType = complainType;
            existing.PartCode = partCode;
            existing.VieName = vieName;
            existing.Quantity = dto.Quantity;
            existing.VINCode = vinCode;
            existing.Content = description;
            existing.RequestOrderNo = requestOrderNo;
            existing.OrderPartNo = orderNo;
            existing.DeliveryDateTime = dto.DeliveryDateTime;
            existing.DeliveryBy = deliveryBy;
            existing.TransportUnit = transportUnit;
            // Anti-wipe partial update: chỉ ghi các trường tuỳ chọn khi client truyền khác null
            if (!isUpdate || dto.DeliveryLocation is not null)
                existing.DeliveryLocation = ServiceModuleConst.StandardizeString(dto.DeliveryLocation);
            if (!isUpdate || dto.ReceiveBy is not null)
                existing.ReceiveBy = ServiceModuleConst.StandardizeString(dto.ReceiveBy);
            if (!isUpdate || dto.AssembleDateTime is not null)
                existing.AssembleDateTime = dto.AssembleDateTime;
            if (!isUpdate || dto.AssembleBy is not null)
                existing.AssembleBy = ServiceModuleConst.StandardizeString(dto.AssembleBy);
            existing.LogLUDTime = now;
            existing.LogLUBy = who;

            int finalAttachmentCount;
            if (dto.Attachments is not null)
            {
                // Thay thế danh sách ảnh đính kèm Ser_OrderComplainAttachFile chỉ khi payload có gửi Attachments
                var oldAttachments = await db.OrderComplainAttachments
                    .Where(x => x.OrgId == t.OrgId && x.OrderComplainNo == existing.OrderComplainNo)
                    .ToListAsync();
                if (oldAttachments.Count > 0)
                {
                    db.OrderComplainAttachments.RemoveRange(oldAttachments);
                }

                foreach (var a in attachList)
                {
                    db.OrderComplainAttachments.Add(new OrderComplainAttachment
                    {
                        OrgId = t.OrgId,
                        OrderComplainNo = existing.OrderComplainNo,
                        OrderComplainImageType = string.IsNullOrWhiteSpace(a.OrderComplainImageType) ? "OTHER" : a.OrderComplainImageType.Trim().ToUpperInvariant(),
                        ImageName = (a.ImageName ?? "").Trim(),
                        ImagePath = (a.ImagePath ?? "").Trim(),
                        FileNote = a.FileNote,
                        LogLUDTime = now,
                        LogLUBy = who
                    });
                }
                finalAttachmentCount = attachList.Count;
            }
            else
            {
                finalAttachmentCount = await db.OrderComplainAttachments
                    .CountAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == existing.OrderComplainNo);
            }

            await db.SaveChangesAsync();

            var warning = ComputeComplainDeliveryWarning(existing.ComplainType, existing.CreateDTime, existing.DeliveryDateTime);
            var typeRow = await db.MstOrderComplainTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainType == existing.ComplainType);

            return Results.Ok(new
            {
                saved = true,
                message = "Cập nhật khiếu nại đơn hàng thành công",
                warning,
                header = ProjectOrderComplain(existing, dealer.DealerName, typeRow?.OrderComplainTypeName),
                attachmentCount = finalAttachmentCount
            });
        });

        // 2.4. Gửi khiếu nại lên NCC/TST (1:1 btnSer_OrderComplain_Send_Click + Ser_OrderComplain_SentTST)
        g.MapPost("/order-complains/{orderComplainNo}/send-tst", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string orderComplainNo) =>
        {
            var no = orderComplainNo.Trim();
            if (string.IsNullOrWhiteSpace(no))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_SentTST_InvalidOrderComplainNo",
                    message = "Số khiếu nại không được trống"
                });
            }

            var oc = await db.OrderComplains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no);
            if (oc is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_OrderComplain_NotFound",
                    message = $"Không tìm thấy khiếu nại đơn hàng '{no}'."
                });
            }

            if (!string.Equals(oc.DMSStatus, "P", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_OrderComplain_Save_InvalidDMSOrderComplainStatus",
                    message = $"Khiếu nại '{oc.OrderComplainNo}' đã được gửi (DMSStatus = '{oc.DMSStatus}'), không thể gửi lại!"
                });
            }

            var now = DateTime.Now;
            var who = GetActor(user);

            // Side-effect 1:1 BizCarSv.SuggestPrice.cs:4800-4804
            oc.DMSStatus = "A";           // TConst.DMSOrderComplainStatus.Approved (Đã gửi)
            oc.TSTStatus = "15";          // TConst.TSTOrderComplainStatus.Pending (Đang xử lý)
            if (string.IsNullOrWhiteSpace(oc.TSTOrderComplainNo))
            {
                oc.TSTOrderComplainNo = $"TST-{oc.OrderComplainNo}";
            }
            oc.LogLUDTime = now;
            oc.LogLUBy = who;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                sent = true,
                message = "Gửi khiếu nại thành công",
                orderComplainNo = oc.OrderComplainNo,
                dmsOrderComplainStatus = oc.DMSStatus,
                dmsOrderComplainStatusName = ServiceModuleConst.GetDMSOrderComplainStatusName(oc.DMSStatus),
                tstOrderComplainStatus = oc.TSTStatus,
                tstOrderComplainStatusName = ServiceModuleConst.GetTSTOrderComplainStatusName(oc.TSTStatus),
                tstOrderComplainNo = oc.TSTOrderComplainNo,
                logLUDTime = oc.LogLUDTime,
                logLUBy = oc.LogLUBy
            });
        });

        // 2.5. Xuất Excel/CSV danh sách khiếu nại đơn hàng NCC
        g.MapGet("/order-complains/export", async (
            AppDbContext db,
            ITenantContext t,
            string? orderComplainNo,
            string? dealerCode,
            string? orderComplainType,
            string? dmsOrderComplainStatus,
            string? tstOrderComplainStatus,
            string? partCode,
            string? vinCode,
            string? createDTimeFrom,
            string? createDTimeTo) =>
        {
            var items = await QueryOrderComplainsAsync(
                db, t.OrgId,
                orderComplainNo, dealerCode, orderComplainType,
                dmsOrderComplainStatus, tstOrderComplainStatus,
                partCode, vinCode, createDTimeFrom, createDTimeTo);

            var sb = new StringBuilder();
            sb.AppendLine("OrderComplainNo,CreateDate,DealerCode,DealerName,OrderComplainType,OrderComplainTypeName,DMSOrderComplainStatusName,TSTOrderComplainStatusName,TSTOrderComplainNo,PartCode,VieName,Quantity,VINCode,RequestOrderNo,OrderNo,DeliveryDateTime,DeliveryBy,TransportUnit,DeliveryLocation,ReceiveBy,AssembleDateTime,AssembleBy,Description,TSTEmployeeCode,TSTSolution");
            foreach (var x in items)
            {
                sb.AppendLine(string.Join(",",
                    CsvEsc(x.OrderComplainNo),
                    CsvEsc(x.CreateDate),
                    CsvEsc(x.DealerCode),
                    CsvEsc(x.DealerName),
                    CsvEsc(x.OrderComplainType),
                    CsvEsc(x.OrderComplainTypeName),
                    CsvEsc(x.DMSOrderComplainStatusName),
                    CsvEsc(x.TSTOrderComplainStatusName),
                    CsvEsc(x.TSTOrderComplainNo),
                    CsvEsc(x.PartCode),
                    CsvEsc(x.VieName),
                    x.Quantity.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(x.VINCode),
                    CsvEsc(x.RequestOrderNo),
                    CsvEsc(x.OrderNo),
                    CsvEsc(x.DeliveryDateTime?.ToString("yyyy-MM-dd")),
                    CsvEsc(x.DeliveryBy),
                    CsvEsc(x.TransportUnit),
                    CsvEsc(x.DeliveryLocation),
                    CsvEsc(x.ReceiveBy),
                    CsvEsc(x.AssembleDateTime?.ToString("yyyy-MM-dd")),
                    CsvEsc(x.AssembleBy),
                    CsvEsc(x.Description),
                    CsvEsc(x.TSTEmployeeCode),
                    CsvEsc(x.TSTSolution)));
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"KhieuNaiDonHang_{DateTime.Now:yyyy_MM_dd}.csv");
        });

        // =========================================================================
        // 3. MÀN 2 — FrmWarrantyReportHTCSearch.cs (Ser_ROWarrantyReport / Ser_RO / Mst_Dealer)
        // =========================================================================

        // 3.1. Tra cứu báo cáo bảo hành HTC (1:1 Ser_ROWarrantyReportHTC_Get_New20230417)
        g.MapGet("/warranty-reports-htc", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? rowNo,
            long? rowId,
            string? frameNo,
            string? plateNo,
            string? cusName,
            string? fromDate,
            string? toDate,
            string? statuses,
            string? rowTypeCode,
            string? rowTypeDtlCode,
            string? rowtId,
            string? hmcApiStatus,
            string? warrantyStaffInCharge,
            string? scope,
            bool? fullHistory) =>
        {
            var rows = await QueryWarrantyReportsAsync(
                db, t.OrgId,
                dealerCode, rowNo, rowId, frameNo, plateNo, cusName,
                fromDate, toDate, statuses, rowTypeCode, rowTypeDtlCode, rowtId,
                hmcApiStatus, warrantyStaffInCharge,
                scope, includePendingByDefault: false);

            return Results.Ok(new
            {
                total = rows.Count,
                isWH = fullHistory == true,
                scope = (scope ?? "HTC").Trim().ToUpperInvariant(),
                sumTotalAmount = rows.Sum(r => r.TotalAmount),
                items = rows
            });
        });

        // 3.2. Tạo báo cáo bảo hành dịch vụ kèm dòng công & phụ tùng (hỗ trợ lập dữ liệu & E2E)
        g.MapPost("/warranty-reports-htc/create", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModWarrantyCreateDto dto) =>
        {
            var who = GetActor(user);
            var now = DateTime.Now;

            var dealerCode = (dto.DealerCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(dealerCode))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_InvalidDealerCode",
                    message = "Mã đại lý không được trống!"
                });
            }
            var dealer = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
            if (dealer is null)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Mst_Dealer_NotFound",
                    message = $"Không tìm thấy đại lý '{dealerCode}'!"
                });
            }

            var vin = (dto.Vin ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vin))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_InvalidVIN",
                    message = "Số khung (VIN) không được trống!"
                });
            }

            var rowNo = (dto.ROWNo ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(rowNo))
            {
                var prefix = $"ROW-{dealerCode}-{now:yyyyMMdd}-";
                var cnt = await db.ServiceWarrantyClaims.CountAsync(x => x.OrgId == t.OrgId && x.ROWNo.StartsWith(prefix));
                rowNo = $"{prefix}{cnt + 1:0000}";
            }

            var duplicate = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.ROWNo == rowNo);
            if (duplicate)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_DuplicateROWNo",
                    message = $"Số báo cáo bảo hành '{rowNo}' đã tồn tại!"
                });
            }

            var status = string.IsNullOrWhiteSpace(dto.WarrantyStatus) ? "SENT" : dto.WarrantyStatus.Trim().ToUpperInvariant();
            if (!ServiceModuleConst.WarrantyStatusNames.ContainsKey(status))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_InvalidStatus",
                    message = $"Trạng thái '{status}' không hợp lệ (hợp lệ: PEND, SENT, CONF, ACCE, REVERT, REJ)."
                });
            }

            // Tra cứu ROWTID nếu truyền ROWTypeCode + ROWTypeDtlCode
            var rowTypeCode = string.IsNullOrWhiteSpace(dto.ROWTypeCode) ? "SB" : dto.ROWTypeCode.Trim().ToUpperInvariant();
            var rowTypeDtlCode = string.IsNullOrWhiteSpace(dto.ROWTypeDtlCode) ? "W" : dto.ROWTypeDtlCode.Trim().ToUpperInvariant();
            var rowtId = dto.ROWTID;
            if (string.IsNullOrWhiteSpace(rowtId))
            {
                var rt = await db.ROWarrantyTypes.FirstOrDefaultAsync(x =>
                    x.OrgId == t.OrgId && x.ROWTypeCode == rowTypeCode && x.ROWTypeDtlCode == rowTypeDtlCode);
                rowtId = rt?.ROWTID ?? rt?.Id.ToString();
            }

            var claim = new ServiceWarrantyClaim
            {
                OrgId = t.OrgId,
                ROWNo = rowNo,
                DealerCode = dealerCode,
                RONo = string.IsNullOrWhiteSpace(dto.RONo) ? $"RO-{now:yyyyMMddHHmmss}" : dto.RONo.Trim().ToUpperInvariant(),
                Vin = vin,
                PlateNo = (dto.PlateNo ?? "").Trim().ToUpperInvariant(),
                CusName = ServiceModuleConst.StandardizeString(dto.CusName),
                CusAddress = ServiceModuleConst.StandardizeString(dto.CusAddress),
                CusTel = ServiceModuleConst.StandardizeString(dto.CusTel),
                Km = string.IsNullOrWhiteSpace(dto.Km) ? "0" : dto.Km.Trim(),
                ROWTypeCode = rowTypeCode,
                ROWTypeDtlCode = rowTypeDtlCode,
                ROWTID = rowtId,
                CusRequest = ServiceModuleConst.StandardizeString(dto.CusRequest),
                CarStatus = ServiceModuleConst.StandardizeString(dto.CarStatus),
                NaturalCode = ServiceModuleConst.StandardizeString(dto.NaturalCode),
                CauseCode = ServiceModuleConst.StandardizeString(dto.CauseCode),
                WarrantyStatus = status,
                StartDate = dto.StartDate ?? now.Date,
                FinishedDate = dto.FinishedDate ?? now.Date,
                WarrantyRegistrationDate = dto.WarrantyRegistrationDate,
                Note = ServiceModuleConst.StandardizeString(dto.Note),
                Creator = who,
                CreatedBy = who,
                CreatedAt = now,
                UpdatedAt = now,
                LogLUDateTime = now,
                LogLUBy = who,
                ApprovedDate = status == "ACCE" ? now : null,
                ApprovedBy = status == "ACCE" ? who : null
            };

            db.ServiceWarrantyClaims.Add(claim);
            await db.SaveChangesAsync();

            decimal totalSvc = 0m;
            foreach (var s in dto.ServiceItems ?? new List<ModWarrantyServiceItemDto>())
            {
                if (string.IsNullOrWhiteSpace(s.SerCode)) continue;
                var factor = s.Factor ?? s.ActManHour ?? s.StdManHour ?? 1m;
                var price = s.Price ?? 0m;
                var vat = s.VAT ?? 10m;
                var (_, amt) = ServiceModuleConst.CalcWarrantyServiceAmount(factor, price, vat, s.ActManHour, s.StdManHour);
                totalSvc += amt;

                db.WarrantyClaimServiceItems.Add(new WarrantyClaimServiceItem
                {
                    OrgId = t.OrgId,
                    ClaimId = claim.Id,
                    SerID = string.IsNullOrWhiteSpace(s.SerID) ? s.SerCode.Trim().ToUpperInvariant() : s.SerID.Trim(),
                    SerCode = s.SerCode.Trim().ToUpperInvariant(),
                    SerName = string.IsNullOrWhiteSpace(s.SerName) ? s.SerCode.Trim() : s.SerName.Trim(),
                    StdManHour = s.StdManHour ?? factor,
                    ActManHour = s.ActManHour ?? factor,
                    Factor = factor,
                    Price = price,
                    VAT = vat,
                    ROWSerType = string.IsNullOrWhiteSpace(s.ROWSerType) ? "CVC" : s.ROWSerType.Trim().ToUpperInvariant(),
                    BulletinID = s.BulletinID > 0 ? s.BulletinID : null,
                    Note = s.Note,
                    WarrantyStatus = string.IsNullOrWhiteSpace(s.WarrantyStatus) ? status : s.WarrantyStatus.Trim().ToUpperInvariant(),
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    ApprovedDate = status == "ACCE" ? now : null,
                    ApprovedBy = status == "ACCE" ? who : null
                });
            }

            decimal totalPart = 0m;
            foreach (var p in dto.PartItems ?? new List<ModWarrantyPartItemDto>())
            {
                if (string.IsNullOrWhiteSpace(p.PartCode)) continue;
                var qty = p.Quantity ?? 1m;
                var factor = p.Factor ?? 1m;
                var price = p.Price ?? 0m;
                var vat = p.Vat ?? 10m;
                var (_, amt) = ServiceModuleConst.CalcWarrantyPartAmount(factor, price, qty, vat);
                totalPart += amt;

                db.WarrantyClaimPartItems.Add(new WarrantyClaimPartItem
                {
                    OrgId = t.OrgId,
                    ClaimId = claim.Id,
                    PartID = string.IsNullOrWhiteSpace(p.PartID) ? p.PartCode.Trim().ToUpperInvariant() : p.PartID.Trim(),
                    PartCode = p.PartCode.Trim().ToUpperInvariant(),
                    PartName = string.IsNullOrWhiteSpace(p.PartName) ? p.PartCode.Trim() : p.PartName.Trim(),
                    RowPartType = string.IsNullOrWhiteSpace(p.RowPartType) ? "PTC" : p.RowPartType.Trim().ToUpperInvariant(),
                    PartOrderType = string.IsNullOrWhiteSpace(p.PartOrderType) ? "TST" : p.PartOrderType.Trim().ToUpperInvariant(),
                    PartOrderNo = p.PartOrderNo,
                    Quantity = qty,
                    Factor = factor,
                    Price = price,
                    Vat = vat,
                    FlagMainPart = ServiceModuleConst.StandardizeFlag(p.FlagMainPart),
                    Note = p.Note,
                    WarrantyStatus = string.IsNullOrWhiteSpace(p.WarrantyStatus) ? status : p.WarrantyStatus.Trim().ToUpperInvariant(),
                    CreatedAt = now,
                    UpdatedAt = now,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    ApprovedDate = status == "ACCE" ? now : null,
                    ApprovedBy = status == "ACCE" ? who : null
                });
            }

            claim.Amount = Math.Round(totalSvc + totalPart, 2, MidpointRounding.AwayFromZero);

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId,
                ClaimId = claim.Id,
                Creator = who,
                CurrentStatus = status,
                Note = string.IsNullOrWhiteSpace(dto.Note) ? "Khởi tạo báo cáo bảo hành" : dto.Note.Trim(),
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            });

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                created = true,
                rowId = claim.Id,
                rowNo = claim.ROWNo,
                vin = claim.Vin,
                isCkd = ServiceModuleConst.IsCkdVin(claim.Vin),
                isHtmv = ServiceModuleConst.IsHtmvVin(claim.Vin),
                warrantyStatus = claim.WarrantyStatus,
                warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(claim.WarrantyStatus),
                amountService = totalSvc,
                amountPart = totalPart,
                totalAmount = claim.Amount
            });
        });

        // 3.3. Duyệt tự động hàng loạt báo cáo bảo hành HTC
        // 1:1 FrmWarrantyReportHTCSearch.btnApprovedAuto_Click + Ser_ROWarrantyReport_HTCApproved_ForAuto / _ForDealerAuto
        g.MapPost("/warranty-reports-htc/approve-auto", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, ModWarrantyApproveAutoDto dto) =>
        {
            var ids = (dto.RowIds ?? new List<long>()).Distinct().ToList();
            if (ids.Count == 0)
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_HTCApproved_ForAutoTableNotBlank",
                    message = "Chưa chọn báo cáo bảo hành nào để duyệt tự động!"
                });
            }

            if (ids.Any(id => id <= 0))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_HTCApproved_ForAuto_InvalidROWID",
                    message = "Mã ROWID báo cáo bảo hành không hợp lệ!"
                });
            }

            var claims = await db.ServiceWarrantyClaims
                .Where(c => c.OrgId == t.OrgId && ids.Contains(c.Id))
                .ToListAsync();

            var missingIds = ids.Where(id => claims.All(c => c.Id != id)).ToList();
            if (missingIds.Count > 0)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_ROWarrantyReport_NotFound",
                    message = $"Không tìm thấy báo cáo bảo hành ROWID: {string.Join(", ", missingIds)}."
                });
            }

            // Guard 1:1 FrmWarrantyReportHTCSearch.cs:757-761 & 775-779
            foreach (var c in claims)
            {
                if (!string.Equals(c.WarrantyStatus, "SENT", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(c.WarrantyStatus, "CONF", StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "Ser_ROWarrantyReport_HTCApproved_InvalidApproved",
                        message = $"Trạng thái số BCBH {c.ROWNo} không hợp lệ! (Hiện tại: {c.WarrantyStatus}; chỉ duyệt tự động khi SENT hoặc CONF)"
                    });
                }

                if (string.IsNullOrWhiteSpace(c.DealerCode))
                {
                    return Results.BadRequest(new
                    {
                        errorCode = "Ser_ROWarrantyReport_HTCApproved_ForAuto_DealerCode_NotFound",
                        message = $"Mã đại lý của Số BCBH {c.ROWNo} không hợp lệ!"
                    });
                }
            }

            var now = DateTime.Now;
            var who = GetActor(user);
            var note = string.IsNullOrWhiteSpace(dto.Note) ? "Duyệt tự động HTC" : dto.Note.Trim();
            var approvedList = new List<object>();

            foreach (var c in claims)
            {
                c.WarrantyStatus = "ACCE";
                c.ApprovedDate = now;
                c.ApprovedBy = who;
                c.HtcNote = note;
                c.UpdatedAt = now;
                c.LogLUDateTime = now;
                c.LogLUBy = who;

                var svcItems = await db.WarrantyClaimServiceItems
                    .Where(x => x.OrgId == t.OrgId && x.ClaimId == c.Id)
                    .ToListAsync();
                foreach (var s in svcItems)
                {
                    s.WarrantyStatus = "ACCE";
                    s.ApprovedDate = now;
                    s.ApprovedBy = who;
                    s.LogLUDateTime = now;
                    s.LogLUBy = who;
                }

                var partItems = await db.WarrantyClaimPartItems
                    .Where(x => x.OrgId == t.OrgId && x.ClaimId == c.Id)
                    .ToListAsync();
                foreach (var p in partItems)
                {
                    p.WarrantyStatus = "ACCE";
                    p.ApprovedDate = now;
                    p.ApprovedBy = who;
                    p.UpdatedAt = now;
                    p.LogLUDateTime = now;
                    p.LogLUBy = who;
                }

                // Side-effect 1:1 BizCarSv.WarrantyReport.cs:9497-9549 — cập nhật Btl_Bulletin_VIN thành 'F'
                await UpdateBulletinVinsForApprovedClaimAsync(db, t.OrgId, c, svcItems, who, now);

                db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
                {
                    OrgId = t.OrgId,
                    ClaimId = c.Id,
                    Creator = who,
                    CurrentStatus = "ACCE",
                    Note = note,
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                approvedList.Add(new
                {
                    rowId = c.Id,
                    rowNo = c.ROWNo,
                    htcRowNo = BuildHtcRowNo(c),
                    dealerCode = c.DealerCode,
                    warrantyStatus = c.WarrantyStatus,
                    warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(c.WarrantyStatus),
                    approvedDate = c.ApprovedDate?.ToString("yyyy-MM-dd")
                });
            }

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                approved = true,
                message = "Duyệt tự động thành công!",
                count = approvedList.Count,
                items = approvedList
            });
        });

        // 3.4. Chuyển trạng thái quyết định 1 BCBH (Duyệt ACCE / Xác nhận CONF / Từ chối REJ / Hoàn trả REVERT)
        g.MapPost("/warranty-reports-htc/{id:long}/decision", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, long id, ModWarrantyDecisionDto dto) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.Id == id);
            if (claim is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_ROWarrantyReport_NotFound",
                    message = $"Không tìm thấy báo cáo bảo hành ROWID = {id}."
                });
            }

            var action = (dto.Action ?? "").Trim().ToUpperInvariant();
            if (action is not ("CONF" or "ACCE" or "REJ" or "REVERT"))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_InvalidAction",
                    message = $"Hành động '{action}' không hợp lệ (chỉ nhận CONF, ACCE, REJ, REVERT)."
                });
            }

            // Guard nguồn FrmWarrantyReportHTCView_CKD.cs:88/94: REJ/REVERT bắt buộc nhập lý do
            var note = (dto.Note ?? "").Trim();
            if ((action == "REJ" || action == "REVERT") && string.IsNullOrWhiteSpace(note))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_Reject_NoteRequired",
                    message = "Nhập lý do không chấp thuận B.H"
                });
            }

            // Guard chuyển trạng thái hợp lệ (chỉ xử lý khi đang SENT hoặc CONF)
            if (!string.Equals(claim.WarrantyStatus, "SENT", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(claim.WarrantyStatus, "CONF", StringComparison.OrdinalIgnoreCase))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReport_HTCApproved_InvalidApproved",
                    message = $"Trạng thái hiện tại '{claim.WarrantyStatus}' của BCBH {claim.ROWNo} không cho phép chuyển sang '{action}'!"
                });
            }

            var now = DateTime.Now;
            var who = GetActor(user);

            claim.WarrantyStatus = action;
            claim.HtcNote = string.IsNullOrWhiteSpace(note) ? claim.HtcNote : note;
            claim.UpdatedAt = now;
            claim.LogLUDateTime = now;
            claim.LogLUBy = who;
            if (action == "ACCE" || action == "CONF")
            {
                claim.ApprovedDate = now;
                claim.ApprovedBy = who;
            }

            var svcItems = await db.WarrantyClaimServiceItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).ToListAsync();
            var partItems = await db.WarrantyClaimPartItems.Where(x => x.OrgId == t.OrgId && x.ClaimId == claim.Id).ToListAsync();

            var apprSvcSet = dto.ApprovedServiceItemIds is { Count: > 0 } ? dto.ApprovedServiceItemIds.ToHashSet() : null;
            var apprPartSet = dto.ApprovedPartItemIds is { Count: > 0 } ? dto.ApprovedPartItemIds.ToHashSet() : null;

            foreach (var s in svcItems)
            {
                s.WarrantyStatus = action == "ACCE" && apprSvcSet is not null
                    ? (apprSvcSet.Contains(s.Id) ? "ACCE" : "REJ")
                    : action;
                if (s.WarrantyStatus == "ACCE")
                {
                    s.ApprovedDate = now;
                    s.ApprovedBy = who;
                }
                s.LogLUDateTime = now;
                s.LogLUBy = who;
            }

            foreach (var p in partItems)
            {
                p.WarrantyStatus = action == "ACCE" && apprPartSet is not null
                    ? (apprPartSet.Contains(p.Id) ? "ACCE" : "REJ")
                    : action;
                if (p.WarrantyStatus == "ACCE")
                {
                    p.ApprovedDate = now;
                    p.ApprovedBy = who;
                }
                p.UpdatedAt = now;
                p.LogLUDateTime = now;
                p.LogLUBy = who;
            }

            if (action == "ACCE")
            {
                await UpdateBulletinVinsForApprovedClaimAsync(db, t.OrgId, claim, svcItems, who, now);
            }

            db.WarrantyClaimTransactions.Add(new WarrantyClaimTransaction
            {
                OrgId = t.OrgId,
                ClaimId = claim.Id,
                Creator = who,
                CurrentStatus = action,
                Note = string.IsNullOrWhiteSpace(note) ? ServiceModuleConst.GetWarrantyStatusText(action) : note,
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who
            });

            await db.SaveChangesAsync();

            var msg = action switch
            {
                "ACCE" => "Đã chấp nhận bảo hành Đại lý",
                "CONF" => "BCBH đã chuyển sang chờ duyệt",
                "REVERT" => "Đã hoàn trả thông tin bảo hành về Đại lý",
                _ => "Báo cáo bảo hành đã không chấp thuận"
            };

            return Results.Ok(new
            {
                updated = true,
                message = msg,
                rowId = claim.Id,
                rowNo = claim.ROWNo,
                htcRowNo = BuildHtcRowNo(claim),
                warrantyStatus = claim.WarrantyStatus,
                warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(claim.WarrantyStatus),
                approvedDate = claim.WarrantyStatus == "ACCE" ? claim.ApprovedDate?.ToString("yyyy-MM-dd") : ""
            });
        });

        // 3.5. Xuất Excel/CSV 1:1 đúng 23 cột & thứ tự cột V20.2023.Release.V2 FrmWarrantyReportHTCSearch.btnExportExcel_Click (:747-769)
        g.MapGet("/warranty-reports-htc/export", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? rowNo,
            long? rowId,
            string? frameNo,
            string? plateNo,
            string? cusName,
            string? fromDate,
            string? toDate,
            string? statuses,
            string? rowTypeCode,
            string? rowTypeDtlCode,
            string? rowtId,
            string? hmcApiStatus,
            string? warrantyStaffInCharge,
            string? scope) =>
        {
            var rows = await QueryWarrantyReportsAsync(
                db, t.OrgId,
                dealerCode, rowNo, rowId, frameNo, plateNo, cusName,
                fromDate, toDate, statuses, rowTypeCode, rowTypeDtlCode, rowtId,
                hmcApiStatus, warrantyStaffInCharge,
                scope, includePendingByDefault: false);

            var sb = new StringBuilder();
            // Đúng thứ tự 23 cột nguồn V20.2023.Release.V2 FrmWarrantyReportHTCSearch.cs:747-769
            sb.AppendLine("DealerCode,DealerName,WarrantyStaffInCharge,RONo,HTCROWNo,FrameNo,PlateNo,WarrantyRegistrationDate,Km,NaturalCode,CauseCode,CarStatus,TotalAmount,WarrantyStatusText,CusRequest,StartDate,FinishedDate,CreatedDate,ApprovedDateView,PartCodeError,SerCodeCVC,BulletinNoCVC,PartCodePTC");
            foreach (var r in rows)
            {
                // Nguồn dòng 715-717: lọc dấu nháy đơn và xuống dòng trong CusRequest/CarStatus
                var cleanReq = (r.CusRequest ?? "").Replace("'", "").Replace("\n", " ").Replace("\r", " ");
                var cleanCarSt = (r.CarStatus ?? "").Replace("'", "").Replace("\n", " ").Replace("\r", " ");
                sb.AppendLine(string.Join(",",
                    CsvEsc(r.DealerCode),
                    CsvEsc(r.DealerName),
                    CsvEsc(r.WarrantyStaffInCharge),
                    CsvEsc(r.RONo),
                    CsvEsc(r.HTCROWNo),
                    CsvEsc(r.FrameNo),
                    CsvEsc(r.PlateNo),
                    CsvEsc(r.WarrantyRegistrationDate),
                    CsvEsc(r.Km),
                    CsvEsc(r.NaturalCode),
                    CsvEsc(r.CauseCode),
                    CsvEsc(cleanCarSt),
                    r.TotalAmount.ToString(CultureInfo.InvariantCulture),
                    CsvEsc(r.WarrantyStatusText),
                    CsvEsc(cleanReq),
                    CsvEsc(r.StartDate),
                    CsvEsc(r.FinishedDate),
                    CsvEsc(r.CreatedDate),
                    CsvEsc(r.ApprovedDateView),
                    CsvEsc(r.PartCodeError),
                    CsvEsc(r.SerCodeCVC),
                    CsvEsc(r.BulletinNoCVC),
                    CsvEsc(r.PartCodePTC)));
            }

            var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"BaoCaoBaoHanh_{DateTime.Now:yyyy_MM_dd}.csv");
        });

        // =========================================================================
        // 4. MÀN 3 & MÀN 4 — FrmWarrantyReportHTCView_CKD.cs & FrmWarrantyReportHTCView_HTMV.cs
        // =========================================================================

        // 4.1. Danh sách BCBH CKD (1:1 Ser_ROWarrantyReportHTC_RLU_Get: car.FrameNo LIKE 'RLU%')
        g.MapGet("/warranty-reports-htc/ckd", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? frameNo,
            string? plateNo,
            string? fromDate,
            string? toDate,
            string? statuses) =>
        {
            var rows = await QueryWarrantyReportsAsync(
                db, t.OrgId,
                dealerCode, null, null, frameNo, plateNo, null,
                fromDate, toDate, statuses, null, null, null,
                null, null,
                scope: "CKD", includePendingByDefault: true);

            return Results.Ok(new { total = rows.Count, scope = "CKD", vinRule = "FrameNo LIKE 'RLU%' AND CreatedDate >= '2016-01-01'", items = rows });
        });

        // 4.2. Chi tiết xem BCBH CKD (1:1 FrmWarrantyReportHTCView_CKD)
        g.MapGet("/warranty-reports-htc/ckd/{id:long}", async (AppDbContext db, ITenantContext t, long id) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.Id == id);
            if (claim is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_ROWarrantyReport_NotFound",
                    message = $"Không tìm thấy báo cáo bảo hành CKD ROWID = {id}."
                });
            }

            var effectiveVin = await ResolveClaimVinAsync(db, t.OrgId, claim);
            if (!ServiceModuleConst.IsCkdVin(effectiveVin) || claim.CreatedAt < new DateTime(2016, 1, 1))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReportHTC_RLU_NotCKD",
                    message = $"BCBH {claim.ROWNo} (VIN '{effectiveVin}', Ngày tạo {claim.CreatedAt:yyyy-MM-dd}) không thuộc phạm vi CKD (yêu cầu FrameNo bắt đầu 'RLU' và CreatedDate >= 2016-01-01)."
                });
            }

            var payload = await BuildWarrantyViewPayloadAsync(db, t.OrgId, claim, "CKD");
            return Results.Ok(payload);
        });

        // 4.3. Danh sách BCBH HTMV (1:1 Ser_ROWarrantyReportHTMV_Get_New20191108: FrameNo LIKE 'RLU%' AND NOT LIKE 'RLUU%' AND CreatedDate >= '2016-01-01')
        g.MapGet("/warranty-reports-htc/htmv", async (
            AppDbContext db,
            ITenantContext t,
            string? dealerCode,
            string? frameNo,
            string? plateNo,
            string? fromDate,
            string? toDate,
            string? statuses) =>
        {
            var rows = await QueryWarrantyReportsAsync(
                db, t.OrgId,
                dealerCode, null, null, frameNo, plateNo, null,
                fromDate, toDate, statuses, null, null, null,
                null, null,
                scope: "HTMV", includePendingByDefault: true);

            return Results.Ok(new
            {
                total = rows.Count,
                scope = "HTMV",
                vinRule = "FrameNo LIKE 'RLU%' AND FrameNo NOT LIKE 'RLUU%' AND CreatedDate >= '2016-01-01'",
                items = rows
            });
        });

        // 4.4. Chi tiết xem BCBH HTMV (1:1 FrmWarrantyReportHTCView_HTMV)
        g.MapGet("/warranty-reports-htc/htmv/{id:long}", async (AppDbContext db, ITenantContext t, long id) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.Id == id);
            if (claim is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_ROWarrantyReport_NotFound",
                    message = $"Không tìm thấy báo cáo bảo hành HTMV ROWID = {id}."
                });
            }

            var effectiveVin = await ResolveClaimVinAsync(db, t.OrgId, claim);
            if (!ServiceModuleConst.IsHtmvVin(effectiveVin) || claim.CreatedAt < new DateTime(2016, 1, 1))
            {
                return Results.BadRequest(new
                {
                    errorCode = "Ser_ROWarrantyReportHTMV_NotHTMV",
                    message = $"BCBH {claim.ROWNo} (VIN '{effectiveVin}', Ngày tạo {claim.CreatedAt:yyyy-MM-dd}) không thuộc phạm vi HTMV (yêu cầu FrameNo bắt đầu 'RLU', KHÔNG bắt đầu 'RLUU' và CreatedDate >= 2016-01-01)."
                });
            }

            var payload = await BuildWarrantyViewPayloadAsync(db, t.OrgId, claim, "HTMV");
            return Results.Ok(payload);
        });

        // 4.5. Chi tiết chung 1 BCBH (1:1 Ser_ROWarrantyReportHTC_Get_OnlyOneROWID — dùng khi mở từ FrmWarrantyReportHTCSearch)
        g.MapGet("/warranty-reports-htc/{id:long}", async (AppDbContext db, ITenantContext t, long id) =>
        {
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.Id == id);
            if (claim is null)
            {
                return Results.NotFound(new
                {
                    errorCode = "Ser_ROWarrantyReport_NotFound",
                    message = $"Không tìm thấy báo cáo bảo hành ROWID = {id}."
                });
            }

            var payload = await BuildWarrantyViewPayloadAsync(db, t.OrgId, claim, "HTC");
            return Results.Ok(payload);
        });
    }

    // =========================================================================
    // HELPERS NỘI BỘ WAVE 2
    // =========================================================================

    private static string GetActor(ClaimsPrincipal user)
        => user.Identity?.Name ?? user.FindFirst("sub")?.Value ?? "admin";

    private static bool TryParseDate(string? s, out DateTime dt)
    {
        dt = default;
        if (string.IsNullOrWhiteSpace(s)) return false;
        return DateTime.TryParse(s.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out dt);
    }

    private static string CsvEsc(string? val)
    {
        var s = val ?? "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return $"\"{s.Replace("\"", "\"\"")}\"";
        return s;
    }

    private static string BuildHtcRowNo(ServiceWarrantyClaim c)
    {
        if (!string.Equals(c.WarrantyStatus, "ACCE", StringComparison.OrdinalIgnoreCase)) return "";
        if (!string.IsNullOrWhiteSpace(c.ClmRcptNo)) return c.ClmRcptNo!;
        var dl = string.IsNullOrWhiteSpace(c.DealerCode) ? "HTC" : c.DealerCode.Trim().ToUpperInvariant();
        var dt = c.ApprovedDate ?? c.UpdatedAt;
        return $"HTC-{dl}-{dt:yyyyMM}-{c.Id:00000}";
    }

    /// <summary>
    /// Quy tắc cảnh báo số ngày nhận hàng 1:1 FrmSer_OrderComplain_Detail.btnApply_Click (dòng 598-615):
    /// OrderComplainType == "2" và totalDays >= 3 → cảnh báo quá 3 ngày; ngược lại totalDays > 15 → cảnh báo quá 15 ngày.
    /// </summary>
    private static object ComputeComplainDeliveryWarning(string? orderComplainType, DateTime createDTime, DateTime? deliveryDateTime)
    {
        if (deliveryDateTime is null)
            return new { hasWarning = false, totalDays = 0d, message = "" };

        var totalDays = Math.Round((createDTime.Date - deliveryDateTime.Value.Date).TotalDays, 2);
        var isType2 = string.Equals((orderComplainType ?? "").Trim(), "2", StringComparison.OrdinalIgnoreCase);

        if (isType2 && totalDays >= 3d)
        {
            return new
            {
                hasWarning = true,
                totalDays,
                thresholdDays = 3,
                message = "Hàng nhận đã quá 3 ngày. Bạn kiểm tra lại trước khi khiếu nại"
            };
        }

        if (!isType2 && totalDays > 15d)
        {
            return new
            {
                hasWarning = true,
                totalDays,
                thresholdDays = 15,
                message = "Hàng nhận đã quá 15 ngày. Bạn kiểm tra lại trước khi khiếu nại"
            };
        }

        return new { hasWarning = false, totalDays, thresholdDays = isType2 ? 3 : 15, message = "" };
    }

    private sealed record OrderComplainProjection(
        long Id,
        string OrderComplainNo,
        DateTime CreateDTime,
        string CreateDate,
        string DealerCode,
        string DealerName,
        string OrderComplainType,
        string OrderComplainTypeName,
        string DMSOrderComplainStatus,
        string DMSOrderComplainStatusName,
        string TSTOrderComplainStatus,
        string TSTOrderComplainStatusName,
        string TSTOrderComplainNo,
        string TSTEmployeeCode,
        string TSTSolution,
        string PartCode,
        string VieName,
        decimal Quantity,
        string VINCode,
        string RequestOrderNo,
        string OrderNo,
        DateTime? DeliveryDateTime,
        string DeliveryBy,
        string TransportUnit,
        string DeliveryLocation,
        string ReceiveBy,
        DateTime? AssembleDateTime,
        string AssembleBy,
        string Description,
        string CreateBy,
        DateTime? LogLUDTime,
        string LogLUBy
    );

    private static OrderComplainProjection ProjectOrderComplain(OrderComplain x, string? dealerName, string? typeName)
        => new(
            Id: x.Id,
            OrderComplainNo: x.OrderComplainNo,
            CreateDTime: x.CreateDTime,
            CreateDate: x.CreateDTime.ToString("yyyy-MM-dd"),
            DealerCode: x.DealerCode ?? "",
            DealerName: dealerName ?? x.DealerCode ?? "",
            OrderComplainType: x.ComplainType ?? "",
            OrderComplainTypeName: typeName ?? x.ComplainType ?? "",
            DMSOrderComplainStatus: x.DMSStatus,
            DMSOrderComplainStatusName: ServiceModuleConst.GetDMSOrderComplainStatusName(x.DMSStatus),
            TSTOrderComplainStatus: x.TSTStatus,
            TSTOrderComplainStatusName: ServiceModuleConst.GetTSTOrderComplainStatusName(x.TSTStatus),
            TSTOrderComplainNo: x.TSTOrderComplainNo ?? "",
            TSTEmployeeCode: x.TSTEmployeeCode ?? "",
            TSTSolution: x.Resolution ?? "",
            PartCode: x.PartCode ?? "",
            VieName: x.VieName ?? "",
            Quantity: x.Quantity ?? 0m,
            VINCode: x.VINCode ?? "",
            RequestOrderNo: x.RequestOrderNo ?? "",
            OrderNo: x.OrderPartNo,
            DeliveryDateTime: x.DeliveryDateTime,
            DeliveryBy: x.DeliveryBy ?? "",
            TransportUnit: x.TransportUnit ?? "",
            DeliveryLocation: x.DeliveryLocation ?? "",
            ReceiveBy: x.ReceiveBy ?? "",
            AssembleDateTime: x.AssembleDateTime,
            AssembleBy: x.AssembleBy ?? "",
            Description: x.Content ?? "",
            CreateBy: x.CreateBy ?? "",
            LogLUDTime: x.LogLUDTime,
            LogLUBy: x.LogLUBy ?? ""
        );

    private static async Task<List<OrderComplainProjection>> QueryOrderComplainsAsync(
        AppDbContext db,
        Guid orgId,
        string? orderComplainNo,
        string? dealerCode,
        string? orderComplainType,
        string? dmsOrderComplainStatus,
        string? tstOrderComplainStatus,
        string? partCode,
        string? vinCode,
        string? createDTimeFrom,
        string? createDTimeTo)
    {
        var q = db.OrderComplains.Where(x => x.OrgId == orgId);

        // Exact `=` cho mã định danh & trạng thái (1:1 strWhereClause_Ser_OrderComplain)
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(x => x.DealerCode != null && x.DealerCode.ToUpper() == dl);
        }
        if (!string.IsNullOrWhiteSpace(orderComplainType))
        {
            var tp = orderComplainType.Trim().ToUpperInvariant();
            q = q.Where(x => x.ComplainType != null && x.ComplainType.ToUpper() == tp);
        }
        if (!string.IsNullOrWhiteSpace(dmsOrderComplainStatus))
        {
            var dms = dmsOrderComplainStatus.Trim().ToUpperInvariant();
            q = q.Where(x => x.DMSStatus.ToUpper() == dms);
        }
        if (!string.IsNullOrWhiteSpace(tstOrderComplainStatus))
        {
            var tst = tstOrderComplainStatus.Trim().ToUpperInvariant();
            q = q.Where(x => x.TSTStatus.ToUpper() == tst);
        }

        // Date range >= / <=
        if (TryParseDate(createDTimeFrom, out var dFrom))
        {
            q = q.Where(x => x.CreateDTime >= dFrom.Date);
        }
        if (TryParseDate(createDTimeTo, out var dTo))
        {
            var end = dTo.Date.AddDays(1).AddTicks(-1);
            q = q.Where(x => x.CreateDTime <= end);
        }

        var list = await q.OrderByDescending(x => x.CreateDTime).ThenBy(x => x.OrderComplainNo).AsNoTracking().ToListAsync();

        // LIKE cho OrderComplainNo, PartCode, VINCode (1:1 FrmSer_OrderComplain_Detail.cs:248-273)
        if (!string.IsNullOrWhiteSpace(orderComplainNo))
        {
            var kw = orderComplainNo.Trim();
            list = list.Where(x => x.OrderComplainNo.Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(partCode))
        {
            var kw = partCode.Trim();
            list = list.Where(x => (x.PartCode ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }
        if (!string.IsNullOrWhiteSpace(vinCode))
        {
            var kw = vinCode.Trim();
            list = list.Where(x => (x.VINCode ?? "").Contains(kw, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        var dealerMap = await db.Dealers
            .Where(d => d.OrgId == orgId)
            .ToDictionaryAsync(d => d.DealerCode, d => d.DealerName, StringComparer.OrdinalIgnoreCase);

        var typeMap = await db.MstOrderComplainTypes
            .Where(x => x.OrgId == orgId)
            .ToDictionaryAsync(x => x.OrderComplainType, x => x.OrderComplainTypeName ?? x.OrderComplainType, StringComparer.OrdinalIgnoreCase);

        return list.Select(x =>
        {
            var dn = !string.IsNullOrWhiteSpace(x.DealerCode) && dealerMap.TryGetValue(x.DealerCode, out var dName) ? dName : x.DealerCode;
            var tn = !string.IsNullOrWhiteSpace(x.ComplainType) && typeMap.TryGetValue(x.ComplainType, out var tName) ? tName : x.ComplainType;
            return ProjectOrderComplain(x, dn, tn);
        }).ToList();
    }

    private sealed record WarrantySearchRowProjection(
        long ROWID,
        string ROWNo,
        string HTCROWNo,
        string RONo,
        string DealerCode,
        string DealerName,
        string WarrantyStaffInCharge,
        string ROWTID,
        string ROWTypeCode,
        string ROWTypeName,
        string ROWTypeDtlCode,
        string ROWTypeDtlName,
        string FrameNo,
        string PlateNo,
        string CusName,
        string CreatedDate,
        string CusRequest,
        string CarStatus,
        string NaturalCode,
        string CauseCode,
        string ApprovedDateView,
        string WarrantyStatus,
        string WarrantyStatusText,
        string HMCApiStatus,
        string HMCApiStatusName,
        string ClmRcptNo,
        string PartCodeError,
        string SerCodeCVC,
        string BulletinNoCVC,
        string PartCodePTC,
        decimal TotalAmount,
        string Km,
        string StartDate,
        string FinishedDate,
        string WarrantyRegistrationDate,
        bool IsCkd,
        bool IsHtmv
    );

    private static async Task<List<WarrantySearchRowProjection>> QueryWarrantyReportsAsync(
        AppDbContext db,
        Guid orgId,
        string? dealerCode,
        string? rowNo,
        long? rowId,
        string? frameNo,
        string? plateNo,
        string? cusName,
        string? fromDate,
        string? toDate,
        string? statuses,
        string? rowTypeCode,
        string? rowTypeDtlCode,
        string? rowtId,
        string? hmcApiStatus,
        string? warrantyStaffInCharge,
        string? scope,
        bool includePendingByDefault)
    {
        var q = db.ServiceWarrantyClaims.Where(c => c.OrgId == orgId);

        // Exact `=` cho mã định danh (1:1 SerROWarrantyReportSerivce.cs:250-262 & 345-346)
        if (!string.IsNullOrWhiteSpace(dealerCode))
        {
            var dl = dealerCode.Trim().ToUpperInvariant();
            q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dl);
        }
        if (rowId.HasValue && rowId.Value > 0)
        {
            q = q.Where(c => c.Id == rowId.Value);
        }
        if (!string.IsNullOrWhiteSpace(rowTypeCode))
        {
            var tc = rowTypeCode.Trim().ToUpperInvariant();
            q = q.Where(c => c.ROWTypeCode != null && c.ROWTypeCode.ToUpper() == tc);
        }
        if (!string.IsNullOrWhiteSpace(rowTypeDtlCode))
        {
            var tdc = rowTypeDtlCode.Trim().ToUpperInvariant();
            q = q.Where(c => c.ROWTypeDtlCode != null && c.ROWTypeDtlCode.ToUpper() == tdc);
        }
        if (!string.IsNullOrWhiteSpace(rowtId))
        {
            var tid = rowtId.Trim();
            q = q.Where(c => c.ROWTID != null && c.ROWTID == tid);
        }
        if (!string.IsNullOrWhiteSpace(hmcApiStatus))
        {
            var hms = hmcApiStatus.Trim().ToUpperInvariant();
            q = q.Where(c => c.HMCApiStatus != null && c.HMCApiStatus.ToUpper() == hms);
        }

        // Date range CreatedDate >= fromDate && <= toDate
        if (TryParseDate(fromDate, out var dFrom))
        {
            q = q.Where(c => c.CreatedAt >= dFrom.Date);
        }
        if (TryParseDate(toDate, out var dTo))
        {
            var end = dTo.Date.AddDays(1).AddTicks(-1);
            q = q.Where(c => c.CreatedAt <= end);
        }

        // Trạng thái IN (...)
        var statusSet = (statuses ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .ToHashSet();
        if (statusSet.Count > 0)
        {
            q = q.Where(c => statusSet.Contains(c.WarrantyStatus.ToUpper()));
        }
        else if (!includePendingByDefault)
        {
            // Nguồn FrmWarrantyReportHTCSearch.cs:366/393 truyền IsPending = false (màn HTC mặc định không lấy PEND trừ khi chọn rõ)
            q = q.Where(c => c.WarrantyStatus.ToUpper() != "PEND");
        }

        var claims = await q.OrderByDescending(c => c.CreatedAt).ThenByDescending(c => c.Id).AsNoTracking().ToListAsync();
        if (claims.Count == 0) return new List<WarrantySearchRowProjection>();

        var claimIds = claims.Select(c => c.Id).ToList();
        var roNos = claims.Where(c => !string.IsNullOrWhiteSpace(c.RONo)).Select(c => c.RONo!).Distinct().ToList();

        var dealerEntities = await db.Dealers.Where(d => d.OrgId == orgId).ToListAsync();
        var dealers = dealerEntities
            .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

        var ros = roNos.Count == 0
            ? new Dictionary<string, RepairOrder>(StringComparer.OrdinalIgnoreCase)
            : (await db.RepairOrders.Where(r => r.OrgId == orgId && roNos.Contains(r.RONo)).AsNoTracking().ToListAsync())
                .GroupBy(r => r.RONo, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

        var cars = await db.ServiceCars.Where(c => c.OrgId == orgId).ToListAsync();
        var rowTypes = await db.ROWarrantyTypes.Where(r => r.OrgId == orgId).ToListAsync();
        var bulletinsById = await db.Bulletins.Where(b => b.OrgId == orgId)
            .ToDictionaryAsync(b => b.Id, b => b.BulletinNo);
        var partByIdOrCode = (await db.ServiceParts.Where(p => p.OrgId == orgId).AsNoTracking().ToListAsync());

        var svcItems = await db.WarrantyClaimServiceItems
            .Where(s => s.OrgId == orgId && claimIds.Contains(s.ClaimId))
            .ToListAsync();
        var partItems = await db.WarrantyClaimPartItems
            .Where(p => p.OrgId == orgId && claimIds.Contains(p.ClaimId))
            .AsNoTracking().ToListAsync();

        var svcByClaim = svcItems.GroupBy(s => s.ClaimId).ToDictionary(grp => grp.Key, grp => grp.ToList());
        var partByClaim = partItems.GroupBy(p => p.ClaimId).ToDictionary(grp => grp.Key, grp => grp.ToList());

        var scopeUpper = (scope ?? "").Trim().ToUpperInvariant();
        var staffFilter = (warrantyStaffInCharge ?? "").Trim();
        var result = new List<WarrantySearchRowProjection>(claims.Count);

        foreach (var c in claims)
        {
            var dealerObj = !string.IsNullOrWhiteSpace(c.DealerCode) && dealers.TryGetValue(c.DealerCode, out var dObj) ? dObj : null;
            var staff = dealerObj?.WarrantyStaffInCharge ?? "";
            if (!string.IsNullOrWhiteSpace(staffFilter) && !string.Equals(staff, staffFilter, StringComparison.OrdinalIgnoreCase))
                continue;

            var ro = !string.IsNullOrWhiteSpace(c.RONo) && ros.TryGetValue(c.RONo, out var roObj) ? roObj : null;
            var car = FindCarForClaim(cars, c, ro);

            var vin = FirstNonEmpty(c.Vin, ro?.Vin, car?.FrameNo);
            var plate = FirstNonEmpty(c.PlateNo, ro?.LicensePlate, car?.PlateNo);
            var customerName = FirstNonEmpty(c.CusName, ro?.CusName, car?.CusName);

            // Lọc phạm vi CKD / HTMV theo đúng SQL nguồn (cả CKD và HTMV đều lọc CreatedDate >= 2016-01-01 ở V20.2023.Release.V2)
            if (scopeUpper == "CKD" && (!ServiceModuleConst.IsCkdVin(vin) || c.CreatedAt < new DateTime(2016, 1, 1)))
                continue;
            if (scopeUpper == "HTMV" && (!ServiceModuleConst.IsHtmvVin(vin) || c.CreatedAt < new DateTime(2016, 1, 1)))
                continue;

            // Lọc LIKE cho FrameNo (VIN), PlateNo, CusName, ROWNo (1:1 SerROWarrantyReportSerivce.cs:263-270)
            if (!string.IsNullOrWhiteSpace(frameNo) && !vin.Contains(frameNo.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(plateNo) && !plate.Contains(plateNo.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(cusName) && !customerName.Contains(cusName.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (!string.IsNullOrWhiteSpace(rowNo) && !c.ROWNo.Contains(rowNo.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;

            var svcList = svcByClaim.TryGetValue(c.Id, out var sl) ? sl : new List<WarrantyClaimServiceItem>();
            var partList = partByClaim.TryGetValue(c.Id, out var pl) ? pl : new List<WarrantyClaimPartItem>();

            decimal svcSum = svcList.Sum(s => ServiceModuleConst.CalcWarrantyServiceAmount(s.Factor, s.Price, s.VAT, s.ActManHour, s.StdManHour).AmountAfterVat);
            decimal partSum = partList.Sum(p => ServiceModuleConst.CalcWarrantyPartAmount(p.Factor, p.Price, p.Quantity, p.Vat).AmountAfterVat);
            decimal totalAmount = (svcList.Count > 0 || partList.Count > 0)
                ? Math.Round(svcSum + partSum, 2, MidpointRounding.AwayFromZero)
                : c.Amount;

            var rt = rowTypes.FirstOrDefault(r =>
                (!string.IsNullOrWhiteSpace(c.ROWTID) && (r.ROWTID == c.ROWTID || r.Id.ToString() == c.ROWTID))
                || (!string.IsNullOrWhiteSpace(c.ROWTypeCode)
                    && string.Equals(r.ROWTypeCode, c.ROWTypeCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(r.ROWTypeDtlCode, c.ROWTypeDtlCode ?? "", StringComparison.OrdinalIgnoreCase)));

            var dlName = dealerObj?.DealerName ?? (c.DealerCode ?? "");

            // Quy tắc 1:1 FrmWarrantyReportHTCSearch.cs:420-428: ApprovedDateView CHỈ có giá trị khi WarrantyStatus == ACCE
            var approvedDateView = string.Equals(c.WarrantyStatus, "ACCE", StringComparison.OrdinalIgnoreCase)
                ? (c.ApprovedDate?.ToString("yyyy-MM-dd") ?? "")
                : "";

            var hmcStatus = string.IsNullOrWhiteSpace(c.HMCApiStatus) ? "P" : c.HMCApiStatus.Trim().ToUpperInvariant();
            var hmcStatusName = hmcStatus switch
            {
                "P" => "Chưa gửi",
                "A" => "Đã gửi thành công",
                "R" => "Gửi Không thành công",
                _ => hmcStatus
            };

            var partErr = string.IsNullOrWhiteSpace(c.PartIDError)
                ? (c.PartCode ?? "")
                : (partByIdOrCode.FirstOrDefault(p => p.PartID == c.PartIDError || p.Id.ToString() == c.PartIDError || p.PartCode == c.PartIDError)?.PartCode ?? c.PartIDError);
            var cvcSvc = svcList.FirstOrDefault(s => string.Equals(s.ROWSerType, "CVC", StringComparison.OrdinalIgnoreCase));
            var serCodeCvc = cvcSvc?.SerCode ?? "";
            var bulletinNoCvc = cvcSvc?.BulletinID is long bid && bulletinsById.TryGetValue(bid, out var bno) ? bno : "";
            var ptcPart = partList.FirstOrDefault(p => string.Equals(p.RowPartType, "PTC", StringComparison.OrdinalIgnoreCase));
            var partCodePtc = ptcPart?.PartCode ?? "";

            var startDt = c.StartDate ?? ro?.StartDate;
            var finishDt = c.FinishedDate ?? ro?.FinishedDate;
            var warrRegDt = c.WarrantyRegistrationDate ?? ro?.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate;

            result.Add(new WarrantySearchRowProjection(
                ROWID: c.Id,
                ROWNo: c.ROWNo,
                HTCROWNo: BuildHtcRowNo(c),
                RONo: c.RONo ?? "",
                DealerCode: c.DealerCode ?? "",
                DealerName: dlName,
                WarrantyStaffInCharge: staff,
                ROWTID: c.ROWTID ?? rt?.ROWTID ?? "",
                ROWTypeCode: c.ROWTypeCode ?? rt?.ROWTypeCode ?? "",
                ROWTypeName: rt?.ROWTypeName ?? c.ROWTypeCode ?? "",
                ROWTypeDtlCode: c.ROWTypeDtlCode ?? rt?.ROWTypeDtlCode ?? "",
                ROWTypeDtlName: rt?.ROWTypeDtlName ?? c.ROWTypeDtlCode ?? "",
                FrameNo: vin,
                PlateNo: plate,
                CusName: customerName,
                CreatedDate: c.CreatedAt.ToString("yyyy-MM-dd"),
                CusRequest: FirstNonEmpty(c.CusRequest, ro?.CusRequest),
                CarStatus: FirstNonEmpty(c.CarStatus, ro?.CarStatus),
                NaturalCode: c.NaturalCode ?? "",
                CauseCode: c.CauseCode ?? "",
                ApprovedDateView: approvedDateView,
                WarrantyStatus: c.WarrantyStatus,
                WarrantyStatusText: ServiceModuleConst.GetWarrantyStatusText(c.WarrantyStatus),
                HMCApiStatus: hmcStatus,
                HMCApiStatusName: hmcStatusName,
                ClmRcptNo: c.ClmRcptNo ?? "",
                PartCodeError: partErr,
                SerCodeCVC: serCodeCvc,
                BulletinNoCVC: bulletinNoCvc,
                PartCodePTC: partCodePtc,
                TotalAmount: totalAmount,
                Km: FirstNonEmpty(c.Km, ro?.Km),
                StartDate: startDt?.ToString("yyyy-MM-dd") ?? "",
                FinishedDate: finishDt?.ToString("yyyy-MM-dd") ?? "",
                WarrantyRegistrationDate: warrRegDt?.ToString("yyyy-MM-dd") ?? "",
                IsCkd: ServiceModuleConst.IsCkdVin(vin),
                IsHtmv: ServiceModuleConst.IsHtmvVin(vin)
            ));
        }

        return result;
    }

    private static async Task<string> ResolveClaimVinAsync(AppDbContext db, Guid orgId, ServiceWarrantyClaim claim)
    {
        if (!string.IsNullOrWhiteSpace(claim.Vin)) return claim.Vin.Trim();
        if (!string.IsNullOrWhiteSpace(claim.RONo))
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == orgId && r.RONo == claim.RONo);
            if (!string.IsNullOrWhiteSpace(ro?.Vin)) return ro.Vin!.Trim();
        }
        if (!string.IsNullOrWhiteSpace(claim.CarID))
        {
            var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == orgId && c.CarID == claim.CarID);
            if (!string.IsNullOrWhiteSpace(car?.FrameNo)) return car.FrameNo.Trim();
        }
        return "";
    }

    private static async Task<object> BuildWarrantyViewPayloadAsync(AppDbContext db, Guid orgId, ServiceWarrantyClaim claim, string viewScope)
    {
        var ro = string.IsNullOrWhiteSpace(claim.RONo)
            ? null
            : await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == orgId && r.RONo == claim.RONo);

        var cars = await db.ServiceCars.Where(c => c.OrgId == orgId).AsNoTracking().ToListAsync();
        var car = FindCarForClaim(cars, claim, ro);

        var dealer = string.IsNullOrWhiteSpace(claim.DealerCode)
            ? null
            : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == orgId && d.DealerCode == claim.DealerCode);

        var creatorCode = FirstNonEmpty(claim.CreatedBy, claim.Creator);
        var creatorUser = string.IsNullOrWhiteSpace(creatorCode)
            ? null
            : await db.SysUsers.FirstOrDefaultAsync(u => u.OrgId == orgId && u.UserCode == creatorCode);

        var rowType = await db.ROWarrantyTypes.FirstOrDefaultAsync(r =>
            r.OrgId == orgId &&
            ((!string.IsNullOrWhiteSpace(claim.ROWTID) && (r.ROWTID == claim.ROWTID || r.Id.ToString() == claim.ROWTID))
             || (!string.IsNullOrWhiteSpace(claim.ROWTypeCode) && r.ROWTypeCode == claim.ROWTypeCode && r.ROWTypeDtlCode == (claim.ROWTypeDtlCode ?? ""))));

        var vin = FirstNonEmpty(claim.Vin, ro?.Vin, car?.FrameNo);

        // Bản tin kỹ thuật áp dụng theo VIN (FrmWarrantyReportHTCView_CKD.cs:208-210)
        var vinBulletinNos = string.IsNullOrWhiteSpace(vin)
            ? new List<string>()
            : await db.BulletinVins
                .Where(bv => bv.OrgId == orgId && bv.VinNo == vin)
                .Select(bv => bv.BulletinNo)
                .Distinct()
                .ToListAsync();

        var bulletins = await db.Bulletins
            .Where(b => b.OrgId == orgId && b.FlagActive == "1"
                && (vinBulletinNos.Count == 0 || vinBulletinNos.Contains(b.BulletinNo)))
            .OrderBy(b => b.BulletinNo)
            .Select(b => new { bulletinID = b.Id, bulletinNo = b.BulletinNo, bulletinNoHMC = b.BulletinNoHMC ?? "", remark = b.Remark ?? "" })
            .ToListAsync();
        var bltMap = bulletins.ToDictionary(b => b.bulletinID, b => b.bulletinNo);

        // ServiceItems (1:1 FrmWarrantyReportHTCView_CKD.iniDB_ROServiceItems + SetGridCheckBox)
        var svcRows = await db.WarrantyClaimServiceItems
            .Where(s => s.OrgId == orgId && s.ClaimId == claim.Id)
            .OrderBy(s => s.Id)
            .AsNoTracking().ToListAsync();

        var serviceItems = svcRows.Select((s, idx) =>
        {
            var (beforeVat, afterVat) = ServiceModuleConst.CalcWarrantyServiceAmount(s.Factor, s.Price, s.VAT, s.ActManHour, s.StdManHour);
            var isChecked = string.Equals(s.WarrantyStatus, "ACCE", StringComparison.OrdinalIgnoreCase);
            return new
            {
                index = idx + 1,
                itemID = s.Id,
                check = isChecked ? "1" : "0",
                serID = s.SerID,
                serCode = s.SerCode ?? s.SerID,
                serName = s.SerName ?? "",
                stdManHour = s.StdManHour ?? s.Factor ?? 0m,
                actManHour = s.ActManHour ?? s.Factor ?? 0m,
                factor = s.Factor ?? 0m,
                price = s.Price ?? 0m,
                vat = s.VAT ?? 0m,
                amountBeforeVat = beforeVat,
                amount = afterVat,
                bulletinID = s.BulletinID ?? 0L,
                bulletinNo = s.BulletinID.HasValue && bltMap.TryGetValue(s.BulletinID.Value, out var bn) ? bn : "",
                rowSerType = s.ROWSerType,
                warrantyStatus = s.WarrantyStatus ?? "",
                warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(s.WarrantyStatus),
                note = s.Note ?? "",
                approvedDate = s.ApprovedDate?.ToString("yyyy-MM-dd") ?? "",
                approvedBy = s.ApprovedBy ?? ""
            };
        }).ToList();

        // PartItems (1:1 FrmWarrantyReportHTCView_CKD.iniDB_ROPartItems + SetGridCheckBox)
        var partRows = await db.WarrantyClaimPartItems
            .Where(p => p.OrgId == orgId && p.ClaimId == claim.Id)
            .OrderBy(p => p.Id)
            .AsNoTracking().ToListAsync();

        var partCodes = partRows.Select(p => p.PartCode).Distinct().ToList();
        var mstParts = partCodes.Count == 0
            ? new Dictionary<string, ServicePart>(StringComparer.OrdinalIgnoreCase)
            : (await db.ServiceParts.Where(mp => mp.OrgId == orgId && partCodes.Contains(mp.PartCode)).ToListAsync())
                .GroupBy(mp => mp.PartCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.First(), StringComparer.OrdinalIgnoreCase);

        var partItems = partRows.Select((p, idx) =>
        {
            var (beforeVat, afterVat) = ServiceModuleConst.CalcWarrantyPartAmount(p.Factor, p.Price, p.Quantity, p.Vat);
            var isChecked = string.Equals(p.WarrantyStatus, "ACCE", StringComparison.OrdinalIgnoreCase);
            var mp = mstParts.TryGetValue(p.PartCode, out var mpObj) ? mpObj : null;
            return new
            {
                index = idx + 1,
                itemID = p.Id,
                check = isChecked ? "1" : "0",
                partID = p.PartID ?? mp?.PartID ?? p.PartCode,
                partCode = p.PartCode,
                vieName = FirstNonEmpty(p.PartName, mp?.PartName, p.PartCode),
                unit = mp?.Unit ?? "Cái",
                need = p.Quantity,
                quantity = p.Quantity,
                factor = p.Factor,
                price = p.Price,
                vat = p.Vat,
                amountBeforeVat = beforeVat,
                amount = afterVat,
                rowPartType = p.RowPartType,
                partOrderType = p.PartOrderType,
                partOrderNo = p.PartOrderNo ?? "",
                flagMainPart = p.FlagMainPart ?? "0",
                warrantyStatus = p.WarrantyStatus ?? "",
                warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(p.WarrantyStatus),
                note = p.Note ?? "",
                approvedDate = p.ApprovedDate?.ToString("yyyy-MM-dd") ?? "",
                approvedBy = p.ApprovedBy ?? ""
            };
        }).ToList();

        // Nhật ký chuyển trạng thái (1:1 BizCarSv.WarrantyReport.cs:13841: CurrentStatus <> 'PEND')
        var txMain = await db.WarrantyClaimTransactions
            .Where(x => x.OrgId == orgId && x.ClaimId == claim.Id && x.CurrentStatus != "PEND")
            .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id)
            .AsNoTracking().ToListAsync();

        var txTwin = await db.ServiceWarrantyClaimTransactions
            .Where(x => x.OrgId == orgId && x.ClaimId == claim.Id && x.CurrentStatus != "PEND")
            .OrderByDescending(x => x.CreatedDate).ThenByDescending(x => x.Id)
            .ToListAsync();

        var transactions = txMain.Select(x => new
        {
            rowrTransactionID = x.Id,
            rowNo = claim.ROWNo,
            rowId = claim.Id,
            creator = FirstNonEmpty(x.Creator, x.CreatedBy),
            createdDate = x.CreatedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
            currentStatus = x.CurrentStatus ?? "",
            currentStatusText = ServiceModuleConst.GetWarrantyStatusText(x.CurrentStatus),
            note = x.Note ?? ""
        }).Concat(txTwin.Select(x => new
        {
            rowrTransactionID = x.Id,
            rowNo = claim.ROWNo,
            rowId = claim.Id,
            creator = FirstNonEmpty(x.Creator, x.CreatedBy),
            createdDate = x.CreatedDate.ToString("yyyy-MM-dd HH:mm"),
            currentStatus = x.CurrentStatus,
            currentStatusText = ServiceModuleConst.GetWarrantyStatusText(x.CurrentStatus),
            note = x.Note ?? ""
        })).ToList();

        // Ảnh đính kèm hiện tượng (ImageNatural) & nguyên nhân (ImageCause) — btnAttachmentType_Click / btnAttachmentCause_Click
        var roNoForAttach = FirstNonEmpty(claim.RONo, ro?.RONo);
        var attachments = string.IsNullOrWhiteSpace(roNoForAttach)
            ? new List<RoAttachment>()
            : await db.RoAttachments.Where(a => a.OrgId == orgId && a.RONo == roNoForAttach).OrderBy(a => a.Id).AsNoTracking().ToListAsync();

        var attachmentsNatural = attachments
            .Where(a => string.IsNullOrWhiteSpace(a.AttachmentType)
                || a.AttachmentType.Contains("NATURAL", StringComparison.OrdinalIgnoreCase)
                || a.AttachmentType == "1")
            .Select(a => new { id = a.Id, imageName = a.ImageName, imagePath = a.ImagePath ?? "", attachmentType = a.AttachmentType ?? "ImageNatural", rowptCode = a.ROWPTCode ?? "", remark = a.Remark ?? "", flagHMC = a.FlagHMC ?? "0" })
            .ToList();

        var attachmentsCause = attachments
            .Where(a => !string.IsNullOrWhiteSpace(a.AttachmentType)
                && (a.AttachmentType.Contains("CAUSE", StringComparison.OrdinalIgnoreCase) || a.AttachmentType == "2"))
            .Select(a => new { id = a.Id, imageName = a.ImageName, imagePath = a.ImagePath ?? "", attachmentType = a.AttachmentType ?? "ImageCause", rowptCode = a.ROWPTCode ?? "", remark = a.Remark ?? "", flagHMC = a.FlagHMC ?? "0" })
            .ToList();

        var sumServiceBeforeVat = serviceItems.Sum(x => x.amountBeforeVat);
        var sumServiceAfterVat = serviceItems.Sum(x => x.amount);
        var sumPartBeforeVat = partItems.Sum(x => x.amountBeforeVat);
        var sumPartAfterVat = partItems.Sum(x => x.amount);
        var sumAllAfterVat = Math.Round(sumServiceAfterVat + sumPartAfterVat, 2, MidpointRounding.AwayFromZero);

        var startDt = claim.StartDate ?? ro?.StartDate;
        var finishDt = claim.FinishedDate ?? ro?.FinishedDate;
        var warrRegDt = claim.WarrantyRegistrationDate ?? ro?.WarrantyRegistrationDate ?? car?.WarrantyRegistrationDate;
        var rawRoNo = claim.RONo ?? "";
        var roNoDisplay = string.IsNullOrWhiteSpace(rawRoNo)
            ? ""
            : (rawRoNo.StartsWith("LS-", StringComparison.OrdinalIgnoreCase) ? rawRoNo : $"LS-{rawRoNo}");

        return new
        {
            scope = viewScope,
            header = new
            {
                rowId = claim.Id,
                roId = claim.ROID ?? ro?.Id.ToString() ?? "",
                rowNo = claim.ROWNo,
                htcRowNo = BuildHtcRowNo(claim),
                roNo = rawRoNo,
                roNoDisplay, // Nguồn FrmWarrantyReportHTCView_CKD.cs:475 & _HTMV.cs:473: "LS-" + RONo
                dealerCode = claim.DealerCode ?? "",
                dealerName = dealer?.DealerName ?? claim.DealerCode ?? "",
                frameNo = vin,
                plateNo = FirstNonEmpty(claim.PlateNo, ro?.LicensePlate, car?.PlateNo),
                modelName = FirstNonEmpty(ro?.TrademarkNameModel, car?.ModelCode, claim.ModelID),
                cusName = FirstNonEmpty(claim.CusName, ro?.CusName, car?.CusName),
                cusAddress = FirstNonEmpty(claim.CusAddress, ro?.CusAddress),
                cusTel = FirstNonEmpty(claim.CusTel, ro?.CusTel, car?.CusMobile),
                km = FirstNonEmpty(claim.Km, ro?.Km),
                warrantyRegistrationDate = warrRegDt?.ToString("yyyy-MM-dd") ?? "",
                startDate = startDt?.ToString("yyyy-MM-dd") ?? "",
                finishedDate = finishDt?.ToString("yyyy-MM-dd") ?? "",
                createdDate = claim.CreatedAt.ToString("yyyy-MM-dd"),
                approvedDate = claim.WarrantyStatus == "ACCE" ? (claim.ApprovedDate?.ToString("yyyy-MM-dd") ?? "") : "",
                approvedBy = claim.ApprovedBy ?? "",
                cusRequest = FirstNonEmpty(claim.CusRequest, ro?.CusRequest),
                carStatus = FirstNonEmpty(claim.CarStatus, ro?.CarStatus),
                naturalCode = claim.NaturalCode ?? "",
                causeCode = claim.CauseCode ?? "",
                rowTypeCode = claim.ROWTypeCode ?? rowType?.ROWTypeCode ?? "",
                rowTypeName = rowType?.ROWTypeName ?? claim.ROWTypeCode ?? "",
                rowTypeDtlCode = claim.ROWTypeDtlCode ?? rowType?.ROWTypeDtlCode ?? "",
                rowTypeDtlName = rowType?.ROWTypeDtlName ?? claim.ROWTypeDtlCode ?? "",
                warrantyStatus = claim.WarrantyStatus,
                warrantyStatusText = ServiceModuleConst.GetWarrantyStatusText(claim.WarrantyStatus),
                htcNote = claim.HtcNote ?? "",
                note = claim.Note ?? "",
                isCkd = ServiceModuleConst.IsCkdVin(vin),
                isHtmv = ServiceModuleConst.IsHtmvVin(vin)
            },
            user = new
            {
                userCode = creatorUser?.UserCode ?? creatorCode,
                userName = FirstNonEmpty(creatorUser?.UserName, creatorCode),
                userPhone = FirstNonEmpty(ro?.AdvisoryPhone, claim.CusTel)
            },
            serviceItems,
            partItems,
            transactions,
            attachmentsNatural,
            attachmentsCause,
            bulletins,
            totals = new
            {
                amountBeforeVatService = Math.Round(sumServiceBeforeVat, 2, MidpointRounding.AwayFromZero),
                amountAfterVatService = Math.Round(sumServiceAfterVat, 2, MidpointRounding.AwayFromZero),
                amountBeforeVatPart = Math.Round(sumPartBeforeVat, 2, MidpointRounding.AwayFromZero),
                amountAfterVatPart = Math.Round(sumPartAfterVat, 2, MidpointRounding.AwayFromZero),
                tongTienSauThue = sumAllAfterVat
            }
        };
    }

    private static ServiceCar? FindCarForClaim(List<ServiceCar> cars, ServiceWarrantyClaim claim, RepairOrder? ro)
    {
        if (!string.IsNullOrWhiteSpace(claim.CarID))
        {
            var byId = cars.FirstOrDefault(x => string.Equals(x.CarID, claim.CarID, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
        }
        var vin = FirstNonEmpty(claim.Vin, ro?.Vin);
        if (!string.IsNullOrWhiteSpace(vin))
        {
            var byVin = cars.FirstOrDefault(x => string.Equals(x.FrameNo, vin, StringComparison.OrdinalIgnoreCase));
            if (byVin is not null) return byVin;
        }
        return null;
    }

    private static async Task UpdateBulletinVinsForApprovedClaimAsync(
        AppDbContext db,
        Guid orgId,
        ServiceWarrantyClaim claim,
        List<WarrantyClaimServiceItem> svcItems,
        string who,
        DateTime now)
    {
        var bltIds = svcItems
            .Where(s => s.BulletinID.HasValue && s.BulletinID.Value > 0)
            .Select(s => s.BulletinID!.Value)
            .Distinct()
            .ToList();
        if (bltIds.Count == 0 || string.IsNullOrWhiteSpace(claim.Vin)) return;

        var bltNos = await db.Bulletins
            .Where(b => b.OrgId == orgId && bltIds.Contains(b.Id))
            .Select(b => b.BulletinNo)
            .ToListAsync();
        if (bltNos.Count == 0) return;

        var bvs = await db.BulletinVins
            .Where(bv => bv.OrgId == orgId && bltNos.Contains(bv.BulletinNo) && bv.VinNo == claim.Vin)
            .ToListAsync();
        foreach (var bv in bvs)
        {
            bv.Status = "F"; // TConst.Blt_Bulletin_Status.F — hoàn thành bản tin sau khi HTC duyệt BH
            bv.LogLUDateTime = now;
            bv.LogLUBy = who;
        }
    }

    private static string FirstNonEmpty(params string?[] vals)
    {
        foreach (var v in vals)
        {
            if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
        }
        return "";
    }
}

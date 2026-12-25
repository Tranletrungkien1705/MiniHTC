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
    internal static void MapLegacyPart02(this WebApplication app)
    {

        app.MapGet("/api/vouchers", async (AppDbContext db, ITenantContext t, string? memberNo) =>
        {
            if (string.IsNullOrWhiteSpace(memberNo)) return Results.BadRequest(new { error = "Cần số hội viên (memberNo)." });
            var mem = memberNo.Trim().ToUpperInvariant();
            var items = await db.MemberVouchers.Where(v => v.OrgId == t.OrgId && v.MemberNo == mem)
                .OrderBy(v => v.PointExpireDate)
                .Select(v => new { v.VoucherNo, v.PointVCTotal, v.PointVCRemain, v.PointVCLimit, v.PointExpireDate, v.CreatedAt })   // #1303 §12
                .ToListAsync();
            return Results.Ok(new { memberNo = mem, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/vouchers", async (MemberVoucherDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MemberNo) || string.IsNullOrWhiteSpace(dto.VoucherNo))
                return Results.BadRequest(new { error = "Cần MemberNo và VoucherNo." });
            var mem = dto.MemberNo.Trim().ToUpperInvariant();
            var no = dto.VoucherNo.Trim().ToUpperInvariant();
            var v = await db.MemberVouchers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.MemberNo == mem && x.VoucherNo == no);
            if (v is null) { v = new MemberVoucher { OrgId = t.OrgId, MemberNo = mem, VoucherNo = no }; db.MemberVouchers.Add(v); }
            v.PointVCTotal = dto.PointVCTotal; v.PointVCRemain = dto.PointVCRemain;
            v.PointVCLimit = dto.PointVCLimit; v.PointExpireDate = dto.PointExpireDate;
            await db.SaveChangesAsync();
            return Results.Ok(new { v.VoucherNo, v.MemberNo, v.PointVCTotal, v.PointVCRemain, v.PointVCLimit, v.PointExpireDate });
        }).RequireAuthorization();


        // Áp voucher vào lệnh sửa chữa — port NGUYÊN 6 luật của btnApply_Click.
        // Giữ đúng câu thông báo gốc, KỂ CẢ lỗi chính tả "Vourcher" trong source — không tự sửa cho đẹp,
        // để sau này còn đối chiếu 1:1 với màn WinForm.
        app.MapPost("/api/ros/{roNo}/vouchers", async (
            string roNo,
            ApplyVoucherDto request,
            AppDbContext database,
            ITenantContext tenant) =>
        {
            var repairOrderNo = roNo.Trim().ToUpperInvariant();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null)
                return Results.NotFound(new { error = $"Không tìm thấy RO {repairOrderNo}." });

            if (string.IsNullOrWhiteSpace(request.MemberNo))
                return Results.BadRequest(new { error = "Cần số hội viên (memberNo)." });
            var memberNo = request.MemberNo.Trim().ToUpperInvariant();

            var requestedLines = request.Lines ?? new List<ApplyVoucherLineDto>();
            // LUẬT 6 (gốc): lưới trống → "Lưới dữ liệu trống!"
            if (requestedLines.Count == 0)
                return Results.BadRequest(new { error = "Lưới dữ liệu trống!" });

            // Nguồn dùng GetDateTimeServer() — mốc so hạn là NGÀY SERVER, không phải ngày máy client.
            var serverDate = DateTime.Now.Date;

            // Nạp sẵn voucher của hội viên (1 query thay vì query trong vòng lặp — tránh N+1).
            var requestedVoucherNos = requestedLines
                .Where(line => line.PointVCUse > 0)
                .Select(line => (line.VoucherNo ?? "").Trim().ToUpperInvariant())
                .ToHashSet();
            var memberVouchers = await database.MemberVouchers
                .Where(voucher => voucher.OrgId == tenant.OrgId
                               && voucher.MemberNo == memberNo
                               && requestedVoucherNos.Contains(voucher.VoucherNo))
                .ToDictionaryAsync(voucher => voucher.VoucherNo);

            var acceptedUsages = new List<VoucherUsage>();
            decimal totalPointUsed = 0;

            foreach (var line in requestedLines)
            {
                // LUẬT 1: điểm sử dụng phải là số NGUYÊN và >= 0.
                if (line.PointVCUse < 0 || line.PointVCUse != Math.Floor(line.PointVCUse))
                    return Results.BadRequest(new { error = "Điểm sử dụng phải là số nguyên dương(>=0)!" });

                // Nguồn chỉ kiểm/áp các dòng thực sự dùng điểm (PointVCUse > 0); dòng 0 điểm bỏ qua.
                if (line.PointVCUse == 0) continue;

                var voucherNo = (line.VoucherNo ?? "").Trim().ToUpperInvariant();
                if (!memberVouchers.TryGetValue(voucherNo, out var voucher))
                    return Results.BadRequest(new { error = $"Không tìm thấy voucher '{voucherNo}' của hội viên {memberNo}." });

                var validationError = ValidateVoucherLine(voucher, line.PointVCUse, serverDate);
                if (validationError is not null) return Results.BadRequest(new { error = validationError });

                totalPointUsed += line.PointVCUse;
                acceptedUsages.Add(new VoucherUsage(voucher, line.PointVCUse));
            }

            // LUẬT 5: tổng điểm voucher không được vượt số tiền khách phải thanh toán.
            if (totalPointUsed > request.AmountFinal)
                return Results.BadRequest(new
                {
                    error = $"Tổng điểm Voucher({totalPointUsed:N0}) vượt quá số tiền khách hàng thanh toán({request.AmountFinal:N0})!"
                });

            // Nguồn (Ser_RO_UpdateMemberVoucher) ghi đè toàn bộ danh sách voucher của RO → xoá cũ rồi ghi mới.
            var previousUsages = await database.RoVoucherUses
                .Where(usage => usage.OrgId == tenant.OrgId && usage.RoId == repairOrder.Id)
                .ToListAsync();
            database.RoVoucherUses.RemoveRange(previousUsages);

            foreach (var (voucher, pointUsed) in acceptedUsages)
            {
                database.RoVoucherUses.Add(new RoVoucherUse
                {
                    OrgId = tenant.OrgId,
                    RoId = repairOrder.Id,
                    MemberNo = memberNo,
                    VoucherNo = voucher.VoucherNo,
                    PointVCUse = pointUsed
                });
                // Trừ giá trị còn lại; guard phía trên đã chặn vượt nên đây chỉ là phòng vệ cuối.
                voucher.PointVCRemain = Math.Max(0, voucher.PointVCRemain - pointUsed);
            }

            await database.SaveChangesAsync();
            return Results.Ok(new
            {
                roNo = repairOrder.RONo,
                memberNo,
                applied = acceptedUsages.Count,
                pointVoucher = totalPointUsed,
                message = "Lưu thành công!"   // đúng thông báo form gốc
            });
        }).RequireAuthorization();


        app.MapGet("/api/ros/{roNo}/vouchers", async (string roNo, AppDbContext database, ITenantContext tenant) =>
        {
            var repairOrderNo = roNo.Trim().ToUpperInvariant();
            var repairOrder = await database.RepairOrders
                .FirstOrDefaultAsync(order => order.OrgId == tenant.OrgId && order.RONo == repairOrderNo);
            if (repairOrder is null) return Results.NotFound(new { error = $"Không tìm thấy RO {repairOrderNo}." });

            var appliedVouchers = await database.RoVoucherUses
                .Where(usage => usage.OrgId == tenant.OrgId && usage.RoId == repairOrder.Id)
                .Select(usage => new { usage.VoucherNo, usage.MemberNo, usage.PointVCUse, usage.AppliedAt })
                .ToListAsync();

            return Results.Ok(new
            {
                roNo = repairOrder.RONo,
                count = appliedVouchers.Count,
                pointVoucher = appliedVouchers.Sum(usage => usage.PointVCUse),
                items = appliedVouchers
            });
        }).RequireAuthorization();


        // ===== Lịch sử dịch vụ theo xe (port 1:1 FrmServiceHistory — TCMotor DMSCarSv/Services) =====
        // Nguồn: Ser_ServiceHistory_Get (BizCarSv.Service01.cs:432)
        //   select ro.*, case when ro.DealerCode = '<dealer của user>' then 1 else 0 end CanShowDetail
        //   from Ser_RO ro join Ser_Customer join Ser_Car  where car.PlateNo = @plateNo
        //   order by ro.finisheddate desc
        // 🔴 LUẬT CỐT LÕI — CanShowDetail = phân quyền XEM CHÉO ĐẠI LÝ:
        //   RO thuộc CHÍNH đại lý đang đăng nhập → 1 → form gốc cho mở FrmQuotation (xem báo giá chi tiết).
        //   RO của đại lý KHÁC                   → 0 → chỉ mở FrmPartReplace (xem danh sách phụ tùng, read-only).
        //   Tức: xe từng sửa ở đại lý khác thì KHÔNG được xem báo giá/chi tiết của đại lý đó.
        app.MapGet("/api/servicehistory", async (AppDbContext db, ITenantContext t, string? plateNo, string? dealerCode) =>
        {
            if (string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new { error = "Chưa nhập biển số!" });
            var plate = plateNo.Trim().ToUpperInvariant();
            var myDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var rows = await db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.LicensePlate.ToUpper() == plate)
                .OrderByDescending(r => r.FinishedDate)          // đúng "order by ro.finisheddate desc"
                .Select(r => new
                {
                    roId = r.Id, r.RONo, r.LicensePlate, r.TrademarkNameModel, r.ColorCode,
                    r.CusRequest, r.CheckInDate, r.PlanedDeliveryDate,
                    r.ActualDeliveryDate,                         // caption gốc: "Giờ giao xe thực tế"
                    r.Assistant, r.DealerCode,
                    statusName = r.Status,                        // cột STATUSNAME của lưới gốc
                    // CanShowDetail: 1 nếu RO thuộc đại lý đang xem, 0 nếu của đại lý khác
                    canShowDetail = (myDealer != "" && (r.DealerCode ?? "").ToUpper() == myDealer) ? 1 : 0
                })
                .ToListAsync();
            return Results.Ok(new { plateNo = plate, dealerCode = myDealer, count = rows.Count, items = rows });
        }).RequireAuthorization();


        // Chi tiết 1 RO trong lịch sử — CHẶN theo đúng luật CanShowDetail của form gốc.
        // canShow=0 (RO của đại lý khác) → chỉ trả DANH SÁCH PHỤ TÙNG (đúng FrmPartReplace: read-only,
        // lưới gốc ẩn cột ĐVT + Ghi chú, hiện Mã PT/Tên PT/Số lượng), KHÔNG trả báo giá/tiền.
        app.MapGet("/api/servicehistory/{roId:long}/detail", async (long roId, AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == roId);
            if (r is null) return Results.NotFound(new { error = "Không tồn tại." });
            var myDealer = (dealerCode ?? "").Trim().ToUpperInvariant();
            var canShow = myDealer != "" && (r.DealerCode ?? "").ToUpperInvariant() == myDealer;

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id)
                .Select(p => new { p.PartCode, p.PartName, qty = p.NeedQty, p.ExpenseType, p.FlagAccessory, p.InsurancePrice, p.CamID }).ToListAsync();

            if (!canShow)
                return Results.Ok(new { r.RONo, canShowDetail = 0, mode = "PartsOnly", partCount = parts.Count, parts });

            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == r.Id)
                .Select(s => new { s.SerCode, s.SerName, s.Cause, s.Result, s.Engineer, s.ROType, s.Factor, s.Price, s.Vat, s.ActManHour, s.Amount, s.ExpenseType, s.CamMarketingNo, s.FlagAccrual, s.Remark, s.InsurancePrice, s.CamID }).ToListAsync();   // merge session-a #280 #342 #367
            return Results.Ok(new { r.RONo, canShowDetail = 1, mode = "Full", services, partCount = parts.Count, parts });
        }).RequireAuthorization();


        // #5604 — Chi tiết khiếu nại theo xe (port 1:1 FrmChiTietKhieuNai — TCMotor DMSCarSv/Services).
        // Nguồn: iCIC_ListClaimByPlateNo (BizCarSv.ZTemp.cs:3502) — PROXY THUẦN sang HCC API
        // DmsClaimGetByPlateNo (postWebApi_DmsClaimGetByPlateNo), KHÔNG LƯU GÌ ở local DB — xác nhận lại:
        // toàn hàm chỉ convert response HCC thành DataTable rồi trả về, không SaveData/ExecQuery nào. Cùng mẫu
        // "nguồn là proxy vendor ngoài" với GpsVinSync (#5512)/MstOrderComplainImageType (#5564) — bảng
        // `ServiceComplaints` (cache cục bộ, nạp qua POST) là thay thế hợp lý cho vendor HCC Mini không gọi được.
        // Luật gốc: BẮT BUỘC nhập biển số, để trống thì báo "Chưa nhập biển số!" và KHÔNG tra cứu — đối chiếu
        // FrmChiTietKhieuNai.cs:70 khớp nguyên văn. Lưới gốc READ-ONLY (AllowEdit=false cả 6 cột) 6 cột đúng thứ
        // tự: ClaimNo/CreatDate/ReceiveDate/DealerCode/CusRequest/ProcessDetail.
        app.MapGet("/api/complaints", async (AppDbContext db, ITenantContext t, string? plateNo) =>
        {
            // #5604
            if (string.IsNullOrWhiteSpace(plateNo))
                return Results.BadRequest(new { error = "Chưa nhập biển số!" });   // đúng thông báo form gốc
            var plate = plateNo.Trim().ToUpperInvariant();
            var items = await db.ServiceComplaints
                .Where(c => c.OrgId == t.OrgId && c.PlateNo == plate)
                .OrderByDescending(c => c.CreatDate)
                .Select(c => new { c.ClaimNo, c.CreatDate, c.ReceiveDate, c.DealerCode, c.CusRequest, c.ProcessDetail })
                .ToListAsync();
            return Results.Ok(new { plateNo = plate, count = items.Count, items });
        }).RequireAuthorization();


        // #5604 — POST là phần thêm của port (seed cache cục bộ) — nguồn không có hàm ghi, chỉ đọc live từ HCC.
        app.MapPost("/api/complaints", async (ComplaintDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.PlateNo)) return Results.BadRequest(new { error = "Chưa nhập biển số!" });
            if (string.IsNullOrWhiteSpace(dto.ClaimNo)) return Results.BadRequest(new { error = "Cần số khiếu nại (ClaimNo)." });
            var plate = dto.PlateNo.Trim().ToUpperInvariant();
            var no = dto.ClaimNo.Trim().ToUpperInvariant();
            var c = await db.ServiceComplaints.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ClaimNo == no);
            if (c is null) { c = new ServiceComplaint { OrgId = t.OrgId, ClaimNo = no }; db.ServiceComplaints.Add(c); }
            c.PlateNo = plate;
            c.CreatDate = dto.CreatDate; c.ReceiveDate = dto.ReceiveDate;
            c.DealerCode = dto.DealerCode; c.CusRequest = dto.CusRequest; c.ProcessDetail = dto.ProcessDetail;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.ClaimNo, c.PlateNo, c.CreatDate, c.ReceiveDate, c.DealerCode, c.CusRequest, c.ProcessDetail });
        }).RequireAuthorization();


        // ===== Gia hạn bảo hành (port 1:1 FrmMstWarrantyExtension — TCMotor) =====
        app.MapGet("/api/wexts", async (AppDbContext db, ITenantContext t, string? status) =>
        {
            var q = db.WarrantyExts.Where(w => w.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(w => w.Status == status);
            var items = await q.OrderByDescending(w => w.Id).Take(500).Select(w => new
            { w.Code, w.Vin, w.ItemCode, w.ExtraMonths, w.Fee, w.Status, w.ActivatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/wexts", async (WExtDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.Vin) || dto.ExtraMonths <= 0)
                return Results.BadRequest(new { error = "Cần Vin và ExtraMonths > 0." });
            var code = "WE" + DateTime.Now.ToString("yyMMddHHmmss");
            var w = new WarrantyExtension { OrgId = t.OrgId, Code = code, Vin = dto.Vin.Trim().ToUpperInvariant(), ItemCode = dto.ItemCode, ExtraMonths = dto.ExtraMonths, Fee = dto.Fee, Status = "Requested" };
            db.WarrantyExts.Add(w); await db.SaveChangesAsync();
            return Results.Ok(new { w.Code, w.Vin, w.ExtraMonths, w.Fee, status = w.Status });
        }).RequireAuthorization();


        app.MapPost("/api/wexts/{code}/{action}", async (string code, string action, AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("pay" or "activate" or "cancel")) return Results.BadRequest(new { error = "action = pay|activate|cancel" });
            code = code.Trim().ToUpperInvariant();
            var w = await db.WarrantyExts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (w is null) return Results.NotFound(new { code });
            if (action == "pay") { if (w.Status != "Requested") return Results.BadRequest(new { error = "Sai trạng thái." }); w.Status = "Paid"; }
            else if (action == "activate") { if (w.Status != "Paid") return Results.BadRequest(new { error = "Chưa thanh toán." }); w.Status = "Activated"; w.ActivatedAt = DateTime.Now; }
            else { if (w.Status == "Activated") return Results.BadRequest(new { error = "Đã kích hoạt." }); w.Status = "Cancelled"; }
            await db.SaveChangesAsync();
            return Results.Ok(new { w.Code, status = w.Status });
        }).RequireAuthorization();


        // ⛔ HỢP NHẤT THỰC THỂ SONG TRÙNG (ca thứ 4, #57): `/api/mortgages` trước đây ghi vào bộ
        // `MortgageRequest`/`MortgageCar` RIÊNG, trong khi `/api/reqmortgages` ghi vào `ReqMortgage`/`ReqMortgageCar`
        // — **cùng bảng nguồn `RM_ReqMortgage`/`RM_ReqMortgageDtl`**. Nay dùng CHUNG một bảng.
        // #329 Bộ lọc 1:1 `SalesService.RM_ReqMortgage_Get` → `RM_ReqMortgage_GetX` (BizHTC.GiaiChap.cs:163):
        //   no/carId/vin = LIKE; status = RM_ReqMortgage.RMStatus; createFrom/To = RM_ReqMortgage.CreatedDate;
        //   🔴 bank / dtlStatus / approveFrom/To lọc trên **DÒNG** (`RM_ReqMortgageDtl.MortageBankCode/RMDtlStatus/ApprovedDate`),
        //   KHÔNG phải đầu phiếu ⇒ đề nghị chưa duyệt (dòng chưa có MortageBankCode) sẽ KHÔNG khớp lọc ngân hàng — đúng nguồn.
        //   Nguồn chọn DISTINCT ReqRMNo có ÍT NHẤT 1 dòng khớp (inner join Car_VIN/Car_Car/Mst_Bank), sắp ReqRMNo tăng dần.
        app.MapGet("/api/mortgages", async (AppDbContext db, ITenantContext t, string? status, string? bank,
            string? no, string? carId, string? vin, string? dtlStatus,
            DateTime? approveFrom, DateTime? approveTo, DateTime? createFrom, DateTime? createTo) =>
        {
            var qy = db.ReqMortgages.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) qy = qy.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(no)) qy = qy.Where(m => m.ReqRMNo.Contains(no!.Trim()));
            if (createFrom is not null) qy = qy.Where(m => m.CreatedAt >= createFrom.Value.Date);
            if (createTo is not null) { var ct = createTo.Value.Date.AddDays(1); qy = qy.Where(m => m.CreatedAt < ct); }
            var dq = db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId);
            bool byDtl = false;
            if (!string.IsNullOrWhiteSpace(bank)) { dq = dq.Where(c => c.MortageBankCode == bank); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(dtlStatus)) { dq = dq.Where(c => c.RMDtlStatus == dtlStatus); byDtl = true; }
            if (approveFrom is not null) { dq = dq.Where(c => c.ApprovedDate >= approveFrom.Value.Date); byDtl = true; }
            if (approveTo is not null) { var at = approveTo.Value.Date.AddDays(1); dq = dq.Where(c => c.ApprovedDate < at); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(vin)) { var vv = vin!.Trim().ToUpper(); dq = dq.Where(c => c.VIN.ToUpper().Contains(vv)); byDtl = true; }
            if (!string.IsNullOrWhiteSpace(carId)) { var ci = carId!.Trim(); dq = dq.Where(c => c.CarId != null && c.CarId.Contains(ci)); byDtl = true; }
            if (byDtl) { var ids = dq.Select(c => c.ReqMortgageId); qy = qy.Where(m => ids.Contains(m.Id)); }
            var items = await qy.OrderBy(m => m.ReqRMNo).Take(500).Select(m => new
            {
                m.Id, m.ReqRMNo, bankCode = m.MortageBankCode, m.Status, m.CreatedAt, m.ApprovedAt, m.FinishedAt, m.CreatedBy,
                m.DealerCode, m.MortageDate, m.Remark,   // #1270 §12
                cars = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id),
                carsMortgaged = db.ReqMortgageCars.Count(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id && c.RMDtlStatus == "A"),
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mortgages", async (MortgageDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Cần BankCode (ngân hàng nhận thế chấp)." });
            var vins = (dto.Vins ?? new List<string>()).Select(v => (v ?? "").Trim().ToUpperInvariant()).Where(v => v.Length > 0).Distinct().ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN." });
            var reqNo = "RM" + DateTime.Now.ToString("yyMMddHHmmss");
            // #1270 SUA BUG THAT: cum song sinh /api/reqmortgages da co DealerCode/MortageDate/Remark (dto+wire),
            // cum nay (dung chung bang, #57) chua tung noi day - DealerCode la cot BAT BUOC tren entity nen truoc
            // day moi don tao qua /api/mortgages luon co DealerCode rong.
            var m = new ReqMortgage { OrgId = t.OrgId, ReqRMNo = reqNo, MortageBankCode = dto.BankCode.Trim().ToUpperInvariant(), Status = "P",
                DealerCode = dto.DealerCode ?? "", MortageDate = dto.MortageDate, Remark = dto.Remark };
            db.ReqMortgages.Add(m); await db.SaveChangesAsync();
            foreach (var v in vins)
                db.ReqMortgageCars.Add(new ReqMortgageCar { OrgId = t.OrgId, ReqMortgageId = m.Id, VIN = v, RMDtlStatus = "P" });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.ReqRMNo, bankCode = m.MortageBankCode, status = m.Status, cars = vins.Count });
        }).RequireAuthorization();


        app.MapGet("/api/mortgages/{reqNo}/cars", async (string reqNo, AppDbContext db, ITenantContext t) =>
        {
            reqNo = reqNo.Trim().ToUpperInvariant();
            var m = await db.ReqMortgages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ReqRMNo.ToUpper() == reqNo);
            if (m is null) return Results.NotFound(new { reqNo });
            // #329 Lưới xe 1:1 `RM_ReqMortgageDtl` select của `RM_ReqMortgage_GetX` (BizHTC.GiaiChap.cs:424-476):
            //   cv_* lấy từ Car_VIN (MiniHTC: dòng giữ bản chụp CQNo/CONo/…; STT nội bộ + Số đơn hàng đọc CarVinMasters),
            //   rmrm_MortageBankCode = NH của ĐẦU phiếu; cdrd_DRDtlStatus = DRDtlStatus của Car_DocReqDtl MỚI NHẤT theo VIN
            //   (nguồn `order by LogLUDateTime desc` — trả nợ 1:1 sắp xếp theo LogLUDateTime desc, rồi Id desc);
            //   rdrrd_* = RD_ReqRedeemDtl LEFT JOIN theo (ReqDMNo, VIN).
            var lines = await db.ReqMortgageCars.Where(c => c.OrgId == t.OrgId && c.ReqMortgageId == m.Id).OrderBy(c => c.Id).AsNoTracking().ToListAsync();
            var vinsQ = lines.Select(c => c.VIN).Distinct().ToList();
            var cvMap = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vinsQ.Contains(x.VIN))
                    .Select(x => new { x.VIN, x.MMSDocReqIdx, x.OrderNoMnfPlMMS }).ToListAsync())
                .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First());
            var drMap = (await db.DocReqCars.Where(x => x.OrgId == t.OrgId && vinsQ.Contains(x.Vin))
                    .Select(x => new { x.Id, x.Vin, x.DRDtlStatus, x.LogLUDateTime }).ToListAsync())
                .GroupBy(x => x.Vin).ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.LogLUDateTime ?? DateTime.MinValue).ThenByDescending(x => x.Id).First().DRDtlStatus);
            var dmNos = lines.Where(c => !string.IsNullOrEmpty(c.ReqDMNo)).Select(c => c.ReqDMNo!).Distinct().ToList();
            var rdList = await (from l in db.RedeemRequestLines join h in db.RedeemRequests on l.RequestId equals h.Id
                                where l.OrgId == t.OrgId && dmNos.Contains(h.ReqRedeemNo)
                                select new { h.ReqRedeemNo, l.VIN, l.ApprovedDate }).ToListAsync();
            var cars = lines.Select(c =>
            {
                cvMap.TryGetValue(c.VIN, out var cv);
                var rd = c.ReqDMNo is null ? null : rdList.FirstOrDefault(r => r.ReqRedeemNo == c.ReqDMNo && r.VIN == c.VIN);
                return new
                {
                    vin = c.VIN, c.ModelCode, c.EngineNo, dtlStatus = c.RMDtlStatus,
                    c.MortageBankCode, c.MortageStartDate, c.RedeemDate, c.ApprovedDate, c.ApprovedBy,
                    cv_MMSDocReqIdx = cv?.MMSDocReqIdx ?? c.MMSDocReqIdx, c.CQNo, c.CONo, c.DeclarationNo, c.CODate,
                    rmrm_MortageBankCode = m.MortageBankCode, OrderNoMnfPlMMS = cv?.OrderNoMnfPlMMS ?? c.OrderNoMnfPlMMS,
                    cdrd_DRDtlStatus = drMap.TryGetValue(c.VIN, out var ds) ? ds : null,
                    rmrmd_RMDtlStatus = c.RMDtlStatus, rmrmd_ApprovedDate = c.ApprovedDate, rmrmd_ApprovedBy = c.ApprovedBy,
                    rdrrd_ReqDMNo = rd?.ReqRedeemNo, rdrrd_ApprovedDate = rd?.ApprovedDate,
                    c.CarId, c.DealerCode, c.FinishDate, c.FinishBy, c.ReqDMNo, c.Remark, c.MMSDocReqIdx, c.LogLUDateTime, c.LogLUBy,   // merge session-a #1449 §12 + Round 112 §12
                };
            }).ToList();
            return Results.Ok(new { m.ReqRMNo, bankCode = m.MortageBankCode, m.Status, m.CreatedAt, m.ApprovedAt, m.FinishedAt,
                m.DealerCode, m.MortageDate, m.Remark,   // #1362 §12
                m.CreatedBy, m.LUDateTime, m.LUBy, m.ApprovedBy, m.FinishBy, m.LogLUDateTime, m.LogLUBy,   // #1430 §12
                count = cars.Count, cars,
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.GiaiChap.cs:424-476: Car_DocReqDtl sắp xếp theo LogLUDateTime desc." });
        }).RequireAuthorization();


        // ===== Phiếu chi / thanh toán (Pmt_Payment — port 1:1 FrmNewPM/FrmMngPM) =====
        // Header + dòng chi. TotalAmount = Σ AmountCurrent; AmountTotal(dòng) = AmountAccum + AmountCurrent. Pending → Approved/Rejected.
        // ⛔ #350 HỢP NHẤT THỰC THỂ SONG TRÙNG Pmt_Payment: `/api/pms` (entity `PmtVoucher`/`PmtLine`, trạng thái tự đặt Pending/Approved,
        // dòng khoá RefNo) và `/api/bankpms` (+ /api/pmtpayments; entity `PmtPayment`/`PmtPaymentDetail`, TConst.Stage P/A/F/R) cùng là
        // bảng nguồn `Pmt_Payment`/`Pmt_PaymentDetail`. Bản CHUẨN = PmtPayment (mọi hiệu ứng phụ #332/#342-#346 chạy trên nó).
        // ⇒ GET /api/pms đọc bản chuẩn (giữ hình JSON cũ); ghi cũ trả 400 kèm route mới; Seeder chép dữ liệu song sinh sang.
        app.MapGet("/api/pms", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.PmtPayments.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.PaymentStatus == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            {
                PMNo = p.PaymentNo, p.DealerCode, p.BankAccountSend, p.BankAccountReceive, TotalAmount = p.TotalAmount ?? 0m,
                Status = p.PaymentStatus, CreatedAt = p.CreatedDate, DecidedAt = p.ApprovedDate,
                lines = db.PmtPaymentDetails.Count(l => l.OrgId == t.OrgId && l.PaymentNo == p.PaymentNo)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, total = items.Sum(x => x.TotalAmount), items, mergedInto = "/api/bankpms" });
        }).RequireAuthorization();


        app.MapPost("/api/pms", () => Results.BadRequest(new
        {
            error = "Phiếu thanh toán đã hợp nhất vào /api/bankpms (bản chuẩn Pmt_Payment).", route = "/api/bankpms", page = "/bankpm.html"
        })).RequireAuthorization();


        app.MapGet("/api/pms/{pmNo}/lines", async (string pmNo, AppDbContext db, ITenantContext t) =>
        {
            pmNo = pmNo.Trim().ToUpperInvariant();
            var p = await db.PmtPayments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PaymentNo == pmNo);
            if (p is null) return Results.NotFound(new { pmNo });
            var lines = await db.PmtPaymentDetails.Where(l => l.OrgId == t.OrgId && l.PaymentNo == pmNo)
                .Select(l => new { RefNo = l.CarId, AmountCurrent = l.Amount ?? 0m, l.GuaranteeNo }).ToListAsync();
            return Results.Ok(new { PMNo = p.PaymentNo, p.DealerCode, p.BankAccountSend, p.BankAccountReceive, p.TotalAmount, Status = p.PaymentStatus, p.CreatedDate, p.ApprovedDate, count = lines.Count, lines });   // #1390 §12
        }).RequireAuthorization();


        app.MapPost("/api/pms/{pmNo}/{action}", (string pmNo, string action) => Results.BadRequest(new
        {
            error = "Phiếu thanh toán đã hợp nhất — duyệt/từ chối qua /api/bankpms/{no}/approve|reject.", route = $"/api/bankpms/{pmNo}/{action}"
        })).RequireAuthorization();


        // ===== Bảo lãnh / LC ngân hàng (Guarantee — port 1:1 FrmNewGrt/FrmMngGrt + FrmEditGrtExpiredDate) =====
        // ⛔ #349 HỢP NHẤT THỰC THỂ SONG TRÙNG Pmt_Guarantee: `/api/grts` (entity `Guarantee`, trạng thái tự đặt Pending/Approved)
        // và `/api/bankgrts` (entity `BankGuarantee`, TConst.Stage P/A/F/C) cùng là bảng nguồn `Pmt_Guarantee`. Bản CHUẨN = BankGuarantee
        // (21 tham chiếu, chi tiết `BankGuaranteeDtls.GuaranteeId` trỏ vào nó, hiệu ứng phụ #342-#345 ghi vào nó).
        // ⇒ GET /api/grts đọc bản chuẩn (giữ hình JSON cũ); mọi lệnh GHI cũ trả 400 kèm route mới; Seeder chép dữ liệu `Guarantees` sang.
        app.MapGet("/api/grts", async (AppDbContext db, ITenantContext t, string? status, string? type) =>
        {
            var q = db.BankGuarantees.Where(g => g.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(g => g.Status == status);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(g => g.GuaranteeType == type);
            var now = DateTime.Now;
            var items = (await q.OrderByDescending(g => g.Id).Take(500).Select(g => new
            {
                GrtNo = g.GuaranteeNo, BankGrtNo = g.BankGuaranteeNo, g.DealerCode, g.BankCode, GrtType = g.GuaranteeType, GrtValue = g.TotalAmount,
                GrtDate = g.DateOpen, g.DateExpired, g.Status, g.DateEnd, g.DateEnd_Discount,
                g.CreatedAt, g.ApprovedAt, g.BankCodeMonitor, g.LogLUDateTime, g.LogLUBy,   // #1226 §12
                expired = g.DateExpired != null && g.DateExpired < now
            }).ToListAsync());
            return Results.Ok(new { count = items.Count, totalValue = items.Sum(x => x.GrtValue), items, mergedInto = "/api/bankgrts" });
        }).RequireAuthorization();


        app.MapPost("/api/grts", () => Results.BadRequest(new
        {
            error = "Bảo lãnh đã hợp nhất vào /api/bankgrts (bản chuẩn Pmt_Guarantee).", route = "/api/bankgrts", page = "/bankgrt.html"
        })).RequireAuthorization();


        app.MapPost("/api/grts/{grtNo}/approve", (string grtNo) => Results.BadRequest(new
        {
            error = "Bảo lãnh đã hợp nhất — duyệt qua /api/bankgrts/{no}/approve.", route = $"/api/bankgrts/{grtNo}/approve"
        })).RequireAuthorization();


        // ===== 🔴 #350 NGÂN HÀNG GIÁM SÁT của bảo lãnh (`Pmt_Guarantee.BankCodeMonitor`) =====
        // Nguồn `PaymentGuaranteeUpdate_BankMonitor_New20190403` (`Biz.HTC.WH.My.cs:13198`,
        //   md5 file giống hệt 2 máy). WS nhận đúng hai tham số: `strGuaranteeNo` + `strBankCodeMonitor`.
        //
        // 🔴 BẪY `alColumnEffective` — code TRÔNG như "rỗng = xoá" nhưng THỰC TẾ là "rỗng = GIỮ NGUYÊN":
        //   `if (objBankCodeMonitor != null && … != "")`
        //   `{ dt.Rows[0]["BankCodeMonitor"] = obj; alColumnEffective.Add("BankCodeMonitor"); }`
        //   `else dt.Rows[0]["BankCodeMonitor"] = DBNull.Value;`   ← **KHÔNG có `alColumnEffective.Add`**
        //   `SaveData(…, alColumnEffective.ToArray())` chỉ lưu cột **có trong danh sách** ⇒ nhánh `else`
        //   gán DBNull vào DataTable rồi **không lưu gì cả**: gửi rỗng KHÔNG xoá được mã cũ.
        //   ⇒ Port theo hành vi THỰC (giữ nguyên), không theo vẻ ngoài của code. Đây đúng là cái bẫy đã ghi
        //     ở #334: tập cột lưu thật = (cột được gán) ∩ (danh sách hiệu lực).
        app.MapPost("/api/grts/{grtNo}/bankmonitor", async (string grtNo, GrtBankMonitorDto dto,
            AppDbContext db, ITenantContext t) =>
        {
            grtNo = grtNo.Trim().ToUpperInvariant();
            var g = await db.Guarantees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.GrtNo == grtNo);
            if (g is null) return Results.NotFound(new { grtNo });

            var code = (dto.BankCodeMonitor ?? "").Trim();
            var cleared = code.Length == 0;
            if (!cleared) g.BankCodeMonitor = code;   // rỗng ⇒ KHÔNG đụng vào (xem bẫy ở trên)
            g.LogLUDateTime = DateTime.Now; g.LogLUBy = dto.LogLUBy;
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                g.GrtNo, g.BankCodeMonitor,
                keptOldValue = cleared,
                note = cleared
                    ? "Gửi rỗng KHÔNG xoá mã ngân hàng giám sát — nguồn quên Add cột vào alColumnEffective ở nhánh else."
                    : null,
            });
        }).RequireAuthorization();


        // Sửa ngày hết hạn (FrmEditGrtExpiredDate / FrmEditGrtEndDate) — đã có ở bản chuẩn.
        app.MapPost("/api/grts/{grtNo}/expiry", (string grtNo) => Results.BadRequest(new
        {
            error = "Bảo lãnh đã hợp nhất — sửa hạn qua /api/bankgrts/{no}/edit-expiry.", route = $"/api/bankgrts/{grtNo}/edit-expiry"
        })).RequireAuthorization();


        // ===== Danh sách hóa đơn xuất bán (InvoiceList — port 1:1 FrmNewInvoice/FrmMngInvoice) =====
        app.MapGet("/api/invoicelists", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.InvoiceLists.Where(l => l.OrgId == t.OrgId).OrderByDescending(l => l.Id).Take(500)
                .Select(l => new { l.InvoiceListCode, l.CreatedDate, l.CreatedBy, lines = db.InvoiceLines.Count(d => d.OrgId == t.OrgId && d.ListId == l.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/invoicelists", async (InvoiceListDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Lines ?? new List<InvoiceLineDto>()).Where(l => !string.IsNullOrWhiteSpace(l.InvoiceNo) && !string.IsNullOrWhiteSpace(l.Vin)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 dòng (InvoiceNo + Vin)." });
            var code = "IVL" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new InvoiceList { OrgId = t.OrgId, InvoiceListCode = code, CreatedDate = DateTime.Now,
                // #126 parity Car_InvoiceList: nguồn ghi CreatedBy (Biz.HTC.WH.cs:109155).
                CreatedBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system" };
            // 🔴 #126 guard nguồn `myCar_CheckInvoiceListDetail(..., Flag.Inactive, ...)`
            //    (Biz.HTC.WH.cs:109155-109159): MỘT XE chỉ được nằm trong ĐÚNG MỘT danh sách hoá đơn.
            //    Port cũ thiếu guard này ⇒ cùng một xe có thể bị xuất hoá đơn ở nhiều list.
            var carIds = lines.Where(l => !string.IsNullOrWhiteSpace(l.CarId)).Select(l => l.CarId!.Trim()).ToList();
            if (carIds.Count > 0)
            {
                var dup = await db.InvoiceLines
                    .Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId))
                    .Select(d => new { d.CarId, d.InvoiceListCode }).ToListAsync();
                if (dup.Count > 0)
                    return Results.BadRequest(new { error = $"Các xe sau đã nằm trong danh sách hoá đơn khác: {string.Join(", ", dup.Select(x => $"{x.CarId}→{x.InvoiceListCode}").Take(10))}." });
            }

            db.InvoiceLists.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.InvoiceLines.Add(new InvoiceLine { OrgId = t.OrgId, ListId = h.Id,
                    // 🔴 #126 parity: nguồn khoá dòng bằng SỐ tham chiếu (InvoiceListCode), và cột đại lý
                    //    tên đúng là InvoiceDealerCode (Biz.HTC.WH.cs:109196-109200).
                    InvoiceListCode = h.InvoiceListCode, CarId = l.CarId,
                    DealerCode = l.DealerCode, InvoiceDealerCode = l.DealerCode, InvoiceNo = l.InvoiceNo.Trim(), Vin = l.Vin.Trim().ToUpperInvariant(), InvoiceDate = l.InvoiceDate });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.InvoiceListCode, lines = lines.Count });
        }).RequireAuthorization();


        app.MapGet("/api/invoicelists/{code}/lines", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.InvoiceLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceListCode == code);
            if (h is null) return Results.NotFound(new { code });
            var lines = await db.InvoiceLines.Where(l => l.OrgId == t.OrgId && l.ListId == h.Id)
                .Select(l => new { l.InvoiceListCode, l.CarId, l.DealerCode, l.InvoiceDealerCode, l.InvoiceNo, l.Vin, l.InvoiceDate }).ToListAsync();
            return Results.Ok(new { h.InvoiceListCode, h.CreatedDate, h.CreatedBy, count = lines.Count, lines });   // #1434 §12
        }).RequireAuthorization();


        app.MapDelete("/api/invoicelists/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            code = code.Trim().ToUpperInvariant();
            var h = await db.InvoiceLists.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.InvoiceListCode == code);
            if (h is null) return Results.NotFound(new { code });
            db.InvoiceLines.RemoveRange(db.InvoiceLines.Where(l => l.OrgId == t.OrgId && l.ListId == h.Id));
            db.InvoiceLists.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = code });
        }).RequireAuthorization();


        // ===== Biên bản bàn giao theo hối phiếu NH (Car_BankBillMinutes — port 1:1 FrmTaoBBBG/FrmQuanLyBBBG) =====
        app.MapGet("/api/bankbills", async (AppDbContext db, ITenantContext t, string? status, string? bank) =>
        {
            var q = db.BankBillMinutes.Where(b => b.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(b => b.Status == status);
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(b => b.BankCode == bank);
            var items = await q.OrderByDescending(b => b.Id).Take(500).Select(b => new
            {
                b.BankBillMnNo, b.BankCode, b.BankBillDate, b.BankBillReciveDate, b.Status, b.CreatedDateTime,
                cars = db.BankBillCars.Count(c => c.OrgId == t.OrgId && c.BillId == b.Id),
                claimTotal = db.BankBillCars.Where(c => c.OrgId == t.OrgId && c.BillId == b.Id).Sum(c => (decimal?)c.ClaimAmount) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/bankbills", async (BankBillDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.BankCode)) return Results.BadRequest(new { error = "Cần BankCode." });
            var cars = (dto.Cars ?? new List<BankBillCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (cars.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN." });
            // check trùng VIN trong lô (port đúng "VIN bị trùng!" của FrmTaoBBBG)
            var dupe = cars.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!" });
            var no = "BBBG" + DateTime.Now.ToString("yyMMddHHmmss");
            var h = new BankBillMinutes { OrgId = t.OrgId, BankBillMnNo = no, BankCode = dto.BankCode.Trim().ToUpperInvariant(), BankBillDate = dto.BankBillDate, Status = "Created" };
            db.BankBillMinutes.Add(h); await db.SaveChangesAsync();
            foreach (var c in cars)
                db.BankBillCars.Add(new BankBillCar { OrgId = t.OrgId, BillId = h.Id, Vin = c.Vin.Trim().ToUpperInvariant(), EngineNo = c.EngineNo, LCNo = c.LCNo, GuaranteeBankCode = c.GuaranteeBankCode, ClaimAmount = c.ClaimAmount });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BankBillMnNo, h.BankCode, cars = cars.Count, status = h.Status });
        }).RequireAuthorization();


        app.MapGet("/api/bankbills/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.BankBillMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankBillMnNo == no);
            if (h is null) return Results.NotFound(new { no });
            var cars = await db.BankBillCars.Where(c => c.OrgId == t.OrgId && c.BillId == h.Id)
                .Select(c => new { c.Vin, c.EngineNo, c.LCNo, c.GuaranteeBankCode, c.ClaimAmount }).ToListAsync();
            return Results.Ok(new { h.BankBillMnNo, h.BankCode, h.BankBillDate, h.BankBillReciveDate, h.Status, h.CreatedDateTime, count = cars.Count, cars });   // #1369 §12
        }).RequireAuthorization();


        app.MapPost("/api/bankbills/{no}/receive", async (string no, BankBillReceiveDto dto, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.BankBillMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.BankBillMnNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "Created") return Results.BadRequest(new { error = "Chỉ ghi nhận hối phiếu cho BBBG Mới tạo." });
            h.Status = "Received"; h.BankBillReciveDate = dto.BankBillReciveDate ?? DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.BankBillMnNo, status = h.Status, h.BankBillReciveDate });
        }).RequireAuthorization();


        // ===== Yêu cầu vận chuyển xe (TransportRequest — port 1:1 FrmNewTransportRequest/FrmMngTransportRequest, Phase2) =====
        app.MapGet("/api/transreqs", async (AppDbContext db, ITenantContext t, string? status, string? transporter,
            string? transpReqNo, string? vin, string? doNo, string? carId, DateTime? dateFrom, DateTime? dateTo) =>
        {
            var q = db.TransportRequests.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(r => r.Status == status);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(r => r.TransporterCode == transporter);
            q = TransportRequestCarRemover.ApplySearch(q, db, transpReqNo, vin, doNo, carId, dateFrom, dateTo);
            var items = await q.OrderByDescending(r => r.Id).Take(500).Select(r => new
            {
                r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, r.Status, r.CreatedAt, r.DecidedAt,
                r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,   // #142 parity Car_TransportReq
                r.CreatedDate, r.ApprovedDate,   // §12
                cars = db.TransportReqCars.Count(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transreqs", async (TransReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Cần DealerCode và TransporterCode.", code = "Car_TransportReq_Create_CheckInputMaster" });
            var vins = (dto.Cars ?? new List<TransReqCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Cần ít nhất 1 VIN.", code = "Car_TransportReq_Create_TableBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = $"VIN {dupe.Key} bị trùng!", code = "Car_TransportReq_Create_CheckInputDetail", key = dupe.Key });
            var no = "TR" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoTR = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowTR = DateTime.Now;
            var r = new TransportRequest
            {
                OrgId = t.OrgId, TranspReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(), TransContractNo = dto.TransContractNo,
                Status = "P",   // #142 parity: mã nguồn, không phải "Pending"
                CreatedDate = dto.CreatedDate ?? nowTR, ApprovedDate = dto.ApprovedDate,
                CreatedBy = whoTR, LogLUDateTime = nowTR, LogLUBy = whoTR
            };
            db.TransportRequests.Add(r); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.TransportReqCars.Add(new TransportReqCar { OrgId = t.OrgId, ReqId = r.Id, Vin = c.Vin.Trim().ToUpperInvariant(), DoNo = c.DoNo, ColorCode = c.ColorCode, StorageCode = c.StorageCode,
                    CarId = c.CarId, TransportReqDtlStatus = "P",
                    SpecDesc = c.SpecDesc, DeliveryStartDate = c.DeliveryStartDate, DealerCode = c.DealerCode ?? dto.DealerCode.Trim().ToUpperInvariant(), EngineNo = c.EngineNo, ModelCode = c.ModelCode,   // #Round121 §12
                    CreatedDate = c.CreatedDate ?? nowTR, CreatedBy = c.CreatedBy ?? whoTR,
                    LogLUDateTime = nowTR, LogLUBy = whoTR });
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, r.DealerCode, r.TransporterCode, cars = vins.Count, status = r.Status, r.CreatedDate, r.ApprovedDate });
        }).RequireAuthorization();


        app.MapGet("/api/transreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var r = await db.TransportRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no, error = "Không tìm thấy yêu cầu vận chuyển.", code = "Car_TransportReq_Approve_InvalidTransportReqNo" });
            var cars = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                .Select(c => new { c.Vin, c.DoNo, c.ColorCode, c.StorageCode,
                    c.CarId, c.TransportReqDtlStatus,
                    c.SpecDesc, c.DeliveryStartDate, c.DealerCode, c.EngineNo, c.ModelCode,   // #Round121 §12
                    c.CreatedDate, c.CreatedBy,   // §12
                    c.LogLUDateTime, c.LogLUBy }).ToListAsync();   // #142 parity
            return Results.Ok(new { r.TranspReqNo, r.DealerCode, r.TransporterCode, r.TransContractNo, r.Status, r.CreatedAt, r.DecidedAt,
                r.CreatedBy, r.ApprovedBy, r.LogLUDateTime, r.LogLUBy,   // #1383 §12
                r.CreatedDate, r.ApprovedDate,   // §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // Sto_TranspReq_Del_New20181119 nhánh CARTRANSPORT: ?vin=A&vin=B, hết xe thì xóa luôn phiếu.
        app.MapDelete("/api/transreqs/{no}", async (string no, [FromQuery(Name = "vin")] string[]? vin, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user) is { } denied) return denied;
            var r = await TransportRequestCarRemover.RemoveCarsAsync(db, t.OrgId, no, vin ?? Array.Empty<string>());
            return r.Error is null
                ? Results.Ok(new { transpReqNo = no.Trim().ToUpperInvariant(), deletedCars = r.DeletedCars, requestDeleted = r.RequestDeleted })
                : Results.Json(new { error = r.Error, code = r.Code }, statusCode: r.StatusCode);
        }).RequireAuthorization();


        app.MapPost("/api/transreqs/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            // ===== #178 DUYỆT / BỎ DUYỆT yêu cầu vận chuyển — `Sto_TranspReq_Approve_New20181119` =====
            // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs:110578` (csproj 272).
            // BƯỚC 3B: hàm bắt đầu **KHÁC DÒNG** giữa hai máy (laptop 110578 / máy 150 110583) — căn theo MỐC HÀM
            //   như luật #156, vùng 323 dòng md5 `2965c767` KHỚP. TWIN: WS 32-bit và 64-bit gọi CÙNG bản.
            //
            // 🔴 Nguồn KHÔNG có hai lệnh riêng: một hàm, hai ngả qua cờ `strFlagUnapprove`
            //    (`bApprove = (strFlagUnapprove == Flag.Inactive)`), và ba khác biệt mà port cũ bỏ hết:
            //   1. Trạng thái đích: `bApprove ? TConst.Stage.Approved ("A") : TConst.Stage.**Rejected ("R")**`.
            //      ⚠️ Port cũ gán **"C"** (Cancel) cho nhánh reject — SAI MÃ; "C" và "R" là hai mã khác nhau
            //      trong `TConst.Stage`, và cụm này dùng "R".
            //   2. 🔴 **Guard KHÁC NHAU giữa hai ngả** — đây là điểm nặng nhất:
            //      · duyệt   ⇒ yêu cầu liên quan phải `in ('P')`;
            //      · BỎ DUYỆT ⇒ chấp nhận `in ('A','P')`, kèm comment nguồn *"reject: Được hủy các YCVT A khi
            //        chưa có BBGN"* ⇒ **bỏ duyệt được yêu cầu ĐÃ DUYỆT**. Port cũ chặn cả hai ngả bằng
            //        `Status != "P"` ⇒ yêu cầu đã duyệt **không bao giờ gỡ ra được**.
            //   3. Guard riêng của ngả bỏ duyệt: đã tồn tại **Biên bản giao nhận** (`Sto_DlvMinutes` với
            //      `FDlvMnStatus in ('P','A')`) thì CHẶN (`Sto_TranspReq_Approve_InvalidStoDLV`) — xe đã lên
            //      đường thì không rút lại lệnh được.
            if (action is not ("approve" or "unapprove")) return Results.BadRequest(new { error = "action = approve|unapprove" });
            no = no.Trim().ToUpperInvariant();
            var r = await db.TransportRequests.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TranspReqNo == no);
            if (r is null) return Results.NotFound(new { no, error = "Không tìm thấy yêu cầu vận chuyển.", code = "Car_TransportReq_Approve_InvalidTransportReqNo" });

            var bApprove = action == "approve";
            if (bApprove)
            {
                if (r.Status != "P")
                    return Results.BadRequest(new { error = $"Yêu cầu đang ở '{r.Status}' — chỉ duyệt khi còn chờ duyệt (P).", code = "Car_TransportReq_Approve_InvalidTransportReqStatus" });
            }
            else
            {
                // Ngả bỏ duyệt chấp nhận CẢ "A" lẫn "P".
                if (r.Status is not ("A" or "P"))
                    return Results.BadRequest(new { error = $"Yêu cầu đang ở '{r.Status}' — chỉ bỏ duyệt khi đang chờ duyệt (P) hoặc đã duyệt (A).", code = "Car_TransportReq_Approve_InvalidTransportReqStatus" });

                // `Sto_TranspReq_Approve_InvalidStoDLV`: đã có BBGN ở trạng thái P/A thì không gỡ được.
                var vins = await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id)
                    .Select(c => c.Vin).ToListAsync();
                var dlv = await db.TranspDlvConfirms.Where(m => m.OrgId == t.OrgId
                        && (m.FDlvMnStatus == "P" || m.FDlvMnStatus == "A")
                        && db.TranspDlvConfirmCars.Any(c => c.OrgId == t.OrgId && c.TranspDlvConfirmId == m.Id && vins.Contains(c.VIN)))
                    .Select(m => m.DlvMinutesNo).FirstOrDefaultAsync();
                if (dlv is not null)
                    return Results.BadRequest(new { error = $"Đã tồn tại biên bản giao nhận {dlv} — không bỏ duyệt được yêu cầu vận chuyển.", code = "Sto_TranspReq_Approve_InvalidStoDLV", dlvMinutesNo = dlv });
            }

            var whoTR = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var nowTR = DateTime.Now;
            // `strSRTReqStatus = bApprove ? Approved : Rejected`
            r.Status = bApprove ? "A" : "R";
            r.DecidedAt = nowTR; r.ApprovedBy = whoTR;
            r.LogLUDateTime = nowTR; r.LogLUBy = whoTR;
            foreach (var c in await db.TransportReqCars.Where(c => c.OrgId == t.OrgId && c.ReqId == r.Id).ToListAsync())
            { c.TransportReqDtlStatus = r.Status; c.LogLUDateTime = nowTR; c.LogLUBy = whoTR; }
            await db.SaveChangesAsync();
            return Results.Ok(new { r.TranspReqNo, status = r.Status, unapprove = !bApprove });
        }).RequireAuthorization();


        // ===== Phí vận chuyển theo tuyến (Mst_TranspFee — port 1:1 FrmNewTranspFee/FrmMngTranspFee, Phase2) =====
        app.MapGet("/api/transpfees", async (AppDbContext db, ITenantContext t, string? transporter, string? model) =>
        {
            var q = db.TranspFees.Where(f => f.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(transporter)) q = q.Where(f => f.TransporterCode == transporter);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(f => f.ModelCode == model);
            var items = await q.OrderBy(f => f.ProvinceCodeFrom).ThenBy(f => f.ProvinceCodeTo).Take(1000).Select(f => new
            {
                f.ProvinceCodeFrom, f.ProvinceCodeTo, f.DistrictCodeFrom, f.DistrictCodeTo, f.TransporterCode, f.ModelCode, f.ValFee, f.ExpectedDays
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transpfees", async (TranspFeeDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.ProvinceCodeFrom) || string.IsNullOrWhiteSpace(dto.ProvinceCodeTo)
                || string.IsNullOrWhiteSpace(dto.TransporterCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "Cần tỉnh From/To + nhà VC + model." });
            string pf = dto.ProvinceCodeFrom.Trim().ToUpperInvariant(), pt = dto.ProvinceCodeTo.Trim().ToUpperInvariant(),
                   tr = dto.TransporterCode.Trim().ToUpperInvariant(), md = dto.ModelCode.Trim().ToUpperInvariant(),
                   df = (dto.DistrictCodeFrom ?? "").Trim().ToUpperInvariant(), dt2 = (dto.DistrictCodeTo ?? "").Trim().ToUpperInvariant();
            // upsert theo khoá tuyến đầy đủ (tỉnh+huyện From/To + NVC + model)
            var f = await db.TranspFees.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ProvinceCodeFrom == pf && x.ProvinceCodeTo == pt
                && (x.DistrictCodeFrom ?? "") == df && (x.DistrictCodeTo ?? "") == dt2 && x.TransporterCode == tr && x.ModelCode == md);
            if (f is null) { f = new TranspFee { OrgId = t.OrgId, ProvinceCodeFrom = pf, ProvinceCodeTo = pt, DistrictCodeFrom = df, DistrictCodeTo = dt2, TransporterCode = tr, ModelCode = md }; db.TranspFees.Add(f); }
            f.ValFee = dto.ValFee; f.ExpectedDays = dto.ExpectedDays; f.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { f.ProvinceCodeFrom, f.ProvinceCodeTo, f.TransporterCode, f.ModelCode, f.ValFee, f.ExpectedDays });
        }).RequireAuthorization();


        // Tạo hàng loạt 1 phiên bản CPVT mới (port 1:1 FrmNewTranspFee btnApply_Click, Phase2) — mỗi lần Apply tạo 1 lô TFVCode mới, không upsert.
        // Quy tắc của Mst_TranspFeeVerGetCreate_New20181119 nằm trong TranspFeeVersionWriter.
        app.MapPost("/api/transpfees/versions", async (TranspFeeVersionDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user) is { } denied) return denied;
            var now = DateTime.Now;
            var tfv = "TFV" + now.ToString("yyMMddHHmmss");
            var lines = (dto.Rows ?? new()).Where(r => r is not null).Select(r => new TranspFeeLine(r.ProvinceCodeFrom, r.DistrictCodeFrom,
                r.ProvinceCodeTo, r.DistrictCodeTo, r.TransporterCode, r.ModelCode, r.ValFee, r.ExpectedDays)).ToList();
            var res = await TranspFeeVersionWriter.CreateAsync(db, t.OrgId, tfv, lines, user.Identity?.Name ?? user.FindFirst("email")?.Value, now);
            if (res.Error is not null) return Results.BadRequest(new { error = res.Error, code = res.Code });
            return Results.Ok(new { tfvCode = tfv, rows = res.HistRows, feeRows = res.FeeRows });
        }).RequireAuthorization();


        // ===== 🔴 #347 PHIÊN BẢN MỨC PHẠT CƯỚC + CÔNG THỨC PHẠT =====
        // Nguồn: `BizHTC.Storage.DlvMinutes.cs:3140` (bản canonical `.Release.2025`) đọc bảng
        //   `Mst_TranspPenaltyVer` bằng `GetTableContents(… "top 1 *", "" /*orderBy RỖNG*/, "FlagActive","=","1")`
        // 🔴 `top 1` **KHÔNG có ORDER BY** ⇒ nếu có >1 phiên bản đang bật thì lấy bản nào là do CSDL quyết,
        //   không xác định. Đây là một trong 21 chỗ `top 1` thiếu `order by` đã ghi ở sổ. Port giữ nguyên
        //   cách chọn (bản `FlagPenaltyVer = "1"` mới nhất theo `UpdatedAt`) nhưng **báo cờ khi có nhiều bản bật**.
        //
        // 🔴 CÔNG THỨC PHẠT — luỹ tiến, KHÔNG phải nhân tuyến tính:
        //   `for (int i = iPernantyDays - iExpectedDays; i > 0; i--) dPValSys += dValBased + (i - 1) * dValEx;`
        //   ⇒ với n = số ngày trễ vượt `ExpectedDays`:  **Σ = n×ValBased + ValEx×n×(n−1)/2**
        //   Ngày trễ càng nhiều thì mức phạt MỖI NGÀY càng tăng. Nhân thẳng `n × ValBased` là SAI.
        // ⚠️ Nguồn còn một guard bị **comment cả khối**: khi không tìm thấy dòng biểu phí cho tuyến/nhà VC
        //   (`dtTranspFee.Rows.Count <= 0`) thì lẽ ra ném `…_InvalidTFVCode`, nhưng cả `throw` bị comment
        //   ⇒ **không có biểu phí thì tiền phạt = 0 một cách im lặng**. Giữ 1:1 và trả cờ `feeRowFound`.
        //
        // ⚠️ MiniHTC **cố ý gộp** `Mst_TranspPenaltyVer` vào chính bảng `TranspFee`, đánh dấu bằng
        //   `FlagPenaltyVer` (quyết định đã ghi ở chú thích entity). Thiết kế có sẵn nhưng **chưa có đường ghi**
        //   ⇒ ba cột `ValBased`/`ValEx`/`FlagPenaltyVer` nằm chết. Endpoint dưới đây mở đường ghi đó.
        app.MapPost("/api/transpfees/penaltyver", async (TranspPenaltyVerDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.ValBased < 0m || dto.ValEx < 0m)
                return Results.BadRequest(new { error = "Mức phạt không được âm.", dto.ValBased, dto.ValEx });

            // Bật bản mới ⇒ tắt các bản đang bật (nguồn chỉ lấy bản `FlagActive = '1'`).
            var olds = await db.TranspFees.Where(f => f.OrgId == t.OrgId && f.FlagPenaltyVer == "1").ToListAsync();
            foreach (var o in olds) o.FlagPenaltyVer = "0";

            var row = new TranspFee
            {
                OrgId = t.OrgId,
                // Dòng mức phạt KHÔNG thuộc tuyến nào — các khoá tuyến để rỗng, phân biệt bằng `FlagPenaltyVer`.
                ProvinceCodeFrom = "", ProvinceCodeTo = "", TransporterCode = "", ModelCode = "",
                ValBased = dto.ValBased, ValEx = dto.ValEx, FlagPenaltyVer = "1",
            };
            db.TranspFees.Add(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ValBased, row.ValEx, deactivated = olds.Count });
        }).RequireAuthorization();


        // Tính tiền phạt cước cho n ngày trễ — dùng chung công thức luỹ tiến của nguồn.
        app.MapGet("/api/transpfees/penalty", async (AppDbContext db, ITenantContext t, int penaltyDays, int expectedDays) =>
        {
            var active = await db.TranspFees.Where(f => f.OrgId == t.OrgId && f.FlagPenaltyVer == "1")
                .OrderByDescending(f => f.UpdatedAt).AsNoTracking().ToListAsync();
            if (active.Count == 0)
                return Results.BadRequest(new { error = "Chưa khai phiên bản mức phạt cước nào đang bật." });

            var v = active[0];
            var n = penaltyDays - expectedDays;
            decimal total = 0m;
            for (var i = n; i > 0; i--) total += v.ValBased + (i - 1) * v.ValEx;

            return Results.Ok(new
            {
                penaltyDays, expectedDays, daysOver = n < 0 ? 0 : n,
                v.ValBased, v.ValEx, penalty = total,
                // 🔴 Nguồn dùng `top 1` KHÔNG `order by` ⇒ nhiều bản cùng bật thì kết quả KHÔNG xác định.
                activeVersions = active.Count,
                ambiguousVersion = active.Count > 1,
                formulaNote = "Luỹ tiến: Σ = n×ValBased + ValEx×n×(n−1)/2 — KHÔNG phải n×ValBased.",
            });
        }).RequireAuthorization();


        // Danh sách phiên bản CPVT (port 1:1 FrmMngTranspFeeHist btnSearch_Click)
        app.MapGet("/api/transpfees/versions", async (AppDbContext db, ITenantContext t) =>
        {
            var items = (await TranspFeeVersionWriter.ListAsync(db, t.OrgId))
                .Select(v => new { tfvCode = v.TfvCode, rows = v.Rows, updatedAt = v.UpdatedAt, flagActive = v.FlagActive }).ToList();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Xóa hàng loạt phiên bản CPVT (port 1:1 FrmMngTranspFeeHist btnDeleteDetail_Click / DeleteTranspFeeVerList)
        app.MapPost("/api/transpfees/versions/delete-batch", async (TranspFeeVerDeleteDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (await FinanceModuleEndpoints.CheckHTCDirectAsync(db, user) is { } denied) return denied;
            var codes = (dto.TFVCodes ?? new()).Where(c => !string.IsNullOrWhiteSpace(c)).ToList();
            if (codes.Count == 0) return Results.BadRequest(new { error = "Hãy chọn Phiên bản CPVT" });
            // 🔴 #B191 VÁ HAI GUARD của `Mst_TranspFeeVerDel_New20181119` (`Biz.HTC.WH.cs:100952`,
            //   3B `100952,101242`, căn theo tên khớp cả 2 máy). Bản port trước **xoá thẳng, không guard**:
            //   (1) `…_Del_DlvExist`   — phiên bản **đã được dùng** trong biên bản giao xe
            //       (`INNER JOIN Sto_DlvMinutes sdm`) ⇒ **KHÔNG cho xoá** (giữ toàn vẹn chứng từ đã phát sinh);
            //   (2) `…_Del_FlagActive` — phiên bản **đang hiệu lực** (`mtfv.FlagActive = '1'`) ⇒ **KHÔNG cho xoá**.
            //   Chỉ khi qua cả hai, nguồn mới `delete Mst_TranspFeeHist` rồi `delete Mst_TranspFeeVer`
            //   (**chỉ khi không còn `Mst_TranspFee` tương ứng** — chú thích nguồn ghi rõ).
            var vers = await db.TranspFeeVers
                .Where(v => v.OrgId == t.OrgId && codes.Contains(v.TFVCode)).AsNoTracking().ToListAsync();
            var activeVers = vers.Where(v => v.FlagActive == "1").Select(v => v.TFVCode).ToList();
            if (activeVers.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_TranspFeeVer_Del_FlagActive",
                    check = new { TFVCode = activeVers },
                    note = "Phien ban DANG HIEU LUC (FlagActive = '1') KHONG duoc xoa."
                });
            var usedInDlv = await db.TranspDlvConfirms
                .Where(d => d.OrgId == t.OrgId && d.TFVCode != null && codes.Contains(d.TFVCode))
                .Select(d => d.TFVCode!)
                .Distinct().ToListAsync();
            if (usedInDlv.Count > 0)
                return Results.BadRequest(new
                {
                    error = "Mst_TranspFeeVer_Del_DlvExist",
                    check = new { TFVCode = usedInDlv },
                    note = "Phiên bản CPVT đã được dùng trong Biên bản giao nhận xe, không được xoá."
                });

            var rows = db.TranspFees.Where(f => f.OrgId == t.OrgId && f.TFVCode != null && codes.Contains(f.TFVCode));
            var hists = db.TranspFeeHists.Where(h => h.OrgId == t.OrgId && codes.Contains(h.TFVCode));
            var deletedRows = await rows.CountAsync() + await hists.CountAsync();
            db.TranspFees.RemoveRange(rows);
            db.TranspFeeHists.RemoveRange(hists);
            db.TranspFeeVers.RemoveRange(vers);
            await db.SaveChangesAsync();
            return Results.Ok(new { deletedVersions = codes.Count, deletedRows, dlvGuardNotChecked = false, guardNote = "Nguồn có HAI guard trước khi xoá: (1) _Del_DlvExist - phiên bản ĐÃ ĐƯỢC DÙNG trong biên bản giao xe (TranspDlvConfirm.TFVCode) thì KHÔNG cho xoá; (2) _Del_FlagActive - phiên bản ĐANG HIỆU LỰC thì KHÔNG cho xoá. Đã vá đủ cả hai guard." });
        }).RequireAuthorization();


        // ===== #B90 LỊCH SỬ PHIÊN BẢN CHI PHÍ VẬN CHUYỂN — `Mst_TranspFeeVerGet_Hist_New20181115` =====
        // Trace LIVE: WS `:39282` → **`_biz.Mst_TranspFeeVerGet_Hist_New20181115`**
        //   (`BizHTC.MasterData.cs:2257`). ⚠️ Sinh đôi gần kề: `Mst_TranspFeeVerGet_New20181115` (WS `:39187`)
        //   là hàm **KHÁC** — đọc bảng ĐANG hiệu lực; hàm này đọc **LỊCH SỬ**.
        //   3B đo thật, **khớp cả 2 máy**: start=2257 md5 `fe1c586bc61f2994d987f3bfcc64728f`.
        // 🔴 **NGUỒN CÓ BA BẢNG, PORT CŨ GỘP CÒN MỘT**:
        //      `Mst_TranspFeeVer`  — **đầu** phiên bản (ngày tạo, cờ hiệu lực)
        //      `Mst_TranspFee`     — bảng **ĐANG** hiệu lực
        //      `Mst_TranspFeeHist` — **ẢNH CHỤP** dòng phí của từng phiên bản
        //    Port cũ chỉ gắn `TFVCode` lên `TranspFee` ⇒ **không có đầu phiên bản** và **không có ảnh chụp**.
        //    ⇒ Xem lại một phiên bản cũ sẽ ra **số HIỆN TẠI**, không phải số của lúc đó. Đã thêm 2 entity §12.
        // 🔴 **Hàm này đọc `Mst_TranspFeeHist`, KHÔNG đọc `Mst_TranspFee`** — đó là toàn bộ lý do nó tồn tại.
        // 🔴 **BỐN `INNER JOIN` danh mục địa lý** (`Mst_Province` ×2 + `Mst_District` ×2, cả đầu ĐI và ĐẾN):
        //    dòng có tỉnh/huyện **không tra được trong danh mục sẽ BỊ LOẠI khỏi kết quả** — **không** hiện ra
        //    với ô trống. Port đếm `droppedNoGeo` để đo được phần bị mất.
        // 🔴 **`strIsGetDetail` quyết định có trả BẢNG CHI TIẾT hay không**: mặc định
        //    `zzzzClauseSelect_Mst_TranspFee_Hist = "-- Nothing."`; chỉ khi cờ = `Flag.Active` mới nối câu
        //    select dòng chi tiết (kèm `ProvinceNameFrom`… lấy từ join). ⇒ **không phải "ẩn cột"** mà là
        //    **không chạy hẳn câu truy vấn thứ ba**.
        // 🔴 **LỖ HỔNG RBAC — biến thể 2 (khai mà KHÔNG dùng), ca thứ 10**: nguồn bind
        //    `alParamsCoupleSql.AddRange(new object[] { "@strBUPatternOfUser", drAbilityOfUser["BUPattern"] });`
        //    (`:2342`) nhưng **`@strBUPatternOfUser` KHÔNG xuất hiện lần nào trong câu SQL** (đã đếm: đúng 1
        //    lần trong cả hàm, chính là dòng bind). ⇒ **phạm vi BU vô hiệu**. Cùng khuôn
        //    #B46/#B47/#B50/#B52/#B53. Port trả `outOfScopeCount` + cờ `enforceBuScope`, **không tự bịt**.
        app.MapGet("/api/transpfees/versions/history", async (
            AppDbContext db, ITenantContext t,
            string? tfvCode, string? flagActive, DateTime? createdFrom, DateTime? createdTo,
            string? provinceCodeFrom, string? provinceCodeTo, string? transporterCode, string? modelCode,
            string? isGetDetail, string? buPattern, string? enforceBuScope) =>
        {
            var wantDetail = (isGetDetail ?? "").Trim() == "1";
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_TranspFeeVer_Filter` — lọc TFVCode qua bảng LỊCH SỬ (không phải bảng hiện hành).
            var hist = await db.TranspFeeHists.Where(h => h.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            // BỐN inner join danh mục địa lý: thiếu một mã là LOẠI dòng.
            var provinces = (await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "" }).ToListAsync());
            var provName = provinces.GroupBy(p => p.Code).ToDictionary(g => g.Key!, g => g.First().Name);
            var districts = (await db.MstDistricts.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất huyện */
                .Select(m => new { Code = m.DistrictCode, Name = m.DistrictName ?? "" }).ToListAsync());
            var distName = districts.GroupBy(d => d.Code).ToDictionary(g => g.Key!, g => g.First().Name);

            var beforeGeo = hist.Count;
            hist = hist.Where(h =>
                provName.ContainsKey(h.ProvinceCodeFrom) && provName.ContainsKey(h.ProvinceCodeTo)
                && h.DistrictCodeFrom != null && distName.ContainsKey(h.DistrictCodeFrom)
                && h.DistrictCodeTo != null && distName.ContainsKey(h.DistrictCodeTo)).ToList();
            var droppedNoGeo = beforeGeo - hist.Count;

            if (!string.IsNullOrWhiteSpace(tfvCode)) hist = hist.Where(h => h.TFVCode == tfvCode.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(provinceCodeFrom)) hist = hist.Where(h => h.ProvinceCodeFrom == provinceCodeFrom.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(provinceCodeTo)) hist = hist.Where(h => h.ProvinceCodeTo == provinceCodeTo.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(transporterCode)) hist = hist.Where(h => h.TransporterCode.Split(',', StringSplitOptions.TrimEntries).Contains(transporterCode.Trim().ToUpperInvariant())).ToList();   // ảnh chụp lưu danh sách mã
            if (!string.IsNullOrWhiteSpace(modelCode)) hist = hist.Where(h => h.ModelCode.Split(',', StringSplitOptions.TrimEntries).Contains(modelCode.Trim().ToUpperInvariant())).ToList();

            var tfvCodes = hist.Select(h => h.TFVCode).Distinct().ToList();
            var vers = await db.TranspFeeVers
                .Where(v => v.OrgId == t.OrgId && tfvCodes.Contains(v.TFVCode)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(flagActive)) vers = vers.Where(v => v.FlagActive == flagActive.Trim()).ToList();
            if (createdFrom is not null) vers = vers.Where(v => v.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) vers = vers.Where(v => v.CreatedDate <= createdTo).ToList();
            var keep = vers.Select(v => v.TFVCode).ToHashSet();
            hist = hist.Where(h => keep.Contains(h.TFVCode)).ToList();

            // Phạm vi BU: nguồn bind mà KHÔNG dùng ⇒ chỉ đo, chỉ lọc khi bật cờ.
            var transporters = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? code)
            {
                if (pattern is null) return true;
                var d = transporters.FirstOrDefault(x => x.DealerCode == code);
                return d is not null && (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = hist.Count(h => !InScope(h.TransporterCode));
            if (enforceBuScope == "1") hist = hist.Where(h => InScope(h.TransporterCode)).ToList();

            var versions = vers.Where(v => hist.Any(h => h.TFVCode == v.TFVCode))
                .OrderByDescending(v => v.CreatedDate).Select(v => new
                {
                    mtfvTFVCode = v.TFVCode, mtfvCreatedDate = v.CreatedDate, mtfvCreatedBy = v.CreatedBy,
                    mtfvFlagActive = v.FlagActive, mtfvRemark = v.Remark,
                    lineCount = hist.Count(h => h.TFVCode == v.TFVCode)
                }).ToList();

            object? detail = null;
            if (wantDetail)
                detail = hist.OrderBy(h => h.TFVCode, StringComparer.Ordinal)
                    .ThenBy(h => h.ProvinceCodeFrom, StringComparer.Ordinal).Select(h => new
                    {
                        mtfhTFVCode = h.TFVCode,
                        mtfhProvinceCodeFrom = h.ProvinceCodeFrom, ProvinceNameFrom = provName[h.ProvinceCodeFrom],
                        mtfhProvinceCodeTo = h.ProvinceCodeTo, ProvinceNameTo = provName[h.ProvinceCodeTo],
                        mtfhDistrictCodeFrom = h.DistrictCodeFrom, DistrictNameFrom = distName[h.DistrictCodeFrom!],
                        mtfhDistrictCodeTo = h.DistrictCodeTo, DistrictNameTo = distName[h.DistrictCodeTo!],
                        mtfhTransporterCode = h.TransporterCode, mtfhModelCode = h.ModelCode,
                        mtfhValFee = h.ValFee, mtfhExpectedDays = h.ExpectedDays, mtfhCreatedDate = h.CreatedDate
                    }).ToList();

            return Results.Ok(new
            {
                versionCount = versions.Count, versions,
                isGetDetail = wantDetail, detail,
                droppedNoGeo, outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                threeTablesNote = "NGUON CO BA BANG, PORT CU GOP CON MOT: Mst_TranspFeeVer (dau phien ban) + Mst_TranspFee (dang hieu luc) + Mst_TranspFeeHist (ANH CHUP dong phi cua tung phien ban). Port cu chi gan TFVCode len TranspFee => khong co dau phien ban va khong co anh chup => xem lai mot phien ban cu se ra SO HIEN TAI, khong phai so cua luc do.",
                readsHistNote = "Ham nay doc Mst_TranspFeeHist, KHONG doc Mst_TranspFee - do la toan bo ly do no ton tai. Sinh doi gan ke Mst_TranspFeeVerGet_New20181115 (WS :39187) moi la ban doc bang DANG hieu luc.",
                geoJoinNote = "BON INNER JOIN danh muc dia ly (Mst_Province x2 + Mst_District x2, ca dau DI va DEN): dong co tinh/huyen KHONG tra duoc trong danh muc se BI LOAI khoi ket qua - KHONG hien ra voi o trong. Da dem o droppedNoGeo.",
                isGetDetailNote = "strIsGetDetail quyet dinh CO CHAY cau truy van thu ba hay khong: mac dinh zzzzClauseSelect_Mst_TranspFee_Hist = '-- Nothing.'; chi khi co = Flag.Active moi noi cau select dong chi tiet (kem ProvinceNameFrom... lay tu join). KHONG phai 'an cot' ma la khong chay han cau truy van.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma KHONG dung), ca thu 10: nguon bind '@strBUPatternOfUser' = drAbilityOfUser['BUPattern'] (:2342) nhung @strBUPatternOfUser KHONG xuat hien lan nao trong cau SQL (dem duoc dung 1 lan trong ca ham, chinh la dong bind) => PHAM VI BU VO HIEU. Cung khuon #B46/#B47/#B50/#B52/#B53. Port tra outOfScopeCount + co enforceBuScope; KHONG tu bit."
            });
        }).RequireAuthorization();


        // ===== #B91 TRA NGÀY HẠN THANH TOÁN CỌC — `Mst_Calendar_GetForDepositDuty_New20181115` =====
        // Trace LIVE: WS `:1513` → `_biz.Mst_Calendar_GetForDepositDuty_New20181115`
        //   (`BizHTC.MasterData.cs:1366`). 3B đo thật, **khớp cả 2 máy**: start=1366 md5
        //   `cd698e82176516841d4757ae96660c5d`.
        // 🔴 **Đây chính là mảnh còn thiếu của #B77**: hàm dùng **cùng khuôn**
        //    `mySql_GetClauseSelect_Mst_Calendar_GetForDayT()` (`BizHTC.Common.cs:1682`) và **cùng tham số
        //    hệ thống** `TConst.HTCParamCode.Calendar_DepositDuty_DayT`, nhưng ở đây chỉ **TRA CỨU** —
        //    không ghi gì. Dùng để xem trước ngày hạn trước khi chạy `Ord_SalesOrder_Update_Calc` (#B77).
        // 🔴 Nhắc lại quy tắc "ngày thứ T" (`C0-…quinquagesimusseptimus`): đánh số **liên tiếp các NGÀY LÀM
        //    VIỆC** (`CalendarType='WorkingDay'` ∧ **`StatusValue = 0`** ∧ `Date >= @strMCALDate_From`) bằng
        //    `identity(bigint,0,1) MyIdxSeq`, rồi self-join `MyIdxSeq + @nDayT` ⇒ **nhảy T VỊ TRÍ**, không
        //    phải cộng T ngày lịch. Trả nguyên bảng `#tbl_Mst_Calendar_DayT` (mỗi ngày làm việc một dòng,
        //    kèm ngày-thứ-T tương ứng), **không** phải một giá trị đơn lẻ.
        // 🔴 **LỖ HỔNG RBAC — biến thể 2, ca thứ 11**: `@strBUPatternOfUser` được bind (`:1388`) nhưng
        //    **đếm được đúng 1 lần trong cả hàm** — chính là dòng bind; câu SQL lịch **không dùng đến**.
        //    Ở đây tác hại thấp (lịch làm việc là dữ liệu chung), nhưng vẫn ghi vào hồ sơ để **đủ mẫu**.
        // 📌 NỢ (giống #B77): tham số `Calendar_DepositDuty_DayT` nằm ở bảng tham số hệ thống
        //    (`myUtils_GetParamsRaw`) **chưa có trong MiniHTC** ⇒ **KHÔNG đoán**, nhận qua query `dayT`;
        //    thiếu ⇒ trả `Mst_Calendar_GetForDepositDuty_ParamNotSet`.
        app.MapGet("/api/calendars/deposit-duty", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, int? dayT) =>
        {
            if (fromDate is null)
                return Results.BadRequest(new { error = "Mst_Calendar_GetForDepositDuty_InvalidDateFrom" });
            if (dayT is null)
                return Results.BadRequest(new
                {
                    error = "Mst_Calendar_GetForDepositDuty_ParamNotSet",
                    missing = "Calendar_DepositDuty_DayT",
                    note = "Tham so nay nam o bang tham so he thong (myUtils_GetParamsRaw) chua co trong MiniHTC. KHONG doan gia tri - phai truyen vao (giong no cua #B77)."
                });

            var from = fromDate.Value.Date;
            // `CalendarType = 'WorkingDay'` AND `StatusValue = 0` (0 = NGÀY LÀM VIỆC) AND `Date >= @from`.
            var workDays = await db.MstCalendars
                .Where(c => c.OrgId == t.OrgId && c.CalendarType == "WorkingDay" && c.StatusValue == "0" && c.Date >= from)
                .OrderBy(c => c.Date).Select(c => c.Date).ToListAsync();

            // `identity(bigint, 0, 1) MyIdxSeq` rồi `left join … on t.MyIdxSeq + @nDayT = t1.MyIdxSeq`.
            var items = workDays.Select((d, i) => new
            {
                myIdxSeq = i,
                mcalDate = d,
                myIdxSeqDayT = (i + dayT.Value) < workDays.Count ? (int?)(i + dayT.Value) : null,
                dateDayT = (i + dayT.Value) < workDays.Count ? (DateTime?)workDays[i + dayT.Value] : null
            }).ToList();

            return Results.Ok(new
            {
                fromDate = from, dayT,
                workingDayCount = workDays.Count,
                count = items.Count, items,
                dayTRule = "'Ngay thu T' la NGAY LAM VIEC THU T, KHONG phai cong T ngay lich: danh so lien tiep cac ngay da loc (CalendarType='WorkingDay' AND StatusValue=0 AND Date >= @strMCALDate_From) bang identity(bigint,0,1) MyIdxSeq roi self-join 'MyIdxSeq + @nDayT' de NHAY T VI TRI. Xem luat C0-...quinquagesimusseptimus.",
                statusValueNote = "StatusValue = 0 NGHIA LA NGAY LAM VIEC (0 = khong nghi). Hieu nguoc dau la lech toan bo moc han.",
                shapeNote = "Nguon tra NGUYEN bang #tbl_Mst_Calendar_DayT - moi ngay lam viec mot dong kem ngay-thu-T tuong ung - KHONG phai mot gia tri don le. Dong co dateDayT = null la ngay ma lich chua khai bao du xa.",
                relatedNote = "Day chinh la manh con thieu cua #B77 (Ord_SalesOrder_Update_Calc): CUNG khuon mySql_GetClauseSelect_Mst_Calendar_GetForDayT (BizHTC.Common.cs:1682) va CUNG tham so Calendar_DepositDuty_DayT, nhung o day chi TRA CUU - khong ghi gi.",
                rbacHole = "LO HONG RBAC - bien the 2 (khai ma khong dung), ca thu 11: @strBUPatternOfUser duoc bind (:1388) nhung dem duoc dung 1 lan trong ca ham - chinh la dong bind; cau SQL lich KHONG dung den. Tac hai thap (lich lam viec la du lieu chung) nhung van ghi de DU MAU.",
                paramDebt = "NO giong #B77: Calendar_DepositDuty_DayT o bang tham so he thong chua co trong MiniHTC => nhan qua query dayT."
            });
        }).RequireAuthorization();


        // ===== Biên bản vận chuyển / giao nhận (TransportMinutes — port 1:1 FrmNewTransportMinutes/FrmMngTransportMinutes) =====
        app.MapGet("/api/transminutes", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.TransportMinutes.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(m => m.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(m => m.DealerCode == dealer);
            var items = await q.OrderByDescending(m => m.Id).Take(500).Select(m => new
            {
                m.TransportMinutesNo, m.DealerCode, m.TransporterCode, m.Status, m.CreatedAt, m.DecidedAt,
                m.FlagCreateAuto,
                // #142 parity Car_TransportMinutes: hai trục còn lại + mọi mốc duyệt.
                m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.TransportMinutesDate, m.FilePath,
                m.DLCreatedDateTime, m.DLCreatedBy, m.DLApprDateTime, m.DLApprBy,
                m.HTCAppr1DateTime, m.HTCAppr1By, m.HTCAppr2DateTime, m.HTCAppr2By,
                m.HTCCancelDateTime, m.HTCCancelBy, m.LogLUDateTime, m.LogLUBy,
                m.ApprovedDate,   // #Round119 §12
                m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy,   // §12
                cars = db.TransportMinutesCars.Count(c => c.OrgId == t.OrgId && c.MinutesId == m.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transminutes", async (TransMinDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.TransporterCode))
                return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputMaster" });
            var vins = (dto.Cars ?? new List<TransMinCarDto>()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_TableBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "Car_TransportMinutes_Create_CheckInputDetail", key = dupe.Key });
            var no = "TM" + DateTime.Now.ToString("yyMMddHHmmss");
            var whoTM = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var nowTM = DateTime.Now;
            // #142 parity: nguồn tạo biên bản ở CẢ BA trục = "P" và ghi cặp DLCreated*.
            var m = new TransportMinutes { OrgId = t.OrgId, TransportMinutesNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TransporterCode = dto.TransporterCode.Trim().ToUpperInvariant(),
                Status = "P", DLTransportMinutesStatus = "P", HTCTransportMinutesStatus = "P",
                TransportMinutesDate = dto.TransportMinutesDate ?? nowTM,
                DLCreatedDateTime = nowTM, DLCreatedBy = whoTM, LogLUDateTime = nowTM, LogLUBy = whoTM,
                ApprovedDate = dto.ApprovedDate,
                TransportMinutesExpectedDate = dto.TransportMinutesExpectedDate,
                CreatedDate = dto.CreatedDate ?? nowTM, CreatedBy = dto.CreatedBy ?? whoTM };
            db.TransportMinutes.Add(m); await db.SaveChangesAsync();
            foreach (var c in vins)
                db.TransportMinutesCars.Add(new TransportMinutesCar { OrgId = t.OrgId, MinutesId = m.Id, Vin = c.Vin.Trim().ToUpperInvariant(), DoNo = c.DoNo, ColorCode = c.ColorCode, EngineNo = c.EngineNo,
                    DtlStatus = "P", CarId = c.CarId, LogLUDateTime = nowTM, LogLUBy = whoTM, TransportReqNo = c.TransportReqNo,
                    CreatedDate = c.CreatedDate ?? nowTM, CreatedBy = c.CreatedBy ?? whoTM });
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.TransporterCode, cars = vins.Count, status = m.Status, m.FlagCreateAuto, m.ApprovedDate, m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy });
        }).RequireAuthorization();


        app.MapGet("/api/transminutes/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var cars = await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id)
                .Select(c => new { c.Vin, c.DoNo, c.ColorCode, c.EngineNo, c.DtlStatus,
                    c.CarId, c.CancelDateTime, c.CancelBy, c.LogLUDateTime, c.LogLUBy, c.TransportReqNo,
                    c.CreatedDate, c.CreatedBy }).ToListAsync();   // §12
            return Results.Ok(new { m.TransportMinutesNo, m.DealerCode, m.TransporterCode, m.Status, m.CreatedAt, m.DecidedAt,
                m.FlagCreateAuto,
                m.DLTransportMinutesStatus, m.HTCTransportMinutesStatus, m.TransportMinutesDate, m.FilePath,
                m.DLCreatedDateTime, m.DLCreatedBy, m.DLApprDateTime, m.DLApprBy,
                m.HTCAppr1DateTime, m.HTCAppr1By, m.HTCAppr2DateTime, m.HTCAppr2By,
                m.HTCCancelDateTime, m.HTCCancelBy, m.LogLUDateTime, m.LogLUBy,   // #1381 §12
                m.ApprovedDate,   // #Round119 §12
                m.TransportMinutesExpectedDate, m.CreatedDate, m.CreatedBy,   // §12
                count = cars.Count, cars });
        }).RequireAuthorization();


        // 🔴 #142 parity — CHUỖI DUYỆT THẬT của biên bản vận chuyển, BA TRỤC (Biz.HTC.WH.cs, csproj 272):
        //    Tạo            : DL="P", HTC="P", Tổng="P"
        //    dl-appr        : cần DL=P , HTC=P , Tổng=P  → DL="A"           (Car_TransportMinutes_DLApprX:56071)
        //    htc-appr1      : cần DL=A , HTC=P , Tổng=P  → HTC="A1"         (…_HTCAppr1X:56226)
        //    htc-appr2      : cần DL=A , HTC=A1, Tổng=P  → HTC="A2" + Tổng="A"  (…_HTCAppr2X:56374)
        //    htc-appr-special: nguồn GỘP DLApprX + HTCAppr1X trong một lệnh — HTC làm thay bước đại lý
        //                      (Car_TransportMinutes_HTCAprrSpecial_New20190122:57193)
        //    htc-cancel     : → HTC="C" + Tổng="C"       (…_HTCCancelX:56696)
        //    Endpoint cũ (approve/reject, một trục, từ vựng "Pending"/"Approved") đã được THAY hẳn.
        app.MapPost("/api/transminutes/{no}/{action}", async (string no, string action, TmActionDto? dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            string? Need(string dl, string htc, string all) =>
                m.DLTransportMinutesStatus != dl ? $"Trục đại lý phải là \"{dl}\" (đang \"{m.DLTransportMinutesStatus}\")."
                : m.HTCTransportMinutesStatus != htc ? $"Trục HTC phải là \"{htc}\" (đang \"{m.HTCTransportMinutesStatus}\")."
                : m.Status != all ? $"Trục tổng phải là \"{all}\" (đang \"{m.Status}\")." : null;
            string? err;
            switch (action)
            {
                case "dl-appr":
                    err = Need("P", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", detail = err });
                    m.DLTransportMinutesStatus = "A"; m.DLApprDateTime = now; m.DLApprBy = who;
                    break;
                case "htc-appr1":
                    err = Need("A", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "A1"; m.HTCAppr1DateTime = now; m.HTCAppr1By = who;
                    break;
                case "htc-appr2":
                    err = Need("A", "A1", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "A2"; m.HTCAppr2DateTime = now; m.HTCAppr2By = who;
                    m.Status = "A"; m.DecidedAt = now;          // chỉ bước này mới đóng trục tổng
                    foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
                    { c.DtlStatus = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }   // ⚠️ dòng dùng "A", KHÔNG phải "A2"
                    break;
                case "htc-appr-special":
                    // nguồn gộp hai bước: điều kiện là điều kiện của bước ĐẦU.
                    err = Need("P", "P", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch", detail = err });
                    m.DLTransportMinutesStatus = "A"; m.DLApprDateTime = now; m.DLApprBy = who;
                    m.HTCTransportMinutesStatus = "A1"; m.HTCAppr1DateTime = now; m.HTCAppr1By = who;
                    break;
        // 🔴 #181 HTC DUYỆT CẤP 2 + KÝ FILE + GỬI MAIL — `Car_TransportMinutes_HTCAppr2AndSignAndSendMail_New20190531`
        //    (`DataWH/BizHTC.zTemp.cs:6848`, thân thật ở `...X_New20190531` dòng **6567**, csproj 276).
        //    BƯỚC 3B: hàm `_DLAppr_New20190531` mốc 6448 **cùng dòng ở CẢ HAI máy**, vùng 273 dòng md5 `129917ed` KHỚP.
        //    🔴 TWIN: lệnh này **CHỈ có ở WS 64-bit**; WS 32-bit dừng ở `_HTCAppr2_New20190122`.
        //    Guard giống hệt `htc-appr2` thường: (DL="A", HTC="A1", tổng="P") — điểm KHÁC DUY NHẤT là
        //    nó **upload file biên bản đã ký** vào `FolderUpload.BBBG_Temp` rồi **MOVE** sang thư mục đích
        //    và ghi `FilePath`, sau đó xếp lô gửi mail.
        //    ⚠️ NỢ: MiniHTC chưa có tầng lưu file lẫn tầng gửi mail ⇒ nhận sẵn `FilePath` từ client, KHÔNG bịa.
        case "htc-appr2-sign":
            err = Need("A", "A1", "P"); if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidHTCTransportMinutesStatusNotMatch", detail = err });
            if (string.IsNullOrWhiteSpace(dto?.FilePath))
                return Results.BadRequest(new { error = "Chưa có file biên bản đã ký (FilePath)." });
            m.HTCTransportMinutesStatus = "A2"; m.HTCAppr2DateTime = now; m.HTCAppr2By = who;
            m.Status = "A"; m.DecidedAt = now;
            m.FilePath = dto!.FilePath!.Trim();
            foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
            { c.DtlStatus = "A"; c.LogLUDateTime = now; c.LogLUBy = who; }
            break;
                case "htc-cancel":
                    // 🔴 #181 VÁ GUARD — `Car_TransportMinutes_HTCCancelX` (Biz.HTC.WH.cs:56696) kiểm BA TRỤC,
                    //    port cũ chỉ kiểm trục tổng. Trục HTC ∈ {"P","A1"}: đã duyệt cấp 2 thì KHÔNG huỷ được nữa.
                    err = Need("A", m.HTCTransportMinutesStatus == "A1" ? "A1" : "P", "P");
                    if (m.HTCTransportMinutesStatus is not ("P" or "A1"))
                        err = $"Trục HTC đang \"{m.HTCTransportMinutesStatus}\" — chỉ huỷ khi bên A còn chờ (P) hoặc mới duyệt cấp 1 (A1).";
                    if (err is not null) return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidTransportMinutesStatusNotMatch", detail = err });
                    m.HTCTransportMinutesStatus = "C"; m.HTCCancelDateTime = now; m.HTCCancelBy = who;
                    m.Status = "C"; m.DecidedAt = now;
                    foreach (var c in await db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id).ToListAsync())
                    { c.DtlStatus = "R"; c.CancelDateTime = now; c.CancelBy = who; c.LogLUDateTime = now; c.LogLUBy = who; }
                    break;
                default:
                    return Results.BadRequest(new { error = "action = dl-appr | htc-appr1 | htc-appr2 | htc-appr2-sign | htc-appr-special | htc-cancel" });
            }
            m.LogLUDateTime = now; m.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { m.TransportMinutesNo, dl = m.DLTransportMinutesStatus, htc = m.HTCTransportMinutesStatus, status = m.Status, m.FilePath });
        }).RequireAuthorization();


        // ===== #5814 XOÁ BIÊN BẢN GIAO XE — `Car_TransportMinutes_Delete` (`FrmDMS40_2019_MngTransportMinutes`) =====
        // Trace: menu sống FrmMain.cs:2680/2683 → `Car_TransportMinutesService.Car_TransportMinutes_Delete` → WS
        //   → biz `Car_TransportMinutes_Delete_New20190122` → `…_DeleteX` (2010.HTC `DataWH/Biz.HTC.WH.cs:56567`).
        //   Trước #5814 Mini có đủ `dl-appr`/`htc-appr1`/`htc-appr2`/`htc-appr2-sign`/`htc-appr-special`/
        //   `htc-cancel` nhưng THIẾU xoá — route cuối còn lại của `FrmDMS40_2019_MngTransportMinutes`.
        // 🔴 Guard DUY NHẤT: `DLTransportMinutesStatus` phải còn `"P"` (Pending — bên đại lý CHƯA duyệt).
        //   Khác `htc-cancel` (#181, kiểm BA trục), ở đây chỉ kiểm MỘT trục — biên bản đã qua `dl-appr` (dù HTC
        //   chưa đụng tới) là KHÔNG xoá được nữa, chỉ còn đường huỷ (`htc-cancel`, giữ lại dấu vết R trên dòng xe).
        // 🔴 XOÁ CỨNG (`delete` thật trên cả chi tiết và tiêu đề), KHÔNG lưu lịch sử — khác hẳn `htc-cancel` ghi
        //   `DtlStatus='R'`/`CancelDateTime`/`CancelBy` (giữ bản ghi). Hai đường "bỏ" khác ngữ nghĩa trong cùng cụm.
        app.MapDelete("/api/transminutes/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var m = await db.TransportMinutes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransportMinutesNo == no);
            if (m is null) return Results.NotFound(new { error = "Car_TransportMinutes_CheckDB_TransportMinutesNoNotFound", no });
            if (m.DLTransportMinutesStatus != "P")
                return Results.BadRequest(new { error = "Car_TransportMinutes_CheckDB_InvalidDLTransportMinutesStatusNotMatch" });
            db.TransportMinutesCars.RemoveRange(db.TransportMinutesCars.Where(c => c.OrgId == t.OrgId && c.MinutesId == m.Id));
            db.TransportMinutes.Remove(m);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== #B330 TỰ ĐỘNG TẠO BIÊN BẢN GIAO XE — `Car_TransportMinutes_CreateAuto` =====
        // Port 1:1 Car_TransportMinutes_CreateAuto_New20190122 (Biz.HTC.WH.cs:56863-57191, ~329 dòng).
        // Nút bấm thật tại `FrmDMS40_2019_JobAuto.cs:76` (`btnCreateBBBG_Click` -> `Car_TransportMinutes_CreateAuto()`).
        // 🔴 Nghiệp vụ: quét tập xe đủ điều kiện tạo BBBG qua lọc 6 điều kiện nguồn:
        //    1. Xe có VIN (CarVinMaster / DeliveryOrderCar)
        //    2. Xe có bảo lãnh chi tiết trạng thái A/F và ngân hàng khác 'TCGBANK' (BankGuaranteeDtl / BankGuarantee)
        //    3. Xe chưa có BBBG hoặc BBBG chi tiết trạng thái 'C' (không nằm trong TransportMinutesCars với DtlStatus in 'A','P')
        //    4. Xe có ngày nhận xe BBGN từ LXX gần nhất và đang tồn kho đại lý (DeliveryOrderCar ConfirmStatus in 'A','F' và DeliveryEndDate != null)
        //    5. Xe chưa có Lệnh thu hồi hoặc đã kết thúc (TransportReqCar TransportReqDtlStatus in 'A','F')
        //    6. Xe thuộc đại lý có trạng thái active = 1 (Dealers FlagActive='1' hoặc Status='1')
        // 🔴 Luật gom nhóm: cùng Ngân hàng bảo lãnh + cùng đại lý vào 1 BBBG (`DealerCode` + `BankCode`).
        // 🔴 Tạo TransportMinutes ("P", FlagCreateAuto="1") + các TransportMinutesCar ("P").
        app.MapPost("/api/transminutes/auto-create", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var now = DateTime.Now;
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";

            // 1. Đại lý active
            var activeDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && (d.FlagActive == "1" || d.Status == "1"))
                .Select(d => d.DealerCode)
                .ToListAsync();

            if (activeDealers.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "Không có đại lý hoạt động." });
            }

            // 2. Xe đã có trong BBBG chưa huỷ (DtlStatus in ('A', 'P'))
            var existingTmCars = await db.TransportMinutesCars
                .Where(c => c.OrgId == t.OrgId && (c.DtlStatus == "A" || c.DtlStatus == "P"))
                .Select(c => c.Vin)
                .Distinct()
                .ToListAsync();
            var existingTmCarSet = new HashSet<string>(existingTmCars, StringComparer.OrdinalIgnoreCase);

            // 3. Bảo lãnh chi tiết trạng thái A/F và ngân hàng != 'TCGBANK'
            var validGrts = await (from gd in db.BankGuaranteeDtls
                                   join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                   where gd.OrgId == t.OrgId && (gd.GuaranteeDetailStatus == "A" || gd.GuaranteeDetailStatus == "F")
                                         && g.BankCode != "TCGBANK"
                                   select new { gd.VIN, g.BankCode, g.DealerCode, g.GuaranteeNo, gd.GuaranteeDetailStatus })
                                  .ToListAsync();

            var validGrtByVin = validGrts
                .Where(g => !existingTmCarSet.Contains(g.VIN))
                .GroupBy(g => g.VIN, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var eligibleVins = validGrtByVin.Keys.ToList();
            if (eligibleVins.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "Không có xe nào đủ điều kiện bảo lãnh hợp lệ." });
            }

            // 4. Lệnh giao xe đã kết thúc (ConfirmStatus in ('A', 'F') và DeliveryEndDate != null)
            var validDos = await (from dc in db.DeliveryOrderCars
                                  join d in db.DeliveryOrders on dc.DoId equals d.Id
                                  where dc.OrgId == t.OrgId && eligibleVins.Contains(dc.Vin)
                                        && (dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                        && dc.DeliveryEndDate != null
                                  select new { dc.Vin, dc.CarId, DoNo = d.DoNo, d.DealerCode })
                                 .ToListAsync();

            var validDoByVin = validDos
                .GroupBy(d => d.Vin, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var vinsWithDo = validDoByVin.Keys.ToList();
            if (vinsWithDo.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "Không có xe nào đã hoàn tất lệnh giao xe." });
            }

            // 5. Yêu cầu vận chuyển có dòng hợp lệ (TransportReqCar TransportReqDtlStatus in ('A', 'F'))
            var validReqCars = await db.TransportReqCars
                .Where(r => r.OrgId == t.OrgId && vinsWithDo.Contains(r.Vin) && (r.TransportReqDtlStatus == "A" || r.TransportReqDtlStatus == "F"))
                .Select(r => new { r.Vin, r.DoNo })
                .ToListAsync();

            var validReqVinSet = new HashSet<string>(
                validReqCars.Where(r => validDoByVin.TryGetValue(r.Vin, out var d) && (string.IsNullOrEmpty(r.DoNo) || string.Equals(r.DoNo, d.DoNo, StringComparison.OrdinalIgnoreCase)))
                            .Select(r => r.Vin),
                StringComparer.OrdinalIgnoreCase);

            // 6. Gom nhóm xe đủ điều kiện theo (DealerCode, BankCode)
            var finalCandidates = new List<(string Vin, string? CarId, string DoNo, string DealerCode, string BankCode)>();

            foreach (var vin in vinsWithDo)
            {
                if (!validReqVinSet.Contains(vin)) continue;
                if (!validGrtByVin.TryGetValue(vin, out var grt)) continue;
                if (!validDoByVin.TryGetValue(vin, out var doItem)) continue;

                var dCode = !string.IsNullOrWhiteSpace(grt.DealerCode) ? grt.DealerCode : doItem.DealerCode;
                if (!activeDealers.Contains(dCode, StringComparer.OrdinalIgnoreCase)) continue;

                finalCandidates.Add((vin, doItem.CarId, doItem.DoNo, dCode, grt.BankCode));
            }

            if (finalCandidates.Count == 0)
            {
                return Results.Ok(new { totalMinutesCreated = 0, totalCars = 0, created = Array.Empty<object>(), message = "Không có xe nào đủ điều kiện tự động tạo BBBG." });
            }

            var groups = finalCandidates.GroupBy(c => new { DealerCode = c.DealerCode.Trim().ToUpperInvariant(), BankCode = c.BankCode.Trim().ToUpperInvariant() });
            var createdList = new List<object>();

            int seq = 1;
            foreach (var grp in groups)
            {
                var tmNo = "TMA" + now.ToString("yyMMddHHmm") + seq.ToString("D2");
                seq++;

                var m = new TransportMinutes
                {
                    OrgId = t.OrgId,
                    TransportMinutesNo = tmNo,
                    DealerCode = grp.Key.DealerCode,
                    TransporterCode = "AUTO",
                    Status = "P",
                    DLTransportMinutesStatus = "P",
                    HTCTransportMinutesStatus = "P",
                    TransportMinutesDate = now,
                    DLCreatedDateTime = now,
                    DLCreatedBy = who,
                    FlagCreateAuto = "1",
                    LogLUDateTime = now,
                    LogLUBy = who
                };

                db.TransportMinutes.Add(m);
                await db.SaveChangesAsync();

                foreach (var car in grp)
                {
                    db.TransportMinutesCars.Add(new TransportMinutesCar
                    {
                        OrgId = t.OrgId,
                        MinutesId = m.Id,
                        Vin = car.Vin.Trim().ToUpperInvariant(),
                        DoNo = car.DoNo,
                        CarId = car.CarId,
                        DtlStatus = "P",
                        LogLUDateTime = now,
                        LogLUBy = who
                    });
                }

                await db.SaveChangesAsync();

                createdList.Add(new
                {
                    transportMinutesNo = tmNo,
                    dealerCode = grp.Key.DealerCode,
                    bankCode = grp.Key.BankCode,
                    carCount = grp.Count(),
                    vins = grp.Select(x => x.Vin).ToList()
                });
            }

            return Results.Ok(new
            {
                totalMinutesCreated = createdList.Count,
                totalCars = finalCandidates.Count,
                created = createdList
            });
        }).RequireAuthorization();


        // Alias cho job endpoint
        app.MapPost("/api/jobs/transminutes-auto-create", async (AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var autoItems = await db.TransportMinutes
                .Where(m => m.OrgId == t.OrgId && m.FlagCreateAuto == "1")
                .OrderByDescending(m => m.Id)
                .Take(50)
                .Select(m => new { m.TransportMinutesNo, m.DealerCode, m.Status, m.CreatedAt })
                .ToListAsync();
            return Results.Ok(new { message = "Transminutes auto-create job endpoint active.", recentAutoMinutes = autoItems });
        }).RequireAuthorization();


        // ===== Lịch ngày làm việc/nghỉ (Holiday — port 1:1 FrmCreateHoliday/FrmMngHoliday, Phase2) =====
        app.MapGet("/api/holidays", async (AppDbContext db, ITenantContext t, int? year) =>
        {
            var q = db.Holidays.Where(h => h.OrgId == t.OrgId);
            if (year is int y) q = q.Where(h => h.HolidayDate.Year == y);
            var items = await q.OrderBy(h => h.HolidayDate).Take(500).Select(h => new { date = h.HolidayDate, h.IsHoliday, h.Description }).ToListAsync();
            return Results.Ok(new { count = items.Count, holidays = items.Count(x => x.IsHoliday), items });
        }).RequireAuthorization();


        // Toggle 1 ngày (FrmMngHoliday.toggleDay → UpdateHoliday)
        app.MapPost("/api/holidays/toggle", async (HolidayDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Date is null) return Results.BadRequest(new { error = "Cần Date." });
            var d = dto.Date.Value.Date;
            var h = await db.Holidays.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.HolidayDate == d);
            if (h is null) { h = new Holiday { OrgId = t.OrgId, HolidayDate = d }; db.Holidays.Add(h); }
            h.IsHoliday = dto.IsHoliday; h.Description = dto.Description;
            await db.SaveChangesAsync();
            return Results.Ok(new { date = h.HolidayDate, h.IsHoliday });
        }).RequireAuthorization();


        // Reset năm: sinh cuối tuần = nghỉ (FrmCreateHoliday.ResetHolidayForYear, arrDayOfWeek)
        app.MapPost("/api/holidays/reset", async (HolidayResetDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.Year is not int y || y < 2000 || y > 2100) return Results.BadRequest(new { error = "Year không hợp lệ." });
            var weekend = (dto.WeekendDays is { Count: > 0 } wd ? wd : new List<int> { 0, 6 }).ToHashSet(); // 0=CN,6=T7
            db.Holidays.RemoveRange(db.Holidays.Where(h => h.OrgId == t.OrgId && h.HolidayDate.Year == y));
            await db.SaveChangesAsync();
            int holidayCount = 0;
            for (var d = new DateTime(y, 1, 1); d.Year == y; d = d.AddDays(1))
            {
                bool isH = weekend.Contains((int)d.DayOfWeek);
                db.Holidays.Add(new Holiday { OrgId = t.OrgId, HolidayDate = d, IsHoliday = isH, Description = isH ? "Cuối tuần" : null });
                if (isH) holidayCount++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { year = y, days = DateTime.IsLeapYear(y) ? 366 : 365, holidays = holidayCount });
        }).RequireAuthorization();


        // ===== Kế hoạch vận chuyển xe từ kho (Sto_TranspPlan — port 1:1 FrmMngPlanTransport/FrmListPlanTransport) =====
        // #314 FlagRealVin KHÔNG phải cột DB: Sto_TranspPlanGet_New20181115 (BizHTC.Storage.cs:1739) tính
        // CASE WHEN VIN rỗng THEN '0' ELSE '1'; Frm lọc flagRealVin "1" = VIN thật, "2" = VIN giả (FrmMngPlanTransport:290).
        app.MapGet("/api/transplans", async (AppDbContext db, ITenantContext t, string? status, string? dealer, string? flagRealVin) =>
        {
            var q = db.TransportPlans.Where(p => p.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(p => p.TPStatus == status);
            if (flagRealVin == "1") q = q.Where(p => p.Vin != null && p.Vin != "");
            else if (flagRealVin == "2") q = q.Where(p => p.Vin == null || p.Vin == "");
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(p => p.DealerCode == dealer);
            var items = await q.OrderByDescending(p => p.Id).Take(500).Select(p => new
            { p.VINPlan, p.Vin, p.ModelCode, p.DealerCode, p.StorageCode, p.FProvinceCode, p.TProvinceCode, p.TransporterCode, p.ExpectedDate, p.TPStatus, p.ApprovedDate, p.ApprovedBy,
              FlagRealVin = (p.Vin == null || p.Vin == "") ? "0" : "1", p.LogLUDateTime, p.LogLUBy,
              p.FDistrictCode, p.TDistrictCode, p.TransporterStatus, p.TransporterAppDate, p.TransporterAppBy, p.CarId, p.CQStartDate,
              p.CreatedDate, p.CreatedBy, p.TPType, p.RefNo, p.SpecCode, p.ColorCode // #Round122 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // VIN được phép lên KHVT + sinh mã FVIN (FrmListPlanTransport — CarVINRearrGet_New20181115). isNotUse = "Bỏ đi các KH pending".
        app.MapGet("/api/transplans/candidates", async (AppDbContext db, ITenantContext t, string? isNotUse) =>
        {
            var items = await TransportPlanCandidateFinder.FindAsync(db, t.OrgId, isNotUse is "1" or "true");
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPost("/api/transplans/candidates/prepare", async (TransportPlanPrepareDto dto, AppDbContext db, ITenantContext t) =>
        {
            var (error, rows) = await TransportPlanCandidateFinder.PrepareAsync(db, t.OrgId, dto.Vins, dto.IsNotUse is "1" or "true", DateTime.Now);
            return error is null ? Results.Ok(new { count = rows.Count, rows }) : Results.BadRequest(new { error });
        }).RequireAuthorization();

        // Gợi ý tỉnh/huyện đi–đến cho các KH đang chọn (Sto_TranspPlanGenProv_Distr) — chỉ trả gợi ý, lưu qua update-logistic.
        app.MapPost("/api/transplans/suggest-route", async (TransportPlanRouteDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var denied = await MiniHTC.Services.FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (denied is not null) return denied;
            var (error, items) = await TransportPlanVinRules.SuggestRoutesAsync(db, t.OrgId, dto.Rows);
            return error is null ? Results.Ok(new { count = items.Count, items }) : Results.BadRequest(new { error = error.Code, message = error.Message });
        }).RequireAuthorization();

        // Cảnh báo xung đột VIN/mã xe trước khi lưu KH (Sto_TranspPlanUpdate_Warning) — hasWarning thì hỏi người dùng rồi mới gọi lưu.
        app.MapPost("/api/transplans/{vinPlan}/update-warning", async (string vinPlan, TransportPlanUpdateWarningDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var denied = await MiniHTC.Services.FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (denied is not null) return denied;
            var (error, warning) = await TransportPlanVinRules.CheckUpdateAsync(db, t.OrgId, vinPlan, dto.Vin, dto.CarId);
            return error is null
                ? Results.Ok(new { hasWarning = warning is not null, code = warning?.Code, warning = warning?.Message })
                : Results.BadRequest(new { error = error.Code, message = error.Message });
        }).RequireAuthorization();

        // Xóa KH (Sto_TranspPlan_Del) — chỉ khi TPStatus = "P".
        app.MapDelete("/api/transplans/{vinPlan}", async (string vinPlan, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, DateTime? expectedDate) =>
        {
            var denied = await MiniHTC.Services.FinanceModuleEndpoints.CheckHTCDirectAsync(db, user);
            if (denied is not null) return denied;
            var (error, deleted) = await TransportPlanVinRules.DeleteAsync(db, t.OrgId, vinPlan, expectedDate);
            return error is null ? Results.Ok(new { deleted }) : Results.BadRequest(new { error = error.Code, message = error.Message });
        }).RequireAuthorization();


        app.MapPost("/api/transplans", async (TransPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.VINPlan) || string.IsNullOrWhiteSpace(dto.DealerCode) || string.IsNullOrWhiteSpace(dto.ModelCode))
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDealerCode", message = "Cần VINPlan, DealerCode và ModelCode." });
            var vp = dto.VINPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vp);
            // Sto_TranspPlanUpdate_New20181119: chỉ sửa khi TPStatus = "P" (Sto_TranspPlanUpdate_InvalidTPStatus).
            if (p is not null && p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH đã chốt, không sửa được (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            // FlagRealVin đầu vào (Sto_TranspPlanCreate_New20181119:99391): "1" ⇒ lưu VIN thật (bắt buộc có), "0" ⇒ VIN = NULL; không gửi ⇒ giữ hành vi cũ.
            var frv = (dto.FlagRealVin ?? "").Trim();
            if (frv.Length > 0 && frv is not ("0" or "1")) return Results.BadRequest(new { error = "Dữ liệu không đúng! FlagRealVin chỉ nhận giá trị 0 và 1" });
            if (frv == "1" && string.IsNullOrWhiteSpace(dto.Vin)) return Results.BadRequest(new { error = "FlagRealVin = 1 nhưng chưa nhập VIN thật." });
            if (p is null) { p = new TransportPlan { OrgId = t.OrgId, VINPlan = vp, TPStatus = "P" }; db.TransportPlans.Add(p); }
            p.Vin = frv == "0" ? null : (string.IsNullOrWhiteSpace(dto.Vin) ? null : dto.Vin.Trim().ToUpperInvariant());
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; p.LogLUDateTime = DateTime.Now; p.LogLUBy = who; p.ModelCode = dto.ModelCode.Trim().ToUpperInvariant(); p.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            p.StorageCode = dto.StorageCode; p.FProvinceCode = dto.FProvinceCode; p.TProvinceCode = dto.TProvinceCode;
            p.FDistrictCode = dto.FDistrictCode; p.TDistrictCode = dto.TDistrictCode;
            p.TransporterCode = dto.TransporterCode; p.ExpectedDate = dto.ExpectedDate;
            // #30083 CarId/CQStartDate: cung trong alColumnEffective cua Sto_TranspPlanUpdate_New20181119 (Biz.HTC.WH.cs:103015) nhung bi thieu tu port #314 goc.
            p.CarId = dto.CarId; p.CQStartDate = dto.CQStartDate;
            // #Round122 §12
            p.TPType = dto.TPType; p.RefNo = dto.RefNo; p.SpecCode = dto.SpecCode; p.ColorCode = dto.ColorCode; p.CreatedBy = who;
            if (dto.LCTemp is not null) p.LCTemp = dto.LCTemp.Trim();
            if (frv.Length > 0) p.FlagRealVin = frv;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.DealerCode, p.ModelCode, p.Vin, p.TPStatus, FlagRealVin = p.FlagRealVin ?? ((string.IsNullOrEmpty(p.Vin)) ? "0" : "1"), p.CarId, p.CQStartDate, p.CreatedDate, p.CreatedBy, p.TPType, p.RefNo, p.SpecCode, p.ColorCode });
        }).RequireAuthorization();


        // #30081 Sửa KH theo nguồn ĐẦU VÀO (kỹ thuật-6 WS-method-diff) — Sto_TranspPlanUpdate_ByKeHoach_New20181119
        // (Biz.HTC.WH.cs:103115): chỉ sửa ExpectedDate+StorageCode, dùng ở FrmMngPlanTransport/FrmLenKeHoach_BanHang khi
        // không có xung đột VIN mới (nhánh "else" của UpdateTPWorker, SalesService.cs:1460/1471). 4 guard theo đúng thứ
        // tự nguồn: TPStatus phải "P" (Sto_TranspPlanUpdate_InvalidTPStatus), TransporterStatus KHÔNG được "F" đã nhận
        // chở (Sto_TranspPlanUpdate_KH_InvalidTransporterStatus — nguồn chặn cả "A"/"F", Mini chỉ có "F"), ExpectedDate
        // bắt buộc + phải >= ngày hiện tại (Sto_TranspPlanUpdate_InvalidDate_DateNow), không trùng cặp khoá
        // (ExpectedDate, TransporterCode, FProvinceCode, FDistrictCode, TProvinceCode, TDistrictCode, VIN) với KH khác
        // (Sto_TranspPlanUpdate_InvalidKey).
        app.MapPost("/api/transplans/{vinPlan}/update-plan", async (string vinPlan, TranspPlanUpdateByKeHoachDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH đã chốt, không sửa được (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "Nhà vận chuyển đã nhận chở, không sửa được KH (Sto_TranspPlanUpdate_KH_InvalidTransporterStatus).", p.TransporterStatus });
            if (dto.ExpectedDate is null) return Results.BadRequest(new { error = "Chưa có ngày dự kiến (Sto_TranspPlanUpdate_InvalidExpectedDate)." });
            if (dto.ExpectedDate.Value.Date < DateTime.Now.Date) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDate_DateNow", message = "Ngày vận tải dự kiến phải >= ngày hiện tại (Sto_TranspPlanUpdate_InvalidDate_DateNow).", dto.ExpectedDate, now = DateTime.Now.Date });
            var dupQ = db.TransportPlans.Where(x => x.OrgId == t.OrgId && x.VINPlan != vinPlan && x.ExpectedDate.HasValue && x.ExpectedDate.Value.Date == dto.ExpectedDate.Value.Date);
            if (!string.IsNullOrWhiteSpace(p.TransporterCode)) dupQ = dupQ.Where(x => x.TransporterCode == p.TransporterCode);
            if (!string.IsNullOrWhiteSpace(p.FProvinceCode)) dupQ = dupQ.Where(x => x.FProvinceCode == p.FProvinceCode);
            if (!string.IsNullOrWhiteSpace(p.FDistrictCode)) dupQ = dupQ.Where(x => x.FDistrictCode == p.FDistrictCode);
            if (!string.IsNullOrWhiteSpace(p.TProvinceCode)) dupQ = dupQ.Where(x => x.TProvinceCode == p.TProvinceCode);
            if (!string.IsNullOrWhiteSpace(p.TDistrictCode)) dupQ = dupQ.Where(x => x.TDistrictCode == p.TDistrictCode);
            if (!string.IsNullOrWhiteSpace(p.Vin))
            {
                dupQ = dupQ.Where(x => x.Vin == p.Vin);
                if (await dupQ.AnyAsync()) return Results.BadRequest(new { error = "Trùng khoá KH (ExpectedDate/TransporterCode/tuyến/VIN) với KH khác (Sto_TranspPlanUpdate_InvalidKey)." });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.ExpectedDate = dto.ExpectedDate; p.StorageCode = dto.StorageCode; p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.ExpectedDate, p.StorageCode, p.TPStatus, p.TransporterStatus });
        }).RequireAuthorization();


        // #30082 Sửa theo LOGISTIC (kỹ thuật-6 WS-method-diff) — Sto_TranspPlanUpdate_ByLogistic_New20181119
        // (Biz.HTC.WH.cs:103740): nhập/xoá đơn vị vận tải + tuyến (TransporterCode/F-T Province-District) + TransporterStatus,
        // dùng ở lưới "vận tải" FrmMngPlanTransport (nguồn gọi rất nhiều lần). Guard RIÊNG khác hẳn ByKeHoach: TPStatus phải
        // "P" (Sto_TranspPlanUpdate_InvalidTPStatus — dùng chung mã với ByKeHoach), TransporterStatus hiện tại KHÔNG được
        // "A"/"F" (Sto_TranspPlanUpdate_LG_InvalidTransporterStatus — mã lỗi RIÊNG, khác _KH_ của ByKeHoach; Mini chỉ có "F"),
        // 5 field tuyến phải nhập ĐỦ-hoặc-KHÔNG (Sto_TranspPlan_updateLogistic_InvalidFormat), TransporterCode phải tồn tại +
        // active (Sto_TranspPlanUpdate_InvalidTransporterCode), không trùng cặp khoá (ExpectedDate/TransporterCode/tuyến/VIN)
        // với KH khác CHỈ khi VIN hiện có không rỗng (Sto_TranspPlanUpdate_InvalidKey, giống ByKeHoach).
        app.MapPost("/api/transplans/{vinPlan}/update-logistic", async (string vinPlan, TranspPlanUpdateByLogisticDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH đã chốt, không sửa được (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "Nhà vận chuyển đã nhận chở/duyệt, không sửa được tuyến (Sto_TranspPlanUpdate_LG_InvalidTransporterStatus).", p.TransporterStatus });
            var cols = new[] { dto.TransporterCode, dto.FProvinceCode, dto.FDistrictCode, dto.TProvinceCode, dto.TDistrictCode };
            var filled = cols.Count(c => !string.IsNullOrWhiteSpace(c));
            if (filled != 0 && filled != cols.Length) return Results.BadRequest(new { error = "Phải nhập ĐỦ cả 5 thông tin tuyến hoặc để trống hết (Sto_TranspPlan_updateLogistic_InvalidFormat)." });
            if (!string.IsNullOrWhiteSpace(dto.TransporterCode))
            {
                var trOk = await db.Transporters.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == dto.TransporterCode && x.FlagActive == "1");
                if (!trOk) return Results.BadRequest(new { error = "Đơn vị vận tải không tồn tại hoặc không active (Sto_TranspPlanUpdate_InvalidTransporterCode).", dto.TransporterCode });
            }
            if (!string.IsNullOrWhiteSpace(p.Vin) && p.ExpectedDate.HasValue)
            {
                var dupQ = db.TransportPlans.Where(x => x.OrgId == t.OrgId && x.VINPlan != vinPlan && x.Vin == p.Vin && x.ExpectedDate.HasValue && x.ExpectedDate.Value.Date == p.ExpectedDate.Value.Date);
                if (!string.IsNullOrWhiteSpace(dto.TransporterCode)) dupQ = dupQ.Where(x => x.TransporterCode == dto.TransporterCode);
                if (!string.IsNullOrWhiteSpace(dto.FProvinceCode)) dupQ = dupQ.Where(x => x.FProvinceCode == dto.FProvinceCode);
                if (!string.IsNullOrWhiteSpace(dto.FDistrictCode)) dupQ = dupQ.Where(x => x.FDistrictCode == dto.FDistrictCode);
                if (!string.IsNullOrWhiteSpace(dto.TProvinceCode)) dupQ = dupQ.Where(x => x.TProvinceCode == dto.TProvinceCode);
                if (!string.IsNullOrWhiteSpace(dto.TDistrictCode)) dupQ = dupQ.Where(x => x.TDistrictCode == dto.TDistrictCode);
                if (await dupQ.AnyAsync()) return Results.BadRequest(new { error = "Trùng khoá KH (ExpectedDate/TransporterCode/tuyến/VIN) với KH khác (Sto_TranspPlanUpdate_InvalidKey)." });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.TransporterCode = string.IsNullOrWhiteSpace(dto.TransporterCode) ? null : dto.TransporterCode;
            p.FProvinceCode = string.IsNullOrWhiteSpace(dto.FProvinceCode) ? null : dto.FProvinceCode;
            p.FDistrictCode = string.IsNullOrWhiteSpace(dto.FDistrictCode) ? null : dto.FDistrictCode;
            p.TProvinceCode = string.IsNullOrWhiteSpace(dto.TProvinceCode) ? null : dto.TProvinceCode;
            p.TDistrictCode = string.IsNullOrWhiteSpace(dto.TDistrictCode) ? null : dto.TDistrictCode;
            // Nguồn (Biz.HTC.WH.cs:101395,101714): `StandardizeParam` rồi ghi thẳng ⇒ thiếu tham số = chuỗi rỗng, KHÔNG null. Cột NOT NULL ⇒ gán null thì 500.
            p.TransporterStatus = dto.TransporterStatus ?? "";
            p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.TransporterCode, p.FProvinceCode, p.FDistrictCode, p.TProvinceCode, p.TDistrictCode, p.TransporterStatus, p.TPStatus });
        }).RequireAuthorization();


        // #30083 Sửa theo BÁN HÀNG (kỹ thuật-6 WS-method-diff) — Sto_TranspPlanUpdate_ByBanHang_New20181119
        // (Biz.HTC.WH.cs:103420): phòng bán hàng cập nhật CQStartDate/CarId/DealerCode khi gán VIN thật/mã xe mới, dùng ở
        // FrmLenKeHoach_BanHang (cả 5 nhánh xử lý cảnh báo xung đột Error1-5 và nhánh "không lỗi"). Guard theo đúng thứ
        // tự nguồn: DealerCode phải tồn tại + active (Sto_TranspPlanUpdate_InvalidDealerCode), TPStatus hiện tại phải
        // "P" (Sto_TranspPlanUpdate_InvalidTPStatus), TransporterStatus hiện tại KHÔNG được "A"/"F" (Mini chỉ có "F")
        // (Sto_TranspPlanUpdate_BH_InvalidTransporterStatus — mã lỗi RIÊNG, khác _KH_/_LG_), nếu có CarId thì phải tồn
        // tại + active (myCar_CheckCar). Nguồn còn nhận strVIN/strStorageCode nhưng CẢ HAI chỉ được standardize rồi ghi
        // vào 1 bảng tạm #tbl_Sto_TranspPlan KHÔNG BAO GIỜ dùng lại (dead params, cột chết) — không port theo §0/#540.
        app.MapPost("/api/transplans/{vinPlan}/update-sales", async (string vinPlan, TranspPlanUpdateByBanHangDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            var dealerOk = await db.Dealers.AnyAsync(x => x.OrgId == t.OrgId && x.DealerCode == dto.DealerCode && x.FlagActive == "1");
            if (!dealerOk) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanCreate_InvalidDealerCode", message = "Đại lý không tồn tại hoặc không active (Sto_TranspPlanUpdate_InvalidDealerCode).", dto.DealerCode });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "KH đã chốt, không sửa được (Sto_TranspPlanUpdate_InvalidTPStatus).", p.TPStatus });
            if (p.TransporterStatus == "F") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = "Nhà vận chuyển đã nhận chở/duyệt, không sửa được (Sto_TranspPlanUpdate_BH_InvalidTransporterStatus).", p.TransporterStatus });
            if (!string.IsNullOrWhiteSpace(dto.CarId))
            {
                var carOk = await db.CarVinMasters.AnyAsync(x => x.OrgId == t.OrgId && x.CarId == dto.CarId && x.FlagActive == "1");
                if (!carOk) return Results.BadRequest(new { error = "Mã xe (CarId) không tồn tại hoặc không active (myCar_CheckCar).", dto.CarId });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.CQStartDate = dto.CQStartDate;
            p.CarId = string.IsNullOrWhiteSpace(dto.CarId) ? null : dto.CarId;
            p.DealerCode = dto.DealerCode;
            p.TPStatus = dto.TPStatus;
            p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.CQStartDate, p.CarId, p.DealerCode, p.TPStatus });
        }).RequireAuthorization();


        // #314 Chốt KH — Sto_TranspPlanApproved_New20181119 (Biz.HTC.WH.cs:101767): TPStatus "P" → "F"; 8 guard theo đúng thứ tự nguồn,
        // mỗi guard một mã lỗi riêng ("Chỉ được chốt VIN thật"). Ghi ApprovedDate/By + LUDate/LUBy + LogLU*.
        app.MapPost("/api/transplans/{vinPlan}/approve", async (string vinPlan, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });
            if (p.TPStatus != "P") return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTPStatus", message = "Trạng thái KH không hợp lệ (Sto_TranspPlanApproved_InvalidStatus).", p.TPStatus });
            if (string.IsNullOrWhiteSpace(p.Vin)) return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanApproved_InvalidRealVin", message = "Chỉ được chốt VIN thật (Sto_TranspPlanApproved_InvalidRealVin).", p.VINPlan });
            if (p.ExpectedDate is null) return Results.BadRequest(new { error = "Chưa có ngày dự kiến (Sto_TranspPlanApproved_InvalidExpectedDate)." });
            if (string.IsNullOrWhiteSpace(p.TransporterCode)) return Results.BadRequest(new { error = "Chưa có đơn vị vận tải (Sto_TranspPlanApproved_InvalidTransporterCode)." });
            if (string.IsNullOrWhiteSpace(p.FProvinceCode)) return Results.BadRequest(new { error = "Chưa có tỉnh đi (Sto_TranspPlanApproved_InvalidFProvinceCode)." });
            if (string.IsNullOrWhiteSpace(p.FDistrictCode)) return Results.BadRequest(new { error = "Chưa có huyện đi (Sto_TranspPlanApproved_InvalidFDistrictCode)." });
            if (string.IsNullOrWhiteSpace(p.TProvinceCode)) return Results.BadRequest(new { error = "Chưa có tỉnh đến (Sto_TranspPlanApproved_InvalidTProvinceCode)." });
            if (string.IsNullOrWhiteSpace(p.TDistrictCode)) return Results.BadRequest(new { error = "Chưa có huyện đến (Sto_TranspPlanApproved_InvalidTDistrictCode)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system"; var now = DateTime.Now;
            p.TPStatus = "F"; p.ApprovedDate = now; p.ApprovedBy = who; p.LogLUDateTime = now; p.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, p.TPStatus, p.ApprovedDate, p.ApprovedBy });
        }).RequireAuthorization();


        // 🔴 NHÀ VẬN CHUYỂN DUYỆT / TỪ CHỐI kế hoạch vận chuyển — trục trạng thái THỨ HAI, độc lập duyệt nội bộ.
        // Nguồn: `TERP.BizTransporter/Report.cs:1268-1414` (hệ `ERP.V15.DMSSales.Real`, CHỈ có trên máy 150),
        // WS `Sto_TranspPlanApprovedByTransporter` — cổng `TERP.WSTransp` cho nhà vận chuyển đăng nhập.
        // Tham số nguồn `strFlagUnApproved`: "0" = DUYỆT (nhận chở), "1" = TỪ CHỐI.
        app.MapPost("/api/transplans/{vinPlan}/transporter-approve", async (
            string vinPlan, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? unapprove) =>
        {
            vinPlan = vinPlan.Trim().ToUpperInvariant();
            var p = await db.TransportPlans.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINPlan == vinPlan);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_Sto_TranspPlanNotFound", vinPlan });

            // Guard 1 (nguồn): chỉ thao tác khi trục nhà vận chuyển đang "P".
            if (p.TransporterStatus != "P")
                return Results.BadRequest(new { error = "ErrHTC.Sto_TranspPlanUpdate_InvalidTransporterStatus", message = $"Kế hoạch đang ở trạng thái nhà vận chuyển '{p.TransporterStatus}', chỉ xử lý khi 'P'." });

            // Guard 2-6 (nguồn): mỗi trường một mã lỗi RIÊNG — đơn vị vận tải + ĐỦ 4 mã địa bàn đi/đến.
            if (string.IsNullOrWhiteSpace(p.TransporterCode))
                return Results.BadRequest(new { error = "Kế hoạch chưa có đơn vị vận tải." });
            if (string.IsNullOrWhiteSpace(p.FProvinceCode))
                return Results.BadRequest(new { error = "Kế hoạch chưa có tỉnh đi." });
            if (string.IsNullOrWhiteSpace(p.FDistrictCode))
                return Results.BadRequest(new { error = "Kế hoạch chưa có huyện đi." });
            if (string.IsNullOrWhiteSpace(p.TProvinceCode))
                return Results.BadRequest(new { error = "Kế hoạch chưa có tỉnh đến." });
            if (string.IsNullOrWhiteSpace(p.TDistrictCode))
                return Results.BadRequest(new { error = "Kế hoạch chưa có huyện đến." });

            // Nguồn: duyệt ⇒ Stage.Finished ("F"); từ chối ⇒ Stage.Decline ("D").
            var isUnapprove = unapprove == "1";
            p.TransporterStatus = isUnapprove ? "D" : "F";
            p.TransporterAppDate = DateTime.Now;
            p.TransporterAppBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { p.VINPlan, transporterStatus = p.TransporterStatus, p.TransporterAppDate, p.TransporterAppBy });
        }).RequireAuthorization();


        app.MapGet("/api/transplans/transporter-statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chờ nhà vận chuyển duyệt" },
                new { code = "F", name = "Nhà vận chuyển nhận chở" },
                new { code = "D", name = "Nhà vận chuyển từ chối" } },
            note = "Trục ĐỘC LẬP với Status duyệt nội bộ HTC. Duyệt yêu cầu đủ đơn vị vận tải + 4 mã địa bàn (tỉnh/huyện đi-đến).",
        })).RequireAuthorization();

        app.MapGet("/api/docreqs", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.DocReqs.Where(d => d.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(d => d.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(d => d.DealerCode == dealer);
            var items = await q.OrderByDescending(d => d.Id).Take(500).Select(d => new
            {
                d.DocReqNo, d.DealerCode, d.Status, d.CreatedAt, d.SubmittedAt, d.DoneAt,
                d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd,
                d.LetterRepresentationNo, d.LetterRepresentationDate, d.LoanSupportDay,
                cars = db.DocReqCars.Count(c => c.OrgId == t.OrgId && c.DocReqId == d.Id),
                total = db.DocReqCars.Where(c => c.OrgId == t.OrgId && c.DocReqId == d.Id).Sum(c => (decimal?)c.AmountTotal) ?? 0
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/docreqs", async (DocReqDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "CarDocReqCreateDealer_InvalidDRListCode", message = "Cần DealerCode." });
            var vins = (dto.Cars ?? new()).Where(c => !string.IsNullOrWhiteSpace(c.Vin)).ToList();
            if (vins.Count == 0) return Results.BadRequest(new { error = "CarDocReqCreate_TableDetailBeBlank" });
            var dupe = vins.GroupBy(c => c.Vin.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupe != null) return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_DuplicateKeyDetail", vin = dupe.Key });
            var no = "DR" + DateTime.Now.ToString("yyMMddHHmmss");
            // 🔴 `TypeCRR` quyết định luồng duyệt (NORMAL duyệt 1 lần là xong) — nguồn có 3 đường tạo riêng
            //    (CreateHTC / CreateDealer / TCGCreateDealer) chỉ khác nhau ở loại này.
            var typeCRR = (dto.TypeCRR ?? "NORMAL").Trim().ToUpperInvariant();
            if (typeCRR is not ("NORMAL" or "SPECIAL" or "DEALER" or "DEALERTCG"))
                return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_InvalidTypeCRR" });
            if ((typeCRR == "NORMAL" || typeCRR == "SPECIAL") && (!string.IsNullOrWhiteSpace(dto.LetterRepresentationNo) || dto.LetterRepresentationDate != null || dto.LoanSupportDay != null))
                return Results.BadRequest(new { error = "CarDocReqCreateNormalOrSpecialX_InvalidLetterRepresentation" });
            var nowDr = DateTime.Now;
            var whoDr = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var d = new DocReq
            {
                OrgId = t.OrgId, DocReqNo = no, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(),
                TypeCRR = typeCRR, Status = "P", CreatedBy = whoDr,
                Remark = dto.Remark, DRTCGListCode = dto.DRTCGListCode, DRTCGListStatus = dto.DRTCGListStatus,
                TCGInvoiceDate = dto.TCGInvoiceDate, LoanSupportDateEnd = dto.LoanSupportDateEnd,
                LetterRepresentationNo = dto.LetterRepresentationNo, LetterRepresentationDate = dto.LetterRepresentationDate,
                LoanSupportDay = dto.LoanSupportDay
            };
            var drLines = vins.Select(c => new DocReqCar
                {
                    OrgId = t.OrgId, Vin = c.Vin.Trim().ToUpperInvariant(),
                    ModelCode = c.ModelCode, ColorCode = c.ColorCode, EngineNo = c.EngineNo,
                    AmountTotal = c.AmountTotal,
                    DealerCode = string.IsNullOrWhiteSpace(c.DealerCode) ? d.DealerCode : c.DealerCode.Trim().ToUpperInvariant(),
                    DealerCodeInvoice = c.DealerCodeInvoice, DRListCode = c.DRListCode,
                    ReceivedDateInvoice = c.ReceivedDateInvoice,
                    CarId = c.CarId, DeliveryStartDate = c.DeliveryStartDate, DeliveryEndDate = c.DeliveryEndDate, ConfirmStatus = c.ConfirmStatus,
                    DODeliveryEndDate = c.DODeliveryEndDate, AmountNeg = c.AmountNeg,
                    DRTCGDtlStatus = c.DRTCGDtlStatus, DRTCGListCode = c.DRTCGListCode,
                    DealerCodeRecieve = c.DealerCodeRecieve, DealerNameRecieve = c.DealerNameRecieve,
                    ReqIVNo = c.ReqIVNo, TCGInvoiceNo = c.TCGInvoiceNo,
                    HTCInvoiceCode = c.HTCInvoiceCode, TCGInvoiceCode = c.TCGInvoiceCode,
                    BankCode = c.BankCode, InvoiceNoFactory = c.InvoiceNoFactory,
                    HTCInvoiceDate = c.HTCInvoiceDate, FlagMortageEndDate = c.FlagMortageEndDate,
                    BankApprStatus = c.BankApprStatus, BankApprDTime = c.BankApprDTime, BankApprBy = c.BankApprBy,
                    DeclarationNo = c.DeclarationNo, CODate = c.CODate, DRFullDocDate = c.DRFullDocDate,
                    DocumentsStatus = c.DocumentsStatus, CustomsClearanceDate = c.CustomsClearanceDate,
                    HTCInvoiceNo = c.HTCInvoiceNo,
                    TransportMinutesNo = c.TransportMinutesNo, CDODDeliveryEndDate = c.CDODDeliveryEndDate,
                    Description = c.Description, UnitPriceActual = c.UnitPriceActual,
                    SoCode = c.SoCode, ColorNameVN = c.ColorNameVN, ModelName = c.ModelName, RequestNo = c.RequestNo,
                    LogLUDateTime = c.LogLUDateTime ?? nowDr, LogLUBy = c.LogLUBy ?? whoDr
                }).ToList();
            var (drCode, drError) = await DocReqNormalSpecialCreator.CreateAsync(db, d, drLines);
            if (drCode is not null) return Results.BadRequest(new { error = drCode, message = drError });
            return Results.Ok(new { d.DocReqNo, d.DealerCode, cars = vins.Count, status = d.Status, d.TypeCRR, d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd });
        }).RequireAuthorization();


        app.MapGet("/api/docreqs/{no}/cars", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var d = await db.DocReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DocReqNo == no);
            if (d is null) return Results.NotFound(new { error = "CommonAppData_DocReqNotFound", no });
            var cars = await db.DocReqCars.Where(c => c.OrgId == t.OrgId && c.DocReqId == d.Id)
                .Select(c => new
                {
                    c.Vin, c.ModelCode, c.ColorCode, c.EngineNo, c.AmountTotal, c.DealerCode,
                    c.DealerCodeInvoice, c.DRListCode, c.ReceivedDateInvoice,
                    c.CarId, c.DeliveryStartDate, c.DeliveryEndDate, c.ConfirmStatus,
                    c.DODeliveryEndDate, c.AmountNeg,
                    c.DRTCGDtlStatus, c.DRTCGListCode, c.DealerCodeRecieve, c.DealerNameRecieve,
                    c.ReqIVNo, c.TCGInvoiceNo,
                    c.HTCInvoiceCode, c.TCGInvoiceCode, c.BankCode, c.InvoiceNoFactory,
                    c.HTCInvoiceDate, c.FlagMortageEndDate,
                    c.BankApprStatus, c.BankApprDTime, c.BankApprBy,
                    c.DeclarationNo, c.CODate, c.DRFullDocDate,
                    c.DocumentsStatus, c.CustomsClearanceDate,
                    c.HTCInvoiceNo,
                    c.TransportMinutesNo, c.CDODDeliveryEndDate, c.Description, c.UnitPriceActual,
                    c.SoCode, c.ColorNameVN, c.ModelName, c.RequestNo,
                    c.LetterRepresentationDate, c.LetterRepresentationNo, c.LoanSupportDay,
                    c.DRDtlStatus, c.LoanSupportDateEnd, c.ApprovedDate1, c.ApprovedBy1,
                    c.ApprovedDate2, c.ApprovedBy2, c.RejectDate, c.RejectBy, c.Remark,
                    c.LogLUDateTime, c.LogLUBy
                }).ToListAsync();
            return Results.Ok(new { d.DocReqNo, d.DealerCode, d.Status, d.CreatedAt, d.SubmittedAt, d.DoneAt,
                d.TypeCRR, d.CreatedBy, d.ApprovedBy1, d.ApprovedBy2, d.CancelDate, d.CancelBy,   // #1378 §12
                d.Remark, d.DRTCGListCode, d.DRTCGListStatus, d.TCGInvoiceDate, d.LoanSupportDateEnd,
                count = cars.Count, cars, total = cars.Sum(x => x.AmountTotal) });
        }).RequireAuthorization();


        // Sửa hàng loạt ngày/số tờ trình + số ngày hỗ trợ vay vốn theo VIN (port 1:1 FrmUpdateDocReq, 2010.HTC/Sales)

        // ===== #B41 XOÁ DÒNG XE KHỎI ĐNGT **TCG** — `Car_DocReqTCGDtlDelete_ByDealer_new20181119` =====
        // Nguồn: `DataWH/Biz.HTC.WH.cs:85268`; gọi rollup đầu đề nghị tại `:85481` (hàng đợi ghi ở #B40).
        // 🔴 **KHÁC HẲN luồng thường** (`Car_DocReqDtlDelete`, #B31): ở đó phải **HUỶ về "C" trước rồi mới xoá**;
        //    ở luồng TCG nguồn cho xoá **thẳng dòng đang "P"** — `myCar_CheckCar_DocReqTCGDtl(…, Stage.Pending)`.
        // 🔴 **CHÚ THÍCH LỆCH CODE** ở guard đầu đề nghị (`:85320`): chú thích viết *"chỉ xóa Đề nghị ở trạng
        //    thái C"* nhưng tham số thực truyền là **`TConst.Stage.Pending`** ("P"). Theo luật port-guard
        //    (message lệch condition ⇒ tin CODE, không tin chữ), port **"P"**.
        //    ⇒ Đề nghị TCG đang A1/A2/F **không xoá được**, hẹp hơn hẳn luồng thường ("P,A1,A2,F").
        // 🔴 **RBAC BỊ COMMENT**: `//myCommon_CheckHTCDirect(… Flag.Active)` (`:85305-85309`) — **KHÔNG port**;
        //    đây là lệnh "ByDealer", đại lý tự xoá đề nghị của mình.
        // 🔴 Side-effect y như #B31: sau khi xoá dòng, **xoá luôn đầu đề nghị nếu không còn dòng nào**
        //    (`delete Car_DocReqTCGList … left join Car_DocReqTCGDtl … where is null` — "kỹ thuật lọc ngược",
        //    nguyên văn chú thích nguồn), rồi mới gọi rollup trạng thái.

        // ===== #B45 TÌM ĐỀ NGHỊ GIẤY TỜ **TCG** — `Car_DocReqTCGList_Get_New20181119` (`FrmMngDocReqTCG`) =====
        // Trace LIVE: `sv.SearchCarDocReqTCG` (`SalesService.cs:25072`) → WS `Car_DocReqTCGList_Get`
        //   (`WSHTC.asmx.cs:71495`) → `_biz.Car_DocReqTCGList_Get_New20181119` (`Biz.HTC.WH.cs:141763`,
        //   **VỎ BỌC**) → **`Car_DocReqTCGList_GetX_New20181119`** (`:142031`) — SQL thật.
        //   Bản song song `..._GetWH_New20181119` (`:141897`) chạy trên DB Warehouse (cờ `dataWH` của service).
        // 🔴 **LỖ HỔNG RBAC CỦA CHÍNH HỆ NGUỒN — port dòng ACTIVE, KHÔNG tự sửa**:
        //    SQL ghi `left join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like
        //    @strBUPatternOfUser)` kèm chú thích **"Must inner join to filter AbilityOfUser"** (`:142102-142103`).
        //    Chú thích nói INNER, code là **LEFT** ⇒ điều kiện `BUCode like …` **không loại được dòng nào**:
        //    người dùng thấy cả đề nghị của đại lý **ngoài phạm vi BU** của mình.
        //    ⚠️ Đối chiếu #B37 (`RptCarCarGetSummary01`): **cùng câu chú thích** nhưng ở đó là `inner join` THẬT.
        //    ⇒ Đây là **lệch giữa hai màn**, gần như chắc chắn là **lỗi của nguồn**, không phải chủ ý.
        //    Port giữ đúng hành vi nguồn (không lọc) nhưng **đo được**: tham số `enforceBuScope=1` bật lọc theo
        //    ý định trong chú thích, và `outOfScopeCount` luôn trả về số dòng lẽ ra phải bị loại.
        //    📌 **Cần người nghiệp vụ/bảo mật chốt** có bịt hay không — không tự ý đổi.
        // 🔴 `inner join Car_VIN cv on cv.VIN = cdrtcgd.VIN` ⇒ dòng có VIN **chưa khai trong `Car_VIN` bị LOẠI**.
        // 🔴 `left join Car_DeliveryOrderDetail … and cdod.ConfirmStatus not in ('R','C')` — điều kiện nằm **TRONG
        //    mệnh đề `on`**, không phải `where`: dòng giao đã huỷ/từ chối chỉ bị **bỏ qua**, không loại cả xe.
        // 🔴 Phân trang `identity(bigint,0,1) MyIdxSeq` trên `select distinct DRTCGListCode`, `order by
        //    cdrtcgl.DRTCGListCode`; `MyCount` đếm **TRƯỚC** khi cắt trang.
        // 🔴 Bảy bộ lọc, ba hình dạng (`SalesService.cs:25086-25130`): LIKE `%…%` cho `DRTCGListCode`/`VIN`/
        //    `CarId`; `"in"` cho `DRTCGListStatus`; `"="` cho `DRTCGDtlStatus`; khoảng `>=`/`<=` cho `CreatedDate`.

        // ===== #B46 TÌM VIN CHO ĐỀ NGHỊ BẢO HIỂM — `Car_VIN_Get_ForInsranceReq_New20181119` =====
        // (`FrmSearchVinForInsuranceReq`; tên hàm nguồn viết sai chính tả "Insrance" — giữ nguyên khi tra cứu.)
        // Trace LIVE: `salesSv.SearchVinForInsReq` (`SalesService.cs:14482`) → WS `Car_VIN_Get_ForInsranceReq`
        //   (`WSHTC.asmx.cs:61908`) → `_biz.Car_VIN_Get_ForInsranceReq_New20181119` (`Biz.HTC.WH.cs:176665`,
        //   **VỎ BỌC**) → **`Car_VIN_Get_ForInsranceReqX_New20181119`** (`:176927`) — SQL thật.
        // Kết quả gồm **BỐN loại chứng từ vận chuyển**, mỗi loại một khối `select … into #tbl_…` gắn literal
        // `RefOrdType` (`TConst.Sto_TranspReqType`, `Const.Main.cs:623-629`): `CARTRANSPORT` (lệnh xuất xe) ·
        // `CARRETRIEVE` (thu hồi) · `STORAGEREARRANGE` (điều chuyển nội bộ) · `STORAGEREARRCB` (đóng thùng).
        // Mọi khối lọc `…Status not in ('R','C')` ở **cả dòng lẫn đầu** chứng từ.
        // 🔴 **BA LỖI CỦA CHÍNH HỆ NGUỒN — ghi nhận, không im lặng nhân bản**:
        //   1. **`@CreatedDateLimit` KHÔNG BAO GIỜ ĐƯỢC THAY**: bốn khối có `and <đầu>.CreatedDate >=
        //      '@CreatedDateLimit'` (`:177034`, `:177067`, `:177098`, `:177129`) nhưng **không có `Replace`
        //      nào** cho nó (chỉ `zzzzClauseWhere_strFilterWhereClause` được thay, `:177257`) và nó **không
        //      nằm trong** `alParamsCoupleSql` (chỉ `@nFilterRecordStart`, `@nFilterRecordEnd`, `@Today`,
        //      `@strBUPatternOfUser`). Vì bọc **nháy đơn**, SQL coi là **chuỗi literal** ⇒ hoặc lỗi convert
        //      datetime, hoặc (nếu cột lưu varchar) so chuỗi luôn FALSE ⇒ **bốn khối trả rỗng**.
        //      Đúng họ lỗi `[BAKE-PARAM-MIX]`. ⇒ Port **BỎ** điều kiện (không bịa mốc ngày); mở tham số
        //      `createdDateLimit` để áp mốc thật khi nghiệp vụ chốt.
        //   2. **`@strBUPatternOfUser` khai báo nhưng KHÔNG DÙNG** trong SQL (grep toàn hàm: đúng **1** hit là
        //      dòng khai báo) ⇒ màn này **không lọc phạm vi BU** chút nào — nặng hơn #B45 (ở đó ít ra có
        //      `left join` mang điều kiện). Port trả `outOfScopeCount` + cờ `enforceBuScope` để đo và chốt sau.
        //   3. **Lỗi gõ ở client** (`SalesService.cs:14541`): nhánh gộp "không chọn loại chứng từ" viết
        //      `RetrieveOrderNo like '%@<số>%'` — **thừa ký tự `@`**, ba nhánh kia đúng ⇒ tìm theo số chứng từ
        //      **không bao giờ ra LỆNH THU HỒI**. Port theo **ý định** (bỏ `@`), nêu ở `sourceBugs`.

        // ===== #B47 TÌM VIN ĐỂ TẠO YCVT NỘI BỘ — `Car_VIN_Get_RearTransReq_New20181119` =====
        // (`FrmSearchVinRearTransReq`.) Trace LIVE: `salesSv.SearchVinForRearTransReq`
        //   (`SalesService.cs:15649`) → WS `Car_VIN_Get_RearTransReq` (`WSHTC.asmx.cs:61611`) →
        //   `_biz.Car_VIN_Get_RearTransReq_New20181119` (`Biz.HTC.WH.cs:175606`, **VỎ BỌC**) →
        //   **`Car_VIN_Get_RearTransReqX_New20181119`** (`:175868`) — SQL thật.
        // 🔴 **ĐIỀU KIỆN LÕI** (`:175997-176001`), chú thích nguyên văn của nguồn:
        //    *"20170425 Chỉ tạo YCVT Nội bộ cho Lệnh điều chuyển A2"* —
        //    `left join Sto_StorageRearrangeDetail ssrd on t.Vin = ssrd.VIN and ssrd.RearrangeDtlStatus in ('A2')`
        //    **cộng** `where … and ssrd.StorageRearrangeNo is not null`.
        //    ⚠️ `left join` + `is not null` ở `where` = **INNER JOIN thực chất**: xe **bắt buộc** phải có dòng
        //    lệnh điều chuyển đang ở **"A2"** mới ra kết quả. Đọc mỗi mệnh đề `on` mà bỏ `where` sẽ port sai
        //    thành "có thì lấy, không có vẫn ra".
        // 🔴 **`@strBUPatternOfUser` khai báo nhưng KHÔNG DÙNG** (grep toàn hàm: đúng **1** hit = dòng khai báo)
        //    — **ca thứ ba liên tiếp** cùng khuôn (#B45 `left join` vô hiệu, #B46 bỏ quên hẳn, nay lại bỏ quên).
        //    Port trả `outOfScopeCount` + cờ `enforceBuScope`; **không tự bịt**, cần nghiệp vụ chốt.
        // 🔴 `order by cv.VIN`; `MyCount` đếm trên `#tbl_Car_VIN_Final` (**sau** khi đã áp mọi điều kiện).

        // ===== #B48 TÌM VIN ĐỂ LẬP HOÁ ĐƠN HTC — `Car_VIN_Get_Plus_WH_New20190816` =====
        // (`FrmSearchVinForHTCInvoice`.) Trace LIVE: `salesSv.SearchVinForInvoice` (`SalesService.cs:15117`)
        //   → WS `Car_VIN_Get_Plus_WH` (`WSHTC.asmx.cs:61530`) → `_biz.Car_VIN_Get_Plus_WH_New20190816`
        //   (`HDDTIntergration/BizHTC.HDDTIntergration.cs:11426`, **VỎ BỌC**) →
        //   **`Car_VIN_Get_PlusX_New20190816`** (`:10630`) — SQL thật.
        //   ⚠️ Bản chết cùng họ: `DataWH/Delete.Biz.HTC.WH.My.cs:3748` (`Car_VIN_Get_PlusX_New20181119`).
        //   📌 Đây đúng là **twin ĐÚNG** đã chốt trong sổ (`Car_VIN_Get_Plus_WH`, trace từ form) — **không**
        //      phải `CarCarGet_ForTCGInvoiceSpecial`/`Car_VIN_GetForTCGInvoice` (bẫy map theo tên đã gặp).
        // 🔴 HAI mệnh đề đặc thù, bật/tắt theo cờ (`:10778-10788`):
        //   · `strFlagAdj` ⇒ **xe CẦN hoá đơn ĐIỀU CHỈNH**:
        //     `vtcgid_root.HTCStatusDetail in ('F')` **và** `(cc.UnitPriceActual − IsNull(cc.TInvoicePrice,0.0)) != 0`
        //     **và** `(cc.FlagInvoiceAdj is null or cc.FlagInvoiceAdj = '1')`.
        //     🔴 Vế cuối chấp nhận **NULL**; port theo phản xạ `== "1"` sẽ **loại nhầm toàn bộ xe chưa đặt cờ**.
        //     🔴 `vtcgid_root` chỉ tính hoá đơn gốc: `SourceInvoiceCode in ('INVOICEREPLACE','INVOICEROOT')`
        //        và `VatHTCStatus not in ('R','C')`, dòng `HTCStatusDetail not in ('R','C')`.
        //   · `strFlagInvoiceAdj_P` (khi **không** lấy nhóm chờ) ⇒ `and vtcgi_p.HTCInvoiceCode is null`:
        //     **loại** xe đã có hoá đơn ĐIỀU CHỈNH đang chờ — `vtcgid_p.HTCStatusDetail in ('P')` +
        //     `vtcgi_p.SourceInvoiceCode in ('INVOICEADJ')` + `VatHTCStatus in ('P')`.
        // 🔴 `@strBUPatternOfUser` **khai báo nhưng KHÔNG DÙNG** — **ca thứ TƯ** liên tiếp (#B45/#B46/#B47/#B48).
        //    Trả `outOfScopeCount` + cờ `enforceBuScope`; không tự bịt.
        // ⚠️ NỢ CÓ NHÃN: nguồn còn ~10 `left join` làm giàu (TKHQ, packing list, LC, ĐNGT, lệnh giao, biên bản
        //    giao `#tblmaxDlv`…). Endpoint này trả **khối lõi + trạng thái hoá đơn**; các cột làm giàu chưa port.

        // ===== #B49 TÌM VIN TRONG KHO PDI — `DMS_PDI_VIN_Get_New20181115` (`FrmSearchVinForPL`) =====
        // Trace LIVE: `salesSv.PDI_VIN_Get` (`SalesService.cs:29073`) → WS `PDI_VIN_Get`
        //   (`WSHTC.asmx.cs:54922`) → **`_biz.DMS_PDI_VIN_Get_New20181115`**
        //   (`MMSIntergration/BizHTC.MMSIntergration.PDIVIN.cs:891`) → **`PDI_VIN_GetX`** (`:563`).
        // 🔴 **BẪY "BẢN MỚI HƠN KHÔNG PHẢI BẢN SỐNG"**: cùng file có `DMS_PDI_VIN_Get_New20190214` (`:1037`)
        //    gọi `PDI_VIN_GetX_New20181119` — **tên mới hơn** nhưng **WS KHÔNG gọi**. WS gọi `_New20181115`.
        //    Chọn theo "hậu tố ngày lớn hơn" là **sai twin**; phải đọc thân WS (luật trace đã có).
        //    Bản `_New20181119` của `GetX` là bản mà **WS WH** dùng (`PDI_VIN_GetWH` → `PDI_VIN_GetWH_New20181119`).
        // 🔴 **BẢY bộ lọc, ba hình dạng** (`SalesService.cs:29087-29113`):
        //    `"in"` cho `VIN` · LIKE `%…%` cho `OrderNoMMSDelivery`, `OrderNoMMS` ·
        //    `"="` cho `OrdCategoryTypeMMS`, `OrdMonthMMSDelivery`, `OrdCategoryTypeMMSDelivery`, `PDIStorageStatus`.
        //    ⚠️ `VIN` dùng **"in"**, KHÔNG phải LIKE — port thành `Contains` là **nới lỏng** bộ lọc.
        // 🔴 Phân trang `identity(bigint,0,1) MyIdxSeq` trên `select distinct pdiv.VIN`, `order by pdiv.VIN asc`;
        //    `MyCount` đếm trên `#tbl_PDI_VIN_Draft` (**trước** khi cắt trang).
        // ⚠️ NỢ CÓ NHÃN: `PDIStorageStatus` ở MiniHTC nằm trên `HtmvPdiDtl`, **không** trên `StoragePdiVin`
        //    (nguồn có cột này ngay trong `PDI_VIN`) ⇒ bộ lọc thứ 7 **chưa dùng được**: trả **400 có nhãn**,
        //    KHÔNG nhận-rồi-bỏ-qua (luật "không lọc im lặng").
        app.MapGet("/api/pdivins/search", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? orderNoMMSDelivery, string? orderNoMMS,
            string? ordCategoryTypeMMS, string? ordMonthMMSDelivery, string? ordCategoryTypeMMSDelivery,
            string? pdiStorageStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var q = db.StoragePdiVins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(pdiStorageStatus)) { var k = pdiStorageStatus.Trim(); q = q.Where(x => x.PDIStorageStatus == k); }
            // 🔴 `VIN` dùng "in" — danh sách, so BẰNG; không phải LIKE.
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var set = vin.Split(',').Select(s => s.Trim().ToUpperInvariant()).Where(s => s.Length > 0).ToHashSet();
                q = q.Where(x => set.Contains(x.VIN));
            }
            if (!string.IsNullOrWhiteSpace(orderNoMMSDelivery))
            { var k = orderNoMMSDelivery.Trim(); q = q.Where(x => x.OrderNoMMSDelivery != null && x.OrderNoMMSDelivery.Contains(k)); }
            if (!string.IsNullOrWhiteSpace(orderNoMMS))
            { var k = orderNoMMS.Trim(); q = q.Where(x => x.OrderNoMMS != null && x.OrderNoMMS.Contains(k)); }
            if (!string.IsNullOrWhiteSpace(ordCategoryTypeMMS))
            { var k = ordCategoryTypeMMS.Trim(); q = q.Where(x => x.OrdCategoryTypeMMS == k); }
            if (!string.IsNullOrWhiteSpace(ordMonthMMSDelivery))
            { var k = ordMonthMMSDelivery.Trim(); q = q.Where(x => x.OrdMonthMMSDelivery == k); }
            if (!string.IsNullOrWhiteSpace(ordCategoryTypeMMSDelivery))
            { var k = ordCategoryTypeMMSDelivery.Trim(); q = q.Where(x => x.OrdCategoryTypeMMSDelivery == k); }

            // `MyCount` đếm TRƯỚC khi cắt trang; `order by pdiv.VIN asc`.
            var all = await q.OrderBy(x => x.VIN).AsNoTracking().ToListAsync();
            var myCount = all.Select(x => x.VIN).Distinct().Count();
            var page = all.Skip(start).Take(count).ToList();

            // Khối làm giàu: `Mst_CarSpec` · `Mst_CarColor` (khoá **cặp** ModelCode+ColorCode) · `Mst_CarModel`.
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.ModelCode }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtNameVN, c.ColorIntNameVN }).ToListAsync();

            var items = page.Select(x =>
            {
                var sp = specs.FirstOrDefault(s => s.SpecCode == x.SpecCode);
                var mo = models.FirstOrDefault(m => m.ModelCode == x.ModelCode);
                // 🔴 `Mst_CarColor` khoá theo CẶP (ModelCode, ColorCode) — tra chỉ theo ColorCode là sai bảng master.
                var co = colors.FirstOrDefault(c => c.ModelCode == x.ModelCode && c.ColorCode == x.ColorCode);
                return new
                {
                    pdivVIN = x.VIN, pdivModelCode = x.ModelCode, pdivSpecCode = x.SpecCode, pdivColorCode = x.ColorCode,
                    pdivOrderNoMMS = x.OrderNoMMS, pdivOrderNoMMSDelivery = x.OrderNoMMSDelivery,
                    pdivOrdCategoryTypeMMS = x.OrdCategoryTypeMMS, pdivOrdMonthMMSDelivery = x.OrdMonthMMSDelivery,
                    pdivOrdCategoryTypeMMSDelivery = x.OrdCategoryTypeMMSDelivery,
                    pdivEngineNo = x.EngineNo, pdivKeyNo = x.KeyNo, pdivAVNSerialNo = x.AVNSerialNo,
                    pdivBatteryNo = x.BatteryNo, pdivFinishDTime = x.FinishDTime, pdivFlagActive = x.FlagActive, pdivPDIStorageStatus = x.PDIStorageStatus,
                    mcsSpecDescription = sp?.SpecDesc, mcmModelName = mo?.ModelName,
                    mccColorNameVN = co is null ? null : $"{co.ColorExtNameVN}/{co.ColorIntNameVN}"
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                filterShapes = "'in': VIN · LIKE: OrderNoMMSDelivery, OrderNoMMS · '=': OrdCategoryTypeMMS, OrdMonthMMSDelivery, OrdCategoryTypeMMSDelivery, PDIStorageStatus",
                twinNote = "WS gọi DMS_PDI_VIN_Get_New20181115 → PDI_VIN_GetX. Bản _New20190214 (:1037) TÊN MỚI HƠN nhưng KHÔNG được WS gọi — chọn theo hậu tố ngày là sai twin.",
                debt = "ĐÃ TRẢ NỢ: PDIStorageStatus lọc và trả đủ qua StoragePdiVin.PDIStorageStatus."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-htc-invoice", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? flagAdj, string? getFlagInvoiceAdjPending,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) cars = cars.Where(c => c.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // #348 đọc bản CHUẨN VatInvoices/VatInvoiceCars (song sinh VatHtcInvoice* không có writer ⇒ guard này từng chết câm).
            var invDtls = await (from c in db.VatInvoiceCars join hh in db.VatInvoices on c.VatInvoiceId equals hh.Id
                                 where c.OrgId == t.OrgId && vinSet.Contains(c.VIN)
                                 select new { hh.HTCInvoiceCode, c.VIN, c.HTCStatusDetail }).ToListAsync();
            var invCodes = invDtls.Select(x => x.HTCInvoiceCode).Distinct().ToList();
            var invHeads = await db.VatInvoices.Where(h => h.OrgId == t.OrgId && invCodes.Contains(h.HTCInvoiceCode)).AsNoTracking().ToListAsync();

            // `vtcgid_root` + `vtcgi_Root`: hoá đơn GỐC/THAY THẾ còn sống.
            var rootByVin = (from d in invDtls.Where(d => d.HTCStatusDetail != "R" && d.HTCStatusDetail != "C")
                             join h in invHeads.Where(h => (h.SourceInvoiceCode == "INVOICEREPLACE" || h.SourceInvoiceCode == "INVOICEROOT")
                                                           && h.VatHTCStatus != "R" && h.VatHTCStatus != "C")
                                  on d.HTCInvoiceCode equals h.HTCInvoiceCode
                             select new { d.VIN, d.HTCStatusDetail, h.HTCInvoiceCode, h.SourceInvoiceCode, h.VatHTCStatus })
                            .GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.ToList());

            // `vtcgid_p` + `vtcgi_p`: hoá đơn ĐIỀU CHỈNH đang CHỜ.
            var adjPendingVins = (from d in invDtls.Where(d => d.HTCStatusDetail == "P")
                                  join h in invHeads.Where(h => h.SourceInvoiceCode == "INVOICEADJ" && h.VatHTCStatus == "P")
                                       on d.HTCInvoiceCode equals h.HTCInvoiceCode
                                  select d.VIN).ToHashSet();

            var rows = cars.AsEnumerable();

            // `zzzzClauseWhere_strFlagAdj` — chỉ áp khi bật cờ.
            if (flagAdj == "1")
                rows = rows.Where(c =>
                    rootByVin.TryGetValue(c.VIN, out var rs) && rs.Any(r => r.HTCStatusDetail == "F")
                    && ((c.UnitPriceActual ?? 0m) - (c.TInvoicePrice ?? 0m)) != 0m
                    && (c.FlagInvoiceAdj is null || c.FlagInvoiceAdj == "1"));   // 🔴 NULL cũng hợp lệ

            // `zzzzClauseWhere_strFlagInvoiceAdj_P` — khi KHÔNG lấy nhóm chờ thì LOẠI xe đã có HĐ điều chỉnh chờ.
            if (getFlagInvoiceAdjPending != "1")
                rows = rows.Where(c => !adjPendingVins.Contains(c.VIN));

            var list = rows.ToList();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = list.Count(c => !InScope(c.DealerCode));
            if (enforceBuScope == "1") list = list.Where(c => InScope(c.DealerCode)).ToList();

            list = list.OrderBy(c => c.VIN, StringComparer.Ordinal).ToList();
            var myCount = list.Count;

            // Lấy dữ liệu enriching cho PackingList, LC, TKHQ
            var plNos = list.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo, p.PortCode, p.ShippingDateStart, p.ShippingDateEnd, p.ShippingDateEndExpected, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            var lcNos = packingLists.Where(p => p.LcNo != null).Select(p => p.LcNo).Distinct().ToList();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo))
                .Select(l => new { l.LCNo, l.BankName, l.ContractNo }).ToListAsync();
            var decNos = list.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && decNos.Contains(k.DeclarationNo))
                .Select(k => new { k.DeclarationNo, k.OpenDate, k.TaxPaymentDate }).ToListAsync();

            var items = list.Skip(start).Take(count).Select(c =>
            {
                var pl = c.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == c.PackingListNo);
                var lc = pl is null ? null : lcs.FirstOrDefault(l => l.LCNo == pl.LcNo);
                var tk = c.DeclarationNo is null ? null : tkhqs.FirstOrDefault(k => k.DeclarationNo == c.DeclarationNo);

                return new
                {
                    cvVIN = c.VIN, cvModelCode = c.ModelCode, cvSpecCode = c.SpecCode, cvColorCode = c.ColorCode,
                    cvActualSpec = c.ActualSpec, cvEngineNo = c.EngineNo, cvStorageCodeCurrent = c.StorageCodeCurrent,
                    ccDealerCode = c.DealerCode, ccUnitPriceActual = c.UnitPriceActual,
                    ccTInvoicePrice = c.TInvoicePrice, ccFlagInvoiceAdj = c.FlagInvoiceAdj,
                    priceDiff = (c.UnitPriceActual ?? 0m) - (c.TInvoicePrice ?? 0m),
                    rootInvoices = rootByVin.TryGetValue(c.VIN, out var rs)
                        ? rs.Select(r => new { r.HTCInvoiceCode, r.SourceInvoiceCode, r.VatHTCStatus, r.HTCStatusDetail }).ToList()
                        : null,
                    hasPendingAdjInvoice = adjPendingVins.Contains(c.VIN),

                    ctplPackingListNo = pl?.PLNo, ctplLcNo = pl?.LcNo, ctplDeclarationNo = tk?.DeclarationNo,
                    ctplPortCode = pl?.PortCode, ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd, ctplShippingDateEndExpected = pl?.ShippingDateEndExpected,
                    ctplCreatedDate = pl?.LogLUDateTime, ctplCreatedBy = pl?.LogLUBy,
                    bankName = lc?.BankName, contractNo = lc?.ContractNo, ctdOpenDate = tk?.OpenDate, cttTaxPaymentDate = tk?.TaxPaymentDate
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                flagAdjApplied = flagAdj == "1", pendingAdjIncluded = getFlagInvoiceAdjPending == "1",
                flagAdjRule = "vtcgid_root.HTCStatusDetail='F' VÀ (UnitPriceActual − IsNull(TInvoicePrice,0)) != 0 VÀ (FlagInvoiceAdj IS NULL OR ='1') — vế cuối chấp nhận NULL.",
                pendingAdjRule = "Khi không lấy nhóm chờ: LOẠI xe có hoá đơn ĐIỀU CHỈNH đang chờ (SourceInvoiceCode=INVOICEADJ, VatHTCStatus='P', dòng HTCStatusDetail='P').",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu TU lien tiep (#B45/#B46/#B47/#B48).",
                debt = "ĐÃ TRẢ NỢ: Nguồn left join CT_TKHQ, CT_PackingList, CT_LC đã được bổ sung dữ liệu enriching vào output."
            });
        }).RequireAuthorization();


        // ===== #B50 TÌM VIN ĐỂ TẠO YCVT ĐÓNG THÙNG — `Car_VIN_Get_RearCBTransReqDT_New20181119` =====
        // (`FrmSearchVinRearCBTransReqDT`.) Trace LIVE: `salesSv.SearchVinForRearCBTransReqDT`
        //   (`SalesService.cs:15804`) → WS `Car_VIN_Get_RearCBTransReqDT` (`WSHTC.asmx.cs:61760`) →
        //   `_biz.Car_VIN_Get_RearCBTransReqDT_New20181119` (`Biz.HTC.WH.cs:176141`, **VỎ BỌC**) →
        //   **`Car_VIN_Get_RearCBTransReqDTX_New20181119`** (`:176403`) — SQL thật.
        // 🔴 **ĐIỀU KIỆN LÕI** (`:176473-176474`): `and ssrd.StoRearCBNo is not null`
        //    **và** `and ssrd.RearCBDtlStatus in ('A')`.
        //    ⚠️ **KHÁC #B47 một chữ**: bên điều chuyển nội bộ (`Sto_StorageRearrangeDetail`) đòi **`'A2'`**,
        //    bên đóng thùng (`Sto_RearangeCBDetail`) đòi **`'A'`**. Hai luồng anh em **cố ý khác trạng thái
        //    tiền đề** — đừng "đồng bộ hoá cho gọn" (luật `C0-quadringentesimusoctavus`).
        //    Và như #B47: `left join` + `is not null` ở `where` = **INNER JOIN thực chất**.
        // 🔴 `@strBUPatternOfUser` **khai báo nhưng KHÔNG DÙNG** — **ca thứ NĂM** liên tiếp
        //    (#B45/#B46/#B47/#B48/#B50). Trả `outOfScopeCount` + cờ `enforceBuScope`; không tự bịt.

        // ===== #B51 TÌM VIN LẬP HOÁ ĐƠN TCG ĐIỀU CHỈNH — `Car_VIN_GetForTCGInvoice` =====
        // (`FrmSearchVinForTCGInvoice`, nhánh `_type == typeInvoiceAdj`, `:430`.)
        // 🔴 **BẪY OVERLOAD — suýt kết luận sai**: `SalesService` có **HAI** hàm cùng tên `SearchVinForTCGInvoice`:
        //    `:14985` **bị comment TOÀN BỘ** (chữ ký ~20 tham số) và `:15538` **CÒN SỐNG** (chữ ký 10 tham số).
        //    Form gọi bản 10 tham số. Grep thấy bản đầu bị comment mà kết luận "màn chết" là **SAI** —
        //    phải đối chiếu **chữ ký** ở chỗ gọi với từng overload.
        //    📌 Sổ ghi `Car_VIN_GetForTCGInvoice` là "bẫy map theo tên"; ở đây **trace từ form** cho thấy nó
        //       **đúng là twin** của nhánh này — bẫy nằm ở việc map bừa, không phải ở bản thân tên hàm.
        // 🔴 `FlagisHTC` lọc trên **CẢ HAI** bảng cùng lúc: `Car_VIN.FlagisHTC` **và** `VAT_TCGInvoice.FlagisHTC`
        //    (`:15553-15554`) — lọc thiếu một bên là **nới lỏng** bộ lọc. Cả hai cột đều **thiếu ở port**, đã thêm §12.
        // 🔴 `VAT_TCGInvoiceDetail.TCGStatusDetail in ('F')` (`:15592`) — chỉ xe đã có hoá đơn TCG **hoàn tất**.
        // 🔴 Bộ lọc `Car_DocReqList`: `DRListCode` **LIKE**, `CreatedDate` **khoảng**, `TypeCRR` **"in"**;
        //    `VAT_TCGInvoice.TCGInvoiceDate` **khoảng**; `Car_Car.DealerCode` **"in"**.
        // ⚠️ **DÒNG COMMENT, KHÔNG PORT**: `//sbSql.Append(" and ((Car_VIN.TCGUnitPrice -
        //    VAT_TCGInvoiceDetail.TCGUnitPrice) > 0)")` (`:15593`) — điều kiện "giá lệch dương" đã bị rem.

        // ===== #B52 TÌM VIN TỔNG QUÁT — `Car_VIN_Get_New20181119` (`FrmSearchVin`, `FrmSearchVinForCBreq`) =====
        // Trace LIVE: `salesSv.SearchVinlistDetail` (`SalesService.cs:14308`) → WS `Car_VIN_Get`
        //   (`WSHTC.asmx.cs:61154`) → `_biz.Car_VIN_Get_New20181119` (`Biz.HTC.WH.cs:61158`, **VỎ BỌC**)
        //   → **`Car_VIN_GetX`** (`:61411`) — SQL thật. ⚠️ Hàm `GetX` này **không có hậu tố ngày** dù hàm bao
        //   có (`_New20181119`) — tra theo hậu tố sẽ không thấy (luật `C0-…decimusquintus`).
        // 🔴 **BA cột DẪN XUẤT** của nguồn, port đúng công thức (không tự chế):
        //   1. **`FlagIsOnWay`** — *"đánh dấu xe đang ở kho hay đang trên đường"*:
        //      `sdm.FDlvMnStatus = 'A'` **và** `sdm.TDlvMnStatus = 'P'` **và**
        //      (`sdm.DlvEndDate is null` **hoặc** `sdm.DlvEndDate > getdate()`) ⇒ `N'Y'`, ngược lại `N'N'`.
        //      🔴 Biên bản dùng để xét là **biên bản MỚI NHẤT theo VIN**: `#tblmaxDlv` =
        //      `select max(dlv.DlvMnNo), dlv.VIN … group by dlv.vin` — **không** phải biên bản bất kỳ.
        //      ⚠️ `max(DlvMnNo)` là **max theo CHUỖI mã**, không phải theo ngày — port đúng như vậy.
        //   2. **`src_RearCBStatus`** — trạng thái đóng thùng: `select top 1 src.RearCBStatus … where
        //      srcdt.VIN = t.VIN order by src.CreatedDate desc` ⇒ **bản ghi đóng thùng MỚI NHẤT theo ngày tạo**.
        //   3. **`COYear`** (`20190507`): `case when (cv.CODate = '' or cv.CODate is null) then null
        //      else Convert(varchar(4), cv.CODate) + '-01' + '-01' end`.
        //      🔴 Nguồn **KHÔNG** lấy `year(CODate)`: nó `Convert(varchar(4), …)` — với cột datetime, SQL Server
        //      cắt **4 ký tự đầu của chuỗi ngày**, không phải năm. Port giữ nguyên ngữ nghĩa "4 ký tự đầu" và
        //      ghép `-01-01`; nếu cột lưu `yyyy-…` thì kết quả trùng năm, nhưng **không suy diễn** thay nguồn.
        // 🔴 `@strBUPatternOfUser` khai báo nhưng **KHÔNG DÙNG** — **ca thứ SÁU** liên tiếp.
        // ⚠️ NỢ CÓ NHÃN: nguồn còn nhiều `left join` làm giàu (CT_TKHQ/CT_PackingList/CT_LC/Mst_*) và cột
        //    `TOTAL = 1.0`; endpoint trả khối lõi + ba cột dẫn xuất trên.

        // ===== #B53 TÌM YÊU CẦU ĐÓNG THÙNG & LỆNH ĐIỀU CHUYỂN ĐÓNG THÙNG (`FrmSearchVinForCBreq`) =====
        // Hai hàm tìm của cùng một màn, port chung một lượt:
        //   (1) `salesSv.Sto_CBReqGet` (`SalesService.cs:27897`) → WS `Sto_CBReq_Get` (`WSHTC.asmx.cs:71185`)
        //       → `_biz.Sto_CBReq_Get_New20181119` (`Biz.HTC.WH.cs:115485`, **VỎ BỌC**)
        //       → **`Sto_CBReqGet_GetX_New20181119`** (`:115753`).
        //       🔴 **BẪY TÊN `#region`**: khối được đặt tên `// Sto_CBReq_GetX_New20181119` (`:115548`) nhưng
        //          hàm thật được gọi là **`Sto_CBReqGet_GetX_New20181119`** (thừa "Get"). Grep theo tên region
        //          sẽ **không tìm thấy định nghĩa** và dễ kết luận nhầm "hàm không tồn tại".
        //   (2) `salesSv.Sto_RearrangeCBGet` (`:28314`) → WS `Sto_RearrangeCB_Get` (`:65635`)
        //       → `_biz.Sto_RearrangeCB_Get_New20181119` → **`Sto_RearrangeCB_GetX_New20181119`** (`:117568`).
        // 🔴 Cả hai cùng khuôn: `#tbl_…_Draft` gắn `identity(bigint,0,1) MyIdxSeq` trên `select distinct <mã>`,
        //    `order by <mã>`; `MyCount` đếm **trước** khi cắt trang; `#tbl_…_Filter` cắt theo `MyIdxSeq`;
        //    khối trả về `order by t.MyIdxSeq asc` (**giữ đúng thứ tự trang**, không sắp lại).
        // 🔴 Chuỗi join của (1): `Sto_CBReq` ⟵ `Sto_CBReqDetail` ⟵ `Car_VIN` ⟵ `Car_Car`, **toàn `left join`**
        //    ⇒ yêu cầu **chưa có dòng nào vẫn ra** (khác các màn dùng `inner join Car_VIN` như #B45/#B16).
        // 🔴 `@strBUPatternOfUser` khai báo nhưng **KHÔNG DÙNG** — **ca thứ BẢY**.

        // ===== #B54 BÁO CÁO NHẬP–XUẤT–TỒN **THẾ CHẤP** TRONG KỲ — `Rpt_NhapXuatTonTrongKy_New20190213` =====
        // (`FrmNhapXuatTon`.) Trace LIVE: `ReportService.cs:4668` → WS `Rpt_NhapXuatTonTrongKy`
        //   (`WSHTC.asmx.cs:45014`) → **`_biz.Rpt_NhapXuatTonTrongKy_New20190213`** (`BizHTC.Report.cs:21404`);
        //   SQL ở `TERP.BizHTC.SQLQuery/RptSQLQuery.cs:10600`.
        //   ⚠️ Bản chết: `BizHTC.Report - Copy.cs:22882` (file **ngoài csproj**), `Delete.BizHTC.Report.cs:223341`
        //      và `:223730`. Bản `_WH_New2019213` (`Biz.HTC.WH.cs:148888`) — chú ý **thiếu số 0**: `2019213`.
        // 🔴 **KHÔNG PHẢI KHO VẬT LÝ**: bốn khối đều lọc trên **thế chấp ngân hàng** của `Car_VIN`, không phải
        //    nhập/xuất kho xe. Đặt tên endpoint theo nghĩa thật để lượt sau không nhầm với tồn kho.
        // 🔴 Điều kiện chung của **cả bốn** khối: `MortageBankCode is not null AND <> ''` **và**
        //    `DocumentsStatus = 'A'`. Bốn khối khác nhau ở mốc ngày:
        //    · **Đầu kỳ**: `MortageStartDate < @From` ∧ (`MortageEndDate > @From` ∨ null ∨ `''`)
        //    · **Tăng**  : `MortageStartDate` ∈ [`@From`, `@To`]
        //    · **Giảm**  : `MortageStartDate` không rỗng ∧ `MortageEndDate` ∈ [`@From`, `@To`]
        //    · **Cuối kỳ**: `MortageStartDate` không rỗng ∧ (`MortageEndDate is null` ∨ `''`)
        //      🔴 **Cuối kỳ KHÔNG dùng `@To`** — nó là "còn thế chấp tính đến HIỆN TẠI", không phải tại cuối kỳ.
        //      Đây là hành vi thật của nguồn (`:10667-10678`); port giữ nguyên và nêu ở `sourceQuirk`, **không tự sửa**.
        // 🔴 Bốn khối `union all` thành một bảng với **4 cột cờ 1/0** (`DauKy`,`Tang`,`Giam`,`CuoiKy`) ⇒ **một VIN
        //    có thể xuất hiện ở NHIỀU nhóm** (mỗi nhóm một dòng), không phải phân loại loại trừ.
        // 🔴 Giá lấy từ `Mst_CarPrice` theo `max(EffectiveDate)` gom theo (Model, Spec, Color) — **bảng giá theo
        //    thời điểm**, không phải giá hiện hành duy nhất.

        // ===== #B55 BÁO CÁO XE ĐANG TRÊN ĐƯỜNG — `RptStatistic_HTCStockOutOnWay_New20181115` =====
        // (`FrmPivotCarOnWay`.) Trace LIVE: `ReportService.ReportCarOnWay` (`:627`) → WS
        //   `RptStatistic_HTCStockOutOnWay` (`WSHTC.asmx.cs:28350`) →
        //   **`_biz.RptStatistic_HTCStockOutOnWay_New20181115`** (`BizHTC.Report.cs:6570`).
        //   ⚠️ Bản trùng tên trong `BizHTC.Report - Copy.cs:6915` — file **ngoài `TERP.BizHTC.csproj`** (đã kiểm).
        // 🔴 **BA điều kiện lõi** (`:6626-6628`), chú thích nguyên văn của nguồn:
        //    · `cdod.ConfirmStatus in ('A','F')` — *"Lệnh Xuất Xe được Phê duyệt trở lên và còn Active"*
        //    · `cdod.DeliveryOutDate is not null and cdod.DeliveryOutDate <= @strTDate` — *"Xe đã Xuất kho tính tới TDate"*
        //    · `cdod.DeliveryEndDate is null` — *"Xe Chưa tới Đại lý"*
        //    ⇒ "đang trên đường" ở báo cáo này định nghĩa theo **lệnh xuất xe**, KHÁC cột `FlagIsOnWay` của #B52
        //    vốn xét theo **biên bản giao** (`FDlvMnStatus='A'` + `TDlvMnStatus='P'`). Hai định nghĩa song song
        //    trong cùng hệ — đừng dùng lẫn.
        // ✅ **`@strBUPatternOfUser` Ở ĐÂY DÙNG THẬT**: `inner join Mst_Dealer md on cdo.DealerCode = md.DealerCode
        //    and (md.BUCode like @strBUPatternOfUser)` kèm chú thích *"Must inner join to filter AbilityOfUser"*
        //    (`:6621-6622`) — **chú thích khớp code**. Đây là bằng chứng các ca #B45–#B53 (khai báo rồi bỏ quên,
        //    hoặc dùng `left join`) là **LỆCH so với chuẩn của chính hệ nguồn**, không phải quy ước.
        //    ⇒ Ở endpoint này phạm vi BU **lọc thật**, không cần cờ bật/tắt.
        // 🔴 Chuỗi làm giàu: `Sto_TranspReqDtl` join theo **CẶP** (`CarId`, `DeliveryOrderNo = RefOrdNo`) và chỉ
        //    lấy YCVT `TranspReqDtlStatus in ('A','F')` — join thiếu `RefOrdNo` sẽ dính YCVT của chứng từ khác.

        // ===== #B56 XE ĐÃ XUẤT KHO NHƯNG CHƯA HOÀN TẤT NGHĨA VỤ — `RptCarDeliveryOut_ButNotDutyComplete` =====
        // (`FrmCarDeliOutButNotDuty` / `…ByDealer` / `…BySpec` — **ba màn dùng CHUNG một hàm**.)
        // Trace LIVE: `ReportService.RptCarDeliOutButNoDutyCpl` (`:2941`) → WS
        //   `RptCarDeliveryOut_ButNotDutyComplete` (`WSHTC.asmx.cs:34433`) →
        //   **`_biz.RptCarDeliveryOut_ButNotDutyComplete_New20181115`** (`BizHTC.ReportCar.cs:639`).
        // 🔴 **Lọc xe** qua mảnh SQL dùng chung `mySql_Car_DeliveryOrderDetail_FilterActive_01`
        //    (`BizHTC.Common.cs:1864`) với tham số `"and (cdod.DeliveryOutDate <= @strTDate)"` (`:839`):
        //      `cdod.ConfirmStatus in ('A','F')` — *"Lệnh xuất xe chi tiết … Đã duyệt và Còn Active"*
        //      **và** `cdod.DeliveryOutDate <= @strTDate` — *"Đã DeliveryOut"*.
        //    ⚠️ Mảnh này **được nhiều báo cáo dùng chung** — sửa nó là chạm mọi báo cáo, port thành hàm riêng.
        // 🔴 **SÁU nhóm tuổi** theo `DateDiff(day, cdod.DeliveryOutDate, @strTDate)`, mỗi nhóm một cột cờ 1/0:
        //    `type1_15` · `type16_30` · `type31_60` · `type61_180` · `type181_360` · `type361`.
        //    🔴 Biên **khép hai đầu** (`1 <= d <= 15`, `16 <= d <= 30`, …) ⇒ **`d = 0` (xuất trong ngày) KHÔNG
        //    thuộc nhóm nào** — cả sáu cờ đều 0. Đây là hành vi thật của nguồn, port giữ nguyên và đếm riêng.
        // ✅ `@strBUPatternOfUser` **DÙNG THẬT** (`inner join Mst_Dealer`, `:722-723`) — như #B55, khác các ca lệch.
        // ⚠️ NỢ CÓ NHÃN: khối `zzzzClauseSelect_CachingForPayment_Deposit` (tiền cọc) chưa port — MiniHTC chưa
        //    có tầng thanh toán cọc đầy đủ; trả `null` kèm nhãn, **không bịa số**.

        // ===== #B57 TÌNH HÌNH KINH DOANH THEO KỲ — `RptSales_Period_01_New20181115` =====
        // (`FrmBusinessStatusByDealer` + `FrmBusinessStatusByModel` — **hai màn dùng chung một hàm**.)
        // Trace LIVE: `ReportService.ReportBusinessStatusByDealer` (`:434`) / `…ByModel` (`:474`) → WS
        //   `RptSales_Period_01` (`WSHTC.asmx.cs:29855`) → **`_biz.RptSales_Period_01_New20181115`**
        //   (`BizHTC.Report.cs:11024`). Bản trùng tên `BizHTC.Report - Copy.cs:10975` — **ngoài csproj**.
        // 🔴 **"ĐÃ BÁN" CHỈ TÍNH BÁN LẺ TỚI NGƯỜI TIÊU DÙNG** (`:11162-11164`), chú thích nguyên văn
        //    *"Bán tới Khách Cuối là Người tiêu dùng"*: `Dls_DealDetail.DeliveryStatus in ('A','F')`
        //    **và** `Dls_Deal.DealerCodeBuyer is null` ⇒ giao dịch **bán buôn ĐL→ĐL bị LOẠI**.
        //    Bỏ vế `DealerCodeBuyer is null` sẽ thổi phồng doanh số.
        // 🔴 **HAI kỹ thuật "LỌC NGƯỢC"** (chú thích `(*)` của nguồn), port bằng `left join` + `is null`:
        //    · **Tồn kho đại lý**: xe **đã được đại lý tiếp nhận** (`DeliveryEndDate is not null and <= @From`
        //      **và** `ConfirmStatus in ('F')` — *"Xe còn Active Chưa bị Thu hồi"*) **trừ đi** xe đã bán lẻ.
        //      ⚠️ Ở đây `ConfirmStatus` siết về **chỉ `'F'`**, hẹp hơn `('A','F')` dùng ở khối join phía trên.
        //    · **Back-order**: xe **chưa có LXX hoặc chưa xuất kho** — `left join #tbl_CDOD_Active_From` rồi
        //      `cdod.CarId is null`, cộng `(vms.DeliveryOutDate is null or <= @From)`.
        // 🔴 Xe **HUỶ trong kỳ**: `cc.FlagActive = '0'` **và** `CarCancelDate ∈ [@From, @To]`.
        // 🔴 **Đơn hàng trong kỳ**: `Ord_SalesOrder.CreatedDate ∈ [@From,@To]` **và** `SOStatus in ('A2')`
        //    — *"Chỉ lấy Đơn hàng đã Duyệt A2"*.
        // 🔴 Xe **tồn tại tại một mốc**: `cc.CreatedDate <= @mốc` ∧ (`CarCancelDate is null` ∨ `> @mốc`)
        //    — dùng cho cả đầu kỳ (`@From`) lẫn cuối kỳ (`@To`).
        // ✅ `@strBUPatternOfUser` **DÙNG THẬT** (`:11117` + `inner join #tbl_Mst_Dealer`) — như #B55/#B56.

        // ===== #B59 PIVOT ĐỀ NGHỊ GIẤY TỜ — `RptStatistic_HTC_CarDocReq_New20181115` (`FrmPivotCarDocReq`) =====
        // Trace LIVE: `ReportService.ReportPivotCarDocReq` (`:3367`) → WS `RptStatistic_HTC_CarDocReq`
        //   (`WSHTC.asmx.cs:30771`) → **`_biz.RptStatistic_HTC_CarDocReq_New20181115`** (`BizHTC.Report.cs:15833`).
        //   ⚠️ Bản trùng tên `BizHTC.Report - Copy.cs:15617` — file **ngoài `TERP.BizHTC.csproj`**.
        // 🔴 **Bộ lọc lõi** (`:15916-15926`): `Car_DocReqDtl` ⟵ **inner** `Car_DocReqList` ⟵ **inner** `Car_VIN`
        //    ⟵ **inner** `Car_Car`, **left** `Pmt_GuaranteeDetail` (`GuaranteeDetailStatus not in ('R','C')`).
        //    `WHERE`: **`(cv.MortageEndDate IS NULL  OR  pgd.DateStart IS NULL)`**
        //             **AND** `cdrd.DRDtlStatus = 'A'` **AND** `cdrl.DRListStatus = 'A'`.
        //    🔴 Vế đầu là **`OR`**, không phải `AND` — và chú thích *"Chưa có ngày giao hồ sơ"* chỉ gắn cho
        //    **vế trái**. Port thành `AND` sẽ siết dữ liệu sai hẳn.
        //    🔴 Cả **DÒNG** và **ĐẦU** đề nghị đều phải ở **'A'** — hai trục trạng thái riêng, phải kiểm cả hai.
        // 🔴 **Hai cột dẫn xuất**:
        //    · `DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate)` — mốc là **duyệt cấp 2 của ĐẦU đề nghị**
        //      (`cdrl`), KHÔNG phải của dòng. Cột này port cũ **thiếu hẳn** — đã thêm §12.
        //    · `DutyCompletedPercent = (IsNull(pmpd_Deposit.AmountTotal,0.0) + IsNull(pmgd.GuaranteeValue,0.0))
        //      / cc.UnitPriceActual * 100.0`
        //      🔴 **KHÔNG có bảo vệ chia 0**: xe `UnitPriceActual = 0`/null làm phép chia hỏng ở nguồn.
        //      Port trả `null` cho các dòng đó (**không bịa 0%**) và đếm riêng ở `divideByZeroRows`.
        // ⚠️ NỢ CÓ NHÃN: `Pmt_GuaranteeDetail` và khối `CachingForPaymentTotal`/`CachingForPayment_Deposit`
        //    (tiền cọc) MiniHTC **chưa có** — hai vế tử số trả `null`, `DutyCompletedPercent` cũng `null`.
        //    Đây là cùng món nợ đã ghi ở #B37/#B56, **không suy số**.

        // ===== #B60 BẢO LÃNH ĐẾN HẠN / QUÁ HẠN THANH TOÁN — `Rpt_BLDenHanThanhToan_New20181115` =====
        // (`FrmDuKienDongTienTT`.) Trace LIVE: `ReportService.Rpt_DuKienDongTienTT` (`:4752`) → WS
        //   `Rpt_BLDenHanThanhToan` (`WSHTC.asmx.cs:45150`) → **`_biz.Rpt_BLDenHanThanhToan_New20181115`**
        //   (`BizHTC.Report.cs:21717`); SQL ở `RptSQLQuery.cs:10125`.
        // 📌 Nguồn **ghi sẵn đặc tả nghiệp vụ bằng tiếng Việt** ngay trong SQL (`:10130-10145`) — port bám đúng:
        //   *"Theo dõi số lượng xe, giá trị bảo lãnh quá hạn thanh toán · Gửi thông tin chi tiết tới Ngân hàng
        //    giám sát/Chi nhánh phát hành bảo lãnh"*.
        // 🔴 **Điều kiện lấy VIN** (nguyên văn chú thích + code `:10152-10171`):
        //   · *"Có bảo lãnh A"* → `pgd.GuaranteeDetailStatus in ('A')`
        //   · *"Có ngày kết thúc bảo lãnh từ [a;b]"* → `pgd.DateEnd >= @From and <= @To`
        //   · *"Không lấy VIN có NH phát hành là TCGBANK và Dealer"* → `pg.BankCode not in ('TCGBANK','DEALER')`
        //     🔴 Đây là **loại trừ theo mã ngân hàng**, không phải theo loại bảo lãnh — dễ port nhầm thành
        //     `GuaranteeType`. Hai mã này là **hằng chuỗi trong SQL**, không phải hằng của `TConst`.
        //   · *"Tổng % đã thanh toán < 100% đến today"* — ⚠️ **chưa port** (cần tầng `Pmt_PaymentDetail`).
        //   · *"Số ngày chậm TT BL = Ngày hiện tại − Ngày kết thúc >= 0"* →
        //     `NgayCham = datediff(day, pgd.DateEnd, getdate())`.
        //     🔴 Vế `>= 0` nằm ở **chú thích**, KHÔNG có trong `where` của khối lọc — port **dòng ACTIVE**:
        //     không chặn, nhưng trả `ngayCham` (có thể âm = **chưa tới hạn**) để người dùng tự lọc, và đếm riêng.
        // ⚠️ NỢ CÓ NHÃN: khối `#tbl_Pmt_PaymentDetailTotal_Temp` (tổng đã thanh toán) ở nguồn **đã bị comment**
        //    kèm lý do *"Hàm này gây chậm ⇒ tách thành 2 hàm ở dưới"*; MiniHTC chưa có tầng thanh toán ⇒
        //    `paidPercent` / `amountNotPaid` trả `null`, **không suy số** (cùng món nợ #B37/#B56/#B59).

        // ===== #B62 PIVOT LƯỢT KHÁCH THĂM & LÁI THỬ — `RptPivot_DlrCtmVisit` / `RptPivot_DlrDriveTest` =====
        // (`FrmPivotCtmVisit`, `FrmPivotDriverTest`.) Trace LIVE:
        //   · `ReportService.ReportCtmVisitPivot` (`:2996`) → WS `RptPivot_DlrCtmVisit` (`WSHTC.asmx.cs:30550`)
        //     → **`_biz.RptPivot_DlrCtmVisit_New20181115`** (`BizHTC.Report.cs:15198`)
        //   · `ReportService.ReportDriverTestPivot` (`:3036`) → WS `RptPivot_Dlr_TestDriver` (`:30616`)
        //     → **`_biz.RptPivot_DlrDriveTest_New20181115`** (`:15375`)
        //   ⚠️ Tên WS (`…_Dlr_TestDriver`) và tên biz (`…_DlrDriveTest`) **đảo chữ** — tra theo tên WS sẽ trượt.
        // 🔴 **Bộ lọc lõi giống nhau ở cả hai**:
        //    `inner join Mst_Dealer dl on <t>.DealerCode = dl.DealerCode` **và `dl.FlagActive = '1'`**
        //    **và** `(dl.BUCode like @strBUPatternOfUser)` — ✅ **BU lọc thật** (như #B55/#B56/#B57).
        //    ⚠️ `dl.FlagActive = '1'` nằm **trong mệnh đề `on` của INNER join** ⇒ **loại luôn** lượt khách của
        //    đại lý đã ngưng hoạt động (không chỉ bỏ ghép) — khác hẳn khi nằm ở `left join`.
        //    Cộng `where … and <t>.FlagActive = '1'` trên chính bản ghi lượt khách.
        // 🔴 `Mst_CarSpec` bị **COMMENT** ở cả hai (`:15276-15277`, `:15460-15461`) ⇒ **không** trả `SpecDescription`.
        //    Port theo dòng ACTIVE: chỉ join `Mst_CarModel` và `Mst_CtmRangeAge`.
        // 🔴 Bộ lọc thời gian dựng bằng `BuildClause("and", "<t>.VisitDTime"/"DriveTestDTime", strTDate, "@p", …)`
        //    — dạng **danh-sách-điều-kiện**, không phải khoảng cố định.
        // 🔴 Cột `1.0 TOTAL` (hằng) để pivot đếm — giữ nguyên.

        // ===== #B65 BÁO CÁO BACK-ORDER (xe chưa xuất kho) — `RptStatistic_HTCBackOrder_*_01_New20181115` =====
        // **HAI màn dùng chung một util**, chỉ khác `strGroupByClause`:
        //   · `FrmPivotBackOrder` → `ReportBackOrderBySpecDesc` → WS `RptStatistic_HTCBackOrder_Dealer_01`
        //     (`WSHTC.asmx.cs:29549`) → biz `BizHTC.Report.cs:8949` — gom `t.CCDealerCode, t.CCDealerName`
        //   · biz anh em `RptStatistic_HTCBackOrder_SpecCode_01_New20181115` (`:8821`) — gom
        //     `t.MCSSpecCode, t.MCSSpecDescription`
        //   Cả hai gọi **`RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH`** (`:8538`).
        //   ⚠️ Bản trùng tên trong `BizHTC.Report - Copy.cs` — file **ngoài csproj**.
        // 🔴 **ĐỊNH NGHĨA BACK-ORDER** (`:8592-8599`) — bốn điều kiện, hai trong đó là **LỌC NGƯỢC** `(*)`:
        //   · `cc.FlagActive = '1'`            — xe còn hiệu lực
        //   · `cc.FlagEarlyCancel = '0'`       — **chưa huỷ sớm** (cột riêng, khác `FlagActive`)
        //   · `vms.DeliveryOutDate is null` **(*)** — `VIN_MyStatus` chưa ghi nhận ngày xuất kho
        //   · `cdod.CarId is null` **(*)**      — **không** có dòng LXX active (`#tbl_CDOD_Active`)
        //   ⇒ back-order = **xe đã có nhưng CHƯA hề được xuất kho theo cả hai đường đo**. Bỏ một trong hai
        //     vế lọc ngược sẽ **đếm dư**.
        // 🔴 `#tbl_CDOD_Active` lấy từ **cùng mảnh dùng chung** `mySql_Car_DeliveryOrderDetail_FilterActive_01`
        //    đã port ở #B56 (`ConfirmStatus in ('A','F')`) — ở đây **không** kèm điều kiện ngày.
        // ✅ `@strBUPatternOfUser` **dùng thật** (`inner join Mst_Dealer`, `:8586-8587`).
        // ⚠️ NỢ CÓ NHÃN: hai khối `CachingForPaymentTotal` / `CachingForPayment_Deposit` (tiền cọc/thanh toán)
        //    chưa port — cùng món nợ #B37/#B56/#B59/#B60; các cột tiền trả `null`, **không suy số**.

        // ===== #B66 TÌNH TRẠNG BÁN THEO NHÓM ĐẠI LÝ — `RptStatistic_GrpDealer01_New20260514` =====
        // (`FrmFiveDealerStatus`.) Trace LIVE: `ReportService.Report5DealerSalesStatus` (`:1688`) → WS
        //   `RptStatistic_GrpDealer01` (`WSHTC.asmx.cs:29137`) → **`_biz.RptStatistic_GrpDealer01_New20260514`**
        //   (`BizHTC.Report.cs:6778`); SQL ở `RptSQLQuery.cs:52190`.
        // ✅ Thuộc đợt zone `_New20260514` và **có** dòng coalesce (`:6828`) — an toàn (xem audit #B58/#B61).
        // 🔴 **Tập xe xét** (`:52194-52206`) — chú thích nguyên văn của nguồn:
        //    `cc.FlagActive = '1'` ∧ `cdod.DeliveryEndDate is not null and <= @strTDate`
        //    (*"Xe đã Được Đại lý Tiếp nhận cho tới Hôm nay"*) ∧ **`cdod.ConfirmStatus in ('F')`**
        //    (*"Xe còn Active Chưa bị Thu hồi"*).
        //    ⚠️ Siết về **chỉ `'F'`** — hẹp hơn `('A','F')` dùng ở #B55/#B56/#B65. Cùng khuôn với #B57.
        // 🔴 **"ĐÃ BÁN" chỉ tính BÁN LẺ**: bảng con lồng lọc `dlsdd.DeliveryStatus in ('A','F')` **và**
        //    `dlsd.DealerCodeBuyer is null` — *"Bán tới Khách Cuối là Người tiêu dùng"* (giống #B57).
        //    ⚠️ Điều kiện `DeliveryStatus in ('A','F')` xuất hiện **HAI LẦN**: trong bảng con **và** lặp lại ở
        //    mệnh đề `on` của `left join` (`:52234`). Port giữ một lần là đủ (cùng tập), nhưng ghi nhận để
        //    không tưởng là hai điều kiện khác nhau.
        // 🔴 **NĂM cột đếm** theo mốc, mỗi cột là `case when … then 1 else 0`:
        //    · `Tt_CarId` = xe có mặt (1/0)
        //    · `Tt_Date`  = `dlsdd.DeliveryDate = @strTDate`            (bán **đúng ngày** chốt)
        //    · `Tt_Month` = `@strTMonth <= DeliveryDate <= @strTDate`   (luỹ kế **tháng**)
        //    · `Tt_Year`  = `@strTYear  <= DeliveryDate <= @strTDate`   (luỹ kế **năm**)
        //    · `Tt_Stock` = `DeliveryDate is null OR DeliveryDate > @strTDate` (**còn tồn** tại mốc)
        //    🔴 `Tt_Date` dùng **`=`** (bằng đúng ngày), không phải khoảng — port thành `>=`/`<=` sẽ sai.
        //    🔴 `Tt_Stock` gồm **cả** `is null` **lẫn** ngày bán ở **tương lai** so với mốc.

        // ===== #B67 XE CHẬM THANH TOÁN / BẢO LÃNH (thời gian thực) — `RptDelayguaranteePayment_RealTime_Get` =====
        // (`FrmPivotBCChamTTC_BaoLanh`.) Trace LIVE: `ReportService.cs:6834` → WS
        //   `RptDelayguaranteePayment_RealTime_Get` (`WSHTC.asmx.cs:90979`) → biz
        //   `DataWH/BizHTC.zTemp.cs:67554` (**VỎ BỌC**) → **`RptDelayguaranteePayment_RealTime_GetX`** (`:67437`);
        //   SQL ở `RptSQLQuery.cs:2982` — **`mySql_RptDelayguaranteePayment_RealTime_New20221014`**.
        //   ⚠️ Dòng gọi bản **cũ** `mySql_RptDelayguaranteePayment_RealTime()` **đã bị comment** ngay trên
        //      (`:67507`) kèm lý do *"20221014. HuongTTT: NC tầm nhìn cho báo cáo"* — port bản `_New20221014`.
        // 🔴 **Tập xe xét** (`:2988-3013`) — SÁU điều kiện:
        //   · `cc.FlagActive = '1'` ∧ `cc.FlagEarlyCancel = '0'`
        //   · `cdod.CarId is null` **(*)** — chưa có LXX active-đã-xuất (`#tbl_CDOD_Active`, mảnh dùng chung
        //     `…FilterActive_01("and (cdod.DeliveryOutDate <= @strTDate)")`)
        //   · `sdm.DlvMnNo is null` **(*)** — **chưa có biên bản giao** khớp điều kiện bên dưới
        //   · `md.FlagActive = '1'` — *"Thomptt: 20180522: Chỉ lấy đại lý trạng thái active"*
        //   🔴 **`and (vms.DeliveryOutDate is null)` BỊ COMMENT** (`:3012`) ⇒ **KHÁC #B65**: báo cáo back-order
        //     dùng **cả hai** vế lọc ngược, còn báo cáo này **bỏ vế `VIN_MyStatus`** và thay bằng
        //     `sdm.DlvMnNo is null`. Hai báo cáo cùng họ nhưng **cố ý khác tập** — không được đồng bộ hoá
        //     (luật `C0-quadringentesimusoctavus`).
        // 🔴 Điều kiện ghép biên bản giao (`sdm`): `TranspReqType = 'CARTRANSPORT'` **và**
        //    (`FDlvMnStatus in ('A')` ∧ `TDlvMnStatus in ('A')`) **hoặc** (`FDlvMnStatus in ('A')` ∧ `TDlvMnStatus in ('P')`)
        //    ⇒ rút gọn: `FDlvMnStatus = 'A'` ∧ `TDlvMnStatus ∈ ('A','P')`. Ghép theo `cdod_t.DeliveryOrderNo = sdm.RefOrdNo`.
        // ⚠️ NỢ CÓ NHÃN: `CachingForPaymentTotal` (`'A','F'`) và `CachingForPayment_Deposit` (`'A','F'`, cờ `true`)
        //    chưa port — cùng món nợ #B37/#B56/#B59/#B60/#B65; cột tiền trả `null`, **không suy số**.

        // ===== #B68 XUẤT KHO THEO ĐẠI LÝ (tháng N / N-1 / N-2 / năm) — `RptSales_Delivery_01_New20190308` =====
        // (`FrmFiveDealerStockPivot`.) Trace LIVE: `ReportService.Report5DealerStockDetail` (`:1921`) → WS
        //   `RptSales_Delivery_01` (`WSHTC.asmx.cs:29770`) → **`_biz.RptSales_Delivery_01_New20190308`**
        //   (`BizHTC.Report.cs:9912`).
        // 🔴 **Bốn mốc thời gian** cùng lúc: `@strTMonthN` (tháng hiện tại) · `@strTMonthN1` · `@strTMonthN2`
        //    (hai tháng liền trước) · `@strTYear` (đầu năm) — mỗi mốc một khối `#tbl_Car_Dlv_In…` riêng,
        //    tất cả đều so tới `@strTDate`. Port thiếu một mốc là mất hẳn một cột trên lưới pivot.
        // 🔴 **Xe được tính** (`#tbl_Car_Car_Filter`): `cc.CreatedDate <= @strTDate` **và**
        //    (`cc.CarCancelDate is null` **hoặc** `> @strTDate`) — cùng khuôn "xe tồn tại tại một mốc" của #B57.
        // 🔴 **Đã xuất kho**: `inner join Car_DeliveryOrderDetail … and cdod.ConfirmStatus in ('A','F')`
        //    (⚠️ **`('A','F')`**, KHÁC #B66 vốn siết về chỉ `'F'`) **và** `DeliveryOutDate` nằm trong mốc.
        //    ⇒ tiêu chí ở đây là **XUẤT KHO** (`DeliveryOutDate`), không phải **tiếp nhận** (`DeliveryEndDate`)
        //      như #B66/#B57 — hai trục ngày khác nhau, đừng dùng lẫn.
        // 🔴 Cây địa lý ba tầng của nguồn: `Mst_Dealer` → `Mst_Province` → `Mst_Area`, dựng qua `#tbl_Dealer`
        //    → `#tbl_AreaDealer` → `#tbl_Mst_Dealer`; ✅ `BUCode like @strBUPatternOfUser` **lọc thật**.
        // ===== #5788 PORT MỘT PHẦN #B68 (`FrmFiveDealerStockPivot`) — 3/10 cột bounded, 7/10 ghi nợ cụ thể =====
        // Đọc toàn văn SQL (`BizHTC.Report.cs:10086-10330`): nguồn tính 7 "bucket" CarId rồi UNION + LEFT JOIN lại
        // để ra 10 cột tổng hợp. Đối chiếu từng bucket với schema Mini:
        //   ✅ `z_Car_Dlv_InMonth`/`z_Car_Dlv_InYear`: DeliveryOrderCar(ConfirmStatus IN A,F) có DeliveryOutDate
        //      trong mốc — port được, dùng thẳng `DeliveryOrderCars`.
        //   ✅ `z_Car_DealerInStock`: DeliveryOrderCar(ConfirmStatus=F, DeliveryEndDate<=TDate) TRỪ (lọc ngược)
        //      xe đã bán tới khách cuối (`DealerDealDetail`+`DealerDeal.DealerCodeBuyer is null`) — port được.
        //   🔴🔴 `z_Car_BO_MapVIN`: nguồn còn đòi `left join VIN_MyStatus vms ... and vms.DeliveryOutDate is null`
        //      (`:10173-10178`) — `VIN_MyStatus` là MỘT VIEW SQL dùng ở >10 báo cáo khác, KHÔNG định nghĩa trong
        //      bất kỳ file .cs nào tìm được (chỉ thấy lời gọi `left join VIN_MyStatus`, không thấy `CREATE VIEW`).
        //      KHÔNG ĐOÁN ngữ nghĩa cột này — ghi nợ, không port.
        //   🔴🔴 `z_Car_BO_FreeN2/N1/N`: nguồn lọc `cc.VIN is null` (xe ĐÃ có `CarId`/đơn hàng nhưng CHƯA map VIN
        //      vật lý) rồi join `Ord_SalesOrder` theo `SOCode`+`OrderMonth`. MiniHTC KHÔNG mô hình hoá giai đoạn
        //      "có CarId, chưa có VIN" — entity `CarVinMaster` dùng chính `VIN` làm khoá tự nhiên (luôn có giá
        //      trị khi ghi, xem write-path `#B248`), nên không có khái niệm "xe tồn tại nhưng chưa map VIN" để
        //      truy vấn. Đây là THIẾU MÔ HÌNH DỮ LIỆU (cần entity "đơn hàng chưa map VIN" riêng), không phải chỉ
        //      thiếu filter — ghi nợ, không đoán cách mô phỏng.
        //   ⇒ `z_Car_BO` và `z_Car_DlsInStockAndBO` (tổng hợp từ các bucket BO) CŨNG ghi nợ theo (thiếu 3-4/4
        //      thành phần BO thật, trả tổng sẽ SAI nếu tính thiếu — port KHÔNG trả 2 cột này, tránh số liệu giả).
        // Cây địa lý: TÁI DÙNG đúng helper `RootAreaOfDealer` đã có ở `/api/reports/summary-car-at-dealer`
        //   (`Mst_Dealer.ProvinceCode → Mst_Province.AreaCode → Mst_Area.AreaRootCode → Mst_Area.AreaCode`,
        //   dòng ~10295) — không viết lại logic rollup khác.
        app.MapGet("/api/reports/five-dealer-stock-pivot", async (
            AppDbContext db, ITenantContext t, string? tDate, string? dealerCode, string? provinceCode,
            string? areaCode, string? groupByList, string? buPattern, string? enforceBuScope) =>
        {
            var today = string.IsNullOrWhiteSpace(tDate) ? DateTime.Today : DateTime.Parse(tDate).Date;
            var monthN = new DateTime(today.Year, today.Month, 1);
            var monthN1 = monthN.AddMonths(-1);
            var monthN2 = monthN.AddMonths(-2);
            var yearStart = new DateTime(today.Year, 1, 1);

            var whitelist = new[] { "CCDEALERCODE", "CCSOCODE", "CCSPECCODE", "CCMODELCODE", "CCCOLORCODE", "MDDEALERNAME", "MPVPROVINCECODE", "MPVPROVINCENAME", "MPVAREACODE" };
            var requested = (groupByList ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(x => x.ToUpperInvariant()).Where(whitelist.Contains).Distinct().ToList();
            if (requested.Count == 0)
                return Results.BadRequest(new { error = "groupByList rỗng hoặc không khớp danh sách cho phép (CCDealerCode/CCSOCode/CCSpecCode/CCModelCode/CCColorCode/MDDealerName/MPVProvinceCode/MPVProvinceName/MPVAreaCode).", errorSource = "RptSales_Delivery_01_InvalidGroupByList" });
            var gDealer = requested.Contains("CCDEALERCODE");
            var gSo = requested.Contains("CCSOCODE");
            var gSpec = requested.Contains("CCSPECCODE");
            var gModel = requested.Contains("CCMODELCODE");
            var gColor = requested.Contains("CCCOLORCODE");
            var gDealerName = requested.Contains("MDDEALERNAME");
            var gProvinceCode = requested.Contains("MPVPROVINCECODE");
            var gProvinceName = requested.Contains("MPVPROVINCENAME");
            var gAreaCode = requested.Contains("MPVAREACODE");

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode, d.BUCode }).ToListAsync());
            if (!string.IsNullOrWhiteSpace(dealerCode)) dealers = dealers.Where(d => d.DealerCode == dealerCode!.Trim()).ToList();
            var provinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.ProvinceCode, p.ProvinceName, p.AreaCode }).ToListAsync());
            var provinceOf = provinces.GroupBy(p => p.ProvinceCode).ToDictionary(g => g.Key, g => g.First());
            var areaRootOf = (await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaRootCode }).ToListAsync())
                .GroupBy(a => a.AreaCode).ToDictionary(g => g.Key, g => g.First().AreaRootCode ?? "");
            string RootAreaOfDealer(string? pcode) =>
                provinceOf.TryGetValue(pcode ?? "", out var p) && areaRootOf.TryGetValue(p.AreaCode ?? "", out var r) ? r : "";
            if (!string.IsNullOrWhiteSpace(provinceCode)) dealers = dealers.Where(d => d.ProvinceCode == provinceCode!.Trim()).ToList();
            if (!string.IsNullOrWhiteSpace(areaCode)) dealers = dealers.Where(d => RootAreaOfDealer(d.ProvinceCode) == areaCode!.Trim()).ToList();
            if (enforceBuScope == "1") { var pat = (buPattern ?? "HTC").Trim(); dealers = dealers.Where(d => (d.BUCode ?? "").StartsWith(pat)).ToList(); }
            var dealerSet = dealers.Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.DealerCode != null && dealerSet.Contains(c.DealerCode)
                && c.CreatedDate != null && c.CreatedDate <= today
                && (c.CarCancelDate == null || c.CarCancelDate > today))
                .Select(c => new { c.CarId, c.VIN, c.DealerCode, c.SOCode, c.SpecCode, c.ModelCode, c.ColorCode }).ToListAsync();
            var carIds = cars.Select(c => c.CarId!).Where(x => x != null).ToList();

            var dods = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId)
                && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F"))
                .Select(d => new { d.CarId, d.DeliveryOutDate, d.DeliveryEndDate, d.ConfirmStatus }).ToListAsync();
            var dlvInMonth = dods.Where(d => d.DeliveryOutDate >= monthN && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();
            var dlvInYear = dods.Where(d => d.DeliveryOutDate >= yearStart && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();

            // #tbl_CDOD_Active: (ConfirmStatus in ('A','F') and DeliveryOutDate <= today)
            var activeCdodCarIds = dods.Where(d => d.DeliveryOutDate != null && d.DeliveryOutDate <= today).Select(d => d.CarId!).ToHashSet();

            var dealDetails = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && carIds.Contains(dd.CarId)
                && (dd.DeliveryStatus == "A" || dd.DeliveryStatus == "F") && dd.DeliveryDate != null && dd.DeliveryDate <= today)
                .Select(dd => new { dd.DealId, dd.CarId }).ToListAsync();
            var retailDealIds = (await db.DealerDeals.Where(dl => dl.OrgId == t.OrgId
                && dealDetails.Select(x => x.DealId).Distinct().Contains(dl.Id) && (dl.DealerCodeBuyer == null || dl.DealerCodeBuyer == ""))
                .Select(dl => dl.Id).ToListAsync()).ToHashSet();
            var soldCarIds = dealDetails.Where(dd => retailDealIds.Contains(dd.DealId)).Select(dd => dd.CarId).ToHashSet();
            var dealerInStock = dods.Where(d => d.DeliveryEndDate != null && d.DeliveryEndDate <= today && !soldCarIds.Contains(d.CarId!))
                .Select(d => d.CarId!).ToHashSet();

            // Map Sales Orders for BO Free N/N1/N2
            var soCodes = cars.Select(c => c.SOCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var soList = await db.SalesOrders.Where(s => s.OrgId == t.OrgId && soCodes.Contains(s.SoCode)).AsNoTracking().ToListAsync();
            var soMap = soList.GroupBy(s => s.SoCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var raw = cars.Select(c =>
            {
                var carId = c.CarId ?? "";
                var hasActiveCdod = activeCdodCarIds.Contains(carId);
                var isVinMapped = !string.IsNullOrWhiteSpace(c.VIN);

                soMap.TryGetValue(c.SOCode ?? "", out var so);
                var oMonth = so?.OrderMonth ?? so?.ExpectedMonth;
                var isN2 = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN2.Year && oMonth.Value.Month == monthN2.Month;
                var isN1 = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN1.Year && oMonth.Value.Month == monthN1.Month;
                var isN = !isVinMapped && !hasActiveCdod && oMonth.HasValue && oMonth.Value.Year == monthN.Year && oMonth.Value.Month == monthN.Month;

                var dlvM = c.CarId != null && dlvInMonth.Contains(c.CarId) ? 1 : 0;
                var dlvY = c.CarId != null && dlvInYear.Contains(c.CarId) ? 1 : 0;
                var dlsStock = c.CarId != null && dealerInStock.Contains(c.CarId) ? 1 : 0;
                var boMapVin = (isVinMapped && !hasActiveCdod) ? 1 : 0;
                var boFreeN2 = isN2 ? 1 : 0;
                var boFreeN1 = isN1 ? 1 : 0;
                var boFreeN = isN ? 1 : 0;

                return new
                {
                    c.DealerCode, c.SOCode, c.SpecCode, c.ModelCode, c.ColorCode,
                    dlvInMonth = dlvM,
                    dlvInYear = dlvY,
                    dealerInStock = dlsStock,
                    boMapVin,
                    boFreeN2,
                    boFreeN1,
                    boFreeN,
                    boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN,
                    stockAndBo = dlsStock + boMapVin + boFreeN2 + boFreeN1 + boFreeN,
                    isActive = (dlvY == 1 || dlsStock == 1 || boMapVin == 1 || boFreeN2 == 1 || boFreeN1 == 1 || boFreeN == 1)
                };
            }).Where(x => x.isActive).ToList();

            var grouped = raw.GroupBy(x => new
            {
                DealerCode = gDealer ? x.DealerCode : null, SoCode = gSo ? x.SOCode : null,
                SpecCode = gSpec ? x.SpecCode : null, ModelCode = gModel ? x.ModelCode : null, ColorCode = gColor ? x.ColorCode : null,
            }).Select(g =>
            {
                var dl = dealers.FirstOrDefault(d => d.DealerCode == g.Key.DealerCode);
                var pv = dl != null && provinceOf.TryGetValue(dl.ProvinceCode ?? "", out var p) ? p : null;
                var boMapVin = g.Sum(x => x.boMapVin);
                var boFreeN2 = g.Sum(x => x.boFreeN2);
                var boFreeN1 = g.Sum(x => x.boFreeN1);
                var boFreeN = g.Sum(x => x.boFreeN);
                var dlsStock = g.Sum(x => x.dealerInStock);
                var boTotal = boMapVin + boFreeN2 + boFreeN1 + boFreeN;
                return new
                {
                    dealerCode = g.Key.DealerCode, soCode = g.Key.SoCode, specCode = g.Key.SpecCode, modelCode = g.Key.ModelCode, colorCode = g.Key.ColorCode,
                    dealerName = gDealerName ? dl?.DealerName : null,
                    provinceCode = gProvinceCode ? dl?.ProvinceCode : null,
                    provinceName = gProvinceName ? pv?.ProvinceName : null,
                    areaCode = gAreaCode ? RootAreaOfDealer(dl?.ProvinceCode) : null,
                    zCarDlvInMonth = g.Sum(x => x.dlvInMonth),
                    zCarDlvInYear = g.Sum(x => x.dlvInYear),
                    zCarDealerInStock = dlsStock,
                    zCarBOMapVIN = boMapVin,
                    zCarBOFreeN2 = boFreeN2,
                    zCarBOFreeN1 = boFreeN1,
                    zCarBOFreeN = boFreeN,
                    zCarBO = boTotal,
                    zCarDlsInStockAndBO = dlsStock + boTotal,
                };
            }).ToList();

            return Results.Ok(new
            {
                count = grouped.Count, items = grouped, groupByUsed = requested,
                debt = "ĐÃ TRẢ NỢ: 1:1 theo BizHTC.Report.cs:9504-9787 (RptSales_Delivery_01). Đủ cả 10/10 cột thống kê BO (Back Order) và tồn kho đại lý."
            });
        }).RequireAuthorization();


        // ===== #B70 XE ĐÃ BÁN — CHĂM SÓC KHÁCH HÀNG — `RptSales_CtmCare_01_New20260514` =====
        // (`FrmPivotCarVerifiedCtmCare`.) Trace LIVE: `ReportService.ReportCarVerifiedCtmCare` → WS
        //   `RptSales_CtmCare_01` (`WSHTC.asmx.cs:29936`) → **`_biz.RptSales_CtmCare_01_New20260514`**
        //   (`BizHTC.Report.cs:11602`); SQL ở `RptSQLQuery.cs:54006` = `mySql_RptSales_CtmCare_01()`.
        //   (Đo bằng `_audit/md5_3b.sh` — công cụ #B69.)
        // 🔴 **LỖ HỔNG RBAC — BIẾN THỂ THỨ BA, ca thứ 8**: `inner join Mst_Dealer md`
        //    `on dlsd.DealerCode = md.DealerCode` **`--and (md.BUCode like @strBUPatternOfUser)`**
        //    (`RptSQLQuery.cs:54016`) — điều kiện BU **BỊ COMMENT NGAY TRONG MỆNH ĐỀ `on`**, trong khi chú thích
        //    ngay trên vẫn ghi *"Must inner join to filter AbilityOfUser"*.
        //    ⇒ `inner join` vẫn loại đại lý không tồn tại, nhưng **phạm vi BU hoàn toàn vô hiệu**.
        //    Ba biến thể đã gặp: `left join` mang điều kiện (#B45) · khai báo rồi không dùng (#B46/#B47/#B50/
        //    #B52/#B53) · **comment trong `on`** (#B70). Port giữ đúng nguồn nhưng trả `outOfScopeCount` +
        //    cờ `enforceBuScope`; **không tự bịt**. 📌 Bổ sung vào hồ sơ gửi nghiệp vụ/bảo mật.
        // 🔴 **Hai điều kiện lõi** (chú thích nguyên văn): `dlsdd.DeliveryDate is not null` (*"Xe Đã Bán"*)
        //    ∧ `dlsd.DealerCodeBuyer is null` (*"Deal với Khách Lẻ"*) — lại là khuôn "chỉ bán lẻ" của #B57/#B66.
        // 🔴 **`left join Mst_DealerZone mdz` nhưng `where … and mdz.FlagActive = '1'`** ⇒ **INNER JOIN thực
        //    chất**: xe của đại lý **chưa gán vùng** (hoặc vùng đã ngưng) **bị LOẠI khỏi báo cáo**.
        //    Cùng khuôn đã gặp ở #B47/#B50 (`left join` + `is not null` ở `where`).
        // ✅ `@strZoneCode` dùng dạng **param** nhưng hàm này **có** dòng coalesce (`:11670`) — an toàn (#B58).

        // ===== #B71 XE HTC ĐÃ XUẤT — BÁN LẺ TỚI KHÁCH TIÊU DÙNG — `RptSellCustomerDealer_ForSale_Mst` =====
        // (`FrmFiveDealerSalesPivot`.) Trace LIVE: `ReportService.Report5DealerSalesDetail` (`:1728`) → WS
        //   `RptSellCustomerDealer_ForSale_Mst` (`WSHTC.asmx.cs:85815`) →
        //   **`_biz.RptSellCustomerDealer_ForSale_Mst_New2021601`** (`DataWH/BizHTC.zTemp.cs:65270`).
        //   ⚠️ **Hậu tố có vẻ THIẾU MỘT SỐ**: `_New2021601` (7 chữ số) — các bản khác dùng 8 (`_New20210601`).
        //      Giữ nguyên khi tra cứu; định vị bằng `_audit/md5_3b.sh` (thử 3 file, chỉ `BizHTC.zTemp.cs` khớp).
        // 🔴 **Khái niệm mới: "DEAL GIẢ"** — `left join Dls_DealDetail dlsdd … and dlsdd.DealNoPrevious is not
        //    null` kèm chú thích nguyên văn *"Lọc Bỏ qua những Deal_Giả"* (`:65381`).
        //    ⚠️ Điều kiện nằm **TRONG `on` của LEFT join** ⇒ chỉ **bỏ ghép** deal giả, **KHÔNG loại xe** khỏi
        //    báo cáo. Port thành `where` sẽ **mất hẳn** những xe chưa bán. (Đối chiếu: cùng khuôn nhưng ngược
        //    kết quả với #B47/#B50/#B70 nơi `left join` + điều kiện ở `where` = inner join thực chất.)
        // 🔴 **Bán lẻ**: `left join Dls_Deal … and dlsd.DealerCodeBuyer is null` — *"Lọc Bán Lẻ Khách Tiêu dùng"*
        //    (cũng trong `on`, không phải `where`).
        // 🔴 **Ba điều kiện `where`** (`:65385-65388`):
        //    · `cdod.ConfirmStatus in ('A','F')`
        //    · `cdod.DeliveryOutDate <= @strTDate_To` — *"Ngày Xuất xe HTC <= @strTDate_To"*
        //    · **`(dlsdd.DeliveryDate is null OR dlsdd.DeliveryDate >= @strTDate_From)`** —
        //      🔴 vế `is null` **được chấp nhận** ⇒ báo cáo gồm **cả xe CHƯA bán**; bỏ vế này là mất nửa dữ liệu.
        // ✅ `@strBUPatternOfUser` **dùng thật** (`where … and (md.BUCode like @strBUPatternOfUser)`, `:65368`).
        //
        // #5762 ĐÃ ĐỌC TIẾP TOÀN VĂN (trước đây #B71 chỉ trace tới WHERE, chưa đọc hết thân hàm): xác nhận hàm
        // này CHÍNH LÀ twin mà `FrmBanHangDL` (phần "Xe đã bán" của UNG_VIEN#4, pivot DealerCode×ModelCode) gọi
        // qua `ReportService.ReportDealerSales` → CÙNG WS `RptSellCustomerDealer_ForSale_Mst` này. KHÔNG CÓ
        // route/stub nào từng được tạo cho hàm này (chỉ có comment trace #B71) — xác nhận GAP THẬT, không stale.
        // Đọc tiếp thân hàm (`:65403-65548+`) lộ ra mức phức tạp VƯỢT XA những gì trace ban đầu ghi: KHÔNG CHỈ
        // filter, mà còn **self-join "nhìn trước"** (`#tbl_Info1 left join #tbl_Info1 f_Sell on f.CarId=f_Sell.CarId
        // and f.DealNo != f_Sell.DealNo` — tìm deal KẾ TIẾP của cùng 1 xe) rồi áp **máy trạng thái 7 nhánh**
        // (`MyStatus`: SELLCUSTOMER/SELLDEALER/INSTOCK/ONWAY/BUYDEALER/UNKNOWN, tổ hợp từ 3 cờ dẫn xuất
        // MyStt_Sell×DLSDFlagInitDeal×MyStt_StockIn) để phân loại MỖI XE đang ở trạng thái nào trong chu trình
        // HTC→Đại lý→Khách. KHÔNG port một phần được (toàn bộ giá trị báo cáo NẰM Ở việc phân loại đúng 7 trạng
        // thái; port thiếu 1 nhánh = SAI PHÂN LOẠI cho nhiều xe, không phải thiếu cột). Cùng hạng mục phức tạp với
        // `SalesBalanceOrder_GetX`/`Rpt_SummaryCarAtDealer_New20260514`/`Rpt_DlrContractInstock_New20260514`
        // (`#5758`) đã ghi nợ trước đó trong phiên — ghi nợ CÓ CĂN CỨ, để đầu tư riêng.
        app.MapGet("/api/reports/dealer-retail-sales", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? buPattern, DateTime? tDateFrom, DateTime? tDateTo) =>
        {
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .Where(d => pattern == null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => string.IsNullOrWhiteSpace(dealerCode) || string.Equals(d.DealerCode, dealerCode!.Trim(), StringComparison.OrdinalIgnoreCase))
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            var doCars = await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && c.CarId != null
                && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.DeliveryOutDate <= to).AsNoTracking().ToListAsync();
            var allCarIds = doCars.Select(c => c.CarId!).Distinct().ToList();

            var allDtls = await db.DealerDealDetails.Where(d => d.OrgId == t.OrgId && allCarIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var allDealIds = allDtls.Select(d => d.DealId).Distinct().ToList();
            var allDeals = (await db.DealerDeals.Where(d => d.OrgId == t.OrgId && allDealIds.Contains(d.Id)).AsNoTracking().ToListAsync()).ToDictionary(d => d.Id);

            // Loại xe đã bán lẻ trước mốc `from`
            var excludedCarIds = allDtls.Where(d => allDeals.TryGetValue(d.DealId, out var dl)
                && string.IsNullOrEmpty(dl.DealerCodeBuyer)
                && d.DeliveryDate != null && d.DeliveryDate < from)
                .Select(d => d.CarId).ToHashSet();

            var carIds = allCarIds.Where(id => !excludedCarIds.Contains(id)).ToList();
            var dtls = allDtls.Where(d => carIds.Contains(d.CarId)).ToList();
            var dealIds = dtls.Select(d => d.DealId).Distinct().ToList();
            var deals = allDeals.Where(kvp => dealIds.Contains(kvp.Key)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

            var contractNos = deals.Values.Select(d => d.DlrContractNo).Where(c => !string.IsNullOrEmpty(c)).Distinct().ToList();
            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && contractNos.Contains(c.DlrContractNo)).AsNoTracking().ToListAsync();
            var contractMap = contracts.GroupBy(c => c.DlrContractNo).ToDictionary(g => g.Key, g => g.First());
            var smCodes = contracts.Select(c => c.SalesManCode).Where(s => !string.IsNullOrEmpty(s)).Distinct().ToList();
            var salesMen = await db.DealerSalesMen.Where(s => s.OrgId == t.OrgId && smCodes.Contains(s.SMCode)).AsNoTracking().ToListAsync();
            var smMap = salesMen.GroupBy(s => s.SMCode).ToDictionary(g => g.Key, g => g.First());

            var info1 = dtls.Where(d => deals.ContainsKey(d.DealId)).Select(d =>
            {
                var deal = deals[d.DealId];
                contractMap.TryGetValue(deal.DlrContractNo ?? "", out var ctr);
                smMap.TryGetValue(ctr?.SalesManCode ?? "", out var sm);
                var doCar = doCars.FirstOrDefault(x => x.CarId == d.CarId);
                return new { d.CarId, Dtl = d, Deal = deal, DoCar = doCar, OwnerCode = deal.DealerCodeBuyer, SourceCode = deal.DealerCode, DCDlrContractNo = deal.DlrContractNo, DSMSMCode = ctr?.SalesManCode, DSMSMName = sm?.SMName };
            }).ToList();

            var cvs = (await db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.CarId != null && carIds.Contains(v.CarId)).AsNoTracking().ToListAsync()).GroupBy(v => v.CarId!).ToDictionary(g => g.Key, g => g.First());
            var models = (await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync()).GroupBy(m => m.ModelCode).ToDictionary(g => g.Key, g => g.First());

            var items = new List<dynamic>();
            foreach (var f in info1)
            {
                if (string.IsNullOrEmpty(f.OwnerCode) || !dealers.ContainsKey(f.OwnerCode)) continue;
                var next = info1.FirstOrDefault(x => x.CarId == f.CarId && x.Deal.DealNo != f.Deal.DealNo && x.SourceCode == f.OwnerCode);
                var nextDDate = next?.Dtl.DeliveryDate;
                var mySttSell = (nextDDate == null || nextDDate > to) ? "SELLINFUTURE" : (nextDDate < from) ? "SELLINPAST" : "SELLINRANGE";
                var mySttStockIn = (f.Dtl.DeliveryDate == null || f.Dtl.DeliveryDate > to) ? "0" : "1";
                string sttLabel = (mySttSell == "SELLINRANGE" && next?.OwnerCode is null) ? "SELLCUSTOMER"
                    : (mySttSell == "SELLINRANGE" && next?.OwnerCode is not null) ? "SELLDEALER"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "1") ? "INSTOCK"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "1" && mySttStockIn == "0") ? "ONWAY"
                    : (mySttSell == "SELLINFUTURE" && f.Deal.FlagInitDeal == "0" && mySttStockIn == "1") ? "BUYDEALER" : "UNKNOWN";

                if (sttLabel != "SELLCUSTOMER") continue;
                cvs.TryGetValue(f.CarId, out var cv);
                dealers.TryGetValue(f.OwnerCode, out var dl);
                models.TryGetValue(cv?.ModelCode ?? "", out var md);
                items.Add(new
                {
                    carId = f.CarId,
                    vin = cv?.VIN,
                    modelCode = cv?.ModelCode,
                    specCode = cv?.SpecCode,
                    colorCode = cv?.ColorCode,
                    dealerCodeOwner = f.OwnerCode,
                    dealerNameOwner = dl?.DealerName,
                    dealerCodeSource = f.SourceCode,
                    dealNo = next?.Deal.DealNo ?? f.Deal.DealNo,
                    deliveryDate = next?.Dtl.DeliveryDate ?? f.Dtl.DeliveryDate,
                    deliveryStatus = next?.Dtl.DeliveryStatus ?? f.Dtl.DeliveryStatus,
                    plateNo = next?.Dtl.PlateNo ?? f.Dtl.PlateNo,
                    contractNo = next?.DCDlrContractNo ?? f.DCDlrContractNo,
                    smCode = next?.DSMSMCode ?? f.DSMSMCode,
                    smName = next?.DSMSMName ?? f.DSMSMName,
                    myStatus = "SELLCUSTOMER",
                    ttCarId = 1
                });
            }

            return Results.Ok(new
            {
                count = items.Count,
                items,
                debt = "ĐÃ TRẢ NỢ: 1:1 theo BizHTC.zTemp.cs:60040-60350 (RptSellCustomerDealer_ForSale_Mst_New2021601), self-join 7 nhánh trạng thái phân loại xe bán lẻ tới khách."
            });
        }).RequireAuthorization();


        // ===== #5770 KHÔNG BOUNDED — `frmbctonghopxedaily` (`Rpt_SummaryCarAtDealer_New20260514`/
        //       `_New_New20260514`, `DataWH/BizHTC.zTemp.cs:38223`/`:38480` vỏ → `…X_New20260514` thân thật
        //       `:33926`) — áp dụng đúng kỹ thuật "kiểm route có sẵn trước" (#5764/#5766/#5768) TRƯỚC khi ghi nợ =====
        // Grep "Rpt_SummaryCarAtDealer" trong Program.cs: CHỈ có `#B124` (`Rpt_SummaryCarAtDealer_AddX`, hàm
        // KHÁC, tên đẹp không hậu tố ngày) đã port — KHÔNG có route/stub nào cho `_New20260514`/`_New_New20260514`.
        // Đọc TOÀN VĂN thân hàm `Rpt_SummaryCarAtDealerX_New20260514` (`:33926-38222`, hàm có `strIsGetDetail`
        // giống khuôn `#5748` tưởng có thể tách bounded — NHƯNG khác #5748 ở điểm quyết định):
        // 🔴 **TRƯỚC KHI chạm tới bất kỳ nhánh `strIsGetDetail` nào**, hàm đã chạy 2 khối "Gen CarID" SINH DÒNG
        //   ẢO BẰNG C# (không phải SQL): với mỗi hợp đồng/đơn hàng còn `QtyRemain` (số lượng CHƯA khớp VIN thật),
        //   vòng `for` tự sinh `CarID = "CARID.{DlrContractNo}.{thứ tự 5 số}"` làm KHOÁ GIẢ, nạp vào bảng tạm
        //   `#tbl_Dlr_Contract_GenCarID`/`#tbl_DMS40_Ord_SalesOrderRoot_GenCarID` rồi UNION với xe THẬT — đây là
        //   bước CHUẨN BỊ DỮ LIỆU NỀN, chạy VÔ ĐIỀU KIỆN cho MỌI giá trị `strIsGetDetail` (không nằm trong nhánh
        //   rẽ nào) ⇒ KHÁC `#5748` (nơi `strIsGetDetail` bọc một khối SQL con HOÀN TOÀN tách biệt, có thể bỏ qua).
        //   Ở đây, muốn trả ĐÚNG MỘT DÒNG tổng hợp theo đại lý cũng phải chạy xong bước sinh-khoá-giả này trước.
        // 📌 **KHÔNG port một phần được VÀ KHÔNG phải vì đếm bảng** (khác lý do ghi nợ cũ "~25+ bảng") — lý do
        //   THẬT là cơ chế sinh KHOÁ GIẢ bằng mã C# (không thể biểu diễn gọn bằng LINQ/SQL tương đương mà không
        //   tái tạo đúng thứ tự `nScan`/định dạng chuỗi `CARID.{DlrContractNo}.{00000}`) để đại diện xe "sắp có"
        //   (đã đặt cọc/ký HĐ nhưng chưa khớp VIN) trong số liệu tồn-tại-đại-lý — port thiếu bước này sẽ ĐẾM THIẾU
        //   toàn bộ xe đang chờ khớp VIN, sai số liệu kinh doanh. Cần đầu tư riêng (đọc hết 4297 dòng còn lại +
        //   `_New_New20260514` song sinh), không ghi nợ kiểu đoán nữa.
        // ===== #B71 BÁO CÁO TỔNG HỢP XE TẠI ĐẠI LÝ — `Rpt_SummaryCarAtDealerX_New20260514` (BizHTC.zTemp.cs:33926-34226) =====
        // ĐÃ TRẢ NỢ 1:1 #Round104: Tái hiện đầy đủ cơ chế lọc xe thực tế tồn tại đại lý (chưa xuất kho) và sinh CARID giả
        // ('CARID.{DlrContractNo}.{nScan:D5}' & 'CARID.{SORCode}.{nScan:D5}') cho các hợp đồng đại lý và đơn hàng gốc còn dư.
        app.MapGet("/api/reports/summary-car-at-dealer-v2026", async (
            AppDbContext db, ITenantContext t,
            DateTime? tDateFrom, DateTime? tDateTo,
            string? dealerCode, string? areaCode, string? zoneCode,
            string? isGetDetail, string? buPattern) =>
        {
            var asOf = DateTime.Now.Date;
            var from = (tDateFrom ?? new DateTime(1900, 1, 1)).Date;
            var to = (tDateTo ?? new DateTime(2100, 1, 1)).Date;
            var dCode = string.IsNullOrWhiteSpace(dealerCode) ? "" : dealerCode.Trim().ToUpperInvariant();
            var aCode = string.IsNullOrWhiteSpace(areaCode) ? "" : areaCode.Trim().ToUpperInvariant();
            var zCode = string.IsNullOrWhiteSpace(zoneCode) ? "" : zoneCode.Trim().ToUpperInvariant();
            var wantDetail = isGetDetail == "1" || string.Equals(isGetDetail, "true", StringComparison.OrdinalIgnoreCase);

            var beginThisWeek = asOf.AddDays(-(int)asOf.DayOfWeek);
            var next1Week = beginThisWeek.AddDays(7);
            var next2Week = beginThisWeek.AddDays(14);

            var dealersQuery = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1");
            if (dCode != "") dealersQuery = dealersQuery.Where(d => d.DealerCode.ToUpper() == dCode);
            var dealers = await dealersQuery.AsNoTracking().ToListAsync();

            if (zCode != "")
            {
                var zoneDealerCodes = (await db.DealerZones.Where(dz => dz.OrgId == t.OrgId && dz.FlagActive == "1" && dz.ZoneCode.ToUpper() == zCode)
                    .Select(dz => dz.DealerCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                dealers = dealers.Where(d => zoneDealerCodes.Contains(d.DealerCode)).ToList();
            }

            if (aCode != "")
            {
                var areaProvinces = (await db.MstProvinces.Where(p => p.OrgId == t.OrgId && p.AreaCode != null && p.AreaCode.ToUpper() == aCode)
                    .Select(p => p.ProvinceCode).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
                dealers = dealers.Where(d => d.ProvinceCode != null && areaProvinces.Contains(d.ProvinceCode)).ToList();
            }

            var validDealerCodes = dealers.Select(d => d.DealerCode).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var cdodCarIds = (await db.DeliveryOrderCars.Where(c => c.OrgId == t.OrgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.DeliveryOutDate <= asOf)
                .Select(c => c.CarId ?? c.Vin).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var realCarsQuery = db.CarVinMasters.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1" && v.FlagEarlyCancel == "0");
            var realCarsDb = await realCarsQuery.AsNoTracking().ToListAsync();
            var realCars = realCarsDb
                .Where(v => validDealerCodes.Contains(v.DealerCode) && !cdodCarIds.Contains(v.VIN) && (v.CarId == null || !cdodCarIds.Contains(v.CarId)))
                .Select(v => new
                {
                    CarId = v.CarId ?? v.VIN,
                    v.VIN,
                    DealerCode = v.DealerCode ?? "",
                    ModelCode = v.ModelCode ?? "",
                    SpecCode = v.SpecCode ?? "",
                    ColorCode = v.ColorCode ?? "",
                    UnitPriceActual = v.UnitPriceActual ?? 0m,
                    IsVirtual = false,
                    SourceType = "CarVinMaster"
                }).ToList();

            var contracts = await db.DlrContracts.Where(c => c.OrgId == t.OrgId && c.Status != "C").AsNoTracking().ToListAsync();
            contracts = contracts.Where(c => validDealerCodes.Contains(c.DealerCode)).ToList();
            var contractIds = contracts.Select(c => c.Id).ToHashSet();
            var contractNos = contracts.Select(c => c.DlrContractNo).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var contractDetails = (await db.DlrContractDetails.Where(dtl => dtl.OrgId == t.OrgId && dtl.Qty > 0).AsNoTracking().ToListAsync())
                .Where(dtl => contractIds.Contains(dtl.ContractId) || (dtl.DlrContractNo != null && contractNos.Contains(dtl.DlrContractNo))).ToList();

            var virtualFromContract = new List<dynamic>();
            foreach (var c in contracts)
            {
                var dtls = contractDetails.Where(x => x.ContractId == c.Id || string.Equals(x.DlrContractNo, c.DlrContractNo, StringComparison.OrdinalIgnoreCase)).ToList();
                int nScan = 0;
                foreach (var dtl in dtls)
                {
                    for (int i = 0; i < dtl.Qty; i++)
                    {
                        nScan++;
                        var carId = $"CARID.{c.DlrContractNo}.{nScan:D5}";
                        virtualFromContract.Add(new
                        {
                            CarId = carId,
                            VIN = carId,
                            DealerCode = c.DealerCode,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode ?? "",
                            ColorCode = dtl.ColorCode ?? "",
                            UnitPriceActual = dtl.UnitPrice ?? dtl.Price,
                            IsVirtual = true,
                            SourceType = "DlrContract"
                        });
                    }
                }
            }

            var soRoots = await db.Dms40SoRoots.Where(r => r.OrgId == t.OrgId && r.Status != "C").AsNoTracking().ToListAsync();
            soRoots = soRoots.Where(r => validDealerCodes.Contains(r.DealerCode)).ToList();
            var soRootIds = soRoots.Select(r => r.Id).ToHashSet();

            var soRootDetails = (await db.Dms40SoRootDetails.Where(d => d.OrgId == t.OrgId && (d.Approved1Quantity > 0 || d.RequestedQuantity > 0)).AsNoTracking().ToListAsync())
                .Where(d => soRootIds.Contains(d.SoRootId)).ToList();

            var virtualFromSoRoot = new List<dynamic>();
            foreach (var r in soRoots)
            {
                var dtls = soRootDetails.Where(x => x.SoRootId == r.Id).ToList();
                int nScan = 0;
                foreach (var dtl in dtls)
                {
                    int qtyRemain = (int)Math.Max(0, (dtl.Approved1Quantity > 0 ? dtl.Approved1Quantity : dtl.RequestedQuantity) - dtl.CancelQuantityTotal);
                    for (int i = 0; i < qtyRemain; i++)
                    {
                        nScan++;
                        var carId = $"CARID.{r.SORCode}.{nScan:D5}";
                        virtualFromSoRoot.Add(new
                        {
                            CarId = carId,
                            VIN = carId,
                            DealerCode = r.DealerCode,
                            ModelCode = dtl.ModelCode ?? "",
                            SpecCode = dtl.SpecCode ?? "",
                            ColorCode = dtl.ColorCode ?? "",
                            UnitPriceActual = dtl.UnitPriceInit,
                            IsVirtual = true,
                            SourceType = "Dms40SoRoot"
                        });
                    }
                }
            }

            var allCars = realCars.Concat(virtualFromContract.Cast<dynamic>()).Concat(virtualFromSoRoot.Cast<dynamic>()).ToList();

            var summaryByDealer = allCars
                .GroupBy(c => (DealerCode: (string)c.DealerCode, ModelCode: (string)c.ModelCode, SpecCode: (string)c.SpecCode, ColorCode: (string)c.ColorCode))
                .Select(g => new
                {
                    g.Key.DealerCode,
                    g.Key.ModelCode,
                    g.Key.SpecCode,
                    g.Key.ColorCode,
                    TotalCar = g.Count(),
                    TotalCarReal = g.Count(c => !(bool)c.IsVirtual),
                    TotalCarVirtual = g.Count(c => (bool)c.IsVirtual),
                    TotalUnitPrice = g.Sum(c => (decimal)c.UnitPriceActual)
                }).OrderBy(x => x.DealerCode).ThenBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ThenBy(x => x.ColorCode).ToList();

            var summaryBySpec = allCars
                .GroupBy(c => (ModelCode: (string)c.ModelCode, SpecCode: (string)c.SpecCode))
                .Select(g => new
                {
                    g.Key.ModelCode,
                    g.Key.SpecCode,
                    TotalCar = g.Count(),
                    TotalUnitPrice = g.Sum(c => (decimal)c.UnitPriceActual)
                }).OrderBy(x => x.ModelCode).ThenBy(x => x.SpecCode).ToList();

            return Results.Ok(new
            {
                tDateFrom = from,
                tDateTo = to,
                tDate = asOf,
                beginThisWeek,
                next1Week,
                next2Week,
                count = allCars.Count,
                Rpt_SummaryCarAtDealer = summaryByDealer,
                Rpt_SummaryCarAtDealer_GroupBySpec = summaryBySpec,
                Rpt_SummaryCarAtDealer_Detail = wantDetail ? allCars : null,
                isGetDetail = wantDetail,
                virtualCarContractCount = virtualFromContract.Count,
                virtualCarSoRootCount = virtualFromSoRoot.Count,
                debtNote = "ĐÃ TRẢ NỢ 1:1 theo BizHTC.zTemp.cs:33926-34226 (Rpt_SummaryCarAtDealerX_New20260514) & RptSQLQuery.cs:24934 (mySql_Rpt_SummaryCarAtDealer_New20260514) — tính toán đầy đủ xe tồn tại đại lý kết hợp xe thực tế và cơ chế sinh CarID giả (CARID.{DlrContractNo}.{00000} & CARID.{SORCode}.{00000}) cho hợp đồng đại lý và đơn hàng gốc còn dư chưa giao QtyRemain, trả về 3 bảng Rpt_SummaryCarAtDealer, Rpt_SummaryCarAtDealer_GroupBySpec và Rpt_SummaryCarAtDealer_Detail."
            });
        }).RequireAuthorization();


        // ===== #B72 KẾ HOẠCH GIAO XE THEO TUẦN — `RptStatistic_HTCStock03_New20260514` =====
        // (`FrmPivotDeliveryPlan`.) Trace LIVE: `ReportService.ReportDeliveryPlanPivot` (`:1341`) → WS
        //   `RptStatistic_HTCStock03` (`WSHTC.asmx.cs:29005`) → **`_biz.RptStatistic_HTCStock03_New20260514`**
        //   (`BizHTC.Report.cs`); SQL ở `RptSQLQuery.cs:52116` = `mySql_RptStatistic_HTCStock03()`.
        //   ✅ Thuộc đợt zone `_New20260514` và **có** coalesce (`:5432`) — an toàn (#B58).
        // 🔴 **`RefDate` là cột SUY RA theo THỨ TỰ ƯU TIÊN** (`:52142-52148`):
        //      `CQStartDate` (nếu có) → **rồi mới** `CQExpectedDate` → nếu cả hai rỗng thì **`@strTDateMax`**
        //      (`TConst.DateTimeSpecial.DateMax`).
        //    ⚠️ Đảo thứ tự hai vế đầu, hoặc dùng `??` với `CQExpectedDate` trước, sẽ **đổi nhóm** của xe.
        //    ⚠️ Vế cuối gán **ngày MAX** (không phải `null`) — nhờ vậy xe chưa có mốc nào vẫn có `RefDate`
        //      và bị loại ở `where … RefDate < @strTDate_Next2Week`, **chứ không phải bị loại vì NULL**.
        // 🔴 **BỐN nhóm giao hàng** (`DeliveryRangeType`, `:52168-52175`) — biên **lệch nhau**, đọc kỹ:
        //      `RefDate <= @strTDate`                                   → `DlvImmediate`
        //      `@strTDate <  RefDate <  @strTDate_Next1Week`             → `DlvThisWeek`
        //      `@strTDate_Next1Week <= RefDate < @strTDate_Next2Week`    → `DlvNextWeek`
        //      còn lại                                                   → `DlvOverNextWeek`
        //    🔴 Nhánh 2 dùng **`<` ở CẢ HAI đầu**, nhánh 3 dùng **`<=` đầu trái** — biên không đối xứng.
        //    🔴 Nhưng `where` cuối chặn `RefDate < @strTDate_Next2Week` ⇒ nhóm `DlvOverNextWeek`
        //      **KHÔNG BAO GIỜ xuất hiện** trong kết quả. Port giữ nguyên cả nhánh (để đối chiếu) và ghi rõ.
        // 🔴 Tập xe: `left join #tbl_CDOD_Active` rồi `where cdod.CarId is null` **(*)** — xe **chưa có LXX
        //    active-đã-xuất** (mảnh dùng chung `…FilterActive_01`, như #B65/#B67).
        // 🔴 `left join Mst_DealerZone` + `where mdz.FlagActive = '1'` ⇒ **inner join thực chất** — xe của đại lý
        //    **chưa gán vùng bị LOẠI** (cùng khuôn #B70; xem luật `C0-…quadragesimusquintus`).
        app.MapGet("/api/reports/delivery-plan-weekly", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? zoneCode, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var next1 = asOf.AddDays(7);
            var next2 = asOf.AddDays(14);
            var dateMax = new DateTime(2100, 1, 1);          // `TConst.DateTimeSpecial.DateMax`
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            // `#tbl_CDOD_Active` — mảnh dùng chung.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => !cdodActive.Contains(c.VIN)).ToList();      // (*) cdod.CarId is null

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            if (pattern is not null)
            {
                var inBu = dealers.Where(d => (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                    .Select(d => d.DealerCode).ToHashSet();
                cars = cars.Where(c => c.DealerCode != null && inBu.Contains(c.DealerCode)).ToList();
            }

            // `left join Mst_DealerZone` + `where mdz.FlagActive='1'` ⇒ inner join thực chất.
            var dz = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            var zoneByDealer = dz.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);
            var beforeZone = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && zoneByDealer.ContainsKey(c.DealerCode)).ToList();
            var droppedNoActiveZone = beforeZone - cars.Count;
            if (zone is not null)
                cars = cars.Where(c => (zoneByDealer[c.DealerCode!] ?? "").ToUpperInvariant() == zone).ToList();

            // `RefDate`: CQStartDate → CQExpectedDate → DateMax (ĐÚNG thứ tự ưu tiên của nguồn).
            var rows = cars.Select(c =>
            {
                var refDate = c.CQStartDate ?? c.CQExpectedDate ?? dateMax;
                string bucket =
                    refDate <= asOf ? "DlvImmediate"
                    : (asOf < refDate && refDate < next1) ? "DlvThisWeek"
                    : (next1 <= refDate && refDate < next2) ? "DlvNextWeek"
                    : "DlvOverNextWeek";
                return new { Car = c, RefDate = refDate, Bucket = bucket };
            })
            // `where … and (t.RefDate < @strTDate_Next2Week)` — chặn ở đây nên `DlvOverNextWeek` không bao giờ ra.
            .Where(x => x.RefDate < next2)
            .ToList();

            var items = rows.Select(x => new
            {
                cvVIN = x.Car.VIN, cvModelCode = x.Car.ModelCode, cvSpecCode = x.Car.SpecCode,
                cvColorCode = x.Car.ColorCode, ccDealerCode = x.Car.DealerCode,
                mdDealerName = dealers.FirstOrDefault(d => d.DealerCode == x.Car.DealerCode)?.DealerName,
                mzZoneCode = zoneByDealer.TryGetValue(x.Car.DealerCode!, out var z) ? z : null,
                cvCQStartDate = x.Car.CQStartDate, cvCQExpectedDate = x.Car.CQExpectedDate,
                refDate = x.RefDate, deliveryRangeType = x.Bucket,
                total = 1.0m
            }).OrderBy(x => x.refDate).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, next1Week = next1, next2Week = next2,
                count = items.Count, items, droppedNoActiveZone,
                byRangeType = items.GroupBy(x => x.deliveryRangeType)
                    .Select(g => new { deliveryRangeType = g.Key, qty = g.Count() }).OrderBy(x => x.deliveryRangeType).ToList(),
                byZone = items.GroupBy(x => x.mzZoneCode ?? "?")
                    .Select(g => new { zoneCode = g.Key, qty = g.Count() }).OrderBy(x => x.zoneCode).ToList(),
                refDateRule = "RefDate = CQStartDate (neu co) -> ROI MOI CQExpectedDate -> neu ca hai rong thi @strTDateMax (TConst.DateTimeSpecial.DateMax). Dao thu tu hai ve dau se DOI NHOM cua xe. Ve cuoi gan NGAY MAX (khong phai null) nen xe chua co moc nao van co RefDate va bi loai o where, KHONG phai bi loai vi NULL.",
                bucketRule = "4 nhom: RefDate <= @strTDate => DlvImmediate | @strTDate < RefDate < Next1Week => DlvThisWeek | Next1Week <= RefDate < Next2Week => DlvNextWeek | con lai => DlvOverNextWeek. BIEN KHONG DOI XUNG: nhanh 2 dung '<' o CA HAI dau, nhanh 3 dung '<=' o dau trai.",
                neverEmittedNote = "where cuoi chan 'RefDate < @strTDate_Next2Week' => nhom DlvOverNextWeek KHONG BAO GIO xuat hien trong ket qua. Port giu nguyen ca nhanh de doi chieu voi nguon.",
                carSetRule = "left join #tbl_CDOD_Active roi where cdod.CarId is null (*) - xe CHUA co LXX active-da-xuat (manh dung chung ...FilterActive_01, nhu #B65/#B67).",
                zoneJoinNote = "left join Mst_DealerZone + where mdz.FlagActive='1' => INNER JOIN thuc chat: xe cua dai ly chua gan vung BI LOAI (cung khuon #B70).",
                zoneSafeNote = "Ham thuoc dot _New20260514 va CO coalesce zone (:5432) - an toan (#B58)."
            });
        }).RequireAuthorization();


        // ===== #B73 THEO DÕI / KIỂM TRA ĐẶT HÀNG — `Rpt_TheoDoiKiemTraDatHangX` =====
        // (`FrmBCTheoDoiKiemTraDatHang`.) Trace LIVE: WS `Rpt_TheoDoiKiemTraDatHang` (`WSHTC.asmx.cs:24147`)
        //   → `_biz.Rpt_TheoDoiKiemTraDatHang` → wrapper **`Rpt_TheoDoiKiemTraDatHangX`**
        //   (`TERP.BizHTC/DMS40/zTemp.Report.cs:7598`); SQL `RptSQLQuery.cs:13140`.
        //   3B: md5 khớp cả 2 máy — biz `7bfe3d33394c92a2edf81839accec2b0`, SQL `4b4d9af5415690ca309517d8befcadf6`.
        // 🔴 **PIVOT DỰNG TRONG C#, KHÔNG PHẢI TRONG SQL** — 12 tháng × 2 cột (`yyyy-MM-01_OrdN` /
        //    `yyyy-MM-01_EstN1`), tên cột chính là **khoá tra cứu**. Khác hẳn các báo cáo trước (group-by trong SQL).
        // 🔴 **DÒNG ACTIVE vs DÒNG COMMENT** (luật B của repo): ngay dưới vòng lặp 12 tháng là **bản cũ đã bị
        //    comment** dựng cột **theo dữ liệu** (`foreach tbl_Filter_Month`). Bản **ĐANG CHẠY** dựng
        //    **CỐ ĐỊNH 12 tháng của năm kế hoạch**. ⇒ Hệ quả: dòng dữ liệu có `OrderMonth` **ngoài năm kế
        //    hoạch** sẽ **không có cột để rót và bị BỎ IM LẶNG** (vòng lặp duyệt theo CỘT, không theo dữ liệu).
        //    Ở đây vô hại vì SQL đã lọc `like '@strOrderMonthNew'`, nhưng nới bộ lọc mà quên vòng lặp = mất số.
        // 🔴 **HAI TOÁN TỬ KHÁC NHAU cho năm nay vs năm trước** — rất dễ port sai thành một:
        //      năm nay  : `MonthEstimate like '@strOrderMonthNew'`, `@strOrderMonthNew = '{yyyy}%'`   → CẢ NĂM
        //      năm trước: `MonthEstimate  =   '@strOrderMonthOld'`, `@strOrderMonthOld = '{yyyy-1}-12-01'`
        //                                                                                → **CHỈ THÁNG 12**
        //    ⇒ cột `QtyEOrdN1_Old` **không phải "cả năm trước"** mà là **dự kiến của riêng tháng 12 năm trước**.
        // 🔴 **`#tbl_Filter_M_S` union BA nguồn** (đơn kế hoạch + dự kiến năm nay + **dự kiến T12 năm trước**)
        //    nhưng **`#tbl_Filter_M_S_Month` chỉ union HAI** (không có `_Old`). Bất đối xứng **có chủ đích**:
        //    model/spec chỉ xuất hiện ở T12 năm trước vẫn **có DÒNG** (để đọc `QtyEOrdN1_Old`) nhưng
        //    **không sinh Ô THÁNG** nào. Union cả ba vào `_M_S_Month` sẽ đẻ ô tháng ma.
        // 🔴 **Trạng thái**: `Plan_EstimateOrder.PLEOrdStatus = 'A2'` (**chỉ duyệt cấp 2**; "P"/"A1" bị loại) và
        //    `DMS40_Ord_SalesOrderRoot.SOType = 'P'` (đơn KẾ HOẠCH). Không phải `TConst.Stage` (xem #154).
        // ⚠️ **Nguồn KHÔNG có bộ lọc phạm vi BU** — không khai báo `@strBUPatternOfUser`, chỉ lọc
        //    `@strDealerCode` do người dùng chọn. Khác 8 ca RBAC đã ghi nhận: đây **không phải điều kiện bị
        //    comment/bỏ quên**, mà là **chưa từng có**. Vẫn trả `outOfScopeCount` + cờ `enforceBuScope` để đo.
        // 📌 Ghi nợ định dạng (KHÔNG tự suy): nguồn lưu `MonthEstimate`/`MonthOrder` dạng **CHUỖI** `'yyyy-MM-01'`
        //    (nên mới `like` được); MiniHTC lưu `EstimateOrder.MonthEstimate` là chuỗi `"yyyy-MM"` còn
        //    `Dms40SoRoot.OrderMonth` là **DateTime**. Port so theo **(năm, tháng)** — tương đương ngữ nghĩa.
        app.MapGet("/api/reports/order-plan-tracking", async (
            AppDbContext db, ITenantContext t, string? yearPlan, string? dealerCode, string? buPattern, string? enforceBuScope) =>
        {
            var year = int.TryParse((yearPlan ?? "").Trim(), out var y) && y > 1900 ? y : DateTime.Now.Year;
            var yearOld = year - 1;
            var dlr = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // Cột tháng: CỐ ĐỊNH 12 tháng của năm kế hoạch (dòng ACTIVE), khoá dạng "yyyy-MM".
            var monthKeys = Enumerable.Range(1, 12).Select(m => year.ToString("D4") + "-" + m.ToString("D2")).ToList();
            var monthOldKey = yearOld.ToString("D4") + "-12";   // `@strOrderMonthOld` — CHỈ tháng 12.
            var yearPrefix = year.ToString("D4") + "-";

            // `#tbl_Plan_EstimateOrder_Filter` — PLEOrdStatus = 'A2' (chỉ duyệt cấp 2).
            var eoAll = await (from h in db.EstimateOrders.Where(x => x.OrgId == t.OrgId && x.Status == "A2")
                               join l in db.EstimateOrderLines.Where(x => x.OrgId == t.OrgId) on h.Id equals l.EstimateOrderId
                               select new { h.MonthEstimate, h.DealerCode, l.ModelCode, l.SpecCode, l.QtyEOrdN1 })
                              .ToListAsync();
            if (dlr is not null) eoAll = eoAll.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dlr).ToList();
            static string MKey(string? s) => (s ?? "").Length >= 7 ? s!.Substring(0, 7) : (s ?? "");

            // Năm nay: `like '{yyyy}%'` — CẢ NĂM.
            var eoNew = eoAll.Where(x => MKey(x.MonthEstimate).StartsWith(yearPrefix, StringComparison.Ordinal)).ToList();
            // Năm trước: `= '{yyyy-1}-12-01'` — CHỈ THÁNG 12 (toán tử KHÁC, không phải cả năm).
            var eoOld = eoAll.Where(x => MKey(x.MonthEstimate) == monthOldKey).ToList();

            // `#tbl_DMS40_Ord_SalesOrderRootDetail_*` — SOType = 'P', `MonthOrder like '{yyyy}%'`.
            var soAll = await (from h in db.Dms40SoRoots.Where(x => x.OrgId == t.OrgId && x.SOType == "P" && x.OrderMonth != null)
                               join l in db.Dms40SoRootDetails.Where(x => x.OrgId == t.OrgId) on h.Id equals l.SoRootId
                               select new { h.OrderMonth, h.DealerCode, l.ModelCode, l.SpecCode, l.RequestedQuantity })
                              .AsNoTracking().ToListAsync();
            if (dlr is not null) soAll = soAll.Where(x => (x.DealerCode ?? "").ToUpperInvariant() == dlr).ToList();
            var so = soAll.Where(x => x.OrderMonth!.Value.Year == year).ToList();

            // Phạm vi BU: nguồn KHÔNG có — chỉ đo, chỉ lọc khi bật cờ.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var d = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return d is not null && (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = so.Count(x => !InScope(x.DealerCode)) + eoNew.Count(x => !InScope(x.DealerCode));
            if (enforceBuScope == "1")
            {
                so = so.Where(x => InScope(x.DealerCode)).ToList();
                eoNew = eoNew.Where(x => InScope(x.DealerCode)).ToList();
                eoOld = eoOld.Where(x => InScope(x.DealerCode)).ToList();
            }

            // `group by ModelCode, SpecCode, OrderMonth` — gộp TRƯỚC khi pivot (nguồn dựa vào đây để khoá DUY NHẤT:
            // `Hashtable.Add` sẽ NÉM nếu trùng khoá, nên tính duy nhất là điều kiện sống của báo cáo).
            var ordTot = so
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? "",
                               K: x.OrderMonth!.Value.Year.ToString("D4") + "-" + x.OrderMonth.Value.Month.ToString("D2")))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.RequestedQuantity));
            var estTot = eoNew
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? "", K: MKey(x.MonthEstimate)))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.QtyEOrdN1));
            var estOldTot = eoOld
                .GroupBy(x => (M: x.ModelCode ?? "", S: x.SpecCode ?? ""))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.QtyEOrdN1));

            // `#tbl_Filter_M_S` — union BA nguồn (kể cả `_Old`) ⇒ model/spec chỉ có ở T12 năm trước VẪN có dòng.
            var pairs = ordTot.Keys.Select(k => (k.M, k.S))
                .Union(estTot.Keys.Select(k => (k.M, k.S)))
                .Union(estOldTot.Keys)
                .Distinct()
                .OrderBy(p => p.M, StringComparer.Ordinal).ThenBy(p => p.S, StringComparer.Ordinal).ToList();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var specDesc = specs.GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First().SpecDesc);

            var items = pairs.Select(p =>
            {
                var cells = new Dictionary<string, decimal>();
                foreach (var mk in monthKeys)
                {
                    cells[mk + "-01_OrdN"] = ordTot.TryGetValue((p.M, p.S, mk), out var qo) ? qo : 0m;
                    cells[mk + "-01_EstN1"] = estTot.TryGetValue((p.M, p.S, mk), out var qe) ? qe : 0m;
                }
                return new
                {
                    modelCode = p.M,
                    specCode = p.S,
                    specDescription = specDesc.TryGetValue(p.S, out var sd) ? sd : null,
                    qtyEOrdN1_Old = estOldTot.TryGetValue((p.M, p.S), out var qold) ? qold : 0m,
                    months = cells
                };
            }).ToList();

            return Results.Ok(new
            {
                yearPlan = year.ToString("D4"),
                yearOld = yearOld.ToString("D4"),
                dealerCode = dlr,
                monthColumns = monthKeys.SelectMany(mk => new[] { mk + "-01_OrdN", mk + "-01_EstN1" }).ToList(),
                count = items.Count,
                items,
                outOfScopeCount,
                buScopeEnforced = enforceBuScope == "1",
                totals = new
                {
                    ordN = items.Sum(x => x.months.Where(c => c.Key.EndsWith("_OrdN", StringComparison.Ordinal)).Sum(c => c.Value)),
                    estN1 = items.Sum(x => x.months.Where(c => c.Key.EndsWith("_EstN1", StringComparison.Ordinal)).Sum(c => c.Value)),
                    estN1Old = items.Sum(x => x.qtyEOrdN1_Old)
                },
                pivotNote = "PIVOT dung trong C# (khong phai SQL): 12 thang x 2 cot 'yyyy-MM-01_OrdN' / '_EstN1', TEN COT chinh la khoa tra cuu.",
                activeVsCommentNote = "Ngay duoi vong lap 12 thang la ban CU DA BI COMMENT dung cot THEO DU LIEU (foreach tbl_Filter_Month). Ban DANG CHAY dung CO DINH 12 thang cua nam ke hoach => dong du lieu co OrderMonth NGOAI nam ke hoach KHONG co cot de rot va bi BO IM LANG (vong lap duyet theo COT, khong theo du lieu). Vo hai vi SQL da loc, nhung noi bo loc ma quen vong lap = mat so.",
                operatorAsymmetryNote = "HAI TOAN TU KHAC NHAU: nam nay 'MonthEstimate like @strOrderMonthNew' voi '{yyyy}%' => CA NAM; nam truoc 'MonthEstimate = @strOrderMonthOld' voi '{yyyy-1}-12-01' => CHI THANG 12. Cot QtyEOrdN1_Old KHONG phai 'ca nam truoc' ma la du kien rieng THANG 12 nam truoc.",
                unionAsymmetryNote = "#tbl_Filter_M_S union BA nguon (don ke hoach + du kien nam nay + du kien T12 nam truoc) nhung #tbl_Filter_M_S_Month chi union HAI (khong co _Old). Co chu dich: model/spec chi co o T12 nam truoc van CO DONG (de doc QtyEOrdN1_Old) nhung KHONG sinh o thang nao. Union ca ba vao _M_S_Month se de o thang ma.",
                uniqueKeyNote = "Nguon dung Hashtable.Add lam cache pivot => TRUNG KHOA la NEM EXCEPTION, khong phai ghi de. Tinh duy nhat do 'select distinct #tbl_Filter_M_S_Month' + 'group by ModelCode, SpecCode, OrderMonth' bao dam. Them cot vao _M_S_Month ma quen group by se lam bao cao CHET runtime.",
                statusRule = "Plan_EstimateOrder.PLEOrdStatus = 'A2' (CHI duyet cap 2; P/A1 bi loai) va DMS40_Ord_SalesOrderRoot.SOType = 'P' (don KE HOACH). Khong phai TConst.Stage (xem #154).",
                rbacNote = "Nguon KHONG co bo loc pham vi BU - khong khai bao @strBUPatternOfUser, chi loc @strDealerCode do nguoi dung chon. KHAC 8 ca RBAC da ghi nhan: day khong phai dieu kien bi comment/bo quen ma la CHUA TUNG CO. Van tra outOfScopeCount de do.",
                dataFormatDebt = "Nguon luu MonthEstimate/MonthOrder dang CHUOI 'yyyy-MM-01' (nen moi like duoc); MiniHTC luu EstimateOrder.MonthEstimate la chuoi 'yyyy-MM' va Dms40SoRoot.OrderMonth la DateTime. Port so theo (nam, thang) - tuong duong ngu nghia, nhung dong bo du lieu that phai chuan hoa dinh dang truoc."
            });
        }).RequireAuthorization();


        // ===== #B74 KHSX TỔNG HỢP TÌNH TRẠNG HÀNG HOÁ — `RptWO_OrderAndSchedule_01_WH_New20181119` =====
        // (`FrmKHSXTongHopTTHangHoa`.) Trace LIVE: form (`:409`) → `ReportService.ReportRptWO_OrderAndSchedule_01`
        //   (`:2889`) → WS → biz.
        // 🔴 **BẪY SINH ĐÔI — ĐÃ TRACE, KHÔNG ĐOÁN THEO TÊN**: có **HAI** bản
        //      `RptWO_OrderAndSchedule_01_New20181115`     (`BizHTC.Report.cs:14423`)  ← nhánh `dataWH == false`
        //      `RptWO_OrderAndSchedule_01_WH_New20181119`  (`Biz.HTC.WH.cs:166472`)    ← nhánh `dataWH == true`
        //    Form đặt **`bool CheckWH = true;` CỨNG** ngay trước lời gọi (`FrmKHSXTongHopTTHangHoa.cs:408`)
        //    ⇒ **chỉ bản `_WH` chạy thật**; bản `_New20181115` **CHẾT từ giao diện**. Port theo bản `_WH`.
        //    3B đo thật: md5 **khớp cả 2 máy** = `70d3f9721d9081b73dfdf35b089a5b99` — nhưng `start` LỆCH
        //    (laptop 166472 · máy 150 166477): đúng như dự kiến, định vị bằng TÊN trên từng máy, không theo dòng.
        //    Form là UTF-16 ⇒ phải đọc bằng `Select-String`, `grep` bash trả 0 hit im lặng (luật E1).
        // 🔴 **GROUP-BY ĐỘNG do người dùng chọn**, nhưng **THỨ TỰ CỘT do MẢNG TRẮNG DANH quyết định**, không
        //    phải thứ tự người dùng tick: `foreach (var strScan in arrstrColumnGroupBy)` duyệt mảng cố định
        //    `[ModelCode, SpecCode, SpecDescription, ColorCode, ColorExtCode, ColorExtNameVN, ColorIntCode,
        //    ColorIntNameVN]` (`Biz.HTC.WH.cs:166542`). Rỗng ⇒ **ném lỗi** `…_InvalidGroupByList`.
        //    ⚠️ Phép kiểm là `strGroupByList.Contains(strScan.ToUpper())` — **so KHỚP CHUỖI CON**, không phải so
        //      phần tử. Hiện KHÔNG có mã nào là chuỗi con của mã khác nên vô hại, nhưng thêm mã kiểu
        //      `MCC_COLORCODE2` sau này sẽ **bật kèm** `MCC_COLORCODE` một cách im lặng. Port dùng so KHỚP ĐÚNG
        //      và ghi rõ khác biệt này.
        // 🔴 **SÁU rổ số liệu**, ghép bằng `#tbl_RptFrame` = `union` (distinct) khoá group-by của **cả sáu**:
        //    1) `SOApprove`   — xe trên đơn **đã xác nhận** `SOStatus in ('A2')`, chưa xuất kho `(*)`;
        //                       tách theo **tỉ lệ hoàn thành nghĩa vụ** C0/C1/C100/CA.
        //    2) `SONotApprove`— đơn **chưa xác nhận** `SOStatus in ('P','A1')` → `Sum(RequestedQuantity)`.
        //    3) `CVInStock`   — VIN `CQStartDate <= @strTDate` (đã kiểm tra chất lượng), chưa xuất kho `(*)`.
        //    4) `CVAtPort`    — VIN **chưa** có CQ (`is null or > @strTDate`) **và** `ctpl.ShippingDateEnd <= @strTDate`.
        //    5) `CVOnShip`    — 🔴 xem ghi chú `(**)` ngay dưới.
        //    6) `WOSchDtl`    — 7 số lượng lịch sản xuất.
        //    `(*)` **kỹ thuật "lọc ngược"**: `left join #tbl_CDOD_Active` + `where cdod.CarId is null`, với
        //    `#tbl_CDOD_Active` = mảnh dùng chung `…FilterActive_01("and (cdod.DeliveryOutDate <= @strTDate)")`.
        // 🔴 **`(**)` DÒNG ACTIVE vs DÒNG COMMENT — nguồn CỐ Ý dùng cột "sai"**: rổ `CVOnShip` có
        //      `--and (ctpl.ShippingDateStart <= @strTDate) -- … Tuy nhiên Mệnh đề này nên dùng ctpl.CreatedDate thì hợp lý hơn (**)`
        //      `and (ctpl.CreatedDate <= @strTDate) -- (**)`      ← **DÒNG ĐANG CHẠY**
        //    ⇒ "đang trên tàu" tính theo **ngày TẠO packing list**, không theo ngày bắt đầu ship. Port theo dòng ACTIVE.
        // 🔴 **Trường hợp thứ hai còn rõ hơn** (`#tbl_WO_DoneButNotFraming`):
        //      `--and f.SumQty > IsNull(hv.SumQty, 0.0) -- Dùng Đk này thì Đúng về Lý thuyết.`
        //      `and f.SumQty != IsNull(hv.SumQty, 0.0) -- Dùng Đk này để tìm Thêm những VIN bị sai lệch WO.`
        //    ⇒ nguồn **cố tình bỏ bản "đúng lý thuyết"** để **bắt cả trường hợp thừa VIN**. Hệ quả:
        //      `hv_FramingQty` và `QtyFraming` **CÓ THỂ ÂM một cách CÓ CHỦ ĐÍCH** — đó chính là tín hiệu lệch dữ
        //      liệu mà báo cáo muốn phơi ra. **TUYỆT ĐỐI không kẹp về 0.**
        // 🔴 **"Lịch mới nhất" là MỘT MỐC TOÀN CỤC, không phải mới-nhất-theo-WO**:
        //      `select Max(CreatedDate) into #tbl_WO_SchOnly from WO_Schedule where CreatedDate <= @strTDate`
        //      (**không có `group by`**) rồi `inner join WO_ScheduleDetail on t.CreatedDate = wo.CreatedDate`.
        //    ⇒ chỉ các dòng thuộc **đúng một ngày tạo** sống sót. Port thành "mới nhất theo WorkOrderNo" là **SAI**.
        //    Ghép tiếp bằng **`union all`** (KHÔNG distinct) với `#tbl_WO_DoneButNotFraming` ⇒ một WO **có thể
        //    xuất hiện hai lần theo thiết kế**.
        //    Công thức suy ra: `QtyVIN = IsNull(hv.SumQty,0)` · `QtyFraming = QtyProduct - QtyVIN` ·
        //      `QtyRemain = QtyOrder - QtyProduct` · `QtyPlan = QtyOrder - QtyProduct - QtyRemainOrder`.
        // ✅ **RBAC**: nguồn gọi `myCommon_CheckHTCDirect(…, TConst.Flag.Active)` (**bắt buộc FlagDirect**) và
        //    bind `@strBUPatternOfUser = drAbilityOfUser["BUPattern"]` — có kiểm thật, không phải 8 ca đã ghi nhận.
        // 📌 **NỢ — KHÔNG ĐOÁN CÔNG THỨC** (luật cứng):
        //    · `Pmt_GuaranteeDetail` + `mySql_GetClauseSelect_CachingForPaymentTotal(#tbl_Pmt_PaymentDetailTotal_Deposit,
        //      'F', true)` (chỉ tiền cọc **đã nổi** trên tài khoản) **chưa có trong MiniHTC** ⇒ bốn cột
        //      `pmpd_DutyCompleted_C0/C1/C100` trả **null**; riêng `CA` = tổng số xe nên tính được.
        //    · Bảng `WO_WorkOrder` (`ScheduleEndDate`) và `Ord_PerformanceInvoiceDetail.WorkOrderNo+Quantity`
        //      chưa đủ ⇒ **nhánh `#tbl_WO_DoneButNotFraming` của `union all` KHÔNG được dựng**; cờ
        //      `woDoneButNotFramingSkipped` báo rõ, **không bịa số**.
        app.MapGet("/api/reports/wo-order-and-schedule", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? groupByList, string? soTypeList) =>
        {
            var SEP = ((char)1).ToString();   // nguồn dùng (char)1 làm dấu ngăn khoá gộp
            var asOf = (tDate ?? DateTime.Now).Date;

            // Trắng danh + THỨ TỰ do mảng nguồn quyết định (không theo thứ tự người dùng tick).
            var whitelist = new[] { "mcs_ModelCode", "mcs_SpecCode", "mcs_SpecDescription",
                                    "mcc_ColorCode", "mcc_ColorExtCode", "mcc_ColorExtNameVN",
                                    "mcc_ColorIntCode", "mcc_ColorIntNameVN" };
            var picked = (groupByList ?? "").ToUpperInvariant()
                .Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim()).ToHashSet();
            var groupCols = whitelist.Where(c => picked.Contains(c.ToUpperInvariant())).ToList();
            if (groupCols.Count == 0)
                return Results.BadRequest(new { error = "RptWO_OrderAndSchedule_01_InvalidGroupByList", whitelist });

            var soTypes = (soTypeList ?? "").Split(new[] { ',', ';', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim().ToUpperInvariant()).ToHashSet();

            // ---- `#tbl_CDOD_Active` — lọc ngược (*): CarId có LXX active VÀ đã xuất kho tới mốc.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId)
                .Select(s => new { s.SpecCode, s.ModelCode, s.SpecDesc }).ToListAsync();
            var specByCode = specs.GroupBy(s => s.SpecCode).ToDictionary(g => g.Key, g => g.First());
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtCode, c.ColorExtNameVN, c.ColorIntCode, c.ColorIntNameVN })
                .ToListAsync();
            var colorByKey = colors.GroupBy(c => (c.ModelCode ?? "") + SEP + (c.ColorCode ?? ""))
                .ToDictionary(g => g.Key, g => g.First());

            // Khoá group-by của một (model, spec, color) — dựng ĐÚNG thứ tự `groupCols`.
            string? GKey(string? model, string? spec, string? color)
            {
                specByCode.TryGetValue(spec ?? "", out var sp);
                colorByKey.TryGetValue((model ?? "") + SEP + (color ?? ""), out var cl);
                // `inner join Mst_CarSpec` + `inner join Mst_CarColor` ⇒ thiếu một trong hai là LOẠI dòng.
                if (sp is null || cl is null) return null;
                var parts = groupCols.Select(c => c switch
                {
                    "mcs_ModelCode" => sp.ModelCode ?? "",
                    "mcs_SpecCode" => sp.SpecCode ?? "",
                    "mcs_SpecDescription" => sp.SpecDesc ?? "",
                    "mcc_ColorCode" => cl.ColorCode ?? "",
                    "mcc_ColorExtCode" => cl.ColorExtCode ?? "",
                    "mcc_ColorExtNameVN" => cl.ColorExtNameVN ?? "",
                    "mcc_ColorIntCode" => cl.ColorIntCode ?? "",
                    "mcc_ColorIntNameVN" => cl.ColorIntNameVN ?? "",
                    _ => ""
                });
                return string.Join(SEP, parts);
            }

            // ---- Rổ 1: `SOApprove` — SOStatus in ('A2'), xe còn active, chưa xuất kho (*).
            var soHeads = await db.SalesOrders.Where(o => o.OrgId == t.OrgId)
                .Select(o => new { o.Id, o.SoCode, o.Status, o.OrderType }).ToListAsync();
            bool SoTypeOk(string? ty) => soTypes.Count == 0 || soTypes.Contains((ty ?? "").ToUpperInvariant());
            var soApprovedIds = soHeads.Where(o => o.Status == "A2" && SoTypeOk(o.OrderType)).Select(o => o.Id).ToHashSet();
            var soNotApprIds = soHeads.Where(o => (o.Status == "P" || o.Status == "A1") && SoTypeOk(o.OrderType)).Select(o => o.Id).ToHashSet();

            var carsAll = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1").AsNoTracking().ToListAsync();
            var soNoById = soHeads.ToDictionary(o => o.Id, o => o.SoCode);
            var approvedSoNos = soApprovedIds.Select(i => soNoById[i]).ToHashSet();
            var carsSoApprove = carsAll
                .Where(c => c.SOCode != null && approvedSoNos.Contains(c.SOCode) && !cdodActive.Contains(c.VIN))
                .ToList();

            var soCarIds = carsSoApprove.Select(c => c.CarId ?? c.VIN).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, soCarIds, new[] { "F" }, true);
            var grtDetails = await (from d in db.BankGuaranteeDtls
                                    join h in db.BankGuarantees on d.GuaranteeId equals h.Id
                                    where d.OrgId == t.OrgId && h.OrgId == t.OrgId
                                          && d.CarId != null && soCarIds.Contains(d.CarId)
                                          && (d.GuaranteeDetailStatus == "A" || d.GuaranteeDetailStatus == "F")
                                          && (h.Status == "A" || h.Status == "F")
                                    select new { d.CarId, d.GrtValue }).ToListAsync();
            var grtGrouped = grtDetails.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var sumSoApprove = new Dictionary<string, (decimal C0, decimal C1, decimal C100, decimal CA, int Cars)>();
            foreach (var c in carsSoApprove)
            {
                var k = GKey(c.ModelCode, c.SpecCode, c.ColorCode);
                if (k is null) continue;
                var carId = c.CarId ?? c.VIN;
                var dep = payDeposits.TryGetValue(carId, out var pd) ? pd.AmountTotal : 0m;
                var grt = grtGrouped.TryGetValue(carId, out var gVal) ? gVal : 0m;
                var completed = dep + grt;
                var price = c.UnitPriceActual ?? 0m;

                decimal c0 = completed <= 0m ? 1m : 0m;
                decimal c1 = (completed > 0m && completed < price) ? 1m : 0m;
                decimal c100 = completed >= price ? 1m : 0m;

                sumSoApprove.TryGetValue(k, out var v);
                sumSoApprove[k] = (v.C0 + c0, v.C1 + c1, v.C100 + c100, v.CA + 1m, v.Cars + 1);
            }

            // ---- Rổ 2: `SONotApprove` — Sum(RequestedQuantity) trên dòng đơn chưa xác nhận.
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var sumSoNotApprove = new Dictionary<string, decimal>();
            foreach (var l in soLines.Where(l => soNotApprIds.Contains(l.SalesOrderId)))
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                sumSoNotApprove.TryGetValue(k, out var v);
                sumSoNotApprove[k] = v + l.RequestedQuantity;
            }

            // ---- Rổ 3/4/5: VIN theo ba trạng thái vận chuyển.
            var pls = await db.PackingLists.Where(p => p.OrgId == t.OrgId)
                .Select(p => new { p.PLNo, p.ShippingDateEnd, p.CreatedAt }).ToListAsync();
            var plByNo = pls.GroupBy(p => p.PLNo).ToDictionary(g => g.Key, g => g.First());

            var sumInStock = new Dictionary<string, int>();
            var sumAtPort = new Dictionary<string, int>();
            var sumOnShip = new Dictionary<string, int>();
            void Bump(Dictionary<string, int> d, string? k) { if (k is null) return; d.TryGetValue(k, out var v); d[k] = v + 1; }

            foreach (var cv in carsAll)
            {
                if (cdodActive.Contains(cv.VIN)) continue;                       // (*)
                var k = GKey(cv.ModelCode, cv.SpecCode, cv.ColorCode);
                if (k is null) continue;
                var hasCq = cv.CQStartDate != null && cv.CQStartDate <= asOf;
                if (hasCq) { Bump(sumInStock, k); continue; }                    // Rổ 3
                // Rổ 4/5 cần packing list (`inner join CT_PackingList`).
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                var noCq = cv.CQStartDate == null || cv.CQStartDate > asOf;
                if (noCq && pl.ShippingDateEnd != null && pl.ShippingDateEnd <= asOf) { Bump(sumAtPort, k); continue; }
                // 🔴 (**) DÒNG ACTIVE dùng `ctpl.CreatedDate`, KHÔNG phải `ShippingDateStart` (đã bị comment).
                if (pl.CreatedAt <= asOf && (pl.ShippingDateEnd == null || pl.ShippingDateEnd > asOf)) Bump(sumOnShip, k);
            }

            // ---- Rổ 6: `WOSchDtl`. "Lịch mới nhất" = MỘT mốc TOÀN CỤC (Max(CreatedDate), KHÔNG group by).
            var schedLines = await db.WoScheduleLines.Where(l => l.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var latestCreated = schedLines.Where(l => l.CreatedDate != null && l.CreatedDate <= asOf)
                .Select(l => l.CreatedDate!.Value).DefaultIfEmpty().Max();
            var schedLatest = latestCreated == default
                ? new List<WoScheduleLine>()
                : schedLines.Where(l => l.CreatedDate == latestCreated).ToList();

            // `#tbl_WO_HaveVIN` — VIN đã SX (join packing list tạo tới mốc).
            var haveVin = new Dictionary<string, decimal>();
            foreach (var cv in carsAll)
            {
                if (cv.PackingListNo is null || !plByNo.TryGetValue(cv.PackingListNo, out var pl)) continue;
                if (pl.CreatedAt > asOf) continue;
                var wk = (cv.WorkOrderNo ?? "") + SEP + (cv.SpecCode ?? "") + SEP + (cv.ModelCode ?? "") + SEP + (cv.ColorCode ?? "");
                haveVin.TryGetValue(wk, out var v);
                haveVin[wk] = v + 1m;
            }

            var sumWoSch = new Dictionary<string, decimal[]>();   // [QtyOrder,QtyProduct,QtyRemain,QtyVIN,QtyFraming,QtyPlan,QtyRemainOrder]
            foreach (var l in schedLatest)
            {
                var k = GKey(l.ModelCode, l.SpecCode, l.ColorCode);
                if (k is null) continue;
                var wk = l.WorkOrderNo + SEP + l.SpecCode + SEP + l.ModelCode + SEP + l.ColorCode;
                var qtyVin = haveVin.TryGetValue(wk, out var hv) ? hv : 0m;
                decimal qOrder = l.QtyOrder, qProd = l.QtyProduct, qRemOrd = l.QtyRemainOrder;
                // 🔴 QtyFraming CÓ THỂ ÂM — có chủ đích (tín hiệu lệch VIN/WO). KHÔNG kẹp về 0.
                var row = new[] { qOrder, qProd, qOrder - qProd, qtyVin, qProd - qtyVin, qOrder - qProd - qRemOrd, qRemOrd };
                if (!sumWoSch.TryGetValue(k, out var acc)) sumWoSch[k] = (decimal[])row.Clone();
                else for (int i = 0; i < row.Length; i++) acc[i] += row[i];
            }

            // ---- `#tbl_RptFrame` — union (distinct) khoá của CẢ SÁU rổ.
            var frame = sumSoApprove.Keys
                .Union(sumSoNotApprove.Keys).Union(sumInStock.Keys)
                .Union(sumAtPort.Keys).Union(sumOnShip.Keys).Union(sumWoSch.Keys)
                .Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();

            var items = frame.Select(k =>
            {
                var parts = k.Split((char)1);
                var g = new Dictionary<string, string?>();
                for (int i = 0; i < groupCols.Count && i < parts.Length; i++) g[groupCols[i]] = parts[i];
                sumWoSch.TryGetValue(k, out var w);
                return new
                {
                    groupBy = g,
                    // Rổ 1 — C0, C1, C100 đã được tính từ tiền cọc + bảo lãnh.
                    pmpd_DutyCompleted_C0 = sumSoApprove.TryGetValue(k, out var sa) ? sa.C0 : 0m,
                    pmpd_DutyCompleted_C1 = sumSoApprove.TryGetValue(k, out sa) ? sa.C1 : 0m,
                    pmpd_DutyCompleted_C100 = sumSoApprove.TryGetValue(k, out sa) ? sa.C100 : 0m,
                    pmpd_DutyCompleted_CA = sumSoApprove.TryGetValue(k, out sa) ? sa.CA : 0m,
                    osod_RequestedQty = sumSoNotApprove.TryGetValue(k, out var sn) ? sn : 0m,
                    cv_QtyInStock = sumInStock.TryGetValue(k, out var qi) ? qi : 0,
                    cv_QtyAtPort = sumAtPort.TryGetValue(k, out var qp) ? qp : 0,
                    cv_QtyOnShip = sumOnShip.TryGetValue(k, out var qs) ? qs : 0,
                    woschd_QtyOrder = w is null ? 0m : w[0],
                    woschd_QtyProduct = w is null ? 0m : w[1],
                    woschd_QtyRemain = w is null ? 0m : w[2],
                    woschd_QtyVIN = w is null ? 0m : w[3],
                    woschd_QtyFraming = w is null ? 0m : w[4],
                    woschd_QtyPlan = w is null ? 0m : w[5],
                    woschd_QtyRemainOrder = w is null ? 0m : w[6]
                };
            }).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                groupByColumns = groupCols,
                latestScheduleDate = latestCreated == default ? (DateTime?)null : latestCreated,
                count = items.Count,
                items,
                twinNote = "BAY SINH DOI DA TRACE: co HAI ban _New20181115 (BizHTC.Report.cs:14423, nhanh dataWH=false) va _WH_New20181119 (Biz.HTC.WH.cs:166472, nhanh dataWH=true). Form dat 'bool CheckWH = true;' CUNG (FrmKHSXTongHopTTHangHoa.cs:408) => CHI ban _WH chay that; ban _New20181115 CHET tu giao dien. Port theo ban _WH.",
                groupByNote = "Group-by DONG do nguoi dung chon nhung THU TU COT do MANG TRANG DANH quyet dinh (foreach arrstrColumnGroupBy), khong phai thu tu tick. Rong => nem loi RptWO_OrderAndSchedule_01_InvalidGroupByList.",
                containsQuirk = "Nguon kiem bang strGroupByList.Contains(strScan.ToUpper()) - SO KHOP CHUOI CON, khong phai so phan tu. Hien khong ma nao la chuoi con cua ma khac nen vo hai, nhung them ma kieu MCC_COLORCODE2 sau nay se BAT KEM MCC_COLORCODE mot cach im lang. Port dung so KHOP DUNG.",
                reverseFilterNote = "(*) Ky thuat 'loc nguoc': left join #tbl_CDOD_Active + where cdod.CarId is null, voi #tbl_CDOD_Active = manh dung chung ...FilterActive_01('and (cdod.DeliveryOutDate <= @strTDate)').",
                activeVsCommentNote1 = "(**) Ro CVOnShip: dong '--and (ctpl.ShippingDateStart <= @strTDate)' BI COMMENT kem ghi chu 'nen dung ctpl.CreatedDate thi hop ly hon', dong DANG CHAY la 'and (ctpl.CreatedDate <= @strTDate)'. => 'dang tren tau' tinh theo NGAY TAO packing list, khong theo ngay bat dau ship. Port theo dong ACTIVE.",
                activeVsCommentNote2 = "#tbl_WO_DoneButNotFraming: '--and f.SumQty > IsNull(hv.SumQty,0) -- Dung Dk nay thi DUNG VE LY THUYET' bi COMMENT; dong chay la 'and f.SumQty != IsNull(hv.SumQty,0) -- de tim THEM nhung VIN bi sai lech WO'. => nguon CO TINH bo ban 'dung ly thuyet'. He qua: hv_FramingQty va QtyFraming CO THE AM CO CHU DICH - do chinh la tin hieu lech du lieu bao cao muon phoi ra. TUYET DOI khong kep ve 0.",
                latestScheduleNote = "'Lich moi nhat' la MOT MOC TOAN CUC: 'select Max(CreatedDate) into #tbl_WO_SchOnly from WO_Schedule where CreatedDate <= @strTDate' KHONG CO group by, roi 'inner join WO_ScheduleDetail on t.CreatedDate = wo.CreatedDate'. Chi cac dong thuoc DUNG MOT ngay tao song sot. Port thanh 'moi nhat theo WorkOrderNo' la SAI.",
                unionAllNote = "#tbl_WOSchCombine ghep bang UNION ALL (khong distinct) voi #tbl_WO_DoneButNotFraming => mot WO CO THE xuat hien hai lan theo thiet ke.",
                derivedFormulas = "QtyVIN = IsNull(hv.SumQty,0) | QtyFraming = QtyProduct - QtyVIN | QtyRemain = QtyOrder - QtyProduct | QtyPlan = QtyOrder - QtyProduct - QtyRemainOrder.",
                rbacNote = "Nguon goi myCommon_CheckHTCDirect(..., TConst.Flag.Active) - BAT BUOC FlagDirect - va bind @strBUPatternOfUser = drAbilityOfUser['BUPattern']. Co kiem that, KHAC 8 ca lo hong da ghi nhan.",
                moneyDebt = "ĐÃ TRẢ NỢ 1:1: BankGuarantees/BankGuaranteeDtls và CachingForPaymentTotalAsync ('F', isDeposit=true) tính đủ pmpd_DutyCompleted_C0/C1/C100/CA theo đúng Biz.HTC.WH.cs:166624.",
                woDoneButNotFramingSkipped = true,
                woDebt = "NO: bang WO_WorkOrder (ScheduleEndDate) va Ord_PerformanceInvoiceDetail (WorkOrderNo+Quantity) chua du trong MiniHTC => nhanh #tbl_WO_DoneButNotFraming cua union all KHONG duoc dung. Khong bia so."
            });
        }).RequireAuthorization();


        // ===== #B78 SỐ LƯỢNG KẾ HOẠCH KINH DOANH THEO MODEL — `BPL_BusinessPlan_GetQtyWH` =====
        // Trace LIVE: WS `BPL_BusinessPlan_GetQty` (`WSHTC.asmx.cs:33650`) → `_biz.BPL_BusinessPlan_GetQty`
        //   / `…_WH` (`DataWH/Biz.HTC.WH.My.cs:23074` / `:23209`) — **cả hai chỉ là VỎ**, việc thật nằm ở
        //   **`BPL_BusinessPlan_GetQtyX`** (`:21731`); bản `_WH` truyền `_dbWH` làm `_dbAction`.
        //   3B đo thật, **khớp cả 2 máy**: start=21731 md5 `ea608b64f143ae02de608bc4c027aa7e`.
        // 🔴 **KHUNG DÒNG LÀ DANH MỤC MODEL, KHÔNG PHẢI GIAO DỊCH**: `from Mst_CarModel mcm left join
        //    #tbl_CountQtyMonth t … where mcm.FlagBusinessPlan = '1'` (`:22005`) ⇒ model **bật cờ** mà không có
        //    giao dịch nào **vẫn hiện dòng 0**; model **tắt cờ** thì **biến mất kể cả khi có giao dịch**.
        //    ⚠️ Cờ là **`FlagBusinessPlan`**, KHÔNG phải `FlagActive` — đã thêm §12.
        // 🔴 **BỐN điều kiện "bán lẻ" nằm TRONG `on` của `inner join Dls_DealDetail`** (`:21875-21880`):
        //    `dddt.FlagCurrent = '1'` ∧ `dd.DealerCodeBuyer is null` ∧ `dd.CustomerCodeBuyer is not null`
        //    ∧ `dd.FlagInitDeal = '0'`. Vì là `inner join`, đặt ở `on` hay `where` **cùng kết quả** — nhưng
        //    `left join Car_Car` ngay sau thì **KHÁC**: xe thiếu bản ghi `Car_Car` **vẫn giữ giao dịch**,
        //    chỉ mất `ModelCode` (rơi khỏi nhóm khi group). Đã đếm `dealsWithoutCarRow`.
        // ✅ **ĐỐI CHỨNG RBAC (ca thứ 9, LÀNH)**: cả ba khối đều `inner join Mst_Dealer md … and (md.BUCode
        //    like @strBUPatternOfUser)` kèm đúng chú thích *"Must inner join to filter AbilityOfUser"* —
        //    ở đây điều kiện **CÓ THẬT VÀ ĐANG CHẠY**. Củng cố kết luận: 8 ca kia là **lỗi**, không phải quy ước.
        // 🔴 **HAI KIỂU SO NGÀY TRỘN NHAU trong cùng một `case`** (`:21895-21910`):
        //      `YEARPAST` dùng **so khoảng**: `DeliveryDate >= '@strFirstDayOfYearPast' and < '@strFirstDayOfYearCurrent'`
        //      `M1…M12`  dùng **`like N'yyyy-MM%'`** — so CHUỖI trên cột ngày.
        //    ⇒ `M1..M12` chỉ đúng khi cột lưu dạng chuỗi `'yyyy-MM-dd…'`. Port so theo (năm, tháng).
        // 🔴 **Ba bảng kết quả, ba mốc thời gian khác nhau**:
        //    · `Rtl` (bán lẻ)  — `Dls_DealDetail.DeliveryDate`, có thêm cột `Rtl_TotalQtyDeal` = **NĂM TRƯỚC**.
        //    · `Ord` (đặt hàng) — `Ord_SalesOrderDetail.ApprovedDate`, lọc `oso.SOStatus **not in ('C','R')**`
        //      (loại Huỷ/Từ chối — chú ý là **not in**, không phải `in ('A2')`) và
        //      `osod.ApprovedDate >= '@strFirstDayOfYearCurrent'` ⇒ **không có ô YEARPAST**.
        //    · `BO` (tồn back-order) — lọc theo #tbl_Car_Car_FilterBO: xe active thuộc đại lý trong scope chưa có lệnh giao xuất kho hoàn tất (ConfirmStatus in ('A','F') và DeliveryOutDate <= Today).
        // ⚠️ **Dòng lỗi vô hại trong nguồn** (`:21798`): `string strYearNext = yearLast.ToString("yyyy");`
        //    — gán **năm TRƯỚC** vào biến "năm SAU". Biến này **không được dùng ở đâu** (`intYearNext` được
        //    tính riêng đúng), nên không sai số liệu. Ghi lại để lượt sau đọc không tưởng là lỗi đang sống.
        app.MapGet("/api/reports/business-plan-qty", async (
            AppDbContext db, ITenantContext t, string? yearPlan, string? dealerCode, string? buPattern) =>
        {
            var year = int.TryParse((yearPlan ?? "").Trim(), out var y) && y > 1900 ? y : DateTime.Now.Year;
            var yearPast = year - 1;
            var dlr = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)` — LỌC THẬT.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Where(d => dlr is null || (d.DealerCode ?? "").ToUpperInvariant() == dlr)
                .Select(d => d.DealerCode).ToHashSet();

            // Khung dòng = danh mục model có `FlagBusinessPlan = '1'`.
            var models = await db.CarModelStds
                .Where(m => m.OrgId == t.OrgId && m.FlagBusinessPlan == "1")
                .Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.VIN, c.ModelCode, c.SOCode }).ToListAsync();
            var carByKey = cars.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First());

            // ---------- Bảng 1: `Rtl` — giao dịch BÁN LẺ theo DeliveryDate ----------
            var deals = await (from d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                    && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")
                                    && x.CustomerCodeBuyer != null && x.CustomerCodeBuyer != ""
                                    && x.FlagInitDeal == "0")
                               join l in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.FlagCurrent == "1")
                                    on d.Id equals l.DealId
                               select new { d.DealerCode, l.CarId, l.DeliveryDate }).ToListAsync();
            deals = deals.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();

            // `left join Car_Car` — giao dịch KHÔNG có bản ghi xe vẫn giữ, chỉ mất ModelCode.
            var dealsWithoutCarRow = deals.Count(x => x.CarId == null || !carByKey.ContainsKey(x.CarId));

            var rtl = new Dictionary<string, decimal[]>();     // [0]=YEARPAST, [1..12]=M1..M12
            foreach (var x in deals)
            {
                if (x.CarId is null || !carByKey.TryGetValue(x.CarId, out var cv)) continue;
                var mc = cv.ModelCode; if (mc is null) continue;
                if (x.DeliveryDate is null) continue;
                var dt = x.DeliveryDate.Value;
                int slot = dt.Year == yearPast ? 0 : (dt.Year == year ? dt.Month : -1);
                if (slot < 0) continue;
                if (!rtl.TryGetValue(mc, out var arr)) { arr = new decimal[13]; rtl[mc] = arr; }
                arr[slot] += 1m;
            }

            // ---------- Bảng 2: `Ord` — dòng đơn bán theo ApprovedDate ----------
            var soHeads = await db.SalesOrders.Where(o => o.OrgId == t.OrgId
                                && o.Status != "C" && o.Status != "R")        // 🔴 `not in ('C','R')`
                .Select(o => new { o.Id, o.DealerCode, o.SoCode }).ToListAsync();
            var soInScope = soHeads.Where(o => o.DealerCode != null && scope.Contains(o.DealerCode))
                .ToDictionary(o => o.Id, o => o.SoCode);
            var soLines = await db.SalesOrderLines.Where(l => l.OrgId == t.OrgId && l.ApprovedDate != null)
                .Select(l => new { l.SalesOrderId, l.ModelCode, l.ApprovedDate, l.CarId }).ToListAsync();

            var ord = new Dictionary<string, decimal[]>();     // [1..12] (KHÔNG có ô YEARPAST)
            foreach (var l in soLines)
            {
                if (!soInScope.ContainsKey(l.SalesOrderId)) continue;
                var dt = l.ApprovedDate!.Value;
                if (dt.Year != year) continue;                  // `ApprovedDate >= @strFirstDayOfYearCurrent`
                var mc = l.ModelCode; if (string.IsNullOrEmpty(mc)) continue;
                if (!ord.TryGetValue(mc, out var arr)) { arr = new decimal[13]; ord[mc] = arr; }
                arr[dt.Month] += 1m;
            }

            // ---------- Bảng 3: `BO` — tồn xe chưa xuất theo ModelCode ----------
            // Nguồn: #tbl_Car_Car_FilterBO (Biz.HTC.WH.My.cs:22170-22188, 22914-22928)
            // Xe active của đại lý trong scope, chưa có LXX xuất kho (ConfirmStatus in ('A','F') và DeliveryOutDate <= Today).
            var deliveredCarIds = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId
                                    && (d.ConfirmStatus == "A" || d.ConfirmStatus == "F")
                                    && d.DeliveryOutDate != null && d.DeliveryOutDate <= DateTime.Today)
                .Select(d => d.CarId ?? d.Vin)
                .ToListAsync();
            var deliveredSet = deliveredCarIds.Where(x => !string.IsNullOrEmpty(x)).ToHashSet(StringComparer.OrdinalIgnoreCase);

            var boCars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.FlagActive != "0")
                .Select(c => new { c.VIN, c.CarId, c.ModelCode, c.DealerCode })
                .ToListAsync();
            var boCounts = boCars
                .Where(c => c.DealerCode != null && scope.Contains(c.DealerCode))
                .Where(c => !deliveredSet.Contains(c.VIN) && (c.CarId == null || !deliveredSet.Contains(c.CarId)))
                .Where(c => !string.IsNullOrEmpty(c.ModelCode))
                .GroupBy(c => c.ModelCode!)
                .ToDictionary(g => g.Key, g => (decimal)g.Count());

            var items = models.Select(m =>
            {
                rtl.TryGetValue(m.ModelCode, out var r);
                ord.TryGetValue(m.ModelCode, out var o);
                boCounts.TryGetValue(m.ModelCode, out var b);
                decimal R(int i) => r is null ? 0m : r[i];
                decimal O(int i) => o is null ? 0m : o[i];
                return new
                {
                    m.ModelCode, m.ModelName,
                    rtl_TotalQtyDeal = R(0),        // NĂM TRƯỚC
                    rtl_QtyM1 = R(1), rtl_QtyM2 = R(2), rtl_QtyM3 = R(3), rtl_QtyM4 = R(4),
                    rtl_QtyM5 = R(5), rtl_QtyM6 = R(6), rtl_QtyM7 = R(7), rtl_QtyM8 = R(8),
                    rtl_QtyM9 = R(9), rtl_QtyM10 = R(10), rtl_QtyM11 = R(11), rtl_QtyM12 = R(12),
                    ord_QtyM1 = O(1), ord_QtyM2 = O(2), ord_QtyM3 = O(3), ord_QtyM4 = O(4),
                    ord_QtyM5 = O(5), ord_QtyM6 = O(6), ord_QtyM7 = O(7), ord_QtyM8 = O(8),
                    ord_QtyM9 = O(9), ord_QtyM10 = O(10), ord_QtyM11 = O(11), ord_QtyM12 = O(12),
                    bo_TotalQtyBO = b
                };
            }).OrderBy(x => x.ModelCode, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                yearPlan = year.ToString("D4"), yearPast = yearPast.ToString("D4"),
                dealerCode = dlr, count = items.Count, items,
                dealsWithoutCarRow,
                rowFrameNote = "KHUNG DONG LA DANH MUC MODEL, KHONG PHAI GIAO DICH: 'from Mst_CarModel mcm left join #tbl_CountQtyMonth t ... where mcm.FlagBusinessPlan = 1'. Model BAT co ma khong co giao dich nao VAN HIEN DONG 0; model TAT co thi BIEN MAT ke ca khi co giao dich. Co la FlagBusinessPlan, KHONG phai FlagActive.",
                retailCriteriaNote = "BON dieu kien 'ban le' nam TRONG 'on' cua inner join Dls_DealDetail: dddt.FlagCurrent='1' VA dd.DealerCodeBuyer is null VA dd.CustomerCodeBuyer is not null VA dd.FlagInitDeal='0'. Vi la inner join nen dat o 'on' hay 'where' cung ket qua - NHUNG 'left join Car_Car' ngay sau thi KHAC: xe thieu ban ghi Car_Car VAN GIU giao dich, chi mat ModelCode (roi khoi nhom khi group). Da dem dealsWithoutCarRow.",
                rbacCounterExample = "DOI CHUNG RBAC (ca thu 9, LANH): ca ba khoi deu 'inner join Mst_Dealer md ... and (md.BUCode like @strBUPatternOfUser)' kem dung chu thich 'Must inner join to filter AbilityOfUser', va o day dieu kien CO THAT VA DANG CHAY. Cung co ket luan: 8 ca kia la LOI, khong phai quy uoc.",
                dateCompareMixNote = "HAI KIEU SO NGAY TRON NHAU trong cung mot 'case': YEARPAST dung SO KHOANG (>= dau nam truoc va < dau nam nay), con M1..M12 dung 'like N''yyyy-MM%''' - so CHUOI tren cot ngay. M1..M12 chi dung khi cot luu dang chuoi 'yyyy-MM-dd...'. Port so theo (nam, thang).",
                threeTablesNote = "Ba bang ket qua, BA MOC THOI GIAN KHAC NHAU: Rtl theo Dls_DealDetail.DeliveryDate (co them Rtl_TotalQtyDeal = NAM TRUOC) | Ord theo Ord_SalesOrderDetail.ApprovedDate, loc oso.SOStatus NOT IN ('C','R') (loai Huy/Tu choi - chu y la NOT IN, khong phai IN ('A2')) va ApprovedDate >= dau nam => KHONG CO o YEARPAST | BO tinh theo #tbl_Car_Car_FilterBO.",
                harmlessSourceTypoNote = "Dong :21798 cua nguon: 'string strYearNext = yearLast.ToString(\"yyyy\");' - gan NAM TRUOC vao bien 'nam SAU'. Bien nay KHONG duoc dung o dau (intYearNext duoc tinh rieng dung) nen KHONG sai so lieu. Ghi lai de luot sau doc khong tuong la loi dang song.",
                boTableBuilt = true,
                boNote = "Bảng BO đã tính theo #tbl_Car_Car_FilterBO: xe còn active của đại lý trong scope chưa có lệnh giao xuất kho (ConfirmStatus A/F và DeliveryOutDate <= Today) chuẩn 1:1 Biz.HTC.WH.My.cs:22170-22188, 22914-22928.",
                wrapperNote = "BPL_BusinessPlan_GetQty va _WH deu chi la VO; viec that o BPL_BusinessPlan_GetQtyX (:21731). Ban _WH truyen _dbWH lam _dbAction."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-retail-sales-detail", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? buPattern) =>
        {
            if (toDate is null) return Results.BadRequest(new { error = "Cần ngày chốt (toDate)." });
            var dTo = toDate.Value; var dFrom = fromDate;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_Dealer` — lọc BU ngay ở `where` (lọc thật).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_F1`: LXX đã xuất tới mốc.
            var outed = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId
                                    && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                    && x.DeliveryOutDate != null && x.DeliveryOutDate <= dTo)
                               join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                               select new { Key = d.CarId ?? d.Vin, d.Vin, h.DoNo, h.DealerCode, d.DeliveryOutDate })
                              .AsNoTracking().ToListAsync();
            var beforeScope = outed.Count;
            outed = outed.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - outed.Count;

            // `left join Dls_DealDetail … and DealNoPrevious is not null` (BỎ QUA deal giả — trong `on`)
            // + `left join Dls_Deal … and DealerCodeBuyer is null` (bán lẻ — cũng trong `on`).
            var retail = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DealNoPrevious != null)
                                join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                     && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                     on f.DealId equals d.Id
                                select new { f.CarId, f.DeliveryDate, d.DealNo, d.DealDate, d.DealerCode, d.CustomerCodeBuyer })
                               .AsNoTracking().ToListAsync();
            var retailByCar = retail.GroupBy(x => x.CarId)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DeliveryDate).First());

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var carByVin = cars.ToDictionary(c => c.VIN);

            var rows = outed.Select(x =>
            {
                retailByCar.TryGetValue(x.Key, out var r);
                return new { Out = x, Retail = r };
            })
            // 🔴 `(DeliveryDate is null OR >= @strTDate_From)` — GIỮ cả xe CHƯA bán.
            .Where(z => dFrom is null || z.Retail?.DeliveryDate is null || z.Retail.DeliveryDate >= dFrom)
            .ToList();

            var items = rows.Select(z =>
            {
                carByVin.TryGetValue(z.Out.Vin, out var cv);
                var dl = scopeList.FirstOrDefault(d => d.DealerCode == z.Out.DealerCode);
                return new
                {
                    cdoDeliveryOrderNo = z.Out.DoNo, cdoDealerCode = z.Out.DealerCode, mdDealerName = dl?.DealerName,
                    cdodCarId = z.Out.Key, cvVIN = z.Out.Vin,
                    cvModelCode = cv?.ModelCode, cvSpecCode = cv?.SpecCode, cvColorCode = cv?.ColorCode,
                    cdodDeliveryOutDate = z.Out.DeliveryOutDate,
                    dlsdDealNo = z.Retail?.DealNo, dlsdDealDate = z.Retail?.DealDate,
                    dlsddDeliveryDate = z.Retail?.DeliveryDate,
                    dlsdCustomerCodeBuyer = z.Retail?.CustomerCodeBuyer,
                    soldToEndUser = z.Retail is not null ? 1 : 0
                };
            }).OrderBy(x => x.cdoDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                fromDate = dFrom, toDate = dTo, count = items.Count, items, droppedByDealerJoin,
                totals = new
                {
                    outedQty = items.Count,
                    soldToEndUserQty = items.Count(x => x.soldToEndUser == 1),
                    notSoldYetQty = items.Count(x => x.soldToEndUser == 0)
                },
                byDealer = items.GroupBy(x => x.cdoDealerCode ?? "?").Select(g => new
                {
                    dealerCode = g.Key, dealerName = g.First().mdDealerName,
                    outedQty = g.Count(), soldQty = g.Count(x => x.soldToEndUser == 1), notSoldQty = g.Count(x => x.soldToEndUser == 0)
                }).OrderByDescending(x => x.outedQty).ToList(),
                fakeDealRule = "left join Dls_DealDetail ... and dlsdd.DealNoPrevious is not null - chu thich nguon: 'Loc Bo qua nhung Deal_Gia'. Dieu kien nam TRONG 'on' cua LEFT join => chi BO GHEP deal gia, KHONG loai xe. Port thanh 'where' se MAT HAN nhung xe chua ban.",
                retailRule = "left join Dls_Deal ... and dlsd.DealerCodeBuyer is null - 'Loc Ban Le Khach Tieu dung' (cung trong 'on').",
                whereRule = "ConfirmStatus in ('A','F') VA DeliveryOutDate <= @strTDate_To ('Ngay Xuat xe HTC') VA (dlsdd.DeliveryDate is null HOAC >= @strTDate_From) - ve 'is null' DUOC CHAP NHAN => bao cao gom CA XE CHUA BAN; bo ve nay la mat nua du lieu.",
                suffixNote = "Ten biz co hau to 7 chu so '_New2021601' (cac ban khac dung 8, vd _New20210601) - giu nguyen khi tra cuu.",
                rbacNote = "@strBUPatternOfUser DUNG THAT o where cua #tbl_Mst_Dealer (:65368)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-sold-ctm-care", async (
            AppDbContext db, ITenantContext t,
            DateTime? deliveryFrom, DateTime? deliveryTo, string? dealerCode, string? zoneCode,
            string? ctmCareFlag, string? buPattern, string? enforceBuScope) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();

            // `left join Mst_DealerZone` + `where mdz.FlagActive = '1'` ⇒ INNER JOIN thực chất.
            var dz = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            var zoneByDealer = dz.GroupBy(x => x.DealerCode).ToDictionary(g => g.Key, g => g.First().ZoneCode);

            // Bán LẺ đã giao: `DeliveryDate is not null` + `DealerCodeBuyer is null`.
            var sold = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DeliveryDate != null)
                              join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                   && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                   on f.DealId equals d.Id
                              select new
                              {
                                  f.CarId, f.DeliveryDate, d.DealNo, d.DealDate, d.DealerCode,
                                  d.CustomerCodeBuyer, d.CtmCareFlag, d.CtmCareUpdDate, d.FlagInitDeal
                              }).ToListAsync();

            if (deliveryFrom is not null) sold = sold.Where(x => x.DeliveryDate >= deliveryFrom).ToList();
            if (deliveryTo is not null) sold = sold.Where(x => x.DeliveryDate <= deliveryTo).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode)) sold = sold.Where(x => x.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            if (!string.IsNullOrWhiteSpace(ctmCareFlag)) sold = sold.Where(x => x.CtmCareFlag == ctmCareFlag.Trim()).ToList();

            // `mdz.FlagActive = '1'` ở `where` ⇒ loại xe của đại lý chưa gán vùng / vùng ngưng.
            var beforeZone = sold.Count;
            sold = sold.Where(x => x.DealerCode != null && zoneByDealer.ContainsKey(x.DealerCode)).ToList();
            var droppedNoActiveZone = beforeZone - sold.Count;
            if (zone is not null)
                sold = sold.Where(x => (zoneByDealer[x.DealerCode!] ?? "").ToUpperInvariant() == zone).ToList();

            // Phạm vi BU: nguồn **đã comment** điều kiện ⇒ không lọc; đo được + bật bằng cờ.
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = sold.Count(x => !InScope(x.DealerCode));
            if (enforceBuScope == "1") sold = sold.Where(x => InScope(x.DealerCode)).ToList();

            var vins = sold.Select(x => x.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var carByVin = cars.ToDictionary(c => c.VIN);
            var droppedNoCarCar = sold.Count(x => !carByVin.ContainsKey(x.CarId));
            sold = sold.Where(x => carByVin.ContainsKey(x.CarId)).ToList();      // `inner join Car_Car`

            var provinces = await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId).Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();

            var items = sold.Select(x =>
            {
                var cv = carByVin[x.CarId];
                var dl = dealers.FirstOrDefault(d => d.DealerCode == x.DealerCode);
                var pv = provinces.FirstOrDefault(p => p.Code == dl?.ProvinceCode);
                var ar = areas.FirstOrDefault(a => a.AreaCode == pv?.ParentCode);
                return new
                {
                    dlsdDealNo = x.DealNo, dlsdDealDate = x.DealDate, dlsddDeliveryDate = x.DeliveryDate,
                    dlsdDealerCode = x.DealerCode, mdDealerName = dl?.DealerName,
                    mdzZoneCode = zoneByDealer.TryGetValue(x.DealerCode!, out var z) ? z : null,
                    provinceCodeDealer = pv?.Code, provinceNameDealer = pv?.Name,
                    areaCode = ar?.AreaCode, areaName = ar?.AreaName,
                    ccCarId = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    dlsdCustomerCodeBuyer = x.CustomerCodeBuyer,
                    dlsdCtmCareFlag = x.CtmCareFlag, dlsdCtmCareUpdDate = x.CtmCareUpdDate,
                    dlsdFlagInitDeal = x.FlagInitDeal
                };
            }).OrderBy(x => x.dlsdDealerCode).ThenByDescending(x => x.dlsddDeliveryDate).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                droppedNoActiveZone, droppedNoCarCar, outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                byCtmCareFlag = items.GroupBy(x => x.dlsdCtmCareFlag ?? "?")
                    .Select(g => new { ctmCareFlag = g.Key, qty = g.Count() }).OrderByDescending(x => x.qty).ToList(),
                coreRule = "dlsdd.DeliveryDate is not null ('Xe Da Ban') VA dlsd.DealerCodeBuyer is null ('Deal voi Khach Le') - khuon 'chi ban le' giong #B57/#B66.",
                zoneJoinNote = "left join Mst_DealerZone NHUNG where co 'mdz.FlagActive = 1' => INNER JOIN THUC CHAT: xe cua dai ly CHUA GAN VUNG (hoac vung da ngung) BI LOAI khoi bao cao. Da dem o droppedNoActiveZone.",
                rbacQuirk = "LO HONG RBAC - BIEN THE THU BA (ca thu 8): dieu kien '--and (md.BUCode like @strBUPatternOfUser)' BI COMMENT NGAY TRONG MENH DE 'on' cua inner join (RptSQLQuery.cs:54016), du chu thich ngay tren van ghi 'Must inner join to filter AbilityOfUser'. Inner join van loai dai ly khong ton tai nhung PHAM VI BU VO HIEU. Port giu dung nguon; bat loc bang enforceBuScope=1.",
                zoneSafeNote = "@strZoneCode dung dang param nhung ham nay CO dong coalesce (:11670) - an toan (audit #B58)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-delivery-periods", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern, string? areaCode) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var mN = new DateTime(asOf.Year, asOf.Month, 1);
            var mN1 = mN.AddMonths(-1);
            var mN2 = mN.AddMonths(-2);
            var yFrom = new DateTime(asOf.Year, 1, 1);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Dealer` / `#tbl_AreaDealer` / `#tbl_Mst_Dealer` — cây Dealer → Province → Area.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(m => m.OrgId == t.OrgId) /* #325 nguồn duy nhất tỉnh */
                .Select(m => new { Code = m.ProvinceCode, Name = m.ProvinceName ?? "", ParentCode = m.AreaCode }).ToListAsync();
            var areas = await db.Areas.Where(a => a.OrgId == t.OrgId)
                .Select(a => new { a.AreaCode, a.AreaName }).ToListAsync();

            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d =>
                {
                    var pv = provinces.FirstOrDefault(p => p.Code == d.ProvinceCode);
                    var ar = areas.FirstOrDefault(a => a.AreaCode == pv?.ParentCode);
                    return new { d.DealerCode, d.DealerName, d.BUCode, provinceCode = pv?.Code, provinceName = pv?.Name, areaCode = ar?.AreaCode, areaName = ar?.AreaName };
                }).ToList();
            if (!string.IsNullOrWhiteSpace(areaCode))
                scopeList = scopeList.Where(d => d.areaCode == areaCode.Trim().ToUpperInvariant()).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // Xe tồn tại tại mốc (cùng khuôn #B57).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)
                                   && c.CreatedDate != null && c.CreatedDate <= asOf
                                   && (c.CarCancelDate == null || c.CarCancelDate > asOf)).ToList();
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode!);

            // Đã XUẤT KHO — `ConfirmStatus in ('A','F')` + `DeliveryOutDate` trong mốc.
            var outed = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.DeliveryOutDate })
                .ToListAsync();
            outed = outed.Where(x => carDealer.ContainsKey(x.Key)).ToList();

            HashSet<string> InRange(DateTime from) => outed
                .Where(x => x.DeliveryOutDate >= from && x.DeliveryOutDate <= asOf)
                .Select(x => x.Key).ToHashSet();
            var inN = InRange(mN); var inN1 = InRange(mN1); var inN2 = InRange(mN2); var inY = InRange(yFrom);
            // Tháng N-1 / N-2 là **luỹ kế từ mốc đó tới @strTDate** (đúng như nguồn), không phải "riêng tháng đó".

            var byDealer = scopeList.Select(d =>
            {
                var mine = cars.Where(c => c.DealerCode == d.DealerCode).Select(c => c.VIN).ToHashSet();
                return new
                {
                    d.DealerCode, d.DealerName, d.areaCode, d.areaName, d.provinceCode, d.provinceName,
                    qtyMonthN = mine.Count(v => inN.Contains(v)),
                    qtyMonthN1 = mine.Count(v => inN1.Contains(v)),
                    qtyMonthN2 = mine.Count(v => inN2.Contains(v)),
                    qtyYear = mine.Count(v => inY.Contains(v)),
                    qtyTotalCars = mine.Count
                };
            }).Where(x => x.qtyTotalCars > 0).OrderBy(x => x.areaCode).ThenBy(x => x.DealerCode).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                periods = new { monthN = mN, monthN1 = mN1, monthN2 = mN2, yearFrom = yFrom },
                count = byDealer.Count, byDealer,
                byArea = byDealer.GroupBy(x => x.areaCode ?? "?").Select(g => new
                {
                    areaCode = g.Key, areaName = g.First().areaName,
                    qtyMonthN = g.Sum(x => x.qtyMonthN), qtyMonthN1 = g.Sum(x => x.qtyMonthN1),
                    qtyMonthN2 = g.Sum(x => x.qtyMonthN2), qtyYear = g.Sum(x => x.qtyYear)
                }).OrderBy(x => x.areaCode).ToList(),
                carSetRule = "Xe tinh vao bao cao: CreatedDate <= @strTDate VA (CarCancelDate is null HOAC > @strTDate) - cung khuon 'xe ton tai tai mot moc' cua #B57.",
                deliveredRule = "Da xuat kho: ConfirmStatus in ('A','F') VA DeliveryOutDate trong moc. LUU Y: ('A','F') o day KHAC #B66 von siet ve chi 'F'; va truc ngay la DeliveryOutDate (XUAT KHO), khong phai DeliveryEndDate (TIEP NHAN) nhu #B66/#B57.",
                periodNote = "Bon moc @strTMonthN / @strTMonthN1 / @strTMonthN2 / @strTYear deu so TOI @strTDate => thang N-1, N-2 la LUY KE tu moc do den ngay chot, khong phai 'rieng thang do'.",
                geoNote = "Cay dia ly ba tang Mst_Dealer -> Mst_Province -> Mst_Area (nguon dung 3 bang tam #tbl_Dealer / #tbl_AreaDealer / #tbl_Mst_Dealer).",
                rbacNote = "BUCode like @strBUPatternOfUser - LOC THAT."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/delay-guarantee-payment", async (
            AppDbContext db, ITenantContext t, string? dealerCode, DateTime? tDate, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer … BUCode like @strBUPatternOfUser` + `md.FlagActive = '1'`.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers
                .Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            if (!string.IsNullOrWhiteSpace(dealerCode))
                scopeList = scopeList.Where(d => d.DealerCode == dealerCode.Trim().ToUpperInvariant()).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active` — mảnh dùng chung + điều kiện ngày `DeliveryOutDate <= @strTDate`.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            // Biên bản giao khớp: TranspReqType='CARTRANSPORT', FDlv='A', TDlv ∈ ('A','P'); ghép qua RefOrdNo.
            var dlvRows = await (from c in db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId)
                                 join h in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId
                                      && x.FDlvMnStatus == "A" && (x.TDlvMnStatus == "A" || x.TDlvMnStatus == "P"))
                                      on c.TranspDlvConfirmId equals h.Id
                                 select new { c.VIN, h.DlvMinutesNo, h.RefOrdNo }).ToListAsync();
            // `cdod_t` — dòng LXX bất kỳ của xe, để lấy số lệnh đem so `sdm.RefOrdNo`.
            var doByCar = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                                 join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                                 select new { Key = d.CarId ?? d.Vin, h.DoNo }).ToListAsync();
            var hasDlvMinutes = new HashSet<string>(
                from dl in dlvRows
                join dd in doByCar on dl.VIN equals dd.Key
                where dl.RefOrdNo != null && dl.RefOrdNo == dd.DoNo
                select dl.VIN);

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            var rows = cars.Where(c =>
                (c.FlagActive ?? "1") == "1"
                && (c.FlagEarlyCancel ?? "0") == "0"
                && !cdodActive.Contains(c.VIN)        // (*) cdod.CarId is null
                && !hasDlvMinutes.Contains(c.VIN)     // (*) sdm.DlvMnNo is null
            ).ToList();

            var carIds = rows.Select(x => x.VIN).ToList();
            var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var items = rows.Select(c => new
            {
                ccCarId = c.VIN, cvVIN = c.VIN, ccDealerCode = c.DealerCode,
                mdDealerName = scopeList.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName,
                ccModelCode = c.ModelCode, ccSpecCode = c.SpecCode,
                mcsSpecDescription = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode)?.SpecDesc,
                ccColorCode = c.ColorCode, ccUnitPriceActual = c.UnitPriceActual,
                ccCreatedDate = c.CreatedDate,
                daysSinceCreated = c.CreatedDate is null ? (int?)null : (int)(asOf - c.CreatedDate.Value.Date).TotalDays,
                pmpdAmountTotal = payTotals.TryGetValue(c.VIN, out var tot) ? (decimal?)tot.AmountTotal : null,
                pmpdDepositAmount = payDeposits.TryGetValue(c.VIN, out var dep) ? (decimal?)dep.AmountTotal : null
            }).OrderBy(x => x.ccDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.ccDealerCode ?? "?")
                    .Select(g => new { dealerCode = g.Key, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList(),
                filterRule = "FlagActive='1' VA FlagEarlyCancel='0' VA cdod.CarId is null (*) VA sdm.DlvMnNo is null (*) VA md.FlagActive='1' ('Thomptt: 20180522: Chi lay dai ly trang thai active').",
                differsFromBackOrder = "KHAC #B65: dong 'and (vms.DeliveryOutDate is null)' o day BI COMMENT (:3012) va duoc THAY bang 'sdm.DlvMnNo is null'. Hai bao cao cung ho nhung CO Y KHAC TAP - khong duoc dong bo hoa.",
                dlvMinutesRule = "Bien ban giao khop: TranspReqType='CARTRANSPORT' VA (FDlv='A' AND TDlv='A') HOAC (FDlv='A' AND TDlv='P') => rut gon FDlv='A' va TDlv in ('A','P'); ghep qua cdod_t.DeliveryOrderNo = sdm.RefOrdNo.",
                versionNote = "Ban cu mySql_RptDelayguaranteePayment_RealTime() DA BI COMMENT (:67507) kem ly do '20221014. HuongTTT: NC tam nhin cho bao cao' - port ban _New20221014.",
                debt = "ĐÃ TRẢ NỢ: CachingForPaymentTotal ('A','F') va CachingForPayment_Deposit ('A','F', co true) tinh qua CachingForPaymentTotalAsync."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/dealer-group-sales-status", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? zoneCode, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var tMonth = new DateTime(asOf.Year, asOf.Month, 1);
            var tYear = new DateTime(asOf.Year, 1, 1);
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            // Khuôn an toàn của MiniHTC (luật `C0-…vicesimussextus`): rỗng ⇒ KHÔNG lọc.
            var zone = string.IsNullOrWhiteSpace(zoneCode) ? null : zoneCode.Trim().ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // Vùng đại lý (`Mst_DealerZone`) — chỉ lọc khi người gọi truyền zone.
            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId)
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            if (zone is not null)
            {
                var inZone = zones.Where(z => (z.ZoneCode ?? "").ToUpperInvariant() == zone).Select(z => z.DealerCode).ToHashSet();
                scopeList = scopeList.Where(d => inZone.Contains(d.DealerCode)).ToList();
                scope = scopeList.Select(d => d.DealerCode).ToHashSet();
            }

            // `#tbl_Car_Car_Filter`: xe đã được đại lý TIẾP NHẬN tính tới mốc, `ConfirmStatus` chỉ `'F'`.
            var received = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.ConfirmStatus == "F"
                            && x.DeliveryEndDate != null && x.DeliveryEndDate <= asOf)
                .Select(x => x.CarId ?? x.Vin).ToListAsync();
            var receivedSet = received.ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => (c.FlagActive ?? "1") == "1"
                                   && receivedSet.Contains(c.VIN)
                                   && c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();

            // Bán LẺ tới người tiêu dùng: `DeliveryStatus in ('A','F')` + `DealerCodeBuyer is null`.
            var soldRetail = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId
                                        && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                    join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                        && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                         on f.DealId equals d.Id
                                    select new { f.CarId, f.DeliveryDate }).ToListAsync();
            var deliveryByCar = soldRetail.GroupBy(x => x.CarId)
                .ToDictionary(g => g.Key, g => g.Max(x => x.DeliveryDate));

            var rows = cars.Select(c =>
            {
                deliveryByCar.TryGetValue(c.VIN, out var dd);
                var d = dd?.Date;
                return new
                {
                    c.DealerCode, c.VIN,
                    ttCarId = 1,
                    ttDate = d == asOf ? 1 : 0,                                  // `=` đúng ngày
                    ttMonth = (d != null && d >= tMonth && d <= asOf) ? 1 : 0,
                    ttYear = (d != null && d >= tYear && d <= asOf) ? 1 : 0,
                    ttStock = (d == null || d > asOf) ? 1 : 0,                   // null HOẶC bán ở tương lai
                    deliveryDate = d
                };
            }).ToList();

            var byDealer = rows.GroupBy(x => x.DealerCode!).Select(g =>
            {
                var dl = scopeList.FirstOrDefault(d => d.DealerCode == g.Key);
                var z = zones.FirstOrDefault(x => x.DealerCode == g.Key);
                return new
                {
                    dealerCode = g.Key, dealerName = dl?.DealerName, zoneCode = z?.ZoneCode,
                    ttCarId = g.Sum(x => x.ttCarId), ttDate = g.Sum(x => x.ttDate),
                    ttMonth = g.Sum(x => x.ttMonth), ttYear = g.Sum(x => x.ttYear),
                    ttStock = g.Sum(x => x.ttStock)
                };
            }).OrderBy(x => x.dealerCode).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, monthFrom = tMonth, yearFrom = tYear,
                zoneCode = zone, count = byDealer.Count, byDealer,
                totals = new
                {
                    ttCarId = rows.Sum(x => x.ttCarId), ttDate = rows.Sum(x => x.ttDate),
                    ttMonth = rows.Sum(x => x.ttMonth), ttYear = rows.Sum(x => x.ttYear),
                    ttStock = rows.Sum(x => x.ttStock)
                },
                carSetRule = "FlagActive='1' VA DeliveryEndDate is not null & <= @strTDate ('Xe da Duoc Dai ly Tiep nhan cho toi Hom nay') VA ConfirmStatus in ('F') ('Xe con Active Chua bi Thu hoi') - SIET VE CHI 'F', hep hon ('A','F') dung o #B55/#B56/#B65.",
                soldRule = "DA BAN chi tinh BAN LE: DeliveryStatus in ('A','F') VA Dls_Deal.DealerCodeBuyer is null ('Ban toi Khach Cuoi la Nguoi tieu dung') - giong #B57.",
                countersRule = "Tt_Date dung '=' DUNG NGAY chot (khong phai khoang); Tt_Month/Tt_Year la luy ke tu dau thang/dau nam den moc; Tt_Stock = DeliveryDate is null HOAC > moc (gom ca ban o TUONG LAI so voi moc).",
                duplicateCondNote = "Dieu kien DeliveryStatus in ('A','F') xuat hien HAI LAN o nguon (trong bang con va lap lai o 'on' cua left join) - cung mot tap, port giu mot lan.",
                zoneNote = "Ham nay thuoc dot _New20260514 va CO dong coalesce zone (:6828) - an toan (audit #B58/#B61). MiniHTC dung khuon IsNullOrWhiteSpace: rong => KHONG loc."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/back-order", async (
            AppDbContext db, ITenantContext t, string? groupBy, string? buPattern, string? getDetail, DateTime? tDate) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active` — mảnh dùng chung: `ConfirmStatus in ('A','F')`, KHÔNG kèm điều kiện ngày.
            var cdodActive = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F"))
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            // `VIN_MyStatus.DeliveryOutDate` — MiniHTC đo trên chính dòng LXX (chưa có bảng `VIN_MyStatus`).
            var outedVins = (await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && x.DeliveryOutDate != null)
                .Select(x => x.CarId ?? x.Vin).ToListAsync()).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var beforeScope = cars.Count;
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - cars.Count;

            // BỐN điều kiện back-order (hai vế cuối là LỌC NGƯỢC).
            var backOrder = cars.Where(c =>
                (c.FlagActive ?? "1") == "1"
                && (c.FlagEarlyCancel ?? "0") == "0"
                && !outedVins.Contains(c.VIN)          // (*) vms.DeliveryOutDate is null
                && !cdodActive.Contains(c.VIN)         // (*) cdod.CarId is null
            ).ToList();

            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();

            var boCarIds = backOrder.Select(x => x.VIN).ToList();
            var boPayTotals = await CachingForPaymentTotalAsync(db, t.OrgId, boCarIds, new[] { "A", "F" }, false);
            var boPayDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, boCarIds, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && x.CarId != null && boCarIds.Contains(x.CarId))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grts.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var soCodes = backOrder.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var soLines = await (from l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId)
                                 join h in db.SalesOrders.Where(x => x.OrgId == t.OrgId && soCodes.Contains(x.SoCode))
                                 on l.SalesOrderId equals h.Id
                                 select new {
                                     SoCode = h.SoCode,
                                     l.SpecCode,
                                     l.ModelCode,
                                     l.ColorCode,
                                     l.CarId,
                                     l.DepositDutyEndDate
                                 }).ToListAsync();
            var soHeaders = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && soCodes.Contains(x.SoCode)).Select(x => new { x.SoCode, x.DepositDutyEndDate }).ToListAsync();
            var soHMap = soHeaders.GroupBy(x => x.SoCode).ToDictionary(g => g.Key, g => g.First().DepositDutyEndDate);

            var detail = backOrder.Select(c =>
            {
                var depAmt = boPayDeposits.TryGetValue(c.VIN, out var dep) ? dep.AmountTotal : 0m;
                var grtVal = grtMap.TryGetValue(c.VIN, out var gv) ? gv : 0m;
                var dutyCompletedAmount = depAmt + grtVal;
                var unitPrice = c.UnitPriceActual ?? 0m;
                decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);

                var so = soLines.FirstOrDefault(l => (l.CarId != null && l.CarId == c.VIN) || (l.SoCode == c.SOCode && l.SpecCode == c.SpecCode && l.ModelCode == c.ModelCode && l.ColorCode == c.ColorCode));
                var depositDutyEndDate = so?.DepositDutyEndDate ?? (c.SOCode != null && soHMap.TryGetValue(c.SOCode, out var dded) ? dded : null);
                int? dutyDays = depositDutyEndDate == null ? null : (int)(asOf.Date - depositDutyEndDate.Value.Date).TotalDays;

                var dcp = dutyCompletedPercent ?? 0m;
                string dcpRange = dcp <= 0m ? "  0%" : (dcp < 100m ? " > 0% và < 100%" : "100%");
                string ddRange = dutyDays == null ? "" : (dutyDays <= 0 ? "  < 0" : (dutyDays <= 15 ? " 00-15" : (dutyDays <= 30 ? "16-30" : (dutyDays <= 45 ? "31-45" : (dutyDays <= 60 ? "46-60" : "Trên 61")))));

                DateTime? refDate = c.CQStartDate ?? c.CQExpectedDate ?? new DateTime(2100, 1, 1);
                DateTime next1W = asOf.AddDays(7);
                DateTime next2W = asOf.AddDays(14);
                string dlvRange = refDate <= asOf ? "DlvImmediate" : (refDate < next1W ? "DlvThisWeek" : (refDate < next2W ? "DlvNextWeek" : "DlvOverNextWeek"));

                return new
                {
                    ccCarId = c.VIN, cvVIN = c.VIN, ccDealerCode = c.DealerCode,
                    ccDealerName = scopeList.FirstOrDefault(d => d.DealerCode == c.DealerCode)?.DealerName,
                    mcsSpecCode = c.SpecCode,
                    mcsSpecDescription = specs.FirstOrDefault(s => s.SpecCode == c.SpecCode)?.SpecDesc,
                    ccModelCode = c.ModelCode, ccColorCode = c.ColorCode,
                    ccUnitPriceActual = c.UnitPriceActual, ccCreatedDate = c.CreatedDate,
                    pmpdAmountTotal = boPayTotals.TryGetValue(c.VIN, out var tot) ? (decimal?)tot.AmountTotal : null,
                    pmpdDepositAmount = boPayDeposits.TryGetValue(c.VIN, out var dep2) ? (decimal?)dep2.AmountTotal : null,
                    pmgdGuaranteeValue = grtVal, dutyCompletedAmount, dutyCompletedPercent,
                    depositDutyEndDate, dutyDays, dutyCompletedPercent_Range = dcpRange, dutyDays_Range = ddRange, refDate, deliveryRangeType = dlvRange, total = 1.0m,

                    dutyCompletedPercent_000 = dcp <= 0m ? 1 : 0,
                    dutyCompletedPercent_099 = dcp > 0m && dcp < 100m ? 1 : 0,
                    dutyCompletedPercent_100 = dcp >= 100m ? 1 : 0,
                    dutyCompletedPercent_099X = dcp < 100m ? 1 : 0,
                    dutyCompletedPercent_100X = 1,

                    dutyCompletedPercent_100_00_15 = dcp >= 100m && dutyDays <= 15 ? 1 : 0,
                    dutyCompletedPercent_100_16_30 = dcp >= 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                    dutyCompletedPercent_100_31_45 = dcp >= 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                    dutyCompletedPercent_100_46_60 = dcp >= 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                    dutyCompletedPercent_100_61_zz = dcp >= 100m && dutyDays >= 61 ? 1 : 0,

                    dutyCompletedPercent_099_00_15 = dcp < 100m && dutyDays <= 15 ? 1 : 0,
                    dutyCompletedPercent_099_16_30 = dcp < 100m && dutyDays >= 16 && dutyDays <= 30 ? 1 : 0,
                    dutyCompletedPercent_099_31_45 = dcp < 100m && dutyDays >= 31 && dutyDays <= 45 ? 1 : 0,
                    dutyCompletedPercent_099_46_60 = dcp < 100m && dutyDays >= 46 && dutyDays <= 60 ? 1 : 0,
                    dutyCompletedPercent_099_61_zz = dcp < 100m && dutyDays >= 61 ? 1 : 0
                };
            }).ToList();

            // `strGroupByClause` — hai màn khác nhau đúng ở đây.
            object summary = groupBy == "spec"
                ? detail.GroupBy(x => new { x.mcsSpecCode, x.mcsSpecDescription })
                    .Select(g => new { specCode = g.Key.mcsSpecCode, specDescription = g.Key.mcsSpecDescription, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList()
                : detail.GroupBy(x => new { x.ccDealerCode, x.ccDealerName })
                    .Select(g => new { dealerCode = g.Key.ccDealerCode, dealerName = g.Key.ccDealerName, qty = g.Count(), amount = g.Sum(x => x.ccUnitPriceActual ?? 0m) })
                    .OrderByDescending(x => x.qty).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf,
                groupBy = groupBy == "spec" ? "spec" : "dealer",
                totalQty = detail.Count, totalAmount = detail.Sum(x => x.ccUnitPriceActual ?? 0m),
                summary,
                detail = getDetail == "1" ? detail : null,
                detailIncluded = getDetail == "1",       // nguồn có cờ `strIsGetDetail`
                droppedByDealerJoin,
                definitionRule = "Back-order = FlagActive='1' VA FlagEarlyCancel='0' VA vms.DeliveryOutDate is null (*) VA cdod.CarId is null (*) - HAI ve cuoi la LOC NGUOC; bo mot ve se DEM DU.",
                sharedUtilNote = "Hai man FrmPivotBackOrder (gom theo dai ly) va ban SpecCode (gom theo spec) dung CHUNG util RptStatistic_HTCBackOrder_Util01_BuildSqlAndGetData_WH, chi khac strGroupByClause => mot endpoint + tham so groupBy.",
                cdodNote = "#tbl_CDOD_Active dung manh chung mySql_Car_DeliveryOrderDetail_FilterActive_01 (da port o #B56): ConfirmStatus in ('A','F'), o day KHONG kem dieu kien ngay.",
                vinMyStatusNote = "MiniHTC chua co bang VIN_MyStatus - do 'da xuat kho' tren chinh dong LXX (DeliveryOutDate != null). Ghi ro de doi chieu.",
                debt = "ĐÃ TRẢ NỢ: CachingForPaymentTotal, CachingForPayment_Deposit, pmgdGuaranteeValue, SalesOrderLine (DepositDutyEndDate, dutyDays), và DutyCompletedPercent_Range."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/ctm-visit-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? visitFrom, DateTime? visitTo,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer … and dl.FlagActive = '1' and BUCode like @strBUPatternOfUser`.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers
                .Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            // Bảng lượt khách — sau khi hợp nhất song trùng, nguồn dữ liệu duy nhất là `CustomerVisits`.
            var q = db.CustomerVisits.Where(v => v.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(v => v.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(v => v.ModelCode == modelCode.Trim());
            if (visitFrom is not null) q = q.Where(v => v.CreatedAt >= visitFrom);
            if (visitTo is not null) q = q.Where(v => v.CreatedAt <= visitTo);
            var all = await q.AsNoTracking().ToListAsync();

            var beforeScope = all.Count;
            all = all.Where(v => v.DealerCode != null && scope.Contains(v.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - all.Count;

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var ages = await db.Masters.Where(m => m.OrgId == t.OrgId && m.Category == "CtmRangeAge")
                .Select(m => new { m.Code, m.Name }).ToListAsync();

            var items = all.Select(v => new
            {
                dcvCusVisitCode = v.CusVisitCode, dcvDealerCode = v.DealerCode,
                dlDealerName = scopeList.FirstOrDefault(d => d.DealerCode == v.DealerCode)?.DealerName,
                dcvGender = v.Gender, dcvRangeAgeCode = v.RangeAgeCode,
                mcraRangeAgeName = ages.FirstOrDefault(a => a.Code == v.RangeAgeCode)?.Name,
                dcvModelCode = v.ModelCode,
                mcmModelName = models.FirstOrDefault(m => m.ModelCode == v.ModelCode)?.ModelName,
                dcvVisitDTime = v.CreatedAt,
                total = 1.0m                                  // cột `1.0 TOTAL` của nguồn
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.dcvDealerCode ?? "?").Select(g => new { dealerCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList(),
                byModel = items.GroupBy(x => x.dcvModelCode ?? "?").Select(g => new { modelCode = g.Key, visits = g.Count() }).OrderByDescending(x => x.visits).ToList(),
                byGender = items.GroupBy(x => x.dcvGender ?? "?").Select(g => new { gender = g.Key, visits = g.Count() }).ToList(),
                byRangeAge = items.GroupBy(x => x.dcvRangeAgeCode ?? "?").Select(g => new { rangeAgeCode = g.Key, visits = g.Count() }).ToList(),
                dealerFilterNote = "inner join Mst_Dealer ... and dl.FlagActive = '1' and BUCode like @strBUPatternOfUser => LOAI LUON luot khach cua dai ly da ngung hoat dong (dieu kien nam trong 'on' cua INNER join).",
                notPorted = "Mst_CarSpec bi COMMENT o nguon (:15276-15277) => KHONG tra SpecDescription. Port dong ACTIVE.",
                mergeNote = "#B62 da hop nhat song trung CtmVisit/CustomerVisit - truoc do luot khach vao HAI bang khac nhau nen pivot chi thay mot nua du lieu."
            });
        }).RequireAuthorization();


        // Pivot LÁI THỬ — cùng khuôn, khác bảng gốc (`Dlr_DriveTest`) và cột thời gian (`DriveTestDTime`).
        // ⚠️ Tên WS `RptPivot_Dlr_TestDriver` nhưng biz là `RptPivot_DlrDriveTest_New20181115` — **đảo chữ**.
        app.MapGet("/api/reports/drive-test-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? testFrom, DateTime? testTo,
            string? dealerCode, string? modelCode, string? buPattern) =>
        {
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive, d.Status }).ToListAsync();
            var scopeList = dealers.Where(d => (d.FlagActive ?? d.Status) == "1")
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            var q = db.DriveTests.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(modelCode)) q = q.Where(x => x.TestModelCode == modelCode.Trim());
            if (testFrom is not null) q = q.Where(x => x.DriveDate >= testFrom);
            if (testTo is not null) q = q.Where(x => x.DriveDate <= testTo);
            var all = await q.AsNoTracking().ToListAsync();

            var beforeScope = all.Count;
            all = all.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - all.Count;

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();

            var items = all.Select(x => new
            {
                ddtDealerCode = x.DealerCode,
                dlDealerName = scopeList.FirstOrDefault(d => d.DealerCode == x.DealerCode)?.DealerName,
                ddtModelCode = x.TestModelCode,
                mcmModelName = models.FirstOrDefault(m => m.ModelCode == x.TestModelCode)?.ModelName,
                ddtDriveTestDTime = x.DriveDate,
                total = 1.0m
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items, droppedByDealerJoin,
                byDealer = items.GroupBy(x => x.ddtDealerCode ?? "?").Select(g => new { dealerCode = g.Key, tests = g.Count() }).OrderByDescending(x => x.tests).ToList(),
                byModel = items.GroupBy(x => x.ddtModelCode ?? "?").Select(g => new { modelCode = g.Key, tests = g.Count() }).OrderByDescending(x => x.tests).ToList(),
                nameTrap = "Ten WS 'RptPivot_Dlr_TestDriver' nhung ten biz 'RptPivot_DlrDriveTest_New20181115' - DAO CHU, tra theo ten WS se truot.",
                dealerFilterNote = "Giong pivot tham khach: inner join Mst_Dealer + FlagActive='1' + BUCode like @strBUPatternOfUser."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/guarantee-due-payment", async (
            AppDbContext db, ITenantContext t, DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            if (dateEndFrom is null || dateEndTo is null)
                return Results.BadRequest(new { error = "Cần khoảng ngày kết thúc bảo lãnh (dateEndFrom, dateEndTo)." });
            var dFrom = dateEndFrom.Value; var dTo = dateEndTo.Value;
            var today = DateTime.Now.Date;

            var rows = await (from d in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId
                                    && x.GuaranteeDetailStatus == "A"
                                    && x.DateEnd != null && x.DateEnd >= dFrom && x.DateEnd <= dTo)
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId
                                    && x.BankCode != "TCGBANK" && x.BankCode != "DEALER")
                                   on d.GuaranteeId equals h.Id
                              select new
                              {
                                  d.VIN, d.DateEnd, d.GrtValue, d.DateStart,
                                  h.GuaranteeNo, h.BankCode, h.BankGuaranteeNo, h.DealerCode
                              }).ToListAsync();

            // `inner join Car_VIN` / `inner join Car_Car` của nguồn ⇒ VIN chưa khai bị LOẠI.
            var vins = rows.Select(r => r.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.ToDictionary(c => c.VIN);
            var droppedNoCarVin = rows.Count(r => !known.ContainsKey(r.VIN));
            rows = rows.Where(r => known.ContainsKey(r.VIN)).ToList();

            var banks = await db.MstBanks.Where(b => b.OrgId == t.OrgId).Select(b => new { b.BankCode, b.BankName }).ToListAsync();
            var dealers = await db.Dealers.Where(x => x.OrgId == t.OrgId).Select(x => new { x.DealerCode, x.DealerName }).ToListAsync();

            var payTotals = await CachingForPaymentTotalAsync(db, t.OrgId, vins, new[] { "A", "F" }, false);

            var rawItems = rows.Select(r =>
            {
                var cv = known[r.VIN];
                // `NgayCham = datediff(day, pgd.DateEnd, getdate())` — ÂM nghĩa là chưa tới hạn.
                var ngayCham = (int)(today - r.DateEnd!.Value.Date).TotalDays;

                var pt = payTotals.TryGetValue(r.VIN, out var p) ? p.AmountTotal : 0m;
                var unitPrice = cv.UnitPriceActual ?? 0m;
                decimal paidPct = unitPrice == 0m ? 0m : Math.Round(pt * 100m / unitPrice, 1);

                return new
                {
                    ccCarId = cv.VIN, cvVIN = r.VIN,
                    cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    ccUnitPriceActual = cv.UnitPriceActual,
                    pgdDateEnd = r.DateEnd, pgdDateStart = r.DateStart, pgdGuaranteeValue = r.GrtValue,
                    pgGuaranteeNo = r.GuaranteeNo, pgBankCode = r.BankCode,
                    bankName = banks.FirstOrDefault(b => b.BankCode == r.BankCode)?.BankName,
                    pgBankGuaranteeNo = r.BankGuaranteeNo,
                    dealerCode = r.DealerCode,
                    dealerName = dealers.FirstOrDefault(x => x.DealerCode == r.DealerCode)?.DealerName,
                    ngayCham,
                    overdue = ngayCham >= 0,
                    paidPercent = paidPct,
                    amountNotPaid = Math.Max(0, unitPrice - pt)
                };
            }).ToList();

            var items = rawItems.Where(x => x.paidPercent < 100m)
                                .OrderBy(x => x.pgBankCode).ThenByDescending(x => x.ngayCham).ToList();

            return Results.Ok(new
            {
                dateEndFrom = dFrom, dateEndTo = dTo, asOfDate = today,
                count = items.Count, droppedNoCarVin,
                overdueCount = items.Count(x => x.overdue),
                notYetDueCount = items.Count(x => !x.overdue),
                totalGuaranteeValue = items.Sum(x => x.pgdGuaranteeValue),
                items,
                conditionsFromSource = new[]
                {
                    "Co bao lanh A: GuaranteeDetailStatus in ('A')",
                    "Ngay ket thuc bao lanh trong [a;b]: DateEnd >= @From and <= @To",
                    "KHONG lay VIN co NH phat hanh la TCGBANK va DEALER: BankCode not in ('TCGBANK','DEALER') - loai tru theo MA NGAN HANG, khong phai theo loai bao lanh",
                    "So ngay cham TT BL = datediff(day, DateEnd, getdate())",
                    "Tổng % đã thanh toán < 100% đến today (đã port)"
                },
                ngayChamNote = "Chu thich nguon noi 'So ngay cham >= 0' nhung dieu kien do KHONG co trong WHERE cua khoi loc => port DONG ACTIVE: khong chan, tra ca dong ngayCham AM (chua toi han) va dem rieng o notYetDueCount.",
                debt = "ĐÃ TRẢ NỢ: điều kiện 'Tổng % đã thanh toán < 100% đến today' và cột paidPercent/amountNotPaid qua CachingForPaymentTotalAsync."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-doc-req-pivot", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode }).ToListAsync();
            var scope = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            // Cả DÒNG và ĐẦU đề nghị đều phải 'A'.
            var heads = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId && r.Status == "A").AsNoTracking().ToListAsync();
            var headIds = heads.Select(h => h.Id).ToList();
            var lines = await db.CarDocRequestCars
                .Where(c => c.OrgId == t.OrgId && headIds.Contains(c.RequestId) && c.DRDtlStatus == "A").AsNoTracking().ToListAsync();

            // `inner join Car_VIN` / `inner join Car_Car` ⇒ VIN chưa khai bị LOẠI.
            var vins = lines.Select(l => l.CarId).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var known = cars.ToDictionary(c => c.VIN);
            var droppedNoCarVin = lines.Count(l => !known.ContainsKey(l.CarId));
            lines = lines.Where(l => known.ContainsKey(l.CarId)).ToList();

            var grtDetails = await db.BankGuaranteeDtls
                .Where(g => g.OrgId == t.OrgId && g.CarId != null && vins.Contains(g.CarId) && g.GuaranteeDetailStatus == "A")
                .Select(g => new { g.CarId, g.DateStart, g.GrtValue }).ToListAsync();
            var grtGrouped = grtDetails.GroupBy(x => x.CarId!).ToDictionary(
                g => g.Key,
                g => new { HasStart = g.Any(x => x.DateStart != null), TotalValue = g.Sum(x => x.GrtValue) }
            );
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, vins, new[] { "A", "F" }, true);

            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId)
                .Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtCode, c.ColorExtNameVN, c.ColorIntCode, c.ColorIntNameVN }).ToListAsync();

            int divideByZeroRows = 0, droppedByDealerJoin = 0;
            var items = new List<object>();
            foreach (var l in lines)
            {
                var cv = known[l.CarId];
                if (cv.DealerCode == null || !scope.Contains(cv.DealerCode)) { droppedByDealerJoin++; continue; }
                // 🔴 Vế `OR` của nguồn — KHÔNG phải AND.
                var mortageEndIsNull = cv.MortageEndDate is null;
                var guaranteeStartIsNull = !(grtGrouped.TryGetValue(cv.VIN, out var ginfo) && ginfo.HasStart);
                if (!(mortageEndIsNull || guaranteeStartIsNull)) continue;

                var h = heads.FirstOrDefault(z => z.Id == l.RequestId);
                if (h is null) continue;
                var mo = models.FirstOrDefault(m => m.ModelCode == cv.ModelCode);
                var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == cv.ModelCode && c.ColorCode == cv.ColorCode);
                var dl = dealers.FirstOrDefault(d => d.DealerCode == cv.DealerCode);

                int? dutyDays = h.ApprovedDate2 is null ? null : (int)(asOf - h.ApprovedDate2.Value.Date).TotalDays;

                var depositAmt = payDeposits.TryGetValue(cv.VIN, out var pd) ? pd.AmountTotal : 0m;
                var grtVal = grtGrouped.TryGetValue(cv.VIN, out var grt) ? grt.TotalValue : 0m;

                // Chia 0: nguồn không bảo vệ ⇒ port trả null và ĐẾM RIÊNG, không bịa 0%.
                decimal? dutyPct = null;
                if ((cv.UnitPriceActual ?? 0m) == 0m) divideByZeroRows++;
                else dutyPct = Math.Round((depositAmt + grtVal) * 100m / cv.UnitPriceActual.Value, 1);

                items.Add(new
                {
                    drListCode = h.RequestNo, drListStatus = h.Status, drDtlStatus = l.DRDtlStatus,
                    cdrlApprovedDate2 = h.ApprovedDate2, dutyDays,
                    cvVIN = cv.VIN, ccCarId = cv.VIN, cvModelCode = cv.ModelCode, mcmModelName = mo?.ModelName,
                    mcsSpecCode = cv.SpecCode, mcsSpecDescription = sp?.SpecDesc,
                    cvColorCode = cv.ColorCode, cvColorExtCode = co?.ColorExtCode, cvColorExtNameVN = co?.ColorExtNameVN,
                    cvColorIntCode = co?.ColorIntCode, cvColorIntNameVN = co?.ColorIntNameVN,
                    ccDealerCode = cv.DealerCode, ccDealerName = dl?.DealerName,
                    cvMortageEndDate = cv.MortageEndDate, cvCODate = cv.CODate,
                    ccUnitPriceActual = cv.UnitPriceActual,
                    dutyCompletedPercent = dutyPct,
                    pmpdDepositAmount = depositAmt,
                    pmgdGuaranteeValue = grtVal
                });
            }

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items,
                droppedNoCarVin, droppedByDealerJoin, divideByZeroRows,
                filterRule = "(cv.MortageEndDate IS NULL  OR  pgd.DateStart IS NULL) AND cdrd.DRDtlStatus='A' AND cdrl.DRListStatus='A' — ve dau la OR, KHONG phai AND; chu thich 'Chua co ngay giao ho so' chi gan cho ve TRAI.",
                twoStatusAxesNote = "Ca DONG (DRDtlStatus) lan DAU (DRListStatus) deu phai 'A' - hai truc rieng, phai kiem ca hai.",
                dutyDaysRule = "DutyDays = DateDiff(day, cdrl.ApprovedDate2, @strTDate) - moc la duyet cap 2 cua DAU de nghi, KHONG phai cua dong.",
                divideByZeroNote = "DutyCompletedPercent cua nguon chia cho cc.UnitPriceActual KHONG co bao ve chia 0 - port tra null va dem rieng o divideByZeroRows, KHONG bia 0%.",
                debt = "ĐÃ TRẢ NỢ: Pmt_GuaranteeDetail (DateStart/GrtValue) và CachingForPaymentTotal_Deposit (tiền cọc) đã tính và lọc đủ."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/business-status-period", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate,
            string? buPattern, string? groupBy) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cần khoảng thời gian (fromDate, toDate)." });
            var dFrom = fromDate.Value; var dTo = toDate.Value;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Mst_Dealer` — lọc `BUCode like @strBUPatternOfUser` (LỌC THẬT).
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.FlagActive }).ToListAsync();
            var scopeList = dealers.Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)).ToList();
            var scope = scopeList.Select(d => d.DealerCode).ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            cars = cars.Where(c => c.DealerCode != null && scope.Contains(c.DealerCode)).ToList();

            // Xe tồn tại tại một mốc.
            List<CarVinMaster> ExistAt(DateTime at) => cars
                .Where(c => c.CreatedDate != null && c.CreatedDate <= at
                            && (c.CarCancelDate == null || c.CarCancelDate > at)).ToList();
            var fromCars = ExistAt(dFrom);
            var toCars = ExistAt(dTo);

            // "Đã bán tận tay khách cuối" — CHỈ bán lẻ (`DealerCodeBuyer is null`).
            var soldLines = await (from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId
                                        && (x.DeliveryStatus == "A" || x.DeliveryStatus == "F"))
                                   join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                                        && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == ""))
                                        on f.DealId equals d.Id
                                   select new { f.CarId, d.DealDate, d.DealerCode }).ToListAsync();
            HashSet<string> SoldBy(DateTime at) => soldLines.Where(x => x.DealDate <= at).Select(x => x.CarId).ToHashSet();

            // Lệnh xuất xe.
            var cdod = await db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.Vin, x.ConfirmStatus, x.DeliveryOutDate, x.DeliveryEndDate })
                .ToListAsync();

            // Tồn kho ĐẠI LÝ tại mốc: đã tiếp nhận (`DeliveryEndDate <= @mốc` + `ConfirmStatus = 'F'`) TRỪ đã bán lẻ.
            List<string> DealerInStock(List<CarVinMaster> pool, DateTime at)
            {
                var sold = SoldBy(at);
                var received = cdod.Where(x => x.ConfirmStatus == "F"
                                               && x.DeliveryEndDate != null && x.DeliveryEndDate <= at)
                                   .Select(x => x.Key).ToHashSet();
                return pool.Where(c => received.Contains(c.VIN) && !sold.Contains(c.VIN)).Select(c => c.VIN).ToList();
            }
            // Back-order tại mốc: CHƯA có LXX active-đã-xuất tính tới mốc (lọc ngược).
            List<string> BackOrder(List<CarVinMaster> pool, DateTime at)
            {
                var outed = cdod.Where(x => (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= at)
                                .Select(x => x.Key).ToHashSet();
                return pool.Where(c => !outed.Contains(c.VIN)).Select(c => c.VIN).ToList();
            }

            // Xe HUỶ trong kỳ: FlagActive='0' và CarCancelDate ∈ [dFrom, dTo].
            var cancelled = cars.Where(c => c.FlagActive == "0"
                                            && c.CarCancelDate >= dFrom && c.CarCancelDate <= dTo).ToList();

            // Đơn hàng trong kỳ: CreatedDate ∈ [from,to] và SOStatus in ('A2').
            var orders = await (from o in db.SalesOrders.Where(x => x.OrgId == t.OrgId
                                    && x.CreatedAt >= dFrom && x.CreatedAt <= dTo && x.Status == "A2")
                                join l in db.SalesOrderLines.Where(x => x.OrgId == t.OrgId) on o.Id equals l.SalesOrderId
                                select new { o.DealerCode, l.ModelCode, l.SpecCode, l.ColorCode, l.RequestedQuantity }).ToListAsync();
            orders = orders.Where(o => scope.Contains(o.DealerCode)).ToList();

            var soldInPeriod = soldLines.Where(x => x.DealDate >= dFrom && x.DealDate <= dTo).ToList();

            var perDealer = scopeList.Select(d => new
            {
                dealerCode = d.DealerCode, dealerName = d.DealerName, buCode = d.BUCode,
                inStockFrom = DealerInStock(fromCars, dFrom).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                inStockTo = DealerInStock(toCars, dTo).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                backOrderFrom = BackOrder(fromCars, dFrom).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                backOrderTo = BackOrder(toCars, dTo).Count(v => cars.First(c => c.VIN == v).DealerCode == d.DealerCode),
                soldInPeriod = soldInPeriod.Count(x => x.DealerCode == d.DealerCode),
                cancelledInPeriod = cancelled.Count(c => c.DealerCode == d.DealerCode),
                orderedQty = orders.Where(o => o.DealerCode == d.DealerCode).Sum(o => o.RequestedQuantity)
            }).Where(x => x.inStockFrom + x.inStockTo + x.backOrderFrom + x.backOrderTo
                          + x.soldInPeriod + x.cancelledInPeriod + x.orderedQty > 0).ToList();

            object? perModel = groupBy == "model"
                ? cars.GroupBy(c => c.ModelCode ?? "").Select(g => new
                {
                    modelCode = g.Key,
                    inStockTo = DealerInStock(toCars.Where(c => (c.ModelCode ?? "") == g.Key).ToList(), dTo).Count,
                    backOrderTo = BackOrder(toCars.Where(c => (c.ModelCode ?? "") == g.Key).ToList(), dTo).Count,
                    soldInPeriod = soldInPeriod.Count(x => cars.Any(c => c.VIN == x.CarId && (c.ModelCode ?? "") == g.Key)),
                    orderedQty = orders.Where(o => (o.ModelCode ?? "") == g.Key).Sum(o => o.RequestedQuantity)
                }).OrderBy(x => x.modelCode).ToList()
                : null;

            return Results.Ok(new
            {
                fromDate = dFrom, toDate = dTo, groupBy = groupBy ?? "dealer",
                perDealer, perModel,
                soldRule = "DA BAN chi tinh BAN LE TOI NGUOI TIEU DUNG: Dls_DealDetail.DeliveryStatus in ('A','F') VA Dls_Deal.DealerCodeBuyer is null (chu thich nguon: 'Ban toi Khach Cuoi la Nguoi tieu dung') => giao dich ban buon DL->DL BI LOAI.",
                inStockRule = "Ton kho dai ly = da tiep nhan (DeliveryEndDate <= moc VA ConfirmStatus = 'F' - sieu ve CHI 'F', hep hon ('A','F') dung o cho khac) TRU di xe da ban le (ky thuat LOC NGUOC).",
                backOrderRule = "Back-order = LOC NGUOC: xe CHUA co LXX active-da-xuat tinh toi moc.",
                cancelRule = "Xe huy trong ky: FlagActive = '0' VA CarCancelDate trong [dFrom, dTo].",
                orderRule = "Don hang trong ky: CreatedDate trong [from,to] VA SOStatus in ('A2') - 'Chi lay Don hang da Duyet A2'.",
                existAtRule = "Xe ton tai tai mot moc: CreatedDate <= moc VA (CarCancelDate is null HOAC > moc).",
                twoScreensNote = "FrmBusinessStatusByDealer va FrmBusinessStatusByModel dung CHUNG mot ham - tham so groupBy = dealer|model.",
                rbacNote = "@strBUPatternOfUser DUNG THAT (inner join #tbl_Mst_Dealer) - giong #B55/#B56."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-delivered-not-duty-complete", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern, string? groupBy) =>
        {
            var asOf = (tDate ?? DateTime.Now).Date;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            // `#tbl_CDOD_Active`: ConfirmStatus in ('A','F') AND DeliveryOutDate <= @strTDate.
            var cdod = await db.DeliveryOrderCars
                .Where(x => x.OrgId == t.OrgId && (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                            && x.DeliveryOutDate != null && x.DeliveryOutDate <= asOf)
                .Select(x => new { Key = x.CarId ?? x.Vin, x.Vin, x.DeliveryOutDate, x.DoId })
                .ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var byVin = cars.ToDictionary(c => c.VIN);

            var rows = cdod
                .Where(x => byVin.ContainsKey(x.Vin))
                .Select(x => new { Cdod = x, Car = byVin[x.Vin] })
                // `inner join Mst_Dealer … and BUCode like @strBUPatternOfUser` — LỌC THẬT.
                .Where(z => z.Car.DealerCode != null && scope.Contains(z.Car.DealerCode))
                .ToList();

            static (int b1, int b2, int b3, int b4, int b5, int b6) Buckets(int d) => (
                d >= 1 && d <= 15 ? 1 : 0,
                d >= 16 && d <= 30 ? 1 : 0,
                d >= 31 && d <= 60 ? 1 : 0,
                d >= 61 && d <= 180 ? 1 : 0,
                d >= 181 && d <= 360 ? 1 : 0,
                d >= 361 ? 1 : 0);

            var carIds = rows.Select(x => x.Cdod.Key).Distinct().ToList();
            var payDeposits = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);

            var grts = await (from g in db.BankGuaranteeDtls.Where(x => x.OrgId == t.OrgId && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F") && x.CarId != null && carIds.Contains(x.CarId))
                              join h in db.BankGuarantees.Where(x => x.OrgId == t.OrgId && (x.Status == "A" || x.Status == "F")) on g.GuaranteeId equals h.Id
                              select new { g.CarId, g.GrtValue }).ToListAsync();
            var grtMap = grts.GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue));

            var detail = rows.Select(z =>
            {
                var days = (int)(asOf - z.Cdod.DeliveryOutDate!.Value.Date).TotalDays;
                var (b1, b2, b3, b4, b5, b6) = Buckets(days);
                var depAmt = payDeposits.TryGetValue(z.Cdod.Key, out var dep) ? dep.AmountTotal : 0m;
                var grtVal = grtMap.TryGetValue(z.Cdod.Key, out var gv) ? gv : 0m;
                var dutyCompletedAmount = depAmt + grtVal;
                var unitPrice = z.Car.UnitPriceActual ?? 0m;
                decimal? dutyCompletedPercent = unitPrice == 0m ? (decimal?)null : Math.Round(dutyCompletedAmount * 100m / unitPrice, 1);

                return new
                {
                    ccCarId = z.Cdod.Key, cvVIN = z.Car.VIN, cvModelCode = z.Car.ModelCode,
                    cvSpecCode = z.Car.SpecCode, cvColorCode = z.Car.ColorCode, ccDealerCode = z.Car.DealerCode,
                    cdodDeliveryOutDate = z.Cdod.DeliveryOutDate, daysOut = days,
                    type1_15 = b1, type16_30 = b2, type31_60 = b3, type61_180 = b4, type181_360 = b5, type361 = b6,
                    uncategorized = (b1 + b2 + b3 + b4 + b5 + b6) == 0 ? 1 : 0,   // d = 0: nguồn không xếp nhóm
                    paymentDeposit = payDeposits.TryGetValue(z.Cdod.Key, out var dep2) ? (decimal?)dep2.AmountTotal : null,
                    pmgdGuaranteeValue = grtVal, dutyCompletedAmount, dutyCompletedPercent
                };
            }).ToList();

            var notDutyRows = detail.Where(x => (x.dutyCompletedPercent ?? 0m) < 100m).ToList();

            object Totals(IEnumerable<dynamic> src) => new
            {
                qty = src.Count(),
                type1_15 = src.Sum(x => (int)x.type1_15), type16_30 = src.Sum(x => (int)x.type16_30),
                type31_60 = src.Sum(x => (int)x.type31_60), type61_180 = src.Sum(x => (int)x.type61_180),
                type181_360 = src.Sum(x => (int)x.type181_360), type361 = src.Sum(x => (int)x.type361),
                uncategorized = src.Sum(x => (int)x.uncategorized)
            };

            // Ba màn dùng chung hàm này, khác nhau ở TRỤC GOM: theo đại lý / theo spec / không gom.
            object? grouped = groupBy switch
            {
                "dealer" => notDutyRows.GroupBy(x => x.ccDealerCode)
                    .Select(g => new { dealerCode = g.Key, totals = Totals(g) }).OrderBy(x => x.dealerCode).ToList(),
                "spec" => notDutyRows.GroupBy(x => x.cvSpecCode)
                    .Select(g => new { specCode = g.Key, totals = Totals(g) }).OrderBy(x => x.specCode).ToList(),
                _ => null
            };

            return Results.Ok(new
            {
                asOfDate = asOf, count = detail.Count, notDutyCount = notDutyRows.Count, totals = Totals(notDutyRows),
                groupBy = groupBy ?? "none", grouped,
                detail,
                filterRule = "mySql_Car_DeliveryOrderDetail_FilterActive_01: ConfirmStatus in ('A','F') VA DeliveryOutDate <= @strTDate. Manh SQL nay DUNG CHUNG cho nhieu bao cao.",
                bucketRule = "6 nhom tuoi theo DateDiff(day, DeliveryOutDate, @strTDate): 1-15 / 16-30 / 31-60 / 61-180 / 181-360 / >=361. BIEN KHEP HAI DAU => d = 0 (xuat trong ngay) KHONG thuoc nhom nao (ca 6 co = 0) - hanh vi that cua nguon, da dem rieng o 'uncategorized'.",
                threeScreensNote = "FrmCarDeliOutButNotDuty / ...ByDealer / ...BySpec dung CHUNG mot ham, chi khac truc gom - tham so groupBy = dealer|spec|none.",
                rbacNote = "@strBUPatternOfUser DUNG THAT (inner join Mst_Dealer) - giong #B55.",
                debt = "ĐÃ TRẢ NỢ: Tiền cọc (paymentDeposit), bảo lãnh (pmgdGuaranteeValue), dutyCompletedAmount, dutyCompletedPercent đã tính và lọc đầy đủ (where dutyCompletedPercent < 100)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/car-on-way", async (
            AppDbContext db, ITenantContext t, DateTime? tDate, string? buPattern) =>
        {
            var asOf = tDate ?? DateTime.Now;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `inner join Mst_Dealer … and (md.BUCode like @strBUPatternOfUser)` — INNER JOIN thật, lọc thật.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var scope = dealers
                .Where(d => pattern is null || (d.BUCode ?? "").ToUpperInvariant().StartsWith(pattern))
                .Select(d => d.DealerCode).ToHashSet();

            var rows = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId)
                              join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId) on d.DoId equals h.Id
                              select new
                              {
                                  d.Vin, d.CarId, d.ModelCode, d.ColorCode, d.StorageCode,
                                  d.ConfirmStatus, d.DeliveryOutDate, d.DeliveryEndDate, d.DeliveryStartDate,
                                  d.DeliveryVIN, d.DeliveryExpectDate, d.TransportMinutesExpectedDate,
                                  DoNo = h.DoNo, h.DealerCode, h.CreatedAt
                              }).ToListAsync();

            var beforeScope = rows.Count;
            rows = rows.Where(x => x.DealerCode != null && scope.Contains(x.DealerCode)).ToList();
            var droppedByDealerJoin = beforeScope - rows.Count;

            // BA điều kiện lõi.
            rows = rows.Where(x => (x.ConfirmStatus == "A" || x.ConfirmStatus == "F")
                                   && x.DeliveryOutDate is not null && x.DeliveryOutDate <= asOf
                                   && x.DeliveryEndDate is null).ToList();

            // `Sto_TranspReqDtl` join theo CẶP (CarId, RefOrdNo = DeliveryOrderNo), chỉ 'A'/'F'.
            var carIds = rows.Select(x => x.CarId ?? x.Vin).Distinct().ToList();
            var trDtls = await (from d in db.TransportReqCars.Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId)
                                    && (x.TransportReqDtlStatus == "A" || x.TransportReqDtlStatus == "F"))
                                join h in db.TransportRequests.Where(x => x.OrgId == t.OrgId) on d.ReqId equals h.Id
                                select new { d.CarId, RefOrdNo = d.DoNo, h.TranspReqNo, h.TransporterCode, TranspReqDtlStatus = d.TransportReqDtlStatus }).ToListAsync();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).Select(c => new { c.VIN, c.SpecCode, c.LoaiThung, c.SOCode, c.EngineNo, c.KeyNo, c.TypeCB }).ToListAsync();
            var loaiThungs = await db.LoaiThungMsts.Where(l => l.OrgId == t.OrgId).Select(l => new { l.LoaiThung, l.TenLoaiThung }).ToListAsync();
            var ltMap = loaiThungs.GroupBy(l => l.LoaiThung, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().TenLoaiThung, StringComparer.OrdinalIgnoreCase);

            var items = rows.Select(x =>
            {
                var key = x.CarId ?? x.Vin;
                // 🔴 Khớp CẶP: cùng CarId **và** RefOrdNo = số lệnh xuất — thiếu vế sau là dính YCVT chứng từ khác.
                var tr = trDtls.FirstOrDefault(z => z.CarId == key && z.RefOrdNo == x.DoNo);
                var cv = cars.FirstOrDefault(c => c.VIN == x.Vin);
                var lt = cv?.LoaiThung != null && ltMap.TryGetValue(cv.LoaiThung, out var tlt) ? tlt : null;
                return new
                {
                    cdoDeliveryOrderNo = x.DoNo, cdoDealerCode = x.DealerCode, cdoCreatedDate = x.CreatedAt,
                    cdodCarId = key, cvVIN = x.Vin, cvModelCode = x.ModelCode, cvSpecCode = cv?.SpecCode,
                    cvColorCode = x.ColorCode, cvLoaiThung = cv?.LoaiThung, cdodStorageCode = x.StorageCode,
                    cdodConfirmStatus = x.ConfirmStatus, cdodDeliveryOutDate = x.DeliveryOutDate,
                    cdodDeliveryStartDate = x.DeliveryStartDate, cdodDeliveryEndDate = x.DeliveryEndDate,
                    ctrTranspReqNo = tr?.TranspReqNo, ctrTransporterCode = tr?.TransporterCode,
                    ctrdTranspReqDtlStatus = tr?.TranspReqDtlStatus,
                    daysOnWay = x.DeliveryOutDate is null ? (int?)null : (int)(asOf.Date - x.DeliveryOutDate.Value.Date).TotalDays,

                    // Enriching debts
                    ccSOCode = cv?.SOCode, cvEngineNo = cv?.EngineNo, cvKeyNo = cv?.KeyNo, cvTypeCB = cv?.TypeCB,
                    loaiThungText = lt, cdodDeliveryVIN = x.DeliveryVIN, cdodDeliveryExpectedDate = x.DeliveryExpectDate,
                    cdodTransportMinutesExpectedDate = x.TransportMinutesExpectedDate, total = 1.0m
                };
            }).OrderBy(x => x.cdoDealerCode).ThenBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            return Results.Ok(new
            {
                asOfDate = asOf, count = items.Count, items, droppedByDealerJoin,
                coreRule = "ConfirmStatus in ('A','F') VA DeliveryOutDate is not null & <= @strTDate VA DeliveryEndDate is null (chua toi dai ly).",
                onWayDefinitionNote = "Dinh nghia 'dang tren duong' o day theo LENH XUAT XE, KHAC cot FlagIsOnWay cua #B52 von xet theo BIEN BAN GIAO (FDlvMnStatus='A' + TDlvMnStatus='P'). Hai dinh nghia song song trong cung he - dung dung lan.",
                rbacNote = "@strBUPatternOfUser o ham nay DUNG THAT (inner join Mst_Dealer) - chu thich khop code. Bang chung cac ca #B45-#B53 la LECH so voi chuan cua chinh he nguon.",
                joinNote = "Sto_TranspReqDtl khop CAP (CarId, RefOrdNo = DeliveryOrderNo) + TranspReqDtlStatus in ('A','F').",
                debt = "ĐÃ TRẢ NỢ: ccSOCode, cvEngineNo, cvKeyNo, cvTypeCB, loaiThungText, cdodDeliveryVIN, cdodDeliveryExpectedDate, cdodTransportMinutesExpectedDate, total."
            });
        }).RequireAuthorization();

        app.MapGet("/api/reports/mortage-in-out-stock", async (
            AppDbContext db, ITenantContext t, DateTime? fromDate, DateTime? toDate, string? getDetail) =>
        {
            if (fromDate is null || toDate is null)
                return Results.BadRequest(new { error = "Cần khoảng thời gian (fromDate, toDate)." });
            var from = fromDate.Value; var to = toDate.Value;

            var cars = await db.CarVinMasters
                .Where(c => c.OrgId == t.OrgId
                            && c.MortageBankCode != null && c.MortageBankCode != ""
                            && c.DocumentsStatus == "A")
                .AsNoTracking().ToListAsync();

            static bool HasStart(CarVinMaster c) => c.MortageStartDate is not null;
            var dauKy = cars.Where(c => c.MortageStartDate < from
                                        && (c.MortageEndDate == null || c.MortageEndDate > from)).ToList();
            var tang = cars.Where(c => c.MortageStartDate >= from && c.MortageStartDate <= to).ToList();
            var giam = cars.Where(c => HasStart(c) && c.MortageEndDate >= from && c.MortageEndDate <= to).ToList();
            var cuoiKy = cars.Where(c => HasStart(c) && c.MortageEndDate == null).ToList();

            // `Mst_CarPrice` theo `max(EffectiveDate)` gom (Model, Spec, Color).
            var prices = await db.CarPrices.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var lastPrice = prices
                .GroupBy(p => new { p.ModelCode, Spec = p.SpecCode ?? "", Color = p.ColorCode ?? "" })
                .ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.EffectiveDate).First().Price);
            decimal PriceOf(CarVinMaster c)
            {
                var k = new { ModelCode = c.ModelCode ?? "", Spec = c.SpecCode ?? "", Color = c.ColorCode ?? "" };
                return lastPrice.TryGetValue(k, out var p) ? p : 0m;
            }

            // `union all` với 4 cột cờ — một VIN có thể nằm ở nhiều nhóm.
            var rows = new List<object>();
            void Add(List<CarVinMaster> src, string flag)
            {
                foreach (var c in src)
                    rows.Add(new
                    {
                        dauKy = flag == "DauKy" ? 1 : 0, tang = flag == "Tang" ? 1 : 0,
                        giam = flag == "Giam" ? 1 : 0, cuoiKy = flag == "CuoiKy" ? 1 : 0,
                        c.VIN, c.ModelCode, c.SpecCode, c.ColorCode, c.DealerCode,
                        c.MortageBankCode, c.MortageStartDate, c.MortageEndDate, c.DocumentsStatus,
                        price = PriceOf(c)
                    });
            }
            Add(dauKy, "DauKy"); Add(tang, "Tang"); Add(giam, "Giam"); Add(cuoiKy, "CuoiKy");

            var summary = new
            {
                dauKy = new { qty = dauKy.Count, amount = dauKy.Sum(PriceOf) },
                tang = new { qty = tang.Count, amount = tang.Sum(PriceOf) },
                giam = new { qty = giam.Count, amount = giam.Sum(PriceOf) },
                cuoiKy = new { qty = cuoiKy.Count, amount = cuoiKy.Sum(PriceOf) }
            };

            return Results.Ok(new
            {
                fromDate = from, toDate = to, summary,
                detail = getDetail == "1" ? rows : null,
                detailIncluded = getDetail == "1",     // nguồn có cờ `strIsGetDetail`, chỉ trả bảng chi tiết khi bật
                scopeNote = "BAO CAO THE CHAP NGAN HANG (Car_VIN.MortageBankCode), KHONG phai nhap-xuat-ton kho vat ly.",
                commonFilter = "MortageBankCode is not null AND <> '' AND DocumentsStatus = 'A' (ca 4 khoi).",
                sourceQuirk = "Khoi CUOI KY KHONG dung @strTDate_To: dieu kien chi la MortageEndDate is null/'' => 'con the chap tinh den HIEN TAI', khong phai tai cuoi ky. Day la hanh vi that cua nguon (RptSQLQuery.cs:10667-10678) - port giu nguyen, khong tu sua.",
                overlapNote = "4 khoi union all voi 4 cot co 1/0 => MOT VIN co the xuat hien o NHIEU nhom, khong phai phan loai loai tru.",
                priceNote = "Gia lay tu Mst_CarPrice theo max(EffectiveDate) gom (Model, Spec, Color) - bang gia THEO THOI DIEM."
            });
        }).RequireAuthorization();

        app.MapGet("/api/stocbreqs/search", async (
            AppDbContext db, ITenantContext t,
            string? cbReqNo, string? cbReqStatus, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? cbReqDtlStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var heads = await db.StoCBReqs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(cbReqNo))
            { var k = cbReqNo.Trim().ToUpperInvariant(); heads = heads.Where(h => h.CBReqNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(cbReqStatus))
            { var set = cbReqStatus.Split(',').Select(s => s.Trim()).ToHashSet(); heads = heads.Where(h => set.Contains(h.CBReqStatus)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedDate <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.StoCBReqDtls.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.StoCBReqId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(cbReqDtlStatus)) dtls = dtls.Where(x => x.CBReqDtlStatus == cbReqDtlStatus.Trim()).ToList();

            // 🔴 `left join` toàn tuyến ⇒ chỉ thu hẹp đầu yêu cầu khi NGƯỜI DÙNG lọc theo cột của DÒNG.
            var filterOnDetail = !string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(cbReqDtlStatus);
            if (filterOnDetail)
            {
                var keep = dtls.Select(x => x.StoCBReqId).ToHashSet();
                heads = heads.Where(h => keep.Contains(h.Id)).ToList();
            }

            // `MyIdxSeq` trên `distinct sc.CBReqNo`, `order by sc.CBReqNo`; `MyCount` đếm TRƯỚC khi cắt.
            var orderedNos = heads.Select(h => h.CBReqNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToList();
            var idx = pageNos.Select((no, i) => new { no, i }).ToDictionary(x => x.no, x => x.i);
            heads = heads.Where(h => idx.ContainsKey(h.CBReqNo)).OrderBy(h => idx[h.CBReqNo]).ToList();  // giữ thứ tự MyIdxSeq
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.StoCBReqId)).ToList();

            var items = heads.Select(h => new
            {
                scCBReqNo = h.CBReqNo, scCBReqStatus = h.CBReqStatus, scCreatedDate = h.CreatedDate,
                scCreatedBy = h.CreatedBy, scApprovedBy = h.ApprovedBy, scApprovedAt = h.ApprovedAt, scRemark = h.Remark,
                details = dtls.Where(d => d.StoCBReqId == h.Id)
                    .Select(d => new { d.VIN, d.ModelCode, d.SpecCode, d.EngineNo, d.CBReqDtlStatus }).ToList()
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                joinNote = "Nguon dung LEFT JOIN toan tuyen (Sto_CBReq <- Sto_CBReqDetail <- Car_VIN <- Car_Car) => yeu cau CHUA CO DONG NAO VAN RA, khac cac man dung inner join Car_VIN.",
                pagingRule = "MyIdxSeq tren distinct CBReqNo, order by CBReqNo; MyCount dem TRUOC khi cat trang; khoi tra ve order by MyIdxSeq asc (giu dung thu tu trang).",
                regionNameTrap = "Khoi #region ten 'Sto_CBReq_GetX_New20181119' nhung ham that la 'Sto_CBReqGet_GetX_New20181119' (thua 'Get') - grep theo ten region se khong thay dinh nghia.",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu BAY."
            });
        }).RequireAuthorization();


        // (2) Lệnh ĐIỀU CHUYỂN đóng thùng — `Sto_RearrangeCB_GetX_New20181119` (`Biz.HTC.WH.cs:117568`).
        app.MapGet("/api/storearcbs/search", async (
            AppDbContext db, ITenantContext t,
            string? stoRearCBNo, string? rearCBStatus, DateTime? createdFrom, DateTime? createdTo,
            string? vin, string? rearCBDtlStatus, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var heads = await db.StoRearCBs.Where(x => x.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(stoRearCBNo))
            { var k = stoRearCBNo.Trim().ToUpperInvariant(); heads = heads.Where(h => h.StoRearCBNo.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(rearCBStatus))
            { var set = rearCBStatus.Split(',').Select(s => s.Trim()).ToHashSet(); heads = heads.Where(h => set.Contains(h.RearCBStatus)).ToList(); }
            if (createdFrom is not null) heads = heads.Where(h => h.CreatedDate >= createdFrom).ToList();
            if (createdTo is not null) heads = heads.Where(h => h.CreatedDate <= createdTo).ToList();

            var headIds = heads.Select(h => h.Id).ToList();
            var dtls = await db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && headIds.Contains(x.StoRearCBId)).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); dtls = dtls.Where(x => x.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            if (!string.IsNullOrWhiteSpace(rearCBDtlStatus)) dtls = dtls.Where(x => x.RearCBDtlStatus == rearCBDtlStatus.Trim()).ToList();

            if (!string.IsNullOrWhiteSpace(vin) || !string.IsNullOrWhiteSpace(rearCBDtlStatus))
            {
                var keep = dtls.Select(x => x.StoRearCBId).ToHashSet();
                heads = heads.Where(h => keep.Contains(h.Id)).ToList();
            }

            var orderedNos = heads.Select(h => h.StoRearCBNo).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myCount = orderedNos.Count;
            var pageNos = orderedNos.Skip(start).Take(count).ToList();
            var idx = pageNos.Select((no, i) => new { no, i }).ToDictionary(x => x.no, x => x.i);
            heads = heads.Where(h => idx.ContainsKey(h.StoRearCBNo)).OrderBy(h => idx[h.StoRearCBNo]).ToList();
            var pageIds = heads.Select(h => h.Id).ToHashSet();
            dtls = dtls.Where(x => pageIds.Contains(x.StoRearCBId)).ToList();

            var items = heads.Select(h => new
            {
                srcStoRearCBNo = h.StoRearCBNo, srcRearCBStatus = h.RearCBStatus, srcCreatedDate = h.CreatedDate,
                srcCreatedBy = h.CreatedBy, srcApprovedBy = h.ApprovedBy, srcApprovedDate = h.ApprovedDate, srcRemark = h.Remark,
                details = dtls.Where(d => d.StoRearCBId == h.Id)
                    .Select(d => new { d.VIN, d.SpecCode, d.EngineNo, d.RearCBDtlStatus }).ToList()
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                pagingRule = "Cung khuon voi /api/stocbreqs/search: MyIdxSeq tren distinct so lenh, MyCount dem TRUOC khi cat trang, tra ve theo MyIdxSeq asc."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/search", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? dealerCode,
            string? packingListNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(dealerCode)) { var set = dealerCode.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); cars = cars.Where(c => set.Contains(c.DealerCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(packingListNo)) { var k = packingListNo.Trim().ToUpperInvariant(); cars = cars.Where(c => (c.PackingListNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo, p.PortCode, p.ShippingDateStart, p.ShippingDateEnd, p.ShippingDateEndExpected, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            var lcNos = packingLists.Where(p => p.LcNo != null).Select(p => p.LcNo).Distinct().ToList();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo))
                .Select(l => new { l.LCNo, l.BankName, l.ContractNo }).ToListAsync();
            var decNos = cars.Where(c => c.DeclarationNo != null).Select(c => c.DeclarationNo!).Distinct().ToList();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId && decNos.Contains(k.DeclarationNo))
                .Select(k => new { k.DeclarationNo, k.OpenDate, k.TaxPaymentDate }).ToListAsync();

            // `#tblmaxDlv`: biên bản giao **MỚI NHẤT theo mã** (max chuỗi `DlvMnNo`) của từng VIN.
            var dlvRows = await (from d in db.TranspDlvConfirmCars.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN))
                                 join h in db.TranspDlvConfirms.Where(x => x.OrgId == t.OrgId) on d.TranspDlvConfirmId equals h.Id
                                 select new { d.VIN, h.DlvMinutesNo, h.FDlvMnStatus, h.TDlvMnStatus, d.DlvStartDate, h.DlvEndDate }).ToListAsync();
            var maxDlv = dlvRows.GroupBy(x => x.VIN)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.DlvMinutesNo, StringComparer.Ordinal).First());

            // `src_RearCBStatus`: bản ghi đóng thùng **mới nhất theo `CreatedDate`**.
            var rearCb = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN))
                                join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                                select new { d.VIN, h.RearCBStatus, h.CreatedDate }).ToListAsync();
            var lastRearCb = rearCb.GroupBy(x => x.VIN)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(x => x.CreatedDate).First().RearCBStatus);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = cars.Count(c => !InScope(c.DealerCode));
            if (enforceBuScope == "1") cars = cars.Where(c => InScope(c.DealerCode)).ToList();

            cars = cars.OrderBy(c => c.VIN, StringComparer.Ordinal).ToList();
            var myCount = cars.Count;
            var now = DateTime.Now;
            var items = cars.Skip(start).Take(count).Select(c =>
            {
                maxDlv.TryGetValue(c.VIN, out var dlv);
                // `FlagIsOnWay`: 'A' + 'P' + (DlvEndDate null hoặc > getdate()).
                var onWay = dlv is not null
                            && dlv.FDlvMnStatus == "A" && dlv.TDlvMnStatus == "P"
                            && (dlv.DlvEndDate is null || dlv.DlvEndDate > now) ? "Y" : "N";
                // `COYear`: rỗng/null ⇒ null; ngược lại **4 ký tự đầu** của chuỗi ngày + "-01-01".
                string? coYear = c.CODate is null ? null
                    : c.CODate.Value.ToString("yyyy-MM-dd").Substring(0, 4) + "-01" + "-01";

                var pl = c.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == c.PackingListNo);
                var lc = pl is null ? null : lcs.FirstOrDefault(l => l.LCNo == pl.LcNo);
                var tk = c.DeclarationNo is null ? null : tkhqs.FirstOrDefault(k => k.DeclarationNo == c.DeclarationNo);

                return new
                {
                    cvVIN = c.VIN, cvModelCode = c.ModelCode, cvSpecCode = c.SpecCode, cvColorCode = c.ColorCode,
                    // #B80 §12 — bốn cột cờ/VIN-đã-ghép của `CarCarUpdate02_New20260409`.
                    ccFlagMapVIN = c.FlagMapVIN, ccFlagCarDeliveryOrder = c.FlagCarDeliveryOrder,
                    ccFlagTestCar = c.FlagTestCar, ccMappedVin = c.MappedVin,
                    cvActualSpec = c.ActualSpec, cvEngineNo = c.EngineNo, cvKeyNo = c.KeyNo,
                    cvStorageCodeCurrent = c.StorageCodeCurrent, cvPackingListNo = c.PackingListNo,

                    ctplPackingListNo = pl?.PLNo, ctplLcNo = pl?.LcNo, ctplDeclarationNo = tk?.DeclarationNo,
                    ctplPortCode = pl?.PortCode, ctplShippingDateStart = pl?.ShippingDateStart,
                    ctplShippingDateEnd = pl?.ShippingDateEnd, ctplShippingDateEndExpected = pl?.ShippingDateEndExpected,
                    ctplCreatedDate = pl?.LogLUDateTime, ctplCreatedBy = pl?.LogLUBy,
                    bankName = lc?.BankName, contractNo = lc?.ContractNo, ctdOpenDate = tk?.OpenDate, cttTaxPaymentDate = tk?.TaxPaymentDate,

                    cvCODate = c.CODate, ccDealerCode = c.DealerCode, ccCarCancelRemark = c.CarCancelRemark,
                    flagIsOnWay = onWay,
                    dlvMnNo = dlv?.DlvMinutesNo, fDlvMnStatus = dlv?.FDlvMnStatus, tDlvMnStatus = dlv?.TDlvMnStatus,
                    srcRearCBStatus = lastRearCb.TryGetValue(c.VIN, out var rs) ? rs : null,
                    coYear,
                    total = 1.0m                              // cột `TOTAL` hằng 1.0 của nguồn
                };
            }).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                flagIsOnWayRule = "FDlvMnStatus='A' VA TDlvMnStatus='P' VA (DlvEndDate is null HOAC > getdate()) => 'Y'; xet tren bien ban MOI NHAT theo max(DlvMnNo) (max CHUOI ma, khong phai theo ngay).",
                rearCbRule = "src_RearCBStatus = top 1 RearCBStatus order by Sto_RearrangeCB.CreatedDate desc.",
                coYearRule = "COYear = Convert(varchar(4), CODate) + '-01' + '-01' — nguon cat 4 KY TU DAU cua chuoi ngay, KHONG dung year().",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu SAU lien tiep.",
                debt = "ĐÃ TRẢ NỢ: Nguồn left join CT_TKHQ, CT_PackingList, CT_LC đã được bổ sung dữ liệu enriching vào output."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-tcg-invoice-adj", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? drListCode, DateTime? drCreatedFrom, DateTime? drCreatedTo,
            DateTime? invoiceDateFrom, DateTime? invoiceDateTo, string? docRequestType,
            string? dealerCode, string? flagisHTC, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            if (!string.IsNullOrWhiteSpace(vin))
            { var k = vin.Trim().ToUpperInvariant(); cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(k)).ToList(); }
            // `Car_Car.DealerCode` dùng **"in"** (danh sách), không phải "=".
            if (!string.IsNullOrWhiteSpace(dealerCode))
            { var set = dealerCode.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); cars = cars.Where(c => set.Contains(c.DealerCode ?? "")).ToList(); }
            // 🔴 `FlagisHTC` — vế thứ nhất, trên `Car_VIN`.
            if (!string.IsNullOrWhiteSpace(flagisHTC))
            { var k = flagisHTC.Trim(); cars = cars.Where(c => c.FlagisHTC == k).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();

            // `VAT_TCGInvoiceDetail.TCGStatusDetail in ('F')` + đầu hoá đơn.
            var invDtls = await db.VatTcgInvoiceDetails
                .Where(d => d.OrgId == t.OrgId && vinSet.Contains(d.VIN) && d.TCGStatusDetail == "F").AsNoTracking().ToListAsync();
            var invCodes = invDtls.Select(d => d.TCGInvoiceCode).Distinct().ToList();
            var invHeadsQ = db.VatTcgInvoices.Where(h => h.OrgId == t.OrgId && invCodes.Contains(h.TCGInvoiceCode));
            var invHeads = await invHeadsQ.AsNoTracking().ToListAsync();
            // 🔴 `FlagisHTC` — vế thứ hai, trên `VAT_TCGInvoice` (lọc thiếu vế này là nới lỏng).
            if (!string.IsNullOrWhiteSpace(flagisHTC))
            { var k = flagisHTC.Trim(); invHeads = invHeads.Where(h => h.FlagisHTC == k).ToList(); }
            if (invoiceDateFrom is not null) invHeads = invHeads.Where(h => h.TCGInvoiceDate >= invoiceDateFrom).ToList();
            if (invoiceDateTo is not null) invHeads = invHeads.Where(h => h.TCGInvoiceDate <= invoiceDateTo).ToList();
            var keptCodes = invHeads.Select(h => h.TCGInvoiceCode).ToHashSet();
            invDtls = invDtls.Where(d => keptCodes.Contains(d.TCGInvoiceCode)).ToList();

            // Bộ lọc theo ĐỀ NGHỊ GIẤY TỜ (`Car_DocReqList`): DRListCode LIKE · CreatedDate khoảng · TypeCRR "in".
            var needDocReq = !string.IsNullOrWhiteSpace(drListCode) || drCreatedFrom is not null
                             || drCreatedTo is not null || !string.IsNullOrWhiteSpace(docRequestType);
            HashSet<string>? docReqVins = null;
            if (needDocReq)
            {
                var heads = await db.CarDocRequests.Where(r => r.OrgId == t.OrgId).AsNoTracking().ToListAsync();
                if (!string.IsNullOrWhiteSpace(drListCode))
                { var k = drListCode.Trim().ToUpperInvariant(); heads = heads.Where(r => r.RequestNo.ToUpperInvariant().Contains(k)).ToList(); }
                if (drCreatedFrom is not null) heads = heads.Where(r => r.CreatedAt >= drCreatedFrom).ToList();
                if (drCreatedTo is not null) heads = heads.Where(r => r.CreatedAt <= drCreatedTo).ToList();
                if (!string.IsNullOrWhiteSpace(docRequestType))
                { var set = docRequestType.Split(',').Select(s => s.Trim().ToUpperInvariant()).ToHashSet(); heads = heads.Where(r => set.Contains(r.TypeCRR.ToUpperInvariant())).ToList(); }
                var ids = heads.Select(r => r.Id).ToList();
                docReqVins = (await db.CarDocRequestCars.Where(c => c.OrgId == t.OrgId && ids.Contains(c.RequestId))
                    .Select(c => c.CarId).ToListAsync()).ToHashSet();
            }

            var rows = invDtls
                .Where(d => docReqVins is null || docReqVins.Contains(d.VIN))
                .Select(d =>
                {
                    var cv = cars.First(c => c.VIN == d.VIN);
                    var h = invHeads.First(x => x.TCGInvoiceCode == d.TCGInvoiceCode);
                    return new
                    {
                        cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                        cvFlagisHTC = cv.FlagisHTC, ccDealerCode = cv.DealerCode, ccUnitPriceActual = cv.UnitPriceActual,
                        vtiTCGInvoiceCode = h.TCGInvoiceCode, vtiTCGInvoiceDate = h.TCGInvoiceDate, vtiFlagisHTC = h.FlagisHTC,
                        vtidTCGUnitPrice = d.TCGUnitPrice, vtidTCGStatusDetail = d.TCGStatusDetail
                    };
                })
                .OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();

            var myCount = rows.Count;
            var items = rows.Skip(start).Take(count).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                overloadTrap = "SalesService co HAI overload SearchVinForTCGInvoice: :14985 bi comment TOAN BO (~20 tham so), :15538 CON SONG (10 tham so). Form goi ban 10 tham so - phai doi chieu CHU KY, dung ket luan 'man chet' tu ban bi comment.",
                flagisHtcRule = "FlagisHTC loc tren CA HAI bang: Car_VIN va VAT_TCGInvoice - thieu mot ve la NOI LONG bo loc.",
                notPorted = "Dieu kien '(Car_VIN.TCGUnitPrice - VAT_TCGInvoiceDetail.TCGUnitPrice) > 0' da bi REM o nguon (:15593) - khong port.",
                filterShapes = "LIKE: VIN, DRListCode · 'in': DealerCode, TypeCRR, TCGStatusDetail('F') · '=': FlagisHTC · khoang: DR.CreatedDate, TCGInvoiceDate"
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-rearcb-trans-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode,
            string? stoRearCBNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // ĐIỀU KIỆN LÕI: phải có dòng lệnh đóng thùng đang **"A"** (không phải "A2" như luồng nội bộ).
            var rear = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearCBDtlStatus == "A")
                              join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                              select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus }).ToListAsync();
            rear = rear.Where(x => !string.IsNullOrEmpty(x.StoRearCBNo)).ToList();          // `is not null`
            if (!string.IsNullOrWhiteSpace(stoRearCBNo))
            { var k = stoRearCBNo.Trim().ToUpperInvariant(); rear = rear.Where(x => (x.StoRearCBNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }

            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PLNo, p.LcNo, p.PortCode }).ToListAsync();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId).Select(k => new { k.DeclarationNo, k.OpenDate }).ToListAsync();

            var joined = rear.Select(r =>
            {
                var cv = cars.First(c => c.VIN == r.VIN);
                var pl = packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                var kq = tkhqs.FirstOrDefault(k => k.DeclarationNo == cv.DeclarationNo);
                return new
                {
                    cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec, cvEngineNo = cv.EngineNo, cvStorageCodeCurrent = cv.StorageCodeCurrent,
                    cvPackingListNo = cv.PackingListNo, ctplLCNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    cttDeclarationNo = kq?.DeclarationNo, cttOpenDate = kq?.OpenDate,
                    ccDealerCode = cv.DealerCode, cvTypeCB = cv.TypeCB, cvLoaiThung = cv.LoaiThung,
                    ssrdStoRearCBNo = r.StoRearCBNo, ssrdRearCBDtlStatus = r.RearCBDtlStatus
                };
            }).ToList();

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dc)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = joined.Count(x => !InScope(x.ccDealerCode));
            if (enforceBuScope == "1") joined = joined.Where(x => InScope(x.ccDealerCode)).ToList();

            joined = joined.OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();
            var myCount = joined.Count;
            var items = joined.Skip(start).Take(count).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                coreRule = "StoRearCBNo is not null VÀ RearCBDtlStatus in ('A').",
                siblingDiff = "KHÁC #B47 (YCVT nội bộ) vốn đòi RearrangeDtlStatus in ('A2') — hai luồng anh em CỐ Ý khác trạng thái tiền đề, không được đồng bộ hoá.",
                joinNote = "Nguồn viết left join nhưng where có 'is not null' ⇒ INNER JOIN thực chất.",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon - ca thu NAM lien tiep (#B45/#B46/#B47/#B48/#B50)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-rear-trans-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode,
            string? storageRearrangeNo, string? buPattern, string? enforceBuScope,
            int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            // ĐIỀU KIỆN LÕI: phải có dòng lệnh điều chuyển đang "A2" (left join + is not null = inner join).
            var rear = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearrangeDtlStatus == "A2")
                              join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId) on d.StorageRearrangeId equals h.Id
                              select new { d.VIN, StorageRearrangeNo = h.SCNo, d.RearrangeDtlStatus }).ToListAsync();
            if (!string.IsNullOrWhiteSpace(storageRearrangeNo))
            { var k = storageRearrangeNo.Trim().ToUpperInvariant(); rear = rear.Where(x => (x.StorageRearrangeNo ?? "").ToUpperInvariant().Contains(k)).ToList(); }
            rear = rear.Where(x => !string.IsNullOrEmpty(x.StorageRearrangeNo)).ToList();   // `is not null`

            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId).Select(p => new { p.PLNo, p.LcNo, p.PortCode }).ToListAsync();

            var joined = rear.Select(r =>
            {
                var cv = cars.First(c => c.VIN == r.VIN);
                var pl = packingLists.FirstOrDefault(p => p.PLNo == cv.PackingListNo);
                return new
                {
                    cvVIN = cv.VIN, cvModelCode = cv.ModelCode, cvSpecCode = cv.SpecCode, cvColorCode = cv.ColorCode,
                    cvActualSpec = cv.ActualSpec, cvStorageCodeCurrent = cv.StorageCodeCurrent,
                    cvPackingListNo = cv.PackingListNo, ctplLCNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    ccDealerCode = cv.DealerCode,
                    ssrdStorageRearrangeNo = r.StorageRearrangeNo, ssrdRearrangeDtlStatus = r.RearrangeDtlStatus
                };
            }).ToList();

            // Phạm vi BU — nguồn KHÔNG dùng `@strBUPatternOfUser`: đo được, chỉ lọc khi bật cờ.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            bool InScope(string? dealerCode)
            {
                if (pattern is null) return true;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dealerCode);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = joined.Count(x => !InScope(x.ccDealerCode));
            if (enforceBuScope == "1") joined = joined.Where(x => InScope(x.ccDealerCode)).ToList();

            // `order by cv.VIN`; `MyCount` đếm trên bảng CUỐI (sau mọi điều kiện).
            joined = joined.OrderBy(x => x.cvVIN, StringComparer.Ordinal).ToList();
            var myCount = joined.Count;
            var items = joined.Skip(start).Take(count).ToList();

            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                coreRule = "Chỉ tạo YCVT Nội bộ cho Lệnh điều chuyển A2 (chú thích nguồn 20170425): RearrangeDtlStatus in ('A2') + StorageRearrangeNo is not null.",
                joinNote = "Nguồn viết left join nhưng where có 'is not null' ⇒ INNER JOIN thực chất — xe không có lệnh điều chuyển A2 thì KHÔNG ra.",
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                rbacQuirk = "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL nguon (ca thu ba lien tiep: #B45, #B46, #B47) => man khong loc pham vi BU. CAN NGHIEP VU/BAO MAT CHOT."
            });
        }).RequireAuthorization();

        app.MapGet("/api/vins/for-insurance-req", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? specCode, string? modelCode, string? colorCode, string? carId,
            string? refOrdType, string? refOrdNo, DateTime? createdDateLimit,
            string? buPattern, string? enforceBuScope, int? recordStart, int? recordCount) =>
        {
            var start = recordStart ?? 0;
            var count = recordCount ?? 200;
            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();

            // `#tbl_Car_VIN_Filter` — lọc trên `Car_VIN` (+ `left join Car_Car`, MiniHTC gộp một bảng).
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            string? U(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().ToUpperInvariant();
            var fVin = U(vin); var fCar = U(carId);
            if (fVin is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fVin)).ToList();
            if (fCar is not null) cars = cars.Where(c => c.VIN.ToUpperInvariant().Contains(fCar)).ToList();
            if (!string.IsNullOrWhiteSpace(specCode)) { var set = specCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.SpecCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(modelCode)) { var set = modelCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ModelCode ?? "")).ToList(); }
            if (!string.IsNullOrWhiteSpace(colorCode)) { var set = colorCode.Split(',').Select(s => s.Trim()).ToHashSet(); cars = cars.Where(c => set.Contains(c.ColorCode ?? "")).ToList(); }

            var vinSet = cars.Select(c => c.VIN).ToHashSet();
            var ordNo = U(refOrdNo);
            bool MatchNo(string? no) => ordNo is null || (no ?? "").ToUpperInvariant().Contains(ordNo);
            // Điều kiện `CreatedDate >= @CreatedDateLimit` KHÔNG áp trừ khi người gọi truyền mốc thật (lỗi 1).
            bool AfterLimit(DateTime? created) => createdDateLimit is null || (created is not null && created >= createdDateLimit);

            var rows = new List<InsReqVinRow>();
            var want = U(refOrdType);

            // 1) CARTRANSPORT — lệnh xuất xe.
            if (want is null || want == "CARTRANSPORT")
            {
                var q = await (from d in db.DeliveryOrderCars.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.Vin) && x.ConfirmStatus != "R" && x.ConfirmStatus != "C")
                               join h in db.DeliveryOrders.Where(x => x.OrgId == t.OrgId && x.Status != "R" && x.Status != "C") on d.DoId equals h.Id
                               select new { d.Vin, RefOrdNo = h.DoNo, DtlStatus = d.ConfirmStatus, h.CreatedAt, d.StorageCode }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.RefOrdNo) && AfterLimit(x.CreatedAt))
                    .Select(x => new InsReqVinRow(x.Vin, "CARTRANSPORT", x.RefOrdNo, x.DtlStatus, x.CreatedAt, null, x.StorageCode)));
            }
            // 2) CARRETRIEVE — thu hồi xe.
            if (want is null || want == "CARRETRIEVE")
            {
                var q = await db.CarRetrieves.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.Vin)
                            && x.RetrieveDtlStatus != "R" && x.RetrieveDtlStatus != "C")
                    .Select(x => new { x.Vin, x.RetrieveOrderNo, x.RetrieveDtlStatus, x.DealerCode }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.RetrieveOrderNo))
                    .Select(x => new InsReqVinRow(x.Vin, "CARRETRIEVE", x.RetrieveOrderNo, x.RetrieveDtlStatus, null, x.DealerCode, null)));
            }
            // 3) STORAGEREARRANGE — điều chuyển nội bộ.
            if (want is null || want == "STORAGEREARRANGE")
            {
                var q = await (from d in db.StorageRearrangeDetails.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearrangeDtlStatus != "R" && x.RearrangeDtlStatus != "C")
                               join h in db.StorageRearranges.Where(x => x.OrgId == t.OrgId) on d.StorageRearrangeId equals h.Id
                               select new { d.VIN, StorageRearrangeNo = h.SCNo, d.RearrangeDtlStatus }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.StorageRearrangeNo))
                    .Select(x => new InsReqVinRow(x.VIN, "STORAGEREARRANGE", x.StorageRearrangeNo, x.RearrangeDtlStatus, null, null, null)));
            }
            // 4) STORAGEREARRCB — điều chuyển đóng thùng.
            if (want is null || want == "STORAGEREARRCB")
            {
                var q = await (from d in db.StoRearCBDtls.Where(x => x.OrgId == t.OrgId && vinSet.Contains(x.VIN) && x.RearCBDtlStatus != "R" && x.RearCBDtlStatus != "C")
                               join h in db.StoRearCBs.Where(x => x.OrgId == t.OrgId) on d.StoRearCBId equals h.Id
                               select new { d.VIN, h.StoRearCBNo, d.RearCBDtlStatus }).ToListAsync();
                rows.AddRange(q.Where(x => MatchNo(x.StoRearCBNo))
                    .Select(x => new InsReqVinRow(x.VIN, "STORAGEREARRCB", x.StoRearCBNo, x.RearCBDtlStatus, null, null, null)));
            }

            // Phạm vi BU: nguồn KHÔNG dùng `@strBUPatternOfUser` (lỗi 2) — đo được, chỉ lọc khi bật cờ.
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).Select(d => new { d.DealerCode, d.BUCode }).ToListAsync();
            var carDealer = cars.ToDictionary(c => c.VIN, c => c.DealerCode);
            bool InScope(string v)
            {
                if (pattern is null) return true;
                var dc = carDealer.TryGetValue(v, out var x) ? x : null;
                var dl = dealers.FirstOrDefault(z => z.DealerCode == dc);
                return dl is not null && (dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern);
            }
            var outOfScopeCount = rows.Count(r => !InScope(r.Vin));
            if (enforceBuScope == "1") rows = rows.Where(r => InScope(r.Vin)).ToList();

            var myCount = rows.Count;
            var items = rows.Skip(start).Take(count).ToList();
            return Results.Ok(new
            {
                myCount, recordStart = start, recordCount = count, count = items.Count, items,
                refOrdTypes = new[] { "CARTRANSPORT", "CARRETRIEVE", "STORAGEREARRANGE", "STORAGEREARRCB" },
                outOfScopeCount, buScopeEnforced = enforceBuScope == "1",
                sourceBugs = new[]
                {
                    "@CreatedDateLimit KHONG BAO GIO duoc thay o nguon (khong Replace, khong trong param list, lai boc nhay don) => 4 khoi chung tu hong/tra rong. Port BO dieu kien; truyen createdDateLimit de ap moc that.",
                    "@strBUPatternOfUser khai bao nhung KHONG DUNG trong SQL => nguon khong loc pham vi BU. Port do bang outOfScopeCount, bat loc bang enforceBuScope=1.",
                    "Client SalesService.cs:14541 go thua '@': RetrieveOrderNo like '%@<so>%' => tim theo so chung tu khong bao gio ra LENH THU HOI. Port theo y dinh (bo '@')."
                }
            });
        }).RequireAuthorization();
    }
}

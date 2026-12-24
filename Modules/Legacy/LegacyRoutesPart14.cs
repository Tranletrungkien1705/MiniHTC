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
    internal static void MapLegacyPart14(this WebApplication app)
    {
        app.MapPost("/api/carvinmasters/{vin}/billno-mortage", async (
            string vin, CarVinBillNoDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            var v = vin.Trim().ToUpperInvariant();
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật hồ sơ xe." });

            // `myCar_CheckVIN(..., TConst.Flag.Active)`
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == v);
            if (car is null) return Results.NotFound(new { vin = v });

            var newEnd = dto.MortageEndDate;
            // 🔴 `..._InvalidMortageEndDate01` — chú thích nguyên văn của nguồn (`:61881`):
            //    *"Không được sửa ngày hiệu lực từ A về NULL"* ⇒ đang CÓ ngày mà gửi rỗng thì CHẶN.
            if (car.MortageEndDate is not null && newEnd is null)
                return Results.BadRequest(new { error = "Không được sửa ngày hiệu lực (hết thế chấp) từ có giá trị về rỗng.", vin = v, mortageEndDateOld = car.MortageEndDate });
            // `..._InvalidPackingListNo` — xe chưa có packing list thì không cho cập nhật.
            if (string.IsNullOrWhiteSpace(car.PackingListNo))
                return Results.BadRequest(new { error = $"Xe {v} chưa có số packing list — không cập nhật được vận đơn/ngày hết thế chấp." });
            // `..._InvalidMortageEnd02`: có cả hai mốc mà End < Start.
            if (car.MortageStartDate is not null && newEnd is not null && newEnd < car.MortageStartDate)
                return Results.BadRequest(new { error = "Ngày hết thế chấp không được nhỏ hơn ngày bắt đầu thế chấp.", mortageStartDate = car.MortageStartDate, mortageEndDate = newEnd });
            // `..._InvalidMortageEndNull`: KHÔNG có ngày bắt đầu mà lại đặt ngày kết thúc.
            if (car.MortageStartDate is null && newEnd is not null)
                return Results.BadRequest(new { error = "Xe chưa có ngày bắt đầu thế chấp — không đặt được ngày hết thế chấp.", vin = v });

            // `..._InvalidDRDtlStatus`: còn dòng đề nghị giao hồ sơ ở trạng thái **'P' hoặc 'A1'** ⇒ CHẶN.
            var pendingDr = await db.DocReqCars
                .Where(x => x.OrgId == t.OrgId && x.Vin == v && (x.DRDtlStatus == "P" || x.DRDtlStatus == "A1"))
                .Select(x => new { x.DocReqId, x.DRDtlStatus }).FirstOrDefaultAsync();
            if (pendingDr is not null)
                return Results.BadRequest(new { error = $"Xe {v} còn đề nghị giao hồ sơ ở trạng thái {pendingDr.DRDtlStatus} (đề nghị id {pendingDr.DocReqId}) — không cập nhật được.", drDtlStatusChecked = "in (P, A1)" });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var written = new List<string>();
            // Ba cột GHI CÓ ĐIỀU KIỆN — gửi rỗng/null = giữ nguyên.
            if (newEnd is not null) { car.MortageEndDate = newEnd; written.Add("MortageEndDate"); }
            if (!string.IsNullOrWhiteSpace(dto.BillNo)) { car.BillNo = dto.BillNo!.Trim(); written.Add("BillNo"); }
            if (!string.IsNullOrWhiteSpace(dto.HandOverBankCode)) { car.HandOverBankCode = dto.HandOverBankCode!.Trim(); written.Add("HandOverBankCode"); }
            car.LogLUDateTime = now; car.LogLUBy = who; written.Add("LogLUDateTime"); written.Add("LogLUBy");

            // ✅ Side-effect 2/3: `Pmt_GuaranteeDetail.DateWarning` (`Biz.HTC.WH.cs:62253`) — chỉ khi có bảo lãnh khớp.
            var pmgd = await (from gd in db.BankGuaranteeDtls join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                              where gd.OrgId == t.OrgId && g.OrgId == t.OrgId && gd.VIN == v
                                    && g.Status != "R" && g.Status != "C"
                              select new { gd, g.TermWarning }).FirstOrDefaultAsync();
            if (pmgd is not null && pmgd.gd.DateExpired is not null)
            {
                var dw = pmgd.gd.DateExpired.Value.Date.AddDays(-3); // WarningPeriod = 3
                if (pmgd.gd.DateStart is not null)
                {
                    var dwInput = pmgd.gd.DateStart.Value.Date.AddDays(pmgd.TermWarning);
                    if (dwInput < dw) dw = dwInput;
                }
                pmgd.gd.DateWarning = dw;
                written.Add("Pmt_GuaranteeDetail.DateWarning");
            }

            // Side-effect 3/3 (#328): `myCar_DocReqDtl_Upd_LoanSupportDateEnd` (Biz.HTC.WH.cs:59928, gọi ở :60586) — khi CÓ MortageEndDate:
            //   lấy dòng ĐẦU TIÊN Car_DocReqDtl ⋈ Car_DocReqList của VIN với DRListStatus ∉ {R,C}, DRDtlStatus ∉ {R,C}, TypeCRR='DEALER';
            //   LoanSupportDateEnd = MortageEndDate + LoanSupportDay(của DANH SÁCH, null ⇒ 0) rồi ghi cho (DRListCode, VIN).
            DateTime? loanSupportDateEnd = null; long? loanSupportDocReqId = null;
            if (newEnd is not null)
            {
                var dr = await (from x in db.DocReqCars join h in db.DocReqs on x.DocReqId equals h.Id
                                where x.OrgId == t.OrgId && x.Vin == v && h.Status != "R" && h.Status != "C"
                                      && x.DRDtlStatus != "R" && x.DRDtlStatus != "C" && h.TypeCRR == "DEALER"
                                select new { x.DocReqId, h.LoanSupportDay }).FirstOrDefaultAsync();
                if (dr is not null)
                {
                    loanSupportDateEnd = newEnd.Value.Date.AddDays(dr.LoanSupportDay ?? 0); loanSupportDocReqId = dr.DocReqId;
                    foreach (var x in await db.DocReqCars.Where(x => x.OrgId == t.OrgId && x.DocReqId == dr.DocReqId && x.Vin == v).ToListAsync())
                    { 
                        x.LoanSupportDateEnd = loanSupportDateEnd;
                        // ✅ Trả nợ cập nhật hoàn tất hồ sơ (`Biz.HTC.WH.cs:62280`)
                        if (x.DRDtlStatus is "A2" or "F")
                        {
                            x.DRDtlStatus = "F";
                            x.LogLUBy = who;
                            x.LogLUDateTime = DateTime.UtcNow;
                        }
                    }
                    written.Add("Car_DocReqDtl.LoanSupportDateEnd");
                    written.Add("Car_DocReqDtl.DRDtlStatus_F");
                    written.Add("Car_DocReqDtl.LogLUBy");
                    written.Add("Car_DocReqDtl.LogLUDateTime");
                }
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                vin = v, columnsWritten = written,
                car.BillNo, car.MortageEndDate, car.HandOverBankCode, car.MortageStartDate, car.PackingListNo,
                conditionalWriteNote = "BillNo/HandOverBankCode chỉ ghi khi KHÁC RỖNG; MortageEndDate chỉ ghi khi khác null — gửi rỗng là GIỮ NGUYÊN.",
                debt = "ĐÃ TRẢ NỢ: Pmt_GuaranteeDetail.DateWarning và cập nhật DRDtlStatus='F' khi có MortageEndDate đã được port đầy đủ."
            });
        }).RequireAuthorization();

        app.MapPost("/api/cabininfos/update-multi", async (
            List<CabinInfoDto> rows, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `..._CarVINTableBlank`
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật thùng đang rỗng." });
            var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).ToList();
            if (list.Count == 0) return Results.BadRequest(new { error = "Bảng VIN cần cập nhật thùng đang rỗng." });
            // `myCommon_CheckHTCDirect(Flag.Active)` — dòng ACTIVE.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật thùng hàng loạt." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var vins = list.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToList();
            var dupVin = list.GroupBy(r => r.Vin!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dupVin != null) return Results.BadRequest(new { error = $"VIN {dupVin.Key} bị trùng trong bảng!" });

            var carVins = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN)).ToListAsync();
            var certs = await db.CabinCertificates.Where(c => c.OrgId == t.OrgId).ToListAsync();
            var infos = await db.CabinInfos.Where(c => c.OrgId == t.OrgId && vins.Contains(c.Vin)).ToListAsync();

            // Nguồn kiểm TỪNG DÒNG trong cùng transaction rồi mới ghi cả lô ⇒ validate hết trước.
            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                // `myCar_CheckVIN(..., TConst.Flag.Active)` — VIN phải tồn tại.
                if (!carVins.Any(c => c.VIN == v)) return Results.BadRequest(new { error = $"VIN {v} chưa khai báo trên hệ thống." });
                // 🔴 `Mst_CabinCertificate_CheckDB(..., Flag.Active exist, Flag.Active active)` — **CHỈ kiểm khi
                //    `CabinCertificateNo != null`** (`Biz.HTC.WH.My.cs:628-639`). Gửi null nghĩa là "không đổi".
                if (r.CabinCertificateNo is not null)
                {
                    var cert = certs.FirstOrDefault(c => c.CabinCertificateNo == r.CabinCertificateNo!.Trim());
                    if (cert is null) return Results.BadRequest(new { error = $"Số chứng nhận thùng {r.CabinCertificateNo} không tồn tại." });
                    if (cert.FlagActive == "0") return Results.BadRequest(new { error = $"Số chứng nhận thùng {r.CabinCertificateNo} đang ngưng hoạt động." });
                }
            }

            int updated = 0, keptFromDb = 0;
            foreach (var r in list)
            {
                var v = r.Vin!.Trim().ToUpperInvariant();
                var c = infos.FirstOrDefault(x => x.Vin == v);
                if (c is null) { c = new CabinInfo { OrgId = t.OrgId, Vin = v }; db.CabinInfos.Add(c); }
                var cv = carVins.FirstOrDefault(x => x.VIN == v);
                // 🔴 `if (strCabinCertificateNo == null) strCabinCertificateNo = dt_Car_VIN_Check.Rows[0]["CabinCertificateNo"]`
                //    (`:640-644`) — null ⇒ **GIỮ giá trị đang có trong DB**, KHÔNG xoá về null.
                if (r.CabinCertificateNo is null) keptFromDb++;
                else
                {
                    c.CabinCertificateNo = r.CabinCertificateNo.Trim();
                    if (cv is not null) cv.CabinCertificateNo = c.CabinCertificateNo;
                }
                c.CabinCertificateDate = r.CabinCertificateDate ?? c.CabinCertificateDate;
                c.CabinCONo = r.CabinCONo ?? c.CabinCONo;
                c.CabinInvoiceNo = r.CabinInvoiceNo ?? c.CabinInvoiceNo;
                c.CabinInvoiceDate = r.CabinInvoiceDate ?? c.CabinInvoiceDate;
                c.UpdatedAt = now;                      // ↔ LogLUDateTime của nguồn

                if (cv is not null)
                {
                    cv.CabinCertificateDate = c.CabinCertificateDate;
                    cv.CabinCONo = c.CabinCONo;
                    cv.CabinInvoiceNo = c.CabinInvoiceNo;
                    cv.CabinInvoiceDate = c.CabinInvoiceDate;
                }
                updated++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                updated, keptCertificateFromDb = keptFromDb,
                columnsWritten = new[] { "CabinCertificateNo", "CabinCONo", "CabinInvoiceNo", "CabinInvoiceDate", "CabinCertificateDate", "LogLUDateTime", "LogLUBy" },
                rbacNote = "myCommon_CheckHTCDirect(Flag.Active) là DÒNG ACTIVE ở nguồn — nhận qua cờ flagDirect (nợ tầng ability).",
                storageNote = "Đã đồng bộ song song vào CarVinMaster và CabinInfo theo đúng nguồn Car_VIN (Round 108 §12)."
            });
        }).RequireAuthorization();

        app.MapPost("/api/cabininfos", async (CabinInfoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var vin = (dto.Vin ?? "").Trim().ToUpperInvariant();
            if (vin == "") return Results.BadRequest(new { error = "Thiếu số khung (VIN)." });
            if (dto.CabinInvoiceDate.HasValue && dto.CabinInvoiceDate.Value.Date > DateTime.Today)
                return Results.BadRequest(new { error = "Ngày hóa đơn thùng không được ở tương lai." });
            var c = await db.CabinInfos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Vin == vin);
            if (c is null) { c = new CabinInfo { OrgId = t.OrgId, Vin = vin }; db.CabinInfos.Add(c); }
            c.SpecCode = dto.SpecCode; c.CabinCertificateNo = dto.CabinCertificateNo; c.CabinCertificateDate = dto.CabinCertificateDate;
            c.CabinCONo = dto.CabinCONo; c.CabinInvoiceNo = dto.CabinInvoiceNo; c.CabinInvoiceDate = dto.CabinInvoiceDate; c.UpdatedAt = DateTime.Now;

            var cv = await db.CarVinMasters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
            if (cv is not null)
            {
                cv.CabinCertificateNo = dto.CabinCertificateNo;
                cv.CabinCertificateDate = dto.CabinCertificateDate;
                cv.CabinCONo = dto.CabinCONo;
                cv.CabinInvoiceNo = dto.CabinInvoiceNo;
                cv.CabinInvoiceDate = dto.CabinInvoiceDate;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.Vin });
        }).RequireAuthorization();


        // ===== Yêu cầu chiết khấu thanh toán (PaymentDiscountReq — port 1:1 FrmReq_PaymentDiscount, 2010.HTC/Sales) =====
        app.MapGet("/api/paymentdiscountreqs", async (AppDbContext db, ITenantContext t, string? status, string? dealer) =>
        {
            var q = db.PaymentDiscountReqs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(status)) q = q.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.Id, x.ReqNo, x.DealerCode, x.GuaranteeNo, x.BankGuaranteeNo, x.BankCode, x.SpecDescription, x.DiscountAmount, x.Status, x.Note,
                x.CreatedAt, x.UpdatedAt   // #1308 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(i => i.DiscountAmount),
                pending = items.Count(i => i.Status == "Draft"), approved = items.Count(i => i.Status == "Approved"), items });
        }).RequireAuthorization();


        app.MapPost("/api/paymentdiscountreqs", async (PaymentDiscountReqDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (dto.DiscountAmount <= 0) return Results.BadRequest(new { error = "Số tiền chiết khấu phải lớn hơn 0." });
            if (string.IsNullOrWhiteSpace(dto.GuaranteeNo) && string.IsNullOrWhiteSpace(dto.BankGuaranteeNo))
                return Results.BadRequest(new { error = "Cần số bảo lãnh hoặc số bảo lãnh ngân hàng." });
            var no = "PDR" + DateTime.Now.ToString("yyMMddHHmmss");
            var r = new PaymentDiscountReq { OrgId = t.OrgId, ReqNo = no, DealerCode = dto.DealerCode, GuaranteeNo = dto.GuaranteeNo,
                BankGuaranteeNo = dto.BankGuaranteeNo, BankCode = dto.BankCode, SpecDescription = dto.SpecDescription, DiscountAmount = dto.DiscountAmount, Status = "Draft" };
            db.PaymentDiscountReqs.Add(r); await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.ReqNo, r.Status });
        }).RequireAuthorization();


        app.MapPost("/api/paymentdiscountreqs/{id}/status", async (long id, PaymentDiscountStatusDto dto, AppDbContext db, ITenantContext t) =>
        {
            var r = await db.PaymentDiscountReqs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });
            var s = (dto.Status ?? "").Trim();
            if (s != "Approved" && s != "Rejected") return Results.BadRequest(new { error = "Trạng thái phải là Approved hoặc Rejected." });
            if (r.Status != "Draft") return Results.BadRequest(new { error = $"Chỉ duyệt được yêu cầu đang Nháp (hiện {r.Status})." });
            if (s == "Rejected" && string.IsNullOrWhiteSpace(dto.Note)) return Results.BadRequest(new { error = "Từ chối phải ghi lý do." });
            r.Status = s; if (!string.IsNullOrWhiteSpace(dto.Note)) r.Note = dto.Note; r.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.Status });
        }).RequireAuthorization();


        // ===== File đính kèm khiếu nại đơn PT (OrderComplainAttachment — port 1:1 FrmSer_OrderComplainAttachment, TCMotor/TST) =====
        app.MapGet("/api/ordercomplains/{no}/attachments", async (string no, AppDbContext db, ITenantContext t) =>
        {
            var cn = no.Trim();
            if (!await db.OrderComplains.AnyAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == cn)) return Results.NotFound(new { no });
            var files = await db.OrderComplainAttachments.Where(a => a.OrgId == t.OrgId && a.OrderComplainNo == cn).OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.OrderComplainNo, a.ImageName, a.ImagePath, a.OrderComplainImageType, a.FileNote,
                    LogLUDTime = a.LogLUDTime.ToString("yyyy-MM-dd HH:mm"), a.LogLUBy  }).ToListAsync();   // #363 tên cột nguồn
            return Results.Ok(new { complainNo = cn, count = files.Count, files });
        }).RequireAuthorization();


        app.MapPost("/api/ordercomplains/{no}/attachments", async (string no, OcAttachDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var cn = no.Trim();
            if (!await db.OrderComplains.AnyAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == cn)) return Results.NotFound(new { no });
            var fn = (dto.ImageName ?? "").Trim();
            if (fn == "") return Results.BadRequest(new { error = "Cần tên file đính kèm." });
            // #363 StdData nguồn: OrderComplainImageType StdParam (trim+upper); ImageName / ImagePath chỉ trim; LogLUDTime/By = lúc lưu.
            var a = new OrderComplainAttachment
            {
                OrgId = t.OrgId, OrderComplainNo = cn, ImageName = fn, ImagePath = string.IsNullOrWhiteSpace(dto.ImagePath) ? null : dto.ImagePath.Trim(),
                OrderComplainImageType = string.IsNullOrWhiteSpace(dto.OrderComplainImageType) ? null : dto.OrderComplainImageType.Trim().ToUpperInvariant(),
                FileNote = dto.FileNote, LogLUDTime = DateTime.Now, LogLUBy = user.Identity?.Name ?? "system"
            };
            db.OrderComplainAttachments.Add(a); await db.SaveChangesAsync();
            return Results.Ok(new { a.Id, a.ImageName, a.OrderComplainImageType });
        }).RequireAuthorization();


        app.MapDelete("/api/ordercomplains/{no}/attachments/{attId}", async (string no, long attId, AppDbContext db, ITenantContext t) =>
        {
            var a = await db.OrderComplainAttachments.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.OrderComplainNo == no.Trim() && x.Id == attId);
            if (a is null) return Results.NotFound(new { attId });
            db.OrderComplainAttachments.Remove(a); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = attId });
        }).RequireAuthorization();


        // ===== Định mức tồn tối thiểu (MinInvBalance — port 1:1 FrmSt_MinInvBalance, Admin/Product 2010.HTC) =====
        app.MapGet("/api/mininvbalances", async (AppDbContext db, ITenantContext t, string? model, string? dealer) =>
        {
            var q = db.MinInvBalances.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelList.Contains(model!));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerList != null && x.DealerList.Contains(dealer!));
            var items = await q.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new { x.Id, x.ModelList, x.SpecMix, x.DealerList, x.TotalQty, x.FlagActive , x.StMinInvNo, x.FlagAllDealer, x.CreateDTime, x.CreateBy, x.InactiveDTime, x.InactiveBy, x.Remark, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/mininvbalances", async (MinInvBalanceDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var ml = (dto.ModelList ?? "").Trim();
            if (ml == "") return Results.BadRequest(new { error = "Thiếu danh sách model." });
            if (dto.TotalQty < 0) return Results.BadRequest(new { error = "Định mức không được âm." });
            // #1280 SUA BUG THAT: LogLUDateTime/LogLUBy (cot map dung nguon #153) da chieu o GET nhung chua tung
            // duoc ghi o dau - chi co UpdatedAt (cot rieng MiniHTC, doc-comment tu nhan la "dung thay" LogLUDateTime).
            var b = new MinInvBalance { OrgId = t.OrgId, ModelList = ml, SpecMix = dto.SpecMix, DealerList = dto.DealerList, TotalQty = dto.TotalQty,
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim() };
            db.MinInvBalances.Add(b); await db.SaveChangesAsync();
            return Results.Ok(new { b.Id });
        }).RequireAuthorization();


        app.MapPost("/api/mininvbalances/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var b = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (b is null) return Results.NotFound(new { id });
            b.FlagActive = b.FlagActive == "1" ? "0" : "1"; b.UpdatedAt = DateTime.Now;
            b.LogLUDateTime = DateTime.Now; b.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1280 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { b.Id, b.FlagActive });
        }).RequireAuthorization();


        app.MapDelete("/api/mininvbalances/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var b = await db.MinInvBalances.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (b is null) return Results.NotFound(new { id });
            db.MinInvBalances.Remove(b); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        }).RequireAuthorization();


        // ===== Hạn bảo hành theo model (WarrantyExpires — port 1:1 FrmWarrantyExpires, Admin/Product 2010.HTC) =====
        app.MapGet("/api/warrantyexpires", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            // #4823 — re-verify: KHÔNG có hàm biz riêng, nguồn lưu qua framework chung CommonSaveMasterData_New20181119
            // (Biz.HTC.WH.cs:152, bảng "Mst_WarrantyExpires" whitelist BizHTC.Common.cs:856) — xem docstring entity WarrantyExpires.
            var query = db.WarrantyExpiresList.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.ModelCode.Contains(q!) || (x.ModelName != null && x.ModelName.Contains(q!)));
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ModelCode).Take(1000)
                .Select(x => new { x.Id, x.ModelCode, x.ModelName, x.WarrantyMonths, x.WarrantyKM, x.FlagActive }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyexpires", async (WarrantyExpiresDto dto, AppDbContext db, ITenantContext t) =>
        {
            var mc = (dto.ModelCode ?? "").Trim();
            if (mc == "") return Results.BadRequest(new { error = "Thiếu mã model." });
            if (dto.WarrantyMonths < 0 || dto.WarrantyKM < 0) return Results.BadRequest(new { error = "Hạn bảo hành không được âm." });
            var w = await db.WarrantyExpiresList.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc);
            if (w is null) { w = new WarrantyExpires { OrgId = t.OrgId, ModelCode = mc }; db.WarrantyExpiresList.Add(w); }
            w.ModelName = dto.ModelName; w.WarrantyMonths = dto.WarrantyMonths; w.WarrantyKM = dto.WarrantyKM; w.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { w.Id, w.ModelCode });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyexpires/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var w = await db.WarrantyExpiresList.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == code.Trim());
            if (w is null) return Results.NotFound(new { code });
            w.FlagActive = w.FlagActive == "1" ? "0" : "1"; w.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { w.ModelCode, w.FlagActive });
        }).RequireAuthorization();


        // ===== Kho/bãi (Storage — port 1:1 FrmStorage, Admin/Product 2010.HTC) =====
        app.MapGet("/api/storages", async (AppDbContext db, ITenantContext t, string? q, string? type, string? active) =>
        {
            var query = db.Storages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.StorageCode.Contains(q!) || (x.StorageName != null && x.StorageName.Contains(q!)));
            if (!string.IsNullOrWhiteSpace(type)) query = query.Where(x => x.StorageType == type);
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.StorageCode).Take(1000)
                .Select(x => new { x.Id, x.StorageCode, x.StorageName, x.StorageAddress, x.ProvinceCode, x.StorageType, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1282 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storages", async (StorageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.StorageCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { code = "CommonAppData_StorageCodeBeBlank", error = "Thiếu mã kho." });
            // WinForm line 216-219: StorageType phải là "BT" (Bãi tập kết) hoặc "DT" (Đóng thùng)
            var stype = (dto.StorageType ?? "").Trim().ToUpperInvariant();
            if (stype != "" && stype != "BT" && stype != "DT") return Results.BadRequest(new { code = "MSG_WARNING_INVALID_DATA_TYPE", error = "Loại kho phải là BT hoặc DT." });
            var s = await db.Storages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == code);
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (s is null)
            {
                s = new Storage
                {
                    OrgId = t.OrgId,
                    StorageCode = code,
                    FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName,
                    UpdatedAt = DateTime.Now
                };
                db.Storages.Add(s);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) s.FlagActive = dto.FlagActive!.Trim();
                s.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                s.LogLUBy = dto.LogLUBy ?? userName;
                s.UpdatedAt = DateTime.Now;
            }
            s.StorageName = dto.StorageName; s.StorageAddress = dto.StorageAddress; s.ProvinceCode = dto.ProvinceCode; s.StorageType = dto.StorageType;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.Id, s.StorageCode, s.StorageName, s.StorageAddress, s.ProvinceCode, s.StorageType, s.FlagActive,
                s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy, s.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/storages/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var s = await db.Storages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == code.Trim());
            if (s is null) return Results.NotFound(new { code = "CommonAppData_StorageNotFound", error = "Không tìm thấy kho.", storageCode = code });
            s.FlagActive = s.FlagActive == "1" ? "0" : "1"; s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.StorageCode, s.FlagActive });
        }).RequireAuthorization();


        app.MapDelete("/api/storages/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var s = await db.Storages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == code.Trim());
            if (s is null) return Results.NotFound(new { code = "CommonAppData_StorageNotFound", error = "Không tìm thấy kho.", storageCode = code });
            db.Storages.Remove(s);
            await db.SaveChangesAsync();
            return Results.Ok(new { storageCode = s.StorageCode, deleted = true });
        }).RequireAuthorization();


        app.MapPost("/api/storages/import", async (List<StorageDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int created = 0, updated = 0, errorCount = 0; var errors = new List<object>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int line = 0;
            foreach (var r in rows)
            {
                line++;
                var code = (r.StorageCode ?? "").Trim();
                if (code == "") { errorCount++; errors.Add(new { line, error = "Thiếu mã." }); continue; }
                if (!seen.Add(code)) { errorCount++; errors.Add(new { line, code, error = "Trùng mã trong file." }); continue; }
                var s = await db.Storages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == code);
                if (s is null) { s = new Storage { OrgId = t.OrgId, StorageCode = code }; db.Storages.Add(s); created++; } else updated++;
                s.StorageName = r.StorageName; s.StorageAddress = r.StorageAddress; s.ProvinceCode = r.ProvinceCode; s.StorageType = r.StorageType; s.UpdatedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount, errors });
        }).RequireAuthorization();


        // ===== Tùy chọn chuẩn theo model (CarStdOption — port 1:1 FrmStandarOption, Admin/Product 2010.HTC) =====
        app.MapGet("/api/carstdoptions", async (AppDbContext db, ITenantContext t, string? model, string? active) =>
        {
            var query = db.CarStdOptions.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) query = query.Where(x => x.ModelCode == model);
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.ModelCode).ThenBy(x => x.StdCode).Take(1000)
                .Select(x => new { x.Id, x.ModelCode, x.StdCode, x.StdDesc, x.GradeCode, x.GradeDesc, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1282 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carstdoptions", async (CarStdOptionDto dto, AppDbContext db, ITenantContext t) =>
        {
            var mc = (dto.ModelCode ?? "").Trim(); var sc = (dto.StdCode ?? "").Trim();
            if (mc == "" || sc == "") return Results.BadRequest(new { error = "Thiếu mã model hoặc mã tùy chọn." });
            if (string.IsNullOrWhiteSpace(dto.StdDesc)) return Results.BadRequest(new { error = "Chưa nhập mô tả tùy chọn tiêu chuẩn." });
            if (string.IsNullOrWhiteSpace(dto.GradeDesc)) return Results.BadRequest(new { error = "Chưa nhập mô tả phân cấp." });
            var o = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ModelCode == mc && x.StdCode == sc);
            if (o is null) { o = new CarStdOption { OrgId = t.OrgId, ModelCode = mc, StdCode = sc }; db.CarStdOptions.Add(o); }
            o.StdDesc = dto.StdDesc; o.GradeCode = dto.GradeCode; o.GradeDesc = dto.GradeDesc; o.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.Id, o.ModelCode, o.StdCode });
        }).RequireAuthorization();


        app.MapPost("/api/carstdoptions/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var o = await db.CarStdOptions.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (o is null) return Results.NotFound(new { id });
            o.FlagActive = o.FlagActive == "1" ? "0" : "1"; o.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { o.Id, o.FlagActive });
        }).RequireAuthorization();


        // ===== Nhà vận tải + xe + tài xế (Transporter — port 1:1 FrmTransporter/FrmTransporterCar/FrmTransporterDriver, Admin/Product 2010.HTC) =====
        app.MapGet("/api/transporters", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.Transporters.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.TransporterCode.Contains(q!) || (x.TransporterName != null && x.TransporterName.Contains(q!)));
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.TransporterCode).Take(500).Select(x => new
            {
                x.Id, x.TransporterCode, x.TransporterName, x.Address, x.PhoneNo, x.FaxNo, x.DirectorFullName, x.DirectorPhoneNo, x.ContactorPhoneNo, x.FlagActive, x.UpdatedAt,   // #1282 §12
                x.ContactorFullName, x.TransportContractNo, x.Remark,   // #331
                x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy,
                cars = db.TransporterCars.Count(c => c.OrgId == t.OrgId && c.TransporterCode == x.TransporterCode),
                drivers = db.TransporterDrivers.Count(d => d.OrgId == t.OrgId && d.TransporterCode == x.TransporterCode)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/transporters", async (TransporterDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.TransporterCode ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "ErrHTC.CommonAppData_TransporterCodeBeBlank", code = "ErrHTC.CommonAppData_TransporterCodeBeBlank", message = "Thiếu mã nhà vận tải." });
            var s = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == code);
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (s is null)
            {
                s = new Transporter
                {
                    OrgId = t.OrgId,
                    TransporterCode = code,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.Transporters.Add(s);
            }
            s.TransporterName = dto.TransporterName; s.Address = dto.Address; s.PhoneNo = dto.PhoneNo; s.FaxNo = dto.FaxNo;
            s.DirectorFullName = dto.DirectorFullName; s.DirectorPhoneNo = dto.DirectorPhoneNo; s.ContactorPhoneNo = dto.ContactorPhoneNo; s.UpdatedAt = DateTime.Now;
            // #331 nguồn SaveMasterDataTable ghi NGUYÊN dòng lưới ⇒ 3 cột này cũng được ghi đè.
            s.ContactorFullName = dto.ContactorFullName; s.TransportContractNo = dto.TransportContractNo; s.Remark = dto.Remark;
            s.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
            s.LogLUBy = dto.LogLUBy ?? who;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.Id, s.TransporterCode, s.CreatedDate, s.CreatedBy, s.LogLUDateTime, s.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/transporters/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var s = await db.Transporters.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == code.Trim());
            if (s is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_TransporterNotFound", code = "ErrHTC.CommonAppData_TransporterNotFound", transporterCode = code });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            s.FlagActive = s.FlagActive == "1" ? "0" : "1"; s.UpdatedAt = DateTime.Now;
            s.LogLUDateTime = DateTime.Now;
            s.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.TransporterCode, s.FlagActive });
        }).RequireAuthorization();


        // Xe của nhà vận tải: list theo mã NVT, thêm (chống trùng biển số), toggle.
        app.MapGet("/api/transporters/{code}/cars", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var cars = await db.TransporterCars.Where(x => x.OrgId == t.OrgId && x.TransporterCode == code.Trim())
                .OrderBy(x => x.PlateNo).Select(x => new { x.Id, x.PlateNo, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { transporterCode = code, count = cars.Count, cars });
        }).RequireAuthorization();


        app.MapPost("/api/transporters/{code}/cars", async (string code, TransporterCarDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var tc = code.Trim();
            if (!await db.Transporters.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_TransporterNotFound", code = "ErrHTC.CommonAppData_TransporterNotFound", message = "Nhà vận tải không tồn tại." });
            var plate = (dto.PlateNo ?? "").Trim().ToUpperInvariant();
            if (plate == "")
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", code = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiếu biển số." });
            if (await db.TransporterCars.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc && x.PlateNo == plate))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_PlateNoExist", code = "ErrHTC.CommonAppData_PlateNoExist", message = "Biển số đã có: " + plate });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var c = new TransporterCar
            {
                OrgId = t.OrgId,
                TransporterCode = tc,
                PlateNo = plate,
                CreatedDate = dto.CreatedDate ?? DateTime.Now,
                CreatedBy = dto.CreatedBy ?? who,
                LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                LogLUBy = dto.LogLUBy ?? who
            };
            db.TransporterCars.Add(c);
            await db.SaveChangesAsync();
            return Results.Ok(new { plate, c.CreatedDate, c.CreatedBy, c.LogLUDateTime, c.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/transporters/cars/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = await db.TransporterCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (c is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_TransporterCarNotFound", code = "ErrHTC.CommonAppData_TransporterCarNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            c.FlagActive = c.FlagActive == "1" ? "0" : "1";
            c.LogLUDateTime = DateTime.Now;
            c.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { c.Id, c.FlagActive });
        }).RequireAuthorization();


        // Tài xế của nhà vận tải.
        app.MapGet("/api/transporters/{code}/drivers", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var drivers = await db.TransporterDrivers.Where(x => x.OrgId == t.OrgId && x.TransporterCode == code.Trim())
                .OrderBy(x => x.DriverId).Select(x => new { x.Id, x.DriverId, x.DriverFullName, x.DriverLicenseNo, x.DriverPhoneNo, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { transporterCode = code, count = drivers.Count, drivers });
        }).RequireAuthorization();


        app.MapPost("/api/transporters/{code}/drivers", async (string code, TransporterDriverDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var tc = code.Trim();
            if (!await db.Transporters.AnyAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_TransporterNotFound", code = "ErrHTC.CommonAppData_TransporterNotFound", message = "Nhà vận tải không tồn tại." });
            var did = (dto.DriverId ?? "").Trim();
            if (did == "")
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", code = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Thiếu mã tài xế." });
            var d = await db.TransporterDrivers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TransporterCode == tc && x.DriverId == did);
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (d is null)
            {
                d = new TransporterDriver
                {
                    OrgId = t.OrgId,
                    TransporterCode = tc,
                    DriverId = did,
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? who
                };
                db.TransporterDrivers.Add(d);
            }
            d.DriverFullName = dto.DriverFullName; d.DriverLicenseNo = dto.DriverLicenseNo; d.DriverPhoneNo = dto.DriverPhoneNo;
            d.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
            d.LogLUBy = dto.LogLUBy ?? who;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.DriverId, d.CreatedDate, d.CreatedBy, d.LogLUDateTime, d.LogLUBy });
        }).RequireAuthorization();


        app.MapPost("/api/transporters/drivers/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var d = await db.TransporterDrivers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (d is null) return Results.NotFound(new { error = "ErrHTC.CommonAppData_TransporterDriverNotFound", code = "ErrHTC.CommonAppData_TransporterDriverNotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            d.FlagActive = d.FlagActive == "1" ? "0" : "1";
            d.LogLUDateTime = DateTime.Now;
            d.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { d.Id, d.FlagActive });
        }).RequireAuthorization();


        // ===== Chữ ký số đại lý (DealerCA — port 1:1 FrmQLChuKyDienTu, Admin/DMS40 2010.HTC) =====
        app.MapGet("/api/dealercas", async (AppDbContext db, ITenantContext t, string? dealer, string? active) =>
        {
            var q = db.DealerCAs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode.Contains(dealer!));
            if (active == "1" || active == "0") q = q.Where(x => x.FlagActive == active);
            var today = DateTime.Today;
            var items = await q.OrderBy(x => x.DealerCode).Take(500).Select(x => new
            {
                x.Id, x.DealerCode, x.CaSubject, x.CaIssuer, x.Serial,
                validFrom = x.ValidFrom.HasValue ? x.ValidFrom.Value.ToString("yyyy-MM-dd") : "",
                validTo = x.ValidTo.HasValue ? x.ValidTo.Value.ToString("yyyy-MM-dd") : "",
                x.FlagActive, expired = x.ValidTo.HasValue && x.ValidTo.Value.Date < today, x.UpdatedAt   // #1282 §12
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, expiredCount = items.Count(i => i.expired), items });
        }).RequireAuthorization();


        app.MapPost("/api/dealercas", async (DealerCADto dto, AppDbContext db, ITenantContext t) =>
        {
            var dc = (dto.DealerCode ?? "").Trim();
            if (dc == "") return Results.BadRequest(new { error = "Thiếu mã đại lý." });
            if (dto.ValidFrom.HasValue && dto.ValidTo.HasValue && dto.ValidTo < dto.ValidFrom)
                return Results.BadRequest(new { error = "Hiệu lực đến phải sau từ ngày." });
            // 1 đại lý + serial là khóa (nếu có serial); nếu không thì theo đại lý + subject.
            var ca = await db.DealerCAs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dc && x.Serial == dto.Serial && x.CaSubject == dto.CaSubject);
            if (ca is null) { ca = new DealerCA { OrgId = t.OrgId, DealerCode = dc }; db.DealerCAs.Add(ca); }
            ca.CaSubject = dto.CaSubject; ca.CaIssuer = dto.CaIssuer; ca.Serial = dto.Serial; ca.ValidFrom = dto.ValidFrom; ca.ValidTo = dto.ValidTo; ca.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ca.Id, ca.DealerCode });
        }).RequireAuthorization();


        app.MapPost("/api/dealercas/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var ca = await db.DealerCAs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (ca is null) return Results.NotFound(new { id });
            ca.FlagActive = ca.FlagActive == "1" ? "0" : "1"; ca.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { ca.Id, ca.FlagActive });
        }).RequireAuthorization();


        // ===== Tỉ lệ phân bổ kho theo miền (StorageRate — port 1:1 FrmMst_StorageRate, Admin/DMS40 2010.HTC; bảng nguồn Mst_StorageAreaRate — #390) =====
        app.MapGet("/api/storagerates", async (AppDbContext db, ITenantContext t, string? storage, string? model) =>
        {
            var q = db.StorageRates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(storage)) q = q.Where(x => x.StorageCode == storage);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            var items = await q.OrderBy(x => x.StorageCode).ThenBy(x => x.ModelCode).Take(500)
                .Select(x => new { x.Id, x.StorageCode, x.ModelCode, x.SpecCode, x.ColorExtCode, x.MBVal, x.MTVal, x.MNVal, total = x.MBVal + x.MTVal + x.MNVal, x.FlagActive,
                    x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #147 parity Mst_StorageAreaRate
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/storagerates", async (StorageRateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var sc = (dto.StorageCode ?? "").Trim(); var mc = (dto.ModelCode ?? "").Trim();
            if (sc == "" || mc == "") return Results.BadRequest(new { error = "Thiếu mã kho hoặc model." });
            if (dto.MBVal < 0 || dto.MTVal < 0 || dto.MNVal < 0) return Results.BadRequest(new { error = "Tỉ lệ không được âm.", code = "Mst_StorageAreaRate_Save_InvalidValue" });
            // #390 guard nguồn `Mst_StorageAreaRate_Save` (0.01.Master.cs:9519): |MB+MT+MN − 100| > Default_Epsilon (0.0001) ⇒ InvalidValue;
            //   myCommon_CheckModel(tồn tại, FlagActive=1). (CheckStorage/CheckSpecCode/CheckMatchingModelAndColorExt chưa port — bảng đích MiniHTC chưa rõ.)
            if (Math.Abs(dto.MBVal + dto.MTVal + dto.MNVal - 100m) > 0.0001m)
                return Results.BadRequest(new { error = $"Tổng tỉ lệ 3 miền phải bằng 100 (hiện {dto.MBVal + dto.MTVal + dto.MNVal}).", code = "Mst_StorageAreaRate_Save_InvalidValue" });
            if (!await db.CarModelStds.AnyAsync(m => m.OrgId == t.OrgId && m.ModelCode == mc && m.FlagActive == "1"))
                return Results.BadRequest(new { error = $"Model {mc} không tồn tại hoặc đã ngừng.", code = "myCommon_CheckModel" });
            var r = await db.StorageRates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StorageCode == sc && x.ModelCode == mc && x.SpecCode == dto.SpecCode && x.ColorExtCode == dto.ColorExtCode);
            if (r is null) { r = new StorageRate { OrgId = t.OrgId, StorageCode = sc, ModelCode = mc, SpecCode = dto.SpecCode, ColorExtCode = dto.ColorExtCode }; db.StorageRates.Add(r); }
            r.MBVal = dto.MBVal; r.MTVal = dto.MTVal; r.MNVal = dto.MNVal; r.UpdatedAt = DateTime.Now;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";   // #390 _Save ghi LogLU* mọi lần
            // #1281 SUA BUG THAT: LogLUDateTime/LogLUBy (cot map dung nguon #147) truoc day chi ghi LUC TAO,
            // khong lam moi khi SUA hay toggle - moc "sua gan nhat" hien thi luon la moc TAO, khong bao gio doi.
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.StorageCode, r.ModelCode, total = r.MBVal + r.MTVal + r.MNVal });
        }).RequireAuthorization();


        app.MapPost("/api/storagerates/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var r = await db.StorageRates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (r is null) return Results.NotFound(new { id });
            r.FlagActive = r.FlagActive == "1" ? "0" : "1"; r.UpdatedAt = DateTime.Now;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1281 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { r.Id, r.FlagActive });
        }).RequireAuthorization();


        // ===== Gói bảo dưỡng theo mốc (MaintPackage — port 1:1 FrmMaintenance, Admin/Maintenance 2010.HTC) =====
        app.MapGet("/api/maintpackages", async (AppDbContext db, ITenantContext t, string? model, string? type) =>
        {
            var q = db.MaintPackages.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(model)) q = q.Where(x => x.ModelCode == model);
            if (!string.IsNullOrWhiteSpace(type)) q = q.Where(x => x.TypeCode == type);
            var items = await q.OrderBy(x => x.ModelCode).ThenBy(x => x.Times).Take(500).Select(x => new
            {
                x.Id, x.TypeCode, x.TypeName, x.Times, x.ModelCode, x.FlagActive, x.UpdatedAt,   // #1289 §12
                works = db.MaintPackageWorks.Count(w => w.OrgId == t.OrgId && w.MaintPackageId == x.Id),
                supplies = db.MaintPackageSupplies.Count(s => s.OrgId == t.OrgId && s.MaintPackageId == x.Id)
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Tạo/cập nhật gói bảo dưỡng theo (TypeCode + Model): thay toàn bộ danh sách CV + vật tư.
        app.MapPost("/api/maintpackages", async (MaintPackageDto dto, AppDbContext db, ITenantContext t) =>
        {
            var tc = (dto.TypeCode ?? "").Trim();
            if (tc == "") return Results.BadRequest(new { error = "Thiếu mã loại bảo dưỡng." });
            if (dto.Times < 0) return Results.BadRequest(new { error = "Mốc bảo dưỡng không hợp lệ." });
            var works = dto.Works ?? new();
            var supplies = dto.Supplies ?? new();
            // Guard: SL vật tư > 0 + không trùng mã vật tư trong gói.
            var seenSup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in supplies)
            {
                var sc = (s.SupplyCode ?? "").Trim();
                if (sc == "") return Results.BadRequest(new { error = "Có dòng vật tư thiếu mã." });
                if (!seenSup.Add(sc)) return Results.BadRequest(new { error = "Trùng mã vật tư trong gói: " + sc });
                if (s.Qty <= 0) return Results.BadRequest(new { error = "Số lượng vật tư phải > 0 cho " + sc });
            }
            var p = await db.MaintPackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TypeCode == tc && x.ModelCode == dto.ModelCode);
            if (p is null) { p = new MaintPackage { OrgId = t.OrgId, TypeCode = tc, ModelCode = dto.ModelCode }; db.MaintPackages.Add(p); }
            p.TypeName = dto.TypeName; p.Times = dto.Times; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            // Thay toàn bộ chi tiết.
            var oldW = db.MaintPackageWorks.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == p.Id);
            var oldS = db.MaintPackageSupplies.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == p.Id);
            db.MaintPackageWorks.RemoveRange(oldW); db.MaintPackageSupplies.RemoveRange(oldS);
            foreach (var w in works)
                if (!string.IsNullOrWhiteSpace(w.WorkContentCode))
                    db.MaintPackageWorks.Add(new MaintPackageWork { OrgId = t.OrgId, MaintPackageId = p.Id, WorkItemCode = w.WorkItemCode, WorkContentCode = w.WorkContentCode.Trim() });
            foreach (var s in supplies)
                db.MaintPackageSupplies.Add(new MaintPackageSupply { OrgId = t.OrgId, MaintPackageId = p.Id, SupplyCode = s.SupplyCode!.Trim(), Qty = s.Qty });
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.TypeCode, p.ModelCode, works = works.Count, supplies = supplies.Count });
        }).RequireAuthorization();


        app.MapGet("/api/maintpackages/{id}/detail", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.MaintPackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { id });
            var works = await db.MaintPackageWorks.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == id).Select(x => new { x.WorkItemCode, x.WorkContentCode }).ToListAsync();
            var supplies = await db.MaintPackageSupplies.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == id).Select(x => new { x.SupplyCode, x.Qty }).ToListAsync();
            return Results.Ok(new { p.TypeCode, p.TypeName, p.Times, p.ModelCode, works, supplies });
        }).RequireAuthorization();


        app.MapPost("/api/maintpackages/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.MaintPackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { id });
            p.FlagActive = p.FlagActive == "1" ? "0" : "1"; p.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { p.Id, p.FlagActive });
        }).RequireAuthorization();


        // Xóa gói bảo dưỡng + toàn bộ công việc và vật tư chi tiết (port 1:1 Mst_MaintainType_Delete_New20181119, Biz.HTC.WH.cs:8717)
        app.MapDelete("/api/maintpackages/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var p = await db.MaintPackages.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (p is null) return Results.NotFound(new { error = "ErrHTC.Mst_MaintainType_Delete_NotFound", id });
            var works = await db.MaintPackageWorks.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == id).ToListAsync();
            var supplies = await db.MaintPackageSupplies.Where(x => x.OrgId == t.OrgId && x.MaintPackageId == id).ToListAsync();
            db.MaintPackageWorks.RemoveRange(works);
            db.MaintPackageSupplies.RemoveRange(supplies);
            db.MaintPackages.Remove(p);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, p.Id, p.TypeCode, p.ModelCode, worksDeleted = works.Count, suppliesDeleted = supplies.Count });
        }).RequireAuthorization();


        // ===== Vật tư bảo dưỡng (MaintSupply — port 1:1 FrmSupplies, Admin/Maintenance 2010.HTC; biz LIVE qua WS = Mst_Part_Create/Update/Delete_New20181119, Biz.HTC.WH.cs #2201) =====
        // Lưu ý nguồn: Mst_Part_Create_New20181119 có bug GHI ĐÈ PartUnitCodeStd=PartUnitCodeDefault (CommonUnit nhập ở form bị MẤT khi tạo mới) — Mini KHÔNG port bug này, lưu đúng cả 2 trường độc lập (tốt hơn nguồn, giống tiền lệ DOATCondition/CustomerCareMace).
        app.MapGet("/api/maintsupplies", async (AppDbContext db, ITenantContext t, string? q, string? active) =>
        {
            var query = db.MaintSupplies.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) query = query.Where(x => x.Code.Contains(q!) || (x.Name != null && x.Name.Contains(q!)));
            if (active == "1" || active == "0") query = query.Where(x => x.FlagActive == active);
            var items = await query.OrderBy(x => x.Code).Take(1000)
                .Select(x => new { x.Id, x.Code, x.Name, x.StandardUnit, x.CommonUnit, x.FlagActive }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/maintsupplies", async (MaintSupplyDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.Code ?? "").Trim();
            if (code == "") return Results.BadRequest(new { error = "Thiếu mã vật tư." });
            if (string.IsNullOrWhiteSpace(dto.Name)) return Results.BadRequest(new { error = "Thiếu tên vật tư." });   // #2201 — Mst_Part_Create/Update_InvalidPartName (PartName.Length<1)
            var s = await db.MaintSupplies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
            if (s is null) { s = new MaintSupply { OrgId = t.OrgId, Code = code }; db.MaintSupplies.Add(s); }
            s.Name = dto.Name; s.StandardUnit = dto.StandardUnit; s.CommonUnit = dto.CommonUnit; s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.Id, s.Code });
        }).RequireAuthorization();


        app.MapPost("/api/maintsupplies/{code}/toggle", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var s = await db.MaintSupplies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code.Trim());
            if (s is null) return Results.NotFound(new { code });
            s.FlagActive = s.FlagActive == "1" ? "0" : "1"; s.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { s.Code, s.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/maintsupplies/{code}/delete", async (string code, AppDbContext db, ITenantContext t) =>
        {
            // #2201 — port Mst_Part_Delete_New20181119: guard duy nhất là CheckDB(exist=Yes); check quyền myCommon_GetAbilityOfUser bị COMMENT ở nguồn (vô hiệu hoá), không check FK tham chiếu (DB tự raise nếu vi phạm).
            var s = await db.MaintSupplies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code.Trim());
            if (s is null) return Results.NotFound(new { code });
            db.MaintSupplies.Remove(s);
            await db.SaveChangesAsync();
            return Results.Ok(new { code = s.Code, deleted = true });
        }).RequireAuthorization();


        app.MapPost("/api/maintsupplies/import", async (List<MaintSupplyDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng nào." });
            int created = 0, updated = 0, errorCount = 0; var errors = new List<object>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int line = 0;
            foreach (var r in rows)
            {
                line++;
                var code = (r.Code ?? "").Trim();
                if (code == "") { errorCount++; errors.Add(new { line, error = "Thiếu mã." }); continue; }
                if (!seen.Add(code)) { errorCount++; errors.Add(new { line, code, error = "Trùng mã trong file." }); continue; }
                var s = await db.MaintSupplies.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Code == code);
                if (s is null) { s = new MaintSupply { OrgId = t.OrgId, Code = code }; db.MaintSupplies.Add(s); created++; } else updated++;
                s.Name = r.Name; s.StandardUnit = r.StandardUnit; s.CommonUnit = r.CommonUnit; s.UpdatedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { total = rows.Count, created, updated, errorCount, errors });
        }).RequireAuthorization();


        // ===== Hạng mục công việc bảo dưỡng (MaintWorkItem — port 1:1 FrmWorkItems, Admin/Maintenance 2010.HTC) =====
        app.MapGet("/api/maintworkitems", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.MaintWorkItems.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.WorkItemCode.Contains(q!) || x.WorkItemName!.Contains(q!));
            var items = await qry.OrderBy(x => x.WorkItemCode).Take(500).Select(x => new { x.Id, x.WorkItemCode, x.WorkItemName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1289 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkitems", async (MaintWorkItemDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.WorkItemCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã hạng mục." });
            if (string.IsNullOrWhiteSpace((dto.WorkItemName ?? "").Trim())) return Results.BadRequest(new { error = "Chưa nhập tên hạng mục." });
            var row = await db.MaintWorkItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.WorkItemCode == code);
            if (row is null) { row = new MaintWorkItem { OrgId = t.OrgId, WorkItemCode = code }; db.MaintWorkItems.Add(row); }
            row.WorkItemName = dto.WorkItemName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.WorkItemCode, row.WorkItemName, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/maintworkitems/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.MaintWorkItems.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Mã lỗi khiếu nại/chẩn đoán bảo hành (ComplaintErrorCode — port 1:1 FrmMstComplaintAndDiagnosticErrorCodeMng, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/complainterrorcodes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.ComplaintErrorCodes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ErrorCode.Contains(q!) || x.ErrorName!.Contains(q!));
            var items = await qry.OrderBy(x => x.ErrorCode).Take(500)
                .Select(x => new { x.Id, x.ErrorCode, x.ErrorName, x.ErrorDesc, x.ErrorTypeCode, x.WarrantyDate, x.WarrantyKm, x.Remark, x.FlagActive,
                    x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #1287 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/complainterrorcodes", async (ComplaintErrorCodeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var code = (dto.ErrorCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã lỗi." });
            if (string.IsNullOrWhiteSpace((dto.ErrorName ?? "").Trim())) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập tên lỗi." });
            if (dto.WarrantyDate < 0 || dto.WarrantyKm < 0) return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidNegativeValue", message = "Số ngày/km bảo hành không được âm." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });
            var who = user.Identity?.Name ?? partnerUserCode ?? "system";
            var now = DateTime.Now;
            var row = await db.ComplaintErrorCodes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ErrorCode == code);
            if (row is null)
            {
                row = new ComplaintErrorCode { OrgId = t.OrgId, ErrorCode = code, CreatedDate = now, CreatedBy = who };
                db.ComplaintErrorCodes.Add(row);
            }
            row.ErrorName = dto.ErrorName; row.ErrorDesc = dto.ErrorDesc; row.ErrorTypeCode = dto.ErrorTypeCode;
            row.WarrantyDate = dto.WarrantyDate; row.WarrantyKm = dto.WarrantyKm; row.Remark = dto.Remark;
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ErrorCode, row.ErrorName, row.ErrorDesc, row.ErrorTypeCode, row.WarrantyDate, row.WarrantyKm, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/complainterrorcodes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? partnerUserCode) =>
        {
            var row = await db.ComplaintErrorCodes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_MST_ROComplaintDiagnosticError_NotFound" });
            var who = user.Identity?.Name ?? partnerUserCode ?? "system";
            var now = DateTime.Now;
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = now; row.LogLUBy = who; row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapGet("/api/rowarrantytypes", async (AppDbContext db, ITenantContext t, string? typeCode, bool? all) =>
        {
            var qry = db.ROWarrantyTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(typeCode)) qry = qry.Where(x => x.ROWTypeCode == typeCode);
            var rows = await qry.OrderBy(x => x.ROWTypeCode).ThenBy(x => x.ROWTypeDtlCode).Take(1000).AsNoTracking().ToListAsync();
            var typeIds = rows.Select(x => x.Id).ToList();
            var photos = await db.ROWarrantyTypePhotos
                .Where(p => p.OrgId == t.OrgId && typeIds.Contains(p.ROWarrantyTypeId))
                .Select(p => new { p.ROWarrantyTypeId, p.ROWPTCode, p.ROWPTName })
                .ToListAsync();

            var items = rows.Select(x =>
            {
                var photosOfType = photos.Where(p => p.ROWarrantyTypeId == x.Id).ToList();
                return new
                {
                    x.Id, x.ROWTID, x.ROWTypeCode, x.ROWTypeName, x.ROWTypeDtlCode, x.ROWTypeDtlName,
                    // Chuỗi hiển thị dựng đúng như lưới nguồn (loại trừ 4 mã + bỏ qua cặp TC/R).
                    rowPhotoType = BuildWarrantyPhotoTypeDisplay(x.ROWTypeCode, x.ROWTypeDtlCode, photosOfType.Select(p => p.ROWPTCode)),
                    photos = photosOfType.Select(p => new { p.ROWPTCode, p.ROWPTName }),
                    x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt, x.UpdatedBy
                };
            }).ToList();
            return Results.Ok(new { count = items.Count, notFound = items.Count == 0, items });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #774 `Ser_ROWarrantyReport_Create` vs `…_Create_20220218` — HAI BẢN TẠO BÁO CÁO BẢO HÀNH, CẢ HAI LIVE =====
        // `BizCarSv.WarrantyReport.cs`: bản trần `:1813-2223` md5 `fd19d9c6` (387 dòng) ·
        // bản `_20220218` `:2224-2849` md5 `8cdec080` (**585 dòng**). WS gọi **CẢ HAI** (`_biz.Ser_ROWarrantyReport_Create`
        // **và** `_biz.Ser_ROWarrantyReport_Create_20220218`) ⇒ **hai đường tạo song song, không phải bản cũ đã chết**.
        // 🔴 BƯỚC 3B (bắt buộc kỹ — `WarrantyReport.cs` **khác nhau giữa hai máy**: 23124 dòng ở laptop vs **23646** ở 150,
        //   chênh **522** dòng): hai hàm này ở **cùng vị trí** `:1813` và `:2224` trên cả hai máy, và md5 **chuẩn hoá**
        //   khớp từng hàm (`b2f08370…` / `f3aea483…`) ⇒ **chênh lệch nằm ở hàm khác, phía sau vùng này**. An toàn để port.
        //
        // 🔴🔴🔴 **BẢN CŨ KHÔNG CÓ MỘT GUARD NÀO — VÀ NÓ VẪN ĐANG NHẬN LỜI GỌI**
        //   Đếm theo luật ba nguồn (#747 + #760) trên **bản trần**: `CMyException.Raise` = **0** · `this.Check*` = **0** ·
        //   `my*_Check*` = **0**. Áp luật #403 (phải trích TRỌN region trước khi tuyên bố), region `Check` của nó **đủ 5 dòng**:
        //     `#region // Check` / `//` / `string strTDate = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");` / `//` / `#endregion`
        //   ⇒ Region mang tên "Check" nhưng nội dung là **một phép gán ngày** — không phải comment rỗng (dạng d ở #728),
        //     không phải mã bị comment trọn (dạng e ở #736), mà là **mã KHÁC được để nhầm chỗ**. Đây là **dạng thứ TÁM**
        //     của họ "guard vắng mặt", và là dạng **khó thấy nhất bằng grep** vì region không hề rỗng.
        //   Bản `_20220218` cùng chỗ đó có **6 `CMyException.Raise` + 2 `this.Check*`**, mở đầu bằng
        //     `this.CheckROExistROWarrantyReport(_dbDealer, ref alParamsCoupleError, strROID, out dt_WarrantyCceck)`
        //     (giữ nguyên lỗi chính tả `dt_WarrantyCceck`) ⇒ **chặn tạo trùng báo cáo bảo hành cho cùng một lệnh sửa chữa**.
        //   ⇒ **Tạo qua đường cũ thì bỏ qua toàn bộ kiểm tra, kể cả chống trùng.** Hai đường cùng ghi một bảng.
        //
        // 🔴🔴 **BỐN THAM SỐ CHỈ CÓ Ở BẢN MỚI**: `strROWTID` · `strErrorCodePN` · `strErrorCodeCD` · `strPartIDError`
        //   ⇒ bản cũ **không nhận** mã lỗi phụ tùng / mã lỗi chẩn đoán ⇒ báo cáo tạo bằng đường cũ **thiếu hẳn** những
        //     trường mà HMC dùng để xét duyệt. Sáu guard của bản mới đều xoay quanh bốn trường này:
        //       ① `dtDB_ROWTID.Rows.Count == 0` → `Ser_WarrantyReport_**Update**_InvalidROWTID` ← **mã lỗi mang chữ "Update"
        //          trong một hàm Create** (nhãn chép nhầm, họ #741/#744/#755/#770);
        //       ② `…Create_InvalidROWTID` · ③ `…InvalidErrorCodePN` · ④ `…InvalidErrorCodeCD` · ⑤⑥ `…InvalidPartIDError` (hai lần).
        //   ⚪ Ba guard ③④⑤ bọc trong `if (!StringUtils.IsEmpty(...))` ⇒ **chỉ kiểm khi có nhập** — đúng ý cho trường tuỳ chọn.
        // 🔴 **HẰNG ≠ GIÁ TRỊ**: guard cuối so `strROWTypeDtlCode` với `Constants.Ser_MST_ROWarrantyType_ROWTypeDtlCode.**A**`.
        //   Mở hằng (`TERP.Constants/Const.Main.cs:505-513`) ra bảng đầy đủ, **nguyên văn cả chú thích tiếng Việt**:
        //     `A` = Báo cáo bảo hành AVN · `B` = bình ắc quy · `P` = sơn · `W` = **thông thường** · `S` = bảo hành phụ tùng ·
        //     `R` = bảo hành thiện chí · `C` = bản tin/chiến dịch/Bản tin kỹ thuật.
        //   ⇒ Bảy loại báo cáo bảo hành; guard chỉ tách riêng loại **`A`** ⇒ sáu loại còn lại đi chung một nhánh.
        // 📌 Mini chưa có đường TẠO báo cáo bảo hành (chỉ có các endpoint đọc/báo cáo trên `ServiceWarrantyClaims`)
        //   ⇒ endpoint dưới đây port theo **bản CÓ guard** (`_20220218`), và nêu rõ bản cũ vẫn sống.
        app.MapPost("/api/servicewarrantyclaims", async (WarrantyClaimCreateDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var roId = (dto.ROID ?? "").Trim();
            if (roId.Length == 0) return Results.BadRequest(new { error = "Chưa nhập ROID." });
            // Guard của bản _20220218: CheckROExistROWarrantyReport — chống TRÙNG báo cáo cho cùng một lệnh sửa chữa.
            var existed = await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == t.OrgId && x.ROID == roId);
            if (existed)
                return Results.BadRequest(new
                {
                    error = "CheckROExistROWarrantyReport",
                    message = "Lệnh sửa chữa này đã có báo cáo bảo hành.",
                    sourceLegacyPathSkipsThis = "duong cu Ser_ROWarrantyReport_Create KHONG co guard nay va van dang LIVE",
                });
            var typeDtl = (dto.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
            var validTypes = new[] { "A", "B", "P", "W", "S", "R", "C" };
            if (typeDtl.Length > 0 && !validTypes.Contains(typeDtl))
                return Results.BadRequest(new { error = "ROWTypeDtlCode không hợp lệ.", validTypes });
            var claim = new ServiceWarrantyClaim
            {
                OrgId = t.OrgId,
                ROWNo = "ROW" + DateTime.Now.ToString("yyMMddHHmmss"),
                ROID = roId, RONo = dto.RONo, DealerCode = dto.DealerCode?.Trim().ToUpperInvariant(),
                ROWTypeCode = dto.ROWTypeCode, ROWTypeDtlCode = typeDtl.Length > 0 ? typeDtl : null,
                ROWTID = dto.ROWTID, ErrorCodePN = dto.ErrorCodePN, ErrorCodeCD = dto.ErrorCodeCD,
                PartIDError = dto.PartIDError, Description = dto.Description,
                WarrantyStatus = "PEND", HMCApiStatus = "",
                // #1164 SUA BUG THAT: nguon Ser_ROWarrantyReport_Create_20220218 (WarrantyReport.cs:2015-2354) ghi
                // CreatedBy/LogLUDateTime/LogLUBy = strPartnerUserCode (actor server) — port cu hard-code
                // CreatedBy = "api" va bo sot ca LogLUDateTime/LogLUBy (cot da co tu #1144).
                CreatedBy = (partnerUserCode ?? "system").Trim(),
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.ServiceWarrantyClaims.Add(claim);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                claim.ROWNo, claim.ROID, claim.ROWTypeDtlCode,
                sourceHasTwoLivePaths = "WS goi CA HAI: Ser_ROWarrantyReport_Create (ban tran, 0 guard) va _Create_20220218 (6 Raise + 2 this.Check) => tao qua duong cu bo qua moi kiem tra, ke ca chong trung",
                sourceLegacyCheckRegionHoldsUnrelatedCode = "dang thu TAM cua ho guard vang mat: region ten Check nhung noi dung la mot phep gan ngay (strTDate), khong phai comment rong (#728 dang d) cung khong phai ma bi comment tron (#736 dang e)",
                sourceLegacyMissesFourFields = "ban cu KHONG nhan strROWTID / strErrorCodePN / strErrorCodeCD / strPartIDError => bao cao thieu han cac truong HMC dung de xet duyet",
                sourceErrorLabelSaysUpdateInsideCreate = "guard dau tien cua ban moi nem Ser_WarrantyReport_Update_InvalidROWTID trong mot ham Create => nhan chep nham",
                sourceSevenReportTypes = "Const.Main.cs:505-513 — A=AVN, B=binh ac quy, P=son, W=thong thuong, S=bao hanh phu tung, R=bao hanh thien chi, C=ban tin/chien dich; guard chi tach rieng loai A",
                twoMachinesVerified = "WarrantyReport.cs lech 522 dong giua hai may (23124 vs 23646) nhung hai ham nay cung vi tri va md5 chuan hoa khop => chenh lech nam o ham khac",
                // ===== 🔴🔴🔴 #798 CÒN BẢN THỨ BA VÀ THỨ TƯ — CẢ HAI ĐỀU CHẾT =====
                fourVariantsNotTwo = "#798: ngoai ban tran (LIVE) va _20220218 (LIVE) con Ser_ROWarrantyReport_Create_20230220 (:2850-3547 md5 eaccd415, 657 dong) va Ser_ROWarrantyReport_Create_Old (:3548-3907 md5 21ac9a8e, 337 dong). Quet ca ba duong vao (2 WS + ClientService, loai dong comment): KHONG AI GOI hai ban nay => CHET",
                deadNewestVersionIsATimeBomb = "#798: ban _20230220 la ban MOI NHAT ma lai CHET. No BO dong dt_Warranty.Rows[0][HMCApiStatus] = TConst.HMCApiStatus.Pending (= P) — dong nay CHI co o ban _20220218 dang LIVE. Neu ai do repoint WS sang ban 2023 vi thay no day du hon, bao cao bao hanh se KHONG duoc danh dau cho gui HMC => KHONG BAO GIO GUI LEN HANG. Min hen gio",
                deadVersionSnapshotsCarAndCustomer = "#798: ban _20230220 them 13 cot chup anh tai thoi diem lap: xe (ModelID, PlateNo, FrameNo, EngineNo, ColorCode, TradeMarkCode, BatteryNo, SerialNo, WarrantyRegistrationDate, WarrantyExpiresDate, WarrantyKM) va khach (CusMobile, CusTaxCode). Nghiep vu DONG BANG thong tin xe da viet xong nhung KHONG CHAY => ban LIVE van phai doc sang Ser_Car, nen xe doi bien/doi chu thi bao cao bao hanh CU hien thong tin MOI",
                deadVersionShrinksTwoColumns = "#798 HANG khac GIA TRI: ban LIVE chi dinh CusRequest va CarStatus la nvarchar(1500) (co comment //TConst.BizMix.Default_DBColType ngay canh => tac gia DA CAN NHAC va bo mac dinh). Ban _20230220 quay lai dung Default_DBColType = nvarchar(400) (TERP.Constants/CampaignMarketing/Const.Main.BE.cs:11) => CAT CUT 1100 ky tu yeu cau khach hang va tinh trang xe. Ban 2023 QUAY NGUOC mot sua loi da co",
                deadVersionHasDuplicatedParams = "#798: trong alParamsCoupleError cua ban _20230220, strCusName / strCusAddress / strCusTel xuat hien HAI lan (khoi Khach Hang moi + khoi cu chua xoa) => dau vet chep-dan chua don",
                fourthNamingShape = "#798: _Create_Old — chu Old viet hoa, KHONG co ngay. Day la khuon dat ten THU TU ngoai ba khuon da dem o #797 (_New<ngay> / <ngay> dinh lien / _<ngay> / _old<ngay>); ban nay 337 dong, Raise=0, SaveData=2 va cung CHET",
            });
        }).RequireAuthorization();

        app.MapPost("/api/rowarrantytypes", async (
            ROWarrantyTypeDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var tc = (dto.ROWTypeCode ?? "").Trim().ToUpperInvariant();
            var dc = (dto.ROWTypeDtlCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(tc)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã loại bảo hành." });
            if (string.IsNullOrWhiteSpace(dc)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", message = "Chưa nhập mã loại chi tiết." });
            if (!string.IsNullOrWhiteSpace(dto.FlagActive) && dto.FlagActive != "0" && dto.FlagActive != "1")
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ được là 0 hoặc 1." });

            var photoLines = (dto.Photos ?? new()).Where(p => !string.IsNullOrWhiteSpace(p.ROWPTCode)).ToList();
            var duplicatedPhoto = photoLines
                .GroupBy(p => p.ROWPTCode!.Trim().ToUpperInvariant())
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicatedPhoto is not null)
                return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_DUPLICATE_VALUE", message = $"Loại ảnh '{duplicatedPhoto.Key}' bị trùng!" });

            var who = (user.Identity?.Name ?? "system").Trim();
            var now = DateTime.Now;
            var row = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ROWTypeCode == tc && x.ROWTypeDtlCode == dc);
            if (row is null)
            {
                row = new ROWarrantyType
                {
                    OrgId = t.OrgId,
                    ROWTypeCode = tc,
                    ROWTypeDtlCode = dc,
                    CreatedDate = now,
                    CreatedBy = who
                };
                db.ROWarrantyTypes.Add(row);
            }
            row.ROWTypeName = dto.ROWTypeName;
            row.ROWTypeDtlName = dto.ROWTypeDtlName;
            if (!string.IsNullOrWhiteSpace(dto.ROWTID)) row.ROWTID = dto.ROWTID!.Trim();
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            row.UpdatedBy = who;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();   // cần Id trước khi ghi bảng chi tiết

            // Chỉ thay danh sách loại ảnh khi client CÓ gửi lên — không gửi = giữ nguyên.
            if (dto.Photos is not null)
            {
                db.ROWarrantyTypePhotos.RemoveRange(
                    db.ROWarrantyTypePhotos.Where(p => p.OrgId == t.OrgId && p.ROWarrantyTypeId == row.Id));
                foreach (var line in photoLines)
                    db.ROWarrantyTypePhotos.Add(new ROWarrantyTypePhoto
                    {
                        OrgId = t.OrgId,
                        ROWarrantyTypeId = row.Id,
                        ROWPTCode = line.ROWPTCode!.Trim().ToUpperInvariant(),
                        ROWPTName = line.ROWPTName
                    });
                // Cột chuỗi hiển thị được dựng lại cho khớp bảng chi tiết.
                row.ROWPhotoType = BuildWarrantyPhotoTypeDisplay(tc, dc, photoLines.Select(p => p.ROWPTCode!.Trim().ToUpperInvariant()));
                await db.SaveChangesAsync();
            }

            return Results.Ok(new { row.Id, row.ROWTID, row.ROWTypeCode, row.ROWTypeDtlCode, photos = photoLines.Count, row.ROWPhotoType, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, row.UpdatedBy });
        }).RequireAuthorization();


        app.MapPost("/api/rowarrantytypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.ROWarrantyTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id, error = "ErrCarSv.Ser_MST_ROWarrantyType_NotFound" });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1207 SUA BUG THAT: nhat quan voi POST cung bang (ghi UpdatedBy vo dieu kien moi lan luu) —
            // toggle truoc do khong dong dau nguoi thao tac (nguon chi co Ser_MST_ROWarrantyType_Get, khong
            // co ham Update/Save nao — quy uoc UpdatedBy la cua Mini, giu nhat quan giua hai duong ghi).
            row.UpdatedBy = user.Identity?.Name;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, row.UpdatedBy });
        }).RequireAuthorization();


        // ===== #146 Khoang/ngăn kho (CompartmentMst — port 1:1 FrmMst_Compartment, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/compartmentmsts", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.CompartmentMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.CompartmentCode.Contains(q!) || x.CompartmentName!.Contains(q!));
            var items = await qry.OrderBy(x => x.CompartmentCode).Take(500)
                .Select(x => new { x.Id, x.CompartmentCode, x.CompartmentName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #146 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/compartmentmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.CompartmentMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CompartmentCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Compartment_NotFound", compartmentCode = c });
            return Results.Ok(new { row.Id, row.CompartmentCode, row.CompartmentName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/compartmentmsts", async (CompartmentMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.CompartmentCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "CompartmentCode", message = "Chưa nhập mã khoang." });
            var name = (dto.CompartmentName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "CompartmentName", message = "Chưa nhập tên khoang." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.CompartmentMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CompartmentCode == code);
            if (row is null)
            {
                row = new CompartmentMst
                {
                    OrgId = t.OrgId,
                    CompartmentCode = code,
                    CompartmentName = name,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.CompartmentMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.CompartmentCode, row.CompartmentName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.CompartmentName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.CompartmentCode, row.CompartmentName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/compartmentmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.CompartmentMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Compartment_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.CompartmentCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/compartmentmsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.CompartmentMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CompartmentCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Compartment_NotFound", compartmentCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.CompartmentCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/compartmentmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.CompartmentMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CompartmentCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Compartment_NotFound", compartmentCode = c });
            db.CompartmentMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #146 Nhân viên (StaffMst — port 1:1 FrmMst_Staff, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/staffmsts", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.StaffMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StaffCode.Contains(q!) || x.StaffName!.Contains(q!));
            var items = await qry.OrderBy(x => x.StaffCode).Take(500)
                .Select(x => new { x.Id, x.StaffCode, x.StaffName, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #146 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/staffmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.StaffMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Staff_StaffCode_NotFound", staffCode = c });
            return Results.Ok(new { row.Id, row.StaffCode, row.StaffName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/staffmsts", async (StaffMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.StaffCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "StaffCode", message = "Chưa nhập mã nhân viên." });
            var name = (dto.StaffName ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "StaffName", message = "Chưa nhập tên nhân viên." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.StaffMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == code);
            if (row is null)
            {
                row = new StaffMst
                {
                    OrgId = t.OrgId,
                    StaffCode = code,
                    StaffName = name,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.StaffMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.StaffCode, row.StaffName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.StaffName = name;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.StaffName, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/staffmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.StaffMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Staff_StaffCode_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/staffmsts/{code}/toggle", async (string code, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.StaffMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Staff_StaffCode_NotFound", staffCode = c });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.StaffCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/staffmsts/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.StaffMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.StaffCode == c);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_Staff_StaffCode_NotFound", staffCode = c });
            db.StaffMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = c });
        }).RequireAuthorization();


        // ===== #146 Giới hạn giá công phát sinh theo loại BH chi tiết (ExtraWorkLimitationMst — port 1:1 FrmMstExtraWorkLimitationMng, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/extraworklimitationmsts", async (AppDbContext db, ITenantContext t, string? code, bool? all) =>
        {
            var qry = db.ExtraWorkLimitationMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(code)) qry = qry.Where(x => x.ExtraWorkCode == code);
            var items = await qry.OrderBy(x => x.ExtraWorkCode).ThenBy(x => x.WarrantyDtlCode).Take(1000)
                .Select(x => new { x.Id, x.ExtraWorkCode, x.ExtraWorkName, x.WarrantyDtlCode, x.MaxPrice, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #146 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/extraworklimitationmsts/{extraWorkCode}/{warrantyDtlCode}", async (string extraWorkCode, string warrantyDtlCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (extraWorkCode ?? "").Trim().ToUpperInvariant();
            var dtl = (warrantyDtlCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraWorkLimitationMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code && x.WarrantyDtlCode == dtl);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArisingQuota_NotFound", extraWorkCode = code, warrantyDtlCode = dtl });
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.ExtraWorkName, row.WarrantyDtlCode, row.MaxPrice, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraworklimitationmsts", async (ExtraWorkLimitationMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.ExtraWorkCode ?? "").Trim().ToUpperInvariant();
            var dtl = (dto.WarrantyDtlCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "ExtraWorkCode", message = "Chưa nhập mã công phát sinh." });
            if (string.IsNullOrWhiteSpace(dtl)) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_EMPTY_VALUE", field = "WarrantyDtlCode", message = "Chưa chọn loại BH chi tiết." });
            if (dto.MaxPrice < 0) return Results.BadRequest(new { error = "ErrHTC.MSG_WARNING_NOT_NUMERIC", field = "MaxPrice", message = "Giá tối đa không được âm." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.ExtraWorkLimitationMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code && x.WarrantyDtlCode == dtl);
            if (row is null)
            {
                row = new ExtraWorkLimitationMst
                {
                    OrgId = t.OrgId,
                    ExtraWorkCode = code,
                    ExtraWorkName = dto.ExtraWorkName,
                    WarrantyDtlCode = dtl,
                    MaxPrice = dto.MaxPrice,
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.ExtraWorkLimitationMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.ExtraWorkCode, row.ExtraWorkName, row.WarrantyDtlCode, row.MaxPrice, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            row.ExtraWorkName = dto.ExtraWorkName;
            row.MaxPrice = dto.MaxPrice;
            row.FlagActive = fa;
            row.LogLUDateTime = now;
            row.LogLUBy = who;
            row.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.ExtraWorkName, row.WarrantyDtlCode, row.MaxPrice, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/extraworklimitationmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.ExtraWorkLimitationMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArisingQuota_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.WarrantyDtlCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/extraworklimitationmsts/{extraWorkCode}/{warrantyDtlCode}/toggle", async (string extraWorkCode, string warrantyDtlCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (extraWorkCode ?? "").Trim().ToUpperInvariant();
            var dtl = (warrantyDtlCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraWorkLimitationMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code && x.WarrantyDtlCode == dtl);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArisingQuota_NotFound", extraWorkCode = code, warrantyDtlCode = dtl });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.ExtraWorkCode, row.WarrantyDtlCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/extraworklimitationmsts/{extraWorkCode}/{warrantyDtlCode}", async (string extraWorkCode, string warrantyDtlCode, AppDbContext db, ITenantContext t) =>
        {
            var code = (extraWorkCode ?? "").Trim().ToUpperInvariant();
            var dtl = (warrantyDtlCode ?? "").Trim().ToUpperInvariant();
            var row = await db.ExtraWorkLimitationMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.ExtraWorkCode == code && x.WarrantyDtlCode == dtl);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Ser_MST_ROWorkArisingQuota_NotFound", extraWorkCode = code, warrantyDtlCode = dtl });
            db.ExtraWorkLimitationMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { extraWorkCode = code, warrantyDtlCode = dtl } });
        }).RequireAuthorization();


        // ===== Gia hạn bảo hành theo VIN (WarrantyExtensionDateLog — port 1:1 FrmMstWarrantyExtensionDateMng, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/warrantyextensiondatelogs", async (AppDbContext db, ITenantContext t, string? vin, bool? all) =>
        {
            var qry = db.WarrantyExtensionDateLogs.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(vin)) qry = qry.Where(x => x.VIN.Contains(vin!.ToUpperInvariant()));
            var items = await qry.OrderByDescending(x => x.Id).Take(500)
                .Select(x => new
                {
                    x.Id, x.ROWRID, x.VIN, x.ExtCategoryCode, x.ExtCategoryName, x.ExtensionDate,
                    x.Remark, x.FlagActive, x.CreatedAt, x.CreatedBy, x.UpdatedAt, x.UpdatedBy
                }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // Upsert đúng khoá nguồn: CẶP (VIN, mã loại gia hạn).
        // Nguồn tra `where t.VIN = @VIN and t.WrtReneCateCode = @code`; có → CẬP NHẬT, không → THÊM MỚI.
        app.MapPost("/api/warrantyextensiondatelogs", async (
            WarrantyExtensionDateLogDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            var extCategoryCode = (dto.ExtCategoryCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vin)) return Results.BadRequest(new { error = "Chưa nhập số VIN." });
            // Mã loại gia hạn là nửa còn lại của khoá — thiếu thì không xác định được đang gia hạn loại nào.
            if (string.IsNullOrWhiteSpace(extCategoryCode)) return Results.BadRequest(new { error = "Chưa chọn loại gia hạn bảo hành." });
            if (dto.ExtensionDate is null) return Results.BadRequest(new { error = "Chưa nhập ngày gia hạn." });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            var row = await db.WarrantyExtensionDateLogs
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.ExtCategoryCode == extCategoryCode);
            var isNew = row is null;
            if (row is null)
            {
                row = new WarrantyExtensionDateLog
                {
                    OrgId = t.OrgId, VIN = vin, ExtCategoryCode = extCategoryCode,
                    FlagActive = "1", CreatedAt = now, CreatedBy = actor,
                    // Tên loại gia hạn chỉ ghi khi THÊM MỚI — nhánh cập nhật của nguồn không đụng cột này.
                    ExtCategoryName = dto.ExtCategoryName
                };
                db.WarrantyExtensionDateLogs.Add(row);
            }

            // Nhánh cập nhật của nguồn chỉ ghi đúng 4 cột: Remark, WrtReneDate, LogLUDateTime, LogLUBy.
            // Ghi chú để TRỐNG thì nguồn set NULL (xoá ghi chú cũ), chứ không giữ nguyên giá trị cũ.
            row.Remark = string.IsNullOrWhiteSpace(dto.Remark) ? null : dto.Remark;
            row.ExtensionDate = dto.ExtensionDate;
            row.UpdatedAt = now;
            row.UpdatedBy = actor;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;

            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VIN, row.ExtCategoryCode, row.ExtensionDate, row.FlagActive, created = isNew });
        }).RequireAuthorization();


        app.MapPost("/api/warrantyextensiondatelogs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.WarrantyExtensionDateLogs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            // #1201 SUA BUG THAT: cong POST /api/warrantyextensiondatelogs cung bang ghi CA UpdatedAt lan
            // UpdatedBy (ánh xạ tu LogLUDateTime/LogLUBy nguon, ghi vo dieu kien moi lan luu) — toggle truoc day
            // chi co UpdatedAt, thieu UpdatedBy.
            row.UpdatedBy = user.Identity?.Name;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();

        app.MapGet("/api/serassignmentworks/{roNo}", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var h = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (h is null) return Results.Ok(new { roNo, exists = false, stages = Array.Empty<object>() });
            // #405 đọc từ cột RỘNG; `stages` giữ hình JSON cũ (dẫn xuất) cho trang.
            var stages = assignmentWorkStages.Select(sc => { var s = SawStage(h, sc); return new { StageCode = sc, CavityId = s.Cav, PlanStart = s.PS, PlanFinish = s.PF, ActualStart = s.AS, ActualFinish = s.AF }; })
                .Where(s => s.CavityId != null || s.PlanStart != null || s.PlanFinish != null || s.ActualStart != null || s.ActualFinish != null).ToList();
            var wide = new {
                    h.SCCCavityID, h.SCCPlanStartDTime, h.SCCPlanFinishDTime, h.SCCActualStartDTime, h.SCCActualFinishDTime,
                    h.SCDCavityID, h.SCDPlanStartDTime, h.SCDPlanFinishDTime, h.SCDActualStartDTime, h.SCDActualFinishDTime,
                    h.SCNCavityID, h.SCNPlanStartDTime, h.SCNPlanFinishDTime, h.SCNActualStartDTime, h.SCNActualFinishDTime,
                    h.SCSCavityID, h.SCSPlanStartDTime, h.SCSPlanFinishDTime, h.SCSActualStartDTime, h.SCSActualFinishDTime,
                    h.SCDBCavityID, h.SCDBPlanStartDTime, h.SCDBPlanFinishDTime, h.SCDBActualStartDTime, h.SCDBActualFinishDTime,
                    h.SCLRCavityID, h.SCLRPlanStartDTime, h.SCLRPlanFinishDTime, h.SCLRActualStartDTime, h.SCLRActualFinishDTime,
                    h.SCKSCCavityID, h.SCKSCPlanStartDTime, h.SCKSCPlanFinishDTime, h.SCKSCActualStartDTime, h.SCKSCActualFinishDTime,
                    h.WorkTypeStart, h.WorkTypeFinish, h.CreateDTime, h.CreateBy, h.LogLUDateTime, h.LogLUBy };
            var engineers = await db.SerAssignmentWorkEngineers.Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == h.Id)
                .Select(x => new { x.EngineerNo, x.WorkType, x.UpdatedAt, x.UpdatedBy }).ToListAsync();
            return Results.Ok(new { roNo, exists = true, h.UpdatedAt, assignment = wide, stages, engineers });
        }).RequireAuthorization();


        // Danh sách kỹ thuật viên phân công cho RO + hiệu ứng tự sinh sang từng hạng mục dịch vụ.
        app.MapGet("/api/serassignmentworks/{roNo}/engineers", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var h = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (h is null) return Results.NotFound(new { roNo });
            var engineers = await db.SerAssignmentWorkEngineers.Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == h.Id)
                .Select(x => new { x.EngineerNo, x.WorkType }).ToListAsync();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == roNo);
            // ===== 🔴🔴 #624 PARITY `SerROServiceItemsEngineerGet` / `_WH` — **LỌC THEO ĐẠI LÝ GIẾT CẢ HAI `left join`** =====
            // 3B: `BizCarSv.WH.cs:1602` md5 `956c3e06` · `Service01.cs:12934` md5 `362b54b7` — **cả hai KHỚP 2 máy**.
            // Nguồn (giống nhau ở hai cổng trừ đúng một dòng, xem dưới):
            //     `SELECT ris.*, se.EngineerID/No/Name, sgr.GroupRID/No/Name`
            //     `FROM Ser_ROServiceItems rs inner join Ser_ROServiceItemsEngineer ris on rs.ItemID = ris.ItemID`
            //     `**left join** Ser_Engineer se on ris.EngineerID = se.EngineerID`
            //     `**left join** Ser_GroupRepair sgr on **se**.GroupRID = sgr.GroupRID`
            //     `where (1=1) …ROID… …**sgr.DealerCode**… …**se.DealerCode**…`
            //
            // 🔴🔴🔴 **CẢ HAI `left join` ĐỀU CHẾT** (luật #414, câu hỏi thứ ba — `WHERE` có điều kiện trên bảng LEFT):
            //   `BuildClause("and", "**sgr**.DealerCode", …)` và `BuildClause("and", "**se**.DealerCode", …)` nằm ngay
            //   trong `where` ⇒ hễ người dùng lọc theo đại lý (màn kho **luôn** lọc), hai `left join` hoá **INNER**:
            //     · hạng mục có **KTV đã bị xoá** khỏi danh mục ⇒ **mất dòng**;
            //     · KTV **chưa gán nhóm sửa chữa** ⇒ `sgr` rỗng ⇒ **cũng mất dòng**.
            //   ⚠️ Đây là màn **xem ai đã làm hạng mục nào** trên lệnh sửa chữa ⇒ mất dòng nghĩa là **hạng mục trông
            //     như chưa có người làm**, trong khi dữ liệu phân công **vẫn còn nguyên** trong bảng.
            // 🔴 **HAI ĐIỀU KIỆN, MỘT GIÁ TRỊ**: cùng `strDealerCodeConditionList` được đưa vào **hai** `BuildClause`
            //   khác bảng ⇒ đòi **KTV và nhóm sửa chữa PHẢI CÙNG** thuộc đại lý đó. KTV của đại lý A nằm trong một
            //   nhóm đăng ký ở đơn vị khác ⇒ **rơi**. Một ô nhập, hai ràng buộc — người dùng không hề biết.
            // 🔴 **`sgr` NỐI QUA `se`, KHÔNG NỐI THẲNG** (`on **se**.GroupRID = sgr.GroupRID`) ⇒ hai `left join`
            //   **mắc xích**: `se` rỗng thì `sgr` chắc chắn rỗng ⇒ một lần hỏng kéo theo lần thứ hai.
            // 🔴 **DIFF hai cổng đúng MỘT dòng**: bản đại lý `left join **[@strDBName_CommonCenter].[dbo]**.Ser_GroupRepair`,
            //   bản `_WH` `left join **Ser_GroupRepair**` (cục bộ). ⇒ **CA THỨ BA trong lượt này** (#619 `sys_user`,
            //   #621 `ser_mst_Model`+`sys_user`, nay `Ser_GroupRepair`) ⇒ **đếm được**: phân kỳ danh mục là **theo CỔNG**,
            //   không phải một đợt di trú theo thời gian (xem phần RÚT LẠI ở #619).
            // 🔴 `#region //Check` **RỖNG** ở cả hai bản (trích theo #403) · **không `ORDER BY`** · `SELECT ris.*`.
            // 📌 MiniHTC: `GroupRepair` **không có cột `DealerCode`** ⇒ **không mô phỏng được** ràng buộc thứ hai —
            //   ghi nợ, không bịa. Port **giữ mọi dòng phân công** và đếm số dòng nguồn sẽ nuốt.
            // 📌 Lượt PARITY — vá endpoint đã có, **không** tăng bộ đếm màn.
            var rawItemEngineers = ro is null ? new List<RoServiceItemEngineer>() : await db.RoServiceItemEngineers
                .Where(e => e.OrgId == t.OrgId && db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id).Select(i => i.Id).Contains(e.RoServiceItemId))
                .ToListAsync();
            var engMst = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.EngineerNo, x.EngineerName, x.GroupRID, x.DealerCode }).ToListAsync();
            var groups = await db.GroupRepairs.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.Id, x.GroupRNo, x.GroupRName }).ToListAsync();
            var itemEngineers = rawItemEngineers.Select(e =>
            {
                var se = engMst.FirstOrDefault(x => x.EngineerNo == e.EngineerNo);
                var gr = se?.GroupRID == null ? null : groups.FirstOrDefault(g => g.Id == se.GroupRID);
                return (object)new
                {
                    e.SerCode, e.EngineerNo,
                    engineerName = se?.EngineerName,
                    engineerDealerCode = se?.DealerCode,
                    groupRID = se?.GroupRID,
                    groupRName = gr?.GroupRName,
                    wouldBeDroppedBySource = se is null || gr is null,
                };
            }).ToList();
            var droppedByDealerFilter = rawItemEngineers.Count(e =>
            {
                var se = engMst.FirstOrDefault(x => x.EngineerNo == e.EngineerNo);
                return se is null || se.GroupRID == null || !groups.Any(g => g.Id == se.GroupRID);
            });
            return Results.Ok(new
            {
                roNo, count = engineers.Count, engineers, itemEngineers,
                // ===== #624 =====
                droppedByDealerFilterInSource = droppedByDealerFilter,
                bothLeftJoinsKilledByWhere = "BuildClause(and, sgr.DealerCode, …) va BuildClause(and, se.DealerCode, …) nam ngay trong where => he loc theo dai ly (man kho LUON loc), hai left join hoa INNER: hang muc co KTV da bi xoa khoi danh muc MAT DONG, va KTV chua gan nhom sua chua cung MAT DONG (luat #414 cau hoi thu ba)",
                whyItMatters = "day la man xem AI DA LAM hang muc nao tren lenh sua chua => mat dong nghia la hang muc trong nhu chua co nguoi lam, trong khi du lieu phan cong VAN CON NGUYEN trong bang",
                oneInputTwoConstraints = "cung mot strDealerCodeConditionList duoc dua vao HAI BuildClause khac bang => doi KTV VA nhom sua chua PHAI CUNG thuoc dai ly do; KTV cua dai ly A nam trong nhom dang ky o don vi khac se ROI — nguoi dung khong he biet",
                chainedLeftJoins = "sgr noi qua se (on se.GroupRID = sgr.GroupRID) chu khong noi thang => hai left join MAC XICH: se rong thi sgr chac chan rong",
                thirdEvidenceOfPerGatewayCatalogSplit = "DIFF hai cong dung MOT dong: ban dai ly doc [CommonCenter].[dbo].Ser_GroupRepair, ban _WH doc Ser_GroupRepair cuc bo => ca thu BA trong luot nay (#619 sys_user, #621 ser_mst_Model+sys_user, #624 Ser_GroupRepair) => DEM DUOC rang phan ky danh muc la THEO CONG",
                checkRegionEmptyInBothVariants = true,
                noOrderByInSource = true,
                groupRepairHasNoDealerCodeInMini = "MiniHTC: GroupRepair khong co cot DealerCode => KHONG mo phong duoc rang buoc thu hai (sgr.DealerCode) — ghi NO, khong bia",
            });
        }).RequireAuthorization();


        // ===== #1539 KỸ THUẬT VIÊN THEO HẠNG MỤC DỊCH VỤ (bản KHO) `SerROServiceItemsEngineerGet_WH` =====
        // (`BizCarSv.WH.cs:1298-1420`, LIVE WS `HTCWSCarSv/WSCarSv.asmx.cs:31758` gọi THẲNG không hậu tố).
        // GREP TRƯỚC: Mini có endpoint RO detail (chứa khối `itemEngineers` + ghi chú parity #624) nhưng
        //   **KHÔNG** có route nào port WebMethod này (grep `SerROServiceItemsEngineerGet_WH` = 0 hit ngoài ghi chú) ⇒ GAP thật.
        // 🔴 BẢN ANH EM của `SerROServiceItemsEngineerGet` (bản đại lý, `Service01.cs:12039`): diff hai cổng đúng MỘT dòng
        //   — bản đại lý `left join [CommonCenter].[dbo].Ser_GroupRepair`, bản `_WH` `left join Ser_GroupRepair` (cục bộ).
        //   MiniHTC một CSDL ⇒ cùng kết quả; giữ HAI route riêng để phủ đủ hai WebMethod (bài học #560).
        // 🔴🔴🔴 CẢ HAI `left join` ĐỀU CHẾT (luật #414, câu hỏi thứ ba — WHERE có điều kiện trên bảng LEFT):
        //   `BuildClause("and", "sgr.DealerCode", …)` và `BuildClause("and", "se.DealerCode", …)` nằm ngay trong `where`
        //   ⇒ hễ người dùng lọc theo đại lý (màn kho LUÔN lọc), hai `left join` hoá INNER: hạng mục có KTV đã bị xoá
        //   khỏi danh mục MẤT DÒNG; KTV chưa gán nhóm sửa chữa cũng MẤT DÒNG.
        // 🔴 HAI ĐIỀU KIỆN, MỘT GIÁ TRỊ: cùng `strDealerCodeConditionList` đưa vào HAI `BuildClause` khác bảng ⇒ đòi
        //   KTV VÀ nhóm sửa chữa PHẢI CÙNG thuộc đại lý đó. Một ô nhập, hai ràng buộc — người dùng không hề biết.
        // 🔴 `sgr` NỐI QUA `se`, KHÔNG NỐI THẲNG (`on se.GroupRID = sgr.GroupRID`) ⇒ hai `left join` MẮC XÍCH.
        // 🔴 `#region //Check` RỖNG · **không `ORDER BY`** · `SELECT ris.*`.
        // 📌 MiniHTC: `GroupRepair` **không có cột `DealerCode`** ⇒ **không mô phỏng được** ràng buộc thứ hai — ghi nợ,
        //   không bịa. Port **giữ mọi dòng phân công** và đếm số dòng nguồn sẽ nuốt.
        // Entity `RoServiceItem`/`RoServiceItemEngineer`/`ServiceEngineer`/`GroupRepair` đã đủ cột ⇒ KHÔNG cần §12.
        app.MapGet("/api/report/ro-service-items-engineer-wh", async (AppDbContext db, ITenantContext t,
            string? roId, string? dealerCode) =>
        {
            var roIds = (roId ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => long.TryParse(s, out var v) ? v : (long?)null).Where(v => v.HasValue).Select(v => v!.Value).ToList();

            var rawItemEngineers = await db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var items = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId)
                .Select(i => new { i.Id, i.RoId, i.SerCode }).ToListAsync();
            var itemById = items.ToDictionary(i => i.Id);

            // Nguồn: inner join Ser_ROServiceItems rs on rs.ItemID = ris.ItemID ⇒ ris không có hạng mục khớp thì MẤT.
            var joined = rawItemEngineers
                .Where(e => itemById.ContainsKey(e.RoServiceItemId))
                .Where(e => roIds.Count == 0 || roIds.Contains(itemById[e.RoServiceItemId].RoId))
                .ToList();

            var engMst = await db.ServiceEngineers.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.EngineerNo, x.EngineerName, x.GroupRID, x.DealerCode }).ToListAsync();
            var groups = await db.GroupRepairs.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.Id, x.GroupRNo, x.GroupRName }).ToListAsync();

            var rows = joined.Select(e =>
            {
                var it = itemById[e.RoServiceItemId];
                var se = engMst.FirstOrDefault(x => x.EngineerNo == e.EngineerNo);
                var gr = se?.GroupRID == null ? null : groups.FirstOrDefault(g => g.Id == se.GroupRID);
                return (object)new
                {
                    itemId = e.RoServiceItemId, roId = it.RoId, serCode = e.SerCode,
                    engineerNo = e.EngineerNo,
                    engineerName = se?.EngineerName,
                    engineerDealerCode = se?.DealerCode,
                    groupRID = se?.GroupRID,
                    groupRName = gr?.GroupRName,
                    wouldBeDroppedBySource = se is null || gr is null,
                };
            }).ToList();

            var droppedByDealerFilter = joined.Count(e =>
            {
                var se = engMst.FirstOrDefault(x => x.EngineerNo == e.EngineerNo);
                return se is null || se.GroupRID == null || !groups.Any(g => g.Id == se.GroupRID);
            });

            return Results.Ok(new
            {
                count = rows.Count, rows,
                onlyLiveConfirmed1539 = "#1539: SerROServiceItemsEngineerGet_WH — BizCarSv.WH.cs:1298, LIVE xac nhan qua HTCWSCarSv/WSCarSv.asmx.cs:31758 (goi thang khong hau to)",
                whTwinNote = "SerROServiceItemsEngineerGet_WH (WH.cs:1298) diff với bản đại lý (Service01.cs:12039) đúng MOT dong: ban dai ly left join [CommonCenter].[dbo].Ser_GroupRepair, ban _WH left join Ser_GroupRepair cuc bo.",
                droppedByDealerFilterInSource = droppedByDealerFilter,
                bothLeftJoinsKilledByWhere = "BuildClause(and, sgr.DealerCode, …) va BuildClause(and, se.DealerCode, …) nam ngay trong where => he loc theo dai ly (man kho LUON loc), hai left join hoa INNER: hang muc co KTV da bi xoa khoi danh muc MAT DONG, va KTV chua gan nhom sua chua cung MAT DONG (luat #414 cau hoi thu ba)",
                oneInputTwoConstraints = "cung mot strDealerCodeConditionList duoc dua vao HAI BuildClause khac bang => doi KTV VA nhom sua chua PHAI CUNG thuoc dai ly do; KTV cua dai ly A nam trong nhom dang ky o don vi khac se ROI — nguoi dung khong he biet",
                chainedLeftJoins = "sgr noi qua se (on se.GroupRID = sgr.GroupRID) chu khong noi thang => hai left join MAC XICH: se rong thi sgr chac chan rong",
                checkRegionEmptyInBothVariants = true,
                noOrderByInSource = true,
                groupRepairHasNoDealerCodeInMini = "MiniHTC: GroupRepair khong co cot DealerCode => KHONG mo phong duoc rang buoc thu hai (sgr.DealerCode) — ghi NO, khong bia",
            });
        }).RequireAuthorization();


        // Lưu TRỌN danh sách kỹ thuật viên phân công (nguồn xoá hết rồi ghi lại — ProcessDelete… trước ProcessSave…),
        // rồi TỰ SINH lại bảng kỹ thuật viên theo từng hạng mục dịch vụ.
        app.MapPost("/api/serassignmentworks/{roNo}/engineers", async (
            string roNo, SerAssignmentWorkEngineersDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var lines = (dto.Engineers ?? new()).Where(e => !string.IsNullOrWhiteSpace(e.EngineerNo)).ToList();
            foreach (var line in lines)
            {
                var workType = (line.WorkType ?? "").Trim().ToUpperInvariant();
                if (!assignmentWorkStages.Contains(workType))
                    return Results.BadRequest(new { error = $"Loại công việc không hợp lệ: {line.WorkType}. Cho phép: {string.Join(", ", assignmentWorkStages)}" });
            }
            var duplicated = lines
                .GroupBy(e => $"{e.EngineerNo!.Trim().ToUpperInvariant()}|{(e.WorkType ?? "").Trim().ToUpperInvariant()}")
                .FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null)
                return Results.BadRequest(new { error = $"Kỹ thuật viên/loại công việc '{duplicated.Key}' bị trùng!" });

            var actor = user.Identity?.Name;
            var now = DateTime.Now;

            // #1160: ProcessSaveSer_AssignmentWorkEngineer duoc goi tu BEN TRONG ca Ser_AssignmentWork_Create lan
            // _Update (AssignmentOfWork.cs:391/808) — ca hai deu dong dau CreateBy/LogLUBy tren chinh header khi
            // gan KTV — port cu chua tung wire actor cho nhanh nay.
            var h = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (h is null) { h = new SerAssignmentWork { OrgId = t.OrgId, RONo = roNo, CreateDTime = now, CreateBy = actor }; db.SerAssignmentWorks.Add(h); await db.SaveChangesAsync(); }
            h.LogLUDateTime = now; h.LogLUBy = actor;

            db.SerAssignmentWorkEngineers.RemoveRange(
                db.SerAssignmentWorkEngineers.Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == h.Id));
            foreach (var line in lines)
                db.SerAssignmentWorkEngineers.Add(new SerAssignmentWorkEngineer
                {
                    OrgId = t.OrgId, AssignmentWorkId = h.Id,
                    EngineerNo = line.EngineerNo!.Trim().ToUpperInvariant(),
                    WorkType = line.WorkType!.Trim().ToUpperInvariant(),
                    UpdatedAt = now, UpdatedBy = actor
                });
            h.UpdatedAt = now;

            // --- Hiệu ứng phụ của nguồn: phân phối KTV xuống từng hạng mục dịch vụ của RO ---
            // Nhóm "sửa chữa chung" = KTV có WorkType SCC; "đồng sơn" = MỌI WorkType còn lại.
            var engineersGeneralRepair = lines
                .Where(e => e.WorkType!.Trim().ToUpperInvariant() == "SCC")
                .Select(e => e.EngineerNo!.Trim().ToUpperInvariant()).Distinct().ToList();
            var engineersBodyPaint = lines
                .Where(e => e.WorkType!.Trim().ToUpperInvariant() != "SCC")
                .Select(e => e.EngineerNo!.Trim().ToUpperInvariant()).Distinct().ToList();

            var repairOrder = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == roNo);
            var derivedCount = 0;
            if (repairOrder is not null)
            {
                var serviceItems = await db.RoServiceItems
                    .Where(i => i.OrgId == t.OrgId && i.RoId == repairOrder.Id).AsNoTracking().ToListAsync();
                var itemIds = serviceItems.Select(i => i.Id).ToList();
                db.RoServiceItemEngineers.RemoveRange(
                    db.RoServiceItemEngineers.Where(e => e.OrgId == t.OrgId && itemIds.Contains(e.RoServiceItemId)));

                foreach (var item in serviceItems)
                {
                    // Hạng mục loại BDD/SCC/PDI nhận nhóm "sửa chữa chung"; MỌI loại khác nhận nhóm "đồng sơn".
                    var itemType = (item.ROType ?? "").Trim().ToUpperInvariant();
                    var engineersForItem = itemType is "SCC" or "BDD" or "PDI" ? engineersGeneralRepair : engineersBodyPaint;
                    foreach (var engineerNo in engineersForItem)
                    {
                        db.RoServiceItemEngineers.Add(new RoServiceItemEngineer
                        {
                            OrgId = t.OrgId, RoServiceItemId = item.Id, SerCode = item.SerCode, EngineerNo = engineerNo
                        });
                        derivedCount++;
                    }
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { roNo, engineers = lines.Count, itemEngineersDerived = derivedCount });
        }).RequireAuthorization();


        // #405 LƯU PHÂN CÔNG (kế hoạch 7 công đoạn) — FrmSer_AssignmentWork gọi Create khi RO chưa có phân công, ngược lại Update.
        //   Create = `Ser_AssignmentWork_CreateX` (:203): RO phải tồn tại + Status = HRO (MyCheck_Ser_RO :2398), guard trùng khoang
        //            KHÔNG loại RO hiện tại; ghi CreateDTime/CreateBy + LogLU*.
        //   Update = `Ser_AssignmentWork_UpdateX` (:584): RO phải tồn tại (không xét trạng thái); khoang khác rỗng phải có trong
        //            danh mục (CheckExistCavity ⇒ Ser_CavityNo_NotFound); guard trùng khoang LOẠI RO hiện tại; ghi LogLU*.
        //   Cả hai: chỉ ghi tham số khác rỗng; WorkTypeStart/WorkTypeFinish do client tính (Frm so mốc kế hoạch SCC/SCD/SCS).
        app.MapPost("/api/serassignmentworks/{roNo}", async (string roNo, SerAssignmentWorkSaveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var h = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var isCreate = h is null;
            if (ro is null) return Results.BadRequest(new { error = $"Không tìm thấy RO {roNo}.", code = isCreate ? "Ser_AssignmentWork_Create_RONotFound" : "Ser_AssignmentWork_Update_RONotFound" });
            if (isCreate && ro.Status != "HRO")
                return Results.BadRequest(new { error = $"RO {roNo} đang ở trạng thái {ro.Status}, chỉ phân công được khi đã lập lệnh (HRO).", code = "Ser_AssignmentWork_Create_InvalidROStatus", ro.Status });
            (string? Cav, DateTime? PS, DateTime? PF) In(string sc) => sc switch
            {
                "SCC" => (dto.SCCCavityID, dto.SCCPlanStartDTime, dto.SCCPlanFinishDTime),
                "SCD" => (dto.SCDCavityID, dto.SCDPlanStartDTime, dto.SCDPlanFinishDTime),
                "SCN" => (dto.SCNCavityID, dto.SCNPlanStartDTime, dto.SCNPlanFinishDTime),
                "SCS" => (dto.SCSCavityID, dto.SCSPlanStartDTime, dto.SCSPlanFinishDTime),
                "SCDB" => (dto.SCDBCavityID, dto.SCDBPlanStartDTime, dto.SCDBPlanFinishDTime),
                "SCLR" => (dto.SCLRCavityID, dto.SCLRPlanStartDTime, dto.SCLRPlanFinishDTime),
                "SCKSC" => (dto.SCKSCCavityID, dto.SCKSCPlanStartDTime, dto.SCKSCPlanFinishDTime),
                _ => (null, null, null)
            };
            var others = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId && x.RONo != roNo).AsNoTracking().ToListAsync();
            var stages = new[] { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" };
            foreach (var sc in stages)
            {
                var (cav, ps, pf) = In(sc);
                cav = string.IsNullOrWhiteSpace(cav) ? null : cav.Trim();
                if (!isCreate && cav != null && !await db.Cavities.AnyAsync(x => x.OrgId == t.OrgId && x.CavityNo == cav))
                    return Results.BadRequest(new { error = $"Công đoạn {sc}: khoang {cav} không tồn tại.", code = "Ser_CavityNo_NotFound", stage = sc });
                var hit = SawPlanConflict(others, cav, ps, pf);
                if (hit != null)
                    return Results.BadRequest(new { error = $"Công đoạn {sc}: khoang {cav} đã có kế hoạch trùng giờ ở RO {hit}.", code = isCreate ? "Ser_AssignmentWork_Create_InvalidPlanStartDTimeOrPlanFinishDTime" : "Ser_AssignmentWork_Update_InvalidPlanStartDTimeOrPlanFinishDTime", stage = sc, conflictRONo = hit });
            }
            if (isCreate) { h = new SerAssignmentWork { OrgId = t.OrgId, RONo = roNo, CreateDTime = now, CreateBy = who }; db.SerAssignmentWorks.Add(h); }
            foreach (var sc in stages) { var (cav, ps, pf) = In(sc); SawSetPlan(h!, sc, string.IsNullOrWhiteSpace(cav) ? null : cav.Trim(), ps, pf); }
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeStart)) h!.WorkTypeStart = dto.WorkTypeStart.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(dto.WorkTypeFinish)) h!.WorkTypeFinish = dto.WorkTypeFinish.Trim().ToUpperInvariant();
            h!.LogLUDateTime = now; h.LogLUBy = who; h.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { roNo, created = isCreate, h.WorkTypeStart, h.WorkTypeFinish });
        }).RequireAuthorization();


        // #406 GHI GIỜ THỰC TẾ một công đoạn — port `Ser_AssignmentWork_Update_ForTab` (BizCarSv.AssignmentOfWork.cs:821-1465,
        //   WS máy tính bảng; StageCode = tham số strWorkType). Khoang/kế hoạch KHÔNG nhận ở đây (⇒ 400, dùng POST /api/serassignmentworks/{roNo}).
        //   Thứ tự nguồn (một giao dịch — bất kỳ lỗi nào ⇒ rollback toàn bộ, ở đây ⇒ 400 TRƯỚC SaveChanges):
        //   (1) Ghi ActualStart/ActualFinish khác rỗng. ActualFinish nằm NGHIÊM trong khung kế hoạch (PS < AF < PF, cả hai mốc KH có)
        //       ⇒ CO PlanFinishDTime = ActualFinish.
        //   (2) ReCheck SAU khi ghi (tính cả dòng vừa ghi): `MyCheck_SerAssignmentWork_ActualStartDTime_Cavity` / `_ActualFinishDTime_Cavity`
        //       (:3024/:3113) — có phân công mà khoang công đoạn BẤT KỲ = khoang của công đoạn này VÀ giờ thực tế công đoạn BẤT KỲ
        //       chứa NGHIÊM mốc mới ⇒ Ser_AssignmentWork_Update_InvalidActualStartDTime / _InvalidActualFinishDTime.
        //       🔴 Ghi nhận nguồn: điều kiện khoang và điều kiện giờ KHÔNG ghép cặp theo công đoạn (OR riêng từng vế) — port nguyên.
        //   (3) Đồng bộ tiến độ RO (`SerROStatusUpdateForAssignmentWork`, Service01.cs:9144) — CHỈ với SCC/SCD/SCS (switch nguồn):
        //       StageCode = WorkTypeStart & có ActualStart ⇒ INGA: trạng thái cũ phải CRE/PRT/HRO (⇒ Ser_RO_UpdateStatus_InvalidStatusInGarage),
        //           ghi StartDate = ActualStart (tới phút) + LogLU*.
        //       StageCode = WorkTypeFinish & có ActualFinish ⇒ RPRD: trạng thái cũ phải INGA (⇒ _InvalidStatusRepaired), FlagPause = "0"
        //           ⇒ _InvalidFlagPause; ghi FinishedDate = ActualFinish (tới phút) + LogLU*.
        //   📌 NỢ (chưa có entity/tầng ở MiniHTC, `/advance` cũng chưa có): Ser_ROWorkTime (INGA mở / RPRD đóng), TotalActHours,
        //      xoá + tạo Ser_CustomerCareMace theo ProcessGetLastestMace ở nhánh RPRD. Đẩy Hyundai ME = hệ ngoài, không port.
        app.MapPost("/api/serassignmentworks/{roNo}/stage", async (string roNo, SerAssignmentWorkStageDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var stageCode = (dto.StageCode ?? "").Trim().ToUpperInvariant();
            if (!assignmentWorkStages.Contains(stageCode)) return Results.BadRequest(new { error = "Mã công đoạn không hợp lệ (SCC/SCD/SCDB/SCKSC/SCLR/SCN/SCS)." });
            if (!string.IsNullOrWhiteSpace(dto.CavityId) || dto.PlanStart.HasValue || dto.PlanFinish.HasValue)
                return Results.BadRequest(new { error = "Khoang/kế hoạch lưu qua POST /api/serassignmentworks/{roNo} (Create/Update có guard trùng khoang).", newRoute = $"/api/serassignmentworks/{roNo}" });
            var all = await db.SerAssignmentWorks.Where(x => x.OrgId == t.OrgId).ToListAsync();
            var h = all.FirstOrDefault(x => x.RONo == roNo);
            if (h is null) return Results.BadRequest(new { error = $"RO {roNo} chưa có phân công.", code = "Ser_AssignmentWork_Update_ForTab" });
            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // (1) ghi + co kế hoạch
            SawSetActual(h, stageCode, dto.ActualStart, dto.ActualFinish);
            var cur = SawStage(h, stageCode);
            var planFinishShrunk = false;
            if (dto.ActualFinish.HasValue && cur.PS.HasValue && cur.PF.HasValue && dto.ActualFinish > cur.PS && dto.ActualFinish < cur.PF)
            { SawSetPlan(h, stageCode, null, null, dto.ActualFinish); planFinishShrunk = true; }
            // (2) ReCheck theo khoang (sau ghi, tính cả dòng hiện tại)
            var stagesAll = new[] { "SCC", "SCD", "SCN", "SCS", "SCDB", "SCLR", "SCKSC" };
            string? ActualHit(string? cav, DateTime x)
            {
                if (string.IsNullOrEmpty(cav)) return null;   // nguồn so `= ''` với cột NULL ⇒ không khớp dòng nào
                foreach (var o in all)
                {
                    var st = stagesAll.Select(sc => SawStage(o, sc)).ToList();
                    if (st.Any(s => s.Cav == cav) && st.Any(s => s.AS < x && s.AF > x)) return o.RONo;
                }
                return null;
            }
            if (dto.ActualStart.HasValue && ActualHit(cur.Cav, dto.ActualStart.Value) is { } hs)
                return Results.BadRequest(new { error = $"Giờ bắt đầu thực tế trùng khoang {cur.Cav} đang sửa ở RO {hs}.", code = "Ser_AssignmentWork_Update_InvalidActualStartDTime", conflictRONo = hs });
            if (dto.ActualFinish.HasValue && ActualHit(cur.Cav, dto.ActualFinish.Value) is { } hf)
                return Results.BadRequest(new { error = $"Giờ kết thúc thực tế trùng khoang {cur.Cav} đang sửa ở RO {hf}.", code = "Ser_AssignmentWork_Update_InvalidActualFinishDTime", conflictRONo = hf });
            // (3) đồng bộ tiến độ RO
            string? roStatusTo = null;
            if (stageCode is "SCC" or "SCD" or "SCS")
            {
                var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
                static DateTime Minute(DateTime d) => new(d.Year, d.Month, d.Day, d.Hour, d.Minute, 0);
                if (stageCode == h.WorkTypeStart && dto.ActualStart.HasValue)
                {
                    if (ro is null) return Results.BadRequest(new { error = $"Không tìm thấy RO {roNo}.", code = "Ser_RO_NotFound" });
                    if (ro.Status is not ("CRE" or "PRT" or "HRO"))
                        return Results.BadRequest(new { error = $"RO {roNo} đang {ro.Status} — chỉ vào sửa chữa từ CRE/PRT/HRO.", code = "Ser_RO_UpdateStatus_InvalidStatusInGarage", ro.Status });
                    if (await RoWorkTimeAdd(db, ro, dto.ActualStart.Value, "1", "1", "0", who) is { } badWt1) return badWt1;   // #418
                    ro.Status = "INGA"; ro.StartDate = Minute(dto.ActualStart.Value); ro.LogLUDateTime = now; ro.LogLUBy = who; roStatusTo = "INGA";
                }
                if (stageCode == h.WorkTypeFinish && dto.ActualFinish.HasValue)
                {
                    if (ro is null) return Results.BadRequest(new { error = $"Không tìm thấy RO {roNo}.", code = "Ser_RO_NotFound" });
                    if (ro.Status != "INGA")
                        return Results.BadRequest(new { error = $"RO {roNo} đang {ro.Status} — chỉ sửa xong từ INGA.", code = "Ser_RO_UpdateStatus_InvalidStatusRepaired", ro.Status });
                    if (ro.FlagPause == "0")
                        return Results.BadRequest(new { error = $"RO {roNo} đang tạm dừng (FlagPause = 0).", code = "Ser_RO_UpdateStatus_InvalidFlagPause" });
                    if (await RoWorkTimeAdd(db, ro, dto.ActualFinish.Value, "1", "0", "1", who) is { } badWt2) return badWt2;   // #418
                    if (RoTotalActHours(await RoWorkTimesOf(db, t.OrgId, ro.Id)) is { } hrsS) ro.TotalActHours = hrsS;
                    await RoCareMaceOnRepaired(db, ro, dto.ActualFinish.Value, who);   // #419
                    ro.Status = "RPRD"; ro.FinishedDate = Minute(dto.ActualFinish.Value); ro.LogLUDateTime = now; ro.LogLUBy = who; roStatusTo = "RPRD";
                }
            }
            h.LogLUDateTime = now; h.LogLUBy = who; h.UpdatedAt = now;
            await db.SaveChangesAsync();
            var s = SawStage(h, stageCode);
            return Results.Ok(new { roNo, stageCode, CavityId = s.Cav, PlanStart = s.PS, PlanFinish = s.PF, ActualStart = s.AS, ActualFinish = s.AF, planFinishShrunk, roStatusTo });
        }).RequireAuthorization();


        // ===== #Round147 Mã VIN gốc theo model (VinModelOrginalMst — port 1:1 FrmVINModelOrginal, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/vinmodelorginalmsts", async (AppDbContext db, ITenantContext t, string? model, bool? all) =>
        {
            var qry = db.VinModelOrginalMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.VINCode).ThenBy(x => x.ModelCode).Take(1000)
                .Select(x => new { x.Id, x.VINCode, x.ModelCode, x.OrginalCode, x.Remark, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy, x.UpdatedAt }).ToListAsync();   // #Round147 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/vinmodelorginalmsts/{vinCode}/{modelCode}", async (string vinCode, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var vc = (vinCode ?? "").Trim().ToUpperInvariant();
            var mc = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vc && x.ModelCode == mc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_NotFound", vinCode = vc, modelCode = mc });
            return Results.Ok(new { row.Id, row.VINCode, row.ModelCode, row.OrginalCode, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/vinmodelorginalmsts", async (VinModelOrginalMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vc = (dto.VINCode ?? "").Trim().ToUpperInvariant();
            var mc = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(vc)) return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Create_VINCodeNotEmpty", field = "VINCode", message = "Chưa nhập mã VIN gốc." });
            if (string.IsNullOrWhiteSpace(mc)) return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Create_ModelCodeNotEmpty", field = "ModelCode", message = "Chưa chọn model." });
            // `Mst_VINModelOrginal_Create` (BizCarSv.Master.cs:9340, :9395-9420): mã VIN gốc dài 4 HOẶC 5 ký tự (`..._InvalidVINCode_Length`) và chỉ gồm chữ+số
            // (regex nguồn `[^a-zA-Z0-9]`, KHÔNG cho . _ - ⇒ `..._InvalidVINCode`). Trước đây thiếu cả hai guard.
            if (vc.Length != 4 && vc.Length != 5)
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Create_InvalidVINCode_Length", field = "VINCode", message = "Mã VIN gốc phải dài 4 hoặc 5 ký tự.", length = vc.Length });
            if (System.Text.RegularExpressions.Regex.IsMatch(vc, "[^a-zA-Z0-9]"))
                return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Create_InvalidVINCode", field = "VINCode", message = "Mã VIN gốc chỉ gồm chữ và số." });
            var fa = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive.Trim();
            if (fa is not ("0" or "1"))
                return Results.BadRequest(new { error = "ErrHTC.CommonAppData_InvalidFlagActiveMstMaintainNotMatch", message = "FlagActive chỉ nhận 0 hoặc 1." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vc && x.ModelCode == mc);
            if (row is null)
            {
                row = new VinModelOrginalMst
                {
                    OrgId = t.OrgId,
                    VINCode = vc,
                    ModelCode = mc,
                    OrginalCode = dto.OrginalCode?.Trim(),
                    Remark = dto.Remark?.Trim(),
                    FlagActive = fa,
                    CreatedDate = dto.CreatedDate ?? now,
                    CreatedBy = dto.CreatedBy ?? who,
                    LogLUDateTime = now,
                    LogLUBy = who,
                    UpdatedAt = now
                };
                db.VinModelOrginalMsts.Add(row);
                await db.SaveChangesAsync();
                return Results.Ok(new { row.Id, row.VINCode, row.ModelCode, row.OrginalCode, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = false });
            }
            // Nguồn `Mst_VINModelOrginal_Create` chỉ INSERT (SaveData) — trùng khoá là lỗi DB, KHÔNG phải upsert. Sửa đi qua PUT (Mst_VINModelOrginal_Update).
            return Results.BadRequest(new { error = "ErrCarSv.Mst_VINModelOrginal_Create_DuplicateKey", field = "VINCode", message = "Mã VIN gốc + model đã tồn tại (dùng PUT để sửa).", vinCode = vc, modelCode = mc });
        }).RequireAuthorization();


        // `Mst_VINModelOrginal_Update` (BizCarSv.Master.cs:9860): tìm theo VINCode, không có ⇒ `Mst_VINModelOrginal_Update_TableNotFound`;
        // chỉ ghi ModelCode + OrginalCode (alColumnEffective) — không đụng Remark/FlagActive.
        app.MapPut("/api/vinmodelorginalmsts/{vinCode}", async (string vinCode, VinModelOrginalMstDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vc = (vinCode ?? "").Trim().ToUpperInvariant();
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vc);
            if (row is null)
                return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_Update_TableNotFound", message = "Không tìm thấy mã VIN gốc.", vinCode = vc });
            var mc = (dto.ModelCode ?? "").Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(mc)) row.ModelCode = mc;
            row.OrginalCode = dto.OrginalCode?.Trim();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VINCode, row.ModelCode, row.OrginalCode, row.Remark, row.FlagActive, row.CreatedDate, row.CreatedBy, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt, updated = true });
        }).RequireAuthorization();


        app.MapPost("/api/vinmodelorginalmsts/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_NotFound", id });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VINCode, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapPost("/api/vinmodelorginalmsts/{vinCode}/{modelCode}/toggle", async (string vinCode, string modelCode, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var vc = (vinCode ?? "").Trim().ToUpperInvariant();
            var mc = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vc && x.ModelCode == mc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_NotFound", vinCode = vc, modelCode = mc });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            row.FlagActive = row.FlagActive == "1" ? "0" : "1";
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = who;
            row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.VINCode, row.ModelCode, row.FlagActive, row.LogLUDateTime, row.LogLUBy, row.UpdatedAt });
        }).RequireAuthorization();


        app.MapDelete("/api/vinmodelorginalmsts/{vinCode}/{modelCode}", async (string vinCode, string modelCode, AppDbContext db, ITenantContext t) =>
        {
            var vc = (vinCode ?? "").Trim().ToUpperInvariant();
            var mc = (modelCode ?? "").Trim().ToUpperInvariant();
            var row = await db.VinModelOrginalMsts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VINCode == vc && x.ModelCode == mc);
            if (row is null) return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_Delete_VINNotFound", vinCode = vc, modelCode = mc });
            db.VinModelOrginalMsts.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = $"{vc}/{mc}" });
        }).RequireAuthorization();


        // `Mst_VINModelOrginal_Delete` (BizCarSv.Master.cs:9485): khoá chỉ là VINCode — không có ⇒ `..._Delete_VINNotFound`;
        // `delete from Mst_VINModelOrginal where VINCode = @VINCode` xoá MỌI dòng của VIN đó (mọi model).
        app.MapDelete("/api/vinmodelorginalmsts/{vinCode}", async (string vinCode, AppDbContext db, ITenantContext t) =>
        {
            var vc = (vinCode ?? "").Trim().ToUpperInvariant();
            var rows = await db.VinModelOrginalMsts.Where(x => x.OrgId == t.OrgId && x.VINCode == vc).ToListAsync();
            if (rows.Count == 0) return Results.NotFound(new { error = "ErrCarSv.Mst_VINModelOrginal_Delete_VINNotFound", vinCode = vc });
            db.VinModelOrginalMsts.RemoveRange(rows);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = vc, count = rows.Count });
        }).RequireAuthorization();


        // ===== Hạng mục công bảo hành theo model (WarrantyWorkMst — port 1:1 FrmMstWarrantyWorkMng, TCMotor DMSCarSv/Admin) =====
        app.MapGet("/api/warrantyworkmsts", async (AppDbContext db, ITenantContext t, string? model, bool? all) =>
        {
            var qry = db.WarrantyWorkMsts.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(model)) qry = qry.Where(x => x.ModelCode == model);
            var items = await qry.OrderBy(x => x.ROWWorkCode).ThenBy(x => x.ModelCode).Take(1000)
                .Select(x => new { x.Id, x.ROWWID, x.ROWWorkCode, x.ROWWorkName, x.ModelCode, x.AppTypeCode, x.RateHour, x.RatePrice, x.Price, x.VAT, x.Remark, x.FlagActive,
                    x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1348 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();
    }
}

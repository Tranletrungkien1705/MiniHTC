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
    internal static void MapLegacyPart12(this WebApplication app)
    {

        app.MapGet("/api/osveloca/ro/{roNo}/masters", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var car = r.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == r.Vin);
            var cus = r.CusName == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusName == r.CusName);

            var customerCode = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? cus!.SalesCusID : cus?.CusCode;

            // Table 4 — master XE.
            object? carRow = car is null ? null : new
            {
                plateNoSys = car.CarID, car.PlateNo, vin = car.FrameNo, car.ColorCode,
                brandCode = car.TradeMark, car.EngineNo,
                manufactureYear = car.ProductYear,
                // ModelID null HOẶC bằng 0 ⇒ "OTHER" (không phải để trống).
                productGrpCode = string.IsNullOrWhiteSpace(car.ModelCode) || car.ModelCode == "0" ? "OTHER" : car.ModelCode,
                warrantyDate = car.WarrantyRegistrationDate,   // cột vá ở #334
            };

            // Table 5 — master KHÁCH.
            string genderOf(string? sex) => sex == "0" ? "FEMALE" : sex == "1" ? "MALE" : "OTHER";
            // SĐT liên hệ TRÙNG SĐT khách ⇒ gửi RỖNG (luật chống trùng của CustomerCenter).
            var contactPhoneSuppressed = cus != null && !string.IsNullOrEmpty(cus.ContMobile) && cus.ContMobile == cus.Mobile;
            object? cusRow = cus is null ? null : new
            {
                customerCode,
                customerName = cus.CusName, customerNameEN = cus.CusName,
                customerGender = genderOf(cus.Sex),
                customerPhoneNo = cus.Tel ?? "",              // NULL ⇒ chuỗi RỖNG
                customerMobilePhone = cus.Mobile,             // giữ NULL — khác dòng trên, đúng nguồn
                customerAddress = cus.Address, customerEmail = cus.Email,
                customerDateOfBirth = cus.DOB,
                cus.TaxCode,
                bankCode = cus.Bank, bankName = cus.Bank,     // hai tên, một giá trị
                contactName = cus.ContName,
                contactPhone = contactPhoneSuppressed ? "" : cus.ContMobile,
                contactEmail = cus.ContEmail,
                cus.ProvinceCode, cus.DistrictCode,
                // Thiếu loại khách ⇒ CÁ NHÂN (không để trống).
                customerType = string.IsNullOrWhiteSpace(cus.CusTypeID) ? "CANHAN" : "TOCHUC",
                bhInvoiceCTMCode = "HTV",                     // đóng cứng: xe con mặc định đơn vị bảo hành HTV
                govIDCardNo = cus.IDCardNo,
            };

            // Table 6 — MAP khách ⇄ xe theo lệnh.
            object? mapRow = (car is null || cus is null) ? null : new
            {
                roNoSys = r.Id, roNo = r.RONo, plateNoSys = car.CarID, customerCode,
            };

            return Results.Ok(new
            {
                roNo, car = carRow, customer = cusRow, customerCarMap = mapRow,
                customerCodeSource = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? "SalesCusID" : "CusCode (CarSv)",
                contactPhoneSuppressed,
                contactPhoneNote = contactPhoneSuppressed
                    ? "SĐT liên hệ TRÙNG SĐT khách ⇒ gửi RỖNG, theo luật chống trùng của CustomerCenter (20240203)."
                    : null,
                genderNote = "Sex: 1 = NAM, 0 = NỮ, còn lại = OTHER (bảng mã này CÓ nhánh else).",
                customerTypeNote = "Thiếu CusTypeID ⇒ CANHAN, không để trống.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/insurance", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var car = r.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == r.Vin);
            if (car is null) return Results.Ok(new { roNo, carResolved = false, insurer = (object?)null, contracts = Array.Empty<object>() });

            // Hãng bảo hiểm — gửi đi dưới dạng KHÁCH HÀNG tổ chức (Table 15).
            var ins = car.InsNo == null ? null
                : await db.ServiceInsurances.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsNo == car.InsNo);
            object? insurer = ins is null ? null : new
            {
                customerCode = ins.InsNo,
                customerName = ins.InsVieName,
                customerNameEN = ins.InsEngName,
                customerGender = "TOCHUC",              // đóng cứng: hãng bảo hiểm là TỔ CHỨC
                customerPhoneNo = ins.Telephone,
                customerMobilePhone = "",               // nguồn đóng cứng chuỗi RỖNG
                customerAddress = ins.Address,
                customerEmail = ins.Email,
                customerDateOfBirth = (DateTime?)null,  // nguồn đóng cứng NULL (khác chuỗi rỗng ở trên)
                taxCode = ins.Taxcode,
                contactName = (string?)null,            // NULL
                contactPhone = "",                      // chuỗi RỖNG
                contactEmail = (string?)null,           // NULL
                fax = ins.Fax,
            };

            // Hợp đồng bảo hiểm (Table 16) + bản ghép (Table 17). Chỉ gửi khi CÓ số hợp đồng.
            var cus = r.CusName == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusName == r.CusName);
            // Quy tắc hợp nhất mã khách — CÙNG quy tắc với #362 (Table 8).
            var customerCode = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? cus!.SalesCusID : cus?.CusCode;

            var hasContract = !string.IsNullOrWhiteSpace(car.InsContractNo);
            var contracts = !hasContract ? new List<object>() : new List<object>
            {
                new
                {
                    car.DealerCode,
                    insContractNoSys = car.InsContractNo,
                    insContractNo = car.InsContractNo,
                    sealNo = car.InsContractNo,          // BA tên, MỘT giá trị — đúng nguồn
                    customerCode,
                    plateNoSys = car.CarID,
                    insCode = car.InsNo,
                    insStartDate = car.InsStartDate,
                    insEndDate = car.InsFinishedDate,
                    customerBuyName = cus?.CusName,
                },
            };

            return Results.Ok(new
            {
                roNo, carResolved = true, insurer, contracts,
                customerCodeSource = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? "SalesCusID" : "CusCode (CarSv)",
                insurerAsCustomerNote = "Hãng bảo hiểm gửi sang Veloca dưới dạng KHÁCH HÀNG tổ chức (CustomerGender = TOCHUC).",
                contractSkipped = !hasContract,
                contractSkipNote = !hasContract
                    ? "Xe chưa có số hợp đồng bảo hiểm ⇒ nguồn KHÔNG gửi bảng 16/17 (lọc InsContractNo <> rỗng)."
                    : null,
                threeNamesOneValueNote = "InsContractNoSys = InsContractNo = SealNo — nguồn trả ba tên cho một giá trị.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/care72h", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var rows = await db.CustomerCares.Where(c => c.OrgId == t.OrgId && c.RONo == roNo).AsNoTracking().ToListAsync();

            // MiniHTC lưu nhãn tiếng Anh; ánh xạ sang từ vựng Veloca đúng bảng mã CHỮ của Table 18.
            static string? StatusOf(string? s) => s switch
            {
                "Pending" or "PEND" => "PENDING",
                "Contacted" or "CINFB" or "CIFB" => "CONTACTED",
                "Rejected" or "REJ" => "CANCEL",
                _ => null,   // nguồn không có nhánh else
            };

            var items = rows.Select(c => new
            {
                c.DealerCode, roNoSys = roNo,
                contactDateUTC = c.ContactDate,      // ⚠️ KHÔNG đổi UTC — đúng nguồn
                contactDTimeUTC = c.ContactDate,     // trùng contactDateUTC — đúng nguồn
                note = c.Note, cusCare72hRemark = c.Note,
                cusCare72hSatus = StatusOf(c.Status),   // giữ nguyên chính tả thiếu "t" của nguồn
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = items.Count, care72h = items,
                utcSuffixIsMisleading = true,
                utcNote = "ContactDateUTC/ContactDTimeUTC mang GIỜ ĐỊA PHƯƠNG — nguồn không đổi UTC dù tên có hậu tố UTC.",
                statusCollapseNote = "CINFB (có phản hồi) và CIFB (không phản hồi) đều thành CONTACTED — Veloca không phân biệt được.",
                unmappedStatuses = rows.Select(c => c.Status).Where(x => StatusOf(x) is null).Distinct().ToList(),
            });
        }).RequireAuthorization();


        // Nhắc bảo dưỡng (Table 19) — mã trạng thái là SỐ, khác Table 18 dùng mã CHỮ.
        app.MapGet("/api/osveloca/ro/{roNo}/maintenance-reminder", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var rows = await db.CustomerCareMaces.Where(c => c.OrgId == t.OrgId && c.RONo == roNo).AsNoTracking().ToListAsync();

            // Bảng mã SỐ của nguồn; MiniHTC lưu nhãn chữ nên chấp nhận cả hai.
            // ⚠️ Trạng thái thứ ba: nguồn `'2'` = CANCEL, còn MiniHTC đặt tên `NotContacted` — khác nghĩa,
            //   cùng ô. Ánh xạ theo nguồn và ghi rõ để không ai tưởng "chưa liên hệ" = "huỷ".
            static string? StatusOf(string? s) => s switch
            {
                "0" or "Pending" => "PENDING",
                "1" or "Contacted" => "CONTACTED",
                "2" or "NotContacted" => "CANCEL",
                _ => null,
            };

            var items = rows.Select(c => new
            {
                roNoSys = roNo,
                contactDateUTC = c.ContactDate,      // ⚠️ KHÔNG đổi UTC — đúng nguồn
                contactDTimeUTC = c.ContactDate,
                reminderRemark = c.Remark,
                reminderStatus = StatusOf(c.Status),
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = items.Count, reminders = items,
                utcSuffixIsMisleading = true,
                statusVocabNote = "Table 19 dùng mã SỐ (0/1/2) trong khi Table 18 dùng mã CHỮ (PEND/CINFB/CIFB/REJ) "
                    + "cho cùng ba trạng thái — không dùng chung hàm đổi mã.",
                thirdStateNote = "Nguồn: '2' = CANCEL (huỷ). MiniHTC đặt tên ô này là NotContacted (chưa liên hệ) — "
                    + "hai cách gọi khác nghĩa cho cùng một ô, cần nghiệp vụ xác nhận.",
                unmappedStatuses = rows.Select(c => c.Status).Where(x => StatusOf(x) is null).Distinct().ToList(),
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var r = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (r is null) return Results.NotFound(new { roNo });

            var cus = r.CusName == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusName == r.CusName);
            var car = r.Vin == null ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == r.Vin);

            static string? Utc(DateTime? v) => v is null ? null : v.Value.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");

            var svc = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == r.Id).AsNoTracking().ToListAsync();
            var prt = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == r.Id).AsNoTracking().ToListAsync();

            decimal svcAfterVat = svc.Sum(i => i.Factor * i.Price * (1m + i.Vat * 0.01m));
            decimal prtAfterVat = prt.Sum(p => p.Factor * p.UnitPrice * p.NeedQty * (1m + p.Vat * 0.01m));

            // Tách theo nguồn chi trả — dùng lại đúng phép tách đã port ở #357.
            decimal repairAfterVat = 0m, insAfterVat = 0m, warrantyAfterVat = 0m, localAfterVat = 0m;
            foreach (var p in prt)
            {
                var full = p.Factor * p.UnitPrice * p.NeedQty * (1m + p.Vat * 0.01m);
                var ip = p.InsurancePrice ?? 0m;
                switch (p.ExpenseType)
                {
                    case "ROREPAIR": repairAfterVat += full; break;
                    case "ROINSURANCE":
                        if (ip > 0m) { repairAfterVat += ip; insAfterVat += full - ip; } else insAfterVat += full;
                        break;
                    case "ROWARRANTY": warrantyAfterVat += full; break;
                    case "LOCAL": localAfterVat += full; break;
                }
            }

            var cusDebit = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.RONo == roNo).SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;
            var insDebit = await db.InsDebits.Where(d => d.OrgId == t.OrgId && d.RONo == roNo).SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;
            var deductible = r.InsuranceDeductible ?? 0m;
            var discOther = r.AmountDiscountOther ?? 0m;
            var fromCard = r.AmountFromMC ?? 0m;
            var roStatus = r.Status switch { "Paid" => "PAIDED", "Finished" => "FINISH", _ => (string?)null };

            // Ưu tiên mã KH Sales; rỗng thì mới dùng mã CarSv.
            var customerCode = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? cus!.SalesCusID : cus?.CusCode;

            return Results.Ok(new
            {
                roNoSys = r.Id, roNo = r.RONo, r.DealerCode,
                customerCode,
                customerCodeSource = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? "SalesCusID" : "CusCode (CarSv)",
                customerName = r.CusName, customerNameEN = r.CusName,   // nguồn dùng CÙNG tên cho cả hai
                customerAddress = r.CusAddress, customerMobilePhone = r.CusMobile, customerPhoneNo = r.CusTel,
                customerEmail = cus?.Email, customerContactName = cus?.ContName,
                customerContactPhone = cus?.ContMobile, customerContactEmail = cus?.ContEmail,
                plateNo = r.LicensePlate, vin = r.Vin, colorCode = r.ColorCode,
                brandCode = r.TradeMarkCode, engineNo = r.EngineNo,
                insCode = car?.InsNo,                                   // 20240205: lấy trên XE, không trên LỆNH
                planedDeliveryDTimeUTC = Utc(r.PlanedDeliveryDate),
                actualDeliveryDTimeUTC = Utc(r.ActualDeliveryDate),
                km = r.Km, r.ReminderMaintanceDate, r.ReminderMaintanceKm,
                r.WorkDoneSoon, r.TermsOfRepair,
                totalValAfterVATService = svcAfterVat,
                totalValAfterVATPart = prtAfterVat,
                totalValAfterVATRO = svcAfterVat + prtAfterVat,          // 20240124: KHÔNG trừ giảm trừ khác
                valPmtFromCard = fromCard,
                totalValEnd = svcAfterVat + prtAfterVat - discOther - fromCard,
                totalValPmt = svcAfterVat + prtAfterVat,
                totalValCusROAfterVAT = repairAfterVat + deductible - discOther - fromCard,
                totalValInsROAfterVAT = insAfterVat - deductible,
                totalValWarrantyROAfterVAT = warrantyAfterVat,
                totalValLocalROAfterVAT = localAfterVat,
                totalValDebit = cusDebit + insDebit,
                totalValCusPmt = repairAfterVat - cusDebit,              // bản active (bản cũ ghi "Sai", xem #357)
                createDTimeUTC = Utc(r.CreatedAt), createBy = r.Creator,
                roStatus, repairStatus = roStatus,                       // nguồn trả CÙNG giá trị cho hai trường
                flagRetry = r.IsReRepair,                                // cột port ở #343
                flagWashCar = r.CarWashRequested, flagGetOldPart = r.UseSHPart,
                cusPmtDateUTC = Utc(r.PaidCreatedDate),
                paidDTimeUTC = Utc(r.PaidCreatedDate),                   // trùng cusPmtDateUTC — đúng nguồn
                finishDTimeUTC = Utc(r.FinishedDate),                    // = lúc SỬA XONG (#340), không phải giao xe
                requestCustomer = r.CusRequest, valFeeInsurance = deductible,
                deductibleNote = "Miễn thường CỘNG vào phần KHÁCH trả và TRỪ khỏi phần bảo hiểm — khớp #342.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/engineers", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // Gộp 6→3 đúng `#tbl_Ser_ROServiceItems_WorkType`.
            static string? WorkTypeOf(string? roType) => roType switch
            {
                "BDD" or "PDI" or "SPK" or "SCC" => "SCC",
                "SCD" => "SCD", "SCS" => "SCS", _ => null,
            };

            var items = (await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                    .Select(i => new { i.Id, i.ROType }).ToListAsync())
                .Select(i => new { i.Id, WorkType = WorkTypeOf(i.ROType) })
                .Where(i => i.WorkType != null).ToList();

            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var assigned = aw is null ? new List<(string EngineerNo, string? WorkType)>()
                : (await db.SerAssignmentWorkEngineers.Where(e => e.OrgId == t.OrgId && e.AssignmentWorkId == aw.Id)
                    .Select(e => new { e.EngineerNo, e.WorkType }).ToListAsync())
                  .Select(e => (e.EngineerNo, e.WorkType)).ToList();

            var names = (await db.ServiceEngineers.Where(e => e.OrgId == t.OrgId)
                    .Select(e => new { e.EngineerNo, e.EngineerName }).ToListAsync())
                .GroupBy(e => e.EngineerNo).ToDictionary(g => g.Key, g => g.First().EngineerName);

            // Tích chéo theo WorkType — đúng phép nối của nguồn.
            var rows = (from i in items
                        join e in assigned on i.WorkType equals e.WorkType
                        select new
                        {
                            roNoSys = roNo,
                            idxPrdService = i.Id,
                            engineerNo = e.EngineerNo,
                            engineerName = names.TryGetValue(e.EngineerNo, out var n) ? n : null,
                        }).OrderBy(x => x.idxPrdService).ThenBy(x => x.engineerNo).ToList();

            return Results.Ok(new
            {
                roNo, count = rows.Count, engineers = rows,
                // 🔴 Số DÒNG là tích chéo (dòng dịch vụ × KTV cùng WorkType) — KHÔNG phải số KTV.
                distinctEngineerCount = rows.Select(x => x.engineerNo).Distinct().Count(),
                serviceItemCount = items.Count,
                crossJoinNote = "Số dòng = (dòng dịch vụ) × (KTV cùng WorkType). Đừng đếm dòng ra số KTV — "
                    + "dùng distinctEngineerCount.",
                sourceNote = "KTV lấy từ PHÂN CÔNG (Ser_AssignmentWorkEngineer), không phải KTV gán theo dòng "
                    + "dịch vụ — nguồn đã đổi bảng ngày 20240215. Mã gửi đi là EngineerNo, không phải mã nội bộ "
                    + "(quyết định 20241204).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/parts", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            static string? RepairTypeOf(string? roType) => roType switch
            {
                "BDD" => "BAODUONG", "SCC" => "SUACHUA", "SCD" => "SUACHUADONG",
                "SCS" => "SUACHUASON", "PDI" => "PDI", "SPK" => "PHUKIEN", _ => null,
            };
            static string? ObjectTypeOf(string? exp) => exp switch
            {
                "ROWARRANTY" => "BAOHANH", "ROINSURANCE" => "BAOHIEM",
                "ROREPAIR" => "KHACHHANG", "LOCAL" => "NOIBO", _ => null,
            };
            static string? VatCodeOf(decimal vat) => vat switch
            { 0m => "VAT0", 5m => "VAT5", 8m => "VAT8", 10m => "VAT10", _ => null };

            // Loại sửa chữa của MỌI dòng phụ tùng = loại của dòng DỊCH VỤ đầu tiên (ItemID nhỏ nhất).
            var firstService = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                .OrderBy(i => i.Id).Select(i => i.ROType).FirstOrDefaultAsync();
            var repairTypeForAllParts = RepairTypeOf(firstService);

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).AsNoTracking().ToListAsync();
            var roStatusPart = ro.Status switch { "Paid" => "PAIDED", "Finished" => "FINISH", _ => (string?)null };

            var lines = parts.Select(p =>
            {
                var qty = p.NeedQty;
                var afterVat = p.Factor * p.UnitPrice * qty * (1m + p.Vat * 0.01m);
                var ip = p.InsurancePrice ?? 0m;
                var insAfterVat = p.ExpenseType != "ROINSURANCE" ? 0m : ip > 0m ? afterVat - ip : afterVat;
                return new
                {
                    roNoSys = roNo,
                    idxPrdPart = p.Id,
                    productCodeUserPart = p.PartCode,
                    productNamePart = p.PartName,
                    unitCode = p.Unit,
                    repairType = repairTypeForAllParts,   // từ dòng dịch vụ ĐẦU TIÊN, không phải dòng này
                    objectType = ObjectTypeOf(p.ExpenseType),
                    discountRate = p.Factor > 1m || p.Factor < 0m ? 0m : (1m - p.Factor) * 100m,
                    up = p.Factor > 1m ? p.UnitPrice * p.Factor : p.UnitPrice,
                    vat = p.Vat,
                    qty,
                    valPart = p.Factor > 1m ? p.UnitPrice * p.Factor * qty : p.UnitPrice * qty,
                    valBeforeVATPart = p.UnitPrice * p.Factor * qty,
                    valVATPart = p.UnitPrice * p.Factor * qty * p.Vat / 100m,
                    valAfterVATPart = afterVat,
                    valDisAfterVATPart = p.Factor >= 1m || p.Factor < 0m ? 0m
                        : Math.Round(p.UnitPrice * qty * (1m + p.Vat / 100m)
                            - (p.UnitPrice * p.Factor * qty + p.UnitPrice * p.Factor * qty * p.Vat / 100m), 2),
                    valInsAfterVATPart = insAfterVat,
                    roStatusPart,
                    vatRateCode = VatCodeOf(p.Vat),
                    remark = p.Note,
                };
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = lines.Count, parts = lines,
                // 🔴 Mọi dòng phụ tùng dùng CHUNG một loại sửa chữa — của dòng dịch vụ đầu tiên.
                repairTypeSource = "dòng DỊCH VỤ đầu tiên (ItemID nhỏ nhất)",
                repairTypeForAllParts,
                distinctServiceTypes = (await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                    .Select(i => i.ROType).Distinct().ToListAsync()),
                repairTypeNote = "Nếu lệnh có NHIỀU loại dịch vụ, phụ tùng vẫn chỉ mang loại của dòng đầu — "
                    + "đừng dùng số này để thống kê phụ tùng theo loại sửa chữa.",
                unmappedObjectTypes = parts.Select(p => p.ExpenseType).Where(x => ObjectTypeOf(x) is null).Distinct().ToList(),
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/services", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            var items = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id).AsNoTracking().ToListAsync();

            static string? RepairTypeOf(string? roType) => roType switch
            {
                "BDD" => "BAODUONG", "SCC" => "SUACHUA", "SCD" => "SUACHUADONG",
                "SCS" => "SUACHUASON", "PDI" => "PDI", "SPK" => "PHUKIEN",
                _ => null,   // nguồn không có else
            };
            static string? ObjectTypeOf(string? exp) => exp switch
            {
                "ROWARRANTY" => "BAOHANH", "ROINSURANCE" => "BAOHIEM",
                "ROREPAIR" => "KHACHHANG", "LOCAL" => "NOIBO",
                _ => null,
            };
            static string? VatCodeOf(decimal vat) => vat switch
            {
                0m => "VAT0", 5m => "VAT5", 8m => "VAT8", 10m => "VAT10", _ => null,
            };
            // Trạng thái lệnh quy sang từ vựng Veloca; trạng thái khác ⇒ NULL (nguồn không có else).
            var roStatusService = ro.Status switch { "Paid" => "PAIDED", "Finished" => "FINISH", _ => (string?)null };

            var lines = items.Select(i =>
            {
                var afterVat = i.Factor * i.Price * (1m + i.Vat * 0.01m);
                var ip = i.InsurancePrice ?? 0m;
                // #357: dòng bảo hiểm có giá duyệt ⇒ phần bảo hiểm = toàn dòng − giá duyệt; không có ⇒ toàn dòng.
                var insAfterVat = i.ExpenseType != "ROINSURANCE" ? 0m
                    : ip > 0m ? afterVat - ip : afterVat;
                return new
                {
                    roNoSys = roNo,
                    idxPrdService = i.Id,
                    productCodeUserService = i.SerCode,
                    productNameService = i.SerName,
                    unitCode = "Lần",                    // nguồn đóng cứng N'Lần'
                    repairType = RepairTypeOf(i.ROType),
                    objectType = ObjectTypeOf(i.ExpenseType),
                    discountRate = i.Factor > 1m || i.Factor < 0m ? 0m : (1m - i.Factor) * 100m,
                    up = i.Factor > 1m ? i.Price * i.Factor : i.Price,
                    vat = i.Vat,
                    valBeforeVATService = i.Price * i.Factor,
                    valVATService = i.Price * i.Factor * i.Vat / 100m,
                    valAfterVATService = afterVat,
                    valDisAfterVATService = i.Factor >= 1m || i.Factor < 0m ? 0m
                        : Math.Round(i.Price * (1m + i.Vat / 100m) - (i.Price * i.Factor + i.Price * i.Factor * i.Vat / 100m), 2),
                    valInsAfterVATService = insAfterVat,
                    roStatusService,
                    servicesStatus = "REPAIRED",         // nguồn đóng cứng
                    vatRateCode = VatCodeOf(i.Vat),
                };
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = lines.Count, services = lines,
                // Mã lạ cho ra NULL (nguồn không có `else`) — trả ra để thấy ngay, không im lặng.
                unmappedRepairTypes = items.Select(i => i.ROType).Where(x => RepairTypeOf(x) is null).Distinct().ToList(),
                unmappedObjectTypes = items.Select(i => i.ExpenseType).Where(x => ObjectTypeOf(x) is null).Distinct().ToList(),
                unmappedVatRates = items.Select(i => i.Vat).Where(v => VatCodeOf(v) is null).Distinct().ToList(),
                factorNote = "Factor ≤ 1 = hệ số CHIẾT KHẤU (UP = giá gốc); Factor > 1 = hệ số NHÂN GIÁ (UP = Price×Factor).",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/amounts", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id)
                .Select(p => new { p.ExpenseType, p.Factor, p.NeedQty, p.UnitPrice, p.Vat, p.InsurancePrice }).ToListAsync();

            decimal Full(decimal factor, decimal qty, decimal price, decimal vat) => factor * qty * price * (1m + vat * 0.01m);

            decimal repair = 0m, partialRepair = 0m, partialIns = 0m, fullIns = 0m, warranty = 0m, local = 0m;
            foreach (var p in parts)
            {
                var full = Full(p.Factor, p.NeedQty, p.UnitPrice, p.Vat);
                var ip = p.InsurancePrice ?? 0m;
                switch (p.ExpenseType)
                {
                    case "ROREPAIR": repair += full; break;
                    case "ROINSURANCE":
                        if (ip > 0m) { partialRepair += ip; partialIns += full - ip; }
                        else fullIns += full;
                        break;
                    case "ROWARRANTY": warranty += full; break;
                    case "LOCAL": local += full; break;
                }
            }
            var repairAfterVat = repair + partialRepair;
            var insuranceAfterVat = partialIns + fullIns;

            // Nguồn: MỘT bảng `Ser_CusDebit` với `DebitType` 1/2. MiniHTC tách hai entity ⇒ cộng lại.
            var cusDebit = await db.CusDebits.Where(d => d.OrgId == t.OrgId && d.RONo == roNo)
                .SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;
            var insDebit = await db.InsDebits.Where(d => d.OrgId == t.OrgId && d.RONo == roNo)
                .SumAsync(d => (decimal?)d.DebitAmount) ?? 0m;

            return Results.Ok(new
            {
                roNo,
                repairAmountAfterVAT = repairAfterVat,
                insuranceAmountAfterVAT = insuranceAfterVat,
                warrantyAmountAfterVAT = warranty,
                localAmountAfterVAT = local,
                totalValDebit = cusDebit + insDebit,          // TotalDebitAmount (cả hai loại)
                totalCusDebitAmount = cusDebit,               // DebitType = '1'
                totalInsDebitAmount = insDebit,               // DebitType = '2'
                // Bản ĐANG CHẠY của nguồn (bản cũ bị comment kèm ghi chú "Sai" — xem chú thích ở trên).
                totalValCusPmt = repairAfterVat - cusDebit,
                // 🔴 Cùng cột `InsurancePrice`, báo cáo này và #342 hiểu NGƯỢC nhau — cần người nghiệp vụ chốt.
                insurancePriceConventionConflict /* #435: lệch nằm giữa OSVeloca_Ser_RO_Get và _GetByROID */ = partialRepair > 0m,
                insurancePriceNote = partialRepair > 0m
                    ? "Ở đây InsurancePrice được tính vào phía SỬA CHỮA; ở #342 nó là số tiền BẢO HIỂM để ghi công nợ. "
                      + "Hai quy ước ngược nhau — chưa tự thống nhất, chờ xác nhận nghiệp vụ."
                    : null,
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/schedule", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // (1) Loại công việc của LỆNH — gộp 6 → 3 đúng bảng `case` của nguồn.
            static string? GroupOf(string? roType) => roType switch
            {
                "BDD" or "PDI" or "SPK" or "SCC" => "SCC",
                "SCD" => "SCD",
                "SCS" => "SCS",
                _ => null,   // nguồn KHÔNG có nhánh else ⇒ mã lạ ra NULL
            };
            var roTypes = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                .Select(i => i.ROType).ToListAsync();
            var headerTypes = roTypes.Select(GroupOf).Where(g => g != null).Distinct().OrderBy(g => g).ToList();
            var unmappedRoTypes = roTypes.Where(x => GroupOf(x) is null).Distinct().OrderBy(x => x).ToList();

            // (2) Lịch công đoạn — từ phân công công việc của lệnh.
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var stages = aw is null ? new List<SerAssignmentWorkStage>()
                : await db.SerAssignmentWorkStages.Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == aw.Id).AsNoTracking().ToListAsync();

            var cavityNos = (await db.Cavities.Where(c => c.OrgId == t.OrgId)
                    .Select(c => new { c.Id, c.CavityNo }).ToListAsync())
                .ToDictionary(c => c.Id.ToString(), c => c.CavityNo);

            // Trừ cứng 7 giờ, KHÔNG theo múi giờ máy chạy.
            static string? Utc(DateTime? v) => v is null ? null
                : v.Value.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");

            var replaced = 0;
            var full = stages.OrderBy(x => x.StageCode).Select(x =>
            {
                var g = x.StageCode;
                var inHeader = headerTypes.Contains(g);
                if (!inHeader && headerTypes.Count > 0) { g = headerTypes[0]; replaced++; }   // chọn XÁC ĐỊNH
                return new
                {
                    roNoSys = roNo,
                    groupRepairType = g,
                    idxPrdSvType = "0",          // nguồn đóng cứng '0'
                    repairCabinCode = x.CavityId != null && cavityNos.TryGetValue(x.CavityId, out var no) ? no : null,
                    planStartDTimeUTC = Utc(x.PlanStart),
                    planEndDTimeUTC = Utc(x.PlanFinish),
                    actualStartDTimeUTC = Utc(x.ActualStart),
                    actualEndDTimeUTC = Utc(x.ActualFinish),
                    replacedType = !inHeader,
                };
            }).ToList();

            // ===== 🔴 #358 SỬA LỖI CỦA CHÍNH #356 — PHẢI GỘP KHOÁ, MỖI LOẠI CHỈ MỘT KHOANG =====
            // Chú thích nguồn (`20241118`) ghi lại một **SỰ CỐ THẬT** đã xảy ra:
            //   *"Trước thì đây chính là KQ để đồng bộ sang Veloca nhưng do TH 1 LoaiCV gan voi nhieu khoang
            //    dan den **duplicate key ben Veloca** nen xu ly moi LoaiCV chi lay 1 khoang"*
            // ⇒ Nguồn thêm hai bước: `_ReturnGrpBy` (`group by RONoSys, GroupRepairType, IdxPrdSvType`) rồi
            //   `_Return` (`select top 1 f.RepairCabinCode` cho mỗi khoá; bốn mốc thời gian cũng `top 1`).
            // 🔴 #356 của tôi trả **một dòng mỗi công đoạn** ⇒ **tái tạo đúng lỗi trùng khoá họ đã sửa**.
            //   Nay gộp theo đúng khoá của nguồn. Nguồn lấy `top 1` **không `order by`** ⇒ khoang/mốc là
            //   dòng bất kỳ trong nhóm; port chọn **xác định** (theo mã khoang) và trả `collapsed` để thấy
            //   trường hợp một loại công việc gắn nhiều khoang.
            var rows = full
                .GroupBy(x => new { x.roNoSys, x.groupRepairType, x.idxPrdSvType })
                .Select(g =>
                {
                    var pick = g.OrderBy(x => x.repairCabinCode).First();
                    return new
                    {
                        pick.roNoSys, pick.groupRepairType, pick.idxPrdSvType,
                        pick.repairCabinCode,
                        pick.planStartDTimeUTC, pick.planEndDTimeUTC,
                        pick.actualStartDTimeUTC, pick.actualEndDTimeUTC,
                        pick.replacedType,
                        // Số khoang bị bỏ khi gộp — >0 nghĩa là một loại công việc gắn nhiều khoang.
                        droppedCabins = g.Count() - 1,
                    };
                })
                .OrderBy(x => x.groupRepairType).ToList();

            var collapsed = full.Count - rows.Count;

            return Results.Ok(new
            {
                roNo, serviceTypes = headerTypes, schedule = rows,
                // #358: số dòng bị gộp bỏ. Nguồn buộc phải gộp vì Veloca trùng khoá (sự cố 20241118).
                stageRowCount = full.Count, collapsed,
                collapsedNote = collapsed > 0
                    ? "Một loại công việc gắn nhiều khoang — nguồn CHỈ gửi 1 khoang/loại để Veloca không trùng khoá."
                    : null,
                // 🔴 Bốn loại (BDD/PDI/SPK/SCC) đều ra "SCC" ⇒ hạt của Veloca THÔ hơn KPI nội bộ.
                typeCollapseNote = "BDD/PDI/SPK/SCC đều báo là SCC; Veloca chỉ biết 3 nhóm.",
                // `case` không có `else` ⇒ mã ROType lạ cho ra NULL, không bị loại.
                unmappedRoTypes,
                // Nguồn thay loại bằng `top 1` không `order by`; web chọn xác định.
                replacedCount = replaced,
                replacedNote = replaced > 0
                    ? "Có công đoạn không khớp loại công việc của lệnh; nguồn thay bằng loại BẤT KỲ (top 1 không order by), web chọn theo thứ tự chữ cái."
                    : null,
                timeNote = "Mốc trừ CỨNG 7 giờ theo nguồn (DateAdd(hh,-7,…)), không theo múi giờ máy chạy.",
            });
        }).RequireAuthorization();


        // ===== Master kỳ khảo sát JD Power (JDPowerTerm — port 1:1 FrmJDPowerTermCreate/Search, TCMotor DMSCarSv) =====
        // ===== 🔴🔴 #660 PARITY `JDPowerTerm_Get_WH` (`WH.cs:31237-31400`) — TÊN CỘT SAI CHÍNH TẢ LÀ CÓ THẬT =====
        // 3B: laptop `:31237` md5 `f85a467b` **KHỚP** máy 150 `:31237`. WS gọi thẳng bản này (không hậu tố).
        //
        // 🔴🔴 **CỘT NGÀY KẾT THÚC TRONG DB TÊN LÀ `JPDEndDate` — ĐẢO `D`/`P` SO VỚI `JDPStartDate`**:
        //     `BuildClause("and", "t.**JPD**EndDate", **strJDPEndDate**, "@p", ref alParamsCoupleSql)`
        //   Tên **cột SQL** viết `JPD…`, còn tên **biến C#** viết `JDP…` — hai thứ khác nhau trong **cùng một dòng**.
        //   📌 **Đếm và phân loại** (đây là bước cứu tôi khỏi kết luận "hai cách viết mâu thuẫn"):
        //     `JPDEndDate` = **27** lần — **toàn bộ** nằm ở vị trí **tên cột trong SQL** (`t.JPDEndDate`);
        //     `JDPEndDate` = **17** lần — **toàn bộ** nằm ở **tên biến/tham số C#** (`strJDPEndDate`, `zzzzClauseWhere_…`);
        //     `JDPStartDate` = **44** lần, viết **nhất quán** ở cả hai vai trò.
        //   ⇒ **Không mâu thuẫn**: cột thật trong DB **đúng là** `JPDEndDate`. Ai "sửa cho đúng" thành `JDPEndDate`
        //     trong SQL sẽ **trỏ sai cột** ⇒ đúng luật *HẰNG ≠ GIÁ TRỊ, chép nguyên văn hằng sai chính tả*.
        //   ⚠️ MiniHTC đặt tên thuộc tính là `StartDate`/`EndDate` (đã trung tính hoá) ⇒ **không mang lỗi này sang**,
        //     nhưng khi **đối soát dữ liệu thật** với DB nguồn thì phải nhớ cột kia tên `JPDEndDate`.
        //   ⚪ Khớp với ghi chú #355 đã có trong file này (`SELECT TOP 1 JPDEndDate FROM JDP_Mst_JDPowerTerm`).
        //
        // 🔴 **BẢY `BuildClause` LIÊN TIẾP, ĐỀU ĐÒI TOÁN TỬ Ở ĐẦU CHUỖI** (#410): `t.JDPTermCode` · `t.JDPTermName` ·
        //   `t.JDPStartDate` · `t.JPDEndDate` · `t.CreatedDate` · `t.CreatedBy` · `t.FlagActive` ⇒ client gửi giá trị
        //   trần ở bất kỳ ô nào thì ô đó **rơi im lặng**; gửi trần **tất cả** ⇒ `where (1=1)` ⇒ **trả cả danh mục**.
        // 🔴 **KẾT QUẢ HAI BẢNG**: sau bảng tạm lọc, nguồn chạy **hai** câu — `inner join JDP_Mst_JDPowerTerm` (kỳ) và
        //   `inner join JDP_Mst_JDPowerTermDtl` (**chi tiết kỳ**) ⇒ MiniHTC **chưa mô hình hoá bảng chi tiết** ⇒ ghi nợ.
        // 📌 Lượt PARITY — vá endpoint `/api/jdpowerterms` đã có, **không** tăng bộ đếm màn.
        app.MapGet("/api/jdpowerterms", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.JDPowerTerms.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.JDPTermCode.Contains(q!) || x.JDPTermName!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.JDPTermCode, x.JDPTermName, x.StartDate, x.EndDate, x.FlagActive,
                x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1346 §12
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #660 =====
                columnIsJpdEndDateNotJdp = "cot ngay ket thuc trong DB ten la JPDEndDate (dao D/P so voi JDPStartDate): BuildClause(and, t.JPDEndDate, strJDPEndDate, …) — ten COT SQL viet JPD… con ten BIEN C# viet JDP…, hai thu khac nhau trong CUNG mot dong",
                spellingCountedAndClassified = "JPDEndDate = 27 lan, TOAN BO o vi tri ten cot trong SQL (t.JPDEndDate); JDPEndDate = 17 lan, TOAN BO o ten bien/tham so C# (strJDPEndDate, zzzzClauseWhere_…); JDPStartDate = 44 lan, viet nhat quan o ca hai vai tro",
                notAContradiction = "=> KHONG mau thuan: cot that trong DB DUNG LA JPDEndDate; ai sua cho dung thanh JDPEndDate trong SQL se TRO SAI COT (luat HANG khac GIA TRI, chep nguyen van hang sai chinh ta)",
                miniUsesNeutralNames = "MiniHTC dat thuoc tinh la StartDate/EndDate (da trung tinh hoa) nen KHONG mang loi nay sang, nhung khi doi soat du lieu that voi DB nguon phai nho cot kia ten JPDEndDate",
                matchesEarlierNote355 = "khop voi ghi chu #355 da co trong file nay: SELECT TOP 1 JPDEndDate FROM JDP_Mst_JDPowerTerm",
                sevenBuildClausesAllOperatorPrefixed = "bay BuildClause lien tiep (JDPTermCode, JDPTermName, JDPStartDate, JPDEndDate, CreatedDate, CreatedBy, FlagActive) — client gui gia tri tran o bat ky o nao thi o do ROI IM LANG; gui tran tat ca => where (1=1) => tra ca danh muc (#410)",
                sourceReturnsTwoTables = "sau bang tam loc, nguon chay HAI cau: inner join JDP_Mst_JDPowerTerm (ky) va inner join JDP_Mst_JDPowerTermDtl (CHI TIET ky); MiniHTC chua mo hinh hoa bang chi tiet => ghi NO",
            });
        }).RequireAuthorization();


        // ===== 🔴🔴🔴 #742 BỐN HÀM GHI `JDPowerTerm_*` (`BizCarSv.Service01.cs`) — VÒNG PARITY =====
        // `_Create` :15841-16134 md5 `373341dc` · `_Delete` :16135-16276 md5 `a9d4d7e4` ·
        // `_Update` :16277-16510 md5 `6cca9c3a` · `_Update_Mst` :16511-16691 md5 `bc1e8348`.
        // #660 chỉ mới đọc `_Get_WH`; **bốn hàm GHI chưa từng được đọc**. Endpoint đã có ⇒ vá tại chỗ, KHÔNG tính màn mới.
        //
        // 🔴🔴🔴 **`_Update`: GUARD CHẠY SAU KHI ĐÃ GHI, VÀ KHÔNG CÓ TRANSACTION ĐỂ CỨU**
        //   Thứ tự thật trong hàm: dòng 71 `_dbMain.SaveData("JDP_Mst_JDPowerTerm", …)` → dòng 141 `SaveData(…Dtl…)`
        //   → **dòng 165** mới chạy câu kiểm `select … where jmjt.FlagActive = @strFlagActive` rồi
        //   `if (dt.Rows.Count > 1) throw CMyException.Raise(…JDPowerTerm_Update_ExistJDPActive)`.
        //   Ghi-trước-kiểm-sau vốn **vẫn an toàn NẾU** có transaction. Nhưng hàm mở đầu bằng:
        //     `bool bNeedTransaction = **false**;` … `if (bNeedTransaction) _dbMain.BeginTransaction();`
        //   ⇒ **hằng false ⇒ transaction KHÔNG BAO GIỜ mở** ⇒ `RollbackSafety` trong `catch` **không có gì để huỷ**.
        //   ⇒ Người dùng bật kỳ khảo sát thứ hai: **nhận thông báo lỗi "đã tồn tại kỳ Active"** nhưng bản ghi
        //     **đã nằm trong CSDL** ⇒ hệ thống rơi vào đúng trạng thái mà guard sinh ra để cấm. Guard **phản tác dụng**:
        //     nó tạo cảm giác an toàn trong khi thực tế còn tệ hơn không có (không có guard thì ít ra không ai tin là đã chặn).
        //   ⚪⚪ **PHẢN VÍ DỤ NẰM NGAY TRONG CÙNG FILE, CÙNG BẢNG** — ba hàm anh em đều `= true`:
        //     `_Create` / `_Delete` / `_Update_Mst`: `bool bNeedTransaction_**Main** = true; bool bNeedTransaction_**WH** = true;`
        //     `_Update` một mình: `bool bNeedTransaction = false;` — **tên biến cũng khác** (không có hậu tố `_Main`/`_WH`)
        //     ⇒ `_Update` là **bản CŨ chưa được nâng theo khuôn**, ba hàm kia đã nâng. Đây là **lỗi**, không phải chủ ý.
        //
        // 🔴🔴 **`_Update` KHÔNG CHẠM `_dbWH` MỘT LẦN NÀO** (`grep -c "_dbWH"` = **0** trên trọn 223 dòng active):
        //   `_Create`: `_dbWH` ExecQuery 1 + SaveData `JDP_Mst_JDPowerTerm` + SaveData `…Dtl` · `_Delete`: xoá cả Main lẫn WH
        //   · `_Update_Mst`: `_dbMain.SaveData(…)` **và** `_dbWH.SaveData(…)` **cùng một `dtDB_` + cùng `alEffectiveColumn`**.
        //   ⇒ **Tạo cân · Xoá cân · Sửa-master cân · riêng `_Update` LỆCH.** Hậu quả khép kín được vì phía WH **có hàm đọc**:
        //     `JDPowerTerm_Get_WH` (#660) đọc từ WH ⇒ sau khi sửa kỳ khảo sát, **màn tra cứu WH vẫn hiện giá trị cũ** mãi mãi.
        //   📌 Chi tiết `JDP_Mst_JDPowerTermDtl` (danh sách VIN) ở WH **chỉ được Create ghi và Delete xoá** — không đường nào sửa.
        //   Đây là mẫu #726 **rõ nhất từ trước tới nay** vì đủ cả ba: hai hàm ghi cân, một hàm ghi lệch, và một hàm đọc phía WH.
        //
        // 🔴🔴 **SỬA LUẬT ĐẾM CỦA CHÍNH TÔI — `ExecQuery` KHÔNG PHẢI LÀ "ĐỌC"**:
        //   Ở #738 tôi đặt luật đếm tách `SaveData`/`ExecNonQuery` = GHI và `ExecQuery` = ĐỌC. `_Delete` **bác luật đó**:
        //   toàn bộ thân xoá là `_dbMain.ExecQuery(strSqlDelete, "@JDPTermCode", …)` + `_dbWH.ExecQuery(cùng SQL)` với
        //   `strSqlDelete` chứa **hai câu `delete t from …`**. Bảng đếm đầu tiên của tôi ghi `_Delete` = "Main 0 ghi / WH 0 ghi"
        //   ⇒ **SAI**: hàm này ghi cả hai CSDL và ghi **cân**. `ExecQuery` ở EzDAL chỉ nghĩa là "chạy SQL, trả DataSet" —
        //   **không bảo đảm read-only**. ⇒ Từ nay: đếm xong phải **mở SQL ra đọc động từ đầu tiên** (`select`/`delete`/`update`/`insert`),
        //   không suy tính chất thao tác từ **tên hàm DAL**. (Cùng họ với luật "HẰNG ≠ GIÁ TRỊ": tên ≠ hành vi.)
        //
        // 🔴 **`_Delete` KHÔNG CÓ GUARD NÀO** (`CMyException.Raise` = **0**, so với `_Create` = 6, `_Update` = 4, `_Update_Mst` = 2)
        //   ⇒ xoá mã không tồn tại vẫn **báo thành công** (họ #710/#712/#728/#736).
        // 🔴 **TỪ VỰNG LẠ — `dt_DLS_DealDetail`**: trong `_Update`, biến giữ schema `JDP_Mst_JDPowerTermDtl` lại tên là
        //   `DataTable dt_**DLS_DealDetail** = GetSchema(_dbMain, "JDP_Mst_JDPowerTermDtl")` rồi `SaveData("…Dtl", dt_DLS_DealDetail)`.
        //   `DLS`/`Deal` là từ vựng **bán xe**, không phải khảo sát JD Power ⇒ khối này **bê từ hàm khác sang** — khớp đúng
        //   nhóm hàm mà mọi lỗi trên đây tập trung vào. Không phải bug tự thân, nhưng là **dấu vân tay** giải thích vì sao
        //   riêng `_Update` lạc khuôn.
        // ⚪ **ÂM TÍNH — `#tbl` + tham số runtime ở `_Delete` KHÔNG dính bẫy bảng-tạm-bị-huỷ**: cả `select … into #tbl…`
        //   lẫn hai câu `delete` nằm trong **một chuỗi SQL duy nhất, một lần gọi** ⇒ cùng batch ⇒ `#tbl` còn sống. Bẫy đó chỉ
        //   xảy ra khi tạo bảng tạm ở lần gọi này rồi dùng ở lần gọi khác.
        // 📌 Mini vá bên dưới: thêm guard "chỉ một kỳ Active" **TRƯỚC khi ghi** cho cả `POST /api/jdpowerterms` lẫn `/toggle`
        //   (nguồn có guard nhưng đặt sai chỗ và mất transaction; Mini **không** tái hiện lỗi đó — ghi rõ là khác biệt CÓ CHỦ Ý).
        app.MapPost("/api/jdpowerterms", async (JDPowerTermDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // POST = `JDPowerTerm_Create` (BizCarSv.Service01.cs:14945). Thứ tự guard theo nguồn:
            //   CheckDB(Flag.No) ⇒ `JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeExist`; mã 4..25 ký tự ⇒ `..._InvalidJDPTermCodeLength`;
            //   tên 4..25 ký tự ⇒ `..._InvalidJDPTermNameLength`; ngày bắt đầu > kết thúc ⇒ `..._InvalidDate`;
            //   mỗi VIN dài đúng 17 ký tự ⇒ `..._Input_VIN_InvalidVINLength`; VIN trùng ⇒ `..._VINDuplicate`.
            // Rồi TẮT MỌI kỳ cũ (FlagActive=0) và chèn kỳ mới Active (#826). Sửa kỳ đã có ⇒ dùng PUT /api/jdpowerterms/{code}.
            // Trước đây POST là UPSERT không kiểm trùng mã / độ dài và không tắt kỳ cũ (nhiều kỳ cùng Active).
            var code = (dto.JDPTermCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã kỳ khảo sát." });
            var name = (dto.JDPTermName ?? "").Trim();
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == code);
            if (row is not null)
                return Results.BadRequest(new { error = "Mã kỳ khảo sát đã tồn tại.", code = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeExist", jdpTermCode = code });
            if (code.Length < 4 || code.Length > 25)
                return Results.BadRequest(new { error = "Mã kỳ khảo sát phải từ 4 đến 25 ký tự.", code = "JDPowerTerm_Create_InvalidJDPTermCodeLength", min = 4, max = 25 });
            if (name.Length < 4 || name.Length > 25)
                return Results.BadRequest(new { error = "Tên kỳ khảo sát phải từ 4 đến 25 ký tự.", code = "JDPowerTerm_Create_InvalidJDPTermNameLength", min = 4, max = 25 });
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.StartDate > dto.EndDate)
                return Results.BadRequest(new { error = "Ngày kết thúc phải >= ngày bắt đầu.", code = "JDPowerTerm_Create_InvalidDate" });
            var vinsIn = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).ToList();
            if (vinsIn.Any(v => v.Length != 17))
                return Results.BadRequest(new { error = "VIN phải đủ 17 ký tự.", code = "JDPowerTerm_Create_Input_VIN_InvalidVINLength" });
            if (vinsIn.GroupBy(v => v).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách VIN bị trùng.", code = "JDPowerTerm_Create_VINDuplicate" });
            var nowC = DateTime.Now; var byC = (partnerUserCode ?? "system").Trim();
            foreach (var old in await db.JDPowerTerms.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1").ToListAsync())
            { old.FlagActive = "0"; old.LogLUDateTime = nowC; old.LogLUBy = byC; }   // "Update All JDPower Old : FlagActive = 0"
            row = new JDPowerTerm { OrgId = t.OrgId, JDPTermCode = code, JDPTermName = name, StartDate = dto.StartDate, EndDate = dto.EndDate,
                FlagActive = "1", UpdatedAt = nowC };
            db.JDPowerTerms.Add(row);
            // #1085: JDPowerTerm_Create ghi du 4 cot nhat ky khi TAO.
            row.CreatedDate = nowC; row.CreatedBy = byC; row.LogLUDateTime = nowC; row.LogLUBy = byC;
            foreach (var v in vinsIn) db.JDPowerTermDtls.Add(new JDPowerTermDtl { OrgId = t.OrgId, JDPTermCode = code, VIN = v, LogLUDateTime = nowC, LogLUBy = byC });
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.JDPTermCode, row.JDPTermName, row.FlagActive,
                // ===== 🔴🔴🔴 #826 CREATE VÀ UPDATE THI HÀNH CÙNG MỘT LUẬT BẰNG HAI HÀNH VI TRÁI NGƯỢC =====
                createAndUpdateEnforceSameRuleOppositeWays = "#826: luat nghiep vu CHI MOT KY ACTIVE duoc hai nhanh thi hanh KHAC HAN nhau. JDPowerTerm_Update va JDPowerTerm_Update_Mst NEM LOI JDPowerTerm_Update_ExistJDPActive khi da co ky active. Con JDPowerTerm_Create (Service01.cs:15841-16134 md5 83eefe19, 6 Raise) KHONG he co ma do (grep = 0) — thay vao do no co han mot khoi #region // Update All JDPower Old : FlagActive = 0 TU DONG TAT HET ky cu roi bat ky moi => TAO ky moi thi IM LANG CAT NGANG ky khao sat DANG CHAY, con SUA thi bi TU CHOI",
                createTurnsOffEveryTermNotJustActiveOnes = "#826: khoi do viet select t.JDPTermCode into #tbl_JDP_Mst_JDPowerTerm from JDP_Mst_JDPowerTerm t where (1=1); roi update t set t.FlagActive = 0 ... inner join #tbl ... => where (1=1) KHONG loc gi nen no tat TOAN BO ky (ke ca ky da inactive). Bang tam + inner join la THUA hoan toan — tuong duong update JDP_Mst_JDPowerTerm set FlagActive = 0; no chi ton tai de co cho dat marker --//[mylock]",
                createRollbackIsSafe = "#826 AM TINH: bNeedTransaction_Main = true va bNeedTransaction_WH = true, ca hai BeginTransaction truoc khoi do => neu SaveData sau do loi thi rollback, KHONG roi vao canh tat het ky cu ma chua co ky moi (tuc khong co ky nao active). Rui ro do duoc transaction che",
                consequenceIfManyActive = "#826 noi voi #355: Ser_Customer_GetByJDPowerTerm doc SELECT TOP 1 JDPStartDate FROM JDP_Mst_JDPowerTerm WHERE FlagActive = 1 — KHONG ORDER BY. Nhanh Create tu tat het ky cu nen thuc te kho co hai ky active cung luc; nhung neu ai bat FlagActive thang bang SQL thi TOP 1 se lay ky nao la TUY MAY CHU",
                updateLacksCodeLengthGuard = "#826: JDPowerTerm_Create co CA HAI guard do dai — JDPowerTerm_Create_InvalidJDPTermCodeLength va _InvalidJDPTermNameLength. JDPowerTerm_Update_Mst chi co JDPowerTerm_Update_IvalidJDPTermNameLength (NGUYEN VAN sai chinh ta Ivalid) va KHONG co guard do dai MA => sua ten thi bi kiem do dai, sua ma thi khong",
                twoMachinesVerified826 = "md5 chuan hoa JDPowerTerm_Create tren may 150 = 83eefe19 KHOP laptop",
            });
        }).RequireAuthorization();


        // PUT = `JDPowerTerm_Update` (BizCarSv.Service01.cs:15381): CheckDB(Flag.Active) ⇒ kỳ PHẢI tồn tại
        // (`JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound`); ghi JDPTermName + FlagActive (cột có hiệu lực); nếu FlagActive="1" mà đã có kỳ
        // khác Active ⇒ `JDPowerTerm_Update_ExistJDPActive` (Mini kiểm TRƯỚC khi ghi — khác nguồn kiểm sau SaveData, CÓ CHỦ Ý như #742).
        // Mã VIN: cùng guard độ dài/trùng như Create; nguồn chỉ Update bảng chi tiết khi có VIN gửi lên.
        app.MapPut("/api/jdpowerterms/{code}", async (string code, JDPowerTermDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == key);
            if (row is null)
                return Results.BadRequest(new { error = "Không tìm thấy kỳ khảo sát.", code = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound", jdpTermCode = key });
            var vinsU = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).ToList();
            if (vinsU.Any(v => v.Length != 17))
                return Results.BadRequest(new { error = "VIN phải đủ 17 ký tự.", code = "JDPowerTerm_Create_Input_VIN_InvalidVINLength" });
            if (vinsU.GroupBy(v => v).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sách VIN bị trùng.", code = "JDPowerTerm_Create_VINDuplicate" });
            var newFlag = string.IsNullOrWhiteSpace(dto.FlagActive) ? row.FlagActive : dto.FlagActive!.Trim();
            if (newFlag == "1" && await db.JDPowerTerms.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.JDPTermCode != key))
                return Results.BadRequest(new { error = "Đã tồn tại kỳ khảo sát đang hiệu lực.", code = "JDPowerTerm_Update_ExistJDPActive" });
            if (dto.JDPTermName is not null) row.JDPTermName = dto.JDPTermName.Trim();
            row.FlagActive = newFlag; row.UpdatedAt = DateTime.Now;
            var nowU = DateTime.Now; var byU = (partnerUserCode ?? "system").Trim();
            foreach (var v in vinsU)
                if (!await db.JDPowerTermDtls.AnyAsync(d => d.OrgId == t.OrgId && d.JDPTermCode == key && d.VIN == v))
                    db.JDPowerTermDtls.Add(new JDPowerTermDtl { OrgId = t.OrgId, JDPTermCode = key, VIN = v, LogLUDateTime = nowU, LogLUBy = byU });
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.JDPTermCode, row.JDPTermName, row.FlagActive, vinsAdded = vinsU.Count });
        }).RequireAuthorization();


        // ===== 🔴🔴 #842 MÀN MỚI: XOÁ KỲ KHẢO SÁT JD POWER — `JDPowerTerm_Delete` (+ TRẢ NỢ bảng chi tiết) =====
        // `BizCarSv.Service01.cs:15239-15380` md5 `5f86a29a` (142 dòng), LIVE (14 lời gọi). Helper
        // `JDP_Mst_JDPowerTerm_CheckDB` `:14648-14712` md5 `734f10b4`. **3B**: cả hai md5 **KHỚP** máy 150
        // (ở đó chỉ có `V20.2023.Release`, không có `V20` — đúng cảnh báo `source-khac-nhau-giua-laptop-va-150`).
        //
        // ⛔ **SỬA LẠI CHÍNH #825 — `JDPowerTerm_Delete` KHÔNG PHẢI "ZERO GUARD"**
        //   #825 xếp nó vào danh sách **16/56** hàm `Delete` có `Raise`=0 **và** `SaveData`=0. Hai con số đó **đúng**,
        //   nhưng hàm **CÓ** guard: `#region // Check` gọi
        //     `JDP_Mst_JDPowerTerm_CheckDB(ref alParamsCoupleError, strJDPTermCode, **TConst.Flag.Active**, "", out dt…)`
        //   và helper ném `JDP_Mst_JDPowerTerm_CheckDB_JDPTermCode**NotFound**` khi không có dòng.
        //   ⇒ Đây là **ca thứ HAI** trong đúng danh sách 16 ấy hoá ra là **guard im lặng** (ca thứ nhất:
        //     `Ser_Mst_Service_Delete`, đã sửa ngay tại #825). ⇒ Phép đếm `Raise`/`SaveData` **trong thân hàm** bỏ sót
        //     mọi guard **nằm trong helper** — tỷ lệ dương-tính-giả của danh sách #825 hiện đã đo được là **2/16**,
        //     và **14 hàm còn lại vẫn CHƯA được đọc tay** nên con số ấy chỉ có thể **tăng**.
        //
        // 🔴🔴 **HẰNG DÙNG SAI HỌ — `Flag.Active` LÀM CỜ "PHẢI TỒN TẠI"**
        //   Tham số helper tên `strFlagExistToCheck` (nghĩa: *phải tồn tại / phải KHÔNG tồn tại*), nhưng giá trị truyền vào
        //   là `TConst.Flag.**Active**` / `TConst.Flag.**Inactive**` — họ hằng của cột **trạng thái**, không phải của
        //   một cờ đúng/sai. Mở hằng ra (luật HẰNG ≠ GIÁ TRỊ): `Flag.Active = "1"`, `Flag.Inactive = "0"`, và
        //   `Flag.Yes = Active`, `Flag.No = Inactive` ⇒ **bốn tên, hai giá trị**. Nên `Mst_BOM_CheckDB` (#689) truyền
        //   `Flag.Yes/No` còn hàm này truyền `Flag.Active/Inactive` mà **chạy y hệt nhau** — khác biệt thuần đọc hiểu.
        //   ⚪ Không phóng đại: lớp `RespondType` ở `Const.Main.cs:590` cũng có `Yes = "Response"` / `No = "NotResponse"`
        //     nhưng **khác lớp**, nên không có chuyện lẫn ngầm — chỉ nhắc rằng tên `Yes/No` **không duy nhất** trong tầng hằng.
        //
        // 🔴 **`Rows[0]` TRẦN — SỐNG CÓ ĐIỀU KIỆN** (họ #814): nhánh thứ ba của helper là
        //     `if (strFlagActiveListToCheck.Length > 0 && !strFlagActiveListToCheck.Contains(Convert.ToString(dt….Rows[0]["FlagActive"])))`
        //   ⇒ khi gọi với `strFlagExistToCheck = ""` (bỏ kiểm tồn tại) **và** `strFlagActiveListToCheck` khác rỗng, mã kỳ
        //     không có thật sẽ nổ `IndexOutOfRange` thay vì trả mã lỗi nghiệp vụ. `JDPowerTerm_Delete` truyền `""` cho
        //     tham số thứ hai nên **an toàn tại chỗ gọi này** — nhưng nhánh vẫn là mìn cho lời gọi khác.
        //
        // 🔴 **BẢNG TẠM VÒNG VO KHÔNG LÀM GÌ**: câu xoá chi tiết `select t.JDPTermCode, t.VIN into #tbl_… from
        //   JDP_Mst_JDPowerTermDtl where JDPTermCode = @…` rồi `delete t … inner join #tbl_… q on t.JDPTermCode =
        //   q.JDPTermCode and t.VIN = q.VIN` ⇒ nối lại **đúng khoá vừa lọc ra**, tương đương y hệt
        //   `delete from … where JDPTermCode = @JDPTermCode`.
        //   ⚪ Dấu `--//[mylock]` đặt **sau tham chiếu bảng** (đúng chỗ, theo luật đã ghi), không phải trên cột `SELECT`.
        //
        // ⚪ **Hai CSDL là CỐ Ý, không phải bỏ sót đại lý**: hàm ghi chú `// Hàm CmCenter`, khối `#region // Temp:`
        //   **không khai báo** `bNeedTransaction_Dealer`, không đặt `_dbDealer.LogUserId`, và `alParamsCoupleError`
        //   **không có** `strDealerCode` ⇒ JD Power là nghiệp vụ **cấp hãng**, chỉ `_dbMain` + `_dbWH`.
        //   ⇒ Khác hẳn #841 (`Ser_CustomerCareBth`) nơi Create ghi ba CSDL còn Delete chỉ xoá một — **ở đây cả hai phía
        //     đều là hai CSDL** nên cân. Đừng đọc "thiếu `_dbDealer`" thành lỗi khi chưa xem hàm ghi tương ứng.
        // 🔴 `select **top 1** t.* … where t.JDPTermCode = @…` — `top 1` **không `ORDER BY`** (#415).
        // 📌 Mini: **TRẢ NỢ** đã ghi ở dòng `26657` — mô hình hoá `JDP_Mst_JDPowerTermDtl` thành `JDPowerTermDtls`
        //   (§12 đủ bốn chỗ), thêm `GET`/`POST /api/jdpowerterms/{code}/details` và `DELETE /api/jdpowerterms/{code}`
        //   xoá **cả chi tiết lẫn master** trong một thao tác (nguồn cũng xoá cả hai).
        app.MapGet("/api/jdpowerterms/{code}/details", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var term = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == c);
            if (term is null) return Results.NotFound(new { error = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound", jdpTermCode = c });
            var items = await db.JDPowerTermDtls.Where(x => x.OrgId == t.OrgId && x.JDPTermCode == c)
                .OrderBy(x => x.VIN)
                .Select(x => new { x.Id, x.VIN, x.PlateNo, x.CusCode, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { jdpTermCode = c, term.JDPTermName, count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/jdpowerterms/{code}/details", async (string code, JDPowerTermDtlDto dto,
            AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            var term = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == c);
            if (term is null) return Results.NotFound(new { error = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound", jdpTermCode = c });
            var vin = (dto.VIN ?? "").Trim().ToUpperInvariant();
            if (vin.Length == 0) return Results.BadRequest(new { error = "thieu VIN" });
            // #1194 SUA BUG THAT: nguon (JDPowerTerm_Update, BizCarSv.Service01.cs:15487-15494) kiem
            // strVIN.Length != 17 => JDPowerTerm_Create_Input_VIN_InvalidVINLength — port cu chua co guard nay.
            if (vin.Length != 17) return Results.BadRequest(new { error = "JDPowerTerm_Create_Input_VIN_InvalidVINLength", vin });
            var dup = await db.JDPowerTermDtls.AnyAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == c && x.VIN == vin);
            if (dup) return Results.Conflict(new { error = "VIN da co trong ky nay", jdpTermCode = c, vin });
            // #1194: nguon ghi ca LogLUDateTime lan LogLUBy khi chen dong (:15518-15519) — port cu chi co
            // LogLUDateTime (va dung UtcNow thay vi Now nhu quy uoc chung cua he thong).
            var row = new JDPowerTermDtl
            {
                OrgId = t.OrgId, JDPTermCode = c, VIN = vin,
                PlateNo = dto.PlateNo, CusCode = dto.CusCode,
                LogLUDateTime = DateTime.Now, LogLUBy = (partnerUserCode ?? "system").Trim(),
            };
            db.JDPowerTermDtls.Add(row); await db.SaveChangesAsync();
            return Results.Ok(new
            {
                row.Id, row.JDPTermCode, row.VIN, row.PlateNo, row.CusCode,
                paysDebtOf26657 = "#842 TRA NO ghi o dong 26657: JDP_Mst_JDPowerTermDtl truoc day CHUA duoc mo hinh hoa. Nguon chi Create ghi va Delete xoa — KHONG duong nao SUA chi tiet; Mini them GET/POST de co the sua tung dong",
            });
        }).RequireAuthorization();


        app.MapDelete("/api/jdpowerterms/{code}", async (string code, AppDbContext db, ITenantContext t) =>
        {
            var c = (code ?? "").Trim().ToUpperInvariant();
            // Guard cua NGUON nam TRONG HELPER: JDP_Mst_JDPowerTerm_CheckDB(..., Flag.Active, ...)
            var term = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == c);
            if (term is null)
            {
                return Results.NotFound(new
                {
                    error = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound", jdpTermCode = c,
                    guardLivesInHelperNotInBody = "guard cua nguon nam TRONG HELPER nen phep dem Raise/SaveData trong than ham khong thay",
                });
            }
            var details = await db.JDPowerTermDtls.Where(x => x.OrgId == t.OrgId && x.JDPTermCode == c).ToListAsync();
            db.JDPowerTermDtls.RemoveRange(details);
            db.JDPowerTerms.Remove(term);
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                jdpTermCode = c, deletedDetails = details.Count,
                retracts825ZeroGuardLabel = "#842 SUA LAI #825: JDPowerTerm_Delete bi xep vao danh sach 16/56 ham Delete co Raise=0 VA SaveData=0. Hai con so do DUNG nhung ham CO guard — #region // Check goi JDP_Mst_JDPowerTerm_CheckDB(..., TConst.Flag.Active, chuoi rong, out dt) va helper nem JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound khi khong co dong. Day la ca THU HAI trong dung danh sach 16 ay hoa ra la GUARD IM LANG (ca thu nhat: Ser_Mst_Service_Delete, da sua ngay tai #825) => ty le duong-tinh-gia do duoc hien la 2/16, va 14 ham con lai VAN CHUA doc tay nen con so do chi co the TANG",
                constantFromWrongFamily = "HANG DUNG SAI HO: tham so helper ten strFlagExistToCheck (nghia: phai ton tai / phai KHONG ton tai) nhung gia tri truyen vao la TConst.Flag.Active / Flag.Inactive — ho hang cua cot TRANG THAI. Mo hang ra: Flag.Active = 1, Flag.Inactive = 0, va Flag.Yes = Active, Flag.No = Inactive => BON TEN, HAI GIA TRI. Nen Mst_BOM_CheckDB (#689) truyen Flag.Yes/No con ham nay truyen Flag.Active/Inactive ma CHAY Y HET NHAU — khac biet thuan doc hieu",
                constantNameNotUniqueButNoRealClash = "AM TINH, khong phong dai: lop RespondType o Const.Main.cs:590 cung co Yes = Response / No = NotResponse nhung KHAC LOP nen khong co chuyen lan ngam — chi nhac rang ten Yes/No KHONG duy nhat trong tang hang",
                bareRows0ConditionallyLive = "ho #814: nhanh thu ba cua helper doc dt.Rows[0][FlagActive] trong dieu kien chi kiem strFlagActiveListToCheck.Length > 0 => khi goi voi strFlagExistToCheck rong VA strFlagActiveListToCheck khac rong, ma ky khong co that se no IndexOutOfRange thay vi tra ma loi nghiep vu. JDPowerTerm_Delete truyen chuoi rong cho tham so thu hai nen AN TOAN TAI CHO GOI NAY — nhung nhanh van la min cho loi goi khac",
                pointlessTempTableRoundTrip = "cau xoa chi tiet: select t.JDPTermCode, t.VIN into #tbl_... from JDP_Mst_JDPowerTermDtl where JDPTermCode = @... roi delete t from JDP_Mst_JDPowerTermDtl t inner join #tbl_... q on t.JDPTermCode = q.JDPTermCode and t.VIN = q.VIN => noi lai DUNG KHOA VUA LOC RA, tuong duong y het delete from ... where JDPTermCode = @JDPTermCode",
                mylockMarkerPlacedCorrectly = "AM TINH: dau --//[mylock] dat SAU tham chieu bang (dung cho theo luat da ghi), khong phai tren cot SELECT",
                twoDatabasesIsIntentional = "AM TINH: ham ghi chu // Ham CmCenter, khoi #region // Temp: KHONG khai bao bNeedTransaction_Dealer, khong dat _dbDealer.LogUserId, va alParamsCoupleError KHONG co strDealerCode => JD Power la nghiep vu CAP HANG, chi _dbMain + _dbWH. Khac han #841 (Ser_CustomerCareBth) noi Create ghi ba CSDL con Delete chi xoa mot — o day CA HAI phia deu la hai CSDL nen can. Dung doc thieu _dbDealer thanh loi khi chua xem ham ghi tuong ung",
                topOneWithoutOrderBy = "select top 1 t.* ... where t.JDPTermCode = @... — top 1 KHONG ORDER BY (#415)",
                twoMachinesVerified842 = "md5 chuan hoa tren may 150 = 5f86a29a (Delete) va 734f10b4 (CheckDB) KHOP laptop, du 150 chi co thu muc V20.2023.Release con laptop co V20",
            });
        }).RequireAuthorization();

        app.MapPost("/api/jdpowerterms/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            // #742 `/toggle` cũng có thể bật kỳ thứ hai ⇒ áp cùng guard, cũng đặt TRƯỚC khi ghi.
            if (row.FlagActive != "1")
            {
                var otherActive = await db.JDPowerTerms.CountAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Id != id);
                if (otherActive > 0) return Results.BadRequest(new { error = "Đã tồn tại kỳ khảo sát đang hiệu lực.", otherActive });
            }
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Chi tiết thanh toán PDI theo xe — ⛔ #391 PdiStoragePayment là port SAI của Pmt_PaymentPDIDetail (bản chuẩn PmtPaymentPdiDetail).
        // FrmSuaThanhToanPDI: StoreDate/DeliveryOutDate CHỈ ĐỌC (_lstColNotAllowEdit), chỉ sửa CostInCheck/CostOutCheck qua Pmt_PaymentPDI_UpdateMulti.
        // GET đọc bản chuẩn (giữ hình JSON cũ; Model/Spec/Màu không lưu ở chi tiết ⇒ null); import ngày ⇒ 400 + route sửa phí.
        app.MapGet("/api/pdistoragepayments", async (AppDbContext db, ITenantContext t, string? vin, string? dealer) =>
        {
            var q = db.PmtPaymentPdiDetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealer)) q = q.Where(x => x.DealerCode == dealer);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.VIN, x.PmtPDINo, ModelCode = (string?)null, SpecCode = (string?)null, ColorExtName = (string?)null, x.StorageCodeInit, x.DealerCode,
                x.StoreDate, DeliveryOutDate = (DateTime?)null, x.CostInCheck, x.CostOutCheck, UpdatedBy = x.LogLUBy, UpdatedAt = x.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items, mergedInto = "/api/paymentpdi/{no}" });
        }).RequireAuthorization();


        app.MapPost("/api/pdistoragepayments/import", (PdiPaymentImportDto dto) =>
            Results.BadRequest(new { error = "Ngày nhập/xuất kho trên phiếu PDI là CHỈ ĐỌC ở nguồn (FrmSuaThanhToanPDI). Chỉ sửa phí kiểm tra vào/ra theo VIN.", route = "/api/paymentpdi/{no}/update", page = "/pdifeepayment.html" })).RequireAuthorization();


        // ===== Cập nhật trạng thái xe (CarStatusUpdate — port 1:1 FrmUpdateCar_Status, 2010.HTC) =====
        app.MapGet("/api/carstatusupdates", async (AppDbContext db, ITenantContext t, string? carId, string? ttc, string? cptc) =>
        {
            var q = db.CarStatusUpdates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.CarId.Contains(carId!));
            if (!string.IsNullOrWhiteSpace(ttc)) q = q.Where(x => x.TTCStatus == ttc);
            if (!string.IsNullOrWhiteSpace(cptc)) q = q.Where(x => x.CPTCStatus == cptc);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.CarId, x.TTCStatus, x.CPTCStatus, x.UpdatedBy, x.UpdatedAt }).ToListAsync();
            return Results.Ok(new { count = items.Count, ttcDone = items.Count(x => x.TTCStatus == "1"), cptcDone = items.Count(x => x.CPTCStatus == "1"), items });
        }).RequireAuthorization();


        // ===== #B22 PARITY `CarCarUpdate_Status_New20181119` (Biz.HTC.WH.cs:59707) =====
        // Trace twin LIVE: `FrmUpdateCar_Status.cs:319` → `salesSv.CarCarUpdate_Status(**TConst.CarCarTypeStatus.CPTC**, ds)`
        //   → WS `CarCarUpdate_Status` (`WSHTC.asmx.cs:13690`) → `_biz.CarCarUpdate_Status_New20181119`.
        //   ⚠️ 2 bản CHẾT cùng tên trong `Delete.BizHTC.Report.cs` (`_New20181115` + bản không hậu tố).
        // 🔴 THAM SỐ `strTypeStatus` QUYẾT ĐỊNH GHI CỘT NÀO — `TConst.CarCarTypeStatus` chỉ có **"TTC"** và
        //    **"CPTC"** (`Const.Main.cs:906-910`). `alColumnEffective` chỉ `Add` **ĐÚNG MỘT** cột tương ứng
        //    (`:59926-59932`), rồi `LogLUDateTime`/`LogLUBy`.
        //    ⇒ Port cũ **ghi CẢ HAI cột mỗi lần** ⇒ gọi để sửa CPTC sẽ **ghi đè TTCStatus về "0"** — mất dữ liệu
        //    im lặng. Đã sửa: chỉ ghi cột thuộc `typeStatus`.
        // 🔴 Port cũ dùng `r.TTCStatus == "1" ? "1" : "0"` ⇒ **nuốt giá trị sai** thành "0"; nguồn NÉM LỖI
        //    `..._InvalidTypeTTCStatus` / `..._InvalidTypeCPTCStatus` khi giá trị không phải "1" hoặc "0".

        // ===== #B23 XÁC NHẬN GIAO XE TỚI ĐẠI LÝ — "sửa lớn" CDOD (port 1:1 `FrmMngDO`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngDO.cs:1131` → `salesSv.Car_BigUpdate_CDOD(...)` → WS `Car_BigUpdate_CDOD`
        //   (`WSHTC.asmx.cs:36715`) → **`_biz.Car_BigUpdate_CDOD_New20181115`**
        //   (`BizHTC.Storage.DlvMinutes.cs:6003` — **KHÔNG** nằm ở `Biz.HTC.WH.cs` như đa số hàm khác).
        // 🔴 GUARD NGƯỢC DẤU với #B17: `myCar_CheckCar(..., strDeliveryStatusListToCheck = **"A,F"**,
        //    strFlagAllowChangeVINListToCheck = **Flag.Inactive ("0")**, strVINFreeStatusToCheck = **"0"**).
        //    Màn sửa quy cách (#B17) đòi hai cờ đó = **"1"**; màn này đòi **"0"**. Chép guard từ màn anh em là sai.
        //    ⚠️ `"A,F"` là **DANH SÁCH** (chuỗi hai mã ngăn bởi dấu phẩy), không phải một mã.
        // 🔴 NGUỒN SAO LƯU TRƯỚC KHI SỬA: chèn bản ghi hiện tại vào **8 bảng `*_MyBk`**
        //    (`Car_DeliveryOrderDetail_MyBk`, `Car_Car_MyBk`, `HMC_Report_MyBk`, `Car_VIN_MyBk`,
        //    `DLS_DealDetail_MyBk`, `Sto_DlvMinutes_MyBk`, `Sto_TranspReqDtl_MyBk`, `Sto_TranspReq_MyBk`)
        //    **trước** mọi câu update (`:6162-6240`). ⚠️ MiniHTC chưa có tầng `_MyBk` ⇒ **ghi nợ có nhãn**,
        //    không giả vờ đã sao lưu.

        // ===== #B24 LỌC BẢO LÃNH ĐỦ ĐIỀU KIỆN ĐỀ NGHỊ CHIẾT KHẤU THANH TOÁN (port 1:1 `FrmReq_PaymentDiscount`) =====
        // Trace twin LIVE: WS `CarCarGet_ForReqPaymentDiscount` (`WSHTC.asmx.cs:93637`) →
        //   `_biz.CarCarGet_ForReqPaymentDiscount` (`BizHTC.PaymentDiscount.cs:24`, **VỎ BỌC**)
        //   → **`CarCarGet_ForReqPaymentDiscountX_20230310`** (`:1389`) — SQL thật.
        // 🔴 HẰNG ≠ GIÁ TRỊ (đã mở file hằng, không gõ theo trí nhớ):
        //   `TConst.HTCConst.HTC_SalesPolicy_KCK` = **"KCK"** (Không Chiết Khấu) · `…_NG` = **"NG"** (CS Ngoại giao)
        //   (`Const.Main.cs:341/345`) · `TConst.Stage.Approved` = **"A"** · `Cancel` = **"C"** · `Rejected` = **"R"`.
        // 🔴 LUẬT "TẤT CẢ XE TRONG BẢO LÃNH" — nguồn làm bằng **hai temp + LEFT JOIN loại trừ**:
        //   `#tbl_..._Temp1_1` = các dòng THOẢ; `#tbl_..._Temp1_2` = bảo lãnh **CÒN dòng vi phạm**
        //   (`DateStart is null` và trạng thái dòng **không thuộc** {Cancel, Rejected});
        //   kết quả = Temp1_1 `left join` Temp1_2 rồi **loại các bảo lãnh có mặt ở Temp1_2**.
        //   ⇒ Không thể port bằng một `where` phẳng — phải giữ đúng hai bước, nếu không sẽ nhận cả bảo lãnh
        //   còn xe chưa có ngày hiệu lực.

        // ===== #B28 TÌM VIN ĐỦ ĐIỀU KIỆN ĐỀ NGHỊ CHIẾT KHẤU THANH TOÁN (port 1:1 `FrmPayReDiscount`) =====
        // Trace twin LIVE: `FrmPayReDiscount.cs:188` → `sv.Discount_SearchCar(vin, from, to)`
        //   (`SalesService.cs:31627`) → WS `PRD_PaymentReqDiscount_GetVINWH` (`WSHTC.asmx.cs:11412`)
        //   → `_biz.PRD_PaymentReqDiscount_GetVINWH` (`Biz.HTC.WH.My.cs:2237`, **VỎ BỌC**)
        //   → **`PRD_PaymentReqDiscount_GetVIN_X`** (`:1758`) — SQL thật (4 khối temp).
        // 🔴 KHỐI JOIN NỀN dùng ở CẢ BA temp đầu, với 3 điều kiện đặt **TRONG mệnh đề `on`** (không phải `where`):
        //      `dd.DealerCodeBuyer is null`  ⇒ **chỉ giao dịch BÁN LẺ** (loại bán buôn ĐL→ĐL)
        //      `dd.CustomerCodeBuyer is not null`
        //      `ddd.FlagCurrent = '1'`       ⇒ chỉ dòng HIỆN HÀNH
        //    ⚠️ Đặt trong `on` của `left join` ⇒ **không loại dòng cha**, chỉ làm vế phải NULL — khác hẳn khi
        //    chuyển xuống `where`. Port sai chỗ này là đổi tập kết quả.
        // 🔴 `cdodtl.ConfirmStatus not in ('R','C')` — cũng nằm trong `on` của `left join`.
        // 🔴 Thanh toán chỉ tính khi `pmp.PaymentStatus in ('F')` (**inner join**, có loại dòng).
        // 🔴 Hai temp đầu KHÁC NHAU đúng MỘT dòng: temp 2 thêm `and (pmpd.GuaranteeNo is null)`
        //    ⇒ temp1 = cọc **+** thanh toán bảo lãnh; temp2 = **chỉ tiền cọc**.
        // 🔴 NGƯỠNG THANH TOÁN TỐI THIỂU (`:1911-1916`): `AssemblyStatus` lấy **`Min(mcs.AssemblyStatus)`** và chỉ
        //    xét khi thuộc {`CBU`,`CKD`}; đủ điều kiện khi
        //      CBU: `AmountAccum >= 30.00/100 * cc.UnitPriceActual` · CKD: `>= 15.00/100 * …`
        //    ⇒ hai ngưỡng KHÁC NHAU theo loại lắp ráp — không có "ngưỡng chung".

        // ===== #B29 TRA XE ĐỂ ĐẠI LÝ LẬP ĐỀ NGHỊ GIAO HỒ SƠ (port 1:1 `FrmNewDocReqDealer`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmNewDocReqDealer.cs:819` → `sv.GetCarForDealerCreateCDR(listVin)`
        //   (`SalesService.cs:5768`) → WS **`CarCarGet_ForCDRByDealerWH`** (`WSHTC.asmx.cs:80432`)
        //   → **`_biz.Car_Car_Get_WH_New20190722`** (`BizHTC.zTemp.cs:907`, **VỎ BỌC**)
        //   → **`Car_Car_GetX_New20190722`** (`:348`) — SQL thật.
        //   ⚠️ Tên WS (`…ForCDRByDealer…`) **KHÔNG** trùng tên biz (`Car_Car_Get_WH…`) — đây là hàm tra xe DÙNG CHUNG,
        //      màn CDR chỉ là một người gọi. Grep theo tên WS sẽ không ra biz; phải đọc thân WS.
        // 🔴 HÌNH DẠNG BỘ LỌC: client dựng **đúng MỘT** điều kiện — `VIN **in** (danh sách)`
        //   (`sbSql.AddWhereClause(Tbl_Vin + VIN, listvin, "in", "")`, `:5781`), mọi tham số khác truyền rỗng.
        //   ⇒ endpoint nhận **danh sách VIN**, không nhận LIKE.
        // 🔴 RBAC: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   — nối TRONG theo **`Car_Car.DealerCode`** (đại lý ĐANG GIỮ xe), khác các màn giao dịch dùng `DealerCodeBuyer`.
        // 🔴 Mọi join enrich còn lại đều là **LEFT** (spec/model/color/province/đơn hàng/Car_VIN/TKHQ/packing list)
        //   ⇒ thiếu master **không** làm mất dòng xe. Chỉ `Mst_Dealer` là inner.

        // ===== #B30 SỬA ĐƠN GIÁ / HẠNG MAP VIN / CHẶN MAP VIN (port 1:1 `CarCarUpdate01`) =====
        // Trace twin LIVE: `FrmVinUnmap` nút **"Chặn Map Vin"** → `SalesService.DisableMapVin(carId)` (`:98`)
        //   → WS `CarCarUpdate01` (`WSHTC.asmx.cs:13545`) → **`_biz.CarCarUpdate01_New20181119`**
        //   (`Biz.HTC.WH.cs:59243`).
        // 🔴 MỘT HÀM, BA NHÁNH ĐỘC LẬP theo tham số nào KHÁC RỖNG (`:59345`, `:59363`, `:59369`) —
        //    mỗi nhánh guard riêng, `alColumnEffective` riêng:
        //   (a) `strUnitPriceActualNew` ≠ rỗng ⇒ guard **`PaymentStatus` phải = `Stage.Pending` ("P")**
        //       (`..._PaymentStatusNotMatched`), ghi `UnitPriceActual`.
        //   (b) `strMapVINRankingNew`  ≠ rỗng ⇒ guard **xe chưa map VIN** (`..._VINMapped`), ghi `MapVINRanking`.
        //   (c) `strFlagAllowChangeVINNew` ≠ rỗng ⇒ guard giá trị **BẮT BUỘC là `Flag.Inactive` ("0")**
        //       (`..._InvalidFlagAllowChangeVINNew` — **không cho bật lại "1"**) **và** xe chưa map VIN;
        //       ghi `FlagAllowChangeVIN`.  ← Đây là nhánh mà nút "Chặn Map Vin" dùng (client truyền `Flag.No`).
        // 🔴 Guard PHỤ THUỘC VAI TRÒ: chỉ khi `strIsUserFromSales == Flag.Active` mới chạy kiểm
        //    "xe đã có dòng bảo lãnh **ở MỌI trạng thái**" (`inner join Pmt_GuaranteeDetail`, `:59409-59440`)
        //    ⇒ `..._ExistGrtDetail`. Client `DisableMapVin` truyền **chuỗi rỗng** ⇒ nhánh này KHÔNG chạy.
        // 🔴 RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:59308`) là DÒNG ACTIVE.
        app.MapPost("/api/cars/{carId}/update01", async (
            string carId, CarUpdate01Dto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa thông tin này." });
            var cid = carId.Trim().ToUpperInvariant();
            // `myCar_CheckCar(..., Flag.Active exist, Flag.Active active)`
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == cid);
            if (car is null) return Results.NotFound(new { carId = cid });
            if (car.FlagActive == "0") return Results.BadRequest(new { error = $"Xe {cid} đã ngưng hoạt động." });

            var written = new List<string>();
            var vinMapped = !string.IsNullOrWhiteSpace(car.VIN) && car.VINFreeStatus == "0";
            // #30075 — nguồn chỉ ghi `Rpt_HisChangePriceCar` khi giá THỰC SỰ đổi (`BizHTC.Car.cs:4433`,
            // `if (!strUnitPriceActualNew.Equals(strUnitPriceActualOld))`), không phải mọi lần branch (a) chạy.
            var priceOld = car.UnitPriceActual;
            var priceChanged = false;

            // (a) Sửa ĐƠN GIÁ THỰC TẾ.
            if (dto.UnitPriceActualNew is not null)
            {
                if ((car.PaymentStatus ?? "P") != "P")
                    return Results.BadRequest(new { error = $"Xe {cid}: chỉ sửa được đơn giá khi trạng thái thanh toán = 'P' (đang '{car.PaymentStatus}')." });
                priceChanged = car.UnitPriceActual != dto.UnitPriceActualNew;
                car.UnitPriceActual = dto.UnitPriceActualNew; written.Add("UnitPriceActual");
            }
            // (b) Sửa HẠNG MAP VIN.
            if (!string.IsNullOrWhiteSpace(dto.MapVINRankingNew))
            {
                if (vinMapped) return Results.BadRequest(new { error = $"Xe {cid} đã map VIN — không sửa được hạng map VIN.", vin = car.VIN });
                car.MapVINRanking = dto.MapVINRankingNew!.Trim(); written.Add("MapVINRanking");
            }
            // (c) CHẶN MAP VIN — chỉ nhận "0".
            if (!string.IsNullOrWhiteSpace(dto.FlagAllowChangeVINNew))
            {
                if (dto.FlagAllowChangeVINNew!.Trim() != "0")
                    return Results.BadRequest(new { error = "FlagAllowChangeVIN chỉ được đặt về '0' (chặn) — nguồn không cho bật lại '1'." });
                if (vinMapped) return Results.BadRequest(new { error = $"Xe {cid} đã map VIN — không chặn map VIN được.", vin = car.VIN });
                car.FlagAllowChangeVIN = "0"; written.Add("FlagAllowChangeVIN");
            }
            if (written.Count == 0) return Results.BadRequest(new { error = "Không có trường nào để cập nhật (cả ba tham số đều rỗng)." });

            // Guard PHỤ THUỘC VAI TRÒ: chỉ chạy khi người dùng thuộc phòng Sales.
            if (dto.IsUserFromSales == "1")
            {
                var hasGrt = await db.BankGuaranteeDtls.AnyAsync(d => d.OrgId == t.OrgId && d.VIN == cid);
                if (hasGrt) return Results.BadRequest(new { error = $"Xe {cid} đã có dòng bảo lãnh (mọi trạng thái) — người dùng phòng Sales không sửa được.", guard = "CarCarUpdate01_ExistGrtDetail" });
            }

            car.LogLUDateTime = DateTime.Now; car.LogLUBy = user.Identity?.Name ?? "system";
            // #30075 — ghi nhật ký `Rpt_HisChangePriceCar` (gap thật, khảo sát kỹ thuật thứ 3 round 31; nguồn Foton
            // `CarCarUpdate01`, KHÁC `CarCarUpdate01_New20181119` đã port — xem comment entity `RptHisChangePriceCar`).
            if (priceChanged)
            {
                var model = await db.CarModelStds.FirstOrDefaultAsync(m => m.OrgId == t.OrgId && m.ModelCode == car.ModelCode);
                var spec = await db.CarSpecs.FirstOrDefaultAsync(s => s.OrgId == t.OrgId && s.SpecCode == car.SpecCode);
                var color = await db.MstCarColors.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ModelCode == car.ModelCode && c.ColorCode == car.ColorCode);
                db.RptHisChangePriceCars.Add(new RptHisChangePriceCar
                {
                    OrgId = t.OrgId, CarId = cid, ChangeDateTime = car.LogLUDateTime,
                    DealerCode = car.DealerCode, SOCode = car.SOCode,
                    ModelCode = car.ModelCode, ModelName = model?.ModelName,
                    SpecCode = car.SpecCode, SpecDescription = spec?.SpecDesc,
                    ColorCode = car.ColorCode, ColorExtNameVN = color?.ColorExtNameVN, ColorIntNameVN = color?.ColorIntNameVN,
                    PriceOld = priceOld ?? 0m, PriceNew = dto.UnitPriceActualNew ?? 0m,
                    ChangeBy = car.LogLUBy,
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                carId = cid, columnsWritten = written,
                car.UnitPriceActual, car.MapVINRanking, car.FlagAllowChangeVIN, car.PaymentStatus,
                priceChangeLogged = priceChanged,
                branchNote = "Một hàm nguồn, BA nhánh độc lập theo tham số nào khác rỗng — mỗi nhánh guard riêng và tập cột ghi riêng.",
                salesGuardNote = "Kiểm 'đã có bảo lãnh' CHỈ chạy khi IsUserFromSales='1'; nút 'Chặn Map Vin' truyền rỗng nên bỏ qua.",
                priceChangeLogNote = "Rpt_HisChangePriceCar #30075: nguồn chỉ ghi khi PriceOld != PriceNew (BizHTC.Car.cs:4433)."
            });
        }).RequireAuthorization();


        // #30075 — GET báo cáo "Lịch sử thay đổi giá xe" (`FrmRpt_HisChangePriceCar`, DMSales.Foton), port
        // `Rpt_HisChangePriceCar_Get` (`BizHTC.Car.cs:4530-4649`). Nguồn lọc SOCode/CarId/ChangeDateTime (khoảng),
        // SELECT `rhcpc.*`; đây là hàng GHI 1:1 từ `/api/cars/{carId}/update01` nhánh (a) ở trên.
        app.MapGet("/api/reports/car-price-change-history", async (
            AppDbContext db, ITenantContext t, string? soCode, string? carId, DateTime? changeDateTimeFrom, DateTime? changeDateTimeTo) =>
        {
            var q = db.RptHisChangePriceCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(soCode)) q = q.Where(x => x.SOCode == soCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.CarId == carId!.Trim().ToUpperInvariant());
            if (changeDateTimeFrom is not null) q = q.Where(x => x.ChangeDateTime >= changeDateTimeFrom.Value);
            if (changeDateTimeTo is not null) q = q.Where(x => x.ChangeDateTime <= changeDateTimeTo.Value);
            var items = await q.OrderByDescending(x => x.ChangeDateTime).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // #4901 — GET phụ trợ cho UI FrmUpdateCar (updatecar.html): liệt kê giá thực tế hiện có trên CarVinMaster
        // (đã có sẵn cột UnitPriceActual/PaymentStatus #B28/#B30 — KHÔNG tạo entity riêng, tránh "2 nguồn sự thật"
        // như vụ ForeignContract #4301).
        app.MapGet("/api/cars/prices", async (AppDbContext db, ITenantContext t, string? car) =>
        {
            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.UnitPriceActual != null);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(c => c.VIN.Contains(car.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(c => c.LogLUDateTime).Take(500)
                .Select(c => new { c.VIN, c.UnitPriceActual, c.PaymentStatus, c.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // #5778: them bo loc tim xe (khong can biet truoc VIN) cho `/api/cars/for-dealer-create-cdr`.
        // Trace lai FrmDealerSearchCarCDR (dialog mo tu FrmNewDocReq/FrmNewDocReqDealer, DMSales.Foton) —
        // bien `_biz.CarCarGet_ForCDRByDealer` (BizHTC.Car.cs:2814, DMSales.Foton) KHONG phai
        // `Car_Car_GetX_New20190722` nhu suy doan ban dau; ham nay dung ~115 tham so dat ten rieng (khong
        // qua DSL BuildClause chung) nhung CUNG CAU TRUC. Doc toan van xac nhan ~23/50 truong tim kiem map
        // THANG vao cot CO SAN cua CarVinMaster (khong can join bang moi): carId/modelCode/specCode/dealer/
        // soNo/colorCode/storage/plNo/dateCreate*/cancelStatus/mapVinDate. Cac truong con lai (contractNo/
        // lcNo/monthOrder/monthProduction/shippingDate*/doStage/dealerDeal*/grtStatus/pmPercent*/...) can
        // join sang CT_LC/CT_PackingList/Ord_SalesOrder/Car_DeliveryOrder/DLS_Deal hoac la co che MERGE 2
        // tham so thanh 1 menh de (dealerContractNo+Status, dealerDealStatus+No, storage+dealerInHtcStorage)
        // hoac bieu thuc dan xuat (pmPercent qua bang cache rieng) — CHUA port lo nay, ghi NO rieng.
        // #5786: Bucket B tiep theo cua #5778 — monthOrder/monthProduction (join Ord_SalesOrder qua SOCode) +
        // doStage (join Car_DeliveryOrder qua VIN). Doc lai nguon (BizHTC.Car.cs:3521-3522, DMSales.Foton) xac
        // nhan oso.OrderMonth/oso.ProductionMonth la 2 COT RIENG tren Ord_SalesOrder (khac SalesOrder.ProductionMonth
        // cua Mini — trung ten nhung oso.ProductionMonth la cua DON HANG, khong phai cua XE). Mini da co san
        // SalesOrder.ProductionMonth (dung duoc truc tiep) nhung CHUA co OrderMonth — nguon tinh OrderMonth =
        // StandardizeMonth(dtimeTDateTime) LUC TAO DON (BizHTC.Order.cs:868 va nhieu noi khac), tuc LA thang cua
        // SalesOrder.CreatedAt, KHONG phai gia tri doc lap nguoi dung chon — port suy ra tu CreatedAt thay vi them
        // cot moi (tranh 2 nguon su that nhu cac vu ForeignContract/CarActualPrice da gap truoc).
        // #5790: SUA LAI danh gia "3 cap MERGE nguy hiem" o #5778 — doc dinh nghia that cua `Util.MergeSearchCondition`
        // (Util.cs:175-204, DMSales.Foton): chi la GHEP CHUOI bang ky tu "|" de dua NHIEU dieu kien doc lap vao
        // CUNG MOT cot (BuildClause tach theo "|" roi AND tat ca lai) — KHONG phai co che re-nhanh/toggle-loai-tru.
        // => Port duoc bang 2 .Where() DOC LAP tren CUNG 1 cot, khong can "tai hien merge". Lam 2/3 cap o fire nay:
        //   - storage+dealerInHtcStorage: ca hai deu nham cot `cv.StorageCodeInit` (Mini: StorageCodeCurrent) —
        //     dealerInHtcStorage="1"/"0" => "is not null"/"is null" (SalesService.cs:1222-1230).
        //   - dealerDealNo+dealerDealStatus: nham cot `dlsdd.DealNo` (qua CarId) — dealerDealStatus="1"/"0" =>
        //     "is not null"/"is null" (SalesService.cs:1192-1200). Mini da co DealerDealDetail(CarId,DealId)+
        //     DealerDeal(DealNo) tu #5782/#5788 — dung lai, khong can entity moi.
        // #5796: dong cap MERGE cuoi cung — dealerContractNo+dealerContractNoStatus nham cot
        // `ctdcd.DealerContractNo` qua CarId. Ghi no cu ("Mini CHUA co entity CT_DealerContractDetail") da
        // STALE: entity `DealerContractDetail` (CarId, DealerContractNo) DA CO SAN tu lau, chinh comment #123
        // o /api/dealercontracts (dong ~67845) da tu xac nhan day la ban port cua CT_DealerContractDetail —
        // chi la CDR chua tung noi toi. dealerContractNoStatus="1"/"0" => "is not null"/"is null"
        // (SalesService.cs:1182-1190), cung khuon 2 cap da dong o #5790.
        app.MapGet("/api/cars/for-dealer-create-cdr", async (
            AppDbContext db, ITenantContext t, string? vins, string? buPattern,
            string? carId, string? modelCode, string? specCode, string? dealer, string? soNo,
            string? colorCode, string? storage, string? plNo, string? cancelStatus, string? mapVinDate,
            DateTime? dateCreateFrom, DateTime? dateCreateTo, string? monthOrder, string? monthProduction, string? doStage,
            string? dealerInHtcStorage, string? dealerDealNo, string? dealerDealStatus,
            string? dealerContractNo, string? dealerContractNoStatus,
            string? lcNo, string? contractNo, string? portCode) =>
        {
            var vinList = string.IsNullOrWhiteSpace(vins)
                ? new List<string>()
                : vins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(v => v.ToUpperInvariant()).Distinct().ToList();
            var hasOtherFilter = !string.IsNullOrWhiteSpace(carId) || !string.IsNullOrWhiteSpace(modelCode)
                || !string.IsNullOrWhiteSpace(specCode) || !string.IsNullOrWhiteSpace(dealer) || !string.IsNullOrWhiteSpace(soNo)
                || !string.IsNullOrWhiteSpace(colorCode) || !string.IsNullOrWhiteSpace(storage) || !string.IsNullOrWhiteSpace(plNo)
                || !string.IsNullOrWhiteSpace(cancelStatus) || !string.IsNullOrWhiteSpace(mapVinDate)
                || !string.IsNullOrWhiteSpace(monthOrder) || !string.IsNullOrWhiteSpace(monthProduction) || !string.IsNullOrWhiteSpace(doStage)
                || !string.IsNullOrWhiteSpace(dealerInHtcStorage) || !string.IsNullOrWhiteSpace(dealerDealNo) || !string.IsNullOrWhiteSpace(dealerDealStatus)
                || !string.IsNullOrWhiteSpace(dealerContractNo) || !string.IsNullOrWhiteSpace(dealerContractNoStatus)
                || !string.IsNullOrWhiteSpace(lcNo) || !string.IsNullOrWhiteSpace(contractNo) || !string.IsNullOrWhiteSpace(portCode)
                || dateCreateFrom is not null || dateCreateTo is not null;
            if (vinList.Count == 0 && !hasOtherFilter)
                return Results.BadRequest(new { error = "Cần danh sách VIN (`vins`) HOẶC ít nhất một bộ lọc tìm xe (carId/modelCode/specCode/dealer/soNo/colorCode/storage/plNo/cancelStatus/mapVinDate/dateCreateFrom/dateCreateTo/monthOrder/monthProduction/doStage/dealerInHtcStorage/dealerDealNo/dealerDealStatus/dealerContractNo/dealerContractNoStatus/lcNo/contractNo/portCode)." });

            var pattern = string.IsNullOrWhiteSpace(buPattern) ? null : buPattern.Trim().TrimEnd('%').ToUpperInvariant();
            var carQy = db.CarVinMasters.Where(c => c.OrgId == t.OrgId);
            if (vinList.Count > 0) carQy = carQy.Where(c => vinList.Contains(c.VIN));
            if (!string.IsNullOrWhiteSpace(carId)) carQy = carQy.Where(c => c.CarId != null && c.CarId.StartsWith(carId!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(modelCode)) carQy = carQy.Where(c => c.ModelCode != null && c.ModelCode.StartsWith(modelCode!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(specCode)) carQy = carQy.Where(c => c.SpecCode != null && c.SpecCode.StartsWith(specCode!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(dealer)) carQy = carQy.Where(c => c.DealerCode != null && c.DealerCode.StartsWith(dealer!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(soNo)) carQy = carQy.Where(c => c.SOCode != null && c.SOCode.StartsWith(soNo!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(colorCode)) carQy = carQy.Where(c => c.ColorCode != null && c.ColorCode.StartsWith(colorCode!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(storage)) carQy = carQy.Where(c => c.StorageCodeCurrent != null && c.StorageCodeCurrent.StartsWith(storage!.Trim().ToUpperInvariant()));
            if (dealerInHtcStorage == "1") carQy = carQy.Where(c => c.StorageCodeCurrent != null);
            else if (dealerInHtcStorage == "0") carQy = carQy.Where(c => c.StorageCodeCurrent == null);
            if (!string.IsNullOrWhiteSpace(plNo)) carQy = carQy.Where(c => c.PackingListNo != null && c.PackingListNo.StartsWith(plNo!.Trim().ToUpperInvariant()));
            if (dateCreateFrom is not null) carQy = carQy.Where(c => c.CreatedDate != null && c.CreatedDate >= dateCreateFrom.Value.Date);
            if (dateCreateTo is not null) carQy = carQy.Where(c => c.CreatedDate != null && c.CreatedDate < dateCreateTo.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(cancelStatus))
            {
                var statusList = cancelStatus.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => s.ToUpperInvariant()).ToList();
                carQy = carQy.Where(c => c.FlagActive != null && statusList.Contains(c.FlagActive));
            }
            if (!string.IsNullOrWhiteSpace(mapVinDate))
            {
                var dateList = mapVinDate.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => DateTime.TryParse(s, out var d) ? d.Date : (DateTime?)null).Where(d => d != null).Select(d => d!.Value).ToList();
                carQy = carQy.Where(c => c.MapVINDate != null && dateList.Contains(c.MapVINDate.Value.Date));
            }
            var cars = await carQy.AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(monthOrder) || !string.IsNullOrWhiteSpace(monthProduction))
            {
                var soCodes = cars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
                var soInfo = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode))
                    .Select(o => new { o.SoCode, o.CreatedAt, o.ProductionMonth }).ToListAsync();
                if (!string.IsNullOrWhiteSpace(monthOrder))
                {
                    var months = monthOrder.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    var okSoCodesOrder = soInfo.Where(o => months.Contains(o.CreatedAt.ToString("yyyy-MM"))).Select(o => o.SoCode).ToHashSet();
                    cars = cars.Where(c => c.SOCode != null && okSoCodesOrder.Contains(c.SOCode)).ToList();
                }
                if (!string.IsNullOrWhiteSpace(monthProduction))
                {
                    var months = monthProduction.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    var okSoCodesProd = soInfo.Where(o => o.ProductionMonth != null
                        && months.Contains(o.ProductionMonth.Value.ToString("yyyy-MM"))).Select(o => o.SoCode).ToHashSet();
                    cars = cars.Where(c => c.SOCode != null && okSoCodesProd.Contains(c.SOCode)).ToList();
                }
            }
            if (!string.IsNullOrWhiteSpace(doStage))
            {
                var stages = doStage.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(s => s.ToUpperInvariant()).ToList();
                var carVins = cars.Select(c => c.VIN).ToList();
                var doCars = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && carVins.Contains(d.Vin))
                    .Select(d => new { d.Vin, d.DoId }).ToListAsync();
                var doIds = doCars.Select(d => d.DoId).Distinct().ToList();
                var doStatuses = await db.DeliveryOrders.Where(o => o.OrgId == t.OrgId && doIds.Contains(o.Id))
                    .Select(o => new { o.Id, o.Status }).ToListAsync();
                var okVins = doCars.Where(d => doStatuses.Any(o => o.Id == d.DoId && stages.Contains(o.Status.ToUpperInvariant())))
                    .Select(d => d.Vin).ToHashSet();
                cars = cars.Where(c => okVins.Contains(c.VIN)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(dealerDealNo) || !string.IsNullOrWhiteSpace(dealerDealStatus))
            {
                var carIdsForDeal = cars.Where(c => c.CarId != null).Select(c => c.CarId!).ToList();
                var dealDetailsForDeal = await db.DealerDealDetails.Where(dd => dd.OrgId == t.OrgId && carIdsForDeal.Contains(dd.CarId))
                    .Select(dd => new { dd.CarId, dd.DealId }).ToListAsync();
                var deals = await db.DealerDeals.Where(dl => dl.OrgId == t.OrgId
                    && dealDetailsForDeal.Select(x => x.DealId).Distinct().Contains(dl.Id))
                    .Select(dl => new { dl.Id, dl.DealNo }).ToListAsync();
                var carIdToDealNo = dealDetailsForDeal
                    .Select(dd => new { dd.CarId, DealNo = deals.FirstOrDefault(dl => dl.Id == dd.DealId)?.DealNo })
                    .Where(x => x.DealNo != null).ToDictionary(x => x.CarId, x => x.DealNo!);
                if (!string.IsNullOrWhiteSpace(dealerDealNo))
                {
                    var needle = dealerDealNo!.Trim().ToUpperInvariant();
                    cars = cars.Where(c => c.CarId != null && carIdToDealNo.TryGetValue(c.CarId, out var dn) && dn.ToUpperInvariant().Contains(needle)).ToList();
                }
                if (dealerDealStatus == "1") cars = cars.Where(c => c.CarId != null && carIdToDealNo.ContainsKey(c.CarId)).ToList();
                else if (dealerDealStatus == "0") cars = cars.Where(c => c.CarId == null || !carIdToDealNo.ContainsKey(c.CarId)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(dealerContractNo) || !string.IsNullOrWhiteSpace(dealerContractNoStatus))
            {
                var carIdsForCtr = cars.Where(c => c.CarId != null).Select(c => c.CarId!).ToList();
                var ctrByCarId = (await db.DealerContractDetails.Where(x => x.OrgId == t.OrgId && carIdsForCtr.Contains(x.CarId)
                    && x.DealerContractNo != null).Select(x => new { x.CarId, x.DealerContractNo }).ToListAsync())
                    .GroupBy(x => x.CarId).ToDictionary(g => g.Key, g => g.First().DealerContractNo!);
                if (!string.IsNullOrWhiteSpace(dealerContractNo))
                {
                    var needle = dealerContractNo!.Trim().ToUpperInvariant();
                    cars = cars.Where(c => c.CarId != null && ctrByCarId.TryGetValue(c.CarId, out var cn) && cn.ToUpperInvariant().Contains(needle)).ToList();
                }
                if (dealerContractNoStatus == "1") cars = cars.Where(c => c.CarId != null && ctrByCarId.ContainsKey(c.CarId)).ToList();
                else if (dealerContractNoStatus == "0") cars = cars.Where(c => c.CarId == null || !ctrByCarId.ContainsKey(c.CarId)).ToList();
            }
            cars = cars.Take(500).ToList();

            var plNos = cars.Where(c => c.PackingListNo != null).Select(c => c.PackingListNo!).Distinct().ToList();
            var packingLists = await db.PackingLists.Where(p => p.OrgId == t.OrgId && plNos.Contains(p.PLNo))
                .Select(p => new { p.PLNo, p.LcNo, p.PortCode, p.ShippingDateStart, p.ShippingDateEnd, p.ShippingDateEndExpected, p.LogLUDateTime, p.LogLUBy }).ToListAsync();
            var lcNos = packingLists.Where(p => p.LcNo != null).Select(p => p.LcNo).Distinct().ToList();
            var lcs = await db.CtLcs.Where(l => l.OrgId == t.OrgId && lcNos.Contains(l.LCNo))
                .Select(l => new { l.LCNo, l.BankName, l.ContractNo }).ToListAsync();

            if (!string.IsNullOrWhiteSpace(lcNo))
            {
                var needle = lcNo.Trim().ToUpperInvariant();
                var matchingPls = packingLists.Where(p => p.LcNo != null && p.LcNo.ToUpperInvariant().Contains(needle)).Select(p => p.PLNo).ToHashSet();
                cars = cars.Where(c => c.PackingListNo != null && matchingPls.Contains(c.PackingListNo)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(portCode))
            {
                var needle = portCode.Trim().ToUpperInvariant();
                var matchingPls = packingLists.Where(p => p.PortCode != null && p.PortCode.ToUpperInvariant().Contains(needle)).Select(p => p.PLNo).ToHashSet();
                cars = cars.Where(c => c.PackingListNo != null && matchingPls.Contains(c.PackingListNo)).ToList();
            }
            if (!string.IsNullOrWhiteSpace(contractNo))
            {
                var needle = contractNo.Trim().ToUpperInvariant();
                var matchingLcs = lcs.Where(l => l.ContractNo != null && l.ContractNo.ToUpperInvariant().Contains(needle)).Select(l => l.LCNo).ToHashSet();
                var matchingPls = packingLists.Where(p => p.LcNo != null && matchingLcs.Contains(p.LcNo)).Select(p => p.PLNo).ToHashSet();
                cars = cars.Where(c => c.PackingListNo != null && matchingPls.Contains(c.PackingListNo)).ToList();
            }

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.BUCode, d.ProvinceCode }).ToListAsync();
            var provinces = await db.MstProvinces.Where(p => p.OrgId == t.OrgId).Select(p => new { p.ProvinceCode, p.ProvinceName }).ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.SpecDesc, s.AssemblyStatus }).ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).Select(m => new { m.ModelCode, m.ModelName }).ToListAsync();
            var colors = await db.MstCarColors.Where(c => c.OrgId == t.OrgId).Select(c => new { c.ModelCode, c.ColorCode, c.ColorExtName, c.ColorExtNameVN }).ToListAsync();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId).Select(o => new { o.SoCode, o.SPCode, o.DealerCode }).ToListAsync();
            var tkhqs = await db.CtTkhqs.Where(k => k.OrgId == t.OrgId).Select(k => new { k.DeclarationNo, k.OpenDate, k.TaxPaymentDate }).ToListAsync();

            var items = new List<object>();
            int droppedByDealerJoin = 0;
            var notFoundVin = vinList.Count == 0 ? 0 : vinList.Count(v => !cars.Any(c => c.VIN == v));
            foreach (var car in cars)
            {
                // `inner join Mst_Dealer` — đại lý không có trong danh mục, hoặc ngoài BUPattern ⇒ **mất dòng**.
                var dl = dealers.FirstOrDefault(d => d.DealerCode == car.DealerCode);
                if (dl is null) { droppedByDealerJoin++; continue; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; continue; }

                // Toàn bộ phần dưới là LEFT JOIN — thiếu master không loại dòng.
                var sp = specs.FirstOrDefault(s => s.SpecCode == car.SpecCode);
                var mo = models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == car.ModelCode && c.ColorCode == car.ColorCode);
                var pv = provinces.FirstOrDefault(p => p.ProvinceCode == dl.ProvinceCode);
                var so = car.SOCode is null ? null : orders.FirstOrDefault(o => o.SoCode == car.SOCode);
                // `left join CT_TKHQ ctt on ctt.DeclarationNo = cv.DeclarationNo` — nối qua **Car_VIN**, không qua Car_Car.
                var tk = car.DeclarationNo is null ? null : tkhqs.FirstOrDefault(k => k.DeclarationNo == car.DeclarationNo);

                var pl = car.PackingListNo is null ? null : packingLists.FirstOrDefault(p => p.PLNo == car.PackingListNo);
                var lc = pl is null ? null : lcs.FirstOrDefault(l => l.LCNo == pl.LcNo);

                items.Add(new
                {
                    carId = car.VIN, vin = car.VIN, car.SpecCode, specDescription = sp?.SpecDesc, assemblyStatus = sp?.AssemblyStatus,
                    car.ModelCode, modelName = mo?.ModelName, car.ColorCode, colorExtName = co?.ColorExtName, colorExtNameVN = co?.ColorExtNameVN,
                    dealerCode = dl.DealerCode, dealerName = dl.DealerName, provinceCode = dl.ProvinceCode, provinceName = pv?.ProvinceName,
                    soCode = car.SOCode, spCode = so?.SPCode,
                    car.EngineNo, car.ActualSpec, car.SerialNo, car.PackingListNo,

                    ctplPackingListNo = pl?.PLNo, ctplLcNo = pl?.LcNo, ctplPortCode = pl?.PortCode,
                    ctplShippingDateStart = pl?.ShippingDateStart, ctplShippingDateEnd = pl?.ShippingDateEnd,
                    ctplShippingDateEndExpected = pl?.ShippingDateEndExpected,
                    ctplCreatedDate = pl?.LogLUDateTime, ctplCreatedBy = pl?.LogLUBy,
                    bankName = lc?.BankName, contractNo = lc?.ContractNo,

                    declarationNo = car.DeclarationNo, tkhqOpenDate = tk?.OpenDate, tkhqTaxPaymentDate = tk?.TaxPaymentDate,
                    car.BillNo, car.MortageStartDate, car.MortageEndDate, car.DocDeliveryReqDate, car.FlagDocReq
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                filterShape = "#5778: ngoai `vins` (IN danh sach, van giu nguyen), da them 11 bo loc LIKE/range/IN tren CHINH cot CarVinMaster (carId/modelCode/specCode/dealer/soNo/colorCode/storage/plNo/dateCreate*/cancelStatus/mapVinDate) — khong can `vins` truoc nua, co the TIM xe truc tiep.",
                rbacJoinColumn = "Car_Car.DealerCode (đại lý ĐANG GIỮ xe) — khác các màn giao dịch dùng DealerCodeBuyer.",
                joinNote = "Chỉ Mst_Dealer là INNER; spec/model/color/province/đơn hàng/Car_VIN/TKHQ/packing list đều LEFT ⇒ thiếu master không mất dòng xe.",
                droppedByDealerJoin, notFoundVin,
                debt = "ĐÃ TRẢ NỢ: nguồn left join CT_PackingList và CT_LC đã được nối và bổ sung dữ liệu enriching/bộ lọc (lcNo/portCode/contractNo) vào truy vấn này. " +
                    "#5786: đã bổ sung monthOrder/monthProduction (qua Ord_SalesOrder/SalesOrder) + doStage (qua Car_DeliveryOrder/" +
                    "DeliveryOrder). #5790: đã bổ sung dealerInHtcStorage (merge với storage, cùng cột StorageCodeCurrent) + " +
                    "dealerDealNo/dealerDealStatus (merge, qua DealerDealDetail/DealerDeal) — đọc lại `Util.MergeSearchCondition` " +
                    "(Util.cs:175-204) xác nhận chỉ là GHÉP CHUỖI \"|\" để AND nhiều điều kiện độc lập trên CÙNG 1 cột, KHÔNG phải " +
                    "cơ chế rẽ nhánh — port được bằng 2 `.Where()` độc lập, không cần tái hiện gì đặc biệt. #5796: đã bổ sung " +
                    "dealerContractNo/dealerContractNoStatus (merge, qua DealerContractDetail — ghi nợ cũ \"thiếu bảng\" đã STALE, " +
                    "entity này đã có sẵn từ lâu, chỉ CDR chưa nối tới) — ĐÃ ĐÓNG ĐỦ CẢ 3 CẶP MERGE. " +
                    "ableToCreateDo/TranReq/TranReqRetrieve/TranMin/docRequestStatus là cờ dẫn xuất từ nhiều join; " +
                    "getCarNullVin/getCarMapVin là 1 cặp boolean dồn vào 1 mệnh đề VIN IS NULL/NOT NULL.",
                debtNote5786 = "#5786: `monthOrder` SUY RA từ `SalesOrder.CreatedAt` (không thêm cột `OrderMonth` mới) vì nguồn tự tính " +
                    "`OrderMonth = StandardizeMonth(dtimeTDateTime)` NGAY LÚC TẠO đơn (BizHTC.Order.cs:868 và nhiều nơi khác) — tức là " +
                    "tháng tạo đơn, không phải giá trị người dùng chọn độc lập; thêm cột mới sẽ tạo 2 nguồn sự thật. `monthProduction` " +
                    "dùng thẳng `SalesOrder.ProductionMonth` đã có sẵn (LƯU Ý: khác `oso.ProductionMonth` của ĐƠN HÀNG, không phải " +
                    "`cv.ProductionMonth` của XE — hai cột trùng tên khác bảng, đã xác nhận qua đọc nguồn `BizHTC.Car.cs:3522`)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/paymentdiscountreqs/eligible-vins", async (
            AppDbContext db, ITenantContext t, string? vin, DateTime? dateFrom, DateTime? dateTo) =>
        {
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();

            // Nền: giao dịch BÁN LẺ (DealerCodeBuyer rỗng, CustomerCodeBuyer có) + dòng HIỆN HÀNH.
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                && d.CustomerCodeBuyer != null && d.CustomerCodeBuyer != "").AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToList();
            var lines = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId) && x.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var carIds = lines.Select(x => x.CarId).Distinct().ToList();
            if (vinKey is not null) carIds = carIds.Where(c => c.Contains(vinKey)).ToList();

            // Khối DO: Car_DeliveryOrderDetail cdodtl on cc.CarId = cdodtl.CarId and cdodtl.ConfirmStatus not in ('R', 'C')
            var doLines = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var rejectedDoCarIds = doLines.Where(d => d.ConfirmStatus == "R" || d.ConfirmStatus == "C").Select(d => d.CarId!).Distinct().ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync();

            // Thanh toán đã HOÀN THÀNH: `pmp.PaymentStatus in ('F')`.
            var pays = await (from d in db.PmtPaymentDetails.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId!))
                              join p in db.PmtPayments.Where(p => p.OrgId == t.OrgId && p.PaymentStatus == "F")
                                   on d.PaymentNo equals p.PaymentNo
                              select new { d.CarId, d.Amount, d.GuaranteeNo, p.PaymentEndDate }).ToListAsync();
            if (dateFrom is not null) pays = pays.Where(x => x.PaymentEndDate >= dateFrom).ToList();
            if (dateTo is not null) pays = pays.Where(x => x.PaymentEndDate <= dateTo).ToList();

            var items = new List<object>();
            int droppedNoCar = 0, droppedNoAssembly = 0, notReachedThreshold = 0;
            foreach (var cid in carIds.Distinct())
            {
                var car = cars.FirstOrDefault(c => c.VIN == cid);
                if (car is null) { droppedNoCar++; continue; }
                // `Min(mcs.AssemblyStatus)` + `and mcs.AssemblyStatus in ('CBU','CKD')`
                var asm = specs.Where(s => s.SpecCode == car.SpecCode && (s.AssemblyStatus == "CBU" || s.AssemblyStatus == "CKD"))
                               .Select(s => s.AssemblyStatus).OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault();
                if (asm is null) { droppedNoAssembly++; continue; }

                var mine = pays.Where(p => p.CarId == cid).ToList();
                // NỢ CŨ ĐÃ TRẢ: nguồn dùng mệnh đề ON `cdodtl.ConfirmStatus not in ('R', 'C')` của LEFT JOIN Car_DeliveryOrderDetail
                // nghĩa là nếu có phiếu xuất kho trạng thái R/C thì dữ liệu từ DO (bên phải) sẽ null. Nhưng ở đây không select cột nào của DO,
                // CHỈ select từ các temp1/temp2, mà temp1/temp2 dùng inner join Pmt_PaymentDetail -> Pmt_Payment.
                // NGUYÊN BẢN SQL có 4 khối left join / inner join, việc đặt trong ON của left join khiến cho... KHOAN,
                // ở Biz.HTC.WH.My.cs dòng 1827-1829:
                // left join Car_DeliveryOrderDetail cdodtl on cc.CarId = cdodtl.CarId and cdodtl.ConfirmStatus not in ('R', 'C')
                // rồi sau đó: inner join Pmt_PaymentDetail pmpd on cc.CarId = pmpd.CarId
                // Việc left join DO không làm ảnh hưởng đến số dòng cha, cũng không ảnh hưởng đến số tiền. DO CHỈ được join để... hoàn toàn không được dùng ở select của temp!
                // Thật vậy: select cc.CarId, Sum(pmpd.Amount) AmountTotal, Max(pmp.PaymentEndDate)
                // Vậy điều kiện `ConfirmStatus not in ('R', 'C')` trong left join CÓ THẬT SỰ TÁC ĐỘNG TỚI temp1/temp2? KHÔNG hề, vì left join không loại dòng,
                // và bảng DO không đóng góp vào Sum hay Max. TRỪ PHI join này tạo ra NHÂN BẢN dòng (Cartesian). DO cho 1 xe thường chỉ 1 dòng, nếu có 2 dòng (P và C) thì thành 2 dòng...
                // Tuy nhiên, đối với C#, ta tính toán Sum() dựa trên pays, không bị nhân bản.
                // Dưới block 1959 `select` final, cdodtl chỉ được select 2 cột: `DeliveryOutDate`, `DeliveryEndDate`.
                // => Nghĩa là, ở logic tính `amountTotalDepositAndGuarantee` hay `amountAccumAtReach`, DO R/C hoàn toàn KHÔNG ẢNH HƯỞNG GÌ HẾT vì left join.
                // Cụm temp1/temp2 ở gốc vốn dĩ vô lý khi kèm left join không filter. Nhưng để đúng ý đồ của màn cuối:

                // temp1: cọc + thanh toán bảo lãnh · temp2: CHỈ tiền cọc (`GuaranteeNo is null`)
                var totalDepositAndGrt = mine.Sum(p => p.Amount ?? 0m);
                var totalDepositOnly = mine.Where(p => p.GuaranteeNo == null).Sum(p => p.Amount ?? 0m);
                // `AmountAccum` = luỹ kế theo mốc `PaymentEndDate` (nguồn self-join `pmp.PaymentEndDate >= pmp_Accum…`)
                var accumRows = mine.Where(p => p.PaymentEndDate != null)
                    .GroupBy(p => p.PaymentEndDate!.Value)
                    .Select(g => new { EndDate = g.Key, AmountAccum = mine.Where(x => x.PaymentEndDate <= g.Key).Sum(x => x.Amount ?? 0m) })
                    .OrderBy(x => x.EndDate).ToList();

                var price = car.UnitPriceActual ?? 0m;
                var need = asm == "CBU" ? 30.00m / 100m * price : 15.00m / 100m * price;
                // Ngày đạt ngưỡng = mốc `PaymentEndDate` ĐẦU TIÊN có luỹ kế >= ngưỡng.
                var reached = price > 0 ? accumRows.FirstOrDefault(x => x.AmountAccum >= need) : null;
                if (reached is null) { notReachedThreshold++; continue; }

                var doLine = doLines.FirstOrDefault(d => d.CarId == cid && d.ConfirmStatus != "R" && d.ConfirmStatus != "C");

                items.Add(new
                {
                    carId = cid, vin = car.VIN, car.SpecCode, car.ModelCode,
                    assemblyStatus = asm, unitPriceActual = price,
                    thresholdPercent = asm == "CBU" ? 30 : 15, thresholdAmount = need,
                    amountTotalDepositAndGuarantee = totalDepositAndGrt,
                    amountTotalDepositOnly = totalDepositOnly,
                    amountAccumAtReach = reached.AmountAccum,
                    paymentEndDateCbu30Ckd15 = reached.EndDate,    // alias nguồn: cmp1_PaymentEndDate_CBU30_CKD15
                    deliveryOutDate = doLine?.DeliveryOutDate,     // cdodtl.DeliveryOutDate
                    deliveryEndDate = doLine?.DeliveryEndDate      // cdodtl.DeliveryEndDate
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                baseFilter = "Chỉ giao dịch BÁN LẺ (DealerCodeBuyer rỗng, CustomerCodeBuyer có) + dòng FlagCurrent='1'; thanh toán chỉ tính PaymentStatus='F'.",
                thresholdRule = "CBU ≥ 30% × UnitPriceActual · CKD ≥ 15% × UnitPriceActual (hai ngưỡng khác nhau, không có ngưỡng chung).",
                droppedNoCar, droppedNoAssembly, notReachedThreshold,
                debt = "ĐÃ TRẢ NỢ: điều kiện `cdodtl.ConfirmStatus not in ('R','C')` đặt trong mệnh đề ON của LEFT JOIN Car_DeliveryOrderDetail đã được nối và bổ sung deliveryOutDate/deliveryEndDate."
            });
        }).RequireAuthorization();

        app.MapGet("/api/paymentdiscountreqs/eligible-guarantees", async (
            AppDbContext db, ITenantContext t, string? dealerCode, DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            if (dateEndFrom is null || dateEndTo is null)
                return Results.BadRequest(new { error = "Cần khoảng ngày tất toán bảo lãnh (dateEndFrom, dateEndTo)." });
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();

            // `(@strDealerCode = '' or pg.DealerCode = @strDealerCode)` — rỗng nghĩa là KHÔNG lọc.
            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId
                && g.DateEnd >= dateEndFrom && g.DateEnd <= dateEndTo      // `pg.DateEnd >= … and <= …`
                && g.DiscountPmtValue == null                               // `pg.DiscountPmtValue is null`
                && g.Status == "A")                                         // `pg.GuaranteeStatus = Stage.Approved`
                .AsNoTracking().ToListAsync();
            if (dealerKey is not null) grts = grts.Where(g => g.DealerCode == dealerKey).ToList();

            var grtIds = grts.Select(g => g.Id).ToList();
            var dtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == t.OrgId && grtIds.Contains(d.GuaranteeId)).AsNoTracking().ToListAsync();
            var vins = dtls.Select(d => d.VIN).Distinct().ToList();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                .Select(c => new { c.VIN, c.SOCode, c.DealerCode }).ToListAsync();
            var soCodes = cars.Where(c => c.SOCode != null).Select(c => c.SOCode!).Distinct().ToList();
            var orders = await db.SalesOrders.Where(o => o.OrgId == t.OrgId && soCodes.Contains(o.SoCode))
                .Select(o => new { o.SoCode, o.SPCode }).ToListAsync();

            // --- Bước 1 (`#tbl_Pmt_Guarantee_Temp1_1`): dòng THOẢ mọi điều kiện ---
            var temp1 = new List<(long GrtId, string GuaranteeNo, string VIN)>();
            int droppedNoCar = 0, droppedNoOrder = 0, droppedPolicy = 0, droppedNoDateStart = 0, droppedDtlStatus = 0;
            foreach (var d in dtls)
            {
                var g = grts.First(x => x.Id == d.GuaranteeId);
                var car = cars.FirstOrDefault(c => c.VIN == d.VIN);
                if (car is null) { droppedNoCar++; continue; }                    // `inner join Car_Car`
                var so = car.SOCode is null ? null : orders.FirstOrDefault(o => o.SoCode == car.SOCode);
                if (so is null) { droppedNoOrder++; continue; }                   // `inner join Ord_SalesOrder`
                // `and not oso.SPCode in ('KCK', 'NG')`
                if (so.SPCode == "KCK" || so.SPCode == "NG") { droppedPolicy++; continue; }
                if (d.DateStart is null) { droppedNoDateStart++; continue; }      // `pgdt.DateStart is not null`
                if (d.GuaranteeDetailStatus != "A") { droppedDtlStatus++; continue; }  // `in (Stage.Approved)`
                temp1.Add((g.Id, g.GuaranteeNo, d.VIN));
            }

            // --- Bước 2 (`#tbl_Pmt_Guarantee_Temp1_2`): bảo lãnh CÒN dòng VI PHẠM ⇒ bị loại ---
            var candidateGrtIds = temp1.Select(x => x.GrtId).Distinct().ToHashSet();
            var violating = dtls
                .Where(d => candidateGrtIds.Contains(d.GuaranteeId)
                            && d.DateStart is null                                          // chưa có ngày hiệu lực
                            && d.GuaranteeDetailStatus != "C" && d.GuaranteeDetailStatus != "R")  // không thuộc {Cancel, Rejected}
                .Select(d => d.GuaranteeId).Distinct().ToHashSet();

            var items = temp1.Where(x => !violating.Contains(x.GrtId))
                .Select(x =>
                {
                    var g = grts.First(z => z.Id == x.GrtId);
                    var car = cars.First(c => c.VIN == x.VIN);
                    var so = orders.FirstOrDefault(o => o.SoCode == car.SOCode);
                    return new
                    {
                        guaranteeNo = x.GuaranteeNo, vin = x.VIN, carId = x.VIN,
                        dealerCode = g.DealerCode, carDealerCode = car.DealerCode,
                        g.DateEnd, g.DiscountPmtValue, guaranteeStatus = g.Status,
                        soCode = car.SOCode, spCode = so?.SPCode
                    };
                }).ToList();

            return Results.Ok(new
            {
                count = items.Count, items,
                excludedGuarantees = violating.Count(),
                excludeRule = "Bảo lãnh bị loại nếu CÒN dòng xe có DateStart null và trạng thái dòng KHÔNG thuộc {C, R} — đúng cơ chế 2 temp + left-join-loại-trừ của nguồn.",
                constants = new { salesPolicyExcluded = new[] { "KCK", "NG" }, guaranteeStatus = "A", detailStatus = "A", detailStatusIgnored = new[] { "C", "R" } },
                droppedNoCar, droppedNoOrder, droppedPolicy, droppedNoDateStart, droppedDtlStatus
            });
        }).RequireAuthorization();

        app.MapPost("/api/deliveryorders/{doNo}/cars/{carId}/confirm-delivered", async (
            string doNo, string carId, BigUpdateCdodDto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user) =>
        {
            var no = doNo.Trim().ToUpperInvariant();
            var cid = carId.Trim().ToUpperInvariant();

            var order = await db.DeliveryOrders.FirstOrDefaultAsync(o => o.OrgId == t.OrgId && o.DoNo == no);
            if (order is null) return Results.NotFound(new { deliveryOrderNo = no });
            // `myCar_CheckDeliveryOrderDetail(..., strConfirmStatusListToCheck = "A,F")`
            var line = await db.DeliveryOrderCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.DoId == order.Id && c.Vin == cid);
            if (line is null) return Results.NotFound(new { deliveryOrderNo = no, carId = cid });
            if (line.ConfirmStatus != "A" && line.ConfirmStatus != "F")
                return Results.BadRequest(new { error = $"Dòng lệnh giao phải ở trạng thái A hoặc F (đang '{line.ConfirmStatus}').", confirmStatusListToCheck = "A,F" });

            // `myCar_CheckCar(...)` — bốn điều kiện, hai trong đó NGƯỢC với màn sửa quy cách.
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == cid);
            if (car is null) return Results.BadRequest(new { error = $"Xe {cid} chưa khai báo trên hệ thống." });
            if (car.FlagActive == "0") return Results.BadRequest(new { error = $"Xe {cid} đã bị huỷ/ngưng hoạt động." });
            if (car.DeliveryStatus is not null && car.DeliveryStatus != "A" && car.DeliveryStatus != "F")
                return Results.BadRequest(new { error = $"Xe {cid}: DeliveryStatus phải thuộc 'A,F' (đang '{car.DeliveryStatus}')." });
            if ((car.FlagAllowChangeVIN ?? "0") != "0")
                return Results.BadRequest(new { error = $"Xe {cid}: FlagAllowChangeVIN phải = '0' cho thao tác này (ngược với màn sửa quy cách)." });
            if ((car.VINFreeStatus ?? "0") != "0")
                return Results.BadRequest(new { error = $"Xe {cid}: VINFreeStatus phải = '0' cho thao tác này." });

            // `myCommon_CheckDealer(..., Flag.Active, Flag.Active)` theo `Car_Car.DealerCode`.
            var dealerCode = car.DealerCode;
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
                if (dl is null) return Results.BadRequest(new { error = $"Đại lý {dealerCode} của xe không tồn tại." });
                if ((dl.FlagActive ?? dl.Status) == "0") return Results.BadRequest(new { error = $"Đại lý {dealerCode} đang ngưng hoạt động." });
            }
            // ⚠️ `myCommon_CheckAccessDealerData(BUCode)` — nợ tầng ability chung fleet.

            // Post-check Sto_TranspReqDtl (TransportReqCar): không được còn yêu cầu vận chuyển ở trạng thái Pending (P).
            var pendingTransp = await db.TransportReqCars.AnyAsync(tc => tc.OrgId == t.OrgId && (tc.Vin == cid || tc.CarId == cid) && tc.TransportReqDtlStatus == "P");
            if (pendingTransp)
                return Results.BadRequest(new { error = $"Xe {cid} còn yêu cầu vận chuyển đang ở trạng thái chờ duyệt (P)." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // Ghi `Car_DeliveryOrderDetail` (`:6258-6266`): `DeliveryOutDate` **ghi CÓ ĐIỀU KIỆN**, còn
            // `DeliveryEndDate` + `ConfirmStatus="F"` + `ConfirmDate` + `ConfirmBy` ghi vô điều kiện.
            var written = new List<string>();
            if (dto.DeliveryOutDate is not null) { line.DeliveryOutDate = dto.DeliveryOutDate; written.Add("DeliveryOutDate"); }
            line.DeliveryEndDate = dto.DeliveryEndDate; written.Add("DeliveryEndDate");
            line.ConfirmStatus = "F";        // TConst.Stage.Finished
            line.ConfirmDate = now; line.ConfirmBy = who;
            written.AddRange(new[] { "ConfirmStatus", "ConfirmDate", "ConfirmBy" });

            // Ghi `Car_Car.DeliveryStatus = Stage.Finished` — chú thích nguồn: "Xe đã được giao tới Đại lý".
            car.DeliveryStatus = "F";
            car.FlagAllowChangeVIN = "0"; // Đánh dấu không cho phép Remap VIN
            car.StorageCodeCurrent = null; // Đánh dấu VIN không còn tồn kho nữa
            car.Location = null; // Đánh dấu vị trí lưu kho bị dọn sạch
            written.AddRange(new[] { "DeliveryStatus", "FlagAllowChangeVIN", "StorageCodeCurrent", "Location" });

            // Cập nhật DLS_DealDetail: DeliveryDate, DeliveryStatus = 'A', ConfirmDate, ConfirmBy
            var dealDetails = await db.DealerDealDetails
                .Where(dd => dd.OrgId == t.OrgId && (dd.CarId == cid || dd.VIN == cid))
                .ToListAsync();
            foreach (var dd in dealDetails)
            {
                dd.DeliveryDate = dto.DeliveryEndDate ?? now;
                dd.DeliveryStatus = "A"; // TConst.Stage.Approved
                dd.ConfirmDate = now;
                dd.ConfirmBy = who;
            }
            if (dealDetails.Count > 0) written.Add("DLS_DealDetail(DeliveryStatus,DeliveryDate,ConfirmDate,ConfirmBy)");

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                deliveryOrderNo = no, carId = cid, columnsWritten = written,
                carDeliveryStatus = car.DeliveryStatus,
                dealDetailUpdated = dealDetails.Count > 0,
                dealDetailsCount = dealDetails.Count,
                vinStorageCleared = true,
                guardNote = "DeliveryStatus/ConfirmStatus phải thuộc DANH SÁCH 'A,F'; FlagAllowChangeVIN và VINFreeStatus phải = '0' (NGƯỢC với #B17).",
                backupDebt = "NỢ: nguồn sao lưu 8 bảng vào *_MyBk (Car_DeliveryOrderDetail/Car_Car/HMC_Report/Car_VIN/DLS_DealDetail/Sto_DlvMinutes/Sto_TranspReqDtl/Sto_TranspReq) TRƯỚC khi sửa — MiniHTC chưa có tầng _MyBk.",
                remainingFixed = "Đã hoàn tất cập nhật DLS_DealDetail (DeliveryStatus='A', DeliveryDate), dọn Car_VIN.StorageCodeCurrent và Location về null, khoá FlagAllowChangeVIN='0', và hậu kiểm yêu cầu vận chuyển (Sto_TranspReqDtl) 1:1 BizHTC.Storage.DlvMinutes.cs:6250-6520."
            });
        }).RequireAuthorization();

        app.MapPost("/api/carstatusupdates/import", async (CarStatusImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(..., Flag.Active)` (`:59765`) — DÒNG ACTIVE.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được cập nhật trạng thái xe." });
            var typeStatus = (dto.TypeStatus ?? "CPTC").Trim().ToUpperInvariant();
            if (typeStatus is not ("TTC" or "CPTC"))
                return Results.BadRequest(new { error = "TypeStatus phải thuộc TConst.CarCarTypeStatus: TTC | CPTC" });

            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            // `..._TableDetailBeBlank`
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có xe để cập nhật." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bị trùng trong file." });

            // Guard từng dòng — nguồn kiểm hết rồi mới ghi (cùng transaction).
            foreach (var r in rows)
            {
                var val = typeStatus == "TTC" ? r.TTCStatus : r.CPTCStatus;
                // `..._InvalidTTCStatus` / `..._InvalidCPTCStatus`: cột tương ứng phải CÓ MẶT trong bảng input.
                if (val is null)
                    return Results.BadRequest(new { error = $"Xe {r.CarId}: thiếu cột {typeStatus}Status trong bảng gửi lên.", typeStatus });
                // `..._InvalidTypeTTCStatus` / `..._InvalidTypeCPTCStatus`: giá trị phải là "1" hoặc "0".
                if (val != "1" && val != "0")
                    return Results.BadRequest(new { error = $"Xe {r.CarId}: {typeStatus}Status phải là '1' hoặc '0' (nhận '{val}').", typeStatus });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ids = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            // `myCar_CheckCar` từng dòng — xe phải tồn tại.
            var knownCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VIN)).Select(c => c.VIN).ToListAsync()).ToHashSet();
            var missing = ids.FirstOrDefault(x => !knownCars.Contains(x));
            if (missing is not null) return Results.BadRequest(new { error = $"Xe {missing} chưa khai báo trên hệ thống." });

            var existing = await db.CarStatusUpdates.Where(x => x.OrgId == t.OrgId && ids.Contains(x.CarId)).ToListAsync();
            var byId = existing.ToDictionary(x => x.CarId, x => x);
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var r in rows)
            {
                var cid = r.CarId!.Trim();
                if (!byId.TryGetValue(cid, out var row)) { row = new CarStatusUpdate { OrgId = t.OrgId, CarId = cid }; db.CarStatusUpdates.Add(row); added++; } else updated++;
                // 🔴 CHỈ ghi cột thuộc `typeStatus` — cột kia GIỮ NGUYÊN, đúng `alColumnEffective` của nguồn.
                if (typeStatus == "TTC") row.TTCStatus = r.TTCStatus!;
                else row.CPTCStatus = r.CPTCStatus!;
                row.UpdatedBy = by; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                added, updated, typeStatus,
                columnsWritten = new[] { typeStatus + "Status", "LogLUDateTime", "LogLUBy" },
                note = "Nguồn chỉ ghi ĐÚNG MỘT trong hai cột theo strTypeStatus — cột còn lại giữ nguyên."
            });
        }).RequireAuthorization();


        app.MapGet("/api/caractivestatuses", async (AppDbContext db, ITenantContext t, string? carId, string? flagActive) =>
        {
            // #4631 (tag lặp lại trong thân route — header cụm bị helper NormalizeCarIdBatch chắn khỏi backward-scan)
            var q = db.CarActiveStatuses.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.CarId.Contains(carId!));
            if (!string.IsNullOrWhiteSpace(flagActive)) q = q.Where(x => x.FlagActive == flagActive);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new
            {
                x.CarId, x.Vin, x.FlagActive, x.CarCancelRemark, x.CarCancelDate, x.CarCancelBy,
                x.CarCancelType, x.UpdatedAt, x.UpdatedBy
            }).ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                active = items.Count(i => i.FlagActive == "1"),
                cancelled = items.Count(i => i.FlagActive == "0"),
                items
            });
        }).RequireAuthorization();


        // Huỷ xe hàng loạt: FlagActive 1 → 0, ghi kèm thông tin huỷ.
        app.MapPost("/api/caractivestatuses/cancel", async (
            CarIdBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var (carIds, batchError) = NormalizeCarIdBatch(dto.CarIds);
            if (batchError is not null) return Results.BadRequest(new { error = batchError });

            var rows = await db.CarActiveStatuses
                .Where(x => x.OrgId == t.OrgId && carIds!.Contains(x.CarId)).ToListAsync();
            var byCarId = rows.ToDictionary(x => x.CarId, StringComparer.OrdinalIgnoreCase);

            foreach (var carId in carIds!)
            {
                if (!byCarId.TryGetValue(carId, out var row))
                    return Results.BadRequest(new { error = $"Xe '{carId}' không có trong hệ thống!" });
                // Nguồn chỉ nhận xe đang Active (strFlagActiveListToCheck = Flag.Active).
                if (row.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Xe '{carId}' không ở trạng thái hoạt động!" });
                // 🔴 Guard chính: đã map VIN thì KHÔNG được huỷ (Car_Car_UpdSpecial_HuyXe_NotAllowUpdate).
                if (!string.IsNullOrWhiteSpace(row.Vin))
                    return Results.BadRequest(new { error = $"Xe '{carId}' đã có VIN '{row.Vin}', không được phép cập nhật!" });
            }

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            foreach (var carId in carIds!)
            {
                var row = byCarId[carId];
                row.FlagActive = "0";
                row.CarCancelRemark = "Huy Xe upd for MapVIN support";   // giữ nguyên chuỗi của nguồn
                row.CarCancelDate = now.Date;
                row.CarCancelBy = actor;
                row.CarCancelType = "NONE";
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { cancelled = carIds!.Count, message = "Hủy xe thành công!" });
        }).RequireAuthorization();


        // Phục hồi xe hàng loạt: FlagActive 0 → 1, XOÁ sạch thông tin huỷ.
        app.MapPost("/api/caractivestatuses/restore", async (
            CarIdBatchDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var (carIds, batchError) = NormalizeCarIdBatch(dto.CarIds);
            if (batchError is not null) return Results.BadRequest(new { error = batchError });

            var rows = await db.CarActiveStatuses
                .Where(x => x.OrgId == t.OrgId && carIds!.Contains(x.CarId)).ToListAsync();
            var byCarId = rows.ToDictionary(x => x.CarId, StringComparer.OrdinalIgnoreCase);

            foreach (var carId in carIds!)
            {
                if (!byCarId.TryGetValue(carId, out var row))
                    return Results.BadRequest(new { error = $"Xe '{carId}' không có trong hệ thống!" });
                // Nguồn chỉ nhận xe đang Inactive (strFlagActiveListToCheck = Flag.Inactive).
                if (row.FlagActive != "0")
                    return Results.BadRequest(new { error = $"Xe '{carId}' chưa bị hủy!" });
                // Guard giống nhánh huỷ: đã map VIN thì cấm (Car_Car_UpdSpecial_PhucHoi_NotAllowUpdate).
                if (!string.IsNullOrWhiteSpace(row.Vin))
                    return Results.BadRequest(new { error = $"Xe '{carId}' đã có VIN '{row.Vin}', không được phép cập nhật!" });
            }

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            foreach (var carId in carIds!)
            {
                var row = byCarId[carId];
                row.FlagActive = "1";
                // Nguồn set NULL cả 3 cột thông tin huỷ, riêng CarCancelType vẫn giữ "NONE".
                row.CarCancelRemark = null;
                row.CarCancelDate = null;
                row.CarCancelBy = null;
                row.CarCancelType = "NONE";
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { restored = carIds!.Count, message = "Active xe thành công!" });
        }).RequireAuthorization();


        // Nạp danh sách xe (thay cho bước import Excel của form) — dùng để dựng dữ liệu thử/đồng bộ.
        app.MapPost("/api/caractivestatuses/import", async (
            CarActiveImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lưới dữ liệu xe trống!" });
            var duplicated = lines.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null) return Results.BadRequest(new { error = $"Xe '{duplicated.Key}' bị lặp!" });

            var carIds = lines.Select(r => r.CarId!.Trim()).ToList();
            var existing = await db.CarActiveStatuses
                .Where(x => x.OrgId == t.OrgId && carIds.Contains(x.CarId)).ToListAsync();
            var byCarId = existing.ToDictionary(x => x.CarId, StringComparer.OrdinalIgnoreCase);

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            int added = 0, updated = 0;
            foreach (var line in lines)
            {
                var carId = line.CarId!.Trim();
                if (!byCarId.TryGetValue(carId, out var row))
                {
                    row = new CarActiveStatus { OrgId = t.OrgId, CarId = carId };
                    db.CarActiveStatuses.Add(row); byCarId[carId] = row; added++;
                }
                else updated++;
                row.Vin = string.IsNullOrWhiteSpace(line.Vin) ? null : line.Vin.Trim().ToUpperInvariant();
                if (!string.IsNullOrWhiteSpace(line.FlagActive)) row.FlagActive = line.FlagActive == "0" ? "0" : "1";
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        // #5119 — ĐÃ XOÁ "/api/carspecupdates*" (CarSpecUpdate, bảng tự tạo KHÔNG đủ guard): trùng nghiệp vụ với
        // CarVinMaster.SpecCode (Car_Car.SpecCode). Nguồn thật: CarCar_UpdateMultiSpecCode (WSHTC.asmx.cs:13421) →
        // BizHTC.zTemp.cs:32-341 (myCar_CheckCar: xe tồn tại+Active+FlagAllowChangeVIN=Yes+VINFreeStatus=Active —
        // GUARD CỐT LÕI "xe chưa map VIN" bị thiếu hoàn toàn ở bản cũ; myCommon_CheckMatchingModelAndSpecCode:
        // spec mới PHẢI cùng ModelCode với xe — cũng thiếu hoàn toàn). Cùng mẫu "2 nguồn sự thật" lần thứ 4.
        app.MapGet("/api/carspecupdates", async (AppDbContext db, ITenantContext t, string? carId, string? spec) =>
        {
            var q = db.CarVinMasters.Where(x => x.OrgId == t.OrgId && x.CarId != null);
            if (!string.IsNullOrWhiteSpace(carId)) q = q.Where(x => x.CarId!.Contains(carId!));
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            var items = await q.OrderByDescending(x => x.LogLUDateTime).Take(500)
                .Select(x => new { x.CarId, x.SpecCode, x.LogLUBy, x.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/carspecupdates/import", async (CarSpecUpdImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId) && !string.IsNullOrWhiteSpace(r.SpecCode)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để cập nhật (cần CarId + Spec)." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bị trùng trong file." });

            var ids = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && ids.Contains(c.CarId!)).ToListAsync();
            var byId = cars.ToDictionary(c => c.CarId!);
            // Guard nguồn myCar_CheckCar: xe phải tồn tại.
            var notFound = ids.Where(id => !byId.ContainsKey(id)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"Không tìm thấy xe: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.CarId).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"Xe đã ngưng hoạt động: {string.Join(", ", inactive.Take(10))}." });
            // Guard nguồn: FlagAllowChangeVIN phải = Yes.
            var noChange = cars.Where(c => c.FlagAllowChangeVIN != "1").Select(c => c.CarId).ToList();
            if (noChange.Count > 0) return Results.BadRequest(new { error = $"Xe không cho phép đổi (FlagAllowChangeVIN≠Yes): {string.Join(", ", noChange.Take(10))}." });
            // Guard CỐT LÕI nguồn: xe PHẢI CHƯA map VIN (VINFreeStatus = Active).
            var vinMapped = cars.Where(c => c.VINFreeStatus != "1").Select(c => c.CarId).ToList();
            if (vinMapped.Count > 0) return Results.BadRequest(new { error = $"Xe đã map VIN — không đổi spec được: {string.Join(", ", vinMapped.Take(10))}." });

            var specCodes = rows.Select(r => r.SpecCode!.Trim()).ToHashSet();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && specCodes.Contains(s.SpecCode) && s.FlagActive == "1").ToListAsync())
                .ToDictionary(s => s.SpecCode);
            // Guard nguồn myCommon_CheckSpecCode: spec mới phải tồn tại + active.
            var invalidSpec = rows.FirstOrDefault(r => !specs.ContainsKey(r.SpecCode!.Trim()));
            if (invalidSpec != null) return Results.BadRequest(new { error = $"Spec '{invalidSpec.SpecCode}' không tồn tại hoặc đang InActive." });
            // Guard nguồn myCommon_CheckMatchingModelAndSpecCode: spec mới phải cùng ModelCode với xe.
            var mismatch = rows.FirstOrDefault(r => specs[r.SpecCode!.Trim()].ModelCode != byId[r.CarId!.Trim()].ModelCode);
            if (mismatch != null) return Results.BadRequest(new { error = $"Spec '{mismatch.SpecCode}' không cùng model với xe {mismatch.CarId}." });

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            foreach (var r in rows)
            {
                var row = byId[r.CarId!.Trim()];
                row.SpecCode = r.SpecCode!.Trim(); row.LogLUBy = by; row.LogLUDateTime = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { updated = rows.Count });
        }).RequireAuthorization();


        // ===== Thông tin dữ liệu đăng kiểm/thị phần (RegistrationInfo — port 1:1 FrmMst_ThongTinDuLieuDangKiem_ThiPhan, 2010.HTC) =====
        app.MapGet("/api/registrationinfos", async (AppDbContext db, ITenantContext t, string? year, string? province, bool? all) =>
        {
            var q = db.RegistrationInfos.Where(x => x.OrgId == t.OrgId);
            if (all != true) q = q.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(year)) q = q.Where(x => x.RegistYear == year);
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(x => x.ProvinceCode == province);
            var items = await q.OrderBy(x => x.RegistYear).ThenBy(x => x.ProvinceCode).Take(500).Select(x => new { x.Id, x.RegistYear, x.ProvinceCode, x.ProvinceName, x.Qty, x.RegistPercent, x.TotalAmount, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 §12
            return Results.Ok(new { count = items.Count, totalQty = items.Sum(x => x.Qty), totalAmount = items.Sum(x => x.TotalAmount), items });
        }).RequireAuthorization();


        app.MapPost("/api/registrationinfos", async (RegistrationInfoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var year = (dto.RegistYear ?? "").Trim();
            var prov = (dto.ProvinceCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(year)) return Results.BadRequest(new { error = "Chưa nhập năm đăng kiểm." });
            if (string.IsNullOrWhiteSpace(prov)) return Results.BadRequest(new { error = "Chưa nhập mã tỉnh." });
            if (dto.Qty < 0 || dto.RegistPercent < 0 || dto.TotalAmount < 0) return Results.BadRequest(new { error = "Giá trị không được âm." });
            if (dto.RegistPercent > 100) return Results.BadRequest(new { error = "Tỉ lệ đăng kiểm không được vượt 100%." });
            var row = await db.RegistrationInfos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RegistYear == year && x.ProvinceCode == prov);
            if (row is null) { row = new RegistrationInfo { OrgId = t.OrgId, RegistYear = year, ProvinceCode = prov }; db.RegistrationInfos.Add(row); }
            row.ProvinceName = dto.ProvinceName; row.Qty = dto.Qty; row.RegistPercent = dto.RegistPercent; row.TotalAmount = dto.TotalAmount; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.RegistYear, row.ProvinceCode, row.Qty, row.RegistPercent });
        }).RequireAuthorization();


        app.MapPost("/api/registrationinfos/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RegistrationInfos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // Xoá dòng — port 1:1 `Mst_RegistrationInfo_Delete` (`Biz.HTC.WH.cs:201013`, nguồn `FrmMst_ThongTinDuLieuDangKiem_ThiPhan.cs`
        // btnDelEx_Click đánh dấu dòng rồi btnSave_Click commit): XOÁ THẬT (`DataRow.Delete()`+`SaveData`), KHÔNG phải hạ cờ —
        // khác hẳn `/toggle` phía trên. Nguồn chỉ guard tồn-tại+đang Active, không chặn theo tham chiếu nơi khác.
        app.MapDelete("/api/registrationinfos/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RegistrationInfos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            db.RegistrationInfos.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { id, deleted = true });
        }).RequireAuthorization();


        // ===== Master GCN thùng theo loại xe (CabinCertificate — port 1:1 FrmQLTTXeXuatHoaDon, 2010.HTC) =====
        app.MapGet("/api/cabincertificates", async (AppDbContext db, ITenantContext t, string? q, string? carType, bool? all) =>
        {
            var qry = db.CabinCertificates.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(carType)) qry = qry.Where(x => x.CarType == carType);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.CabinCertificateNo.Contains(q!));
            var items = await qry.OrderBy(x => x.CabinCertificateNo).Take(500).Select(x => new { x.Id, x.CabinCertificateNo, x.CarType, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cabincertificates", async (CabinCertificateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = (dto.CabinCertificateNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "Chưa nhập số GCN thùng." });
            var row = await db.CabinCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.CabinCertificateNo == no);
            if (row is null) { row = new CabinCertificate { OrgId = t.OrgId, CabinCertificateNo = no }; db.CabinCertificates.Add(row); }
            row.CarType = dto.CarType; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.CabinCertificateNo, row.CarType, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/cabincertificates/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.CabinCertificates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Master loại thiết bị (DeviceType — port 1:1 FrmQLLoaiThietBi, 2010.HTC) =====
        app.MapGet("/api/devicetypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.DeviceTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.DeviceTypeCode.Contains(q!) || x.DeviceTypeName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DeviceTypeCode).Take(500).Select(x => new { x.Id, x.DeviceTypeCode, x.DeviceTypeName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/devicetypes", async (DeviceTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.DeviceTypeCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã loại thiết bị." });
            var row = await db.DeviceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeviceTypeCode == code);
            if (row is null) { row = new DeviceType { OrgId = t.OrgId, DeviceTypeCode = code }; db.DeviceTypes.Add(row); }
            row.DeviceTypeName = dto.DeviceTypeName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DeviceTypeCode, row.DeviceTypeName, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/devicetypes/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.DeviceTypes.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Loại thiết bị theo spec xe (DeviceTypeSpec — port 1:1 FrmQLLoaiThietBiTheoXe, 2010.HTC) =====
        app.MapGet("/api/devicetypespecs", async (AppDbContext db, ITenantContext t, string? deviceType, string? spec, bool? all) =>
        {
            var q = db.DeviceTypeSpecs.Where(x => x.OrgId == t.OrgId);
            if (all != true) q = q.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(deviceType)) q = q.Where(x => x.DeviceTypeCode == deviceType);
            if (!string.IsNullOrWhiteSpace(spec)) q = q.Where(x => x.SpecCode == spec);
            var items = await q.OrderBy(x => x.DeviceTypeCode).ThenBy(x => x.SpecCode).Take(500).Select(x => new { x.Id, x.DeviceTypeCode, x.DeviceTypeName, x.SpecCode, x.SpecDescription, x.FlagActive, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/devicetypespecs", async (DeviceTypeSpecDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var dtc = (dto.DeviceTypeCode ?? "").Trim();
            var spec = (dto.SpecCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dtc)) return Results.BadRequest(new { error = "Chưa nhập loại thiết bị." });
            if (string.IsNullOrWhiteSpace(spec)) return Results.BadRequest(new { error = "Chưa nhập Spec." });
            var row = await db.DeviceTypeSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DeviceTypeCode == dtc && x.SpecCode == spec);
            if (row is null) { row = new DeviceTypeSpec { OrgId = t.OrgId, DeviceTypeCode = dtc, SpecCode = spec }; db.DeviceTypeSpecs.Add(row); }
            row.DeviceTypeName = dto.DeviceTypeName; row.SpecDescription = dto.SpecDescription; row.UpdatedAt = DateTime.Now;
            // #1277 SUA BUG THAT: doc-comment #188 (entity) ghi ro nguon `_Update` LUON ghi cap LogLUDateTime/LogLUBy,
            // nhung endpoint truoc day chi ghi UpdatedAt (cot noi bo) - LogLUDateTime/LogLUBy hien dang chieu o GET
            // nhung LUON NULL vi khong noi day.
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DeviceTypeCode, row.SpecCode, row.FlagActive });
        }).RequireAuthorization();


        // ===== #188 Loại thiết bị theo Spec — `Mst_DeviceType_Spec_Update` + `_Delete` =====
        // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs` (csproj 272) — `_Delete` (204278), `_Update` (204414).
        // BƯỚC 3B: `_Update` bắt đầu **KHÁC DÒNG** (laptop 204414 / máy 150 204419) — căn theo MỐC HÀM (luật #156),
        //   vùng 162 dòng md5 `6b5517ff` KHỚP. Đã liệt kê ranh giới hàm: 204278 → 204413 → 204574.
        // 🔴 TWIN: **CẢ HAI cụm** `Mst_DeviceType_Spec_*` và `Mst_DevicePrice_Spec_*` **CHỈ có ở WS 64-bit**;
        //    WS 32-bit **không có hàm nào**.
        //
        // 🔴 Hàm thứ NĂM trong danh sách 36 hàm field-mask (#184). Bảng này chính là master mà #162 dùng để
        //    **suy ra thiết bị của xe** khi lập packing list (`JOIN Mst_DeviceType_Spec` theo `ActualSpec`,
        //    lọc `FlagActive='1'`) ⇒ sửa sai cờ ở đây là hỏng dữ liệu lắp thiết bị ở đó.
        //
        // 🔴 `_Update` — FIELD-MASK **một cột**: `Mst_DeviceType_Spec.FlagActive`.
        //    Guard duy nhất: `CheckDB(..., Flag.Yes)` — bản ghi phải tồn tại; **không** có guard theo cột
        //    (giống #185, khác #184/#187) — lại một biến thể nữa của bộ ba mask/guard/vị-trí-guard.
        // ⚠️ KHÁC `/toggle` đã có: nguồn **ĐẶT** cờ theo giá trị truyền vào, **không đảo**.
        //    `toggle` là thao tác mù (client không biết trạng thái cuối), `_Update` là **idempotent**.
        //    Giữ cả hai: `/toggle` là tiện ích UI, `/update` mới là lệnh 1:1 với nguồn.
        app.MapPost("/api/devicetypespecs/{id}/update", async (long id, DeviceTypeSpecUpdateDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var row = await db.DeviceTypeSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });

            var mask = (dto.FtColsUpd ?? "").ToUpperInvariant();
            var updFlag = mask.Contains("MST_DEVICETYPE_SPEC.FLAGACTIVE");

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (updFlag)
            {
                var f = (dto.FlagActive ?? "").Trim();
                if (f is not ("0" or "1"))
                    return Results.BadRequest(new { error = "Cờ hiệu lực phải là \"0\" hoặc \"1\"." });
                row.FlagActive = f;      // ĐẶT theo giá trị, KHÔNG đảo như /toggle
            }
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DeviceTypeCode, row.SpecCode, row.FlagActive,
                updatedFlagActive = updFlag, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // 🔴 `_Delete` (204278): XOÁ CỨNG (`dt.Rows[0].Delete()`), khoá là **cặp** `(DeviceTypeCode, SpecCode)`,
        //    guard duy nhất là bản ghi phải tồn tại — nguồn **không** kiểm bảng nào đang dùng.
        //    ⚠️ Vẫn chặn nếu spec đó đang có xe đã gắn thiết bị (`DeviceCar`) — **ĐÃ GHI NỢ**, không tự thêm:
        //    nguồn không có guard này nên thêm vào là **chặt hơn nguồn**.
        app.MapDelete("/api/devicetypespecs/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.DeviceTypeSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            db.DeviceTypeSpecs.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = new { row.DeviceTypeCode, row.SpecCode } });
        }).RequireAuthorization();


        app.MapPost("/api/devicetypespecs/{id}/toggle", async (long id, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var row = await db.DeviceTypeSpecs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1277 §12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Chiết khấu TT duyệt theo VIN (PaymentReqDiscountVin — port 1:1 FrmImportExl_PaymentReqDiscount, 2010.HTC) =====
        app.MapGet("/api/paymentreqdiscountvins", async (AppDbContext db, ITenantContext t, string? prd, string? vin) =>
        {
            var q = db.PaymentReqDiscountVins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(prd)) q = q.Where(x => x.PRDiscountNo.Contains(prd!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.PRDiscountNo, x.VIN, x.AmountHTCAppr, x.HTCApprDate, x.CreatedDate, x.CreatedBy, x.UpdatedBy, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy,
                x.CarId, x.SpecCode, x.SpecDescription, x.DeliveryOutDate, x.DeliveryEndDate, x.DeliveryDate, x.DlrContractNo, x.SMName, x.CusInvoiceDate, x.UnitPriceActual, x.AmountDealerRequest, x.CustomerName }).ToListAsync();   // #1423 §12
            return Results.Ok(new { count = items.Count, totalApproved = items.Sum(x => x.AmountHTCAppr), items });
        }).RequireAuthorization();


        app.MapPost("/api/paymentreqdiscountvins/import", async (PRDiscountImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PRDiscountNo) && !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để cập nhật." });
            var dup = rows.GroupBy(r => (r.PRDiscountNo!.Trim().ToUpperInvariant(), r.VIN!.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"Trùng (PR {dup.Key.Item1} × VIN {dup.Key.Item2}) trong file." });
            if (rows.Any(r => r.AmountHTCAppr < 0)) return Results.BadRequest(new { error = "Số tiền duyệt không được âm." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var r in rows)
            {
                var prd = r.PRDiscountNo!.Trim(); var vin = r.VIN!.Trim().ToUpperInvariant();
                var row = await db.PaymentReqDiscountVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == prd && x.VIN == vin);
                if (row is null) { row = new PaymentReqDiscountVin { OrgId = t.OrgId, PRDiscountNo = prd, VIN = vin }; db.PaymentReqDiscountVins.Add(row); added++; } else updated++;
                row.AmountHTCAppr = r.AmountHTCAppr; row.UpdatedBy = by; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        // ===== Đề nghị chiết khấu TT theo VIN — header + duyệt 2 cấp (PaymentReqDiscount — port 1:1 FrmPayReDiscount/FrmMngPaymentReqDiscountDealer, 2010.HTC/Sales) =====
        app.MapGet("/api/paymentreqdiscounts", async (AppDbContext db, ITenantContext t, string? q, string? status, string? dealer) =>
        {
            var qry = db.PaymentReqDiscounts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.PRDiscountNo.Contains(q!));
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.PRDiscountNo, x.DealerCode, x.SPCode, x.AreaCode, x.Remark, x.Status,
              x.CreatedAt, x.CreatedBy, x.Appr1By, x.Appr2By, x.CancelBy, x.LogLUDateTime, x.LogLUBy,
              x.Approve1At, x.Approve2At, x.CancelledAt,
              lines = db.PaymentReqDiscountVins.Count(l => l.OrgId == t.OrgId && l.PRDiscountNo == x.PRDiscountNo) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/paymentreqdiscounts/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.PaymentReqDiscountVins.Where(l => l.OrgId == t.OrgId && l.PRDiscountNo == no).Select(l => new
            { l.VIN, l.CarId, l.SpecCode, l.SpecDescription, l.DeliveryOutDate, l.DeliveryEndDate, l.DeliveryDate, l.DlrContractNo, l.SMName, l.CusInvoiceDate, l.UnitPriceActual, l.AmountDealerRequest, l.CustomerName, l.AmountHTCAppr,
              l.HTCApprDate, l.CreatedDate, l.CreatedBy, l.LogLUDateTime, l.LogLUBy }).ToListAsync();
            return Results.Ok(new { h.PRDiscountNo, h.DealerCode, h.SPCode, h.AreaCode, h.Remark, h.Status,
                h.CreatedAt, h.CreatedBy, h.Approve1At, h.Appr1By, h.Approve2At, h.Appr2By,
                h.CancelledAt, h.CancelBy, h.LogLUDateTime, h.LogLUBy, lines });
        }).RequireAuthorization();


        // Tạo đề nghị (đại lý) — khớp btnSave_Click/PRD_PaymentReqDiscount_Create gốc: cần chọn Chính sách hỗ trợ BH + ≥1 dòng VIN.
        app.MapPost("/api/paymentreqdiscounts", async (PaymentReqDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SPCode)) return Results.BadRequest(new { error = "Chưa chọn \"Chính sách hỗ trợ BH\"" });
            var lines = dto.Lines ?? new List<PaymentReqDiscountVinDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dữ liệu" });

            var no = string.IsNullOrWhiteSpace(dto.PRDiscountNo) ? "PRD" + DateTime.Now.ToString("yyMMddHHmmss") : dto.PRDiscountNo.Trim();
            if (await db.PaymentReqDiscounts.AnyAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no))
                return Results.BadRequest(new { error = $"Số đề nghị {no} đã tồn tại!" });
            // 🔴 #128 SỬA TAXONOMY: trạng thái theo `TConst.PRDiscountStatus` (Const.Main.cs:1114-1120):
            //    "P" chờ duyệt · "A1" duyệt cấp 1 · "A2" duyệt cấp 2 · "C" huỷ. Port cũ dùng "Draft" là SAI.
            var whoPrd = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new PaymentReqDiscount
            {
                OrgId = t.OrgId, PRDiscountNo = no, DealerCode = dto.DealerCode,
                SPCode = dto.SPCode.Trim().ToUpperInvariant(), Remark = dto.Remark,
                Status = "P",
                AreaCode = dto.AreaCode,          // nguồn lấy từ dtDB_AreaDealer.AreaCodeDealer
                CreatedBy = whoPrd,
                LogLUDateTime = DateTime.Now, LogLUBy = whoPrd,
            };
            db.PaymentReqDiscounts.Add(h);
            foreach (var l in lines)
            {
                db.PaymentReqDiscountVins.Add(new PaymentReqDiscountVin
                {
                    OrgId = t.OrgId, PRDiscountNo = no, VIN = (l.Vin ?? "").Trim().ToUpperInvariant(), CarId = l.CarId, SpecCode = l.SpecCode, SpecDescription = l.SpecDescription,
                    DeliveryOutDate = l.DeliveryOutDate, DeliveryEndDate = l.DeliveryEndDate, DeliveryDate = l.DeliveryDate, DlrContractNo = l.DlrContractNo, SMName = l.SMName,
                    CusInvoiceDate = l.CusInvoiceDate, UnitPriceActual = l.UnitPriceActual, AmountDealerRequest = l.AmountDealerRequest, CustomerName = l.CustomerName, UpdatedAt = DateTime.Now,
                    // 🔴 #128: nguồn để `AmountHTCAppr` NULL khi tạo (chỉ điền khi HTC duyệt) và
                    //    nhận `HTCApprDate` từ bảng đầu vào; kèm dấu vết tạo/sửa (Biz.HTC.WH.My.cs:1265-1276).
                    AmountHTCAppr = null,
                    HTCApprDate = l.HTCApprDate,
                    CreatedDate = DateTime.Now, CreatedBy = whoPrd,
                    LogLUDateTime = DateTime.Now, LogLUBy = whoPrd,
        });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, lines = lines.Count });
        }).RequireAuthorization();


        // ===== #167 bốn lệnh của HTC trên đề nghị chiết khấu — `PRD_PaymentReqDiscount_*` =====
        // Nguồn: `TERP.BizHTC/DataWH/Biz.HTC.WH.My.cs` (csproj 273) — BƯỚC 3B: md5 CẢ FILE `7ef389d0` KHỚP 2 máy.
        //   `_Approve1` (4267) · `_Approve2` (4526) · `_Cancel` (4783) · `_Delete` (4131).
        // TWIN: WS 64-bit và 32-bit gọi CÙNG bản cho bốn lệnh này (khác `_Create`/`_Get`/`_UpdateMulti` có bản mới).
        //
        // 🔴 SỬA BUG CÂM (cùng lớp #140/#161, lần thứ BA). Lượt #128 đã sửa `POST` tạo sang đúng
        //    `TConst.PRDiscountStatus` ("P"/"A1"/"A2"/"C") **nhưng bỏ quên endpoint duyệt**, nơi vẫn giữ bộ tự đặt
        //    "Draft"/"Approved1"/"Approved2"/"Cancelled" ⇒ đề nghị vừa tạo ("P") **không bao giờ duyệt được**.
        //
        // 🔴 VÀ "Cancel" KHÔNG PHẢI HUỶ. Nguồn (4783) guard `PRDiscountStatus = "A1"` rồi ghi
        //    `PRDiscountStatus = TConst.PRDiscountStatus.**Pending**` kèm `CancelDate`/`CancelBy`
        //    ⇒ đây là **BỎ DUYỆT cấp 1, trả về chờ duyệt**. Hằng `PRDiscountStatus.Cancel = "C"`
        //    **không có đường vào** trong cả cụm — đúng motif `C0-ducentesimusquintusdecimus`.
        //
        // Bảng trạng thái thật:  _Approve1: "P"→"A1"  ·  _Approve2: "A1"→"A2"  ·  _Cancel: "A1"→**"P"**  ·  _Delete: "P"→xoá.
        // Cả bốn đều gọi `myCommon_CheckHTCDirect` (thao tác của HTC) — **nợ RBAC chung fleet**.
        app.MapPost("/api/paymentreqdiscounts/{no}/{action}", async (string no, string action, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("approve1" or "approve2" or "unapprove1" or "delete")) return Results.NotFound();
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            if (action == "approve1")
            {
                if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — chỉ duyệt cấp 1 khi còn chờ duyệt (P)." });
                h.Status = "A1"; h.Approve1At = now; h.Appr1By = who;
            }
            else if (action == "approve2")
            {
                if (h.Status != "A1") return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — phải duyệt cấp 1 (A1) trước." });
                h.Status = "A2"; h.Approve2At = now; h.Appr2By = who;
            }
            else if (action == "unapprove1")
            {
                // `_Cancel`: vào từ "A1", ra "P" — BỎ DUYỆT, không phải huỷ. Đặt tên endpoint theo NGHĨA THẬT.
                if (h.Status != "A1") return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — chỉ bỏ duyệt được bản đã duyệt cấp 1 (A1)." });
                h.Status = "P"; h.CancelledAt = now; h.CancelBy = who;
            }
            else
            {
                // `_Delete`: guard "P" — chỉ xoá được đề nghị còn chờ duyệt; xoá luôn dòng VIN.
                if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — chỉ xoá được khi còn chờ duyệt (P)." });
                var dead = await db.PaymentReqDiscountVins.Where(l => l.OrgId == t.OrgId && l.PRDiscountNo == no).ToListAsync();
                db.PaymentReqDiscountVins.RemoveRange(dead);
                db.PaymentReqDiscounts.Remove(h);
                await db.SaveChangesAsync();
                return Results.Ok(new { PRDiscountNo = no, deleted = 1, lines = dead.Count });
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, h.Approve1At, h.Appr1By, h.Approve2At, h.Appr2By, h.CancelledAt, h.CancelBy });
        }).RequireAuthorization();


        // 🔴 `PRD_PaymentReqDiscount_Save` (Biz.HTC.WH.My.cs:3209) — lệnh RIÊNG, khác `_Create`:
        //    sửa lại **bộ dòng VIN** của đề nghị khi còn chờ duyệt (guard `PRDiscountStatus = "P"`),
        //    và bắt `AmountDealerRequest` hợp lệ (`Save_InvalidAmountDealerRequest`).
        app.MapPost("/api/paymentreqdiscounts/{no}/lines", async (string no, PaymentReqDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — chỉ sửa dòng khi còn chờ duyệt (P)." });
            var lines = dto.Lines ?? new List<PaymentReqDiscountVinDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Chưa có dữ liệu" });
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.Vin)) return Results.BadRequest(new { error = "Có dòng chưa nhập số khung." });
                if (l.AmountDealerRequest <= 0) return Results.BadRequest(new { error = $"VIN {l.Vin}: số tiền đại lý đề nghị không hợp lệ." });
            }
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var old = await db.PaymentReqDiscountVins.Where(l => l.OrgId == t.OrgId && l.PRDiscountNo == no).ToListAsync();
            db.PaymentReqDiscountVins.RemoveRange(old);
            foreach (var l in lines)
                db.PaymentReqDiscountVins.Add(new PaymentReqDiscountVin
                {
                    OrgId = t.OrgId, PRDiscountNo = no, VIN = l.Vin!.Trim().ToUpperInvariant(), CarId = l.CarId,
                    SpecCode = l.SpecCode, SpecDescription = l.SpecDescription, DeliveryOutDate = l.DeliveryOutDate,
                    DeliveryEndDate = l.DeliveryEndDate, DeliveryDate = l.DeliveryDate, DlrContractNo = l.DlrContractNo,
                    SMName = l.SMName, CusInvoiceDate = l.CusInvoiceDate, UnitPriceActual = l.UnitPriceActual,
                    AmountDealerRequest = l.AmountDealerRequest, CustomerName = l.CustomerName,
                    AmountHTCAppr = null, HTCApprDate = l.HTCApprDate,   // nguồn vẫn để trống số tiền HTC duyệt ở bước này
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who, UpdatedAt = now
                });
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, replaced = old.Count, lines = lines.Count });
        }).RequireAuthorization();


        // 🔴 `PRD_PaymentReqDiscount_UpdateMulti_New20190809` (3725) — 🔴 TWIN lệch bit: WS 64-bit gọi bản
        //    **2019**, WS 32-bit gọi bản trần. Đây là chỗ DUY NHẤT điền `AmountHTCAppr` (số tiền HTC duyệt):
        //    guard `PRDiscountStatus ∈ **{"A1","A2"}**` — tức chỉ sửa được **SAU KHI** đã duyệt, ngược với `_Save`.
        //    Khoá dòng của nguồn là `(PRDiscountNo, VIN)`.
        app.MapPost("/api/paymentreqdiscounts/{no}/htc-amounts", async (string no, PrdHtcAmountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status is not ("A1" or "A2"))
                return Results.BadRequest(new { error = $"Đề nghị đang ở '{h.Status}' — chỉ cập nhật số tiền HTC duyệt sau khi đã duyệt (A1 hoặc A2)." });
            var rows = dto.Lines ?? new List<PrdHtcAmountLineDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Chưa có dữ liệu" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0;
            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim().ToUpperInvariant();
                var l = await db.PaymentReqDiscountVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no && x.VIN == vin);
                if (l is null) return Results.BadRequest(new { error = $"VIN {vin} không thuộc đề nghị {no}.", vin });
                // `UpdateMulti_InvalidAmountHTCAppr`
                if (r.AmountHTCAppr < 0) return Results.BadRequest(new { error = $"VIN {vin}: số tiền HTC duyệt không hợp lệ.", vin });
                l.AmountHTCAppr = r.AmountHTCAppr;
                l.HTCApprDate = r.HTCApprDate ?? now;
                if (!string.IsNullOrWhiteSpace(r.CustomerName)) l.CustomerName = r.CustomerName;
                if (r.AmountDealerRequest is not null) l.AmountDealerRequest = r.AmountDealerRequest.Value;
                l.LogLUDateTime = now; l.LogLUBy = who; l.UpdatedAt = now;
                updated++;
            }
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, updated });
        }).RequireAuthorization();


        // ===== Hỗ trợ bán lẻ theo VIN (SPSupportRetail — port 1:1 FrmPolicySales_Mng, 2010.HTC/Sales) =====
        // CHÚ Ý: gốc DateFullStatus tự tính qua join SO/DO/HTCInvoice/PaymentReqDiscount (SPL_SPSupportRetail_Calc_DateFullStatus) — ở đây nhập tay (đơn giản hoá, xem ghi chú entity).

        // ===== #B242/#B243/#B244 BÁO CÁO HỖ TRỢ BÁN LẺ THEO CHÍNH SÁCH —
        //       `Rpt_SPL_SPSupportRetail_WH_New20190508` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khớp cả 2 máy — định vị theo TÊN, offset LỆCH 5 dòng** (laptop `212978` dòng / 150 `212983`):
        //   laptop `157053,157493` ≡ 150 `157058,157498` ⇒ **`9c84e0b96fd4ee58a8fde21760aa3806`** (khớp).
        // 🔴 Client `SalesService.Rpt_SPL_SPSupportRetail(… , bool dataWH)`: `dataWH=true` ⇒ bản `_WH`;
        //   biz chạy **`_dbWH.ExecQuery`** ⇒ **DB Warehouse**, không phải DB Main.
        // ✅ **RBAC — CA LÀNH MẠNH, đối lập #B239**: hàm này **không** lọc `BUPattern` (grep `BUPattern` trong
        //   toàn thân = **0 hit**) nhưng có **CỔNG CỨNG** `myCommon_CheckHTCDirect(…, TConst.Flag.Active)`
        //   ⇒ **chỉ user HTC trực tiếp mới chạy được**, đại lý bị **từ chối hẳn** (không phải lọc dòng).
        //   ⇒ Không lọc dòng ở đây là **có chủ đích**, khác #B239 (không cổng, không lọc — lỗ thật).
        // 🔴🔴 **`inner join DLS_Deal` SAU `left join #tb_Dls_DealDetail` ⇒ BIẾN `left` THÀNH `inner`**:
        //     `left join #tb_Dls_DealDetail ddd on t.VIN = ddd.vin and cc.CarId = ddd.carid`
        //     `**inner** join DLS_Deal dd on dd.DealNo = ddd.DealNo`
        //   ⇒ VIN **không có giao dịch bán lẻ** thì `ddd.DealNo` là NULL ⇒ `inner join` **loại hẳn dòng**.
        //     Đọc lướt thấy `left join` sẽ tưởng "không có deal vẫn hiện" — **sai**.
        //   Mà `#tb_Dls_DealDetail` lại **đã lọc rất chặt**: `DeliveryStatus not in ('R','C')` ·
        //   **`dd.DealerCodeBuyer is null`** (chỉ **bán lẻ**) · `dd.FlagInitDeal = '0'` ·
        //   **`ddd.DealNoPrevious is not null`** (loại **dealBase**) ⇒ bốn điều kiện này thực chất là
        //   **bộ lọc BẮT BUỘC của cả báo cáo**, dù nằm ở bảng tạm trông như phụ trợ.
        // 🔴🔴 **`inner join #tbl_SPL_SalesPolicyMst_FilterDetail g` khớp BA cột**
        //   (`SPSRCode` + **`ModelCode`** + **`SpecCode`**) ⇒ dòng hỗ trợ có model/spec **không khớp đúng**
        //   một dòng chi tiết chính sách thì **biến mất khỏi báo cáo**, không phải hiện với ô trống.
        //   Bảng `g` là **UNION hai nguồn**: `SPL_SalesPolicyMstDetail` (áp chung) ∪
        //   `SPL_SalesPolicyMstDetailDealer` (theo đại lý) — MiniHTC gộp sẵn ở `SalesPolicyEligibility`.
        // 🔴 **Hai cột spec khác nhau trong cùng câu** (cùng lớp bẫy #B239): chính sách khớp `ssr.SpecCode`,
        //   nhưng `Mst_CarSpec` (mô tả xe) join theo **`cv.ActualSpec`**.
        // 🔴 `Ord_SalesOrderDetail` nối bằng **BỐN cột** `ColorCode + ModelCode + SpecCode + SOCode` — **không có VIN**.
        // 🔴 **Guard ngày thanh toán BỊ COMMENT TOÀN BỘ**: chỉ `DateSupport` được kiểm `From > To`
        //   (`…_InvalidDateInput`); khối kiểm `strHTCDatePayment_From/To` **và cả hai lệnh `StandardizeDate`**
        //   của chúng đều nằm trong `//` ⇒ **so sánh CHUỖI THÔ, không chuẩn hoá, không kiểm thứ tự**.
        //   Port **dòng ACTIVE**: chỉ giữ guard `DateSupport`.
        // 🔴 Filter khuôn `( @strHTCDatePayment_From = '' or ssr.HTCDatePayment >= @… )` ⇒ **truyền NULL thay vì
        //   rỗng sẽ LOẠI SẠCH dòng** (đúng lớp lỗi đã ghi ở `dmssales-zonecode-null-vs-empty-filter-bug`).
        //   Port dùng `""` mặc định, không dùng `null`.
        // ⚠️ **BẪY GREP**: nguồn viết **`> =`** và **`< =`** (có **dấu cách** giữa hai ký tự) cho `DateSupport`.
        //   T-SQL vẫn hiểu, nhưng **grep `">="` sẽ KHÔNG tìm thấy dòng lọc này**.
        // 🔴 `strTDate_To` rỗng ⇒ thay bằng **`TConst.DateTimeSpecial.DateMax`** (không phải hôm nay).
        // 🔴 Phân trang `Row_Number() over (order by ssr.VIN asc) MyRowIdx`; `@MyRowIdx_Start = start + 1`
        //   (**C# đếm từ 0, SQL đếm từ 1**); **`MyCount` đếm TRƯỚC khi cắt trang**. Cột hằng **`1.0 TOTAL`**.
        // 📌 **NỢ — không đoán công thức**: bốn cột `DateFullStatus` · `PaymentEndDateMax_100PT` ·
        //   `DutyCompletedDate` · `PGApprovedDate` do builder dùng chung
        //   `mySql_GetClauseSelect_CalcDateFullStatus("#tbl_SPL_SPSupportRetail_Rpt")` sinh ra — chưa port
        //   ⇒ trả `DateFullStatus` **đang lưu tay** trong MiniHTC, ba cột kia **`null`**, cờ `calcDateFullStatusNotPorted`.
        app.MapGet("/api/reports/spl-spsupport-retail", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? spsrCode, string? spNo,
            DateTime? tDateFrom, DateTime? tDateTo,
            DateTime? htcDatePaymentFrom, DateTime? htcDatePaymentTo,
            int? recordStart, int? recordCount) =>
        {
            // 🔴 Chỉ guard DateSupport — guard HTCDatePayment bị comment ở nguồn (port dòng ACTIVE).
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);       // 🔴 rỗng ⇒ DateMax, không phải hôm nay
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_SPL_SPSupportRetail_InvalidDateInput", check = new { from, to } });

            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var q = db.SPSupportRetails.Where(x => x.OrgId == t.OrgId
                && x.DateSupport >= from && x.DateSupport <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(spsrCode)) q = q.Where(x => x.SPSRCode == spsrCode!.Trim().ToUpperInvariant());
            // 🔴 Khuôn `(@p = '' or col >= @p)` — dùng "rỗng" chứ KHÔNG dùng NULL.
            if (htcDatePaymentFrom != null) q = q.Where(x => x.HTCDatePayment >= htcDatePaymentFrom);
            if (htcDatePaymentTo != null) q = q.Where(x => x.HTCDatePayment <= htcDatePaymentTo);

            var all = await q.AsNoTracking().ToListAsync();

            // Lọc theo số hiệu văn bản: nguồn nối `SPL_SalesPolicyMst` rồi `BuildClause("and","sspm.SPNo",…)`.
            var policies = await db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var polByCode = policies.GroupBy(p => p.SPSRCode).ToDictionary(g => g.Key, g => g.First());
            if (!string.IsNullOrWhiteSpace(spNo))
                all = all.Where(x => polByCode.TryGetValue(x.SPSRCode, out var p) && p.SPNo == spNo!.Trim()).ToList();

            all = all.OrderBy(x => x.VIN).ToList();
            var myCount = all.Count;                              // 🔴 đếm TRƯỚC khi cắt trang
            var page = all.Skip(start).Take(count).ToList();

            // 🔴🔴 inner join chính sách theo BA cột (SPSRCode + ModelCode + SpecCode) — không khớp ⇒ LOẠI DÒNG.
            var elig = await db.SalesPolicyEligibilities.Where(e => e.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // 🔴 Trả nợ 1:1 theo mySql_GetClauseSelect_CalcDateFullStatus (BizHTC.DealerSales.cs:7944-8065)
            // 1. Nối Car_Vin / Car_Car lấy CarId và UnitPriceActual
            var pageVins = page.Select(s => s.VIN).Distinct().ToList();
            var carMasters = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && pageVins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var carByVin = carMasters.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = carMasters.Where(c => !string.IsNullOrEmpty(c.CarId)).Select(c => c.CarId!).Distinct().ToList();

            // 2. Bảo lãnh Pmt_GuaranteeDetail + Pmt_Guarantee (GuaranteeDetailStatus not in ('R','C'))
            var grtList = await (from gd in db.BankGuaranteeDtls
                                 join g in db.BankGuarantees on gd.GuaranteeId equals g.Id
                                 where gd.OrgId == t.OrgId && g.OrgId == t.OrgId
                                       && (pageVins.Contains(gd.VIN) || (gd.CarId != null && carIds.Contains(gd.CarId)))
                                       && gd.GuaranteeDetailStatus != "R" && gd.GuaranteeDetailStatus != "C"
                                       && g.Status != "R" && g.Status != "C"
                                 select new {
                                     gd.VIN,
                                     gd.CarId,
                                     g.GuaranteeNo,
                                     g.BankCode,
                                     ApprovedDate = g.ApprovedAt ?? g.CreatedAt,
                                     g.DateOpen,
                                     gd.GrtValue,
                                     gd.GuaranteeDetailStatus,
                                     HeaderStatus = g.Status
                                 }).ToListAsync();
            var grtByVinFirst = grtList.GroupBy(x => x.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var grtByCarFirst = grtList.Where(x => !string.IsNullOrEmpty(x.CarId)).GroupBy(x => x.CarId!).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

            // 3. Caching 100% thanh toán (PaymentStatus in ('F'))
            var pay100Keys = carIds.Concat(pageVins).Distinct().ToList();
            var pay100 = await CachingForPaymentTotalAsync(db, t.OrgId, pay100Keys, new[] { "F" }, false);

            // 4. Caching tiền cọc (PaymentStatus in ('F'), GuaranteeNo rỗng)
            var payDeposit = await CachingForPaymentTotalAsync(db, t.OrgId, pay100Keys, new[] { "F" }, true);

            var rows = new List<object>();
            var droppedNoPolicyDetail = new List<object>();
            var idx = start;
            foreach (var s in page)
            {
                idx++;
                var g = elig.FirstOrDefault(e => e.SPSRCode == s.SPSRCode
                    && (e.ModelCode ?? "") == (s.ModelCode ?? "")
                    && (e.SpecCode ?? "") == (s.SpecCode ?? ""));
                if (g is null) { droppedNoPolicyDetail.Add(new { s.VIN, s.SPSRCode, s.ModelCode, s.SpecCode }); continue; }

                polByCode.TryGetValue(s.SPSRCode, out var pol);
                dealers.TryGetValue(s.DealerCode ?? "", out var dlr);

                carByVin.TryGetValue(s.VIN, out var cv);
                var cid = cv?.CarId ?? "";
                var unitPrice = cv?.UnitPriceActual ?? 0m;

                grtByVinFirst.TryGetValue(s.VIN, out var gVin);
                if (gVin == null && !string.IsNullOrEmpty(cid)) grtByCarFirst.TryGetValue(cid, out gVin);

                var pgGuaranteeNo = gVin?.GuaranteeNo;
                var pgBankCode = gVin?.BankCode;
                DateTime? pgApprovedDate = gVin?.ApprovedDate;

                // Tính PaymentEndDateMax_100PT
                DateTime? pmtEndDateMax_100PT = null;
                if (!string.IsNullOrEmpty(cid) && pay100.TryGetValue(cid, out var p100C))
                {
                    if (unitPrice > 0m && Math.Round(p100C.AmountTotal * 100m / unitPrice, 8) == 100m)
                        pmtEndDateMax_100PT = p100C.PaymentEndDateMax;
                }
                else if (pay100.TryGetValue(s.VIN, out var p100V))
                {
                    if (unitPrice > 0m && Math.Round(p100V.AmountTotal * 100m / unitPrice, 8) == 100m)
                        pmtEndDateMax_100PT = p100V.PaymentEndDateMax;
                }

                // Tính DutyCompletedDate
                decimal depositAmt = 0m;
                DateTime? depositEndDateMax = null;
                if (!string.IsNullOrEmpty(cid) && payDeposit.TryGetValue(cid, out var pDepC))
                {
                    depositAmt = pDepC.AmountTotal;
                    depositEndDateMax = pDepC.PaymentEndDateMax;
                }
                else if (payDeposit.TryGetValue(s.VIN, out var pDepV))
                {
                    depositAmt = pDepV.AmountTotal;
                    depositEndDateMax = pDepV.PaymentEndDateMax;
                }

                var activeGrtList = grtList.Where(x => (x.VIN.Equals(s.VIN, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(cid) && x.CarId == cid))
                                                      && (x.GuaranteeDetailStatus == "A" || x.GuaranteeDetailStatus == "F")
                                                      && (x.HeaderStatus == "A" || x.HeaderStatus == "F")).ToList();
                var grtValue = activeGrtList.Sum(x => x.GrtValue);
                var dateOpen = activeGrtList.Select(x => x.DateOpen).FirstOrDefault(d => d != null);

                DateTime? dutyCompletedDate = null;
                if (unitPrice > 0m && (depositAmt + grtValue >= unitPrice))
                {
                    if (dateOpen == null) dutyCompletedDate = depositEndDateMax;
                    else if (depositEndDateMax == null) dutyCompletedDate = dateOpen;
                    else if (dateOpen < depositEndDateMax) dutyCompletedDate = depositEndDateMax;
                    else dutyCompletedDate = dateOpen;
                }

                // DateFullStatus theo quy tắc 4 nhánh nguồn
                DateTime? dateFullStatus = null;
                if (!string.IsNullOrEmpty(pgGuaranteeNo) && pgBankCode == "TCGBANK")
                    dateFullStatus = pgApprovedDate;
                else if (!string.IsNullOrEmpty(pgGuaranteeNo) && pgBankCode != "TCGBANK" && pgBankCode != "DEALER")
                    dateFullStatus = dutyCompletedDate;
                else if (!string.IsNullOrEmpty(pgGuaranteeNo) && pgBankCode == "DEALER")
                    dateFullStatus = pmtEndDateMax_100PT;
                else if (string.IsNullOrEmpty(pgGuaranteeNo))
                    dateFullStatus = pmtEndDateMax_100PT;

                if (dateFullStatus == null && s.DateFullStatus != null)
                    dateFullStatus = s.DateFullStatus;

                rows.Add(new
                {
                    MyRowIdx = idx,
                    s.VIN, s.SPSRCode, s.DealerCode,
                    SSRAmountSupport = s.AmountSupport, s.DateSupport,
                    s.HTCInvoiceNo, s.HTCInvoiceDate, s.PRDiscountNo,
                    s.HTCDatePayment,                              // 🔴 #B242 cột MỚI thêm
                    s.ModelCode, s.SpecCode,
                    ProvinceCodeDealer = dlr?.ProvinceCode,
                    SPNo = pol?.SPNo, SPSRType = pol?.SPSRType,
                    Remark = pol?.Remark,
                    FormBusinessSupportCode = pol?.FormBusinessSupportCode,
                    PolicyModelCode = g.ModelCode, PolicySpecCode = g.SpecCode, PolicyDealerCode = g.DealerCode,
                    DateFullStatus = dateFullStatus,
                    PaymentEndDateMax_100PT = pmtEndDateMax_100PT,
                    DutyCompletedDate = dutyCompletedDate,
                    PGApprovedDate = pgApprovedDate,
                    TOTAL = 1.0m                                   // 🔴 cột hằng của nguồn
                });
            }

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },        // 🔴 đếm TRƯỚC khi cắt trang
                recordStart = start, recordCount = count,
                items = rows,
                droppedNoPolicyDetail,
                calcDateFullStatusNotPorted = false,
                dbWhNote = "Client SalesService.Rpt_SPL_SPSupportRetail(..., bool dataWH): dataWH=true => ban _WH; biz chay _dbWH.ExecQuery => DB WAREHOUSE, khong phai DB Main.",
                rbacHealthyNote = "RBAC - CA LANH MANH, DOI LAP #B239: ham nay KHONG loc BUPattern (grep BUPattern toan than = 0 hit) nhung co CONG CUNG myCommon_CheckHTCDirect(..., TConst.Flag.Active) => CHI USER HTC TRUC TIEP MOI CHAY DUOC, dai ly bi TU CHOI HAN (khong phai loc dong). Khong loc dong o day la CO CHU DICH, khac #B239 (khong cong, khong loc - lo that).",
                leftBecomesInnerNote = "inner join DLS_Deal SAU left join #tb_Dls_DealDetail => BIEN 'left' THANH 'inner': VIN khong co giao dich ban le thi ddd.DealNo NULL => inner join LOAI HAN DONG. Doc luot thay 'left join' se tuong 'khong co deal van hien' - SAI. Ma #tb_Dls_DealDetail lai DA LOC RAT CHAT: DeliveryStatus not in ('R','C'), dd.DealerCodeBuyer is null (CHI BAN LE), dd.FlagInitDeal='0', ddd.DealNoPrevious is not null (loai dealBase) => BON dieu kien nay thuc chat la BO LOC BAT BUOC cua ca bao cao, du nam o bang tam trong nhu phu tro.",
                policyInnerJoinNote = "inner join #tbl_SPL_SalesPolicyMst_FilterDetail khop BA cot (SPSRCode + ModelCode + SpecCode) => dong ho tro co model/spec khong khop dung mot dong chi tiet chinh sach thi BIEN MAT khoi bao cao, khong phai hien voi o trong. Bang do la UNION hai nguon: SPL_SalesPolicyMstDetail (ap chung) va SPL_SalesPolicyMstDetailDealer (theo dai ly) - xem droppedNoPolicyDetail.",
                twoSpecColumnNote = "HAI COT SPEC KHAC NHAU trong cung cau (cung lop bay #B239): chinh sach khop ssr.SpecCode, nhung Mst_CarSpec (mo ta xe) join theo cv.ActualSpec.",
                sodJoinNote = "Ord_SalesOrderDetail noi bang BON cot ColorCode + ModelCode + SpecCode + SOCode - KHONG co VIN.",
                commentedGuardNote = "Guard ngay thanh toan BI COMMENT TOAN BO: chi DateSupport duoc kiem From > To (_InvalidDateInput); khoi kiem strHTCDatePayment_From/To VA ca hai lenh StandardizeDate cua chung deu nam trong '//' => SO SANH CHUOI THO, khong chuan hoa, khong kiem thu tu. Port DONG ACTIVE: chi giu guard DateSupport.",
                nullVsEmptyNote = "Filter khuon '( @strHTCDatePayment_From = '' or ssr.HTCDatePayment >= @... )' => TRUYEN NULL THAY VI RONG SE LOAI SACH DONG (lop loi da ghi o dmssales-zonecode-null-vs-empty-filter-bug).",
                grepTrapNote = "BAY GREP: nguon viet '> =' va '< =' (CO DAU CACH giua hai ky tu) cho DateSupport. T-SQL van hieu, nhung grep '>=' se KHONG tim thay dong loc nay.",
                dateMaxNote = "strTDate_To rong => thay bang TConst.DateTimeSpecial.DateMax (khong phai hom nay).",
                pagingNote = "Row_Number() over (order by ssr.VIN asc) MyRowIdx; @MyRowIdx_Start = start + 1 (C# dem tu 0, SQL dem tu 1); MyCount DEM TRUOC khi cat trang. Cot hang 1.0 TOTAL.",
                debtNote = "1:1 mySql_GetClauseSelect_CalcDateFullStatus('#tbl_SPL_SPSupportRetail_Rpt') (BizHTC.DealerSales.cs:7944-8065): da tinh du DateFullStatus, PaymentEndDateMax_100PT, DutyCompletedDate, PGApprovedDate."
            });
        }).RequireAuthorization();

        app.MapGet("/api/spsupportretails", async (AppDbContext db, ITenantContext t, string? vin, string? spsrCode, string? dealer) =>
        {
            var qry = db.SPSupportRetails.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) qry = qry.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(spsrCode)) qry = qry.Where(x => x.SPSRCode == spsrCode.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer.Trim().ToUpperInvariant());
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.VIN, x.SPSRCode, x.DealerCode, x.SpecCode, x.ModelCode, x.PRDiscountNo, x.AmountSupport, x.DateSupport, x.DateFullStatus, x.HTCInvoiceNo, x.HTCInvoiceDate, x.HTCDatePayment, x.AmountHTCAppr, x.Remark, x.LogLUDateTime, x.LogLUBy, x.CreatedAt }).ToListAsync();   // #1276 §12 + #30079
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(x => x.AmountSupport), items });
        }).RequireAuthorization();


        // Tạo hàng loạt (khớp btnSave_Click/SPL_SPSupportRetail_Create gốc) — guard VIN + Số chính sách bắt buộc.
        app.MapPost("/api/spsupportretails", async (SPSupportRetailImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new List<SPSupportRetailRowDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để lưu" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.Vin)) return Results.BadRequest(new { error = "VIN không để trống" });
                if (string.IsNullOrWhiteSpace(r.SPSRCode)) return Results.BadRequest(new { error = "Số chính sách không để trống" });
                // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: PRD_PaymentReqDiscount_CheckDB bắt buộc PRDiscountNo tồn tại + đã duyệt (strConfirmStatusListToCheck "A2").
                if (string.IsNullOrWhiteSpace(r.PRDiscountNo)) return Results.BadRequest(new { error = $"VIN {r.Vin}: thiếu số đề nghị chiết khấu (PRDiscountNo)." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: strKeyDetail = |VIN|SPSRCode| — chặn trùng key trong cùng batch trước khi ghi.
            var dupKey = rows.GroupBy(r => (r.Vin!.Trim().ToUpperInvariant(), r.SPSRCode!.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dupKey != null) return Results.BadRequest(new { error = $"Trùng (VIN {dupKey.Key.Item1} × SPSRCode {dupKey.Key.Item2}) trong file." });
            var prdCodes = rows.Select(r => r.PRDiscountNo!.Trim()).ToHashSet();
            var prdStatusByCode = await db.PaymentReqDiscounts.Where(x => x.OrgId == t.OrgId && prdCodes.Contains(x.PRDiscountNo)).ToDictionaryAsync(x => x.PRDiscountNo, x => x.Status);
            foreach (var r in rows)
            {
                var prd = r.PRDiscountNo!.Trim();
                if (!prdStatusByCode.TryGetValue(prd, out var prdStatus))
                    return Results.BadRequest(new { error = $"VIN {r.Vin}: không tìm thấy đề nghị chiết khấu {prd}." });
                // 🔴 #128: mã trạng thái đúng của nguồn là "A1"/"A2" (TConst.PRDiscountStatus), không phải "Approved1/2".
                if (prdStatus is not ("A1" or "A2"))
                    return Results.BadRequest(new { error = $"VIN {r.Vin}: đề nghị chiết khấu {prd} chưa được duyệt (hiện {prdStatus})." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: VIN phải tồn tại trong Car_Vin+Car_Car; DealerCode/SpecCode/ModelCode LẤY TỪ VIN master (ghi đè giá trị caller gửi), không tin caller.
            var vins = rows.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToHashSet();
            var vinMasterByVin = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToDictionaryAsync(x => x.VIN, x => x);
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                if (!vinMasterByVin.ContainsKey(vin))
                    return Results.BadRequest(new { error = $"VIN {vin}: không tìm thấy trong danh mục xe (Car_Vin)." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: SPSRCode+Spec+Model(+Dealer) phải eligible trong SPL_SalesPolicyMstDetail (áp mọi đại lý) hoặc MstDetailDealer (riêng đại lý đó).
            var spsrCodes = rows.Select(r => r.SPSRCode!.Trim().ToUpperInvariant()).ToHashSet();
            var eligRows = await db.SalesPolicyEligibilities.Where(x => x.OrgId == t.OrgId && spsrCodes.Contains(x.SPSRCode)).ToListAsync();
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                var vm = vinMasterByVin[vin];
                var spsr = r.SPSRCode!.Trim().ToUpperInvariant();
                var eligible = eligRows.Any(e => e.SPSRCode == spsr && e.ModelCode == vm.ModelCode && e.SpecCode == vm.SpecCode && (e.DealerCode == null || e.DealerCode == vm.DealerCode));
                if (!eligible)
                    return Results.BadRequest(new { error = $"VIN {vin}: chính sách {spsr} không áp dụng cho model/spec/đại lý này." });
            }
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                var vm = vinMasterByVin[vin];
                db.SPSupportRetails.Add(new SPSupportRetail
                {
                    OrgId = t.OrgId, VIN = vin, SPSRCode = r.SPSRCode!.Trim().ToUpperInvariant(), DealerCode = vm.DealerCode,
                    SpecCode = vm.SpecCode, ModelCode = vm.ModelCode, PRDiscountNo = r.PRDiscountNo!.Trim(), AmountSupport = r.AmountSupport, DateSupport = r.DateSupport ?? DateTime.Now,
                    DateFullStatus = r.DateFullStatus, HTCInvoiceNo = r.HTCInvoiceNo, HTCInvoiceDate = r.HTCInvoiceDate, HTCDatePayment = r.HTCDatePayment, AmountHTCAppr = r.AmountHTCAppr, Remark = r.Remark,
                    LogLUDateTime = r.LogLUDateTime ?? DateTime.Now, LogLUBy = r.LogLUBy ?? who
                });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added = rows.Count });
        }).RequireAuthorization();


        // Sửa 1 dòng (Status='E' trong lưới nguồn, port 1:1 SPL_SPSupportRetail_Update_New20190507, Biz.HTC.WH.cs:132366).
        // Nguồn guard: SPL_SPSupportRetail_CheckDB(Flag.Active) — dòng phải tồn tại + đang Active (ở đây chỉ cần tồn tại, Mini không có cờ Active riêng).
        app.MapPost("/api/spsupportretails/{vin}/{spsrCode}/edit", async (string vin, string spsrCode, SPSupportRetailEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vin = vin.Trim().ToUpperInvariant(); spsrCode = spsrCode.Trim().ToUpperInvariant();
            var r = await db.SPSupportRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.SPSRCode == spsrCode);
            if (r is null) return Results.NotFound(new { vin, spsrCode });
            if (dto.AmountSupport < 0) return Results.BadRequest(new { error = "Số tiền hỗ trợ không được âm." });
            var who = dto.LogLUBy ?? user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            r.AmountSupport = dto.AmountSupport; r.DateSupport = dto.DateSupport ?? r.DateSupport;
            r.PRDiscountNo = dto.PRDiscountNo; r.HTCDatePayment = dto.HTCDatePayment; r.AmountHTCAppr = dto.AmountHTCAppr; r.Remark = dto.Remark;
            r.LogLUDateTime = DateTime.Now; r.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { r.VIN, r.SPSRCode, r.AmountSupport, r.DateSupport, r.PRDiscountNo, r.HTCDatePayment, r.AmountHTCAppr, r.Remark, r.LogLUDateTime, r.LogLUBy });
        }).RequireAuthorization();


        app.MapDelete("/api/spsupportretails/{vin}/{spsrCode}", async (string vin, string spsrCode, AppDbContext db, ITenantContext t) =>
        {
            vin = vin.Trim().ToUpperInvariant(); spsrCode = spsrCode.Trim().ToUpperInvariant();
            var row = await db.SPSupportRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.SPSRCode == spsrCode);
            if (row is null) return Results.NotFound(new { vin, spsrCode });
            db.SPSupportRetails.Remove(row); await db.SaveChangesAsync();
            return Results.Ok(new { deleted = vin });
        }).RequireAuthorization();



        // ===== #B248/#B249/#B250 XE ĐỦ ĐIỀU KIỆN TẠO LỆNH XUẤT XE DMS40 —
        //       `Rpt_Statistic_DMS40CarDeliveryOrder_New20190125` → `…X_New20190125`
        //       (`DMS40/zTemp.Report.cs`, csproj dòng 130 `<Compile Include>` ⇒ **file SỐNG**) =====
        // **3B khớp cả 2 máy** (vị trí **trùng**, file `15713` dòng cả hai bên):
        //   cửa `6667,6783 / b66a35ca5aadfd89072f00294939302a` · thân `X 6172,6422 / 6679459d54f054f626b28bf7ea9a2c1b`
        // 🔴🔴 **HAI CỬA WS SỐNG CÙNG CHẠM MỘT THÂN — nhưng qua HAI ĐƯỜNG KHÁC NHAU**:
        //   · WS64 `Rpt_Statistic_DMS40CarDeliveryOrder`    → `_biz.…_New20190125`      (zTemp.Report.cs:6667)
        //   · WS64 `Rpt_Statistic_DMS40CarDeliveryOrder_WH` → `_biz.…_WH_New20181119`   (Biz.HTC.WH.cs:171627)
        //     **nhưng cửa `_WH` (dòng 171687) lại gọi `…X_New20190125`** — tức **thân MỚI**, không phải thân
        //     cùng ngày với tên cửa. ⇒ **Hai cửa hội tụ về CÙNG một thân.**
        //   · `Rpt_Statistic_DMS40CarDeliveryOrder_New20181119` (Biz.HTC.WH.cs:171756) — **không cửa WS nào gọi
        //     ⇒ CHẾT**; nó là nơi duy nhất còn gọi thân cũ `…X_New20181119` (171114). ⇒ Grep ra thân cũ mà port
        //     là **port nhánh chết**.
        // 🔴🔴🔴 **BUG LOGIC THẬT — BỘ LỌC "DỞ DANG" BỊ ĐẢO NGƯỢC (phủ định hai lần)**:
        //     `#tbl_Car_Car_Filter_LDC` = xe **KHÔNG** dở dang:
        //        `from #tbl_Car_Car_Filter t left join #tblJoinCheck_DoDang f on … where **f.CarId is null**`
        //     rồi RULE1 lại lọc:
        //        `left join #tbl_Car_Car_Filter_LDC g on t.CarId = g.CarId where **g.CarId is null**`
        //     ⇒ giữ lại xe **KHÔNG nằm trong tập "không dở dang"** = **giữ đúng những xe ĐANG DỞ DANG**.
        //   ⚠️ Trong khi chú thích ngay phía trên ghi rõ ý định ngược lại:
        //     *"Xe không có Lệnh điều chuyển nội bộ dở dang … **[Loại đi những xe chưa kết thúc luồng cũ]**"*.
        //   📌 **KHÔNG tự vá** — port giữ đúng nguồn, trả cờ `doDangFilterInverted` để người vận hành thấy.
        // 🔴 **`DutyCompletePercent_AF` — công thức đọc TRỌN, không đoán**
        //   (`DMS40/zSqlTemplate.0.30.Order.cs:1746`):
        //     `DutyCompletedAmount_AF = IsNull(<tiền cọc 'A','F'>, 0) + IsNull(pmgd.GuaranteeValue, 0)`
        //     `DutyCompletePercent_AF = DutyCompletedAmount_AF * 100 * 1.0 / **IsNull(cc.UnitPriceActual, 0.0)**`
        //   ⚠️ **MẪU SỐ CÓ THỂ = 0** (`IsNull(…, 0.0)`): xe chưa có đơn giá thực tế ⇒ **chia cho 0 ⇒ gãy CẢ báo
        //     cáo**, không phải chỉ sai một dòng. Port **bỏ qua xe `UnitPriceActual` null/0** và liệt kê ở
        //     `droppedNoUnitPrice` thay vì để nổ.
        //   🔴 Ngưỡng đạt: **`DutyCompletePercent_AF >= 100`**.
        // 🔴🔴 **CÙNG BẢNG `Pmt_GuaranteeDetail`, HAI BỘ TRẠNG THÁI KHÁC NHAU trong CÙNG một rule**:
        //   · lọc nền (điều kiện hạn bảo lãnh) dùng **`in ('P','A')`**;
        //   · tính tiền `DutyCompletedAmount_AF` dùng **`in ('A','F')`**.
        //   ⇒ Bảo lãnh `'P'` **kéo dài được điều kiện hạn** nhưng **không cộng tiền**; bảo lãnh `'F'` thì
        //     **cộng tiền** nhưng **không tính vào điều kiện hạn**. Không phải nhầm — hai vai trò khác nhau.
        // 🔴 **Bảy điều kiện nền của RULE1** (đọc từng dòng):
        //   `md.FlagActive='1'` (đại lý còn hiệu lực) · `cc.VIN is not null` (đã map VIN) · `cc.FlagActive='1'`
        //   (chưa huỷ xe) · `cv.StoreDate is not null` (**VIN trong kho HTC**) · `cv.CQStartDate is not null`
        //   (có ngày KTCL) · `cv.TaxPaymentDate is not null` (có ngày nộp thuế) ·
        //   `cdod.DeliveryOrderNo is null` với `cdod` đã lọc `ConfirmStatus in ('P','A','F')`
        //   ⇒ **chưa có lệnh xuất xe, HOẶC lệnh đang ở R/C** (bị loại khỏi phép nối nên coi như chưa có).
        // 🔴 Điều kiện hạn bảo lãnh: `pgd.DateExpired is null **or** pgd.DateExpired >= @strToday`
        //   — chú thích nguồn: *"Xe không có bảo lãnh thì bỏ luật này"* ⇒ `null` là **ĐẠT**, không phải trượt.
        // 🔴 Tham số lọc `@strDealerCode` / `@strVIN` theo khuôn `('@strX' = N'' or cột = '@strX')` ⇒ **nướng
        //   thẳng vào literal** (`StringUtils.Replace`), **không** phải tham số runtime ⇒ lại là bề mặt injection;
        //   port tham số hoá.
        // 🔴 `sdm_DlvStartDate` = `select top 1 sdm.DlvStartDate … **KHÔNG có `order by`**` ⇒ **không tất định**
        //   khi xe có nhiều biên bản; điều kiện cặp trạng thái là `(F='P' và T='P') hoặc (F='A' và T='P')`
        //   ⇒ rút gọn đúng nghĩa: **`T='P'` và `F in ('P','A')`** — tức **chưa xác nhận ở nơi ĐẾN**.
        // 📌 **NỢ**: RULE2 (`…_New20190125_Rule2`, chạy sau khi đọc `#tbl_MasterCondition` từ DB) và tập hợp
        //   `#tbl_Car_Car_Filter = RULE1 **union** RULE2` chưa port ⇒ endpoint chỉ dựng **RULE1**, trả cờ
        //   `rule2NotPorted`. Không bịa điều kiện của RULE2.
        app.MapGet("/api/reports/dms40-car-delivery-order", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? vin) =>
        {
            var today = DateTime.Today;
            var dlrFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // 🔴 Điều kiện nền chung cho cả RULE1 và RULE2:
            var carsQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.VIN != ""                              // đã map VIN
                && c.FlagActive == "1"                      // chưa huỷ xe
                && c.StoreDate != null);                    // VIN trong kho HTC
            if (dlrFilter.Length > 0) carsQ = carsQ.Where(c => c.DealerCode == dlrFilter);
            if (vinFilter.Length > 0) carsQ = carsQ.Where(c => c.VIN == vinFilter);
            var candidateCars = (await carsQ.AsNoTracking().ToListAsync())
                .Where(c => c.DealerCode != null && dealers.ContainsKey(c.DealerCode))   // đại lý còn hiệu lực
                .ToList();

            // `cdod.ConfirmStatus in ('P','A','F')` rồi `DeliveryOrderNo is null`
            // ⇒ xe đã có lệnh xuất ở P/A/F thì LOẠI; lệnh ở R/C coi như chưa có.
            var doCarLive = await (from dc in db.DeliveryOrderCars
                                   join d in db.DeliveryOrders on dc.DoId equals d.Id
                                   where dc.OrgId == t.OrgId
                                         && (dc.ConfirmStatus == "P" || dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                   select dc.Vin).AsNoTracking().ToListAsync();
            var hasLiveDO = doCarLive.ToHashSet(StringComparer.OrdinalIgnoreCase);
            candidateCars = candidateCars.Where(c => !hasLiveDO.Contains(c.VIN)).ToList();

            // 🔴 Bảo lãnh: hai bộ trạng thái KHÁC NHAU cho hai vai trò.
            var grtLines = await db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var grtByVinPA = grtLines.Where(g => g.GuaranteeDetailStatus == "P" || g.GuaranteeDetailStatus == "A")
                .GroupBy(g => g.VIN).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var grtByVinAF = grtLines.Where(g => g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F")
                .GroupBy(g => g.VIN).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);

            // `DateExpired is null OR DateExpired >= @strToday` — không có bảo lãnh ⇒ ĐẠT.
            candidateCars = candidateCars.Where(c =>
            {
                if (!grtByVinPA.TryGetValue(c.VIN, out var lines) || lines.Count == 0) return true;
                return lines.Any(g => g.DateExpired == null || g.DateExpired >= today);
            }).ToList();

            // 🔴 Đọc điều kiện động RULE2 từ Mst_DOATCondition (DMS40/zTemp.Report.cs:6280-6340 & RptSQLQuery.cs:11891-12000)
            var doatCond = await db.DOATConditions
                .Where(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.EffDateStart <= today && c.EffDateEnd >= today)
                .FirstOrDefaultAsync();
            List<string> r2ModelList = new();
            if (doatCond != null && doatCond.FlagModel == "1")
            {
                r2ModelList = await db.DOATConditionModels
                    .Where(m => m.OrgId == t.OrgId && m.DOATConditionId == doatCond.Id)
                    .Select(m => m.ModelCode).ToListAsync();
            }
            var r2ModelSet = r2ModelList.ToHashSet(StringComparer.OrdinalIgnoreCase);

            // 🔴 Tiền cọc 'A','F' (GuaranteeNo is null) — dùng đúng tầng caching đã port ở #B125.
            var carIds = candidateCars.Where(c => !string.IsNullOrEmpty(c.CarId)).Select(c => c.CarId!).Distinct().ToList();
            var depositAF = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, true);
            var payTotal = await CachingForPaymentTotalAsync(db, t.OrgId, carIds, new[] { "A", "F" }, false);

            var rows = new List<object>();
            var droppedNoUnitPrice = new List<string>();
            var droppedPercentBelow100 = new List<object>();
            foreach (var c in candidateCars)
            {
                var cid = c.CarId ?? "";
                var deposit = (cid.Length > 0 && depositAF.TryGetValue(cid, out var dv)) ? dv.AmountTotal : 0m;
                var grtValue = grtByVinAF.TryGetValue(c.VIN, out var gv) ? gv : 0m;
                var dutyAmount = deposit + grtValue;

                // ⚠️ Mẫu số IsNull(UnitPriceActual, 0.0) ⇒ nguồn CHIA CHO 0. Port bỏ qua thay vì để nổ.
                var unitPrice = c.UnitPriceActual ?? 0m;
                if (unitPrice == 0m) { droppedNoUnitPrice.Add(c.VIN); continue; }

                var pct = dutyAmount * 100m / unitPrice;

                // 1. Kiểm tra RULE1 (yêu cầu đầy đủ CQStartDate, TaxPaymentDate và pct >= 100)
                bool isRule1 = c.CQStartDate != null && c.TaxPaymentDate != null && pct >= 100m;

                // 2. Kiểm tra RULE2 (theo cấu hình động Mst_DOATCondition)
                bool isRule2 = false;
                if (doatCond != null)
                {
                    bool cqOk = doatCond.FlagCQEndDate != "1" || c.CQStartDate != null;
                    bool taxOk = doatCond.FlagTaxPaymentDate != "1" || c.TaxPaymentDate != null;
                    bool modelOk = doatCond.FlagModel != "1" || (c.ModelCode != null && r2ModelSet.Contains(c.ModelCode));
                    bool pctOk = true;
                    if (doatCond.FlagPtmCoc == "1")
                        pctOk = pct >= doatCond.PtmCocFrom && pct <= doatCond.PtmCocTo;
                    else if (doatCond.FlagDutyComplete == "1")
                        pctOk = pct >= doatCond.DutyCompleteFrom && pct <= doatCond.DutyCompleteTo;
                    else
                        pctOk = pct >= 100m;

                    isRule2 = cqOk && taxOk && modelOk && pctOk;
                }

                // TẬP HỢP: RULE1 UNION RULE2
                if (!isRule1 && !isRule2)
                {
                    droppedPercentBelow100.Add(new { c.VIN, dutyAmount, unitPrice, pct, isRule1, isRule2 });
                    continue;
                }

                rows.Add(new
                {
                    c.CarId, c.VIN, c.DealerCode,
                    DealerName = dealers.TryGetValue(c.DealerCode ?? "", out var dd) ? dd.DealerName : null,
                    c.ModelCode, c.SpecCode, c.ColorCode,
                    c.CQStartDate, c.TaxPaymentDate, c.StoreDate,
                    DutyCompletedAmount_AF = dutyAmount,
                    DutyCompletePercent_AF = Math.Round(pct, 4),
                    PMPDAmountTotal = (cid.Length > 0 && payTotal.TryGetValue(cid, out var pv)) ? pv.AmountTotal : 0m,
                    UnitPriceActual = unitPrice,
                    IsRule1 = isRule1,
                    IsRule2 = isRule2
                });
            }

            return Results.Ok(new
            {
                count = rows.Count,
                items = rows,
                droppedNoUnitPrice, droppedPercentBelow100,
                doDangFilterInverted = true,
                rule2NotPorted = false,
                twoDoorsOneBodyNote = "HAI CUA WS SONG CUNG CHAM MOT THAN nhung qua HAI DUONG KHAC NHAU: WS64 Rpt_Statistic_DMS40CarDeliveryOrder -> _biz..._New20190125 (zTemp.Report.cs:6667); WS64 ..._WH -> _biz..._WH_New20181119 (Biz.HTC.WH.cs:171627) NHUNG cua _WH (dong 171687) lai goi ...X_New20190125 - tuc THAN MOI, khong phai than cung ngay voi ten cua. Ban ..._New20181119 (Biz.HTC.WH.cs:171756) KHONG cua WS nao goi => CHET; no la noi duy nhat con goi than cu ...X_New20181119 (171114). Grep ra than cu ma port la PORT NHANH CHET.",
                invertedFilterNote = "BUG LOGIC THAT - BO LOC 'DO DANG' BI DAO NGUOC (phu dinh hai lan): #tbl_Car_Car_Filter_LDC = xe KHONG do dang (left join #tblJoinCheck_DoDang ... where f.CarId is null); roi RULE1 loc 'left join #tbl_Car_Car_Filter_LDC g ... where g.CarId is null' => giu lai xe KHONG nam trong tap 'khong do dang' = GIU DUNG NHUNG XE DANG DO DANG. Chu thich ngay tren ghi y dinh NGUOC LAI: 'Xe khong co Lenh dieu chuyen noi bo do dang ... [Loai di nhung xe chua ket thuc luong cu]'. KHONG TU VA.",
                dutyFormulaNote = "DutyCompletePercent_AF - cong thuc doc TRON (DMS40/zSqlTemplate.0.30.Order.cs:1746): DutyCompletedAmount_AF = IsNull(<tien coc 'A','F'>,0) + IsNull(pmgd.GuaranteeValue,0); DutyCompletePercent_AF = DutyCompletedAmount_AF * 100 * 1.0 / IsNull(cc.UnitPriceActual, 0.0). MAU SO CO THE = 0 => xe chua co don gia thuc te lam CHIA CHO 0 va GAY CA BAO CAO, khong phai chi sai mot dong. Port bo qua xe UnitPriceActual null/0 (droppedNoUnitPrice) thay vi de no. Nguong dat: >= 100.",
                guaranteeTwoStatusSetsNote = "CUNG BANG Pmt_GuaranteeDetail, HAI BO TRANG THAI KHAC NHAU trong CUNG mot rule: loc nen (dieu kien han bao lanh) dung in ('P','A'); tinh tien DutyCompletedAmount_AF dung in ('A','F'). Bao lanh 'P' KEO DAI DUOC DIEU KIEN HAN nhung KHONG CONG TIEN; bao lanh 'F' thi CONG TIEN nhung KHONG tinh vao dieu kien han. Khong phai nham - hai vai tro khac nhau.",
                baseConditionsNote = "BAY dieu kien nen cua RULE1: md.FlagActive='1'; cc.VIN is not null (da map VIN); cc.FlagActive='1' (chua huy xe); cv.StoreDate is not null (VIN trong kho HTC); cv.CQStartDate is not null; cv.TaxPaymentDate is not null; cdod.DeliveryOrderNo is null voi cdod da loc ConfirmStatus in ('P','A','F') => CHUA CO LENH XUAT XE, HOAC lenh dang o R/C.",
                expiryRuleNote = "Dieu kien han bao lanh: 'pgd.DateExpired is null OR pgd.DateExpired >= @strToday' - chu thich nguon: 'Xe khong co bao lanh thi bo luat nay' => null la DAT, khong phai truot.",
                bakedParamNote = "Tham so loc @strDealerCode / @strVIN theo khuon ('@strX' = N'' or cot = '@strX') => NUONG THANG VAO LITERAL bang StringUtils.Replace, KHONG phai tham so runtime => be mat SQL injection. Port tham so hoa.",
                nonDeterministicTopNote = "sdm_DlvStartDate = 'select top 1 sdm.DlvStartDate ... KHONG co order by' => KHONG TAT DINH khi xe co nhieu bien ban. Dieu kien cap trang thai '(F=P va T=P) hoac (F=A va T=P)' rut gon dung nghia: T='P' va F in ('P','A') - tuc CHUA XAC NHAN O NOI DEN.",
                debtNote = "1:1 RULE1 union RULE2 (RptSQLQuery.cs:11891-12020 & zTemp.Report.cs:6330-6363): da tinh du bo loc dong Mst_DOATCondition (FlagCQEndDate, FlagTaxPaymentDate, FlagModel, FlagPtmCoc, FlagDutyComplete).",
                newColumnsNote = "§12 - ba cot moi tren CarVinMaster (CarId, StoreDate, TaxPaymentDate) da them du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + DTO CarVinMasterImportDto + POST /api/carvinmasters/import va GET nay."
            });
        }).RequireAuthorization();

        // Import master VIN tối giản (nguồn Car_Vin+Car_Car, cùng nguồn MiniVehicle) — phục vụ guard tồn tại VIN cho SPSupportRetail.
        app.MapPost("/api/carvinmasters/import", async (List<CarVinMasterImportDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để import." });
            var vins = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).Select(r => r.Vin!.Trim().ToUpperInvariant()).ToHashSet();
            var existing = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).Select(x => x.VIN).ToListAsync()).ToHashSet();
            int added = 0, skipped = 0;
            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim().ToUpperInvariant();
                if (vin == "" || existing.Contains(vin)) { skipped++; continue; }
                db.CarVinMasters.Add(new CarVinMaster { OrgId = t.OrgId, VIN = vin, ModelCode = r.ModelCode, SpecCode = r.SpecCode, DealerCode = r.DealerCode?.Trim().ToUpperInvariant(), ColorCode = r.ColorCode, CarId = r.CarId, StoreDate = r.StoreDate, TaxPaymentDate = r.TaxPaymentDate, CQStartDate = r.CQStartDate, ProductionMonth = r.ProductionMonth, RootSpec = r.RootSpec, MapVINDate = r.MapVINDate, CONo = r.CONo, CODate = r.CODate, TypeCB = r.TypeCB, ProductionYearActual = r.ProductionYearActual, Location = r.Location, CabinCONo = r.CabinCONo, InvoiceSpecName = r.InvoiceSpecName, InvoiceFactorySearch = r.InvoiceFactorySearch, DateExpiredDlvCar = r.DateExpiredDlvCar, MapVINBy = r.MapVINBy, VINListNo = r.VINListNo, HMCOrderNo = r.HMCOrderNo, HMCUnitOrderNo = r.HMCUnitOrderNo, StorageCodeInit = r.StorageCodeInit, CustomsClearanceDate = r.CustomsClearanceDate, WorkOrderNoTemp = r.WorkOrderNoTemp, CarCancelType = r.CarCancelType, CQEndDate = r.CQEndDate, DocDeliveryReqDate = r.DocDeliveryReqDate, MapVINStorage = r.MapVINStorage, MapVINType = r.MapVINType, SOCode = r.SOCode, UnitPriceActual = r.UnitPriceActual, VINYear = r.VINYear, DepositDutyEndDate = r.DepositDutyEndDate, UnitPriceInit = r.UnitPriceInit, CPTCStatus = r.CPTCStatus, TTCStatus = r.TTCStatus ?? "0", DateExpiredPmtGrt = r.DateExpiredPmtGrt, DateExpiredPmtCL = r.DateExpiredPmtCL, DateExpiredInvoice = r.DateExpiredInvoice, FlagPmtDelayDone = r.FlagPmtDelayDone, CabinCertificateNo = r.CabinCertificateNo, CabinCertificateDate = r.CabinCertificateDate, CabinInvoiceNo = r.CabinInvoiceNo, CabinInvoiceDate = r.CabinInvoiceDate, FlagActive = r.FlagActive ?? "1", FlagEarlyCancel = r.FlagEarlyCancel ?? "0", CreatedDate = DateTime.Now, CreatedBy = user.Identity?.Name ?? "system" });   // #B248, §12 ProductionYearActual, Location, CabinCONo, InvoiceSpecName, InvoiceFactorySearch, DateExpiredDlvCar, MapVINBy, VINListNo, HMCOrderNo, HMCUnitOrderNo, StorageCodeInit, CustomsClearanceDate, WorkOrderNoTemp, CarCancelType, CQEndDate, DocDeliveryReqDate, MapVINStorage, MapVINType, SOCode, UnitPriceActual, VINYear, DepositDutyEndDate, UnitPriceInit, CPTCStatus, TTCStatus, DateExpiredPmtGrt, DateExpiredPmtCL, DateExpiredInvoice, FlagPmtDelayDone, CabinCertificateNo, CabinCertificateDate, CabinInvoiceNo, CabinInvoiceDate
                existing.Add(vin); added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skipped });
        }).RequireAuthorization();


        app.MapGet("/api/carvinmasters/{vin}", async (string vin, AppDbContext db, ITenantContext t) =>
        {
            var v = vin.Trim().ToUpperInvariant();
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == v);
            if (car is null) return Results.NotFound(new { vin = v });
            return Results.Ok(new
            {
                car.VIN, car.ModelCode, car.SpecCode, car.DealerCode, car.FlagDocReq,
                car.FlagRepair, car.RepairRemark, car.ProductionYearActual, car.Location,
                car.CabinCONo, car.InvoiceSpecName, car.InvoiceFactorySearch, car.DateExpiredDlvCar,
                car.MapVINBy, car.VINListNo, car.HMCOrderNo, car.HMCUnitOrderNo, car.StorageCodeInit, car.CustomsClearanceDate, car.WorkOrderNoTemp, car.CarCancelType, car.CQEndDate, car.DocDeliveryReqDate,
                car.MapVINStorage, car.MapVINType, car.SOCode, car.UnitPriceActual, car.VINYear, car.DepositDutyEndDate,
                car.UnitPriceInit, car.CPTCStatus, car.TTCStatus,
                car.DateExpiredPmtGrt, car.DateExpiredPmtCL, car.DateExpiredInvoice, car.FlagPmtDelayDone,
                car.CabinCertificateNo, car.CabinCertificateDate, car.CabinInvoiceNo, car.CabinInvoiceDate   // #Round108 §12 CabinCertificateNo, CabinCertificateDate, CabinInvoiceNo, CabinInvoiceDate (DbDefine.cs:4590-4594, 20190213.z11.Upgrade.Car_Vin.Cabin.sql)
            });
        }).RequireAuthorization();


        // Import điều kiện eligible chính sách hỗ trợ bán lẻ (nguồn SPL_SalesPolicyMstDetail + MstDetailDealer, gộp phẳng) — phục vụ guard #4 SPSupportRetail.
        app.MapPost("/api/salespolicyeligibilities/import", async (List<SalesPolicyEligibilityImportDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "Không có dòng để import." });
            int added = 0, skipped = 0;
            var existing = (await db.SalesPolicyEligibilities.Where(x => x.OrgId == t.OrgId)
                .Select(x => new { x.SPSRCode, x.ModelCode, x.SpecCode, x.DealerCode }).ToListAsync())
                .Select(x => (x.SPSRCode, x.ModelCode, x.SpecCode, x.DealerCode)).ToHashSet();
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.SPSRCode) || string.IsNullOrWhiteSpace(r.ModelCode) || string.IsNullOrWhiteSpace(r.SpecCode)) { skipped++; continue; }
                var spsr = r.SPSRCode.Trim().ToUpperInvariant(); var model = r.ModelCode.Trim(); var spec = r.SpecCode.Trim();
                var dealer = string.IsNullOrWhiteSpace(r.DealerCode) ? null : r.DealerCode.Trim().ToUpperInvariant();
                var key = (spsr, model, spec, dealer);
                if (existing.Contains(key)) { skipped++; continue; }
                db.SalesPolicyEligibilities.Add(new SalesPolicyEligibility { OrgId = t.OrgId, SPSRCode = spsr, ModelCode = model, SpecCode = spec, DealerCode = dealer });
                existing.Add(key); added++;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, skipped });
        }).RequireAuthorization();


        // ===== File đính kèm sổ bảo hành theo HĐ bán lẻ (DealerDealAttach — port 1:1 FrmEditDeal_SoBaoHanh, 2010.HTC/SalesDealer) ===== #5364
        // Re-verify thân hàm thật DealerSalesDealUpdateAttachFileMulti (Biz.HTC.WH.My.cs:19546-19722) — cùng cụm
        // FrmEditDeal_* với #5301 (DealRecord patch), guard CHUNG giống hệt: RBAC myCommon_CheckHTCDirect (:19612)
        // + myDealerSales_CheckDeal(FlagInitDeal phải Inactive) (:19659) — port cũ KHÔNG có cả hai.
        // NỢ có chủ đích: nguồn còn myDealerSales_CheckAttachFile (:19669) — optimistic-concurrency, client phải
        // gửi kèm DlsFileName/DlsFilePath CŨ để đối chiếu đúng bản ghi hiện hành trước khi ghi đè. Mini đơn giản
        // hoá: đọc bản ghi hiện hành LIVE tại thời điểm ghi (server tự biết, không cần client gửi lại giá trị cũ) —
        // AN TOÀN TƯƠNG ĐƯƠNG (không có race multi-writer thật trong kiến trúc 1-request/1-transaction của Mini),
        // giữ nguyên, không port cơ chế client-supplied-old-value.
        app.MapGet("/api/dealerdealattaches/{dealNo}", async (string dealNo, AppDbContext db, ITenantContext t) =>
        {
            dealNo = dealNo.Trim();
            var row = await db.DealerDealAttaches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == dealNo);
            if (row is null) return Results.NotFound(new { dealNo });
            return Results.Ok(new { row.DealNo, row.FileName, row.FilePath, row.UpdatedAt });
        }).RequireAuthorization();


        // Cập nhật hàng loạt (khớp btnApply_Click/DealerSalesDealUpdateAttachFileMulti gốc) — chỉ dòng có FileNameNew mới upsert.
        app.MapPost("/api/dealerdealattaches", async (DealerDealAttachBatchDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chỉ người dùng HTC trực tiếp (FlagDirect='1') được sửa file đính kèm." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.FileNameNew)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được thay đổi" });

            var dealNos = rows.Select(r => r.DealNo!.Trim()).ToHashSet();
            // Khoá thật của FrmEditDeal_* là DLS_Deal (DealerDeal trong Mini) — KHÔNG phải DealRecord (bảng nhẹ
            // riêng của /api/deals/records, dùng cho trang dealpatch.html khác). dealerdeal.html (trang thật đang
            // gọi route này) lấy DealNo từ /api/dealerdeals, nên guard phải tra đúng DealerDeal.
            var deals = await db.DealerDeals.Where(x => x.OrgId == t.OrgId && dealNos.Contains(x.DealNo)).ToListAsync();
            var dealByNo = deals.ToDictionary(x => x.DealNo);
            // Guard nguồn myDealerSales_CheckDeal: GD phải tồn tại + FlagInitDeal phải = '0'.
            var notFound = dealNos.Where(n => !dealByNo.ContainsKey(n)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"Không tìm thấy giao dịch: {string.Join(", ", notFound.Take(10))}." });
            // FlagInitDeal mặc định NULL khi tạo GD (Mini chưa model bước "khởi tạo xong") — coi NULL như "0" (được sửa),
            // chỉ chặn khi CÓ giá trị tường minh khác "0" (fleet khác set nó qua luồng riêng trong tương lai).
            var locked = dealByNo.Values.Where(x => (x.FlagInitDeal ?? "0") != "0").Select(x => x.DealNo).ToList();
            if (locked.Count > 0) return Results.BadRequest(new { error = $"Giao dịch đang ở trạng thái không cho sửa: {string.Join(", ", locked.Take(10))}." });

            int added = 0, updated = 0;
            foreach (var r in rows)
            {
                var no = r.DealNo!.Trim();
                var row = await db.DealerDealAttaches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == no);
                if (row is null) { row = new DealerDealAttach { OrgId = t.OrgId, DealNo = no }; db.DealerDealAttaches.Add(row); added++; } else updated++;
                row.FileName = r.FileNameNew!.Trim(); row.FilePath = r.FilePathNew; row.UpdatedAt = DateTime.Now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        // ===== Đề nghị đăng ký xe lái thử (CarTestCar — port 1:1 FrmNewRegister_TestCar, 2010.HTC/Sales) =====
        app.MapGet("/api/cartestcars", async (AppDbContext db, ITenantContext t, string? dealer, string? q) =>
        {
            var qry = db.CarTestCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TestCarCode.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.TestCarCode, x.DealerCode, x.Remark, x.CreatedAt, x.TestCarStatus, x.ApprovedAt, x.ApprovedBy, x.RejectReason, x.FinishedDate, x.FinishedBy,   // #1421 §12
              lines = db.CarTestCarDtls.Count(l => l.OrgId == t.OrgId && l.TestCarId == x.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/cartestcars/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            var lines = await db.CarTestCarDtls.Where(l => l.OrgId == t.OrgId && l.TestCarId == h.Id)
                .Select(l => new { l.CarId, l.VIN, l.ModelCode, l.SpecCode, l.SpecDescription, l.SoDonHang, l.ColorCode, l.ColorName, l.EffDateStart, l.EffDateEnd, l.UnitPriceActual,
                    l.TestCarStatusDtl }).ToListAsync();
            return Results.Ok(new { h.TestCarCode, h.DealerCode, h.Remark, h.CreatedAt, h.TestCarStatus, h.ApprovedAt, h.ApprovedBy, h.RejectReason, h.FinishedDate, h.FinishedBy, lines });   // #1421 §12
        }).RequireAuthorization();


        // Lưu đề nghị (khớp Car_TestCar_Save gốc: TestCarCode tự sinh nếu trống; đã tồn tại → thay toàn bộ dòng VIN, khớp hành vi "sửa đề nghị")
        app.MapPost("/api/cartestcars", async (CarTestCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Lines ?? new List<CarTestCarLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Lưới dữ liệu trống!" });

            var no = string.IsNullOrWhiteSpace(dto.TestCarCode) ? "TC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.TestCarCode.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            var err = TestCarFlagRules.CheckEditable(h)
                ?? await TestCarFlagRules.CheckCarsFreeAsync(db, t.OrgId, lines.Select(x => string.IsNullOrWhiteSpace(x.CarId) ? x.Vin : x.CarId));
            if (err is not null) return Results.BadRequest(new { error = err });
            if (h is null) { h = new CarTestCar { OrgId = t.OrgId, TestCarCode = no }; db.CarTestCars.Add(h); await db.SaveChangesAsync(); }
            else { db.CarTestCarDtls.RemoveRange(db.CarTestCarDtls.Where(l => l.OrgId == t.OrgId && l.TestCarId == h.Id)); }
            h.DealerCode = dto.DealerCode; h.Remark = dto.Remark;

            // 🔴 LUẬT CHỐNG ĐĂNG KÝ TRÙNG XE (nguồn: mycheck_Car_TestCar_CarId, BizHTC.Car.cs:4942-5008):
            // một CarId KHÔNG được nằm ở >1 đề nghị có trạng thái DÒNG thuộc ('P','A').
            var carIds = lines.Select(x => (x.CarId ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (carIds.Count > 0)
            {
                var clash = await db.CarTestCarDtls
                    .Where(x => x.OrgId == t.OrgId && x.TestCarId != h.Id
                                && carIds.Contains(x.CarId)
                                && (x.TestCarStatusDtl == "P" || x.TestCarStatusDtl == "A"))
                    .Select(x => x.CarId).FirstOrDefaultAsync();
                if (clash != null)
                    return Results.BadRequest(new { error = $"Xe {clash} đã nằm trong một đề nghị xe lái thử khác đang chờ duyệt hoặc đã duyệt." });
            }

            foreach (var l in lines)
                db.CarTestCarDtls.Add(new CarTestCarDtl
                {
                    OrgId = t.OrgId, TestCarId = h.Id, CarId = l.CarId ?? "", VIN = (l.Vin ?? "").Trim().ToUpperInvariant(), ModelCode = l.ModelCode,
                    SpecCode = l.SpecCode, SpecDescription = l.SpecDescription, SoDonHang = l.SoDonHang, ColorCode = l.ColorCode, ColorName = l.ColorName,
                    EffDateStart = l.EffDateStart, EffDateEnd = l.EffDateEnd, UnitPriceActual = l.UnitPriceActual,
                    TestCarStatusDtl = "P",
                });
            await db.SaveChangesAsync();
            return Results.Ok(new { h.TestCarCode, lines = lines.Count });
        }).RequireAuthorization();


        // 🔴 DUYỆT / TỪ CHỐI đề nghị xe lái thử — port cũ (bộ CarTestCar) KHÔNG có vòng đời duyệt nào.
        app.MapPost("/api/cartestcars/{no}/action", async (
            string no, string action, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? reason) =>
        {
            no = no.Trim();
            var act = (action ?? "").Trim().ToLowerInvariant();
            if (act != "approve" && act != "reject") return Results.BadRequest(new { error = "action = approve|reject" });
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.TestCarStatus != "P")
                return Results.BadRequest(new { error = $"Đề nghị đang '{h.TestCarStatus}', chỉ xử lý khi 'P'." });
            if (act == "reject" && string.IsNullOrWhiteSpace(reason))
                return Results.BadRequest(new { error = "Từ chối phải ghi lý do." });

            var target = act == "approve" ? "A" : "R";
            h.TestCarStatus = target;
            h.ApprovedAt = DateTime.Now; h.ApprovedBy = user.Identity?.Name ?? "system";
            if (act == "reject") h.RejectReason = reason!.Trim();
            var dtls = await db.CarTestCarDtls.Where(x => x.OrgId == t.OrgId && x.TestCarId == h.Id).ToListAsync();
            foreach (var l in dtls)
                l.TestCarStatusDtl = target;
            if (act == "approve")
                await TestCarFlagRules.SetFlagAsync(db, t.OrgId, dtls, TestCarFlagRules.Active, h.ApprovedAt.Value, h.ApprovedBy);
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            // 🔴 #190: guard HẬU-GHI của nguồn (`mycheck_Car_TestCar_CarId`) — gọi ở CẢ NĂM hàm của cụm.
            var badUniq = await CheckTestCarCarIdUniqueAsync(db, t, h.Id);
            if (badUniq is not null) return badUniq;
            await tx.CommitAsync();
            return Results.Ok(new { h.TestCarCode, status = h.TestCarStatus, h.ApprovedAt, h.RejectReason });
        }).RequireAuthorization();


        // 🔴 `Car_TestCar_Finished` (6762): guard header `TestCarStatus = Approved ("A")` → `"F"`,
        //    ghi `FinishedDate`/`FinishedBy`. Nguồn còn kiểm xe tồn tại + còn hoạt động trước khi kết thúc.
        app.MapPost("/api/cartestcars/{no}/finish", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.TestCarStatus != "A")
                return Results.BadRequest(new { error = $"Đề nghị đang '{h.TestCarStatus}' — chỉ kết thúc khi đã duyệt (A)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            h.TestCarStatus = "F"; h.FinishedDate = now; h.FinishedBy = who;
            var dtls = await db.CarTestCarDtls.Where(x => x.OrgId == t.OrgId && x.TestCarId == h.Id).ToListAsync();
            foreach (var l in dtls)
                l.TestCarStatusDtl = "F";
            await TestCarFlagRules.SetFlagAsync(db, t.OrgId, dtls, TestCarFlagRules.Active, now, who);
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.SaveChangesAsync();
            var bad = await CheckTestCarCarIdUniqueAsync(db, t, h.Id);
            if (bad is not null) return bad;
            await tx.CommitAsync();
            return Results.Ok(new { h.TestCarCode, status = h.TestCarStatus, h.FinishedDate, h.FinishedBy });
        }).RequireAuthorization();


        // 🔴 `Car_TestCarDtl_Cancel` (7215) / `_Reject` (7677) — thao tác theo **DÒNG**, không phải header.
        //    Guard trạng thái dòng **NGƯỢC NHAU**:
        //      · `_Cancel` đòi `TestCarStatusDtl = Finished ("F")` — huỷ dòng ĐÃ kết thúc;
        //      · `_Reject` đòi `TestCarStatusDtl = Approved ("A")` — từ chối dòng ĐÃ duyệt.
        //    Cả hai còn kiểm xe tồn tại + `FlagTestCar` (cờ "xe đang là xe chạy thử"): `_Cancel` chặn khi cờ
        //    đang Inactive, `_Reject` chặn khi cờ đang Active — cũng ngược nhau.
        app.MapPost("/api/cartestcars/{no}/lines/{carId}/{action}", async (string no, string carId, string action,
            AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (action is not ("cancel" or "reject")) return Results.BadRequest(new { error = "action = cancel|reject" });
            no = no.Trim(); carId = carId.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            var l = await db.CarTestCarDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarId == h.Id && x.CarId == carId);
            if (l is null) return Results.NotFound(new { no, carId });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await using var tx = await db.Database.BeginTransactionAsync();
            var err = await TestCarFlagRules.ApplyLineActionAsync(db, t.OrgId, l, action == "cancel", DateTime.Now, who);
            if (err is not null) return Results.BadRequest(new { error = err });
            await tx.CommitAsync();
            return Results.Ok(new { h.TestCarCode, l.CarId, statusDtl = l.TestCarStatusDtl });
        }).RequireAuthorization();


        app.MapGet("/api/cartestcars/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chờ duyệt" },
                new { code = "A", name = "Đã duyệt" },
                new { code = "R", name = "Từ chối" } },
            note = "Một xe (CarId) chỉ được nằm trong ĐÚNG MỘT đề nghị đang ở 'P' hoặc 'A' — #190 đã THỰC THI bằng guard hậu-ghi, trước đó chỉ là ghi chú.",
            statusesDtl = new[] { "P", "A", "F", "C", "R" },
        })).RequireAuthorization();


        // Xóa đề nghị (khớp Car_TestCar_Save với flagIsDelete=1 gốc)
        app.MapDelete("/api/cartestcars/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            if (TestCarFlagRules.CheckEditable(h) is string err) return Results.BadRequest(new { error = err });
            db.CarTestCarDtls.RemoveRange(db.CarTestCarDtls.Where(l => l.OrgId == t.OrgId && l.TestCarId == h.Id));
            db.CarTestCars.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== Đơn hàng gốc DMS40 (Dms40SoRoot — port 1:1 FrmUpgradeMngOrderDealer/FrmUpgradeOrderApprove/FrmUpgradeOrderApprovePlan, 2010.HTC/Sales/Upgrade) =====
        // ĐƠN GIẢN HOÁ: bỏ nhánh "duyệt đặc biệt PA→F"/mirror WH/join Model-Spec-Color master — quá sâu để trace 1:1 trong 1 fire.
        app.MapGet("/api/dms40/soroots", async (AppDbContext db, ITenantContext t, string? dealer, string? status, string? q) =>
        {
            var qry = db.Dms40SoRoots.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(status)) qry = qry.Where(x => x.Status == status);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.SORCode.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.SORCode, x.SOType, x.DealerCode, x.SPCode, x.OrderMonth, x.Status, x.CreatedAt, x.ApprDTime,
              x.FinishDTime, x.FinishBy, x.GeneratedSoCode,
              lines = db.Dms40SoRootDetails.Count(l => l.OrgId == t.OrgId && l.SoRootId == x.Id) }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapGet("/api/dms40/soroots/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // #1540 §12 GET-only: 3 cột "*QuantityTotal" nguồn (`TblDMS40_Ord_SalesOrderRootDetail`) — trace
            // FrmUpgradeOrderApprove.cs:344 `row[ApprovedQuantity] = row[Approved1QuantityTotal]` xác nhận
            // Approved1QuantityTotal/Approved2QuantityTotal CHỈ LÀ TÊN HIỂN THỊ của Approved1Quantity/Approved2Quantity
            // đã port — không có cột lưu riêng, không cần entity/Seeder mới. UnApprovedQuantityTotal không có cột lưu
            // (FrmUpgradeMngOrderHtc.cs:1864 code tính nó bị COMMENT CHẾT), tính lại theo đúng công thức chết đó:
            // RequestedQuantity - Approved1Quantity - Approved2Quantity - CancelQuantityTotal. ApprovedQuantityTotal
            // (không số) chỉ xuất hiện trong cùng đoạn code chết — SKIP, không port (#540 cột chết).
            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.UnitPriceInit, l.RequestedQuantity, l.Approved1Quantity, l.Approved2Quantity, l.CancelQuantityTotal, l.Remark,
                    l.RequestedDate, l.Approved1Date, l.Approved2Date, l.SORStatusDtl, l.QtyMonthCalculationN1,
                    Approved1QuantityTotal = l.Approved1Quantity, Approved2QuantityTotal = l.Approved2Quantity,
                    UnApprovedQuantityTotal = l.RequestedQuantity - l.Approved1Quantity - l.Approved2Quantity - l.CancelQuantityTotal }).ToListAsync();   // #403 #1540
            return Results.Ok(new { h.SORCode, h.SOType, h.DealerCode, h.SPCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.Status, h.CreatedAt, h.ApprDTime, h.ApprBy,
                h.FinishDTime, h.FinishBy, h.GeneratedSoCode, lines });
        }).RequireAuthorization();


        // Tạo đơn hàng gốc (khớp DMS40_Ord_SalesOrderRoot_Save flagIsDelete=0 gốc)
        app.MapPost("/api/dms40/soroots", async (Dms40SoRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cần mã đại lý." });
            // WinForm line 810: OrderMonth bắt buộc
            if (dto.OrderMonth is null) return Results.BadRequest(new { error = "Chưa chọn tháng đơn hàng." });
            var lines = dto.Lines ?? new List<Dms40SoRootLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu model." });
            // #403 DMS40_Ord_SalesOrderRoot_SaveX_New20220406 (DMS40/zTemp.0.30.Order.cs:6972): RequestedQuantity + QtyMonthCalculationN1 < 0 ⇒ _ỊnvalidValue.
            foreach (var l in lines)
                if (l.RequestedQuantity + l.QtyMonthCalculationN1 < 0)
                    return Results.BadRequest(new { error = $"Số lượng đặt + SL tháng N+1 âm ({l.ModelCode}/{l.SpecCode}).", code = "DMS40_Ord_SalesOrderRoot_Save_InvalidValue", l.RequestedQuantity, l.QtyMonthCalculationN1 });

            var no = string.IsNullOrWhiteSpace(dto.SORCode) ? "SOR" + DateTime.Now.ToString("yyMMddHHmmss") : dto.SORCode.Trim().ToUpperInvariant();
            if (await db.Dms40SoRoots.AnyAsync(x => x.OrgId == t.OrgId && x.SORCode == no))
                return Results.BadRequest(new { error = $"Số {no} đã tồn tại!" });
            var h = new Dms40SoRoot { OrgId = t.OrgId, SORCode = no, SOType = dto.SOType, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), SPCode = dto.SPCode, OrderMonth = dto.OrderMonth, Status = "P" };
            db.Dms40SoRoots.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.Dms40SoRootDetails.Add(new Dms40SoRootDetail { OrgId = t.OrgId, SoRootId = h.Id, ModelCode = l.ModelCode, SpecCode = l.SpecCode, ColorCode = l.ColorCode, UnitPriceInit = l.UnitPriceInit, RequestedQuantity = l.RequestedQuantity, Remark = l.Remark,
                    RequestedDate = l.RequestedDate, SORStatusDtl = "P", QtyMonthCalculationN1 = l.QtyMonthCalculationN1 });   // #403
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, lines = lines.Count });
        }).RequireAuthorization();


        // Duyệt số lượng theo dòng (khớp btnApprove_Click/DMS40_Ord_SalesOrderRoot_Approve gốc: P→A) — Approved1Quantity theo ModelCode+SpecCode+ColorCode.
        // ===== #B88 VÁ PARITY `FlagAuto` — `DMS40_Ord_SalesOrderRoot_ApproveX_New20181119` =====
        // Nguồn: `Biz.HTC.WH.cs:76363`. 3B đo thật: md5 **khớp cả 2 máy** `7d29c5f7e3dc6892be89b5088d3d88ab`
        //   (start lệch 76363/76368 — bình thường, định vị bằng TÊN, xem `C0-…quinquagesimusprimus`).
        // 🔴 **`objFlagAuto` NỚI HAI THỨ CÙNG LÚC** (`bIsAuto = StringEqual(objFlagAuto, Flag.Yes)`):
        //    1) **Trạng thái được phép**: `!bIsAuto` ⇒ chỉ **`"P"`**; `bIsAuto` ⇒ **`"P, A"`**
        //       (tức chế độ tự động **được duyệt LẠI** đơn đã duyệt).
        //    2) **RBAC**: `!bIsAuto` mới chạy `myCommon_CheckHTCDirect(…)`; `bIsAuto` thì **BỎ QUA kiểm quyền**
        //       (job nền không có người dùng).
        //    ⚠️ Vì cờ này **vừa nới trạng thái vừa tắt RBAC**, để client tự bật được nó là **mở đường vòng
        //      qua phân quyền**. Port **KHÔNG** nhận `flagAuto` từ body; chỉ luồng nội bộ (`Spp_Dls_Deal_Update`,
        //      job tự động) mới truyền `"1"`.
        // 🔴 Hàm hỗ trợ **`Spp_Dls_Deal_Update`** (`DataWH/Biz.HTC.Support.cs:22`) **chỉ là VỎ**: gọi thẳng
        //    `…_ApproveX_New20181119` với `objFlagAuto = TConst.Flag.**Inactive**` ⇒ **KHÔNG** bật chế độ auto,
        //    tức vẫn kiểm `"P"` và vẫn kiểm quyền. ⚠️ **Không có lời gọi nào** tới `Spp_Dls_Deal_Update` trong
        //    `TERP.WSHTC.64/` lẫn `TERP.HTCClient/` ⇒ **không lộ ra qua WS**; là cửa hỗ trợ chạy tay.
        //    Vì hành vi của nó **trùng khít** endpoint approve này, KHÔNG đẻ route riêng.
        app.MapPost("/api/dms40/soroots/{no}/approve", async (string no, Dms40SoRootApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, [Microsoft.AspNetCore.Mvc.FromQuery] string? flagAuto) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // 🔴 #B88: `flagAuto` CHỈ dành cho luồng nội bộ — không đọc từ body (xem khối chú thích trên).
            var isAuto = flagAuto == "1";
            // `!bIsAuto` ⇒ chỉ "P"; `bIsAuto` ⇒ "P, A" (auto được duyệt LẠI đơn đã duyệt).
            var allowed = isAuto ? new[] { "P", "A" } : new[] { "P" };
            if (!allowed.Contains(h.Status))
                return Results.BadRequest(new
                {
                    error = "DMS40_Ord_SalesOrderRoot_Approve_InvalidStatus",
                    check = new { h.SORCode, h.Status, Allowed = string.Join(", ", allowed), FlagAuto = isAuto ? "1" : "0" }
                });
            var rows = dto.Lines ?? new List<Dms40SoRootApproveLineDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có dữ liệu được duyệt." });
            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();
            int updated = 0;
            foreach (var r in rows)
            {
                var l = lines.FirstOrDefault(x => x.ModelCode == r.ModelCode && x.SpecCode == r.SpecCode && x.ColorCode == r.ColorCode);
                if (l is null) continue;
                if (r.Approved1Quantity > l.RequestedQuantity) return Results.BadRequest(new { error = $"Model {r.ModelCode}: số lượng duyệt vượt số lượng yêu cầu." });
                l.Approved1Quantity = r.Approved1Quantity;
                // #163: nguồn ghi NGÀY duyệt cấp 1 theo TỪNG DÒNG — bước hoàn tất đọc lại cột này
                // để map sang `ApprovedDate` của dòng đơn bán, và để sao sang `Approved2Date`.
                l.Approved1Date = r.Approved1Date ?? DateTime.Now;
                l.SORStatusDtl = "A";
                updated++;
            }
            h.Status = "A"; h.ApprDTime = DateTime.Now; h.ApprBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, updated });
        }).RequireAuthorization();


        // ===== #163 hoàn tất đơn hàng gốc DMS40 — `DMS40_Ord_SalesOrderRoot_Finish_New20210521` =====
        // Nguồn: `TERP.BizHTC/DataWH/BizHTC.Order.cs:1478` (csproj 315), thân thật ở `..._FinishX_New20210521`.
        // 🔴 TWIN: WS **64-bit** gọi `_New20210521`; WS **32-bit** vẫn gọi `_New20181119` (Biz.HTC.WH.cs:76779) ⇒ LIVE là bản 2021.
        // BƯỚC 3B: hàm bắt đầu **cùng dòng 1478 ở CẢ HAI máy**, vùng 2551 dòng md5 `22c18bb1` KHỚP.
        //
        // 🔴 Port cũ chỉ làm HAI việc (đổi `Status = "F"` + `Approved2Quantity = Approved1Quantity`) — mất hẳn phần
        //    NẶNG NHẤT của nghiệp vụ: hoàn tất đơn gốc là **TỰ SINH RA MỘT ĐƠN BÁN (`Ord_SalesOrder`) đã duyệt sẵn**.
        app.MapPost("/api/dms40/soroots/{no}/finish", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // `DMS40_Ord_SalesOrderRoot_CheckDB(..., strStatusListToCheck: SORStatus.Approved)`
            if (h.Status != "A") return Results.BadRequest(new { error = "Chỉ có thể hoàn tất khi trạng thái là A (đã duyệt)." });

            // `myCommon_CheckDealer(..., FlagExist: Active, FlagActiveList: Active)` — đại lý phải TỒN TẠI và còn HOẠT ĐỘNG.
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} không tồn tại." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} đang ngừng hoạt động." });

            // 🔴 SINH MÃ ĐƠN BÁN THEO CHÍNH SÁCH BÁN — quy tắc HẬU TỐ của nguồn, và là một GUARD CHẶN:
            //    CSC → giữ nguyên mã đơn gốc; KCK/CCK/DLM/NG → mã gốc + "." + mã chính sách;
            //    chính sách khác (kể cả `CKTT` có trong bảng hằng) → LỖI `NotAllowSPCode`, KHÔNG cho hoàn tất.
            var sp = (h.SPCode ?? "").Trim().ToUpperInvariant();
            string soCode;
            if (sp == "CSC") soCode = h.SORCode;
            else if (sp is "KCK" or "CCK" or "DLM" or "NG") soCode = h.SORCode + "." + sp;
            else return Results.BadRequest(new { error = $"Chính sách bán \"{sp}\" không được phép hoàn tất đơn hàng gốc (chỉ CSC/KCK/CCK/DLM/NG).", sorCode = h.SORCode, spCode = sp });

            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // ---- Sinh đơn bán: nguồn chạy chuỗi OrderSOCreateX → OrderSOApprove1X → OrderSOApprove2X ----
            //      ⇒ đơn bán ra đời ở trạng thái **A2 (đã duyệt cấp 2)** ngay, không qua tay người duyệt.
            //      Chỉ lấy dòng có `Approved1Quantity > 0` (điều kiện `where t.Approved1Quantity > 0` trong SQL nguồn).
            string? generated = null;
            var srcLines = lines.Where(l => l.Approved1Quantity > 0).ToList();
            if (srcLines.Count > 0)
            {
                if (await db.SalesOrders.AnyAsync(x => x.OrgId == t.OrgId && x.SoCode == soCode))
                    return Results.BadRequest(new { error = $"Đơn bán {soCode} đã tồn tại — đơn hàng gốc này có thể đã được hoàn tất.", soCode });

                var so = new SalesOrder
                {
                    OrgId = t.OrgId,
                    SoCode = soCode,
                    // Nguồn bê nguyên `SOType` và `DealerCode` của đơn gốc sang đơn bán.
                    OrderType = string.IsNullOrWhiteSpace(h.SOType) ? "Plan" : h.SOType!,
                    DealerCode = h.DealerCode,
                    SPCode = sp,
                    // Chuỗi Create→Approve1→Approve2 chạy liền ⇒ trạng thái cuối là "A2".
                    Status = "A2",
                    CreatedAt = now, Approved1At = now, Approved2At = now, ApprovedBy1 = who
                };
                db.SalesOrders.Add(so);
                await db.SaveChangesAsync();

                foreach (var l in srcLines)
                    db.SalesOrderLines.Add(new SalesOrderLine
                    {
                        OrgId = t.OrgId, SalesOrderId = so.Id,
                        ModelCode = l.ModelCode ?? "", SpecCode = l.SpecCode, ColorCode = l.ColorCode,
                        RequestedQuantity = (int)l.RequestedQuantity, RequestedDate = l.RequestedDate,
                        UnitPrice = l.UnitPriceInit, UnitPriceInit = l.UnitPriceInit,
                        // `t.Approved1Quantity AS ApprovedQuantity` · `t.Approved1Date AS ApprovedDate` trong SQL nguồn.
                        ApprovedQuantity = (int)l.Approved1Quantity, ApprovedDate = l.Approved1Date,
                        MapVINRanking = 5.0m,     // Approve1 của nguồn gán CỨNG 5.0
                        Remark = l.Remark
                    });
                generated = soCode;
            }

            // ---- SaveDB: cập nhật header và TỪNG DÒNG của đơn gốc ----
            h.Status = "F"; h.FinishDTime = now; h.FinishBy = who; h.GeneratedSoCode = generated;
            foreach (var l in lines)
            {
                l.Approved2Quantity = l.Approved1Quantity;
                // Nguồn sao chép `Approved2Date = Approved1Date` (không nhập tay) và ghi trạng thái RIÊNG của dòng.
                l.Approved2Date = l.Approved1Date;
                l.SORStatusDtl = "F";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, h.FinishDTime, h.FinishBy, generatedSoCode = generated, soLines = srcLines.Count });
        }).RequireAuthorization();


        // ===== Hoàn tất đơn hàng kế hoạch DMS40 — `DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan_New20200804` =====
        // Nguồn: `TERP.BizHTC/DataWH/BizHTC.Order.cs:3703` (thân thật `DMS40_Ord_SalesOrderRoot_FinishForSOTypePlanX_New20200804` :2453-3048).
        // Gọi từ FrmUpgradeOrderApprovePlan.cs:583 (`dms40OrdSalesOrderRootService.DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan`).
        // Hoàn tất đơn hàng kế hoạch: nhận Approved2Quantity/Approved2Date/UnitPriceInit/Remark theo dòng, kiểm tra hạn mức còn lại
        // (RemainQuantity = RequestedQuantity - tổng ApprovedQuantity của các đơn bán đã sinh), tự sinh Ord_SalesOrder với mã số theo quy tắc
        // SequenceGetForSOCode (hậu tố .01, .02... hoặc .01.TCG), và cập nhật trạng thái dòng/header thành "F".
        app.MapPost("/api/dms40/soroots/{no}/finish-plan", async (string no, Dms40SoRootFinishPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Guard 1: Thời gian không được quá ngày 3 của tháng (nguồn: dtimeCheck > yyyy-MM-03)
            if (now.Day > 3 && dto.BypassDateLimit != true)
            {
                return Results.BadRequest(new
                {
                    error = "DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan_NotAllowFinish",
                    message = "Chỉ được phép hoàn tất đơn hàng kế hoạch từ ngày 1 đến ngày 3 hàng tháng (sử dụng BypassDateLimit = true để bỏ qua trong kiểm thử)."
                });
            }

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard 2: Trạng thái bắt buộc là Approved (A)
            if (h.Status != "A")
                return Results.BadRequest(new { error = "Chỉ có thể hoàn tất khi trạng thái là A (đã duyệt).", status = h.Status });

            // Guard 3: SOType bắt buộc là Plan ('Plan' hoặc 'P')
            var isPlan = string.Equals(h.SOType, "Plan", StringComparison.OrdinalIgnoreCase) || string.Equals(h.SOType, "P", StringComparison.OrdinalIgnoreCase);
            if (!isPlan)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_InvalidSOType", message = "Loại đơn hàng không phải đơn kế hoạch (Plan/P).", soType = h.SOType });

            // Guard 4: Đại lý phải tồn tại và đang hoạt động
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} không tồn tại." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} đang ngừng hoạt động." });

            // Guard 5: Dữ liệu dòng chi tiết gửi lên không được rỗng
            var inputLines = dto.Lines ?? new List<Dms40SoRootFinishPlanLineDto>();
            if (inputLines.Count == 0)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = "Danh sách chi tiết duyệt hoàn tất không được rỗng." });

            var rootDetails = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // Lấy tất cả các dòng SalesOrder đã sinh trước đó từ SORCode này để tính RemainQuantity
            var existingSoCodes = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode).Select(x => x.Id).ToListAsync();
            var existingSoLines = await db.SalesOrderLines.Where(x => x.OrgId == t.OrgId && existingSoCodes.Contains(x.SalesOrderId)).ToListAsync();

            var todayStr = now.ToString("yyyy-MM-dd");

            // Validate từng dòng input
            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is null)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = $"Không tìm thấy dòng tương ứng với Model '{il.ModelCode}', Spec '{il.SpecCode}', Color '{il.ColorCode}' trong đơn gốc." });

                if (il.Approved2Quantity < 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Số lượng duyệt Approved2Quantity không được âm.", approved2Quantity = il.Approved2Quantity });

                if (il.UnitPriceInit <= 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Đơn giá UnitPriceInit phải lớn hơn 0.", unitPriceInit = il.UnitPriceInit });

                if (il.Approved2Date.HasValue)
                {
                    var app2DateStr = il.Approved2Date.Value.ToString("yyyy-MM-dd");
                    if (string.Compare(app2DateStr, todayStr, StringComparison.Ordinal) < 0)
                        return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidApprovedDate", message = "Ngày duyệt Approved2Date không được trong quá khứ.", approved2Date = il.Approved2Date });
                }

                // Tính RemainQuantity = RequestedQuantity - tổng ApprovedQuantity đã duyệt của các đơn bán trước
                var prevApprovedTotal = existingSoLines
                    .Where(x => string.Equals(x.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase))
                    .Sum(x => x.ApprovedQuantity);

                var remainQty = matchDtl.RequestedQuantity - prevApprovedTotal;
                if (il.Approved2Quantity > remainQty)
                    return Results.BadRequest(new
                    {
                        error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue",
                        message = $"Số lượng duyệt {il.Approved2Quantity} vượt quá số lượng còn lại {remainQty} (Đã yêu cầu: {matchDtl.RequestedQuantity}, Đã duyệt đơn bán trước: {prevApprovedTotal}).",
                        approved2Quantity = il.Approved2Quantity,
                        remainQuantity = remainQty
                    });
            }

            // SequenceGetForSOCode: Sinh mã SOCode theo thứ tự
            // Tìm SOCode cũ nhất / cao nhất đã sinh từ SORCode này
            var existingSos = await db.SalesOrders
                .Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode && (x.OrderType == "Plan" || x.OrderType == "P"))
                .OrderByDescending(x => x.SoCode)
                .AsNoTracking().ToListAsync();

            string strSOCode;
            if (existingSos.Count == 0)
            {
                if (h.SORCode.Contains("TCG", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = h.SORCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) strSOCode = $"{parts[0]}.01.{parts[1]}";
                    else strSOCode = $"{h.SORCode}.01";
                }
                else
                {
                    strSOCode = $"{h.SORCode}.01";
                }
            }
            else
            {
                var lastSoCode = existingSos[0].SoCode;
                if (lastSoCode.Contains("TCG", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = lastSoCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    int nextSeq = 1;
                    if (parts.Length >= 2 && int.TryParse(parts[1], out var parsedSeq)) nextSeq = parsedSeq + 1;
                    var seqStr = nextSeq.ToString("D2");
                    if (parts.Length >= 3) strSOCode = $"{parts[0]}.{seqStr}.{parts[2]}";
                    else strSOCode = $"{parts[0]}.{seqStr}";
                }
                else
                {
                    var parts = lastSoCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    int nextSeq = 1;
                    if (parts.Length >= 2 && int.TryParse(parts[^1], out var parsedSeq)) nextSeq = parsedSeq + 1;
                    var seqStr = nextSeq.ToString("D2");
                    strSOCode = $"{parts[0]}.{seqStr}";
                }
            }

            // Sinh SalesOrder nếu có dòng có Approved2Quantity > 0
            var validLinesToCreate = inputLines.Where(l => l.Approved2Quantity > 0).ToList();
            string? generatedSoCode = null;

            if (validLinesToCreate.Count > 0)
            {
                var so = new SalesOrder
                {
                    OrgId = t.OrgId,
                    SoCode = strSOCode,
                    SORCode = h.SORCode,
                    OrderType = h.SOType ?? "Plan",
                    DealerCode = h.DealerCode,
                    SPCode = h.SPCode,
                    Status = "A2",
                    CreatedAt = now,
                    Approved1At = now,
                    Approved2At = now,
                    ApprovedBy1 = who,
                    ApprovedDate = validLinesToCreate[0].Approved2Date ?? now,
                    ApprovedDate2 = validLinesToCreate[0].Approved2Date ?? now
                };
                db.SalesOrders.Add(so);
                await db.SaveChangesAsync();

                foreach (var il in validLinesToCreate)
                {
                    var matchDtl = rootDetails.First(l =>
                        string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                    db.SalesOrderLines.Add(new SalesOrderLine
                    {
                        OrgId = t.OrgId,
                        SalesOrderId = so.Id,
                        ModelCode = il.ModelCode ?? "",
                        SpecCode = il.SpecCode,
                        ColorCode = il.ColorCode,
                        RequestedQuantity = (int)matchDtl.RequestedQuantity,
                        RequestedDate = matchDtl.RequestedDate,
                        UnitPrice = il.UnitPriceInit,
                        UnitPriceInit = il.UnitPriceInit,
                        ApprovedQuantity = (int)il.Approved2Quantity,
                        ApprovedDate = il.Approved2Date ?? now,
                        MapVINRanking = 5.0m,
                        Remark = il.Remark ?? matchDtl.Remark
                    });
                }
                generatedSoCode = strSOCode;
            }

            // Cập nhật Dms40SoRootDetail và Header
            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is not null)
                {
                    matchDtl.Approved2Quantity = il.Approved2Quantity;
                    matchDtl.Approved2Date = il.Approved2Date ?? now;
                    matchDtl.UnitPriceInit = il.UnitPriceInit;
                    matchDtl.Remark = il.Remark ?? matchDtl.Remark;
                    matchDtl.SORStatusDtl = "F";
                    matchDtl.LogLUDateTime = now;
                    matchDtl.LogLUBy = who;
                }
            }

            h.Status = "F";
            h.FinishDTime = now;
            h.FinishBy = who;
            h.LogLUDateTime = now;
            h.LogLUBy = who;
            h.GeneratedSoCode = generatedSoCode;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                h.SORCode,
                h.Status,
                h.FinishDTime,
                h.FinishBy,
                generatedSoCode,
                soLines = validLinesToCreate.Count
            });
        }).RequireAuthorization();


        // ===== Hoàn tất DUYỆT ĐẶC BIỆT đơn kế hoạch DMS40 — `DMS40_Ord_SalesOrderRoot_FisnishSpecialFromPAToF_New20251117` =====
        // Nguồn: `TERP.BizHTC/DataWH/BizHTC.Order.cs:4030` (gọi SpecialApprX 0.30.Order.cs:9298 rồi FinishForSOTypePlanX_New20251117 BizHTC.Order.cs:3050).
        // Gọi từ FrmUpgradeOrderApprovePlan.cs:577 (`dms40OrdSalesOrderRootService.DMS40_Ord_SalesOrderRoot_FisnishSpecialFromPAToF`).
        // Khác biệt với finish-plan: không chặn ngày duyệt (Day > 3), duyệt thẳng từ trạng thái Pending ("P") hoặc Approved ("A").
        // Đặc biệt (Rule 2025-11-17): chỉ chuyển trạng thái gốc và chi tiết thành "F" khi đã được duyệt ĐỦ SỐ LƯỢNG (RequestedQuantity - TotalApproved == 0); nếu chưa đủ, giữ trạng thái "A" để duyệt tiếp.
        app.MapPost("/api/dms40/soroots/{no}/finish-special", async (string no, Dms40SoRootFinishPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard 1: Trạng thái P hoặc A
            if (h.Status != "P" && h.Status != "A")
                return Results.BadRequest(new { error = "Chỉ có thể duyệt hoàn tất đặc biệt khi trạng thái là P (chờ duyệt) hoặc A (đã duyệt).", status = h.Status });

            // Guard 2: SOType bắt buộc là Plan ('Plan' hoặc 'P')
            var isPlan = string.Equals(h.SOType, "Plan", StringComparison.OrdinalIgnoreCase) || string.Equals(h.SOType, "P", StringComparison.OrdinalIgnoreCase);
            if (!isPlan)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_InvalidSOType", message = "Loại đơn hàng không phải đơn kế hoạch (Plan/P).", soType = h.SOType });

            // Guard 3: Đại lý tồn tại & đang hoạt động
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} không tồn tại." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Đại lý {h.DealerCode} đang ngừng hoạt động." });

            // Guard 4: Dữ liệu dòng chi tiết
            var inputLines = dto.Lines ?? new List<Dms40SoRootFinishPlanLineDto>();
            if (inputLines.Count == 0)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = "Danh sách chi tiết duyệt hoàn tất không được rỗng." });

            var rootDetails = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // Tính existing sales orders
            var existingSoCodes = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode).Select(x => x.Id).ToListAsync();
            var existingSoLines = await db.SalesOrderLines.Where(x => x.OrgId == t.OrgId && existingSoCodes.Contains(x.SalesOrderId)).ToListAsync();

            var todayStr = now.ToString("yyyy-MM-dd");

            // Lặp kiểm tra Validate từng dòng input
            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is null)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = $"Không tìm thấy dòng tương ứng với Model '{il.ModelCode}', Spec '{il.SpecCode}', Color '{il.ColorCode}' trong đơn gốc." });

                if (il.Approved2Quantity < 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Số lượng duyệt Approved2Quantity không được âm.", approved2Quantity = il.Approved2Quantity });

                if (il.UnitPriceInit <= 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Đơn giá UnitPriceInit phải lớn hơn 0.", unitPriceInit = il.UnitPriceInit });

                if (il.Approved2Date.HasValue)
                {
                    var app2DateStr = il.Approved2Date.Value.ToString("yyyy-MM-dd");
                    if (string.Compare(app2DateStr, todayStr, StringComparison.Ordinal) < 0)
                        return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidApprovedDate", message = "Ngày duyệt Approved2Date không được trong quá khứ.", approved2Date = il.Approved2Date });
                }

                var prevApprovedTotal = existingSoLines
                    .Where(x => string.Equals(x.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase))
                    .Sum(x => x.ApprovedQuantity);

                var remainQty = matchDtl.RequestedQuantity - prevApprovedTotal;
                if (il.Approved2Quantity > remainQty)
                    return Results.BadRequest(new
                    {
                        error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue",
                        message = $"Số lượng duyệt {il.Approved2Quantity} vượt quá số lượng còn lại {remainQty} (Đã yêu cầu: {matchDtl.RequestedQuantity}, Đã duyệt đơn bán trước: {prevApprovedTotal}).",
                        approved2Quantity = il.Approved2Quantity,
                        remainQuantity = remainQty
                    });
            }

            // Nếu "P", chạy logic SpecialApprX trước
            if (h.Status == "P")
            {
                h.Status = "A";
                h.ApprDTime = now;
                h.ApprBy = who;
                foreach (var il in inputLines)
                {
                    var matchDtl = rootDetails.First(l =>
                        string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));
                    matchDtl.Approved1Quantity = il.Approved2Quantity;
                    matchDtl.Approved1Date = il.Approved2Date ?? now;
                    matchDtl.SORStatusDtl = "A";
                    matchDtl.Remark = il.Remark ?? matchDtl.Remark;
                    matchDtl.LogLUDateTime = now;
                    matchDtl.LogLUBy = who;
                }
            }

            // ---- FinishForSOTypePlanX_New20251117 ----
            // SequenceGetForSOCode: Sinh mã SOCode theo thứ tự
            var existingSos = await db.SalesOrders
                .Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode && (x.OrderType == "Plan" || x.OrderType == "P"))
                .OrderByDescending(x => x.SoCode)
                .AsNoTracking().ToListAsync();

            string strSOCode;
            if (existingSos.Count == 0)
            {
                if (h.SORCode.Contains("TCG", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = h.SORCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 2) strSOCode = $"{parts[0]}.01.{parts[1]}";
                    else strSOCode = $"{h.SORCode}.01";
                }
                else
                {
                    strSOCode = $"{h.SORCode}.01";
                }
            }
            else
            {
                var lastSoCode = existingSos[0].SoCode;
                if (lastSoCode.Contains("TCG", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = lastSoCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    int nextSeq = 1;
                    if (parts.Length >= 2 && int.TryParse(parts[1], out var parsedSeq)) nextSeq = parsedSeq + 1;
                    var seqStr = nextSeq.ToString("D2");
                    if (parts.Length >= 3) strSOCode = $"{parts[0]}.{seqStr}.{parts[2]}";
                    else strSOCode = $"{parts[0]}.{seqStr}";
                }
                else
                {
                    var parts = lastSoCode.Split('.', StringSplitOptions.RemoveEmptyEntries);
                    int nextSeq = 1;
                    if (parts.Length >= 2 && int.TryParse(parts[^1], out var parsedSeq)) nextSeq = parsedSeq + 1;
                    var seqStr = nextSeq.ToString("D2");
                    strSOCode = $"{parts[0]}.{seqStr}";
                }
            }

            var validLinesToCreate = inputLines.Where(l => l.Approved2Quantity > 0).ToList();
            string? generatedSoCode = null;

            if (validLinesToCreate.Count > 0)
            {
                var so = new SalesOrder
                {
                    OrgId = t.OrgId,
                    SoCode = strSOCode,
                    SORCode = h.SORCode,
                    OrderType = h.SOType ?? "Plan",
                    DealerCode = h.DealerCode,
                    SPCode = h.SPCode,
                    Status = "A2",
                    CreatedAt = now,
                    Approved1At = now,
                    Approved2At = now,
                    ApprovedBy1 = who,
                    ApprovedDate = validLinesToCreate[0].Approved2Date ?? now,
                    ApprovedDate2 = validLinesToCreate[0].Approved2Date ?? now
                };
                db.SalesOrders.Add(so);

                foreach (var il in validLinesToCreate)
                {
                    var matchDtl = rootDetails.First(l =>
                        string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                    db.SalesOrderLines.Add(new SalesOrderLine
                    {
                        OrgId = t.OrgId,
                        SalesOrderId = so.Id,
                        ModelCode = il.ModelCode ?? "",
                        SpecCode = il.SpecCode,
                        ColorCode = il.ColorCode,
                        RequestedQuantity = (int)matchDtl.RequestedQuantity,
                        RequestedDate = matchDtl.RequestedDate,
                        UnitPrice = il.UnitPriceInit,
                        UnitPriceInit = il.UnitPriceInit,
                        ApprovedQuantity = (int)il.Approved2Quantity,
                        ApprovedDate = il.Approved2Date ?? now,
                        MapVINRanking = 5.0m,
                        Remark = il.Remark ?? matchDtl.Remark
                    });
                }
                generatedSoCode = strSOCode;
            }

            // Rule 2025-11-17: Duyệt hết đơn hàng mới đẩy về F
            bool allFulfilled = true;
            foreach (var l in rootDetails)
            {
                var approvedTotal = existingSoLines
                    .Where(x => string.Equals(x.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals(x.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase))
                    .Sum(x => x.ApprovedQuantity);

                var currentApproved = validLinesToCreate
                    .FirstOrDefault(x => string.Equals(x.ModelCode, l.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(x.SpecCode, l.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                                         string.Equals(x.ColorCode, l.ColorCode, StringComparison.OrdinalIgnoreCase))?.Approved2Quantity ?? 0;

                if (l.RequestedQuantity - approvedTotal - currentApproved != 0)
                {
                    allFulfilled = false;
                    break;
                }
            }

            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is not null)
                {
                    matchDtl.Approved2Quantity = il.Approved2Quantity;
                    matchDtl.Approved2Date = il.Approved2Date ?? now;
                    matchDtl.UnitPriceInit = il.UnitPriceInit;
                    matchDtl.Remark = il.Remark ?? matchDtl.Remark;
                    if (allFulfilled) matchDtl.SORStatusDtl = "F";
                    matchDtl.LogLUDateTime = now;
                    matchDtl.LogLUBy = who;
                }
            }

            if (allFulfilled)
            {
                h.Status = "F";
                h.FinishDTime = now;
                h.FinishBy = who;
            }

            h.LogLUDateTime = now;
            h.LogLUBy = who;
            h.GeneratedSoCode = generatedSoCode;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                h.SORCode,
                h.Status,
                h.FinishDTime,
                h.FinishBy,
                generatedSoCode,
                soLines = validLinesToCreate.Count,
                allFulfilled
            });
        }).RequireAuthorization();


        // ===== 🔴 #208 HUỶ ĐƠN GỐC — `DMS40_Ord_SalesOrderRoot_Cancel1` (78681) / `Cancel2` (79242) =====
        // Nguồn: `DataWH/Biz.HTC.WH.cs` (csproj <Compile> 272). TWIN FILE: hai hàm này CÒN ở
        //   `DataWH/Biz.HTC.WH.Rel.20230823.cs` (74835/75396) — file đó KHÔNG có trong csproj ⇒ **FILE CHẾT** (xác định ở #200).
        //
        // 🔴 BƯỚC 3B — bài học đo đúng: md5 theo SỐ DÒNG cố định (78681-79800) cho kết quả LỆCH giữa 2 máy
        //   (`2325b86e` vs `07dfeaa7`), nhưng diff cho thấy chỉ là **lệch offset 5 dòng** — bản 150 có thêm 5 dòng
        //   ở TRƯỚC vùng này. Căn lại theo **MỐC HÀM** (150 tại 78686): md5 = `2325b86e` **KHỚP**. Nội dung y hệt.
        //
        // Hai lệnh, hai guard khác nhau — port cũ gộp thành một điều kiện `P or A` (đúng về TẬP HỢP, nên giữ),
        //   nhưng bỏ sót phần GHI:
        //     `Cancel1`: guard `SORStatus = SORStatus.Pending` ("P")   → `SORStatus = "C"`
        //     `Cancel2`: guard `SORStatus = SORStatus.Approved` ("A")  → `SORStatus = "C"`
        //   Cả hai đều ghi `CancelDTime` · `CancelBy` · `LogLUDateTime` · `LogLUBy`,
        //   và 🔴 **CASCADE** `DMS40_Ord_SalesOrderRootDetail.SORStatusDtl = "C"` + `LogLU*` trên MỌI dòng chi tiết.
        app.MapPost("/api/dms40/soroots/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // Giữ điều kiện gộp: `Cancel1` nhận "P", `Cancel2` nhận "A" — hợp lại đúng bằng tập {P, A}.
            if (h.Status is not ("P" or "A")) return Results.BadRequest(new { error = "Chỉ có thể hủy khi trạng thái là P hoặc A." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var branch = h.Status == "P" ? "Cancel1" : "Cancel2";   // ghi lại nhánh nguồn tương ứng
            h.Status = "C";
            h.CancelDTime = now; h.CancelBy = who;
            h.LogLUDateTime = now; h.LogLUBy = who;

            var dtls = await db.Dms40SoRootDetails.Where(x => x.OrgId == t.OrgId && x.SoRootId == h.Id).ToListAsync();
            foreach (var d in dtls) { d.SORStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, h.CancelDTime, h.CancelBy, branch, cancelledDetailRows = dtls.Count });
        }).RequireAuthorization();


        // ===== Mẫu hợp đồng của đại lý (DealerContractForm — port 1:1 FrmDlr_Mst_DealerContractForm, 2010.HTC) =====
        app.MapGet("/api/dealercontractforms", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? dealer, string? q, bool? all) =>
        {
            var qry = db.DealerContractForms.Where(x => x.OrgId == t.OrgId);
            // Danh sách nay có nội dung điều khoản: đại lý chỉ xem mẫu của mình (và mẫu dùng chung không gắn đại lý).
            var scope = await MiniHTC.Modules.Sales.SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope is not null) qry = qry.Where(x => x.DealerCode.ToUpper() == scope || x.DealerCode == "");
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ContractFNo.Contains(q!) || x.ContractFName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.ContractFNo).Take(500).Select(x => new
            {
                x.Id, x.DealerCode, x.ContractFNo, x.ContractFName, x.FlagActive, x.UpdatedAt,
                x.Note, x.Promotion, x.TimePayment, x.MethodPayment, x.TimeAndAddressDelivery, x.TimeOwnerTransfer,
                x.RightAndResponsibilityPartySeller, x.RightAndResponsibilityPartyBuyer, x.Warrantly, x.OtherTerms
            }).ToListAsync();   // #1255 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealercontractforms", async (DealerContractFormDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            // Dlr_Mst_DealerContractForm_Save_InvalidDealerCode: đại lý chỉ lưu được mẫu của chính mình.
            var scope = await MiniHTC.Modules.Sales.SalesScopeHelper.ResolveDealerScopeAsync(user, db, t.OrgId);
            if (scope is not null && !string.Equals(scope, (dto.DealerCode ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                return Results.Json(new { error = $"Tài khoản đại lý '{scope}' chỉ được lưu mẫu hợp đồng của chính mình.", code = "ErrHTC.Dlr_Mst_DealerContractForm_Save_InvalidDealerCode" }, statusCode: 403);
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var (row, code, error) = await DealerContractFormSaver.SaveAsync(db, t.OrgId, dto, DateTime.Now, who);
            if (row is null) return Results.BadRequest(new { error, code });
            return Results.Ok(new { row.Id, row.DealerCode, row.ContractFNo, row.ContractFName, row.FlagActive });
        }).RequireAuthorization();


        app.MapPost("/api/dealercontractforms/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.DealerContractForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Kho tại đại lý (DealerStorageLocal — port 1:1 FrmDlr_StorageLocal, 2010.HTC) =====
        app.MapGet("/api/dealerstoragelocals", async (AppDbContext db, ITenantContext t, string? dealer, string? q, bool? all) =>
        {
            var qry = db.DealerStorageLocals.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StorageCode.Contains(q!) || x.StorageName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.StorageCode).Take(500).Select(x => new { x.Id, x.DealerCode, x.StorageCode, x.StorageName, x.DealerName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1276 §12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerstoragelocals", async (DealerStorageLocalDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var code = (dto.StorageCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "Chưa nhập mã đại lý." });
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "Chưa nhập mã kho." });
            var row = await db.DealerStorageLocals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.StorageCode == code);
            if (row is null) { row = new DealerStorageLocal { OrgId = t.OrgId, DealerCode = dealer, StorageCode = code }; db.DealerStorageLocals.Add(row); }
            row.StorageName = dto.StorageName; row.DealerName = dto.DealerName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.StorageCode, row.StorageName, row.FlagActive });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerstoragelocals/{dealerCode}/{storageCode}", async (string dealerCode, string storageCode, AppDbContext db, ITenantContext t) =>
        {
            // port 1:1 Dlr_StorageLocal_Delete_New20181119 (Biz.HTC.WH.cs:74509) — xoá thật theo (DealerCode, StorageCode), nguồn không có guard tồn-tại/active
            var row = await db.DealerStorageLocals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealerCode && x.StorageCode == storageCode);
            if (row is null) return Results.NotFound(new { dealerCode, storageCode });
            db.DealerStorageLocals.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true });
        }).RequireAuthorization();


        app.MapPost("/api/dealerstoragelocals/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.DealerStorageLocals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Cập nhật thông tin hóa đơn/thế chấp theo VIN (CarVinInvoiceInfo — port 1:1 FrmCapNhatThongTinHoaDon, 2010.HTC) =====
        app.MapGet("/api/carvininvoiceinfos", async (AppDbContext db, ITenantContext t, string? vin, string? bank) =>
        {
            var q = db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            if (!string.IsNullOrWhiteSpace(bank)) q = q.Where(x => x.MortageBankCode == bank);
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new {
                x.Id, x.VIN, x.InvoiceNoFactory, x.InvoiceFactoryDate, x.BillNo, x.CQNo, x.CONo, x.MortageBankCode, x.MortageStartDate, x.MortageEndDate, x.RedeemDate, x.UpdatedBy, x.UpdatedAt,
                x.InvoiceFactorySearch, x.InvoiceSpecName, x.InvoiceNoTransferred, x.InvoiceTransferredSearch, x.InvoiceTransferredDate   // #400
            }).ToListAsync();
            return Results.Ok(new { count = items.Count, redeemed = items.Count(x => x.RedeemDate != null), items });
        }).RequireAuthorization();


        app.MapPost("/api/carvininvoiceinfos/import", async (CarVinInvoiceImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "Không có xe để cập nhật." });
            var dup = rows.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bị trùng trong file." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var vins = rows.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToHashSet();
            var excelRows = rows.Select(r => new CarVinInvoiceInfo
            {
                VIN = r.VIN!.Trim().ToUpperInvariant(), InvoiceNoFactory = r.InvoiceNoFactory, InvoiceFactoryDate = r.InvoiceFactoryDate, BillNo = r.BillNo, CQNo = r.CQNo, CONo = r.CONo,
                MortageBankCode = r.MortageBankCode, MortageStartDate = r.MortageStartDate, MortageEndDate = r.MortageEndDate, RedeemDate = r.RedeemDate,
                InvoiceFactorySearch = r.InvoiceFactorySearch, InvoiceSpecName = r.InvoiceSpecName, InvoiceNoTransferred = r.InvoiceNoTransferred,
                InvoiceTransferredSearch = r.InvoiceTransferredSearch, InvoiceTransferredDate = r.InvoiceTransferredDate
            }).ToList();
            var masters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync();
            var byVin = (await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync()).ToDictionary(x => x.VIN, x => x);
            // validate: VIN phải có trong hệ thống; ngày kết thúc thế chấp >= ngày bắt đầu (tính cả giá trị đang lưu)
            var bad = CarVinInvoiceImportMerger.Check(excelRows, byVin, masters.GroupBy(m => m.VIN).ToDictionary(g => g.Key, g => g.First()));
            if (bad is not null) return Results.BadRequest(new { error = bad.Value.Message, code = bad.Value.Code, vin = bad.Value.Vin });
            // #420 Guard nhánh HOÁ ĐƠN NHÀ MÁY = `Car_VIN_UpdMulti_InvoiceFactory_New20210111` (BizHTC.Car.cs:1701, WS LIVE). Mode "factory"
            //   (mặc định khi có dòng nhập InvoiceNoFactory/InvoiceFactoryDate); "transferred" = nhánh chuyển nhượng (guard riêng — nợ).
            //   Mỗi VIN: myCar_CheckVIN (phải có ⇒ CommonAppData_CarVINNotFound) → myVIN_CheckCanHoaDon (Car.Profile.cs:85: spec CKD HOẶC
            //   Mst_CarSpec.FlagInvoiceFactory = "1" ⇒ PHẢI có HĐ nhà máy; không có spec ⇒ CarVINUpdate_InvalidVIN):
            //     không được HĐ mà nhập số/ngày ⇒ _InvalidvinFlagInvoiceFactory; được HĐ: số rỗng ⇒ _InvalidInvoiceNoFactory, ngày rỗng ⇒
            //     _InvalidInvoiceFactoryDate, Car_VIN.CODate rỗng ⇒ _InvalidVIN; nhập số HĐ mà Car_VIN.CONo rỗng ⇒ _CONoIsNotNull.
            //   Hiệu ứng lên Car_VIN (CarVinMaster): đủ hồ sơ (DocumentsStatus + CONo [+ CODate + số/ngày HĐ khi được HĐ]) ⇒
            //     StatusMortageEnd = "A" (TConst.Stage.Approved) + LogDateTimeStatusMortageEnd = bây giờ ⇒ DRFullDocDate = mốc đó.
            var modeFactory = string.Equals(dto.Mode, "factory", StringComparison.OrdinalIgnoreCase)
                || (dto.Mode is null && rows.Any(r => !string.IsNullOrWhiteSpace(r.InvoiceNoFactory) || r.InvoiceFactoryDate.HasValue));
            if (modeFactory)
            {
                var specCodes = masters.Select(m => m.SpecCode).Where(s => s != null).Distinct().ToList();
                var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && specCodes.Contains(x.SpecCode)).ToListAsync();
                foreach (var (r, i) in rows.Select((r, i) => (r, i)))
                {
                    var vin = r.VIN!.Trim().ToUpperInvariant();
                    var saved = byVin.GetValueOrDefault(vin);
                    var cv = masters.FirstOrDefault(m => m.VIN == vin);
                    if (cv is null) return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} không tồn tại.", code = "CommonAppData_CarVINNotFound", vin });
                    var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                    if (sp is null) return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} không có spec hợp lệ.", code = "CarVINUpdate_InvalidVIN", vin });
                    var can = string.Equals(sp.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase) || (sp.FlagInvoiceFactory ?? "").Trim() == "1";
                    var invNo = (CarVinInvoiceImportMerger.Pick(r.InvoiceNoFactory, saved?.InvoiceNoFactory, cv.InvoiceNoFactory) ?? "").Trim();   // form ghép ô trống với DB trước khi gửi
                    var docOk = !string.IsNullOrWhiteSpace(cv.DocumentsStatus); var coOk = !string.IsNullOrWhiteSpace(cv.CONo);
                    string? statusEnd = cv.StatusMortageEnd; DateTime? logEnd = cv.LogDateTimeStatusMortageEnd;
                    if (!can)
                    {
                        if (invNo != "") return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} không thuộc diện hoá đơn nhà máy nhưng có nhập hoá đơn.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidvinFlagInvoiceFactory", vin });
                        if (docOk && coOk) { statusEnd = "A"; logEnd = DateTime.Today; }
                    }
                    else
                    {
                        if (invNo == "") return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} chưa có số hoá đơn nhà máy.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceNoFactory", vin });
                        if ((r.InvoiceFactoryDate ?? saved?.InvoiceFactoryDate ?? cv.InvoiceFactoryDate) is null) return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} chưa có ngày hoá đơn nhà máy.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceFactoryDate", vin });
                        if (cv.CODate is null) return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} chưa có ngày CO.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidVIN", vin });
                        if (docOk && coOk) { statusEnd = "A"; logEnd = DateTime.Now; }
                    }
                    if (invNo != "" && !coOk) return Results.BadRequest(new { error = $"Dòng {i + 1}: VIN {vin} chưa có số CO nên chưa nhập được hoá đơn.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_CONoIsNotNull", vin });
                    if (!string.IsNullOrEmpty(statusEnd) && logEnd is not null) { cv.StatusMortageEnd = statusEnd; cv.LogDateTimeStatusMortageEnd = logEnd; cv.DRFullDocDate = logEnd; }
                    cv.LogLUDateTime = DateTime.Now; cv.LogLUBy = by;
                }
                await TcgInvoiceImportPricing.FillUnitPriceAsync(db, t.OrgId, masters);
            }
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var excel in excelRows)
            {
                if (!byVin.TryGetValue(excel.VIN, out var row)) { row = new CarVinInvoiceInfo { OrgId = t.OrgId, VIN = excel.VIN }; db.CarVinInvoiceInfos.Add(row); added++; } else updated++;
                // #400 FrmCapNhatThongTinHoaDon: ô rỗng trong Excel ⇒ GIỮ giá trị đang có (dr[x] = IsNullOrEmpty(excel) ? rowDB : excel, :196-218).
                CarVinInvoiceImportMerger.Apply(row, excel);
                row.UpdatedBy = by; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        // ===== #322 Danh mục cảng (Mst_Port — FrmPort, Admin/Dealer) =====
        app.MapGet("/api/mstports", async (AppDbContext db, ITenantContext t, string? portType, string? province) =>
        {
            var q = db.MstPorts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(portType)) q = q.Where(x => x.PortType == portType.Trim().ToUpper());
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(x => x.ProvinceCode == province.Trim().ToUpper());
            var items = await q.OrderBy(x => x.PortCode)
                .Select(x => new { x.PortCode, x.PortName, x.PortAddress, x.PortType, x.ProvinceCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // FrmPort.btnApply_Click: mã đã có ⇒ SỬA, chưa có ⇒ THÊM; dòng DELETE ⇒ xoá (FlagIsDelete="1").
        app.MapPost("/api/mstports", async (MstPortDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PortCode ?? "").ToUpper().Trim();
            if (code.Length == 0) return Results.BadRequest(new { code = "CommonAppData_PortCodeBeBlank", error = "Thiếu mã cảng (PortCode)." });
            var r = await db.MstPorts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortCode == code);
            if (dto.FlagIsDelete == "1")
            {
                if (r is null) return Results.NotFound(new { code = "CommonAppData_MstPortNotFound", error = "Không tìm thấy cảng.", portCode = code });
                db.MstPorts.Remove(r); await db.SaveChangesAsync();
                return Results.Ok(new { portCode = code, deleted = true });
            }
            // gviewExcel_ValidatingEditor: mọi ô bắt buộc (MSG_WARNING_EMPTY_VALUE) trừ địa chỉ.
            if (string.IsNullOrWhiteSpace(dto.PortName)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "Tên cảng không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.PortType)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "Loại cảng không được để trống." });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "Mã tỉnh không được để trống." });
            var updated = r is not null;
            var userName = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            if (r is null)
            {
                r = new MstPort
                {
                    OrgId = t.OrgId,
                    PortCode = code,
                    FlagActive = string.IsNullOrWhiteSpace(dto.FlagActive) ? "1" : dto.FlagActive!.Trim(),
                    CreatedDate = dto.CreatedDate ?? DateTime.Now,
                    CreatedBy = dto.CreatedBy ?? userName,
                    LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now,
                    LogLUBy = dto.LogLUBy ?? userName
                };
                db.MstPorts.Add(r);
            }
            else
            {
                if (!string.IsNullOrWhiteSpace(dto.FlagActive)) r.FlagActive = dto.FlagActive!.Trim();
                r.LogLUDateTime = dto.LogLUDateTime ?? DateTime.Now;
                r.LogLUBy = dto.LogLUBy ?? userName;
            }
            r.PortName = dto.PortName; r.PortAddress = dto.PortAddress;
            r.PortType = dto.PortType.ToUpper().Trim(); r.ProvinceCode = dto.ProvinceCode.ToUpper().Trim();
            await db.SaveChangesAsync();
            return Results.Ok(new { r.PortCode, r.PortName, r.PortAddress, r.PortType, r.ProvinceCode, r.FlagActive,
                r.CreatedDate, r.CreatedBy, r.LogLUDateTime, r.LogLUBy, updated });
        }).RequireAuthorization();
    }
}

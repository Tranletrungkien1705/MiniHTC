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

            // Table 4 â€” master XE.
            object? carRow = car is null ? null : new
            {
                plateNoSys = car.CarID, car.PlateNo, vin = car.FrameNo, car.ColorCode,
                brandCode = car.TradeMark, car.EngineNo,
                manufactureYear = car.ProductYear,
                // ModelID null HOáº¶C báº±ng 0 â‡’ "OTHER" (khĂ´ng pháº£i Ä‘á»ƒ trá»‘ng).
                productGrpCode = string.IsNullOrWhiteSpace(car.ModelCode) || car.ModelCode == "0" ? "OTHER" : car.ModelCode,
                warrantyDate = car.WarrantyRegistrationDate,   // cá»™t vĂ¡ á»Ÿ #334
            };

            // Table 5 â€” master KHĂCH.
            string genderOf(string? sex) => sex == "0" ? "FEMALE" : sex == "1" ? "MALE" : "OTHER";
            // SÄT liĂªn há»‡ TRĂ™NG SÄT khĂ¡ch â‡’ gá»­i Rá»–NG (luáº­t chá»‘ng trĂ¹ng cá»§a CustomerCenter).
            var contactPhoneSuppressed = cus != null && !string.IsNullOrEmpty(cus.ContMobile) && cus.ContMobile == cus.Mobile;
            object? cusRow = cus is null ? null : new
            {
                customerCode,
                customerName = cus.CusName, customerNameEN = cus.CusName,
                customerGender = genderOf(cus.Sex),
                customerPhoneNo = cus.Tel ?? "",              // NULL â‡’ chuá»—i Rá»–NG
                customerMobilePhone = cus.Mobile,             // giá»¯ NULL â€” khĂ¡c dĂ²ng trĂªn, Ä‘Ăºng nguá»“n
                customerAddress = cus.Address, customerEmail = cus.Email,
                customerDateOfBirth = cus.DOB,
                cus.TaxCode,
                bankCode = cus.Bank, bankName = cus.Bank,     // hai tĂªn, má»™t giĂ¡ trá»‹
                contactName = cus.ContName,
                contactPhone = contactPhoneSuppressed ? "" : cus.ContMobile,
                contactEmail = cus.ContEmail,
                cus.ProvinceCode, cus.DistrictCode,
                // Thiáº¿u loáº¡i khĂ¡ch â‡’ CĂ NHĂ‚N (khĂ´ng Ä‘á»ƒ trá»‘ng).
                customerType = string.IsNullOrWhiteSpace(cus.CusTypeID) ? "CANHAN" : "TOCHUC",
                bhInvoiceCTMCode = "HTV",                     // Ä‘Ă³ng cá»©ng: xe con máº·c Ä‘á»‹nh Ä‘Æ¡n vá»‹ báº£o hĂ nh HTV
                govIDCardNo = cus.IDCardNo,
            };

            // Table 6 â€” MAP khĂ¡ch â‡„ xe theo lá»‡nh.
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
                    ? "SÄT liĂªn há»‡ TRĂ™NG SÄT khĂ¡ch â‡’ gá»­i Rá»–NG, theo luáº­t chá»‘ng trĂ¹ng cá»§a CustomerCenter (20240203)."
                    : null,
                genderNote = "Sex: 1 = NAM, 0 = Ná»®, cĂ²n láº¡i = OTHER (báº£ng mĂ£ nĂ y CĂ“ nhĂ¡nh else).",
                customerTypeNote = "Thiáº¿u CusTypeID â‡’ CANHAN, khĂ´ng Ä‘á»ƒ trá»‘ng.",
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

            // HĂ£ng báº£o hiá»ƒm â€” gá»­i Ä‘i dÆ°á»›i dáº¡ng KHĂCH HĂ€NG tá»• chá»©c (Table 15).
            var ins = car.InsNo == null ? null
                : await db.ServiceInsurances.FirstOrDefaultAsync(i => i.OrgId == t.OrgId && i.InsNo == car.InsNo);
            object? insurer = ins is null ? null : new
            {
                customerCode = ins.InsNo,
                customerName = ins.InsVieName,
                customerNameEN = ins.InsEngName,
                customerGender = "TOCHUC",              // Ä‘Ă³ng cá»©ng: hĂ£ng báº£o hiá»ƒm lĂ  Tá»” CHá»¨C
                customerPhoneNo = ins.Telephone,
                customerMobilePhone = "",               // nguá»“n Ä‘Ă³ng cá»©ng chuá»—i Rá»–NG
                customerAddress = ins.Address,
                customerEmail = ins.Email,
                customerDateOfBirth = (DateTime?)null,  // nguá»“n Ä‘Ă³ng cá»©ng NULL (khĂ¡c chuá»—i rá»—ng á»Ÿ trĂªn)
                taxCode = ins.Taxcode,
                contactName = (string?)null,            // NULL
                contactPhone = "",                      // chuá»—i Rá»–NG
                contactEmail = (string?)null,           // NULL
                fax = ins.Fax,
            };

            // Há»£p Ä‘á»“ng báº£o hiá»ƒm (Table 16) + báº£n ghĂ©p (Table 17). Chá»‰ gá»­i khi CĂ“ sá»‘ há»£p Ä‘á»“ng.
            var cus = r.CusName == null ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusName == r.CusName);
            // Quy táº¯c há»£p nháº¥t mĂ£ khĂ¡ch â€” CĂ™NG quy táº¯c vá»›i #362 (Table 8).
            var customerCode = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? cus!.SalesCusID : cus?.CusCode;

            var hasContract = !string.IsNullOrWhiteSpace(car.InsContractNo);
            var contracts = !hasContract ? new List<object>() : new List<object>
            {
                new
                {
                    car.DealerCode,
                    insContractNoSys = car.InsContractNo,
                    insContractNo = car.InsContractNo,
                    sealNo = car.InsContractNo,          // BA tĂªn, Má»˜T giĂ¡ trá»‹ â€” Ä‘Ăºng nguá»“n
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
                insurerAsCustomerNote = "HĂ£ng báº£o hiá»ƒm gá»­i sang Veloca dÆ°á»›i dáº¡ng KHĂCH HĂ€NG tá»• chá»©c (CustomerGender = TOCHUC).",
                contractSkipped = !hasContract,
                contractSkipNote = !hasContract
                    ? "Xe chÆ°a cĂ³ sá»‘ há»£p Ä‘á»“ng báº£o hiá»ƒm â‡’ nguá»“n KHĂ”NG gá»­i báº£ng 16/17 (lá»c InsContractNo <> rá»—ng)."
                    : null,
                threeNamesOneValueNote = "InsContractNoSys = InsContractNo = SealNo â€” nguá»“n tráº£ ba tĂªn cho má»™t giĂ¡ trá»‹.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/care72h", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var rows = await db.CustomerCares.Where(c => c.OrgId == t.OrgId && c.RONo == roNo).AsNoTracking().ToListAsync();

            // MiniHTC lÆ°u nhĂ£n tiáº¿ng Anh; Ă¡nh xáº¡ sang tá»« vá»±ng Veloca Ä‘Ăºng báº£ng mĂ£ CHá»® cá»§a Table 18.
            static string? StatusOf(string? s) => s switch
            {
                "Pending" or "PEND" => "PENDING",
                "Contacted" or "CINFB" or "CIFB" => "CONTACTED",
                "Rejected" or "REJ" => "CANCEL",
                _ => null,   // nguá»“n khĂ´ng cĂ³ nhĂ¡nh else
            };

            var items = rows.Select(c => new
            {
                c.DealerCode, roNoSys = roNo,
                contactDateUTC = c.ContactDate,      // â ï¸ KHĂ”NG Ä‘á»•i UTC â€” Ä‘Ăºng nguá»“n
                contactDTimeUTC = c.ContactDate,     // trĂ¹ng contactDateUTC â€” Ä‘Ăºng nguá»“n
                note = c.Note, cusCare72hRemark = c.Note,
                cusCare72hSatus = StatusOf(c.Status),   // giá»¯ nguyĂªn chĂ­nh táº£ thiáº¿u "t" cá»§a nguá»“n
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = items.Count, care72h = items,
                utcSuffixIsMisleading = true,
                utcNote = "ContactDateUTC/ContactDTimeUTC mang GIá»œ Äá»A PHÆ¯Æ NG â€” nguá»“n khĂ´ng Ä‘á»•i UTC dĂ¹ tĂªn cĂ³ háº­u tá»‘ UTC.",
                statusCollapseNote = "CINFB (cĂ³ pháº£n há»“i) vĂ  CIFB (khĂ´ng pháº£n há»“i) Ä‘á»u thĂ nh CONTACTED â€” Veloca khĂ´ng phĂ¢n biá»‡t Ä‘Æ°á»£c.",
                unmappedStatuses = rows.Select(c => c.Status).Where(x => StatusOf(x) is null).Distinct().ToList(),
            });
        }).RequireAuthorization();


        // Nháº¯c báº£o dÆ°á»¡ng (Table 19) â€” mĂ£ tráº¡ng thĂ¡i lĂ  Sá», khĂ¡c Table 18 dĂ¹ng mĂ£ CHá»®.
        app.MapGet("/api/osveloca/ro/{roNo}/maintenance-reminder", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var rows = await db.CustomerCareMaces.Where(c => c.OrgId == t.OrgId && c.RONo == roNo).AsNoTracking().ToListAsync();

            // Báº£ng mĂ£ Sá» cá»§a nguá»“n; MiniHTC lÆ°u nhĂ£n chá»¯ nĂªn cháº¥p nháº­n cáº£ hai.
            // â ï¸ Tráº¡ng thĂ¡i thá»© ba: nguá»“n `'2'` = CANCEL, cĂ²n MiniHTC Ä‘áº·t tĂªn `NotContacted` â€” khĂ¡c nghÄ©a,
            //   cĂ¹ng Ă´. Ănh xáº¡ theo nguá»“n vĂ  ghi rĂµ Ä‘á»ƒ khĂ´ng ai tÆ°á»Ÿng "chÆ°a liĂªn há»‡" = "huá»·".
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
                contactDateUTC = c.ContactDate,      // â ï¸ KHĂ”NG Ä‘á»•i UTC â€” Ä‘Ăºng nguá»“n
                contactDTimeUTC = c.ContactDate,
                reminderRemark = c.Remark,
                reminderStatus = StatusOf(c.Status),
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = items.Count, reminders = items,
                utcSuffixIsMisleading = true,
                statusVocabNote = "Table 19 dĂ¹ng mĂ£ Sá» (0/1/2) trong khi Table 18 dĂ¹ng mĂ£ CHá»® (PEND/CINFB/CIFB/REJ) "
                    + "cho cĂ¹ng ba tráº¡ng thĂ¡i â€” khĂ´ng dĂ¹ng chung hĂ m Ä‘á»•i mĂ£.",
                thirdStateNote = "Nguá»“n: '2' = CANCEL (huá»·). MiniHTC Ä‘áº·t tĂªn Ă´ nĂ y lĂ  NotContacted (chÆ°a liĂªn há»‡) â€” "
                    + "hai cĂ¡ch gá»i khĂ¡c nghÄ©a cho cĂ¹ng má»™t Ă´, cáº§n nghiá»‡p vá»¥ xĂ¡c nháº­n.",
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

            // TĂ¡ch theo nguá»“n chi tráº£ â€” dĂ¹ng láº¡i Ä‘Ăºng phĂ©p tĂ¡ch Ä‘Ă£ port á»Ÿ #357.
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

            // Æ¯u tiĂªn mĂ£ KH Sales; rá»—ng thĂ¬ má»›i dĂ¹ng mĂ£ CarSv.
            var customerCode = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? cus!.SalesCusID : cus?.CusCode;

            return Results.Ok(new
            {
                roNoSys = r.Id, roNo = r.RONo, r.DealerCode,
                customerCode,
                customerCodeSource = !string.IsNullOrWhiteSpace(cus?.SalesCusID) ? "SalesCusID" : "CusCode (CarSv)",
                customerName = r.CusName, customerNameEN = r.CusName,   // nguá»“n dĂ¹ng CĂ™NG tĂªn cho cáº£ hai
                customerAddress = r.CusAddress, customerMobilePhone = r.CusMobile, customerPhoneNo = r.CusTel,
                customerEmail = cus?.Email, customerContactName = cus?.ContName,
                customerContactPhone = cus?.ContMobile, customerContactEmail = cus?.ContEmail,
                plateNo = r.LicensePlate, vin = r.Vin, colorCode = r.ColorCode,
                brandCode = r.TradeMarkCode, engineNo = r.EngineNo,
                insCode = car?.InsNo,                                   // 20240205: láº¥y trĂªn XE, khĂ´ng trĂªn Lá»†NH
                planedDeliveryDTimeUTC = Utc(r.PlanedDeliveryDate),
                actualDeliveryDTimeUTC = Utc(r.ActualDeliveryDate),
                km = r.Km, r.ReminderMaintanceDate, r.ReminderMaintanceKm,
                r.WorkDoneSoon, r.TermsOfRepair,
                totalValAfterVATService = svcAfterVat,
                totalValAfterVATPart = prtAfterVat,
                totalValAfterVATRO = svcAfterVat + prtAfterVat,          // 20240124: KHĂ”NG trá»« giáº£m trá»« khĂ¡c
                valPmtFromCard = fromCard,
                totalValEnd = svcAfterVat + prtAfterVat - discOther - fromCard,
                totalValPmt = svcAfterVat + prtAfterVat,
                totalValCusROAfterVAT = repairAfterVat + deductible - discOther - fromCard,
                totalValInsROAfterVAT = insAfterVat - deductible,
                totalValWarrantyROAfterVAT = warrantyAfterVat,
                totalValLocalROAfterVAT = localAfterVat,
                totalValDebit = cusDebit + insDebit,
                totalValCusPmt = repairAfterVat - cusDebit,              // báº£n active (báº£n cÅ© ghi "Sai", xem #357)
                createDTimeUTC = Utc(r.CreatedAt), createBy = r.Creator,
                roStatus, repairStatus = roStatus,                       // nguá»“n tráº£ CĂ™NG giĂ¡ trá»‹ cho hai trÆ°á»ng
                flagRetry = r.IsReRepair,                                // cá»™t port á»Ÿ #343
                flagWashCar = r.CarWashRequested, flagGetOldPart = r.UseSHPart,
                cusPmtDateUTC = Utc(r.PaidCreatedDate),
                paidDTimeUTC = Utc(r.PaidCreatedDate),                   // trĂ¹ng cusPmtDateUTC â€” Ä‘Ăºng nguá»“n
                finishDTimeUTC = Utc(r.FinishedDate),                    // = lĂºc Sá»¬A XONG (#340), khĂ´ng pháº£i giao xe
                requestCustomer = r.CusRequest, valFeeInsurance = deductible,
                deductibleNote = "Miá»…n thÆ°á»ng Cá»˜NG vĂ o pháº§n KHĂCH tráº£ vĂ  TRá»ª khá»i pháº§n báº£o hiá»ƒm â€” khá»›p #342.",
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/engineers", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // Gá»™p 6â†’3 Ä‘Ăºng `#tbl_Ser_ROServiceItems_WorkType`.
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

            // TĂ­ch chĂ©o theo WorkType â€” Ä‘Ăºng phĂ©p ná»‘i cá»§a nguá»“n.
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
                // đŸ”´ Sá»‘ DĂ’NG lĂ  tĂ­ch chĂ©o (dĂ²ng dá»‹ch vá»¥ Ă— KTV cĂ¹ng WorkType) â€” KHĂ”NG pháº£i sá»‘ KTV.
                distinctEngineerCount = rows.Select(x => x.engineerNo).Distinct().Count(),
                serviceItemCount = items.Count,
                crossJoinNote = "Sá»‘ dĂ²ng = (dĂ²ng dá»‹ch vá»¥) Ă— (KTV cĂ¹ng WorkType). Äá»«ng Ä‘áº¿m dĂ²ng ra sá»‘ KTV â€” "
                    + "dĂ¹ng distinctEngineerCount.",
                sourceNote = "KTV láº¥y tá»« PHĂ‚N CĂ”NG (Ser_AssignmentWorkEngineer), khĂ´ng pháº£i KTV gĂ¡n theo dĂ²ng "
                    + "dá»‹ch vá»¥ â€” nguá»“n Ä‘Ă£ Ä‘á»•i báº£ng ngĂ y 20240215. MĂ£ gá»­i Ä‘i lĂ  EngineerNo, khĂ´ng pháº£i mĂ£ ná»™i bá»™ "
                    + "(quyáº¿t Ä‘á»‹nh 20241204).",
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

            // Loáº¡i sá»­a chá»¯a cá»§a Má»ŒI dĂ²ng phá»¥ tĂ¹ng = loáº¡i cá»§a dĂ²ng Dá»CH Vá»¤ Ä‘áº§u tiĂªn (ItemID nhá» nháº¥t).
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
                    repairType = repairTypeForAllParts,   // tá»« dĂ²ng dá»‹ch vá»¥ Äáº¦U TIĂN, khĂ´ng pháº£i dĂ²ng nĂ y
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
                // đŸ”´ Má»i dĂ²ng phá»¥ tĂ¹ng dĂ¹ng CHUNG má»™t loáº¡i sá»­a chá»¯a â€” cá»§a dĂ²ng dá»‹ch vá»¥ Ä‘áº§u tiĂªn.
                repairTypeSource = "dĂ²ng Dá»CH Vá»¤ Ä‘áº§u tiĂªn (ItemID nhá» nháº¥t)",
                repairTypeForAllParts,
                distinctServiceTypes = (await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                    .Select(i => i.ROType).Distinct().ToListAsync()),
                repairTypeNote = "Náº¿u lá»‡nh cĂ³ NHIá»€U loáº¡i dá»‹ch vá»¥, phá»¥ tĂ¹ng váº«n chá»‰ mang loáº¡i cá»§a dĂ²ng Ä‘áº§u â€” "
                    + "Ä‘á»«ng dĂ¹ng sá»‘ nĂ y Ä‘á»ƒ thá»‘ng kĂª phá»¥ tĂ¹ng theo loáº¡i sá»­a chá»¯a.",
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
                _ => null,   // nguá»“n khĂ´ng cĂ³ else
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
            // Tráº¡ng thĂ¡i lá»‡nh quy sang tá»« vá»±ng Veloca; tráº¡ng thĂ¡i khĂ¡c â‡’ NULL (nguá»“n khĂ´ng cĂ³ else).
            var roStatusService = ro.Status switch { "Paid" => "PAIDED", "Finished" => "FINISH", _ => (string?)null };

            var lines = items.Select(i =>
            {
                var afterVat = i.Factor * i.Price * (1m + i.Vat * 0.01m);
                var ip = i.InsurancePrice ?? 0m;
                // #357: dĂ²ng báº£o hiá»ƒm cĂ³ giĂ¡ duyá»‡t â‡’ pháº§n báº£o hiá»ƒm = toĂ n dĂ²ng âˆ’ giĂ¡ duyá»‡t; khĂ´ng cĂ³ â‡’ toĂ n dĂ²ng.
                var insAfterVat = i.ExpenseType != "ROINSURANCE" ? 0m
                    : ip > 0m ? afterVat - ip : afterVat;
                return new
                {
                    roNoSys = roNo,
                    idxPrdService = i.Id,
                    productCodeUserService = i.SerCode,
                    productNameService = i.SerName,
                    unitCode = "Láº§n",                    // nguá»“n Ä‘Ă³ng cá»©ng N'Láº§n'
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
                    servicesStatus = "REPAIRED",         // nguá»“n Ä‘Ă³ng cá»©ng
                    vatRateCode = VatCodeOf(i.Vat),
                };
            }).ToList();

            return Results.Ok(new
            {
                roNo, count = lines.Count, services = lines,
                // MĂ£ láº¡ cho ra NULL (nguá»“n khĂ´ng cĂ³ `else`) â€” tráº£ ra Ä‘á»ƒ tháº¥y ngay, khĂ´ng im láº·ng.
                unmappedRepairTypes = items.Select(i => i.ROType).Where(x => RepairTypeOf(x) is null).Distinct().ToList(),
                unmappedObjectTypes = items.Select(i => i.ExpenseType).Where(x => ObjectTypeOf(x) is null).Distinct().ToList(),
                unmappedVatRates = items.Select(i => i.Vat).Where(v => VatCodeOf(v) is null).Distinct().ToList(),
                factorNote = "Factor â‰¤ 1 = há»‡ sá»‘ CHIáº¾T KHáº¤U (UP = giĂ¡ gá»‘c); Factor > 1 = há»‡ sá»‘ NHĂ‚N GIĂ (UP = PriceĂ—Factor).",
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

            // Nguá»“n: Má»˜T báº£ng `Ser_CusDebit` vá»›i `DebitType` 1/2. MiniHTC tĂ¡ch hai entity â‡’ cá»™ng láº¡i.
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
                totalValDebit = cusDebit + insDebit,          // TotalDebitAmount (cáº£ hai loáº¡i)
                totalCusDebitAmount = cusDebit,               // DebitType = '1'
                totalInsDebitAmount = insDebit,               // DebitType = '2'
                // Báº£n ÄANG CHáº Y cá»§a nguá»“n (báº£n cÅ© bá»‹ comment kĂ¨m ghi chĂº "Sai" â€” xem chĂº thĂ­ch á»Ÿ trĂªn).
                totalValCusPmt = repairAfterVat - cusDebit,
                // đŸ”´ CĂ¹ng cá»™t `InsurancePrice`, bĂ¡o cĂ¡o nĂ y vĂ  #342 hiá»ƒu NGÆ¯á»¢C nhau â€” cáº§n ngÆ°á»i nghiá»‡p vá»¥ chá»‘t.
                insurancePriceConventionConflict /* #435: lá»‡ch náº±m giá»¯a OSVeloca_Ser_RO_Get vĂ  _GetByROID */ = partialRepair > 0m,
                insurancePriceNote = partialRepair > 0m
                    ? "á» Ä‘Ă¢y InsurancePrice Ä‘Æ°á»£c tĂ­nh vĂ o phĂ­a Sá»¬A CHá»®A; á»Ÿ #342 nĂ³ lĂ  sá»‘ tiá»n Báº¢O HIá»‚M Ä‘á»ƒ ghi cĂ´ng ná»£. "
                      + "Hai quy Æ°á»›c ngÆ°á»£c nhau â€” chÆ°a tá»± thá»‘ng nháº¥t, chá» xĂ¡c nháº­n nghiá»‡p vá»¥."
                    : null,
            });
        }).RequireAuthorization();


        app.MapGet("/api/osveloca/ro/{roNo}/schedule", async (string roNo, AppDbContext db, ITenantContext t) =>
        {
            roNo = roNo.Trim().ToUpperInvariant();
            var ro = await db.RepairOrders.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            if (ro is null) return Results.NotFound(new { roNo });

            // (1) Loáº¡i cĂ´ng viá»‡c cá»§a Lá»†NH â€” gá»™p 6 â†’ 3 Ä‘Ăºng báº£ng `case` cá»§a nguá»“n.
            static string? GroupOf(string? roType) => roType switch
            {
                "BDD" or "PDI" or "SPK" or "SCC" => "SCC",
                "SCD" => "SCD",
                "SCS" => "SCS",
                _ => null,   // nguá»“n KHĂ”NG cĂ³ nhĂ¡nh else â‡’ mĂ£ láº¡ ra NULL
            };
            var roTypes = await db.RoServiceItems.Where(i => i.OrgId == t.OrgId && i.RoId == ro.Id)
                .Select(i => i.ROType).ToListAsync();
            var headerTypes = roTypes.Select(GroupOf).Where(g => g != null).Distinct().OrderBy(g => g).ToList();
            var unmappedRoTypes = roTypes.Where(x => GroupOf(x) is null).Distinct().OrderBy(x => x).ToList();

            // (2) Lá»‹ch cĂ´ng Ä‘oáº¡n â€” tá»« phĂ¢n cĂ´ng cĂ´ng viá»‡c cá»§a lá»‡nh.
            var aw = await db.SerAssignmentWorks.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.RONo == roNo);
            var stages = aw is null ? new List<SerAssignmentWorkStage>()
                : await db.SerAssignmentWorkStages.Where(x => x.OrgId == t.OrgId && x.AssignmentWorkId == aw.Id).AsNoTracking().ToListAsync();

            var cavityNos = (await db.Cavities.Where(c => c.OrgId == t.OrgId)
                    .Select(c => new { c.Id, c.CavityNo }).ToListAsync())
                .ToDictionary(c => c.Id.ToString(), c => c.CavityNo);

            // Trá»« cá»©ng 7 giá», KHĂ”NG theo mĂºi giá» mĂ¡y cháº¡y.
            static string? Utc(DateTime? v) => v is null ? null
                : v.Value.AddHours(-7).ToString("yyyy-MM-dd HH:mm:ss");

            var replaced = 0;
            var full = stages.OrderBy(x => x.StageCode).Select(x =>
            {
                var g = x.StageCode;
                var inHeader = headerTypes.Contains(g);
                if (!inHeader && headerTypes.Count > 0) { g = headerTypes[0]; replaced++; }   // chá»n XĂC Äá»NH
                return new
                {
                    roNoSys = roNo,
                    groupRepairType = g,
                    idxPrdSvType = "0",          // nguá»“n Ä‘Ă³ng cá»©ng '0'
                    repairCabinCode = x.CavityId != null && cavityNos.TryGetValue(x.CavityId, out var no) ? no : null,
                    planStartDTimeUTC = Utc(x.PlanStart),
                    planEndDTimeUTC = Utc(x.PlanFinish),
                    actualStartDTimeUTC = Utc(x.ActualStart),
                    actualEndDTimeUTC = Utc(x.ActualFinish),
                    replacedType = !inHeader,
                };
            }).ToList();

            // ===== đŸ”´ #358 Sá»¬A Lá»–I Cá»¦A CHĂNH #356 â€” PHáº¢I Gá»˜P KHOĂ, Má»–I LOáº I CHá»ˆ Má»˜T KHOANG =====
            // ChĂº thĂ­ch nguá»“n (`20241118`) ghi láº¡i má»™t **Sá»° Cá» THáº¬T** Ä‘Ă£ xáº£y ra:
            //   *"TrÆ°á»›c thĂ¬ Ä‘Ă¢y chĂ­nh lĂ  KQ Ä‘á»ƒ Ä‘á»“ng bá»™ sang Veloca nhÆ°ng do TH 1 LoaiCV gan voi nhieu khoang
            //    dan den **duplicate key ben Veloca** nen xu ly moi LoaiCV chi lay 1 khoang"*
            // â‡’ Nguá»“n thĂªm hai bÆ°á»›c: `_ReturnGrpBy` (`group by RONoSys, GroupRepairType, IdxPrdSvType`) rá»“i
            //   `_Return` (`select top 1 f.RepairCabinCode` cho má»—i khoĂ¡; bá»‘n má»‘c thá»i gian cÅ©ng `top 1`).
            // đŸ”´ #356 cá»§a tĂ´i tráº£ **má»™t dĂ²ng má»—i cĂ´ng Ä‘oáº¡n** â‡’ **tĂ¡i táº¡o Ä‘Ăºng lá»—i trĂ¹ng khoĂ¡ há» Ä‘Ă£ sá»­a**.
            //   Nay gá»™p theo Ä‘Ăºng khoĂ¡ cá»§a nguá»“n. Nguá»“n láº¥y `top 1` **khĂ´ng `order by`** â‡’ khoang/má»‘c lĂ 
            //   dĂ²ng báº¥t ká»³ trong nhĂ³m; port chá»n **xĂ¡c Ä‘á»‹nh** (theo mĂ£ khoang) vĂ  tráº£ `collapsed` Ä‘á»ƒ tháº¥y
            //   trÆ°á»ng há»£p má»™t loáº¡i cĂ´ng viá»‡c gáº¯n nhiá»u khoang.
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
                        // Sá»‘ khoang bá»‹ bá» khi gá»™p â€” >0 nghÄ©a lĂ  má»™t loáº¡i cĂ´ng viá»‡c gáº¯n nhiá»u khoang.
                        droppedCabins = g.Count() - 1,
                    };
                })
                .OrderBy(x => x.groupRepairType).ToList();

            var collapsed = full.Count - rows.Count;

            return Results.Ok(new
            {
                roNo, serviceTypes = headerTypes, schedule = rows,
                // #358: sá»‘ dĂ²ng bá»‹ gá»™p bá». Nguá»“n buá»™c pháº£i gá»™p vĂ¬ Veloca trĂ¹ng khoĂ¡ (sá»± cá»‘ 20241118).
                stageRowCount = full.Count, collapsed,
                collapsedNote = collapsed > 0
                    ? "Má»™t loáº¡i cĂ´ng viá»‡c gáº¯n nhiá»u khoang â€” nguá»“n CHá»ˆ gá»­i 1 khoang/loáº¡i Ä‘á»ƒ Veloca khĂ´ng trĂ¹ng khoĂ¡."
                    : null,
                // đŸ”´ Bá»‘n loáº¡i (BDD/PDI/SPK/SCC) Ä‘á»u ra "SCC" â‡’ háº¡t cá»§a Veloca THĂ” hÆ¡n KPI ná»™i bá»™.
                typeCollapseNote = "BDD/PDI/SPK/SCC Ä‘á»u bĂ¡o lĂ  SCC; Veloca chá»‰ biáº¿t 3 nhĂ³m.",
                // `case` khĂ´ng cĂ³ `else` â‡’ mĂ£ ROType láº¡ cho ra NULL, khĂ´ng bá»‹ loáº¡i.
                unmappedRoTypes,
                // Nguá»“n thay loáº¡i báº±ng `top 1` khĂ´ng `order by`; web chá»n xĂ¡c Ä‘á»‹nh.
                replacedCount = replaced,
                replacedNote = replaced > 0
                    ? "CĂ³ cĂ´ng Ä‘oáº¡n khĂ´ng khá»›p loáº¡i cĂ´ng viá»‡c cá»§a lá»‡nh; nguá»“n thay báº±ng loáº¡i Báº¤T Ká»² (top 1 khĂ´ng order by), web chá»n theo thá»© tá»± chá»¯ cĂ¡i."
                    : null,
                timeNote = "Má»‘c trá»« Cá»¨NG 7 giá» theo nguá»“n (DateAdd(hh,-7,â€¦)), khĂ´ng theo mĂºi giá» mĂ¡y cháº¡y.",
            });
        }).RequireAuthorization();


        // ===== Master ká»³ kháº£o sĂ¡t JD Power (JDPowerTerm â€” port 1:1 FrmJDPowerTermCreate/Search, TCMotor DMSCarSv) =====
        // ===== đŸ”´đŸ”´ #660 PARITY `JDPowerTerm_Get_WH` (`WH.cs:31237-31400`) â€” TĂN Cá»˜T SAI CHĂNH Táº¢ LĂ€ CĂ“ THáº¬T =====
        // 3B: laptop `:31237` md5 `f85a467b` **KHá»P** mĂ¡y 150 `:31237`. WS gá»i tháº³ng báº£n nĂ y (khĂ´ng háº­u tá»‘).
        //
        // đŸ”´đŸ”´ **Cá»˜T NGĂ€Y Káº¾T THĂC TRONG DB TĂN LĂ€ `JPDEndDate` â€” Äáº¢O `D`/`P` SO Vá»I `JDPStartDate`**:
        //     `BuildClause("and", "t.**JPD**EndDate", **strJDPEndDate**, "@p", ref alParamsCoupleSql)`
        //   TĂªn **cá»™t SQL** viáº¿t `JPDâ€¦`, cĂ²n tĂªn **biáº¿n C#** viáº¿t `JDPâ€¦` â€” hai thá»© khĂ¡c nhau trong **cĂ¹ng má»™t dĂ²ng**.
        //   đŸ“Œ **Äáº¿m vĂ  phĂ¢n loáº¡i** (Ä‘Ă¢y lĂ  bÆ°á»›c cá»©u tĂ´i khá»i káº¿t luáº­n "hai cĂ¡ch viáº¿t mĂ¢u thuáº«n"):
        //     `JPDEndDate` = **27** láº§n â€” **toĂ n bá»™** náº±m á»Ÿ vá»‹ trĂ­ **tĂªn cá»™t trong SQL** (`t.JPDEndDate`);
        //     `JDPEndDate` = **17** láº§n â€” **toĂ n bá»™** náº±m á»Ÿ **tĂªn biáº¿n/tham sá»‘ C#** (`strJDPEndDate`, `zzzzClauseWhere_â€¦`);
        //     `JDPStartDate` = **44** láº§n, viáº¿t **nháº¥t quĂ¡n** á»Ÿ cáº£ hai vai trĂ².
        //   â‡’ **KhĂ´ng mĂ¢u thuáº«n**: cá»™t tháº­t trong DB **Ä‘Ăºng lĂ ** `JPDEndDate`. Ai "sá»­a cho Ä‘Ăºng" thĂ nh `JDPEndDate`
        //     trong SQL sáº½ **trá» sai cá»™t** â‡’ Ä‘Ăºng luáº­t *Háº°NG â‰  GIĂ TRá», chĂ©p nguyĂªn vÄƒn háº±ng sai chĂ­nh táº£*.
        //   â ï¸ MiniHTC Ä‘áº·t tĂªn thuá»™c tĂ­nh lĂ  `StartDate`/`EndDate` (Ä‘Ă£ trung tĂ­nh hoĂ¡) â‡’ **khĂ´ng mang lá»—i nĂ y sang**,
        //     nhÆ°ng khi **Ä‘á»‘i soĂ¡t dá»¯ liá»‡u tháº­t** vá»›i DB nguá»“n thĂ¬ pháº£i nhá»› cá»™t kia tĂªn `JPDEndDate`.
        //   âª Khá»›p vá»›i ghi chĂº #355 Ä‘Ă£ cĂ³ trong file nĂ y (`SELECT TOP 1 JPDEndDate FROM JDP_Mst_JDPowerTerm`).
        //
        // đŸ”´ **Báº¢Y `BuildClause` LIĂN TIáº¾P, Äá»€U ÄĂ’I TOĂN Tá»¬ á» Äáº¦U CHUá»–I** (#410): `t.JDPTermCode` Â· `t.JDPTermName` Â·
        //   `t.JDPStartDate` Â· `t.JPDEndDate` Â· `t.CreatedDate` Â· `t.CreatedBy` Â· `t.FlagActive` â‡’ client gá»­i giĂ¡ trá»‹
        //   tráº§n á»Ÿ báº¥t ká»³ Ă´ nĂ o thĂ¬ Ă´ Ä‘Ă³ **rÆ¡i im láº·ng**; gá»­i tráº§n **táº¥t cáº£** â‡’ `where (1=1)` â‡’ **tráº£ cáº£ danh má»¥c**.
        // đŸ”´ **Káº¾T QUáº¢ HAI Báº¢NG**: sau báº£ng táº¡m lá»c, nguá»“n cháº¡y **hai** cĂ¢u â€” `inner join JDP_Mst_JDPowerTerm` (ká»³) vĂ 
        //   `inner join JDP_Mst_JDPowerTermDtl` (**chi tiáº¿t ká»³**) â‡’ MiniHTC **chÆ°a mĂ´ hĂ¬nh hoĂ¡ báº£ng chi tiáº¿t** â‡’ ghi ná»£.
        // đŸ“Œ LÆ°á»£t PARITY â€” vĂ¡ endpoint `/api/jdpowerterms` Ä‘Ă£ cĂ³, **khĂ´ng** tÄƒng bá»™ Ä‘áº¿m mĂ n.
        app.MapGet("/api/jdpowerterms", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.JDPowerTerms.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.JDPTermCode.Contains(q!) || x.JDPTermName!.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.JDPTermCode, x.JDPTermName, x.StartDate, x.EndDate, x.FlagActive,
                x.UpdatedAt, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();   // #1346 Â§12
            return Results.Ok(new
            {
                count = items.Count, items,
                // ===== #660 =====
                columnIsJpdEndDateNotJdp = "cot ngay ket thuc trong DB ten la JPDEndDate (dao D/P so voi JDPStartDate): BuildClause(and, t.JPDEndDate, strJDPEndDate, â€¦) â€” ten COT SQL viet JPDâ€¦ con ten BIEN C# viet JDPâ€¦, hai thu khac nhau trong CUNG mot dong",
                spellingCountedAndClassified = "JPDEndDate = 27 lan, TOAN BO o vi tri ten cot trong SQL (t.JPDEndDate); JDPEndDate = 17 lan, TOAN BO o ten bien/tham so C# (strJDPEndDate, zzzzClauseWhere_â€¦); JDPStartDate = 44 lan, viet nhat quan o ca hai vai tro",
                notAContradiction = "=> KHONG mau thuan: cot that trong DB DUNG LA JPDEndDate; ai sua cho dung thanh JDPEndDate trong SQL se TRO SAI COT (luat HANG khac GIA TRI, chep nguyen van hang sai chinh ta)",
                miniUsesNeutralNames = "MiniHTC dat thuoc tinh la StartDate/EndDate (da trung tinh hoa) nen KHONG mang loi nay sang, nhung khi doi soat du lieu that voi DB nguon phai nho cot kia ten JPDEndDate",
                matchesEarlierNote355 = "khop voi ghi chu #355 da co trong file nay: SELECT TOP 1 JPDEndDate FROM JDP_Mst_JDPowerTerm",
                sevenBuildClausesAllOperatorPrefixed = "bay BuildClause lien tiep (JDPTermCode, JDPTermName, JDPStartDate, JPDEndDate, CreatedDate, CreatedBy, FlagActive) â€” client gui gia tri tran o bat ky o nao thi o do ROI IM LANG; gui tran tat ca => where (1=1) => tra ca danh muc (#410)",
                sourceReturnsTwoTables = "sau bang tam loc, nguon chay HAI cau: inner join JDP_Mst_JDPowerTerm (ky) va inner join JDP_Mst_JDPowerTermDtl (CHI TIET ky); MiniHTC chua mo hinh hoa bang chi tiet => ghi NO",
            });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´đŸ”´ #742 Bá»N HĂ€M GHI `JDPowerTerm_*` (`BizCarSv.Service01.cs`) â€” VĂ’NG PARITY =====
        // `_Create` :15841-16134 md5 `373341dc` Â· `_Delete` :16135-16276 md5 `a9d4d7e4` Â·
        // `_Update` :16277-16510 md5 `6cca9c3a` Â· `_Update_Mst` :16511-16691 md5 `bc1e8348`.
        // #660 chá»‰ má»›i Ä‘á»c `_Get_WH`; **bá»‘n hĂ m GHI chÆ°a tá»«ng Ä‘Æ°á»£c Ä‘á»c**. Endpoint Ä‘Ă£ cĂ³ â‡’ vĂ¡ táº¡i chá»—, KHĂ”NG tĂ­nh mĂ n má»›i.
        //
        // đŸ”´đŸ”´đŸ”´ **`_Update`: GUARD CHáº Y SAU KHI ÄĂƒ GHI, VĂ€ KHĂ”NG CĂ“ TRANSACTION Äá»‚ Cá»¨U**
        //   Thá»© tá»± tháº­t trong hĂ m: dĂ²ng 71 `_dbMain.SaveData("JDP_Mst_JDPowerTerm", â€¦)` â†’ dĂ²ng 141 `SaveData(â€¦Dtlâ€¦)`
        //   â†’ **dĂ²ng 165** má»›i cháº¡y cĂ¢u kiá»ƒm `select â€¦ where jmjt.FlagActive = @strFlagActive` rá»“i
        //   `if (dt.Rows.Count > 1) throw CMyException.Raise(â€¦JDPowerTerm_Update_ExistJDPActive)`.
        //   Ghi-trÆ°á»›c-kiá»ƒm-sau vá»‘n **váº«n an toĂ n Náº¾U** cĂ³ transaction. NhÆ°ng hĂ m má»Ÿ Ä‘áº§u báº±ng:
        //     `bool bNeedTransaction = **false**;` â€¦ `if (bNeedTransaction) _dbMain.BeginTransaction();`
        //   â‡’ **háº±ng false â‡’ transaction KHĂ”NG BAO GIá»œ má»Ÿ** â‡’ `RollbackSafety` trong `catch` **khĂ´ng cĂ³ gĂ¬ Ä‘á»ƒ huá»·**.
        //   â‡’ NgÆ°á»i dĂ¹ng báº­t ká»³ kháº£o sĂ¡t thá»© hai: **nháº­n thĂ´ng bĂ¡o lá»—i "Ä‘Ă£ tá»“n táº¡i ká»³ Active"** nhÆ°ng báº£n ghi
        //     **Ä‘Ă£ náº±m trong CSDL** â‡’ há»‡ thá»‘ng rÆ¡i vĂ o Ä‘Ăºng tráº¡ng thĂ¡i mĂ  guard sinh ra Ä‘á»ƒ cáº¥m. Guard **pháº£n tĂ¡c dá»¥ng**:
        //     nĂ³ táº¡o cáº£m giĂ¡c an toĂ n trong khi thá»±c táº¿ cĂ²n tá»‡ hÆ¡n khĂ´ng cĂ³ (khĂ´ng cĂ³ guard thĂ¬ Ă­t ra khĂ´ng ai tin lĂ  Ä‘Ă£ cháº·n).
        //   âªâª **PHáº¢N VĂ Dá»¤ Náº°M NGAY TRONG CĂ™NG FILE, CĂ™NG Báº¢NG** â€” ba hĂ m anh em Ä‘á»u `= true`:
        //     `_Create` / `_Delete` / `_Update_Mst`: `bool bNeedTransaction_**Main** = true; bool bNeedTransaction_**WH** = true;`
        //     `_Update` má»™t mĂ¬nh: `bool bNeedTransaction = false;` â€” **tĂªn biáº¿n cÅ©ng khĂ¡c** (khĂ´ng cĂ³ háº­u tá»‘ `_Main`/`_WH`)
        //     â‡’ `_Update` lĂ  **báº£n CÅ¨ chÆ°a Ä‘Æ°á»£c nĂ¢ng theo khuĂ´n**, ba hĂ m kia Ä‘Ă£ nĂ¢ng. ÄĂ¢y lĂ  **lá»—i**, khĂ´ng pháº£i chá»§ Ă½.
        //
        // đŸ”´đŸ”´ **`_Update` KHĂ”NG CHáº M `_dbWH` Má»˜T Láº¦N NĂ€O** (`grep -c "_dbWH"` = **0** trĂªn trá»n 223 dĂ²ng active):
        //   `_Create`: `_dbWH` ExecQuery 1 + SaveData `JDP_Mst_JDPowerTerm` + SaveData `â€¦Dtl` Â· `_Delete`: xoĂ¡ cáº£ Main láº«n WH
        //   Â· `_Update_Mst`: `_dbMain.SaveData(â€¦)` **vĂ ** `_dbWH.SaveData(â€¦)` **cĂ¹ng má»™t `dtDB_` + cĂ¹ng `alEffectiveColumn`**.
        //   â‡’ **Táº¡o cĂ¢n Â· XoĂ¡ cĂ¢n Â· Sá»­a-master cĂ¢n Â· riĂªng `_Update` Lá»†CH.** Háº­u quáº£ khĂ©p kĂ­n Ä‘Æ°á»£c vĂ¬ phĂ­a WH **cĂ³ hĂ m Ä‘á»c**:
        //     `JDPowerTerm_Get_WH` (#660) Ä‘á»c tá»« WH â‡’ sau khi sá»­a ká»³ kháº£o sĂ¡t, **mĂ n tra cá»©u WH váº«n hiá»‡n giĂ¡ trá»‹ cÅ©** mĂ£i mĂ£i.
        //   đŸ“Œ Chi tiáº¿t `JDP_Mst_JDPowerTermDtl` (danh sĂ¡ch VIN) á»Ÿ WH **chá»‰ Ä‘Æ°á»£c Create ghi vĂ  Delete xoĂ¡** â€” khĂ´ng Ä‘Æ°á»ng nĂ o sá»­a.
        //   ÄĂ¢y lĂ  máº«u #726 **rĂµ nháº¥t tá»« trÆ°á»›c tá»›i nay** vĂ¬ Ä‘á»§ cáº£ ba: hai hĂ m ghi cĂ¢n, má»™t hĂ m ghi lá»‡ch, vĂ  má»™t hĂ m Ä‘á»c phĂ­a WH.
        //
        // đŸ”´đŸ”´ **Sá»¬A LUáº¬T Äáº¾M Cá»¦A CHĂNH TĂ”I â€” `ExecQuery` KHĂ”NG PHáº¢I LĂ€ "Äá»ŒC"**:
        //   á» #738 tĂ´i Ä‘áº·t luáº­t Ä‘áº¿m tĂ¡ch `SaveData`/`ExecNonQuery` = GHI vĂ  `ExecQuery` = Äá»ŒC. `_Delete` **bĂ¡c luáº­t Ä‘Ă³**:
        //   toĂ n bá»™ thĂ¢n xoĂ¡ lĂ  `_dbMain.ExecQuery(strSqlDelete, "@JDPTermCode", â€¦)` + `_dbWH.ExecQuery(cĂ¹ng SQL)` vá»›i
        //   `strSqlDelete` chá»©a **hai cĂ¢u `delete t from â€¦`**. Báº£ng Ä‘áº¿m Ä‘áº§u tiĂªn cá»§a tĂ´i ghi `_Delete` = "Main 0 ghi / WH 0 ghi"
        //   â‡’ **SAI**: hĂ m nĂ y ghi cáº£ hai CSDL vĂ  ghi **cĂ¢n**. `ExecQuery` á»Ÿ EzDAL chá»‰ nghÄ©a lĂ  "cháº¡y SQL, tráº£ DataSet" â€”
        //   **khĂ´ng báº£o Ä‘áº£m read-only**. â‡’ Tá»« nay: Ä‘áº¿m xong pháº£i **má»Ÿ SQL ra Ä‘á»c Ä‘á»™ng tá»« Ä‘áº§u tiĂªn** (`select`/`delete`/`update`/`insert`),
        //   khĂ´ng suy tĂ­nh cháº¥t thao tĂ¡c tá»« **tĂªn hĂ m DAL**. (CĂ¹ng há» vá»›i luáº­t "Háº°NG â‰  GIĂ TRá»": tĂªn â‰  hĂ nh vi.)
        //
        // đŸ”´ **`_Delete` KHĂ”NG CĂ“ GUARD NĂ€O** (`CMyException.Raise` = **0**, so vá»›i `_Create` = 6, `_Update` = 4, `_Update_Mst` = 2)
        //   â‡’ xoĂ¡ mĂ£ khĂ´ng tá»“n táº¡i váº«n **bĂ¡o thĂ nh cĂ´ng** (há» #710/#712/#728/#736).
        // đŸ”´ **Tá»ª Vá»°NG Láº  â€” `dt_DLS_DealDetail`**: trong `_Update`, biáº¿n giá»¯ schema `JDP_Mst_JDPowerTermDtl` láº¡i tĂªn lĂ 
        //   `DataTable dt_**DLS_DealDetail** = GetSchema(_dbMain, "JDP_Mst_JDPowerTermDtl")` rá»“i `SaveData("â€¦Dtl", dt_DLS_DealDetail)`.
        //   `DLS`/`Deal` lĂ  tá»« vá»±ng **bĂ¡n xe**, khĂ´ng pháº£i kháº£o sĂ¡t JD Power â‡’ khá»‘i nĂ y **bĂª tá»« hĂ m khĂ¡c sang** â€” khá»›p Ä‘Ăºng
        //   nhĂ³m hĂ m mĂ  má»i lá»—i trĂªn Ä‘Ă¢y táº­p trung vĂ o. KhĂ´ng pháº£i bug tá»± thĂ¢n, nhÆ°ng lĂ  **dáº¥u vĂ¢n tay** giáº£i thĂ­ch vĂ¬ sao
        //   riĂªng `_Update` láº¡c khuĂ´n.
        // âª **Ă‚M TĂNH â€” `#tbl` + tham sá»‘ runtime á»Ÿ `_Delete` KHĂ”NG dĂ­nh báº«y báº£ng-táº¡m-bá»‹-huá»·**: cáº£ `select â€¦ into #tblâ€¦`
        //   láº«n hai cĂ¢u `delete` náº±m trong **má»™t chuá»—i SQL duy nháº¥t, má»™t láº§n gá»i** â‡’ cĂ¹ng batch â‡’ `#tbl` cĂ²n sá»‘ng. Báº«y Ä‘Ă³ chá»‰
        //   xáº£y ra khi táº¡o báº£ng táº¡m á»Ÿ láº§n gá»i nĂ y rá»“i dĂ¹ng á»Ÿ láº§n gá»i khĂ¡c.
        // đŸ“Œ Mini vĂ¡ bĂªn dÆ°á»›i: thĂªm guard "chá»‰ má»™t ká»³ Active" **TRÆ¯á»C khi ghi** cho cáº£ `POST /api/jdpowerterms` láº«n `/toggle`
        //   (nguá»“n cĂ³ guard nhÆ°ng Ä‘áº·t sai chá»— vĂ  máº¥t transaction; Mini **khĂ´ng** tĂ¡i hiá»‡n lá»—i Ä‘Ă³ â€” ghi rĂµ lĂ  khĂ¡c biá»‡t CĂ“ CHá»¦ Ă).
        app.MapPost("/api/jdpowerterms", async (JDPowerTermDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            // POST = `JDPowerTerm_Create` (BizCarSv.Service01.cs:14945). Thá»© tá»± guard theo nguá»“n:
            //   CheckDB(Flag.No) â‡’ `JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeExist`; mĂ£ 4..25 kĂ½ tá»± â‡’ `..._InvalidJDPTermCodeLength`;
            //   tĂªn 4..25 kĂ½ tá»± â‡’ `..._InvalidJDPTermNameLength`; ngĂ y báº¯t Ä‘áº§u > káº¿t thĂºc â‡’ `..._InvalidDate`;
            //   má»—i VIN dĂ i Ä‘Ăºng 17 kĂ½ tá»± â‡’ `..._Input_VIN_InvalidVINLength`; VIN trĂ¹ng â‡’ `..._VINDuplicate`.
            // Rá»“i Táº®T Má»ŒI ká»³ cÅ© (FlagActive=0) vĂ  chĂ¨n ká»³ má»›i Active (#826). Sá»­a ká»³ Ä‘Ă£ cĂ³ â‡’ dĂ¹ng PUT /api/jdpowerterms/{code}.
            // TrÆ°á»›c Ä‘Ă¢y POST lĂ  UPSERT khĂ´ng kiá»ƒm trĂ¹ng mĂ£ / Ä‘á»™ dĂ i vĂ  khĂ´ng táº¯t ká»³ cÅ© (nhiá»u ká»³ cĂ¹ng Active).
            var code = (dto.JDPTermCode ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ ká»³ kháº£o sĂ¡t." });
            var name = (dto.JDPTermName ?? "").Trim();
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == code);
            if (row is not null)
                return Results.BadRequest(new { error = "MĂ£ ká»³ kháº£o sĂ¡t Ä‘Ă£ tá»“n táº¡i.", code = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeExist", jdpTermCode = code });
            if (code.Length < 4 || code.Length > 25)
                return Results.BadRequest(new { error = "MĂ£ ká»³ kháº£o sĂ¡t pháº£i tá»« 4 Ä‘áº¿n 25 kĂ½ tá»±.", code = "JDPowerTerm_Create_InvalidJDPTermCodeLength", min = 4, max = 25 });
            if (name.Length < 4 || name.Length > 25)
                return Results.BadRequest(new { error = "TĂªn ká»³ kháº£o sĂ¡t pháº£i tá»« 4 Ä‘áº¿n 25 kĂ½ tá»±.", code = "JDPowerTerm_Create_InvalidJDPTermNameLength", min = 4, max = 25 });
            if (dto.StartDate.HasValue && dto.EndDate.HasValue && dto.StartDate > dto.EndDate)
                return Results.BadRequest(new { error = "NgĂ y káº¿t thĂºc pháº£i >= ngĂ y báº¯t Ä‘áº§u.", code = "JDPowerTerm_Create_InvalidDate" });
            var vinsIn = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).ToList();
            if (vinsIn.Any(v => v.Length != 17))
                return Results.BadRequest(new { error = "VIN pháº£i Ä‘á»§ 17 kĂ½ tá»±.", code = "JDPowerTerm_Create_Input_VIN_InvalidVINLength" });
            if (vinsIn.GroupBy(v => v).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch VIN bá»‹ trĂ¹ng.", code = "JDPowerTerm_Create_VINDuplicate" });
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
                // ===== đŸ”´đŸ”´đŸ”´ #826 CREATE VĂ€ UPDATE THI HĂ€NH CĂ™NG Má»˜T LUáº¬T Báº°NG HAI HĂ€NH VI TRĂI NGÆ¯á»¢C =====
                createAndUpdateEnforceSameRuleOppositeWays = "#826: luat nghiep vu CHI MOT KY ACTIVE duoc hai nhanh thi hanh KHAC HAN nhau. JDPowerTerm_Update va JDPowerTerm_Update_Mst NEM LOI JDPowerTerm_Update_ExistJDPActive khi da co ky active. Con JDPowerTerm_Create (Service01.cs:15841-16134 md5 83eefe19, 6 Raise) KHONG he co ma do (grep = 0) â€” thay vao do no co han mot khoi #region // Update All JDPower Old : FlagActive = 0 TU DONG TAT HET ky cu roi bat ky moi => TAO ky moi thi IM LANG CAT NGANG ky khao sat DANG CHAY, con SUA thi bi TU CHOI",
                createTurnsOffEveryTermNotJustActiveOnes = "#826: khoi do viet select t.JDPTermCode into #tbl_JDP_Mst_JDPowerTerm from JDP_Mst_JDPowerTerm t where (1=1); roi update t set t.FlagActive = 0 ... inner join #tbl ... => where (1=1) KHONG loc gi nen no tat TOAN BO ky (ke ca ky da inactive). Bang tam + inner join la THUA hoan toan â€” tuong duong update JDP_Mst_JDPowerTerm set FlagActive = 0; no chi ton tai de co cho dat marker --//[mylock]",
                createRollbackIsSafe = "#826 AM TINH: bNeedTransaction_Main = true va bNeedTransaction_WH = true, ca hai BeginTransaction truoc khoi do => neu SaveData sau do loi thi rollback, KHONG roi vao canh tat het ky cu ma chua co ky moi (tuc khong co ky nao active). Rui ro do duoc transaction che",
                consequenceIfManyActive = "#826 noi voi #355: Ser_Customer_GetByJDPowerTerm doc SELECT TOP 1 JDPStartDate FROM JDP_Mst_JDPowerTerm WHERE FlagActive = 1 â€” KHONG ORDER BY. Nhanh Create tu tat het ky cu nen thuc te kho co hai ky active cung luc; nhung neu ai bat FlagActive thang bang SQL thi TOP 1 se lay ky nao la TUY MAY CHU",
                updateLacksCodeLengthGuard = "#826: JDPowerTerm_Create co CA HAI guard do dai â€” JDPowerTerm_Create_InvalidJDPTermCodeLength va _InvalidJDPTermNameLength. JDPowerTerm_Update_Mst chi co JDPowerTerm_Update_IvalidJDPTermNameLength (NGUYEN VAN sai chinh ta Ivalid) va KHONG co guard do dai MA => sua ten thi bi kiem do dai, sua ma thi khong",
                twoMachinesVerified826 = "md5 chuan hoa JDPowerTerm_Create tren may 150 = 83eefe19 KHOP laptop",
            });
        }).RequireAuthorization();


        // PUT = `JDPowerTerm_Update` (BizCarSv.Service01.cs:15381): CheckDB(Flag.Active) â‡’ ká»³ PHáº¢I tá»“n táº¡i
        // (`JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound`); ghi JDPTermName + FlagActive (cá»™t cĂ³ hiá»‡u lá»±c); náº¿u FlagActive="1" mĂ  Ä‘Ă£ cĂ³ ká»³
        // khĂ¡c Active â‡’ `JDPowerTerm_Update_ExistJDPActive` (Mini kiá»ƒm TRÆ¯á»C khi ghi â€” khĂ¡c nguá»“n kiá»ƒm sau SaveData, CĂ“ CHá»¦ Ă nhÆ° #742).
        // MĂ£ VIN: cĂ¹ng guard Ä‘á»™ dĂ i/trĂ¹ng nhÆ° Create; nguá»“n chá»‰ Update báº£ng chi tiáº¿t khi cĂ³ VIN gá»­i lĂªn.
        app.MapPut("/api/jdpowerterms/{code}", async (string code, JDPowerTermDto dto, AppDbContext db, ITenantContext t, string? partnerUserCode) =>
        {
            var key = (code ?? "").Trim().ToUpperInvariant();
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == key);
            if (row is null)
                return Results.BadRequest(new { error = "KhĂ´ng tĂ¬m tháº¥y ká»³ kháº£o sĂ¡t.", code = "JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound", jdpTermCode = key });
            var vinsU = (dto.Vins ?? new()).Select(v => (v ?? "").Trim().ToUpperInvariant()).ToList();
            if (vinsU.Any(v => v.Length != 17))
                return Results.BadRequest(new { error = "VIN pháº£i Ä‘á»§ 17 kĂ½ tá»±.", code = "JDPowerTerm_Create_Input_VIN_InvalidVINLength" });
            if (vinsU.GroupBy(v => v).Any(g => g.Count() > 1))
                return Results.BadRequest(new { error = "Danh sĂ¡ch VIN bá»‹ trĂ¹ng.", code = "JDPowerTerm_Create_VINDuplicate" });
            var newFlag = string.IsNullOrWhiteSpace(dto.FlagActive) ? row.FlagActive : dto.FlagActive!.Trim();
            if (newFlag == "1" && await db.JDPowerTerms.AnyAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.JDPTermCode != key))
                return Results.BadRequest(new { error = "ÄĂ£ tá»“n táº¡i ká»³ kháº£o sĂ¡t Ä‘ang hiá»‡u lá»±c.", code = "JDPowerTerm_Update_ExistJDPActive" });
            if (dto.JDPTermName is not null) row.JDPTermName = dto.JDPTermName.Trim();
            row.FlagActive = newFlag; row.UpdatedAt = DateTime.Now;
            var nowU = DateTime.Now; var byU = (partnerUserCode ?? "system").Trim();
            foreach (var v in vinsU)
                if (!await db.JDPowerTermDtls.AnyAsync(d => d.OrgId == t.OrgId && d.JDPTermCode == key && d.VIN == v))
                    db.JDPowerTermDtls.Add(new JDPowerTermDtl { OrgId = t.OrgId, JDPTermCode = key, VIN = v, LogLUDateTime = nowU, LogLUBy = byU });
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.JDPTermCode, row.JDPTermName, row.FlagActive, vinsAdded = vinsU.Count });
        }).RequireAuthorization();


        // ===== đŸ”´đŸ”´ #842 MĂ€N Má»I: XOĂ Ká»² KHáº¢O SĂT JD POWER â€” `JDPowerTerm_Delete` (+ TRáº¢ Ná»¢ báº£ng chi tiáº¿t) =====
        // `BizCarSv.Service01.cs:15239-15380` md5 `5f86a29a` (142 dĂ²ng), LIVE (14 lá»i gá»i). Helper
        // `JDP_Mst_JDPowerTerm_CheckDB` `:14648-14712` md5 `734f10b4`. **3B**: cáº£ hai md5 **KHá»P** mĂ¡y 150
        // (á»Ÿ Ä‘Ă³ chá»‰ cĂ³ `V20.2023.Release`, khĂ´ng cĂ³ `V20` â€” Ä‘Ăºng cáº£nh bĂ¡o `source-khac-nhau-giua-laptop-va-150`).
        //
        // â›” **Sá»¬A Láº I CHĂNH #825 â€” `JDPowerTerm_Delete` KHĂ”NG PHáº¢I "ZERO GUARD"**
        //   #825 xáº¿p nĂ³ vĂ o danh sĂ¡ch **16/56** hĂ m `Delete` cĂ³ `Raise`=0 **vĂ ** `SaveData`=0. Hai con sá»‘ Ä‘Ă³ **Ä‘Ăºng**,
        //   nhÆ°ng hĂ m **CĂ“** guard: `#region // Check` gá»i
        //     `JDP_Mst_JDPowerTerm_CheckDB(ref alParamsCoupleError, strJDPTermCode, **TConst.Flag.Active**, "", out dtâ€¦)`
        //   vĂ  helper nĂ©m `JDP_Mst_JDPowerTerm_CheckDB_JDPTermCode**NotFound**` khi khĂ´ng cĂ³ dĂ²ng.
        //   â‡’ ÄĂ¢y lĂ  **ca thá»© HAI** trong Ä‘Ăºng danh sĂ¡ch 16 áº¥y hoĂ¡ ra lĂ  **guard im láº·ng** (ca thá»© nháº¥t:
        //     `Ser_Mst_Service_Delete`, Ä‘Ă£ sá»­a ngay táº¡i #825). â‡’ PhĂ©p Ä‘áº¿m `Raise`/`SaveData` **trong thĂ¢n hĂ m** bá» sĂ³t
        //     má»i guard **náº±m trong helper** â€” tá»· lá»‡ dÆ°Æ¡ng-tĂ­nh-giáº£ cá»§a danh sĂ¡ch #825 hiá»‡n Ä‘Ă£ Ä‘o Ä‘Æ°á»£c lĂ  **2/16**,
        //     vĂ  **14 hĂ m cĂ²n láº¡i váº«n CHÆ¯A Ä‘Æ°á»£c Ä‘á»c tay** nĂªn con sá»‘ áº¥y chá»‰ cĂ³ thá»ƒ **tÄƒng**.
        //
        // đŸ”´đŸ”´ **Háº°NG DĂ™NG SAI Há»Œ â€” `Flag.Active` LĂ€M Cá»œ "PHáº¢I Tá»’N Táº I"**
        //   Tham sá»‘ helper tĂªn `strFlagExistToCheck` (nghÄ©a: *pháº£i tá»“n táº¡i / pháº£i KHĂ”NG tá»“n táº¡i*), nhÆ°ng giĂ¡ trá»‹ truyá»n vĂ o
        //   lĂ  `TConst.Flag.**Active**` / `TConst.Flag.**Inactive**` â€” há» háº±ng cá»§a cá»™t **tráº¡ng thĂ¡i**, khĂ´ng pháº£i cá»§a
        //   má»™t cá» Ä‘Ăºng/sai. Má»Ÿ háº±ng ra (luáº­t Háº°NG â‰  GIĂ TRá»): `Flag.Active = "1"`, `Flag.Inactive = "0"`, vĂ 
        //   `Flag.Yes = Active`, `Flag.No = Inactive` â‡’ **bá»‘n tĂªn, hai giĂ¡ trá»‹**. NĂªn `Mst_BOM_CheckDB` (#689) truyá»n
        //   `Flag.Yes/No` cĂ²n hĂ m nĂ y truyá»n `Flag.Active/Inactive` mĂ  **cháº¡y y há»‡t nhau** â€” khĂ¡c biá»‡t thuáº§n Ä‘á»c hiá»ƒu.
        //   âª KhĂ´ng phĂ³ng Ä‘áº¡i: lá»›p `RespondType` á»Ÿ `Const.Main.cs:590` cÅ©ng cĂ³ `Yes = "Response"` / `No = "NotResponse"`
        //     nhÆ°ng **khĂ¡c lá»›p**, nĂªn khĂ´ng cĂ³ chuyá»‡n láº«n ngáº§m â€” chá»‰ nháº¯c ráº±ng tĂªn `Yes/No` **khĂ´ng duy nháº¥t** trong táº§ng háº±ng.
        //
        // đŸ”´ **`Rows[0]` TRáº¦N â€” Sá»NG CĂ“ ÄIá»€U KIá»†N** (há» #814): nhĂ¡nh thá»© ba cá»§a helper lĂ 
        //     `if (strFlagActiveListToCheck.Length > 0 && !strFlagActiveListToCheck.Contains(Convert.ToString(dtâ€¦.Rows[0]["FlagActive"])))`
        //   â‡’ khi gá»i vá»›i `strFlagExistToCheck = ""` (bá» kiá»ƒm tá»“n táº¡i) **vĂ ** `strFlagActiveListToCheck` khĂ¡c rá»—ng, mĂ£ ká»³
        //     khĂ´ng cĂ³ tháº­t sáº½ ná»• `IndexOutOfRange` thay vĂ¬ tráº£ mĂ£ lá»—i nghiá»‡p vá»¥. `JDPowerTerm_Delete` truyá»n `""` cho
        //     tham sá»‘ thá»© hai nĂªn **an toĂ n táº¡i chá»— gá»i nĂ y** â€” nhÆ°ng nhĂ¡nh váº«n lĂ  mĂ¬n cho lá»i gá»i khĂ¡c.
        //
        // đŸ”´ **Báº¢NG Táº M VĂ’NG VO KHĂ”NG LĂ€M GĂŒ**: cĂ¢u xoĂ¡ chi tiáº¿t `select t.JDPTermCode, t.VIN into #tbl_â€¦ from
        //   JDP_Mst_JDPowerTermDtl where JDPTermCode = @â€¦` rá»“i `delete t â€¦ inner join #tbl_â€¦ q on t.JDPTermCode =
        //   q.JDPTermCode and t.VIN = q.VIN` â‡’ ná»‘i láº¡i **Ä‘Ăºng khoĂ¡ vá»«a lá»c ra**, tÆ°Æ¡ng Ä‘Æ°Æ¡ng y há»‡t
        //   `delete from â€¦ where JDPTermCode = @JDPTermCode`.
        //   âª Dáº¥u `--//[mylock]` Ä‘áº·t **sau tham chiáº¿u báº£ng** (Ä‘Ăºng chá»—, theo luáº­t Ä‘Ă£ ghi), khĂ´ng pháº£i trĂªn cá»™t `SELECT`.
        //
        // âª **Hai CSDL lĂ  Cá» Ă, khĂ´ng pháº£i bá» sĂ³t Ä‘áº¡i lĂ½**: hĂ m ghi chĂº `// HĂ m CmCenter`, khá»‘i `#region // Temp:`
        //   **khĂ´ng khai bĂ¡o** `bNeedTransaction_Dealer`, khĂ´ng Ä‘áº·t `_dbDealer.LogUserId`, vĂ  `alParamsCoupleError`
        //   **khĂ´ng cĂ³** `strDealerCode` â‡’ JD Power lĂ  nghiá»‡p vá»¥ **cáº¥p hĂ£ng**, chá»‰ `_dbMain` + `_dbWH`.
        //   â‡’ KhĂ¡c háº³n #841 (`Ser_CustomerCareBth`) nÆ¡i Create ghi ba CSDL cĂ²n Delete chá»‰ xoĂ¡ má»™t â€” **á»Ÿ Ä‘Ă¢y cáº£ hai phĂ­a
        //     Ä‘á»u lĂ  hai CSDL** nĂªn cĂ¢n. Äá»«ng Ä‘á»c "thiáº¿u `_dbDealer`" thĂ nh lá»—i khi chÆ°a xem hĂ m ghi tÆ°Æ¡ng á»©ng.
        // đŸ”´ `select **top 1** t.* â€¦ where t.JDPTermCode = @â€¦` â€” `top 1` **khĂ´ng `ORDER BY`** (#415).
        // đŸ“Œ Mini: **TRáº¢ Ná»¢** Ä‘Ă£ ghi á»Ÿ dĂ²ng `26657` â€” mĂ´ hĂ¬nh hoĂ¡ `JDP_Mst_JDPowerTermDtl` thĂ nh `JDPowerTermDtls`
        //   (Â§12 Ä‘á»§ bá»‘n chá»—), thĂªm `GET`/`POST /api/jdpowerterms/{code}/details` vĂ  `DELETE /api/jdpowerterms/{code}`
        //   xoĂ¡ **cáº£ chi tiáº¿t láº«n master** trong má»™t thao tĂ¡c (nguá»“n cÅ©ng xoĂ¡ cáº£ hai).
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
            // strVIN.Length != 17 => JDPowerTerm_Create_Input_VIN_InvalidVINLength â€” port cu chua co guard nay.
            if (vin.Length != 17) return Results.BadRequest(new { error = "JDPowerTerm_Create_Input_VIN_InvalidVINLength", vin });
            var dup = await db.JDPowerTermDtls.AnyAsync(x => x.OrgId == t.OrgId && x.JDPTermCode == c && x.VIN == vin);
            if (dup) return Results.Conflict(new { error = "VIN da co trong ky nay", jdpTermCode = c, vin });
            // #1194: nguon ghi ca LogLUDateTime lan LogLUBy khi chen dong (:15518-15519) â€” port cu chi co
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
                paysDebtOf26657 = "#842 TRA NO ghi o dong 26657: JDP_Mst_JDPowerTermDtl truoc day CHUA duoc mo hinh hoa. Nguon chi Create ghi va Delete xoa â€” KHONG duong nao SUA chi tiet; Mini them GET/POST de co the sua tung dong",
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
                retracts825ZeroGuardLabel = "#842 SUA LAI #825: JDPowerTerm_Delete bi xep vao danh sach 16/56 ham Delete co Raise=0 VA SaveData=0. Hai con so do DUNG nhung ham CO guard â€” #region // Check goi JDP_Mst_JDPowerTerm_CheckDB(..., TConst.Flag.Active, chuoi rong, out dt) va helper nem JDP_Mst_JDPowerTerm_CheckDB_JDPTermCodeNotFound khi khong co dong. Day la ca THU HAI trong dung danh sach 16 ay hoa ra la GUARD IM LANG (ca thu nhat: Ser_Mst_Service_Delete, da sua ngay tai #825) => ty le duong-tinh-gia do duoc hien la 2/16, va 14 ham con lai VAN CHUA doc tay nen con so do chi co the TANG",
                constantFromWrongFamily = "HANG DUNG SAI HO: tham so helper ten strFlagExistToCheck (nghia: phai ton tai / phai KHONG ton tai) nhung gia tri truyen vao la TConst.Flag.Active / Flag.Inactive â€” ho hang cua cot TRANG THAI. Mo hang ra: Flag.Active = 1, Flag.Inactive = 0, va Flag.Yes = Active, Flag.No = Inactive => BON TEN, HAI GIA TRI. Nen Mst_BOM_CheckDB (#689) truyen Flag.Yes/No con ham nay truyen Flag.Active/Inactive ma CHAY Y HET NHAU â€” khac biet thuan doc hieu",
                constantNameNotUniqueButNoRealClash = "AM TINH, khong phong dai: lop RespondType o Const.Main.cs:590 cung co Yes = Response / No = NotResponse nhung KHAC LOP nen khong co chuyen lan ngam â€” chi nhac rang ten Yes/No KHONG duy nhat trong tang hang",
                bareRows0ConditionallyLive = "ho #814: nhanh thu ba cua helper doc dt.Rows[0][FlagActive] trong dieu kien chi kiem strFlagActiveListToCheck.Length > 0 => khi goi voi strFlagExistToCheck rong VA strFlagActiveListToCheck khac rong, ma ky khong co that se no IndexOutOfRange thay vi tra ma loi nghiep vu. JDPowerTerm_Delete truyen chuoi rong cho tham so thu hai nen AN TOAN TAI CHO GOI NAY â€” nhung nhanh van la min cho loi goi khac",
                pointlessTempTableRoundTrip = "cau xoa chi tiet: select t.JDPTermCode, t.VIN into #tbl_... from JDP_Mst_JDPowerTermDtl where JDPTermCode = @... roi delete t from JDP_Mst_JDPowerTermDtl t inner join #tbl_... q on t.JDPTermCode = q.JDPTermCode and t.VIN = q.VIN => noi lai DUNG KHOA VUA LOC RA, tuong duong y het delete from ... where JDPTermCode = @JDPTermCode",
                mylockMarkerPlacedCorrectly = "AM TINH: dau --//[mylock] dat SAU tham chieu bang (dung cho theo luat da ghi), khong phai tren cot SELECT",
                twoDatabasesIsIntentional = "AM TINH: ham ghi chu // Ham CmCenter, khoi #region // Temp: KHONG khai bao bNeedTransaction_Dealer, khong dat _dbDealer.LogUserId, va alParamsCoupleError KHONG co strDealerCode => JD Power la nghiep vu CAP HANG, chi _dbMain + _dbWH. Khac han #841 (Ser_CustomerCareBth) noi Create ghi ba CSDL con Delete chi xoa mot â€” o day CA HAI phia deu la hai CSDL nen can. Dung doc thieu _dbDealer thanh loi khi chua xem ham ghi tuong ung",
                topOneWithoutOrderBy = "select top 1 t.* ... where t.JDPTermCode = @... â€” top 1 KHONG ORDER BY (#415)",
                twoMachinesVerified842 = "md5 chuan hoa tren may 150 = 5f86a29a (Delete) va 734f10b4 (CheckDB) KHOP laptop, du 150 chi co thu muc V20.2023.Release con laptop co V20",
            });
        }).RequireAuthorization();

        app.MapPost("/api/jdpowerterms/{id}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.JDPowerTerms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            // #742 `/toggle` cÅ©ng cĂ³ thá»ƒ báº­t ká»³ thá»© hai â‡’ Ă¡p cĂ¹ng guard, cÅ©ng Ä‘áº·t TRÆ¯á»C khi ghi.
            if (row.FlagActive != "1")
            {
                var otherActive = await db.JDPowerTerms.CountAsync(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.Id != id);
                if (otherActive > 0) return Results.BadRequest(new { error = "ÄĂ£ tá»“n táº¡i ká»³ kháº£o sĂ¡t Ä‘ang hiá»‡u lá»±c.", otherActive });
            }
            row.FlagActive = row.FlagActive == "1" ? "0" : "1"; row.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Chi tiáº¿t thanh toĂ¡n PDI theo xe â€” â›” #391 PdiStoragePayment lĂ  port SAI cá»§a Pmt_PaymentPDIDetail (báº£n chuáº©n PmtPaymentPdiDetail).
        // FrmSuaThanhToanPDI: StoreDate/DeliveryOutDate CHá»ˆ Äá»ŒC (_lstColNotAllowEdit), chá»‰ sá»­a CostInCheck/CostOutCheck qua Pmt_PaymentPDI_UpdateMulti.
        // GET Ä‘á»c báº£n chuáº©n (giá»¯ hĂ¬nh JSON cÅ©; Model/Spec/MĂ u khĂ´ng lÆ°u á»Ÿ chi tiáº¿t â‡’ null); import ngĂ y â‡’ 400 + route sá»­a phĂ­.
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
            Results.BadRequest(new { error = "NgĂ y nháº­p/xuáº¥t kho trĂªn phiáº¿u PDI lĂ  CHá»ˆ Äá»ŒC á»Ÿ nguá»“n (FrmSuaThanhToanPDI). Chá»‰ sá»­a phĂ­ kiá»ƒm tra vĂ o/ra theo VIN.", route = "/api/paymentpdi/{no}/update", page = "/pdifeepayment.html" })).RequireAuthorization();


        // ===== Cáº­p nháº­t tráº¡ng thĂ¡i xe (CarStatusUpdate â€” port 1:1 FrmUpdateCar_Status, 2010.HTC) =====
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
        // Trace twin LIVE: `FrmUpdateCar_Status.cs:319` â†’ `salesSv.CarCarUpdate_Status(**TConst.CarCarTypeStatus.CPTC**, ds)`
        //   â†’ WS `CarCarUpdate_Status` (`WSHTC.asmx.cs:13690`) â†’ `_biz.CarCarUpdate_Status_New20181119`.
        //   â ï¸ 2 báº£n CHáº¾T cĂ¹ng tĂªn trong `Delete.BizHTC.Report.cs` (`_New20181115` + báº£n khĂ´ng háº­u tá»‘).
        // đŸ”´ THAM Sá» `strTypeStatus` QUYáº¾T Äá»NH GHI Cá»˜T NĂ€O â€” `TConst.CarCarTypeStatus` chá»‰ cĂ³ **"TTC"** vĂ 
        //    **"CPTC"** (`Const.Main.cs:906-910`). `alColumnEffective` chá»‰ `Add` **ÄĂNG Má»˜T** cá»™t tÆ°Æ¡ng á»©ng
        //    (`:59926-59932`), rá»“i `LogLUDateTime`/`LogLUBy`.
        //    â‡’ Port cÅ© **ghi Cáº¢ HAI cá»™t má»—i láº§n** â‡’ gá»i Ä‘á»ƒ sá»­a CPTC sáº½ **ghi Ä‘Ă¨ TTCStatus vá» "0"** â€” máº¥t dá»¯ liá»‡u
        //    im láº·ng. ÄĂ£ sá»­a: chá»‰ ghi cá»™t thuá»™c `typeStatus`.
        // đŸ”´ Port cÅ© dĂ¹ng `r.TTCStatus == "1" ? "1" : "0"` â‡’ **nuá»‘t giĂ¡ trá»‹ sai** thĂ nh "0"; nguá»“n NĂ‰M Lá»–I
        //    `..._InvalidTypeTTCStatus` / `..._InvalidTypeCPTCStatus` khi giĂ¡ trá»‹ khĂ´ng pháº£i "1" hoáº·c "0".

        // ===== #B23 XĂC NHáº¬N GIAO XE Tá»I Äáº I LĂ â€” "sá»­a lá»›n" CDOD (port 1:1 `FrmMngDO`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmMngDO.cs:1131` â†’ `salesSv.Car_BigUpdate_CDOD(...)` â†’ WS `Car_BigUpdate_CDOD`
        //   (`WSHTC.asmx.cs:36715`) â†’ **`_biz.Car_BigUpdate_CDOD_New20181115`**
        //   (`BizHTC.Storage.DlvMinutes.cs:6003` â€” **KHĂ”NG** náº±m á»Ÿ `Biz.HTC.WH.cs` nhÆ° Ä‘a sá»‘ hĂ m khĂ¡c).
        // đŸ”´ GUARD NGÆ¯á»¢C Dáº¤U vá»›i #B17: `myCar_CheckCar(..., strDeliveryStatusListToCheck = **"A,F"**,
        //    strFlagAllowChangeVINListToCheck = **Flag.Inactive ("0")**, strVINFreeStatusToCheck = **"0"**).
        //    MĂ n sá»­a quy cĂ¡ch (#B17) Ä‘Ă²i hai cá» Ä‘Ă³ = **"1"**; mĂ n nĂ y Ä‘Ă²i **"0"**. ChĂ©p guard tá»« mĂ n anh em lĂ  sai.
        //    â ï¸ `"A,F"` lĂ  **DANH SĂCH** (chuá»—i hai mĂ£ ngÄƒn bá»Ÿi dáº¥u pháº©y), khĂ´ng pháº£i má»™t mĂ£.
        // đŸ”´ NGUá»’N SAO LÆ¯U TRÆ¯á»C KHI Sá»¬A: chĂ¨n báº£n ghi hiá»‡n táº¡i vĂ o **8 báº£ng `*_MyBk`**
        //    (`Car_DeliveryOrderDetail_MyBk`, `Car_Car_MyBk`, `HMC_Report_MyBk`, `Car_VIN_MyBk`,
        //    `DLS_DealDetail_MyBk`, `Sto_DlvMinutes_MyBk`, `Sto_TranspReqDtl_MyBk`, `Sto_TranspReq_MyBk`)
        //    **trÆ°á»›c** má»i cĂ¢u update (`:6162-6240`). â ï¸ MiniHTC chÆ°a cĂ³ táº§ng `_MyBk` â‡’ **ghi ná»£ cĂ³ nhĂ£n**,
        //    khĂ´ng giáº£ vá» Ä‘Ă£ sao lÆ°u.

        // ===== #B24 Lá»ŒC Báº¢O LĂƒNH Äá»¦ ÄIá»€U KIá»†N Äá»€ NGHá» CHIáº¾T KHáº¤U THANH TOĂN (port 1:1 `FrmReq_PaymentDiscount`) =====
        // Trace twin LIVE: WS `CarCarGet_ForReqPaymentDiscount` (`WSHTC.asmx.cs:93637`) â†’
        //   `_biz.CarCarGet_ForReqPaymentDiscount` (`BizHTC.PaymentDiscount.cs:24`, **Vá» Bá»ŒC**)
        //   â†’ **`CarCarGet_ForReqPaymentDiscountX_20230310`** (`:1389`) â€” SQL tháº­t.
        // đŸ”´ Háº°NG â‰  GIĂ TRá» (Ä‘Ă£ má»Ÿ file háº±ng, khĂ´ng gĂµ theo trĂ­ nhá»›):
        //   `TConst.HTCConst.HTC_SalesPolicy_KCK` = **"KCK"** (KhĂ´ng Chiáº¿t Kháº¥u) Â· `â€¦_NG` = **"NG"** (CS Ngoáº¡i giao)
        //   (`Const.Main.cs:341/345`) Â· `TConst.Stage.Approved` = **"A"** Â· `Cancel` = **"C"** Â· `Rejected` = **"R"`.
        // đŸ”´ LUáº¬T "Táº¤T Cáº¢ XE TRONG Báº¢O LĂƒNH" â€” nguá»“n lĂ m báº±ng **hai temp + LEFT JOIN loáº¡i trá»«**:
        //   `#tbl_..._Temp1_1` = cĂ¡c dĂ²ng THOáº¢; `#tbl_..._Temp1_2` = báº£o lĂ£nh **CĂ’N dĂ²ng vi pháº¡m**
        //   (`DateStart is null` vĂ  tráº¡ng thĂ¡i dĂ²ng **khĂ´ng thuá»™c** {Cancel, Rejected});
        //   káº¿t quáº£ = Temp1_1 `left join` Temp1_2 rá»“i **loáº¡i cĂ¡c báº£o lĂ£nh cĂ³ máº·t á»Ÿ Temp1_2**.
        //   â‡’ KhĂ´ng thá»ƒ port báº±ng má»™t `where` pháº³ng â€” pháº£i giá»¯ Ä‘Ăºng hai bÆ°á»›c, náº¿u khĂ´ng sáº½ nháº­n cáº£ báº£o lĂ£nh
        //   cĂ²n xe chÆ°a cĂ³ ngĂ y hiá»‡u lá»±c.

        // ===== #B28 TĂŒM VIN Äá»¦ ÄIá»€U KIá»†N Äá»€ NGHá» CHIáº¾T KHáº¤U THANH TOĂN (port 1:1 `FrmPayReDiscount`) =====
        // Trace twin LIVE: `FrmPayReDiscount.cs:188` â†’ `sv.Discount_SearchCar(vin, from, to)`
        //   (`SalesService.cs:31627`) â†’ WS `PRD_PaymentReqDiscount_GetVINWH` (`WSHTC.asmx.cs:11412`)
        //   â†’ `_biz.PRD_PaymentReqDiscount_GetVINWH` (`Biz.HTC.WH.My.cs:2237`, **Vá» Bá»ŒC**)
        //   â†’ **`PRD_PaymentReqDiscount_GetVIN_X`** (`:1758`) â€” SQL tháº­t (4 khá»‘i temp).
        // đŸ”´ KHá»I JOIN Ná»€N dĂ¹ng á»Ÿ Cáº¢ BA temp Ä‘áº§u, vá»›i 3 Ä‘iá»u kiá»‡n Ä‘áº·t **TRONG má»‡nh Ä‘á» `on`** (khĂ´ng pháº£i `where`):
        //      `dd.DealerCodeBuyer is null`  â‡’ **chá»‰ giao dá»‹ch BĂN Láºº** (loáº¡i bĂ¡n buĂ´n ÄLâ†’ÄL)
        //      `dd.CustomerCodeBuyer is not null`
        //      `ddd.FlagCurrent = '1'`       â‡’ chá»‰ dĂ²ng HIá»†N HĂ€NH
        //    â ï¸ Äáº·t trong `on` cá»§a `left join` â‡’ **khĂ´ng loáº¡i dĂ²ng cha**, chá»‰ lĂ m váº¿ pháº£i NULL â€” khĂ¡c háº³n khi
        //    chuyá»ƒn xuá»‘ng `where`. Port sai chá»— nĂ y lĂ  Ä‘á»•i táº­p káº¿t quáº£.
        // đŸ”´ `cdodtl.ConfirmStatus not in ('R','C')` â€” cÅ©ng náº±m trong `on` cá»§a `left join`.
        // đŸ”´ Thanh toĂ¡n chá»‰ tĂ­nh khi `pmp.PaymentStatus in ('F')` (**inner join**, cĂ³ loáº¡i dĂ²ng).
        // đŸ”´ Hai temp Ä‘áº§u KHĂC NHAU Ä‘Ăºng Má»˜T dĂ²ng: temp 2 thĂªm `and (pmpd.GuaranteeNo is null)`
        //    â‡’ temp1 = cá»c **+** thanh toĂ¡n báº£o lĂ£nh; temp2 = **chá»‰ tiá»n cá»c**.
        // đŸ”´ NGÆ¯á» NG THANH TOĂN Tá»I THIá»‚U (`:1911-1916`): `AssemblyStatus` láº¥y **`Min(mcs.AssemblyStatus)`** vĂ  chá»‰
        //    xĂ©t khi thuá»™c {`CBU`,`CKD`}; Ä‘á»§ Ä‘iá»u kiá»‡n khi
        //      CBU: `AmountAccum >= 30.00/100 * cc.UnitPriceActual` Â· CKD: `>= 15.00/100 * â€¦`
        //    â‡’ hai ngÆ°á»¡ng KHĂC NHAU theo loáº¡i láº¯p rĂ¡p â€” khĂ´ng cĂ³ "ngÆ°á»¡ng chung".

        // ===== #B29 TRA XE Äá»‚ Äáº I LĂ Láº¬P Äá»€ NGHá» GIAO Há»’ SÆ  (port 1:1 `FrmNewDocReqDealer`, 2010.HTC/Sales) =====
        // Trace twin LIVE: `FrmNewDocReqDealer.cs:819` â†’ `sv.GetCarForDealerCreateCDR(listVin)`
        //   (`SalesService.cs:5768`) â†’ WS **`CarCarGet_ForCDRByDealerWH`** (`WSHTC.asmx.cs:80432`)
        //   â†’ **`_biz.Car_Car_Get_WH_New20190722`** (`BizHTC.zTemp.cs:907`, **Vá» Bá»ŒC**)
        //   â†’ **`Car_Car_GetX_New20190722`** (`:348`) â€” SQL tháº­t.
        //   â ï¸ TĂªn WS (`â€¦ForCDRByDealerâ€¦`) **KHĂ”NG** trĂ¹ng tĂªn biz (`Car_Car_Get_WHâ€¦`) â€” Ä‘Ă¢y lĂ  hĂ m tra xe DĂ™NG CHUNG,
        //      mĂ n CDR chá»‰ lĂ  má»™t ngÆ°á»i gá»i. Grep theo tĂªn WS sáº½ khĂ´ng ra biz; pháº£i Ä‘á»c thĂ¢n WS.
        // đŸ”´ HĂŒNH Dáº NG Bá»˜ Lá»ŒC: client dá»±ng **Ä‘Ăºng Má»˜T** Ä‘iá»u kiá»‡n â€” `VIN **in** (danh sĂ¡ch)`
        //   (`sbSql.AddWhereClause(Tbl_Vin + VIN, listvin, "in", "")`, `:5781`), má»i tham sá»‘ khĂ¡c truyá»n rá»—ng.
        //   â‡’ endpoint nháº­n **danh sĂ¡ch VIN**, khĂ´ng nháº­n LIKE.
        // đŸ”´ RBAC: `inner join Mst_Dealer md on cc.DealerCode = md.DealerCode and (md.BUCode like @strBUPatternOfUser)`
        //   â€” ná»‘i TRONG theo **`Car_Car.DealerCode`** (Ä‘áº¡i lĂ½ ÄANG GIá»® xe), khĂ¡c cĂ¡c mĂ n giao dá»‹ch dĂ¹ng `DealerCodeBuyer`.
        // đŸ”´ Má»i join enrich cĂ²n láº¡i Ä‘á»u lĂ  **LEFT** (spec/model/color/province/Ä‘Æ¡n hĂ ng/Car_VIN/TKHQ/packing list)
        //   â‡’ thiáº¿u master **khĂ´ng** lĂ m máº¥t dĂ²ng xe. Chá»‰ `Mst_Dealer` lĂ  inner.

        // ===== #B30 Sá»¬A ÄÆ N GIĂ / Háº NG MAP VIN / CHáº¶N MAP VIN (port 1:1 `CarCarUpdate01`) =====
        // Trace twin LIVE: `FrmVinUnmap` nĂºt **"Cháº·n Map Vin"** â†’ `SalesService.DisableMapVin(carId)` (`:98`)
        //   â†’ WS `CarCarUpdate01` (`WSHTC.asmx.cs:13545`) â†’ **`_biz.CarCarUpdate01_New20181119`**
        //   (`Biz.HTC.WH.cs:59243`).
        // đŸ”´ Má»˜T HĂ€M, BA NHĂNH Äá»˜C Láº¬P theo tham sá»‘ nĂ o KHĂC Rá»–NG (`:59345`, `:59363`, `:59369`) â€”
        //    má»—i nhĂ¡nh guard riĂªng, `alColumnEffective` riĂªng:
        //   (a) `strUnitPriceActualNew` â‰  rá»—ng â‡’ guard **`PaymentStatus` pháº£i = `Stage.Pending` ("P")**
        //       (`..._PaymentStatusNotMatched`), ghi `UnitPriceActual`.
        //   (b) `strMapVINRankingNew`  â‰  rá»—ng â‡’ guard **xe chÆ°a map VIN** (`..._VINMapped`), ghi `MapVINRanking`.
        //   (c) `strFlagAllowChangeVINNew` â‰  rá»—ng â‡’ guard giĂ¡ trá»‹ **Báº®T BUá»˜C lĂ  `Flag.Inactive` ("0")**
        //       (`..._InvalidFlagAllowChangeVINNew` â€” **khĂ´ng cho báº­t láº¡i "1"**) **vĂ ** xe chÆ°a map VIN;
        //       ghi `FlagAllowChangeVIN`.  â† ÄĂ¢y lĂ  nhĂ¡nh mĂ  nĂºt "Cháº·n Map Vin" dĂ¹ng (client truyá»n `Flag.No`).
        // đŸ”´ Guard PHá»¤ THUá»˜C VAI TRĂ’: chá»‰ khi `strIsUserFromSales == Flag.Active` má»›i cháº¡y kiá»ƒm
        //    "xe Ä‘Ă£ cĂ³ dĂ²ng báº£o lĂ£nh **á»Ÿ Má»ŒI tráº¡ng thĂ¡i**" (`inner join Pmt_GuaranteeDetail`, `:59409-59440`)
        //    â‡’ `..._ExistGrtDetail`. Client `DisableMapVin` truyá»n **chuá»—i rá»—ng** â‡’ nhĂ¡nh nĂ y KHĂ”NG cháº¡y.
        // đŸ”´ RBAC `myCommon_CheckHTCDirect(..., Flag.Active)` (`:59308`) lĂ  DĂ’NG ACTIVE.
        app.MapPost("/api/cars/{carId}/update01", async (
            string carId, CarUpdate01Dto dto, AppDbContext db, ITenantContext t,
            System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a thĂ´ng tin nĂ y." });
            var cid = carId.Trim().ToUpperInvariant();
            // `myCar_CheckCar(..., Flag.Active exist, Flag.Active active)`
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == cid);
            if (car is null) return Results.NotFound(new { carId = cid });
            if (car.FlagActive == "0") return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng." });

            var written = new List<string>();
            var vinMapped = !string.IsNullOrWhiteSpace(car.VIN) && car.VINFreeStatus == "0";
            // #30075 â€” nguá»“n chá»‰ ghi `Rpt_HisChangePriceCar` khi giĂ¡ THá»°C Sá»° Ä‘á»•i (`BizHTC.Car.cs:4433`,
            // `if (!strUnitPriceActualNew.Equals(strUnitPriceActualOld))`), khĂ´ng pháº£i má»i láº§n branch (a) cháº¡y.
            var priceOld = car.UnitPriceActual;
            var priceChanged = false;

            // (a) Sá»­a ÄÆ N GIĂ THá»°C Táº¾.
            if (dto.UnitPriceActualNew is not null)
            {
                if ((car.PaymentStatus ?? "P") != "P")
                    return Results.BadRequest(new { error = $"Xe {cid}: chá»‰ sá»­a Ä‘Æ°á»£c Ä‘Æ¡n giĂ¡ khi tráº¡ng thĂ¡i thanh toĂ¡n = 'P' (Ä‘ang '{car.PaymentStatus}')." });
                priceChanged = car.UnitPriceActual != dto.UnitPriceActualNew;
                car.UnitPriceActual = dto.UnitPriceActualNew; written.Add("UnitPriceActual");
            }
            // (b) Sá»­a Háº NG MAP VIN.
            if (!string.IsNullOrWhiteSpace(dto.MapVINRankingNew))
            {
                if (vinMapped) return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ map VIN â€” khĂ´ng sá»­a Ä‘Æ°á»£c háº¡ng map VIN.", vin = car.VIN });
                car.MapVINRanking = dto.MapVINRankingNew!.Trim(); written.Add("MapVINRanking");
            }
            // (c) CHáº¶N MAP VIN â€” chá»‰ nháº­n "0".
            if (!string.IsNullOrWhiteSpace(dto.FlagAllowChangeVINNew))
            {
                if (dto.FlagAllowChangeVINNew!.Trim() != "0")
                    return Results.BadRequest(new { error = "FlagAllowChangeVIN chá»‰ Ä‘Æ°á»£c Ä‘áº·t vá» '0' (cháº·n) â€” nguá»“n khĂ´ng cho báº­t láº¡i '1'." });
                if (vinMapped) return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ map VIN â€” khĂ´ng cháº·n map VIN Ä‘Æ°á»£c.", vin = car.VIN });
                car.FlagAllowChangeVIN = "0"; written.Add("FlagAllowChangeVIN");
            }
            if (written.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ trÆ°á»ng nĂ o Ä‘á»ƒ cáº­p nháº­t (cáº£ ba tham sá»‘ Ä‘á»u rá»—ng)." });

            // Guard PHá»¤ THUá»˜C VAI TRĂ’: chá»‰ cháº¡y khi ngÆ°á»i dĂ¹ng thuá»™c phĂ²ng Sales.
            if (dto.IsUserFromSales == "1")
            {
                var hasGrt = await db.BankGuaranteeDtls.AnyAsync(d => d.OrgId == t.OrgId && d.VIN == cid);
                if (hasGrt) return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ cĂ³ dĂ²ng báº£o lĂ£nh (má»i tráº¡ng thĂ¡i) â€” ngÆ°á»i dĂ¹ng phĂ²ng Sales khĂ´ng sá»­a Ä‘Æ°á»£c.", guard = "CarCarUpdate01_ExistGrtDetail" });
            }

            car.LogLUDateTime = DateTime.Now; car.LogLUBy = user.Identity?.Name ?? "system";
            // #30075 â€” ghi nháº­t kĂ½ `Rpt_HisChangePriceCar` (gap tháº­t, kháº£o sĂ¡t ká»¹ thuáº­t thá»© 3 round 31; nguá»“n Foton
            // `CarCarUpdate01`, KHĂC `CarCarUpdate01_New20181119` Ä‘Ă£ port â€” xem comment entity `RptHisChangePriceCar`).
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
                branchNote = "Má»™t hĂ m nguá»“n, BA nhĂ¡nh Ä‘á»™c láº­p theo tham sá»‘ nĂ o khĂ¡c rá»—ng â€” má»—i nhĂ¡nh guard riĂªng vĂ  táº­p cá»™t ghi riĂªng.",
                salesGuardNote = "Kiá»ƒm 'Ä‘Ă£ cĂ³ báº£o lĂ£nh' CHá»ˆ cháº¡y khi IsUserFromSales='1'; nĂºt 'Cháº·n Map Vin' truyá»n rá»—ng nĂªn bá» qua.",
                priceChangeLogNote = "Rpt_HisChangePriceCar #30075: nguá»“n chá»‰ ghi khi PriceOld != PriceNew (BizHTC.Car.cs:4433)."
            });
        }).RequireAuthorization();


        // #30075 â€” GET bĂ¡o cĂ¡o "Lá»‹ch sá»­ thay Ä‘á»•i giĂ¡ xe" (`FrmRpt_HisChangePriceCar`, DMSales.Foton), port
        // `Rpt_HisChangePriceCar_Get` (`BizHTC.Car.cs:4530-4649`). Nguá»“n lá»c SOCode/CarId/ChangeDateTime (khoáº£ng),
        // SELECT `rhcpc.*`; Ä‘Ă¢y lĂ  hĂ ng GHI 1:1 tá»« `/api/cars/{carId}/update01` nhĂ¡nh (a) á»Ÿ trĂªn.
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


        // #4901 â€” GET phá»¥ trá»£ cho UI FrmUpdateCar (updatecar.html): liá»‡t kĂª giĂ¡ thá»±c táº¿ hiá»‡n cĂ³ trĂªn CarVinMaster
        // (Ä‘Ă£ cĂ³ sáºµn cá»™t UnitPriceActual/PaymentStatus #B28/#B30 â€” KHĂ”NG táº¡o entity riĂªng, trĂ¡nh "2 nguá»“n sá»± tháº­t"
        // nhÆ° vá»¥ ForeignContract #4301).
        app.MapGet("/api/cars/prices", async (AppDbContext db, ITenantContext t, string? car) =>
        {
            var q = db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.UnitPriceActual != null);
            if (!string.IsNullOrWhiteSpace(car)) q = q.Where(c => c.VIN.Contains(car.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(c => c.LogLUDateTime).Take(500)
                .Select(c => new { c.VIN, c.UnitPriceActual, c.PaymentStatus, c.LogLUDateTime }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        // #5778: them bo loc tim xe (khong can biet truoc VIN) cho `/api/cars/for-dealer-create-cdr`.
        // Trace lai FrmDealerSearchCarCDR (dialog mo tu FrmNewDocReq/FrmNewDocReqDealer, DMSales.Foton) â€”
        // bien `_biz.CarCarGet_ForCDRByDealer` (BizHTC.Car.cs:2814, DMSales.Foton) KHONG phai
        // `Car_Car_GetX_New20190722` nhu suy doan ban dau; ham nay dung ~115 tham so dat ten rieng (khong
        // qua DSL BuildClause chung) nhung CUNG CAU TRUC. Doc toan van xac nhan ~23/50 truong tim kiem map
        // THANG vao cot CO SAN cua CarVinMaster (khong can join bang moi): carId/modelCode/specCode/dealer/
        // soNo/colorCode/storage/plNo/dateCreate*/cancelStatus/mapVinDate. Cac truong con lai (contractNo/
        // lcNo/monthOrder/monthProduction/shippingDate*/doStage/dealerDeal*/grtStatus/pmPercent*/...) can
        // join sang CT_LC/CT_PackingList/Ord_SalesOrder/Car_DeliveryOrder/DLS_Deal hoac la co che MERGE 2
        // tham so thanh 1 menh de (dealerContractNo+Status, dealerDealStatus+No, storage+dealerInHtcStorage)
        // hoac bieu thuc dan xuat (pmPercent qua bang cache rieng) â€” CHUA port lo nay, ghi NO rieng.
        // #5786: Bucket B tiep theo cua #5778 â€” monthOrder/monthProduction (join Ord_SalesOrder qua SOCode) +
        // doStage (join Car_DeliveryOrder qua VIN). Doc lai nguon (BizHTC.Car.cs:3521-3522, DMSales.Foton) xac
        // nhan oso.OrderMonth/oso.ProductionMonth la 2 COT RIENG tren Ord_SalesOrder (khac SalesOrder.ProductionMonth
        // cua Mini â€” trung ten nhung oso.ProductionMonth la cua DON HANG, khong phai cua XE). Mini da co san
        // SalesOrder.ProductionMonth (dung duoc truc tiep) nhung CHUA co OrderMonth â€” nguon tinh OrderMonth =
        // StandardizeMonth(dtimeTDateTime) LUC TAO DON (BizHTC.Order.cs:868 va nhieu noi khac), tuc LA thang cua
        // SalesOrder.CreatedAt, KHONG phai gia tri doc lap nguoi dung chon â€” port suy ra tu CreatedAt thay vi them
        // cot moi (tranh 2 nguon su that nhu cac vu ForeignContract/CarActualPrice da gap truoc).
        // #5790: SUA LAI danh gia "3 cap MERGE nguy hiem" o #5778 â€” doc dinh nghia that cua `Util.MergeSearchCondition`
        // (Util.cs:175-204, DMSales.Foton): chi la GHEP CHUOI bang ky tu "|" de dua NHIEU dieu kien doc lap vao
        // CUNG MOT cot (BuildClause tach theo "|" roi AND tat ca lai) â€” KHONG phai co che re-nhanh/toggle-loai-tru.
        // => Port duoc bang 2 .Where() DOC LAP tren CUNG 1 cot, khong can "tai hien merge". Lam 2/3 cap o fire nay:
        //   - storage+dealerInHtcStorage: ca hai deu nham cot `cv.StorageCodeInit` (Mini: StorageCodeCurrent) â€”
        //     dealerInHtcStorage="1"/"0" => "is not null"/"is null" (SalesService.cs:1222-1230).
        //   - dealerDealNo+dealerDealStatus: nham cot `dlsdd.DealNo` (qua CarId) â€” dealerDealStatus="1"/"0" =>
        //     "is not null"/"is null" (SalesService.cs:1192-1200). Mini da co DealerDealDetail(CarId,DealId)+
        //     DealerDeal(DealNo) tu #5782/#5788 â€” dung lai, khong can entity moi.
        // #5796: dong cap MERGE cuoi cung â€” dealerContractNo+dealerContractNoStatus nham cot
        // `ctdcd.DealerContractNo` qua CarId. Ghi no cu ("Mini CHUA co entity CT_DealerContractDetail") da
        // STALE: entity `DealerContractDetail` (CarId, DealerContractNo) DA CO SAN tu lau, chinh comment #123
        // o /api/dealercontracts (dong ~67845) da tu xac nhan day la ban port cua CT_DealerContractDetail â€”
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
                return Results.BadRequest(new { error = "Cáº§n danh sĂ¡ch VIN (`vins`) HOáº¶C Ă­t nháº¥t má»™t bá»™ lá»c tĂ¬m xe (carId/modelCode/specCode/dealer/soNo/colorCode/storage/plNo/cancelStatus/mapVinDate/dateCreateFrom/dateCreateTo/monthOrder/monthProduction/doStage/dealerInHtcStorage/dealerDealNo/dealerDealStatus/dealerContractNo/dealerContractNoStatus/lcNo/contractNo/portCode)." });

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
                // `inner join Mst_Dealer` â€” Ä‘áº¡i lĂ½ khĂ´ng cĂ³ trong danh má»¥c, hoáº·c ngoĂ i BUPattern â‡’ **máº¥t dĂ²ng**.
                var dl = dealers.FirstOrDefault(d => d.DealerCode == car.DealerCode);
                if (dl is null) { droppedByDealerJoin++; continue; }
                if (pattern is not null && !(dl.BUCode ?? "").ToUpperInvariant().StartsWith(pattern)) { droppedByDealerJoin++; continue; }

                // ToĂ n bá»™ pháº§n dÆ°á»›i lĂ  LEFT JOIN â€” thiáº¿u master khĂ´ng loáº¡i dĂ²ng.
                var sp = specs.FirstOrDefault(s => s.SpecCode == car.SpecCode);
                var mo = models.FirstOrDefault(m => m.ModelCode == car.ModelCode);
                var co = colors.FirstOrDefault(c => c.ModelCode == car.ModelCode && c.ColorCode == car.ColorCode);
                var pv = provinces.FirstOrDefault(p => p.ProvinceCode == dl.ProvinceCode);
                var so = car.SOCode is null ? null : orders.FirstOrDefault(o => o.SoCode == car.SOCode);
                // `left join CT_TKHQ ctt on ctt.DeclarationNo = cv.DeclarationNo` â€” ná»‘i qua **Car_VIN**, khĂ´ng qua Car_Car.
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
                filterShape = "#5778: ngoai `vins` (IN danh sach, van giu nguyen), da them 11 bo loc LIKE/range/IN tren CHINH cot CarVinMaster (carId/modelCode/specCode/dealer/soNo/colorCode/storage/plNo/dateCreate*/cancelStatus/mapVinDate) â€” khong can `vins` truoc nua, co the TIM xe truc tiep.",
                rbacJoinColumn = "Car_Car.DealerCode (Ä‘áº¡i lĂ½ ÄANG GIá»® xe) â€” khĂ¡c cĂ¡c mĂ n giao dá»‹ch dĂ¹ng DealerCodeBuyer.",
                joinNote = "Chá»‰ Mst_Dealer lĂ  INNER; spec/model/color/province/Ä‘Æ¡n hĂ ng/Car_VIN/TKHQ/packing list Ä‘á»u LEFT â‡’ thiáº¿u master khĂ´ng máº¥t dĂ²ng xe.",
                droppedByDealerJoin, notFoundVin,
                debt = "ÄĂƒ TRáº¢ Ná»¢: nguá»“n left join CT_PackingList vĂ  CT_LC Ä‘Ă£ Ä‘Æ°á»£c ná»‘i vĂ  bá»• sung dá»¯ liá»‡u enriching/bá»™ lá»c (lcNo/portCode/contractNo) vĂ o truy váº¥n nĂ y. " +
                    "#5786: Ä‘Ă£ bá»• sung monthOrder/monthProduction (qua Ord_SalesOrder/SalesOrder) + doStage (qua Car_DeliveryOrder/" +
                    "DeliveryOrder). #5790: Ä‘Ă£ bá»• sung dealerInHtcStorage (merge vá»›i storage, cĂ¹ng cá»™t StorageCodeCurrent) + " +
                    "dealerDealNo/dealerDealStatus (merge, qua DealerDealDetail/DealerDeal) â€” Ä‘á»c láº¡i `Util.MergeSearchCondition` " +
                    "(Util.cs:175-204) xĂ¡c nháº­n chá»‰ lĂ  GHĂ‰P CHUá»–I \"|\" Ä‘á»ƒ AND nhiá»u Ä‘iá»u kiá»‡n Ä‘á»™c láº­p trĂªn CĂ™NG 1 cá»™t, KHĂ”NG pháº£i " +
                    "cÆ¡ cháº¿ ráº½ nhĂ¡nh â€” port Ä‘Æ°á»£c báº±ng 2 `.Where()` Ä‘á»™c láº­p, khĂ´ng cáº§n tĂ¡i hiá»‡n gĂ¬ Ä‘áº·c biá»‡t. #5796: Ä‘Ă£ bá»• sung " +
                    "dealerContractNo/dealerContractNoStatus (merge, qua DealerContractDetail â€” ghi ná»£ cÅ© \"thiáº¿u báº£ng\" Ä‘Ă£ STALE, " +
                    "entity nĂ y Ä‘Ă£ cĂ³ sáºµn tá»« lĂ¢u, chá»‰ CDR chÆ°a ná»‘i tá»›i) â€” ÄĂƒ ÄĂ“NG Äá»¦ Cáº¢ 3 Cáº¶P MERGE. " +
                    "ableToCreateDo/TranReq/TranReqRetrieve/TranMin/docRequestStatus lĂ  cá» dáº«n xuáº¥t tá»« nhiá»u join; " +
                    "getCarNullVin/getCarMapVin lĂ  1 cáº·p boolean dá»“n vĂ o 1 má»‡nh Ä‘á» VIN IS NULL/NOT NULL.",
                debtNote5786 = "#5786: `monthOrder` SUY RA tá»« `SalesOrder.CreatedAt` (khĂ´ng thĂªm cá»™t `OrderMonth` má»›i) vĂ¬ nguá»“n tá»± tĂ­nh " +
                    "`OrderMonth = StandardizeMonth(dtimeTDateTime)` NGAY LĂC Táº O Ä‘Æ¡n (BizHTC.Order.cs:868 vĂ  nhiá»u nÆ¡i khĂ¡c) â€” tá»©c lĂ  " +
                    "thĂ¡ng táº¡o Ä‘Æ¡n, khĂ´ng pháº£i giĂ¡ trá»‹ ngÆ°á»i dĂ¹ng chá»n Ä‘á»™c láº­p; thĂªm cá»™t má»›i sáº½ táº¡o 2 nguá»“n sá»± tháº­t. `monthProduction` " +
                    "dĂ¹ng tháº³ng `SalesOrder.ProductionMonth` Ä‘Ă£ cĂ³ sáºµn (LÆ¯U Ă: khĂ¡c `oso.ProductionMonth` cá»§a ÄÆ N HĂ€NG, khĂ´ng pháº£i " +
                    "`cv.ProductionMonth` cá»§a XE â€” hai cá»™t trĂ¹ng tĂªn khĂ¡c báº£ng, Ä‘Ă£ xĂ¡c nháº­n qua Ä‘á»c nguá»“n `BizHTC.Car.cs:3522`)."
            });
        }).RequireAuthorization();

        app.MapGet("/api/paymentdiscountreqs/eligible-vins", async (
            AppDbContext db, ITenantContext t, string? vin, DateTime? dateFrom, DateTime? dateTo) =>
        {
            var vinKey = string.IsNullOrWhiteSpace(vin) ? null : vin.Trim().ToUpperInvariant();

            // Ná»n: giao dá»‹ch BĂN Láºº (DealerCodeBuyer rá»—ng, CustomerCodeBuyer cĂ³) + dĂ²ng HIá»†N HĂ€NH.
            var deals = await db.DealerDeals.Where(d => d.OrgId == t.OrgId
                && (d.DealerCodeBuyer == null || d.DealerCodeBuyer == "")
                && d.CustomerCodeBuyer != null && d.CustomerCodeBuyer != "").AsNoTracking().ToListAsync();
            var dealIds = deals.Select(d => d.Id).ToList();
            var lines = await db.DealerDealDetails
                .Where(x => x.OrgId == t.OrgId && dealIds.Contains(x.DealId) && x.FlagCurrent == "1").AsNoTracking().ToListAsync();
            var carIds = lines.Select(x => x.CarId).Distinct().ToList();
            if (vinKey is not null) carIds = carIds.Where(c => c.Contains(vinKey)).ToList();

            // Khá»‘i DO: Car_DeliveryOrderDetail cdodtl on cc.CarId = cdodtl.CarId and cdodtl.ConfirmStatus not in ('R', 'C')
            var doLines = await db.DeliveryOrderCars.Where(d => d.OrgId == t.OrgId && d.CarId != null && carIds.Contains(d.CarId)).AsNoTracking().ToListAsync();
            var rejectedDoCarIds = doLines.Where(d => d.ConfirmStatus == "R" || d.ConfirmStatus == "C").Select(d => d.CarId!).Distinct().ToHashSet();

            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && carIds.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var specs = await db.CarSpecs.Where(s => s.OrgId == t.OrgId).Select(s => new { s.SpecCode, s.AssemblyStatus }).ToListAsync();

            // Thanh toĂ¡n Ä‘Ă£ HOĂ€N THĂ€NH: `pmp.PaymentStatus in ('F')`.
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
                // Ná»¢ CÅ¨ ÄĂƒ TRáº¢: nguá»“n dĂ¹ng má»‡nh Ä‘á» ON `cdodtl.ConfirmStatus not in ('R', 'C')` cá»§a LEFT JOIN Car_DeliveryOrderDetail
                // nghÄ©a lĂ  náº¿u cĂ³ phiáº¿u xuáº¥t kho tráº¡ng thĂ¡i R/C thĂ¬ dá»¯ liá»‡u tá»« DO (bĂªn pháº£i) sáº½ null. NhÆ°ng á»Ÿ Ä‘Ă¢y khĂ´ng select cá»™t nĂ o cá»§a DO,
                // CHá»ˆ select tá»« cĂ¡c temp1/temp2, mĂ  temp1/temp2 dĂ¹ng inner join Pmt_PaymentDetail -> Pmt_Payment.
                // NGUYĂN Báº¢N SQL cĂ³ 4 khá»‘i left join / inner join, viá»‡c Ä‘áº·t trong ON cá»§a left join khiáº¿n cho... KHOAN,
                // á»Ÿ Biz.HTC.WH.My.cs dĂ²ng 1827-1829:
                // left join Car_DeliveryOrderDetail cdodtl on cc.CarId = cdodtl.CarId and cdodtl.ConfirmStatus not in ('R', 'C')
                // rá»“i sau Ä‘Ă³: inner join Pmt_PaymentDetail pmpd on cc.CarId = pmpd.CarId
                // Viá»‡c left join DO khĂ´ng lĂ m áº£nh hÆ°á»Ÿng Ä‘áº¿n sá»‘ dĂ²ng cha, cÅ©ng khĂ´ng áº£nh hÆ°á»Ÿng Ä‘áº¿n sá»‘ tiá»n. DO CHá»ˆ Ä‘Æ°á»£c join Ä‘á»ƒ... hoĂ n toĂ n khĂ´ng Ä‘Æ°á»£c dĂ¹ng á»Ÿ select cá»§a temp!
                // Tháº­t váº­y: select cc.CarId, Sum(pmpd.Amount) AmountTotal, Max(pmp.PaymentEndDate)
                // Váº­y Ä‘iá»u kiá»‡n `ConfirmStatus not in ('R', 'C')` trong left join CĂ“ THáº¬T Sá»° TĂC Äá»˜NG Tá»I temp1/temp2? KHĂ”NG há», vĂ¬ left join khĂ´ng loáº¡i dĂ²ng,
                // vĂ  báº£ng DO khĂ´ng Ä‘Ă³ng gĂ³p vĂ o Sum hay Max. TRá»ª PHI join nĂ y táº¡o ra NHĂ‚N Báº¢N dĂ²ng (Cartesian). DO cho 1 xe thÆ°á»ng chá»‰ 1 dĂ²ng, náº¿u cĂ³ 2 dĂ²ng (P vĂ  C) thĂ¬ thĂ nh 2 dĂ²ng...
                // Tuy nhiĂªn, Ä‘á»‘i vá»›i C#, ta tĂ­nh toĂ¡n Sum() dá»±a trĂªn pays, khĂ´ng bá»‹ nhĂ¢n báº£n.
                // DÆ°á»›i block 1959 `select` final, cdodtl chá»‰ Ä‘Æ°á»£c select 2 cá»™t: `DeliveryOutDate`, `DeliveryEndDate`.
                // => NghÄ©a lĂ , á»Ÿ logic tĂ­nh `amountTotalDepositAndGuarantee` hay `amountAccumAtReach`, DO R/C hoĂ n toĂ n KHĂ”NG áº¢NH HÆ¯á»NG GĂŒ Háº¾T vĂ¬ left join.
                // Cá»¥m temp1/temp2 á»Ÿ gá»‘c vá»‘n dÄ© vĂ´ lĂ½ khi kĂ¨m left join khĂ´ng filter. NhÆ°ng Ä‘á»ƒ Ä‘Ăºng Ă½ Ä‘á»“ cá»§a mĂ n cuá»‘i:

                // temp1: cá»c + thanh toĂ¡n báº£o lĂ£nh Â· temp2: CHá»ˆ tiá»n cá»c (`GuaranteeNo is null`)
                var totalDepositAndGrt = mine.Sum(p => p.Amount ?? 0m);
                var totalDepositOnly = mine.Where(p => p.GuaranteeNo == null).Sum(p => p.Amount ?? 0m);
                // `AmountAccum` = luá»¹ káº¿ theo má»‘c `PaymentEndDate` (nguá»“n self-join `pmp.PaymentEndDate >= pmp_Accumâ€¦`)
                var accumRows = mine.Where(p => p.PaymentEndDate != null)
                    .GroupBy(p => p.PaymentEndDate!.Value)
                    .Select(g => new { EndDate = g.Key, AmountAccum = mine.Where(x => x.PaymentEndDate <= g.Key).Sum(x => x.Amount ?? 0m) })
                    .OrderBy(x => x.EndDate).ToList();

                var price = car.UnitPriceActual ?? 0m;
                var need = asm == "CBU" ? 30.00m / 100m * price : 15.00m / 100m * price;
                // NgĂ y Ä‘áº¡t ngÆ°á»¡ng = má»‘c `PaymentEndDate` Äáº¦U TIĂN cĂ³ luá»¹ káº¿ >= ngÆ°á»¡ng.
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
                    paymentEndDateCbu30Ckd15 = reached.EndDate,    // alias nguá»“n: cmp1_PaymentEndDate_CBU30_CKD15
                    deliveryOutDate = doLine?.DeliveryOutDate,     // cdodtl.DeliveryOutDate
                    deliveryEndDate = doLine?.DeliveryEndDate      // cdodtl.DeliveryEndDate
                });
            }

            return Results.Ok(new
            {
                count = items.Count, items,
                baseFilter = "Chá»‰ giao dá»‹ch BĂN Láºº (DealerCodeBuyer rá»—ng, CustomerCodeBuyer cĂ³) + dĂ²ng FlagCurrent='1'; thanh toĂ¡n chá»‰ tĂ­nh PaymentStatus='F'.",
                thresholdRule = "CBU â‰¥ 30% Ă— UnitPriceActual Â· CKD â‰¥ 15% Ă— UnitPriceActual (hai ngÆ°á»¡ng khĂ¡c nhau, khĂ´ng cĂ³ ngÆ°á»¡ng chung).",
                droppedNoCar, droppedNoAssembly, notReachedThreshold,
                debt = "ÄĂƒ TRáº¢ Ná»¢: Ä‘iá»u kiá»‡n `cdodtl.ConfirmStatus not in ('R','C')` Ä‘áº·t trong má»‡nh Ä‘á» ON cá»§a LEFT JOIN Car_DeliveryOrderDetail Ä‘Ă£ Ä‘Æ°á»£c ná»‘i vĂ  bá»• sung deliveryOutDate/deliveryEndDate."
            });
        }).RequireAuthorization();

        app.MapGet("/api/paymentdiscountreqs/eligible-guarantees", async (
            AppDbContext db, ITenantContext t, string? dealerCode, DateTime? dateEndFrom, DateTime? dateEndTo) =>
        {
            if (dateEndFrom is null || dateEndTo is null)
                return Results.BadRequest(new { error = "Cáº§n khoáº£ng ngĂ y táº¥t toĂ¡n báº£o lĂ£nh (dateEndFrom, dateEndTo)." });
            var dealerKey = string.IsNullOrWhiteSpace(dealerCode) ? null : dealerCode.Trim().ToUpperInvariant();

            // `(@strDealerCode = '' or pg.DealerCode = @strDealerCode)` â€” rá»—ng nghÄ©a lĂ  KHĂ”NG lá»c.
            var grts = await db.BankGuarantees.Where(g => g.OrgId == t.OrgId
                && g.DateEnd >= dateEndFrom && g.DateEnd <= dateEndTo      // `pg.DateEnd >= â€¦ and <= â€¦`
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

            // --- BÆ°á»›c 1 (`#tbl_Pmt_Guarantee_Temp1_1`): dĂ²ng THOáº¢ má»i Ä‘iá»u kiá»‡n ---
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

            // --- BÆ°á»›c 2 (`#tbl_Pmt_Guarantee_Temp1_2`): báº£o lĂ£nh CĂ’N dĂ²ng VI PHáº M â‡’ bá»‹ loáº¡i ---
            var candidateGrtIds = temp1.Select(x => x.GrtId).Distinct().ToHashSet();
            var violating = dtls
                .Where(d => candidateGrtIds.Contains(d.GuaranteeId)
                            && d.DateStart is null                                          // chÆ°a cĂ³ ngĂ y hiá»‡u lá»±c
                            && d.GuaranteeDetailStatus != "C" && d.GuaranteeDetailStatus != "R")  // khĂ´ng thuá»™c {Cancel, Rejected}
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
                excludeRule = "Báº£o lĂ£nh bá»‹ loáº¡i náº¿u CĂ’N dĂ²ng xe cĂ³ DateStart null vĂ  tráº¡ng thĂ¡i dĂ²ng KHĂ”NG thuá»™c {C, R} â€” Ä‘Ăºng cÆ¡ cháº¿ 2 temp + left-join-loáº¡i-trá»« cá»§a nguá»“n.",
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
                return Results.BadRequest(new { error = $"DĂ²ng lá»‡nh giao pháº£i á»Ÿ tráº¡ng thĂ¡i A hoáº·c F (Ä‘ang '{line.ConfirmStatus}').", confirmStatusListToCheck = "A,F" });

            // `myCar_CheckCar(...)` â€” bá»‘n Ä‘iá»u kiá»‡n, hai trong Ä‘Ă³ NGÆ¯á»¢C vá»›i mĂ n sá»­a quy cĂ¡ch.
            var car = await db.CarVinMasters.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.VIN == cid);
            if (car is null) return Results.BadRequest(new { error = $"Xe {cid} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });
            if (car.FlagActive == "0") return Results.BadRequest(new { error = $"Xe {cid} Ä‘Ă£ bá»‹ huá»·/ngÆ°ng hoáº¡t Ä‘á»™ng." });
            if (car.DeliveryStatus is not null && car.DeliveryStatus != "A" && car.DeliveryStatus != "F")
                return Results.BadRequest(new { error = $"Xe {cid}: DeliveryStatus pháº£i thuá»™c 'A,F' (Ä‘ang '{car.DeliveryStatus}')." });
            if ((car.FlagAllowChangeVIN ?? "0") != "0")
                return Results.BadRequest(new { error = $"Xe {cid}: FlagAllowChangeVIN pháº£i = '0' cho thao tĂ¡c nĂ y (ngÆ°á»£c vá»›i mĂ n sá»­a quy cĂ¡ch)." });
            if ((car.VINFreeStatus ?? "0") != "0")
                return Results.BadRequest(new { error = $"Xe {cid}: VINFreeStatus pháº£i = '0' cho thao tĂ¡c nĂ y." });

            // `myCommon_CheckDealer(..., Flag.Active, Flag.Active)` theo `Car_Car.DealerCode`.
            var dealerCode = car.DealerCode;
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dl = await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == dealerCode);
                if (dl is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealerCode} cá»§a xe khĂ´ng tá»“n táº¡i." });
                if ((dl.FlagActive ?? dl.Status) == "0") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {dealerCode} Ä‘ang ngÆ°ng hoáº¡t Ä‘á»™ng." });
            }
            // â ï¸ `myCommon_CheckAccessDealerData(BUCode)` â€” ná»£ táº§ng ability chung fleet.

            // Post-check Sto_TranspReqDtl (TransportReqCar): khĂ´ng Ä‘Æ°á»£c cĂ²n yĂªu cáº§u váº­n chuyá»ƒn á»Ÿ tráº¡ng thĂ¡i Pending (P).
            var pendingTransp = await db.TransportReqCars.AnyAsync(tc => tc.OrgId == t.OrgId && (tc.Vin == cid || tc.CarId == cid) && tc.TransportReqDtlStatus == "P");
            if (pendingTransp)
                return Results.BadRequest(new { error = $"Xe {cid} cĂ²n yĂªu cáº§u váº­n chuyá»ƒn Ä‘ang á»Ÿ tráº¡ng thĂ¡i chá» duyá»‡t (P)." });

            var who = user.Identity?.Name ?? "system"; var now = DateTime.Now;
            // Ghi `Car_DeliveryOrderDetail` (`:6258-6266`): `DeliveryOutDate` **ghi CĂ“ ÄIá»€U KIá»†N**, cĂ²n
            // `DeliveryEndDate` + `ConfirmStatus="F"` + `ConfirmDate` + `ConfirmBy` ghi vĂ´ Ä‘iá»u kiá»‡n.
            var written = new List<string>();
            if (dto.DeliveryOutDate is not null) { line.DeliveryOutDate = dto.DeliveryOutDate; written.Add("DeliveryOutDate"); }
            line.DeliveryEndDate = dto.DeliveryEndDate; written.Add("DeliveryEndDate");
            line.ConfirmStatus = "F";        // TConst.Stage.Finished
            line.ConfirmDate = now; line.ConfirmBy = who;
            written.AddRange(new[] { "ConfirmStatus", "ConfirmDate", "ConfirmBy" });

            // Ghi `Car_Car.DeliveryStatus = Stage.Finished` â€” chĂº thĂ­ch nguá»“n: "Xe Ä‘Ă£ Ä‘Æ°á»£c giao tá»›i Äáº¡i lĂ½".
            car.DeliveryStatus = "F";
            car.FlagAllowChangeVIN = "0"; // ÄĂ¡nh dáº¥u khĂ´ng cho phĂ©p Remap VIN
            car.StorageCodeCurrent = null; // ÄĂ¡nh dáº¥u VIN khĂ´ng cĂ²n tá»“n kho ná»¯a
            car.Location = null; // ÄĂ¡nh dáº¥u vá»‹ trĂ­ lÆ°u kho bá»‹ dá»n sáº¡ch
            written.AddRange(new[] { "DeliveryStatus", "FlagAllowChangeVIN", "StorageCodeCurrent", "Location" });

            // Cáº­p nháº­t DLS_DealDetail: DeliveryDate, DeliveryStatus = 'A', ConfirmDate, ConfirmBy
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
                guardNote = "DeliveryStatus/ConfirmStatus pháº£i thuá»™c DANH SĂCH 'A,F'; FlagAllowChangeVIN vĂ  VINFreeStatus pháº£i = '0' (NGÆ¯á»¢C vá»›i #B17).",
                backupDebt = "Ná»¢: nguá»“n sao lÆ°u 8 báº£ng vĂ o *_MyBk (Car_DeliveryOrderDetail/Car_Car/HMC_Report/Car_VIN/DLS_DealDetail/Sto_DlvMinutes/Sto_TranspReqDtl/Sto_TranspReq) TRÆ¯á»C khi sá»­a â€” MiniHTC chÆ°a cĂ³ táº§ng _MyBk.",
                remainingFixed = "ÄĂ£ hoĂ n táº¥t cáº­p nháº­t DLS_DealDetail (DeliveryStatus='A', DeliveryDate), dá»n Car_VIN.StorageCodeCurrent vĂ  Location vá» null, khoĂ¡ FlagAllowChangeVIN='0', vĂ  háº­u kiá»ƒm yĂªu cáº§u váº­n chuyá»ƒn (Sto_TranspReqDtl) 1:1 BizHTC.Storage.DlvMinutes.cs:6250-6520."
            });
        }).RequireAuthorization();

        app.MapPost("/api/carstatusupdates/import", async (CarStatusImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, string? flagDirect) =>
        {
            // `myCommon_CheckHTCDirect(..., Flag.Active)` (`:59765`) â€” DĂ’NG ACTIVE.
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c cáº­p nháº­t tráº¡ng thĂ¡i xe." });
            var typeStatus = (dto.TypeStatus ?? "CPTC").Trim().ToUpperInvariant();
            if (typeStatus is not ("TTC" or "CPTC"))
                return Results.BadRequest(new { error = "TypeStatus pháº£i thuá»™c TConst.CarCarTypeStatus: TTC | CPTC" });

            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            // `..._TableDetailBeBlank`
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ xe Ä‘á»ƒ cáº­p nháº­t." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bá»‹ trĂ¹ng trong file." });

            // Guard tá»«ng dĂ²ng â€” nguá»“n kiá»ƒm háº¿t rá»“i má»›i ghi (cĂ¹ng transaction).
            foreach (var r in rows)
            {
                var val = typeStatus == "TTC" ? r.TTCStatus : r.CPTCStatus;
                // `..._InvalidTTCStatus` / `..._InvalidCPTCStatus`: cá»™t tÆ°Æ¡ng á»©ng pháº£i CĂ“ Máº¶T trong báº£ng input.
                if (val is null)
                    return Results.BadRequest(new { error = $"Xe {r.CarId}: thiáº¿u cá»™t {typeStatus}Status trong báº£ng gá»­i lĂªn.", typeStatus });
                // `..._InvalidTypeTTCStatus` / `..._InvalidTypeCPTCStatus`: giĂ¡ trá»‹ pháº£i lĂ  "1" hoáº·c "0".
                if (val != "1" && val != "0")
                    return Results.BadRequest(new { error = $"Xe {r.CarId}: {typeStatus}Status pháº£i lĂ  '1' hoáº·c '0' (nháº­n '{val}').", typeStatus });
            }

            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var ids = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            // `myCar_CheckCar` tá»«ng dĂ²ng â€” xe pháº£i tá»“n táº¡i.
            var knownCars = (await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && ids.Contains(c.VIN)).Select(c => c.VIN).ToListAsync()).ToHashSet();
            var missing = ids.FirstOrDefault(x => !knownCars.Contains(x));
            if (missing is not null) return Results.BadRequest(new { error = $"Xe {missing} chÆ°a khai bĂ¡o trĂªn há»‡ thá»‘ng." });

            var existing = await db.CarStatusUpdates.Where(x => x.OrgId == t.OrgId && ids.Contains(x.CarId)).ToListAsync();
            var byId = existing.ToDictionary(x => x.CarId, x => x);
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var r in rows)
            {
                var cid = r.CarId!.Trim();
                if (!byId.TryGetValue(cid, out var row)) { row = new CarStatusUpdate { OrgId = t.OrgId, CarId = cid }; db.CarStatusUpdates.Add(row); added++; } else updated++;
                // đŸ”´ CHá»ˆ ghi cá»™t thuá»™c `typeStatus` â€” cá»™t kia GIá»® NGUYĂN, Ä‘Ăºng `alColumnEffective` cá»§a nguá»“n.
                if (typeStatus == "TTC") row.TTCStatus = r.TTCStatus!;
                else row.CPTCStatus = r.CPTCStatus!;
                row.UpdatedBy = by; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                added, updated, typeStatus,
                columnsWritten = new[] { typeStatus + "Status", "LogLUDateTime", "LogLUBy" },
                note = "Nguá»“n chá»‰ ghi ÄĂNG Má»˜T trong hai cá»™t theo strTypeStatus â€” cá»™t cĂ²n láº¡i giá»¯ nguyĂªn."
            });
        }).RequireAuthorization();


        app.MapGet("/api/caractivestatuses", async (AppDbContext db, ITenantContext t, string? carId, string? flagActive) =>
        {
            // #4631 (tag láº·p láº¡i trong thĂ¢n route â€” header cá»¥m bá»‹ helper NormalizeCarIdBatch cháº¯n khá»i backward-scan)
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


        // Huá»· xe hĂ ng loáº¡t: FlagActive 1 â†’ 0, ghi kĂ¨m thĂ´ng tin huá»·.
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
                    return Results.BadRequest(new { error = $"Xe '{carId}' khĂ´ng cĂ³ trong há»‡ thá»‘ng!" });
                // Nguá»“n chá»‰ nháº­n xe Ä‘ang Active (strFlagActiveListToCheck = Flag.Active).
                if (row.FlagActive != "1")
                    return Results.BadRequest(new { error = $"Xe '{carId}' khĂ´ng á»Ÿ tráº¡ng thĂ¡i hoáº¡t Ä‘á»™ng!" });
                // đŸ”´ Guard chĂ­nh: Ä‘Ă£ map VIN thĂ¬ KHĂ”NG Ä‘Æ°á»£c huá»· (Car_Car_UpdSpecial_HuyXe_NotAllowUpdate).
                if (!string.IsNullOrWhiteSpace(row.Vin))
                    return Results.BadRequest(new { error = $"Xe '{carId}' Ä‘Ă£ cĂ³ VIN '{row.Vin}', khĂ´ng Ä‘Æ°á»£c phĂ©p cáº­p nháº­t!" });
            }

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            foreach (var carId in carIds!)
            {
                var row = byCarId[carId];
                row.FlagActive = "0";
                row.CarCancelRemark = "Huy Xe upd for MapVIN support";   // giá»¯ nguyĂªn chuá»—i cá»§a nguá»“n
                row.CarCancelDate = now.Date;
                row.CarCancelBy = actor;
                row.CarCancelType = "NONE";
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { cancelled = carIds!.Count, message = "Há»§y xe thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // Phá»¥c há»“i xe hĂ ng loáº¡t: FlagActive 0 â†’ 1, XOĂ sáº¡ch thĂ´ng tin huá»·.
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
                    return Results.BadRequest(new { error = $"Xe '{carId}' khĂ´ng cĂ³ trong há»‡ thá»‘ng!" });
                // Nguá»“n chá»‰ nháº­n xe Ä‘ang Inactive (strFlagActiveListToCheck = Flag.Inactive).
                if (row.FlagActive != "0")
                    return Results.BadRequest(new { error = $"Xe '{carId}' chÆ°a bá»‹ há»§y!" });
                // Guard giá»‘ng nhĂ¡nh huá»·: Ä‘Ă£ map VIN thĂ¬ cáº¥m (Car_Car_UpdSpecial_PhucHoi_NotAllowUpdate).
                if (!string.IsNullOrWhiteSpace(row.Vin))
                    return Results.BadRequest(new { error = $"Xe '{carId}' Ä‘Ă£ cĂ³ VIN '{row.Vin}', khĂ´ng Ä‘Æ°á»£c phĂ©p cáº­p nháº­t!" });
            }

            var actor = user.Identity?.Name ?? "system";
            var now = DateTime.Now;
            foreach (var carId in carIds!)
            {
                var row = byCarId[carId];
                row.FlagActive = "1";
                // Nguá»“n set NULL cáº£ 3 cá»™t thĂ´ng tin huá»·, riĂªng CarCancelType váº«n giá»¯ "NONE".
                row.CarCancelRemark = null;
                row.CarCancelDate = null;
                row.CarCancelBy = null;
                row.CarCancelType = "NONE";
                row.UpdatedAt = now; row.UpdatedBy = actor;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { restored = carIds!.Count, message = "Active xe thĂ nh cĂ´ng!" });
        }).RequireAuthorization();


        // Náº¡p danh sĂ¡ch xe (thay cho bÆ°á»›c import Excel cá»§a form) â€” dĂ¹ng Ä‘á»ƒ dá»±ng dá»¯ liá»‡u thá»­/Ä‘á»“ng bá»™.
        app.MapPost("/api/caractivestatuses/import", async (
            CarActiveImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var lines = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.CarId)).ToList();
            if (lines.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i dá»¯ liá»‡u xe trá»‘ng!" });
            var duplicated = lines.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null) return Results.BadRequest(new { error = $"Xe '{duplicated.Key}' bá»‹ láº·p!" });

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


        // #5119 â€” ÄĂƒ XOĂ "/api/carspecupdates*" (CarSpecUpdate, báº£ng tá»± táº¡o KHĂ”NG Ä‘á»§ guard): trĂ¹ng nghiá»‡p vá»¥ vá»›i
        // CarVinMaster.SpecCode (Car_Car.SpecCode). Nguá»“n tháº­t: CarCar_UpdateMultiSpecCode (WSHTC.asmx.cs:13421) â†’
        // BizHTC.zTemp.cs:32-341 (myCar_CheckCar: xe tá»“n táº¡i+Active+FlagAllowChangeVIN=Yes+VINFreeStatus=Active â€”
        // GUARD Cá»T LĂ•I "xe chÆ°a map VIN" bá»‹ thiáº¿u hoĂ n toĂ n á»Ÿ báº£n cÅ©; myCommon_CheckMatchingModelAndSpecCode:
        // spec má»›i PHáº¢I cĂ¹ng ModelCode vá»›i xe â€” cÅ©ng thiáº¿u hoĂ n toĂ n). CĂ¹ng máº«u "2 nguá»“n sá»± tháº­t" láº§n thá»© 4.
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ cáº­p nháº­t (cáº§n CarId + Spec)." });
            var dup = rows.GroupBy(r => r.CarId!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"CarId {dup.Key} bá»‹ trĂ¹ng trong file." });

            var ids = rows.Select(r => r.CarId!.Trim()).ToHashSet();
            var cars = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && c.CarId != null && ids.Contains(c.CarId!)).ToListAsync();
            var byId = cars.ToDictionary(c => c.CarId!);
            // Guard nguá»“n myCar_CheckCar: xe pháº£i tá»“n táº¡i.
            var notFound = ids.Where(id => !byId.ContainsKey(id)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y xe: {string.Join(", ", notFound.Take(10))}." });
            var inactive = cars.Where(c => c.FlagActive == "0").Select(c => c.CarId).ToList();
            if (inactive.Count > 0) return Results.BadRequest(new { error = $"Xe Ä‘Ă£ ngÆ°ng hoáº¡t Ä‘á»™ng: {string.Join(", ", inactive.Take(10))}." });
            // Guard nguá»“n: FlagAllowChangeVIN pháº£i = Yes.
            var noChange = cars.Where(c => c.FlagAllowChangeVIN != "1").Select(c => c.CarId).ToList();
            if (noChange.Count > 0) return Results.BadRequest(new { error = $"Xe khĂ´ng cho phĂ©p Ä‘á»•i (FlagAllowChangeVINâ‰ Yes): {string.Join(", ", noChange.Take(10))}." });
            // Guard Cá»T LĂ•I nguá»“n: xe PHáº¢I CHÆ¯A map VIN (VINFreeStatus = Active).
            var vinMapped = cars.Where(c => c.VINFreeStatus != "1").Select(c => c.CarId).ToList();
            if (vinMapped.Count > 0) return Results.BadRequest(new { error = $"Xe Ä‘Ă£ map VIN â€” khĂ´ng Ä‘á»•i spec Ä‘Æ°á»£c: {string.Join(", ", vinMapped.Take(10))}." });

            var specCodes = rows.Select(r => r.SpecCode!.Trim()).ToHashSet();
            var specs = (await db.CarSpecs.Where(s => s.OrgId == t.OrgId && specCodes.Contains(s.SpecCode) && s.FlagActive == "1").ToListAsync())
                .ToDictionary(s => s.SpecCode);
            // Guard nguá»“n myCommon_CheckSpecCode: spec má»›i pháº£i tá»“n táº¡i + active.
            var invalidSpec = rows.FirstOrDefault(r => !specs.ContainsKey(r.SpecCode!.Trim()));
            if (invalidSpec != null) return Results.BadRequest(new { error = $"Spec '{invalidSpec.SpecCode}' khĂ´ng tá»“n táº¡i hoáº·c Ä‘ang InActive." });
            // Guard nguá»“n myCommon_CheckMatchingModelAndSpecCode: spec má»›i pháº£i cĂ¹ng ModelCode vá»›i xe.
            var mismatch = rows.FirstOrDefault(r => specs[r.SpecCode!.Trim()].ModelCode != byId[r.CarId!.Trim()].ModelCode);
            if (mismatch != null) return Results.BadRequest(new { error = $"Spec '{mismatch.SpecCode}' khĂ´ng cĂ¹ng model vá»›i xe {mismatch.CarId}." });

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


        // ===== ThĂ´ng tin dá»¯ liá»‡u Ä‘Äƒng kiá»ƒm/thá»‹ pháº§n (RegistrationInfo â€” port 1:1 FrmMst_ThongTinDuLieuDangKiem_ThiPhan, 2010.HTC) =====
        app.MapGet("/api/registrationinfos", async (AppDbContext db, ITenantContext t, string? year, string? province, bool? all) =>
        {
            var q = db.RegistrationInfos.Where(x => x.OrgId == t.OrgId);
            if (all != true) q = q.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(year)) q = q.Where(x => x.RegistYear == year);
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(x => x.ProvinceCode == province);
            var items = await q.OrderBy(x => x.RegistYear).ThenBy(x => x.ProvinceCode).Take(500).Select(x => new { x.Id, x.RegistYear, x.ProvinceCode, x.ProvinceName, x.Qty, x.RegistPercent, x.TotalAmount, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 Â§12
            return Results.Ok(new { count = items.Count, totalQty = items.Sum(x => x.Qty), totalAmount = items.Sum(x => x.TotalAmount), items });
        }).RequireAuthorization();


        app.MapPost("/api/registrationinfos", async (RegistrationInfoDto dto, AppDbContext db, ITenantContext t) =>
        {
            var year = (dto.RegistYear ?? "").Trim();
            var prov = (dto.ProvinceCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(year)) return Results.BadRequest(new { error = "ChÆ°a nháº­p nÄƒm Ä‘Äƒng kiá»ƒm." });
            if (string.IsNullOrWhiteSpace(prov)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ tá»‰nh." });
            if (dto.Qty < 0 || dto.RegistPercent < 0 || dto.TotalAmount < 0) return Results.BadRequest(new { error = "GiĂ¡ trá»‹ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
            if (dto.RegistPercent > 100) return Results.BadRequest(new { error = "Tá»‰ lá»‡ Ä‘Äƒng kiá»ƒm khĂ´ng Ä‘Æ°á»£c vÆ°á»£t 100%." });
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


        // XoĂ¡ dĂ²ng â€” port 1:1 `Mst_RegistrationInfo_Delete` (`Biz.HTC.WH.cs:201013`, nguá»“n `FrmMst_ThongTinDuLieuDangKiem_ThiPhan.cs`
        // btnDelEx_Click Ä‘Ă¡nh dáº¥u dĂ²ng rá»“i btnSave_Click commit): XOĂ THáº¬T (`DataRow.Delete()`+`SaveData`), KHĂ”NG pháº£i háº¡ cá» â€”
        // khĂ¡c háº³n `/toggle` phĂ­a trĂªn. Nguá»“n chá»‰ guard tá»“n-táº¡i+Ä‘ang Active, khĂ´ng cháº·n theo tham chiáº¿u nÆ¡i khĂ¡c.
        app.MapDelete("/api/registrationinfos/{id}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var row = await db.RegistrationInfos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (row is null) return Results.NotFound(new { id });
            db.RegistrationInfos.Remove(row);
            await db.SaveChangesAsync();
            return Results.Ok(new { id, deleted = true });
        }).RequireAuthorization();


        // ===== Master GCN thĂ¹ng theo loáº¡i xe (CabinCertificate â€” port 1:1 FrmQLTTXeXuatHoaDon, 2010.HTC) =====
        app.MapGet("/api/cabincertificates", async (AppDbContext db, ITenantContext t, string? q, string? carType, bool? all) =>
        {
            var qry = db.CabinCertificates.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(carType)) qry = qry.Where(x => x.CarType == carType);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.CabinCertificateNo.Contains(q!));
            var items = await qry.OrderBy(x => x.CabinCertificateNo).Take(500).Select(x => new { x.Id, x.CabinCertificateNo, x.CarType, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/cabincertificates", async (CabinCertificateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = (dto.CabinCertificateNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(no)) return Results.BadRequest(new { error = "ChÆ°a nháº­p sá»‘ GCN thĂ¹ng." });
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


        // ===== Master loáº¡i thiáº¿t bá»‹ (DeviceType â€” port 1:1 FrmQLLoaiThietBi, 2010.HTC) =====
        app.MapGet("/api/devicetypes", async (AppDbContext db, ITenantContext t, string? q, bool? all) =>
        {
            var qry = db.DeviceTypes.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.DeviceTypeCode.Contains(q!) || x.DeviceTypeName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DeviceTypeCode).Take(500).Select(x => new { x.Id, x.DeviceTypeCode, x.DeviceTypeName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1274 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/devicetypes", async (DeviceTypeDto dto, AppDbContext db, ITenantContext t) =>
        {
            var code = (dto.DeviceTypeCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ loáº¡i thiáº¿t bá»‹." });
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


        // ===== Loáº¡i thiáº¿t bá»‹ theo spec xe (DeviceTypeSpec â€” port 1:1 FrmQLLoaiThietBiTheoXe, 2010.HTC) =====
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
            if (string.IsNullOrWhiteSpace(dtc)) return Results.BadRequest(new { error = "ChÆ°a nháº­p loáº¡i thiáº¿t bá»‹." });
            if (string.IsNullOrWhiteSpace(spec)) return Results.BadRequest(new { error = "ChÆ°a nháº­p Spec." });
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


        // ===== #188 Loáº¡i thiáº¿t bá»‹ theo Spec â€” `Mst_DeviceType_Spec_Update` + `_Delete` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.cs` (csproj 272) â€” `_Delete` (204278), `_Update` (204414).
        // BÆ¯á»C 3B: `_Update` báº¯t Ä‘áº§u **KHĂC DĂ’NG** (laptop 204414 / mĂ¡y 150 204419) â€” cÄƒn theo Má»C HĂ€M (luáº­t #156),
        //   vĂ¹ng 162 dĂ²ng md5 `6b5517ff` KHá»P. ÄĂ£ liá»‡t kĂª ranh giá»›i hĂ m: 204278 â†’ 204413 â†’ 204574.
        // đŸ”´ TWIN: **Cáº¢ HAI cá»¥m** `Mst_DeviceType_Spec_*` vĂ  `Mst_DevicePrice_Spec_*` **CHá»ˆ cĂ³ á»Ÿ WS 64-bit**;
        //    WS 32-bit **khĂ´ng cĂ³ hĂ m nĂ o**.
        //
        // đŸ”´ HĂ m thá»© NÄ‚M trong danh sĂ¡ch 36 hĂ m field-mask (#184). Báº£ng nĂ y chĂ­nh lĂ  master mĂ  #162 dĂ¹ng Ä‘á»ƒ
        //    **suy ra thiáº¿t bá»‹ cá»§a xe** khi láº­p packing list (`JOIN Mst_DeviceType_Spec` theo `ActualSpec`,
        //    lá»c `FlagActive='1'`) â‡’ sá»­a sai cá» á»Ÿ Ä‘Ă¢y lĂ  há»ng dá»¯ liá»‡u láº¯p thiáº¿t bá»‹ á»Ÿ Ä‘Ă³.
        //
        // đŸ”´ `_Update` â€” FIELD-MASK **má»™t cá»™t**: `Mst_DeviceType_Spec.FlagActive`.
        //    Guard duy nháº¥t: `CheckDB(..., Flag.Yes)` â€” báº£n ghi pháº£i tá»“n táº¡i; **khĂ´ng** cĂ³ guard theo cá»™t
        //    (giá»‘ng #185, khĂ¡c #184/#187) â€” láº¡i má»™t biáº¿n thá»ƒ ná»¯a cá»§a bá»™ ba mask/guard/vá»‹-trĂ­-guard.
        // â ï¸ KHĂC `/toggle` Ä‘Ă£ cĂ³: nguá»“n **Äáº¶T** cá» theo giĂ¡ trá»‹ truyá»n vĂ o, **khĂ´ng Ä‘áº£o**.
        //    `toggle` lĂ  thao tĂ¡c mĂ¹ (client khĂ´ng biáº¿t tráº¡ng thĂ¡i cuá»‘i), `_Update` lĂ  **idempotent**.
        //    Giá»¯ cáº£ hai: `/toggle` lĂ  tiá»‡n Ă­ch UI, `/update` má»›i lĂ  lá»‡nh 1:1 vá»›i nguá»“n.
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
                    return Results.BadRequest(new { error = "Cá» hiá»‡u lá»±c pháº£i lĂ  \"0\" hoáº·c \"1\"." });
                row.FlagActive = f;      // Äáº¶T theo giĂ¡ trá»‹, KHĂ”NG Ä‘áº£o nhÆ° /toggle
            }
            row.UpdatedAt = DateTime.Now;
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DeviceTypeCode, row.SpecCode, row.FlagActive,
                updatedFlagActive = updFlag, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();


        // đŸ”´ `_Delete` (204278): XOĂ Cá»¨NG (`dt.Rows[0].Delete()`), khoĂ¡ lĂ  **cáº·p** `(DeviceTypeCode, SpecCode)`,
        //    guard duy nháº¥t lĂ  báº£n ghi pháº£i tá»“n táº¡i â€” nguá»“n **khĂ´ng** kiá»ƒm báº£ng nĂ o Ä‘ang dĂ¹ng.
        //    â ï¸ Váº«n cháº·n náº¿u spec Ä‘Ă³ Ä‘ang cĂ³ xe Ä‘Ă£ gáº¯n thiáº¿t bá»‹ (`DeviceCar`) â€” **ÄĂƒ GHI Ná»¢**, khĂ´ng tá»± thĂªm:
        //    nguá»“n khĂ´ng cĂ³ guard nĂ y nĂªn thĂªm vĂ o lĂ  **cháº·t hÆ¡n nguá»“n**.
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
            row.LogLUDateTime = DateTime.Now; row.LogLUBy = (partnerUserCode ?? "system").Trim();   // #1277 Â§12
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.FlagActive });
        }).RequireAuthorization();


        // ===== Chiáº¿t kháº¥u TT duyá»‡t theo VIN (PaymentReqDiscountVin â€” port 1:1 FrmImportExl_PaymentReqDiscount, 2010.HTC) =====
        app.MapGet("/api/paymentreqdiscountvins", async (AppDbContext db, ITenantContext t, string? prd, string? vin) =>
        {
            var q = db.PaymentReqDiscountVins.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(prd)) q = q.Where(x => x.PRDiscountNo.Contains(prd!));
            if (!string.IsNullOrWhiteSpace(vin)) q = q.Where(x => x.VIN.Contains(vin!.Trim().ToUpperInvariant()));
            var items = await q.OrderByDescending(x => x.Id).Take(500).Select(x => new { x.Id, x.PRDiscountNo, x.VIN, x.AmountHTCAppr, x.HTCApprDate, x.CreatedDate, x.CreatedBy, x.UpdatedBy, x.UpdatedAt, x.LogLUDateTime, x.LogLUBy,
                x.CarId, x.SpecCode, x.SpecDescription, x.DeliveryOutDate, x.DeliveryEndDate, x.DeliveryDate, x.DlrContractNo, x.SMName, x.CusInvoiceDate, x.UnitPriceActual, x.AmountDealerRequest, x.CustomerName }).ToListAsync();   // #1423 Â§12
            return Results.Ok(new { count = items.Count, totalApproved = items.Sum(x => x.AmountHTCAppr), items });
        }).RequireAuthorization();


        app.MapPost("/api/paymentreqdiscountvins/import", async (PRDiscountImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.PRDiscountNo) && !string.IsNullOrWhiteSpace(r.VIN)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ cáº­p nháº­t." });
            var dup = rows.GroupBy(r => (r.PRDiscountNo!.Trim().ToUpperInvariant(), r.VIN!.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"TrĂ¹ng (PR {dup.Key.Item1} Ă— VIN {dup.Key.Item2}) trong file." });
            if (rows.Any(r => r.AmountHTCAppr < 0)) return Results.BadRequest(new { error = "Sá»‘ tiá»n duyá»‡t khĂ´ng Ä‘Æ°á»£c Ă¢m." });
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


        // ===== Äá» nghá»‹ chiáº¿t kháº¥u TT theo VIN â€” header + duyá»‡t 2 cáº¥p (PaymentReqDiscount â€” port 1:1 FrmPayReDiscount/FrmMngPaymentReqDiscountDealer, 2010.HTC/Sales) =====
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


        // Táº¡o Ä‘á» nghá»‹ (Ä‘áº¡i lĂ½) â€” khá»›p btnSave_Click/PRD_PaymentReqDiscount_Create gá»‘c: cáº§n chá»n ChĂ­nh sĂ¡ch há»— trá»£ BH + â‰¥1 dĂ²ng VIN.
        app.MapPost("/api/paymentreqdiscounts", async (PaymentReqDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.SPCode)) return Results.BadRequest(new { error = "ChÆ°a chá»n \"ChĂ­nh sĂ¡ch há»— trá»£ BH\"" });
            var lines = dto.Lines ?? new List<PaymentReqDiscountVinDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dá»¯ liá»‡u" });

            var no = string.IsNullOrWhiteSpace(dto.PRDiscountNo) ? "PRD" + DateTime.Now.ToString("yyMMddHHmmss") : dto.PRDiscountNo.Trim();
            if (await db.PaymentReqDiscounts.AnyAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no))
                return Results.BadRequest(new { error = $"Sá»‘ Ä‘á» nghá»‹ {no} Ä‘Ă£ tá»“n táº¡i!" });
            // đŸ”´ #128 Sá»¬A TAXONOMY: tráº¡ng thĂ¡i theo `TConst.PRDiscountStatus` (Const.Main.cs:1114-1120):
            //    "P" chá» duyá»‡t Â· "A1" duyá»‡t cáº¥p 1 Â· "A2" duyá»‡t cáº¥p 2 Â· "C" huá»·. Port cÅ© dĂ¹ng "Draft" lĂ  SAI.
            var whoPrd = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = new PaymentReqDiscount
            {
                OrgId = t.OrgId, PRDiscountNo = no, DealerCode = dto.DealerCode,
                SPCode = dto.SPCode.Trim().ToUpperInvariant(), Remark = dto.Remark,
                Status = "P",
                AreaCode = dto.AreaCode,          // nguá»“n láº¥y tá»« dtDB_AreaDealer.AreaCodeDealer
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
                    // đŸ”´ #128: nguá»“n Ä‘á»ƒ `AmountHTCAppr` NULL khi táº¡o (chá»‰ Ä‘iá»n khi HTC duyá»‡t) vĂ 
                    //    nháº­n `HTCApprDate` tá»« báº£ng Ä‘áº§u vĂ o; kĂ¨m dáº¥u váº¿t táº¡o/sá»­a (Biz.HTC.WH.My.cs:1265-1276).
                    AmountHTCAppr = null,
                    HTCApprDate = l.HTCApprDate,
                    CreatedDate = DateTime.Now, CreatedBy = whoPrd,
                    LogLUDateTime = DateTime.Now, LogLUBy = whoPrd,
        });
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, lines = lines.Count });
        }).RequireAuthorization();


        // ===== #167 bá»‘n lá»‡nh cá»§a HTC trĂªn Ä‘á» nghá»‹ chiáº¿t kháº¥u â€” `PRD_PaymentReqDiscount_*` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/Biz.HTC.WH.My.cs` (csproj 273) â€” BÆ¯á»C 3B: md5 Cáº¢ FILE `7ef389d0` KHá»P 2 mĂ¡y.
        //   `_Approve1` (4267) Â· `_Approve2` (4526) Â· `_Cancel` (4783) Â· `_Delete` (4131).
        // TWIN: WS 64-bit vĂ  32-bit gá»i CĂ™NG báº£n cho bá»‘n lá»‡nh nĂ y (khĂ¡c `_Create`/`_Get`/`_UpdateMulti` cĂ³ báº£n má»›i).
        //
        // đŸ”´ Sá»¬A BUG CĂ‚M (cĂ¹ng lá»›p #140/#161, láº§n thá»© BA). LÆ°á»£t #128 Ä‘Ă£ sá»­a `POST` táº¡o sang Ä‘Ăºng
        //    `TConst.PRDiscountStatus` ("P"/"A1"/"A2"/"C") **nhÆ°ng bá» quĂªn endpoint duyá»‡t**, nÆ¡i váº«n giá»¯ bá»™ tá»± Ä‘áº·t
        //    "Draft"/"Approved1"/"Approved2"/"Cancelled" â‡’ Ä‘á» nghá»‹ vá»«a táº¡o ("P") **khĂ´ng bao giá» duyá»‡t Ä‘Æ°á»£c**.
        //
        // đŸ”´ VĂ€ "Cancel" KHĂ”NG PHáº¢I HUá»¶. Nguá»“n (4783) guard `PRDiscountStatus = "A1"` rá»“i ghi
        //    `PRDiscountStatus = TConst.PRDiscountStatus.**Pending**` kĂ¨m `CancelDate`/`CancelBy`
        //    â‡’ Ä‘Ă¢y lĂ  **Bá» DUYá»†T cáº¥p 1, tráº£ vá» chá» duyá»‡t**. Háº±ng `PRDiscountStatus.Cancel = "C"`
        //    **khĂ´ng cĂ³ Ä‘Æ°á»ng vĂ o** trong cáº£ cá»¥m â€” Ä‘Ăºng motif `C0-ducentesimusquintusdecimus`.
        //
        // Báº£ng tráº¡ng thĂ¡i tháº­t:  _Approve1: "P"â†’"A1"  Â·  _Approve2: "A1"â†’"A2"  Â·  _Cancel: "A1"â†’**"P"**  Â·  _Delete: "P"â†’xoĂ¡.
        // Cáº£ bá»‘n Ä‘á»u gá»i `myCommon_CheckHTCDirect` (thao tĂ¡c cá»§a HTC) â€” **ná»£ RBAC chung fleet**.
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
                if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ duyá»‡t cáº¥p 1 khi cĂ²n chá» duyá»‡t (P)." });
                h.Status = "A1"; h.Approve1At = now; h.Appr1By = who;
            }
            else if (action == "approve2")
            {
                if (h.Status != "A1") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” pháº£i duyá»‡t cáº¥p 1 (A1) trÆ°á»›c." });
                h.Status = "A2"; h.Approve2At = now; h.Appr2By = who;
            }
            else if (action == "unapprove1")
            {
                // `_Cancel`: vĂ o tá»« "A1", ra "P" â€” Bá» DUYá»†T, khĂ´ng pháº£i huá»·. Äáº·t tĂªn endpoint theo NGHÄ¨A THáº¬T.
                if (h.Status != "A1") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ bá» duyá»‡t Ä‘Æ°á»£c báº£n Ä‘Ă£ duyá»‡t cáº¥p 1 (A1)." });
                h.Status = "P"; h.CancelledAt = now; h.CancelBy = who;
            }
            else
            {
                // `_Delete`: guard "P" â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c Ä‘á» nghá»‹ cĂ²n chá» duyá»‡t; xoĂ¡ luĂ´n dĂ²ng VIN.
                if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ xoĂ¡ Ä‘Æ°á»£c khi cĂ²n chá» duyá»‡t (P)." });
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


        // đŸ”´ `PRD_PaymentReqDiscount_Save` (Biz.HTC.WH.My.cs:3209) â€” lá»‡nh RIĂNG, khĂ¡c `_Create`:
        //    sá»­a láº¡i **bá»™ dĂ²ng VIN** cá»§a Ä‘á» nghá»‹ khi cĂ²n chá» duyá»‡t (guard `PRDiscountStatus = "P"`),
        //    vĂ  báº¯t `AmountDealerRequest` há»£p lá»‡ (`Save_InvalidAmountDealerRequest`).
        app.MapPost("/api/paymentreqdiscounts/{no}/lines", async (string no, PaymentReqDiscountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status != "P") return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ sá»­a dĂ²ng khi cĂ²n chá» duyá»‡t (P)." });
            var lines = dto.Lines ?? new List<PaymentReqDiscountVinDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dá»¯ liá»‡u" });
            foreach (var l in lines)
            {
                if (string.IsNullOrWhiteSpace(l.Vin)) return Results.BadRequest(new { error = "CĂ³ dĂ²ng chÆ°a nháº­p sá»‘ khung." });
                if (l.AmountDealerRequest <= 0) return Results.BadRequest(new { error = $"VIN {l.Vin}: sá»‘ tiá»n Ä‘áº¡i lĂ½ Ä‘á» nghá»‹ khĂ´ng há»£p lá»‡." });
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
                    AmountHTCAppr = null, HTCApprDate = l.HTCApprDate,   // nguá»“n váº«n Ä‘á»ƒ trá»‘ng sá»‘ tiá»n HTC duyá»‡t á»Ÿ bÆ°á»›c nĂ y
                    CreatedDate = now, CreatedBy = who, LogLUDateTime = now, LogLUBy = who, UpdatedAt = now
                });
            h.LogLUDateTime = now; h.LogLUBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.PRDiscountNo, h.Status, replaced = old.Count, lines = lines.Count });
        }).RequireAuthorization();


        // đŸ”´ `PRD_PaymentReqDiscount_UpdateMulti_New20190809` (3725) â€” đŸ”´ TWIN lá»‡ch bit: WS 64-bit gá»i báº£n
        //    **2019**, WS 32-bit gá»i báº£n tráº§n. ÄĂ¢y lĂ  chá»— DUY NHáº¤T Ä‘iá»n `AmountHTCAppr` (sá»‘ tiá»n HTC duyá»‡t):
        //    guard `PRDiscountStatus âˆˆ **{"A1","A2"}**` â€” tá»©c chá»‰ sá»­a Ä‘Æ°á»£c **SAU KHI** Ä‘Ă£ duyá»‡t, ngÆ°á»£c vá»›i `_Save`.
        //    KhoĂ¡ dĂ²ng cá»§a nguá»“n lĂ  `(PRDiscountNo, VIN)`.
        app.MapPost("/api/paymentreqdiscounts/{no}/htc-amounts", async (string no, PrdHtcAmountDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.PaymentReqDiscounts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.Status is not ("A1" or "A2"))
                return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang á»Ÿ '{h.Status}' â€” chá»‰ cáº­p nháº­t sá»‘ tiá»n HTC duyá»‡t sau khi Ä‘Ă£ duyá»‡t (A1 hoáº·c A2)." });
            var rows = dto.Lines ?? new List<PrdHtcAmountLineDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "ChÆ°a cĂ³ dá»¯ liá»‡u" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            int updated = 0;
            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim().ToUpperInvariant();
                var l = await db.PaymentReqDiscountVins.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PRDiscountNo == no && x.VIN == vin);
                if (l is null) return Results.BadRequest(new { error = $"VIN {vin} khĂ´ng thuá»™c Ä‘á» nghá»‹ {no}.", vin });
                // `UpdateMulti_InvalidAmountHTCAppr`
                if (r.AmountHTCAppr < 0) return Results.BadRequest(new { error = $"VIN {vin}: sá»‘ tiá»n HTC duyá»‡t khĂ´ng há»£p lá»‡.", vin });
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


        // ===== Há»— trá»£ bĂ¡n láº» theo VIN (SPSupportRetail â€” port 1:1 FrmPolicySales_Mng, 2010.HTC/Sales) =====
        // CHĂ Ă: gá»‘c DateFullStatus tá»± tĂ­nh qua join SO/DO/HTCInvoice/PaymentReqDiscount (SPL_SPSupportRetail_Calc_DateFullStatus) â€” á»Ÿ Ä‘Ă¢y nháº­p tay (Ä‘Æ¡n giáº£n hoĂ¡, xem ghi chĂº entity).

        // ===== #B242/#B243/#B244 BĂO CĂO Há»– TRá»¢ BĂN Láºº THEO CHĂNH SĂCH â€”
        //       `Rpt_SPL_SPSupportRetail_WH_New20190508` (`DataWH/Biz.HTC.WH.cs`) =====
        // **3B khá»›p cáº£ 2 mĂ¡y â€” Ä‘á»‹nh vá»‹ theo TĂN, offset Lá»†CH 5 dĂ²ng** (laptop `212978` dĂ²ng / 150 `212983`):
        //   laptop `157053,157493` â‰¡ 150 `157058,157498` â‡’ **`9c84e0b96fd4ee58a8fde21760aa3806`** (khá»›p).
        // đŸ”´ Client `SalesService.Rpt_SPL_SPSupportRetail(â€¦ , bool dataWH)`: `dataWH=true` â‡’ báº£n `_WH`;
        //   biz cháº¡y **`_dbWH.ExecQuery`** â‡’ **DB Warehouse**, khĂ´ng pháº£i DB Main.
        // âœ… **RBAC â€” CA LĂ€NH Máº NH, Ä‘á»‘i láº­p #B239**: hĂ m nĂ y **khĂ´ng** lá»c `BUPattern` (grep `BUPattern` trong
        //   toĂ n thĂ¢n = **0 hit**) nhÆ°ng cĂ³ **Cá»”NG Cá»¨NG** `myCommon_CheckHTCDirect(â€¦, TConst.Flag.Active)`
        //   â‡’ **chá»‰ user HTC trá»±c tiáº¿p má»›i cháº¡y Ä‘Æ°á»£c**, Ä‘áº¡i lĂ½ bá»‹ **tá»« chá»‘i háº³n** (khĂ´ng pháº£i lá»c dĂ²ng).
        //   â‡’ KhĂ´ng lá»c dĂ²ng á»Ÿ Ä‘Ă¢y lĂ  **cĂ³ chá»§ Ä‘Ă­ch**, khĂ¡c #B239 (khĂ´ng cá»•ng, khĂ´ng lá»c â€” lá»— tháº­t).
        // đŸ”´đŸ”´ **`inner join DLS_Deal` SAU `left join #tb_Dls_DealDetail` â‡’ BIáº¾N `left` THĂ€NH `inner`**:
        //     `left join #tb_Dls_DealDetail ddd on t.VIN = ddd.vin and cc.CarId = ddd.carid`
        //     `**inner** join DLS_Deal dd on dd.DealNo = ddd.DealNo`
        //   â‡’ VIN **khĂ´ng cĂ³ giao dá»‹ch bĂ¡n láº»** thĂ¬ `ddd.DealNo` lĂ  NULL â‡’ `inner join` **loáº¡i háº³n dĂ²ng**.
        //     Äá»c lÆ°á»›t tháº¥y `left join` sáº½ tÆ°á»Ÿng "khĂ´ng cĂ³ deal váº«n hiá»‡n" â€” **sai**.
        //   MĂ  `#tb_Dls_DealDetail` láº¡i **Ä‘Ă£ lá»c ráº¥t cháº·t**: `DeliveryStatus not in ('R','C')` Â·
        //   **`dd.DealerCodeBuyer is null`** (chá»‰ **bĂ¡n láº»**) Â· `dd.FlagInitDeal = '0'` Â·
        //   **`ddd.DealNoPrevious is not null`** (loáº¡i **dealBase**) â‡’ bá»‘n Ä‘iá»u kiá»‡n nĂ y thá»±c cháº¥t lĂ 
        //   **bá»™ lá»c Báº®T BUá»˜C cá»§a cáº£ bĂ¡o cĂ¡o**, dĂ¹ náº±m á»Ÿ báº£ng táº¡m trĂ´ng nhÆ° phá»¥ trá»£.
        // đŸ”´đŸ”´ **`inner join #tbl_SPL_SalesPolicyMst_FilterDetail g` khá»›p BA cá»™t**
        //   (`SPSRCode` + **`ModelCode`** + **`SpecCode`**) â‡’ dĂ²ng há»— trá»£ cĂ³ model/spec **khĂ´ng khá»›p Ä‘Ăºng**
        //   má»™t dĂ²ng chi tiáº¿t chĂ­nh sĂ¡ch thĂ¬ **biáº¿n máº¥t khá»i bĂ¡o cĂ¡o**, khĂ´ng pháº£i hiá»‡n vá»›i Ă´ trá»‘ng.
        //   Báº£ng `g` lĂ  **UNION hai nguá»“n**: `SPL_SalesPolicyMstDetail` (Ă¡p chung) âˆª
        //   `SPL_SalesPolicyMstDetailDealer` (theo Ä‘áº¡i lĂ½) â€” MiniHTC gá»™p sáºµn á»Ÿ `SalesPolicyEligibility`.
        // đŸ”´ **Hai cá»™t spec khĂ¡c nhau trong cĂ¹ng cĂ¢u** (cĂ¹ng lá»›p báº«y #B239): chĂ­nh sĂ¡ch khá»›p `ssr.SpecCode`,
        //   nhÆ°ng `Mst_CarSpec` (mĂ´ táº£ xe) join theo **`cv.ActualSpec`**.
        // đŸ”´ `Ord_SalesOrderDetail` ná»‘i báº±ng **Bá»N cá»™t** `ColorCode + ModelCode + SpecCode + SOCode` â€” **khĂ´ng cĂ³ VIN**.
        // đŸ”´ **Guard ngĂ y thanh toĂ¡n Bá» COMMENT TOĂ€N Bá»˜**: chá»‰ `DateSupport` Ä‘Æ°á»£c kiá»ƒm `From > To`
        //   (`â€¦_InvalidDateInput`); khá»‘i kiá»ƒm `strHTCDatePayment_From/To` **vĂ  cáº£ hai lá»‡nh `StandardizeDate`**
        //   cá»§a chĂºng Ä‘á»u náº±m trong `//` â‡’ **so sĂ¡nh CHUá»–I THĂ”, khĂ´ng chuáº©n hoĂ¡, khĂ´ng kiá»ƒm thá»© tá»±**.
        //   Port **dĂ²ng ACTIVE**: chá»‰ giá»¯ guard `DateSupport`.
        // đŸ”´ Filter khuĂ´n `( @strHTCDatePayment_From = '' or ssr.HTCDatePayment >= @â€¦ )` â‡’ **truyá»n NULL thay vĂ¬
        //   rá»—ng sáº½ LOáº I Sáº CH dĂ²ng** (Ä‘Ăºng lá»›p lá»—i Ä‘Ă£ ghi á»Ÿ `dmssales-zonecode-null-vs-empty-filter-bug`).
        //   Port dĂ¹ng `""` máº·c Ä‘á»‹nh, khĂ´ng dĂ¹ng `null`.
        // â ï¸ **BáºªY GREP**: nguá»“n viáº¿t **`> =`** vĂ  **`< =`** (cĂ³ **dáº¥u cĂ¡ch** giá»¯a hai kĂ½ tá»±) cho `DateSupport`.
        //   T-SQL váº«n hiá»ƒu, nhÆ°ng **grep `">="` sáº½ KHĂ”NG tĂ¬m tháº¥y dĂ²ng lá»c nĂ y**.
        // đŸ”´ `strTDate_To` rá»—ng â‡’ thay báº±ng **`TConst.DateTimeSpecial.DateMax`** (khĂ´ng pháº£i hĂ´m nay).
        // đŸ”´ PhĂ¢n trang `Row_Number() over (order by ssr.VIN asc) MyRowIdx`; `@MyRowIdx_Start = start + 1`
        //   (**C# Ä‘áº¿m tá»« 0, SQL Ä‘áº¿m tá»« 1**); **`MyCount` Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang**. Cá»™t háº±ng **`1.0 TOTAL`**.
        // đŸ“Œ **Ná»¢ â€” khĂ´ng Ä‘oĂ¡n cĂ´ng thá»©c**: bá»‘n cá»™t `DateFullStatus` Â· `PaymentEndDateMax_100PT` Â·
        //   `DutyCompletedDate` Â· `PGApprovedDate` do builder dĂ¹ng chung
        //   `mySql_GetClauseSelect_CalcDateFullStatus("#tbl_SPL_SPSupportRetail_Rpt")` sinh ra â€” chÆ°a port
        //   â‡’ tráº£ `DateFullStatus` **Ä‘ang lÆ°u tay** trong MiniHTC, ba cá»™t kia **`null`**, cá» `calcDateFullStatusNotPorted`.
        app.MapGet("/api/reports/spl-spsupport-retail", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? spsrCode, string? spNo,
            DateTime? tDateFrom, DateTime? tDateTo,
            DateTime? htcDatePaymentFrom, DateTime? htcDatePaymentTo,
            int? recordStart, int? recordCount) =>
        {
            // đŸ”´ Chá»‰ guard DateSupport â€” guard HTCDatePayment bá»‹ comment á»Ÿ nguá»“n (port dĂ²ng ACTIVE).
            var from = tDateFrom ?? DateTime.MinValue;
            var to = tDateTo ?? new DateTime(9999, 12, 31);       // đŸ”´ rá»—ng â‡’ DateMax, khĂ´ng pháº£i hĂ´m nay
            if (from > to)
                return Results.BadRequest(new { error = "Rpt_SPL_SPSupportRetail_InvalidDateInput", check = new { from, to } });

            var start = recordStart ?? 0;
            var count = recordCount ?? 200;

            var q = db.SPSupportRetails.Where(x => x.OrgId == t.OrgId
                && x.DateSupport >= from && x.DateSupport <= to);
            if (!string.IsNullOrWhiteSpace(dealerCode)) q = q.Where(x => x.DealerCode == dealerCode!.Trim().ToUpperInvariant());
            if (!string.IsNullOrWhiteSpace(spsrCode)) q = q.Where(x => x.SPSRCode == spsrCode!.Trim().ToUpperInvariant());
            // đŸ”´ KhuĂ´n `(@p = '' or col >= @p)` â€” dĂ¹ng "rá»—ng" chá»© KHĂ”NG dĂ¹ng NULL.
            if (htcDatePaymentFrom != null) q = q.Where(x => x.HTCDatePayment >= htcDatePaymentFrom);
            if (htcDatePaymentTo != null) q = q.Where(x => x.HTCDatePayment <= htcDatePaymentTo);

            var all = await q.AsNoTracking().ToListAsync();

            // Lá»c theo sá»‘ hiá»‡u vÄƒn báº£n: nguá»“n ná»‘i `SPL_SalesPolicyMst` rá»“i `BuildClause("and","sspm.SPNo",â€¦)`.
            var policies = await db.SalesPolicyMsts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var polByCode = policies.GroupBy(p => p.SPSRCode).ToDictionary(g => g.Key, g => g.First());
            if (!string.IsNullOrWhiteSpace(spNo))
                all = all.Where(x => polByCode.TryGetValue(x.SPSRCode, out var p) && p.SPNo == spNo!.Trim()).ToList();

            all = all.OrderBy(x => x.VIN).ToList();
            var myCount = all.Count;                              // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
            var page = all.Skip(start).Take(count).ToList();

            // đŸ”´đŸ”´ inner join chĂ­nh sĂ¡ch theo BA cá»™t (SPSRCode + ModelCode + SpecCode) â€” khĂ´ng khá»›p â‡’ LOáº I DĂ’NG.
            var elig = await db.SalesPolicyEligibilities.Where(e => e.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ Tráº£ ná»£ 1:1 theo mySql_GetClauseSelect_CalcDateFullStatus (BizHTC.DealerSales.cs:7944-8065)
            // 1. Ná»‘i Car_Vin / Car_Car láº¥y CarId vĂ  UnitPriceActual
            var pageVins = page.Select(s => s.VIN).Distinct().ToList();
            var carMasters = await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && pageVins.Contains(c.VIN)).AsNoTracking().ToListAsync();
            var carByVin = carMasters.GroupBy(c => c.VIN).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var carIds = carMasters.Where(c => !string.IsNullOrEmpty(c.CarId)).Select(c => c.CarId!).Distinct().ToList();

            // 2. Báº£o lĂ£nh Pmt_GuaranteeDetail + Pmt_Guarantee (GuaranteeDetailStatus not in ('R','C'))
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

            // 3. Caching 100% thanh toĂ¡n (PaymentStatus in ('F'))
            var pay100Keys = carIds.Concat(pageVins).Distinct().ToList();
            var pay100 = await CachingForPaymentTotalAsync(db, t.OrgId, pay100Keys, new[] { "F" }, false);

            // 4. Caching tiá»n cá»c (PaymentStatus in ('F'), GuaranteeNo rá»—ng)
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

                // TĂ­nh PaymentEndDateMax_100PT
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

                // TĂ­nh DutyCompletedDate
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

                // DateFullStatus theo quy táº¯c 4 nhĂ¡nh nguá»“n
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
                    s.HTCDatePayment,                              // đŸ”´ #B242 cá»™t Má»I thĂªm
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
                    TOTAL = 1.0m                                   // đŸ”´ cá»™t háº±ng cá»§a nguá»“n
                });
            }

            return Results.Ok(new
            {
                MySummaryTable = new { MyCount = myCount },        // đŸ”´ Ä‘áº¿m TRÆ¯á»C khi cáº¯t trang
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
            { x.VIN, x.SPSRCode, x.DealerCode, x.SpecCode, x.ModelCode, x.PRDiscountNo, x.AmountSupport, x.DateSupport, x.DateFullStatus, x.HTCInvoiceNo, x.HTCInvoiceDate, x.HTCDatePayment, x.AmountHTCAppr, x.Remark, x.LogLUDateTime, x.LogLUBy, x.CreatedAt }).ToListAsync();   // #1276 Â§12 + #30079
            return Results.Ok(new { count = items.Count, totalAmount = items.Sum(x => x.AmountSupport), items });
        }).RequireAuthorization();


        // Táº¡o hĂ ng loáº¡t (khá»›p btnSave_Click/SPL_SPSupportRetail_Create gá»‘c) â€” guard VIN + Sá»‘ chĂ­nh sĂ¡ch báº¯t buá»™c.
        app.MapPost("/api/spsupportretails", async (SPSupportRetailImportDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new List<SPSupportRetailRowDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ lÆ°u" });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            foreach (var r in rows)
            {
                if (string.IsNullOrWhiteSpace(r.Vin)) return Results.BadRequest(new { error = "VIN khĂ´ng Ä‘á»ƒ trá»‘ng" });
                if (string.IsNullOrWhiteSpace(r.SPSRCode)) return Results.BadRequest(new { error = "Sá»‘ chĂ­nh sĂ¡ch khĂ´ng Ä‘á»ƒ trá»‘ng" });
                // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: PRD_PaymentReqDiscount_CheckDB báº¯t buá»™c PRDiscountNo tá»“n táº¡i + Ä‘Ă£ duyá»‡t (strConfirmStatusListToCheck "A2").
                if (string.IsNullOrWhiteSpace(r.PRDiscountNo)) return Results.BadRequest(new { error = $"VIN {r.Vin}: thiáº¿u sá»‘ Ä‘á» nghá»‹ chiáº¿t kháº¥u (PRDiscountNo)." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: strKeyDetail = |VIN|SPSRCode| â€” cháº·n trĂ¹ng key trong cĂ¹ng batch trÆ°á»›c khi ghi.
            var dupKey = rows.GroupBy(r => (r.Vin!.Trim().ToUpperInvariant(), r.SPSRCode!.Trim().ToUpperInvariant())).FirstOrDefault(g => g.Count() > 1);
            if (dupKey != null) return Results.BadRequest(new { error = $"TrĂ¹ng (VIN {dupKey.Key.Item1} Ă— SPSRCode {dupKey.Key.Item2}) trong file." });
            var prdCodes = rows.Select(r => r.PRDiscountNo!.Trim()).ToHashSet();
            var prdStatusByCode = await db.PaymentReqDiscounts.Where(x => x.OrgId == t.OrgId && prdCodes.Contains(x.PRDiscountNo)).ToDictionaryAsync(x => x.PRDiscountNo, x => x.Status);
            foreach (var r in rows)
            {
                var prd = r.PRDiscountNo!.Trim();
                if (!prdStatusByCode.TryGetValue(prd, out var prdStatus))
                    return Results.BadRequest(new { error = $"VIN {r.Vin}: khĂ´ng tĂ¬m tháº¥y Ä‘á» nghá»‹ chiáº¿t kháº¥u {prd}." });
                // đŸ”´ #128: mĂ£ tráº¡ng thĂ¡i Ä‘Ăºng cá»§a nguá»“n lĂ  "A1"/"A2" (TConst.PRDiscountStatus), khĂ´ng pháº£i "Approved1/2".
                if (prdStatus is not ("A1" or "A2"))
                    return Results.BadRequest(new { error = $"VIN {r.Vin}: Ä‘á» nghá»‹ chiáº¿t kháº¥u {prd} chÆ°a Ä‘Æ°á»£c duyá»‡t (hiá»‡n {prdStatus})." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: VIN pháº£i tá»“n táº¡i trong Car_Vin+Car_Car; DealerCode/SpecCode/ModelCode Láº¤Y Tá»ª VIN master (ghi Ä‘Ă¨ giĂ¡ trá»‹ caller gá»­i), khĂ´ng tin caller.
            var vins = rows.Select(r => r.Vin!.Trim().ToUpperInvariant()).ToHashSet();
            var vinMasterByVin = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToDictionaryAsync(x => x.VIN, x => x);
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                if (!vinMasterByVin.ContainsKey(vin))
                    return Results.BadRequest(new { error = $"VIN {vin}: khĂ´ng tĂ¬m tháº¥y trong danh má»¥c xe (Car_Vin)." });
            }
            // Biz.HTC.WH.cs SPL_SPSupportRetail_Create: SPSRCode+Spec+Model(+Dealer) pháº£i eligible trong SPL_SalesPolicyMstDetail (Ă¡p má»i Ä‘áº¡i lĂ½) hoáº·c MstDetailDealer (riĂªng Ä‘áº¡i lĂ½ Ä‘Ă³).
            var spsrCodes = rows.Select(r => r.SPSRCode!.Trim().ToUpperInvariant()).ToHashSet();
            var eligRows = await db.SalesPolicyEligibilities.Where(x => x.OrgId == t.OrgId && spsrCodes.Contains(x.SPSRCode)).ToListAsync();
            foreach (var r in rows)
            {
                var vin = r.Vin!.Trim().ToUpperInvariant();
                var vm = vinMasterByVin[vin];
                var spsr = r.SPSRCode!.Trim().ToUpperInvariant();
                var eligible = eligRows.Any(e => e.SPSRCode == spsr && e.ModelCode == vm.ModelCode && e.SpecCode == vm.SpecCode && (e.DealerCode == null || e.DealerCode == vm.DealerCode));
                if (!eligible)
                    return Results.BadRequest(new { error = $"VIN {vin}: chĂ­nh sĂ¡ch {spsr} khĂ´ng Ă¡p dá»¥ng cho model/spec/Ä‘áº¡i lĂ½ nĂ y." });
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


        // Sá»­a 1 dĂ²ng (Status='E' trong lÆ°á»›i nguá»“n, port 1:1 SPL_SPSupportRetail_Update_New20190507, Biz.HTC.WH.cs:132366).
        // Nguá»“n guard: SPL_SPSupportRetail_CheckDB(Flag.Active) â€” dĂ²ng pháº£i tá»“n táº¡i + Ä‘ang Active (á»Ÿ Ä‘Ă¢y chá»‰ cáº§n tá»“n táº¡i, Mini khĂ´ng cĂ³ cá» Active riĂªng).
        app.MapPost("/api/spsupportretails/{vin}/{spsrCode}/edit", async (string vin, string spsrCode, SPSupportRetailEditDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            vin = vin.Trim().ToUpperInvariant(); spsrCode = spsrCode.Trim().ToUpperInvariant();
            var r = await db.SPSupportRetails.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin && x.SPSRCode == spsrCode);
            if (r is null) return Results.NotFound(new { vin, spsrCode });
            if (dto.AmountSupport < 0) return Results.BadRequest(new { error = "Sá»‘ tiá»n há»— trá»£ khĂ´ng Ä‘Æ°á»£c Ă¢m." });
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



        // ===== #B248/#B249/#B250 XE Äá»¦ ÄIá»€U KIá»†N Táº O Lá»†NH XUáº¤T XE DMS40 â€”
        //       `Rpt_Statistic_DMS40CarDeliveryOrder_New20190125` â†’ `â€¦X_New20190125`
        //       (`DMS40/zTemp.Report.cs`, csproj dĂ²ng 130 `<Compile Include>` â‡’ **file Sá»NG**) =====
        // **3B khá»›p cáº£ 2 mĂ¡y** (vá»‹ trĂ­ **trĂ¹ng**, file `15713` dĂ²ng cáº£ hai bĂªn):
        //   cá»­a `6667,6783 / b66a35ca5aadfd89072f00294939302a` Â· thĂ¢n `X 6172,6422 / 6679459d54f054f626b28bf7ea9a2c1b`
        // đŸ”´đŸ”´ **HAI Cá»¬A WS Sá»NG CĂ™NG CHáº M Má»˜T THĂ‚N â€” nhÆ°ng qua HAI ÄÆ¯á»œNG KHĂC NHAU**:
        //   Â· WS64 `Rpt_Statistic_DMS40CarDeliveryOrder`    â†’ `_biz.â€¦_New20190125`      (zTemp.Report.cs:6667)
        //   Â· WS64 `Rpt_Statistic_DMS40CarDeliveryOrder_WH` â†’ `_biz.â€¦_WH_New20181119`   (Biz.HTC.WH.cs:171627)
        //     **nhÆ°ng cá»­a `_WH` (dĂ²ng 171687) láº¡i gá»i `â€¦X_New20190125`** â€” tá»©c **thĂ¢n Má»I**, khĂ´ng pháº£i thĂ¢n
        //     cĂ¹ng ngĂ y vá»›i tĂªn cá»­a. â‡’ **Hai cá»­a há»™i tá»¥ vá» CĂ™NG má»™t thĂ¢n.**
        //   Â· `Rpt_Statistic_DMS40CarDeliveryOrder_New20181119` (Biz.HTC.WH.cs:171756) â€” **khĂ´ng cá»­a WS nĂ o gá»i
        //     â‡’ CHáº¾T**; nĂ³ lĂ  nÆ¡i duy nháº¥t cĂ²n gá»i thĂ¢n cÅ© `â€¦X_New20181119` (171114). â‡’ Grep ra thĂ¢n cÅ© mĂ  port
        //     lĂ  **port nhĂ¡nh cháº¿t**.
        // đŸ”´đŸ”´đŸ”´ **BUG LOGIC THáº¬T â€” Bá»˜ Lá»ŒC "Dá» DANG" Bá» Äáº¢O NGÆ¯á»¢C (phá»§ Ä‘á»‹nh hai láº§n)**:
        //     `#tbl_Car_Car_Filter_LDC` = xe **KHĂ”NG** dá»Ÿ dang:
        //        `from #tbl_Car_Car_Filter t left join #tblJoinCheck_DoDang f on â€¦ where **f.CarId is null**`
        //     rá»“i RULE1 láº¡i lá»c:
        //        `left join #tbl_Car_Car_Filter_LDC g on t.CarId = g.CarId where **g.CarId is null**`
        //     â‡’ giá»¯ láº¡i xe **KHĂ”NG náº±m trong táº­p "khĂ´ng dá»Ÿ dang"** = **giá»¯ Ä‘Ăºng nhá»¯ng xe ÄANG Dá» DANG**.
        //   â ï¸ Trong khi chĂº thĂ­ch ngay phĂ­a trĂªn ghi rĂµ Ă½ Ä‘á»‹nh ngÆ°á»£c láº¡i:
        //     *"Xe khĂ´ng cĂ³ Lá»‡nh Ä‘iá»u chuyá»ƒn ná»™i bá»™ dá»Ÿ dang â€¦ **[Loáº¡i Ä‘i nhá»¯ng xe chÆ°a káº¿t thĂºc luá»“ng cÅ©]**"*.
        //   đŸ“Œ **KHĂ”NG tá»± vĂ¡** â€” port giá»¯ Ä‘Ăºng nguá»“n, tráº£ cá» `doDangFilterInverted` Ä‘á»ƒ ngÆ°á»i váº­n hĂ nh tháº¥y.
        // đŸ”´ **`DutyCompletePercent_AF` â€” cĂ´ng thá»©c Ä‘á»c TRá»ŒN, khĂ´ng Ä‘oĂ¡n**
        //   (`DMS40/zSqlTemplate.0.30.Order.cs:1746`):
        //     `DutyCompletedAmount_AF = IsNull(<tiá»n cá»c 'A','F'>, 0) + IsNull(pmgd.GuaranteeValue, 0)`
        //     `DutyCompletePercent_AF = DutyCompletedAmount_AF * 100 * 1.0 / **IsNull(cc.UnitPriceActual, 0.0)**`
        //   â ï¸ **MáºªU Sá» CĂ“ THá»‚ = 0** (`IsNull(â€¦, 0.0)`): xe chÆ°a cĂ³ Ä‘Æ¡n giĂ¡ thá»±c táº¿ â‡’ **chia cho 0 â‡’ gĂ£y Cáº¢ bĂ¡o
        //     cĂ¡o**, khĂ´ng pháº£i chá»‰ sai má»™t dĂ²ng. Port **bá» qua xe `UnitPriceActual` null/0** vĂ  liá»‡t kĂª á»Ÿ
        //     `droppedNoUnitPrice` thay vĂ¬ Ä‘á»ƒ ná»•.
        //   đŸ”´ NgÆ°á»¡ng Ä‘áº¡t: **`DutyCompletePercent_AF >= 100`**.
        // đŸ”´đŸ”´ **CĂ™NG Báº¢NG `Pmt_GuaranteeDetail`, HAI Bá»˜ TRáº NG THĂI KHĂC NHAU trong CĂ™NG má»™t rule**:
        //   Â· lá»c ná»n (Ä‘iá»u kiá»‡n háº¡n báº£o lĂ£nh) dĂ¹ng **`in ('P','A')`**;
        //   Â· tĂ­nh tiá»n `DutyCompletedAmount_AF` dĂ¹ng **`in ('A','F')`**.
        //   â‡’ Báº£o lĂ£nh `'P'` **kĂ©o dĂ i Ä‘Æ°á»£c Ä‘iá»u kiá»‡n háº¡n** nhÆ°ng **khĂ´ng cá»™ng tiá»n**; báº£o lĂ£nh `'F'` thĂ¬
        //     **cá»™ng tiá»n** nhÆ°ng **khĂ´ng tĂ­nh vĂ o Ä‘iá»u kiá»‡n háº¡n**. KhĂ´ng pháº£i nháº§m â€” hai vai trĂ² khĂ¡c nhau.
        // đŸ”´ **Báº£y Ä‘iá»u kiá»‡n ná»n cá»§a RULE1** (Ä‘á»c tá»«ng dĂ²ng):
        //   `md.FlagActive='1'` (Ä‘áº¡i lĂ½ cĂ²n hiá»‡u lá»±c) Â· `cc.VIN is not null` (Ä‘Ă£ map VIN) Â· `cc.FlagActive='1'`
        //   (chÆ°a huá»· xe) Â· `cv.StoreDate is not null` (**VIN trong kho HTC**) Â· `cv.CQStartDate is not null`
        //   (cĂ³ ngĂ y KTCL) Â· `cv.TaxPaymentDate is not null` (cĂ³ ngĂ y ná»™p thuáº¿) Â·
        //   `cdod.DeliveryOrderNo is null` vá»›i `cdod` Ä‘Ă£ lá»c `ConfirmStatus in ('P','A','F')`
        //   â‡’ **chÆ°a cĂ³ lá»‡nh xuáº¥t xe, HOáº¶C lá»‡nh Ä‘ang á»Ÿ R/C** (bá»‹ loáº¡i khá»i phĂ©p ná»‘i nĂªn coi nhÆ° chÆ°a cĂ³).
        // đŸ”´ Äiá»u kiá»‡n háº¡n báº£o lĂ£nh: `pgd.DateExpired is null **or** pgd.DateExpired >= @strToday`
        //   â€” chĂº thĂ­ch nguá»“n: *"Xe khĂ´ng cĂ³ báº£o lĂ£nh thĂ¬ bá» luáº­t nĂ y"* â‡’ `null` lĂ  **Äáº T**, khĂ´ng pháº£i trÆ°á»£t.
        // đŸ”´ Tham sá»‘ lá»c `@strDealerCode` / `@strVIN` theo khuĂ´n `('@strX' = N'' or cá»™t = '@strX')` â‡’ **nÆ°á»›ng
        //   tháº³ng vĂ o literal** (`StringUtils.Replace`), **khĂ´ng** pháº£i tham sá»‘ runtime â‡’ láº¡i lĂ  bá» máº·t injection;
        //   port tham sá»‘ hoĂ¡.
        // đŸ”´ `sdm_DlvStartDate` = `select top 1 sdm.DlvStartDate â€¦ **KHĂ”NG cĂ³ `order by`**` â‡’ **khĂ´ng táº¥t Ä‘á»‹nh**
        //   khi xe cĂ³ nhiá»u biĂªn báº£n; Ä‘iá»u kiá»‡n cáº·p tráº¡ng thĂ¡i lĂ  `(F='P' vĂ  T='P') hoáº·c (F='A' vĂ  T='P')`
        //   â‡’ rĂºt gá»n Ä‘Ăºng nghÄ©a: **`T='P'` vĂ  `F in ('P','A')`** â€” tá»©c **chÆ°a xĂ¡c nháº­n á»Ÿ nÆ¡i Äáº¾N**.
        // đŸ“Œ **Ná»¢**: RULE2 (`â€¦_New20190125_Rule2`, cháº¡y sau khi Ä‘á»c `#tbl_MasterCondition` tá»« DB) vĂ  táº­p há»£p
        //   `#tbl_Car_Car_Filter = RULE1 **union** RULE2` chÆ°a port â‡’ endpoint chá»‰ dá»±ng **RULE1**, tráº£ cá»
        //   `rule2NotPorted`. KhĂ´ng bá»‹a Ä‘iá»u kiá»‡n cá»§a RULE2.
        app.MapGet("/api/reports/dms40-car-delivery-order", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? vin) =>
        {
            var today = DateTime.Today;
            var dlrFilter = (dealerCode ?? "").Trim().ToUpperInvariant();
            var vinFilter = (vin ?? "").Trim().ToUpperInvariant();

            var dealers = (await db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1").AsNoTracking().ToListAsync())
                .GroupBy(d => d.DealerCode).ToDictionary(g => g.Key, g => g.First());

            // đŸ”´ Äiá»u kiá»‡n ná»n chung cho cáº£ RULE1 vĂ  RULE2:
            var carsQ = db.CarVinMasters.Where(c => c.OrgId == t.OrgId
                && c.VIN != ""                              // Ä‘Ă£ map VIN
                && c.FlagActive == "1"                      // chÆ°a huá»· xe
                && c.StoreDate != null);                    // VIN trong kho HTC
            if (dlrFilter.Length > 0) carsQ = carsQ.Where(c => c.DealerCode == dlrFilter);
            if (vinFilter.Length > 0) carsQ = carsQ.Where(c => c.VIN == vinFilter);
            var candidateCars = (await carsQ.AsNoTracking().ToListAsync())
                .Where(c => c.DealerCode != null && dealers.ContainsKey(c.DealerCode))   // Ä‘áº¡i lĂ½ cĂ²n hiá»‡u lá»±c
                .ToList();

            // `cdod.ConfirmStatus in ('P','A','F')` rá»“i `DeliveryOrderNo is null`
            // â‡’ xe Ä‘Ă£ cĂ³ lá»‡nh xuáº¥t á»Ÿ P/A/F thĂ¬ LOáº I; lá»‡nh á»Ÿ R/C coi nhÆ° chÆ°a cĂ³.
            var doCarLive = await (from dc in db.DeliveryOrderCars
                                   join d in db.DeliveryOrders on dc.DoId equals d.Id
                                   where dc.OrgId == t.OrgId
                                         && (dc.ConfirmStatus == "P" || dc.ConfirmStatus == "A" || dc.ConfirmStatus == "F")
                                   select dc.Vin).AsNoTracking().ToListAsync();
            var hasLiveDO = doCarLive.ToHashSet(StringComparer.OrdinalIgnoreCase);
            candidateCars = candidateCars.Where(c => !hasLiveDO.Contains(c.VIN)).ToList();

            // đŸ”´ Báº£o lĂ£nh: hai bá»™ tráº¡ng thĂ¡i KHĂC NHAU cho hai vai trĂ².
            var grtLines = await db.BankGuaranteeDtls.Where(g => g.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var grtByVinPA = grtLines.Where(g => g.GuaranteeDetailStatus == "P" || g.GuaranteeDetailStatus == "A")
                .GroupBy(g => g.VIN).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var grtByVinAF = grtLines.Where(g => g.GuaranteeDetailStatus == "A" || g.GuaranteeDetailStatus == "F")
                .GroupBy(g => g.VIN).ToDictionary(g => g.Key, g => g.Sum(x => x.GrtValue), StringComparer.OrdinalIgnoreCase);

            // `DateExpired is null OR DateExpired >= @strToday` â€” khĂ´ng cĂ³ báº£o lĂ£nh â‡’ Äáº T.
            candidateCars = candidateCars.Where(c =>
            {
                if (!grtByVinPA.TryGetValue(c.VIN, out var lines) || lines.Count == 0) return true;
                return lines.Any(g => g.DateExpired == null || g.DateExpired >= today);
            }).ToList();

            // đŸ”´ Äá»c Ä‘iá»u kiá»‡n Ä‘á»™ng RULE2 tá»« Mst_DOATCondition (DMS40/zTemp.Report.cs:6280-6340 & RptSQLQuery.cs:11891-12000)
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

            // đŸ”´ Tiá»n cá»c 'A','F' (GuaranteeNo is null) â€” dĂ¹ng Ä‘Ăºng táº§ng caching Ä‘Ă£ port á»Ÿ #B125.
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

                // â ï¸ Máº«u sá»‘ IsNull(UnitPriceActual, 0.0) â‡’ nguá»“n CHIA CHO 0. Port bá» qua thay vĂ¬ Ä‘á»ƒ ná»•.
                var unitPrice = c.UnitPriceActual ?? 0m;
                if (unitPrice == 0m) { droppedNoUnitPrice.Add(c.VIN); continue; }

                var pct = dutyAmount * 100m / unitPrice;

                // 1. Kiá»ƒm tra RULE1 (yĂªu cáº§u Ä‘áº§y Ä‘á»§ CQStartDate, TaxPaymentDate vĂ  pct >= 100)
                bool isRule1 = c.CQStartDate != null && c.TaxPaymentDate != null && pct >= 100m;

                // 2. Kiá»ƒm tra RULE2 (theo cáº¥u hĂ¬nh Ä‘á»™ng Mst_DOATCondition)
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

                // Táº¬P Há»¢P: RULE1 UNION RULE2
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
                newColumnsNote = "Â§12 - ba cot moi tren CarVinMaster (CarId, StoreDate, TaxPaymentDate) da them du 4 cho: entity + Seeder ALTER ... IF NOT EXISTS + DTO CarVinMasterImportDto + POST /api/carvinmasters/import va GET nay."
            });
        }).RequireAuthorization();

        // Import master VIN tá»‘i giáº£n (nguá»“n Car_Vin+Car_Car, cĂ¹ng nguá»“n MiniVehicle) â€” phá»¥c vá»¥ guard tá»“n táº¡i VIN cho SPSupportRetail.
        app.MapPost("/api/carvinmasters/import", async (List<CarVinMasterImportDto> rows, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ import." });
            var vins = rows.Where(r => !string.IsNullOrWhiteSpace(r.Vin)).Select(r => r.Vin!.Trim().ToUpperInvariant()).ToHashSet();
            var existing = (await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).Select(x => x.VIN).ToListAsync()).ToHashSet();
            int added = 0, skipped = 0;
            foreach (var r in rows)
            {
                var vin = (r.Vin ?? "").Trim().ToUpperInvariant();
                if (vin == "" || existing.Contains(vin)) { skipped++; continue; }
                db.CarVinMasters.Add(new CarVinMaster { OrgId = t.OrgId, VIN = vin, ModelCode = r.ModelCode, SpecCode = r.SpecCode, DealerCode = r.DealerCode?.Trim().ToUpperInvariant(), ColorCode = r.ColorCode, CarId = r.CarId, StoreDate = r.StoreDate, TaxPaymentDate = r.TaxPaymentDate, CQStartDate = r.CQStartDate, ProductionMonth = r.ProductionMonth, RootSpec = r.RootSpec, MapVINDate = r.MapVINDate, CONo = r.CONo, CODate = r.CODate, TypeCB = r.TypeCB, ProductionYearActual = r.ProductionYearActual, Location = r.Location, CabinCONo = r.CabinCONo, InvoiceSpecName = r.InvoiceSpecName, InvoiceFactorySearch = r.InvoiceFactorySearch, DateExpiredDlvCar = r.DateExpiredDlvCar, MapVINBy = r.MapVINBy, VINListNo = r.VINListNo, HMCOrderNo = r.HMCOrderNo, HMCUnitOrderNo = r.HMCUnitOrderNo, StorageCodeInit = r.StorageCodeInit, CustomsClearanceDate = r.CustomsClearanceDate, WorkOrderNoTemp = r.WorkOrderNoTemp, CarCancelType = r.CarCancelType, CQEndDate = r.CQEndDate, DocDeliveryReqDate = r.DocDeliveryReqDate, MapVINStorage = r.MapVINStorage, MapVINType = r.MapVINType, SOCode = r.SOCode, UnitPriceActual = r.UnitPriceActual, VINYear = r.VINYear, DepositDutyEndDate = r.DepositDutyEndDate, UnitPriceInit = r.UnitPriceInit, CPTCStatus = r.CPTCStatus, TTCStatus = r.TTCStatus ?? "0", DateExpiredPmtGrt = r.DateExpiredPmtGrt, DateExpiredPmtCL = r.DateExpiredPmtCL, DateExpiredInvoice = r.DateExpiredInvoice, FlagPmtDelayDone = r.FlagPmtDelayDone, CabinCertificateNo = r.CabinCertificateNo, CabinCertificateDate = r.CabinCertificateDate, CabinInvoiceNo = r.CabinInvoiceNo, CabinInvoiceDate = r.CabinInvoiceDate, FlagActive = r.FlagActive ?? "1", FlagEarlyCancel = r.FlagEarlyCancel ?? "0", CreatedDate = DateTime.Now, CreatedBy = user.Identity?.Name ?? "system" });   // #B248, Â§12 ProductionYearActual, Location, CabinCONo, InvoiceSpecName, InvoiceFactorySearch, DateExpiredDlvCar, MapVINBy, VINListNo, HMCOrderNo, HMCUnitOrderNo, StorageCodeInit, CustomsClearanceDate, WorkOrderNoTemp, CarCancelType, CQEndDate, DocDeliveryReqDate, MapVINStorage, MapVINType, SOCode, UnitPriceActual, VINYear, DepositDutyEndDate, UnitPriceInit, CPTCStatus, TTCStatus, DateExpiredPmtGrt, DateExpiredPmtCL, DateExpiredInvoice, FlagPmtDelayDone, CabinCertificateNo, CabinCertificateDate, CabinInvoiceNo, CabinInvoiceDate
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
                car.CabinCertificateNo, car.CabinCertificateDate, car.CabinInvoiceNo, car.CabinInvoiceDate   // #Round108 Â§12 CabinCertificateNo, CabinCertificateDate, CabinInvoiceNo, CabinInvoiceDate (DbDefine.cs:4590-4594, 20190213.z11.Upgrade.Car_Vin.Cabin.sql)
            });
        }).RequireAuthorization();


        // Import Ä‘iá»u kiá»‡n eligible chĂ­nh sĂ¡ch há»— trá»£ bĂ¡n láº» (nguá»“n SPL_SalesPolicyMstDetail + MstDetailDealer, gá»™p pháº³ng) â€” phá»¥c vá»¥ guard #4 SPSupportRetail.
        app.MapPost("/api/salespolicyeligibilities/import", async (List<SalesPolicyEligibilityImportDto> rows, AppDbContext db, ITenantContext t) =>
        {
            if (rows is null || rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dĂ²ng Ä‘á»ƒ import." });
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


        // ===== File Ä‘Ă­nh kĂ¨m sá»• báº£o hĂ nh theo HÄ bĂ¡n láº» (DealerDealAttach â€” port 1:1 FrmEditDeal_SoBaoHanh, 2010.HTC/SalesDealer) ===== #5364
        // Re-verify thĂ¢n hĂ m tháº­t DealerSalesDealUpdateAttachFileMulti (Biz.HTC.WH.My.cs:19546-19722) â€” cĂ¹ng cá»¥m
        // FrmEditDeal_* vá»›i #5301 (DealRecord patch), guard CHUNG giá»‘ng há»‡t: RBAC myCommon_CheckHTCDirect (:19612)
        // + myDealerSales_CheckDeal(FlagInitDeal pháº£i Inactive) (:19659) â€” port cÅ© KHĂ”NG cĂ³ cáº£ hai.
        // Ná»¢ cĂ³ chá»§ Ä‘Ă­ch: nguá»“n cĂ²n myDealerSales_CheckAttachFile (:19669) â€” optimistic-concurrency, client pháº£i
        // gá»­i kĂ¨m DlsFileName/DlsFilePath CÅ¨ Ä‘á»ƒ Ä‘á»‘i chiáº¿u Ä‘Ăºng báº£n ghi hiá»‡n hĂ nh trÆ°á»›c khi ghi Ä‘Ă¨. Mini Ä‘Æ¡n giáº£n
        // hoĂ¡: Ä‘á»c báº£n ghi hiá»‡n hĂ nh LIVE táº¡i thá»i Ä‘iá»ƒm ghi (server tá»± biáº¿t, khĂ´ng cáº§n client gá»­i láº¡i giĂ¡ trá»‹ cÅ©) â€”
        // AN TOĂ€N TÆ¯Æ NG ÄÆ¯Æ NG (khĂ´ng cĂ³ race multi-writer tháº­t trong kiáº¿n trĂºc 1-request/1-transaction cá»§a Mini),
        // giá»¯ nguyĂªn, khĂ´ng port cÆ¡ cháº¿ client-supplied-old-value.
        app.MapGet("/api/dealerdealattaches/{dealNo}", async (string dealNo, AppDbContext db, ITenantContext t) =>
        {
            dealNo = dealNo.Trim();
            var row = await db.DealerDealAttaches.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealNo == dealNo);
            if (row is null) return Results.NotFound(new { dealNo });
            return Results.Ok(new { row.DealNo, row.FileName, row.FilePath, row.UpdatedAt });
        }).RequireAuthorization();


        // Cáº­p nháº­t hĂ ng loáº¡t (khá»›p btnApply_Click/DealerSalesDealUpdateAttachFileMulti gá»‘c) â€” chá»‰ dĂ²ng cĂ³ FileNameNew má»›i upsert.
        app.MapPost("/api/dealerdealattaches", async (DealerDealAttachBatchDto dto, AppDbContext db, ITenantContext t, string? flagDirect) =>
        {
            if (flagDirect == "0") return Results.BadRequest(new { error = "Chá»‰ ngÆ°á»i dĂ¹ng HTC trá»±c tiáº¿p (FlagDirect='1') Ä‘Æ°á»£c sá»­a file Ä‘Ă­nh kĂ¨m." });
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.DealNo) && !string.IsNullOrWhiteSpace(r.FileNameNew)).ToList();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c thay Ä‘á»•i" });

            var dealNos = rows.Select(r => r.DealNo!.Trim()).ToHashSet();
            // KhoĂ¡ tháº­t cá»§a FrmEditDeal_* lĂ  DLS_Deal (DealerDeal trong Mini) â€” KHĂ”NG pháº£i DealRecord (báº£ng nháº¹
            // riĂªng cá»§a /api/deals/records, dĂ¹ng cho trang dealpatch.html khĂ¡c). dealerdeal.html (trang tháº­t Ä‘ang
            // gá»i route nĂ y) láº¥y DealNo tá»« /api/dealerdeals, nĂªn guard pháº£i tra Ä‘Ăºng DealerDeal.
            var deals = await db.DealerDeals.Where(x => x.OrgId == t.OrgId && dealNos.Contains(x.DealNo)).ToListAsync();
            var dealByNo = deals.ToDictionary(x => x.DealNo);
            // Guard nguá»“n myDealerSales_CheckDeal: GD pháº£i tá»“n táº¡i + FlagInitDeal pháº£i = '0'.
            var notFound = dealNos.Where(n => !dealByNo.ContainsKey(n)).ToList();
            if (notFound.Count > 0) return Results.BadRequest(new { error = $"KhĂ´ng tĂ¬m tháº¥y giao dá»‹ch: {string.Join(", ", notFound.Take(10))}." });
            // FlagInitDeal máº·c Ä‘á»‹nh NULL khi táº¡o GD (Mini chÆ°a model bÆ°á»›c "khá»Ÿi táº¡o xong") â€” coi NULL nhÆ° "0" (Ä‘Æ°á»£c sá»­a),
            // chá»‰ cháº·n khi CĂ“ giĂ¡ trá»‹ tÆ°á»ng minh khĂ¡c "0" (fleet khĂ¡c set nĂ³ qua luá»“ng riĂªng trong tÆ°Æ¡ng lai).
            var locked = dealByNo.Values.Where(x => (x.FlagInitDeal ?? "0") != "0").Select(x => x.DealNo).ToList();
            if (locked.Count > 0) return Results.BadRequest(new { error = $"Giao dá»‹ch Ä‘ang á»Ÿ tráº¡ng thĂ¡i khĂ´ng cho sá»­a: {string.Join(", ", locked.Take(10))}." });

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


        // ===== Äá» nghá»‹ Ä‘Äƒng kĂ½ xe lĂ¡i thá»­ (CarTestCar â€” port 1:1 FrmNewRegister_TestCar, 2010.HTC/Sales) =====
        app.MapGet("/api/cartestcars", async (AppDbContext db, ITenantContext t, string? dealer, string? q) =>
        {
            var qry = db.CarTestCars.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.TestCarCode.Contains(q!));
            var items = await qry.OrderByDescending(x => x.Id).Take(500).Select(x => new
            { x.TestCarCode, x.DealerCode, x.Remark, x.CreatedAt, x.TestCarStatus, x.ApprovedAt, x.ApprovedBy, x.RejectReason, x.FinishedDate, x.FinishedBy,   // #1421 Â§12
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
            return Results.Ok(new { h.TestCarCode, h.DealerCode, h.Remark, h.CreatedAt, h.TestCarStatus, h.ApprovedAt, h.ApprovedBy, h.RejectReason, h.FinishedDate, h.FinishedBy, lines });   // #1421 Â§12
        }).RequireAuthorization();


        // LÆ°u Ä‘á» nghá»‹ (khá»›p Car_TestCar_Save gá»‘c: TestCarCode tá»± sinh náº¿u trá»‘ng; Ä‘Ă£ tá»“n táº¡i â†’ thay toĂ n bá»™ dĂ²ng VIN, khá»›p hĂ nh vi "sá»­a Ä‘á» nghá»‹")
        app.MapPost("/api/cartestcars", async (CarTestCarDto dto, AppDbContext db, ITenantContext t) =>
        {
            var lines = dto.Lines ?? new List<CarTestCarLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "LÆ°á»›i dá»¯ liá»‡u trá»‘ng!" });

            var no = string.IsNullOrWhiteSpace(dto.TestCarCode) ? "TC" + DateTime.Now.ToString("yyMMddHHmmss") : dto.TestCarCode.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) { h = new CarTestCar { OrgId = t.OrgId, TestCarCode = no }; db.CarTestCars.Add(h); await db.SaveChangesAsync(); }
            else { db.CarTestCarDtls.RemoveRange(db.CarTestCarDtls.Where(l => l.OrgId == t.OrgId && l.TestCarId == h.Id)); }
            h.DealerCode = dto.DealerCode; h.Remark = dto.Remark;

            // đŸ”´ LUáº¬T CHá»NG ÄÄ‚NG KĂ TRĂ™NG XE (nguá»“n: mycheck_Car_TestCar_CarId, BizHTC.Car.cs:4942-5008):
            // má»™t CarId KHĂ”NG Ä‘Æ°á»£c náº±m á»Ÿ >1 Ä‘á» nghá»‹ cĂ³ tráº¡ng thĂ¡i DĂ’NG thuá»™c ('P','A').
            var carIds = lines.Select(x => (x.CarId ?? "").Trim()).Where(x => x.Length > 0).ToList();
            if (carIds.Count > 0)
            {
                var clash = await db.CarTestCarDtls
                    .Where(x => x.OrgId == t.OrgId && x.TestCarId != h.Id
                                && carIds.Contains(x.CarId)
                                && (x.TestCarStatusDtl == "P" || x.TestCarStatusDtl == "A"))
                    .Select(x => x.CarId).FirstOrDefaultAsync();
                if (clash != null)
                    return Results.BadRequest(new { error = $"Xe {clash} Ä‘Ă£ náº±m trong má»™t Ä‘á» nghá»‹ xe lĂ¡i thá»­ khĂ¡c Ä‘ang chá» duyá»‡t hoáº·c Ä‘Ă£ duyá»‡t." });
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


        // đŸ”´ DUYá»†T / Tá»ª CHá»I Ä‘á» nghá»‹ xe lĂ¡i thá»­ â€” port cÅ© (bá»™ CarTestCar) KHĂ”NG cĂ³ vĂ²ng Ä‘á»i duyá»‡t nĂ o.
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
                return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{h.TestCarStatus}', chá»‰ xá»­ lĂ½ khi 'P'." });
            if (act == "reject" && string.IsNullOrWhiteSpace(reason))
                return Results.BadRequest(new { error = "Tá»« chá»‘i pháº£i ghi lĂ½ do." });

            var target = act == "approve" ? "A" : "R";
            h.TestCarStatus = target;
            h.ApprovedAt = DateTime.Now; h.ApprovedBy = user.Identity?.Name ?? "system";
            if (act == "reject") h.RejectReason = reason!.Trim();
            foreach (var l in await db.CarTestCarDtls.Where(x => x.OrgId == t.OrgId && x.TestCarId == h.Id).ToListAsync())
                l.TestCarStatusDtl = target;
            await db.SaveChangesAsync();
            // đŸ”´ #190: guard Háº¬U-GHI cá»§a nguá»“n (`mycheck_Car_TestCar_CarId`) â€” gá»i á»Ÿ Cáº¢ NÄ‚M hĂ m cá»§a cá»¥m.
            var badUniq = await CheckTestCarCarIdUniqueAsync(db, t, h.Id);
            if (badUniq is not null) return badUniq;
            return Results.Ok(new { h.TestCarCode, status = h.TestCarStatus, h.ApprovedAt, h.RejectReason });
        }).RequireAuthorization();


        // đŸ”´ `Car_TestCar_Finished` (6762): guard header `TestCarStatus = Approved ("A")` â†’ `"F"`,
        //    ghi `FinishedDate`/`FinishedBy`. Nguá»“n cĂ²n kiá»ƒm xe tá»“n táº¡i + cĂ²n hoáº¡t Ä‘á»™ng trÆ°á»›c khi káº¿t thĂºc.
        app.MapPost("/api/cartestcars/{no}/finish", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            if (h.TestCarStatus != "A")
                return Results.BadRequest(new { error = $"Äá» nghá»‹ Ä‘ang '{h.TestCarStatus}' â€” chá»‰ káº¿t thĂºc khi Ä‘Ă£ duyá»‡t (A)." });
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            h.TestCarStatus = "F"; h.FinishedDate = now; h.FinishedBy = who;
            foreach (var l in await db.CarTestCarDtls.Where(x => x.OrgId == t.OrgId && x.TestCarId == h.Id).ToListAsync())
                l.TestCarStatusDtl = "F";
            await db.SaveChangesAsync();
            var bad = await CheckTestCarCarIdUniqueAsync(db, t, h.Id);
            if (bad is not null) return bad;
            return Results.Ok(new { h.TestCarCode, status = h.TestCarStatus, h.FinishedDate, h.FinishedBy });
        }).RequireAuthorization();


        // đŸ”´ `Car_TestCarDtl_Cancel` (7215) / `_Reject` (7677) â€” thao tĂ¡c theo **DĂ’NG**, khĂ´ng pháº£i header.
        //    Guard tráº¡ng thĂ¡i dĂ²ng **NGÆ¯á»¢C NHAU**:
        //      Â· `_Cancel` Ä‘Ă²i `TestCarStatusDtl = Finished ("F")` â€” huá»· dĂ²ng ÄĂƒ káº¿t thĂºc;
        //      Â· `_Reject` Ä‘Ă²i `TestCarStatusDtl = Approved ("A")` â€” tá»« chá»‘i dĂ²ng ÄĂƒ duyá»‡t.
        //    Cáº£ hai cĂ²n kiá»ƒm xe tá»“n táº¡i + `FlagTestCar` (cá» "xe Ä‘ang lĂ  xe cháº¡y thá»­"): `_Cancel` cháº·n khi cá»
        //    Ä‘ang Inactive, `_Reject` cháº·n khi cá» Ä‘ang Active â€” cÅ©ng ngÆ°á»£c nhau.
        app.MapPost("/api/cartestcars/{no}/lines/{carId}/{action}", async (string no, string carId, string action,
            AppDbContext db, ITenantContext t) =>
        {
            if (action is not ("cancel" or "reject")) return Results.BadRequest(new { error = "action = cancel|reject" });
            no = no.Trim(); carId = carId.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            var l = await db.CarTestCarDtls.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarId == h.Id && x.CarId == carId);
            if (l is null) return Results.NotFound(new { no, carId });

            var want = action == "cancel" ? "F" : "A";
            if (l.TestCarStatusDtl != want)
                return Results.BadRequest(new { error = $"DĂ²ng xe {carId} Ä‘ang '{l.TestCarStatusDtl}' â€” {(action == "cancel" ? "chá»‰ huá»· dĂ²ng ÄĂƒ káº¿t thĂºc (F)" : "chá»‰ tá»« chá»‘i dĂ²ng ÄĂƒ duyá»‡t (A)")}." });

            l.TestCarStatusDtl = action == "cancel" ? "C" : "R";
            await db.SaveChangesAsync();
            var bad = await CheckTestCarCarIdUniqueAsync(db, t, h.Id);
            if (bad is not null) return bad;
            return Results.Ok(new { h.TestCarCode, l.CarId, statusDtl = l.TestCarStatusDtl });
        }).RequireAuthorization();


        app.MapGet("/api/cartestcars/statuses", () => Results.Ok(new
        {
            statuses = new[] {
                new { code = "P", name = "Chá» duyá»‡t" },
                new { code = "A", name = "ÄĂ£ duyá»‡t" },
                new { code = "R", name = "Tá»« chá»‘i" } },
            note = "Má»™t xe (CarId) chá»‰ Ä‘Æ°á»£c náº±m trong ÄĂNG Má»˜T Ä‘á» nghá»‹ Ä‘ang á»Ÿ 'P' hoáº·c 'A' â€” #190 Ä‘Ă£ THá»°C THI báº±ng guard háº­u-ghi, trÆ°á»›c Ä‘Ă³ chá»‰ lĂ  ghi chĂº.",
            statusesDtl = new[] { "P", "A", "F", "C", "R" },
        })).RequireAuthorization();


        // XĂ³a Ä‘á» nghá»‹ (khá»›p Car_TestCar_Save vá»›i flagIsDelete=1 gá»‘c)
        app.MapDelete("/api/cartestcars/{no}", async (string no, AppDbContext db, ITenantContext t) =>
        {
            no = no.Trim();
            var h = await db.CarTestCars.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.TestCarCode == no);
            if (h is null) return Results.NotFound(new { no });
            db.CarTestCarDtls.RemoveRange(db.CarTestCarDtls.Where(l => l.OrgId == t.OrgId && l.TestCarId == h.Id));
            db.CarTestCars.Remove(h);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = no });
        }).RequireAuthorization();


        // ===== ÄÆ¡n hĂ ng gá»‘c DMS40 (Dms40SoRoot â€” port 1:1 FrmUpgradeMngOrderDealer/FrmUpgradeOrderApprove/FrmUpgradeOrderApprovePlan, 2010.HTC/Sales/Upgrade) =====
        // ÄÆ N GIáº¢N HOĂ: bá» nhĂ¡nh "duyá»‡t Ä‘áº·c biá»‡t PAâ†’F"/mirror WH/join Model-Spec-Color master â€” quĂ¡ sĂ¢u Ä‘á»ƒ trace 1:1 trong 1 fire.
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
            // #1540 Â§12 GET-only: 3 cá»™t "*QuantityTotal" nguá»“n (`TblDMS40_Ord_SalesOrderRootDetail`) â€” trace
            // FrmUpgradeOrderApprove.cs:344 `row[ApprovedQuantity] = row[Approved1QuantityTotal]` xĂ¡c nháº­n
            // Approved1QuantityTotal/Approved2QuantityTotal CHá»ˆ LĂ€ TĂN HIá»‚N THá» cá»§a Approved1Quantity/Approved2Quantity
            // Ä‘Ă£ port â€” khĂ´ng cĂ³ cá»™t lÆ°u riĂªng, khĂ´ng cáº§n entity/Seeder má»›i. UnApprovedQuantityTotal khĂ´ng cĂ³ cá»™t lÆ°u
            // (FrmUpgradeMngOrderHtc.cs:1864 code tĂ­nh nĂ³ bá»‹ COMMENT CHáº¾T), tĂ­nh láº¡i theo Ä‘Ăºng cĂ´ng thá»©c cháº¿t Ä‘Ă³:
            // RequestedQuantity - Approved1Quantity - Approved2Quantity - CancelQuantityTotal. ApprovedQuantityTotal
            // (khĂ´ng sá»‘) chá»‰ xuáº¥t hiá»‡n trong cĂ¹ng Ä‘oáº¡n code cháº¿t â€” SKIP, khĂ´ng port (#540 cá»™t cháº¿t).
            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id)
                .Select(l => new { l.ModelCode, l.SpecCode, l.ColorCode, l.UnitPriceInit, l.RequestedQuantity, l.Approved1Quantity, l.Approved2Quantity, l.CancelQuantityTotal, l.Remark,
                    l.RequestedDate, l.Approved1Date, l.Approved2Date, l.SORStatusDtl, l.QtyMonthCalculationN1,
                    Approved1QuantityTotal = l.Approved1Quantity, Approved2QuantityTotal = l.Approved2Quantity,
                    UnApprovedQuantityTotal = l.RequestedQuantity - l.Approved1Quantity - l.Approved2Quantity - l.CancelQuantityTotal }).ToListAsync();   // #403 #1540
            return Results.Ok(new { h.SORCode, h.SOType, h.DealerCode, h.SPCode, h.OrderMonth, h.ProductionMonth, h.ExpectedMonth, h.Status, h.CreatedAt, h.ApprDTime, h.ApprBy,
                h.FinishDTime, h.FinishBy, h.GeneratedSoCode, lines });
        }).RequireAuthorization();


        // Táº¡o Ä‘Æ¡n hĂ ng gá»‘c (khá»›p DMS40_Ord_SalesOrderRoot_Save flagIsDelete=0 gá»‘c)
        app.MapPost("/api/dms40/soroots", async (Dms40SoRootDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode)) return Results.BadRequest(new { error = "Cáº§n mĂ£ Ä‘áº¡i lĂ½." });
            // WinForm line 810: OrderMonth báº¯t buá»™c
            if (dto.OrderMonth is null) return Results.BadRequest(new { error = "ChÆ°a chá»n thĂ¡ng Ä‘Æ¡n hĂ ng." });
            var lines = dto.Lines ?? new List<Dms40SoRootLineDto>();
            if (lines.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u model." });
            // #403 DMS40_Ord_SalesOrderRoot_SaveX_New20220406 (DMS40/zTemp.0.30.Order.cs:6972): RequestedQuantity + QtyMonthCalculationN1 < 0 â‡’ _á»nvalidValue.
            foreach (var l in lines)
                if (l.RequestedQuantity + l.QtyMonthCalculationN1 < 0)
                    return Results.BadRequest(new { error = $"Sá»‘ lÆ°á»£ng Ä‘áº·t + SL thĂ¡ng N+1 Ă¢m ({l.ModelCode}/{l.SpecCode}).", code = "DMS40_Ord_SalesOrderRoot_Save_InvalidValue", l.RequestedQuantity, l.QtyMonthCalculationN1 });

            var no = string.IsNullOrWhiteSpace(dto.SORCode) ? "SOR" + DateTime.Now.ToString("yyMMddHHmmss") : dto.SORCode.Trim().ToUpperInvariant();
            if (await db.Dms40SoRoots.AnyAsync(x => x.OrgId == t.OrgId && x.SORCode == no))
                return Results.BadRequest(new { error = $"Sá»‘ {no} Ä‘Ă£ tá»“n táº¡i!" });
            var h = new Dms40SoRoot { OrgId = t.OrgId, SORCode = no, SOType = dto.SOType, DealerCode = dto.DealerCode.Trim().ToUpperInvariant(), SPCode = dto.SPCode, OrderMonth = dto.OrderMonth, Status = "P" };
            db.Dms40SoRoots.Add(h); await db.SaveChangesAsync();
            foreach (var l in lines)
                db.Dms40SoRootDetails.Add(new Dms40SoRootDetail { OrgId = t.OrgId, SoRootId = h.Id, ModelCode = l.ModelCode, SpecCode = l.SpecCode, ColorCode = l.ColorCode, UnitPriceInit = l.UnitPriceInit, RequestedQuantity = l.RequestedQuantity, Remark = l.Remark,
                    RequestedDate = l.RequestedDate, SORStatusDtl = "P", QtyMonthCalculationN1 = l.QtyMonthCalculationN1 });   // #403
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, lines = lines.Count });
        }).RequireAuthorization();


        // Duyá»‡t sá»‘ lÆ°á»£ng theo dĂ²ng (khá»›p btnApprove_Click/DMS40_Ord_SalesOrderRoot_Approve gá»‘c: Pâ†’A) â€” Approved1Quantity theo ModelCode+SpecCode+ColorCode.
        // ===== #B88 VĂ PARITY `FlagAuto` â€” `DMS40_Ord_SalesOrderRoot_ApproveX_New20181119` =====
        // Nguá»“n: `Biz.HTC.WH.cs:76363`. 3B Ä‘o tháº­t: md5 **khá»›p cáº£ 2 mĂ¡y** `7d29c5f7e3dc6892be89b5088d3d88ab`
        //   (start lá»‡ch 76363/76368 â€” bĂ¬nh thÆ°á»ng, Ä‘á»‹nh vá»‹ báº±ng TĂN, xem `C0-â€¦quinquagesimusprimus`).
        // đŸ”´ **`objFlagAuto` Ná»I HAI THá»¨ CĂ™NG LĂC** (`bIsAuto = StringEqual(objFlagAuto, Flag.Yes)`):
        //    1) **Tráº¡ng thĂ¡i Ä‘Æ°á»£c phĂ©p**: `!bIsAuto` â‡’ chá»‰ **`"P"`**; `bIsAuto` â‡’ **`"P, A"`**
        //       (tá»©c cháº¿ Ä‘á»™ tá»± Ä‘á»™ng **Ä‘Æ°á»£c duyá»‡t Láº I** Ä‘Æ¡n Ä‘Ă£ duyá»‡t).
        //    2) **RBAC**: `!bIsAuto` má»›i cháº¡y `myCommon_CheckHTCDirect(â€¦)`; `bIsAuto` thĂ¬ **Bá» QUA kiá»ƒm quyá»n**
        //       (job ná»n khĂ´ng cĂ³ ngÆ°á»i dĂ¹ng).
        //    â ï¸ VĂ¬ cá» nĂ y **vá»«a ná»›i tráº¡ng thĂ¡i vá»«a táº¯t RBAC**, Ä‘á»ƒ client tá»± báº­t Ä‘Æ°á»£c nĂ³ lĂ  **má»Ÿ Ä‘Æ°á»ng vĂ²ng
        //      qua phĂ¢n quyá»n**. Port **KHĂ”NG** nháº­n `flagAuto` tá»« body; chá»‰ luá»“ng ná»™i bá»™ (`Spp_Dls_Deal_Update`,
        //      job tá»± Ä‘á»™ng) má»›i truyá»n `"1"`.
        // đŸ”´ HĂ m há»— trá»£ **`Spp_Dls_Deal_Update`** (`DataWH/Biz.HTC.Support.cs:22`) **chá»‰ lĂ  Vá»**: gá»i tháº³ng
        //    `â€¦_ApproveX_New20181119` vá»›i `objFlagAuto = TConst.Flag.**Inactive**` â‡’ **KHĂ”NG** báº­t cháº¿ Ä‘á»™ auto,
        //    tá»©c váº«n kiá»ƒm `"P"` vĂ  váº«n kiá»ƒm quyá»n. â ï¸ **KhĂ´ng cĂ³ lá»i gá»i nĂ o** tá»›i `Spp_Dls_Deal_Update` trong
        //    `TERP.WSHTC.64/` láº«n `TERP.HTCClient/` â‡’ **khĂ´ng lá»™ ra qua WS**; lĂ  cá»­a há»— trá»£ cháº¡y tay.
        //    VĂ¬ hĂ nh vi cá»§a nĂ³ **trĂ¹ng khĂ­t** endpoint approve nĂ y, KHĂ”NG Ä‘áº» route riĂªng.
        app.MapPost("/api/dms40/soroots/{no}/approve", async (string no, Dms40SoRootApproveDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user, [Microsoft.AspNetCore.Mvc.FromQuery] string? flagAuto) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // đŸ”´ #B88: `flagAuto` CHá»ˆ dĂ nh cho luá»“ng ná»™i bá»™ â€” khĂ´ng Ä‘á»c tá»« body (xem khá»‘i chĂº thĂ­ch trĂªn).
            var isAuto = flagAuto == "1";
            // `!bIsAuto` â‡’ chá»‰ "P"; `bIsAuto` â‡’ "P, A" (auto Ä‘Æ°á»£c duyá»‡t Láº I Ä‘Æ¡n Ä‘Ă£ duyá»‡t).
            var allowed = isAuto ? new[] { "P", "A" } : new[] { "P" };
            if (!allowed.Contains(h.Status))
                return Results.BadRequest(new
                {
                    error = "DMS40_Ord_SalesOrderRoot_Approve_InvalidStatus",
                    check = new { h.SORCode, h.Status, Allowed = string.Join(", ", allowed), FlagAuto = isAuto ? "1" : "0" }
                });
            var rows = dto.Lines ?? new List<Dms40SoRootApproveLineDto>();
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ dá»¯ liá»‡u Ä‘Æ°á»£c duyá»‡t." });
            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();
            int updated = 0;
            foreach (var r in rows)
            {
                var l = lines.FirstOrDefault(x => x.ModelCode == r.ModelCode && x.SpecCode == r.SpecCode && x.ColorCode == r.ColorCode);
                if (l is null) continue;
                if (r.Approved1Quantity > l.RequestedQuantity) return Results.BadRequest(new { error = $"Model {r.ModelCode}: sá»‘ lÆ°á»£ng duyá»‡t vÆ°á»£t sá»‘ lÆ°á»£ng yĂªu cáº§u." });
                l.Approved1Quantity = r.Approved1Quantity;
                // #163: nguá»“n ghi NGĂ€Y duyá»‡t cáº¥p 1 theo Tá»ªNG DĂ’NG â€” bÆ°á»›c hoĂ n táº¥t Ä‘á»c láº¡i cá»™t nĂ y
                // Ä‘á»ƒ map sang `ApprovedDate` cá»§a dĂ²ng Ä‘Æ¡n bĂ¡n, vĂ  Ä‘á»ƒ sao sang `Approved2Date`.
                l.Approved1Date = r.Approved1Date ?? DateTime.Now;
                l.SORStatusDtl = "A";
                updated++;
            }
            h.Status = "A"; h.ApprDTime = DateTime.Now; h.ApprBy = who;
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, updated });
        }).RequireAuthorization();


        // ===== #163 hoĂ n táº¥t Ä‘Æ¡n hĂ ng gá»‘c DMS40 â€” `DMS40_Ord_SalesOrderRoot_Finish_New20210521` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/BizHTC.Order.cs:1478` (csproj 315), thĂ¢n tháº­t á»Ÿ `..._FinishX_New20210521`.
        // đŸ”´ TWIN: WS **64-bit** gá»i `_New20210521`; WS **32-bit** váº«n gá»i `_New20181119` (Biz.HTC.WH.cs:76779) â‡’ LIVE lĂ  báº£n 2021.
        // BÆ¯á»C 3B: hĂ m báº¯t Ä‘áº§u **cĂ¹ng dĂ²ng 1478 á»Ÿ Cáº¢ HAI mĂ¡y**, vĂ¹ng 2551 dĂ²ng md5 `22c18bb1` KHá»P.
        //
        // đŸ”´ Port cÅ© chá»‰ lĂ m HAI viá»‡c (Ä‘á»•i `Status = "F"` + `Approved2Quantity = Approved1Quantity`) â€” máº¥t háº³n pháº§n
        //    Náº¶NG NHáº¤T cá»§a nghiá»‡p vá»¥: hoĂ n táº¥t Ä‘Æ¡n gá»‘c lĂ  **Tá»° SINH RA Má»˜T ÄÆ N BĂN (`Ord_SalesOrder`) Ä‘Ă£ duyá»‡t sáºµn**.
        app.MapPost("/api/dms40/soroots/{no}/finish", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // `DMS40_Ord_SalesOrderRoot_CheckDB(..., strStatusListToCheck: SORStatus.Approved)`
            if (h.Status != "A") return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ hoĂ n táº¥t khi tráº¡ng thĂ¡i lĂ  A (Ä‘Ă£ duyá»‡t)." });

            // `myCommon_CheckDealer(..., FlagExist: Active, FlagActiveList: Active)` â€” Ä‘áº¡i lĂ½ pháº£i Tá»’N Táº I vĂ  cĂ²n HOáº T Äá»˜NG.
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} khĂ´ng tá»“n táº¡i." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });

            // đŸ”´ SINH MĂƒ ÄÆ N BĂN THEO CHĂNH SĂCH BĂN â€” quy táº¯c Háº¬U Tá» cá»§a nguá»“n, vĂ  lĂ  má»™t GUARD CHáº¶N:
            //    CSC â†’ giá»¯ nguyĂªn mĂ£ Ä‘Æ¡n gá»‘c; KCK/CCK/DLM/NG â†’ mĂ£ gá»‘c + "." + mĂ£ chĂ­nh sĂ¡ch;
            //    chĂ­nh sĂ¡ch khĂ¡c (ká»ƒ cáº£ `CKTT` cĂ³ trong báº£ng háº±ng) â†’ Lá»–I `NotAllowSPCode`, KHĂ”NG cho hoĂ n táº¥t.
            var sp = (h.SPCode ?? "").Trim().ToUpperInvariant();
            string soCode;
            if (sp == "CSC") soCode = h.SORCode;
            else if (sp is "KCK" or "CCK" or "DLM" or "NG") soCode = h.SORCode + "." + sp;
            else return Results.BadRequest(new { error = $"ChĂ­nh sĂ¡ch bĂ¡n \"{sp}\" khĂ´ng Ä‘Æ°á»£c phĂ©p hoĂ n táº¥t Ä‘Æ¡n hĂ ng gá»‘c (chá»‰ CSC/KCK/CCK/DLM/NG).", sorCode = h.SORCode, spCode = sp });

            var lines = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // ---- Sinh Ä‘Æ¡n bĂ¡n: nguá»“n cháº¡y chuá»—i OrderSOCreateX â†’ OrderSOApprove1X â†’ OrderSOApprove2X ----
            //      â‡’ Ä‘Æ¡n bĂ¡n ra Ä‘á»i á»Ÿ tráº¡ng thĂ¡i **A2 (Ä‘Ă£ duyá»‡t cáº¥p 2)** ngay, khĂ´ng qua tay ngÆ°á»i duyá»‡t.
            //      Chá»‰ láº¥y dĂ²ng cĂ³ `Approved1Quantity > 0` (Ä‘iá»u kiá»‡n `where t.Approved1Quantity > 0` trong SQL nguá»“n).
            string? generated = null;
            var srcLines = lines.Where(l => l.Approved1Quantity > 0).ToList();
            if (srcLines.Count > 0)
            {
                if (await db.SalesOrders.AnyAsync(x => x.OrgId == t.OrgId && x.SoCode == soCode))
                    return Results.BadRequest(new { error = $"ÄÆ¡n bĂ¡n {soCode} Ä‘Ă£ tá»“n táº¡i â€” Ä‘Æ¡n hĂ ng gá»‘c nĂ y cĂ³ thá»ƒ Ä‘Ă£ Ä‘Æ°á»£c hoĂ n táº¥t.", soCode });

                var so = new SalesOrder
                {
                    OrgId = t.OrgId,
                    SoCode = soCode,
                    // Nguá»“n bĂª nguyĂªn `SOType` vĂ  `DealerCode` cá»§a Ä‘Æ¡n gá»‘c sang Ä‘Æ¡n bĂ¡n.
                    OrderType = string.IsNullOrWhiteSpace(h.SOType) ? "Plan" : h.SOType!,
                    DealerCode = h.DealerCode,
                    SPCode = sp,
                    // Chuá»—i Createâ†’Approve1â†’Approve2 cháº¡y liá»n â‡’ tráº¡ng thĂ¡i cuá»‘i lĂ  "A2".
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
                        // `t.Approved1Quantity AS ApprovedQuantity` Â· `t.Approved1Date AS ApprovedDate` trong SQL nguá»“n.
                        ApprovedQuantity = (int)l.Approved1Quantity, ApprovedDate = l.Approved1Date,
                        MapVINRanking = 5.0m,     // Approve1 cá»§a nguá»“n gĂ¡n Cá»¨NG 5.0
                        Remark = l.Remark
                    });
                generated = soCode;
            }

            // ---- SaveDB: cáº­p nháº­t header vĂ  Tá»ªNG DĂ’NG cá»§a Ä‘Æ¡n gá»‘c ----
            h.Status = "F"; h.FinishDTime = now; h.FinishBy = who; h.GeneratedSoCode = generated;
            foreach (var l in lines)
            {
                l.Approved2Quantity = l.Approved1Quantity;
                // Nguá»“n sao chĂ©p `Approved2Date = Approved1Date` (khĂ´ng nháº­p tay) vĂ  ghi tráº¡ng thĂ¡i RIĂNG cá»§a dĂ²ng.
                l.Approved2Date = l.Approved1Date;
                l.SORStatusDtl = "F";
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, h.FinishDTime, h.FinishBy, generatedSoCode = generated, soLines = srcLines.Count });
        }).RequireAuthorization();


        // ===== HoĂ n táº¥t Ä‘Æ¡n hĂ ng káº¿ hoáº¡ch DMS40 â€” `DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan_New20200804` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/BizHTC.Order.cs:3703` (thĂ¢n tháº­t `DMS40_Ord_SalesOrderRoot_FinishForSOTypePlanX_New20200804` :2453-3048).
        // Gá»i tá»« FrmUpgradeOrderApprovePlan.cs:583 (`dms40OrdSalesOrderRootService.DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan`).
        // HoĂ n táº¥t Ä‘Æ¡n hĂ ng káº¿ hoáº¡ch: nháº­n Approved2Quantity/Approved2Date/UnitPriceInit/Remark theo dĂ²ng, kiá»ƒm tra háº¡n má»©c cĂ²n láº¡i
        // (RemainQuantity = RequestedQuantity - tá»•ng ApprovedQuantity cá»§a cĂ¡c Ä‘Æ¡n bĂ¡n Ä‘Ă£ sinh), tá»± sinh Ord_SalesOrder vá»›i mĂ£ sá»‘ theo quy táº¯c
        // SequenceGetForSOCode (háº­u tá»‘ .01, .02... hoáº·c .01.TCG), vĂ  cáº­p nháº­t tráº¡ng thĂ¡i dĂ²ng/header thĂ nh "F".
        app.MapPost("/api/dms40/soroots/{no}/finish-plan", async (string no, Dms40SoRootFinishPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            // Guard 1: Thá»i gian khĂ´ng Ä‘Æ°á»£c quĂ¡ ngĂ y 3 cá»§a thĂ¡ng (nguá»“n: dtimeCheck > yyyy-MM-03)
            if (now.Day > 3 && dto.BypassDateLimit != true)
            {
                return Results.BadRequest(new
                {
                    error = "DMS40_Ord_SalesOrderRoot_FinishForSOTypePlan_NotAllowFinish",
                    message = "Chá»‰ Ä‘Æ°á»£c phĂ©p hoĂ n táº¥t Ä‘Æ¡n hĂ ng káº¿ hoáº¡ch tá»« ngĂ y 1 Ä‘áº¿n ngĂ y 3 hĂ ng thĂ¡ng (sá»­ dá»¥ng BypassDateLimit = true Ä‘á»ƒ bá» qua trong kiá»ƒm thá»­)."
                });
            }

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard 2: Tráº¡ng thĂ¡i báº¯t buá»™c lĂ  Approved (A)
            if (h.Status != "A")
                return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ hoĂ n táº¥t khi tráº¡ng thĂ¡i lĂ  A (Ä‘Ă£ duyá»‡t).", status = h.Status });

            // Guard 3: SOType báº¯t buá»™c lĂ  Plan ('Plan' hoáº·c 'P')
            var isPlan = string.Equals(h.SOType, "Plan", StringComparison.OrdinalIgnoreCase) || string.Equals(h.SOType, "P", StringComparison.OrdinalIgnoreCase);
            if (!isPlan)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_InvalidSOType", message = "Loáº¡i Ä‘Æ¡n hĂ ng khĂ´ng pháº£i Ä‘Æ¡n káº¿ hoáº¡ch (Plan/P).", soType = h.SOType });

            // Guard 4: Äáº¡i lĂ½ pháº£i tá»“n táº¡i vĂ  Ä‘ang hoáº¡t Ä‘á»™ng
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} khĂ´ng tá»“n táº¡i." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });

            // Guard 5: Dá»¯ liá»‡u dĂ²ng chi tiáº¿t gá»­i lĂªn khĂ´ng Ä‘Æ°á»£c rá»—ng
            var inputLines = dto.Lines ?? new List<Dms40SoRootFinishPlanLineDto>();
            if (inputLines.Count == 0)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = "Danh sĂ¡ch chi tiáº¿t duyá»‡t hoĂ n táº¥t khĂ´ng Ä‘Æ°á»£c rá»—ng." });

            var rootDetails = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // Láº¥y táº¥t cáº£ cĂ¡c dĂ²ng SalesOrder Ä‘Ă£ sinh trÆ°á»›c Ä‘Ă³ tá»« SORCode nĂ y Ä‘á»ƒ tĂ­nh RemainQuantity
            var existingSoCodes = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode).Select(x => x.Id).ToListAsync();
            var existingSoLines = await db.SalesOrderLines.Where(x => x.OrgId == t.OrgId && existingSoCodes.Contains(x.SalesOrderId)).ToListAsync();

            var todayStr = now.ToString("yyyy-MM-dd");

            // Validate tá»«ng dĂ²ng input
            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is null)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = $"KhĂ´ng tĂ¬m tháº¥y dĂ²ng tÆ°Æ¡ng á»©ng vá»›i Model '{il.ModelCode}', Spec '{il.SpecCode}', Color '{il.ColorCode}' trong Ä‘Æ¡n gá»‘c." });

                if (il.Approved2Quantity < 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Sá»‘ lÆ°á»£ng duyá»‡t Approved2Quantity khĂ´ng Ä‘Æ°á»£c Ă¢m.", approved2Quantity = il.Approved2Quantity });

                if (il.UnitPriceInit <= 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "ÄÆ¡n giĂ¡ UnitPriceInit pháº£i lá»›n hÆ¡n 0.", unitPriceInit = il.UnitPriceInit });

                if (il.Approved2Date.HasValue)
                {
                    var app2DateStr = il.Approved2Date.Value.ToString("yyyy-MM-dd");
                    if (string.Compare(app2DateStr, todayStr, StringComparison.Ordinal) < 0)
                        return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidApprovedDate", message = "NgĂ y duyá»‡t Approved2Date khĂ´ng Ä‘Æ°á»£c trong quĂ¡ khá»©.", approved2Date = il.Approved2Date });
                }

                // TĂ­nh RemainQuantity = RequestedQuantity - tá»•ng ApprovedQuantity Ä‘Ă£ duyá»‡t cá»§a cĂ¡c Ä‘Æ¡n bĂ¡n trÆ°á»›c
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
                        message = $"Sá»‘ lÆ°á»£ng duyá»‡t {il.Approved2Quantity} vÆ°á»£t quĂ¡ sá»‘ lÆ°á»£ng cĂ²n láº¡i {remainQty} (ÄĂ£ yĂªu cáº§u: {matchDtl.RequestedQuantity}, ÄĂ£ duyá»‡t Ä‘Æ¡n bĂ¡n trÆ°á»›c: {prevApprovedTotal}).",
                        approved2Quantity = il.Approved2Quantity,
                        remainQuantity = remainQty
                    });
            }

            // SequenceGetForSOCode: Sinh mĂ£ SOCode theo thá»© tá»±
            // TĂ¬m SOCode cÅ© nháº¥t / cao nháº¥t Ä‘Ă£ sinh tá»« SORCode nĂ y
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

            // Sinh SalesOrder náº¿u cĂ³ dĂ²ng cĂ³ Approved2Quantity > 0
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

            // Cáº­p nháº­t Dms40SoRootDetail vĂ  Header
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


        // ===== HoĂ n táº¥t DUYá»†T Äáº¶C BIá»†T Ä‘Æ¡n káº¿ hoáº¡ch DMS40 â€” `DMS40_Ord_SalesOrderRoot_FisnishSpecialFromPAToF_New20251117` =====
        // Nguá»“n: `TERP.BizHTC/DataWH/BizHTC.Order.cs:4030` (gá»i SpecialApprX 0.30.Order.cs:9298 rá»“i FinishForSOTypePlanX_New20251117 BizHTC.Order.cs:3050).
        // Gá»i tá»« FrmUpgradeOrderApprovePlan.cs:577 (`dms40OrdSalesOrderRootService.DMS40_Ord_SalesOrderRoot_FisnishSpecialFromPAToF`).
        // KhĂ¡c biá»‡t vá»›i finish-plan: khĂ´ng cháº·n ngĂ y duyá»‡t (Day > 3), duyá»‡t tháº³ng tá»« tráº¡ng thĂ¡i Pending ("P") hoáº·c Approved ("A").
        // Äáº·c biá»‡t (Rule 2025-11-17): chá»‰ chuyá»ƒn tráº¡ng thĂ¡i gá»‘c vĂ  chi tiáº¿t thĂ nh "F" khi Ä‘Ă£ Ä‘Æ°á»£c duyá»‡t Äá»¦ Sá» LÆ¯á»¢NG (RequestedQuantity - TotalApproved == 0); náº¿u chÆ°a Ä‘á»§, giá»¯ tráº¡ng thĂ¡i "A" Ä‘á»ƒ duyá»‡t tiáº¿p.
        app.MapPost("/api/dms40/soroots/{no}/finish-special", async (string no, Dms40SoRootFinishPlanDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;

            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });

            // Guard 1: Tráº¡ng thĂ¡i P hoáº·c A
            if (h.Status != "P" && h.Status != "A")
                return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ duyá»‡t hoĂ n táº¥t Ä‘áº·c biá»‡t khi tráº¡ng thĂ¡i lĂ  P (chá» duyá»‡t) hoáº·c A (Ä‘Ă£ duyá»‡t).", status = h.Status });

            // Guard 2: SOType báº¯t buá»™c lĂ  Plan ('Plan' hoáº·c 'P')
            var isPlan = string.Equals(h.SOType, "Plan", StringComparison.OrdinalIgnoreCase) || string.Equals(h.SOType, "P", StringComparison.OrdinalIgnoreCase);
            if (!isPlan)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_InvalidSOType", message = "Loáº¡i Ä‘Æ¡n hĂ ng khĂ´ng pháº£i Ä‘Æ¡n káº¿ hoáº¡ch (Plan/P).", soType = h.SOType });

            // Guard 3: Äáº¡i lĂ½ tá»“n táº¡i & Ä‘ang hoáº¡t Ä‘á»™ng
            var dlr = await db.Dealers.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == h.DealerCode);
            if (dlr is null) return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} khĂ´ng tá»“n táº¡i." });
            if (dlr.FlagActive != "1") return Results.BadRequest(new { error = $"Äáº¡i lĂ½ {h.DealerCode} Ä‘ang ngá»«ng hoáº¡t Ä‘á»™ng." });

            // Guard 4: Dá»¯ liá»‡u dĂ²ng chi tiáº¿t
            var inputLines = dto.Lines ?? new List<Dms40SoRootFinishPlanLineDto>();
            if (inputLines.Count == 0)
                return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = "Danh sĂ¡ch chi tiáº¿t duyá»‡t hoĂ n táº¥t khĂ´ng Ä‘Æ°á»£c rá»—ng." });

            var rootDetails = await db.Dms40SoRootDetails.Where(l => l.OrgId == t.OrgId && l.SoRootId == h.Id).ToListAsync();

            // TĂ­nh existing sales orders
            var existingSoCodes = await db.SalesOrders.Where(x => x.OrgId == t.OrgId && x.SORCode == h.SORCode).Select(x => x.Id).ToListAsync();
            var existingSoLines = await db.SalesOrderLines.Where(x => x.OrgId == t.OrgId && existingSoCodes.Contains(x.SalesOrderId)).ToListAsync();

            var todayStr = now.ToString("yyyy-MM-dd");

            // Láº·p kiá»ƒm tra Validate tá»«ng dĂ²ng input
            foreach (var il in inputLines)
            {
                var matchDtl = rootDetails.FirstOrDefault(l =>
                    string.Equals(l.ModelCode, il.ModelCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.SpecCode, il.SpecCode, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(l.ColorCode, il.ColorCode, StringComparison.OrdinalIgnoreCase));

                if (matchDtl is null)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_DMS40_Ord_SalesOrderRootDetailTblInvalid", message = $"KhĂ´ng tĂ¬m tháº¥y dĂ²ng tÆ°Æ¡ng á»©ng vá»›i Model '{il.ModelCode}', Spec '{il.SpecCode}', Color '{il.ColorCode}' trong Ä‘Æ¡n gá»‘c." });

                if (il.Approved2Quantity < 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "Sá»‘ lÆ°á»£ng duyá»‡t Approved2Quantity khĂ´ng Ä‘Æ°á»£c Ă¢m.", approved2Quantity = il.Approved2Quantity });

                if (il.UnitPriceInit <= 0)
                    return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidValue", message = "ÄÆ¡n giĂ¡ UnitPriceInit pháº£i lá»›n hÆ¡n 0.", unitPriceInit = il.UnitPriceInit });

                if (il.Approved2Date.HasValue)
                {
                    var app2DateStr = il.Approved2Date.Value.ToString("yyyy-MM-dd");
                    if (string.Compare(app2DateStr, todayStr, StringComparison.Ordinal) < 0)
                        return Results.BadRequest(new { error = "DMS40_OSOR_FinishForSOTypePlanX_Input_InvalidApprovedDate", message = "NgĂ y duyá»‡t Approved2Date khĂ´ng Ä‘Æ°á»£c trong quĂ¡ khá»©.", approved2Date = il.Approved2Date });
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
                        message = $"Sá»‘ lÆ°á»£ng duyá»‡t {il.Approved2Quantity} vÆ°á»£t quĂ¡ sá»‘ lÆ°á»£ng cĂ²n láº¡i {remainQty} (ÄĂ£ yĂªu cáº§u: {matchDtl.RequestedQuantity}, ÄĂ£ duyá»‡t Ä‘Æ¡n bĂ¡n trÆ°á»›c: {prevApprovedTotal}).",
                        approved2Quantity = il.Approved2Quantity,
                        remainQuantity = remainQty
                    });
            }

            // Náº¿u "P", cháº¡y logic SpecialApprX trÆ°á»›c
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
            // SequenceGetForSOCode: Sinh mĂ£ SOCode theo thá»© tá»±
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

            // Rule 2025-11-17: Duyá»‡t háº¿t Ä‘Æ¡n hĂ ng má»›i Ä‘áº©y vá» F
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


        // ===== đŸ”´ #208 HUá»¶ ÄÆ N Gá»C â€” `DMS40_Ord_SalesOrderRoot_Cancel1` (78681) / `Cancel2` (79242) =====
        // Nguá»“n: `DataWH/Biz.HTC.WH.cs` (csproj <Compile> 272). TWIN FILE: hai hĂ m nĂ y CĂ’N á»Ÿ
        //   `DataWH/Biz.HTC.WH.Rel.20230823.cs` (74835/75396) â€” file Ä‘Ă³ KHĂ”NG cĂ³ trong csproj â‡’ **FILE CHáº¾T** (xĂ¡c Ä‘á»‹nh á»Ÿ #200).
        //
        // đŸ”´ BÆ¯á»C 3B â€” bĂ i há»c Ä‘o Ä‘Ăºng: md5 theo Sá» DĂ’NG cá»‘ Ä‘á»‹nh (78681-79800) cho káº¿t quáº£ Lá»†CH giá»¯a 2 mĂ¡y
        //   (`2325b86e` vs `07dfeaa7`), nhÆ°ng diff cho tháº¥y chá»‰ lĂ  **lá»‡ch offset 5 dĂ²ng** â€” báº£n 150 cĂ³ thĂªm 5 dĂ²ng
        //   á»Ÿ TRÆ¯á»C vĂ¹ng nĂ y. CÄƒn láº¡i theo **Má»C HĂ€M** (150 táº¡i 78686): md5 = `2325b86e` **KHá»P**. Ná»™i dung y há»‡t.
        //
        // Hai lá»‡nh, hai guard khĂ¡c nhau â€” port cÅ© gá»™p thĂ nh má»™t Ä‘iá»u kiá»‡n `P or A` (Ä‘Ăºng vá» Táº¬P Há»¢P, nĂªn giá»¯),
        //   nhÆ°ng bá» sĂ³t pháº§n GHI:
        //     `Cancel1`: guard `SORStatus = SORStatus.Pending` ("P")   â†’ `SORStatus = "C"`
        //     `Cancel2`: guard `SORStatus = SORStatus.Approved` ("A")  â†’ `SORStatus = "C"`
        //   Cáº£ hai Ä‘á»u ghi `CancelDTime` Â· `CancelBy` Â· `LogLUDateTime` Â· `LogLUBy`,
        //   vĂ  đŸ”´ **CASCADE** `DMS40_Ord_SalesOrderRootDetail.SORStatusDtl = "C"` + `LogLU*` trĂªn Má»ŒI dĂ²ng chi tiáº¿t.
        app.MapPost("/api/dms40/soroots/{no}/cancel", async (string no, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            no = no.Trim().ToUpperInvariant();
            var h = await db.Dms40SoRoots.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SORCode == no);
            if (h is null) return Results.NotFound(new { no });
            // Giá»¯ Ä‘iá»u kiá»‡n gá»™p: `Cancel1` nháº­n "P", `Cancel2` nháº­n "A" â€” há»£p láº¡i Ä‘Ăºng báº±ng táº­p {P, A}.
            if (h.Status is not ("P" or "A")) return Results.BadRequest(new { error = "Chá»‰ cĂ³ thá»ƒ há»§y khi tráº¡ng thĂ¡i lĂ  P hoáº·c A." });

            var who = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var now = DateTime.Now;
            var branch = h.Status == "P" ? "Cancel1" : "Cancel2";   // ghi láº¡i nhĂ¡nh nguá»“n tÆ°Æ¡ng á»©ng
            h.Status = "C";
            h.CancelDTime = now; h.CancelBy = who;
            h.LogLUDateTime = now; h.LogLUBy = who;

            var dtls = await db.Dms40SoRootDetails.Where(x => x.OrgId == t.OrgId && x.SoRootId == h.Id).ToListAsync();
            foreach (var d in dtls) { d.SORStatusDtl = "C"; d.LogLUDateTime = now; d.LogLUBy = who; }

            await db.SaveChangesAsync();
            return Results.Ok(new { h.SORCode, h.Status, h.CancelDTime, h.CancelBy, branch, cancelledDetailRows = dtls.Count });
        }).RequireAuthorization();


        // ===== Máº«u há»£p Ä‘á»“ng cá»§a Ä‘áº¡i lĂ½ (DealerContractForm â€” port 1:1 FrmDlr_Mst_DealerContractForm, 2010.HTC) =====
        app.MapGet("/api/dealercontractforms", async (AppDbContext db, ITenantContext t, string? dealer, string? q, bool? all) =>
        {
            var qry = db.DealerContractForms.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.ContractFNo.Contains(q!) || x.ContractFName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DealerCode).Take(500).Select(x => new { x.Id, x.DealerCode, x.ContractFNo, x.ContractFName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1255 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealercontractforms", async (DealerContractFormDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var fno = (dto.ContractFNo ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(fno)) return Results.BadRequest(new { error = "ChÆ°a chá»n mĂ£ máº«u há»£p Ä‘á»“ng." });
            var row = await db.DealerContractForms.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer);
            if (row is null) { row = new DealerContractForm { OrgId = t.OrgId, DealerCode = dealer }; db.DealerContractForms.Add(row); }
            row.ContractFNo = fno; row.ContractFName = dto.ContractFName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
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


        // ===== Kho táº¡i Ä‘áº¡i lĂ½ (DealerStorageLocal â€” port 1:1 FrmDlr_StorageLocal, 2010.HTC) =====
        app.MapGet("/api/dealerstoragelocals", async (AppDbContext db, ITenantContext t, string? dealer, string? q, bool? all) =>
        {
            var qry = db.DealerStorageLocals.Where(x => x.OrgId == t.OrgId);
            if (all != true) qry = qry.Where(x => x.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealer)) qry = qry.Where(x => x.DealerCode == dealer);
            if (!string.IsNullOrWhiteSpace(q)) qry = qry.Where(x => x.StorageCode.Contains(q!) || x.StorageName!.Contains(q!));
            var items = await qry.OrderBy(x => x.DealerCode).ThenBy(x => x.StorageCode).Take(500).Select(x => new { x.Id, x.DealerCode, x.StorageCode, x.StorageName, x.DealerName, x.FlagActive, x.UpdatedAt }).ToListAsync();   // #1276 Â§12
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        app.MapPost("/api/dealerstoragelocals", async (DealerStorageLocalDto dto, AppDbContext db, ITenantContext t) =>
        {
            var dealer = (dto.DealerCode ?? "").Trim();
            var code = (dto.StorageCode ?? "").Trim();
            if (string.IsNullOrWhiteSpace(dealer)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ Ä‘áº¡i lĂ½." });
            if (string.IsNullOrWhiteSpace(code)) return Results.BadRequest(new { error = "ChÆ°a nháº­p mĂ£ kho." });
            var row = await db.DealerStorageLocals.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.StorageCode == code);
            if (row is null) { row = new DealerStorageLocal { OrgId = t.OrgId, DealerCode = dealer, StorageCode = code }; db.DealerStorageLocals.Add(row); }
            row.StorageName = dto.StorageName; row.DealerName = dto.DealerName; row.UpdatedAt = DateTime.Now;
            if (!string.IsNullOrWhiteSpace(dto.FlagActive)) row.FlagActive = dto.FlagActive!;
            await db.SaveChangesAsync();
            return Results.Ok(new { row.Id, row.DealerCode, row.StorageCode, row.StorageName, row.FlagActive });
        }).RequireAuthorization();


        app.MapDelete("/api/dealerstoragelocals/{dealerCode}/{storageCode}", async (string dealerCode, string storageCode, AppDbContext db, ITenantContext t) =>
        {
            // port 1:1 Dlr_StorageLocal_Delete_New20181119 (Biz.HTC.WH.cs:74509) â€” xoĂ¡ tháº­t theo (DealerCode, StorageCode), nguá»“n khĂ´ng cĂ³ guard tá»“n-táº¡i/active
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


        // ===== Cáº­p nháº­t thĂ´ng tin hĂ³a Ä‘Æ¡n/tháº¿ cháº¥p theo VIN (CarVinInvoiceInfo â€” port 1:1 FrmCapNhatThongTinHoaDon, 2010.HTC) =====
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
            if (rows.Count == 0) return Results.BadRequest(new { error = "KhĂ´ng cĂ³ xe Ä‘á»ƒ cáº­p nháº­t." });
            var dup = rows.GroupBy(r => r.VIN!.Trim().ToUpperInvariant()).FirstOrDefault(g => g.Count() > 1);
            if (dup != null) return Results.BadRequest(new { error = $"VIN {dup.Key} bá»‹ trĂ¹ng trong file." });
            // validate: ngĂ y káº¿t thĂºc tháº¿ cháº¥p >= ngĂ y báº¯t Ä‘áº§u
            foreach (var r in rows)
                if (r.MortageStartDate.HasValue && r.MortageEndDate.HasValue && r.MortageEndDate < r.MortageStartDate)
                    return Results.BadRequest(new { error = $"VIN {r.VIN}: ngĂ y káº¿t thĂºc tháº¿ cháº¥p pháº£i >= ngĂ y báº¯t Ä‘áº§u." });
            var by = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            var vins = rows.Select(r => r.VIN!.Trim().ToUpperInvariant()).ToHashSet();
            // #420 Guard nhĂ¡nh HOĂ ÄÆ N NHĂ€ MĂY = `Car_VIN_UpdMulti_InvoiceFactory_New20210111` (BizHTC.Car.cs:1701, WS LIVE). Mode "factory"
            //   (máº·c Ä‘á»‹nh khi cĂ³ dĂ²ng nháº­p InvoiceNoFactory/InvoiceFactoryDate); "transferred" = nhĂ¡nh chuyá»ƒn nhÆ°á»£ng (guard riĂªng â€” ná»£).
            //   Má»—i VIN: myCar_CheckVIN (pháº£i cĂ³ â‡’ CommonAppData_CarVINNotFound) â†’ myVIN_CheckCanHoaDon (Car.Profile.cs:85: spec CKD HOáº¶C
            //   Mst_CarSpec.FlagInvoiceFactory = "1" â‡’ PHáº¢I cĂ³ HÄ nhĂ  mĂ¡y; khĂ´ng cĂ³ spec â‡’ CarVINUpdate_InvalidVIN):
            //     khĂ´ng Ä‘Æ°á»£c HÄ mĂ  nháº­p sá»‘/ngĂ y â‡’ _InvalidvinFlagInvoiceFactory; Ä‘Æ°á»£c HÄ: sá»‘ rá»—ng â‡’ _InvalidInvoiceNoFactory, ngĂ y rá»—ng â‡’
            //     _InvalidInvoiceFactoryDate, Car_VIN.CODate rá»—ng â‡’ _InvalidVIN; nháº­p sá»‘ HÄ mĂ  Car_VIN.CONo rá»—ng â‡’ _CONoIsNotNull.
            //   Hiá»‡u á»©ng lĂªn Car_VIN (CarVinMaster): Ä‘á»§ há»“ sÆ¡ (DocumentsStatus + CONo [+ CODate + sá»‘/ngĂ y HÄ khi Ä‘Æ°á»£c HÄ]) â‡’
            //     StatusMortageEnd = "A" (TConst.Stage.Approved) + LogDateTimeStatusMortageEnd = bĂ¢y giá» â‡’ DRFullDocDate = má»‘c Ä‘Ă³.
            var modeFactory = string.Equals(dto.Mode, "factory", StringComparison.OrdinalIgnoreCase)
                || (dto.Mode is null && rows.Any(r => !string.IsNullOrWhiteSpace(r.InvoiceNoFactory) || r.InvoiceFactoryDate.HasValue));
            if (modeFactory)
            {
                var masters = await db.CarVinMasters.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync();
                var specCodes = masters.Select(m => m.SpecCode).Where(s => s != null).Distinct().ToList();
                var specs = await db.CarSpecs.Where(x => x.OrgId == t.OrgId && specCodes.Contains(x.SpecCode)).ToListAsync();
                foreach (var (r, i) in rows.Select((r, i) => (r, i)))
                {
                    var vin = r.VIN!.Trim().ToUpperInvariant();
                    var cv = masters.FirstOrDefault(m => m.VIN == vin);
                    if (cv is null) return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} khĂ´ng tá»“n táº¡i.", code = "CommonAppData_CarVINNotFound", vin });
                    var sp = specs.FirstOrDefault(s => s.SpecCode == cv.SpecCode);
                    if (sp is null) return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} khĂ´ng cĂ³ spec há»£p lá»‡.", code = "CarVINUpdate_InvalidVIN", vin });
                    var can = string.Equals(sp.AssemblyStatus, "CKD", StringComparison.OrdinalIgnoreCase) || (sp.FlagInvoiceFactory ?? "").Trim() == "1";
                    var invNo = (r.InvoiceNoFactory ?? "").Trim();
                    var docOk = !string.IsNullOrWhiteSpace(cv.DocumentsStatus); var coOk = !string.IsNullOrWhiteSpace(cv.CONo);
                    string? statusEnd = cv.StatusMortageEnd; DateTime? logEnd = cv.LogDateTimeStatusMortageEnd;
                    if (!can)
                    {
                        if (invNo != "") return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} khĂ´ng thuá»™c diá»‡n hoĂ¡ Ä‘Æ¡n nhĂ  mĂ¡y nhÆ°ng cĂ³ nháº­p hoĂ¡ Ä‘Æ¡n.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidvinFlagInvoiceFactory", vin });
                        if (docOk && coOk) { statusEnd = "A"; logEnd = DateTime.Today; }
                    }
                    else
                    {
                        if (invNo == "") return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} chÆ°a cĂ³ sá»‘ hoĂ¡ Ä‘Æ¡n nhĂ  mĂ¡y.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceNoFactory", vin });
                        if (r.InvoiceFactoryDate is null) return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} chÆ°a cĂ³ ngĂ y hoĂ¡ Ä‘Æ¡n nhĂ  mĂ¡y.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidInvoiceFactoryDate", vin });
                        if (cv.CODate is null) return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} chÆ°a cĂ³ ngĂ y CO.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_InvalidVIN", vin });
                        if (docOk && coOk) { statusEnd = "A"; logEnd = DateTime.Now; }
                    }
                    if (invNo != "" && !coOk) return Results.BadRequest(new { error = $"DĂ²ng {i + 1}: VIN {vin} chÆ°a cĂ³ sá»‘ CO nĂªn chÆ°a nháº­p Ä‘Æ°á»£c hoĂ¡ Ä‘Æ¡n.", code = "Car_VIN_UpdMulti_InvoiceFactory_CarVINTbl_CONoIsNotNull", vin });
                    if (!string.IsNullOrEmpty(statusEnd) && logEnd is not null) { cv.StatusMortageEnd = statusEnd; cv.LogDateTimeStatusMortageEnd = logEnd; cv.DRFullDocDate = logEnd; }
                    cv.LogLUDateTime = DateTime.Now; cv.LogLUBy = by;
                }
            }
            var existing = await db.CarVinInvoiceInfos.Where(x => x.OrgId == t.OrgId && vins.Contains(x.VIN)).ToListAsync();
            var byVin = existing.ToDictionary(x => x.VIN, x => x);
            int added = 0, updated = 0; var now = DateTime.Now;
            foreach (var r in rows)
            {
                var vin = r.VIN!.Trim().ToUpperInvariant();
                if (!byVin.TryGetValue(vin, out var row)) { row = new CarVinInvoiceInfo { OrgId = t.OrgId, VIN = vin }; db.CarVinInvoiceInfos.Add(row); added++; } else updated++;
                row.InvoiceNoFactory = r.InvoiceNoFactory; row.InvoiceFactoryDate = r.InvoiceFactoryDate; row.BillNo = r.BillNo; row.CQNo = r.CQNo; row.CONo = r.CONo;
                row.MortageBankCode = r.MortageBankCode; row.MortageStartDate = r.MortageStartDate; row.MortageEndDate = r.MortageEndDate; row.RedeemDate = r.RedeemDate;
                // #400 FrmCapNhatThongTinHoaDon: Ă´ rá»—ng trong Excel â‡’ GIá»® giĂ¡ trá»‹ Ä‘ang cĂ³ (dr[x] = IsNullOrEmpty(excel) ? rowDB : excel, :208-218).
                if (!string.IsNullOrEmpty(r.InvoiceFactorySearch)) row.InvoiceFactorySearch = r.InvoiceFactorySearch;
                if (!string.IsNullOrEmpty(r.InvoiceSpecName)) row.InvoiceSpecName = r.InvoiceSpecName.Trim();   // biz StdString
                if (!string.IsNullOrEmpty(r.InvoiceNoTransferred)) row.InvoiceNoTransferred = r.InvoiceNoTransferred;
                if (!string.IsNullOrEmpty(r.InvoiceTransferredSearch)) row.InvoiceTransferredSearch = r.InvoiceTransferredSearch;
                if (r.InvoiceTransferredDate is not null) row.InvoiceTransferredDate = r.InvoiceTransferredDate;
                row.UpdatedBy = by; row.UpdatedAt = now;
            }
            await db.SaveChangesAsync();
            return Results.Ok(new { added, updated });
        }).RequireAuthorization();


        // ===== #322 Danh má»¥c cáº£ng (Mst_Port â€” FrmPort, Admin/Dealer) =====
        app.MapGet("/api/mstports", async (AppDbContext db, ITenantContext t, string? portType, string? province) =>
        {
            var q = db.MstPorts.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(portType)) q = q.Where(x => x.PortType == portType.Trim().ToUpper());
            if (!string.IsNullOrWhiteSpace(province)) q = q.Where(x => x.ProvinceCode == province.Trim().ToUpper());
            var items = await q.OrderBy(x => x.PortCode)
                .Select(x => new { x.PortCode, x.PortName, x.PortAddress, x.PortType, x.ProvinceCode, x.FlagActive, x.CreatedDate, x.CreatedBy, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();


        // FrmPort.btnApply_Click: mĂ£ Ä‘Ă£ cĂ³ â‡’ Sá»¬A, chÆ°a cĂ³ â‡’ THĂM; dĂ²ng DELETE â‡’ xoĂ¡ (FlagIsDelete="1").
        app.MapPost("/api/mstports", async (MstPortDto dto, AppDbContext db, ITenantContext t, System.Security.Claims.ClaimsPrincipal user) =>
        {
            var code = (dto.PortCode ?? "").ToUpper().Trim();
            if (code.Length == 0) return Results.BadRequest(new { code = "CommonAppData_PortCodeBeBlank", error = "Thiáº¿u mĂ£ cáº£ng (PortCode)." });
            var r = await db.MstPorts.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.PortCode == code);
            if (dto.FlagIsDelete == "1")
            {
                if (r is null) return Results.NotFound(new { code = "CommonAppData_MstPortNotFound", error = "KhĂ´ng tĂ¬m tháº¥y cáº£ng.", portCode = code });
                db.MstPorts.Remove(r); await db.SaveChangesAsync();
                return Results.Ok(new { portCode = code, deleted = true });
            }
            // gviewExcel_ValidatingEditor: má»i Ă´ báº¯t buá»™c (MSG_WARNING_EMPTY_VALUE) trá»« Ä‘á»‹a chá»‰.
            if (string.IsNullOrWhiteSpace(dto.PortName)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "TĂªn cáº£ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.PortType)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "Loáº¡i cáº£ng khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
            if (string.IsNullOrWhiteSpace(dto.ProvinceCode)) return Results.BadRequest(new { code = "MSG_WARNING_EMPTY_VALUE", error = "MĂ£ tá»‰nh khĂ´ng Ä‘Æ°á»£c Ä‘á»ƒ trá»‘ng." });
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

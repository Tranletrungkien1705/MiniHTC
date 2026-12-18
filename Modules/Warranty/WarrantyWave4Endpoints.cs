using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Bảo hành / CSKH / Loyalty / Voucher / Email-SMS CSKH Wave 4 (10 màn canonical từ 2010.HTC &amp; 2021.1.TCMotor).
/// Tách độc lập hoàn toàn với Program.cs — chỉ gắn 1 dòng `app.MapWarrantyWave4Endpoints();` trong WarrantyModuleEndpoints.
/// </summary>
public static class WarrantyWave4Endpoints
{
    private static readonly Regex SpecialNameRegex = new(@"[~`!@#$%^&*+=[\]{}\\|;:'""<>/?]", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> EmailSendModeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Gửi một lần",
        ["2"] = "Gửi hàng ngày",
        ["3"] = "Gửi hàng tuần"
    };

    private static readonly Dictionary<string, string> EmailTypeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0"] = "Chưa phân loại",
        ["1"] = "Thông báo chiến dịch",
        ["2"] = "Nhắc bảo dưỡng",
        ["3"] = "Mừng sinh nhật",
        ["4"] = "Hẹn khách hàng",
        ["5"] = "Khuyến mại",
        ["6"] = "Thông báo sửa xong",
        ["7"] = "Khác"
    };

    private static readonly Dictionary<string, string> SmsStageTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["N"] = "Khởi tạo",
        ["P"] = "Chờ gửi",
        ["G"] = "Đang gửi",
        ["C"] = "Đã hủy",
        ["F"] = "Hoàn thành",
        ["R"] = "Từ chối / Lỗi"
    };

    private static string Who(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();

    private static string LikePat(string raw)
    {
        var esc = raw.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return $"%{esc}%";
    }

    /// <summary>
    /// Đảm bảo index idempotent (SQLite &amp; PostgreSQL) và seed dữ liệu mẫu Wave 4.
    /// </summary>
    internal static void EnsureWave4SchemaAndSeed(WebApplication app)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var isPg = db.Database.IsNpgsql();

            var ddl = isPg
                ? new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_InvCarWar_Org_Vin\" ON public.\"InvCarWarranties\" (\"OrgId\", \"VIN\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_MemVoucher_Org_Mem\" ON public.\"MemberVouchers\" (\"OrgId\", \"MemberNo\", \"VoucherNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_EmailAutoCfg_Org_Dl\" ON public.\"EmailConfigSendAutos\" (\"OrgId\", \"DealerCode\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_SmsBatch_Org_Id\" ON public.\"SmsBatches\" (\"OrgId\", \"BatchId\")"
                }
                : new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_InvCarWar_Org_Vin\" ON \"InvCarWarranties\" (\"OrgId\", \"VIN\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_MemVoucher_Org_Mem\" ON \"MemberVouchers\" (\"OrgId\", \"MemberNo\", \"VoucherNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_EmailAutoCfg_Org_Dl\" ON \"EmailConfigSendAutos\" (\"OrgId\", \"DealerCode\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War4_SmsBatch_Org_Id\" ON \"SmsBatches\" (\"OrgId\", \"BatchId\")"
                };

            foreach (var sql in ddl)
            {
                try { db.Database.ExecuteSqlRaw(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave4Endpoints non-critical fallback: {ex.Message}"); }
            }

            SeedWave4DemoData(db);
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave4Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static void SeedWave4DemoData(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;
        if (!db.Orgs.Any(o => o.Id == orgId)) return;
        var now = DateTime.Now;

        if (!db.Areas.Any(a => a.OrgId == orgId && a.AreaCode == "MB"))
        {
            db.Areas.AddRange(
                new Area { OrgId = orgId, AreaCode = "MB", AreaName = "Miền Bắc", Level = 1, Status = "1" },
                new Area { OrgId = orgId, AreaCode = "MN", AreaName = "Miền Nam", Level = 1, Status = "1" }
            );
        }

        if (!db.MstProvinces.Any(p => p.OrgId == orgId && p.ProvinceCode == "01"))
        {
            db.MstProvinces.AddRange(
                new MstProvince { OrgId = orgId, ProvinceCode = "01", ProvinceName = "Hà Nội", AreaCode = "MB", FlagActive = "1" },
                new MstProvince { OrgId = orgId, ProvinceCode = "79", ProvinceName = "TP. Hồ Chí Minh", AreaCode = "MN", FlagActive = "1" }
            );
        }

        if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "VN001"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN001", DealerName = "Hyundai Đông Đô",
                FlagActive = "1", Status = "1", ProvinceCode = "01", Address = "Số 11 Hoàng Cầu, Hà Nội"
            });
        }
        if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "VN002"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN002", DealerName = "Hyundai Gia Định",
                FlagActive = "1", Status = "1", ProvinceCode = "79", Address = "94-96 Phạm Đình Hổ, TP.HCM"
            });
        }

        if (!db.DealerZones.Any(z => z.OrgId == orgId && z.DealerCode == "VN001"))
        {
            db.DealerZones.AddRange(
                new DealerZone { OrgId = orgId, DealerCode = "VN001", ZoneCode = "ZONE_MB", FlagActive = "1" },
                new DealerZone { OrgId = orgId, DealerCode = "VN002", ZoneCode = "ZONE_MN", FlagActive = "1" }
            );
        }

        if (!db.CarVinMasters.Any(c => c.OrgId == orgId && c.VIN == "RLUW4CTMCARE00001"))
        {
            db.CarVinMasters.AddRange(
                new CarVinMaster
                {
                    OrgId = orgId, VIN = "RLUW4CTMCARE00001", ModelCode = "ACCENT", SpecCode = "ACC15AT",
                    ColorCode = "W", DealerCode = "VN001", EngineNo = "G4FLW401", CreatedDate = now.AddDays(-60)
                },
                new CarVinMaster
                {
                    OrgId = orgId, VIN = "RLUW4CTMCARE00002", ModelCode = "TUCSON", SpecCode = "TUC20AT",
                    ColorCode = "B", DealerCode = "VN002", EngineNo = "G4NAW402", CreatedDate = now.AddDays(-45)
                }
            );
        }

        if (!db.DealerDeals.Any(d => d.OrgId == orgId && d.DealNo == "DEAL-W4-001"))
        {
            var deal1 = new DealerDeal
            {
                OrgId = orgId, DealNo = "DEAL-W4-001", DealerCode = "VN001", CustomerCodeBuyer = "CUS-W4-001",
                CtmCareFlag = "1", CtmCareUpdDate = now.AddDays(-5), CtmCareUpdBy = "admin",
                FlagInitDeal = "0", SalesType = "RETAIL", DealDate = now.AddDays(-20), CreatedDate = now.AddDays(-20)
            };
            var deal2 = new DealerDeal
            {
                OrgId = orgId, DealNo = "DEAL-W4-002", DealerCode = "VN002", CustomerCodeBuyer = "CUS-W4-002",
                CtmCareFlag = "0", FlagInitDeal = "0", SalesType = "RETAIL", DealDate = now.AddDays(-12), CreatedDate = now.AddDays(-12)
            };
            db.DealerDeals.AddRange(deal1, deal2);
            db.SaveChanges();

            db.DealerDealDetails.AddRange(
                new DealerDealDetail
                {
                    OrgId = orgId, DealId = deal1.Id, CarId = "RLUW4CTMCARE00001", VIN = "RLUW4CTMCARE00001",
                    DeliveryDate = now.AddDays(-18), PlateNo = "30K-401.11", FlagCurrent = "1", PriceAFVAT = 540000000m
                },
                new DealerDealDetail
                {
                    OrgId = orgId, DealId = deal2.Id, CarId = "RLUW4CTMCARE00002", VIN = "RLUW4CTMCARE00002",
                    DeliveryDate = now.AddDays(-10), PlateNo = "51K-402.22", FlagCurrent = "1", PriceAFVAT = 820000000m
                }
            );
        }

        if (!db.InvCarWarranties.Any(w => w.OrgId == orgId && w.VIN == "RLUW4INVWAR000001"))
        {
            db.InvCarWarranties.AddRange(
                new InvCarWarranty
                {
                    OrgId = orgId, VIN = "RLUW4INVWAR000001", PlateNo = "30K-411.01", ModelCode = "ACCENT",
                    SpecCode = "ACC15AT", DealerCode = "VN001",
                    WarrantyDate = now.AddYears(-1).Date, DealerDateExpired = now.AddDays(20).Date,
                    HTCVDateExpired = now.AddYears(2).Date, CarWarrantyStatus = "P",
                    CustomerCode = "CUS-W4-001", CustomerName = "Nguyễn Văn Thành", CustomerPhoneNo = "0904111401",
                    Remark = "Xe sắp hết hạn bảo hành đại lý"
                },
                new InvCarWarranty
                {
                    OrgId = orgId, VIN = "RLUW4INVWAR000002", PlateNo = "51K-412.02", ModelCode = "SOLATI",
                    SpecCode = "SOL16MT", DealerCode = "VN002",
                    WarrantyDate = now.AddMonths(-8).Date, DealerDateExpired = now.AddMonths(16).Date,
                    HTCVDateExpired = now.AddYears(2).Date, CarWarrantyStatus = "A",
                    CustomerCode = "CUS-W4-002", CustomerName = "Trần Minh Quân", CustomerPhoneNo = "0908222402",
                    CustomerConfirmDate = now.AddMonths(-8).Date, Remark = "Đã xác nhận bảo hành"
                }
            );
        }

        if (!db.LoyaltyCards.Any(l => l.OrgId == orgId && l.MemberNo == "MEM-W4-001"))
        {
            db.LoyaltyCards.AddRange(
                new LoyaltyCard
                {
                    OrgId = orgId, CardNo = "CARD-880001", MemberNo = "MEM-W4-001",
                    CardTypeUse = "G", CardTypeInit = "S", CardStatus = "APPROVE",
                    EffDateStart = now.AddYears(-1), EffDateEnd = now.AddYears(2),
                    PointTotal = 500000m, PointAvail = 350000m, AmountTotal = 50000000m, AmountAvail = 35000000m
                },
                new LoyaltyCard
                {
                    OrgId = orgId, CardNo = "CARD-880002", MemberNo = "MEM-W4-002",
                    CardTypeUse = "P", CardTypeInit = "G", CardStatus = "APPROVE",
                    EffDateStart = now.AddMonths(-6), EffDateEnd = now.AddYears(3),
                    PointTotal = 1200000m, PointAvail = 900000m, AmountTotal = 120000000m, AmountAvail = 90000000m
                }
            );
        }

        if (!db.DealerMemberQueries.Any(q => q.OrgId == orgId && q.MemberNo == "MEM-W4-001"))
        {
            db.DealerMemberQueries.Add(new DealerMemberQuery
            {
                OrgId = orgId, DealerCode = "VN001", MemberNo = "MEM-W4-001",
                PhoneNo = "0904111401", CardNo = "CARD-880001", MemberStatus = "APPROVE", QueriedAt = now.AddDays(-2)
            });
        }

        if (!db.MemberVouchers.Any(v => v.OrgId == orgId && v.VoucherNo == "VC-W4-001"))
        {
            db.MemberVouchers.AddRange(
                new MemberVoucher
                {
                    OrgId = orgId, MemberNo = "MEM-W4-001", VoucherNo = "VC-W4-001",
                    PointVCTotal = 500000m, PointVCRemain = 400000m, PointVCLimit = 200000m,
                    PointExpireDate = now.AddMonths(6).Date
                },
                new MemberVoucher
                {
                    OrgId = orgId, MemberNo = "MEM-W4-001", VoucherNo = "VC-W4-002",
                    PointVCTotal = 300000m, PointVCRemain = 300000m, PointVCLimit = 150000m,
                    PointExpireDate = now.AddMonths(3).Date
                }
            );
        }

        if (!db.RepairOrders.Any(r => r.OrgId == orgId && r.RONo == "RO-W4-001"))
        {
            db.RepairOrders.AddRange(
                new RepairOrder
                {
                    OrgId = orgId, RONo = "RO-W4-001", DealerCode = "VN001", LicensePlate = "30K-411.01",
                    Vin = "RLUW4INVWAR000001", CusName = "Nguyễn Văn Thành", Status = "HRO",
                    CheckInDate = now.AddHours(-3), CusRequest = "Bảo dưỡng định kỳ 10.000 km"
                },
                new RepairOrder
                {
                    OrgId = orgId, RONo = "RO-W4-002", DealerCode = "VN002", LicensePlate = "51K-412.02",
                    Vin = "RLUW4INVWAR000002", CusName = "Trần Minh Quân", Status = "PAID",
                    CheckInDate = now.AddDays(-4), CusRequest = "Đã quyết toán xong"
                }
            );
        }

        if (!db.ServiceModels.Any(m => m.OrgId == orgId && m.ModelCode == "ACCENT"))
        {
            db.ServiceModels.Add(new ServiceModel
            {
                OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent",
                TradeMarkCode = "HYUNDAI", FlagActive = "1", IsActive = "1"
            });
        }
        if (!db.ServiceModels.Any(m => m.OrgId == orgId && m.ModelCode == "SOLATI"))
        {
            db.ServiceModels.Add(new ServiceModel
            {
                OrgId = orgId, ModelCode = "SOLATI", ModelName = "Hyundai Solati",
                TradeMarkCode = "HYUNDAI", FlagActive = "1", IsActive = "1"
            });
        }

        if (!db.ServiceCustomers.Any(c => c.OrgId == orgId && c.CusCode == "CUS-W4-001"))
        {
            db.ServiceCustomers.AddRange(
                new ServiceCustomer
                {
                    OrgId = orgId, CusCode = "CUS-W4-001", CusName = "Nguyễn Văn Thành",
                    CusTypeID = "CN", IsNormal = "1", Sex = "1", DealerCode = "VN001",
                    Address = "Số 18 Láng Hạ, Đống Đa, Hà Nội", Mobile = "0904111401",
                    IDCardNo = "001088000401",
                    Email = "thanh.nv@demo.vn", DOB = new DateTime(1988, 5, 14), FlagActive = "1",
                    CreatedDate = now.AddDays(-20), CreatedBy = "admin"
                },
                new ServiceCustomer
                {
                    OrgId = orgId, CusCode = "CUS-W4-002", CusName = "Trần Minh Quân",
                    CusTypeID = "CN", IsNormal = "1", Sex = "1", DealerCode = "VN002",
                    Address = "210 Nguyễn Thị Minh Khai, Q3, TP.HCM", Mobile = "0908222402",
                    IDCardNo = "079091000402",
                    Email = "quan.tm@demo.vn", DOB = new DateTime(1991, 9, 20), FlagActive = "1",
                    CreatedDate = now.AddDays(-15), CreatedBy = "admin"
                }
            );
        }

        if (!db.ServiceCars.Any(c => c.OrgId == orgId && c.FrameNo == "RLUW4INVWAR000001"))
        {
            db.ServiceCars.AddRange(
                new ServiceCar
                {
                    OrgId = orgId, CarID = "CAR-W4-001", DealerCode = "VN001", CusID = "CUS-W4-001",
                    FrameNo = "RLUW4INVWAR000001", PlateNo = "30K-411.01", EngineNo = "G4FLW401",
                    TradeMark = "HYUNDAI", ModelCode = "ACCENT", ColorCode = "W",
                    CusName = "Nguyễn Văn Thành", CusMobile = "0904111401",
                    DateBuyCar = now.AddYears(-1).ToString("yyyy-MM-dd"),
                    WarrantyRegistrationDate = now.AddYears(-1).Date,
                    WarrantyExpiresDate = now.AddYears(4).Date,
                    CusConfirmedWarrantyDate = now.AddYears(-1).Date,
                    CurrentKm = 10500m, FlagActive = "1"
                },
                new ServiceCar
                {
                    OrgId = orgId, CarID = "CAR-W4-002", DealerCode = "VN002", CusID = "CUS-W4-002",
                    FrameNo = "RLUW4INVWAR000002", PlateNo = "51K-412.02", EngineNo = "D4CBW402",
                    TradeMark = "HYUNDAI", ModelCode = "SOLATI", ColorCode = "S",
                    CusName = "Trần Minh Quân", CusMobile = "0908222402",
                    DateBuyCar = now.AddMonths(-8).ToString("yyyy-MM-dd"),
                    WarrantyRegistrationDate = now.AddMonths(-8).Date,
                    WarrantyExpiresDate = now.AddYears(2).AddMonths(4).Date,
                    CurrentKm = 24000m, FlagActive = "1"
                }
            );
        }

        if (!db.EmailConfigSendAutos.Any(e => e.OrgId == orgId))
        {
            db.EmailConfigSendAutos.AddRange(
                new EmailConfigSendAuto
                {
                    OrgId = orgId, DealerCode = "VN001", SendMode = "2", TypeEmail = "2",
                    AutoTime = "08:30", AutoDate = "01", AutoDay = "T2",
                    StartDate = now.AddDays(-10).Date, EndDate = now.AddMonths(6).Date,
                    Description = "Nhắc khách bảo dưỡng định kỳ 6 tháng", IsActive = "1", ConfigDate = now.Date
                },
                new EmailConfigSendAuto
                {
                    OrgId = orgId, DealerCode = "VN002", SendMode = "3", TypeEmail = "3",
                    AutoTime = "09:00", AutoDay = "CN",
                    StartDate = now.AddDays(-5).Date, EndDate = now.AddMonths(12).Date,
                    Description = "Chúc mừng sinh nhật khách hàng", IsActive = "1", ConfigDate = now.Date
                }
            );
        }

        if (!db.EmailBatches.Any(b => b.OrgId == orgId && b.BatchNo == "EML-W4-001"))
        {
            db.EmailBatches.Add(new EmailBatch
            {
                OrgId = orgId, BatchNo = "EML-W4-001", DealerCode = "VN001",
                EffectDate = now.AddDays(-1), SendBy = "cskh_vn001",
                AttachmentName = "ThongBaoBaoDuong.pdf", BatchStatus = "A"
            });
            db.EmailSends.AddRange(
                new EmailSend
                {
                    OrgId = orgId, BatchNo = "EML-W4-001", Email = "thanh.nv@demo.vn",
                    EmailType = "2", Subject = "Nhắc lịch bảo dưỡng định kỳ Hyundai",
                    Body = "Kính gửi Quý khách Nguyễn Văn Thành, xe 30K-411.01 sắp đến hạn bảo dưỡng.",
                    Status = "1", CusId = "CUS-W4-001", DealerCode = "VN001", UserName = "cskh_vn001",
                    IsAuto = "1", FileAttachment = "ThongBaoBaoDuong.pdf", SendDate = now.AddDays(-1)
                },
                new EmailSend
                {
                    OrgId = orgId, BatchNo = "EML-W4-001", Email = "quan.tm@demo.vn",
                    EmailType = "2", Subject = "Nhắc lịch bảo dưỡng định kỳ Hyundai",
                    Body = "Kính gửi Quý khách Trần Minh Quân, xe 51K-412.02 sắp đến hạn bảo dưỡng.",
                    Status = "2", CusId = "CUS-W4-002", DealerCode = "VN001", UserName = "cskh_vn001",
                    IsAuto = "1", Note = "SMTP timeout", SendDate = now.AddDays(-1)
                }
            );
            db.EmailSendAutoTemps.AddRange(
                new EmailSendAutoTemp
                {
                    OrgId = orgId, AutoTempID = "TMP-W4-001", BatchId = "EML-W4-001",
                    DealerCode = "VN001", CusID = "CUS-W4-001", CusEmail = "thanh.nv@demo.vn",
                    Subject = "Nhắc lịch bảo dưỡng định kỳ Hyundai",
                    Body = "Kính gửi Quý khách Nguyễn Văn Thành, xe 30K-411.01 sắp đến hạn bảo dưỡng.",
                    TypeEmail = "2", Status = "1", SendType = "AUTO", CurrentDate = now.ToString("yyyy-MM-dd")
                },
                new EmailSendAutoTemp
                {
                    OrgId = orgId, AutoTempID = "TMP-W4-002", BatchId = "EML-W4-001",
                    DealerCode = "VN001", CusID = "CUS-W4-002", CusEmail = "quan.tm@demo.vn",
                    Subject = "Nhắc lịch bảo dưỡng định kỳ Hyundai",
                    Body = "Kính gửi Quý khách Trần Minh Quân, xe 51K-412.02 sắp đến hạn bảo dưỡng.",
                    TypeEmail = "2", Status = "-1", SendType = "AUTO", Remark = "SMTP timeout", CurrentDate = now.ToString("yyyy-MM-dd")
                }
            );
        }

        if (!db.SmsAccounts.Any(a => a.OrgId == orgId && a.AccountCode == "ACC-VN001"))
        {
            db.SmsAccounts.Add(new SmsAccount
            {
                OrgId = orgId, AccountCode = "ACC-VN001", AccountName = "CSKH Hyundai Đông Đô",
                Balance = 2000000m, FlagActive = "1", FlagSysAdmin = "1"
            });
        }

        if (!db.SmsBatches.Any(s => s.OrgId == orgId && s.BatchId == "SMS-W4-001"))
        {
            db.SmsBatches.AddRange(
                new SmsBatch
                {
                    OrgId = orgId, BatchId = "SMS-W4-001", AccountCode = "ACC-VN001",
                    BatchType = "CSKH", ContentsTemplate = "BrandName|Nhắc bảo dưỡng|Kinh moi Quy khach bao duong xe",
                    EffectDTime = now.AddDays(-1), EffectStatus = "F", Remark = "BrandName",
                    CostInit = 1600m, CostActual = 800m, CreatedDTime = now.AddDays(-1), CreatedBy = "cskh_vn001"
                },
                new SmsBatch
                {
                    OrgId = orgId, BatchId = "SMS-W4-002", AccountCode = "ACC-VN001",
                    BatchType = "CSKH", ContentsTemplate = "BrandName|CSKH 24h|Cam on Quy khach da su dung dich vu",
                    EffectDTime = now, EffectStatus = "P", Remark = "BrandName",
                    CostInit = 800m, CostActual = 0m, CreatedDTime = now, CreatedBy = "cskh_vn001"
                }
            );
            db.SmsSends.AddRange(
                new SmsSend
                {
                    OrgId = orgId, BatchId = "SMS-W4-001", SendId = "SMS-W4-001-01",
                    CustomerPhoneNo = "0904111401", SmsType = "CSKH", BatchType = "CSKH",
                    Contents = "Hyundai Dong Do kinh moi Quy khach bao duong xe 30K-411.01",
                    SendStatus = "F", UnitPrice = 800m, MsgParts = 1, Cost = 800m, CostActual = 800m,
                    TryCount = 1, BranchName = "HYUNDAI", A10Name = "CUSID", A10Value = "CUS-W4-001",
                    A11Name = "CUSNAME", A11Value = "Nguyễn Văn Thành", A14Name = "PLATENO", A14Value = "30K-411.01",
                    A15Name = "TRADEMODEL", A15Value = "Hyundai Accent"
                },
                new SmsSend
                {
                    OrgId = orgId, BatchId = "SMS-W4-001", SendId = "SMS-W4-001-02",
                    CustomerPhoneNo = "0908222402", SmsType = "CSKH", BatchType = "CSKH",
                    Contents = "Hyundai Dong Do kinh moi Quy khach bao duong xe 51K-412.02",
                    SendStatus = "R", UnitPrice = 800m, MsgParts = 1, Cost = 800m, CostActual = 0m,
                    TryCount = 1, BranchName = "HYUNDAI", A10Name = "CUSID", A10Value = "CUS-W4-002",
                    A11Name = "CUSNAME", A11Value = "Trần Minh Quân", A14Name = "PLATENO", A14Value = "51K-412.02",
                    A15Name = "TRADEMODEL", A15Value = "Hyundai Solati"
                },
                new SmsSend
                {
                    OrgId = orgId, BatchId = "SMS-W4-002", SendId = "SMS-W4-002-01",
                    CustomerPhoneNo = "0904111401", SmsType = "CSKH", BatchType = "CSKH",
                    Contents = "Cam on Quy khach Nguyen Van Thanh da su dung dich vu tai Hyundai Dong Do",
                    SendStatus = "P", UnitPrice = 800m, MsgParts = 1, Cost = 800m, CostActual = 0m,
                    TryCount = 0, BranchName = "HYUNDAI", A10Name = "CUSID", A10Value = "CUS-W4-001",
                    A11Name = "CUSNAME", A11Value = "Nguyễn Văn Thành", A14Name = "PLATENO", A14Value = "30K-411.01",
                    A15Name = "TRADEMODEL", A15Value = "Hyundai Accent"
                }
            );
        }

        db.SaveChanges();
    }

    public static void MapWarrantyWave4Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureWave4SchemaAndSeed(app);
        var war = app.MapGroup("/api/war").RequireAuthorization();

        // =========================================================================
        // MÀN 33: FrmPivotCarVerifiedCtmCare.cs (2010.HTC - Views/Report)
        // Báo cáo Pivot xe bán lẻ đã xác thực chăm sóc khách hàng (CtmCareFlag)
        // =========================================================================
        war.MapGet("/pivot-car-verified-ctmcare", async (
            AppDbContext db, ITenantContext t,
            DateTime? deliveryDateFrom, DateTime? deliveryDateTo,
            DateTime? createDealDateFrom, DateTime? createDealDateTo,
            DateTime? ctmCareUpdDateFrom, DateTime? ctmCareUpdDateTo,
            string? dealerCode, string? zoneCode, string? ctmCareFlag, string? checkWh) =>
        {
            if (!deliveryDateFrom.HasValue)
                return Results.BadRequest(new
                {
                    errorCode = "ErrHTC.RptSales_CtmCare_01",
                    error = "Hãy nhập ngày giao xe bắt đầu."
                });

            if (deliveryDateTo.HasValue && deliveryDateFrom.Value.Date > deliveryDateTo.Value.Date)
                return Results.BadRequest(new
                {
                    errorCode = "ErrHTC.RptSales_CtmCare_01",
                    error = "Ngày giao xe bắt đầu không được lớn hơn ngày kết thúc."
                });

            var dFrom = deliveryDateFrom.Value.Date;
            var dTo = deliveryDateTo?.Date.AddDays(1);
            var dcFilter = Norm(dealerCode);
            var zFilter = Norm(zoneCode);
            var flagFilter = (ctmCareFlag ?? "").Trim();
            var includeWh = checkWh == "1" || string.Equals(checkWh, "true", StringComparison.OrdinalIgnoreCase);

            var zones = await db.DealerZones.Where(z => z.OrgId == t.OrgId && z.FlagActive == "1")
                .Select(z => new { z.DealerCode, z.ZoneCode }).ToListAsync();
            var zoneMap = zones.GroupBy(z => Norm(z.DealerCode)).ToDictionary(g => g.Key, g => g.First().ZoneCode);

            var soldQuery =
                from f in db.DealerDealDetails.Where(x => x.OrgId == t.OrgId && x.DeliveryDate != null && x.DeliveryDate >= dFrom)
                join d in db.DealerDeals.Where(x => x.OrgId == t.OrgId
                    && (x.DealerCodeBuyer == null || x.DealerCodeBuyer == "")
                    && (x.FlagInitDeal == null || x.FlagInitDeal == "0"))
                    on f.DealId equals d.Id
                select new
                {
                    f.CarId,
                    f.VIN,
                    f.PlateNo,
                    f.DeliveryDate,
                    f.PriceAFVAT,
                    d.DealNo,
                    d.CreatedDate,
                    d.DealerCode,
                    d.CustomerCodeBuyer,
                    d.CtmCareFlag,
                    d.CtmCareUpdDate,
                    d.CtmCareUpdBy
                };

            if (dTo.HasValue)
                soldQuery = soldQuery.Where(x => x.DeliveryDate < dTo.Value);
            if (createDealDateFrom.HasValue)
                soldQuery = soldQuery.Where(x => x.CreatedDate >= createDealDateFrom.Value.Date);
            if (createDealDateTo.HasValue)
                soldQuery = soldQuery.Where(x => x.CreatedDate < createDealDateTo.Value.Date.AddDays(1));
            if (ctmCareUpdDateFrom.HasValue)
                soldQuery = soldQuery.Where(x => x.CtmCareUpdDate != null && x.CtmCareUpdDate >= ctmCareUpdDateFrom.Value.Date);
            if (ctmCareUpdDateTo.HasValue)
                soldQuery = soldQuery.Where(x => x.CtmCareUpdDate != null && x.CtmCareUpdDate < ctmCareUpdDateTo.Value.Date.AddDays(1));
            if (dcFilter.Length > 0)
                soldQuery = soldQuery.Where(x => x.DealerCode == dcFilter);
            if (flagFilter.Length > 0)
                soldQuery = soldQuery.Where(x => (x.CtmCareFlag ?? "0") == flagFilter);
            if (!includeWh)
            {
                var zonedDealers = zones.Select(z => Norm(z.DealerCode)).Distinct().ToList();
                soldQuery = soldQuery.Where(x => zonedDealers.Contains(x.DealerCode));
            }
            if (zFilter.Length > 0)
            {
                var matchedDealers = zones.Where(z => Norm(z.ZoneCode) == zFilter).Select(z => Norm(z.DealerCode)).Distinct().ToList();
                soldQuery = soldQuery.Where(x => matchedDealers.Contains(x.DealerCode));
            }

            var sold = await soldQuery.OrderByDescending(x => x.DeliveryDate).Take(500).AsNoTracking().ToListAsync();

            var vins = sold.Select(x => x.CarId).Distinct().ToList();
            var carMap = vins.Count == 0
                ? new Dictionary<string, CarVinMaster>()
                : await db.CarVinMasters.Where(c => c.OrgId == t.OrgId && vins.Contains(c.VIN))
                    .ToDictionaryAsync(c => c.VIN, c => c);

            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .Select(d => new { d.DealerCode, d.DealerName, d.ProvinceCode }).ToListAsync();
            var dealerMap = dealers.ToDictionary(d => Norm(d.DealerCode), d => d);

            var cusCodes = sold.Select(x => x.CustomerCodeBuyer).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var dlrCusMap = cusCodes.Count == 0
                ? new Dictionary<string, string?>()
                : (await db.DealerCustomers.Where(c => c.OrgId == t.OrgId && cusCodes.Contains(c.CustomerCode))
                    .Select(c => new { c.CustomerCode, c.ProvinceCode }).ToListAsync())
                    .GroupBy(c => Norm(c.CustomerCode)).ToDictionary(g => g.Key, g => g.First().ProvinceCode);

            var provMap = await db.MstProvinces.Where(p => p.OrgId == t.OrgId)
                .ToDictionaryAsync(p => p.ProvinceCode, p => new { p.ProvinceName, p.AreaCode });
            var areaMap = await db.Areas.Where(a => a.OrgId == t.OrgId)
                .ToDictionaryAsync(a => a.AreaCode, a => a.AreaName);

            var rows = sold.Select(x =>
            {
                var dc = Norm(x.DealerCode);
                dealerMap.TryGetValue(dc, out var dl);
                zoneMap.TryGetValue(dc, out var zc);
                var pvDealer = dl?.ProvinceCode is not null && provMap.TryGetValue(dl.ProvinceCode, out var pd) ? pd : null;
                var arDealer = pvDealer?.AreaCode is not null && areaMap.TryGetValue(pvDealer.AreaCode, out var ad) ? ad : "";
                var cusProvCode = dlrCusMap.GetValueOrDefault(Norm(x.CustomerCodeBuyer));
                var pvCus = cusProvCode is not null && provMap.TryGetValue(cusProvCode, out var pc) ? pc : null;
                var arCus = pvCus?.AreaCode is not null && areaMap.TryGetValue(pvCus.AreaCode, out var ac) ? ac : "";
                carMap.TryGetValue(x.CarId, out var cv);
                var verified = (x.CtmCareFlag ?? "0") == "1";
                return new
                {
                    dealNo = x.DealNo,
                    dealDate = x.CreatedDate.ToString("yyyy-MM-dd"),
                    deliveryDate = x.DeliveryDate?.ToString("yyyy-MM-dd"),
                    dealerCode = x.DealerCode ?? "",
                    dealerName = dl?.DealerName ?? "",
                    zoneCode = zc ?? "",
                    areaNameDealer = arDealer,
                    areaName = !string.IsNullOrEmpty(arCus) ? arCus : arDealer,
                    provinceName = pvCus?.ProvinceName ?? pvDealer?.ProvinceName ?? "",
                    vin = cv?.VIN ?? x.VIN ?? x.CarId,
                    modelCode = cv?.ModelCode ?? "",
                    specCode = cv?.SpecCode ?? "",
                    plateNo = x.PlateNo ?? "",
                    customerCode = x.CustomerCodeBuyer,
                    ctmCareFlag = verified ? "1" : "0",
                    ctmCareStatus = verified ? "Đã xác thực CSKH" : "Chưa xác thực",
                    ctmCareUpdDate = x.CtmCareUpdDate?.ToString("yyyy-MM-dd"),
                    priceAFVAT = x.PriceAFVAT
                };
            }).ToList();

            var pivotByDealer = rows
                .GroupBy(r => new { r.areaName, r.provinceName, r.dealerCode, r.dealerName })
                .Select(g => new
                {
                    g.Key.areaName,
                    g.Key.provinceName,
                    g.Key.dealerCode,
                    g.Key.dealerName,
                    totalCars = g.Count(),
                    verifiedCars = g.Count(x => x.ctmCareFlag == "1"),
                    unverifiedCars = g.Count(x => x.ctmCareFlag != "1"),
                    verifyRate = g.Count() == 0 ? 0m : Math.Round(g.Count(x => x.ctmCareFlag == "1") * 100m / g.Count(), 2)
                })
                .OrderByDescending(x => x.totalCars)
                .ToList();

            var byModel = rows
                .GroupBy(r => string.IsNullOrEmpty(r.modelCode) ? "(Khác)" : r.modelCode)
                .Select(g => new
                {
                    modelCode = g.Key,
                    totalCars = g.Count(),
                    verifiedCars = g.Count(x => x.ctmCareFlag == "1"),
                    unverifiedCars = g.Count(x => x.ctmCareFlag != "1")
                })
                .OrderByDescending(x => x.totalCars)
                .ToList();

            return Results.Ok(new
            {
                count = rows.Count,
                verifiedCount = rows.Count(r => r.ctmCareFlag == "1"),
                unverifiedCount = rows.Count(r => r.ctmCareFlag != "1"),
                pivotByDealer,
                byModel,
                items = rows
            });
        });

        // =========================================================================
        // MÀN 34: FrmShowPopupWarrantyDate.cs (2021.1.TCMotor / DMSales.Foton)
        // Cảnh báo & cập nhật hàng loạt ngày bảo hành / hết hạn bảo hành đại lý
        // =========================================================================
        war.MapGet("/inv-car-warranty/list", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? dealerCode, string? modelCode, string? status, int? expiringDays) =>
        {
            var q = db.InvCarWarranties.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var v = Norm(vin);
                q = q.Where(x => x.VIN.ToUpper().Contains(v));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(x => x.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = Norm(modelCode);
                q = q.Where(x => x.ModelCode == mc);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = Norm(status);
                q = q.Where(x => x.CarWarrantyStatus == st);
            }
            if (expiringDays.HasValue && expiringDays.Value > 0)
            {
                var cutoff = DateTime.Today.AddDays(expiringDays.Value);
                q = q.Where(x => x.DealerDateExpired != null && x.DealerDateExpired <= cutoff);
            }

            var items = await q.OrderBy(x => x.DealerDateExpired).ThenBy(x => x.VIN).Take(500)
                .Select(x => new
                {
                    x.Id,
                    x.VIN,
                    x.PlateNo,
                    x.ModelCode,
                    x.SpecCode,
                    x.DealerCode,
                    warrantyDate = x.WarrantyDate.HasValue ? x.WarrantyDate.Value.ToString("yyyy-MM-dd") : null,
                    dealerDateExpired = x.DealerDateExpired.HasValue ? x.DealerDateExpired.Value.ToString("yyyy-MM-dd") : null,
                    htcvDateExpired = x.HTCVDateExpired.HasValue ? x.HTCVDateExpired.Value.ToString("yyyy-MM-dd") : null,
                    customerConfirmDate = x.CustomerConfirmDate.HasValue ? x.CustomerConfirmDate.Value.ToString("yyyy-MM-dd") : null,
                    x.CustomerCode,
                    x.CustomerName,
                    x.CustomerPhoneNo,
                    x.CarWarrantyStatus,
                    x.Remark,
                    logLUDateTime = x.LogLUDateTime.HasValue ? x.LogLUDateTime.Value.ToString("yyyy-MM-dd HH:mm") : null,
                    x.LogLUBy
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new { count = items.Count, items });
        });

        war.MapPost("/inv-car-warranty/batch-update", async (
            WarInvWarrantyBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = dto.Rows ?? new List<WarInvWarrantyRowDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new
                {
                    errorCode = "ErrHTC.Inv_CarWarrantyUpdate_TableDetailBeBlank",
                    error = "Lưới thay đổi ngày bảo hành trống."
                });

            var validated = new List<(InvCarWarranty Entity, DateTime WarDate, DateTime ExpDate, string? Remark)>();
            var seenVins = new HashSet<string>();
            foreach (var r in rows)
            {
                var vin = Norm(r.VIN);
                if (vin.Length == 0)
                    return Results.BadRequest(new { errorCode = "ErrHTC.Inv_CarWarrantyUpdate_InvalidValue", error = "VIN không được trống." });
                if (!seenVins.Add(vin))
                    return Results.BadRequest(new { errorCode = "ErrHTC.Inv_CarWarrantyUpdate_InvalidValue", error = $"VIN '{vin}' bị trùng trong danh sách cập nhật." });
                if (!r.WarrantyDate.HasValue)
                    return Results.BadRequest(new { errorCode = "ErrHTC.Inv_CarWarrantyUpdate_InvalidValue", error = $"VIN {vin}: Ngày bảo hành không được trống." });
                if (!r.DealerDateExpired.HasValue)
                    return Results.BadRequest(new { errorCode = "ErrHTC.Inv_CarWarrantyUpdate_InvalidValue", error = $"VIN {vin}: Ngày hết hạn bảo hành đại lý không được trống." });
                if (r.WarrantyDate.Value.Date >= r.DealerDateExpired.Value.Date)
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrHTC.Inv_CarWarrantyUpdate_InvalidValue",
                        error = $"VIN {vin}: Ngày bảo hành không được >= Ngày hết hạn bảo hành đại lý."
                    });

                var entity = await db.InvCarWarranties.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.VIN == vin);
                if (entity is null)
                    return Results.NotFound(new
                    {
                        errorCode = "ErrHTC.CommonAppData_Inv_CarWarrantyNotFound",
                        error = $"Không tìm thấy thông tin bảo hành cho VIN '{vin}'."
                    });

                validated.Add((entity, r.WarrantyDate.Value.Date, r.DealerDateExpired.Value.Date, r.Remark));
            }

            var who = Who(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var (entity, warDate, expDate, remark) in validated)
                {
                    entity.WarrantyDate = warDate;
                    entity.DealerDateExpired = expDate;
                    if (remark is not null) entity.Remark = remark;
                    entity.LogLUDateTime = now;
                    entity.LogLUBy = who;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updated = validated.Count, message = "Thay đổi ngày bảo hành thành công" });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrHTC.Inv_CarWarrantyUpdate", error = "Lỗi cập nhật ngày bảo hành." });
            }
        });

        // =========================================================================
        // MÀN 35: FrmQuery_LoyaltyMember.cs (2021.1.TCMotor - Views/Services)
        // Truy vấn & đồng bộ hội viên Loyalty Hyundai
        // =========================================================================
        war.MapGet("/loyalty-member/list", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? memberNo, string? phoneNo) =>
        {
            var q = db.DealerMemberQueries.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(x => x.DealerCode == Norm(dealerCode));
            if (!string.IsNullOrWhiteSpace(memberNo))
                q = q.Where(x => x.MemberNo.Contains(Norm(memberNo)));
            if (!string.IsNullOrWhiteSpace(phoneNo))
                q = q.Where(x => x.PhoneNo.Contains(phoneNo.Trim()));

            var queries = await q.OrderByDescending(x => x.QueriedAt).Take(500).AsNoTracking().ToListAsync();
            var memNos = queries.Select(x => x.MemberNo).Distinct().ToList();
            var cardMap = memNos.Count == 0
                ? new Dictionary<string, LoyaltyCard>()
                : (await db.LoyaltyCards.Where(c => c.OrgId == t.OrgId && memNos.Contains(c.MemberNo)).AsNoTracking().ToListAsync())
                    .GroupBy(c => c.MemberNo).ToDictionary(g => g.Key, g => g.First());

            var items = queries.Select(x =>
            {
                cardMap.TryGetValue(x.MemberNo, out var card);
                return new
                {
                    x.Id,
                    x.DealerCode,
                    x.MemberNo,
                    x.PhoneNo,
                    cardNo = card?.CardNo ?? x.CardNo ?? "",
                    cardTypeUse = card?.CardTypeUse ?? "",
                    cardStatus = card?.CardStatus ?? x.MemberStatus,
                    pointTotal = card?.PointTotal ?? 0m,
                    pointAvail = card?.PointAvail ?? 0m,
                    effDateEnd = card?.EffDateEnd?.ToString("yyyy-MM-dd"),
                    queriedAt = x.QueriedAt.ToString("yyyy-MM-dd HH:mm")
                };
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        war.MapPost("/loyalty-member/query", async (
            WarQueryLoyaltyDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MemberNo))
                return Results.BadRequest(new { errorCode = "ErrCarSv.RptCrdCardForService_FromLoyalty", error = "Mã hội viên trống!" });
            if (string.IsNullOrWhiteSpace(dto.PhoneNo))
                return Results.BadRequest(new { errorCode = "ErrCarSv.RptCrdCardForService_FromLoyalty", error = "Số điện thoại trống!" });

            var phone = dto.PhoneNo.Trim();
            if (!phone.All(char.IsDigit))
                return Results.BadRequest(new { errorCode = "ErrCarSv.RptCrdCardForService_FromLoyalty", error = "Số điện thoại chỉ được nhập chữ số!" });

            var dealer = string.IsNullOrWhiteSpace(dto.DealerCode) ? "VN001" : Norm(dto.DealerCode);
            var memberNo = Norm(dto.MemberNo);

            var card = await db.LoyaltyCards.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.MemberNo == memberNo);
            var existing = await db.DealerMemberQueries
                .FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.DealerCode == dealer && x.MemberNo == memberNo);

            if (existing is null)
            {
                existing = new DealerMemberQuery
                {
                    OrgId = t.OrgId,
                    DealerCode = dealer,
                    MemberNo = memberNo
                };
                db.DealerMemberQueries.Add(existing);
            }

            existing.PhoneNo = phone;
            existing.CardNo = card?.CardNo ?? (string.IsNullOrWhiteSpace(dto.CardNo) ? existing.CardNo : dto.CardNo.Trim().ToUpperInvariant());
            existing.MemberStatus = card?.CardStatus ?? "APPROVE";
            existing.QueriedAt = DateTime.Now;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                existing.Id,
                existing.DealerCode,
                existing.MemberNo,
                existing.PhoneNo,
                existing.CardNo,
                existing.MemberStatus,
                foundCard = card is not null,
                pointAvail = card?.PointAvail ?? 0m,
                message = "Truy vấn thành công!"
            });
        });

        // =========================================================================
        // MÀN 36: FrmMember_Voucher.cs (2021.1.TCMotor - Views/Services)
        // Quản lý & áp dụng Voucher hội viên CSKH theo RO
        // =========================================================================
        war.MapGet("/member-voucher/list", async (
            AppDbContext db, ITenantContext t, string? roNo, string? memberNo) =>
        {
            var rNo = Norm(roNo);
            var mNo = Norm(memberNo);

            RepairOrder? ro = null;
            if (rNo.Length > 0)
            {
                ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == rNo);
                if (ro is null)
                    return Results.NotFound(new
                    {
                        errorCode = "ErrCarSv.Ser_RO_Get",
                        error = "Không tìm thấy quyết toán. Đề nghị kiểm tra lại"
                    });
            }

            var vq = db.MemberVouchers.Where(v => v.OrgId == t.OrgId);
            if (mNo.Length > 0) vq = vq.Where(v => v.MemberNo == mNo);

            var vouchers = await vq.OrderBy(v => v.PointExpireDate).Take(500).AsNoTracking().ToListAsync();
            var usedMap = ro is null
                ? new Dictionary<string, decimal>()
                : (await db.RoVoucherUses.Where(u => u.OrgId == t.OrgId && u.RoId == ro.Id).AsNoTracking().ToListAsync())
                    .GroupBy(u => Norm(u.VoucherNo))
                    .ToDictionary(g => g.Key, g => g.Sum(x => x.PointVCUse));

            var roStatus = Norm(ro?.Status);
            var isLocked = roStatus is "PAID" or "FNS";

            var items = vouchers.Select(v =>
            {
                var used = usedMap.GetValueOrDefault(Norm(v.VoucherNo), 0m);
                return new
                {
                    v.Id,
                    v.MemberNo,
                    v.VoucherNo,
                    v.PointVCTotal,
                    v.PointVCRemain,
                    v.PointVCLimit,
                    pointExpireDate = v.PointExpireDate?.ToString("yyyy-MM-dd"),
                    pointVCUse = used,
                    isUsed = used > 0m
                };
            }).Where(x => !isLocked || x.isUsed).ToList();

            return Results.Ok(new
            {
                roNo = ro?.RONo,
                roStatus = ro?.Status,
                isLocked,
                totalUsedPoints = items.Sum(x => x.pointVCUse),
                count = items.Count,
                items
            });
        });

        war.MapPost("/member-voucher/apply", async (
            WarMemberVoucherApplyDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var roNo = Norm(dto.RoNo);
            var memberNo = Norm(dto.MemberNo);
            if (roNo.Length == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_RO_Get", error = "Chưa nhập số RO." });
            if (memberNo.Length == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.RptCrdCardForService_FromLoyalty", error = "Chưa nhập mã hội viên." });

            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == roNo);
            if (ro is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_RO_Get", error = "Không tìm thấy quyết toán. Đề nghị kiểm tra lại" });

            var st = Norm(ro.Status);
            if (st is "PAID" or "FNS")
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerROStatusUpdatePaid_FromLoyalty",
                    error = "Lệnh sửa chữa đã thanh toán/hoàn thành, không thể chỉnh sửa Voucher."
                });

            var lines = dto.Lines ?? new List<WarMemberVoucherLineDto>();
            if (lines.Count == 0)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                    error = "Không có Voucher nào được chọn!"
                });

            var dupVoucher = lines
                .Select(l => Norm(l.VoucherNo))
                .Where(v => v.Length > 0)
                .GroupBy(v => v)
                .FirstOrDefault(g => g.Count() > 1);
            if (dupVoucher is not null)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_RO_UpdateMemberVoucher_VoucherNoIsDuplicate",
                    error = $"Mã Voucher '{dupVoucher.Key}' bị trùng trong danh sách!"
                });

            var today = DateTime.Today;
            var voucherNos = lines.Select(l => Norm(l.VoucherNo)).Where(x => x.Length > 0).Distinct().ToList();
            var voucherMap = await db.MemberVouchers
                .Where(v => v.OrgId == t.OrgId && v.MemberNo == memberNo && voucherNos.Contains(v.VoucherNo))
                .ToDictionaryAsync(v => Norm(v.VoucherNo));

            var previousUses = await db.RoVoucherUses
                .Where(u => u.OrgId == t.OrgId && u.RoId == ro.Id)
                .ToListAsync();
            var prevByVoucher = previousUses.GroupBy(u => Norm(u.VoucherNo))
                .ToDictionary(g => g.Key, g => g.Sum(x => x.PointVCUse));

            var accepted = new List<(MemberVoucher Voucher, decimal PointUse)>();
            decimal totalUse = 0m;
            foreach (var l in lines)
            {
                if (l.PointVCUse < 0 || l.PointVCUse != Math.Floor(l.PointVCUse))
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                        error = "Điểm sử dụng phải là số nguyên dương(>=0)!"
                    });

                if (l.PointVCUse == 0m) continue;

                var vNo = Norm(l.VoucherNo);
                if (!voucherMap.TryGetValue(vNo, out var voucher))
                    return Results.NotFound(new
                    {
                        errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                        error = $"Không tìm thấy Voucher '{vNo}' của hội viên '{memberNo}'."
                    });

                if (voucher.PointExpireDate.HasValue && voucher.PointExpireDate.Value.Date < today)
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                        error = $"Voucher '{vNo}' đã hết hạn."
                    });

                if (l.PointVCUse > voucher.PointVCLimit)
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                        error = "Điểm sử dụng phải <= Điểm sử dụng tối đa!"
                    });

                var availableRemain = voucher.PointVCRemain + prevByVoucher.GetValueOrDefault(vNo, 0m);
                if (l.PointVCUse > availableRemain)
                    return Results.BadRequest(new
                    {
                        errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                        error = $"Voucher '{vNo}': Điểm sử dụng vượt quá điểm khả dụng còn lại ({availableRemain:N0})."
                    });

                totalUse += l.PointVCUse;
                accepted.Add((voucher, l.PointVCUse));
            }

            if (totalUse > dto.AmountFinal)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Order_Part_Save_Input_InvalidVoucherInOtherOrderNo",
                    error = $"Tổng điểm Voucher ({totalUse:N0}) vượt quá số tiền thanh toán ({dto.AmountFinal:N0})!"
                });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                // Hoàn lại điểm của lần áp trước trên RO này trước khi trừ mới
                if (previousUses.Count > 0)
                {
                    var prevVNos = previousUses.Select(u => Norm(u.VoucherNo)).Distinct().ToList();
                    var prevVouchers = await db.MemberVouchers
                        .Where(v => v.OrgId == t.OrgId && prevVNos.Contains(v.VoucherNo))
                        .ToDictionaryAsync(v => Norm(v.VoucherNo));
                    foreach (var u in previousUses)
                    {
                        if (prevVouchers.TryGetValue(Norm(u.VoucherNo), out var pv))
                            pv.PointVCRemain += u.PointVCUse;
                    }
                    db.RoVoucherUses.RemoveRange(previousUses);
                }

                foreach (var (voucher, pointUse) in accepted)
                {
                    voucher.PointVCRemain = Math.Max(0m, voucher.PointVCRemain - pointUse);
                    db.RoVoucherUses.Add(new RoVoucherUse
                    {
                        OrgId = t.OrgId,
                        RoId = ro.Id,
                        MemberNo = memberNo,
                        VoucherNo = voucher.VoucherNo,
                        PointVCUse = pointUse,
                        AppliedAt = DateTime.Now
                    });
                }

                ro.PointVoucher = totalUse;
                ro.LogLUDateTime = DateTime.Now;
                ro.LogLUBy = Who(user);

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    roNo = ro.RONo,
                    memberNo,
                    applied = accepted.Count,
                    totalPointUsed = totalUse,
                    message = "Áp dụng Voucher thành công!"
                });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SerROStatusUpdatePaid_FromLoyalty",
                    error = "Lỗi lưu thông tin áp dụng Voucher."
                });
            }
        });

        // =========================================================================
        // MÀN 37: FrmOnlyCarSearchPublic.cs (2021.1.TCMotor - Views/Customer)
        // Tra cứu xe & thời hạn bảo hành toàn hệ thống
        // =========================================================================
        war.MapGet("/only-car-public/search", async (
            AppDbContext db, ITenantContext t,
            string? plateNo, string? frameNo, string? engineNo, string? cusName,
            string? dealerCode, string? tradeMark, int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 100)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CustomerCar_Get",
                    error = "Tham số phân trang không hợp lệ (page >= 1, pageSize 1..100)."
                });

            var q = from c in db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1")
                    join cus in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                        on c.CusID equals cus.CusCode
                    select new { c, cus };
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var p = Norm(plateNo);
                q = q.Where(x => (x.c.PlateNo ?? "").ToUpper().Contains(p));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var f = Norm(frameNo);
                q = q.Where(x => x.c.FrameNo.ToUpper().Contains(f));
            }
            if (!string.IsNullOrWhiteSpace(engineNo))
            {
                var e = Norm(engineNo);
                q = q.Where(x => (x.c.EngineNo ?? "").ToUpper().Contains(e));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var pat = LikePat(cusName);
                q = q.Where(x => EF.Functions.Like(x.cus.CusName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(x => x.c.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(tradeMark))
            {
                var tm = Norm(tradeMark);
                q = q.Where(x => (x.c.TradeMark ?? "").ToUpper() == tm);
            }

            var totalCount = await q.CountAsync();
            var pageCount = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var rows = await q.OrderByDescending(x => x.c.Id)
                .Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            var modelMap = await db.ServiceModels.Where(m => m.OrgId == t.OrgId)
                .ToDictionaryAsync(m => Norm(m.ModelCode), m => m.ModelName ?? m.ModelCode);
            var dealerMap = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => Norm(d.DealerCode), d => d.DealerName);

            var items = rows.Select(x => new
            {
                x.c.Id,
                x.c.CarID,
                x.c.PlateNo,
                x.c.FrameNo,
                x.c.EngineNo,
                x.c.ColorCode,
                x.c.TradeMark,
                x.c.ModelCode,
                modelName = x.c.ModelCode is not null && modelMap.TryGetValue(Norm(x.c.ModelCode), out var mn) ? mn : x.c.ModelCode ?? "",
                x.c.DealerCode,
                dealerName = x.c.DealerCode is not null && dealerMap.TryGetValue(Norm(x.c.DealerCode), out var dn) ? dn : "",
                x.c.CusID,
                cusName = x.cus.CusName,
                cusMobile = x.cus.Mobile ?? x.c.CusMobile,
                cusAddress = x.cus.Address ?? "",
                x.c.CurrentKm,
                x.c.DateBuyCar,
                warrantyRegistrationDate = x.c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                warrantyExpiresDate = x.c.WarrantyExpiresDate?.ToString("yyyy-MM-dd"),
                cusConfirmedWarrantyDate = x.c.CusConfirmedWarrantyDate?.ToString("yyyy-MM-dd")
            }).ToList();

            return Results.Ok(new { page, pageSize, pageCount, totalCount, count = items.Count, items });
        });

        // =========================================================================
        // MÀN 38: FrmCustomerNormal.cs (2021.1.TCMotor - Views/Customer)
        // Tạo / cập nhật / xóa mềm nhanh hồ sơ khách hàng dịch vụ
        // =========================================================================
        war.MapGet("/customer-normal/list", async (
            AppDbContext db, ITenantContext t, string? q, string? dealerCode, bool? includeInactive) =>
        {
            var qry = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            if (includeInactive != true) qry = qry.Where(c => c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                qry = qry.Where(c => c.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var s = q.Trim();
                var su = s.ToUpperInvariant();
                var pat = LikePat(s);
                qry = qry.Where(c => c.CusCode.ToUpper().Contains(su) || EF.Functions.Like(c.CusName, pat, "\\")
                    || (c.Mobile ?? "").Contains(s) || (c.Address != null && EF.Functions.Like(c.Address, pat, "\\"))
                    || (c.IDCardNo ?? "").ToUpper().Contains(su));
            }

            var items = await qry.OrderByDescending(c => c.Id).Take(500)
                .Select(c => new
                {
                    c.Id,
                    c.CusCode,
                    c.CusName,
                    c.Address,
                    c.Mobile,
                    c.Tel,
                    c.Email,
                    c.TaxCode,
                    c.Fax,
                    c.Sex,
                    c.IDCardNo,
                    c.DealerCode,
                    c.IsNormal,
                    c.FlagActive,
                    c.Note
                }).ToListAsync();

            return Results.Ok(new { count = items.Count, items });
        });

        war.MapPost("/customer-normal", async (
            WarCustomerNormalDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var err = ValidateCustomerNormalInput(dto.CusName, dto.Address, dto.Mobile, dto.Sex, requireAll: true);
            if (err is not null)
                return Results.BadRequest(new { errorCode = err.Value.Code, error = err.Value.Msg });
            if (string.IsNullOrWhiteSpace(dto.IDCardNo))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Create", error = "Nhập số CMND/CCCD." });
            var idCard = dto.IDCardNo.Trim();
            if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.IDCardNo == idCard))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.mycheck_Ser_Customer_ExistIDCardNo",
                    error = $"Số CMND/CCCD '{idCard}' đã tồn tại."
                });

            var who = Who(user);
            var now = DateTime.Now;
            var cusCode = string.IsNullOrWhiteSpace(dto.CusCode)
                ? $"CUSN{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}"
                : Norm(dto.CusCode);

            if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CusCode == cusCode))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDExist",
                    error = $"Mã khách hàng '{cusCode}' đã tồn tại."
                });

            var entity = new ServiceCustomer
            {
                OrgId = t.OrgId,
                CusCode = cusCode,
                CusName = dto.CusName!.Trim(),
                CusTypeID = "CN",
                IsNormal = "1",
                Address = dto.Address!.Trim(),
                Mobile = dto.Mobile!.Trim(),
                Tel = dto.Tel?.Trim(),
                Email = dto.Email?.Trim(),
                TaxCode = dto.TaxCode?.Trim(),
                Fax = dto.Fax?.Trim(),
                Sex = dto.Sex!.Trim(),
                IDCardNo = idCard,
                DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "VN001" : Norm(dto.DealerCode),
                Note = dto.Note?.Trim(),
                FlagActive = "1",
                CreatedDate = now,
                CreatedBy = who,
                LogLUDateTime = now,
                LogLUBy = who,
                UpdatedAt = now
            };

            db.ServiceCustomers.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.CusCode, entity.CusName, entity.Mobile, entity.Address, entity.Sex, entity.IDCardNo, entity.FlagActive });
        });

        war.MapPut("/customer-normal/{cusCode}", async (
            string cusCode, WarCustomerNormalDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = Norm(cusCode);
            var entity = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == code);
            if (entity is null)
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDNotFound",
                    error = $"Không tìm thấy khách hàng '{code}'."
                });
            if (entity.FlagActive != "1")
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Customer_Delete",
                    error = $"Khách hàng '{code}' đã ngừng hoạt động, không thể cập nhật."
                });

            // Partial PUT anti-wipe: hợp nhất giá trị mới/cũ trước khi validate
            var nextName = dto.CusName is not null ? dto.CusName.Trim() : entity.CusName;
            var nextAddr = dto.Address is not null ? dto.Address.Trim() : entity.Address;
            var nextMobile = dto.Mobile is not null ? dto.Mobile.Trim() : entity.Mobile;
            var nextSex = dto.Sex is not null ? dto.Sex.Trim() : entity.Sex;
            var nextIdCard = dto.IDCardNo is not null ? dto.IDCardNo.Trim() : entity.IDCardNo;

            var err = ValidateCustomerNormalInput(nextName, nextAddr, nextMobile, nextSex, requireAll: true);
            if (err is not null)
                return Results.BadRequest(new { errorCode = err.Value.Code, error = err.Value.Msg });
            if (nextSex is not ("0" or "1"))
                return Results.BadRequest(new { errorCode = "ErrCarSv.CarSv_Ser_CustomerCar_Create_InvalidGender", error = "Giới tính phải là 0 (Nữ) hoặc 1 (Nam)." });
            if (string.IsNullOrWhiteSpace(nextIdCard))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Update", error = "Số CMND/CCCD không được trống." });
            if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.CusCode != code && c.IDCardNo == nextIdCard))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.mycheck_Ser_Customer_ExistIDCardNo",
                    error = $"Số CMND/CCCD '{nextIdCard}' đã tồn tại."
                });

            entity.CusName = nextName;
            entity.Address = nextAddr;
            entity.Mobile = nextMobile;
            entity.Sex = nextSex;
            entity.IDCardNo = nextIdCard;
            if (dto.Tel is not null) entity.Tel = dto.Tel.Trim();
            if (dto.Email is not null) entity.Email = dto.Email.Trim();
            if (dto.TaxCode is not null) entity.TaxCode = dto.TaxCode.Trim();
            if (dto.Fax is not null) entity.Fax = dto.Fax.Trim();
            if (dto.DealerCode is not null) entity.DealerCode = Norm(dto.DealerCode);
            if (dto.Note is not null) entity.Note = dto.Note.Trim();
            if (dto.FlagActive is not null && (dto.FlagActive == "0" || dto.FlagActive == "1"))
                entity.FlagActive = dto.FlagActive;

            var now = DateTime.Now;
            entity.LogLUDateTime = now;
            entity.LogLUBy = Who(user);
            entity.UpdatedAt = now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                entity.CusCode, entity.CusName, entity.Address, entity.Mobile,
                entity.Tel, entity.Email, entity.TaxCode, entity.Fax, entity.Sex, entity.IDCardNo, entity.FlagActive
            });
        });

        war.MapDelete("/customer-normal/{cusCode}", async (
            string cusCode, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = Norm(cusCode);
            var entity = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == code);
            if (entity is null)
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDNotFound",
                    error = $"Không tìm thấy khách hàng '{code}'."
                });

            if (entity.FlagActive == "0")
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_Customer_Delete",
                    error = $"Khách hàng '{code}' đã ngừng hoạt động trước đó."
                });

            entity.FlagActive = "0";
            entity.LogLUDateTime = DateTime.Now;
            entity.LogLUBy = Who(user);
            entity.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();

            return Results.Ok(new { entity.CusCode, entity.FlagActive, softDeleted = true });
        });

        // =========================================================================
        // MÀN 39: FrmCustomerList.cs (2021.1.TCMotor - Views/Customer)
        // Danh sách khách hàng CSKH & đưa khách hàng vào hàng đợi chăm sóc
        // =========================================================================
        war.MapGet("/customer-list/search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? frameNo, string? mobile,
            string? tradeMark, string? modelCode, string? dealerCode, int? dobMonth,
            string? address, string? idCardNo, string? taxCode, string? isActive,
            int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 200)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CustomerCar_Get",
                    error = "Tham số phân trang không hợp lệ (page >= 1, pageSize 1..200)."
                });

            var cq = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId);
            var activeFilter = string.IsNullOrWhiteSpace(isActive) ? "1" : isActive.Trim().ToUpperInvariant();
            if (activeFilter != "ALL")
                cq = cq.Where(c => c.FlagActive == activeFilter);
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToUpperInvariant();
                var pat = LikePat(cusName);
                cq = cq.Where(c => EF.Functions.Like(c.CusName, pat, "\\") || c.CusCode.ToUpper().Contains(cn));
            }
            if (!string.IsNullOrWhiteSpace(mobile))
            {
                var mb = mobile.Trim();
                cq = cq.Where(c => (c.Mobile ?? "").Contains(mb) || (c.Tel ?? "").Contains(mb));
            }
            if (!string.IsNullOrWhiteSpace(address))
            {
                var pat = LikePat(address);
                cq = cq.Where(c => c.Address != null && EF.Functions.Like(c.Address, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(idCardNo))
            {
                var ic = idCardNo.Trim().ToUpperInvariant();
                cq = cq.Where(c => (c.IDCardNo ?? "").ToUpper().Contains(ic));
            }
            if (!string.IsNullOrWhiteSpace(taxCode))
            {
                var tc = taxCode.Trim().ToUpperInvariant();
                cq = cq.Where(c => (c.TaxCode ?? "").ToUpper().Contains(tc));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
                cq = cq.Where(c => c.DealerCode == Norm(dealerCode));
            if (dobMonth is >= 1 and <= 12)
                cq = cq.Where(c => c.DOB != null && c.DOB.Value.Month == dobMonth.Value);

            if (!string.IsNullOrWhiteSpace(plateNo) || !string.IsNullOrWhiteSpace(frameNo)
                || !string.IsNullOrWhiteSpace(tradeMark) || !string.IsNullOrWhiteSpace(modelCode))
            {
                var carFilter = db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1");
                if (!string.IsNullOrWhiteSpace(plateNo))
                    carFilter = carFilter.Where(x => (x.PlateNo ?? "").ToUpper().Contains(Norm(plateNo)));
                if (!string.IsNullOrWhiteSpace(frameNo))
                    carFilter = carFilter.Where(x => x.FrameNo.ToUpper().Contains(Norm(frameNo)));
                if (!string.IsNullOrWhiteSpace(tradeMark))
                    carFilter = carFilter.Where(x => (x.TradeMark ?? "").ToUpper() == Norm(tradeMark));
                if (!string.IsNullOrWhiteSpace(modelCode))
                    carFilter = carFilter.Where(x => (x.ModelCode ?? "").ToUpper() == Norm(modelCode));

                var matchedCusIds = await carFilter.Where(x => x.CusID != null).Select(x => x.CusID!).Distinct().ToListAsync();
                cq = cq.Where(c => matchedCusIds.Contains(c.CusCode));
            }

            var totalCount = await cq.CountAsync();
            var pageCount = Math.Max(1, (int)Math.Ceiling(totalCount / (double)pageSize));
            var customers = await cq.OrderBy(c => c.CusName).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            var cusCodes = customers.Select(c => c.CusCode).ToList();
            var cars = cusCodes.Count == 0
                ? new List<ServiceCar>()
                : await db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1" && x.CusID != null && cusCodes.Contains(x.CusID)).AsNoTracking().ToListAsync();
            var carsByCus = cars.GroupBy(x => x.CusID!).ToDictionary(g => g.Key, g => g.ToList());
            var modelMap = await db.ServiceModels.Where(m => m.OrgId == t.OrgId)
                .ToDictionaryAsync(m => Norm(m.ModelCode), m => m.ModelName ?? m.ModelCode);

            var items = customers.Select(c =>
            {
                var ownCars = carsByCus.GetValueOrDefault(c.CusCode, new List<ServiceCar>());
                var firstCar = ownCars.FirstOrDefault();
                return new
                {
                    c.CusCode,
                    c.CusName,
                    c.Sex,
                    c.Mobile,
                    c.Tel,
                    c.Email,
                    c.Address,
                    c.IDCardNo,
                    c.TaxCode,
                    c.DealerCode,
                    c.ContName,
                    c.ContMobile,
                    c.FlagActive,
                    logLUDateTime = c.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    dob = c.DOB?.ToString("yyyy-MM-dd"),
                    carId = firstCar?.CarID ?? "",
                    plateNo = string.Join(", ", ownCars.Select(x => x.PlateNo).Where(x => !string.IsNullOrWhiteSpace(x))),
                    frameNo = firstCar?.FrameNo ?? "",
                    engineNo = firstCar?.EngineNo ?? "",
                    productYear = firstCar?.ProductYear,
                    colorCode = firstCar?.ColorCode ?? "",
                    memberCarID = firstCar?.MemberCarID ?? "",
                    tradeMark = firstCar?.TradeMark ?? "",
                    modelName = firstCar?.ModelCode is not null && modelMap.TryGetValue(Norm(firstCar.ModelCode), out var mn)
                        ? mn : firstCar?.ModelCode ?? ""
                };
            }).ToList();

            return Results.Ok(new { page, pageSize, pageCount, totalCount, count = items.Count, items });
        });

        war.MapPost("/customer-list/add-to-care", async (
            WarCustomerListCareDto dto, AppDbContext db, ITenantContext t) =>
        {
            var rows = dto.Customers ?? new List<WarCustomerListCareRowDto>();
            if (rows.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare_Create", error = "Chưa chọn khách hàng nào." });

            var careType = string.IsNullOrWhiteSpace(dto.CareType) ? "man" : dto.CareType.Trim().ToLowerInvariant();
            if (careType is not ("24h" or "72h" or "dob" or "man"))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare_Create", error = $"CareType '{careType}' không hợp lệ (24h/72h/dob/man)." });

            var now = DateTime.Now;
            var contactDate = dto.ContactDate ?? now.AddDays(1);
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                int added = 0;
                foreach (var r in rows)
                {
                    if (string.IsNullOrWhiteSpace(r.CusCode)) continue;
                    var careNo = $"{careType.ToUpperInvariant()}{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
                    db.CustomerCares.Add(new CustomerCare
                    {
                        OrgId = t.OrgId,
                        CareNo = careNo,
                        CareType = careType,
                        CusID = Norm(r.CusCode),
                        CarID = r.CarID,
                        PlateNo = r.PlateNo,
                        CusName = r.CusName,
                        CusPhone = r.Mobile,
                        DealerCode = string.IsNullOrWhiteSpace(r.DealerCode) ? "VN001" : Norm(r.DealerCode),
                        ContactDate = contactDate,
                        Status = "PEND",
                        IsCall = "0",
                        IsFeedback = "0",
                        Note = string.IsNullOrWhiteSpace(dto.Note) ? "Tạo từ Danh sách khách hàng CSKH" : dto.Note.Trim(),
                        CreatedAt = now
                    });
                    added++;
                }
                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { added, careType });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare_Create", error = "Lỗi tạo phiếu CSKH hàng loạt." });
            }
        });

        // =========================================================================
        // MÀN 40: FrmAutoSendConfigList.cs (2021.1.TCMotor - Views/SendEmail)
        // Danh sách & cấu hình gửi Email tự động CSKH
        // =========================================================================
        war.MapGet("/email-autosend-config/list", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? sendMode, string? typeEmail, string? isActive, DateTime? autoDate) =>
        {
            var q = db.EmailConfigSendAutos.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
                q = q.Where(x => x.DealerCode == Norm(dealerCode));
            if (!string.IsNullOrWhiteSpace(sendMode))
                q = q.Where(x => x.SendMode == sendMode.Trim());
            if (!string.IsNullOrWhiteSpace(typeEmail))
                q = q.Where(x => x.TypeEmail == typeEmail.Trim());
            if (!string.IsNullOrWhiteSpace(isActive))
                q = q.Where(x => x.IsActive == isActive.Trim());
            if (autoDate.HasValue)
                q = q.Where(x => x.ConfigDate != null && x.ConfigDate.Value.Date == autoDate.Value.Date);

            var rows = await q.OrderByDescending(x => x.Id).Take(500).AsNoTracking().ToListAsync();
            var items = rows.Select(x => new
            {
                x.Id,
                x.DealerCode,
                x.SendMode,
                sendModeName = x.SendMode is not null && EmailSendModeTexts.TryGetValue(x.SendMode, out var sm) ? sm : "",
                x.TypeEmail,
                typeEmailName = x.TypeEmail is not null && EmailTypeTexts.TryGetValue(x.TypeEmail, out var te) ? te : "",
                x.AutoTime,
                x.AutoDate,
                x.AutoDay,
                startDate = x.StartDate?.ToString("yyyy-MM-dd"),
                endDate = x.EndDate?.ToString("yyyy-MM-dd"),
                configDate = x.ConfigDate?.ToString("yyyy-MM-dd"),
                x.Description,
                x.IsActive
            }).ToList();

            return Results.Ok(new { count = items.Count, items });
        });

        war.MapPost("/email-autosend-config", async (
            WarEmailAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var sendMode = (dto.SendMode ?? "").Trim();
            if (!EmailSendModeTexts.ContainsKey(sendMode))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Create",
                    error = "Chế độ gửi (SendMode) phải là 1 (một lần) | 2 (hàng ngày) | 3 (hàng tuần)."
                });
            var typeEmail = (dto.TypeEmail ?? "").Trim();
            if (!EmailTypeTexts.ContainsKey(typeEmail))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Create",
                    error = "Loại email (TypeEmail) phải nằm trong 0..7."
                });
            if (string.IsNullOrWhiteSpace(dto.AutoTime))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Create", error = "Chưa nhập giờ gửi (AutoTime)." });
            if (!dto.StartDate.HasValue || !dto.EndDate.HasValue)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Create", error = "Chưa nhập khoảng ngày hiệu lực (StartDate/EndDate)." });
            if (dto.StartDate.Value.Date > dto.EndDate.Value.Date)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Create",
                    error = "Ngày bắt đầu không được lớn hơn ngày kết thúc."
                });
            if (sendMode == "1" && string.IsNullOrWhiteSpace(dto.AutoDate))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Create", error = "Gửi một lần (SendMode=1) bắt buộc nhập Ngày gửi (AutoDate)." });
            if (sendMode == "3" && string.IsNullOrWhiteSpace(dto.AutoDay))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Create", error = "Gửi hàng tuần (SendMode=3) bắt buộc nhập Thứ trong tuần (AutoDay)." });

            var entity = new EmailConfigSendAuto
            {
                OrgId = t.OrgId,
                DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "VN001" : Norm(dto.DealerCode),
                SendMode = sendMode,
                TypeEmail = typeEmail,
                AutoTime = dto.AutoTime.Trim(),
                AutoDate = dto.AutoDate?.Trim(),
                AutoDay = dto.AutoDay?.Trim(),
                StartDate = dto.StartDate.Value.Date,
                EndDate = dto.EndDate.Value.Date,
                ConfigDate = dto.ConfigDate?.Date ?? DateTime.Today,
                Description = dto.Description?.Trim(),
                IsActive = string.IsNullOrWhiteSpace(dto.IsActive) ? "1" : dto.IsActive.Trim()
            };
            db.EmailConfigSendAutos.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.DealerCode, entity.SendMode, entity.TypeEmail, entity.IsActive });
        });

        war.MapPut("/email-autosend-config/{id:long}", async (
            long id, WarEmailAutoConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var entity = await db.EmailConfigSendAutos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Get",
                    error = $"Không tìm thấy cấu hình gửi email tự động #{id}."
                });

            if (dto.SendMode is not null)
            {
                var sm = dto.SendMode.Trim();
                if (!EmailSendModeTexts.ContainsKey(sm))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "SendMode phải là 1 | 2 | 3." });
                entity.SendMode = sm;
            }
            if (dto.TypeEmail is not null)
            {
                var te = dto.TypeEmail.Trim();
                if (!EmailTypeTexts.ContainsKey(te))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "TypeEmail phải nằm trong 0..7." });
                entity.TypeEmail = te;
            }
            if (dto.IsActive is not null)
            {
                var ia = dto.IsActive.Trim();
                if (ia is not ("0" or "1"))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "IsActive phải là 0 hoặc 1." });
                entity.IsActive = ia;
            }
            if (dto.AutoTime is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.AutoTime))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "AutoTime không được trống." });
                entity.AutoTime = dto.AutoTime.Trim();
            }

            var nextStart = dto.StartDate ?? entity.StartDate;
            var nextEnd = dto.EndDate ?? entity.EndDate;
            if (!nextStart.HasValue || !nextEnd.HasValue)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "StartDate và EndDate không được trống." });
            if (nextStart.Value.Date > nextEnd.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "Ngày bắt đầu không được lớn hơn ngày kết thúc." });

            var nextMode = entity.SendMode;
            var nextAutoDate = dto.AutoDate is not null ? dto.AutoDate.Trim() : entity.AutoDate;
            var nextAutoDay = dto.AutoDay is not null ? dto.AutoDay.Trim() : entity.AutoDay;
            if (nextMode == "1" && string.IsNullOrWhiteSpace(nextAutoDate))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "SendMode=1 bắt buộc có AutoDate." });
            if (nextMode == "3" && string.IsNullOrWhiteSpace(nextAutoDay))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_ConfigSendAuto_Update", error = "SendMode=3 bắt buộc có AutoDay." });

            // Partial PUT anti-wipe
            if (dto.DealerCode is not null) entity.DealerCode = Norm(dto.DealerCode);
            entity.AutoDate = nextAutoDate;
            entity.AutoDay = nextAutoDay;
            entity.StartDate = nextStart.Value.Date;
            entity.EndDate = nextEnd.Value.Date;
            if (dto.ConfigDate.HasValue) entity.ConfigDate = dto.ConfigDate.Value.Date;
            if (dto.Description is not null) entity.Description = dto.Description.Trim();

            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.DealerCode, entity.SendMode, entity.TypeEmail, entity.AutoTime, entity.Description, entity.IsActive });
        });

        war.MapDelete("/email-autosend-config/{id:long}", async (
            long id, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Delete",
                    error = "Cần truyền dealerCode để xóa cấu hình gửi tự động."
                });

            var dc = Norm(dealerCode);
            var entity = await db.EmailConfigSendAutos.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id && x.DealerCode == dc);
            if (entity is null)
                return Results.NotFound(new
                {
                    errorCode = "ErrCarSv.Email_ConfigSendAuto_Delete",
                    error = $"Không tìm thấy cấu hình #{id} của đại lý '{dc}'."
                });

            db.EmailConfigSendAutos.Remove(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = true, id, dealerCode = dc });
        });

        // =========================================================================
        // MÀN 41: FrmEmail_Search.cs (2021.1.TCMotor - Views/SendEmail)
        // Tra cứu & thống kê lô gửi Email CSKH
        // =========================================================================
        war.MapGet("/email-search/list", async (
            AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? typeEmail, string? batchNo, string? dealerCode) =>
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Email_SendEmail_Get",
                    error = "Ngày xem báo cáo không hợp lệ"
                });

            var bq = db.EmailBatches.Where(x => x.OrgId == t.OrgId);
            if (fromDate.HasValue) bq = bq.Where(x => x.CreatedAt >= fromDate.Value.Date);
            if (toDate.HasValue) bq = bq.Where(x => x.CreatedAt < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(batchNo)) bq = bq.Where(x => x.BatchNo.ToUpper().Contains(Norm(batchNo)));
            if (!string.IsNullOrWhiteSpace(dealerCode)) bq = bq.Where(x => x.DealerCode == Norm(dealerCode));

            var teFilter = (typeEmail ?? "").Trim();
            if (teFilter.Length > 0)
            {
                var bSend = await db.EmailSends.Where(s => s.OrgId == t.OrgId && s.EmailType == teFilter).Select(s => s.BatchNo).Distinct().ToListAsync();
                var bTemp = await db.EmailSendAutoTemps.Where(a => a.OrgId == t.OrgId && a.BatchId != null && a.TypeEmail == teFilter).Select(a => a.BatchId!).Distinct().ToListAsync();
                var matchedBatches = bSend.Concat(bTemp).Distinct().ToList();
                bq = bq.Where(b => matchedBatches.Contains(b.BatchNo));
            }

            var batches = await bq.OrderByDescending(x => x.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var batchNos = batches.Select(b => b.BatchNo).ToList();

            var sends = batchNos.Count == 0
                ? new List<EmailSend>()
                : await db.EmailSends.Where(s => s.OrgId == t.OrgId && batchNos.Contains(s.BatchNo)).AsNoTracking().ToListAsync();
            var temps = batchNos.Count == 0
                ? new List<EmailSendAutoTemp>()
                : await db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.BatchId != null && batchNos.Contains(x.BatchId)).AsNoTracking().ToListAsync();

            var sendsByBatch = sends.GroupBy(s => s.BatchNo).ToDictionary(g => g.Key, g => g.ToList());
            var tempsByBatch = temps.GroupBy(x => x.BatchId!).ToDictionary(g => g.Key, g => g.ToList());

            var items = batches.Select(b =>
            {
                var bs = sendsByBatch.GetValueOrDefault(b.BatchNo, new List<EmailSend>());
                var bt = tempsByBatch.GetValueOrDefault(b.BatchNo, new List<EmailSendAutoTemp>());
                var te = bs.FirstOrDefault()?.EmailType ?? bt.FirstOrDefault()?.TypeEmail ?? "0";
                var sendType = bt.FirstOrDefault()?.SendType ?? (bs.Any(x => x.IsAuto == "1") ? "AUTO" : "MANUAL");
                var totalCus = Math.Max(bs.Count, bt.Count);
                var sentCnt = bt.Count > 0 ? bt.Count(x => x.Status == "1") : bs.Count(x => x.Status == "1");
                var pendingCnt = bt.Count > 0 ? bt.Count(x => x.Status == "0") : bs.Count(x => x.Status == "0" && !x.InvalidEmail);
                var errCnt = bt.Count > 0 ? bt.Count(x => x.Status != "1" && x.Status != "0") : bs.Count(x => x.Status == "2" || x.InvalidEmail);

                return new
                {
                    batchId = b.BatchNo,
                    batchNo = b.BatchNo,
                    dealerCode = b.DealerCode ?? "",
                    typeEmail = te,
                    typeEmailName = EmailTypeTexts.GetValueOrDefault(te, "Không xác định"),
                    userName = b.SendBy ?? bs.FirstOrDefault()?.UserName ?? "",
                    sendType,
                    attachmentName = b.AttachmentName ?? "",
                    createdDate = b.CreatedAt.ToString("yyyy-MM-dd HH:mm"),
                    sendDate = (bs.FirstOrDefault()?.SendDate ?? b.EffectDate ?? b.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    slKhachGui = totalCus,
                    slDaGui = sentCnt,
                    slChuaGui = pendingCnt,
                    slLoi = errCnt
                };
            }).Where(x => teFilter.Length == 0 || x.typeEmail == teFilter).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                totalSent = items.Sum(x => x.slDaGui),
                totalPending = items.Sum(x => x.slChuaGui),
                totalError = items.Sum(x => x.slLoi),
                items
            });
        });

        war.MapGet("/email-search/{batchId}", async (string batchId, AppDbContext db, ITenantContext t) =>
        {
            var no = batchId.Trim();
            var batch = await db.EmailBatches.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BatchNo == no);
            if (batch is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_SendEmail_Get", error = $"Không tìm thấy lô email '{no}'." });

            var temps = await db.EmailSendAutoTemps.Where(x => x.OrgId == t.OrgId && x.BatchId == no).AsNoTracking().ToListAsync();
            var sends = await db.EmailSends.Where(x => x.OrgId == t.OrgId && x.BatchNo == no).AsNoTracking().ToListAsync();

            var cusIds = temps.Select(x => x.CusID).Concat(sends.Select(x => x.CusId))
                .Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToList();
            var cusMap = cusIds.Count == 0
                ? new Dictionary<string, string>()
                : await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode))
                    .ToDictionaryAsync(c => c.CusCode, c => c.CusName);

            var recipients = temps.Count > 0
                ? temps.Select(x => new
                {
                    cusID = x.CusID ?? "",
                    cusName = x.CusID is not null && cusMap.TryGetValue(x.CusID, out var cn) ? cn : "",
                    cusEmail = x.CusEmail ?? "",
                    typeEmail = EmailTypeTexts.GetValueOrDefault(x.TypeEmail ?? "0", "Không xác định"),
                    status = x.Status ?? "",
                    statusText = x.Status == "1" ? "Thành công" : x.Status == "-1" ? "Thất bại" : x.Status == "0" ? "Chưa gửi" : "Lỗi",
                    remark = x.Remark ?? ""
                }).ToList()
                : sends.Select(s => new
                {
                    cusID = s.CusId ?? "",
                    cusName = s.CusId is not null && cusMap.TryGetValue(s.CusId, out var cn) ? cn : "",
                    cusEmail = s.Email,
                    typeEmail = EmailTypeTexts.GetValueOrDefault(s.EmailType ?? "0", "Không xác định"),
                    status = s.Status,
                    statusText = s.Status == "1" ? "Thành công" : s.Status == "2" ? "Thất bại" : s.Status == "0" ? "Chưa gửi" : "",
                    remark = s.Note ?? ""
                }).ToList();

            var firstTemp = temps.FirstOrDefault();
            var firstSend = sends.FirstOrDefault();

            return Results.Ok(new
            {
                batchNo = batch.BatchNo,
                typeEmail = EmailTypeTexts.GetValueOrDefault(firstTemp?.TypeEmail ?? firstSend?.EmailType ?? "0", "Không xác định"),
                subject = firstTemp?.Subject ?? firstSend?.Subject ?? "",
                body = firstTemp?.Body ?? firstSend?.Body ?? "",
                attachmentName = batch.AttachmentName ?? firstSend?.FileAttachment ?? "",
                recipients
            });
        });

        // =========================================================================
        // MÀN 42: FrmSMSMng.cs (2021.1.TCMotor - Views/SMS)
        // Quản lý lô & lịch sử gửi SMS CSKH (tổng hợp + hủy lô + gửi lại dòng lỗi)
        // =========================================================================
        war.MapGet("/sms-mng/list", async (
            AppDbContext db, ITenantContext t,
            string? batchId, string? accountCode, DateTime? fromDate, DateTime? toDate, string? effectStatus, string? batchType) =>
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Khoảng ngày không hợp lệ." });

            var bq = db.SmsBatches.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(batchId))
                bq = bq.Where(x => x.BatchId.ToUpper().Contains(Norm(batchId)));
            if (!string.IsNullOrWhiteSpace(accountCode))
                bq = bq.Where(x => x.AccountCode == Norm(accountCode));
            if (fromDate.HasValue)
                bq = bq.Where(x => x.CreatedDTime >= fromDate.Value.Date);
            if (toDate.HasValue)
                bq = bq.Where(x => x.CreatedDTime < toDate.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(effectStatus))
                bq = bq.Where(x => x.EffectStatus == Norm(effectStatus));
            if (!string.IsNullOrWhiteSpace(batchType))
                bq = bq.Where(x => x.BatchType == Norm(batchType));

            var batches = await bq.OrderByDescending(x => x.CreatedDTime).Take(500).AsNoTracking().ToListAsync();
            var ids = batches.Select(b => b.BatchId).ToList();

            // Không dùng SumAsync trên decimal trong SQLite — tải về rồi Sum in-memory
            var sends = ids.Count == 0
                ? new List<SmsSend>()
                : await db.SmsSends.Where(s => s.OrgId == t.OrgId && ids.Contains(s.BatchId)).AsNoTracking().ToListAsync();
            var sendsByBatch = sends.GroupBy(s => s.BatchId).ToDictionary(g => g.Key, g => g.ToList());

            var items = batches.Select(b =>
            {
                var bs = sendsByBatch.GetValueOrDefault(b.BatchId, new List<SmsSend>());
                var parts = (b.ContentsTemplate ?? "").Split('|');
                var senderKind = parts.Length > 0 ? parts[0] : "";
                var sendType = parts.Length > 1 ? parts[1] : "";
                var costIn = bs.Count > 0 ? bs.Sum(x => x.Cost) : b.CostInit;
                var costAct = bs.Count > 0 ? bs.Sum(x => x.CostActual) : b.CostActual;
                return new
                {
                    b.BatchId,
                    b.AccountCode,
                    b.BatchType,
                    b.EffectStatus,
                    effectStatusName = SmsStageTexts.GetValueOrDefault(b.EffectStatus, b.EffectStatus),
                    senderKind,
                    sendType,
                    effectDTime = b.EffectDTime.ToString("yyyy-MM-dd HH:mm"),
                    createdDTime = b.CreatedDTime.ToString("yyyy-MM-dd HH:mm"),
                    b.CreatedBy,
                    countAll = bs.Count,
                    countFinish = bs.Count(s => s.SendStatus == "F"),
                    countProgress = bs.Count(s => s.SendStatus is "P" or "G"),
                    countCancelAndReject = bs.Count(s => s.SendStatus is "C" or "R"),
                    costInit = costIn,
                    costActual = costAct
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                totalMessages = items.Sum(x => x.countAll),
                totalCostInit = items.Sum(x => x.costInit),
                totalCostActual = items.Sum(x => x.costActual),
                items
            });
        });

        war.MapGet("/sms-mng/{batchId}", async (string batchId, AppDbContext db, ITenantContext t) =>
        {
            var id = batchId.Trim();
            var batch = await db.SmsBatches.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BatchId == id);
            if (batch is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy lô SMS '{id}'." });

            var sends = await db.SmsSends.Where(s => s.OrgId == t.OrgId && s.BatchId == id)
                .OrderBy(s => s.Id).AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                batch.BatchId,
                batch.AccountCode,
                batch.BatchType,
                batch.EffectStatus,
                effectStatusName = SmsStageTexts.GetValueOrDefault(batch.EffectStatus, batch.EffectStatus),
                totalCostInit = sends.Sum(s => s.Cost),
                totalCostActual = sends.Sum(s => s.CostActual),
                items = sends.Select(s => new
                {
                    s.Id,
                    s.SendId,
                    s.CustomerPhoneNo,
                    cusId = s.A10Value ?? "",
                    cusName = s.A11Value ?? "",
                    plateNo = s.A14Value ?? "",
                    tradeModel = s.A15Value ?? "",
                    s.Contents,
                    s.SendStatus,
                    sendStatusName = SmsStageTexts.GetValueOrDefault(s.SendStatus, s.SendStatus),
                    s.MsgParts,
                    s.UnitPrice,
                    s.Cost,
                    s.CostActual,
                    s.TryCount,
                    s.BranchName
                })
            });
        });

        war.MapPost("/sms-mng/{batchId}/cancel", async (
            string batchId, string? accountCode, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var id = batchId.Trim();
            var batch = await db.SmsBatches.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BatchId == id);
            if (batch is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy lô SMS '{id}'." });

            if (!string.IsNullOrWhiteSpace(accountCode))
            {
                var callerCode = Norm(accountCode);
                var callerAcc = await db.SmsAccounts.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.AccountCode == callerCode && a.FlagActive == "1");
                var isSysAdmin = callerAcc?.FlagSysAdmin == "1";
                if (!isSysAdmin && !string.Equals(Norm(batch.AccountCode), callerCode, StringComparison.OrdinalIgnoreCase))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Tài khoản '{callerCode}' không có quyền hủy lô thuộc '{batch.AccountCode}'." });
            }

            if (batch.EffectStatus != "P")
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SmsAccount_Get",
                    error = $"Chỉ hủy được lô đang chờ gửi (trạng thái hiện tại: {batch.EffectStatus})."
                });

            var sends = await db.SmsSends.Where(s => s.OrgId == t.OrgId && s.BatchId == id).ToListAsync();
            var refund = sends.Sum(s => s.CostActual);
            var who = Who(user);
            var now = DateTime.Now;

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var s in sends)
                {
                    s.SendStatus = "C";
                    s.CostActual = 0m;
                }
                batch.EffectStatus = "C";
                batch.CancelDTime = now;
                batch.CancelBy = who;
                batch.CostActual = 0m;

                if (refund > 0m && !string.IsNullOrWhiteSpace(batch.AccountCode))
                {
                    var acc = await db.SmsAccounts.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.AccountCode == batch.AccountCode);
                    if (acc is not null)
                    {
                        acc.Balance += refund;
                        db.SmsAccountTxs.Add(new SmsAccountTx
                        {
                            OrgId = t.OrgId,
                            SmsAccountId = acc.Id,
                            TRefType = "SmsCancel",
                            Value = refund,
                            BalanceAfter = acc.Balance,
                            Note = $"BatchId={id}"
                        });
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { batchId = id, effectStatus = "C", cancelledSends = sends.Count, refund });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Lỗi hủy lô SMS." });
            }
        });

        war.MapPost("/sms-mng/{batchId}/resend-failed", async (
            string batchId, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var id = batchId.Trim();
            var batch = await db.SmsBatches.FirstOrDefaultAsync(b => b.OrgId == t.OrgId && b.BatchId == id);
            if (batch is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy lô SMS '{id}'." });

            var failed = await db.SmsSends
                .Where(s => s.OrgId == t.OrgId && s.BatchId == id && s.SendStatus == "R" && !s.InvalidMobile)
                .AsNoTracking().ToListAsync();
            if (failed.Count == 0)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.SmsAccount_Get",
                    error = "Không có tin nhắn lỗi/từ chối nào để gửi lại."
                });

            var now = DateTime.Now;
            var who = Who(user);
            var newBatchId = $"SMSR{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}";
            var totalCostInit = failed.Sum(x => x.Cost);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.SmsBatches.Add(new SmsBatch
                {
                    OrgId = t.OrgId,
                    BatchId = newBatchId,
                    AccountCode = batch.AccountCode,
                    BatchType = batch.BatchType,
                    ContentsTemplate = batch.ContentsTemplate,
                    EffectDTime = now,
                    EffectStatus = "P",
                    Remark = batch.Remark,
                    CostInit = totalCostInit,
                    CostActual = 0m,
                    CreatedDTime = now,
                    CreatedBy = who
                });

                int seq = 1;
                foreach (var src in failed)
                {
                    db.SmsSends.Add(new SmsSend
                    {
                        OrgId = t.OrgId,
                        BatchId = newBatchId,
                        SendId = $"{newBatchId}-{seq++:00}",
                        CustomerPhoneNo = src.CustomerPhoneNo,
                        SmsType = src.SmsType,
                        BatchType = src.BatchType,
                        Contents = src.Contents,
                        SendStatus = "P",
                        FlagANSI = src.FlagANSI,
                        TelCo = src.TelCo,
                        CostType = src.CostType,
                        UnitPrice = src.UnitPrice,
                        MsgParts = src.MsgParts,
                        Cost = src.Cost,
                        CostActual = 0m,
                        TryCount = src.TryCount,
                        BranchName = src.BranchName,
                        A10Name = src.A10Name,
                        A10Value = src.A10Value,
                        A11Name = src.A11Name,
                        A11Value = src.A11Value,
                        A12Name = src.A12Name,
                        A12Value = src.A12Value,
                        A13Name = src.A13Name,
                        A13Value = src.A13Value,
                        A14Name = src.A14Name,
                        A14Value = src.A14Value,
                        A15Name = src.A15Name,
                        A15Value = src.A15Value
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { sourceBatchId = id, newBatchId, queued = failed.Count, costInit = totalCostInit });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Lỗi tạo lô gửi lại SMS." });
            }
        });
    }

    private static (string Code, string Msg)? ValidateCustomerNormalInput(
        string? cusName, string? address, string? mobile, string? sex, bool requireAll)
    {
        if (requireAll && string.IsNullOrWhiteSpace(cusName))
            return ("ErrCarSv.Ser_Customer_Create", "Nhập họ tên.");
        if (!string.IsNullOrWhiteSpace(cusName) && SpecialNameRegex.IsMatch(cusName))
            return ("ErrCarSv.Ser_Customer_Create", "Họ tên không được chứa ký tự đặc biệt.");
        if (requireAll && string.IsNullOrWhiteSpace(address))
            return ("ErrCarSv.Ser_Customer_Create", "Nhập địa chỉ");
        if (!string.IsNullOrWhiteSpace(address) && SpecialNameRegex.IsMatch(address))
            return ("ErrCarSv.Ser_Customer_Create", "Địa chỉ không được chứa ký tự đặc biệt.");
        if (requireAll && string.IsNullOrWhiteSpace(mobile))
            return ("ErrCarSv.Ser_Customer_Create", "Nhập di động");
        if (requireAll && string.IsNullOrWhiteSpace(sex))
            return ("ErrCarSv.CarSv_Ser_CustomerCar_Create_InvalidGender", "Chọn giới tính");
        return null;
    }
}

record WarInvWarrantyRowDto(string? VIN, DateTime? WarrantyDate, DateTime? DealerDateExpired, string? Remark);
record WarInvWarrantyBatchDto(List<WarInvWarrantyRowDto>? Rows);
record WarQueryLoyaltyDto(string? DealerCode, string? MemberNo, string? PhoneNo, string? CardNo);
record WarMemberVoucherLineDto(string? VoucherNo, decimal PointVCUse);
record WarMemberVoucherApplyDto(string? RoNo, string? MemberNo, decimal AmountFinal, List<WarMemberVoucherLineDto>? Lines);
record WarCustomerNormalDto(
    string? CusCode, string? CusName, string? Address, string? Mobile, string? Tel,
    string? Email, string? TaxCode, string? Fax, string? Sex, string? IDCardNo, string? DealerCode,
    string? Note, string? FlagActive);
record WarCustomerListCareRowDto(string? CusCode, string? CarID, string? PlateNo, string? CusName, string? Mobile, string? DealerCode);
record WarCustomerListCareDto(string? CareType, DateTime? ContactDate, string? Note, List<WarCustomerListCareRowDto>? Customers);
record WarEmailAutoConfigDto(
    string? DealerCode, string? SendMode, string? TypeEmail,
    string? AutoTime, string? AutoDate, string? AutoDay,
    DateTime? StartDate, DateTime? EndDate, DateTime? ConfigDate,
    string? Description, string? IsActive);

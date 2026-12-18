using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

public sealed record WarrantyRegistrationDateUpdateDto(
    string? Vin,
    string? FrameNo,
    string? PlateNo,
    string? DealerCode,
    string? WarrantyRegistrationDate,
    string? DateBuyCar,
    string? Reason
);

/// <summary>
/// Module Bảo hành / Email CSKH / SMS CSKH / Tra cứu KH / Chiến dịch / Báo cáo Bảo hành &amp; Pivot Khách thăm Wave 5
/// (12 màn canonical từ 2010.HTC &amp; 2021.1.TCMotor).
/// Tách độc lập hoàn toàn với Program.cs — chỉ gắn 1 dòng `app.MapWarrantyWave5Endpoints();` trong WarrantyModuleEndpoints.
/// </summary>
public static class WarrantyWave5Endpoints
{
    private static readonly Regex EmailSimpleRegex = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> EmailTypeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0"] = "",
        ["1"] = "Thông báo chiến dịch",
        ["2"] = "Nhắc bảo dưỡng",
        ["3"] = "Mừng sinh nhật",
        ["4"] = "Hẹn khách hàng",
        ["5"] = "Khuyến mại",
        ["6"] = "Thông báo sửa xong",
        ["7"] = "Khác"
    };

    private static readonly Dictionary<string, string> EmailSendModeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Gửi một lần",
        ["2"] = "Gửi hàng ngày",
        ["3"] = "Gửi hàng tuần"
    };

    private static readonly Dictionary<string, string> EmailSendStatusTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0"] = "Chưa gửi",
        ["1"] = "Thành công",
        ["2"] = "Thất bại"
    };

    private static readonly Dictionary<string, string> SmsStageTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["N"] = "Null",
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
        var esc = raw.Trim()
            .Replace("\\", "\\\\")
            .Replace("%", "\\%")
            .Replace("_", "\\_");
        return $"%{esc}%";
    }

    private static string? StdPhoneVn(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var digits = new string(raw.Where(char.IsDigit).ToArray());
        if (digits.StartsWith("84") && digits.Length == 11) digits = "0" + digits[2..];
        if (digits.Length == 10 && digits[0] == '0') return digits;
        return null;
    }

    private static class SmsCostW5
    {
        public static bool DetectAnsi(string contents) => contents.All(ch => ch <= 127);

        public static int PartsNormal(int len, bool isAnsi)
        {
            if (len < 1) return 0;
            return isAnsi
                ? (len <= 160 ? 1 : (len - 1) / 153 + 1)
                : (len <= 70 ? 1 : (len - 1) / 67 + 1);
        }

        public static int PartsQC(int len, bool isAnsi, string? telCo)
        {
            if (len < 1) return 0;
            if (!string.Equals(telCo, "VIETNAMOBILE", StringComparison.OrdinalIgnoreCase))
                return PartsNormal(len, isAnsi);
            if (len <= 122) return 1;
            if (len <= 268) return 2;
            if (len <= 421) return 3;
            if (len <= 574) return 4;
            return PartsNormal(len, isAnsi);
        }
    }

    /// <summary>
    /// Đảm bảo index/schema idempotent (SQLite &amp; PostgreSQL) và seed dữ liệu mẫu Wave 5.
    /// </summary>
    internal static void EnsureWave5SchemaAndSeed(WebApplication app)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var isPg = db.Database.IsNpgsql();

            var ddl = isPg
                ? new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_EmailCfg_Org_Id\" ON public.\"EmailServerConfigs\" (\"OrgId\", \"IdConfig\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_EmailTpl_Org_Type\" ON public.\"EmailTemplates\" (\"OrgId\", \"TempTypeEmail\", \"IsActive\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_SmsPrice_Org_Tel\" ON public.\"SmsPriceSends\" (\"OrgId\", \"TelCoCode\", \"EffectDate\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_CtmVisit_Org_Dl\" ON public.\"CtmVisits\" (\"OrgId\", \"DealerCode\", \"VisitDTime\")"
                }
                : new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_EmailCfg_Org_Id\" ON \"EmailServerConfigs\" (\"OrgId\", \"IdConfig\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_EmailTpl_Org_Type\" ON \"EmailTemplates\" (\"OrgId\", \"TempTypeEmail\", \"IsActive\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_SmsPrice_Org_Tel\" ON \"SmsPriceSends\" (\"OrgId\", \"TelCoCode\", \"EffectDate\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War5_CtmVisit_Org_Dl\" ON \"CtmVisits\" (\"OrgId\", \"DealerCode\", \"VisitDTime\")"
                };

            foreach (var sql in ddl)
            {
                try { db.Database.ExecuteSqlRaw(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave5Endpoints non-critical fallback: {ex.Message}"); }
            }

            SeedWave5DemoData(db);
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave5Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static void SeedWave5DemoData(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;
        if (!db.Orgs.Any(o => o.Id == orgId)) return;
        var now = DateTime.Now;

        if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "VN001"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN001", DealerName = "Hyundai Đông Đô",
                FlagActive = "1", Status = "1", FlagDealerHTC = "1", Address = "Số 11 Hoàng Cầu, Hà Nội"
            });
        }
        else
        {
            var vn001 = db.Dealers.First(d => d.OrgId == orgId && d.DealerCode == "VN001");
            if (string.IsNullOrWhiteSpace(vn001.FlagDealerHTC)) vn001.FlagDealerHTC = "1";
        }

        if (!db.Dealers.Any(d => d.OrgId == orgId && d.DealerCode == "VN002"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN002", DealerName = "Hyundai Gia Định",
                FlagActive = "1", Status = "1", FlagDealerHTC = "1", Address = "94-96 Phạm Đình Hổ, TP.HCM"
            });
        }
        else
        {
            var vn002 = db.Dealers.First(d => d.OrgId == orgId && d.DealerCode == "VN002");
            if (string.IsNullOrWhiteSpace(vn002.FlagDealerHTC)) vn002.FlagDealerHTC = "1";
        }

        if (!db.EmailServerConfigs.Any(c => c.OrgId == orgId && c.IdConfig == "ECFG-W5-01"))
        {
            db.EmailServerConfigs.Add(new EmailServerConfig
            {
                OrgId = orgId, IdConfig = "ECFG-W5-01", DealerCode = "VN001",
                MailServerAddress = "smtp.hyundai-dongdo.vn", MailServerUser = "cskh@hyundai-dongdo.vn",
                MailServerPassword = "seed-smtp-secret-password", Port = "587", TimeOut = "30000",
                EnableSSL = "True", CreatedAt = now.AddDays(-10)
            });
        }

        if (!db.EmailTemplates.Any(t => t.OrgId == orgId && t.TempIDEmail == "ETPL-W5-01"))
        {
            db.EmailTemplates.AddRange(
                new EmailTemplate
                {
                    OrgId = orgId, TempIDEmail = "ETPL-W5-01", DealerCode = "VN001", TempTypeEmail = "2",
                    TempName = "Nhắc bảo dưỡng định kỳ 5.000km",
                    TempSubject = "[Hyundai Đông Đô] Nhắc lịch bảo dưỡng xe {@PlateNo}",
                    TempBody = "Kính gửi Quý khách {@FullName}, xe biển số {@PlateNo} đã đến kỳ bảo dưỡng định kỳ.",
                    TempFileAttachment = "huong-dan-bao-duong.pdf", IsActive = "1", CreatedAt = now.AddDays(-7), UpdatedAt = now.AddDays(-7)
                },
                new EmailTemplate
                {
                    OrgId = orgId, TempIDEmail = "ETPL-W5-02", DealerCode = "VN001", TempTypeEmail = "3",
                    TempName = "Chúc mừng sinh nhật hội viên",
                    TempSubject = "[Hyundai Đông Đô] Chúc mừng sinh nhật Quý khách",
                    TempBody = "Kính chúc Quý khách sinh nhật vui vẻ và nhận ưu đãi kiểm tra xe miễn phí.",
                    IsActive = "1", CreatedAt = now.AddDays(-5), UpdatedAt = now.AddDays(-5)
                }
            );
        }

        if (!db.EmailConfigSendAutos.Any(a => a.OrgId == orgId && a.DealerCode == "VN001" && a.TypeEmail == "2"))
        {
            db.EmailConfigSendAutos.Add(new EmailConfigSendAuto
            {
                OrgId = orgId, DealerCode = "VN001", AutoTime = "08:30", StartDate = now.AddDays(-14),
                EndDate = now.AddDays(30), Description = "Tự động nhắc bảo dưỡng định kỳ",
                SendMode = "2", IsActive = "1", TypeEmail = "2", ConfigDate = now.AddDays(-14),
                AutoDay = "Monday", CreatedAt = now.AddDays(-14)
            });
        }

        if (!db.EmailSends.Any(e => e.OrgId == orgId && e.BatchNo == "EM-W5-001"))
        {
            db.EmailSends.AddRange(
                new EmailSend
                {
                    OrgId = orgId, BatchNo = "EM-W5-001", Email = "khach.w5a@demo.vn", EmailType = "2",
                    Subject = "[Hyundai Đông Đô] Nhắc lịch bảo dưỡng", Body = "Kính mời Quý khách mang xe bảo dưỡng.",
                    Status = "1", FromAddress = "cskh@hyundai-dongdo.vn", CusId = "CUS-W5-01",
                    IsAuto = "1", DealerCode = "VN001", UserName = "system", Note = "Đã gửi thành công",
                    SendDate = now.AddDays(-2)
                },
                new EmailSend
                {
                    OrgId = orgId, BatchNo = "EM-W5-001", Email = "khach.w5b@demo.vn", EmailType = "2",
                    Subject = "[Hyundai Đông Đô] Nhắc lịch bảo dưỡng", Body = "Kính mời Quý khách mang xe bảo dưỡng.",
                    Status = "2", FromAddress = "cskh@hyundai-dongdo.vn", CusId = "CUS-W5-02",
                    IsAuto = "1", DealerCode = "VN001", UserName = "system", Note = "Mailbox unavailable",
                    SendDate = now.AddDays(-1)
                }
            );
        }

        if (!db.ServiceCustomers.Any(c => c.OrgId == orgId && c.CusCode == "CUS-W5-01"))
        {
            db.ServiceCustomers.AddRange(
                new ServiceCustomer
                {
                    OrgId = orgId, CusCode = "CUS-W5-01", CusName = "Nguyễn Văn Minh",
                    Address = "120 Trần Duy Hưng, Cầu Giấy, Hà Nội", Mobile = "0912345678", Tel = "02438881111",
                    Email = "khach.w5a@demo.vn", TaxCode = "0101234567", Sex = "True",
                    DOB = new DateTime(1988, 5, 12), DealerCode = "VN001", FlagActive = "1",
                    CreatedDate = now.AddDays(-30), CreatedBy = "system"
                },
                new ServiceCustomer
                {
                    OrgId = orgId, CusCode = "CUS-W5-02", CusName = "Trần Thị Lan",
                    Address = "45 Nguyễn Huệ, Quận 1, TP.HCM", Mobile = "0987654321",
                    Email = "khach.w5b@demo.vn", Sex = "False",
                    DOB = new DateTime(1992, 9, 20), DealerCode = "VN002", FlagActive = "1",
                    CreatedDate = now.AddDays(-20), CreatedBy = "system"
                }
            );
        }

        if (!db.ServiceCars.Any(c => c.OrgId == orgId && c.FrameNo == "RLUW5000000000001"))
        {
            db.ServiceCars.AddRange(
                new ServiceCar
                {
                    OrgId = orgId, CarID = "CAR-W5-01", FrameNo = "RLUW5000000000001", PlateNo = "30A-55501",
                    EngineNo = "G4NAW501", ModelCode = "TUCSON", ColorCode = "W", TradeMark = "HYUNDAI",
                    CurrentKm = 15200, CusID = "CUS-W5-01", CusName = "Nguyễn Văn Minh", CusMobile = "0912345678",
                    DealerCode = "VN001", FlagActive = "1", CreatedDate = now.AddDays(-30), CreatedBy = "system"
                },
                new ServiceCar
                {
                    OrgId = orgId, CarID = "CAR-W5-02", FrameNo = "RLUW5000000000002", PlateNo = "51G-55502",
                    EngineNo = "G4FLW502", ModelCode = "ACCENT", ColorCode = "B", TradeMark = "HYUNDAI",
                    CurrentKm = 8400, CusID = "CUS-W5-02", CusName = "Trần Thị Lan", CusMobile = "0987654321",
                    DealerCode = "VN002", FlagActive = "1", CreatedDate = now.AddDays(-20), CreatedBy = "system"
                }
            );
        }

        if (!db.CustomerCares.Any(c => c.OrgId == orgId && c.CareNo == "CARE72-W5-01"))
        {
            db.CustomerCares.Add(new CustomerCare
            {
                OrgId = orgId, CareNo = "CARE72-W5-01", CareType = "72h", DealerCode = "VN001",
                CusID = "CUS-W5-01", CusName = "Nguyễn Văn Minh", CusPhone = "0912345678",
                CarID = "CAR-W5-01", PlateNo = "30A-55501", Status = "PEND",
                ContactDate = now.AddDays(-3), CreatedAt = now.AddDays(-3)
            });
        }

        if (!db.ServiceTradeMarks.Any(tm => tm.OrgId == orgId && tm.TradeMarkCode == "HYUNDAI"))
        {
            db.ServiceTradeMarks.Add(new ServiceTradeMark
            {
                OrgId = orgId, TradeMarkCode = "HYUNDAI", TradeMarkName = "Hyundai",
                DealerCode = "VN001", FlagActive = "1", CreatedDate = now.AddDays(-30), CreatedBy = "system"
            });
        }

        if (!db.ServiceModels.Any(m => m.OrgId == orgId && m.ModelCode == "TUCSON"))
        {
            db.ServiceModels.AddRange(
                new ServiceModel { OrgId = orgId, ModelCode = "TUCSON", ModelName = "Hyundai Tucson", TradeMarkCode = "HYUNDAI", DealerCode = "VN001", FlagActive = "1", IsActive = "1" },
                new ServiceModel { OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent", TradeMarkCode = "HYUNDAI", DealerCode = "VN001", FlagActive = "1", IsActive = "1" }
            );
        }

        if (!db.SmsAccounts.Any(a => a.OrgId == orgId && a.AccountName == "HYUNDAI-DD"))
        {
            db.SmsAccounts.Add(new SmsAccount
            {
                OrgId = orgId, AccountCode = "ACC-W5-01", AccountName = "HYUNDAI-DD",
                Balance = 5000000m, OverdraftThreshold = 500000m, FlagActive = "1", FlagSysAdmin = "0",
                CreatedAt = now.AddDays(-30)
            });
        }

        if (!db.SmsBrandNames.Any(b => b.OrgId == orgId && b.BrandName == "HYUNDAI"))
        {
            db.SmsBrandNames.Add(new SmsBrandName
            {
                OrgId = orgId, BrandName = "HYUNDAI", AccountCode = "ACC-W5-01", LuDTime = now.AddDays(-30), LuBy = "system"
            });
        }

        if (!db.SmsTemplates.Any(st => st.OrgId == orgId && st.SmsType == "QC_PROMO"))
        {
            db.SmsTemplates.AddRange(
                new SmsTemplate
                {
                    OrgId = orgId, SmsType = "QC_PROMO", DealerCode = "VN001", SmsName = "SMS Quảng cáo khuyến mãi",
                    SmsBody = "Hyundai Dong Do uu dai 20% bao duong cho xe {@PlateNo} trong thang nay.", FlagActive = "1"
                },
                new SmsTemplate
                {
                    OrgId = orgId, SmsType = "CSKH_OTHER", DealerCode = "VN001", SmsName = "SMS CSKH khác",
                    SmsBody = "Kinh chao Quy khach {@FullName}, xe {@PlateNo} da hoan thanh kiem tra dinh ky.", FlagActive = "1"
                }
            );
        }

        if (!db.SmsPriceSends.Any(p => p.OrgId == orgId && p.TelCoCode == "VIETTEL" && p.CostType == "BN"))
        {
            db.SmsPriceSends.AddRange(
                new SmsPriceSend
                {
                    OrgId = orgId, CostType = "BN", CostTypeName = "BrandName", SupplierCode = "VHT", SupplierName = "VHT SMS",
                    TelCoCode = "VIETTEL", TelCoName = "Viettel", BatchType = "QC", EffectDate = now.AddDays(-60),
                    UnitPrice = 850m, LuDTime = now.AddDays(-60), LuBy = "system"
                },
                new SmsPriceSend
                {
                    OrgId = orgId, CostType = "BN", CostTypeName = "BrandName", SupplierCode = "VHT", SupplierName = "VHT SMS",
                    TelCoCode = "VIETTEL", TelCoName = "Viettel", BatchType = "CSKH", EffectDate = now.AddDays(-60),
                    UnitPrice = 550m, LuDTime = now.AddDays(-60), LuBy = "system"
                }
            );
        }

        if (!db.CampaignMarketings.Any(c => c.OrgId == orgId && c.CamMarketingNo == "CMKT-W5-01"))
        {
            db.CampaignMarketings.Add(new CampaignMarketing
            {
                OrgId = orgId, CamMarketingNo = "CMKT-W5-01", CamMarketingName = "Chiến dịch Tri ân Khách hàng W5",
                CamMarketingDesc = "Chiến dịch chăm sóc khách hàng bảo hành", EffDateStart = now.AddDays(-10),
                EffDateEnd = now.AddDays(30), CamMarketingStatus = "A", ConditionDealer = "VN001,VN002",
                CreateDTime = now.AddDays(-10), CreateBy = "system"
            });
        }

        if (!db.ServiceWarrantyClaims.Any(w => w.OrgId == orgId && w.ROWNo == "ROW-W5-001"))
        {
            var claim = new ServiceWarrantyClaim
            {
                OrgId = orgId, ROWNo = "ROW-W5-001", DealerCode = "VN001", RONo = "RO-W5-001",
                Vin = "RLUW5000000000001", PlateNo = "30A-55501", WarrantyType = "SB", ROWTypeCode = "SB",
                ROWTypeDtlCode = "W", PartCode = "26300-35505", Description = "Bảo hành cảm biến oxy",
                Amount = 2420000m, WarrantyStatus = "ACCE", ROID = "ROID-W5-001", CusID = "CUS-W5-01",
                CarID = "CAR-W5-01", CusName = "Nguyễn Văn Minh", CusAddress = "120 Trần Duy Hưng, Hà Nội",
                Assistant = "CVDV-01", Creator = "system", Km = "15200",
                CheckInDate = now.AddDays(-4), FinishedDate = now.AddDays(-3), StartDate = now.AddDays(-4),
                ApprovedDate = now.AddDays(-2), ApprovedBy = "htc-admin", CreatedAt = now.AddDays(-3)
            };
            db.ServiceWarrantyClaims.Add(claim);
            db.SaveChanges();

            db.WarrantyClaimPartItems.Add(new WarrantyClaimPartItem
            {
                OrgId = orgId, ClaimId = claim.Id, PartCode = "39210-2E500", PartName = "Cảm biến Oxy Tucson",
                Quantity = 1m, Price = 1800000m, Factor = 1m, Vat = 10m, WarrantyStatus = "ACCE",
                ExpenseType = "BH", ApprovedDate = now.AddDays(-2), ApprovedBy = "htc-admin"
            });
            db.WarrantyClaimServiceItems.Add(new WarrantyClaimServiceItem
            {
                OrgId = orgId, ClaimId = claim.Id, SerID = "SER-W5-01", SerCode = "BH-O2",
                SerName = "Thay thế cảm biến Oxy", ROWSerType = "CVC", Factor = 1m, Price = 400000m,
                VAT = 10m, StdManHour = 1.0m, WarrantyStatus = "ACCE", ExpenseType = "BH",
                ApprovedDate = now.AddDays(-2), ApprovedBy = "htc-admin"
            });
            db.WarrantyAttachments.AddRange(
                new WarrantyAttachment { OrgId = orgId, ServiceWarrantyClaimId = claim.Id, FileName = "truoc_thao_01.jpg", FileNote = "ImageNatural" },
                new WarrantyAttachment { OrgId = orgId, ServiceWarrantyClaimId = claim.Id, FileName = "sau_thao_01.jpg", FileNote = "ImageCause" }
            );
        }

        if (!db.RepairOrders.Any(r => r.OrgId == orgId && r.RONo == "RO-W5-001"))
        {
            db.RepairOrders.Add(new RepairOrder
            {
                OrgId = orgId, RONo = "RO-W5-001", DealerCode = "VN001", LicensePlate = "30A-55501",
                Vin = "RLUW5000000000001", CarID = "CAR-W5-01", CusID = "CUS-W5-01", CusName = "Nguyễn Văn Minh",
                CusMobile = "0912345678", CheckInDate = now.AddDays(-4), FinishedDate = now.AddDays(-3),
                ActualDeliveryDate = now.AddDays(-3), Km = "15200", Status = "FNS",
                CusRequest = "Đèn check engine sáng", EngineNo = "G4NAW501", TradeMarkCode = "HYUNDAI",
                AdvisoryCode = "CVDV-01"
            });
        }

        if (!db.CtmRangeAgeMsts.Any(a => a.OrgId == orgId && a.RangeAgeCode == "AGE_25_35"))
        {
            db.CtmRangeAgeMsts.AddRange(
                new CtmRangeAgeMst { OrgId = orgId, RangeAgeCode = "AGE_25_35", RangeAgeName = "25 - 35 tuổi", FlagActive = "1" },
                new CtmRangeAgeMst { OrgId = orgId, RangeAgeCode = "AGE_36_45", RangeAgeName = "36 - 45 tuổi", FlagActive = "1" }
            );
        }

        if (!db.CarModelStds.Any(m => m.OrgId == orgId && m.ModelCode == "TUCSON"))
        {
            db.CarModelStds.AddRange(
                new CarModelStd { OrgId = orgId, ModelCode = "TUCSON", ModelName = "Hyundai Tucson", FlagActive = "1" },
                new CarModelStd { OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent", FlagActive = "1" }
            );
        }

        if (!db.CtmVisits.Any(v => v.OrgId == orgId && v.CusVisitCode == "CTMV-W5-001"))
        {
            db.CtmVisits.AddRange(
                new CtmVisit
                {
                    OrgId = orgId, CusVisitCode = "CTMV-W5-001", DealerCode = "VN001",
                    Gender = "0", RangeAge = "AGE_25_35", ModelCode = "TUCSON", FlagActive = "1",
                    VisitDTime = now.AddDays(-2), CreatedBy = "system", CreatedAt = now.AddDays(-2)
                },
                new CtmVisit
                {
                    OrgId = orgId, CusVisitCode = "CTMV-W5-002", DealerCode = "VN002",
                    Gender = "1", RangeAge = "AGE_36_45", ModelCode = "ACCENT", FlagActive = "1",
                    VisitDTime = now.AddDays(-1), CreatedBy = "system", CreatedAt = now.AddDays(-1)
                }
            );
        }

        if (!db.ServiceParts.Any(p => p.OrgId == orgId && p.PartCode == "OIL-5W30-01"))
        {
            db.ServiceParts.AddRange(
                new ServicePart
                {
                    OrgId = orgId, PartCode = "OIL-5W30-01", PartName = "Dầu động cơ 5W-30",
                    EngName = "Engine Oil 5W-30", Unit = "Lít", Price = 220000m, Cost = 150000m,
                    FlagActive = "1", CreatedDate = now.AddDays(-30), CreatedBy = "system"
                },
                new ServicePart
                {
                    OrgId = orgId, PartCode = "FILTER-OIL-01", PartName = "Lọc dầu động cơ",
                    EngName = "Oil Filter", Unit = "Cái", Price = 180000m, Cost = 110000m,
                    FlagActive = "1", CreatedDate = now.AddDays(-30), CreatedBy = "system"
                },
                new ServicePart
                {
                    OrgId = orgId, PartCode = "CLOTH-W5-01", PartName = "Khăn lau chuyên dụng",
                    EngName = "Microfiber Cloth", Unit = "Cái", Price = 35000m, Cost = 18000m,
                    FlagActive = "1", CreatedDate = now.AddDays(-30), CreatedBy = "system"
                }
            );
        }

        if (!db.MtnTpParts.Any(m => m.OrgId == orgId && m.MtnTp == "DINHKY" && m.ModelCode == "TUCSON" && m.PartCode == "OIL-5W30-01"))
        {
            db.MtnTpParts.AddRange(
                new MtnTpPart { OrgId = orgId, MtnTp = "DINHKY", ModelCode = "TUCSON", PartCode = "OIL-5W30-01", Qty = 4m, FlagActive = "1", LogLUDateTime = now, LogLUBy = "system" },
                new MtnTpPart { OrgId = orgId, MtnTp = "DINHKY", ModelCode = "TUCSON", PartCode = "FILTER-OIL-01", Qty = 1m, FlagActive = "1", LogLUDateTime = now, LogLUBy = "system" },
                new MtnTpPart { OrgId = orgId, MtnTp = "DINHKY", ModelCode = "ACCENT", PartCode = "OIL-5W30-01", Qty = 3.5m, FlagActive = "1", LogLUDateTime = now, LogLUBy = "system" },
                new MtnTpPart { OrgId = orgId, MtnTp = "DINHKY", ModelCode = "ACCENT", PartCode = "CLOTH-W5-01", Qty = 2m, FlagActive = "1", LogLUDateTime = now, LogLUBy = "system" }
            );
        }

        if (!db.StoFMaintains.Any(s => s.OrgId == orgId && s.SfMtnNo == "SFM-W5-APPR-01"))
        {
            var apprSlip = new StoFMaintain
            {
                OrgId = orgId, SfMtnNo = "SFM-W5-APPR-01", MtnType = "DINHKY",
                Status = "Done", MtnStatus = "A", MtnEvalStatus = "P", QtyVIN = 2,
                CreateDateTime = now.AddDays(-2), CreateBy = "system",
                LUDateTime = now.AddDays(-1), LUBy = "system",
                ApproveDateTime = now.AddDays(-1), ApproveBy = "system",
                Remark = "Phiếu bảo dưỡng định kỳ đã duyệt (mẫu in xuất vật tư)",
                LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
            };
            db.StoFMaintains.Add(apprSlip);
            db.SaveChanges();

            db.StoFMaintainMains.AddRange(
                new StoFMaintainMain
                {
                    OrgId = orgId, StoFMaintainId = apprSlip.Id, SfMtnNo = "SFM-W5-APPR-01",
                    VIN = "RLUW5000000000001", MtnTp = "DINHKY", ModelCode = "TUCSON",
                    UserCodeMtn = "KTV01", StorageCodeInit = "HTMV", StorageCodeCurrent = "HTMV",
                    MtnStatusMain = "A", MtnExtStatusMain = "NG", LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
                },
                new StoFMaintainMain
                {
                    OrgId = orgId, StoFMaintainId = apprSlip.Id, SfMtnNo = "SFM-W5-APPR-01",
                    VIN = "RLUW5000000000002", MtnTp = "DINHKY", ModelCode = "ACCENT",
                    UserCodeMtn = "KTV02", StorageCodeInit = "HTMV", StorageCodeCurrent = "HTMV",
                    MtnStatusMain = "A", MtnExtStatusMain = "NG", LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
                }
            );
            db.StoFMaintainMixes.Add(new StoFMaintainMix
            {
                OrgId = orgId, SF_MtnNo = "SFM-W5-APPR-01", VIN = "RLUW5000000000001",
                MtnTp = "DINHKY", ModelCode = "TUCSON", MtnTkCode = "DK01", MtnTkItemCode = "TIRE_CHK",
                MtnVal = "OK", MtnStatusMix = "A", LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
            });
        }

        if (!db.StoFMaintains.Any(s => s.OrgId == orgId && s.SfMtnNo == "SFM-W5-PEND-01"))
        {
            var pendSlip = new StoFMaintain
            {
                OrgId = orgId, SfMtnNo = "SFM-W5-PEND-01", MtnType = "DINHKY",
                Status = "Draft", MtnStatus = "P", MtnEvalStatus = "P", QtyVIN = 1,
                CreateDateTime = now.AddDays(-1), CreateBy = "system",
                Remark = "Phiếu chờ duyệt", LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
            };
            db.StoFMaintains.Add(pendSlip);
            db.SaveChanges();

            db.StoFMaintainMains.Add(new StoFMaintainMain
            {
                OrgId = orgId, StoFMaintainId = pendSlip.Id, SfMtnNo = "SFM-W5-PEND-01",
                VIN = "RLUW5000000000001", MtnTp = "DINHKY", ModelCode = "TUCSON",
                UserCodeMtn = "KTV01", StorageCodeInit = "HTMV", StorageCodeCurrent = "HTMV",
                MtnStatusMain = "P", MtnExtStatusMain = "NG", LogLUDateTime = now.AddDays(-1), LogLUBy = "system"
            });
        }

        db.SaveChanges();
    }

    public static void MapWarrantyWave5Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureWave5SchemaAndSeed(app);

        // =========================================================================
        // FrmHTCSearchWarrantyRegistrationDate — Tra cứu Ngày Đăng ký Bảo hành
        // =========================================================================
        app.MapGet("/api/warranty/search-warranty-registration-date", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? plateNo, string? frameNo,
            string? isHyundai, string? fullHistory, int? page, int? pageSize) =>
        {
            var isFull = !string.IsNullOrWhiteSpace(fullHistory)
                && (fullHistory == "1" || fullHistory.Equals("true", StringComparison.OrdinalIgnoreCase));
            var curPage = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 30, 1, 200);

            var q = db.ServiceCars.AsNoTracking().Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var p = LikePat(plateNo);
                q = q.Where(c => c.PlateNo != null && EF.Functions.Like(c.PlateNo, p, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var f = LikePat(frameNo);
                q = q.Where(c => EF.Functions.Like(c.FrameNo, f, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(isHyundai) && (isHyundai == "1" || isHyundai.Equals("true", StringComparison.OrdinalIgnoreCase) || isHyundai.Equals("Hyundai", StringComparison.OrdinalIgnoreCase)))
            {
                q = q.Where(c => c.TradeMark == null || c.TradeMark == "" || c.TradeMark.ToUpper() == "HYUNDAI");
            }

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(c => c.WarrantyRegistrationDate ?? c.CreatedAt)
                .Skip((curPage - 1) * size).Take(size).AsNoTracking().ToListAsync();

            var dealerMap = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = rows.Select(c => new
            {
                dealerCode = c.DealerCode ?? "",
                dealer_Name = !string.IsNullOrWhiteSpace(c.DealerCode) ? dealerMap.GetValueOrDefault(c.DealerCode!, "") : "",
                plateNo = c.PlateNo ?? "",
                tradeMarkCode = string.IsNullOrWhiteSpace(c.TradeMark) ? "Hyundai" : c.TradeMark,
                modelName = c.ModelCode ?? "",
                frameNo = c.FrameNo,
                engineNo = c.EngineNo ?? "",
                productYear = c.ProductYear,
                colorCode = c.ColorCode ?? "",
                warrantyRegistrationDate = c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                dateBuyCar = c.DateBuyCar ?? "",
                logLUDateTime = (c.LogLUDateTime ?? c.CreatedDate ?? c.CreatedAt).ToString("yyyy-MM-dd HH:mm")
            }).ToList();

            return Results.Ok(new
            {
                fullHistory = isFull,
                total,
                page = curPage,
                pageSize = size,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)size)),
                count = items.Count,
                items
            });
        }).RequireAuthorization();

        // =========================================================================
        // API v1 chuẩn cho FrmHTCSearchWarrantyRegistrationDate & FrmUpdateGrtDate
        // =========================================================================
        static IQueryable<ServiceCar> BuildWarrantyRegDateQuery(
            AppDbContext db, Guid orgId,
            string? vin, string? frameNo, string? plateNo, string? dealerCode,
            string? fromDate, string? toDate, string? isHyundai)
        {
            var q = db.ServiceCars.AsNoTracking().Where(c => c.OrgId == orgId);
            var effectiveVin = !string.IsNullOrWhiteSpace(vin) ? vin : frameNo;
            if (!string.IsNullOrWhiteSpace(effectiveVin))
            {
                var f = LikePat(effectiveVin);
                q = q.Where(c => EF.Functions.Like(c.FrameNo, f, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var p = LikePat(plateNo);
                q = q.Where(c => c.PlateNo != null && EF.Functions.Like(c.PlateNo, p, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = dealerCode.Trim().ToUpperInvariant();
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(fromDate)
                && DateTime.TryParse(fromDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var fromDt))
            {
                var start = fromDt.Date;
                q = q.Where(c => c.WarrantyRegistrationDate != null && c.WarrantyRegistrationDate >= start);
            }
            if (!string.IsNullOrWhiteSpace(toDate)
                && DateTime.TryParse(toDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var toDt))
            {
                var endExclusive = toDt.Date.AddDays(1);
                q = q.Where(c => c.WarrantyRegistrationDate != null && c.WarrantyRegistrationDate < endExclusive);
            }
            if (!string.IsNullOrWhiteSpace(isHyundai) && (isHyundai == "1" || isHyundai.Equals("true", StringComparison.OrdinalIgnoreCase) || isHyundai.Equals("Hyundai", StringComparison.OrdinalIgnoreCase)))
            {
                q = q.Where(c => c.TradeMark == null || c.TradeMark == "" || c.TradeMark.ToUpper() == "HYUNDAI");
            }
            return q;
        }

        var v1War = app.MapGroup("/api/v1/warranty").RequireAuthorization();

        v1War.MapGet("/registration-date-search", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? frameNo, string? plateNo, string? dealerCode,
            string? fromDate, string? toDate, string? isHyundai, int? page, int? pageSize) =>
        {
            var curPage = Math.Max(1, page ?? 1);
            var size = Math.Clamp(pageSize ?? 25, 1, 200);
            var q = BuildWarrantyRegDateQuery(db, t.OrgId, vin, frameNo, plateNo, dealerCode, fromDate, toDate, isHyundai);

            var total = await q.CountAsync();
            var rows = await q.OrderByDescending(c => c.WarrantyRegistrationDate ?? c.CreatedAt)
                .Skip((curPage - 1) * size).Take(size).AsNoTracking().ToListAsync();

            var dealerMap = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName ?? "", StringComparer.OrdinalIgnoreCase);

            var items = rows.Select(c =>
            {
                var dName = !string.IsNullOrWhiteSpace(c.DealerCode) ? dealerMap.GetValueOrDefault(c.DealerCode!, "") : "";
                return new
                {
                    id = c.Id,
                    vin = c.FrameNo,
                    frameNo = c.FrameNo,
                    plateNo = c.PlateNo ?? "",
                    dealerCode = c.DealerCode ?? "",
                    dealerName = dName,
                    dealer_Name = dName,
                    tradeMarkCode = string.IsNullOrWhiteSpace(c.TradeMark) ? "Hyundai" : c.TradeMark,
                    modelCode = c.ModelCode ?? "",
                    modelName = c.ModelCode ?? "",
                    engineNo = c.EngineNo ?? "",
                    productYear = c.ProductYear,
                    colorCode = c.ColorCode ?? "",
                    warrantyRegistrationDate = c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                    dateBuyCar = c.DateBuyCar ?? "",
                    logLUDateTime = (c.LogLUDateTime ?? c.CreatedDate ?? c.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    logLUBy = c.LogLUBy ?? c.CreatedBy ?? ""
                };
            }).ToList();

            return Results.Ok(new
            {
                screen = "FrmHTCSearchWarrantyRegistrationDate",
                total,
                page = curPage,
                pageSize = size,
                totalPages = Math.Max(1, (int)Math.Ceiling(total / (double)size)),
                count = items.Count,
                items
            });
        });

        v1War.MapPost("/registration-date-update", async (
            WarrantyRegistrationDateUpdateDto dto,
            AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var vinKey = (!string.IsNullOrWhiteSpace(dto.Vin) ? dto.Vin : dto.FrameNo)?.Trim();
            if (string.IsNullOrWhiteSpace(vinKey) && string.IsNullOrWhiteSpace(dto.PlateNo))
                return Results.BadRequest(new { error = "Vui lòng nhập Số khung (VIN) hoặc Biển số xe." });

            if (string.IsNullOrWhiteSpace(dto.WarrantyRegistrationDate)
                || !DateTime.TryParse(dto.WarrantyRegistrationDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var newRegDate))
            {
                return Results.BadRequest(new { error = "Ngày đăng ký bảo hành không hợp lệ (định dạng yyyy-MM-dd)." });
            }

            ServiceCar? car = null;
            if (!string.IsNullOrWhiteSpace(vinKey))
            {
                var upperVin = vinKey.ToUpperInvariant();
                car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo.ToUpper() == upperVin);
            }
            if (car is null && !string.IsNullOrWhiteSpace(dto.PlateNo))
            {
                var upperPlate = dto.PlateNo.Trim().ToUpperInvariant();
                car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.PlateNo != null && c.PlateNo.ToUpper() == upperPlate);
            }
            if (car is null)
                return Results.NotFound(new { error = $"Không tìm thấy xe có VIN '{vinKey ?? dto.PlateNo}' trong hệ thống bảo hành." });

            var prevDate = car.WarrantyRegistrationDate?.ToString("yyyy-MM-dd");
            var actor = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            car.WarrantyRegistrationDate = newRegDate.Date;
            if (!string.IsNullOrWhiteSpace(dto.DateBuyCar))
                car.DateBuyCar = dto.DateBuyCar.Trim();
            if (!string.IsNullOrWhiteSpace(dto.DealerCode))
                car.DealerCode = dto.DealerCode.Trim().ToUpperInvariant();
            car.LogLUDateTime = DateTime.UtcNow;
            car.LogLUBy = actor;

            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                ok = true,
                screen = "FrmUpdateGrtDate",
                id = car.Id,
                vin = car.FrameNo,
                frameNo = car.FrameNo,
                plateNo = car.PlateNo ?? "",
                dealerCode = car.DealerCode ?? "",
                previousWarrantyRegistrationDate = prevDate,
                warrantyRegistrationDate = car.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                dateBuyCar = car.DateBuyCar ?? "",
                updatedBy = actor,
                updatedAt = car.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm"),
                reason = dto.Reason?.Trim() ?? ""
            });
        });

        v1War.MapGet("/registration-date-export.xlsx", async (
            AppDbContext db, ITenantContext t,
            string? vin, string? frameNo, string? plateNo, string? dealerCode,
            string? fromDate, string? toDate, string? isHyundai) =>
        {
            var q = BuildWarrantyRegDateQuery(db, t.OrgId, vin, frameNo, plateNo, dealerCode, fromDate, toDate, isHyundai);
            var rows = await q.OrderByDescending(c => c.WarrantyRegistrationDate ?? c.CreatedAt)
                .Take(5000).AsNoTracking().ToListAsync();

            var dealerMap = (await db.Dealers.AsNoTracking().Where(d => d.OrgId == t.OrgId).ToListAsync())
                .GroupBy(d => d.DealerCode, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DealerName ?? "", StringComparer.OrdinalIgnoreCase);

            var columns = new List<string>
            {
                "STT", "Mã Đại lý", "Tên Đại lý", "Biển số", "Thương hiệu", "Model",
                "Số khung (VIN)", "Số máy", "Năm SX", "Mã màu",
                "Ngày ĐK Bảo hành", "Ngày mua xe", "Cập nhật gần nhất"
            };
            var tableRows = rows.Select((c, idx) => new List<JsonElement>
            {
                JsonSerializer.SerializeToElement(idx + 1),
                JsonSerializer.SerializeToElement(c.DealerCode ?? ""),
                JsonSerializer.SerializeToElement(!string.IsNullOrWhiteSpace(c.DealerCode) ? dealerMap.GetValueOrDefault(c.DealerCode!, "") : ""),
                JsonSerializer.SerializeToElement(c.PlateNo ?? ""),
                JsonSerializer.SerializeToElement(string.IsNullOrWhiteSpace(c.TradeMark) ? "Hyundai" : c.TradeMark),
                JsonSerializer.SerializeToElement(c.ModelCode ?? ""),
                JsonSerializer.SerializeToElement(c.FrameNo),
                JsonSerializer.SerializeToElement(c.EngineNo ?? ""),
                JsonSerializer.SerializeToElement(c.ProductYear?.ToString() ?? ""),
                JsonSerializer.SerializeToElement(c.ColorCode ?? ""),
                JsonSerializer.SerializeToElement(c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd") ?? ""),
                JsonSerializer.SerializeToElement(c.DateBuyCar ?? ""),
                JsonSerializer.SerializeToElement((c.LogLUDateTime ?? c.CreatedDate ?? c.CreatedAt).ToString("yyyy-MM-dd HH:mm"))
            }).ToList();

            var req = new TableExportRequest(
                "Tra cứu & Cập nhật Ngày đăng ký Bảo hành (FrmHTCSearchWarrantyRegistrationDate)",
                $"Tổng số {rows.Count} xe",
                "NgayDKBaoHanh",
                columns,
                tableRows,
                Landscape: true);

            var bytes = HtcExportService.BuildTableXlsx(req);
            var fileName = $"TraCuu_NgayDangKyBaoHanh_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return Results.File(bytes, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", fileName);
        });

        var war = app.MapGroup("/api/war").RequireAuthorization();

        // =========================================================================
        // MÀN 43: FrmEmail_ConfigCreate.cs (2021.1.TCMotor) — Cấu hình SMTP Email đại lý
        // =========================================================================
        war.MapGet("/email-config/list", async (AppDbContext db, ITenantContext t, string? dealerCode) =>
        {
            var q = db.EmailServerConfigs.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(x => x.DealerCode == dc);
            }

            var list = await q.OrderByDescending(x => x.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = list.Count,
                items = list.Select(x => new
                {
                    x.Id,
                    x.IdConfig,
                    x.DealerCode,
                    x.MailServerAddress,
                    x.MailServerUser,
                    hasPassword = !string.IsNullOrEmpty(x.MailServerPassword),
                    mailServerPasswordMasked = string.IsNullOrEmpty(x.MailServerPassword) ? "" : "********",
                    x.Port,
                    x.TimeOut,
                    enableSSL = string.Equals(x.EnableSSL, "True", StringComparison.OrdinalIgnoreCase),
                    enableSSLText = x.EnableSSL ?? "False",
                    createdAt = x.CreatedAt.ToString("yyyy-MM-dd HH:mm")
                })
            });
        });

        war.MapGet("/email-config/{idConfig}", async (string idConfig, AppDbContext db, ITenantContext t) =>
        {
            var id = idConfig.Trim();
            var cfg = await db.EmailServerConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.IdConfig == id);
            if (cfg is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_Config_Get", error = $"Không tìm thấy cấu hình Email '{id}'." });

            return Results.Ok(new
            {
                cfg.Id,
                cfg.IdConfig,
                cfg.DealerCode,
                cfg.MailServerAddress,
                cfg.MailServerUser,
                hasPassword = !string.IsNullOrEmpty(cfg.MailServerPassword),
                mailServerPasswordMasked = string.IsNullOrEmpty(cfg.MailServerPassword) ? "" : "********",
                cfg.Port,
                cfg.TimeOut,
                enableSSL = string.Equals(cfg.EnableSSL, "True", StringComparison.OrdinalIgnoreCase),
                enableSSLText = cfg.EnableSSL ?? "False"
            });
        });

        war.MapPost("/email-config", async (WarEmailServerConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.MailServerAddress))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = "Chưa nhập Địa chỉ mail server." });
            if (string.IsNullOrWhiteSpace(dto.TimeOut) || !int.TryParse(dto.TimeOut.Trim(), out var timeout) || timeout <= 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = "TimeOut phải là số nguyên dương." });
            if (string.IsNullOrWhiteSpace(dto.Port) || !int.TryParse(dto.Port.Trim(), out var port) || port < 1 || port > 65535)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = "Port phải là số nguyên từ 1 đến 65535." });
            if (string.IsNullOrWhiteSpace(dto.MailServerUser))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = "Chưa nhập User." });
            if (string.IsNullOrWhiteSpace(dto.MailServerPassword))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = "Chưa nhập Mật khẩu." });

            var idCfg = string.IsNullOrWhiteSpace(dto.IdConfig)
                ? $"ECFG{DateTime.Now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}"
                : dto.IdConfig.Trim();
            if (await db.EmailServerConfigs.AnyAsync(x => x.OrgId == t.OrgId && x.IdConfig == idCfg))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Create", error = $"Mã cấu hình '{idCfg}' đã tồn tại." });

            var entity = new EmailServerConfig
            {
                OrgId = t.OrgId,
                IdConfig = idCfg,
                DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? "" : Norm(dto.DealerCode),
                MailServerAddress = dto.MailServerAddress.Trim(),
                MailServerUser = dto.MailServerUser.Trim(),
                MailServerPassword = dto.MailServerPassword.Trim(),
                Port = port.ToString(),
                TimeOut = timeout.ToString(),
                EnableSSL = (dto.EnableSSL ?? false) ? "True" : "False",
                CreatedAt = DateTime.Now
            };
            db.EmailServerConfigs.Add(entity);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                entity.Id,
                entity.IdConfig,
                entity.DealerCode,
                entity.MailServerAddress,
                entity.MailServerUser,
                hasPassword = true,
                mailServerPasswordMasked = "********",
                entity.Port,
                entity.TimeOut,
                enableSSL = entity.EnableSSL == "True"
            });
        });

        war.MapPut("/email-config/{idConfig}", async (string idConfig, WarEmailServerConfigDto dto, AppDbContext db, ITenantContext t) =>
        {
            var id = idConfig.Trim();
            var cfg = await db.EmailServerConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.IdConfig == id);
            if (cfg is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_Config_Get", error = $"Không tìm thấy cấu hình Email '{id}'." });

            if (dto.MailServerAddress is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.MailServerAddress))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Update", error = "Địa chỉ mail server không được trống." });
                cfg.MailServerAddress = dto.MailServerAddress.Trim();
            }
            if (dto.MailServerUser is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.MailServerUser))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Update", error = "User không được trống." });
                cfg.MailServerUser = dto.MailServerUser.Trim();
            }
            if (dto.TimeOut is not null)
            {
                if (!int.TryParse(dto.TimeOut.Trim(), out var timeout) || timeout <= 0)
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Update", error = "TimeOut phải là số nguyên dương." });
                cfg.TimeOut = timeout.ToString();
            }
            if (dto.Port is not null)
            {
                if (!int.TryParse(dto.Port.Trim(), out var port) || port < 1 || port > 65535)
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_Config_Update", error = "Port phải là số nguyên từ 1 đến 65535." });
                cfg.Port = port.ToString();
            }
            // Partial PUT chống wipe mật khẩu nếu gửi rỗng hoặc chuỗi mask
            if (!string.IsNullOrWhiteSpace(dto.MailServerPassword) && dto.MailServerPassword.Trim() != "********")
                cfg.MailServerPassword = dto.MailServerPassword.Trim();
            if (dto.DealerCode is not null)
                cfg.DealerCode = Norm(dto.DealerCode);
            if (dto.EnableSSL.HasValue)
                cfg.EnableSSL = dto.EnableSSL.Value ? "True" : "False";

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                cfg.Id,
                cfg.IdConfig,
                cfg.DealerCode,
                cfg.MailServerAddress,
                cfg.MailServerUser,
                hasPassword = !string.IsNullOrEmpty(cfg.MailServerPassword),
                mailServerPasswordMasked = string.IsNullOrEmpty(cfg.MailServerPassword) ? "" : "********",
                cfg.Port,
                cfg.TimeOut,
                enableSSL = cfg.EnableSSL == "True"
            });
        });

        war.MapDelete("/email-config/{idConfig}", async (string idConfig, AppDbContext db, ITenantContext t) =>
        {
            var id = idConfig.Trim();
            var cfg = await db.EmailServerConfigs.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.IdConfig == id);
            if (cfg is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_Config_Delete", error = $"Không tìm thấy cấu hình Email '{id}'." });
            db.EmailServerConfigs.Remove(cfg);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        });

        // =========================================================================
        // MÀN 44: FrmEmail_CustomerList.cs (2021.1.TCMotor) — Chọn danh sách KH gửi Email
        // =========================================================================
        war.MapGet("/email-customer-list/search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? dealerCode, string? hasEmail,
            int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 1000)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCar_Get", error = "Tham số phân trang không hợp lệ (page >= 1, pageSize 1..1000)." });

            var baseQ = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                        join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                            on c.CusCode equals car.CusID into gj
                        from car in gj.DefaultIfEmpty()
                        select new { c, car };

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                baseQ = baseQ.Where(x => x.c.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var pat = LikePat(cusName);
                baseQ = baseQ.Where(x => EF.Functions.Like(x.c.CusName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pat = LikePat(plateNo);
                baseQ = baseQ.Where(x => x.car != null && x.car.PlateNo != null && EF.Functions.Like(x.car.PlateNo, pat, "\\"));
            }
            if (hasEmail == "1")
                baseQ = baseQ.Where(x => x.c.Email != null && x.c.Email != "");
            else if (hasEmail == "0")
                baseQ = baseQ.Where(x => x.c.Email == null || x.c.Email == "");

            var totalCount = await baseQ.CountAsync();
            var pageCount = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
            var rows = await baseQ
                .OrderByDescending(x => x.c.Id)
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .AsNoTracking().ToListAsync();

            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelMap = models.GroupBy(m => Norm(m.ModelCode)).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key);

            return Results.Ok(new
            {
                page,
                pageSize,
                totalCount,
                pageCount,
                items = rows.Select(x => new
                {
                    cusId = x.c.CusCode,
                    cusName = x.c.CusName,
                    dob = x.c.DOB?.ToString("yyyy-MM-dd") ?? "",
                    address = x.c.Address ?? "",
                    mobile = x.c.Mobile ?? "",
                    email = x.c.Email ?? "",
                    dealerCode = x.c.DealerCode ?? "",
                    carId = x.car?.CarID ?? "",
                    plateNo = x.car?.PlateNo ?? "",
                    tradeMarkCode = x.car?.TradeMark ?? "",
                    modelCode = x.car?.ModelCode ?? "",
                    modelName = x.car?.ModelCode is not null && modelMap.TryGetValue(Norm(x.car.ModelCode), out var mn) ? mn : (x.car?.ModelCode ?? "")
                })
            });
        });

        war.MapPost("/email-customer-list/queue", async (
            WarEmailCustomerQueueDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (dto.Customers is null || dto.Customers.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_SendEmailCreate", error = "Chưa chọn khách hàng." });
            if (string.IsNullOrWhiteSpace(dto.Subject))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_SendEmailCreate", error = "Chưa nhập tiêu đề Email." });
            if (string.IsNullOrWhiteSpace(dto.Body))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_SendEmailCreate", error = "Chưa nhập nội dung Email." });

            var emailType = string.IsNullOrWhiteSpace(dto.EmailType) ? "1" : dto.EmailType.Trim();
            if (!EmailTypeTexts.ContainsKey(emailType))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_SendEmailCreate", error = "Loại Email không hợp lệ (0..7)." });

            var now = DateTime.Now;
            var who = Who(user);
            var batchNo = string.IsNullOrWhiteSpace(dto.BatchNo)
                ? $"EM{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}"
                : dto.BatchNo.Trim();
            var dealer = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : Norm(dto.DealerCode);

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                db.EmailBatches.Add(new EmailBatch
                {
                    OrgId = t.OrgId,
                    BatchNo = batchNo,
                    DealerCode = dealer,
                    EffectDate = dto.EffectDate ?? now,
                    SendBy = who,
                    BatchStatus = "P",
                    LogLUDateTime = now,
                    LogLUBy = who,
                    CreatedAt = now
                });

                int queued = 0, invalid = 0;
                foreach (var c in dto.Customers)
                {
                    var mail = (c.Email ?? "").Trim();
                    var isValid = EmailSimpleRegex.IsMatch(mail);
                    if (!isValid) invalid++;
                    else queued++;

                    var bodyResolved = dto.Body.Trim()
                        .Replace("{@FullName}", c.CusName ?? "")
                        .Replace("{@PlateNo}", c.PlateNo ?? "");
                    var subjResolved = dto.Subject.Trim()
                        .Replace("{@FullName}", c.CusName ?? "")
                        .Replace("{@PlateNo}", c.PlateNo ?? "");

                    db.EmailSends.Add(new EmailSend
                    {
                        OrgId = t.OrgId,
                        BatchNo = batchNo,
                        Email = mail,
                        EmailType = emailType,
                        Subject = subjResolved,
                        Body = bodyResolved,
                        Status = "0", // Flag.Inactive = chờ gửi
                        InvalidEmail = !isValid,
                        CusId = c.CusId?.Trim(),
                        IsAuto = dto.IsAuto == "1" ? "1" : "0",
                        DealerCode = dealer,
                        UserName = who,
                        Note = isValid ? "Đã xếp hàng chờ gửi" : "Email không hợp lệ",
                        SendDate = dto.EffectDate ?? now
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { batchNo, queued, invalid, total = dto.Customers.Count });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_SendEmailCreate", error = "Lỗi lưu hàng đợi gửi Email." });
            }
        });

        // =========================================================================
        // MÀN 45: FrmEmail_ReportAutoSend.cs (2021.1.TCMotor) — Báo cáo gửi Email tự động
        // =========================================================================
        war.MapGet("/email-report-autosend", async (
            AppDbContext db, ITenantContext t,
            DateTime? fromDate, DateTime? toDate, string? dealerCode, string? typeEmail, string? sendMode, string? status, string? cusName) =>
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_RptEmail", error = "Ngày xem báo cáo không hợp lệ" });

            var q = db.EmailSends.Where(e => e.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(e => e.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(typeEmail))
            {
                var te = typeEmail.Trim();
                q = q.Where(e => e.EmailType == te);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = status.Trim();
                q = q.Where(e => e.Status == st);
            }
            if (fromDate.HasValue)
                q = q.Where(e => e.SendDate >= fromDate.Value.Date);
            if (toDate.HasValue)
                q = q.Where(e => e.SendDate < toDate.Value.Date.AddDays(1));

            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var pat = LikePat(cusName);
                var matchedCusIds = await db.ServiceCustomers
                    .Where(c => c.OrgId == t.OrgId && EF.Functions.Like(c.CusName, pat, "\\"))
                    .Select(c => c.CusCode)
                    .ToListAsync();
                q = q.Where(e => (e.CusId != null && matchedCusIds.Contains(e.CusId)) || EF.Functions.Like(e.Email, pat, "\\"));
            }

            if (!string.IsNullOrWhiteSpace(sendMode))
            {
                var sm = sendMode.Trim();
                var matchedTypes = await db.EmailConfigSendAutos
                    .Where(a => a.OrgId == t.OrgId && a.SendMode == sm && a.TypeEmail != null)
                    .Select(a => a.TypeEmail!)
                    .Distinct()
                    .ToListAsync();
                q = q.Where(e => e.EmailType != null && matchedTypes.Contains(e.EmailType));
            }

            var sends = await q.OrderByDescending(e => e.SendDate).Take(500).AsNoTracking().ToListAsync();
            var cusIds = sends.Where(s => !string.IsNullOrWhiteSpace(s.CusId)).Select(s => s.CusId!).Distinct().ToList();
            var cusMap = cusIds.Count == 0
                ? new Dictionary<string, string>()
                : (await db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && cusIds.Contains(c.CusCode))
                    .Select(c => new { c.CusCode, c.CusName }).ToListAsync())
                    .GroupBy(c => c.CusCode).ToDictionary(g => g.Key, g => g.First().CusName);

            var cfgs = await db.EmailConfigSendAutos.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var cfgByKey = cfgs
                .GroupBy(a => $"{Norm(a.DealerCode)}|{a.TypeEmail ?? ""}")
                .ToDictionary(g => g.Key, g => g.First());

            var items = sends.Select(s =>
            {
                cfgByKey.TryGetValue($"{Norm(s.DealerCode)}|{s.EmailType ?? ""}", out var cfg);
                var sm = cfg?.SendMode ?? "";
                var te = s.EmailType ?? "";
                return new
                {
                    s.Id,
                    s.BatchNo,
                    dealerCode = s.DealerCode ?? "",
                    autoDay = cfg?.AutoDay ?? "",
                    autoTime = cfg?.AutoTime ?? "",
                    sendMode = sm,
                    sendModeName = EmailSendModeTexts.GetValueOrDefault(sm, sm),
                    typeEmail = te,
                    typeEmailName = EmailTypeTexts.GetValueOrDefault(te, ""),
                    cusId = s.CusId ?? "",
                    cusName = s.CusId is not null && cusMap.TryGetValue(s.CusId, out var cn) ? cn : s.Email,
                    toAddress = s.Email,
                    s.Subject,
                    s.Status,
                    statusName = EmailSendStatusTexts.GetValueOrDefault(s.Status, ""),
                    s.IsAuto,
                    s.Note,
                    s.UserName,
                    sendDate = s.SendDate.ToString("yyyy-MM-dd HH:mm")
                };
            }).ToList();

            return Results.Ok(new
            {
                count = items.Count,
                sentOk = items.Count(x => x.Status == "1"),
                pending = items.Count(x => x.Status == "0"),
                failed = items.Count(x => x.Status == "2"),
                items
            });
        });

        // =========================================================================
        // MÀN 46: FrmEmail_TempEmailList.cs (2021.1.TCMotor) — Danh sách & Quản lý mẫu Email
        // =========================================================================
        war.MapGet("/email-templates/list", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? tempSubject, string? tempTypeEmail, string? isActive) =>
        {
            var q = db.EmailTemplates.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(x => x.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(tempTypeEmail))
            {
                var tt = tempTypeEmail.Trim();
                q = q.Where(x => x.TempTypeEmail == tt);
            }
            if (!string.IsNullOrWhiteSpace(isActive))
            {
                var ia = isActive.Trim();
                q = q.Where(x => x.IsActive == ia);
            }
            if (!string.IsNullOrWhiteSpace(tempSubject))
            {
                var pat = LikePat(tempSubject);
                q = q.Where(x => (x.TempSubject != null && EF.Functions.Like(x.TempSubject, pat, "\\"))
                              || (x.TempName != null && EF.Functions.Like(x.TempName, pat, "\\")));
            }

            var list = await q.OrderByDescending(x => x.UpdatedAt).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = list.Count,
                items = list.Select(x => new
                {
                    x.Id,
                    x.TempIDEmail,
                    x.DealerCode,
                    x.TempTypeEmail,
                    textType = EmailTypeTexts.GetValueOrDefault(x.TempTypeEmail, ""),
                    x.TempName,
                    x.TempSubject,
                    x.TempBody,
                    x.TempFileAttachment,
                    x.IsActive,
                    isActiveName = x.IsActive == "1" ? "Kích hoạt" : "Không kích hoạt",
                    updatedAt = x.UpdatedAt.ToString("yyyy-MM-dd HH:mm")
                })
            });
        });

        war.MapPost("/email-templates", async (WarEmailTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.TempSubject))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Create", error = "Chưa nhập tiêu đề mẫu Email." });
            if (string.IsNullOrWhiteSpace(dto.TempBody))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Create", error = "Chưa nhập nội dung mẫu Email." });

            var type = string.IsNullOrWhiteSpace(dto.TempTypeEmail) ? "1" : dto.TempTypeEmail.Trim();
            if (!EmailTypeTexts.ContainsKey(type))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Create", error = "Loại mẫu Email phải trong 0..7." });

            var now = DateTime.Now;
            var code = string.IsNullOrWhiteSpace(dto.TempIDEmail)
                ? $"ETPL{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}"
                : dto.TempIDEmail.Trim();

            var entity = new EmailTemplate
            {
                OrgId = t.OrgId,
                TempIDEmail = code,
                DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : Norm(dto.DealerCode),
                TempTypeEmail = type,
                TempName = dto.TempName?.Trim(),
                TempSubject = dto.TempSubject.Trim(),
                TempBody = dto.TempBody.Trim(),
                TempFileAttachment = dto.TempFileAttachment?.Trim(),
                IsActive = dto.IsActive == "0" ? "0" : "1",
                CreatedAt = now,
                UpdatedAt = now
            };
            db.EmailTemplates.Add(entity);
            await db.SaveChangesAsync();

            return Results.Ok(new
            {
                entity.Id,
                entity.TempIDEmail,
                entity.DealerCode,
                entity.TempTypeEmail,
                textType = EmailTypeTexts.GetValueOrDefault(entity.TempTypeEmail, ""),
                entity.TempName,
                entity.TempSubject,
                entity.TempBody,
                entity.TempFileAttachment,
                entity.IsActive
            });
        });

        war.MapPut("/email-templates/{id:long}", async (long id, WarEmailTempDto dto, AppDbContext db, ITenantContext t) =>
        {
            var entity = await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_TempEmail_Get", error = $"Không tìm thấy mẫu Email #{id}." });

            if (dto.TempTypeEmail is not null)
            {
                if (!EmailTypeTexts.ContainsKey(dto.TempTypeEmail.Trim()))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Update", error = "Loại mẫu Email phải trong 0..7." });
                entity.TempTypeEmail = dto.TempTypeEmail.Trim();
            }
            if (dto.DealerCode is not null) entity.DealerCode = string.IsNullOrWhiteSpace(dto.DealerCode) ? null : Norm(dto.DealerCode);
            if (dto.TempName is not null) entity.TempName = dto.TempName.Trim();
            if (dto.TempSubject is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.TempSubject))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Update", error = "Tiêu đề mẫu Email không được trống." });
                entity.TempSubject = dto.TempSubject.Trim();
            }
            if (dto.TempBody is not null)
            {
                if (string.IsNullOrWhiteSpace(dto.TempBody))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Email_TempEmail_Update", error = "Nội dung mẫu Email không được trống." });
                entity.TempBody = dto.TempBody.Trim();
            }
            if (dto.TempFileAttachment is not null) entity.TempFileAttachment = dto.TempFileAttachment.Trim();
            if (dto.IsActive is not null) entity.IsActive = dto.IsActive == "0" ? "0" : "1";
            entity.UpdatedAt = DateTime.Now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                entity.Id,
                entity.TempIDEmail,
                entity.DealerCode,
                entity.TempTypeEmail,
                textType = EmailTypeTexts.GetValueOrDefault(entity.TempTypeEmail, ""),
                entity.TempName,
                entity.TempSubject,
                entity.TempBody,
                entity.TempFileAttachment,
                entity.IsActive
            });
        });

        war.MapPost("/email-templates/{id:long}/toggle", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var entity = await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_TempEmail_Cancel", error = $"Không tìm thấy mẫu Email #{id}." });
            entity.IsActive = entity.IsActive == "1" ? "0" : "1";
            entity.UpdatedAt = DateTime.Now;
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.IsActive, isActiveName = entity.IsActive == "1" ? "Kích hoạt" : "Không kích hoạt" });
        });

        war.MapDelete("/email-templates/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var entity = await db.EmailTemplates.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Email_TempEmail_Delete", error = $"Không tìm thấy mẫu Email #{id}." });
            db.EmailTemplates.Remove(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        });

        // =========================================================================
        // MÀN 47 & 48: FrmSendSMSAdvertisement.cs ("QC", max 421, đuôi '.') &
        //              FrmSendSMSOther.cs ("CSKH", max 459)
        // =========================================================================
        war.MapGet("/sms-send/init", async (AppDbContext db, ITenantContext t, string? batchType) =>
        {
            var bt = string.IsNullOrWhiteSpace(batchType) ? "QC" : Norm(batchType);
            var accounts = await db.SmsAccounts.Where(a => a.OrgId == t.OrgId && a.FlagActive == "1").OrderBy(a => a.Id).AsNoTracking().ToListAsync();
            var brands = await db.SmsBrandNames.Where(b => b.OrgId == t.OrgId).OrderBy(b => b.BrandName).AsNoTracking().ToListAsync();
            var templates = await db.SmsTemplates.Where(s => s.OrgId == t.OrgId && s.FlagActive == "1").OrderBy(s => s.Id).AsNoTracking().ToListAsync();
            var now = DateTime.Now;
            var prices = await db.SmsPriceSends
                .Where(p => p.OrgId == t.OrgId && p.EffectDate <= now && (p.BatchType == null || p.BatchType == bt))
                .OrderByDescending(p => p.EffectDate)
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                batchType = bt,
                accounts = accounts.Select(a => new { a.Id, a.AccountCode, a.AccountName, a.Balance, a.OverdraftThreshold }),
                brandNames = brands.Select(b => new { b.Id, b.BrandName, b.AccountCode }),
                templates = templates.Select(s => new { s.Id, s.SmsType, s.SmsName, s.SmsBody, s.DealerCode }),
                defaultUnitPrice = prices.FirstOrDefault()?.UnitPrice ?? (bt == "QC" ? 850m : 550m)
            });
        });

        war.MapPost("/sms-adv/send", async (WarSmsSendBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await CreateSmsBatchAsync(dto, "QC", maxLen: 421, requireTrailingDot: true, db, t, user));

        war.MapPost("/sms-other/send", async (WarSmsSendBatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
            await CreateSmsBatchAsync(dto, "CSKH", maxLen: 459, requireTrailingDot: false, db, t, user));

        // =========================================================================
        // MÀN 49: FrmSMSCustomerSearch.cs (2021.1.TCMotor) — Tìm kiếm khách hàng nhận SMS
        // =========================================================================
        war.MapGet("/sms-customer-search/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var trademarks = await db.ServiceTradeMarks
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.TradeMarkCode)
                .Select(m => new { m.TradeMarkCode, m.TradeMarkName })
                .ToListAsync();
            var models = await db.ServiceModels
                .Where(m => m.OrgId == t.OrgId && m.FlagActive == "1")
                .OrderBy(m => m.ModelName)
                .Select(m => new { m.ModelCode, m.ModelName, m.TradeMarkCode })
                .ToListAsync();
            return Results.Ok(new
            {
                cusTypes = new[] { new { id = "", name = "Tất cả" }, new { id = "1", name = "Khách hàng sau 72h" } },
                trademarks,
                models
            });
        });

        war.MapGet("/sms-customer-search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? address, string? plateNo, string? mobile,
            string? tradeMarkCode, string? modelCode, string? cusType) =>
        {
            var q = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                    join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                        on c.CusCode equals car.CusID into gj
                    from car in gj.DefaultIfEmpty()
                    select new { c, car };

            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var pat = LikePat(cusName);
                q = q.Where(x => EF.Functions.Like(x.c.CusName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(address))
            {
                var pat = LikePat(address);
                q = q.Where(x => x.c.Address != null && EF.Functions.Like(x.c.Address, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(mobile))
            {
                var pat = LikePat(mobile);
                q = q.Where(x => x.c.Mobile != null && EF.Functions.Like(x.c.Mobile, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pat = LikePat(plateNo);
                q = q.Where(x => x.car != null && x.car.PlateNo != null && EF.Functions.Like(x.car.PlateNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(tradeMarkCode))
            {
                var tm = Norm(tradeMarkCode);
                q = q.Where(x => x.car != null && x.car.TradeMark == tm);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = Norm(modelCode);
                q = q.Where(x => x.car != null && x.car.ModelCode == mc);
            }
            if (cusType == "1")
            {
                var care72CusCodes = await db.CustomerCares
                    .Where(cc => cc.OrgId == t.OrgId && cc.CareType == "72h" && cc.CusID != null)
                    .Select(cc => cc.CusID!)
                    .Distinct()
                    .ToListAsync();
                q = q.Where(x => care72CusCodes.Contains(x.c.CusCode));
            }

            var rows = await q.OrderByDescending(x => x.c.Id).Take(500).AsNoTracking().ToListAsync();
            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelMap = models.GroupBy(m => Norm(m.ModelCode)).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key);

            return Results.Ok(new
            {
                count = rows.Count,
                items = rows.Select(x => new
                {
                    cusId = x.c.CusCode,
                    cusName = x.c.CusName,
                    dob = x.c.DOB?.ToString("yyyy-MM-dd") ?? "",
                    address = x.c.Address ?? "",
                    mobile = x.c.Mobile ?? "",
                    email = x.c.Email ?? "",
                    carId = x.car?.CarID ?? "",
                    plateNo = x.car?.PlateNo ?? "",
                    tradeMarkCode = x.car?.TradeMark ?? "",
                    modelCode = x.car?.ModelCode ?? "",
                    modelName = x.car?.ModelCode is not null && modelMap.TryGetValue(Norm(x.car.ModelCode), out var mn) ? mn : (x.car?.ModelCode ?? "")
                })
            });
        });

        // =========================================================================
        // MÀN 50: FrmSMSPriceDealer.cs (2021.1.TCMotor) — Bảng giá gửi SMS theo đại lý/đầu số
        // =========================================================================
        war.MapGet("/sms-price-dealer/list", async (
            AppDbContext db, ITenantContext t,
            string? telCoCode, string? batchType, string? costType, string? supplierCode) =>
        {
            var q = db.SmsPriceSends.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(telCoCode))
            {
                var tc = Norm(telCoCode);
                q = q.Where(x => x.TelCoCode == tc);
            }
            if (!string.IsNullOrWhiteSpace(batchType))
            {
                var bt = Norm(batchType);
                q = q.Where(x => x.BatchType == bt);
            }
            if (!string.IsNullOrWhiteSpace(costType))
            {
                var ct = Norm(costType);
                q = q.Where(x => x.CostType == ct);
            }
            if (!string.IsNullOrWhiteSpace(supplierCode))
            {
                var sc = Norm(supplierCode);
                q = q.Where(x => x.SupplierCode == sc);
            }

            var list = await q.OrderByDescending(x => x.EffectDate).ThenBy(x => x.TelCoCode).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = list.Count,
                items = list.Select(x => new
                {
                    x.Id,
                    x.CostType,
                    x.CostTypeName,
                    x.SupplierCode,
                    x.SupplierName,
                    x.TelCoCode,
                    x.TelCoName,
                    x.BatchType,
                    effectDate = x.EffectDate.ToString("yyyy-MM-dd"),
                    x.UnitPrice,
                    luDTime = x.LuDTime?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    x.LuBy
                })
            });
        });

        war.MapPost("/sms-price-dealer", async (WarSmsPriceDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CostType))
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Chưa nhập loại gửi (CostType)." });
            if (string.IsNullOrWhiteSpace(dto.SupplierCode))
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Chưa nhập nhà cung cấp (SupplierCode)." });
            if (string.IsNullOrWhiteSpace(dto.TelCoCode))
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Chưa nhập nhà mạng (TelCoCode)." });
            if (!dto.EffectDate.HasValue)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Chưa nhập ngày hiệu lực (EffectDate)." });
            if (dto.UnitPrice < 0m)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Đơn giá không được âm." });

            var ct = Norm(dto.CostType);
            var sc = Norm(dto.SupplierCode);
            var tc = Norm(dto.TelCoCode);
            var bt = string.IsNullOrWhiteSpace(dto.BatchType) ? "CSKH" : Norm(dto.BatchType);
            var eff = dto.EffectDate.Value.Date;
            var effNext = eff.AddDays(1);

            if (await db.SmsPriceSends.AnyAsync(x => x.OrgId == t.OrgId && x.CostType == ct && x.SupplierCode == sc && x.TelCoCode == tc && x.BatchType == bt && x.EffectDate >= eff && x.EffectDate < effNext))
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Cấu hình giá cho bộ (CostType, Supplier, TelCo, BatchType, EffectDate) đã tồn tại." });

            var entity = new SmsPriceSend
            {
                OrgId = t.OrgId,
                CostType = ct,
                CostTypeName = dto.CostTypeName?.Trim() ?? (ct == "BN" ? "BrandName" : "Đầu số"),
                SupplierCode = sc,
                SupplierName = dto.SupplierName?.Trim() ?? sc,
                TelCoCode = tc,
                TelCoName = dto.TelCoName?.Trim() ?? tc,
                BatchType = bt,
                EffectDate = eff,
                UnitPrice = dto.UnitPrice,
                LuDTime = DateTime.Now,
                LuBy = Who(user)
            };
            db.SmsPriceSends.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.CostType, entity.SupplierCode, entity.TelCoCode, entity.BatchType, effectDate = entity.EffectDate.ToString("yyyy-MM-dd"), entity.UnitPrice });
        });

        war.MapPut("/sms-price-dealer/{id:long}", async (long id, WarSmsPricePatchDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var entity = await db.SmsPriceSends.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy bảng giá SMS #{id}." });

            if (dto.UnitPrice.HasValue)
            {
                if (dto.UnitPrice.Value < 0m)
                    return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Đơn giá không được âm." });
                entity.UnitPrice = dto.UnitPrice.Value;
            }
            if (dto.BatchType is not null) entity.BatchType = Norm(dto.BatchType);
            if (dto.EffectDate.HasValue) entity.EffectDate = dto.EffectDate.Value.Date;
            if (dto.CostTypeName is not null) entity.CostTypeName = dto.CostTypeName.Trim();
            if (dto.SupplierName is not null) entity.SupplierName = dto.SupplierName.Trim();
            if (dto.TelCoName is not null) entity.TelCoName = dto.TelCoName.Trim();
            entity.LuDTime = DateTime.Now;
            entity.LuBy = Who(user);

            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, entity.CostType, entity.SupplierCode, entity.TelCoCode, entity.BatchType, effectDate = entity.EffectDate.ToString("yyyy-MM-dd"), entity.UnitPrice });
        });

        war.MapDelete("/sms-price-dealer/{id:long}", async (long id, AppDbContext db, ITenantContext t) =>
        {
            var entity = await db.SmsPriceSends.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.Id == id);
            if (entity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy bảng giá SMS #{id}." });
            db.SmsPriceSends.Remove(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { deleted = id });
        });

        // =========================================================================
        // MÀN 51: FrmCustomerSearch.cs (2021.1.TCMotor) — Tìm nhanh KH & xe dịch vụ phân trang
        // =========================================================================
        war.MapGet("/customer-search", async (
            AppDbContext db, ITenantContext t,
            string? cusName, string? plateNo, string? frameNo, string? tel, string? dealerCode,
            int page = 1, int pageSize = 30) =>
        {
            if (page < 1 || pageSize < 1 || pageSize > 200)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Get", error = "Tham số phân trang không hợp lệ (page >= 1, pageSize 1..200)." });

            var q = from c in db.ServiceCustomers.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                    join car in db.ServiceCars.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                        on c.CusCode equals car.CusID into gj
                    from car in gj.DefaultIfEmpty()
                    select new { c, car };

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(x => x.c.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var pat = LikePat(cusName);
                q = q.Where(x => EF.Functions.Like(x.c.CusName, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(tel))
            {
                var pat = LikePat(tel);
                q = q.Where(x => (x.c.Mobile != null && EF.Functions.Like(x.c.Mobile, pat, "\\"))
                              || (x.c.Tel != null && EF.Functions.Like(x.c.Tel, pat, "\\")));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pat = LikePat(plateNo);
                q = q.Where(x => x.car != null && x.car.PlateNo != null && EF.Functions.Like(x.car.PlateNo, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var pat = LikePat(frameNo);
                q = q.Where(x => x.car != null && EF.Functions.Like(x.car.FrameNo, pat, "\\"));
            }

            var totalCount = await q.CountAsync();
            var pageCount = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)pageSize);
            var rows = await q.OrderByDescending(x => x.c.Id).Skip((page - 1) * pageSize).Take(pageSize).AsNoTracking().ToListAsync();

            var models = await db.ServiceModels.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var modelMap = models.GroupBy(m => Norm(m.ModelCode)).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key);

            return Results.Ok(new
            {
                page,
                pageSize,
                totalCount,
                pageCount,
                items = rows.Select(x => new
                {
                    cusId = x.c.CusCode,
                    cusName = x.c.CusName,
                    tel = x.c.Tel ?? "",
                    mobile = x.c.Mobile ?? "",
                    address = x.c.Address ?? "",
                    fax = x.c.Fax ?? "",
                    taxCode = x.c.TaxCode ?? "",
                    dealerCode = x.c.DealerCode ?? "",
                    plateNo = x.car?.PlateNo ?? "",
                    frameNo = x.car?.FrameNo ?? "",
                    engineNo = x.car?.EngineNo ?? "",
                    colorCode = x.car?.ColorCode ?? "",
                    modelCode = x.car?.ModelCode ?? "",
                    modelName = x.car?.ModelCode is not null && modelMap.TryGetValue(Norm(x.car.ModelCode), out var mn) ? mn : (x.car?.ModelCode ?? "")
                })
            });
        });

        // =========================================================================
        // MÀN 52: FrmListDealer.cs (2021.1.TCMotor / Ser_CampaignMarketing) — Chọn đại lý chiến dịch
        // =========================================================================
        war.MapGet("/camp-mkt-dealers/list", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? dealerName, bool includeNonHtc = false) =>
        {
            var q = db.Dealers.Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && d.DealerCode != "HTC" && d.DealerCode != "FL001");
            if (!includeNonHtc)
                q = q.Where(d => d.FlagDealerHTC == "1");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(d => d.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(dealerName))
            {
                var pat = LikePat(dealerName);
                q = q.Where(d => EF.Functions.Like(d.DealerName, pat, "\\"));
            }

            var dealers = await q.OrderBy(d => d.DealerCode).Take(500).AsNoTracking().ToListAsync();
            var campaigns = await db.CampaignMarketings
                .Where(c => c.OrgId == t.OrgId)
                .OrderByDescending(c => c.CreateDTime)
                .Take(100)
                .Select(c => new { c.CamMarketingNo, c.CamMarketingName, c.CamMarketingStatus, c.ConditionDealer })
                .ToListAsync();

            return Results.Ok(new
            {
                count = dealers.Count,
                campaigns,
                items = dealers.Select(d => new
                {
                    d.DealerCode,
                    d.DealerName,
                    d.Address,
                    d.ProvinceCode,
                    flagDealerHTC = d.FlagDealerHTC ?? "0"
                })
            });
        });

        war.MapPost("/camp-mkt-dealers/assign", async (WarCampMktAssignDealersDto dto, AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CamMarketingNo))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound", error = "Chưa chọn mã chiến dịch Marketing." });
            if (dto.DealerCodes is null || dto.DealerCodes.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingDealerTblNotFound", error = "Chưa chọn đại lý!" });

            var camNo = Norm(dto.CamMarketingNo);
            var cam = await db.CampaignMarketings.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CamMarketingNo == camNo);
            if (cam is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_CampaignMarketing_Check_CamMarketingNoNotFound", error = $"Không tìm thấy chiến dịch '{camNo}'." });

            var codes = dto.DealerCodes.Select(Norm).Where(x => x.Length > 0 && x != "HTC" && x != "FL001").Distinct().ToList();
            if (codes.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingDealerTblNotFound", error = "Chưa chọn đại lý hợp lệ!" });

            var existingDealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1" && codes.Contains(d.DealerCode))
                .Select(d => d.DealerCode)
                .ToListAsync();
            var missing = codes.Except(existingDealers).ToList();
            if (missing.Count > 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.CommonAppData_MstDealerNotFound", error = $"Không tìm thấy đại lý: {string.Join(", ", missing)}." });

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var current = (cam.ConditionDealer ?? "")
                    .Split(',', StringSplitOptions.RemoveEmptyEntries)
                    .Select(Norm)
                    .ToHashSet();
                foreach (var dc in codes) current.Add(dc);
                cam.ConditionDealer = string.Join(",", current.OrderBy(x => x));

                int added = 0;
                foreach (var dc in codes)
                {
                    var existsRow = await db.CampaignMarketingDealers.AnyAsync(x => x.OrgId == t.OrgId && x.CamNo == camNo && x.DealerCode == dc);
                    if (!existsRow)
                    {
                        db.CampaignMarketingDealers.Add(new CampaignMarketingDealer
                        {
                            OrgId = t.OrgId,
                            CamNo = camNo,
                            DealerCode = dc,
                            CamMarketingDealerStatus = "P",
                            CreatedAt = DateTime.Now
                        });
                        added++;
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { camMarketingNo = camNo, dealerCodes = codes, added, conditionDealer = cam.ConditionDealer });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignMarketing_Create_Input_CampaignMarketingDealerTblNotFound", error = "Lỗi gán đại lý cho chiến dịch." });
            }
        });

        // =========================================================================
        // MÀN 53: FrmWarrantyReportShow.cs (2021.1.TCMotor) — Xem & tổng hợp phiếu bảo hành
        // =========================================================================
        war.MapGet("/warranty-report-show/list", async (
            AppDbContext db, ITenantContext t,
            string? dealerCode, string? rowNo, string? roNo, string? vin, string? warrantyStatus) =>
        {
            var q = db.ServiceWarrantyClaims.Where(c => c.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(c => c.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(rowNo))
            {
                var rn = Norm(rowNo);
                q = q.Where(c => c.ROWNo == rn);
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var ro = Norm(roNo);
                q = q.Where(c => c.RONo == ro);
            }
            if (!string.IsNullOrWhiteSpace(vin))
            {
                var pat = LikePat(vin);
                q = q.Where(c => c.Vin != null && EF.Functions.Like(c.Vin, pat, "\\"));
            }
            if (!string.IsNullOrWhiteSpace(warrantyStatus))
            {
                var st = Norm(warrantyStatus);
                q = q.Where(c => c.WarrantyStatus == st);
            }

            var claims = await q.OrderByDescending(c => c.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = claims.Count,
                items = claims.Select(c => new
                {
                    c.Id,
                    c.ROWNo,
                    c.DealerCode,
                    c.RONo,
                    c.Vin,
                    c.PlateNo,
                    c.CusName,
                    c.WarrantyStatus,
                    c.ROWTypeCode,
                    c.Amount,
                    createdAt = c.CreatedAt.ToString("yyyy-MM-dd")
                })
            });
        });

        war.MapGet("/warranty-report-show/accept", async (
            AppDbContext db, ITenantContext t, string? dealerCode, string? month, string? vatOption) =>
        {
            var q = db.ServiceWarrantyClaims.Where(c => c.OrgId == t.OrgId && c.WarrantyStatus == "ACCE");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(c => c.DealerCode == dc);
            }

            string monthLabel = "Tất cả";
            if (!string.IsNullOrWhiteSpace(month))
            {
                if (!DateTime.TryParseExact(month.Trim() + "-01", "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var mStart))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.SerWarrantyAcceptRpt", error = "Tháng báo cáo phải theo định dạng yyyy-MM." });
                var mEnd = mStart.AddMonths(1);
                q = q.Where(c => (c.ApprovedDate ?? c.CreatedAt) >= mStart && (c.ApprovedDate ?? c.CreatedAt) < mEnd);
                monthLabel = mStart.ToString("MM/yyyy");
            }

            var claims = await q.OrderByDescending(c => c.ApprovedDate ?? c.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var ids = claims.Select(c => c.Id).ToList();

            var parts = ids.Count == 0
                ? new List<WarrantyClaimPartItem>()
                : await db.WarrantyClaimPartItems.Where(p => p.OrgId == t.OrgId && ids.Contains(p.ClaimId)).AsNoTracking().ToListAsync();
            var services = ids.Count == 0
                ? new List<WarrantyClaimServiceItem>()
                : await db.WarrantyClaimServiceItems.Where(s => s.OrgId == t.OrgId && ids.Contains(s.ClaimId)).AsNoTracking().ToListAsync();

            var vatFilter = Norm(vatOption);
            var filterByVat = false;
            if (vatFilter == "8" || vatFilter == "VAT 8%")
            {
                filterByVat = true;
                parts = parts.Where(p => p.Vat == 8m).ToList();
                services = services.Where(s => (s.VAT ?? 0m) == 8m).ToList();
            }
            else if (vatFilter == "10" || vatFilter == "VAT 10%")
            {
                filterByVat = true;
                parts = parts.Where(p => p.Vat == 10m).ToList();
                services = services.Where(s => (s.VAT ?? 0m) == 10m).ToList();
            }

            var partByClaim = parts.GroupBy(p => p.ClaimId).ToDictionary(g => g.Key, g => g.ToList());
            var serByClaim = services.GroupBy(s => s.ClaimId).ToDictionary(g => g.Key, g => g.ToList());

            var items = claims
                .Where(c => !filterByVat || partByClaim.ContainsKey(c.Id) || serByClaim.ContainsKey(c.Id))
                .Select(c =>
                {
                    var cp = partByClaim.GetValueOrDefault(c.Id, new List<WarrantyClaimPartItem>());
                    var cs = serByClaim.GetValueOrDefault(c.Id, new List<WarrantyClaimServiceItem>());
                    var partTotal = cp.Sum(p => p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m));
                    var serTotal = cs.Sum(s => (s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m));
                    return new
                    {
                        c.ROWNo,
                        c.DealerCode,
                        c.RONo,
                        c.Vin,
                        c.PlateNo,
                        c.CusName,
                        approvedDate = (c.ApprovedDate ?? c.CreatedAt).ToString("yyyy-MM-dd"),
                        totalPartPrice = Math.Round(partTotal, 0),
                        totalServicePrice = Math.Round(serTotal, 0),
                        totalPrice = Math.Round(partTotal + serTotal, 0)
                    };
                }).ToList();

            return Results.Ok(new
            {
                mode = "ACCEPT_REPORT",
                month = monthLabel,
                vatOption = string.IsNullOrWhiteSpace(vatOption) ? "ALL" : vatOption.Trim(),
                count = items.Count,
                totalPartPrice = items.Sum(x => x.totalPartPrice),
                totalServicePrice = items.Sum(x => x.totalServicePrice),
                totalPrice = items.Sum(x => x.totalPrice),
                items
            });
        });

        war.MapGet("/warranty-report-show/repair/{rowNo}", async (string rowNo, AppDbContext db, ITenantContext t) =>
        {
            var rn = Norm(rowNo);
            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.ROWNo == rn);
            if (claim is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SerWarrantyRepairRpt", error = $"Không tìm thấy báo cáo bảo hành '{rn}'." });

            var dealer = string.IsNullOrWhiteSpace(claim.DealerCode)
                ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == claim.DealerCode);
            var ro = string.IsNullOrWhiteSpace(claim.RONo)
                ? null
                : await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.RONo == claim.RONo);
            var car = string.IsNullOrWhiteSpace(claim.Vin)
                ? null
                : await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.FrameNo == claim.Vin);
            var cus = string.IsNullOrWhiteSpace(claim.CusID)
                ? null
                : await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == claim.CusID);

            var partItems = await db.WarrantyClaimPartItems.Where(p => p.OrgId == t.OrgId && p.ClaimId == claim.Id).AsNoTracking().ToListAsync();
            var serviceItems = await db.WarrantyClaimServiceItems.Where(s => s.OrgId == t.OrgId && s.ClaimId == claim.Id).AsNoTracking().ToListAsync();
            var attachments = await db.WarrantyAttachments.Where(a => a.OrgId == t.OrgId && a.ServiceWarrantyClaimId == claim.Id).AsNoTracking().ToListAsync();

            var oldRos = string.IsNullOrWhiteSpace(claim.Vin)
                ? new List<RepairOrder>()
                : await db.RepairOrders.Where(r => r.OrgId == t.OrgId && r.Vin == claim.Vin && r.RONo != claim.RONo && r.Status == "RPRD")
                    .OrderByDescending(r => r.CheckInDate).Take(20).AsNoTracking().ToListAsync();

            var totalPart = partItems.Sum(p => p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m));
            var totalService = serviceItems.Sum(s => (s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m));

            return Results.Ok(new
            {
                mode = "REPAIR_REPORT",
                claim = new
                {
                    claim.Id,
                    claim.ROWNo,
                    claim.RONo,
                    claim.DealerCode,
                    dealerName = dealer?.DealerName ?? claim.DealerCode ?? "",
                    dealerAddress = dealer?.Address ?? "",
                    claim.WarrantyStatus,
                    claim.ROWTypeCode,
                    claim.ROWTypeDtlCode,
                    claim.Vin,
                    claim.PlateNo,
                    claim.CusName,
                    cusAddress = claim.CusAddress ?? cus?.Address ?? "",
                    cusMobile = cus?.Mobile ?? ro?.CusMobile ?? "",
                    modelCode = car?.ModelCode ?? "",
                    engineNo = car?.EngineNo ?? ro?.EngineNo ?? "",
                    km = claim.Km ?? ro?.Km ?? "",
                    claim.Assistant,
                    claim.Creator,
                    claim.CusRequest,
                    claim.CarStatus,
                    claim.NaturalCode,
                    claim.CauseCode,
                    claim.PartIDError,
                    startDate = (claim.StartDate ?? ro?.CheckInDate)?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    finishedDate = (claim.FinishedDate ?? ro?.FinishedDate)?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    approvedDate = claim.ApprovedDate?.ToString("yyyy-MM-dd HH:mm") ?? "",
                    claim.ApprovedBy,
                    totalPartPrice = Math.Round(totalPart, 0),
                    totalServicePrice = Math.Round(totalService, 0),
                    totalPrice = Math.Round(totalPart + totalService, 0)
                },
                partItems = partItems.Select(p => new
                {
                    p.PartCode,
                    p.PartName,
                    p.Quantity,
                    p.Price,
                    p.Factor,
                    p.Vat,
                    p.WarrantyStatus,
                    amount = Math.Round(p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m), 0)
                }),
                serviceItems = serviceItems.Select(s => new
                {
                    s.SerCode,
                    s.SerName,
                    s.ROWSerType,
                    s.StdManHour,
                    s.Factor,
                    s.Price,
                    s.VAT,
                    s.WarrantyStatus,
                    amount = Math.Round((s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m), 0)
                }),
                imageNatural = attachments.Where(a => string.Equals(a.FileNote, "ImageNatural", StringComparison.OrdinalIgnoreCase))
                    .Select(a => new { a.FileName, a.FileNote }),
                imageCause = attachments.Where(a => string.Equals(a.FileNote, "ImageCause", StringComparison.OrdinalIgnoreCase))
                    .Select(a => new { a.FileName, a.FileNote }),
                oldRepairOrders = oldRos.Select(r => new
                {
                    r.RONo,
                    r.DealerCode,
                    r.Km,
                    checkInDate = r.CheckInDate?.ToString("yyyy-MM-dd") ?? "",
                    r.CusRequest
                })
            });
        });

        // =========================================================================
        // MÀN 54: FrmPivotCtmVisit.cs (2010.HTC / 2021.1.TCMotor) — Pivot khách thăm showroom
        // =========================================================================
        war.MapGet("/pivot-ctm-visit", async (
            AppDbContext db, ITenantContext t,
            DateTime? dateFrom, DateTime? dateTo, string? dealerCode, string? gender, string? modelCode) =>
        {
            if (dateFrom.HasValue && dateTo.HasValue && dateTo.Value.Date < dateFrom.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrHTC.DLR_CtmVisit_Create", error = "Ngày thống kê không hợp lệ." });

            var q = db.CtmVisits.Where(v => v.OrgId == t.OrgId && v.FlagActive == "1");
            if (dateFrom.HasValue)
                q = q.Where(v => (v.VisitDTime ?? v.CreatedAt) >= dateFrom.Value.Date);
            if (dateTo.HasValue)
                q = q.Where(v => (v.VisitDTime ?? v.CreatedAt) < dateTo.Value.Date.AddDays(1));
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(v => v.DealerCode == dc);
            }
            if (!string.IsNullOrWhiteSpace(gender))
            {
                var g = gender.Trim();
                q = q.Where(v => v.Gender == g);
            }
            if (!string.IsNullOrWhiteSpace(modelCode))
            {
                var mc = Norm(modelCode);
                q = q.Where(v => v.ModelCode == mc);
            }

            var pivotRaw = await q
                .GroupBy(v => new { v.DealerCode, v.ModelCode, v.Gender, v.RangeAge })
                .Select(g => new { g.Key.DealerCode, g.Key.ModelCode, g.Key.Gender, g.Key.RangeAge, total = g.Count() })
                .ToListAsync();
            var totalVisits = pivotRaw.Sum(x => x.total);
            var maleCount = pivotRaw.Where(x => x.Gender == "0").Sum(x => x.total);
            var femaleCount = pivotRaw.Where(x => x.Gender == "1").Sum(x => x.total);

            var visits = await q.OrderByDescending(v => v.VisitDTime ?? v.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var dealers = await db.Dealers.Where(d => d.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var ages = await db.CtmRangeAgeMsts.Where(a => a.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var models = await db.CarModelStds.Where(m => m.OrgId == t.OrgId).AsNoTracking().ToListAsync();

            var dlMap = dealers.GroupBy(d => Norm(d.DealerCode)).ToDictionary(g => g.Key, g => g.First().DealerName);
            var ageMap = ages.GroupBy(a => Norm(a.RangeAgeCode)).ToDictionary(g => g.Key, g => g.First().RangeAgeName);
            var modMap = models.GroupBy(m => Norm(m.ModelCode)).ToDictionary(g => g.Key, g => g.First().ModelName ?? g.Key);

            static string TransGender(string? g) => g switch { "0" => "Nam", "1" => "Nữ", _ => "Khác" };

            var details = visits.Select(v => new
            {
                v.Id,
                ctmVisitCode = v.CusVisitCode,
                dealerCode = v.DealerCode,
                dealerName = dlMap.GetValueOrDefault(Norm(v.DealerCode), v.DealerCode),
                v.Gender,
                genderName = TransGender(v.Gender),
                rangeAgeCode = v.RangeAge,
                rangeAgeName = ageMap.GetValueOrDefault(Norm(v.RangeAge), v.RangeAge),
                modelCode = v.ModelCode,
                modelName = modMap.GetValueOrDefault(Norm(v.ModelCode), v.ModelCode),
                visitDTime = (v.VisitDTime ?? v.CreatedAt).ToString("yyyy-MM-dd HH:mm")
            }).ToList();

            var pivot = pivotRaw
                .Select(x => new
                {
                    dealerCode = x.DealerCode,
                    dealerName = dlMap.GetValueOrDefault(Norm(x.DealerCode), x.DealerCode),
                    modelCode = x.ModelCode,
                    modelName = modMap.GetValueOrDefault(Norm(x.ModelCode), x.ModelCode),
                    genderName = TransGender(x.Gender),
                    rangeAgeName = ageMap.GetValueOrDefault(Norm(x.RangeAge), x.RangeAge),
                    x.total
                })
                .GroupBy(d => new { d.dealerCode, d.dealerName, d.modelCode, d.modelName, d.genderName, d.rangeAgeName })
                .Select(g => new
                {
                    g.Key.dealerCode,
                    g.Key.dealerName,
                    g.Key.modelCode,
                    g.Key.modelName,
                    g.Key.genderName,
                    g.Key.rangeAgeName,
                    total = g.Sum(x => x.total)
                })
                .OrderBy(x => x.dealerCode)
                .ThenBy(x => x.modelCode)
                .ToList();

            return Results.Ok(new
            {
                totalVisits,
                maleCount,
                femaleCount,
                pivot,
                details
            });
        });

        war.MapPost("/pivot-ctm-visit", async (WarCtmVisitCreateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.DealerCode))
                return Results.BadRequest(new { errorCode = "ErrHTC.DLR_CtmVisit_Create", error = "Chưa nhập mã đại lý." });
            var code = string.IsNullOrWhiteSpace(dto.CtmVisitCode)
                ? $"CTMV{DateTime.Now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}"
                : dto.CtmVisitCode.Trim();
            if (await db.CtmVisits.AnyAsync(v => v.OrgId == t.OrgId && v.CusVisitCode == code))
                return Results.BadRequest(new { errorCode = "ErrHTC.DLR_CtmVisit_Create_InvalidCtmVisitCode", error = $"Mã khách thăm '{code}' đã tồn tại." });
            if (dto.Gender is not ("0" or "1"))
                return Results.BadRequest(new { errorCode = "ErrHTC.DLR_CtmVisit_Create", error = "Giới tính phải là 0 (Nam) hoặc 1 (Nữ)." });

            var now = DateTime.Now;
            var entity = new CtmVisit
            {
                OrgId = t.OrgId,
                CusVisitCode = code,
                DealerCode = Norm(dto.DealerCode),
                Gender = dto.Gender,
                RangeAge = string.IsNullOrWhiteSpace(dto.RangeAgeCode) ? "AGE_25_35" : Norm(dto.RangeAgeCode),
                ModelCode = string.IsNullOrWhiteSpace(dto.ModelCode) ? "TUCSON" : Norm(dto.ModelCode),
                FlagActive = "1",
                VisitDTime = dto.VisitDTime ?? now,
                CreatedBy = Who(user),
                CreatedAt = now
            };
            db.CtmVisits.Add(entity);
            await db.SaveChangesAsync();
            return Results.Ok(new { entity.Id, ctmVisitCode = entity.CusVisitCode, entity.DealerCode, entity.Gender, entity.RangeAge, entity.ModelCode });
        });

        // =========================================================================
        // MÀN 55: FrmPrintExportSupplies.cs (2010.HTC/Maintenance) — In phiếu xuất vật tư bảo dưỡng
        // Nguồn: VIN_MaintainPeriod_CalcExportPart_New20181115 (BizHTC.StorageFG.cs:3003)
        // =========================================================================
        war.MapGet("/print-export-supplies/slips", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? mtnStatus, string? sfMtnNo) =>
        {
            var q = db.StoFMaintains.Where(x => x.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(mtnStatus))
            {
                var ms = Norm(mtnStatus);
                q = q.Where(x => x.MtnStatus == ms);
            }
            if (!string.IsNullOrWhiteSpace(sfMtnNo))
            {
                var pat = LikePat(sfMtnNo);
                q = q.Where(x => EF.Functions.Like(x.SfMtnNo, pat, "\\"));
            }

            var items = await q.OrderByDescending(x => x.Id).Take(200)
                .Select(x => new
                {
                    x.SfMtnNo,
                    stoFMtnType = x.MtnType,
                    x.MtnStatus,
                    x.MtnEvalStatus,
                    x.QtyVIN,
                    x.CreateBy,
                    createDateTime = (x.CreateDateTime ?? x.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                    approveDateTime = x.ApproveDateTime.HasValue ? x.ApproveDateTime.Value.ToString("yyyy-MM-dd HH:mm") : "",
                    x.Remark
                })
                .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                creator = Who(user),
                dateExport = DateTime.Today.ToString("yyyy-MM-dd"),
                count = items.Count,
                items
            });
        });

        war.MapGet("/print-export-supplies/calc", async (AppDbContext db, ITenantContext t, ClaimsPrincipal user, string? sfMtnNo) =>
        {
            var no = Norm(sfMtnNo);
            if (string.IsNullOrWhiteSpace(no))
                return Results.BadRequest(new { errorCode = "ErrHTC.StoF_Maintain_CheckDB_StoFMaintainNotFound", error = "Chưa nhập số phiếu bảo dưỡng định kỳ (SF_MtnNo)." });

            var slip = await db.StoFMaintains.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SfMtnNo == no);
            if (slip is null)
                return Results.NotFound(new { errorCode = "ErrHTC.StoF_Maintain_CheckDB_StoFMaintainNotFound", error = $"Không tìm thấy phiếu bảo trì '{no}'." });

            if (slip.MtnStatus != "A")
                return Results.BadRequest(new { errorCode = "ErrHTC.StoF_Maintain_CheckDB_InvalidMtnStatusNotMatch", error = $"Phiếu '{no}' chưa được duyệt (MtnStatus='{slip.MtnStatus}', yêu cầu 'A')." });

            var mainPairs = await db.StoFMaintainMains
                .Where(x => x.OrgId == t.OrgId && (x.StoFMaintainId == slip.Id || x.SfMtnNo == no))
                .Select(x => new { x.VIN, x.MtnTp, x.ModelCode })
                .ToListAsync();
            var mixPairs = await db.StoFMaintainMixes
                .Where(x => x.OrgId == t.OrgId && x.SF_MtnNo == no)
                .Select(x => new { x.VIN, x.MtnTp, x.ModelCode })
                .ToListAsync();

            var distinctVinRows = mainPairs.Concat(mixPairs)
                .Select(x => (Vin: Norm(x.VIN), MtnTp: Norm(x.MtnTp), ModelCode: Norm(x.ModelCode)))
                .Where(x => x.Vin.Length > 0 && x.MtnTp.Length > 0 && x.ModelCode.Length > 0)
                .Distinct()
                .ToList();

            var totalVinMap = distinctVinRows
                .GroupBy(x => (x.MtnTp, x.ModelCode))
                .ToDictionary(g => g.Key, g => g.Count());

            var mtpParts = await db.MtnTpParts.Where(p => p.OrgId == t.OrgId).AsNoTracking().ToListAsync();
            var qtyByPart = mtpParts
                .Where(p => totalVinMap.ContainsKey((Norm(p.MtnTp), Norm(p.ModelCode))))
                .GroupBy(p => Norm(p.PartCode))
                .Select(g => new
                {
                    PartCode = g.Key,
                    TotalQtyExport = g.Sum(p => p.Qty * totalVinMap[(Norm(p.MtnTp), Norm(p.ModelCode))])
                })
                .ToList();

            var partCodes = qtyByPart.Select(x => x.PartCode).ToList();
            var partsMaster = partCodes.Count == 0
                ? new List<ServicePart>()
                : await db.ServiceParts.Where(p => p.OrgId == t.OrgId && partCodes.Contains(p.PartCode)).AsNoTracking().ToListAsync();
            var partMap = partsMaster.GroupBy(p => Norm(p.PartCode)).ToDictionary(g => g.Key, g => g.First());

            var items = qtyByPart
                .Where(x => partMap.ContainsKey(x.PartCode))
                .OrderBy(x => x.PartCode)
                .Select((x, idx) =>
                {
                    var mp = partMap[x.PartCode];
                    var unit = mp.Unit ?? "";
                    return new
                    {
                        stt = idx + 1,
                        partCode = x.PartCode,
                        mp_PartName = mp.PartName ?? "",
                        mp_PartNameFS = mp.EngName ?? mp.PartName ?? "",
                        mp_PartDesc = mp.Note ?? "",
                        mp_PartUnitCodeStd = unit,
                        mp_PartUnitCodeDefault = unit,
                        mp_FlagActive = mp.FlagActive,
                        totalQtyExport = x.TotalQtyExport
                    };
                })
                .ToList();

            return Results.Ok(new
            {
                sfMtnNo = slip.SfMtnNo,
                stoFMtnType = slip.MtnType,
                mtnStatus = slip.MtnStatus,
                qtyVIN = slip.QtyVIN,
                creator = Who(user),
                dateExport = DateTime.Today.ToString("yyyy-MM-dd"),
                count = items.Count,
                items
            });
        });
    }

    private static async Task<IResult> CreateSmsBatchAsync(
        WarSmsSendBatchDto dto, string batchType, int maxLen, bool requireTrailingDot,
        AppDbContext db, ITenantContext t, ClaimsPrincipal user)
    {
        if (dto.Customers is null || dto.Customers.Count == 0)
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Không có khách hàng nào trong danh sách gửi tin nhắn SMS" });

        var content = (dto.Contents ?? "").Trim();
        if (content.Length == 0 || content.Length > maxLen)
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Nội dung tin nhắn phải từ 1 đến {maxLen} ký tự." });
        if (requireTrailingDot && !content.EndsWith("."))
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Tin nhắn phải được kết thúc bằng dấu (.)" });

        var senderKind = string.Equals(dto.SenderKind?.Trim(), "Đầu số", StringComparison.OrdinalIgnoreCase) ? "Đầu số" : "BrandName";
        var telCo = string.IsNullOrWhiteSpace(dto.TelCo) ? "VIETTEL" : Norm(dto.TelCo);
        var costType = senderKind == "BrandName" ? "BN" : "NM";
        var now = DateTime.Now;
        var effDTime = dto.EffectDTime ?? now;

        var activePrices = await db.SmsPriceSends
            .Where(p => p.OrgId == t.OrgId
                && p.CostType == costType
                && p.EffectDate <= effDTime
                && p.TelCoCode == telCo
                && (p.BatchType == null || p.BatchType == batchType))
            .OrderByDescending(p => p.EffectDate)
            .AsNoTracking().ToListAsync();
        var unitPrice = dto.UnitPrice ?? activePrices.FirstOrDefault()?.UnitPrice ?? (batchType == "QC" ? 850m : 550m);
        if (unitPrice < 0m)
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Đơn giá SMS không hợp lệ." });

        SmsAccount? account = null;
        if (!string.IsNullOrWhiteSpace(dto.AccountCode))
        {
            var ac = Norm(dto.AccountCode);
            account = await db.SmsAccounts.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.AccountCode == ac && a.FlagActive == "1");
            if (account is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Không tìm thấy tài khoản SMS đang hoạt động '{ac}'." });
        }
        else
        {
            account = await db.SmsAccounts.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.FlagActive == "1");
            if (account is null)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Không tìm thấy tài khoản SMS đang hoạt động." });
        }

        var seenPhones = new HashSet<string>();
        var prepared = new List<(WarSmsCustomerDto Row, string? StdPhone, bool IsDupOrInvalid, string Body, bool IsAnsi, int Parts, decimal Cost)>();
        foreach (var c in dto.Customers)
        {
            var std = StdPhoneVn(c.Mobile);
            var invalid = std is null || !seenPhones.Add(std);
            var body = content
                .Replace("{@FullName}", c.CusName ?? "")
                .Replace("{@fullname}", c.CusName ?? "")
                .Replace("{@FULLNAME}", c.CusName ?? "")
                .Replace("{@PlateNo}", c.PlateNo ?? "")
                .Replace("{@plateno}", c.PlateNo ?? "")
                .Replace("{@PLATENO}", c.PlateNo ?? "");
            var isAnsi = SmsCostW5.DetectAnsi(body);
            var parts = batchType == "QC"
                ? SmsCostW5.PartsQC(body.Length, isAnsi, telCo)
                : SmsCostW5.PartsNormal(body.Length, isAnsi);
            var cost = invalid ? 0m : unitPrice * parts;
            prepared.Add((c, std, invalid, body, isAnsi, parts, cost));
        }

        var totalCostInit = prepared.Sum(x => x.Cost);
        if ((account.Balance + account.OverdraftThreshold) < totalCostInit)
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = $"Số dư tài khoản SMS ({account.Balance:N0}đ + thấu chi {account.OverdraftThreshold:N0}đ) không đủ cho lô {totalCostInit:N0}đ." });

        var batchId = $"SMS{now:yyMMddHHmmss}{Guid.NewGuid().ToString("N")[..3].ToUpperInvariant()}";
        var who = Who(user);
        var contentsTemplate = !string.IsNullOrWhiteSpace(dto.SmsType)
            ? $"{senderKind}|{dto.SmsType.Trim()}|{content}"
            : senderKind;

        await using var tx = await db.Database.BeginTransactionAsync();
        try
        {
            db.SmsBatches.Add(new SmsBatch
            {
                OrgId = t.OrgId,
                BatchId = batchId,
                AccountCode = account?.AccountCode ?? dto.AccountCode,
                BatchType = batchType,
                ContentsTemplate = contentsTemplate,
                EffectDTime = dto.EffectDTime ?? now,
                EffectStatus = "P",
                Remark = "BrandName",
                CostInit = totalCostInit,
                CostActual = 0m,
                CreatedDTime = now,
                CreatedBy = who
            });

            int seq = 1, validCount = 0, invalidCount = 0;
            foreach (var p in prepared)
            {
                if (p.IsDupOrInvalid) invalidCount++;
                else validCount++;

                db.SmsSends.Add(new SmsSend
                {
                    OrgId = t.OrgId,
                    BatchId = batchId,
                    SendId = $"{batchId}-{seq++:D4}",
                    CustomerPhoneNo = p.StdPhone ?? (p.Row.Mobile ?? ""),
                    SmsType = dto.SmsType,
                    BatchType = batchType,
                    Contents = p.Body,
                    SendStatus = p.IsDupOrInvalid ? "R" : "P",
                    InvalidMobile = p.IsDupOrInvalid,
                    FlagANSI = p.IsAnsi,
                    TelCo = telCo,
                    CostType = costType,
                    UnitPrice = unitPrice,
                    MsgParts = p.Parts,
                    Cost = p.Cost,
                    CostActual = 0m,
                    TryCount = 0,
                    BranchName = senderKind == "BrandName" ? (dto.BrandName ?? "HYUNDAI") : "",
                    FlagReply = "0",
                    A10Name = "CUSID",
                    A10Value = p.Row.CusId,
                    A11Name = "CUSNAME",
                    A11Value = p.Row.CusName,
                    A12Name = "ADDRESS",
                    A12Value = p.Row.Address,
                    A13Name = "CARID",
                    A13Value = p.Row.CarId,
                    A14Name = "PLATENO",
                    A14Value = p.Row.PlateNo,
                    A15Name = "TRADEMODEL",
                    A15Value = p.Row.TradeMarkModel,
                    A16Name = "SENDTYPE",
                    A16Value = dto.SmsType,
                    SendDate = now
                });
            }

            await db.SaveChangesAsync();
            await tx.CommitAsync();
            return Results.Ok(new
            {
                batchId,
                batchType,
                effectStatus = "P",
                queued = validCount,
                rejected = invalidCount,
                costInit = totalCostInit
            });
        }
        catch
        {
            await tx.RollbackAsync();
            db.ChangeTracker.Clear();
            return Results.BadRequest(new { errorCode = "ErrCarSv.SmsAccount_Get", error = "Lỗi lưu lô gửi tin nhắn SMS." });
        }
    }
}

record WarEmailServerConfigDto(
    string? IdConfig, string? DealerCode, string? MailServerAddress,
    string? MailServerUser, string? MailServerPassword, string? Port, string? TimeOut, bool? EnableSSL);
record WarEmailCustomerItemDto(string? CusId, string? CusName, string? Email, string? PlateNo);
record WarEmailCustomerQueueDto(
    string? BatchNo, string? DealerCode, string? EmailType, string? Subject, string? Body,
    string? IsAuto, DateTime? EffectDate, List<WarEmailCustomerItemDto>? Customers);
record WarEmailTempDto(
    string? TempIDEmail, string? DealerCode, string? TempTypeEmail,
    string? TempName, string? TempSubject, string? TempBody, string? TempFileAttachment, string? IsActive);
record WarSmsCustomerDto(
    string? CusId, string? CusName, string? Mobile, string? Address,
    string? CarId, string? PlateNo, string? TradeMarkModel);
record WarSmsSendBatchDto(
    string? AccountCode, string? SenderKind, string? BrandName, string? SmsType,
    string? Contents, string? TelCo, decimal? UnitPrice, DateTime? EffectDTime,
    List<WarSmsCustomerDto>? Customers);
record WarSmsPriceDto(
    string? CostType, string? CostTypeName, string? SupplierCode, string? SupplierName,
    string? TelCoCode, string? TelCoName, string? BatchType, DateTime? EffectDate, decimal UnitPrice);
record WarSmsPricePatchDto(
    string? CostTypeName, string? SupplierName, string? TelCoName,
    string? BatchType, DateTime? EffectDate, decimal? UnitPrice);
record WarCampMktAssignDealersDto(string? CamMarketingNo, List<string>? DealerCodes);
record WarCtmVisitCreateDto(string? CtmVisitCode, string? DealerCode, string? Gender, string? RangeAgeCode, string? ModelCode, DateTime? VisitDTime);

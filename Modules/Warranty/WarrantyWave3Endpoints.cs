using System.Globalization;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Module Bảo hành / CSKH / Chiến dịch / Lịch sử sửa chữa Wave 3 (10 màn canonical từ 2021.1.TCMotor).
/// Tách độc lập hoàn toàn với Program.cs — được gắn qua 1 dòng `app.MapWarrantyWave3Endpoints();` trong WarrantyModuleEndpoints.
/// </summary>
public static class WarrantyWave3Endpoints
{
    private static readonly Dictionary<string, string> WarrantyStatusTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PEND"] = "Chưa gửi",
        ["SENT"] = "Chờ xem xét",
        ["CONF"] = "Chờ duyệt",
        ["ACCE"] = "Chấp thuận B.H",
        ["REJ"] = "Không duyệt",
        ["REVERT"] = "HTC Hoàn trả"
    };

    private static readonly Dictionary<string, string> CareStatusTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["PEND"] = "Chưa liên hệ",
        ["CINFB"] = "Đã liên hệ, chưa phản hồi",
        ["CIFB"] = "Đã liên hệ, đã phản hồi",
        ["REJ"] = "Không liên hệ"
    };

    private static readonly Dictionary<string, string> MaceStatusTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["0"] = "Chưa liên hệ",
        ["1"] = "Đã liên hệ",
        ["2"] = "Không liên hệ"
    };

    private static readonly Dictionary<string, string> MaceTypeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "CVDV chỉ định",
        ["2"] = "Thời hạn sau 6 tháng",
        ["3"] = "Thời hạn theo tần suất vào xưởng"
    };

    private static readonly Dictionary<string, string> ExpenseTypeTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KHTT"] = "Khách hàng thanh toán",
        ["BH"] = "Bảo hành",
        ["CDKM"] = "Chiến dịch khuyến mại",
        ["NB"] = "Nội bộ",
        ["BHIEM"] = "Bảo hiểm"
    };

    private static readonly Dictionary<string, string> AppStatusTexts = new(StringComparer.OrdinalIgnoreCase)
    {
        ["1"] = "Mới tạo",
        ["2"] = "Xác nhận",
        ["3"] = "Tiếp nhận",
        ["4"] = "Hủy",
        ["5"] = "Đã liên hệ & chưa xác nhận"
    };

    private static string Who(ClaimsPrincipal user) =>
        user.Identity?.Name ?? user.FindFirst("email")?.Value ?? user.FindFirst("sub")?.Value ?? "system";

    private static string Norm(string? s) => (s ?? "").Trim().ToUpperInvariant();

    /// <summary>
    /// Đảm bảo index/cột idempotent cho cả SQLite &amp; PostgreSQL, đồng thời seed dữ liệu mẫu Wave 3 nếu chưa tồn tại.
    /// </summary>
    internal static void EnsureWave3SchemaAndSeed(WebApplication app)
    {
        try
        {
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var isPg = db.Database.IsNpgsql();

            var ddl = isPg
                ? new[]
                {
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"MaceId\" text NULL",
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"PlateNo\" text NULL",
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"TradeMarkCode\" text NULL",
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"ModelName\" text NULL",
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"CheckInDate\" timestamp NULL",
                    "ALTER TABLE public.\"CustomerCareMaces\" ADD COLUMN IF NOT EXISTS \"Km\" numeric NULL",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_CareMace_Org_MaceId\" ON public.\"CustomerCareMaces\" (\"OrgId\", \"MaceId\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerCar_Org_FrameNo\" ON public.\"ServiceCars\" (\"OrgId\", \"FrameNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerCust_Org_Code\" ON public.\"ServiceCustomers\" (\"OrgId\", \"CusCode\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerApp_Org_AppNo\" ON public.\"ServiceAppointments\" (\"OrgId\", \"AppNo\")"
                }
                : new[]
                {
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_CareMace_Org_MaceId\" ON \"CustomerCareMaces\" (\"OrgId\", \"MaceId\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerCar_Org_FrameNo\" ON \"ServiceCars\" (\"OrgId\", \"FrameNo\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerCust_Org_Code\" ON \"ServiceCustomers\" (\"OrgId\", \"CusCode\")",
                    "CREATE INDEX IF NOT EXISTS \"IX_War3_SerApp_Org_AppNo\" ON \"ServiceAppointments\" (\"OrgId\", \"AppNo\")"
                };

            foreach (var sql in ddl)
            {
                try { db.Database.ExecuteSqlRaw(sql); } catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave3Endpoints non-critical fallback: {ex.Message}"); }
            }

            if (!isPg)
            {
                EnsureSqliteColumns(db, "CustomerCareMaces", new Dictionary<string, string>
                {
                    ["MaceId"] = "TEXT NULL",
                    ["PlateNo"] = "TEXT NULL",
                    ["TradeMarkCode"] = "TEXT NULL",
                    ["ModelName"] = "TEXT NULL",
                    ["CheckInDate"] = "TEXT NULL",
                    ["Km"] = "TEXT NULL"
                });
            }

            SeedWave3DemoData(db);
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] WarrantyWave3Endpoints non-critical fallback: {ex.Message}"); }
    }

    private static void EnsureSqliteColumns(AppDbContext db, string table, Dictionary<string, string> cols)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(table, "^[A-Za-z0-9_]+$"))
            throw new ArgumentException("Invalid SQL table identifier.", nameof(table));
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var conn = db.Database.GetDbConnection();
        var wasOpen = conn.State == System.Data.ConnectionState.Open;
        if (!wasOpen) conn.Open();
        try
        {
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = string.Concat("PRAGMA table_info(\"", table, "\");");
                using var rdr = cmd.ExecuteReader();
                while (rdr.Read())
                {
                    if (!rdr.IsDBNull(1)) existing.Add(rdr.GetString(1));
                }
            }
            if (existing.Count == 0) return;
            foreach (var kv in cols)
            {
                if (!existing.Contains(kv.Key))
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(kv.Key, "^[A-Za-z0-9_]+$") ||
                        !System.Text.RegularExpressions.Regex.IsMatch(kv.Value, "^[A-Za-z0-9_ ()'.-]+$"))
                        throw new ArgumentException("Invalid SQL column definition.");
                    using var alter = conn.CreateCommand();
                    alter.CommandText = string.Concat("ALTER TABLE \"", table, "\" ADD COLUMN \"", kv.Key, "\" ", kv.Value, ";");
                    alter.ExecuteNonQuery();
                }
            }
        }
        finally
        {
            if (!wasOpen) conn.Close();
        }
    }

    private static void SeedWave3DemoData(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;
        if (!db.Orgs.Any(o => o.Id == orgId)) return;
        var now = DateTime.Now;

        if (!db.Dealers.Any(x => x.OrgId == orgId && x.DealerCode == "VN001"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN001", DealerName = "Hyundai Đông Đô",
                FlagActive = "1", Status = "1", ProvinceCode = "01", Address = "Số 11 Hoàng Cầu, Hà Nội"
            });
        }
        if (!db.Dealers.Any(x => x.OrgId == orgId && x.DealerCode == "VN002"))
        {
            db.Dealers.Add(new Dealer
            {
                OrgId = orgId, DealerCode = "VN002", DealerName = "Hyundai Gia Định",
                FlagActive = "1", Status = "1", ProvinceCode = "79", Address = "94-96 Phạm Đình Hổ, TP.HCM"
            });
        }

        if (!db.CustomerTypes.Any(x => x.OrgId == orgId))
        {
            db.CustomerTypes.AddRange(
                new CustomerType { OrgId = orgId, CusTypeCode = "CN", CusTypeName = "Khách hàng cá nhân", CusFactor = 1m, CusPersonType = "1", FlagActive = "1" },
                new CustomerType { OrgId = orgId, CusTypeCode = "DN", CusTypeName = "Khách hàng doanh nghiệp", CusFactor = 1m, CusPersonType = "2", FlagActive = "1" }
            );
        }

        if (!db.ServiceCustomers.Any(x => x.OrgId == orgId && x.CusCode == "CUS-W3-001"))
        {
            db.ServiceCustomers.Add(new ServiceCustomer
            {
                OrgId = orgId, CusCode = "CUS-W3-001", CusName = "Công ty Vận tải Solati Miền Bắc",
                CusTypeID = "DN", IsNormal = "0", DealerCode = "VN001",
                Address = "KCN Bắc Thăng Long, Hà Nội", ProvinceCode = "01", DistrictCode = "001",
                Mobile = "0988111333", Tel = "0243999111", Email = "vtsolati@demo.vn", TaxCode = "0108889991",
                ContName = "Lê Hoàng Nam", ContMobile = "0988111334", ContEmail = "nam.lh@demo.vn",
                FlagActive = "1"
            });
        }

        if (!db.ServiceCars.Any(x => x.OrgId == orgId && x.FrameNo == "RLUU47110NN000301"))
        {
            db.ServiceCars.Add(new ServiceCar
            {
                OrgId = orgId, CarID = "CAR-W3-RLUU1", DealerCode = "VN001", CusID = "CUS-W3-001",
                FrameNo = "RLUU47110NN000301", PlateNo = "29B-55301", EngineNo = "D4CB301",
                TradeMark = "Hyundai", ModelCode = "SOLATI", ColorCode = "TW3",
                CusName = "Công ty Vận tải Solati Miền Bắc", CusMobile = "0988111333",
                DateBuyCar = now.AddMonths(-6).ToString("yyyy-MM-dd"),
                WarrantyRegistrationDate = now.AddMonths(-6),
                WarrantyExpiresDate = now.AddYears(2).AddMonths(6),
                WarrantyKM = 100000m, FlagActive = "1"
            });
        }

        if (!db.ServiceCars.Any(x => x.OrgId == orgId && x.FrameNo == "RLU347110NN000302"))
        {
            db.ServiceCars.Add(new ServiceCar
            {
                OrgId = orgId, CarID = "CAR-W3-RLU2", DealerCode = "VN002", CusID = "CUS-W3-001",
                FrameNo = "RLU347110NN000302", PlateNo = "51B-66302", EngineNo = "D4CB302",
                TradeMark = "Hyundai", ModelCode = "SOLATI", ColorCode = "TW3",
                CusName = "Công ty Vận tải Solati Miền Bắc", CusMobile = "0988111333",
                DateBuyCar = now.AddMonths(-4).ToString("yyyy-MM-dd"),
                WarrantyRegistrationDate = now.AddMonths(-4),
                WarrantyExpiresDate = now.AddYears(2).AddMonths(8),
                WarrantyKM = 100000m, FlagActive = "1"
            });
        }

        if (!db.ServiceWarrantyClaims.Any(x => x.OrgId == orgId && x.ROWNo == "ROW-W3-RLU-01"))
        {
            var rlu = new ServiceWarrantyClaim
            {
                OrgId = orgId, ROWNo = "ROW-W3-RLU-01", RONo = "RO-W3-RLU-01",
                DealerCode = "VN002", Vin = "RLU347110NN000302", PlateNo = "51B-66302",
                CarID = "CAR-W3-RLU2", CusID = "CUS-W3-001",
                CusName = "Công ty Vận tải Solati Miền Bắc", CusTel = "0988111333",
                ModelID = "SOLATI", Km = "18500", WarrantyType = "BH", WarrantyStatus = "CONF",
                CusRequest = "Kiểm tra hệ thống điều hòa sau xe Solati",
                ErrorCodeCD = "CD-AC01", ErrorCodePN = "PN-COMP01",
                CreatedBy = "dl_vn002", CreatedAt = now.AddDays(-3), UpdatedAt = now.AddDays(-2)
            };
            var rluu = new ServiceWarrantyClaim
            {
                OrgId = orgId, ROWNo = "ROW-W3-RLUU-01", RONo = "RO-W3-RLUU-01",
                DealerCode = "VN001", Vin = "RLUU47110NN000301", PlateNo = "29B-55301",
                CarID = "CAR-W3-RLUU1", CusID = "CUS-W3-001",
                CusName = "Công ty Vận tải Solati Miền Bắc", CusTel = "0988111333",
                ModelID = "SOLATI", Km = "24200", WarrantyType = "BH", WarrantyStatus = "SENT",
                CusRequest = "Bảo hành cụm bơm nhiên liệu cao áp Solati RLUU",
                ErrorCodeCD = "CD-FUEL02", ErrorCodePN = "PN-PUMP02",
                CreatedBy = "dl_vn001", CreatedAt = now.AddDays(-2), UpdatedAt = now.AddDays(-1)
            };
            db.ServiceWarrantyClaims.AddRange(rlu, rluu);
            db.SaveChanges();

            db.WarrantyClaimPartItems.AddRange(
                new WarrantyClaimPartItem { OrgId = orgId, ClaimId = rlu.Id, PartCode = "97701-SOLATI", PartName = "Lốc nén điều hòa Solati", Quantity = 1m, Price = 6500000m, Factor = 1m, Vat = 10m, WarrantyStatus = "ACCE", ExpenseType = "BH" },
                new WarrantyClaimPartItem { OrgId = orgId, ClaimId = rluu.Id, PartCode = "33100-D4CB", PartName = "Bơm cao áp Solati D4CB", Quantity = 1m, Price = 12000000m, Factor = 1m, Vat = 10m, WarrantyStatus = "ACCE", ExpenseType = "BH" }
            );
            db.WarrantyClaimServiceItems.AddRange(
                new WarrantyClaimServiceItem { OrgId = orgId, ClaimId = rlu.Id, SerID = "SER-RLU-01", SerCode = "AC-101", SerName = "Thay thế lốc nén điều hòa", Factor = 1m, Price = 800000m, VAT = 10m, WarrantyStatus = "ACCE", ExpenseType = "BH" },
                new WarrantyClaimServiceItem { OrgId = orgId, ClaimId = rluu.Id, SerID = "SER-RLUU-01", SerCode = "FUEL-201", SerName = "Thay bơm cao áp nhiên liệu", Factor = 1m, Price = 1500000m, VAT = 10m, WarrantyStatus = "ACCE", ExpenseType = "BH" }
            );
        }

        if (!db.ServiceCampaigns.Any(x => x.OrgId == orgId && x.CamNo == "CAM-W3-001"))
        {
            var cam = new ServiceCampaign
            {
                OrgId = orgId, CamNo = "CAM-W3-001",
                CamName = "Chiến dịch kiểm tra lọc nhiên liệu & điều hòa 2026",
                CamDesc = "Triệu hồi kiểm tra miễn phí và giảm giá 20% phụ tùng bảo dưỡng",
                ConditionDealer = "VN001,VN002", StartDate = now.AddDays(-30), EndDate = now.AddDays(60),
                Status = "A"
            };
            db.ServiceCampaigns.Add(cam);
            db.SaveChanges();
            db.ServiceCampaignParts.Add(new ServiceCampaignPart
            {
                OrgId = orgId, ServiceCampaignId = cam.Id, PartCode = "31922-2W000", PartName = "Lọc nhiên liệu chính hãng", PercentDiscount = 20m
            });
        }

        if (!db.RepairOrders.Any(x => x.OrgId == orgId && x.RONo == "RO-W3-CAM-01"))
        {
            var roCam = new RepairOrder
            {
                OrgId = orgId, RONo = "RO-W3-CAM-01", DealerCode = "VN001",
                LicensePlate = "29B-55301", Vin = "RLUU47110NN000301", CarID = "CAR-W3-RLUU1",
                CusID = "CUS-W3-001", CusName = "Công ty Vận tải Solati Miền Bắc",
                CusMobile = "0988111333", CheckInDate = now.AddDays(-5), ActualDeliveryDate = now.AddDays(-4),
                FinishedDate = now.AddDays(-4), Km = "24000", Status = "FNS",
                CusRequest = "Thực hiện chiến dịch CAM-W3-001 & bảo dưỡng 25.000km",
                EngineNo = "D4CB301", TradeMarkCode = "Hyundai", AdvisoryCode = "CVDV-01"
            };
            db.RepairOrders.Add(roCam);
            db.SaveChanges();

            db.RoPartItems.AddRange(
                new RoPartItem { OrgId = orgId, RoId = roCam.Id, PartCode = "31922-2W000", PartName = "Lọc nhiên liệu chính hãng", Unit = "Cái", NeedQty = 1m, UnitPrice = 450000m, Factor = 1m, Vat = 10m, Amount = 495000m, ExpenseType = "CDKM", CamID = "CAM-W3-001" },
                new RoPartItem { OrgId = orgId, RoId = roCam.Id, PartCode = "26320-2F100", PartName = "Lọc nhớt động cơ", Unit = "Cái", NeedQty = 1m, UnitPrice = 220000m, Factor = 1m, Vat = 10m, Amount = 242000m, ExpenseType = "KHTT" }
            );
            db.RoServiceItems.AddRange(
                new RoServiceItem { OrgId = orgId, RoId = roCam.Id, SerCode = "CAM-CHK-01", SerName = "Kiểm tra hệ thống nhiên liệu theo chiến dịch", Engineer = "KTV Nguyễn Minh", ROType = "CDKM", Factor = 1m, Price = 300000m, Vat = 10m, Amount = 330000m, ExpenseType = "CDKM", CamID = "CAM-W3-001" },
                new RoServiceItem { OrgId = orgId, RoId = roCam.Id, SerCode = "BD-25K", SerName = "Bảo dưỡng định kỳ cấp 25.000 km", Engineer = "KTV Trần Hùng", ROType = "KHTT", Factor = 1m, Price = 600000m, Vat = 10m, Amount = 660000m, ExpenseType = "KHTT" }
            );
        }

        if (!db.CustomerCareMaces.Any(x => x.OrgId == orgId && x.MaceId == "MACE-W3-001"))
        {
            db.CustomerCareMaces.AddRange(
                new CustomerCareMace
                {
                    OrgId = orgId, CareNo = "MACE-W3-001", MaceId = "MACE-W3-001", MaceType = "2",
                    DealerCode = "VN001", CusID = "CUS-W3-001", CarID = "CAR-W3-RLUU1",
                    RONo = "RO-W3-CAM-01", ROID = "RO-W3-CAM-01",
                    Vin = "RLUU47110NN000301", PlateNo = "29B-55301",
                    CusName = "Công ty Vận tải Solati Miền Bắc", Mobile = "0988111333", Email = "vtsolati@demo.vn",
                    TradeMarkCode = "Hyundai", ModelName = "SOLATI", CheckInDate = now.AddDays(-5), Km = 24000m,
                    MaceRecomentDate = now.AddDays(5), ApointDate = now.AddDays(7),
                    ContactDate = now.AddDays(-1), Status = "1",
                    Remark = "Khách đồng ý đặt lịch bảo dưỡng cuối tuần", CreatedDate = now.AddDays(-2), CreatedBy = "cskh_01"
                },
                new CustomerCareMace
                {
                    OrgId = orgId, CareNo = "MACE-W3-002", MaceId = "MACE-W3-002", MaceType = "1",
                    DealerCode = "VN002", CusID = "CUS-W3-001", CarID = "CAR-W3-RLU2",
                    RONo = "RO-W3-RLU-01", ROID = "RO-W3-RLU-01",
                    Vin = "RLU347110NN000302", PlateNo = "51B-66302",
                    CusName = "Công ty Vận tải Solati Miền Bắc", Mobile = "0988111333", Email = "vtsolati@demo.vn",
                    TradeMarkCode = "Hyundai", ModelName = "SOLATI", CheckInDate = now.AddDays(-3), Km = 18500m,
                    MaceRecomentDate = now.AddDays(10), Status = "0",
                    Remark = "Chờ gọi nhắc bảo dưỡng 20.000 km", CreatedDate = now.AddDays(-1), CreatedBy = "cvdv_02"
                }
            );
        }

        if (!db.ServiceAppointments.Any(x => x.OrgId == orgId && x.AppNo == "APP-W3-001"))
        {
            db.ServiceAppointments.Add(new ServiceAppointment
            {
                OrgId = orgId, AppNo = "APP-W3-001", DealerCode = "VN001",
                PlateNo = "29B-55301", Vin = "RLUU47110NN000301", CarID = "CAR-W3-RLUU1",
                CusID = "CUS-W3-001", CusName = "Công ty Vận tải Solati Miền Bắc", Mobile = "0988111333",
                ModelName = "SOLATI", AppTypeCode = "BD", CavityID = "K01", CVDVCode = "CVDV-01",
                AppFrom = now.AddDays(3).Date.AddHours(9), AppTo = now.AddDays(3).Date.AddHours(11),
                AppDateTime = now.AddDays(3).ToString("yyyy-MM-dd"), AppTime = "09:00",
                AppStatus = "2", Source = "CSKH", Creator = "kien",
                CusRequest = "Kiểm tra điều hòa + bảo dưỡng định kỳ",
                FirstContactDateTime = now.AddDays(-1), LastContactDateTime = now,
                CreatedDate = now.AddDays(-1)
            });
            db.AppointmentServiceItems.Add(new AppointmentServiceItem
            {
                OrgId = orgId, AppNo = "APP-W3-001", SerCode = "BD-25K", SerName = "Bảo dưỡng 25.000 km", StdManHour = 1.5m
            });
            db.AppointmentPartItems.Add(new AppointmentPartItem
            {
                OrgId = orgId, AppNo = "APP-W3-001", PartCode = "31922-2W000", PartName = "Lọc nhiên liệu chính hãng", Unit = "Cái", Quantity = 1m
            });
        }

        db.SaveChanges();
    }

    public static void MapWarrantyWave3Endpoints(this WebApplication app)
    {
        if (!DbUtil.ShouldDeferSeed(app.Configuration, app.Environment))
            EnsureWave3SchemaAndSeed(app);

        var war = app.MapGroup("/api/war").RequireAuthorization();

        // =========================================================================
        // 23. FrmWarrantyReportHTC_RLU_Search.cs — Ser_ROWarrantyReportHTC_RLU_Get / _RLUU_Get
        // =========================================================================
        war.MapGet("/report-htc-rlu/search", async (
            string? mode, string? dealerCode, string? frameNo, string? plateNo,
            DateTime? createdFrom, DateTime? createdTo, string? status,
            AppDbContext db, ITenantContext t) =>
        {
            var rluMode = string.Equals(mode, "RLUU", StringComparison.OrdinalIgnoreCase) ? "RLUU" : "RLU";
            var errCode = rluMode == "RLUU"
                ? "ErrCarSv.Ser_ROWarrantyReportHTC_RLUU_Get"
                : "ErrCarSv.Ser_ROWarrantyReportHTC_RLU_Get";

            if (createdFrom.HasValue && createdTo.HasValue && createdFrom.Value.Date > createdTo.Value.Date)
                return Results.BadRequest(new { errorCode = errCode, error = "Từ ngày không được lớn hơn đến ngày." });
            if (createdFrom.HasValue && createdFrom.Value.Date < new DateTime(2016, 1, 1))
                return Results.BadRequest(new { errorCode = errCode, error = "Ngày tìm kiếm phải từ 2016-01-01 trở đi." });

            var query = db.ServiceWarrantyClaims.Where(c => c.OrgId == t.OrgId);

            if (rluMode == "RLUU")
                query = query.Where(c => c.Vin != null && c.Vin.ToUpper().StartsWith("RLUU"));
            else
                query = query.Where(c => c.Vin != null && c.Vin.ToUpper().StartsWith("RLU") && !c.Vin.ToUpper().StartsWith("RLUU"));

            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                query = query.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                query = query.Where(c => c.Vin != null && c.Vin.ToUpper().Contains(fn));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                query = query.Where(c => c.PlateNo != null && c.PlateNo.ToUpper().Contains(pl));
            }
            if (createdFrom.HasValue)
            {
                var cf = createdFrom.Value.Date;
                query = query.Where(c => c.CreatedAt >= cf);
            }
            if (createdTo.HasValue)
            {
                var ct = createdTo.Value.Date.AddDays(1);
                query = query.Where(c => c.CreatedAt < ct);
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = Norm(status);
                query = query.Where(c => c.WarrantyStatus.ToUpper() == st);
            }

            var claims = await query
                .OrderByDescending(c => c.CreatedAt)
                .Take(500)
                .AsNoTracking().ToListAsync();

            var ids = claims.Select(c => c.Id).ToList();
            var parts = ids.Count == 0
                ? new()
                : await db.WarrantyClaimPartItems.Where(p => p.OrgId == t.OrgId && ids.Contains(p.ClaimId)).AsNoTracking().ToListAsync();
            var services = ids.Count == 0
                ? new()
                : await db.WarrantyClaimServiceItems.Where(s => s.OrgId == t.OrgId && ids.Contains(s.ClaimId)).AsNoTracking().ToListAsync();
            var dealerMap = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode.ToUpperInvariant(), d => d.DealerName);

            var partAmtMap = parts.GroupBy(p => p.ClaimId)
                .ToDictionary(g => g.Key, g => g.Sum(p => p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m)));
            var serAmtMap = services.GroupBy(s => s.ClaimId)
                .ToDictionary(g => g.Key, g => g.Sum(s => (s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m)));

            var items = claims.Select(c =>
            {
                var partAmt = partAmtMap.GetValueOrDefault(c.Id);
                var serAmt = serAmtMap.GetValueOrDefault(c.Id);
                var total = Math.Round(partAmt + serAmt, 2);
                var dc = (c.DealerCode ?? "").ToUpperInvariant();
                return new
                {
                    c.Id,
                    rowNo = c.ROWNo,
                    roNo = c.RONo,
                    dealerCode = c.DealerCode,
                    dealerName = dealerMap.GetValueOrDefault(dc, c.DealerCode ?? ""),
                    frameNo = c.Vin,
                    plateNo = c.PlateNo,
                    modelId = c.ModelID,
                    km = c.Km,
                    cusName = c.CusName,
                    cusRequest = c.CusRequest,
                    errorCodeCD = c.ErrorCodeCD,
                    errorCodePN = c.ErrorCodePN,
                    warrantyStatus = c.WarrantyStatus,
                    warrantyStatusText = WarrantyStatusTexts.GetValueOrDefault(c.WarrantyStatus, c.WarrantyStatus),
                    partAmount = Math.Round(partAmt, 2),
                    serviceAmount = Math.Round(serAmt, 2),
                    totalAmount = total,
                    htcNote = c.HtcNote,
                    createdDate = c.CreatedAt.ToString("yyyy-MM-dd")
                };
            }).ToList();

            var grandTotal = Math.Round(items.Sum(x => x.totalAmount), 2);
            return Results.Ok(new
            {
                mode = rluMode,
                count = items.Count,
                totalAmount = grandTotal,
                items,
                detailParts = parts.Select(p => new
                {
                    p.ClaimId, p.PartCode, p.PartName, p.Quantity, p.Price, p.Factor, p.Vat,
                    amount = Math.Round(p.Factor * p.Price * p.Quantity * (1m + p.Vat * 0.01m), 2),
                    p.WarrantyStatus
                }),
                detailServices = services.Select(s => new
                {
                    s.ClaimId, s.SerCode, s.SerName, s.Price, s.Factor, s.VAT,
                    amount = Math.Round((s.Factor ?? 1m) * (s.Price ?? 0m) * (1m + (s.VAT ?? 0m) * 0.01m), 2),
                    s.WarrantyStatus
                })
            });
        });

        war.MapPost("/report-htc-rlu/{id:long}/status", async (
            long id, WarRluStatusDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var nextStatus = Norm(dto.Status);
            if (nextStatus is not ("CONF" or "ACCE" or "REVERT" or "REJ"))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_ROWarrantyReport_StatusNotMatch", error = "Trạng thái đích chỉ nhận CONF | ACCE | REVERT | REJ." });

            if ((nextStatus == "REVERT" || nextStatus == "REJ") && string.IsNullOrWhiteSpace(dto.Note))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_ROWarrantyReport_StatusNotMatch", error = "Bắt buộc nhập lý do khi Hoàn trả hoặc Từ chối BCBH Solati." });

            var claim = await db.ServiceWarrantyClaims.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.Id == id);
            if (claim is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_ROWarrantyReportHTC_RLU_Get", error = "Không tìm thấy báo cáo bảo hành Solati." });

            var cur = Norm(claim.WarrantyStatus);
            var validTransition = nextStatus switch
            {
                "CONF" or "REVERT" => cur == "SENT",
                "ACCE" or "REJ" => cur is "SENT" or "CONF",
                _ => false
            };
            if (!validTransition)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_ROWarrantyReport_StatusNotMatch", error = $"Không thể chuyển trạng thái Solati từ '{cur}' sang '{nextStatus}'." });

            var who = Who(user);
            var now = DateTime.Now;
            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                claim.WarrantyStatus = nextStatus;
                if (!string.IsNullOrWhiteSpace(dto.Note))
                    claim.HtcNote = dto.Note.Trim();
                if (nextStatus is "CONF" or "ACCE")
                {
                    claim.ApprovedBy = who;
                    claim.ApprovedDate = now;
                }
                claim.LogLUBy = who;
                claim.LogLUDateTime = now;
                claim.UpdatedAt = now;

                var partItems = await db.WarrantyClaimPartItems.Where(p => p.OrgId == t.OrgId && p.ClaimId == claim.Id).ToListAsync();
                foreach (var p in partItems)
                {
                    p.WarrantyStatus = nextStatus;
                    p.LogLUDateTime = now;
                    p.LogLUBy = who;
                    p.UpdatedAt = now;
                    if (nextStatus == "ACCE") { p.ApprovedDate = now; p.ApprovedBy = who; }
                }
                var serItems = await db.WarrantyClaimServiceItems.Where(s => s.OrgId == t.OrgId && s.ClaimId == claim.Id).ToListAsync();
                foreach (var s in serItems)
                {
                    s.WarrantyStatus = nextStatus;
                    s.LogLUDateTime = now;
                    s.LogLUBy = who;
                    if (nextStatus == "ACCE") { s.ApprovedDate = now; s.ApprovedBy = who; }
                }

                db.ServiceWarrantyClaimTransactions.Add(new ServiceWarrantyClaimTransaction
                {
                    OrgId = t.OrgId,
                    ClaimId = claim.Id,
                    Creator = who,
                    CurrentStatus = nextStatus,
                    Note = dto.Note?.Trim() ?? $"Chuyển trạng thái Solati → {nextStatus}",
                    CreatedDate = now,
                    CreatedBy = who,
                    LogLUDateTime = now,
                    LogLUBy = who
                });

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new
                {
                    claim.Id,
                    rowNo = claim.ROWNo,
                    warrantyStatus = claim.WarrantyStatus,
                    warrantyStatusText = WarrantyStatusTexts.GetValueOrDefault(claim.WarrantyStatus, claim.WarrantyStatus),
                    htcNote = claim.HtcNote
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
        // 24. FrmHTCUpdateWarrantyRegistrationDate.cs — SerCarHTCUpdateWarrantyDate
        // =========================================================================
        war.MapGet("/htc-reg-date/list", async (string? frameNo, string? dealerCode, AppDbContext db, ITenantContext t) =>
        {
            var q = db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                q = q.Where(c => c.FrameNo.ToUpper().Contains(fn));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }

            var cars = await q.OrderByDescending(c => c.Id).Take(500).AsNoTracking().ToListAsync();
            var vins = cars.Select(c => c.FrameNo).Distinct().ToList();
            var logs = vins.Count == 0
                ? new()
                : await db.CarDeliveryDateHisUpds
                    .Where(h => h.OrgId == t.OrgId && vins.Contains(h.VIN))
                    .OrderByDescending(h => h.UpdDTime)
                    .Take(100)
                    .AsNoTracking().ToListAsync();

            return Results.Ok(new
            {
                count = cars.Count,
                items = cars.Select(c => new
                {
                    c.Id,
                    c.CarID,
                    frameNo = c.FrameNo,
                    plateNo = c.PlateNo,
                    dealerCode = c.DealerCode,
                    modelCode = c.ModelCode,
                    cusName = c.CusName,
                    dateBuyCar = c.DateBuyCar,
                    warrantyRegistrationDate = c.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                    warrantyExpiresDate = c.WarrantyExpiresDate?.ToString("yyyy-MM-dd"),
                    logLUBy = c.LogLUBy,
                    logLUDateTime = c.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm")
                }),
                history = logs.Select(h => new
                {
                    h.VIN,
                    oldDate = h.DeliveryDateOld?.ToString("yyyy-MM-dd"),
                    newDate = h.DeliveryDateNew?.ToString("yyyy-MM-dd"),
                    h.UpdBy,
                    updDTime = h.UpdDTime.ToString("yyyy-MM-dd HH:mm")
                })
            });
        });

        war.MapPost("/htc-reg-date/save", async (WarHtcRegDateSaveDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = (dto.Rows ?? new()).Where(r => !string.IsNullOrWhiteSpace(r.FrameNo)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate", error = "Chưa có dòng VIN cần cập nhật ngày đăng ký bảo hành." });

            var dupVin = rows.GroupBy(r => Norm(r.FrameNo)).FirstOrDefault(g => g.Count() > 1);
            if (dupVin is not null)
                return Results.BadRequest(new { errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate", error = $"Trùng số khung (VIN) '{dupVin.Key}' trong cùng danh sách cập nhật." });

            var who = Who(user);
            var now = DateTime.Now;
            var updated = new List<object>();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var r in rows)
                {
                    var vin = r.FrameNo!.Trim();
                    var regStr = (r.WarrantyRegistrationDate ?? "").Trim();
                    if (!DateTime.TryParseExact(regStr, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var regDate))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate",
                            error = $"Ngày bảo hành của VIN {vin} chưa đúng định dạng yyyy-MM-dd."
                        });
                    }
                    if (regDate.Date > now.Date)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate",
                            error = $"VIN {vin}: Ngày đăng ký bảo hành ({regDate:yyyy-MM-dd}) không được lớn hơn ngày hiện tại ({now:yyyy-MM-dd})."
                        });
                    }

                    var matchedCars = await db.ServiceCars
                        .Where(c => c.OrgId == t.OrgId && c.FrameNo.ToUpper() == vin.ToUpper())
                        .ToListAsync();
                    if (matchedCars.Count == 0)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new
                        {
                            errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate_SerCarNotFound",
                            error = $"Không tìm thấy xe với số khung (VIN) '{vin}'."
                        });
                    }

                    foreach (var car in matchedCars)
                    {
                        if (!string.IsNullOrWhiteSpace(car.DateBuyCar)
                            && DateTime.TryParse(car.DateBuyCar, out var buyDate)
                            && buyDate.Date > regDate.Date)
                        {
                            await tx.RollbackAsync();
                            db.ChangeTracker.Clear();
                            return Results.BadRequest(new
                            {
                                errorCode = "ErrCarSv.SerCarHTCUpdateWarrantyDate_InvalidWarrantyRegistrationDate",
                                error = $"VIN {vin}: Ngày đăng ký bảo hành ({regDate:yyyy-MM-dd}) không được nhỏ hơn ngày mua xe ({buyDate:yyyy-MM-dd})."
                            });
                        }

                        var oldDate = car.WarrantyRegistrationDate;
                        car.WarrantyRegistrationDate = regDate.Date;
                        if (!car.WarrantyExpiresDate.HasValue || (oldDate.HasValue && car.WarrantyExpiresDate.Value.Date <= oldDate.Value.AddYears(3).AddDays(5)))
                            car.WarrantyExpiresDate = regDate.Date.AddYears(3);
                        car.LogLUDateTime = now;
                        car.LogLUBy = who;

                        db.CarDeliveryDateHisUpds.Add(new CarDeliveryDateHisUpd
                        {
                            OrgId = t.OrgId,
                            VIN = car.FrameNo,
                            CarId = car.CarID,
                            DeliveryDateOld = oldDate,
                            DeliveryDateNew = regDate.Date,
                            UpdDTime = now,
                            UpdBy = who
                        });

                        updated.Add(new
                        {
                            frameNo = car.FrameNo,
                            oldDate = oldDate?.ToString("yyyy-MM-dd"),
                            newDate = regDate.ToString("yyyy-MM-dd")
                        });
                    }
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updatedCount = updated.Count, updated });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // 25. FrmCamExportRpt.cs — Ser_CampaignDealerRpt
        // =========================================================================
        war.MapGet("/cam-export-rpt/lookups", async (AppDbContext db, ITenantContext t) =>
        {
            var dealers = await db.Dealers
                .Where(d => d.OrgId == t.OrgId && d.FlagActive == "1")
                .OrderBy(d => d.DealerCode)
                .Select(d => new { d.DealerCode, d.DealerName })
                .ToListAsync();
            var campaigns = await db.ServiceCampaigns
                .Where(c => c.OrgId == t.OrgId)
                .OrderByDescending(c => c.CreatedAt)
                .Select(c => new { c.CamNo, c.CamName, c.ConditionDealer, c.Status })
                .ToListAsync();
            return Results.Ok(new { dealers, campaigns });
        });

        war.MapGet("/cam-export-rpt/search", async (
            string? dealerCode, string? camNo, DateTime? fromDate, DateTime? toDate,
            AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignDealerRpt", error = "Vui lòng chọn đại lý." });
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CampaignDealerRpt", error = "Từ ngày không được lớn hơn đến ngày." });

            var dc = Norm(dealerCode);
            var camQuery = db.ServiceCampaigns.Where(c => c.OrgId == t.OrgId
                && (c.ConditionDealer == null || c.ConditionDealer == "" || c.ConditionDealer.ToUpper().Contains(dc)));
            if (!string.IsNullOrWhiteSpace(camNo))
            {
                var cn = Norm(camNo);
                camQuery = camQuery.Where(c => c.CamNo.ToUpper() == cn);
            }
            var cams = await camQuery.AsNoTracking().ToListAsync();
            var camSet = cams.Select(c => c.CamNo.ToUpperInvariant()).ToHashSet();

            var roIdsWithCam = await db.RoPartItems
                .Where(p => p.OrgId == t.OrgId && p.CamID != null && p.CamID != ""
                    && (string.IsNullOrWhiteSpace(camNo) || p.CamID.ToUpper() == Norm(camNo)))
                .Select(p => p.RoId)
                .Union(db.RoServiceItems
                    .Where(s => s.OrgId == t.OrgId && s.CamID != null && s.CamID != ""
                        && (string.IsNullOrWhiteSpace(camNo) || s.CamID.ToUpper() == Norm(camNo)))
                    .Select(s => s.RoId))
                .Distinct()
                .ToListAsync();

            var roQuery = db.RepairOrders
                .Where(r => r.OrgId == t.OrgId && r.DealerCode != null && r.DealerCode.ToUpper() == dc
                    && r.Status == "FNS" && roIdsWithCam.Contains(r.Id));
            if (fromDate.HasValue)
            {
                var fd = fromDate.Value.Date;
                roQuery = roQuery.Where(r => (r.ActualDeliveryDate ?? r.CheckInDate ?? r.CreatedAt) >= fd);
            }
            if (toDate.HasValue)
            {
                var td = toDate.Value.Date.AddDays(1);
                roQuery = roQuery.Where(r => (r.ActualDeliveryDate ?? r.CheckInDate ?? r.CreatedAt) < td);
            }
            var ros = await roQuery.OrderByDescending(r => r.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var roIds = ros.Select(r => r.Id).ToList();

            var partRows = roIds.Count == 0
                ? new()
                : await db.RoPartItems
                    .Where(p => p.OrgId == t.OrgId && roIds.Contains(p.RoId) && p.CamID != null && p.CamID != "")
                    .AsNoTracking().ToListAsync();
            var serRows = roIds.Count == 0
                ? new()
                : await db.RoServiceItems
                    .Where(s => s.OrgId == t.OrgId && roIds.Contains(s.RoId) && s.CamID != null && s.CamID != "")
                    .AsNoTracking().ToListAsync();

            if (!string.IsNullOrWhiteSpace(camNo))
            {
                var cn = Norm(camNo);
                partRows = partRows.Where(p => Norm(p.CamID) == cn).ToList();
                serRows = serRows.Where(s => Norm(s.CamID) == cn).ToList();
            }
            else if (camSet.Count > 0)
            {
                partRows = partRows.Where(p => camSet.Contains(Norm(p.CamID))).ToList();
                serRows = serRows.Where(s => camSet.Contains(Norm(s.CamID))).ToList();
            }

            var matchedRoIds = partRows.Select(p => p.RoId).Concat(serRows.Select(s => s.RoId)).ToHashSet();
            var matchedRos = ros.Where(r => matchedRoIds.Contains(r.Id)).ToList();
            var roNoMap = matchedRos.ToDictionary(r => r.Id, r => r.RONo);

            var detailParts = partRows.Select(p =>
            {
                var amt = Math.Round(p.Factor * p.NeedQty * p.UnitPrice, 2);
                var vatAmt = Math.Round(amt * p.Vat * 0.01m, 2);
                return new
                {
                    p.RoId,
                    roNo = roNoMap.GetValueOrDefault(p.RoId, ""),
                    camId = p.CamID,
                    p.PartCode,
                    p.PartName,
                    p.Unit,
                    p.NeedQty,
                    p.UnitPrice,
                    p.Factor,
                    p.Vat,
                    amount = amt,
                    vatAmount = vatAmt,
                    totalWithVat = Math.Round(amt + vatAmt, 2)
                };
            }).ToList();

            var detailServices = serRows.Select(s =>
            {
                var amt = Math.Round(s.Factor * s.Price, 2);
                var vatAmt = Math.Round(amt * s.Vat * 0.01m, 2);
                return new
                {
                    s.RoId,
                    roNo = roNoMap.GetValueOrDefault(s.RoId, ""),
                    camId = s.CamID,
                    s.SerCode,
                    s.SerName,
                    s.Price,
                    s.Factor,
                    s.Vat,
                    amount = amt,
                    vatAmount = vatAmt,
                    totalWithVat = Math.Round(amt + vatAmt, 2)
                };
            }).ToList();

            var partByRo = detailParts.GroupBy(p => p.RoId).ToDictionary(g => g.Key, g => g.Sum(x => x.totalWithVat));
            var serByRo = detailServices.GroupBy(s => s.RoId).ToDictionary(g => g.Key, g => g.Sum(x => x.totalWithVat));

            var items = matchedRos.Select(r => new
            {
                r.Id,
                roNo = r.RONo,
                r.DealerCode,
                r.CusName,
                r.CusMobile,
                plateNo = r.LicensePlate,
                frameNo = r.Vin,
                r.Km,
                checkInDate = r.CheckInDate?.ToString("yyyy-MM-dd"),
                actualDeliveryDate = r.ActualDeliveryDate?.ToString("yyyy-MM-dd"),
                r.CusRequest,
                partTotal = Math.Round(partByRo.GetValueOrDefault(r.Id), 2),
                serviceTotal = Math.Round(serByRo.GetValueOrDefault(r.Id), 2),
                grandTotal = Math.Round(partByRo.GetValueOrDefault(r.Id) + serByRo.GetValueOrDefault(r.Id), 2)
            }).ToList();

            var hyundaiRoIds = matchedRos.Where(r =>
                string.Equals(r.TradeMarkCode, "Hyundai", StringComparison.OrdinalIgnoreCase)
                || Norm(r.Vin).StartsWith("RLU") || Norm(r.Vin).StartsWith("KMH")).Select(r => r.Id).ToHashSet();

            var hyundaiSummary = new
            {
                carCount = hyundaiRoIds.Count,
                partAmount = Math.Round(detailParts.Where(p => hyundaiRoIds.Contains(p.RoId)).Sum(p => p.totalWithVat), 2),
                serviceAmount = Math.Round(detailServices.Where(s => hyundaiRoIds.Contains(s.RoId)).Sum(s => s.totalWithVat), 2),
                totalAmount = Math.Round(
                    detailParts.Where(p => hyundaiRoIds.Contains(p.RoId)).Sum(p => p.totalWithVat)
                    + detailServices.Where(s => hyundaiRoIds.Contains(s.RoId)).Sum(s => s.totalWithVat), 2)
            };
            var otherSummary = new
            {
                carCount = matchedRos.Count - hyundaiRoIds.Count,
                partAmount = Math.Round(detailParts.Where(p => !hyundaiRoIds.Contains(p.RoId)).Sum(p => p.totalWithVat), 2),
                serviceAmount = Math.Round(detailServices.Where(s => !hyundaiRoIds.Contains(s.RoId)).Sum(s => s.totalWithVat), 2),
                totalAmount = Math.Round(
                    detailParts.Where(p => !hyundaiRoIds.Contains(p.RoId)).Sum(p => p.totalWithVat)
                    + detailServices.Where(s => !hyundaiRoIds.Contains(s.RoId)).Sum(s => s.totalWithVat), 2)
            };

            return Results.Ok(new
            {
                count = items.Count,
                totalPartAmount = Math.Round(detailParts.Sum(x => x.totalWithVat), 2),
                totalServiceAmount = Math.Round(detailServices.Sum(x => x.totalWithVat), 2),
                hyundaiSummary,
                otherSummary,
                items,
                detailParts,
                detailServices
            });
        });

        // =========================================================================
        // 26. FrmDealerHistoryShareDisplay.cs — SerROGetCommon & SerROServiceItemsEngineerGet
        // =========================================================================
        war.MapGet("/dealer-history-share/search", async (
            string? plateNo, string? frameNo, string? roNo, string? dealerCode,
            AppDbContext db, ITenantContext t) =>
        {
            if (string.IsNullOrWhiteSpace(plateNo) && string.IsNullOrWhiteSpace(frameNo)
                && string.IsNullOrWhiteSpace(roNo) && string.IsNullOrWhiteSpace(dealerCode))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_RO_Get", error = "Cần nhập ít nhất một tiêu chí (Biển số, VIN, Số RO hoặc Mã đại lý)." });

            var q = db.RepairOrders.Where(r => r.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                q = q.Where(r => r.LicensePlate.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                q = q.Where(r => r.Vin != null && r.Vin.ToUpper().Contains(fn));
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var rn = Norm(roNo);
                q = q.Where(r => r.RONo.ToUpper().Contains(rn));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(r => r.DealerCode != null && r.DealerCode.ToUpper() == dc);
            }

            var ros = await q.OrderByDescending(r => r.CheckInDate ?? r.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var dealerMap = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode.ToUpperInvariant(), d => d.DealerName);

            return Results.Ok(new
            {
                count = ros.Count,
                items = ros.Select(r =>
                {
                    var dc = (r.DealerCode ?? "").ToUpperInvariant();
                    return new
                    {
                        r.Id,
                        roNo = r.RONo,
                        dealerCode = r.DealerCode,
                        dealerName = dealerMap.GetValueOrDefault(dc, r.DealerCode ?? ""),
                        plateNo = r.LicensePlate,
                        frameNo = r.Vin,
                        cusName = r.CusName,
                        cusMobile = r.CusMobile,
                        km = r.Km,
                        status = r.Status,
                        cusRequest = r.CusRequest,
                        checkInDate = r.CheckInDate?.ToString("yyyy-MM-dd HH:mm"),
                        finishedDate = r.FinishedDate?.ToString("yyyy-MM-dd HH:mm"),
                        actualDeliveryDate = r.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm")
                    };
                })
            });
        });

        war.MapGet("/dealer-history-share/{roId:long}", async (long roId, string? viewerDealer, AppDbContext db, ITenantContext t) =>
        {
            var ro = await db.RepairOrders.FirstOrDefaultAsync(r => r.OrgId == t.OrgId && r.Id == roId);
            if (ro is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_RO_NotFound", error = "Không tìm thấy lệnh sửa chữa." });

            var vd = Norm(viewerDealer);
            var isOtherDealer = vd.Length > 0 && !string.Equals(Norm(ro.DealerCode), vd, StringComparison.OrdinalIgnoreCase);

            var dealer = string.IsNullOrWhiteSpace(ro.DealerCode)
                ? null
                : await db.Dealers.FirstOrDefaultAsync(d => d.OrgId == t.OrgId && d.DealerCode == ro.DealerCode);
            var car = await db.ServiceCars.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                && ((ro.CarID != null && c.CarID == ro.CarID) || (ro.Vin != null && c.FrameNo == ro.Vin)));
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId
                && ro.CusID != null && c.CusCode == ro.CusID);

            var services = await db.RoServiceItems.Where(s => s.OrgId == t.OrgId && s.RoId == ro.Id).AsNoTracking().ToListAsync();
            var parts = await db.RoPartItems.Where(p => p.OrgId == t.OrgId && p.RoId == ro.Id).AsNoTracking().ToListAsync();

            var serTotal = Math.Round(services.Sum(s => s.Amount > 0 ? s.Amount : s.Factor * s.Price * (1m + s.Vat * 0.01m)), 2);
            var partTotal = Math.Round(parts.Sum(p => p.Amount > 0 ? p.Amount : p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m)), 2);

            return Results.Ok(new
            {
                isOtherDealer,
                ro = new
                {
                    ro.Id,
                    roNo = isOtherDealer ? "******" : ro.RONo,
                    ro.DealerCode,
                    dealerName = dealer?.DealerName ?? ro.DealerCode,
                    ro.Status,
                    ro.Km,
                    ro.CusRequest,
                    advisoryCode = isOtherDealer ? "******" : ro.AdvisoryCode,
                    checkInDate = ro.CheckInDate?.ToString("yyyy-MM-dd HH:mm"),
                    actualDeliveryDate = ro.ActualDeliveryDate?.ToString("yyyy-MM-dd HH:mm")
                },
                customer = new
                {
                    cusCode = cus?.CusCode ?? ro.CusID,
                    cusName = cus?.CusName ?? ro.CusName,
                    mobile = cus?.Mobile ?? ro.CusMobile,
                    address = cus?.Address ?? ro.CusAddress
                },
                car = new
                {
                    plateNo = car?.PlateNo ?? ro.LicensePlate,
                    frameNo = car?.FrameNo ?? ro.Vin,
                    engineNo = car?.EngineNo ?? ro.EngineNo,
                    tradeMark = car?.TradeMark ?? ro.TradeMarkCode,
                    modelCode = car?.ModelCode ?? ro.ModelID,
                    colorCode = car?.ColorCode ?? ro.ColorCode,
                    warrantyRegistrationDate = car?.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                    warrantyExpiresDate = car?.WarrantyExpiresDate?.ToString("yyyy-MM-dd")
                },
                serviceTotal = serTotal,
                partTotal,
                grandTotal = Math.Round(serTotal + partTotal, 2),
                services = services.Select(s => new
                {
                    s.SerCode,
                    s.SerName,
                    s.Cause,
                    s.Result,
                    s.Engineer,
                    s.ActManHour,
                    s.Factor,
                    s.Price,
                    s.Vat,
                    amount = Math.Round(s.Amount > 0 ? s.Amount : s.Factor * s.Price * (1m + s.Vat * 0.01m), 2),
                    s.ExpenseType,
                    expenseTypeText = ExpenseTypeTexts.GetValueOrDefault(s.ExpenseType ?? "", s.ExpenseType ?? "")
                }),
                parts = parts.Select(p => new
                {
                    p.PartCode,
                    p.PartName,
                    p.Unit,
                    p.NeedQty,
                    p.UnitPrice,
                    p.Factor,
                    p.Vat,
                    amount = Math.Round(p.Amount > 0 ? p.Amount : p.Factor * p.NeedQty * p.UnitPrice * (1m + p.Vat * 0.01m), 2),
                    p.ExpenseType,
                    expenseTypeText = ExpenseTypeTexts.GetValueOrDefault(p.ExpenseType ?? "", p.ExpenseType ?? "")
                })
            });
        });

        // =========================================================================
        // 27. FrmCustomerCare24h.cs — Ser_CustomerCare24h (RO đại lý)
        // =========================================================================
        war.MapGet("/care-24h/list", async (
            string? dealerCode, string? plateNo, string? roNo, string? cusName, string? frameNo,
            string? status, string? isCall, DateTime? fromDate, DateTime? toDate,
            AppDbContext db, ITenantContext t) =>
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare72h", error = "Từ ngày không được lớn hơn đến ngày." });

            var q = db.CustomerCares.Where(c => c.OrgId == t.OrgId && c.CareType == "24h");
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                q = q.Where(c => c.PlateNo != null && c.PlateNo.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(roNo))
            {
                var rn = Norm(roNo);
                q = q.Where(c => c.RONo != null && c.RONo.ToUpper().Contains(rn));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToLower();
                q = q.Where(c => c.CusName != null && c.CusName.ToLower().Contains(cn));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                var matchedRoNos = await db.RepairOrders
                    .Where(r => r.OrgId == t.OrgId && r.Vin != null && r.Vin.ToUpper().Contains(fn))
                    .Select(r => r.RONo).ToListAsync();
                q = q.Where(c => c.RONo != null && matchedRoNos.Contains(c.RONo));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                var st = Norm(status);
                q = q.Where(c => c.Status.ToUpper() == st);
            }
            if (!string.IsNullOrWhiteSpace(isCall))
            {
                q = q.Where(c => c.IsCall == isCall.Trim());
            }
            if (fromDate.HasValue)
            {
                var fd = fromDate.Value.Date;
                q = q.Where(c => c.CreatedAt >= fd);
            }
            if (toDate.HasValue)
            {
                var td = toDate.Value.Date.AddDays(1);
                q = q.Where(c => c.CreatedAt < td);
            }

            var cares = await q.OrderByDescending(c => c.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            var roNos = cares.Where(c => !string.IsNullOrWhiteSpace(c.RONo)).Select(c => c.RONo!).Distinct().ToList();
            var roMap = roNos.Count == 0
                ? new()
                : await db.RepairOrders.Where(r => r.OrgId == t.OrgId && roNos.Contains(r.RONo))
                    .GroupBy(r => r.RONo)
                    .ToDictionaryAsync(g => g.Key, g => g.First());

            return Results.Ok(new
            {
                count = cares.Count,
                items = cares.Select(c =>
                {
                    RepairOrder? ro = null;
                    if (!string.IsNullOrWhiteSpace(c.RONo)) roMap.TryGetValue(c.RONo, out ro);
                    return new
                    {
                        c.Id,
                        c.CareNo,
                        c.DealerCode,
                        c.RONo,
                        roId = ro?.Id,
                        frameNo = ro?.Vin,
                        c.PlateNo,
                        c.CusName,
                        c.CusPhone,
                        c.Status,
                        statusText = CareStatusTexts.GetValueOrDefault(c.Status, c.Status),
                        c.IsCall,
                        c.IsFeedback,
                        c.CusFeedback,
                        contactDate = c.ContactDate?.ToString("yyyy-MM-dd"),
                        finishedDate = ro?.FinishedDate?.ToString("yyyy-MM-dd HH:mm"),
                        c.Note
                    };
                })
            });
        });

        war.MapPut("/care-24h/{careNo}", async (
            string careNo, WarCare24hUpdateDto dto, AppDbContext db, ITenantContext t) =>
        {
            var no = Norm(careNo);
            var care = await db.CustomerCares.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CareNo == no && c.CareType == "24h");
            if (care is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_CustomerCare_NotFound", error = "Không tìm thấy phiếu CSKH 24h." });

            var nextStatus = string.IsNullOrWhiteSpace(dto.Status) ? care.Status : Norm(dto.Status);
            if (!CareStatusTexts.ContainsKey(nextStatus))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare72h", error = "Trạng thái CSKH 24h không hợp lệ." });

            if ((nextStatus == "CINFB" || nextStatus == "CIFB") && !dto.ContactDate.HasValue && !care.ContactDate.HasValue)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCare72h", error = "Trạng thái đã liên hệ bắt buộc nhập ngày liên hệ." });

            // Partial PUT anti-wipe: đồng bộ IsCall/IsFeedback theo trạng thái
            care.Status = nextStatus;
            if (dto.ContactDate.HasValue)
            {
                care.ContactDate = dto.ContactDate.Value;
                care.ContactedAt = DateTime.Now;
            }
            if (nextStatus == "PEND")
            {
                care.IsCall = "0";
                care.IsFeedback = "0";
                care.ContactDate = null;
            }
            else if (nextStatus == "REJ")
            {
                care.IsCall = dto.IsCall == "1" ? "1" : "0";
                care.IsFeedback = "0";
            }
            else if (nextStatus == "CINFB")
            {
                care.IsCall = "1";
                care.IsFeedback = dto.IsFeedback ?? "0";
            }
            else if (nextStatus == "CIFB")
            {
                care.IsCall = "1";
                care.IsFeedback = "1";
            }
            if (dto.CusFeedback is not null) care.CusFeedback = dto.CusFeedback;
            if (dto.Note is not null) care.Note = dto.Note;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                care.CareNo,
                care.Status,
                statusText = CareStatusTexts.GetValueOrDefault(care.Status, care.Status),
                contactDate = care.ContactDate?.ToString("yyyy-MM-dd"),
                care.IsCall,
                care.IsFeedback,
                care.CusFeedback,
                care.Note
            });
        });

        // =========================================================================
        // 28. FrmCustomerCareMaceApointDate.cs — Ser_CustomerCareMaceApointDate_Get
        // =========================================================================
        war.MapGet("/care-mace-apoint/list", async (
            string? dealerCode, string? cusName, string? plateNo, string? frameNo, string? maceType,
            DateTime? recomentFrom, DateTime? recomentTo,
            AppDbContext db, ITenantContext t) =>
        {
            if (recomentFrom.HasValue && recomentTo.HasValue && recomentFrom.Value.Date > recomentTo.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCareMaceApointDate_Get", error = "Khoảng ngày hẹn bảo dưỡng không hợp lệ." });

            // Canonical SQL: Status == '1' AND ApointDate IS NOT NULL
            var q = db.CustomerCareMaces.Where(m => m.OrgId == t.OrgId && m.Status == "1" && m.ApointDate != null);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(m => m.DealerCode != null && m.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToLower();
                q = q.Where(m => m.CusName != null && m.CusName.ToLower().Contains(cn));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                q = q.Where(m => m.PlateNo != null && m.PlateNo.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                q = q.Where(m => m.Vin != null && m.Vin.ToUpper().Contains(fn));
            }
            if (!string.IsNullOrWhiteSpace(maceType))
            {
                q = q.Where(m => m.MaceType == maceType.Trim());
            }
            if (recomentFrom.HasValue)
            {
                var rf = recomentFrom.Value.Date;
                q = q.Where(m => m.MaceRecomentDate != null && m.MaceRecomentDate >= rf);
            }
            if (recomentTo.HasValue)
            {
                var rt = recomentTo.Value.Date.AddDays(1);
                q = q.Where(m => m.MaceRecomentDate != null && m.MaceRecomentDate < rt);
            }

            var items = await q.OrderBy(m => m.ApointDate).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(m => new
                {
                    m.Id,
                    maceId = m.MaceId ?? m.CareNo,
                    m.CareNo,
                    m.DealerCode,
                    m.CusID,
                    m.CusName,
                    m.Mobile,
                    m.Tel,
                    m.PlateNo,
                    frameNo = m.Vin,
                    m.TradeMarkCode,
                    m.ModelName,
                    m.MaceType,
                    maceTypeText = MaceTypeTexts.GetValueOrDefault(m.MaceType, m.MaceType),
                    m.Status,
                    statusText = MaceStatusTexts.GetValueOrDefault(m.Status, m.Status),
                    maceRecomentDate = m.MaceRecomentDate?.ToString("yyyy-MM-dd"),
                    apointDate = m.ApointDate?.ToString("yyyy-MM-dd"),
                    contactDate = m.ContactDate?.ToString("yyyy-MM-dd"),
                    m.Km,
                    m.RONo,
                    m.Remark
                })
            });
        });

        war.MapPost("/care-mace-apoint/{maceId}/make-appointment", async (
            string maceId, WarMaceMakeAppDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var mace = await db.CustomerCareMaces.FirstOrDefaultAsync(m =>
                m.OrgId == t.OrgId && (m.MaceId == maceId || m.CareNo == maceId));
            if (mace is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_CustomerCareMace_NotFound", error = "Thông tin nhắc bảo dưỡng không tồn tại hoặc đã bị xóa." });

            var maceKey = mace.MaceId ?? mace.CareNo;
            var existedApp = await db.ServiceAppointments.FirstOrDefaultAsync(a =>
                a.OrgId == t.OrgId && a.AppStatus != "4" && a.Source == "MACE" && a.Note != null && a.Note.Contains(maceKey));
            if (existedApp is not null)
                return Results.BadRequest(new
                {
                    errorCode = "ErrCarSv.Ser_CustomerCareMaceApointDate_Get",
                    error = $"Phiếu MACE '{maceKey}' đã có lịch hẹn '{existedApp.AppNo}'."
                });

            var appDate = dto.AppDate ?? mace.ApointDate ?? DateTime.Now.Date.AddDays(1);
            var who = Who(user);
            var now = DateTime.Now;
            var appNo = $"APP-MACE-{now:yyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                var appEntity = new ServiceAppointment
                {
                    OrgId = t.OrgId,
                    AppNo = appNo,
                    DealerCode = mace.DealerCode ?? "VN001",
                    PlateNo = mace.PlateNo,
                    Vin = mace.Vin,
                    CarID = mace.CarID,
                    CusID = mace.CusID,
                    CusName = mace.CusName,
                    Mobile = mace.Mobile ?? mace.Tel,
                    ModelName = mace.ModelName,
                    AppTypeCode = "BD",
                    AppFrom = appDate.Date.AddHours(8),
                    AppTo = appDate.Date.AddHours(10),
                    AppDateTime = appDate.ToString("yyyy-MM-dd"),
                    AppTime = string.IsNullOrWhiteSpace(dto.AppTime) ? "08:00" : dto.AppTime.Trim(),
                    AppStatus = "1",
                    Note = $"[{maceKey}] " + (dto.Note?.Trim() ?? mace.Remark ?? "Đặt lịch từ danh sách hẹn bảo dưỡng CSKH MACE"),
                    Source = "MACE",
                    Creator = who,
                    CreatedDate = now,
                    LogLUBy = who,
                    LogLUDateTime = now
                };
                db.ServiceAppointments.Add(appEntity);
                mace.ApointDate = appDate.Date;
                if (!string.IsNullOrWhiteSpace(dto.Note)) mace.Remark = dto.Note.Trim();
                mace.LogLUBy = who;
                mace.LogLUDateTime = now;

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { appNo, maceId = maceKey, apointDate = appDate.ToString("yyyy-MM-dd"), appStatus = appEntity.AppStatus });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // 29. FrmCustomerCareMaceUpdate.cs — Ser_CustomerCareMace_Update
        // =========================================================================
        war.MapGet("/care-mace/list", async (
            string? dealerCode, string? plateNo, string? frameNo, string? status, string? maceType,
            AppDbContext db, ITenantContext t) =>
        {
            var q = db.CustomerCareMaces.Where(m => m.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(m => m.DealerCode != null && m.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                q = q.Where(m => m.PlateNo != null && m.PlateNo.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(frameNo))
            {
                var fn = Norm(frameNo);
                q = q.Where(m => m.Vin != null && m.Vin.ToUpper().Contains(fn));
            }
            if (!string.IsNullOrWhiteSpace(status))
            {
                q = q.Where(m => m.Status == status.Trim());
            }
            if (!string.IsNullOrWhiteSpace(maceType))
            {
                q = q.Where(m => m.MaceType == maceType.Trim());
            }

            var items = await q.OrderByDescending(m => m.CreatedDate ?? m.CreatedAt).Take(500).AsNoTracking().ToListAsync();
            return Results.Ok(new
            {
                count = items.Count,
                items = items.Select(m => new
                {
                    m.Id,
                    maceId = m.MaceId ?? m.CareNo,
                    m.CareNo,
                    m.DealerCode,
                    m.CusID,
                    m.CusName,
                    m.Mobile,
                    m.PlateNo,
                    frameNo = m.Vin,
                    m.ModelName,
                    m.MaceType,
                    maceTypeText = MaceTypeTexts.GetValueOrDefault(m.MaceType, m.MaceType),
                    m.Status,
                    statusText = MaceStatusTexts.GetValueOrDefault(m.Status, m.Status),
                    maceRecomentDate = m.MaceRecomentDate?.ToString("yyyy-MM-dd"),
                    contactDate = m.ContactDate?.ToString("yyyy-MM-dd"),
                    apointDate = m.ApointDate?.ToString("yyyy-MM-dd"),
                    m.Remark,
                    m.LogLUBy,
                    logLUDateTime = m.LogLUDateTime?.ToString("yyyy-MM-dd HH:mm")
                })
            });
        });

        war.MapPut("/care-mace/batch", async (WarMaceBatchUpdateDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var rows = (dto.Items ?? new()).Where(x => !string.IsNullOrWhiteSpace(x.MaceId)).ToList();
            if (rows.Count == 0)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCareMace_Update", error = "Chưa chọn phiếu CSKH MACE để cập nhật." });

            var who = Who(user);
            var now = DateTime.Now;
            var updated = new List<object>();

            await using var tx = await db.Database.BeginTransactionAsync();
            try
            {
                foreach (var r in rows)
                {
                    var key = r.MaceId!.Trim();
                    var mace = await db.CustomerCareMaces.FirstOrDefaultAsync(m =>
                        m.OrgId == t.OrgId && (m.MaceId == key || m.CareNo == key));
                    if (mace is null)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.NotFound(new { errorCode = "ErrCarSv.Ser_CustomerCareMace_NotFound", error = $"Không tìm thấy phiếu MACE '{key}'." });
                    }

                    var nextStatus = string.IsNullOrWhiteSpace(r.Status) ? mace.Status : r.Status.Trim();
                    if (!MaceStatusTexts.ContainsKey(nextStatus))
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCareMace_Update", error = $"Trạng thái '{nextStatus}' không hợp lệ (chỉ chấp nhận 0/1/2)." });
                    }
                    if (nextStatus == "1" && !r.ContactDate.HasValue && !mace.ContactDate.HasValue)
                    {
                        await tx.RollbackAsync();
                        db.ChangeTracker.Clear();
                        return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_CustomerCareMace_Update", error = $"Phiếu {key}: Đã liên hệ (1) bắt buộc có Ngày liên hệ." });
                    }

                    // Partial PUT anti-wipe; khi chuyển về 0 hoặc 2 thì clear ContactDate & ApointDate
                    mace.Status = nextStatus;
                    if (nextStatus is "0" or "2")
                    {
                        mace.ContactDate = null;
                        mace.ApointDate = null;
                    }
                    else
                    {
                        if (r.ContactDate.HasValue) mace.ContactDate = r.ContactDate.Value.Date;
                        if (r.ApointDate.HasValue) mace.ApointDate = r.ApointDate.Value.Date;
                    }
                    if (r.Remark is not null) mace.Remark = r.Remark;
                    if (!string.IsNullOrWhiteSpace(r.MaceType)) mace.MaceType = r.MaceType.Trim();
                    mace.LogLUBy = who;
                    mace.LogLUDateTime = now;

                    updated.Add(new
                    {
                        maceId = mace.MaceId ?? mace.CareNo,
                        mace.Status,
                        statusText = MaceStatusTexts.GetValueOrDefault(mace.Status, mace.Status),
                        contactDate = mace.ContactDate?.ToString("yyyy-MM-dd"),
                        apointDate = mace.ApointDate?.ToString("yyyy-MM-dd"),
                        mace.Remark
                    });
                }

                await db.SaveChangesAsync();
                await tx.CommitAsync();
                return Results.Ok(new { updatedCount = updated.Count, updated });
            }
            catch
            {
                await tx.RollbackAsync();
                db.ChangeTracker.Clear();
                throw;
            }
        });

        // =========================================================================
        // 30. FrmCustomerInfoSearch.cs — SerCustomerGetByPaging
        // =========================================================================
        war.MapGet("/customer-info/search", async (
            string? cusName, string? phone, string? plateNo, string? frameNo, string? dealerCode,
            int? page, int? pageSize,
            AppDbContext db, ITenantContext t) =>
        {
            var curPage = page ?? 1;
            var curSize = pageSize ?? 30;
            if (curPage < 1 || curSize < 1 || curSize > 100)
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Get", error = "Tham số phân trang không hợp lệ (page >= 1, 1 <= pageSize <= 100)." });

            var carQ = db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            HashSet<string>? carMatchedCusIds = null;
            if (!string.IsNullOrWhiteSpace(plateNo) || !string.IsNullOrWhiteSpace(frameNo))
            {
                if (!string.IsNullOrWhiteSpace(plateNo))
                {
                    var pl = Norm(plateNo);
                    carQ = carQ.Where(c => c.PlateNo != null && c.PlateNo.ToUpper().Contains(pl));
                }
                if (!string.IsNullOrWhiteSpace(frameNo))
                {
                    var fn = Norm(frameNo);
                    carQ = carQ.Where(c => c.FrameNo.ToUpper().Contains(fn));
                }
                var ids = await carQ.Where(c => c.CusID != null).Select(c => c.CusID!).Distinct().ToListAsync();
                carMatchedCusIds = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
            }

            var q = db.ServiceCustomers.Where(c => c.OrgId == t.OrgId && c.FlagActive == "1");
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToLower();
                q = q.Where(c => c.CusName.ToLower().Contains(cn) || c.CusCode.ToLower().Contains(cn));
            }
            if (!string.IsNullOrWhiteSpace(phone))
            {
                var ph = phone.Trim();
                q = q.Where(c => (c.Mobile != null && c.Mobile.Contains(ph)) || (c.Tel != null && c.Tel.Contains(ph)) || (c.ContMobile != null && c.ContMobile.Contains(ph)));
            }
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(c => c.DealerCode != null && c.DealerCode.ToUpper() == dc);
            }
            if (carMatchedCusIds is not null)
            {
                q = q.Where(c => carMatchedCusIds.Contains(c.CusCode));
            }

            var totalCount = await q.CountAsync();
            var pageCount = totalCount == 0 ? 0 : (int)Math.Ceiling(totalCount / (double)curSize);
            var customers = await q
                .OrderByDescending(c => c.UpdatedAt)
                .Skip((curPage - 1) * curSize)
                .Take(curSize)
                .AsNoTracking().ToListAsync();

            var codes = customers.Select(c => c.CusCode).ToList();
            var cars = codes.Count == 0
                ? new()
                : await db.ServiceCars.Where(c => c.OrgId == t.OrgId && c.CusID != null && codes.Contains(c.CusID)).AsNoTracking().ToListAsync();
            var carsByCus = cars.GroupBy(c => c.CusID ?? "").ToDictionary(g => g.Key, g => g.ToList());

            return Results.Ok(new
            {
                page = curPage,
                pageSize = curSize,
                totalCount,
                pageCount,
                items = customers.Select(c =>
                {
                    var cCars = carsByCus.GetValueOrDefault(c.CusCode) ?? new List<ServiceCar>();
                    return new
                    {
                        c.Id,
                        c.CusCode,
                        c.CusName,
                        c.CusTypeID,
                        c.IsNormal,
                        c.Mobile,
                        c.Tel,
                        c.Email,
                        c.Address,
                        c.DealerCode,
                        c.TaxCode,
                        dob = c.DOB?.ToString("yyyy-MM-dd"),
                        carCount = cCars.Count,
                        plateNos = string.Join(", ", cCars.Select(x => x.PlateNo).Where(x => !string.IsNullOrWhiteSpace(x)))
                    };
                })
            });
        });

        // =========================================================================
        // 31. FrmCustomerDetailInfo.cs — SerCustomerUpdate & Ser_PlateNo_Exist
        // =========================================================================
        war.MapGet("/customer-detail/{cusCode}", async (string cusCode, AppDbContext db, ITenantContext t) =>
        {
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == cusCode && c.FlagActive == "1");
            if (cus is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDNotFound", error = $"Không tìm thấy khách hàng '{cusCode}'." });

            var cars = await db.ServiceCars
                .Where(c => c.OrgId == t.OrgId && c.CusID == cus.CusCode && c.FlagActive == "1")
                .OrderByDescending(c => c.Id)
                .AsNoTracking().ToListAsync();

            var cusTypes = await db.CustomerTypes.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => new { x.CusTypeCode, x.CusTypeName }).ToListAsync();
            var provinces = await db.MstProvinces.Where(x => x.OrgId == t.OrgId && x.FlagActive == "1")
                .Select(x => new { x.ProvinceCode, x.ProvinceName }).ToListAsync();

            return Results.Ok(new
            {
                customer = new
                {
                    cus.Id,
                    cus.CusCode,
                    cus.CusName,
                    cus.CusTypeID,
                    cus.IsNormal,
                    cus.Mobile,
                    cus.Tel,
                    cus.Email,
                    cus.Address,
                    cus.ProvinceCode,
                    cus.DistrictCode,
                    cus.DealerCode,
                    cus.TaxCode,
                    cus.IDCardNo,
                    cus.Sex,
                    dob = cus.DOB?.ToString("yyyy-MM-dd"),
                    cus.ContName,
                    cus.ContMobile,
                    cus.ContTel,
                    cus.ContEmail,
                    cus.ContAddress,
                    cus.Note
                },
                cars = cars.Select(x => new
                {
                    x.Id,
                    x.CarID,
                    x.PlateNo,
                    x.FrameNo,
                    x.EngineNo,
                    x.TradeMark,
                    x.ModelCode,
                    x.ColorCode,
                    x.ProductYear,
                    x.CurrentKm,
                    x.DealerCode,
                    warrantyRegistrationDate = x.WarrantyRegistrationDate?.ToString("yyyy-MM-dd"),
                    warrantyExpiresDate = x.WarrantyExpiresDate?.ToString("yyyy-MM-dd")
                }),
                lookups = new { cusTypes, provinces }
            });
        });

        war.MapPost("/customer-detail", async (WarCustomerDetailDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            if (string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Create", error = "Tên khách hàng là bắt buộc." });

            var code = string.IsNullOrWhiteSpace(dto.CusCode)
                ? $"CUS-{DateTime.Now:yyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}"
                : dto.CusCode.Trim();
            if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.CusCode == code))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDExist", error = $"Mã khách hàng '{code}' đã tồn tại." });
            if (!string.IsNullOrWhiteSpace(dto.IDCardNo))
            {
                var idCard = Norm(dto.IDCardNo);
                if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.IDCardNo != null && c.IDCardNo.ToUpper() == idCard))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.mycheck_Ser_Customer_ExistIDCardNo", error = $"Số CMND/CCCD '{dto.IDCardNo.Trim()}' đã tồn tại." });
            }

            var who = Who(user);
            var now = DateTime.Now;
            var cus = new ServiceCustomer
            {
                OrgId = t.OrgId,
                CusCode = code,
                CusName = dto.CusName.Trim(),
                CusTypeID = dto.CusTypeID ?? "CN",
                IsNormal = dto.IsNormal ?? "1",
                Mobile = dto.Mobile,
                Tel = dto.Tel,
                Email = dto.Email,
                Address = dto.Address,
                ProvinceCode = dto.ProvinceCode,
                DistrictCode = dto.DistrictCode,
                DealerCode = dto.DealerCode ?? "VN001",
                TaxCode = dto.TaxCode,
                IDCardNo = dto.IDCardNo,
                Sex = dto.Sex,
                DOB = dto.DOB,
                ContName = dto.ContName,
                ContMobile = dto.ContMobile,
                ContTel = dto.ContTel,
                ContEmail = dto.ContEmail,
                ContAddress = dto.ContAddress,
                Note = dto.Note,
                FlagActive = "1",
                CreatedBy = who,
                CreatedDate = now,
                LogLUBy = who,
                LogLUDateTime = now,
                UpdatedAt = now
            };
            db.ServiceCustomers.Add(cus);
            await db.SaveChangesAsync();
            return Results.Ok(new { cus.Id, cus.CusCode, cus.CusName });
        });

        war.MapPut("/customer-detail/{cusCode}", async (string cusCode, WarCustomerDetailDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == cusCode && c.FlagActive == "1");
            if (cus is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDNotFound", error = $"Không tìm thấy khách hàng '{cusCode}'." });

            if (dto.CusName is not null && string.IsNullOrWhiteSpace(dto.CusName))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_Customer_Update", error = "Tên khách hàng không được để trống." });

            if (!string.IsNullOrWhiteSpace(dto.IDCardNo))
            {
                var idCard = Norm(dto.IDCardNo);
                if (await db.ServiceCustomers.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.CusCode != cus.CusCode && c.IDCardNo != null && c.IDCardNo.ToUpper() == idCard))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.mycheck_Ser_Customer_ExistIDCardNo", error = $"Số CMND/CCCD '{dto.IDCardNo.Trim()}' đã tồn tại." });
            }

            // Partial PUT anti-wipe
            if (dto.CusName is not null) cus.CusName = dto.CusName.Trim();
            if (dto.CusTypeID is not null) cus.CusTypeID = dto.CusTypeID;
            if (dto.IsNormal is not null) cus.IsNormal = dto.IsNormal;
            if (dto.Mobile is not null) cus.Mobile = dto.Mobile;
            if (dto.Tel is not null) cus.Tel = dto.Tel;
            if (dto.Email is not null) cus.Email = dto.Email;
            if (dto.Address is not null) cus.Address = dto.Address;
            if (dto.ProvinceCode is not null) cus.ProvinceCode = dto.ProvinceCode;
            if (dto.DistrictCode is not null) cus.DistrictCode = dto.DistrictCode;
            if (dto.DealerCode is not null) cus.DealerCode = dto.DealerCode;
            if (dto.TaxCode is not null) cus.TaxCode = dto.TaxCode;
            if (dto.IDCardNo is not null) cus.IDCardNo = dto.IDCardNo;
            if (dto.Sex is not null) cus.Sex = dto.Sex;
            if (dto.DOB.HasValue) cus.DOB = dto.DOB.Value;
            if (dto.ContName is not null) cus.ContName = dto.ContName;
            if (dto.ContMobile is not null) cus.ContMobile = dto.ContMobile;
            if (dto.ContTel is not null) cus.ContTel = dto.ContTel;
            if (dto.ContEmail is not null) cus.ContEmail = dto.ContEmail;
            if (dto.ContAddress is not null) cus.ContAddress = dto.ContAddress;
            if (dto.Note is not null) cus.Note = dto.Note;

            var who = Who(user);
            var now = DateTime.Now;
            cus.LogLUBy = who;
            cus.LogLUDateTime = now;
            cus.UpdatedAt = now;
            await db.SaveChangesAsync();
            return Results.Ok(new { cus.CusCode, cus.CusName, cus.Mobile, cus.Address, cus.Note });
        });

        war.MapPost("/customer-detail/{cusCode}/cars", async (string cusCode, WarCustomerCarAddDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var cus = await db.ServiceCustomers.FirstOrDefaultAsync(c => c.OrgId == t.OrgId && c.CusCode == cusCode && c.FlagActive == "1");
            if (cus is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.Ser_Customer_CheckDB_CusIDNotFound", error = $"Không tìm thấy khách hàng '{cusCode}'." });

            if (string.IsNullOrWhiteSpace(dto.FrameNo))
                return Results.BadRequest(new { errorCode = "ErrCarSv.CarSv_Ser_CustomerCar_Create", error = "Số khung (VIN) là bắt buộc." });

            var fn = Norm(dto.FrameNo);
            if (await db.ServiceCars.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.FrameNo.ToUpper() == fn))
                return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_FrameNo_Exist", error = $"Số khung (VIN) '{dto.FrameNo.Trim()}' đã tồn tại." });

            if (!string.IsNullOrWhiteSpace(dto.PlateNo))
            {
                var pl = Norm(dto.PlateNo);
                if (await db.ServiceCars.AnyAsync(c => c.OrgId == t.OrgId && c.FlagActive == "1" && c.PlateNo != null && c.PlateNo.ToUpper() == pl))
                    return Results.BadRequest(new { errorCode = "ErrCarSv.Ser_PlateNo_Exist", error = $"Biển số xe '{dto.PlateNo.Trim()}' đã tồn tại." });
            }

            var who = Who(user);
            var now = DateTime.Now;
            var carId = $"CAR-{now:yyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4].ToUpperInvariant()}";
            var car = new ServiceCar
            {
                OrgId = t.OrgId,
                CarID = carId,
                CusID = cus.CusCode,
                CusName = cus.CusName,
                CusMobile = cus.Mobile,
                DealerCode = dto.DealerCode ?? cus.DealerCode ?? "VN001",
                FrameNo = dto.FrameNo.Trim().ToUpperInvariant(),
                PlateNo = dto.PlateNo?.Trim().ToUpperInvariant(),
                EngineNo = dto.EngineNo?.Trim(),
                TradeMark = dto.TradeMark ?? "Hyundai",
                ModelCode = dto.ModelCode,
                ColorCode = dto.ColorCode,
                ProductYear = dto.ProductYear,
                CurrentKm = dto.CurrentKm ?? 0m,
                FlagActive = "1",
                CreatedBy = who,
                CreatedDate = now,
                LogLUBy = who,
                LogLUDateTime = now
            };
            db.ServiceCars.Add(car);
            await db.SaveChangesAsync();
            return Results.Ok(new { car.Id, car.CarID, car.FrameNo, car.PlateNo, car.ModelCode });
        });

        // =========================================================================
        // 32. FrmSupport_Ser_App.cs — idocNet_Support_Ser_App_Get
        // =========================================================================
        war.MapGet("/support-ser-app/search", async (
            string? dealerCode, string? appNo, string? plateNo, string? cusName,
            string? appStatus, string? creator, DateTime? fromDate, DateTime? toDate,
            DateTime? createdDateFrom, DateTime? createdDateTo,
            AppDbContext db, ITenantContext t) =>
        {
            if (fromDate.HasValue && toDate.HasValue && fromDate.Value.Date > toDate.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.idocNet_Support_Ser_App_Get", error = "Từ ngày không được lớn hơn đến ngày." });
            if (createdDateFrom.HasValue && createdDateTo.HasValue && createdDateFrom.Value.Date > createdDateTo.Value.Date)
                return Results.BadRequest(new { errorCode = "ErrCarSv.idocNet_Support_Ser_App_Get", error = "Ngày tạo từ không được lớn hơn đến ngày." });

            var q = db.ServiceAppointments.Where(a => a.OrgId == t.OrgId);
            if (!string.IsNullOrWhiteSpace(dealerCode))
            {
                var dc = Norm(dealerCode);
                q = q.Where(a => a.DealerCode != null && a.DealerCode.ToUpper() == dc);
            }
            if (!string.IsNullOrWhiteSpace(appNo))
            {
                var an = Norm(appNo);
                q = q.Where(a => a.AppNo.ToUpper().Contains(an));
            }
            if (!string.IsNullOrWhiteSpace(plateNo))
            {
                var pl = Norm(plateNo);
                q = q.Where(a => a.PlateNo != null && a.PlateNo.ToUpper().Contains(pl));
            }
            if (!string.IsNullOrWhiteSpace(cusName))
            {
                var cn = cusName.Trim().ToLower();
                q = q.Where(a => a.CusName != null && a.CusName.ToLower().Contains(cn));
            }
            if (!string.IsNullOrWhiteSpace(appStatus))
            {
                var st = appStatus.Trim();
                q = q.Where(a => a.AppStatus == st);
            }
            if (!string.IsNullOrWhiteSpace(creator))
            {
                var cr = creator.Trim().ToLower();
                q = q.Where(a => a.Creator != null && a.Creator.ToLower().Contains(cr));
            }
            if (fromDate.HasValue)
            {
                var fd = fromDate.Value.Date;
                q = q.Where(a => a.AppFrom >= fd);
            }
            if (toDate.HasValue)
            {
                var td = toDate.Value.Date.AddDays(1);
                q = q.Where(a => a.AppFrom < td);
            }
            if (createdDateFrom.HasValue)
            {
                var cfd = createdDateFrom.Value.Date;
                q = q.Where(a => (a.CreatedDate ?? a.CreatedAt) >= cfd);
            }
            if (createdDateTo.HasValue)
            {
                var ctd = createdDateTo.Value.Date.AddDays(1);
                q = q.Where(a => (a.CreatedDate ?? a.CreatedAt) < ctd);
            }

            var apps = await q.OrderBy(a => a.AppDateTime ?? "").ThenBy(a => a.AppFrom).Take(500).AsNoTracking().ToListAsync();
            var appNos = apps.Select(a => a.AppNo).ToList();
            var serItems = appNos.Count == 0
                ? new()
                : await db.AppointmentServiceItems.Where(s => s.OrgId == t.OrgId && appNos.Contains(s.AppNo)).AsNoTracking().ToListAsync();
            var partItems = appNos.Count == 0
                ? new()
                : await db.AppointmentPartItems.Where(p => p.OrgId == t.OrgId && appNos.Contains(p.AppNo)).AsNoTracking().ToListAsync();

            var dealerMap = await db.Dealers.Where(d => d.OrgId == t.OrgId)
                .ToDictionaryAsync(d => d.DealerCode.ToUpperInvariant(), d => d.DealerName);

            return Results.Ok(new
            {
                count = apps.Count,
                items = apps.Select(a =>
                {
                    var dc = (a.DealerCode ?? "").ToUpperInvariant();
                    return new
                    {
                        a.Id,
                        a.AppNo,
                        a.DealerCode,
                        dealerName = dealerMap.GetValueOrDefault(dc, a.DealerCode ?? ""),
                        a.AppStatus,
                        appStatusText = AppStatusTexts.GetValueOrDefault(a.AppStatus, a.AppStatus),
                        a.Source,
                        appDateTime = a.AppDateTime ?? a.AppFrom.ToString("yyyy-MM-dd"),
                        appTime = a.AppTime ?? a.AppFrom.ToString("HH:mm"),
                        createdDate = (a.CreatedDate ?? a.CreatedAt).ToString("yyyy-MM-dd HH:mm"),
                        a.PlateNo,
                        a.CusName,
                        a.Mobile,
                        a.ModelName,
                        a.CVDVCode,
                        a.CavityID,
                        a.Creator,
                        a.CusRequest,
                        a.Note,
                        firstContactDateTime = a.FirstContactDateTime?.ToString("yyyy-MM-dd HH:mm"),
                        lastContactDateTime = a.LastContactDateTime?.ToString("yyyy-MM-dd HH:mm")
                    };
                }),
                serviceItems = serItems.Select(s => new { s.AppNo, s.SerCode, s.SerName, s.StdManHour, s.Note }),
                partItems = partItems.Select(p => new { p.AppNo, p.PartCode, p.PartName, p.Unit, p.Quantity, p.Note })
            });
        });

        war.MapPut("/support-ser-app/{appNo}/status", async (
            string appNo, WarSupportAppStatusDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var appEntity = await db.ServiceAppointments.FirstOrDefaultAsync(a => a.OrgId == t.OrgId && a.AppNo == appNo);
            if (appEntity is null)
                return Results.NotFound(new { errorCode = "ErrCarSv.idocNet_Support_Ser_App_Get", error = $"Không tìm thấy lịch hẹn '{appNo}'." });

            var nextStatus = string.IsNullOrWhiteSpace(dto.AppStatus) ? appEntity.AppStatus : dto.AppStatus.Trim();
            if (!AppStatusTexts.ContainsKey(nextStatus))
                return Results.BadRequest(new { errorCode = "ErrCarSv.idocNet_Support_Ser_App_Get", error = $"Trạng thái lịch hẹn '{nextStatus}' không hợp lệ (chỉ nhận 1..5)." });

            var who = Who(user);
            var now = DateTime.Now;
            // Partial PUT anti-wipe
            appEntity.AppStatus = nextStatus;
            if (dto.Note is not null) appEntity.Note = dto.Note;
            if (dto.CavityID is not null) appEntity.CavityID = dto.CavityID;
            if (!appEntity.FirstContactDateTime.HasValue) appEntity.FirstContactDateTime = now;
            appEntity.LastContactDateTime = now;
            appEntity.LogLUBy = who;
            appEntity.LogLUDateTime = now;

            await db.SaveChangesAsync();
            return Results.Ok(new
            {
                appEntity.AppNo,
                appEntity.AppStatus,
                appStatusText = AppStatusTexts.GetValueOrDefault(appEntity.AppStatus, appEntity.AppStatus),
                appEntity.Note,
                appEntity.CavityID
            });
        });
    }
}

record WarRluStatusDto(string? Status, string? Note);
record WarHtcRegDateRowDto(string? FrameNo, string? WarrantyRegistrationDate);
record WarHtcRegDateSaveDto(List<WarHtcRegDateRowDto>? Rows);
record WarCare24hUpdateDto(string? Status, DateTime? ContactDate, string? IsCall, string? IsFeedback, string? CusFeedback, string? Note);
record WarMaceMakeAppDto(DateTime? AppDate, string? AppTime, string? Note);
record WarMaceBatchItemDto(string? MaceId, string? Status, DateTime? ContactDate, DateTime? ApointDate, string? Remark, string? MaceType);
record WarMaceBatchUpdateDto(List<WarMaceBatchItemDto>? Items);
record WarCustomerDetailDto(
    string? CusCode, string? CusName, string? CusTypeID, string? IsNormal,
    string? Mobile, string? Tel, string? Email, string? Address,
    string? ProvinceCode, string? DistrictCode, string? DealerCode,
    string? TaxCode, string? IDCardNo, string? Sex, DateTime? DOB,
    string? ContName, string? ContMobile, string? ContTel, string? ContEmail,
    string? ContAddress, string? Note);
record WarCustomerCarAddDto(
    string? FrameNo, string? PlateNo, string? EngineNo, string? TradeMark,
    string? ModelCode, string? ColorCode, int? ProductYear, decimal? CurrentKm, string? DealerCode);
record WarSupportAppStatusDto(string? AppStatus, string? Note, string? CavityID);

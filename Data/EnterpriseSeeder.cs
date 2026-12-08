using Microsoft.EntityFrameworkCore;
using MiniHTC.Models;

namespace MiniHTC.Data;

/// <summary>
/// Seeder dữ liệu doanh nghiệp Hyundai Thành Công Việt Nam thực tế, idempotent tuyệt đối,
/// tương thích an toàn trên cả Neon PostgreSQL (Npgsql) lẫn SQLite.
/// Phủ đủ 7 phân hệ nghiệp vụ: Master (Đại lý, Ngân hàng, Kho, Model/Spec/Màu),
/// Sales (SO, HĐĐL, Lệnh xuất, Deal), Kho (CarVIN/MapVIN), Tài chính (PM, Bảo lãnh, Thế chấp, VAT),
/// Dịch vụ Xưởng (RO + Công việc + Phụ tùng), Bảo hành (Claims), và Chứng từ bổ sung.
/// </summary>
public static class EnterpriseSeeder
{
    /// <summary>
    /// Nạp dữ liệu mẫu thực tế một cách idempotent (chỉ thêm khi bảng mục tiêu còn trống theo OrgId).
    /// </summary>
    public static async Task SeedRichDataAsync(AppDbContext db)
    {
        var orgId = TenantContext.DefaultOrgId;
        var now = DateTime.Now;

        // 1. Đại lý Hyundai Thành Công (bổ sung từng mã còn thiếu kể cả khi DB đã có dữ liệu legacy)
        {
            var existingDealers = (await db.Dealers.Where(x => x.OrgId == orgId).Select(x => x.DealerCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var dealerDefs = new (string Code, string Name, string Prov, string Bu, string Addr, string Phone, string Signer)[]
            {
                ("HTC", "Hyundai Thành Công Việt Nam (Trụ sở)", "NB", "HTC", "KCN Gián Khẩu, Gia Viễn, Ninh Bình", "0229-3658-888", "Nguyễn Anh Tuấn"),
                ("DL-HN01", "Hyundai Đông Đô", "HN", "HTC-MB", "Số 987 Tam Trinh, Hoàng Mai, Hà Nội", "024-3686-6688", "Trần Quốc Bảo"),
                ("DL-HN02", "Hyundai Phạm Văn Đồng", "HN", "HTC-MB", "Số 138 Phạm Văn Đồng, Bắc Từ Liêm, Hà Nội", "024-3755-8899", "Lê Minh Hoàng"),
                ("DL-HN03", "Hyundai Lê Văn Lương", "HN", "HTC-MB", "Tầng 1 CT3 Lê Văn Lương, Thanh Xuân, Hà Nội", "024-3557-9988", "Phạm Thị Thu Hà"),
                ("DL-HP01", "Hyundai Hải Phòng", "HP", "HTC-MB", "Số 742 Nguyễn Văn Linh, Lê Chân, Hải Phòng", "0225-3742-888", "Vũ Đức Anh"),
                ("DL-QN01", "Hyundai Quảng Ninh", "QN", "HTC-MB", "Km 105 QL18A, Hà Khẩu, Hạ Long, Quảng Ninh", "0203-3812-666", "Đặng Xuân Trường"),
                ("DL-DN01", "Hyundai Sông Hàn", "DN", "HTC-MT", "Số 86 Duy Tân, Hải Châu, Đà Nẵng", "0236-3783-888", "Nguyễn Hữu Phước"),
                ("DL-NA01", "Hyundai Vinh", "NA", "HTC-MT", "Km3+500 Đại lộ Lê Nin, TP. Vinh, Nghệ An", "0238-3515-222", "Hoàng Văn Dũng"),
                ("DL-SG01", "Hyundai Gia Định", "HCM", "HTC-MN", "Số 94-96 Phạm Đình Hổ, Quận 6, TP.HCM", "028-3960-8888", "Lê Thanh Tùng"),
                ("DL-SG02", "Hyundai Trường Chinh", "HCM", "HTC-MN", "Số 682A Trường Chinh, Tân Bình, TP.HCM", "028-3849-6688", "Võ Thành Nhân"),
                ("DL-SG03", "Hyundai Ngọc An", "HCM", "HTC-MN", "Số 327 Quốc lộ 13, Thủ Đức, TP.HCM", "028-3727-2222", "Trần Ngọc Minh"),
                ("DL-BD01", "Hyundai Bình Dương", "BD", "HTC-MN", "Số 48A Đại lộ Bình Dương, Thuận An, Bình Dương", "0274-3766-888", "Bùi Quang Huy"),
                ("DL-CT01", "Hyundai Tây Đô", "CT", "HTC-MN", "Số 91 Cách Mạng Tháng 8, Bình Thủy, Cần Thơ", "0292-3899-666", "Huỳnh Tấn Phát")
            };

            var addedDealers = 0;
            foreach (var d in dealerDefs)
            {
                if (existingDealers.Contains(d.Code)) continue;
                db.Dealers.Add(new Dealer
                {
                    OrgId = orgId,
                    DealerCode = d.Code,
                    DealerName = d.Name,
                    ProvinceCode = d.Prov,
                    BUCode = d.Bu,
                    BuPattern = d.Bu,
                    DealerType = d.Code == "HTC" ? "HTC" : "3S",
                    Address = d.Addr,
                    DealerAddress01 = d.Addr,
                    ShowroomAddress = d.Addr,
                    GarageAddress = d.Addr,
                    Phone = d.Phone,
                    DealerPhoneNo = d.Phone,
                    Email = $"contact@{d.Code.ToLowerInvariant()}.hyundai.vn",
                    TaxCode = "2700668614",
                    Signer = d.Signer,
                    SignerPosition = "Giám đốc",
                    DirectorName = d.Signer,
                    ContactName = d.Signer,
                    FlagDealerHTC = "1",
                    FlagActive = "1",
                    Status = "1",
                    CreatedAt = now.AddDays(-90),
                    CreatedDate = now.AddDays(-90),
                    CreatedBy = "system",
                    WsUrlAddr = $"https://dms-gw.hyundai.vn/ws/{d.Code.ToLowerInvariant()}"
                });
                addedDealers++;
            }
            if (addedDealers > 0) await db.SaveChangesAsync();
        }

        // 2. Ngân hàng đối tác (6 ngân hàng)
        {
            var existingBanks = (await db.MstBanks.Where(x => x.OrgId == orgId).Select(x => x.BankCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var banks = new (string Code, string Name, string Addr)[]
            {
                ("MBB", "Ngân hàng TMCP Quân Đội (MB Bank)", "Số 18 Lê Văn Lương, Cầu Giấy, Hà Nội"),
                ("VCB", "Ngân hàng TMCP Ngoại Thương Việt Nam (Vietcombank)", "Số 198 Trần Quang Khải, Hoàn Kiếm, Hà Nội"),
                ("TCB", "Ngân hàng TMCP Kỹ Thương Việt Nam (Techcombank)", "Số 6 Quang Trung, Hoàn Kiếm, Hà Nội"),
                ("BIDV", "Ngân hàng TMCP Đầu Tư và Phát Triển VN (BIDV)", "Tháp BIDV, 194 Trần Quang Khải, Hà Nội"),
                ("VPB", "Ngân hàng TMCP Việt Nam Thịnh Vượng (VPBank)", "Số 89 Láng Hạ, Đống Đa, Hà Nội"),
                ("CTG", "Ngân hàng TMCP Công Thương Việt Nam (VietinBank)", "Số 108 Trần Hưng Đạo, Hoàn Kiếm, Hà Nội")
            };
            var addedBanks = 0;
            foreach (var b in banks)
            {
                if (existingBanks.Contains(b.Code)) continue;
                db.MstBanks.Add(new MstBank
                {
                    OrgId = orgId,
                    BankCode = b.Code,
                    BankName = b.Name,
                    Address = b.Addr,
                    BankBUCode = "HTC",
                    BankBUPattern = "HTC",
                    FlagActive = "1",
                    FlagPaymentBank = "1",
                    FlagMortageBank = "1",
                    FlagMonitorBank = "1",
                    NumberOfGuaranteeExt = 3,
                    CreatedDate = now.AddDays(-120),
                    CreatedBy = "system"
                });
                addedBanks++;
            }
            if (addedBanks > 0) await db.SaveChangesAsync();
        }

        // 3. Kho xe (6 kho vùng Bắc/Trung/Nam & Nhà máy)
        {
            var existingStorages = (await db.Storages.Where(x => x.OrgId == orgId).Select(x => x.StorageCode).ToListAsync())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stos = new (string Code, string Name, string Prov, string Type)[]
            {
                ("KHO-NM-NB", "Kho Nhà máy Hyundai Ninh Bình", "NB", "NM"),
                ("KHO-MB-01", "Kho Tổng Miền Bắc (Hải Dương)", "HD", "BT"),
                ("KHO-MT-01", "Kho Trung chuyển Miền Trung (Đà Nẵng)", "DN", "BT"),
                ("KHO-MN-01", "Kho Tổng Miền Nam (Bình Dương)", "BD", "BT"),
                ("KHO-CA-HP", "Kho Cảng Hải Phòng (CBU)", "HP", "CANG"),
                ("KHO-CA-HCM", "Kho Cảng Cát Lái (TP.HCM)", "HCM", "CANG")
            };
            var addedStos = 0;
            foreach (var s in stos)
            {
                if (existingStorages.Contains(s.Code)) continue;
                db.Storages.Add(new Storage
                {
                    OrgId = orgId,
                    StorageCode = s.Code,
                    StorageName = s.Name,
                    ProvinceCode = s.Prov,
                    StorageType = s.Type,
                    StorageAddress = s.Name,
                    FlagActive = "1",
                    CreatedDate = now.AddDays(-120),
                    CreatedBy = "system",
                    UpdatedAt = now
                });
                addedStos++;
            }
            if (addedStos > 0) await db.SaveChangesAsync();
        }

        // 4. Danh mục Model / Spec / Màu (8 dòng xe Hyundai phổ biến)
        var models = new (string Model, string Name, string Spec, string SpecDesc, string Assembly, decimal Price)[]
        {
            ("ACCENT", "Hyundai Accent", "ACC-15AT-DB", "Accent 1.5 AT Đặc biệt", "CKD", 529000000m),
            ("CRETA", "Hyundai Creta", "CRE-15AT-CC", "Creta 1.5 Cao cấp", "CKD", 699000000m),
            ("TUCSON", "Hyundai Tucson", "TUC-20AT-DB", "Tucson 2.0 Xăng Đặc biệt", "CKD", 859000000m),
            ("SANTAFE", "Hyundai Santa Fe", "STF-25AT-PR", "Santa Fe 2.5 Prestige AWD", "CKD", 1265000000m),
            ("CUSTO", "Hyundai Custin", "CUS-15T-CC", "Custin 1.5T-GDi Cao cấp", "CKD", 945000000m),
            ("STARGAZER", "Hyundai Stargazer X", "STG-15AT-X", "Stargazer X 1.5 Cao cấp", "CBU", 599000000m),
            ("IONIQ5", "Hyundai IONIQ 5", "IQ5-EV-PR", "IONIQ 5 Prestige EV", "CKD", 1450000000m),
            ("PALISADE", "Hyundai Palisade", "PLS-22D-PR", "Palisade 2.2 Diesel Prestige", "CKD", 1589000000m)
        };

        if (!await db.CarModelStds.AnyAsync(x => x.OrgId == orgId))
        {
            foreach (var m in models)
            {
                db.CarModelStds.Add(new CarModelStd
                {
                    OrgId = orgId,
                    ModelCode = m.Model,
                    ModelName = m.Name,
                    FlagBusinessPlan = "1",
                    FlagActive = "1",
                    CreatedDate = now.AddDays(-100),
                    CreatedBy = "system"
                });
                db.Masters.Add(new MasterItem
                {
                    OrgId = orgId,
                    Category = "Model",
                    Code = m.Model,
                    Name = m.Name,
                    Status = "1"
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.CarSpecs.AnyAsync(x => x.OrgId == orgId))
        {
            foreach (var m in models)
            {
                db.CarSpecs.Add(new CarSpec
                {
                    OrgId = orgId,
                    SpecCode = m.Spec,
                    ModelCode = m.Model,
                    SpecDesc = m.SpecDesc,
                    AssemblyStatus = m.Assembly,
                    NumberOfSeats = m.Model is "SANTAFE" or "CUSTO" or "STARGAZER" or "PALISADE" ? 7 : 5,
                    FlagActive = "1",
                    CreatedDate = now.AddDays(-100),
                    CreatedBy = "system"
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.MstCarColors.AnyAsync(x => x.OrgId == orgId))
        {
            var colors = new (string Code, string En, string Vn)[]
            {
                ("PW6", "White", "Trắng Ngọc Trai"),
                ("NKA", "Black", "Đen Ánh Kim"),
                ("R2T", "Red", "Đỏ Đô"),
                ("T2G", "Silver", "Bạc Titan")
            };
            foreach (var m in models)
            {
                foreach (var c in colors)
                {
                    db.MstCarColors.Add(new MstCarColor
                    {
                        OrgId = orgId,
                        ModelCode = m.Model,
                        ColorCode = c.Code,
                        ColorExtCode = c.Code,
                        ColorExtName = c.En,
                        ColorExtNameVN = c.Vn,
                        FlagActive = "1",
                        CreatedDate = now.AddDays(-100),
                        CreatedBy = "system"
                    });
                }
            }
            await db.SaveChangesAsync();
        }

        // 5. Kho xe & VIN (16 xe: 8 xe tồn kho sẵn sàng MapVIN + 8 xe đã gán đại lý/HĐ)
        if (!await db.CarVinMasters.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-SG02", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01" };
            var stoPool = new[] { "KHO-NM-NB", "KHO-MB-01", "KHO-MT-01", "KHO-MN-01" };
            var colorPool = new[] { "PW6", "NKA", "R2T", "T2G" };

            for (var i = 1; i <= 16; i++)
            {
                var m = models[(i - 1) % models.Length];
                var clr = colorPool[(i - 1) % colorPool.Length];
                var sto = stoPool[(i - 1) % stoPool.Length];
                var isFree = i <= 8;
                var dl = isFree ? "HTC" : dealerPool[(i - 9) % dealerPool.Length];
                var vin = $"RLHHTCVN2600{i:D5}";

                db.CarVinMasters.Add(new CarVinMaster
                {
                    OrgId = orgId,
                    VIN = vin,
                    CarId = isFree ? $"CAR-FREE-{i:D4}" : $"CAR-HTC-{i:D4}",
                    ModelCode = m.Model,
                    SpecCode = m.Spec,
                    ActualSpec = m.Spec,
                    RootSpec = m.Spec,
                    ColorCode = clr,
                    EngineNo = $"G4FLVN{260000 + i}",
                    KeyNo = $"KEY-{i:D4}",
                    DealerCode = dl,
                    StorageCodeCurrent = sto,
                    StorageCodeInit = sto,
                    ProductionMonth = now.ToString("yyyy-MM"),
                    VINYear = now.Year.ToString(),
                    ProductionYearActual = now.Year.ToString(),
                    UnitPriceActual = m.Price,
                    SOCode = isFree ? null : $"SO-2601-{i - 8:D3}",
                    DlrCtrNo = isFree ? null : $"DC-2601-{i - 8:D3}",
                    PackingListNo = $"PKL-26-{i:D3}",
                    FlagActive = "1",
                    VINFreeStatus = isFree ? "1" : "0",
                    SellStatus = i > 12 ? "F" : "P",
                    DeliveryStatus = i > 11 ? "A" : "P",
                    FlagDocReq = i > 11 ? "1" : "0",
                    CreatedDate = now.AddDays(-25 + i),
                    CreatedBy = "system",
                    LogLUDateTime = now,
                    LogLUBy = "system"
                });
            }
            await db.SaveChangesAsync();
        }

        // 6. Đơn đặt hàng đại lý (12 SalesOrders + SalesOrderLines)
        if (!await db.SalesOrders.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-SG02", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01", "DL-HN03", "DL-QN01", "DL-NA01", "DL-SG03" };
            var statuses = new[] { "A2", "A2", "A1", "A1", "P", "P", "A2", "A1", "P", "A2", "P", "R" };
            for (var i = 1; i <= 12; i++)
            {
                var m = models[(i - 1) % models.Length];
                var soCode = $"SO-2601-{i:D3}";
                var st = statuses[i - 1];
                var so = new SalesOrder
                {
                    OrgId = orgId,
                    SoCode = soCode,
                    SORCode = $"SOR-2601-{i:D3}",
                    DealerCode = dealerPool[i - 1],
                    OrderType = i % 3 == 0 ? "UnPlan" : "Plan",
                    PayType = i % 2 == 0 ? "BAOLANH" : "VONDAILY",
                    Status = st,
                    SPCode = "SP-2026-Q1",
                    SalesPolicy = "Chính sách Quý 1/2026",
                    ExpectedMonth = now.AddMonths(1),
                    OrderMonth = new DateTime(now.Year, now.Month, 1),
                    LatestDeliveryDate = now.AddDays(20 + i),
                    Approved1At = st is "A1" or "A2" ? now.AddDays(-5) : null,
                    Approved2At = st == "A2" ? now.AddDays(-3) : null,
                    ApprovedDate = st is "A1" or "A2" ? now.AddDays(-5) : null,
                    ApprovedDate2 = st == "A2" ? now.AddDays(-3) : null,
                    CreatedAt = now.AddDays(-15 + i)
                };
                db.SalesOrders.Add(so);
                await db.SaveChangesAsync();

                db.SalesOrderLines.Add(new SalesOrderLine
                {
                    OrgId = orgId,
                    SalesOrderId = so.Id,
                    ModelCode = m.Model,
                    SpecCode = m.Spec,
                    ColorCode = "PW6",
                    ContractType = "NORMAL",
                    YearProduction = now.Year.ToString(),
                    RequestedQuantity = 2 + (i % 3),
                    ApprovedQuantity = st is "A1" or "A2" ? 2 + (i % 3) : null,
                    RequestedDate = now.AddDays(10 + i),
                    UnitPrice = m.Price,
                    UnitPriceInit = m.Price,
                    CarId = i <= 8 ? $"CAR-HTC-{i + 8:D4}" : null
                });
            }
            await db.SaveChangesAsync();
        }

        // 7. Hợp đồng đại lý (8 DealerContracts) & Lệnh xuất xe (6 DeliveryOrders)
        if (!await db.DealerContracts.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-SG02", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01" };
            for (var i = 1; i <= 8; i++)
            {
                var m = models[(i - 1) % models.Length];
                var dcNo = $"DC-2601-{i:D3}";
                var dc = new DealerContract
                {
                    OrgId = orgId,
                    DealerContractNo = dcNo,
                    DealerContractNoUser = $"HĐĐL-{i:D3}/2026",
                    DealerCode = dealerPool[i - 1],
                    ContractDate = now.AddDays(-12 + i),
                    TotalAmount = m.Price,
                    Status = i <= 5 ? "A" : "P",
                    ApprovedAt = i <= 5 ? now.AddDays(-6) : null,
                    ApprovedBy = i <= 5 ? "kien" : null,
                    CreatedAt = now.AddDays(-12 + i)
                };
                db.DealerContracts.Add(dc);
                await db.SaveChangesAsync();

                db.DealerContractDetails.Add(new DealerContractDetail
                {
                    OrgId = orgId,
                    DealerContractId = dc.Id,
                    DealerContractNo = dcNo,
                    CarId = $"CAR-HTC-{i + 8:D4}",
                    UnitPrice = m.Price,
                    ContractDetailStatus = dc.Status
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.DeliveryOrders.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-DN01", "DL-HP01", "DL-BD01" };
            var doStatuses = new[] { "A2", "A2", "A1", "P", "P", "A2" };
            for (var i = 1; i <= 6; i++)
            {
                var m = models[(i - 1) % models.Length];
                var doNo = $"DO-2601-{i:D3}";
                var d = new DeliveryOrder
                {
                    OrgId = orgId,
                    DoNo = doNo,
                    DealerCode = dealerPool[i - 1],
                    DealerName = $"Đại lý {dealerPool[i - 1]}",
                    Status = doStatuses[i - 1],
                    TransportCompanyName = i % 2 == 0 ? "Vận tải Thành Công Logistics" : "Vận tải Bắc Nam HTC",
                    CreatedBy = "kien",
                    CreatedAt = now.AddDays(-10 + i),
                    Approved1At = doStatuses[i - 1] is "A1" or "A2" ? now.AddDays(-4) : null,
                    Approved2At = doStatuses[i - 1] == "A2" ? now.AddDays(-2) : null
                };
                db.DeliveryOrders.Add(d);
                await db.SaveChangesAsync();

                db.DeliveryOrderCars.Add(new DeliveryOrderCar
                {
                    OrgId = orgId,
                    DoId = d.Id,
                    Vin = $"RLHHTCVN2600{i + 8:D5}",
                    CarId = $"CAR-HTC-{i + 8:D4}",
                    ModelCode = m.Model,
                    ColorCode = "PW6",
                    StorageCode = "KHO-NM-NB"
                });
            }
            await db.SaveChangesAsync();
        }

        // 8. Hợp đồng nguyên tắc (4 PrincipleContracts)
        if (!await db.PrincipleContracts.AnyAsync(x => x.OrgId == orgId))
        {
            var pcDealers = new[] { "DL-HN01", "DL-SG01", "DL-DN01", "DL-HP01" };
            for (var i = 1; i <= 4; i++)
            {
                db.PrincipleContracts.Add(new PrincipleContract
                {
                    OrgId = orgId,
                    DealerCode = pcDealers[i - 1],
                    PrincipleContractNo = $"HDNT-2026-{i:D3}",
                    BankInfo = i % 2 == 0 ? "MBB - CN Hoàng Quốc Việt" : "VCB - CN Thành Công",
                    PrincipleContractDate = new DateTime(now.Year, 1, 10),
                    PrincipleContractExpectedDate = new DateTime(now.Year, 12, 31),
                    Representative = $"Giám đốc {pcDealers[i - 1]}",
                    JobTitle = "Giám đốc",
                    DealerSignStatus = i <= 2 ? "A2" : "P",
                    NPPSignStatus = i <= 2 ? "A" : "P",
                    FlagActive = "1",
                    CreateDTime = now.AddDays(-30)
                });
            }
            await db.SaveChangesAsync();
        }

        // 9. Khách hàng đại lý & Giao dịch bán lẻ (10 Deals)
        if (!await db.DealerCustomers.AnyAsync(x => x.OrgId == orgId))
        {
            var cusList = new (string Code, string Name, string Phone, string Prov)[]
            {
                ("KH-001", "Nguyễn Văn Hùng", "0912345001", "HN"),
                ("KH-002", "Trần Thị Minh Phương", "0912345002", "HN"),
                ("KH-003", "Công ty TNHH Vận tải Sao Việt", "0912345003", "HCM"),
                ("KH-004", "Lê Hoàng Nam", "0912345004", "DN"),
                ("KH-005", "Phạm Quang Vinh", "0912345005", "HP"),
                ("KH-006", "Vũ Thị Lan Anh", "0912345006", "HCM"),
                ("KH-007", "Đỗ Mạnh Cường", "0912345007", "BD"),
                ("KH-008", "Ngô Thanh Tùng", "0912345008", "CT"),
                ("KH-009", "Công ty CP Du lịch Á Đông", "0912345009", "QN"),
                ("KH-010", "Hoàng Ngọc Bích", "0912345010", "NA")
            };
            foreach (var c in cusList)
            {
                db.DealerCustomers.Add(new DealerCustomer
                {
                    OrgId = orgId,
                    CustomerCode = c.Code,
                    DealerCode = "DL-HN01",
                    CusTypeCode = c.Name.StartsWith("Công ty") ? "DOANHNGHIEP" : "CANHAN",
                    FullName = c.Name,
                    PhoneNo = c.Phone,
                    Address = $"Địa chỉ khách hàng {c.Name}",
                    ProvinceCode = c.Prov,
                    CreatedBy = "system",
                    CreatedAt = now.AddDays(-20),
                    CreatedDate = now.AddDays(-20)
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.DealerDeals.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-DN01", "DL-HP01", "DL-SG02", "DL-BD01", "DL-CT01", "DL-QN01", "DL-NA01" };
            var plates = new[] { "30K-186.88", "30K-299.15", "51K-452.19", "43A-678.90", "15K-234.56", "51L-889.01", "61K-112.34", "65A-334.55", "14A-778.12", "37K-556.78" };
            for (var i = 1; i <= 10; i++)
            {
                var m = models[(i - 1) % models.Length];
                var deal = new DealerDeal
                {
                    OrgId = orgId,
                    DealNo = $"DEAL-2601-{i:D3}",
                    DealNoUser = $"HĐBL-{i:D3}/2026",
                    DealerCode = dealerPool[i - 1],
                    CustomerCodeBuyer = $"KH-{i:D3}",
                    BankCode = i % 2 == 0 ? "MBB" : "VCB",
                    SalesType = i % 4 == 0 ? "FLEET" : "RETAIL",
                    FlagPDI = "1",
                    FlagInitDeal = "0",
                    CtmCareFlag = i <= 6 ? "1" : "0",
                    DealDate = now.AddDays(-14 + i),
                    CreatedAt = now.AddDays(-14 + i),
                    CreatedDate = now.AddDays(-14 + i),
                    CreatedBy = "kien"
                };
                db.DealerDeals.Add(deal);
                await db.SaveChangesAsync();

                db.DealerDealDetails.Add(new DealerDealDetail
                {
                    OrgId = orgId,
                    DealId = deal.Id,
                    CarId = $"CAR-HTC-{((i - 1) % 8) + 9:D4}",
                    VIN = $"RLHHTCVN2600{((i - 1) % 8) + 9:D5}",
                    PlateNo = plates[i - 1],
                    CusInvoiceNo = $"VAT-DL-{i:D4}",
                    CusInvoiceDate = now.AddDays(-10 + i),
                    Price = m.Price,
                    PriceAFVAT = m.Price * 1.1m,
                    DeliveryDate = now.AddDays(-8 + i),
                    FlagCurrent = "1",
                    DeliveryStatus = "F"
                });
            }
            await db.SaveChangesAsync();
        }

        // 10. Tài chính: Bảo lãnh ngân hàng (10 Guarantees), Phiếu thanh toán (10 PmtPayments), Thế chấp (6), Hóa đơn VAT (6)
        if (!await db.BankGuarantees.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-SG02", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01", "DL-HN03", "DL-QN01" };
            var bankPool = new[] { "MBB", "VCB", "TCB", "BIDV", "VPB", "CTG" };
            var grtTypes = new[] { "BL", "LCTC", "LCUP", "EPLC" };
            for (var i = 1; i <= 10; i++)
            {
                var st = i <= 6 ? "A" : (i <= 9 ? "P" : "R");
                var bk = bankPool[(i - 1) % bankPool.Length];
                var g = new BankGuarantee
                {
                    OrgId = orgId,
                    GuaranteeNo = $"BL-2601-{i:D3}",
                    BankGuaranteeNo = $"{bk}/2026/BL-{1000 + i}",
                    DealerCode = dealerPool[i - 1],
                    BankCode = bk,
                    BankCodeMonitor = bk,
                    BankBUCode = "HTC",
                    GuaranteeType = grtTypes[(i - 1) % grtTypes.Length],
                    Term = 45,
                    TermActual = st == "A" ? 45 : 0,
                    DateOpen = now.AddDays(-20 + i),
                    DateExpired = now.AddDays(25 + i),
                    TotalAmount = 650000000m + (i * 45000000m),
                    Status = st,
                    FlagSettled = i <= 3 ? "1" : "0",
                    DiscountPmtValue = i <= 4 ? 6500000m : null,
                    DiscountPmtDate = i <= 4 ? now.AddDays(-3) : null,
                    Fee = 3200000m,
                    CreatedAt = now.AddDays(-20 + i),
                    CreatedDate = now.AddDays(-20 + i),
                    CreatedBy = "kien",
                    ApprovedAt = st == "A" ? now.AddDays(-10 + i) : null
                };
                db.BankGuarantees.Add(g);
                await db.SaveChangesAsync();

                db.BankGuaranteeDtls.Add(new BankGuaranteeDtl
                {
                    OrgId = orgId,
                    GuaranteeId = g.Id,
                    VIN = $"RLHHTCVN2600{((i - 1) % 8) + 9:D5}",
                    GrtValue = g.TotalAmount,
                    GrtValueOrg = g.TotalAmount,
                    GrtPercent = 80m,
                    GuaranteeDetailStatus = st,
                    DateStart = g.DateOpen,
                    DateExpired = g.DateExpired
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.PmtPayments.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-SG02", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01", "DL-HN03", "DL-QN01" };
            var bankPool = new[] { "MBB", "VCB", "TCB", "BIDV", "VPB", "CTG" };
            for (var i = 1; i <= 10; i++)
            {
                var st = i <= 7 ? "A" : "P";
                var pmNo = $"PM-2601-{i:D3}";
                var amt = 580000000m + (i * 55000000m);
                db.PmtPayments.Add(new PmtPayment
                {
                    OrgId = orgId,
                    PaymentNo = pmNo,
                    BankPaymentNo = $"UNC-{bankPool[(i - 1) % bankPool.Length]}-{200 + i}",
                    DealerCode = dealerPool[i - 1],
                    BankCodeSend = bankPool[(i - 1) % bankPool.Length],
                    BankCodeReceive = "VCB",
                    Funds = i % 2 == 0 ? "BAOLANH" : "VONDAILY",
                    TotalAmount = amt,
                    PaymentStatus = st,
                    PmtBakingStatus = st == "A" ? "1" : "0",
                    CreatedDate = now.AddDays(-18 + i),
                    CreatedBy = "kien",
                    ApprovedDate = st == "A" ? now.AddDays(-8 + i) : null,
                    ApprovedBy = st == "A" ? "kien" : null
                });
                db.PmtPaymentDetails.Add(new PmtPaymentDetail
                {
                    OrgId = orgId,
                    PaymentNo = pmNo,
                    CarId = $"CAR-HTC-{((i - 1) % 8) + 9:D4}",
                    GuaranteeNo = $"BL-2601-{i:D3}",
                    DlrCtrNo = $"DC-2601-{((i - 1) % 8) + 1:D3}",
                    Amount = amt
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.BankCarMortages.AnyAsync(x => x.OrgId == orgId))
        {
            var bankPool = new[] { "MBB", "VCB", "TCB", "BIDV", "VPB", "CTG" };
            for (var i = 1; i <= 6; i++)
            {
                var m = models[(i - 1) % models.Length];
                db.BankCarMortages.Add(new BankCarMortage
                {
                    OrgId = orgId,
                    VIN = $"RLHHTCVN2600{i + 8:D5}",
                    CarId = $"CAR-HTC-{i + 8:D4}",
                    SOCode = $"SO-2601-{i:D3}",
                    DealerCode = i % 2 == 0 ? "DL-HN01" : "DL-SG01",
                    BankCode = bankPool[i - 1],
                    MortageBankCode = bankPool[i - 1],
                    ModelCode = m.Model,
                    SpecCode = m.Spec,
                    GuaranteeType = "BL",
                    DeliveryRangeType = "DlvImmediate",
                    MortageStartDate = now.AddDays(-15 + i),
                    FlagActive = i <= 4 ? "1" : "0",
                    CreatedAt = now.AddDays(-15 + i)
                });
            }
            await db.SaveChangesAsync();
        }

        if (!await db.VatHtcInvoices.AnyAsync(x => x.OrgId == orgId))
        {
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-DN01", "DL-HP01", "DL-BD01" };
            for (var i = 1; i <= 6; i++)
            {
                var code = $"VAT-HTC-2601-{i:D3}";
                var st = i <= 3 ? "A" : "P";
                db.VatHtcInvoices.Add(new VatHtcInvoice
                {
                    OrgId = orgId,
                    HTCInvoiceCode = code,
                    InvoiceIDType = "HTC",
                    InvoiceIDCode = "1C26THT",
                    SourceInvoiceCode = "INVOICEROOT",
                    VatHTCStatus = st,
                    HTCInvoiceNo = st == "A" ? $"00001{i:D2}" : null,
                    HTCInvoiceDate = st == "A" ? now.AddDays(-5 + i) : null,
                    VAT = "10",
                    BankCode = "VCB",
                    DealerCode = dealerPool[i - 1],
                    CreatedDate = now.AddDays(-8 + i),
                    CreatedBy = "kien"
                });
                db.VatHtcInvoiceDetails.Add(new VatHtcInvoiceDetail
                {
                    OrgId = orgId,
                    HTCInvoiceCode = code,
                    VIN = $"RLHHTCVN2600{i + 8:D5}",
                    HTCUnitPrice = models[(i - 1) % models.Length].Price
                });
            }
            await db.SaveChangesAsync();
        }

        // 11. Dịch vụ Xưởng: 10 Lệnh sửa chữa RO (kèm công việc & phụ tùng)
        if (!await db.RepairOrders.AnyAsync(x => x.OrgId == orgId))
        {
            var roStages = new[] { "FNS", "PAID", "CEND", "RPRD", "INGA", "HRO", "CRE", "PRT", "INGA", "PAID" };
            var plates = new[] { "30K-186.88", "30H-456.78", "51K-789.01", "43A-223.45", "15A-998.12", "51H-665.43", "61A-321.09", "29A-777.88", "30G-554.32", "51F-112.23" };
            var cusNames = new[] { "Nguyễn Văn Hùng", "Trần Thị Lan", "Lê Minh Quân", "Phạm Hải Đăng", "Vũ Ngọc Tú", "Đặng Quốc Việt", "Ngô Thu Trang", "Bùi Văn Sơn", "Hoàng Đức Mạnh", "Trịnh Thị Hoa" };
            for (var i = 1; i <= 10; i++)
            {
                var ro = new RepairOrder
                {
                    OrgId = orgId,
                    RONo = $"RO-2601-{i:D3}",
                    DealerCode = i % 2 == 0 ? "DL-SG01" : "DL-HN01",
                    LicensePlate = plates[i - 1],
                    Vin = $"RLHHTCVN2600{((i - 1) % 8) + 9:D5}",
                    CusName = cusNames[i - 1],
                    Km = $"{(i * 10000)}",
                    CheckInDate = now.AddDays(-10 + i),
                    PlanedDeliveryDate = now.AddDays(-9 + i),
                    CusRequest = i % 2 == 0 ? "Bảo dưỡng định kỳ cấp lớn" : "Kiểm tra hệ thống điều hòa & phanh",
                    CusWaiting = i % 2 == 1,
                    Status = roStages[i - 1],
                    AdvisoryCode = "CVDV-01",
                    LevelOfInspection = "1",
                    Creator = "kien",
                    CreatedAt = now.AddDays(-10 + i),
                    CreatedDate = now.AddDays(-10 + i)
                };
                db.RepairOrders.Add(ro);
                await db.SaveChangesAsync();

                db.RoServiceItems.Add(new RoServiceItem
                {
                    OrgId = orgId,
                    RoId = ro.Id,
                    SerCode = $"BD-{i * 10}K",
                    SerName = $"Bảo dưỡng định kỳ {i * 10}.000 km",
                    ROType = "BDD",
                    ExpenseType = "ROREPAIR",
                    Factor = 1,
                    Price = 650000m,
                    Vat = 10,
                    Amount = 650000m + (i * 80000m),
                    Engineer = $"KTV-0{(i % 3) + 1}"
                });
                db.RoPartItems.Add(new RoPartItem
                {
                    OrgId = orgId,
                    RoId = ro.Id,
                    PartCode = $"PT-OIL-{i:D2}",
                    PartName = "Dầu nhớt tổng hợp Hyundai XTeer 5W30",
                    Unit = "Lít",
                    NeedQty = 4,
                    UnitPrice = 210000m,
                    Factor = 1,
                    Vat = 10,
                    Amount = 840000m,
                    ExpenseType = "ROREPAIR"
                });
            }
            await db.SaveChangesAsync();
        }

        // 12. Bảo hành: 8 Yêu cầu bảo hành (WarrantyClaims)
        if (!await db.WarrantyClaims.AnyAsync(x => x.OrgId == orgId))
        {
            var wcStatuses = new[] { "Paid", "Approved", "Submitted", "Submitted", "Approved", "Rejected", "Submitted", "Paid" };
            var dealerPool = new[] { "DL-HN01", "DL-HN02", "DL-SG01", "DL-DN01", "DL-HP01", "DL-BD01", "DL-CT01", "DL-SG02" };
            var errs = new[] { "ERR-AVN-01", "ERR-AC-02", "ERR-SENS-03", "ERR-BAT-04", "ERR-STR-05", "ERR-LED-06", "ERR-BRK-07", "ERR-ECU-08" };
            for (var i = 1; i <= 8; i++)
            {
                db.WarrantyClaims.Add(new WarrantyClaimTC
                {
                    OrgId = orgId,
                    ClaimNo = $"WC-2601-{i:D3}",
                    Vin = $"RLHHTCVN2600{i + 8:D5}",
                    DealerCode = dealerPool[i - 1],
                    ErrorCode = errs[i - 1],
                    PartsCost = 1200000m + (i * 350000m),
                    LaborCost = 450000m + (i * 100000m),
                    Status = wcStatuses[i - 1],
                    Note = $"Yêu cầu bảo hành {errs[i - 1]} theo tiêu chuẩn HMC",
                    CreatedAt = now.AddDays(-12 + i),
                    DecidedAt = wcStatuses[i - 1] != "Submitted" ? now.AddDays(-4) : null
                });
            }
            await db.SaveChangesAsync();
        }

        // 13. Mẫu Email thông báo tự động (4 EmailTemplates)
        if (!await db.EmailTemplates.AnyAsync(x => x.OrgId == orgId))
        {
            db.EmailTemplates.AddRange(
                new EmailTemplate { OrgId = orgId, TempIDEmail = "EML-BD-01", DealerCode = "HTC", TempTypeEmail = "2", TempName = "Nhắc lịch bảo dưỡng định kỳ", TempSubject = "[Hyundai] Nhắc lịch bảo dưỡng xe {{BienSo}}", TempBody = "Kính gửi Quý khách {{TenKH}}, xe {{BienSo}} đã đến kỳ bảo dưỡng định kỳ.", IsActive = "1", CreatedAt = now, UpdatedAt = now },
                new EmailTemplate { OrgId = orgId, TempIDEmail = "EML-HPBD-02", DealerCode = "HTC", TempTypeEmail = "3", TempName = "Chúc mừng sinh nhật khách hàng", TempSubject = "[Hyundai] Chúc mừng sinh nhật Quý khách {{TenKH}}", TempBody = "Hyundai Thành Công kính chúc Quý khách sinh nhật vui vẻ và nhiều ưu đãi dịch vụ.", IsActive = "1", CreatedAt = now, UpdatedAt = now },
                new EmailTemplate { OrgId = orgId, TempIDEmail = "EML-RO-03", DealerCode = "HTC", TempTypeEmail = "6", TempName = "Thông báo hoàn thành sửa chữa RO", TempSubject = "[Hyundai] Xe {{BienSo}} đã hoàn tất sửa chữa", TempBody = "Lệnh sửa chữa {{RONo}} đã hoàn tất. Mời Quý khách đến nhận xe.", IsActive = "1", CreatedAt = now, UpdatedAt = now },
                new EmailTemplate { OrgId = orgId, TempIDEmail = "EML-CD-04", DealerCode = "HTC", TempTypeEmail = "1", TempName = "Thông báo chiến dịch triệu hồi / kỹ thuật", TempSubject = "[Hyundai] Thông báo chiến dịch kiểm tra miễn phí", TempBody = "Trân trọng mời Quý khách mang xe đến Đại lý Hyundai gần nhất để kiểm tra miễn phí.", IsActive = "1", CreatedAt = now, UpdatedAt = now }
            );
            await db.SaveChangesAsync();
        }
    }
}

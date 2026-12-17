using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>
/// Đảm bảo lược đồ & dữ liệu tra cứu bổ sung idempotent cho Module Service (SQLite & PostgreSQL).
/// Toàn bộ bảng lõi (OrderParts, OrderPartLines, Receptions, ReceptionFDtls, ReceptionFAttachFiles,
/// PartStockIns, PartStockInLines) đã tồn tại trong AppDbContext; lớp này chỉ đảm bảo idempotent
/// các cột cần thiết (nếu chạy trên DB cũ chưa migration) mà không chạm vào Data/Seeder.cs.
/// </summary>
public static class ServiceModuleSeeder
{
    public static async Task EnsureSchemaAsync(AppDbContext db)
    {
        var isPg = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;
        var stmts = isPg
            ? new[]
            {
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"TotalValOrderBeforeDc\" numeric NULL",
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"TotalValOrderAfterDc\" numeric NULL",
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"TotalValOrderAfterVAT\" numeric NULL",
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"LUDTime\" timestamp NULL",
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"LUBy\" text NULL",
                "ALTER TABLE public.\"OrderParts\" ADD COLUMN IF NOT EXISTS \"SupplierLUDTime\" timestamp NULL",
                "ALTER TABLE public.\"Receptions\" ADD COLUMN IF NOT EXISTS \"BodyPaintFilePath\" text NULL",
                "ALTER TABLE public.\"Receptions\" ADD COLUMN IF NOT EXISTS \"DeliveryBy\" text NULL",
                // Wave 2: đảm bảo cột idempotent cho OrderComplains & ServiceWarrantyClaims trên PostgreSQL DB cũ
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"DeliveryDateTime\" timestamp NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"DeliveryBy\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"TransportUnit\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"DeliveryLocation\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"ReceiveBy\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"AssembleDateTime\" timestamp NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"AssembleBy\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"TSTOrderComplainNo\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"TSTEmployeeCode\" text NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"LogLUDTime\" timestamp NULL",
                "ALTER TABLE public.\"OrderComplains\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"WarrantyClaimServiceItems\" ADD COLUMN IF NOT EXISTS \"ActManHour\" numeric NULL",
                "ALTER TABLE public.\"WarrantyClaimServiceItems\" ADD COLUMN IF NOT EXISTS \"StdManHour\" numeric NULL",
                "ALTER TABLE public.\"WarrantyClaimServiceItems\" ADD COLUMN IF NOT EXISTS \"ApprovedDate\" timestamp NULL",
                "ALTER TABLE public.\"WarrantyClaimServiceItems\" ADD COLUMN IF NOT EXISTS \"ApprovedBy\" text NULL",
                "ALTER TABLE public.\"WarrantyClaimPartItems\" ADD COLUMN IF NOT EXISTS \"ApprovedDate\" timestamp NULL",
                "ALTER TABLE public.\"WarrantyClaimPartItems\" ADD COLUMN IF NOT EXISTS \"ApprovedBy\" text NULL",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"PartIDError\" text NULL",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"HMCApiStatus\" text NOT NULL DEFAULT 'P'",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"ClmRcptNo\" text NULL",
                "ALTER TABLE public.\"Dealers\" ADD COLUMN IF NOT EXISTS \"WarrantyStaffInCharge\" text NULL",
                // Wave 4: đảm bảo cột idempotent cho CampaignMarketing / SerFilePathVideo / SerModelAudImage trên PostgreSQL DB cũ
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"ConditionFullVIN\" text NULL",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"Remark\" text NULL",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"CamMarketingStatus\" text NOT NULL DEFAULT 'P'",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"ApprDTime\" timestamp NULL",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"ApprBy\" text NULL",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"CampaignMarketings\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"CampaignMarketingParts\" ADD COLUMN IF NOT EXISTS \"CamMarketingPartStatus\" text NULL",
                "ALTER TABLE public.\"CampaignMarketingVins\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"CampaignMarketingVins\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"SerFilePathVideos\" ADD COLUMN IF NOT EXISTS \"Remark\" text NULL",
                "ALTER TABLE public.\"SerFilePathVideos\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"SerFilePathVideos\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"SerModelAudImages\" ADD COLUMN IF NOT EXISTS \"Remark\" text NULL",
                "ALTER TABLE public.\"SerModelAudImages\" ADD COLUMN IF NOT EXISTS \"FlagActive\" text NOT NULL DEFAULT '1'",
                "ALTER TABLE public.\"SerModelAudImages\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"SerModelAudImages\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                // Wave 5: đảm bảo cột idempotent cho TechnicalLibraries & BomLines & ServiceAppointments trên PostgreSQL DB cũ
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"Version\" text NULL",
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"ReRepairFeedback\" text NULL",
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"Type\" text NULL",
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"TechnicalLibraries\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"BomLines\" ADD COLUMN IF NOT EXISTS \"BOMCode\" text NULL",
                "ALTER TABLE public.\"BomLines\" ADD COLUMN IF NOT EXISTS \"PartCode\" text NULL",
                "ALTER TABLE public.\"MstParams\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"MstParams\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                // Wave 6: đảm bảo cột idempotent cho GroupRepairs & MstVinModelOrginals trên PostgreSQL DB cũ
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"DealerCode\" text NULL",
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"IsActive\" text NULL DEFAULT '1'",
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"CreatedDate\" timestamp NULL",
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"CreatedBy\" text NULL",
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"GroupRepairs\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
                "ALTER TABLE public.\"MstVinModelOrginals\" ADD COLUMN IF NOT EXISTS \"LogLUDateTime\" timestamp NULL",
                "ALTER TABLE public.\"MstVinModelOrginals\" ADD COLUMN IF NOT EXISTS \"LogLUBy\" text NULL",
            }
            : new[]
            {
                // SQLite idempotent ALTER TABLE cho DB cũ chưa có cột Wave 1/2/3 (bắt lỗi duplicate column)
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"TotalValOrderBeforeDc\" TEXT NULL",
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"TotalValOrderAfterDc\" TEXT NULL",
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"TotalValOrderAfterVAT\" TEXT NULL",
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"LUDTime\" TEXT NULL",
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"LUBy\" TEXT NULL",
                "ALTER TABLE \"OrderParts\" ADD COLUMN \"SupplierLUDTime\" TEXT NULL",
                "ALTER TABLE \"Receptions\" ADD COLUMN \"BodyPaintFilePath\" TEXT NULL",
                "ALTER TABLE \"Receptions\" ADD COLUMN \"DeliveryBy\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"DeliveryDateTime\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"DeliveryBy\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"TransportUnit\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"DeliveryLocation\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"ReceiveBy\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"AssembleDateTime\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"AssembleBy\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"TSTOrderComplainNo\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"TSTEmployeeCode\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"LogLUDTime\" TEXT NULL",
                "ALTER TABLE \"OrderComplains\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimServiceItems\" ADD COLUMN \"ActManHour\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimServiceItems\" ADD COLUMN \"StdManHour\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimServiceItems\" ADD COLUMN \"ApprovedDate\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimServiceItems\" ADD COLUMN \"ApprovedBy\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimPartItems\" ADD COLUMN \"ApprovedDate\" TEXT NULL",
                "ALTER TABLE \"WarrantyClaimPartItems\" ADD COLUMN \"ApprovedBy\" TEXT NULL",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"PartIDError\" TEXT NULL",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"HMCApiStatus\" TEXT NOT NULL DEFAULT 'P'",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"ClmRcptNo\" TEXT NULL",
                "ALTER TABLE \"Dealers\" ADD COLUMN \"WarrantyStaffInCharge\" TEXT NULL",
                // Wave 4: SQLite idempotent ALTER TABLE cho CampaignMarketing / SerFilePathVideo / SerModelAudImage
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"ConditionFullVIN\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"Remark\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"CamMarketingStatus\" TEXT NOT NULL DEFAULT 'P'",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"ApprDTime\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"ApprBy\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketings\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketingParts\" ADD COLUMN \"CamMarketingPartStatus\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketingVins\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"CampaignMarketingVins\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"SerFilePathVideos\" ADD COLUMN \"Remark\" TEXT NULL",
                "ALTER TABLE \"SerFilePathVideos\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"SerFilePathVideos\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"SerModelAudImages\" ADD COLUMN \"Remark\" TEXT NULL",
                "ALTER TABLE \"SerModelAudImages\" ADD COLUMN \"FlagActive\" TEXT NOT NULL DEFAULT '1'",
                "ALTER TABLE \"SerModelAudImages\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"SerModelAudImages\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                // Wave 5: SQLite idempotent ALTER TABLE cho TechnicalLibraries, BomLines, MstParams
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"Version\" TEXT NULL",
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"ReRepairFeedback\" TEXT NULL",
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"Type\" TEXT NULL",
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"CreatedDate\" TEXT NULL",
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"TechnicalLibraries\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"BomLines\" ADD COLUMN \"BOMCode\" TEXT NULL",
                "ALTER TABLE \"BomLines\" ADD COLUMN \"PartCode\" TEXT NULL",
                "ALTER TABLE \"MstParams\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"MstParams\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                // Wave 6: SQLite idempotent ALTER TABLE cho GroupRepairs & MstVinModelOrginals
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"DealerCode\" TEXT NULL",
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"IsActive\" TEXT NULL DEFAULT '1'",
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"CreatedDate\" TEXT NULL",
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"CreatedBy\" TEXT NULL",
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"GroupRepairs\" ADD COLUMN \"LogLUBy\" TEXT NULL",
                "ALTER TABLE \"MstVinModelOrginals\" ADD COLUMN \"LogLUDateTime\" TEXT NULL",
                "ALTER TABLE \"MstVinModelOrginals\" ADD COLUMN \"LogLUBy\" TEXT NULL",
            };

        foreach (var sql in stmts)
        {
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] ServiceModuleSeeder non-critical fallback: {ex.Message}"); }
        }

        // Bổ sung danh mục nền Wave 2 idempotent (chỉ thêm khi bảng trống) để UI dropdown sẵn dữ liệu
        try
        {
            var orgId = await db.Orgs.Select(o => o.Id).FirstOrDefaultAsync();
            if (orgId == Guid.Empty) orgId = TenantContext.DefaultOrgId;
            if (orgId != Guid.Empty)
            {
                if (!await db.MstOrderComplainTypes.AnyAsync(x => x.OrgId == orgId))
                {
                    db.MstOrderComplainTypes.AddRange(
                        new Models.MstOrderComplainType { OrgId = orgId, OrderComplainType = "1", OrderComplainTypeName = "Hư hỏng / Lỗi chất lượng vật tư", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstOrderComplainType { OrgId = orgId, OrderComplainType = "2", OrderComplainTypeName = "Thiếu / Sai số lượng khi giao nhận (cảnh báo > 3 ngày)", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstOrderComplainType { OrgId = orgId, OrderComplainType = "3", OrderComplainTypeName = "Sai mã vật tư / Không đúng đơn hàng", FlagActive = "1", CreatedBy = "SEED" }
                    );
                }

                if (!await db.MstOrderComplainImageTypes.AnyAsync(x => x.OrgId == orgId))
                {
                    db.MstOrderComplainImageTypes.AddRange(
                        new Models.MstOrderComplainImageType { OrgId = orgId, OrderComplainImageType = "TEMP", OrderComplainImageName = "Ảnh tem nhãn phụ tùng", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstOrderComplainImageType { OrgId = orgId, OrderComplainImageType = "BROKEN", OrderComplainImageName = "Ảnh chi tiết hư hỏng", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstOrderComplainImageType { OrgId = orgId, OrderComplainImageType = "DOC", OrderComplainImageName = "Biên bản giao nhận / Chứng từ", FlagActive = "1", CreatedBy = "SEED" }
                    );
                }

                if (!await db.ROWarrantyTypes.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ROWarrantyTypes.AddRange(
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "1", ROWTypeCode = "SB", ROWTypeName = "Bảo hành sau bán", ROWTypeDtlCode = "W", ROWTypeDtlName = "Bảo hành thông thường", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "2", ROWTypeCode = "SB", ROWTypeName = "Bảo hành sau bán", ROWTypeDtlCode = "A", ROWTypeDtlName = "Bảo hành AVN", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "3", ROWTypeCode = "SB", ROWTypeName = "Bảo hành sau bán", ROWTypeDtlCode = "B", ROWTypeDtlName = "Bảo hành Ắc quy", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "4", ROWTypeCode = "PT", ROWTypeName = "Bảo hành phụ tùng", ROWTypeDtlCode = "S", ROWTypeDtlName = "Phụ tùng thay thế", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "5", ROWTypeCode = "BT", ROWTypeName = "Bản tin / Chiến dịch", ROWTypeDtlCode = "C", ROWTypeDtlName = "Bản tin kỹ thuật (Bulletin)", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ROWarrantyType { OrgId = orgId, ROWTID = "6", ROWTypeCode = "TC", ROWTypeName = "Bảo hành thiện chí", ROWTypeDtlCode = "R", ROWTypeDtlName = "Thiện chí HTC", FlagActive = "1", CreatedBy = "SEED" }
                    );
                }

                // Wave 3: bổ sung danh mục nền idempotent cho KTV / Loại công việc / Loại KH nếu trống
                if (!await db.MstStaffs.AnyAsync(x => x.OrgId == orgId))
                {
                    db.MstStaffs.AddRange(
                        new Models.MstStaff { OrgId = orgId, StaffCode = "BDN", StaffName = "Bảo dưỡng nhanh", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstStaff { OrgId = orgId, StaffCode = "SCC", StaffName = "KTV Sửa chữa chung", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstStaff { OrgId = orgId, StaffCode = "KTVD", StaffName = "KTV Đồng", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.MstStaff { OrgId = orgId, StaffCode = "KTVS", StaffName = "KTV Sơn", FlagActive = "1", CreatedBy = "SEED" }
                    );
                }

                // Wave 4: bổ sung danh mục nền idempotent cho đầu mục ảnh TN-GX, model chuẩn, video tư vấn nếu trống
                if (!await db.ReceptionFAudTypeMsts.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ReceptionFAudTypeMsts.AddRange(
                        new Models.ReceptionFAudTypeMst { OrgId = orgId, ReceptionFAudType = "BODYPAINT", ReceptionFAudTypeName = "Thân vỏ & Sơn (Body/Paint)", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ReceptionFAudTypeMst { OrgId = orgId, ReceptionFAudType = "KHOANGLAI", ReceptionFAudTypeName = "Khoang lái & Táp lô", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ReceptionFAudTypeMst { OrgId = orgId, ReceptionFAudType = "KHOANGDONGCO", ReceptionFAudTypeName = "Khoang động cơ", FlagActive = "1", CreatedBy = "SEED" },
                        new Models.ReceptionFAudTypeMst { OrgId = orgId, ReceptionFAudType = "LOPXE", ReceptionFAudTypeName = "Lốp & Mâm xe", FlagActive = "1", CreatedBy = "SEED" }
                    );
                }

                if (!await db.CarModelStds.AnyAsync(x => x.OrgId == orgId))
                {
                    db.CarModelStds.AddRange(
                        new Models.CarModelStd { OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent", FlagActive = "1", FlagBusinessPlan = "1", CreatedBy = "SEED" },
                        new Models.CarModelStd { OrgId = orgId, ModelCode = "TUCSON", ModelName = "Hyundai Tucson", FlagActive = "1", FlagBusinessPlan = "1", CreatedBy = "SEED" },
                        new Models.CarModelStd { OrgId = orgId, ModelCode = "SANTAFE", ModelName = "Hyundai Santa Fe", FlagActive = "1", FlagBusinessPlan = "1", CreatedBy = "SEED" },
                        new Models.CarModelStd { OrgId = orgId, ModelCode = "CRETA", ModelName = "Hyundai Creta", FlagActive = "1", FlagBusinessPlan = "1", CreatedBy = "SEED" }
                    );
                }

                if (!await db.SerFilePathVideos.AnyAsync(x => x.OrgId == orgId))
                {
                    db.SerFilePathVideos.AddRange(
                        new Models.SerFilePathVideo { OrgId = orgId, FilePathVideoCode = "VID-BD10K", FilePathVideoName = "Quy trình bảo dưỡng cấp 10.000km", FilePathVideo = "https://cdn.hyundai.vn/videos/bd-10k.mp4", FilePathAvatar = "https://cdn.hyundai.vn/img/bd-10k.jpg", IdxView = 1, FlagActive = "1", Remark = "Video tư vấn chuẩn HTC", LogLUBy = "SEED", LogLUDateTime = DateTime.Now },
                        new Models.SerFilePathVideo { OrgId = orgId, FilePathVideoCode = "VID-PHANH", FilePathVideoName = "Kiểm tra & bảo dưỡng hệ thống phanh", FilePathVideo = "https://cdn.hyundai.vn/videos/phanh.mp4", FilePathAvatar = "https://cdn.hyundai.vn/img/phanh.jpg", IdxView = 2, FlagActive = "1", Remark = "Tư vấn thay má phanh", LogLUBy = "SEED", LogLUDateTime = DateTime.Now }
                    );
                }

                if (!await db.SerModelAudImages.AnyAsync(x => x.OrgId == orgId))
                {
                    db.SerModelAudImages.AddRange(
                        new Models.SerModelAudImage { OrgId = orgId, ModelCode = "ACCENT", ReceptionFAudType = "BODYPAINT", FilePath = "/assets/aud/accent_body.png", FlagActive = "1", Remark = "Sơ đồ thân vỏ Accent", LogLUBy = "SEED", LogLUDateTime = DateTime.Now },
                        new Models.SerModelAudImage { OrgId = orgId, ModelCode = "TUCSON", ReceptionFAudType = "BODYPAINT", FilePath = "/assets/aud/tucson_body.png", FlagActive = "1", Remark = "Sơ đồ thân vỏ Tucson", LogLUBy = "SEED", LogLUDateTime = DateTime.Now }
                    );
                }

                // Wave 5: bổ sung tham số hiển thị trạng thái dịch vụ (FlagDangSua/FlagChoGiaoXe/FlagTamDung) & thư viện kỹ thuật mẫu nếu trống
                var defaultDealer = await db.Dealers.Where(d => d.OrgId == orgId).Select(d => d.DealerCode).FirstOrDefaultAsync() ?? "HTC01";
                var existingParams = await db.MstParams.Where(x => x.OrgId == orgId && x.ParamType == "Optional").Select(x => x.ParamCode.ToUpper()).ToListAsync();
                foreach (var code in new[] { "FlagDangSua", "FlagChoGiaoXe", "FlagTamDung" })
                {
                    if (!existingParams.Contains(code.ToUpperInvariant()))
                    {
                        db.MstParams.Add(new Models.MstParam
                        {
                            OrgId = orgId,
                            DealerCode = defaultDealer,
                            ParamCode = code,
                            ParamType = "Optional",
                            ParamValue = "1",
                            Description = $"Cờ hiển thị {code} trên bảng trạng thái dịch vụ",
                            LogLUBy = "SEED",
                            LogLUDateTime = DateTime.Now
                        });
                    }
                }

                if (!await db.TechnicalLibraries.AnyAsync(x => x.OrgId == orgId))
                {
                    db.TechnicalLibraries.AddRange(
                        new Models.TechnicalLibrary
                        {
                            OrgId = orgId,
                            TechnicalLibraryCode = "TL-W5-001",
                            Type = "1",
                            DealerCode = defaultDealer,
                            PlateNo = "30A-12345",
                            Version = "1.5 AT",
                            Gear = "AT 6 cấp",
                            Engine = "Smartstream G1.5",
                            Model = "ACCENT",
                            ReRepairType = "Động cơ",
                            ReRepairRemark = "Rung giật nhẹ ở vòng tua thấp khi bật điều hòa",
                            ReRepairReason = "Bẩn họng ga và bugi đánh lửa yếu",
                            ReRepairFeedback = "Khách hàng xác nhận hết rung sau khi vệ sinh & cân chỉnh",
                            ReRepairSolution = "Vệ sinh họng ga, kiểm tra khe hở bugi và reset ECU",
                            ExclusionTest = "Đã kiểm tra áp suất nhiên liệu và bobine đạt chuẩn",
                            IsActive = "1",
                            CreatedBy = "SEED",
                            CreatedDate = DateTime.Now,
                            CreatedAt = DateTime.Now
                        },
                        new Models.TechnicalLibrary
                        {
                            OrgId = orgId,
                            TechnicalLibraryCode = "TL-W5-002",
                            Type = "0",
                            DealerCode = defaultDealer,
                            PlateNo = "29A-88868",
                            Version = "2.0 Turbo",
                            Gear = "8DCT",
                            Engine = "Theta II 2.0",
                            Model = "TUCSON",
                            ReRepairType = "Hệ thống phanh",
                            ReRepairRemark = "Có tiếng kêu rít nhẹ khi rà phanh tốc độ chậm",
                            ReRepairReason = "Bề mặt má phanh bám bụi và đĩa phanh có gờ nhẹ",
                            ReRepairFeedback = "Hoạt động êm ái sau khi bảo dưỡng cụm phanh",
                            ReRepairSolution = "Vệ sinh cụm phanh, vớt láng nhẹ đĩa phanh và bôi mỡ đồng chốt trượt",
                            ExclusionTest = "Kiểm tra độ dày má phanh > 6mm, dầu phanh đạt chuẩn DOT4",
                            IsActive = "1",
                            CreatedBy = "SEED",
                            CreatedDate = DateTime.Now,
                            CreatedAt = DateTime.Now
                        }
                    );
                }

                // Wave 6: bổ sung idempotent MCC/DateMCC, GroupRepairs, MstVinModelOrginals nếu trống
                var existingMcc = await db.MstParams.Where(x => x.OrgId == orgId && x.ParamType == "MCC" && x.DealerCode == defaultDealer)
                    .Select(x => x.ParamCode.ToUpper()).ToListAsync();
                if (!existingMcc.Contains("MCC"))
                {
                    db.MstParams.Add(new Models.MstParam { OrgId = orgId, DealerCode = defaultDealer, ParamCode = "MCC", ParamType = "MCC", ParamValue = "FIFO", Description = "Phương pháp tính giá vốn kho phụ tùng", LogLUBy = "SEED", LogLUDateTime = DateTime.Now });
                }
                if (!existingMcc.Contains("DATEMCC"))
                {
                    db.MstParams.Add(new Models.MstParam { OrgId = orgId, DealerCode = defaultDealer, ParamCode = "DateMCC", ParamType = "MCC", ParamValue = "", Description = "Thời điểm tính giá vốn kho phụ tùng", LogLUBy = "SEED", LogLUDateTime = DateTime.Now });
                }
                if (!await db.GroupRepairs.AnyAsync(x => x.OrgId == orgId))
                {
                    db.GroupRepairs.AddRange(
                        new Models.GroupRepair { OrgId = orgId, GroupRNo = "TO-SCC", GroupRName = "Tổ Sửa chữa chung", DealerCode = defaultDealer, Note = "Tổ kỹ thuật bảo dưỡng và sửa chữa chung", IsActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now, LogLUBy = "SEED", LogLUDateTime = DateTime.Now },
                        new Models.GroupRepair { OrgId = orgId, GroupRNo = "TO-DS", GroupRName = "Tổ Đồng Sơn", DealerCode = defaultDealer, Note = "Tổ kỹ thuật thân vỏ và sơn", IsActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now, LogLUBy = "SEED", LogLUDateTime = DateTime.Now }
                    );
                }
                if (!await db.MstVinModelOrginals.AnyAsync(x => x.OrgId == orgId))
                {
                    db.MstVinModelOrginals.AddRange(
                        new Models.MstVinModelOrginal { OrgId = orgId, VINCode = "KMJW", ModelCode = "STAREX", OrginalCode = "HMC", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now, LogLUBy = "SEED", LogLUDateTime = DateTime.Now },
                        new Models.MstVinModelOrginal { OrgId = orgId, VINCode = "RLUD", ModelCode = "ACCENT", OrginalCode = "HTMV", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now, LogLUBy = "SEED", LogLUDateTime = DateTime.Now },
                        new Models.MstVinModelOrginal { OrgId = orgId, VINCode = "MALA", ModelCode = "GRANDI10", OrginalCode = "HMI", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now, LogLUBy = "SEED", LogLUDateTime = DateTime.Now }
                    );
                }

                // Wave 6 FINAL: dữ liệu nền Clean-DB idempotent cho Dealers, SysUsers, Parts, Customers, Cars, ROs, Warranty, Stock
                if (!await db.Dealers.AnyAsync(x => x.OrgId == orgId))
                {
                    db.Dealers.AddRange(
                        new Models.Dealer { OrgId = orgId, DealerCode = "HTC", DealerName = "Hyundai Thành Công (HTC)", FlagDirect = "1", FlagActive = "1", FlagDealerHTC = "0", Status = "1" },
                        new Models.Dealer { OrgId = orgId, DealerCode = "VN054", DealerName = "Hyundai Đông Đô", FlagDirect = "0", FlagActive = "1", FlagDealerHTC = "1", Status = "1", Address = "Hà Nội", Phone = "02437668899" },
                        new Models.Dealer { OrgId = orgId, DealerCode = "VN055", DealerName = "Hyundai Giải Phóng", FlagDirect = "0", FlagActive = "1", FlagDealerHTC = "1", Status = "1", Address = "Hà Nội", Phone = "02438645566" }
                    );
                    await db.SaveChangesAsync();
                }

                if (!await db.SysUsers.AnyAsync(x => x.OrgId == orgId))
                {
                    db.SysUsers.AddRange(
                        new Models.SysUser { OrgId = orgId, UserCode = "kien", UserName = "Kien", DealerCode = "HTC", FlagSysAdmin = "1", FlagActive = "1" },
                        new Models.SysUser { OrgId = orgId, UserCode = "dl_vn054", UserName = "Dealer VN054", DealerCode = "VN054", FlagSysAdmin = "0", FlagActive = "1" }
                    );
                }

                if (!await db.ServiceTradeMarks.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ServiceTradeMarks.Add(new Models.ServiceTradeMark { OrgId = orgId, TradeMarkCode = "HYUNDAI", TradeMarkName = "Hyundai", DealerCode = "VN054", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now });
                }

                if (!await db.ServiceModels.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ServiceModels.AddRange(
                        new Models.ServiceModel { OrgId = orgId, ModelCode = "ACCENT", ModelName = "Hyundai Accent", TradeMarkCode = "HYUNDAI", DealerCode = "VN054", FlagActive = "1", IsActive = "1" },
                        new Models.ServiceModel { OrgId = orgId, ModelCode = "STAREX", ModelName = "Hyundai Starex", TradeMarkCode = "HYUNDAI", DealerCode = "VN054", FlagActive = "1", IsActive = "1" }
                    );
                }

                if (!await db.SerMstSuppliers.AnyAsync(x => x.OrgId == orgId))
                {
                    db.SerMstSuppliers.Add(new Models.SerMstSupplier { OrgId = orgId, SupplierID = "SUP-TST", SupplierCode = "TST", SupplierName = "HTC Phụ Tùng Chính Hãng", DealerCode = "VN054", FlagActive = "1" });
                }

                if (!await db.ServiceParts.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ServiceParts.AddRange(
                        new Models.ServicePart { OrgId = orgId, PartID = "PT001", PartCode = "26300-35505", PartName = "Lọc dầu động cơ", EngName = "Oil Filter", Unit = "Cái", Price = 180000m, Cost = 120000m, VAT = 10m, Quantity = 25m, MinQuantity = 5m, DealerCode = "VN054", Location = "K1-A1", Model = "ACCENT", FlagActive = "1" },
                        new Models.ServicePart { OrgId = orgId, PartID = "PT002", PartCode = "28113-H8100", PartName = "Lọc gió động cơ", EngName = "Air Filter", Unit = "Cái", Price = 290000m, Cost = 200000m, VAT = 10m, Quantity = 12m, MinQuantity = 4m, DealerCode = "VN055", Location = "K2-B1", Model = "ACCENT", FlagActive = "1" }
                    );
                }

                if (!await db.SerInvStockBalances.AnyAsync(x => x.OrgId == orgId))
                {
                    db.SerInvStockBalances.AddRange(
                        new Models.SerInvStockBalance { OrgId = orgId, StockBalanceID = "SB-01", DealerCode = "VN054", PartID = "PT001", LocationCode = "K1-A1", LocationID = "LOC1", InStockQuantity = 25m, CreatedBy = "SEED", CreatedDate = DateTime.Now },
                        new Models.SerInvStockBalance { OrgId = orgId, StockBalanceID = "SB-02", DealerCode = "VN055", PartID = "PT002", LocationCode = "K2-B1", LocationID = "LOC2", InStockQuantity = 12m, CreatedBy = "SEED", CreatedDate = DateTime.Now }
                    );
                }

                if (!await db.ShareParts.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ShareParts.Add(new Models.SharePart { OrgId = orgId, ShareNo = "SP-VN055-001", DealerCode = "VN055", PartCode = "26300-35505", PartName = "Lọc dầu động cơ", Unit = "Cái", InStock = 18m, MinQuantity = 5m, QuantityShare = 10m, Remark = "Sẵn sàng điều chuyển", Status = "Open" });
                }

                if (!await db.MstProvinces.AnyAsync(x => x.OrgId == orgId && x.ProvinceCode == "HN"))
                {
                    db.MstProvinces.Add(new Models.MstProvince { OrgId = orgId, ProvinceCode = "HN", ProvinceName = "Hà Nội", AreaCode = "MB", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now });
                }
                if (!await db.MstDistricts.AnyAsync(x => x.OrgId == orgId && x.ProvinceCode == "HN" && x.DistrictCode == "CG"))
                {
                    db.MstDistricts.Add(new Models.MstDistrict { OrgId = orgId, ProvinceCode = "HN", DistrictCode = "CG", DistrictName = "Cầu Giấy", FlagActive = "1", CreatedBy = "SEED", CreatedDate = DateTime.Now });
                }

                if (!await db.ServiceCustomers.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ServiceCustomers.Add(new Models.ServiceCustomer { OrgId = orgId, CusCode = "CUS-001", CusName = "Nguyễn Văn An", DealerCode = "VN054", Mobile = "0912345678", Address = "123 Cầu Giấy, Hà Nội", IDCardNo = "001090001234", ProvinceCode = "HN", DistrictCode = "CG", CreatedBy = "SEED", CreatedDate = DateTime.Now });
                }

                if (!await db.ServiceCars.AnyAsync(x => x.OrgId == orgId))
                {
                    db.ServiceCars.Add(new Models.ServiceCar
                    {
                        OrgId = orgId,
                        FrameNo = "RLUD411BAPN000001",
                        PlateNo = "30A-12345",
                        EngineNo = "G4FL123456",
                        ModelCode = "ACCENT",
                        ColorCode = "PW6",
                        TradeMark = "HYUNDAI",
                        DealerCode = "VN054",
                        CusID = "CUS-001",
                        CusName = "Nguyễn Văn An",
                        CusMobile = "0912345678",
                        WarrantyRegistrationDate = DateTime.Today.AddMonths(-6),
                        WarrantyExpiresDate = DateTime.Today.AddYears(4),
                        CusConfirmedWarrantyDate = DateTime.Today.AddMonths(-6),
                        BatteryNo = "BAT-001",
                        SerialNo = "AVN-001",
                        FlagActive = "1",
                        CreatedBy = "SEED",
                        CreatedDate = DateTime.Now
                    });
                }

                if (!await db.InvCarWarranties.AnyAsync(x => x.OrgId == orgId))
                {
                    db.InvCarWarranties.Add(new Models.InvCarWarranty
                    {
                        OrgId = orgId,
                        VIN = "RLUD411BAPN000001",
                        PlateNo = "30A-12345",
                        ModelCode = "ACCENT",
                        DealerCode = "VN054",
                        ReceiveDate = DateTime.Today.AddMonths(-7),
                        DeliveryDate = DateTime.Today.AddMonths(-6),
                        CustomerConfirmDate = DateTime.Today.AddMonths(-6),
                        CustomerName = "Nguyễn Văn An",
                        CustomerPhoneNo = "0912345678",
                        WarrantyKm = "100000",
                        CarWarrantyStatus = "A",
                        CreateBy = "SEED",
                        CreateDTime = DateTime.Now
                    });
                }

                if (!await db.WarrantyExtensionDateLogs.AnyAsync(x => x.OrgId == orgId))
                {
                    db.WarrantyExtensionDateLogs.Add(new Models.WarrantyExtensionDateLog
                    {
                        OrgId = orgId,
                        VIN = "RLUD411BAPN000001",
                        ExtCategoryCode = "EXT-ACQUY",
                        ExtCategoryName = "Gia hạn bảo hành Ắc quy",
                        ExtensionDate = DateTime.Today.AddYears(2),
                        Remark = "Gói gia hạn tiêu chuẩn",
                        FlagActive = "1",
                        CreatedBy = "SEED",
                        CreatedAt = DateTime.Now,
                        UpdatedAt = DateTime.Now
                    });
                }

                if (!await db.RepairOrders.AnyAsync(x => x.OrgId == orgId))
                {
                    var ro = new Models.RepairOrder
                    {
                        OrgId = orgId,
                        RONo = "RO-2026-001",
                        DealerCode = "VN054",
                        LicensePlate = "30A-12345",
                        Vin = "RLUD411BAPN000001",
                        EngineNo = "G4FL123456",
                        ModelID = "ACCENT",
                        TradeMarkCode = "HYUNDAI",
                        TrademarkNameModel = "Hyundai - Hyundai Accent",
                        ColorCode = "PW6",
                        CusID = "CUS-001",
                        CusName = "Nguyễn Văn An",
                        CusMobile = "0912345678",
                        CusAddress = "123 Cầu Giấy, Hà Nội",
                        Km = "15000",
                        CusRequest = "Bảo dưỡng định kỳ 15.000km + thay lọc dầu",
                        Status = "PAID",
                        ROType = "1",
                        Creator = "kien",
                        CheckInDate = DateTime.Today.AddDays(-2),
                        ActualDeliveryDate = DateTime.Today.AddDays(-1),
                        FinishedDate = DateTime.Today.AddDays(-1),
                        PaidCreatedDate = DateTime.Today.AddDays(-1),
                        BatteryNo = "BAT-001",
                        SerialNo = "AVN-001",
                        WarrantyKM = 100000m,
                        CreatedAt = DateTime.Today.AddDays(-2)
                    };
                    db.RepairOrders.Add(ro);
                    await db.SaveChangesAsync();

                    db.RoServiceItems.Add(new Models.RoServiceItem
                    {
                        OrgId = orgId,
                        RoId = ro.Id,
                        SerCode = "BD-15K",
                        SerName = "Bảo dưỡng cấp 15.000km",
                        ExpenseType = "ROREPAIR",
                        Factor = 1.5m,
                        Price = 300000m,
                        Vat = 10m,
                        Amount = 495000m,
                        Engineer = "Nguyễn Văn KTV"
                    });
                    db.RoPartItems.Add(new Models.RoPartItem
                    {
                        OrgId = orgId,
                        RoId = ro.Id,
                        PartCode = "26300-35505",
                        PartName = "Lọc dầu động cơ",
                        Unit = "Cái",
                        ExpenseType = "ROREPAIR",
                        NeedQty = 1m,
                        Factor = 1m,
                        UnitPrice = 180000m,
                        Vat = 10m,
                        Amount = 198000m
                    });
                }

                if (!await db.PartStockIns.AnyAsync(x => x.OrgId == orgId))
                {
                    var si = new Models.PartStockIn
                    {
                        OrgId = orgId,
                        StockInNo = "SI-2026-001",
                        StockInDate = DateTime.Today.AddDays(-5),
                        StockInType = "1",
                        WarehouseCode = "KHO-VN054",
                        DealerCode = "VN054",
                        SupplierID = "SUP-TST",
                        Status = "3"
                    };
                    db.PartStockIns.Add(si);
                    await db.SaveChangesAsync();

                    db.PartStockInLines.Add(new Models.PartStockInLine
                    {
                        OrgId = orgId,
                        StockInId = si.Id,
                        PartCode = "26300-35505",
                        PartName = "Lọc dầu động cơ",
                        Unit = "Cái",
                        Location = "K1-A1",
                        Quantity = 30m,
                        Price = 120000m,
                        VAT = 10m,
                        BeforeTax = 3600000m,
                        AfterTax = 3960000m
                    });
                    db.PartInstances.Add(new Models.PartInstance
                    {
                        OrgId = orgId,
                        DealerCode = "VN054",
                        PartCode = "26300-35505",
                        PartID = "PT001",
                        Status = "1",
                        StockInId = si.Id,
                        StockInNo = si.StockInNo,
                        LocationID = "K1-A1",
                        Quantity = 25m,
                        SIPrice = 120000m,
                        SIVAT = 10m,
                        DateIn = DateTime.Today.AddDays(-5)
                    });
                }

                if (!await db.ServiceWarrantyClaims.AnyAsync(x => x.OrgId == orgId))
                {
                    var clm = new Models.ServiceWarrantyClaim
                    {
                        OrgId = orgId,
                        ROWNo = "BCBH-2026-001",
                        DealerCode = "VN054",
                        RONo = "RO-2026-001",
                        Vin = "RLUD411BAPN000001",
                        PlateNo = "30A-12345",
                        ModelID = "ACCENT",
                        ROWTypeCode = "SB",
                        ROWTypeDtlCode = "W",
                        WarrantyStatus = "ACCE",
                        Amount = 693000m,
                        CreatedBy = "SEED"
                    };
                    db.ServiceWarrantyClaims.Add(clm);
                    await db.SaveChangesAsync();

                    db.WarrantyClaimPartItems.Add(new Models.WarrantyClaimPartItem
                    {
                        OrgId = orgId,
                        ClaimId = clm.Id,
                        PartCode = "26300-35505",
                        PartName = "Lọc dầu động cơ",
                        Quantity = 1m,
                        Price = 180000m,
                        Factor = 1m,
                        Vat = 10m,
                        WarrantyStatus = "ACCE"
                    });
                    db.WarrantyClaimServiceItems.Add(new Models.WarrantyClaimServiceItem
                    {
                        OrgId = orgId,
                        ClaimId = clm.Id,
                        SerID = "BD-15K",
                        SerCode = "BD-15K",
                        SerName = "Bảo dưỡng cấp 15.000km",
                        ROWSerType = "CVC",
                        Factor = 1.5m,
                        Price = 300000m,
                        VAT = 10m,
                        WarrantyStatus = "ACCE"
                    });
                }

                if (!await db.CampaignMarketings.AnyAsync(x => x.OrgId == orgId))
                {
                    db.CampaignMarketings.Add(new Models.CampaignMarketing
                    {
                        OrgId = orgId,
                        CamMarketingNo = "CM-2026-001",
                        CamMarketingName = "Chiến dịch chăm sóc xe hè 2026",
                        CamMarketingDesc = "Giảm 15% lọc dầu động cơ",
                        CamMarketingStatus = "P",
                        EffDateStart = DateTime.Today.AddDays(-5),
                        EffDateEnd = DateTime.Today.AddMonths(2),
                        ConditionDealer = "VN054",
                        CreateBy = "SEED",
                        CreateDTime = DateTime.Now
                    });
                }

                await db.SaveChangesAsync();
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] ServiceModuleSeeder non-critical fallback: {ex.Message}"); }
    }
}

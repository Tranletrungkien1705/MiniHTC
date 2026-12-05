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
            };

        foreach (var sql in stmts)
        {
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch { /* idempotent: bỏ qua nếu đã có */ }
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

                await db.SaveChangesAsync();
            }
        }
        catch { /* idempotent: bỏ qua nếu chưa sẵn bảng */ }
    }
}

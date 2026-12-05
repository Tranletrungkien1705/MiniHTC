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

                await db.SaveChangesAsync();
            }
        }
        catch { /* idempotent: bỏ qua nếu chưa sẵn bảng */ }
    }
}

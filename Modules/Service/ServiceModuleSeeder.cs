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
            }
            : Array.Empty<string>(); // SQLite tự tạo bảng mới đầy đủ qua EnsureCreated trong Seeder chính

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

                await db.SaveChangesAsync();
            }
        }
        catch { /* idempotent: bỏ qua nếu chưa sẵn bảng */ }
    }
}

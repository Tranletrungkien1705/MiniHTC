using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Services;

/// <summary>
/// Seeder idempotent riêng cho Module Reports (không chèn vào giữa Data/Seeder.cs để tránh merge conflict).
/// Bảo đảm dữ liệu danh mục lõi cho 3 màn báo cáo (loại BCBH, mã lỗi PN/CD) sẵn sàng khi DB trống.
/// </summary>
public static class ReportModuleSeeder
{
    public static async Task EnsureReadyAsync(AppDbContext db, Guid orgId)
    {
        // Chạy các câu ALTER TABLE idempotent nếu thiếu cột ở SQLite cũ (không phá schema hiện có)
        var isPg = db.Database.IsNpgsql();
        var alterStmts = isPg
            ? new[]
            {
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"ROWTypeCode\" text NULL",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"ROWTypeDtlCode\" text NULL",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"FlagReadySend\" text NULL",
                "ALTER TABLE public.\"ServiceWarrantyClaims\" ADD COLUMN IF NOT EXISTS \"PartIDError\" text NULL",
            }
            : new[]
            {
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"ROWTypeCode\" TEXT NULL",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"ROWTypeDtlCode\" TEXT NULL",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"FlagReadySend\" TEXT NULL",
                "ALTER TABLE \"ServiceWarrantyClaims\" ADD COLUMN \"PartIDError\" TEXT NULL",
            };

        foreach (var sql in alterStmts)
        {
            try { await db.Database.ExecuteSqlRawAsync(sql); }
            catch (Exception ex) { Console.Error.WriteLine($"[MiniHTC] ReportModuleSeeder non-critical fallback: {ex.Message}"); }
        }

        // Seed tối thiểu danh mục loại BCBH (Ser_MST_ROWarrantyType) nếu tenant chưa có bản ghi nào
        if (!await db.ROWarrantyTypes.AnyAsync(x => x.OrgId == orgId))
        {
            var now = DateTime.Now;
            db.ROWarrantyTypes.AddRange(
                new ROWarrantyType { OrgId = orgId, ROWTID = "1", ROWTypeCode = "SB", ROWTypeName = "Sau bán", ROWTypeDtlCode = "W", ROWTypeDtlName = "Bảo hành thông thường", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "2", ROWTypeCode = "SB", ROWTypeName = "Sau bán", ROWTypeDtlCode = "A", ROWTypeDtlName = "Bảo hành AVN", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "3", ROWTypeCode = "SB", ROWTypeName = "Sau bán", ROWTypeDtlCode = "B", ROWTypeDtlName = "Bảo hành ắc quy", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "4", ROWTypeCode = "SB", ROWTypeName = "Sau bán", ROWTypeDtlCode = "P", ROWTypeDtlName = "Bảo hành sơn", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "5", ROWTypeCode = "XM", ROWTypeName = "Xe mới chưa bán", ROWTypeDtlCode = "W", ROWTypeDtlName = "Xe mới thông thường", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "6", ROWTypeCode = "PT", ROWTypeName = "Bảo hành phụ tùng", ROWTypeDtlCode = "S", ROWTypeDtlName = "Phụ tùng bán lẻ", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "7", ROWTypeCode = "BT", ROWTypeName = "Bản tin / Chiến dịch", ROWTypeDtlCode = "C", ROWTypeDtlName = "Chiến dịch kỹ thuật", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new ROWarrantyType { OrgId = orgId, ROWTID = "8", ROWTypeCode = "TC", ROWTypeName = "Thiện chí", ROWTypeDtlCode = "R", ROWTypeDtlName = "Bảo hành thiện chí", FlagActive = "1", CreatedDate = now, CreatedBy = "system" }
            );
            await db.SaveChangesAsync();
        }

        // Seed tối thiểu mã lỗi Phàn nàn (PN) & Chẩn đoán (CD) (Ser_MST_ROComplaintDiagnosticError) nếu chưa có
        if (!await db.RoComplaintDiagnosticErrors.AnyAsync(x => x.OrgId == orgId))
        {
            var now = DateTime.Now;
            db.RoComplaintDiagnosticErrors.AddRange(
                new RoComplaintDiagnosticError { OrgId = orgId, ErrorCode = "PN01", ErrorName = "Tiếng ồn bất thường động cơ", ErrorTypeCode = "PN", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new RoComplaintDiagnosticError { OrgId = orgId, ErrorCode = "PN02", ErrorName = "Lỗi hệ thống điện / màn hình AVN", ErrorTypeCode = "PN", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new RoComplaintDiagnosticError { OrgId = orgId, ErrorCode = "CD01", ErrorName = "Hỏng linh kiện cơ khí do nhà sản xuất", ErrorTypeCode = "CD", FlagActive = "1", CreatedDate = now, CreatedBy = "system" },
                new RoComplaintDiagnosticError { OrgId = orgId, ErrorCode = "CD02", ErrorName = "Lỗi phần cứng bo mạch điện tử", ErrorTypeCode = "CD", FlagActive = "1", CreatedDate = now, CreatedBy = "system" }
            );
            await db.SaveChangesAsync();
        }
    }
}

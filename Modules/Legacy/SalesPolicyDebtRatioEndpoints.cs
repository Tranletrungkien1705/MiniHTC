using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using MiniHTC.Models;

namespace MiniHTC.Modules.Legacy;

internal sealed record SalesPolicyDebtRatioDto(decimal? SOU_P01, decimal? SOP_P01, decimal? SOP_P02, decimal? SOP_P11, decimal? SOP_P12);

/// <summary>Khai báo tỉ lệ nợ của `Mst_SalesPolicy` — nguồn số liệu cho <see cref="DebitReport02Builder"/>.</summary>
internal static class SalesPolicyDebtRatioEndpoints
{
    internal static void MapSalesPolicyDebtRatios(this WebApplication app)
    {
        app.MapGet("/api/masters/sales-policy-debt-ratios", async (AppDbContext db, ITenantContext t) =>
        {
            var items = await db.SalesPolicyDebtRatios.AsNoTracking().Where(x => x.OrgId == t.OrgId).OrderBy(x => x.SPCode)
                .Select(x => new { x.SPCode, x.SOU_P01, x.SOP_P01, x.SOP_P02, x.SOP_P11, x.SOP_P12, x.LogLUDateTime, x.LogLUBy }).ToListAsync();
            return Results.Ok(new { count = items.Count, items });
        }).RequireAuthorization();

        app.MapPut("/api/masters/sales-policy-debt-ratios/{spCode}", async (
            string spCode, SalesPolicyDebtRatioDto dto, AppDbContext db, ITenantContext t, ClaimsPrincipal user) =>
        {
            var code = spCode.Trim().ToUpperInvariant();
            if (code.Length == 0) return Results.BadRequest(new { error = "Cần mã chính sách bán (SPCode)." });
            if (new[] { dto.SOU_P01, dto.SOP_P01, dto.SOP_P02, dto.SOP_P11, dto.SOP_P12 }.Any(v => v is < 0m or > 100m))
                return Results.BadRequest(new { error = "Tỉ lệ nợ chính sách phải từ 0 đến 100 (%)." });

            var row = await db.SalesPolicyDebtRatios.FirstOrDefaultAsync(x => x.OrgId == t.OrgId && x.SPCode == code);
            if (row is null)
            {
                row = new SalesPolicyDebtRatio { OrgId = t.OrgId, SPCode = code };
                db.SalesPolicyDebtRatios.Add(row);
            }
            row.SOU_P01 = dto.SOU_P01; row.SOP_P01 = dto.SOP_P01; row.SOP_P02 = dto.SOP_P02;
            row.SOP_P11 = dto.SOP_P11; row.SOP_P12 = dto.SOP_P12;
            row.LogLUDateTime = DateTime.Now;
            row.LogLUBy = user.Identity?.Name ?? user.FindFirst("email")?.Value ?? "system";
            await db.SaveChangesAsync();
            return Results.Ok(new { row.SPCode, row.SOU_P01, row.SOP_P01, row.SOP_P02, row.SOP_P11, row.SOP_P12, row.LogLUDateTime, row.LogLUBy });
        }).RequireAuthorization();
    }
}

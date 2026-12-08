global using MiniHTC.Endpoints;

using MiniHTC.Data;
using MiniHTC.Services;

namespace MiniHTC.Endpoints;

/// <summary>
/// Endpoints kết xuất báo cáo thực tế (.xlsx qua ClosedXML và .pdf qua PdfSharpCore).
/// </summary>
public static class ExportEndpoints
{
    private const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string PdfContentType = "application/pdf";

    public static WebApplication MapExportEndpoints(this WebApplication app)
    {
        var group = app.MapGroup("/api/export").AllowAnonymous();

        group.MapPost("/table.xlsx", (TableExportRequest req) =>
        {
            var err = HtcExportService.ValidateTableRequest(req);
            if (err is not null)
                return Results.BadRequest(new { error = err });

            var bytes = HtcExportService.BuildTableXlsx(req);
            var slug = HtcExportService.SanitizeFileSlug(req.Title, "BaoCao_DuLieu");
            var fileName = $"{slug}_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return Results.File(bytes, XlsxContentType, fileName);
        });

        group.MapPost("/table.pdf", (TableExportRequest req) =>
        {
            var err = HtcExportService.ValidateTableRequest(req);
            if (err is not null)
                return Results.BadRequest(new { error = err });

            var bytes = HtcExportService.BuildTablePdf(req);
            var slug = HtcExportService.SanitizeFileSlug(req.Title, "BaoCao_DuLieu");
            var fileName = $"{slug}_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
            return Results.File(bytes, PdfContentType, fileName);
        });

        group.MapGet("/overview.xlsx", async (AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var bytes = await HtcExportService.BuildOverviewXlsxAsync(db, t.OrgId, ct);
            var fileName = $"BaoCao_TongHop_VanHanh_{DateTime.Now:yyyyMMdd_HHmm}.xlsx";
            return Results.File(bytes, XlsxContentType, fileName);
        });

        group.MapGet("/overview.pdf", async (AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var bytes = await HtcExportService.BuildOverviewPdfAsync(db, t.OrgId, ct);
            var fileName = $"BaoCao_TongHop_VanHanh_{DateTime.Now:yyyyMMdd_HHmm}.pdf";
            return Results.File(bytes, PdfContentType, fileName);
        });

        group.MapGet("/rpt-templates", (string? q, string? module, string? project) =>
        {
            IEnumerable<LegacyRptTemplate> query = LegacyRptCatalog.All;
            if (!string.IsNullOrWhiteSpace(module))
            {
                var mod = module.Trim();
                query = query.Where(x => string.Equals(x.Module, mod, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(project))
            {
                var proj = project.Trim();
                query = query.Where(x => string.Equals(x.Project, proj, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim();
                query = query.Where(x =>
                    x.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.FileName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Module.Contains(kw, StringComparison.OrdinalIgnoreCase));
            }

            var items = query.ToList();
            var moduleCounts = LegacyRptCatalog.All
                .GroupBy(x => x.Module)
                .ToDictionary(g => g.Key, g => g.Count());
            var projectCounts = LegacyRptCatalog.All
                .GroupBy(x => x.Project)
                .ToDictionary(g => g.Key, g => g.Count());

            return Results.Ok(new
            {
                total = LegacyRptCatalog.All.Count,
                count = items.Count,
                modules = LegacyRptCatalog.Modules,
                moduleCounts,
                projectCounts,
                items
            });
        });

        group.MapGet("/rpt/{code}.pdf", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyRptCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu báo cáo '{code}' trong danh mục 284 mẫu Crystal Report." });

            var bytes = await HtcExportService.BuildRptTemplatePdfAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauIn");
            return Results.File(bytes, PdfContentType, $"{slug}.pdf");
        });

        group.MapGet("/rpt/{code}.xlsx", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyRptCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu báo cáo '{code}' trong danh mục 284 mẫu Crystal Report." });

            var bytes = await HtcExportService.BuildRptTemplateXlsxAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauIn");
            return Results.File(bytes, XlsxContentType, $"{slug}.xlsx");
        });

        return app;
    }
}

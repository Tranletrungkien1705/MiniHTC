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
        foreach (var prefix in new[] { "/api/export", "/api/v1/export" })
        {
            var group = app.MapGroup(prefix).RequireAuthorization();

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
        }

        var rptGroup = app.MapGroup("/api/export").RequireAuthorization();

        rptGroup.MapGet("/rpt-templates", (string? q, string? module, string? project) =>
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

        rptGroup.MapGet("/rpt/{code}.pdf", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyRptCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu báo cáo '{code}' trong danh mục 284 mẫu Crystal Report." });

            var bytes = await HtcExportService.BuildRptTemplatePdfAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauIn");
            return Results.File(bytes, PdfContentType, $"{slug}.pdf");
        });

        rptGroup.MapGet("/rpt/{code}.xlsx", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyRptCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu báo cáo '{code}' trong danh mục 284 mẫu Crystal Report." });

            var bytes = await HtcExportService.BuildRptTemplateXlsxAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauIn");
            return Results.File(bytes, XlsxContentType, $"{slug}.xlsx");
        });

        // ===== Kho 315 mẫu Excel (.xls/.xlsx) tham chiếu trong 2010.HTC & 2021.1.TCMotor =====
        var xlsGroup = app.MapGroup("/api/v1/legacy-xls").RequireAuthorization();

        xlsGroup.MapGet("/catalog", (string? q, string? module, string? project, int? page, int? pageSize) =>
        {
            IEnumerable<LegacyXlsTemplate> query = LegacyXlsTemplateCatalog.All;
            if (!string.IsNullOrWhiteSpace(module))
            {
                var mod = module.Trim();
                query = query.Where(x => string.Equals(x.Module, mod, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(project))
            {
                var proj = project.Trim();
                query = query.Where(x => x.Project.Contains(proj, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim();
                query = query.Where(x =>
                    x.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.FileName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.SourceForm.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Module.Contains(kw, StringComparison.OrdinalIgnoreCase));
            }

            var filtered = query.ToList();
            var safePageSize = pageSize is > 0 ? Math.Clamp(pageSize.Value, 1, 500) : filtered.Count;
            var safePage = Math.Max(1, page ?? 1);
            var paged = (page.HasValue || pageSize.HasValue)
                ? filtered.Skip((safePage - 1) * safePageSize).Take(safePageSize).ToList()
                : filtered;

            var moduleCounts = LegacyXlsTemplateCatalog.All
                .GroupBy(x => x.Module)
                .ToDictionary(g => g.Key, g => g.Count());
            var projectCounts = new Dictionary<string, int>
            {
                ["2010.HTC"] = LegacyXlsTemplateCatalog.All.Count(x => x.Project.Contains("2010.HTC", StringComparison.Ordinal)),
                ["2021.1.TCMotor"] = LegacyXlsTemplateCatalog.All.Count(x => x.Project.Contains("2021.1.TCMotor", StringComparison.Ordinal)),
            };

            return Results.Ok(new
            {
                total = LegacyXlsTemplateCatalog.All.Count,
                count = filtered.Count,
                page = safePage,
                pageSize = safePageSize,
                modules = LegacyXlsTemplateCatalog.Modules,
                moduleCounts,
                projectCounts,
                items = paged
            });
        });

        xlsGroup.MapGet("/{code}.xlsx", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyXlsTemplateCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu Excel '{code}' trong danh mục 315 mẫu." });

            var bytes = await HtcExportService.BuildXlsTemplateXlsxAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauExcel");
            return Results.File(bytes, XlsxContentType, $"{slug}.xlsx");
        });

        xlsGroup.MapGet("/{code}.pdf", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var tpl = LegacyXlsTemplateCatalog.Find(code, project);
            if (tpl is null)
                return Results.NotFound(new { error = $"Không tìm thấy mẫu Excel '{code}' trong danh mục 315 mẫu." });

            var bytes = await HtcExportService.BuildXlsTemplatePdfAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(tpl.Code, "MauExcel");
            return Results.File(bytes, PdfContentType, $"{slug}.pdf");
        });

        // ===== Chuẩn API /api/v1/reports/legacy-xls (Catalog + Export .xlsx + Preview A4 PDF) =====
        var reportsXlsGroup = app.MapGroup("/api/v1/reports/legacy-xls").RequireAuthorization();

        reportsXlsGroup.MapGet("/", (string? q, string? module, string? project, int? page, int? pageSize) =>
        {
            IEnumerable<LegacyXlsReportSpec> query = LegacyXlsReportCatalog.All;
            if (!string.IsNullOrWhiteSpace(module))
            {
                var mod = module.Trim();
                query = query.Where(x => string.Equals(x.Module, mod, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(project))
            {
                var proj = project.Trim();
                query = query.Where(x => x.Project.Contains(proj, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(q))
            {
                var kw = q.Trim();
                query = query.Where(x =>
                    x.Code.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.FileName.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Title.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.SourceForm.Contains(kw, StringComparison.OrdinalIgnoreCase) ||
                    x.Module.Contains(kw, StringComparison.OrdinalIgnoreCase));
            }

            var filtered = query.ToList();
            var safePageSize = pageSize is > 0 ? Math.Clamp(pageSize.Value, 1, 500) : filtered.Count;
            var safePage = Math.Max(1, page ?? 1);
            var paged = (page.HasValue || pageSize.HasValue)
                ? filtered.Skip((safePage - 1) * safePageSize).Take(safePageSize).ToList()
                : filtered;

            var moduleCounts = LegacyXlsReportCatalog.All
                .GroupBy(x => x.Module)
                .ToDictionary(g => g.Key, g => g.Count());
            var projectCounts = new Dictionary<string, int>
            {
                ["2010.HTC"] = LegacyXlsReportCatalog.All.Count(x => x.Project.Contains("2010.HTC", StringComparison.Ordinal)),
                ["2021.1.TCMotor"] = LegacyXlsReportCatalog.All.Count(x => x.Project.Contains("2021.1.TCMotor", StringComparison.Ordinal)),
            };

            return Results.Ok(new
            {
                total = LegacyXlsReportCatalog.All.Count,
                count = filtered.Count,
                page = safePage,
                pageSize = safePageSize,
                modules = LegacyXlsReportCatalog.Modules,
                moduleCounts,
                projectCounts,
                items = paged
            });
        });

        reportsXlsGroup.MapGet("/{code}/export.xlsx", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var spec = LegacyXlsReportCatalog.Find(code, project);
            if (spec is null)
                return Results.NotFound(new { error = $"Không tìm thấy báo cáo Excel '{code}' trong danh mục." });

            var tpl = LegacyXlsTemplateCatalog.Find(spec.Code, spec.Project) ?? LegacyXlsTemplateCatalog.Find(spec.Code)!;
            var bytes = await HtcExportService.BuildXlsTemplateXlsxAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(spec.Code, "BaoCaoExcel");
            return Results.File(bytes, XlsxContentType, $"{slug}.xlsx");
        });

        reportsXlsGroup.MapGet("/{code}/preview-pdf", async (string code, string? project, AppDbContext db, ITenantContext t, CancellationToken ct) =>
        {
            var spec = LegacyXlsReportCatalog.Find(code, project);
            if (spec is null)
                return Results.NotFound(new { error = $"Không tìm thấy báo cáo Excel '{code}' trong danh mục." });

            var tpl = LegacyXlsTemplateCatalog.Find(spec.Code, spec.Project) ?? LegacyXlsTemplateCatalog.Find(spec.Code)!;
            var bytes = await HtcExportService.BuildXlsTemplatePdfAsync(db, t.OrgId, tpl, ct);
            var slug = HtcExportService.SanitizeFileSlug(spec.Code, "BaoCaoExcel");
            return Results.File(bytes, PdfContentType, $"{slug}.pdf");
        });

        return app;
    }
}

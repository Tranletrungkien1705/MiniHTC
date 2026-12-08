using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using MiniHTC.Data;
using VinaCore.Core;
using VinaCore.Core.Copilot;

namespace MiniHTC.Services;

/// <summary>
/// Phân giải danh tính & vai trò từ HttpContext (JWT/Cookie) cho HtcErpCopilot,
/// luôn giữ nguyên tắc tối thiểu quyền cho khách chưa đăng nhập.
/// </summary>
public static class HtcCopilotActorResolver
{
    public static CopilotActorContext Resolve(HttpContext http)
    {
        var tenantId = http.RequestServices.GetService<ITenantContext>()?.OrgId.ToString();
        var user = http.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var uid = user.FindFirstValue("sub")
                ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
                ?? user.FindFirstValue("email")
                ?? user.Identity.Name
                ?? "authenticated-user";
            var email = user.FindFirstValue("email") ?? user.FindFirstValue(ClaimTypes.Email);
            var fullName = user.FindFirstValue("name") ?? user.FindFirstValue(ClaimTypes.Name) ?? email ?? uid;

            var roles = user.FindAll(ClaimTypes.Role)
                .Concat(user.FindAll("role"))
                .Concat(user.FindAll("roles"))
                .SelectMany(c => c.Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (roles.Count == 0)
                roles.Add("User");

            return new CopilotActorContext(
                UserId: uid,
                Email: email,
                FullName: fullName,
                Roles: roles,
                TenantId: tenantId ?? user.FindFirstValue("tenant_id"),
                IpAddress: http.Connection.RemoteIpAddress?.ToString());
        }

        return new CopilotActorContext(
            UserId: "guest",
            Email: null,
            FullName: "Khách truy cập",
            Roles: ["Guest"],
            TenantId: tenantId,
            IpAddress: http.Connection.RemoteIpAddress?.ToString());
    }
}

internal static partial class HtcCopilotScopeHelper
{
    private static readonly CultureInfo ViCulture = CultureInfo.GetCultureInfo("vi-VN");

    public static (IServiceScope Scope, Guid OrgId) CreateTenantScope(
        IServiceScopeFactory scopeFactory,
        IHttpContextAccessor? httpAccessor,
        CopilotActorContext actor)
    {
        var scope = scopeFactory.CreateScope();
        var httpTenant = httpAccessor?.HttpContext?.RequestServices.GetService<ITenantContext>();
        var scopedTenant = scope.ServiceProvider.GetRequiredService<ITenantContext>();

        if (httpTenant is not null && httpTenant.OrgId != Guid.Empty)
        {
            scopedTenant.OrgId = httpTenant.OrgId;
        }
        else if (Guid.TryParse(actor.TenantId, out var tid) && tid != Guid.Empty)
        {
            scopedTenant.OrgId = tid;
        }

        return (scope, scopedTenant.OrgId);
    }

    public static string? GetArg(IReadOnlyDictionary<string, object?> args, params string[] keys)
    {
        foreach (var k in keys)
        {
            if (args.TryGetValue(k, out var val) && val is not null)
            {
                var s = val.ToString()?.Trim();
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
        }
        return null;
    }

    public static string? ExtractDocCode(IReadOnlyDictionary<string, object?> args)
    {
        var explicitCode = GetArg(args, "targetCode", "docCode", "code", "orderCode");
        var query = GetArg(args, "query") ?? string.Empty;

        var fullMatch = FullDocCodeRegex().Match(query);
        if (fullMatch.Success)
        {
            var matched = fullMatch.Value.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(explicitCode) ||
                matched.StartsWith(explicitCode.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return matched;
            }
        }

        return explicitCode?.Trim().ToUpperInvariant();
    }

    public static string FormatVnd(decimal amount) =>
        string.Format(ViCulture, "{0:N0} đ", amount);

    public static string StripIntentPhrases(string raw, params string[] phrases)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var norm = VinaVietnameseIntentRouter.Normalize(raw);
        foreach (var p in phrases)
        {
            var np = VinaVietnameseIntentRouter.Normalize(p);
            if (!string.IsNullOrEmpty(np))
            {
                norm = Regex.Replace(norm, $@"\b{Regex.Escape(np)}\b", " ", RegexOptions.IgnoreCase);
            }
        }
        return MultiSpaceRegex().Replace(norm, " ").Trim();
    }

    [GeneratedRegex(@"\b(?:SO|BL|GRT|DO|DC)[-_][A-Z0-9]+(?:[-_][A-Z0-9]+)*\b", RegexOptions.IgnoreCase)]
    private static partial Regex FullDocCodeRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}

/// <summary>
/// 1. Tổng hợp chỉ số KPI điều hành trực tiếp từ 6 cụm dữ liệu sống: SO, Hợp đồng ĐL, Kho VIN, Bảo lãnh, RO, Bảo hành.
/// </summary>
public sealed class GetExecutiveKpiSummaryTool(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor? httpAccessor = null) : IVinaCopilotTool
{
    public string Name => "get_executive_kpi_summary";
    public string DisplayName => "Tổng hợp KPI Điều hành 7 phân hệ";
    public string Description => "Đọc trực tiếp số liệu điều hành từ DB: Đơn SO, Hợp đồng đại lý, tồn kho VIN, hạn mức bảo lãnh ngân hàng, lệnh sửa chữa RO và yêu cầu bảo hành.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Executive", "Finance", "Admin"];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "kpi", "tong hop", "chi so", "dieu hanh", "executive", "tinh hinh",
        "doanh thu", "ton kho vin", "han muc bao lanh", "tong quan", "so lieu"
    ];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("module", "string", "Phân hệ cần tập trung (all, so, contract, stock, guarantee, ro, warranty)", false),
        new("query", "string", "Câu hỏi gốc của người dùng", false)
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var (scope, orgId) = HtcCopilotScopeHelper.CreateTenantScope(scopeFactory, httpAccessor, actor);
        using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var warnCutoff = DateTime.Now.AddDays(30);

            var soList = await db.SalesOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => x.Status)
                .ToListAsync(ct);

            var dcList = await db.DealerContracts.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.Status, x.TotalAmount })
                .ToListAsync(ct);

            var mapCars = await db.CarVinMasters.AsNoTracking()
                .CountAsync(c => c.OrgId == orgId && (c.FlagActive ?? "1") == "1", ct);
            var availVins = await db.CarVinMasters.AsNoTracking()
                .CountAsync(v => v.OrgId == orgId && (v.FlagActive ?? "1") == "1" && (v.VINFreeStatus ?? "1") == "1" && (v.MappedVin == null || v.MappedVin == ""), ct);
            var shippedCount = await db.DeliveryOrderCars.AsNoTracking()
                .Where(c => c.OrgId == orgId && (c.ConfirmStatus == "A" || c.ConfirmStatus == "F") && c.DeliveryOutDate != null && c.CarId != null)
                .Select(c => c.CarId!)
                .Distinct()
                .CountAsync(ct);
            var tonKhoTotal = Math.Max(0, mapCars - shippedCount);

            var grtList = await db.BankGuarantees.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.Status, x.FlagSettled, x.TotalAmount, x.DateExpired })
                .ToListAsync(ct);

            var roList = await db.RepairOrders.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => x.Status)
                .ToListAsync(ct);
            var roSvcTotal = await db.RoServiceItems.AsNoTracking().Where(x => x.OrgId == orgId).SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;
            var roPartTotal = await db.RoPartItems.AsNoTracking().Where(x => x.OrgId == orgId).SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;
            var roRevenue = roSvcTotal + roPartTotal;

            var wcList = await db.WarrantyClaims.AsNoTracking()
                .Where(x => x.OrgId == orgId)
                .Select(x => new { x.Status, Total = x.PartsCost + x.LaborCost })
                .ToListAsync(ct);
            var serWarrantyCount = await db.ServiceWarrantyClaims.AsNoTracking().CountAsync(x => x.OrgId == orgId, ct);

            var soPending = soList.Count(s => s == "P");
            var soA1 = soList.Count(s => s == "A1");
            var soA2 = soList.Count(s => s == "A2" || s == "F");

            var dcTotalAmount = dcList.Sum(x => x.TotalAmount);
            var dcApproved = dcList.Count(x => x.Status == "A");

            var grtActive = grtList.Where(g => g.Status == "A" && g.FlagSettled != "1").ToList();
            var grtPending = grtList.Count(g => g.Status == "P");
            var grtExpiring = grtActive.Count(g => g.DateExpired != null && g.DateExpired <= warnCutoff);
            var grtTotalLimit = grtList.Sum(g => g.TotalAmount);
            var grtActiveLimit = grtActive.Sum(g => g.TotalAmount);

            var roActive = roList.Count(s => s is "HRO" or "INGA" or "RPRD" or "CEND");
            var roDone = roList.Count(s => s is "PAID" or "FNS");

            var wcPending = wcList.Count(w => string.Equals(w.Status, "Submitted", StringComparison.OrdinalIgnoreCase) || w.Status == "P");
            var wcTotalVal = wcList.Sum(w => w.Total);

            var rows = new List<IReadOnlyList<string>>
            {
                new[] { "Đơn đặt hàng (SO)", $"{soList.Count} đơn (P:{soPending} · A1:{soA1} · A2:{soA2})", $"{soPending + soA1} chờ duyệt", "Ưu tiên duyệt L1/L2" },
                new[] { "Hợp đồng Đại lý (HĐ)", $"{dcList.Count} HĐ ({dcApproved} đã duyệt)", HtcCopilotScopeHelper.FormatVnd(dcTotalAmount), "Theo dõi ký & nhận bản gốc" },
                new[] { "Kho xe & VIN", $"{tonKhoTotal} xe tồn · {availVins} VIN sẵn sàng", $"{mapCars} tổng VIN nhập", $"Đã xuất giao: {shippedCount} xe" },
                new[] { "Bảo lãnh Ngân hàng", $"{grtList.Count} BL ({grtActive.Count} hiệu lực · {grtPending} chờ)", HtcCopilotScopeHelper.FormatVnd(grtActiveLimit), $"Tổng hạn mức: {HtcCopilotScopeHelper.FormatVnd(grtTotalLimit)} · Sắp hết hạn: {grtExpiring}" },
                new[] { "Xưởng Dịch vụ (RO)", $"{roList.Count} RO ({roActive} đang sửa · {roDone} QT)", HtcCopilotScopeHelper.FormatVnd(roRevenue), "Tổng doanh thu công & PT" },
                new[] { "Bảo hành (Warranty)", $"{wcList.Count} claim ({wcPending} chờ) · {serWarrantyCount} BC BH", HtcCopilotScopeHelper.FormatVnd(wcTotalVal), "Gồm chi phí phụ tùng & nhân công" }
            };

            var summary = $"Tổng hợp KPI điều hành MiniHTC (trực tiếp từ DB): " +
                          $"{soList.Count} đơn SO ({soPending} chờ L1, {soA1} chờ L2, {soA2} hoàn tất), " +
                          $"{dcList.Count} HĐ đại lý ({HtcCopilotScopeHelper.FormatVnd(dcTotalAmount)}), " +
                          $"tồn kho {tonKhoTotal} xe ({availVins} VIN tự do), " +
                          $"{grtActive.Count} bảo lãnh hiệu lực ({HtcCopilotScopeHelper.FormatVnd(grtActiveLimit)}, {grtPending} chờ duyệt), " +
                          $"{roList.Count} lệnh RO (doanh thu {HtcCopilotScopeHelper.FormatVnd(roRevenue)}), " +
                          $"và {wcList.Count} yêu cầu bảo hành ({wcPending} chờ xử lý).";

            return new CopilotToolResult(
                Summary: summary,
                Table: new CopilotTableData("Chỉ số Điều hành Liên phân hệ MiniHTC", ["Phân hệ / Chỉ số", "Quy mô / Trạng thái", "Giá trị / Hạn mức", "Ghi chú"], rows),
                ExportLinks:
                [
                    new("Xuất Excel Tổng hợp (.xlsx)", "xlsx", "/api/export/overview.xlsx"),
                    new("In / Tải PDF Điều hành (.pdf)", "pdf", "/api/export/overview.pdf")
                ]);
        }
    }
}

/// <summary>
/// 2. Tra cứu 493 mã lỗi nghiệp vụ tiếng Việt từ LegacyErrorCodeRegistry.
/// </summary>
public sealed partial class LookupErrorCode493Tool : IVinaCopilotTool
{
    public string Name => "lookup_error_code_493";
    public string DisplayName => "Tra cứu 493 Mã lỗi Nghiệp vụ";
    public string Description => "Tìm kiếm trong danh mục 493 mã lỗi nghiệp vụ kế thừa (LegacyErrorCodeRegistry) theo mã code, tên hàm hoặc mô tả tiếng Việt.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Executive", "Sales", "Warehouse", "ServiceAdvisor", "Warranty", "Finance", "Admin", "User", "Guest"];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "ma loi", "error", "err", "tra loi", "493", "order_so", "commonappdata", "dmsser", "warrantyreport", "tst_", "ordersoapprove"
    ];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("code", "string", "Mã lỗi hoặc đoạn mã cần tra (ví dụ: OrderSOApprove1_InvalidDetailUnitPriceInit)", false),
        new("module", "string", "Tên phân hệ lỗi (nếu muốn lọc)", false),
        new("query", "string", "Câu hỏi hoặc từ khóa tìm kiếm", false)
    ];

    public Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var rawCode = HtcCopilotScopeHelper.GetArg(arguments, "code");
        var module = HtcCopilotScopeHelper.GetArg(arguments, "module");
        var query = HtcCopilotScopeHelper.GetArg(arguments, "query") ?? string.Empty;

        var underscoreMatch = ErrorCodeRegex().Match(query);
        var candidateCode = !string.IsNullOrWhiteSpace(rawCode) && rawCode.Contains('_')
            ? rawCode
            : (underscoreMatch.Success ? underscoreMatch.Value : rawCode);

        if (!string.IsNullOrWhiteSpace(candidateCode))
        {
            var exact = LegacyErrorCodeRegistry.Find(candidateCode);
            if (exact is not null)
            {
                var exactRows = new List<IReadOnlyList<string>>
                {
                    new[] { exact.Id.ToString(), exact.Code, exact.Module, exact.SuggestedHttpStatus.ToString(), exact.MessageVi }
                };
                return Task.FromResult(new CopilotToolResult(
                    Summary: $"Tìm thấy chính xác mã lỗi #{exact.Id} `{exact.Code}` (HTTP {exact.SuggestedHttpStatus}, phân hệ {exact.Module}): {exact.MessageVi}",
                    Table: new CopilotTableData($"Chi tiết mã lỗi {exact.Code} (trong 493 mã)", ["ID", "Mã lỗi chuẩn", "Phân hệ", "HTTP", "Diễn giải tiếng Việt"], exactRows),
                    EntityCode: exact.Code));
            }
        }

        var cleaned = !string.IsNullOrWhiteSpace(candidateCode)
            ? candidateCode
            : HtcCopilotScopeHelper.StripIntentPhrases(query,
                "tra cuu", "tra", "ma loi", "loi", "la gi", "la sao", "y nghia", "chi tiet", "493", "trong he thong");

        var matches = string.IsNullOrWhiteSpace(cleaned)
            ? LegacyErrorCodeRegistry.Search(null, module)
            : LegacyErrorCodeRegistry.Search(cleaned, module);

        if (matches.Count == 0 && !string.IsNullOrWhiteSpace(cleaned))
        {
            var splitWords = Regex.Replace(cleaned, "([a-z])([A-Z])", "$1 $2")
                .Replace('_', ' ');
            var tokens = VinaVietnameseIntentRouter.Normalize(splitWords)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(t => t.Length >= 3)
                .ToArray();
            matches = LegacyErrorCodeRegistry.All
                .Select(e =>
                {
                    var hay = VinaVietnameseIntentRouter.Normalize($"{e.Code} {e.Module} {e.MessageVi}".Replace('_', ' '));
                    var score = tokens.Count(tk => hay.Contains(tk, StringComparison.Ordinal));
                    return (e, score);
                })
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .Select(x => x.e)
                .ToList();
        }

        var top = matches.Take(12).ToList();
        if (top.Count == 0)
        {
            return Task.FromResult(new CopilotToolResult(
                Summary: $"Không tìm thấy mã lỗi khớp từ khóa '{cleaned}' trong danh mục {LegacyErrorCodeRegistry.All.Count} mã lỗi. Hãy thử nhập mã cụ thể hơn (vd: `OrderSOApprove1`, `InvalidVIN`, `TST_Mst_Part`)."));
        }

        var tableRows = top.Select(e => (IReadOnlyList<string>)
        [
            e.Id.ToString(),
            e.Code,
            e.Module,
            e.SuggestedHttpStatus.ToString(),
            e.MessageVi
        ]).ToList();

        return Task.FromResult(new CopilotToolResult(
            Summary: $"Tìm thấy {matches.Count} / {LegacyErrorCodeRegistry.All.Count} mã lỗi phù hợp (hiển thị {top.Count} kết quả đầu tiên).",
            Table: new CopilotTableData($"Kết quả tra cứu mã lỗi ({matches.Count}/{LegacyErrorCodeRegistry.All.Count})", ["ID", "Mã lỗi chuẩn", "Phân hệ", "HTTP", "Diễn giải tiếng Việt"], tableRows),
            EntityCode: top[0].Code));
    }

    [GeneratedRegex(@"\b[A-Za-z0-9]+(?:_[A-Za-z0-9]+)+\b")]
    private static partial Regex ErrorCodeRegex();
}

/// <summary>
/// 3. Tìm kiếm bất kỳ màn hình nào trong 1.726 màn hình hoặc 315 mẫu báo cáo .xls/.pdf kèm URL mở/tải trực tiếp.
/// </summary>
public sealed class SearchLegacyScreensAndXls315Tool(
    HtcScreenCatalogService screenCatalog) : IVinaCopilotTool
{
    public string Name => "search_legacy_screens_and_xls_315";
    public string DisplayName => "Tìm 1.726 Màn hình & 315 Mẫu Excel/PDF";
    public string Description => "Tìm kiếm trong 1.726 màn hình nghiệp vụ và 315 mẫu báo cáo .xls/.pdf kế thừa, trả về đường dẫn mở màn hình hoặc tải .xlsx/.pdf trực tiếp.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Executive", "Sales", "Warehouse", "ServiceAdvisor", "Warranty", "Finance", "Admin", "User", "Guest"];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "man hinh", "screen", "mau excel", "mau in", "xls", "xlsx", "bao cao",
        "report", "rpt", "1724", "1726", "315", "tim man", "tim mau", "form", "frm"
    ];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("query", "string", "Từ khóa tìm kiếm tên màn hình, form Frm..., hoặc báo cáo .xls", true),
        new("kind", "string", "Loại tìm: all, screen, xls", false)
    ];

    public Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var rawQuery = HtcCopilotScopeHelper.GetArg(arguments, "query") ?? string.Empty;
        var kind = (HtcCopilotScopeHelper.GetArg(arguments, "kind") ?? "all").Trim().ToLowerInvariant();

        var cleanKw = HtcCopilotScopeHelper.StripIntentPhrases(rawQuery,
            "tim kiem", "tim", "man hinh", "screen", "mau excel", "mau in", "bao cao",
            "excel", "pdf", "xls", "xlsx", "1724", "1726", "315", "o dau", "link", "duong dan", "hoac", "va");

        if (string.IsNullOrWhiteSpace(cleanKw))
            cleanKw = rawQuery.Trim();

        var screens = kind == "xls"
            ? Array.Empty<HtcScreenEntry>()
            : screenCatalog.Search(cleanKw, 7);

        var normKw = VinaVietnameseIntentRouter.Normalize(cleanKw);
        var tokens = normKw.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        var xlsMatches = kind == "screen"
            ? new List<LegacyXlsTemplate>()
            : LegacyXlsTemplateCatalog.All
                .Select(t =>
                {
                    var hay = VinaVietnameseIntentRouter.Normalize($"{t.Code} {t.FileName} {t.Title} {t.Module} {t.SourceForm}");
                    var score = 0;
                    if (!string.IsNullOrEmpty(normKw) && hay.Contains(normKw, StringComparison.Ordinal)) score += 20;
                    foreach (var tk in tokens)
                    {
                        if (hay.Contains(tk, StringComparison.Ordinal)) score += 5;
                    }
                    return (t, score);
                })
                .Where(x => x.score > 0 || string.IsNullOrEmpty(normKw))
                .OrderByDescending(x => x.score)
                .ThenBy(x => x.t.Id)
                .Take(7)
                .Select(x => x.t)
                .ToList();

        var rows = new List<IReadOnlyList<string>>();
        var links = new List<CopilotExportLink>();

        foreach (var s in screens)
        {
            rows.Add(["Màn hình SPA", s.File, $"{s.Title} ({s.Module})", s.Url]);
        }
        foreach (var x in xlsMatches)
        {
            var xlsxUrl = $"/api/v1/legacy-xls/{Uri.EscapeDataString(x.Code)}.xlsx";
            var pdfUrl = $"/api/v1/legacy-xls/{Uri.EscapeDataString(x.Code)}.pdf";
            rows.Add(["Mẫu XLS/PDF", x.FileName, $"{x.Title} ({x.Module})", $"{xlsxUrl} | {pdfUrl}"]);
        }

        if (screens.Count > 0)
        {
            links.Add(new($"Mở màn: {Truncate(screens[0].Title, 28)}", "screen", screens[0].Url));
        }
        foreach (var x in xlsMatches.Take(2))
        {
            links.Add(new($"{x.Code}.xlsx", "xlsx", $"/api/v1/legacy-xls/{Uri.EscapeDataString(x.Code)}.xlsx"));
            links.Add(new($"{x.Code}.pdf", "pdf", $"/api/v1/legacy-xls/{Uri.EscapeDataString(x.Code)}.pdf"));
        }

        if (rows.Count == 0)
        {
            return Task.FromResult(new CopilotToolResult(
                Summary: $"Không tìm thấy màn hình hay mẫu Excel/PDF nào khớp '{cleanKw}' trong kho {screenCatalog.All.Count:N0} màn hình và {LegacyXlsTemplateCatalog.All.Count} mẫu Excel."));
        }

        return Task.FromResult(new CopilotToolResult(
            Summary: $"Tìm thấy {screens.Count} màn hình (kho {screenCatalog.All.Count:N0} màn) và {xlsMatches.Count} mẫu báo cáo .xls/.pdf (kho {LegacyXlsTemplateCatalog.All.Count} mẫu) khớp từ khóa '{cleanKw}'. Bấm nút bên dưới để mở trực tiếp.",
            Table: new CopilotTableData($"Kết quả tìm kiếm Màn hình & Mẫu Excel/PDF ('{cleanKw}')", ["Loại", "Mã / Tên tệp", "Tiêu đề & Phân hệ", "Đường dẫn trực tiếp"], rows),
            ExportLinks: links));
    }

    private static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "…";
}

/// <summary>
/// 4. Liệt kê đơn đặt hàng SO (chờ duyệt L1/L2) và Bảo lãnh ngân hàng (chờ duyệt P).
/// </summary>
public sealed class ListPendingApprovalsSoGuaranteeTool(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor? httpAccessor = null) : IVinaCopilotTool
{
    public string Name => "list_pending_approvals_so_guarantee";
    public string DisplayName => "Danh sách Đơn SO & Bảo lãnh chờ duyệt";
    public string Description => "Liệt kê các đơn đặt hàng đại lý (SalesOrder trạng thái P/A1) và Bảo lãnh ngân hàng (BankGuarantee trạng thái P) đang chờ phê duyệt L1/L2.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.ReadOnly;
    public IReadOnlyList<string> AllowedRoles => ["Executive", "Sales", "Finance", "Admin"];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "cho duyet", "danh sach cho", "can duyet", "pending", "so cho duyet",
        "bao lanh cho duyet", "don hang cho", "liet ke don", "liet ke bao lanh", "chua duyet", "cap 1", "cap 2"
    ];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("docType", "string", "Loại chứng từ: all, so, guarantee", false),
        new("dealerCode", "string", "Lọc theo mã đại lý", false),
        new("query", "string", "Câu hỏi gốc", false)
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var (scope, orgId) = HtcCopilotScopeHelper.CreateTenantScope(scopeFactory, httpAccessor, actor);
        using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var docType = (HtcCopilotScopeHelper.GetArg(arguments, "docType") ?? "all").ToLowerInvariant();
            var dealerFilter = HtcCopilotScopeHelper.GetArg(arguments, "dealerCode");

            var pendingSos = docType == "guarantee"
                ? []
                : await db.SalesOrders.AsNoTracking()
                    .Where(x => x.OrgId == orgId && (x.Status == "P" || x.Status == "A1"))
                    .Where(x => string.IsNullOrEmpty(dealerFilter) || x.DealerCode.Contains(dealerFilter))
                    .OrderByDescending(x => x.Id)
                    .Take(15)
                    .ToListAsync(ct);

            var soIds = pendingSos.Select(s => s.Id).ToList();
            Dictionary<long, (int Qty, decimal Amount)> soLineStats = soIds.Count == 0
                ? new Dictionary<long, (int Qty, decimal Amount)>()
                : (await db.SalesOrderLines.AsNoTracking()
                    .Where(l => l.OrgId == orgId && soIds.Contains(l.SalesOrderId))
                    .Select(l => new { l.SalesOrderId, l.RequestedQuantity, l.UnitPrice })
                    .ToListAsync(ct))
                    .GroupBy(l => l.SalesOrderId)
                    .ToDictionary(g => g.Key, g => (Qty: g.Sum(x => x.RequestedQuantity), Amount: g.Sum(x => x.RequestedQuantity * x.UnitPrice)));

            var pendingGrts = docType == "so"
                ? []
                : await db.BankGuarantees.AsNoTracking()
                    .Where(x => x.OrgId == orgId && x.Status == "P")
                    .Where(x => string.IsNullOrEmpty(dealerFilter) || x.DealerCode.Contains(dealerFilter))
                    .OrderByDescending(x => x.Id)
                    .Take(15)
                    .ToListAsync(ct);

            var rows = new List<IReadOnlyList<string>>();
            foreach (var so in pendingSos)
            {
                soLineStats.TryGetValue(so.Id, out var stat);
                var stage = so.Status == "P" ? "Chờ L1 (P → A1)" : "Chờ L2 (A1 → A2)";
                var stepHint = so.Status == "P" ? $"Duyệt đơn {so.SoCode} (Cấp 1)" : $"Duyệt đơn {so.SoCode} (Cấp 2)";
                rows.Add(["Đơn đặt hàng SO", so.SoCode, $"{so.DealerCode} ({so.PayType ?? so.OrderType})", stage, $"{stat.Qty} xe · {HtcCopilotScopeHelper.FormatVnd(stat.Amount)}", stepHint]);
            }

            foreach (var g in pendingGrts)
            {
                rows.Add(["Bảo lãnh NH", g.GuaranteeNo, $"{g.DealerCode} · {g.BankCode}", "Chờ duyệt (P → A)", HtcCopilotScopeHelper.FormatVnd(g.TotalAmount), $"Phê duyệt bảo lãnh {g.GuaranteeNo}"]);
            }

            if (rows.Count == 0)
            {
                return new CopilotToolResult("Hiện không có đơn SO (P/A1) hoặc Bảo lãnh ngân hàng (P) nào đang chờ duyệt.");
            }

            return new CopilotToolResult(
                Summary: $"Có {pendingSos.Count} đơn SO đang chờ duyệt (L1/L2) và {pendingGrts.Count} bảo lãnh ngân hàng đang chờ duyệt. Người có quyền Executive/Finance/Admin có thể ra lệnh duyệt kèm Thẻ Xác Nhận.",
                Table: new CopilotTableData("Chứng từ SO & Bảo lãnh đang chờ phê duyệt", ["Loại", "Mã chứng từ", "Đại lý / Ngân hàng", "Trạng thái", "Số lượng / Giá trị", "Lệnh duyệt gợi ý"], rows));
        }
    }
}

/// <summary>
/// 5. Phê duyệt đơn hàng SO (L1/L2) hoặc Bảo lãnh ngân hàng — bắt buộc đi qua Confirm Card & ghi Audit Log.
/// </summary>
public sealed class ApproveSoOrGuaranteeDraftTool(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor? httpAccessor = null) : IVinaCopilotTool
{
    private const int BankGrtWarningPeriod = 3;

    public string Name => "approve_so_or_guarantee_draft";
    public string DisplayName => "Phê duyệt Đơn SO / Bảo lãnh Ngân hàng";
    public string Description => "Thực hiện phê duyệt đơn đặt hàng đại lý (SO: P→A1 hoặc A1→A2) hoặc bảo lãnh ngân hàng (P→A) sau khi người dùng xác nhận trên Thẻ Xác Nhận.";
    public CopilotAccessMode AccessMode => CopilotAccessMode.Mutating;
    public IReadOnlyList<string> AllowedRoles => ["Executive", "Finance", "Admin"];
    public IReadOnlyList<string> VietnameseKeywords =>
    [
        "phe duyet", "duyet don", "duyet so", "duyet bao lanh", "xac nhan duyet",
        "approve", "chot duyet", "duyet cap 1", "duyet cap 2", "duyet bl"
    ];
    public IReadOnlyList<VinaCopilotParameter> Parameters =>
    [
        new("targetCode", "string", "Mã đơn hàng SO (vd SO-2601-005) hoặc mã bảo lãnh (vd BL-2601-007)", true),
        new("docType", "string", "Loại chứng từ: auto, so, guarantee", false),
        new("remark", "string", "Ghi chú phê duyệt", false),
        new("query", "string", "Yêu cầu gốc của người dùng", false)
    ];

    public async Task<CopilotToolResult> ExecuteAsync(
        IReadOnlyDictionary<string, object?> arguments,
        CopilotActorContext actor,
        CancellationToken ct = default)
    {
        var code = HtcCopilotScopeHelper.ExtractDocCode(arguments);
        if (string.IsNullOrWhiteSpace(code))
        {
            return new CopilotToolResult("Thiếu mã chứng từ cần duyệt. Vui lòng nêu rõ mã đơn SO (vd `SO-2601-005`) hoặc mã bảo lãnh (vd `BL-2601-007`).");
        }

        var (scope, orgId) = HtcCopilotScopeHelper.CreateTenantScope(scopeFactory, httpAccessor, actor);
        using (scope)
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var docType = (HtcCopilotScopeHelper.GetArg(arguments, "docType") ?? "auto").ToLowerInvariant();
            var remark = HtcCopilotScopeHelper.GetArg(arguments, "remark");
            var actorName = actor.FullName ?? actor.Email ?? actor.UserId;
            var now = DateTime.Now;

            var looksLikeGrt = docType == "guarantee" || code.StartsWith("BL", StringComparison.OrdinalIgnoreCase) || code.StartsWith("GRT", StringComparison.OrdinalIgnoreCase);

            if (!looksLikeGrt)
            {
                var so = await db.SalesOrders.FirstOrDefaultAsync(x => x.OrgId == orgId && x.SoCode == code, ct);
                if (so is not null)
                {
                    if (so.Status == "P")
                    {
                        var lines = await db.SalesOrderLines.Where(l => l.OrgId == orgId && l.SalesOrderId == so.Id).ToListAsync(ct);
                        if (lines.Count == 0)
                            return new CopilotToolResult($"Không thể duyệt Cấp 1 đơn `{so.SoCode}`: đơn chưa có dòng chi tiết xe (`OrderSOApprove1_TableDetailBeBlank`).", EntityCode: so.SoCode);
                        if (lines.Any(l => string.IsNullOrWhiteSpace(l.YearProduction)))
                            return new CopilotToolResult($"Không thể duyệt Cấp 1 đơn `{so.SoCode}`: thiếu Năm sản xuất trên dòng xe (`OrderSOApprove1_WorkingDayNotBeSet`).", EntityCode: so.SoCode);

                        foreach (var l in lines)
                        {
                            l.ApprovedQuantity = l.ApprovedQuantity ?? l.RequestedQuantity;
                            l.UnitPriceInit = l.UnitPriceInit >= 1m ? l.UnitPriceInit : Math.Max(1m, l.UnitPrice);
                            l.ApprovedDate ??= now;
                            l.MapVINRanking = 5.0m;
                            if (!string.IsNullOrWhiteSpace(remark)) l.Remark = remark;
                        }

                        so.SPCode ??= "SP-2026-Q1";
                        so.SalesPolicy ??= remark ?? "Phê duyệt Cấp 1 qua HtcErpCopilot";
                        so.Status = "A1";
                        so.Approved1At = now;
                        so.ApprovedDate1 = now;
                        so.ApprovedDate ??= now;
                        so.ApprovedBy1 = actorName;
                        await db.SaveChangesAsync(ct);

                        return new CopilotToolResult(
                            Summary: $"Đã phê duyệt Cấp 1 đơn đặt hàng `{so.SoCode}` (Đại lý {so.DealerCode}): P → A1 ({lines.Count} dòng xe).",
                            Table: new CopilotTableData($"Kết quả duyệt SO {so.SoCode}", ["Mã chứng từ", "Loại", "Trước duyệt", "Sau duyệt", "Người duyệt"],
                                [[so.SoCode, "Đơn đặt hàng SO", "P (Chờ duyệt)", "A1 (Duyệt Cấp 1)", actorName]]),
                            ExportLinks: [new("Xuất PDF Điều hành (.pdf)", "pdf", "/api/export/overview.pdf")],
                            EntityCode: so.SoCode);
                    }

                    if (so.Status == "A1")
                    {
                        so.Status = "A2";
                        so.Approved2At = now;
                        so.ApprovedDate2 = now;
                        so.ApprovedBy2 = actorName;
                        await db.SaveChangesAsync(ct);

                        return new CopilotToolResult(
                            Summary: $"Đã phê duyệt Cấp 2 (chốt cuối) đơn đặt hàng `{so.SoCode}` (Đại lý {so.DealerCode}): A1 → A2.",
                            Table: new CopilotTableData($"Kết quả duyệt SO {so.SoCode}", ["Mã chứng từ", "Loại", "Trước duyệt", "Sau duyệt", "Người duyệt"],
                                [[so.SoCode, "Đơn đặt hàng SO", "A1 (Duyệt Cấp 1)", "A2 (Duyệt Cấp 2)", actorName]]),
                            ExportLinks: [new("Xuất PDF Điều hành (.pdf)", "pdf", "/api/export/overview.pdf")],
                            EntityCode: so.SoCode);
                    }

                    return new CopilotToolResult($"Đơn `{so.SoCode}` đang ở trạng thái `{so.Status}`, không thể phê duyệt tiếp (`CommonAppData_OrdSOStatusNotMatched`).", EntityCode: so.SoCode);
                }
            }

            var grt = await db.BankGuarantees.FirstOrDefaultAsync(x => x.OrgId == orgId && x.GuaranteeNo == code, ct);
            if (grt is not null)
            {
                if (grt.Status != "P")
                    return new CopilotToolResult($"Bảo lãnh `{grt.GuaranteeNo}` đang ở trạng thái `{grt.Status}`, chỉ duyệt khi ở trạng thái `P` (`CommonAppData_PaymentGuaranteeStatusNotMatched`).", EntityCode: grt.GuaranteeNo);

                var termActual = grt.TermActual >= BankGrtWarningPeriod ? grt.TermActual : grt.Term;
                if (grt.Term < BankGrtWarningPeriod)
                    return new CopilotToolResult($"Kỳ hạn đăng ký bảo lãnh `{grt.GuaranteeNo}` ({grt.Term} tháng) phải >= {BankGrtWarningPeriod} (`PaymentGuaranteeApprove_InvalidTerm`).", EntityCode: grt.GuaranteeNo);
                if (termActual < BankGrtWarningPeriod)
                    return new CopilotToolResult($"Kỳ hạn thực tế bảo lãnh `{grt.GuaranteeNo}` ({termActual} tháng) phải >= {BankGrtWarningPeriod} (`PaymentGuaranteeApprove_InvalidTermActual`).", EntityCode: grt.GuaranteeNo);

                grt.Status = "A";
                grt.ApprovedAt = now;
                grt.TermActual = termActual;
                grt.TermWarning = termActual - BankGrtWarningPeriod;
                grt.ApprovedBy = actorName;
                if (!string.IsNullOrWhiteSpace(remark)) grt.Remark = remark;

                var dtls = await db.BankGuaranteeDtls.Where(d => d.OrgId == orgId && d.GuaranteeId == grt.Id).ToListAsync(ct);
                foreach (var d in dtls) d.GuaranteeDetailStatus = "A";

                await db.SaveChangesAsync(ct);

                return new CopilotToolResult(
                    Summary: $"Đã phê duyệt Bảo lãnh ngân hàng `{grt.GuaranteeNo}` (ĐL {grt.DealerCode}, NH {grt.BankCode}, hạn mức {HtcCopilotScopeHelper.FormatVnd(grt.TotalAmount)}): P → A (lan {dtls.Count} dòng xe).",
                    Table: new CopilotTableData($"Kết quả duyệt Bảo lãnh {grt.GuaranteeNo}", ["Mã chứng từ", "Loại", "Trước duyệt", "Sau duyệt", "Kỳ cảnh báo"],
                        [[grt.GuaranteeNo, "Bảo lãnh NH", "P (Chờ duyệt)", "A (Đã duyệt)", $"{grt.TermWarning} tháng"]]),
                    ExportLinks: [new("Xuất PDF Điều hành (.pdf)", "pdf", "/api/export/overview.pdf")],
                    EntityCode: grt.GuaranteeNo);
            }

            return new CopilotToolResult($"Không tìm thấy đơn SO hoặc Bảo lãnh ngân hàng mang mã `{code}` trong đơn vị hiện tại.", EntityCode: code);
        }
    }
}

public static class HtcErpPlatformRegistration
{
    public static IServiceCollection AddHtcErpPlatform(
        this IServiceCollection services,
        string connectionString,
        IConfiguration? configuration = null)
    {
        services.AddHttpContextAccessor();
        services.AddSingleton<HtcScreenCatalogService>();

        services.AddSingleton<IVinaCopilotTool, GetExecutiveKpiSummaryTool>();
        services.AddSingleton<IVinaCopilotTool, LookupErrorCode493Tool>();
        services.AddSingleton<IVinaCopilotTool, SearchLegacyScreensAndXls315Tool>();
        services.AddSingleton<IVinaCopilotTool, ListPendingApprovalsSoGuaranteeTool>();
        services.AddSingleton<IVinaCopilotTool, ApproveSoOrGuaranteeDraftTool>();

        services.AddVinaCorePlatform(opts =>
        {
            opts.ConnectionString = connectionString;
            opts.SystemCode = "MiniHTC";
            opts.AiProvider = Environment.GetEnvironmentVariable("AI_PROVIDER") ?? configuration?["AI_PROVIDER"] ?? "auto";
            opts.GeminiApiKey = Environment.GetEnvironmentVariable("GEMINI_API_KEY") ?? configuration?["GEMINI_API_KEY"];
            opts.GeminiModel = Environment.GetEnvironmentVariable("GEMINI_MODEL") ?? configuration?["GEMINI_MODEL"];
            opts.OpenAiApiKey = Environment.GetEnvironmentVariable("OPENAI_API_KEY") ?? configuration?["OPENAI_API_KEY"];
            opts.OpenAiModel = Environment.GetEnvironmentVariable("OPENAI_MODEL") ?? configuration?["OPENAI_MODEL"];
            opts.ResolveActor = HtcCopilotActorResolver.Resolve;
            opts.Persona = new VinaCopilotPersona(
                BotName: "HtcErpCopilot",
                SystemCode: "MiniHTC",
                RoleTitle: "Trợ lý Điều hành & Nghiệp vụ Hyundai Thành Công (ERP)",
                WelcomeMessage: "Xin chào! Tôi là HtcErpCopilot của MiniHTC. Tôi có thể tổng hợp KPI điều hành liên phân hệ, tra 493 mã lỗi, tìm 1.726 màn hình & 315 mẫu Excel/PDF, kiểm tra danh sách chờ duyệt và chuẩn bị phê duyệt SO / Bảo lãnh (luôn có Thẻ Xác Nhận trước khi ghi DB).",
                SuggestedPrompts:
                [
                    "Tổng hợp chỉ số KPI điều hành SO, tồn kho VIN, bảo lãnh, RO",
                    "Tra mã lỗi DMSSer_ROWarrantyReport_Approve_Check_InvalidPartPrice",
                    "Tìm màn hình hoặc mẫu Excel bảo lãnh",
                    "Danh sách đơn SO và bảo lãnh đang chờ duyệt",
                    "Duyệt đơn SO-2601-005"
                ],
                SystemInstruction: "Bạn là HtcErpCopilot của hệ thống MiniHTC ERP (7 phân hệ Hyundai Thành Công). Trả lời ngắn gọn bằng tiếng Việt chuẩn xác, luôn ưu tiên gọi tool thực tế.");
        });

        return services;
    }
}

using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MiniHTC.Tests;

// Nút hành động của các màn dựng từ wwwroot/legacy-schemas.json phải gọi đúng một route có thật của app.
public sealed class LegacySchemaRouteTests : IDisposable
{
    // Nợ cũ đã ghi trong báo cáo viec-101: danh sách chỉ được ngắn đi.
    private static readonly HashSet<string> KnownBroken =
    [
        "mortgage.html DELETE /api/reqmortgages/{id}/delete-cars",
        "sales_mng_doc_req_dealer_tcg.html DELETE /api/sales/doc-req-dealer-tcg/{id}/cars/delete",
    ];
    // Địa chỉ kết thúc bằng "/" đã mất mã dòng; giao diện đang ẩn các nút này.
    private const int KnownLostKeyActions = 65;
    private const int KnownLostKeyDeletes = 14;

    private readonly string _db = Path.Combine(Path.GetTempPath(), $"minihtc_schema_{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public LegacySchemaRouteTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Development");
        b.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_db}");
    });

    private sealed record RowCall(string Screen, string Method, string Url, string Kind, bool IsDelete)
    {
        public override string ToString() => $"{Screen} {Method} {Url}";
    }

    private static string Root([System.Runtime.CompilerServices.CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(file)!, ".."));

    private static List<RowCall> ReadCalls()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "wwwroot", "legacy-schemas.json")));
        var calls = new List<RowCall>();
        foreach (var screen in doc.RootElement.EnumerateObject())
        {
            if (screen.Value.TryGetProperty("actions", out var actions))
                foreach (var a in actions.EnumerateArray())
                    calls.Add(new(screen.Name, a.GetProperty("method").GetString()!, a.GetProperty("url").GetString()!, a.GetProperty("kind").GetString()!, false));
            if (screen.Value.TryGetProperty("deleteEndpoint", out var del) && del.ValueKind == JsonValueKind.String)
                calls.Add(new(screen.Name, "DELETE", del.GetString()!, "delete", true));
        }
        return calls;
    }

    private static Regex ToRegex(string template) => new("^" + string.Concat(
        Regex.Split(template.Trim('/'), @"(\{[^}]*\})").Select(p =>
            !p.StartsWith('{') ? Regex.Escape(p)
            : p.StartsWith("{*") ? ".*"
            : Regex.IsMatch(p, @":(int|long)\b") ? @"\d+" : "[^/]+")) + "$", RegexOptions.IgnoreCase);

    private List<(string Method, Regex Path)> ReadRoutes()
    {
        using var client = _app.CreateClient();   // khởi động app để các route được nạp
        return _app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(m => (m, ToRegex(e.RoutePattern.RawText ?? ""))))
            .ToList();
    }

    private static bool Matches(List<(string Method, Regex Path)> routes, string method, string url)
    {
        var path = Regex.Replace(url.Split('?')[0], @"\{\w+\}", "1").Trim('/');
        return routes.Any(r => r.Method == method && r.Path.IsMatch(path));
    }

    [Fact]
    public void MoiHanhDongVaNutXoa_KhopMotEndpointThat()
    {
        var routes = ReadRoutes();
        var calls = ReadCalls();
        Assert.NotEmpty(calls);

        Assert.True(Matches(routes, "POST", "/api/dealerbanks/{dealerCode}/{bankCode}/toggle"));
        Assert.False(Matches(routes, "POST", "/api/wholesaledeals/{id}/confirm"));   // endpoint không tồn tại phải bị bắt

        var broken = calls.Where(c => !c.Url.EndsWith('/') && !Matches(routes, c.Method, c.Url)).Select(c => c.ToString()).ToHashSet();
        Assert.Empty(broken.Except(KnownBroken));
        Assert.Empty(KnownBroken.Except(broken));

        var lostKey = calls.Where(c => c.Url.EndsWith('/')).ToList();
        Assert.True(lostKey.Count(c => !c.IsDelete) <= KnownLostKeyActions, "Có thêm nút hành động mất mã dòng.");
        Assert.True(lostKey.Count(c => c.IsDelete) <= KnownLostKeyDeletes, "Có thêm nút xóa mất mã dòng.");
    }

    [Fact]
    public void KhongDiaChiNaoLapChoGiu_VaMoiNutCoNhanTiengViet()
    {
        using var labels = JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "clientapp", "src", "data", "legacyActionLabels.json")));
        foreach (var c in ReadCalls())
        {
            var names = Regex.Matches(c.Url, @"\{(\w+)\}").Select(m => m.Groups[1].Value).ToList();
            Assert.True(names.Count == names.Distinct(StringComparer.OrdinalIgnoreCase).Count(), $"Lặp chỗ giữ: {c}");
            Assert.False(c.Kind.Contains('{'), $"Tên hành động còn chỗ giữ: {c}");
            if (!c.Url.EndsWith('/'))
                Assert.True(labels.RootElement.TryGetProperty(c.Kind, out _), $"Thiếu nhãn tiếng Việt cho '{c.Kind}': {c}");
        }
    }

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); }
        catch (IOException ex) { Console.Error.WriteLine($"Chưa xóa được DB thử: {ex.Message}"); }
    }
}

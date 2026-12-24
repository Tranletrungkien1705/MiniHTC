using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MiniHTC.Tests;

// Chạy đúng Program.cs của app. Tiêu đề X-Test-Role thay cho phiên đăng nhập thật.
public sealed class AccountAdminGuardTests : IDisposable
{
    private static readonly string[] AccountRoutes =
    [
        "POST /api/sysusers/save",
        "POST /api/sysusers/delete",
        "POST /api/sysusers/reset-password",
        "POST /api/sysgroups/save",
        "POST /api/sysgroupobjects/save",
        "POST /api/sysgroupusers/save",
        "POST /api/sysobjects/save",
        "POST /api/ops/w5/bank-auth/users",
        "PUT /api/ops/w5/bank-auth/users/x",
        "POST /api/ops/w6/auth/users",
        "PUT /api/ops/w6/auth/users/x",
        "DELETE /api/ops/w6/auth/users/x",
        "POST /api/ops/w6/auth/users/x/reset-password",
        "POST /api/ops/w6/auth/groups",
        "DELETE /api/ops/w6/auth/groups/x",
        "POST /api/ops/w6/auth/objects",
        "POST /api/ops/w6/auth/map-group-user/save",
        "POST /api/ops/w6/auth/map-group-object/save",
        "POST /api/ops/w7/portal-menu-auth/seed-standard-menus",
        "POST /api/ops/w8/bank-portal/seed-menus",
        "POST /api/ops/w8/service-portal/seed-menus",
        "POST /api/ops/w8/gps-account/register",
        "POST /api/smsaccounts/x/reset-password",
        "POST /api/orgs/register",
    ];

    private readonly string _db = Path.Combine(Path.GetTempPath(), $"minihtc_guard_{Guid.NewGuid():N}.db");
    private readonly WebApplicationFactory<Program> _app;

    public AccountAdminGuardTests() => _app = new WebApplicationFactory<Program>().WithWebHostBuilder(b =>
    {
        b.UseEnvironment("Development");
        b.UseSetting("ConnectionStrings:DefaultConnection", $"Data Source={_db}");
        b.ConfigureServices(s => s.AddTransient<IStartupFilter, TestUser>());
    });

    private sealed class TestUser : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, go) =>
            {
                var role = ctx.Request.Headers["X-Test-Role"].ToString();
                if (role != "") ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new("sub", "u1"), new("name", "u1"), new("email", "u1@thu.vn"), new("role", role)], "Test", "name", "role"));
                return go();
            });
            next(app);
        };
    }

    private HttpClient Client(string role)
    {
        var client = _app.CreateClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", role);
        return client;
    }

    // Mọi dòng của các bảng tài khoản, nhóm, quyền, tổ chức.
    private List<string> Rows()
    {
        using var conn = new SqliteConnection($"Data Source={_db}");
        conn.Open();
        List<string> Read(string sql)
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            using var r = cmd.ExecuteReader();
            var rows = new List<string>();
            while (r.Read()) rows.Add(string.Join('|', Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : r.GetValue(i).ToString())));
            return rows;
        }
        return Read("SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name")
            .Where(t => Regex.IsMatch(t, "Sys|User|Group|Org|Inos|Agent|Account"))
            .SelectMany(t => Read($"SELECT * FROM \"{t}\"").Select(row => $"{t}|{row}")).ToList();
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string route)
    {
        var parts = route.Split(' ');
        return await client.SendAsync(new HttpRequestMessage(new HttpMethod(parts[0]), parts[1]) { Content = JsonContent.Create(new { }) });
    }

    [Fact]
    public async Task VaiThuong_BiChanMoiNhomDuongTaiKhoan_CoSoDuLieuKhongDoi_QuanTriVanLamDuoc()
    {
        using var admin = Client("Admin");
        await admin.GetAsync("/healthz");
        var before = Rows();
        Assert.NotEmpty(before);
        foreach (var role in new[] { "Sales", "Dealer", "User" })
        {
            using var low = Client(role);
            foreach (var route in AccountRoutes)
            {
                var res = await SendAsync(low, route);
                Assert.True(res.StatusCode == HttpStatusCode.Forbidden && (await res.Content.ReadAsStringAsync()).Contains("error"), $"{role} {route}: {res.StatusCode}");
            }
            Assert.NotEqual(HttpStatusCode.Forbidden, (await SendAsync(low, "POST /api/sysusers/change-password")).StatusCode);
        }
        Assert.Equal(before, Rows());

        var created = await admin.PostAsJsonAsync("/api/sysusers/save", new { userCode = "MOITHU", userName = "Người Mới", userPassword = "Mk-thu-123" });
        Assert.True(created.StatusCode == HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        Assert.NotEqual(before, Rows());
        foreach (var route in AccountRoutes)
            Assert.NotEqual(HttpStatusCode.Forbidden, (await SendAsync(admin, route)).StatusCode);
    }

    [Fact]
    public async Task DanhSachTaiKhoan_ChiQuanTriXem()
    {
        string[] closed = ["/api/sysusers", "/api/sysusers/KIEN/objects", "/api/sysusers/KIEN/effective-objects", "/api/sysusers/current?userCode=KIEN",
            "/api/ops/w5/bank-auth/users", "/api/ops/w6/auth/users", "/api/ops/w6/auth/users/KIEN", "/api/ops/w6/auth/map-group-user"];
        using var admin = Client("Admin");
        foreach (var url in closed)
            Assert.NotEqual(HttpStatusCode.Forbidden, (await admin.GetAsync(url)).StatusCode);
        foreach (var role in new[] { "Sales", "Dealer", "User" })
        {
            using var low = Client(role);
            foreach (var url in closed)
                Assert.True((await low.GetAsync(url)).StatusCode == HttpStatusCode.Forbidden, $"{role} {url}");
            Assert.NotEqual(HttpStatusCode.Forbidden, (await low.GetAsync("/api/sysusers/current")).StatusCode);
            Assert.NotEqual(HttpStatusCode.Forbidden, (await low.GetAsync("/api/ops/w5/bank-auth/current-user")).StatusCode);
        }
    }

    [Fact]
    public async Task PhuTungCuaDeNghiBaoHanh_DocDuoc_KhongLoi500()
    {
        using var admin = Client("Admin");
        var res = await admin.GetAsync("/api/warrantyclaims/1/parts");
        Assert.True(res.StatusCode == HttpStatusCode.OK, $"{res.StatusCode}");
        Assert.Contains("totalAmount", await res.Content.ReadAsStringAsync());
    }

    public void Dispose()
    {
        _app.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_db); }
        catch (IOException ex) { Console.Error.WriteLine($"Chưa xóa được DB thử: {ex.Message}"); }
    }
}

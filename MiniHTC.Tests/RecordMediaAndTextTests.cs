using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MiniHTC.Data;
using MiniHTC.Endpoints;
using Xunit;

namespace MiniHTC.Tests;

public sealed class RecordMediaAndTextTests
{
    private sealed class AnyUser(IOptionsMonitor<AuthenticationSchemeOptions> o, ILoggerFactory l, UrlEncoder e) : AuthenticationHandler<AuthenticationSchemeOptions>(o, l, e)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(Request.Headers.ContainsKey("X-User")
            ? AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity([new Claim("name", "ops")], "T", "name", "role")), "T")) : AuthenticateResult.NoResult());
    }

    [Fact]
    public async Task PictureOfACarModel_IsKeptOnTheServer()
    {
        await using var cn = new SqliteConnection("DataSource=:memory:"); await cn.OpenAsync();
        var b = WebApplication.CreateBuilder(["--environment=Testing"]); b.WebHost.UseUrls("http://127.0.0.1:0");
        b.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(cn)); b.Services.AddScoped<ITenantContext, TenantContext>();
        b.Services.AddAuthentication("T").AddScheme<AuthenticationSchemeOptions, AnyUser>("T", _ => { }); b.Services.AddAuthorization();
        await using var app = b.Build(); app.UseAuthentication(); app.UseAuthorization(); app.MapRecordMedia();
        using (var s = app.Services.CreateScope()) await s.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        await app.StartAsync(); using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };

        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/record-media/model")).StatusCode);
        http.DefaultRequestHeaders.Add("X-User", "1");
        foreach (var url in new[] { "https://a.vn/1.png", "https://a.vn/2.png" }) // second save edits the same record
            Assert.Equal(HttpStatusCode.OK, (await http.PutAsJsonAsync("/api/record-media/model/tucson", new { imageUrl = url })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.PutAsJsonAsync("/api/record-media/model/tucson", new { imageUrl = "javascript:alert(1)" })).StatusCode);
        var items = (await http.GetFromJsonAsync<JsonElement>("/api/record-media/model")).GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal("https://a.vn/2.png", items[0].GetProperty("imageUrl").GetString());
    }

    [Fact]
    public void ServerMessages_AreReadableVietnamese()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory); while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MiniHTC.csproj"))) dir = dir.Parent;
        var broken = new Regex("\u00c6\u00b0|\u00c4\u2018|\u00e1\u00ba|\u00e1\u00bb|\u0102[\u00a1-\u00bf]"); // UTF-8 read as Windows-1258
        var hits = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "Modules"), "*.cs", SearchOption.AllDirectories).Where(f => broken.IsMatch(File.ReadAllText(f))).Select(Path.GetFileName);
        Assert.Empty(hits);
    }
}

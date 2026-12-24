using VinaCore.Core.Data;

namespace MiniHTC.Data;

/// <summary>Chọn chuỗi kết nối; nhận cả URI postgres:// lẫn dạng Host=...</summary>
public static class DbUtil
{
    public static bool IsPostgres(string conn) => VinaDbUtil.IsPostgreSql(conn);

    public static string ResolveConnection(Microsoft.Extensions.Configuration.IConfiguration cfg) =>
        System.Environment.GetEnvironmentVariable("CONNECTION_STRING")
        ?? System.Environment.GetEnvironmentVariable("DATABASE_URL")
        ?? cfg.GetConnectionString("DefaultConnection")
        ?? "Data Source=minihtc.db";

    public static bool ShouldDeferSeed(Microsoft.Extensions.Configuration.IConfiguration cfg, Microsoft.Extensions.Hosting.IHostEnvironment env)
        => !env.IsEnvironment("Testing") && IsPostgres(ResolveConnection(cfg));

    public static string ToNpgsql(string uri) => VinaDbUtil.ToNpgsql(uri);
}

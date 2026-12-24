using System.Text.RegularExpressions;
using VinaCore.Core.Security;

namespace MiniHTC.Services;

/// <summary>
/// Chỉ quản trị viên được đọc danh sách tài khoản và thành viên nhóm; người khác chỉ xem được tài khoản của mình (sysusers/current không kèm userCode).
/// Chỉ quản trị viên được ghi vào nhóm đường quản lý tài khoản, vai, nhóm quyền, tổ chức và đặt lại mật khẩu của người khác. Tự đổi mật khẩu phải nhập mật khẩu cũ nên không bị chặn.
/// Thêm API quản lý tài khoản mới thì thêm tên nhóm vào mẫu dưới đây.
/// </summary>
public static class AccountAdminGuard
{
    private static readonly Regex AdminOnly = new(
        @"^/api/(sysusers/(?!change-password$)|sysgroups/|sysgroupobjects/|sysgroupusers/|sysobjects/|ops/w5/bank-auth/users|ops/w6/auth/|ops/w7/portal-menu-auth/|ops/w8/(bank|service)-portal/seed-menus$|ops/w8/gps-account/register$|smsaccounts/[^/]+/reset-password$|orgs/register$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex AdminOnlyRead = new(
        @"^/api/(sysusers(?!/(current|change-password)$)|sysgroupusers|ops/w5/bank-auth/users|ops/w6/auth)(/|$)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Đặt ngay sau bước nhận diện người dùng.</summary>
    public static IApplicationBuilder UseAccountAdminGuard(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        var method = ctx.Request.Method;
        var write = !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method);
        var path = (ctx.Request.Path.Value ?? "").TrimEnd('/');
        var readsOther = AdminOnlyRead.IsMatch(path)
            || (path.Equals("/api/sysusers/current", StringComparison.OrdinalIgnoreCase) && ctx.Request.Query.ContainsKey("userCode"));
        if (ctx.User.Identity?.IsAuthenticated == true
            && (readsOther || (write && AdminOnly.IsMatch(path)))
            && !VinaScreenRbacEndpoints.IsAdminPrincipal(ctx.User))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            await ctx.Response.WriteAsJsonAsync(new { error = "Chỉ quản trị viên được xem và quản lý tài khoản, vai, nhóm quyền và đặt lại mật khẩu của người khác." });
            return;
        }
        await next();
    });
}

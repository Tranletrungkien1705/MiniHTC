using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using MiniHTC.Data;

namespace MiniHTC.Services;

/// <summary>Tài khoản MiniSSO chỉ thấy dữ liệu của tổ chức ghi trong phiên. MiniHTC chỉ có một tổ chức sở hữu dữ liệu.</summary>
public static class SessionTenant
{
    public const string Message = "Tổ chức của tài khoản chưa có trong hệ thống này nên không xem và không ghi được dữ liệu. Hãy liên hệ quản trị viên.";

    // Tổ chức trong MiniSSO đang sở hữu dữ liệu có sẵn của app. Đổi chủ dữ liệu thì chỉ sửa dòng này.
    private static readonly string[] Home = ["VinaCore"];
    private static readonly string[] Open = ["/api/auth", "/api/v1/auth", "/api/v1/consent"];

    /// <summary>Đặt sau bước xác thực và bước nhận khóa tổ chức, trước mọi chỗ dùng AppDbContext.</summary>
    public static async Task InvokeAsync(HttpContext ctx, RequestDelegate next)
    {
        var name = (ctx.User.FindFirst("tenant")?.Value ?? "").Trim();
        var tenant = ctx.RequestServices.GetRequiredService<ITenantContext>();
        // Đã chọn tổ chức khác bằng khóa riêng thì giữ. Khóa của tổ chức có sẵn nằm trong mã nguồn nên không được tính.
        if (ctx.User.Identity?.IsAuthenticated == true && name.Length > 0 && !Home.Contains(name, StringComparer.OrdinalIgnoreCase)
            && tenant.OrgId == TenantContext.DefaultOrgId && !await IsPublicAsync(ctx))
        {
            // Các bảng đọc bằng SQL thô không có cột tổ chức nên không lọc được: tổ chức khác thì chặn cả đọc lẫn ghi.
            tenant.OrgId = Guid.Empty;
            if (ctx.Request.Path.StartsWithSegments("/api") && !Open.Any(p => ctx.Request.Path.StartsWithSegments(p)))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { error = Message });
                return;
            }
        }
        await next(ctx);
    }

    // Trang khách chưa đăng nhập cũng xem được thì giữ như khách.
    private static async Task<bool> IsPublicAsync(HttpContext ctx)
    {
        if (ctx.GetEndpoint()?.Metadata is not { } meta || meta.GetMetadata<IAllowAnonymous>() is not null) return true;
        return meta.GetMetadata<IAuthorizeData>() is null
            && (!ctx.Request.Path.StartsWithSegments("/api")
                || await ctx.RequestServices.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync() is null);
    }
}

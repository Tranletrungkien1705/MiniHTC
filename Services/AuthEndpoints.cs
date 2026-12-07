using System.Security.Claims;
using System.Text.Json;

namespace MiniHTC.Services;

public sealed record AuthLoginDto(string? Email, string? Password);

/// <summary>Endpoint xác thực Email + Mật khẩu qua MiniSSO dùng cookie phiên HttpOnly vc_access_token.</summary>
public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app, string ssoAuthority)
    {
        var ssoClientSecret = Environment.GetEnvironmentVariable("SSO_CLIENT_SECRET") ?? "service-secret-demo";

        app.MapPost("/api/auth/login", async (AuthLoginDto dto, HttpContext ctx, IHttpClientFactory hf) =>
        {
            var email = (dto.Email ?? "").Trim();
            var password = dto.Password ?? "";
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password))
                return Results.BadRequest(new { error = "Vui lòng nhập đầy đủ email và mật khẩu." });

            var tokenUrl = $"{ssoAuthority.TrimEnd('/')}/oauth/token";
            var http = hf.CreateClient();
            http.Timeout = TimeSpan.FromSeconds(35);

            HttpResponseMessage? resp = null;
            string body = "";
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    using var form = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["grant_type"] = "password",
                        ["client_id"] = "fleet-service",
                        ["client_secret"] = ssoClientSecret,
                        ["username"] = email,
                        ["password"] = password,
                        ["scope"] = "openid profile email roles"
                    });
                    resp = await http.PostAsync(tokenUrl, form, ctx.RequestAborted);
                    body = await resp.Content.ReadAsStringAsync(ctx.RequestAborted);
                    if ((int)resp.StatusCode is 502 or 503 or 504 && attempt == 0)
                    {
                        resp.Dispose();
                        await Task.Delay(2000, ctx.RequestAborted);
                        continue;
                    }
                    break;
                }
                catch (Exception) when (attempt == 0 && !ctx.RequestAborted.IsCancellationRequested)
                {
                    await Task.Delay(2000, ctx.RequestAborted);
                }
                catch (Exception ex)
                {
                    return Results.Json(new { error = $"Không kết nối được máy chủ xác thực SSO: {ex.Message}" }, statusCode: 502);
                }
            }

            if (resp is null)
                return Results.Json(new { error = "Không kết nối được máy chủ xác thực SSO. Vui lòng thử lại." }, statusCode: 502);

            using (resp)
            {
                if (!resp.IsSuccessStatusCode)
                {
                    if ((int)resp.StatusCode is 400 or 401 or 403)
                        return Results.Json(new { error = "Email hoặc mật khẩu không đúng." }, statusCode: 401);
                    return Results.Json(new { error = $"Máy chủ SSO trả về lỗi ({(int)resp.StatusCode}). Vui lòng thử lại." }, statusCode: 502);
                }

                string? accessToken = null;
                int expiresIn = 28800;
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    if (doc.RootElement.TryGetProperty("access_token", out var at)) accessToken = at.GetString();
                    if (doc.RootElement.TryGetProperty("expires_in", out var ex) && ex.TryGetInt32(out var secs) && secs > 0) expiresIn = secs;
                }
                catch { }

                if (string.IsNullOrWhiteSpace(accessToken))
                    return Results.Json(new { error = "Phản hồi từ máy chủ SSO không hợp lệ." }, statusCode: 502);

                ctx.Response.Cookies.Append("vc_access_token", accessToken, new CookieOptions
                {
                    HttpOnly = true,
                    SameSite = SameSiteMode.Lax,
                    Secure = ctx.Request.IsHttps,
                    Path = "/",
                    MaxAge = TimeSpan.FromSeconds(expiresIn)
                });

                return Results.Ok(new { access_token = accessToken, token_type = "Bearer", email });
            }
        }).AllowAnonymous();

        app.MapPost("/api/auth/logout", (HttpContext ctx) =>
        {
            ctx.Response.Cookies.Delete("vc_access_token", new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = ctx.Request.IsHttps,
                Path = "/"
            });
            return Results.Ok(new { ok = true });
        }).AllowAnonymous();

        app.MapGet("/api/auth/session", (ClaimsPrincipal u) =>
        {
            var authenticated = u.Identity?.IsAuthenticated == true;
            if (!authenticated)
                return Results.Ok(new { authenticated = false, name = (string?)null, email = (string?)null, roles = Array.Empty<string>() });
            var name = u.Identity?.Name ?? u.FindFirst("name")?.Value ?? u.FindFirst("sub")?.Value;
            var email = u.FindFirst("email")?.Value;
            var roles = u.FindAll("role").Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return Results.Ok(new { authenticated = true, name, email, roles });
        }).AllowAnonymous();
    }
}

using System.Security.Cryptography;
using System.Text;

namespace PerfKit.Web;

/// <summary>
/// Loopback-only guard: Host allow-list (DNS-rebinding), token-to-cookie handshake, and a custom
/// header on state-changing requests (CSRF).
/// </summary>
public sealed class LocalGuard
{
    public static string CookieNameFor(int port) => $"perfkit_{port}";
    private readonly string cookieName;
    private readonly RequestDelegate next;
    private readonly string[] allowedHosts;
    private readonly byte[] tokenBytes;

    public LocalGuard(RequestDelegate next, int port, string token)
    {
        this.next = next;
        cookieName = CookieNameFor(port);
        allowedHosts = [$"localhost:{port}", $"127.0.0.1:{port}", $"[::1]:{port}"];
        tokenBytes = Encoding.UTF8.GetBytes(token);
    }

    public async Task InvokeAsync(HttpContext ctx)
    {
        // Anti-framing on every response (no default-src: the page has an inline theme script).
        ctx.Response.Headers["X-Frame-Options"] = "DENY";
        ctx.Response.Headers["Content-Security-Policy"] = "frame-ancestors 'none'";
        var req = ctx.Request;
        var host = req.Host.Value ?? "";
        if (!allowedHosts.Contains(host, StringComparer.OrdinalIgnoreCase))
        {
            ctx.Response.StatusCode = StatusCodes.Status421MisdirectedRequest;
            return;
        }

        if (HttpMethods.IsGet(req.Method) && req.Path == "/" && req.Query.TryGetValue("t", out var t)
            && Matches(t.ToString()))
        {
            ctx.Response.Cookies.Append(cookieName, t.ToString(), new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Strict,
                Path = "/",
            });
            ctx.Response.Redirect("/");
            return;
        }

        if (!req.Cookies.TryGetValue(cookieName, out var cookie) || !Matches(cookie))
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            ctx.Response.ContentType = "text/html; charset=utf-8";
            await ctx.Response.WriteAsync(
                "<!doctype html><meta charset=\"utf-8\"><p>Mở lại PerfKit bằng đường link in trong cửa sổ dòng lệnh.</p>");
            return;
        }

        if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) && req.Headers["X-PerfKit"] != "1")
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        await next(ctx);
    }

    private bool Matches(string? value)
    {
        if (value is null) return false;
        var bytes = Encoding.UTF8.GetBytes(value);
        // FixedTimeEquals returns false (no throw) on length mismatch.
        return CryptographicOperations.FixedTimeEquals(bytes, tokenBytes);
    }
}

using Microsoft.AspNetCore.TestHost;
using Xunit;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class LocalGuardTests
{
    static async Task<HttpResponseMessage> Send(HttpRequestMessage req)
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            client.BaseAddress = new Uri("http://localhost:7720");
            return await client.SendAsync(req);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task ResponsesCarryAntiFramingHeaders()
    {
        var r = await Send(Req(HttpMethod.Get, "/", cookie: "perfkit_7720=" + Token));
        Assert.Equal("DENY", string.Join(",", r.Headers.GetValues("X-Frame-Options")));
        Assert.Equal("frame-ancestors 'none'", string.Join(",", r.Headers.GetValues("Content-Security-Policy")));
    }

    [Fact]
    public async Task ForeignHostIsRejected()
    {
        var r = await Send(Req(HttpMethod.Get, "/", "evil.example:7720", "perfkit_7720=" + Token));
        Assert.Equal(421, (int)r.StatusCode);
    }

    [Fact]
    public async Task NoCookieIsUnauthorized()
    {
        var r = await Send(Req(HttpMethod.Get, "/api/state"));
        Assert.Equal(401, (int)r.StatusCode);
        Assert.Contains("Mở lại PerfKit", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task TokenLinkSetsCookieAndRedirects()
    {
        var r = await Send(Req(HttpMethod.Get, "/?t=" + Token));
        Assert.Equal(302, (int)r.StatusCode);
        Assert.Equal("/", r.Headers.Location?.ToString());
        var cookie = string.Join(";", r.Headers.GetValues("Set-Cookie")).ToLowerInvariant();
        Assert.Contains("perfkit_7720=", cookie);
        Assert.Contains("httponly", cookie);
        Assert.Contains("samesite=strict", cookie);
    }

    [Fact]
    public async Task WrongTokenIsUnauthorized()
    {
        var r = await Send(Req(HttpMethod.Get, "/?t=nope"));
        Assert.Equal(401, (int)r.StatusCode);
        Assert.False(r.Headers.Contains("Set-Cookie"));
    }

    [Fact]
    public async Task PostWithoutHeaderIsForbidden()
    {
        var r = await Send(Req(HttpMethod.Post, "/api/sessions/refresh", cookie: "perfkit_7720=" + Token));
        Assert.Equal(403, (int)r.StatusCode);
    }

    [Fact]
    public async Task IndexServedWithCookie()
    {
        var r = await Send(Req(HttpMethod.Get, "/", cookie: "perfkit_7720=" + Token));
        Assert.Equal(200, (int)r.StatusCode);
        Assert.StartsWith("text/html", r.Content.Headers.ContentType?.MediaType ?? "");
        Assert.Contains("<", await r.Content.ReadAsStringAsync());
    }
}

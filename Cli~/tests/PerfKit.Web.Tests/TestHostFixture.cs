using Microsoft.AspNetCore.Builder;
using PerfKit.App;
using PerfKit.Cli.Settings;

namespace PerfKit.Web.Tests;

internal static class TestHostFixture
{
    public const int Port = 7720;
    public const string Token = "tok-123";

    public static (WebApplication App, Func<AppShell> Shell, string Dir) Create(string? perfDataOverride = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "perfkit-web-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new AppSettings { PerfDataDir = dir, PerfDataDirOverride = perfDataOverride };
        AppShell? shell = null;
        var app = PerfKitServer.Build(new WebOptions(Port, true, null), settings, Token,
            loop => shell = new AppShell(settings, loop.Post, null, false, Path.Combine(dir, "settings.json")),
            useTestServer: true);
        return (app, () => shell!, dir);
    }

    public static HttpRequestMessage Req(HttpMethod m, string path, string host = "localhost:7720", string? cookie = null)
    {
        var r = new HttpRequestMessage(m, path);
        r.Headers.Host = host;
        if (cookie != null) r.Headers.Add("Cookie", cookie);
        return r;
    }
}

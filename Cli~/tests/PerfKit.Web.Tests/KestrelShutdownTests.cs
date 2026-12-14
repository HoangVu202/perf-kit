using System.Diagnostics;
using PerfKit.App;
using PerfKit.Cli.Settings;
using Xunit;

namespace PerfKit.Web.Tests;

/// <summary>Real Kestrel (not TestServer): an open SSE stream must not hold shutdown past ShutdownTimeout.</summary>
public class KestrelShutdownTests
{
    [Fact]
    public async Task OpenEventStreamDoesNotBlockRealShutdown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "perfkit-web-kestrel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var port = PortPicker.FirstFree(7790, 40);
        var settings = new AppSettings { PerfDataDir = dir };
        var app = PerfKitServer.Build(new WebOptions(port, true, null), settings, "tok-k",
            loop => new AppShell(settings, loop.Post, null, false, Path.Combine(dir, "settings.json")));
        try
        {
            await app.StartAsync();
            using var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            var req = new HttpRequestMessage(HttpMethod.Get, $"http://127.0.0.1:{port}/api/events");
            req.Headers.Add("Cookie", $"perfkit_{port}=tok-k");
            using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType);
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync());
            Assert.Equal("event: state", await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5)));

            var sw = Stopwatch.StartNew();
            var stop = app.StopAsync();
            var done = await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(6)));
            Assert.Same(stop, done);
            await stop;
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        }
        finally
        {
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

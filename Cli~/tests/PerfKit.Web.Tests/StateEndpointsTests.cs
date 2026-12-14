using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Xunit;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class StateEndpointsTests
{
    const string Cookie = "perfkit_7720=" + Token;

    [Fact]
    public async Task StateEndpointReturnsAllPages()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await client.SendAsync(Req(HttpMethod.Get, "/api/state", cookie: Cookie));
            Assert.Equal(System.Net.HttpStatusCode.OK, r.StatusCode);
            var j = JsonDocument.Parse(await r.Content.ReadAsStringAsync()).RootElement;
            foreach (var k in StateHub.PageKeys) Assert.True(j.TryGetProperty(k, out _), k);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task OpenEventStreamDoesNotBlockShutdown()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            using var resp = await client.SendAsync(Req(HttpMethod.Get, "/api/events", cookie: Cookie),
                HttpCompletionOption.ResponseHeadersRead);
            Assert.Equal("text/event-stream", resp.Content.Headers.ContentType?.MediaType);
            using var reader = new StreamReader(await resp.Content.ReadAsStreamAsync());
            Assert.Equal("event: state", await reader.ReadLineAsync()); // stream is live
            var sw = Stopwatch.StartNew();
            await app.StopAsync();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        }
        finally
        {
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

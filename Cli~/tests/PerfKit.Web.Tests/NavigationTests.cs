using System.Net;
using Microsoft.AspNetCore.TestHost;
using PerfKit.Cli.Settings;
using Xunit;
using static PerfKit.Web.Tests.ApiTestHelpers;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class NavigationTests
{
    [Fact]
    public async Task LeavingDevicesStopsMonitor()
    {
        var (app, shell, dir) = Create();
        try
        {
            // A file that exists makes the adb path resolve, so the poller starts (it only ever fails to launch it).
            var fakeAdb = Path.Combine(dir, "fake-adb.exe");
            File.WriteAllText(fakeAdb, "not an executable");
            ((AppSettings)app.Services.GetService(typeof(AppSettings))!).AdbPath = fakeAdb;
            await app.StartAsync();
            var loop = (UiLoop)app.Services.GetService(typeof(UiLoop))!;
            using var client = app.GetTestClient();

            Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "/api/nav", "{\"page\":\"devices\"}")).StatusCode);
            Assert.True(await loop.InvokeAsync(() => shell().Devices.MonitorRunning));

            Assert.Equal(HttpStatusCode.OK, (await PostAsync(client, "/api/nav", "{\"page\":\"sessions\"}")).StatusCode);
            Assert.False(await loop.InvokeAsync(() => shell().Devices.MonitorRunning));
            var s = await StateAsync(client);
            Assert.Equal("sessions", s.GetProperty("app").GetProperty("currentPage").GetString());
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task UnknownPageIs400()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/nav", "{\"page\":\"nope\"}")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/nav", "{}")).StatusCode);
            var s = await StateAsync(client);
            Assert.Equal("devices", s.GetProperty("app").GetProperty("currentPage").GetString());
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }

    [Fact]
    public async Task CompareRequestedSwitchesCurrentPage()
    {
        var (app, shell, dir) = Create();
        try
        {
            var a = MakeSession(dir, "a");
            var b = MakeSession(dir, "b");
            await app.StartAsync();
            var loop = (UiLoop)app.Services.GetService(typeof(UiLoop))!;
            using var client = app.GetTestClient();
            await loop.InvokeAsync(() => { shell().RequestCompareForTest(a, b); return 0; });
            var s = await StateAsync(client);
            Assert.Equal("compare", s.GetProperty("app").GetProperty("currentPage").GetString());
            Assert.Contains("a", s.GetProperty("compare").GetProperty("baselineText").GetString());
        }
        finally { await CommandTableTests.Cleanup(app, dir); }
    }
}

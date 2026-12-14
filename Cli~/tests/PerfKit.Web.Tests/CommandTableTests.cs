using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using PerfKit.Cli.Settings;
using Xunit;
using static PerfKit.Web.Tests.ApiTestHelpers;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class CommandTableTests
{
    [Fact]
    public async Task UnknownCommandIs404()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/sessions/nope");
            Assert.Equal(HttpStatusCode.NotFound, r.StatusCode);
            Assert.Contains("Lệnh không tồn tại", await r.Content.ReadAsStringAsync());
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task MissingArgumentIs400()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/compare/pickBaseline", "{}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Contains("error", await r.Content.ReadAsStringAsync());
            r = await PostAsync(client, "/api/compare/pickBaseline", "{\"path\":5}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            r = await PostAsync(client, "/api/compare/pickBaseline", "not json");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            r = await PostAsync(client, "/api/devices/switchToWifi", "{\"serial\":\"nope\"}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task ValidCommandIs202()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/devices/cancel");
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task SettingsSetAndSaveWritesFile()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/settings/set", "{\"perfDataDir\":\"X\",\"autoExportSnapshots\":true}");
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
            r = await PostAsync(client, "/api/settings/save");
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
            await Barrier(app);
            Assert.Equal("X", AppSettings.Load(Path.Combine(dir, "settings.json")).PerfDataDir);
            r = await PostAsync(client, "/api/settings/set", "{\"autoExportSnapshots\":\"yes\"}");
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task PerfDataOverrideIsNeverSavedToSettingsFile()
    {
        var over = Path.Combine(Path.GetTempPath(), "perfkit-web-override-" + Guid.NewGuid().ToString("N"));
        var (app, _, dir) = Create(over);
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var r = await PostAsync(client, "/api/devices/set", "{\"autoReconnectWifi\":false}");
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
            await Barrier(app);
            var file = Path.Combine(dir, "settings.json");
            Assert.True(File.Exists(file));
            var saved = AppSettings.Load(file);
            Assert.False(saved.AutoReconnectWifi);
            Assert.Equal(dir, saved.PerfDataDir); // the stored value, not the per-run override
            Assert.DoesNotContain("PerfDataDirOverride", File.ReadAllText(file));
            // Settings page keeps showing the stored value.
            var st = await StateAsync(client);
            Assert.Equal(dir, st.GetProperty("settings").GetProperty("perfDataDir").GetString());
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task SessionsSelectUpdatesSelectedDirs()
    {
        var (app, _, dir) = Create();
        try
        {
            var a = MakeSession(dir, "a");
            var b = MakeSession(dir, "b");
            await app.StartAsync();
            using var client = app.GetTestClient();
            await PostAsync(client, "/api/sessions/refresh");
            await WaitStateAsync(client, s => s.GetProperty("sessions").GetProperty("rows").GetArrayLength() == 2);
            var body = JsonSerializer.Serialize(new { dirs = new[] { a, b } });
            var r = await PostAsync(client, "/api/sessions/select", body);
            Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
            var s = await WaitStateAsync(client, st => st.GetProperty("sessions").GetProperty("selectedDirs").GetArrayLength() == 2);
            var sel = s.GetProperty("sessions").GetProperty("selectedDirs").EnumerateArray().Select(e => e.GetString()!).ToHashSet();
            Assert.Equal(new[] { a, b }.ToHashSet(), sel);
            Assert.True(s.GetProperty("sessions").GetProperty("canCompare").GetBoolean());
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task SettingsRepoCommandsValidateIndex()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            Assert.Equal(HttpStatusCode.BadRequest, (await PostAsync(client, "/api/settings/removeRepo", "{\"index\":3}")).StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(client, "/api/settings/addRepo")).StatusCode);
            Assert.Equal(HttpStatusCode.Accepted, (await PostAsync(client, "/api/settings/setRepo", "{\"index\":0,\"gameId\":\"g\"}")).StatusCode);
            await WaitStateAsync(client, st => st.GetProperty("settings").GetProperty("repos").GetArrayLength() == 1
                && st.GetProperty("settings").GetProperty("repos")[0].GetProperty("gameId").GetString() == "g");
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task ShutdownEndpointStopsApplication()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            var stopping = new TaskCompletionSource();
            app.Lifetime.ApplicationStopping.Register(() => stopping.TrySetResult());
            var r = await PostAsync(client, "/api/shutdown");
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            Assert.Same(stopping.Task, await Task.WhenAny(stopping.Task, Task.Delay(TimeSpan.FromSeconds(5))));
        }
        finally { await Cleanup(app, dir); }
    }

    [Fact]
    public async Task DevicesSetAutoReconnectWifiPersistsAndProjects()
    {
        var (app, _, dir) = Create();
        try
        {
            await app.StartAsync();
            using var client = app.GetTestClient();
            foreach (var value in new[] { false, true, false })
            {
                var r = await PostAsync(client, "/api/devices/set", "{\"autoReconnectWifi\":" + (value ? "true" : "false") + "}");
                Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
                await Barrier(app);
                Assert.Equal(value, AppSettings.Load(Path.Combine(dir, "settings.json")).AutoReconnectWifi);
                var s = await StateAsync(client);
                Assert.Equal(value, s.GetProperty("devices").GetProperty("autoReconnectWifi").GetBoolean());
            }
            var bad = await PostAsync(client, "/api/devices/set", "{\"autoReconnectWifi\":\"yes\"}");
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        finally { await Cleanup(app, dir); }
    }

    internal static async Task Cleanup(Microsoft.AspNetCore.Builder.WebApplication app, string dir)
    {
        await app.StopAsync();
        await app.DisposeAsync();
        try { Directory.Delete(dir, true); } catch { }
    }
}

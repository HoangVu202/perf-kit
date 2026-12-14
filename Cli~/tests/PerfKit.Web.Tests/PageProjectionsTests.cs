using System.Text.Json;
using PerfKit.App;
using Xunit;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class PageProjectionsTests
{
    static JsonElement Json(object o) =>
        JsonDocument.Parse(JsonSerializer.Serialize(o, StateHub.JsonOptions)).RootElement;

    static async Task With(Func<UiLoop, AppShell, Task> body)
    {
        var (app, shell, dir) = Create();
        try
        {
            await app.StartAsync();
            var loop = (UiLoop)app.Services.GetService(typeof(UiLoop))!;
            await body(loop, shell());
        }
        finally
        {
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public Task DevicesProjectionHasBoundFields() => With(async (loop, shell) =>
    {
        var j = await loop.InvokeAsync(() => Json(PageProjections.Devices(shell.Devices)));
        foreach (var k in new[] { "packageId", "devices", "sessions", "busy", "error", "progress", "status", "selectedSerial", "checks" })
            Assert.True(j.TryGetProperty(k, out _), k);
        Assert.Equal(JsonValueKind.Array, j.GetProperty("devices").ValueKind);
    });

    [Fact]
    public Task SessionsProjectionHasRowsAndSelection() => With(async (loop, shell) =>
    {
        var j = await loop.InvokeAsync(() => Json(PageProjections.Sessions(shell.Sessions)));
        foreach (var k in new[] { "rows", "selectedDirs", "canCompare", "showExportPrompt", "issues", "canOpenReport" })
            Assert.True(j.TryGetProperty(k, out _), k);
        Assert.Equal(JsonValueKind.Array, j.GetProperty("rows").ValueKind);
    });

    [Fact]
    public Task AppProjectionHasPageAndBusyPages() => With(async (loop, shell) =>
    {
        var j = await loop.InvokeAsync(() => Json(PageProjections.App(shell, "memory", 7720)));
        Assert.Equal("memory", j.GetProperty("currentPage").GetString());
        Assert.Equal(7720, j.GetProperty("port").GetInt32());
        Assert.Equal(JsonValueKind.Array, j.GetProperty("busyPages").ValueKind);
    });

    [Fact]
    public Task MemoryProjectionHasRowsTotal() => With(async (loop, shell) =>
    {
        var j = await loop.InvokeAsync(() => Json(PageProjections.Memory(shell.Memory)));
        Assert.True(j.TryGetProperty("rowsTotal", out _));
        Assert.True(j.TryGetProperty("selectedType", out _));
    });

    [Fact]
    public void MemoryRowsAreCappedAt1000()
    {
        var list = Enumerable.Range(0, 1500).ToList();
        Assert.Equal(1000, PageProjections.Cap(list, 1000).Count);
        Assert.Equal(3, PageProjections.Cap(new[] { 1, 2, 3 }, 1000).Count);
    }
}

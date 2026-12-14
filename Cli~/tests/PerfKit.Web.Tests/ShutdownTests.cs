using System.Diagnostics;
using Xunit;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class ShutdownTests
{
    [Fact]
    public async Task ShutdownDisposesShellAndWaitsForIdle()
    {
        var (app, shell, dir) = Create();
        try
        {
            await app.StartAsync();
            var loop = (UiLoop)app.Services.GetService(typeof(UiLoop))!;
            await loop.InvokeAsync(() => shell().Devices);
            Assert.False(shell().IsDisposed);
            var sw = Stopwatch.StartNew();
            await app.StopAsync();
            sw.Stop();
            Assert.True(shell().IsDisposed);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed}");
        }
        finally
        {
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}

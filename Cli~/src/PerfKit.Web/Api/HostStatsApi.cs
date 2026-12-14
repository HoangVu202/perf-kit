using PerfKit.App;

namespace PerfKit.Web;

/// <summary>Recent host-sampled CPU/GPU numbers for the Devices page chart. GET, side-effect free.</summary>
public static class HostStatsApi
{
    public const int MinMinutes = 1;
    public const int MaxMinutes = 30;

    public static void Map(WebApplication app)
    {
        app.MapGet("/api/hoststats", async (string? serial, int? minutes, UiLoop loop, AppShell shell) =>
        {
            var empty = new { rows = Array.Empty<object>() };
            if (string.IsNullOrEmpty(serial)) return Results.Json(empty);
            var key = await loop.InvokeAsync(() => shell.HostStats?.DeviceKey(serial));
            if (key == null) return Results.Json(empty);
            var service = shell.HostStats!;
            var span = Math.Clamp(minutes ?? 5, MinMinutes, MaxMinutes);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            try
            {
                var rows = await Task.Run(() => service.Log.ReadRange(key, now - span * 60_000L, now));
                return Results.Json(new
                {
                    rows = rows.Select(r => new object?[] { r.UnixMs, r.TotalCpuPct, r.GpuBusyPct, r.GpuMhz }).ToArray(),
                });
            }
            catch (IOException) { return Results.Json(empty); }
        });
    }
}

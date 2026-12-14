using System.Text.Json;
using PerfKit.App;

namespace PerfKit.Web;

/// <summary>
/// Replays the Desktop page attach/detach hooks when the browser changes page. Call on the UiLoop only.
/// </summary>
public static class Navigation
{
    public static readonly string[] Pages = ["devices", "sessions", "compare", "memory", "settings"];

    /// <summary>
    /// Leaves <paramref name="from"/> (when it differs) and enters <paramref name="to"/>. The returned task is the
    /// asynchronous remainder of the enter hook (e.g. the sessions refresh); the synchronous parts have already run.
    /// </summary>
    public static Task Show(AppShell shell, string from, string to)
    {
        if (from != to) Leave(shell, from);
        return Enter(shell, to);
    }

    private static void Leave(AppShell shell, string page)
    {
        switch (page)
        {
            case "devices": shell.Devices.Stop(); break;
            case "compare": shell.Compare.OnHidden(); break;
            case "memory": shell.Memory.OnHidden(); break;
        }
    }

    private static Task Enter(AppShell shell, string page)
    {
        switch (page)
        {
            case "devices": shell.Devices.Start(); break;
            case "sessions": return shell.Sessions.RefreshAsync();
            case "compare":
                shell.Compare.OnAttached();
                return shell.Compare.OnShownAsync();
            case "memory":
                shell.Memory.OnAttached();
                return shell.Memory.OnShownAsync();
        }
        return Task.CompletedTask;
    }

    /// <summary>Makes <paramref name="to"/> the current page and runs the hooks. Loop thread only.</summary>
    public static Task Go(AppShell shell, NavState nav, string to)
    {
        var from = nav.Current;
        nav.Current = to;
        return Show(shell, from, to);
    }

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/nav", async (HttpContext ctx, UiLoop loop, AppShell shell, NavState nav, StateHub hub) =>
        {
            string? page = null;
            try
            {
                using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("page", out var p) && p.ValueKind == JsonValueKind.String)
                    page = p.GetString();
            }
            catch (JsonException) { }
            if (page == null || Array.IndexOf(Pages, page) < 0)
                return Results.Json(new { error = "Trang không tồn tại." }, statusCode: StatusCodes.Status400BadRequest);

            Task running;
            try { running = await loop.InvokeAsync(() => Go(shell, nav, page)); }
            catch (ObjectDisposedException)
            {
                return Results.Json(new { error = "Ứng dụng đang tắt." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[PerfKit.Web] nav {page}: {ex}");
                return Results.Json(new { error = "Lỗi: " + ex.Message }, statusCode: StatusCodes.Status500InternalServerError);
            }
            CommandTable.Observe(loop, shell, page, running);
            hub.Publish("app");
            return Results.Json(new { currentPage = page });
        });
    }
}

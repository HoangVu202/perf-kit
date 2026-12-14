using PerfKit.App;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfKit.Web;

public static class StateEndpoints
{
    private static readonly TimeSpan PingEvery = TimeSpan.FromSeconds(15);

    public static void Map(WebApplication app, int port)
    {
        // GET endpoints are side-effect free: a page on another localhost port can fire cookie-carrying GETs.
        app.MapGet("/api/state", async (UiLoop loop, AppShell shell, NavState nav) =>
        {
            var json = await loop.InvokeAsync(() =>
            {
                var o = new JsonObject
                {
                    ["devices"] = Node(PageProjections.Devices(shell.Devices)),
                    ["sessions"] = Node(PageProjections.Sessions(shell.Sessions)),
                    ["compare"] = Node(PageProjections.Compare(shell.Compare)),
                    ["memory"] = Node(PageProjections.Memory(shell.Memory)),
                    ["settings"] = Node(PageProjections.Settings(shell.SettingsPage)),
                    ["claude"] = Node(PageProjections.Claude(shell.Claude)),
                    ["app"] = Node(PageProjections.App(shell, nav.Current, port)),
                };
                return o.ToJsonString(StateHub.JsonOptions);
            });
            return Results.Content(json, "application/json; charset=utf-8");
        });

        app.MapGet("/api/events", async (HttpContext ctx, StateHub hub) =>
        {
            var res = ctx.Response;
            res.ContentType = "text/event-stream";
            res.Headers.CacheControl = "no-cache";
            res.Headers["X-Accel-Buffering"] = "no";
            await res.StartAsync(ctx.RequestAborted);
            var ct = ctx.RequestAborted;
            var reader = hub.Subscribe(ct);
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    wait.CancelAfter(PingEvery);
                    try
                    {
                        if (!await reader.WaitToReadAsync(wait.Token)) break; // hub disposed
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        await res.WriteAsync(": ping\n\n", Encoding.UTF8, ct);
                        await res.Body.FlushAsync(ct);
                        continue;
                    }
                    while (reader.TryRead(out var frame))
                        await res.WriteAsync(frame, Encoding.UTF8, ct);
                    await res.Body.FlushAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    private static JsonNode? Node(object o) => JsonSerializer.SerializeToNode(o, StateHub.JsonOptions);
}

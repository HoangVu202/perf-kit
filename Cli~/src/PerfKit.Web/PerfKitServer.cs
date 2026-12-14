using System.Reflection;
using System.Security.Cryptography;
using Microsoft.Extensions.FileProviders;
using PerfKit.App;
using PerfKit.Cli.Settings;

namespace PerfKit.Web;

public static class PerfKitServer
{
    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static WebApplication Build(WebOptions o, AppSettings settings, string token,
        Func<UiLoop, AppShell> shellFactory, bool useTestServer = false)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(PerfKitServer).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Services.Configure<HostOptions>(h => h.ShutdownTimeout = TimeSpan.FromSeconds(3));
        if (useTestServer) UseTestServer(builder.WebHost);
        else
        {
            // [::1] only when the OS has IPv6, otherwise Kestrel fails to bind it.
            var urls = new List<string> { $"http://127.0.0.1:{o.Port}" };
            if (System.Net.Sockets.Socket.OSSupportsIPv6) urls.Add($"http://[::1]:{o.Port}");
            builder.WebHost.UseUrls(urls.ToArray());
        }

        // The shell is created ON the UI loop so every later access can be marshalled there.
        var loop = new UiLoop();
        var shell = loop.InvokeAsync(() => shellFactory(loop)).GetAwaiter().GetResult();
        builder.Services.AddSingleton(loop);
        builder.Services.AddSingleton(shell);
        builder.Services.AddSingleton(settings);
        var nav = new NavState();
        builder.Services.AddSingleton(nav);
        // The hub subscribes to every page view model, so it is built on the loop too.
        var hub = loop.InvokeAsync(() => new StateHub(loop, shell, () => nav.Current, o.Port)).GetAwaiter().GetResult();
        builder.Services.AddSingleton(hub);
        // Opening Compare from the Sessions page: switch the page and run the same enter hook as /api/nav.
        loop.Post(() => shell.CompareRequested += () =>
            CommandTable.Observe(loop, shell, "compare", Navigation.Go(shell, nav, "compare")));

        var app = builder.Build();

        app.Lifetime.ApplicationStopping.Register(() =>
        {
            // Ends SSE streams and stops the hub timer before anything else.
            hub.Dispose();
            try
            {
                // Same 2 s grace as Desktop, bounded so shutdown stays under ~3 s.
                loop.RunAsync(async () =>
                {
                    shell.Dispose();
                    await shell.WaitIdleAsync(TimeSpan.FromSeconds(2));
                }).Wait(TimeSpan.FromSeconds(2.5));
            }
            catch { /* shutting down anyway */ }
        });
        // Disposed last so requests still draining during shutdown never hit ObjectDisposedException.
        app.Lifetime.ApplicationStopped.Register(loop.Dispose);

        app.UseMiddleware<LocalGuard>(o.Port, token);
        var files = new ManifestEmbeddedFileProvider(typeof(PerfKitServer).Assembly, "wwwroot");
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
        StateEndpoints.Map(app, o.Port);
        Navigation.Map(app);
        BrowseApi.Map(app);
        NativePicker.Map(app);
        HostStatsApi.Map(app);
        app.MapPost("/api/shutdown", (HttpContext ctx, IHostApplicationLifetime lifetime) =>
        {
            // Stop only after the response is flushed so the browser gets its answer.
            ctx.Response.OnCompleted(() => { lifetime.StopApplication(); return Task.CompletedTask; });
            return Results.Json(new { ok = true });
        });
        CommandTable.Map(app); // last: its catch-all POST /api/{page}/{action} must not shadow the fixed routes
        return app;
    }

    // TestHost is referenced only by the test project; resolve it lazily so it never ships.
    private static void UseTestServer(IWebHostBuilder host)
    {
        var asm = Assembly.Load("Microsoft.AspNetCore.TestHost");
        var m = asm.GetTypes().Where(t => t.IsAbstract && t.IsSealed)
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .First(x => x.Name == "UseTestServer" && x.GetParameters().Length == 1
                        && x.GetParameters()[0].ParameterType == typeof(IWebHostBuilder));
        m.Invoke(null, [host]);
    }
}

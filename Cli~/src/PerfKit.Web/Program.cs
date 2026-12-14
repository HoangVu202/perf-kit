using PerfKit.App;
using PerfKit.App.Services;
using PerfKit.Cli.Settings;
using System.Runtime.InteropServices;
using PerfKit.Web;

Console.OutputEncoding = System.Text.Encoding.UTF8;

WebOptions options;
try { options = WebOptions.Parse(args); }
catch (ArgumentException ex)
{
    Console.Error.WriteLine(ex.Message);
    Console.Error.WriteLine("Cách dùng: perfkit-web [--port <n>] [--no-browser] [--perf-data <thư mục>]");
    return 2;
}

var settings = AppSettings.Load();
// This run only: a non-serialized override, so any later settings save keeps the user's stored PerfDataDir.
if (options.PerfDataDir is { } dir) settings.PerfDataDirOverride = Path.GetFullPath(dir);

int port;
try { port = PortPicker.FirstFree(options.Port, 20); }
catch (InvalidOperationException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}
options = options with { Port = port };

var token = PerfKitServer.NewToken();
var app = PerfKitServer.Build(options, settings, token, loop => new AppShell(settings, loop.Post));
var url = $"http://localhost:{port}/?t={token}";
Console.WriteLine($"PerfKit Web: {url}");
Console.WriteLine("Nhấn Ctrl+C để tắt.");
if (!options.NoBrowser)
{
    app.Lifetime.ApplicationStarted.Register(() =>
    {
        try { ShellOpen.Open(url); } catch (Exception ex) { Console.Error.WriteLine($"Không mở được trình duyệt: {ex.Message}"); }
    });
}
// Closing the console window (CTRL_CLOSE_EVENT, surfaced as SIGHUP) would otherwise kill the process without running
// the graceful shutdown. Windows allows ~5 s after CTRL_CLOSE; our shutdown is bounded at ~3 s, so wait up to 4 s.
var stopped = new ManualResetEventSlim(false);
app.Lifetime.ApplicationStopped.Register(stopped.Set);
using var hup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, ctx =>
{
    ctx.Cancel = true;
    app.Lifetime.StopApplication();
    stopped.Wait(TimeSpan.FromSeconds(4));
});
await app.RunAsync();
GC.KeepAlive(hup);
return 0;

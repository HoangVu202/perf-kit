using System.Text.Json;
using PerfKit.App;
using PerfKit.App.ViewModels;

namespace PerfKit.Web;

/// <summary>Raised by a command handler for a missing or wrong-typed argument; becomes HTTP 400.</summary>
public sealed class CommandArgException(string message) : Exception(message);

/// <summary>
/// A command runs on the UiLoop. It must read and validate <paramref name="args"/> synchronously (throwing
/// <see cref="CommandArgException"/>) before it returns the Task of the long-running work.
/// </summary>
public delegate Task CommandHandler(AppShell shell, JsonElement args);

/// <summary>Typed readers for the JSON object body of a command.</summary>
internal static class Args
{
    static CommandArgException Bad(string name, string kind) =>
        new($"Thiếu hoặc sai kiểu tham số \"{name}\" (cần {kind}).");

    public static string Str(JsonElement a, string name) =>
        OptStr(a, name) ?? throw Bad(name, "chuỗi");

    public static string? OptStr(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out var v)) return null;
        return v.ValueKind == JsonValueKind.String ? v.GetString()! : throw Bad(name, "chuỗi");
    }

    public static bool Bool(JsonElement a, string name) =>
        OptBool(a, name) ?? throw Bad(name, "true/false");

    public static bool? OptBool(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out var v)) return null;
        return v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : throw Bad(name, "true/false");
    }

    public static int Int(JsonElement a, string name) =>
        a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)
            ? i : throw Bad(name, "số nguyên");

    public static string[] StrArray(JsonElement a, string name)
    {
        if (!a.TryGetProperty(name, out var v) || v.ValueKind != JsonValueKind.Array) throw Bad(name, "mảng chuỗi");
        var list = new List<string>();
        foreach (var e in v.EnumerateArray())
            list.Add(e.ValueKind == JsonValueKind.String ? e.GetString()! : throw Bad(name, "mảng chuỗi"));
        return list.ToArray();
    }
}

/// <summary>
/// Whitelist of POST /api/{page}/{action} commands: exactly the Desktop code-behind actions plus the setters the
/// views bound two-way. Row arguments are looked up by the same keys the state projections publish.
/// </summary>
public static class CommandTable
{
    private static readonly Task Done = Task.CompletedTask;

    private static readonly Dictionary<string, CommandHandler> Table = Build();

    public static bool TryGet(string page, string action, out CommandHandler handler) =>
        Table.TryGetValue(page + "/" + action, out handler!);

    private static Task Run(Action a) { a(); return Done; }

    private static DeviceRow Device(AppShell s, string serial) =>
        s.Devices.Devices.FirstOrDefault(d => d.Serial == serial)
        ?? throw new CommandArgException($"Không tìm thấy thiết bị \"{serial}\".");

    private static Dictionary<string, CommandHandler> Build()
    {
        var t = new Dictionary<string, CommandHandler>(StringComparer.Ordinal);
        void Add(string page, string action, CommandHandler h) => t[page + "/" + action] = h;

        // devices
        Add("devices", "retry", (s, a) => Run(s.Devices.Start));
        Add("devices", "list", (s, a) => s.Devices.ListAsync());
        Add("devices", "pullSelected", (s, a) => s.Devices.PullSelectedAsync());
        Add("devices", "pullAllNew", (s, a) => s.Devices.PullAllNewAsync());
        Add("devices", "askDeleteSelected", (s, a) => Run(s.Devices.AskDeleteSelected));
        Add("devices", "askDeleteAllPulled", (s, a) => Run(s.Devices.AskDeleteAllPulled));
        Add("devices", "confirmDelete", (s, a) => s.Devices.ConfirmDeleteAsync());
        Add("devices", "cancelDelete", (s, a) => Run(s.Devices.CancelDelete));
        Add("devices", "cancel", (s, a) => Run(s.Devices.Cancel));
        Add("devices", "switchToWifi", (s, a) => s.Devices.SwitchToWifiAsync(Device(s, Args.Str(a, "serial"))));
        Add("devices", "disconnect", (s, a) => s.Devices.DisconnectAsync(Device(s, Args.Str(a, "serial"))));
        Add("devices", "pair", (s, a) => s.Devices.PairAsync());
        Add("devices", "connect", (s, a) => s.Devices.ConnectAsync());
        Add("devices", "reconnect", (s, a) => s.Devices.ReconnectRememberedNowAsync());
        Add("devices", "set", (s, a) =>
        {
            var package = Args.OptStr(a, "packageId");
            var pairEndpoint = Args.OptStr(a, "pairEndpoint");
            var pairCode = Args.OptStr(a, "pairCode");
            var connectEndpoint = Args.OptStr(a, "connectEndpoint");
            var autoReconnect = Args.OptBool(a, "autoReconnectWifi");
            var d = s.Devices;
            if (package != null) d.PackageId = package;
            if (pairEndpoint != null) d.PairEndpoint = pairEndpoint;
            if (pairCode != null) d.PairCode = pairCode;
            if (connectEndpoint != null) d.ConnectEndpoint = connectEndpoint;
            if (autoReconnect != null) d.AutoReconnectWifi = autoReconnect.Value;
            return Done;
        });
        Add("devices", "selectDevice", (s, a) =>
        {
            var serial = Args.Str(a, "serial");
            s.Devices.SelectedDevice = serial.Length == 0 ? null : Device(s, serial);
            return Done;
        });
        Add("devices", "selectSession", (s, a) =>
        {
            var path = Args.Str(a, "relativePath");
            var selected = Args.Bool(a, "selected");
            var row = s.Devices.Sessions.FirstOrDefault(r => r.RelativePath == path)
                      ?? throw new CommandArgException($"Không tìm thấy session \"{path}\".");
            row.IsSelected = selected;
            return Done;
        });

        // sessions
        Add("sessions", "refresh", (s, a) => s.Sessions.RefreshAsync());
        Add("sessions", "select", (s, a) =>
        {
            var dirs = Args.StrArray(a, "dirs").ToHashSet(StringComparer.Ordinal);
            s.Sessions.SetSelection(s.Sessions.Rows.Where(r => dirs.Contains(r.Directory)).ToList());
            return Done;
        });
        Add("sessions", "pickPath", (s, a) => s.Sessions.PickPathAsync(Args.Str(a, "path")));
        Add("sessions", "generate", (s, a) => s.Sessions.GenerateReportAsync());
        Add("sessions", "exportFirst", (s, a) => s.Sessions.ExportThenGenerateAsync());
        Add("sessions", "skipExport", (s, a) => s.Sessions.SkipExportAndGenerateAsync());
        Add("sessions", "openReport", (s, a) => Run(s.Sessions.OpenReport));
        Add("sessions", "openFolder", (s, a) => Run(s.Sessions.OpenFolder));
        Add("sessions", "compare", (s, a) => Run(s.Sessions.Compare));
        Add("sessions", "delete", (s, a) => s.Sessions.DeleteSelectedAsync());
        Add("sessions", "askClaude", (s, a) => Run(s.Sessions.AskClaude));
        Add("sessions", "cancel", (s, a) => Run(s.Sessions.Cancel));

        // compare
        Add("compare", "pickBaseline", (s, a) => s.Compare.PickBaselineAsync(Args.Str(a, "path")));
        Add("compare", "pickCurrent", (s, a) => s.Compare.PickCurrentAsync(Args.Str(a, "path")));
        Add("compare", "swap", (s, a) => s.Compare.SwapAsync());
        Add("compare", "compare", (s, a) => s.Compare.CompareAsync());
        Add("compare", "generate", (s, a) => s.Compare.GenerateReportAsync());
        Add("compare", "openReport", (s, a) => Run(s.Compare.OpenReport));
        Add("compare", "askClaude", (s, a) => Run(s.Compare.AskClaude));
        Add("compare", "cancel", (s, a) => Run(s.Compare.Cancel));

        // memory
        Add("memory", "pickSession", (s, a) => s.Memory.PickSessionAsync(Args.Str(a, "path")));
        Add("memory", "export", (s, a) => s.Memory.ExportAsync());
        Add("memory", "askClaude", (s, a) => Run(s.Memory.AskClaude));
        Add("memory", "cancel", (s, a) => Run(s.Memory.Cancel));
        Add("memory", "set", (s, a) =>
        {
            var type = Args.OptStr(a, "selectedType");
            var filter = Args.OptStr(a, "nameFilter");
            var id = Args.OptStr(a, "snapshotId");
            var m = s.Memory;
            var snap = id == null ? null
                : m.Snapshots.FirstOrDefault(x => x.SnapPath == id)
                  ?? throw new CommandArgException($"Không tìm thấy snapshot \"{id}\".");
            if (type != null) m.SelectedType = type;
            if (filter != null) m.NameFilter = filter;
            if (snap != null) m.SelectedSnapshot = snap;
            return Done;
        });

        // settings
        Add("settings", "set", (s, a) =>
        {
            var perfData = Args.OptStr(a, "perfDataDir");
            var adb = Args.OptStr(a, "adbPath");
            var unity = Args.OptStr(a, "unityPath");
            var claude = Args.OptStr(a, "claudePath");
            var reader = Args.OptStr(a, "readerProjectPath");
            var package = Args.OptStr(a, "lastPackageId");
            var autoExport = Args.OptBool(a, "autoExportSnapshots");
            var terminal = Args.OptBool(a, "claudeInTerminal");
            var desktop = Args.OptBool(a, "claudeInDesktop");
            var v = s.SettingsPage;
            if (perfData != null) v.PerfDataDir = perfData;
            if (adb != null) v.AdbPath = adb;
            if (unity != null) v.UnityPath = unity;
            if (claude != null) v.ClaudePath = claude;
            if (reader != null) v.ReaderProjectPath = reader;
            if (package != null) v.LastPackageId = package;
            if (autoExport != null) v.AutoExportSnapshots = autoExport.Value;
            if (terminal != null) v.ClaudeInTerminal = terminal.Value;
            if (desktop != null) v.ClaudeInDesktop = desktop.Value;
            return Done;
        });
        Add("settings", "addRepo", (s, a) => Run(s.SettingsPage.AddRepo));
        Add("settings", "removeRepo", (s, a) => { var r = Repo(s, a); s.SettingsPage.RemoveRepo(r); return Done; });
        Add("settings", "setRepo", (s, a) =>
        {
            var row = Repo(s, a);
            var gameId = Args.OptStr(a, "gameId");
            var path = Args.OptStr(a, "path");
            if (gameId != null) row.GameId = gameId;
            if (path != null) row.Path = path;
            return Done;
        });
        Add("settings", "save", (s, a) => Run(s.SettingsPage.Save));
        Add("settings", "checkAdb", (s, a) => s.SettingsPage.CheckAdbAsync());
        Add("settings", "checkUnity", (s, a) => s.SettingsPage.CheckUnityAsync());
        Add("settings", "checkClaude", (s, a) => s.SettingsPage.CheckClaudeAsync());

        // claude panel
        Add("claude", "close", (s, a) => Run(s.Claude.Close));
        Add("claude", "openTerminal", (s, a) => Run(s.Claude.OpenInTerminal));
        Add("claude", "continuePrevious", (s, a) => s.Claude.ContinuePreviousAsync());
        Add("claude", "startNew", (s, a) => s.Claude.StartNewAsync());
        Add("claude", "stop", (s, a) => Run(s.Claude.Cancel));
        Add("claude", "send", (s, a) => s.Claude.SendFollowUpAsync());
        Add("claude", "set", (s, a) =>
        {
            var followUp = Args.OptStr(a, "followUp");
            if (followUp != null) s.Claude.FollowUp = followUp;
            return Done;
        });
        return t;
    }

    private static RepoRow Repo(AppShell s, JsonElement a)
    {
        var i = Args.Int(a, "index");
        var repos = s.SettingsPage.Repos;
        return i >= 0 && i < repos.Count ? repos[i] : throw new CommandArgException($"Chỉ số repo không hợp lệ: {i}.");
    }

    // ---- HTTP ----------------------------------------------------------------------------------------------------

    private const int MaxBody = 64 * 1024;

    public static void Map(WebApplication app)
    {
        app.MapPost("/api/{page}/{action}", async (HttpContext ctx, string page, string action, UiLoop loop, AppShell shell) =>
        {
            if (!TryGet(page, action, out var handler))
                return Results.Json(new { error = "Lệnh không tồn tại" }, statusCode: StatusCodes.Status404NotFound);

            var args = await ReadArgsAsync(ctx.Request);
            if (args == null)
                return Results.Json(new { error = "Nội dung JSON không hợp lệ (cần một object)." }, statusCode: StatusCodes.Status400BadRequest);

            Task running;
            try
            {
                // The handler's synchronous part (argument validation, first VM step) runs on the loop;
                // the returned task is the long-running remainder and is observed, never awaited here.
                running = await loop.InvokeAsync(() => handler(shell, args.Value));
            }
            catch (CommandArgException ex)
            {
                return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status400BadRequest);
            }
            catch (ObjectDisposedException)
            {
                return Results.Json(new { error = "Ứng dụng đang tắt." }, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[PerfKit.Web] {page}/{action}: {ex}");
                return Results.Json(new { error = "Lỗi: " + ex.Message }, statusCode: StatusCodes.Status500InternalServerError);
            }
            Observe(loop, shell, page, running);
            return Results.StatusCode(StatusCodes.Status202Accepted);
        });
    }

    private static async Task<JsonElement?> ReadArgsAsync(HttpRequest req)
    {
        using var ms = new MemoryStream();
        var buf = new byte[4096];
        int n;
        while ((n = await req.Body.ReadAsync(buf)) > 0)
        {
            if (ms.Length + n > MaxBody) return null;
            ms.Write(buf, 0, n);
        }
        if (ms.Length == 0 || IsBlank(ms.GetBuffer().AsSpan(0, (int)ms.Length)))
            return JsonDocument.Parse("{}").RootElement.Clone();
        try
        {
            using var doc = JsonDocument.Parse(ms.ToArray());
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsBlank(ReadOnlySpan<byte> b)
    {
        foreach (var x in b) if (x is not (byte)' ' and not (byte)'\t' and not (byte)'\r' and not (byte)'\n') return false;
        return true;
    }

    /// <summary>Reports a faulted background command through the page's ReportError (else stderr); never throws.</summary>
    internal static void Observe(UiLoop loop, AppShell shell, string page, Task task)
    {
        _ = task.ContinueWith(t =>
        {
            var ex = t.Exception!.GetBaseException();
            var message = "Lỗi: " + ex.Message;
            loop.Post(() =>
            {
                try
                {
                    switch (page)
                    {
                        case "sessions": shell.Sessions.ReportError(message); break;
                        case "compare": shell.Compare.ReportError(message); break;
                        case "memory": shell.Memory.ReportError(message); break;
                        default: Console.Error.WriteLine($"[PerfKit.Web] {page}: {ex}"); break;
                    }
                }
                catch (Exception e) { Console.Error.WriteLine($"[PerfKit.Web] {page}: {e}"); }
            });
        }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }
}

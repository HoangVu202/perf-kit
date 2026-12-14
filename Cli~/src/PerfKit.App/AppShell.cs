using System.Diagnostics;
using PerfKit.App.ViewModels;
using PerfKit.Cli.Device;
using PerfKit.Cli.Settings;

namespace PerfKit.App;

/// <summary>
/// UI-neutral application core shared by the Desktop and Web front ends: owns the shared Claude panel, the shared
/// session/pair state, the host CPU/GPU sampler, and lazily creates (then caches and tracks) each page view model.
/// </summary>
public sealed class AppShell : IDisposable
{
    readonly Action<Action> post;
    readonly string? settingsPath;
    readonly bool startBackground;
    readonly List<IBackgroundWork> created = new();
    readonly CancellationTokenSource lifetime = new();
    bool disposed;

    DevicesViewModel? devices;
    SessionsViewModel? sessions;
    MemoryViewModel? memory;
    CompareViewModel? compare;
    SettingsViewModel? settingsPage;

    public AppShell(AppSettings settings, Action<Action> post, HostStatsService? hostStats = null,
        bool startBackground = true, string? settingsPath = null)
    {
        Settings = settings;
        this.post = post;
        this.settingsPath = settingsPath;
        this.startBackground = startBackground;
        Claude = Track(new ClaudePanelViewModel(settings, post));
        if (startBackground)
        {
            // Host-side CPU/GPU sampling runs for the whole app lifetime, whichever page is open.
            HostStats = hostStats ?? new HostStatsService(new HostStatsLog(HostStatsLog.DefaultDirectory()),
                () => DevicesViewModel.ResolveAdbPath(settings), () => settings.LastPackageId);
            HostStats.Start();
            _ = DevicesViewModel.ReconnectRememberedAsync(settings, lifetime.Token);
        }
        else
        {
            HostStats = hostStats;
        }
    }

    public AppSettings Settings { get; }

    /// <summary>Per-device adb CPU/GPU samplers (written into pulled sessions as host_stats.csv). Null when background work is off.</summary>
    public HostStatsService? HostStats { get; }

    /// <summary>The shared Claude side panel that the Sessions, Memory and Compare pages open.</summary>
    public ClaudePanelViewModel Claude { get; }

    /// <summary>The session selected on the Sessions page; the Memory page follows it.</summary>
    public CurrentSession Current { get; } = new();

    /// <summary>The pair chosen on the Sessions page; the Compare page reads it.</summary>
    public ComparePair Pair { get; } = new();

    /// <summary>Raised after the Sessions page set <see cref="Pair"/> and asked to show the Compare page.</summary>
    public event Action? CompareRequested;

    public DevicesViewModel Devices =>
        devices ??= Track(new DevicesViewModel(Settings, post, settingsPath, HostStats));

    public SessionsViewModel Sessions =>
        sessions ??= Track(new SessionsViewModel(Settings, RequestCompare, post, targetChanged: Current.Set, askClaude: Claude.Open));

    public MemoryViewModel Memory =>
        memory ??= Track(new MemoryViewModel(Settings, Current, post, askClaude: Claude.Open));

    public CompareViewModel Compare =>
        compare ??= Track(new CompareViewModel(Settings, Pair, post, askClaude: Claude.Open));

    public SettingsViewModel SettingsPage => settingsPage ??= new SettingsViewModel(Settings, settingsPath);

    internal bool IsDisposed => disposed;

    void RequestCompare(string baselineDir, string currentDir)
    {
        Pair.Set(baselineDir, currentDir);
        CompareRequested?.Invoke();
    }

    internal void RequestCompareForTest(string baselineDir, string currentDir) => RequestCompare(baselineDir, currentDir);

    T Track<T>(T vm) where T : IBackgroundWork
    {
        created.Add(vm);
        if (disposed) vm.Dispose();
        return vm;
    }

    /// <summary>True while any page or the Claude panel still has work unwinding.</summary>
    public bool AnyBusy => created.Any(vm => vm.Busy);

    /// <summary>
    /// Disposes every created page view model and the Claude panel: each cancels its token, which kills the Unity
    /// batchmode / claude / adb process tree. Idempotent.
    /// </summary>
    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        try { lifetime.Cancel(); } catch (ObjectDisposedException) { }
        HostStats?.Dispose();
        foreach (var vm in created)
        {
            try { vm.Dispose(); }
            catch (Exception e) { Debug.WriteLine("Dispose failed: " + e.Message); }
        }
    }

    /// <summary>Waits (without blocking the UI thread) until no work is running or <paramref name="max"/> elapsed.</summary>
    public async Task WaitIdleAsync(TimeSpan max)
    {
        var sw = Stopwatch.StartNew();
        while (AnyBusy && sw.Elapsed < max)
            await Task.Delay(50);
    }
}

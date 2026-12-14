using Xunit;
using PerfKit.App;
using PerfKit.Cli.Settings;

namespace PerfKit.Cli.Tests;

public class AppShellTests
{
    static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "perfkit-appshell-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    static AppShell NewShell() =>
        new(new AppSettings { PerfDataDir = TempDir() }, a => a(), hostStats: null, startBackground: false);

    [Fact]
    public void SessionsCompareRaisesCompareRequestedWithPair()
    {
        var shell = NewShell();
        string? seen = null;
        shell.CompareRequested += () => seen = shell.Pair.BaselineDir;
        shell.RequestCompareForTest("A", "B");
        Assert.Equal("A", seen);
        Assert.Equal("B", shell.Pair.CurrentDir);
    }

    [Fact]
    public void DisposeIsIdempotentAndAnyBusyFalseAfter()
    {
        var shell = NewShell();
        _ = shell.Devices;
        _ = shell.Sessions;
        shell.Dispose();
        shell.Dispose();
        Assert.True(shell.IsDisposed);
        Assert.False(shell.AnyBusy);
    }

    [Fact]
    public void PagesAreCreatedOnceAndCached()
    {
        var s = NewShell();
        Assert.Same(s.Sessions, s.Sessions);
        Assert.Same(s.Devices, s.Devices);
        Assert.Same(s.SettingsPage, s.SettingsPage);
    }

    [Fact]
    public void NoBackgroundWorkLeavesHostStatsNull()
    {
        Assert.Null(NewShell().HostStats);
    }

    [Fact]
    public void SelectedDirsFollowsSetSelection()
    {
        var s = NewShell();
        Assert.Empty(s.Sessions.SelectedDirs);
        s.Sessions.SetSelection(Array.Empty<PerfKit.App.ViewModels.SessionListRow>());
        Assert.Empty(s.Sessions.SelectedDirs);
    }
}

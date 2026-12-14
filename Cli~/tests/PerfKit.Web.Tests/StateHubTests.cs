using PerfKit.App;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using Xunit;
using static PerfKit.Web.Tests.TestHostFixture;

namespace PerfKit.Web.Tests;

public class StateHubTests
{
    static readonly string[] Keys = ["devices", "sessions", "compare", "memory", "settings", "claude", "app"];

    sealed record Frame(string Event, JsonElement Data);

    static async Task<Frame> Next(ChannelReader<string> r, int ms = 3000)
    {
        using var cts = new CancellationTokenSource(ms);
        var raw = await r.ReadAsync(cts.Token);
        var lines = raw.TrimEnd('\n').Split('\n');
        Assert.StartsWith("event: ", lines[0]);
        Assert.StartsWith("data: ", lines[1]);
        return new Frame(lines[0][7..], JsonDocument.Parse(lines[1][6..]).RootElement);
    }

    static async Task<List<Frame>> Initial(ChannelReader<string> r)
    {
        var l = new List<Frame>();
        for (int i = 0; i < Keys.Length; i++) l.Add(await Next(r));
        return l;
    }

    static async Task WithHub(Func<StateHub, UiLoop, Func<AppShell>, Task> body)
    {
        var (app, shell, dir) = Create();
        try
        {
            await app.StartAsync();
            var hub = (StateHub)app.Services.GetService(typeof(StateHub))!;
            var loop = (UiLoop)app.Services.GetService(typeof(UiLoop))!;
            await body(hub, loop, shell);
        }
        finally
        {
            await app.DisposeAsync();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public Task NewSubscriberGetsCurrentSnapshotFirst() => WithHub(async (hub, loop, shell) =>
    {
        await loop.InvokeAsync(() => { shell().Sessions.ReportError("boom"); return 0; });
        var r = hub.Subscribe(CancellationToken.None);
        var frames = await Initial(r);
        Assert.Equal(Keys, frames.Select(f => f.Data.GetProperty("page").GetString()).ToArray());
        var s = frames.Single(f => f.Data.GetProperty("page").GetString() == "sessions");
        Assert.Equal("state", s.Event);
        Assert.Equal("boom", s.Data.GetProperty("data").GetProperty("error").GetString());
    });

    [Fact]
    public Task ChangeIsBroadcastWithinHalfSecond() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None);
        await Initial(r);
        var sw = Stopwatch.StartNew();
        loop.Post(() => shell().Sessions.ReportError("x"));
        var f = await Next(r, 2000);
        Assert.True(sw.ElapsedMilliseconds < 500, $"took {sw.ElapsedMilliseconds} ms");
        Assert.Equal("sessions", f.Data.GetProperty("page").GetString());
        Assert.Equal("x", f.Data.GetProperty("data").GetProperty("error").GetString());
    });

    [Fact]
    public Task TwoSubscribersBothReceiveChange() => WithHub(async (hub, loop, shell) =>
    {
        var a = hub.Subscribe(CancellationToken.None);
        var b = hub.Subscribe(CancellationToken.None);
        await Initial(a);
        await Initial(b);
        loop.Post(() => shell().Sessions.ReportError("both"));
        foreach (var r in new[] { a, b })
        {
            var f = await Next(r, 2000);
            Assert.Equal("both", f.Data.GetProperty("data").GetProperty("error").GetString());
        }
    });

    [Fact]
    public Task UnchangedStateIsNotRebroadcast() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None);
        await Initial(r);
        await Task.Delay(1200);
        Assert.False(r.TryRead(out var extra), extra);
    });

    [Fact]
    public Task CompareRequestedEmitsNavFrame() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None);
        await Initial(r);
        loop.Post(() => shell().RequestCompareForTest("a", "b"));
        var seen = new List<Frame>();
        while (!seen.Any(f => f.Event == "nav")) seen.Add(await Next(r, 2000));
        var nav = seen.Single(f => f.Event == "nav");
        Assert.Equal("compare", nav.Data.GetProperty("page").GetString());
    });

    [Fact]
    public Task UnreadSubscriberKeepsOnlyLatestFramePerPage() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None); // never read while updates arrive
        await Task.Delay(300);
        const int n = 8;
        for (int i = 0; i < n; i++)
        {
            await loop.InvokeAsync(() => { shell().Sessions.ReportError("e" + i); return 0; });
            await Task.Delay(180); // more than one hub tick so each update is its own frame
        }
        var frames = new List<Frame>();
        while (r.TryRead(out var raw))
        {
            var lines = raw.TrimEnd('\n').Split('\n');
            frames.Add(new Frame(lines[0][7..], JsonDocument.Parse(lines[1][6..]).RootElement));
        }
        var pages = frames.Select(f => f.Data.GetProperty("page").GetString()).ToArray();
        Assert.Equal(pages.Distinct().Count(), pages.Length); // at most one frame per page
        var sessions = frames.Single(f => f.Data.GetProperty("page").GetString() == "sessions");
        Assert.Equal("e" + (n - 1), sessions.Data.GetProperty("data").GetProperty("error").GetString());
        Assert.True(sessions.Data.GetProperty("version").GetInt64() >= n);
    });

    [Fact]
    public Task NavFrameSurvivesBehindStateFrames() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None);
        await Task.Delay(300);
        loop.Post(() => shell().RequestCompareForTest("a", "b"));
        for (int i = 0; i < 5; i++)
        {
            await loop.InvokeAsync(() => { shell().Sessions.ReportError("n" + i); return 0; });
            await Task.Delay(150);
        }
        var events = new List<string>();
        while (r.TryRead(out var raw)) events.Add(raw.Split('\n')[0]);
        Assert.Contains("event: nav", events);
    });

    [Fact]
    public Task DisposeEndsSubscriberChannels() => WithHub(async (hub, loop, shell) =>
    {
        var r = hub.Subscribe(CancellationToken.None);
        await Initial(r);
        hub.Dispose();
        using var cts = new CancellationTokenSource(2000);
        Assert.False(await r.WaitToReadAsync(cts.Token));
    });
}

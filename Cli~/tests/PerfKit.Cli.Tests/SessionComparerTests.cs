using System.Globalization;
using System.Text;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Compare;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests;

public class SessionComparerTests
{
    static AnalysisResult Make(Action<AnalysisResult>? tweak = null)
    {
        var r = new AnalysisResult();
        r.Session.SessionId = "s";
        r.Session.DeviceModel = "SM-A055F";
        r.Session.Platform = "Android";
        r.Session.ScenarioId = "level3";
        r.Session.ScriptingBackend = "IL2CPP";
        r.Session.TargetFrameRate = 60;
        r.Session.ApiLevel = 34;
        r.Session.DurationSeconds = 100;
        r.Session.Version = "1.0";
        r.Frames.AvgFps = 50;
        r.Frames.P95Ms = 30;
        tweak?.Invoke(r);
        return r;
    }

    static MetricDelta Row(ComparisonResult c, string name) => Assert.Single(c.Overall, m => m.Name == name);

    [Fact]
    public void Compare_P95Lower_IsBetter()
    {
        var c = SessionComparer.Compare(Make(), null, Make(r => r.Frames.P95Ms = 20), null);
        var row = Row(c, "Frame time p95 (ms)");
        Assert.Equal(30, row.Before);
        Assert.Equal(20, row.After);
        Assert.False(row.HigherIsBetter);
        Assert.Equal(Change.Better, row.Change);
    }

    [Fact]
    public void Compare_Within3Pct_IsSame()
    {
        var c = SessionComparer.Compare(Make(), null, Make(r => r.Frames.P95Ms = 30.8), null);
        Assert.Equal(Change.Same, Row(c, "Frame time p95 (ms)").Change);
        var w = SessionComparer.Compare(Make(), null, Make(r => r.Frames.AvgFps = 40), null);
        Assert.Equal(Change.Worse, Row(w, "FPS trung bình").Change);
        var u = SessionComparer.Compare(Make(), null, Make(), null);
        Assert.Equal(Change.Unknown, Row(u, "Nhiệt độ pin đỉnh (°C)").Change);
    }

    [Fact]
    public void Compare_OverallRowsKeepExistingNamesAndConditions()
    {
        var c = SessionComparer.Compare(Make(), null, Make(), null);
        Assert.Equal(new[]
        {
            "FPS trung bình", "Frame time p50 (ms)", "Frame time p95 (ms)", "Frame time p99 (ms)",
            "Jank / 10 phút", "BigJank / 10 phút", "Stutter (%)", "Hitch / phút",
            "GC / phút", "Alloc KB/frame", "Managed heap đỉnh (MB)", "System used đỉnh (MB)",
            "Nhiệt độ pin đỉnh (°C)", "Thời gian hạ xung (s)",
        }, c.Overall.Select(m => m.Name));
        var g = SessionComparer.Compare(Make(), null, Make(r => r.Gpu = new GpuStats { P50Ms = 5 }), null);
        Assert.Equal(17, g.Overall.Count);
    }

    [Fact]
    public void Compare_StepsMatchedByName()
    {
        var b = Make(r => r.StepGroups.AddRange(new[]
        {
            new StepGroup { Name = "vào level", AvgFps = 40, WorstP95Ms = 40, Hitches = 5 },
            new StepGroup { Name = "chỉ trước", AvgFps = 40 },
        }));
        var a = Make(r => r.StepGroups.AddRange(new[]
        {
            new StepGroup { Name = "vào level", AvgFps = 55, WorstP95Ms = 40, Hitches = 1 },
            new StepGroup { Name = "chỉ sau", AvgFps = 40 },
        }));
        var c = SessionComparer.Compare(b, null, a, null);
        var step = Assert.Single(c.Steps);
        Assert.Equal("vào level", step.Name);
        Assert.Equal(Change.Better, step.Metrics.Single(m => m.Name == "AvgFps").Change);
        Assert.Equal(Change.Same, step.Metrics.Single(m => m.Name == "WorstP95Ms").Change);
        Assert.Equal(Change.Better, step.Metrics.Single(m => m.Name == "Hitches").Change);
        Assert.Equal(9, step.Metrics.Count);
    }

    [Fact]
    public void Compare_LoopsGrowthRows()
    {
        var b = Make(r => r.Loops = new LoopStats { MemoryGrowthMBPer10Loops = 20, ManagedGrowthMBPer10Loops = 5 });
        var a = Make(r => r.Loops = new LoopStats { MemoryGrowthMBPer10Loops = 5, ManagedGrowthMBPer10Loops = 5 });
        var c = SessionComparer.Compare(b, null, a, null);
        Assert.Equal(Change.Better, c.Loops.Single(m => m.Name == "MemoryGrowthMBPer10Loops").Change);
        Assert.Equal(Change.Same, c.Loops.Single(m => m.Name == "ManagedGrowthMBPer10Loops").Change);
        Assert.Empty(SessionComparer.Compare(Make(), null, Make(), null).Loops);
    }

    // ---- manual marks -------------------------------------------------------------------------------------------

    static FrameTable Frames(params (double t, double dt, int flags)[] rows)
    {
        var sb = new StringBuilder("t,dt_ms,flags\n");
        foreach (var (t, dt, flags) in rows)
            sb.Append(t.ToString(CultureInfo.InvariantCulture)).Append(',').Append(dt.ToString(CultureInfo.InvariantCulture)).Append(',').Append(flags).Append('\n');
        var path = Path.Combine(Path.GetTempPath(), "perfkit-cmp-" + Guid.NewGuid().ToString("N")[..8] + ".csv");
        File.WriteAllText(path, sb.ToString());
        try { return FrameTable.Load(path); } finally { File.Delete(path); }
    }

    static AnalysisResult Manual(params (double, string)[] marks) => Make(r =>
    {
        r.Session.ScenarioId = null;
        r.Events.Marks.AddRange(marks.Select(m => new TimedLabel(m.Item1, m.Item2)));
    });

    [Fact]
    public void Compare_ManualMarks_SegmentsPaired()
    {
        // marks: A at 0, B at 10, A at 20 (second occurrence): A#1 = (0,10], B = (10,20], A#2 = (20, end]
        var bm = Manual((0, "A"), (10, "B"), (20, "A"));
        var am = Manual((0, "A"), (10, "B"), (20, "A"));
        var bf = Frames((5, 50, 0), (10, 50, 0), (15, 20, 0), (25, 100, 0));
        var af = Frames((5, 25, 0), (10, 25, 0), (15, 20, 0), (25, 100, 0), (26, 999, FrameFlagBits.Warmup));

        var c = SessionComparer.Compare(bm, bf, am, af);
        Assert.True(c.Comparability.IsManual);
        Assert.Equal(3, c.MarkSegments.Count);
        var first = c.MarkSegments[0];
        Assert.Equal(Change.Better, first.Metrics.Single(m => m.Name == "AvgFps").Change); // 20 -> 40
        Assert.Equal(40, first.Metrics.Single(m => m.Name == "AvgFps").After);
        Assert.Equal(Change.Better, first.Metrics.Single(m => m.Name == "P95Ms").Change);
        Assert.Equal(Change.Same, c.MarkSegments[1].Metrics.Single(m => m.Name == "AvgFps").Change);
        Assert.NotEqual(c.MarkSegments[0].Name, c.MarkSegments[2].Name);
        // the excluded warmup frame never counts
        Assert.Equal(10, c.MarkSegments[2].Metrics.Single(m => m.Name == "AvgFps").After);
    }

    [Fact]
    public void Compare_NonManual_HasNoMarkSegments()
    {
        var c = SessionComparer.Compare(Make(), Frames((1, 10, 0)), Make(), Frames((1, 10, 0)));
        Assert.Empty(c.MarkSegments);
    }

    [Fact]
    public void Compare_Blocked_HtmlHasNoVerdictColours()
    {
        using var s = new SyntheticSession();
        var data = SessionData.Load(s.Directory);
        var cur = Analyzer.Analyze(data, null);
        var baseline = Analyzer.Analyze(data, null);
        baseline.Session.DeviceModel = "OTHER-PHONE";
        baseline.Frames.P95Ms = (cur.Frames.P95Ms ?? 10) * 2;

        var cmp = SessionComparer.Compare(baseline, data.Frames, cur, data.Frames);
        Assert.Equal(ComparabilityLevel.Blocked, cmp.Comparability.Level);
        var html = HtmlReport.Build(cur, data.Frames, cmp, null);
        Assert.Contains("Không so được", html);
        Assert.DoesNotContain("class=\"better\"", html);
        Assert.DoesNotContain("class=\"worse\"", html);
        Assert.DoesNotContain("num better", html);
        Assert.DoesNotContain("num worse", html);
        Assert.DoesNotContain("tốt hơn", html);
        Assert.DoesNotContain("kém hơn", html);
    }

    [Fact]
    public void Compare_Caution_HtmlShowsBannerAndVerdicts()
    {
        using var s = new SyntheticSession();
        var data = SessionData.Load(s.Directory);
        var cur = Analyzer.Analyze(data, null);
        var baseline = Analyzer.Analyze(data, null);
        baseline.Frames.P95Ms = (cur.Frames.P95Ms ?? 10) * 2;
        baseline.Session.DurationSeconds = cur.Session.DurationSeconds * 2; // duration differs: caution

        var cmp = SessionComparer.Compare(baseline, data.Frames, cur, data.Frames);
        Assert.Equal(ComparabilityLevel.Caution, cmp.Comparability.Level);
        var html = HtmlReport.Build(cur, data.Frames, cmp, null);
        Assert.Contains("Cẩn thận khi so", html);
        Assert.Contains("tốt hơn", html);
    }
}

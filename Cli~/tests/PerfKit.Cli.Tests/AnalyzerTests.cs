using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Compare;
using PerfKit.Cli.Commands;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class AnalyzerTests
    {
        const string Budget = """
            {
              // comments and trailing commas are allowed
              "schemaVersion": 1,
              "deviceTiers": { "low": ["SM-A0*", "Redmi 9*"], "mid": ["*"] },
              "global": {
                "p95FrameMs": { "low": 40, "mid": 25 },
                "hitchesPerMinute": { "low": 6, "mid": 1 },
                "minAvgFps": 50,
                "memoryGrowthMBPer10Loops": 10,
              },
              "steps": { "session": { "p95FrameMs": 30 } }
            }
            """;

        [Fact]
        public void ComputesExactStatsAndExcludesFlaggedFrames()
        {
            using var s = new SyntheticSession();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Equal(3600, r.Frames.Total);
            Assert.Equal(1, r.Frames.ExcludedFirst);
            Assert.Equal(1, r.Frames.ExcludedToolFreeze);
            Assert.Equal(3598, r.Frames.Included);
            Assert.Equal(3, r.Frames.Hitches);
            Assert.Equal(120, r.Frames.MaxMs);
            Assert.InRange(r.Frames.P50Ms!.Value, 16.7, 17.4);
            Assert.InRange(r.Frames.AvgFps!.Value, 55, 60);
            Assert.Equal(5, r.Gc.Collections);
            Assert.Equal(1.0, r.Gc.AllocAvgKBPerFrame);
            Assert.Equal(Verdicts.NoBudget, r.Verdict);
            Assert.Equal(3, r.TopHitches.Count);
            Assert.Equal("Loading.UpdatePreloading", r.TopHitches[0].Markers[0].Name);
            Assert.Contains(r.TopHitches, h => h.NearestEvent == "scene.loaded:Gameplay");
            Assert.NotEmpty(r.Timeline);
            Assert.Single(r.Events.Marks);
        }

        [Fact]
        public void Budget_ResolvesTierAndFailsDeterministically()
        {
            using var s = new SyntheticSession(model: "SM-A055F");
            var budget = Analysis.Budget.Load(s.WriteBudget(Budget));
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), budget);

            Assert.Equal("low", r.Budget!.Tier);
            Assert.Equal(CheckStatus.Pass, Check(r, "global", "p95FrameMs").Status);
            Assert.Equal(40, Check(r, "global", "p95FrameMs").Limit);
            Assert.Equal(CheckStatus.Pass, Check(r, "global", "hitchesPerMinute").Status); // 3/min <= 6
            Assert.Equal(CheckStatus.Pass, Check(r, "global", "minAvgFps").Status);
            Assert.Equal(">=", Check(r, "global", "minAvgFps").Op);
            Assert.Equal(CheckStatus.Skipped, Check(r, "global", "memoryGrowthMBPer10Loops").Status);
            Assert.Equal(Verdicts.Pass, r.Verdict);

            using var mid = new SyntheticSession(model: "Pixel 8");
            var r2 = Analyzer.Analyze(SessionData.Load(mid.Directory), budget);
            Assert.Equal("mid", r2.Budget!.Tier);
            Assert.Equal(CheckStatus.Fail, Check(r2, "global", "hitchesPerMinute").Status); // 3/min > 1
            Assert.Equal(Verdicts.Fail, r2.Verdict);
            Assert.Contains(r2.Issues, i => i.Kind == "budget" && i.Severity == "high");
        }

        [Fact]
        public void ReleaseBuild_ReportsMissingMetricsInsteadOfZeros()
        {
            using var s = new SyntheticSession(developmentBuild: false);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Null(r.Gc.AllocAvgKBPerFrame);
            Assert.Null(r.Frames.MainThreadP95Ms);
            Assert.Null(r.Render);
            Assert.Null(r.Memory.SystemUsedPeakMB);
            Assert.NotNull(r.Memory.ManagedHeapPeakMB);
            Assert.Contains("DrawCalls", r.UnavailableMetrics);
            Assert.Contains(r.Warnings, w => w.StartsWith("Release build", StringComparison.Ordinal));
        }

        [Fact]
        public void GpuTime_MatchesLateTimingsWithHitches()
        {
            using var s = new SyntheticSession(gpuMs: 12f);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.NotNull(r.Gpu);
            Assert.Equal(12, r.Gpu!.P50Ms);
            Assert.Equal(110, r.Gpu.MaxMs);
            Assert.Equal(3, r.Gpu.HitchesWithGpu);
            Assert.Equal(3, r.Gpu.HitchesGpuBound); // 110 ms of a 120 ms hitch
            Assert.All(r.TopHitches, h => Assert.Equal(110, h.GpuMs));

            using var none = new SyntheticSession();
            Assert.Null(Analyzer.Analyze(SessionData.Load(none.Directory), null).Gpu);
        }

        [Fact]
        public void RenderBreakdown_StacksMainAndRenderThreadApart()
        {
            using var s = new SyntheticSession();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var rc = Assert.IsType<RenderCpuStats>(r.RenderCpu);
            // render category = 0.2 dt (~3.3 ms) minus the 2.5 ms of items: the rest gets its own band
            Assert.Equal(new[] { "cull", "queue", "opaque", Analyzer.RenderOtherId }, rc.Main.Select(c => c.Id));
            Assert.InRange(rc.Main[3].AvgMs, 0.8, 1.0);
            Assert.Equal(new[] { "setpass" }, rc.Nested.Select(c => c.Id));
            Assert.Equal(new[] { "rt_draw", "rt_gpu" }, rc.RenderThread.Select(c => c.Id));
            Assert.Equal(1.5, rc.Main[2].AvgMs);
            Assert.InRange(rc.RenderThread[1].SharePercent, 66.6, 66.7); // 6 of 9 ms
            Assert.Contains(r.Timeline, p => p.RenderThreadMs is { Length: 2 } v && v[1] == 6);

            using var release = new SyntheticSession(developmentBuild: false);
            Assert.Null(Analyzer.Analyze(SessionData.Load(release.Directory), null).RenderCpu);
        }

        [Fact]
        public void LegacySession_TakesRenderThreadCameraRenderOutOfRendering()
        {
            using var current = new SyntheticSession();
            using var legacy = new SyntheticSession(legacyCpuCategories: true);
            var now = Analyzer.Analyze(SessionData.Load(current.Directory), null);
            var old = Analyzer.Analyze(SessionData.Load(legacy.Directory), null);

            double Rendering(AnalysisResult r) => r.Cpu!.Categories.Single(c => c.Id == CpuCategories.All[CpuCategories.Rendering].Id).AvgMs;
            // the synthetic rt_draw (render-thread Camera.Render) is 3 ms per frame
            Assert.InRange(Rendering(now) - Rendering(old), 2.9, 3.1);
            Assert.Contains(old.Warnings, w => w.Contains("rb_rt_draw_ms"));
            Assert.DoesNotContain(now.Warnings, w => w.Contains("rb_rt_draw_ms"));
        }

        [Fact]
        public void MemoryGrowth_IsReportedAsIssue()
        {
            using var s = new SyntheticSession(managedGrowthPerFrame: 10_000);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            Assert.InRange(r.Memory.ManagedHeapGrowthMB!.Value, 34, 35);
            Assert.Contains(r.Issues, i => i.Kind == "memory");
        }

        [Fact]
        public void IsDeterministic()
        {
            using var s = new SyntheticSession();
            var when = new DateTime(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);
            var a = JsonSerializer.Serialize(Analyzer.Analyze(SessionData.Load(s.Directory), null, when), AnalysisFiles.Json);
            var b = JsonSerializer.Serialize(Analyzer.Analyze(SessionData.Load(s.Directory), null, when), AnalysisFiles.Json);
            Assert.Equal(a, b);
        }

        [Fact]
        public void AnalyzeCommand_WritesFilesMarksMetaAndFindsNewestSession()
        {
            using var s = new SyntheticSession(model: "Pixel 8");
            var budgetPath = s.WriteBudget(Budget);

            // pass the root: the locator must find the session below it
            var r = AnalyzeCommand.AnalyzeAndWrite(s.Root, budgetPath);

            Assert.True(File.Exists(Path.Combine(s.Directory, ArtifactSchema.AnalysisFile)));
            var digest = File.ReadAllText(Path.Combine(s.Directory, ArtifactSchema.DigestFile));
            Assert.Contains("KHÔNG ĐẠT budget", digest);
            Assert.True(digest.Split('\n').Length < 200);

            var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(s.Directory, ArtifactSchema.MetaFile)))!;
            Assert.True(meta["analyzed"]!.GetValue<bool>());
            Assert.Equal(Verdicts.Fail, meta["verdict"]!.GetValue<string>());

            var reloaded = AnalysisFiles.TryRead(s.Directory);
            Assert.Equal(r.Frames.P95Ms, reloaded!.Frames.P95Ms);
        }

        [Fact]
        public void HtmlReport_IsSelfContainedAndEmbedsSafeJson()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            var html = HtmlReport.Build(r, data.Frames, SessionComparer.Compare(r, data.Frames, r, data.Frames), null);

            Assert.StartsWith("<!doctype html>", html);
            Assert.DoesNotContain("http://cdn", html);
            Assert.DoesNotContain("https://", html);
            var start = html.IndexOf("id=\"perf-data\">", StringComparison.Ordinal);
            var json = html[(start + 15)..html.IndexOf("</script>", start, StringComparison.Ordinal)];
            using var doc = JsonDocument.Parse(json);
            // every included frame is embedded (the page downsamples what is visible), plus the Jank frames
            Assert.Equal(r.Frames.Included, doc.RootElement.GetProperty("ft").GetProperty("t").GetArrayLength());
            Assert.Equal(r.Frames.Included, doc.RootElement.GetProperty("ft").GetProperty("dt").GetArrayLength());
            Assert.Equal(r.Frames.Janks, doc.RootElement.GetProperty("janks").GetArrayLength());
        }

        [Fact]
        public void TruncatedFilesFromKilledAppStillLoad()
        {
            using var s = new SyntheticSession();
            File.AppendAllText(Path.Combine(s.Directory, ArtifactSchema.FramesFile), "9999,1.0,16");
            File.AppendAllText(Path.Combine(s.Directory, ArtifactSchema.EventsFile), "{\"t\":1,\"fra");
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            Assert.Equal(3600, r.Frames.Total);
        }

        static BudgetCheck Check(AnalysisResult r, string scope, string metric) =>
            r.Budget!.Checks.Single(c => c.Scope == scope && c.Metric == metric);
    }

    public class CliArgsTests
    {
        [Fact]
        public void ParsesOptionsFlagsAndPositionals()
        {
            var a = CliArgs.Parse(new[] { "analyze", "perf-data/x", "--budget", "b.json", "--quiet", "--compare=y" });
            Assert.Equal("analyze", a.Command);
            Assert.Equal("perf-data/x", a.PositionalOrNull(0));
            Assert.Equal("b.json", a.Option("budget"));
            Assert.Equal("y", a.Option("compare"));
            Assert.True(a.Flag("quiet"));
        }
    }
}

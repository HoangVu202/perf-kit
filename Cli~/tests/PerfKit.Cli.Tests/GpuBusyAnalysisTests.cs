using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class GpuBusyAnalysisTests
    {
        /// <summary>A sample read at host time T is placed at session time T − start − lag.</summary>
        static (long, double) At(double sessionSeconds, double pct) =>
            (SyntheticSession.UnixMsAt(sessionSeconds + Analyzer.GpuBusyLagSeconds), pct);

        static SyntheticSession ScenarioWithGpuBusy()
        {
            var s = new SyntheticSession();
            s.AddScenario(loops: 3, failedLoop: -1);
            // loop 0: open_level [1, 2), play [2, 7)
            s.WriteGpuBusy(new[]
            {
                At(-0.5, 99), // before the session: dropped
                At(1.5, 10),  // open_level loop 0
                At(3.2, 50),  // play loop 0
                At(4.6, 70),  // play loop 0
                At(5000, 99), // after the session: dropped
            });
            return s;
        }

        [Fact]
        public void SamplesAreAlignedToSessionTimeAndOutOfRangeOnesDropped()
        {
            using var s = ScenarioWithGpuBusy();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var g = r.GpuBusy!;
            Assert.Equal(3, g.Samples);
            Assert.Equal(2, g.Dropped);
            Assert.Equal(43.333, g.Avg);
            Assert.Equal(50, g.P50);
            Assert.Equal(70, g.P95);
            Assert.Equal(70, g.Max);

            Assert.Equal(10, r.Timeline.Single(p => p.Time == 1).GpuBusyPct);
            Assert.Null(r.Timeline.Single(p => p.Time == 2).GpuBusyPct);
            Assert.Equal(50, r.Timeline.Single(p => p.Time == 3).GpuBusyPct);
            Assert.Equal(70, r.Timeline.Single(p => p.Time == 4).GpuBusyPct);
            Assert.Equal(3, r.Timeline.Count(p => p.GpuBusyPct != null));
        }

        [Fact]
        public void StepsAndGroupsGetGpuBusyAndRenderCounterAverages()
        {
            using var s = ScenarioWithGpuBusy();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var open0 = r.Steps.Single(x => x.Name == "open_level" && x.Loop == 0);
            Assert.Equal(1, open0.StartTime);
            Assert.Equal(10, open0.GpuBusyPct);
            Assert.Equal(1, open0.GpuBusySamples);
            var play0 = r.Steps.Single(x => x.Name == "play" && x.Loop == 0);
            Assert.Equal(60, play0.GpuBusyPct);
            Assert.Equal(2, play0.GpuBusySamples);
            Assert.Null(r.Steps.Single(x => x.Name == "play" && x.Loop == 1).GpuBusyPct);

            // synthetic frames: 80 draw calls, 50000 triangles, SetPass not recorded (-1)
            Assert.All(r.Steps, x => Assert.Equal(80, x.DrawCallsAvg));
            Assert.All(r.Steps, x => Assert.Equal(50000, x.TrianglesAvg));
            Assert.All(r.Steps, x => Assert.Null(x.SetPassCallsAvg));

            var play = r.StepGroups.Single(x => x.Name == "play");
            Assert.Equal(60, play.GpuBusyPct); // pooled over every sample of every run
            Assert.Equal(2, play.GpuBusySamples);
            Assert.Equal(80, play.DrawCallsAvg);
            Assert.Equal(50000, play.TrianglesAvg);
            Assert.Equal(10, r.StepGroups.Single(x => x.Name == "open_level").GpuBusyPct);
        }

        [Fact]
        public void DigestAndReportShowGpuBusyWithValidTables()
        {
            using var s = ScenarioWithGpuBusy();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            var digest = DigestWriter.Build(r);
            Assert.Contains("| GPU bận (kgsl gpubusy) TB / p95 / max % | 43.3 / 70.0 / 70.0", digest);
            Assert.Contains(DigestWriter.GpuBusyNote, digest);
            var lines = digest.Split('\n');
            var header = Array.FindIndex(lines, l => l.StartsWith("| step |"));
            Assert.Contains("GPU bận % | draw call TB | tris TB |", lines[header]);
            Assert.DoesNotContain("SetPass TB", lines[header]);
            int Cells(string l) => l.Trim().Count(c => c == '|');
            Assert.Equal(Cells(lines[header]), Cells(lines[header + 1]));
            Assert.Equal(Cells(lines[header]), Cells(lines[header + 2]));

            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("data-chart=\"gpu\"", html);
            Assert.Contains("GPU bận (%)", html);
            Assert.Contains("<div class=\"tile-label\">GPU bận TB</div>", html);
            Assert.Contains("case 'gpu'", html);
        }

        [Fact]
        public void NoFileMeansNoGpuBusyAnywhere()
        {
            using var s = new SyntheticSession();
            s.AddScenario(loops: 3, failedLoop: -1);
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            Assert.Null(r.GpuBusy);
            Assert.All(r.Timeline, p => Assert.Null(p.GpuBusyPct));
            Assert.All(r.Steps, x => Assert.Null(x.GpuBusyPct));
            var digest = DigestWriter.Build(r);
            Assert.DoesNotContain("GPU bận", digest);
            Assert.Contains("draw call TB", digest); // counters still shown per step
            // the GPU chart is always shown; without samples its GPU bận tab explains why and how to measure it
            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("data-chart=\"gpu\"", html);
            Assert.Contains("\"gpuBusy\":{\"r\":", html);
        }

        [Fact]
        public void ExplicitFileElsewhereIsUsedAndAllOutOfRangeWarns()
        {
            using var s = new SyntheticSession();
            var path = s.WriteGpuBusy(new[] { At(-30, 40), At(-20, 40) }, Path.Combine(s.Root, "elsewhere.csv"));

            var r = Analyzer.Analyze(SessionData.Load(s.Directory, path), null);
            Assert.Equal(0, r.GpuBusy!.Samples);
            Assert.Equal(2, r.GpuBusy.Dropped);
            Assert.Null(r.GpuBusy.Avg);
            Assert.Contains(r.Warnings, w => w.StartsWith("gpubusy:"));

            Assert.Throws<CliException>(() => SessionData.Load(s.Directory, Path.Combine(s.Root, "missing.csv")));
        }

        [Theory]
        [InlineData(" 331222 1004310\n", 32.98)]
        [InlineData("0 1000000", 0)]
        public void ParsesKgslGpuBusy(string text, double expected) =>
            Assert.Equal(expected, GpuBusySample.Parse(text)!.Value, 2);

        [Theory]
        [InlineData("0 0")]
        [InlineData("cat: /sys/class/kgsl/kgsl-3d0/gpubusy: No such file or directory")]
        public void UnreadableOrEmptyWindowIsSkipped(string text) => Assert.Null(GpuBusySample.Parse(text));
    }
}

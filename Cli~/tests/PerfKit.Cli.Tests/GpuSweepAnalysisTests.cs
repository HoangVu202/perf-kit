using Bravestars.Perf;
using PerfKit.Cli.Agent;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class GpuSweepAnalysisTests
    {
        /// <summary>Measured gpu.* steps of 5 s with helper steps between them, and the GPU busy % each one shows.</summary>
        static readonly (string name, double start, double gpu)[] Sweep =
        {
            ("gpu.baseline", 2, 90),
            ("gpu.scale_050", 8, 40),
            ("gpu.hide.transparent", 14, 70),
            ("gpu.no_shadows", 20, 89),
            ("gpu.hide.shader:Custom/Glass", 26, 80),
            ("gpu.baseline_end", 32, 92),
        };

        static void WriteSweep(SyntheticSession s, bool withGpuBusy, bool withEnd = true)
        {
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject().Name("steps").BeginArray();
            foreach (var (name, start, _) in Sweep)
            {
                if (!withEnd && name == "gpu.baseline_end")
                    continue;
                Step(w, "gpu_apply", start - 1, 0.5);
                Step(w, name, start, 5);
            }
            w.EndArray().EndObject();
            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.StepsFile), w.ToString());

            if (!withGpuBusy)
                return;
            var lag = Analyzer.GpuBusyLagSeconds;
            var samples = new List<(long, double)>();
            for (var t = 0.0; t < 40; t += 0.5)
            {
                var gpu = 50.0;
                foreach (var (_, start, value) in Sweep)
                {
                    if (t >= start && t < start + 5)
                        gpu = value;
                }
                samples.Add((SyntheticSession.UnixMsAt(t + lag), gpu));
            }
            s.WriteGpuBusy(samples);
        }

        static void Step(PerfJsonWriter w, string name, double start, double duration) =>
            w.BeginObject().Prop("name", name).Prop("loop", -1).Prop("startTime", start).Prop("endTime", start + duration)
                .Prop("durationSeconds", duration).Prop("frames", (int)(duration * 60)).Prop("avgFps", 58.0).Prop("p95Ms", 20.0)
                .Prop("p99Ms", 25.0).Prop("maxMs", 30.0).Prop("hitches", 0).Prop("failed", false).EndObject();

        [Fact]
        public void RanksVariantsByGpuBusySavingAgainstBothBaselines()
        {
            using var s = new SyntheticSession();
            WriteSweep(s, withGpuBusy: true);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var sweep = r.GpuSweep!;
            Assert.Equal("gpuBusy", sweep.Basis);
            Assert.Equal(91, sweep.BaselineGpuBusyPct!.Value, 1);
            Assert.Equal(2, sweep.DriftGpuBusyPct!.Value, 1);
            Assert.Equal(4, sweep.NoiseGpuBusyPct!.Value, 1); // twice the drift, above the 3-point floor
            Assert.Equal(new[] { "scale_050", "hide.transparent", "hide.shader:Custom/Glass", "no_shadows" }, sweep.Rows.Select(x => x.Variant));

            var scale = sweep.Rows[0];
            Assert.Equal(-51, scale.GpuBusyDelta!.Value, 1);
            Assert.Equal(56, scale.GpuShareOfLoadPct!.Value, 0);
            Assert.True(scale.Significant);
            Assert.False(sweep.Rows.Single(x => x.Variant == "no_shadows").Significant); // −2 is within the noise
            Assert.Equal("Ẩn shader Custom/Glass", sweep.Rows[2].Label);
        }

        [Fact]
        public void WithoutGpuBusyFallsBackToFrameTimeAndSaysSo()
        {
            using var s = new SyntheticSession();
            WriteSweep(s, withGpuBusy: false, withEnd: false);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var sweep = r.GpuSweep!;
            Assert.Equal("frameTime", sweep.Basis);
            Assert.Null(sweep.DriftGpuBusyPct);
            Assert.Contains(sweep.Notes, n => n.Contains("gpubusy"));
            Assert.Contains(sweep.Notes, n => n.Contains("baseline_end"));
            Assert.Equal(4, sweep.Rows.Count);
        }

        [Fact]
        public void DigestAndReportShowTheRanking()
        {
            using var s = new SyntheticSession();
            WriteSweep(s, withGpuBusy: true);
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            var digest = DigestWriter.Build(r);
            Assert.Contains("## Tìm nguyên nhân GPU", digest);
            Assert.Contains("| 1 | Độ phân giải 50 % |", digest);
            Assert.Contains("finding-root-cause", digest);

            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("id=\"sec-gpu-sweep\"", html);
        }

        [Fact]
        public void NoBaselineMeansNoSweep()
        {
            using var s = new SyntheticSession();
            s.AddScenario();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            Assert.Null(r.GpuSweep);
            Assert.DoesNotContain("Tìm nguyên nhân GPU", DigestWriter.Build(r));
        }

        [Fact]
        public void RootCauseSkillIsEmbeddedWithoutFrontMatter()
        {
            Assert.Contains("gpuSweep", AnalysisSkill.RootCause.Text);
            Assert.DoesNotContain("name: finding-root-cause", AnalysisSkill.RootCause.Text);
            Assert.Contains("skill finding-root-cause", AnalysisSkill.SystemPrompt);
            Assert.Contains("skill perfkit-analysis", AnalysisSkill.SystemPrompt);
        }
    }
}

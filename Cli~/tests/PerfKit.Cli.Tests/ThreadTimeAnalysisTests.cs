using System.Globalization;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ThreadTimeAnalysisTests
    {
        [Fact]
        public void SchedStat_ReadsRunAndRunqueueNanoseconds()
        {
            Assert.True(ProcParsers.TryParseSchedStat("210177545816 34328738571 466000\n", out var run, out var runq));
            Assert.Equal(210177545816, run);
            Assert.Equal(34328738571, runq);
            Assert.False(ProcParsers.TryParseSchedStat("", out _, out _));
            Assert.False(ProcParsers.TryParseSchedStat("12", out _, out _));
        }

        /// <summary>
        /// Synthetic frames: ~60 per second, render thread draw 3 ms + present 6 ms each. Every 1 s window the render
        /// thread ran <paramref name="runMs"/> and waited 40 ms for a core.
        /// </summary>
        static void AppendThreadSamples(SyntheticSession s, double runMs, bool withMain = true)
        {
            var lines = new List<string>();
            for (var i = 2; i <= 50; i++)
            {
                var main = withMain ? ",\"main_run_ms\":600,\"main_runq_ms\":20" : "";
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{{\"t\":{i},\"frame\":{i * 60},\"type\":\"builtin\",\"id\":\"system.sampled\",\"cores\":8," +
                    $"\"rt_run_ms\":{runMs},\"rt_runq_ms\":40,\"thread_window_ms\":1000{main}}}"));
            }
            File.AppendAllLines(Path.Combine(s.Directory, ArtifactSchema.EventsFile), lines);
        }

        static double FramesPerWindow(SessionData d)
        {
            var t = d.Frames!.Column("t");
            return Enumerable.Range(2, 49).Average(end => t.Count(x => x > end - 1 && x <= end));
        }

        [Fact]
        public void SplitsDriverTimeIntoWorkAndWait()
        {
            using var s = new SyntheticSession();
            AppendThreadSamples(s, runMs: 500);
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            var tt = r.ThreadTime!;
            var n = FramesPerWindow(data);
            // sleep = 1000 − 500 − 40 = 460 ms; minus present (6 ms × n) = what the driver slept, per frame
            var expectedWait = (460 - 6 * n) / n;
            Assert.Equal(expectedWait, tt.DriverWaitMs, 0.05);
            Assert.Equal(3 - expectedWait, tt.DriverWorkMs, 0.05);
            Assert.Equal(3, tt.DriverMs, 1);
            Assert.Equal(100 * expectedWait / 3, tt.DriverWaitPercent, 1.5);
            Assert.Equal(500 / n, tt.RenderRunMs, 0.05);
            Assert.Equal(600 / n, tt.MainRunMs!.Value, 0.05);
            Assert.Contains(r.Timeline, p => p.DriverWaitMs != null);

            var digest = DigestWriter.Build(r);
            Assert.Contains("↳ chờ trong driver", digest);
            Assert.Contains("schedstat", digest);
            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("rt_draw_wait", html);
            Assert.Contains("Chờ trong driver", html);
        }

        [Fact]
        public void WaitNeverExceedsTheDriverTime()
        {
            using var s = new SyntheticSession();
            AppendThreadSamples(s, runMs: 50, withMain: false); // sleeps far more than present + draw
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var tt = r.ThreadTime!;
            Assert.Equal(tt.DriverMs, tt.DriverWaitMs, 3);
            Assert.Equal(0, tt.DriverWorkMs, 3);
            Assert.Null(tt.MainRunMs);
        }

        [Fact]
        public void BusyThreadMeansNoWait()
        {
            using var s = new SyntheticSession();
            AppendThreadSamples(s, runMs: 960); // never slept
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            Assert.Equal(0, r.ThreadTime!.DriverWaitMs, 3);
        }

        [Fact]
        public void OlderBuildsWithoutThreadSamplesHaveNoSplit()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            Assert.Null(r.ThreadTime);
            Assert.DoesNotContain("↳ chờ trong driver", DigestWriter.Build(r));
            Assert.DoesNotContain("rt_draw_wait", HtmlReport.Build(r, data.Frames, null, null));
        }
    }
}

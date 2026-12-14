using System.IO.Compression;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Commands;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ScenarioAnalysisTests
    {
        [Fact]
        public void Loops_SlopeSkipsWarmupLoopAndFailedLoops()
        {
            using var s = new SyntheticSession();
            s.AddScenario(loops: 8, growthMBPerLoop: 2, failedLoop: 3);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var loops = r.Loops!;
            Assert.Equal(8, loops.Count);
            Assert.Equal(1, loops.Failed);
            Assert.Equal(6, loops.PointsUsed); // 7 successful, first skipped
            Assert.Equal("systemUsed", loops.Basis);
            Assert.Equal(20, loops.MemoryGrowthMBPer10Loops!.Value, 3); // the +50 MB loop 0 must not bend the line
            Assert.Equal(10, loops.ManagedGrowthMBPer10Loops!.Value, 3);
        }

        [Fact]
        public void Loops_FewerThanThreeUsablePointsGiveNoTrend()
        {
            using var s = new SyntheticSession();
            s.AddScenario(loops: 3, failedLoop: 1);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Equal(2, r.Loops!.PointsUsed);
            Assert.Null(r.Loops.MemoryGrowthMBPer10Loops);
            Assert.Null(r.Loops.Basis);
        }

        [Fact]
        public void StepGroups_AggregateRunsAndKeepFailReasons()
        {
            using var s = new SyntheticSession();
            s.AddScenario(loops: 5, failedLoop: 2);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.DoesNotContain(r.Steps, x => x.Name == "session");
            Assert.Equal(10, r.Steps.Count);
            var play = r.StepGroups.Single(g => g.Name == "play");
            Assert.Equal(5, play.Runs);
            Assert.Equal(1, play.Failed);
            Assert.Equal(24, play.WorstP95Ms);
            Assert.Equal(5.4, play.MaxDurationSeconds);
            Assert.Equal(5.2, play.MedianDurationSeconds);
            Assert.Equal(5, play.Hitches);
            Assert.Equal(2, play.GcAllocKBPerFrame);
            Assert.Equal("timeout waiting for WinPopup", Assert.Single(play.FailReasons));
            Assert.Contains(r.Issues, i => i.Kind == "scenario" && i.Title.Contains("step lỗi"));
        }

        [Fact]
        public void Diagnostics_ParseErrorsFreezesAndFiles()
        {
            using var s = new SyntheticSession();
            s.AddScenario();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            var d = r.Diagnostics;

            Assert.Equal(2, d.Errors!.Distinct);
            Assert.Equal(8, d.Errors.Total);
            var top = d.Errors.Top[0];
            Assert.Equal("a1", top.Hash);
            Assert.Equal(7, top.Count);
            Assert.Equal("NullReferenceException: Object reference not set", top.Message);
            Assert.StartsWith("WinPopup.Show ()", top.Stack);

            Assert.Equal(1, d.Freezes!.Count);
            Assert.Equal(0, d.Freezes.Unrecovered);
            Assert.Equal(5.4, d.Freezes.LongestSeconds);
            Assert.Equal(30, d.Freezes.Items[0].Time); // detected at 33 after 3 s blocked

            Assert.Single(d.Snapshots);
            Assert.Null(d.SessionExit);
            Assert.Equal("completed", r.Session.ScenarioResult);

            Assert.Contains(r.Issues, i => i.Kind == "errors" && i.Severity == "high");
            Assert.Contains(r.Issues, i => i.Kind == "freeze");
            Assert.Contains(r.Issues, i => i.Kind == "memory-leak" && i.Severity == "high");
        }

        [Fact]
        public void Diagnostics_UnendedFreezeCountsAsUnrecovered()
        {
            using var s = new SyntheticSession();
            s.AddScenario(result: "aborted");
            File.AppendAllText(Path.Combine(s.Directory, ArtifactSchema.WatchdogFile),
                "{\"t\":50,\"kind\":\"freeze.detected\",\"seconds\":3}\n{\"t\":58,\"kind\":\"freeze.ongoing\",\"seconds\":11}\n");
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Equal(2, r.Diagnostics.Freezes!.Count);
            Assert.Equal(1, r.Diagnostics.Freezes.Unrecovered);
            Assert.Equal(11, r.Diagnostics.Freezes.LongestSeconds);
            Assert.Contains(r.Issues, i => i.Kind == "scenario" && i.Title.Contains("dừng giữa chừng"));
        }

        [Fact]
        public void Diagnostics_AbsentWhenModulesOff()
        {
            using var s = new SyntheticSession();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Null(r.Diagnostics.Errors);
            Assert.Null(r.Diagnostics.Freezes);
            Assert.Null(r.Loops);
            Assert.Empty(r.StepGroups);
        }

        [Fact]
        public void Budget_NewMetricsAreEvaluated()
        {
            using var s = new SyntheticSession();
            s.AddScenario(growthMBPerLoop: 2);
            var budget = Budget.Load(s.WriteBudget("""
                {
                  "global": { "memoryGrowthMBPer10Loops": 10, "managedGrowthMBPer10Loops": 15, "errorsDistinct": 0, "freezes": 1, "failedSteps": 0 },
                  "steps": { "level_soak/play": { "durationSeconds": 5.3 }, "other_scenario/play": { "durationSeconds": 1 } }
                }
                """));
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), budget);
            string Status(string scope, string metric) => r.Budget!.Checks.Single(c => c.Scope == scope && c.Metric == metric).Status;

            Assert.Equal(CheckStatus.Fail, Status("global", "memoryGrowthMBPer10Loops"));
            Assert.Equal(CheckStatus.Pass, Status("global", "managedGrowthMBPer10Loops"));
            Assert.Equal(CheckStatus.Fail, Status("global", "errorsDistinct"));
            Assert.Equal(CheckStatus.Pass, Status("global", "freezes"));
            Assert.Equal(CheckStatus.Fail, Status("global", "failedSteps"));
            Assert.Equal(CheckStatus.Fail, Status("step:level_soak/play", "durationSeconds"));
            Assert.Equal(CheckStatus.Skipped, Status("step:other_scenario/play", "durationSeconds"));
            Assert.Equal(Verdicts.Fail, r.Verdict);
        }

        [Fact]
        public void Budget_LoopMetricSkippedWithReasonWithoutScenario()
        {
            using var s = new SyntheticSession();
            var budget = Budget.Load(s.WriteBudget("""{ "global": { "memoryGrowthMBPer10Loops": 10, "errorsDistinct": 0 } }"""));
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), budget);

            Assert.All(r.Budget!.Checks, c => Assert.Equal(CheckStatus.Skipped, c.Status));
            Assert.Contains(r.Budget.Checks, c => c.Note!.Contains("3 successful loops"));
            Assert.Contains(r.Budget.Checks, c => c.Note!.Contains("error watcher"));
        }

        [Fact]
        public void Outputs_RenderScenarioSections()
        {
            using var s = new SyntheticSession();
            s.AddScenario();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            var digest = DigestWriter.Build(r);
            Assert.Contains("## Memory cuối mỗi vòng", digest);
            Assert.Contains("## Ổn định", digest);
            Assert.Contains("gộp mọi vòng", digest);
            Assert.Contains("loop_000.snap", digest);

            var html = HtmlReport.Build(r, null, null, null);
            Assert.Contains("data-chart=\"loops\"", html);
            Assert.Contains("Error / Exception", html);
            Assert.DoesNotContain("Ổn định &amp; chẩn đoán", html);
            Assert.Contains("WinPopup.Show", html);
            Assert.DoesNotContain("<script>alert", html);
        }

        [Fact]
        public void Launch_BuildsExtrasAndQuotesForDeviceShell()
        {
            var args = CliArgs.Parse(new[] { "launch", "--package", "com.x", "--scenario", "level_soak", "--duration", "600",
                "--start", "--label", "night run", "--overlay", "false", "--remote", "--quit" });
            var extras = LaunchCommand.BuildExtras(args);

            Assert.Equal("level_soak", extras["perfkit.scenario"]);
            Assert.Equal("600", extras["perfkit.duration"]);
            Assert.Equal("true", extras["perfkit.start"]);
            Assert.Equal("night run", extras["perfkit.label"]);
            Assert.Equal("false", extras["perfkit.overlay"]);
            Assert.Equal("true", extras["perfkit.quit"]);
            Assert.Equal("true", extras["perfkit.remote"]);
            Assert.Equal("'it'\\''s'", LaunchCommand.ShellQuote("it's"));
            Assert.Throws<CliException>(() => LaunchCommand.BuildExtras(CliArgs.Parse(new[] { "launch", "--duration", "abc" })));
        }

        [Fact]
        public void CliArgs_OptionWithoutValueIsAnError()
        {
            var args = CliArgs.Parse(new[] { "launch", "--package", "com.x", "--overlay" });
            Assert.Throws<CliException>(() => LaunchCommand.BuildExtras(args));
            Assert.Throws<CliException>(() => CliArgs.Parse(new[] { "analyze", "dir", "--budget" }).Option("budget"));
            Assert.Null(CliArgs.Parse(new[] { "analyze", "dir" }).Option("budget"));
        }

        [Fact]
        public void TruncatedStepsJsonDegradesToWarning()
        {
            using var s = new SyntheticSession();
            s.AddScenario();
            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.StepsFile), "{\"steps\":[{\"name\":\"pl");
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.Empty(r.Steps);
            Assert.Null(r.Loops);
            Assert.Contains(r.Warnings, w => w.Contains("steps.json"));
            Assert.NotNull(r.Diagnostics.Errors); // the rest of the session is still analyzed
        }

        [Fact]
        public void InvalidMetaIsAReadableError()
        {
            using var s = new SyntheticSession();
            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.MetaFile), "{\"schemaVersion\":");
            var e = Assert.Throws<CliException>(() => SessionData.Load(s.Directory));
            Assert.Contains("not valid JSON", e.Message);
        }

        [Fact]
        public void Remote_QuotesTokensWithSpaces()
        {
            var args = CliArgs.Parse(new[] { "remote", "mark", "boss fight", "--local" });
            Assert.True(args.Flag("local"));
            Assert.Equal("mark \"boss fight\"", RemoteCommand.BuildRequest(args.Positional));
        }

        [Fact]
        public void PngWriter_RoundTripsThroughZlib()
        {
            const int w = 3, h = 2;
            var rgba = new byte[w * h * 4];
            for (var i = 0; i < rgba.Length; i++)
                rgba[i] = (byte)(i * 7);

            var png = PngWriter.Encode(rgba, w, h, bottomUp: true);
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);

            // Walk the chunks, concatenate IDAT, inflate and undo the filter-0 rows.
            var idat = new MemoryStream();
            var pos = 8;
            int width = 0, height = 0;
            while (pos < png.Length)
            {
                var len = (png[pos] << 24) | (png[pos + 1] << 16) | (png[pos + 2] << 8) | png[pos + 3];
                var type = System.Text.Encoding.ASCII.GetString(png, pos + 4, 4);
                if (type == "IHDR")
                {
                    width = (png[pos + 8] << 24) | (png[pos + 9] << 16) | (png[pos + 10] << 8) | png[pos + 11];
                    height = (png[pos + 12] << 24) | (png[pos + 13] << 16) | (png[pos + 14] << 8) | png[pos + 15];
                }
                if (type == "IDAT")
                    idat.Write(png, pos + 8, len);
                pos += 12 + len;
            }
            Assert.Equal(w, width);
            Assert.Equal(h, height);

            idat.Position = 0;
            using var z = new ZLibStream(idat, CompressionMode.Decompress);
            var raw = new MemoryStream();
            z.CopyTo(raw);
            var bytes = raw.ToArray();
            Assert.Equal(h * (1 + w * 4), bytes.Length);

            for (var y = 0; y < h; y++)
            {
                var row = bytes.AsSpan(y * (1 + w * 4));
                Assert.Equal(0, row[0]);
                var sourceRow = h - 1 - y; // bottomUp: the last source row is the top of the image
                Assert.True(row.Slice(1, w * 4).SequenceEqual(rgba.AsSpan(sourceRow * w * 4, w * 4)));
            }
        }
    }
}

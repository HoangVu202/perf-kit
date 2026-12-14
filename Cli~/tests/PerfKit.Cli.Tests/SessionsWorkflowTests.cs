using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Commands;
using PerfKit.Cli.Device;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SessionsWorkflowTests
    {
        static SessionListItem Item(string dir, DateTime t) => new(dir, "g", "1", t, null, "", false, false);

        [Fact]
        public void List_CapabilitiesComeFromAnalysisJsonAndAreNullBeforeAnalysis()
        {
            using var s = new SyntheticSession(frames: 120);
            Assert.Null(Assert.Single(SessionsWorkflow.List(s.Root)).Capabilities);

            AnalysisFiles.Write(Analyzer.Analyze(PerfKit.Cli.Data.SessionData.Load(s.Directory), null));
            var caps = Assert.Single(SessionsWorkflow.List(s.Root)).Capabilities!;
            Assert.True(caps.DevBuild);
            Assert.False(caps.GpuBusy);   // no gpubusy samples in the synthetic session
            Assert.False(caps.Power);

            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.AnalysisFile), "{ not json");
            Assert.Null(Assert.Single(SessionsWorkflow.List(s.Root)).Capabilities); // unreadable = unknown, never a crash
        }

        [Fact]
        public void MoveSessionToTrash_RefusesAFolderWithoutMetaJson()
        {
            var dir = Directory.CreateTempSubdirectory("perfkit-notsession").FullName;
            try
            {
                File.WriteAllText(Path.Combine(dir, "keep.txt"), "x");
                Assert.Throws<InvalidOperationException>(() => SessionsWorkflow.MoveSessionToTrash(dir));
                Assert.True(File.Exists(Path.Combine(dir, "keep.txt")));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void List_ReadsMetaAndReportsScenarioOrManual()
        {
            using var s = new SyntheticSession(frames: 120);
            var rows = SessionsWorkflow.List(s.Root);
            var row = Assert.Single(rows);
            Assert.Equal("ThreadScrew", row.Game);
            Assert.Equal(s.Directory, row.Directory);
            Assert.False(row.HasSnapshot);
            Assert.False(row.HasReport);

            var metaPath = Path.Combine(s.Directory, ArtifactSchema.MetaFile);
            var meta = (JsonObject)JsonNode.Parse(File.ReadAllText(metaPath))!;
            meta.Remove("scenarioId");
            File.WriteAllText(metaPath, meta.ToJsonString());
            Assert.Equal("chơi tay", Assert.Single(SessionsWorkflow.List(s.Root)).Scenario);

            meta["scenarioId"] = "level_soak";
            File.WriteAllText(metaPath, meta.ToJsonString());
            Assert.Equal("level_soak", Assert.Single(SessionsWorkflow.List(s.Root)).Scenario);
        }

        [Fact]
        public void List_FlagsSnapshotsAndMissingRoot()
        {
            using var s = new SyntheticSession(frames: 120);
            var snaps = Path.Combine(s.Directory, ArtifactSchema.SnapshotsDir);
            Directory.CreateDirectory(snaps);
            File.WriteAllBytes(Path.Combine(snaps, "a.snap"), new byte[] { 1 });
            Assert.True(Assert.Single(SessionsWorkflow.List(s.Root)).HasSnapshot);
            Assert.Empty(SessionsWorkflow.List(Path.Combine(s.Root, "nope")));
        }

        [Fact]
        public void OrderPair_OlderSessionIsBaseline()
        {
            var old = Item("old", new DateTime(2026, 1, 1));
            var neu = Item("new", new DateTime(2026, 2, 1));
            Assert.Equal(("old", "new"), SessionsWorkflow.OrderPair(neu, old));
            Assert.Equal(("old", "new"), SessionsWorkflow.OrderPair(old, neu));
        }

        [Fact]
        public async Task Gated_SerializesConcurrentExports()
        {
            int running = 0, peak = 0;
            PullWorkflow.Exporter inner = async (u, r, s, log, ct) =>
            {
                var now = Interlocked.Increment(ref running);
                peak = Math.Max(peak, now);
                await Task.Delay(40, ct);
                Interlocked.Decrement(ref running);
                return s;
            };
            var gated = PerfKit.Cli.Snapshot.SnapshotExportRunner.WithGate(inner);
            await Task.WhenAll(Enumerable.Range(0, 4).Select(i => gated("u", "r", "s" + i, null, CancellationToken.None)));
            Assert.Equal(1, peak);
        }

        [Fact]
        public void ReportWorkflow_WritesAnalysisDigestAndReport()
        {
            using var s = new SyntheticSession(frames: 300);
            var lines = new List<string>();
            var outcome = ReportWorkflow.Generate(s.Directory, new ReportOptions(), lines.Add);
            Assert.Equal(Path.Combine(s.Directory, ArtifactSchema.ReportFile), outcome.ReportPath);
            Assert.True(File.Exists(outcome.ReportPath));
            Assert.True(File.Exists(Path.Combine(s.Directory, ArtifactSchema.AnalysisFile)));
            Assert.True(File.Exists(Path.Combine(s.Directory, ArtifactSchema.DigestFile)));
            Assert.Contains(lines, l => l.StartsWith("chart events (", StringComparison.Ordinal));
            Assert.Contains("<html", File.ReadAllText(outcome.ReportPath), StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void ReportCommand_MatchesWorkflowOutputAndExitCode()
        {
            using var s = new SyntheticSession(frames: 300);
            var stdout = new StringWriter();
            var old = Console.Out;
            int code;
            try
            {
                Console.SetOut(stdout);
                code = ReportCommand.Run(CliArgs.Parse(new[] { "report", s.Directory }));
            }
            finally { Console.SetOut(old); }
            Assert.Equal(ExitCodes.Ok, code);
            Assert.Equal(Path.Combine(s.Directory, ArtifactSchema.ReportFile) + Environment.NewLine, stdout.ToString());
        }

        [Fact]
        public void ReportWorkflow_MissingSessionThrowsCliException()
        {
            var dir = Path.Combine(Path.GetTempPath(), "perfkit-none-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try { Assert.Throws<CliException>(() => ReportWorkflow.Generate(dir, new ReportOptions())); }
            finally { Directory.Delete(dir, true); }
        }
    }
}

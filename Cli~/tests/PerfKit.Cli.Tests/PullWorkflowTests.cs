using PerfKit.Cli.Device;
using PerfKit.Cli.Snapshot;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class PullWorkflowTests
    {
        const string Pkg = "p";
        const string Folder = "PerfKit";
        const string A = "ThreadScrew/1.0.1_a/20261015_101500";
        const string B = "ThreadScrew/1.0.1_a/20261015_111500";

        sealed class FakeAdb : IAdbRunner
        {
            public string? Serial => "R58N";

            /// <summary>meta.json written into each pulled session; "{}" is invalid on purpose: validator must report errors.</summary>
            public string Meta { get; init; } = "{}";

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                if (args[0] == "shell")
                {
                    var root = $"/sdcard/Android/data/{Pkg}/files/{Folder}";
                    return new Adb.Result(0, $"{root}/{A}/meta.json\n{root}/{B}/meta.json\n", "");
                }
                if (args[0] != "pull") return new Adb.Result(1, "", "unsupported");
                var remote = args[1].TrimEnd('/');
                var name = remote[(remote.LastIndexOf('/') + 1)..];
                var dir = Path.Combine(args[2], name);
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "meta.json"), Meta);
                return new Adb.Result(0, "", "");
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => new(1, "", "no run-as");
        }

        static string Temp() => Path.Combine(Path.GetTempPath(), "perfkit-wf-" + Guid.NewGuid().ToString("N")[..8]);

        [Fact]
        public void ListWithLocal_MarksSessionsPresentUnderPerfDataDir()
        {
            var dir = Temp();
            try
            {
                Directory.CreateDirectory(Path.Combine(dir, "ThreadScrew", "1.0.1_a", "20261015_101500"));
                var rows = PullWorkflow.ListWithLocal(new FakeAdb(), Pkg, Folder, dir);
                Assert.Equal(2, rows.Count);
                Assert.True(rows.Single(r => r.RelativePath == A).IsLocal);
                Assert.False(rows.Single(r => r.RelativePath == B).IsLocal);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public void PullAndValidate_LandsInGameVersionIdLayout_AndReportsIssues()
        {
            var dir = Temp();
            try
            {
                var outcome = PullWorkflow.PullAndValidate(new FakeAdb(), Pkg, Folder, dir, new[] { B }, null, CancellationToken.None);
                Assert.Single(outcome.Pull.Added);
                Assert.True(File.Exists(Path.Combine(dir, "ThreadScrew", "1.0.1_a", "20261015_111500", "meta.json")));
                var check = Assert.Single(outcome.Checks);
                Assert.False(check.IsOk);
                Assert.True(check.Errors > 0);
                Assert.Contains("lỗi", check.Summary);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        const string C = "ThreadScrew/1.0.1_a/20261015_121500";

        static void AssertPartialPullCleanedUp(Action<string, CancellationTokenSource> failAfterFirstCopy, Func<Exception, bool> expected)
        {
            var dir = Temp();
            try
            {
                var existing = Path.Combine(dir, "ThreadScrew", "1.0.1_a", "20261015_101500");
                Directory.CreateDirectory(existing);
                File.WriteAllText(Path.Combine(existing, "keep.txt"), "x");
                using var cts = new CancellationTokenSource();
                var copiedThenSeen = false;
                var ex = Record.Exception(() => PullWorkflow.PullAndValidate(new FakeAdb(), Pkg, Folder, dir,
                    new[] { A, B, C }, null, cts.Token,
                    copied =>
                    {
                        copiedThenSeen = Directory.Exists(copied); // a session really landed before the failure
                        failAfterFirstCopy(copied, cts);
                    }));
                Assert.True(copiedThenSeen);
                Assert.NotNull(ex);
                Assert.True(expected(ex!), ex!.GetType().Name);
                Assert.True(File.Exists(Path.Combine(existing, "keep.txt")));
                Assert.False(Directory.Exists(Path.Combine(dir, "ThreadScrew", "1.0.1_a", "20261015_111500")));
                Assert.False(Directory.Exists(Path.Combine(dir, "ThreadScrew", "1.0.1_a", "20261015_121500")));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public void PullAndValidate_CancelledAfterCopy_RemovesCopiedSessions_KeepsExisting() =>
            AssertPartialPullCleanedUp((_, cts) => { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); },
                e => e is OperationCanceledException);

        [Fact]
        public void PullAndValidate_IoFailureAfterCopy_RemovesCopiedSessions_KeepsExisting() =>
            AssertPartialPullCleanedUp((_, _) => throw new IOException("disk full"), e => e is IOException);

        [Fact]
        public void PullAndValidate_CliFailureAfterCopy_RemovesCopiedSessions_KeepsExisting() =>
            AssertPartialPullCleanedUp((_, _) => throw new CliException("adb timeout"), e => e is CliException);
        [Fact]
        public void PullAndValidate_WritesHostStatsFromRollingLog_OnlyForSessionRange()
        {
            var dir = Temp();
            var logDir = Temp();
            try
            {
                var start = DateTimeOffset.Parse("2026-10-15T11:15:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
                var log = new HostStatsLog(logDir);
                log.Append("R58N", new HostStatsRow(start - 10_000, 1, null, null)); // before the session
                log.Append("R58N", new HostStatsRow(start + 1_000, 37.5, 62.1, 585));
                log.Append("R58N", new HostStatsRow(start + 2_000, null, null, null));
                log.Append("R58N", new HostStatsRow(start + 70_000, 9, null, null)); // after end + 5 s
                var adb = new FakeAdb
                {
                    Meta = "{\"startTimeUtc\":\"2026-10-15T11:15:00.0000000Z\",\"endTimeUtc\":\"2026-10-15T11:16:00.0000000Z\"}",
                };
                var messages = new List<string>();

                var outcome = PullWorkflow.PullAndValidate(adb, Pkg, Folder, dir, new[] { B }, new SyncProgress(messages.Add),
                    CancellationToken.None, hostStats: new HostStatsTarget(log, "R58N"));

                var csv = Path.Combine(Assert.Single(outcome.Pull.Added), HostStatsCsv.FileName);
                Assert.Equal(new[] { HostStatsCsv.Header, $"{start + 1_000},37.5,62.1,585", $"{start + 2_000},,," }, File.ReadAllLines(csv));
                Assert.Contains(messages, m => m.Contains("host_stats.csv: 2 mẫu"));

                // Another phone's log (no rows for this session): no file.
                var other = Temp();
                try
                {
                    var o = PullWorkflow.PullAndValidate(adb, Pkg, Folder, other, new[] { B }, null, CancellationToken.None,
                        hostStats: new HostStatsTarget(log, "OTHER"));
                    Assert.False(File.Exists(Path.Combine(Assert.Single(o.Pull.Added), HostStatsCsv.FileName)));
                }
                finally { if (Directory.Exists(other)) Directory.Delete(other, true); }
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                if (Directory.Exists(logDir)) Directory.Delete(logDir, true);
            }
        }

        sealed class SyncProgress : IProgress<string>
        {
            readonly Action<string> report;
            public SyncProgress(Action<string> report) => this.report = report;
            public void Report(string value) => report(value);
        }

        [Fact]
        public void SessionCheck_NoIssues_IsOk()
        {
            var c = new SessionCheck("x", 0, 0);
            Assert.True(c.IsOk);
            Assert.Equal("OK", c.Summary);
        }

        static string MakeSnap(string sessionDir, string name, bool withFreshJson)
        {
            var snaps = Path.Combine(sessionDir, "snapshots");
            Directory.CreateDirectory(snaps);
            var snap = Path.Combine(snaps, name);
            File.WriteAllBytes(snap, new byte[] { 0xCD, 0xCD, 0xAB, 0xAE, 1, 2 });
            File.SetLastWriteTimeUtc(snap, DateTime.UtcNow.AddMinutes(-5));
            if (withFreshJson) File.WriteAllText(MemorySnapshotFile.JsonPathFor(snap), "{}");
            return snap;
        }

        [Fact]
        public async Task ExportStale_SkipsFreshJson_ContinuesAfterFailure_AndSummarises()
        {
            var dir = Temp();
            try
            {
                var fresh = MakeSnap(dir, "a.snap", true);
                var bad = MakeSnap(dir, "b.snap", false);
                var good = MakeSnap(dir, "c.snap", false);
                Assert.Equal(new[] { bad, good }, PullWorkflow.FindStaleSnapshots(new[] { dir }));

                var called = new List<string>();
                Task<string> Exporter(string u, string r, string snap, IProgress<string>? l, CancellationToken ct)
                {
                    called.Add(Path.GetFileName(snap));
                    if (snap == bad) throw new CliException("boom\nline2");
                    File.WriteAllText(MemorySnapshotFile.JsonPathFor(snap), "{}");
                    return Task.FromResult(MemorySnapshotFile.JsonPathFor(snap));
                }

                // Pass the fresh one too: it must be skipped by the IsStale re-check.
                var s = await PullWorkflow.ExportStaleAsync(new[] { fresh, bad, good }, "u", "r", Exporter, null, CancellationToken.None);
                Assert.Equal(new[] { "b.snap", "c.snap" }, called);
                Assert.Equal(1, s.Exported);
                Assert.Equal(1, s.Skipped);
                Assert.Equal("b.snap: boom", Assert.Single(s.Failures));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task ExportStale_Cancellation_Propagates()
        {
            var dir = Temp();
            try
            {
                var snap = MakeSnap(dir, "a.snap", false);
                using var cts = new CancellationTokenSource();
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    PullWorkflow.ExportStaleAsync(new[] { snap }, "u", "r", (_, _, _, _, _) => Task.FromResult(""), null, cts.Token));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }
    }
}

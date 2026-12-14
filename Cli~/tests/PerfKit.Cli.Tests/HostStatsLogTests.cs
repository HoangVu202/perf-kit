using System.Text.Json.Nodes;
using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class HostStatsLogTests
    {
        static string Temp() => Path.Combine(Path.GetTempPath(), "perfkit-host-" + Guid.NewGuid().ToString("N")[..8]);

        static long Ms(string iso) => DateTimeOffset.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

        [Fact]
        public void Format_MatchesContract()
        {
            Assert.Equal("unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz", HostStatsCsv.Header);
            Assert.Equal("1763540000123,37.5,62.1,585", HostStatsCsv.Format(new HostStatsRow(1763540000123, 37.5, 62.1, 585)));
            Assert.Equal("1763540001120,,,", HostStatsCsv.Format(new HostStatsRow(1763540001120, null, null, null)));
            Assert.Equal("1,0.0,33.33,", HostStatsCsv.Format(new HostStatsRow(1, 0, 33.3333, null)));
        }

        [Fact]
        public void TryParse_RoundTripsAndSkipsHeaderOrTruncatedLines()
        {
            Assert.True(HostStatsCsv.TryParse("1763540000123,37.5,,585\r", out var r));
            Assert.Equal(new HostStatsRow(1763540000123, 37.5, null, 585), r);
            Assert.False(HostStatsCsv.TryParse(HostStatsCsv.Header, out _));
            Assert.False(HostStatsCsv.TryParse("1763540000123,37.5", out _));
            Assert.False(HostStatsCsv.TryParse("1763540000123,x,,", out _));
        }

        [Fact]
        public void Slice_KeepsRangeInclusiveSortedWithoutDuplicates()
        {
            var rows = new[]
            {
                new HostStatsRow(30, 3, null, null), new HostStatsRow(10, 1, null, null), new HostStatsRow(20, 2, null, null),
                new HostStatsRow(20, 2, null, null), new HostStatsRow(40, 4, null, null),
            };
            var slice = HostStatsCsv.Slice(rows, 10, 30);
            Assert.Equal(new long[] { 10, 20, 30 }, slice.Select(r => r.UnixMs));
        }

        [Fact]
        public void SessionRange_UsesEndThenDurationThenNow_WithMargin()
        {
            var margin = TimeSpan.FromSeconds(5);
            var start = Ms("2026-11-19T10:00:00Z");
            var withEnd = JsonNode.Parse("{\"startTimeUtc\":\"2026-11-19T10:00:00.0000000Z\",\"endTimeUtc\":\"2026-11-19T10:01:00.0000000Z\",\"durationSeconds\":10}")!.AsObject();
            Assert.Equal((start - 5000, start + 65_000), HostStatsCsv.SessionRange(withEnd, 0, margin));

            var withDuration = JsonNode.Parse("{\"startTimeUtc\":\"2026-11-19T10:00:00Z\",\"endTimeUtc\":null,\"durationSeconds\":30.5}")!.AsObject();
            Assert.Equal((start - 5000, start + 35_500), HostStatsCsv.SessionRange(withDuration, 0, margin));

            var open = JsonNode.Parse("{\"startTimeUtc\":\"2026-11-19T10:00:00Z\"}")!.AsObject();
            Assert.Equal((start - 5000, start + 120_000 + 5000), HostStatsCsv.SessionRange(open, start + 120_000, margin));

            Assert.Null(HostStatsCsv.SessionRange(JsonNode.Parse("{}")!.AsObject(), 0, margin));
        }

        [Fact]
        public void WriteSessionFile_SlicesRollingLogAcrossDaysWithMargin()
        {
            var root = Temp();
            try
            {
                var log = new HostStatsLog(Path.Combine(root, "logs"));
                var start = Ms("2026-11-19T23:59:50Z");
                // before margin, inside margin, session (crosses midnight → two day files), after margin
                log.Append("R58N", new HostStatsRow(start - 6000, 1, null, null));
                log.Append("R58N", new HostStatsRow(start - 4000, 2, 50, 300));
                log.Append("R58N", new HostStatsRow(start + 5000, 3, null, null));
                log.Append("R58N", new HostStatsRow(start + 15000, null, null, null));
                log.Append("R58N", new HostStatsRow(start + 24000, 5, 60, 400));
                log.Append("R58N", new HostStatsRow(start + 26000, 6, null, null));
                log.Append("OTHER", new HostStatsRow(start + 1000, 99, 99, 999));
                Assert.Equal(2, Directory.GetFiles(Path.Combine(root, "logs", "R58N")).Length);

                var session = Path.Combine(root, "session");
                Directory.CreateDirectory(session);
                File.WriteAllText(Path.Combine(session, "meta.json"),
                    "{\"startTimeUtc\":\"2026-11-19T23:59:50.0000000Z\",\"endTimeUtc\":\"2026-11-20T00:00:10.0000000Z\",\"durationSeconds\":20}");

                Assert.Equal(4, log.WriteSessionFile(session, "R58N", start + 60_000));
                var lines = File.ReadAllLines(Path.Combine(session, HostStatsCsv.FileName));
                Assert.Equal(new[]
                {
                    "unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz",
                    $"{start - 4000},2.0,50.0,300",
                    $"{start + 5000},3.0,,",
                    $"{start + 15000},,,",
                    $"{start + 24000},5.0,60.0,400",
                }, lines);
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void WriteSessionFile_NoFileWhenNoRowHasAValue()
        {
            var root = Temp();
            try
            {
                var log = new HostStatsLog(Path.Combine(root, "logs"));
                var start = Ms("2026-11-19T10:00:00Z");
                log.Append("R58N", new HostStatsRow(start + 1000, null, null, null));
                var session = Path.Combine(root, "session");
                Directory.CreateDirectory(session);
                File.WriteAllText(Path.Combine(session, "meta.json"), "{\"startTimeUtc\":\"2026-11-19T10:00:00Z\",\"durationSeconds\":10}");

                Assert.Equal(0, log.WriteSessionFile(session, "R58N", start));
                Assert.Equal(0, log.WriteSessionFile(session, "UNKNOWN", start));
                Assert.False(File.Exists(Path.Combine(session, HostStatsCsv.FileName)));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        [Fact]
        public void Prune_DeletesDayFilesOlderThanRetention()
        {
            var root = Temp();
            try
            {
                var log = new HostStatsLog(root);
                var now = new DateTime(2026, 11, 19, 12, 0, 0, DateTimeKind.Utc);
                var old = log.FileFor("A", now.AddDays(-8));
                var keep = log.FileFor("A", now.AddDays(-6));
                var oldOnly = log.FileFor("B", now.AddDays(-30));
                foreach (var f in new[] { old, keep, oldOnly })
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                    File.WriteAllText(f, HostStatsCsv.Header + "\n");
                }

                Assert.Equal(2, log.Prune(now));
                Assert.False(File.Exists(old));
                Assert.True(File.Exists(keep));
                Assert.False(Directory.Exists(Path.GetDirectoryName(oldOnly)));
            }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }
    }
}

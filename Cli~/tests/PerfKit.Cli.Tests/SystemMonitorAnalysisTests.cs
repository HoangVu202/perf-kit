using System.Globalization;
using System.Text.Json;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SystemMonitorAnalysisTests
    {
        [Fact]
        public void SelfStat_CountsFieldsAfterTheLastParenthesis()
        {
            // utime 250, stime 50 (fields 14, 15); the command name contains spaces and a ')'
            const string stat = "1234 (Unity Main) x) S 1 1234 0 0 -1 4194560 100 0 0 0 250 50 0 0 20 0 30 0 1000";
            Assert.True(ProcParsers.TryParseSelfStatTicks(stat, out var ticks));
            Assert.Equal(300, ticks);
            Assert.False(ProcParsers.TryParseSelfStatTicks("garbage", out _));
        }

        [Fact]
        public void ProcStat_BusyExcludesIdleAndIowait()
        {
            const string text = "cpu  100 10 50 800 40 0 0 0 0 0\ncpu0 1 2 3 4 5 6 7\n";
            Assert.True(ProcParsers.TryParseProcStat(text, out var busy, out var total));
            Assert.Equal(1000, total);
            Assert.Equal(160, busy);
            Assert.False(ProcParsers.TryParseProcStat("intr 1 2 3", out _, out _));
        }

        [Fact]
        public void KbField_MatchesWholeKeysAtLineStart()
        {
            const string rollup = "Rss:              512000 kB\nPss:              400000 kB\nPss_Anon:   1 kB\nSwapPss:    2048 kB\n";
            Assert.Equal(400000, ProcParsers.KbField(rollup, "Pss"));
            Assert.Equal(2048, ProcParsers.KbField(rollup, "SwapPss"));
            Assert.Equal(-1, ProcParsers.KbField(rollup, "Swap"));
            Assert.Equal(-1, ProcParsers.KbField(null, "Pss"));
        }

        [Fact]
        public void CpuPercent_IsNormalisedOverAllCores()
        {
            // 200 ticks = 2 s of CPU over 1 s on 8 cores = 25 %
            Assert.Equal(25, ProcParsers.CpuPercent(200, 1, 8), 6);
        }

        /// <summary>t = 1..12: on battery drawing 400 mA (spec µA, negative while discharging) at 4.0 V; t = 13..15 charging.</summary>
        static void AppendSystem(SyntheticSession s, bool milliamps = false)
        {
            var lines = new List<string>();
            for (var i = 1; i <= 15; i++)
            {
                var charging = i > 12;
                var current = charging ? (milliamps ? -900 : 900000) : (milliamps ? 400 : -400000);
                var detail = i % 5 == 0 ? ",\"java_mb\":20,\"native_mb\":120,\"graphics_mb\":80,\"code_mb\":40,\"stack_mb\":2,\"other_mb\":10,\"system_mb\":30" : "";
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{{\"t\":{i},\"frame\":{i * 60},\"type\":\"builtin\",\"id\":\"system.sampled\",\"app_cpu_pct\":{10 + i},\"cores\":8," +
                    $"\"cpu_mhz\":\"1800,1800,1800,1800,2400,2400,,2400\",\"pss_mb\":{300 + i},\"rss_mb\":{400 + i},\"swap_mb\":5,\"vss_mb\":9000," +
                    $"\"mem_total_mb\":4000,\"mem_avail_mb\":1000{detail},\"current_ua\":{current},\"voltage_mv\":4000,\"plugged\":{(charging ? 2 : 0)},\"battery_pct\":{90 - i / 5}}}"));
            }
            File.AppendAllLines(Path.Combine(s.Directory, ArtifactSchema.EventsFile), lines);
        }

        [Theory]
        [InlineData(false, "µA")]
        [InlineData(true, "mA")]
        public void SummarisesCpuMemoryAndPowerOnBatteryOnly(bool milliamps, string unit)
        {
            using var s = new SyntheticSession();
            AppendSystem(s, milliamps);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var sys = r.System!;
            Assert.Equal(15, sys.Samples);
            Assert.Equal(8, sys.Cores);
            Assert.Equal(18, sys.AppCpuAvg);
            Assert.Equal(25, sys.AppCpuMax);
            Assert.Null(sys.TotalCpuAvg);
            Assert.Equal(315, sys.PssPeakMB);
            Assert.Equal(301, sys.PssStartMB);
            Assert.Equal(75, sys.RamUsedPeakPct);
            Assert.Equal(unit, sys.CurrentUnit);
            Assert.Equal(1600, sys.PowerAvgMW);  // 400 mA × 4.0 V, charging samples left out
            Assert.Equal(400, sys.CurrentAvgMA);
            Assert.Equal(4, sys.VoltageAvgV);
            Assert.Equal(12, sys.Points.Count(p => p.PowerMW != null));
            Assert.Equal(2, sys.ChargingSeconds); // samples 13 and 14 each stand for the second until the next one
            Assert.Equal(1600.0 * 12 / 3600, sys.EnergyMWh!.Value, 3); // samples 1..12 each stand for 1 s on battery
            Assert.True(sys.Points.Last().CurrentMA < 0); // charging shows as negative draw
            Assert.Equal(new int?[] { 1800, 1800, 1800, 1800, 2400, 2400, null, 2400 }, sys.Points[0].CpuMhz);
            Assert.Equal(120, sys.Points.Single(p => p.Time == 5).NativeMB);
        }

        [Fact]
        public void HostStatsGiveTotalCpuGpuClockAndStandInForGpubusy()
        {
            using var s = new SyntheticSession();
            AppendSystem(s);
            var lag = Analyzer.GpuBusyLagSeconds;
            File.WriteAllLines(Path.Combine(s.Directory, HostStatsSample.FileName), new[]
            {
                "unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz",
                $"{SyntheticSession.UnixMsAt(-5 + lag)},99,99,900", // before the session: dropped
                $"{SyntheticSession.UnixMsAt(2 + lag)},40,60,585",
                $"{SyntheticSession.UnixMsAt(3 + lag)},50,,",
                $"{SyntheticSession.UnixMsAt(4 + lag)},,80,700",
            });
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            Assert.Equal(3, r.System!.Host.Count);
            Assert.Equal(45, r.System.TotalCpuAvg);
            Assert.Equal("adb", r.System.TotalCpuSource);
            Assert.Equal(700, r.System.GpuMhzMax);
            Assert.Equal(70, r.GpuBusy!.Avg); // gpu_busy_pct column used as gpubusy.csv
            Assert.Equal(2, r.GpuBusy.Samples);
        }

        [Fact]
        public void ReportGroupsChartsIntoTabsAndExplainsThem()
        {
            using var s = new SyntheticSession();
            AppendSystem(s);
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            var html = HtmlReport.Build(r, data.Frames, null, null);

            foreach (var chart in new[] { "fps", "cpu", "memory", "power" })
                Assert.Contains($"data-chart=\"{chart}\"", html);
            foreach (var gone in new[] { "frames", "managed", "system", "alloc", "battery", "headroom", "tris", "loops-managed" })
                Assert.DoesNotContain($"data-chart=\"{gone}\"", html);
            Assert.Contains("class=\"tile-hint\"", html);
            Assert.Contains("App CPU TB", html); // labels are HTML-encoded, so check an ASCII one

            var start = html.IndexOf("id=\"perf-data\">", StringComparison.Ordinal);
            using var doc = JsonDocument.Parse(html[(start + 15)..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
            Assert.Equal(15, doc.RootElement.GetProperty("sys").GetArrayLength());
            Assert.Equal(15, doc.RootElement.GetProperty("cpuMhz").GetArrayLength());

            var digest = DigestWriter.Build(r);
            Assert.Contains("App CPU TB / p95 / max %", digest);
            Assert.Contains("Công suất TB / p95 / max mW (lúc dùng pin) | 1600", digest);
        }

        [Fact]
        public void NoSamplesMeansNoSystemSection()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            Assert.Null(r.System);
            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("data-chart=\"power\"", html); // always shown; its tabs say "không có" with the reason
            // the tile stays, marked "chưa đo được" with how to measure it
            Assert.Contains("<div class=\"tile na\"><div class=\"tile-label\">App CPU TB</div>", html);
        }
    }
}

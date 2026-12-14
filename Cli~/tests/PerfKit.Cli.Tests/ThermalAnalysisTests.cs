using System.Globalization;
using System.Text.Json;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ThermalAnalysisTests
    {
        /// <summary>One sample every 5 s: battery 30 → 41 °C, status none → moderate at 40 s → severe at 50 s.</summary>
        static void AppendThermal(SyntheticSession s, bool withStatus = true)
        {
            var lines = new List<string>();
            for (var i = 0; i <= 12; i++)
            {
                var t = i * 5.0;
                var status = t >= 50 ? 3 : t >= 40 ? 2 : t >= 20 ? 1 : 0;
                var statusJson = withStatus ? status.ToString(CultureInfo.InvariantCulture) : "null";
                lines.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{{\"t\":{t},\"frame\":{i},\"type\":\"builtin\",\"id\":\"thermal.sampled\",\"battery_c\":{30 + i * 0.9:0.0},\"status\":{statusJson},\"headroom\":{0.5 + i * 0.05:0.00}}}"));
            }
            File.AppendAllLines(Path.Combine(s.Directory, ArtifactSchema.EventsFile), lines);
        }

        [Fact]
        public void SummarisesHeatAndThrottling()
        {
            using var s = new SyntheticSession();
            AppendThermal(s);
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            var th = r.Thermal!;
            Assert.Equal(13, th.Samples);
            Assert.Equal(30, th.BatteryStartC);
            Assert.Equal(40.8, th.BatteryEndC);
            Assert.Equal(40.8, th.BatteryMaxC);
            Assert.Equal(10.8, th.BatteryRiseC);
            Assert.Equal(108, th.BatteryRiseCPer10Min!.Value, 0); // 0.9 °C every 5 s = 0.18 °C/s
            Assert.Equal(3, th.MaxStatus);
            Assert.Equal("severe", th.MaxStatusName);
            Assert.Equal(40, th.FirstThrottledAt);
            Assert.Equal(20, th.SecondsThrottled); // samples at 40, 45, 50, 55 each stand for 5 s; the last (60) for 0
            Assert.Equal(1.1, th.HeadroomMax);
            Assert.Contains(r.Issues, i => i.Kind == "thermal" && i.Severity == "high");
        }

        [Fact]
        public void BudgetChecksThermalMetrics()
        {
            using var s = new SyntheticSession();
            AppendThermal(s);
            var budget = Budget.Load(s.WriteBudget("{ \"schemaVersion\": 1, \"global\": { \"maxBatteryTempC\": 42, \"maxThermalStatus\": 2 } }"));
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), budget);

            Assert.Equal(CheckStatus.Pass, r.Budget!.Checks.Single(c => c.Metric == "maxBatteryTempC").Status);
            Assert.Equal(CheckStatus.Fail, r.Budget.Checks.Single(c => c.Metric == "maxThermalStatus").Status);
        }

        [Fact]
        public void WithoutSamplesThereIsNoThermalSectionAndBudgetSkips()
        {
            using var s = new SyntheticSession();
            var budget = Budget.Load(s.WriteBudget("{ \"schemaVersion\": 1, \"global\": { \"maxBatteryTempC\": 42 } }"));
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, budget);

            Assert.Null(r.Thermal);
            Assert.Equal(CheckStatus.Skipped, r.Budget!.Checks.Single().Status);
            Assert.Contains("thermal.sampled", HtmlReport.Build(r, data.Frames, null, null)); // the chart stays and explains why it is empty
        }

        [Fact]
        public void OldAndroidWithoutStatusStillGetsBatteryChart()
        {
            using var s = new SyntheticSession();
            AppendThermal(s, withStatus: false);
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            Assert.Null(r.Thermal!.MaxStatus);
            Assert.Null(r.Thermal.SecondsThrottled);
            Assert.DoesNotContain(r.Issues, i => i.Kind == "thermal" && i.Severity == "high");

            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("data-chart=\"thermal\"", html);
            var start = html.IndexOf("id=\"perf-data\">", StringComparison.Ordinal);
            using var doc = JsonDocument.Parse(html[(start + 15)..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
            Assert.Equal(13, doc.RootElement.GetProperty("thermal").GetArrayLength());

            var digest = DigestWriter.Build(r);
            Assert.Contains("Nhiệt độ pin đầu → cuối (đỉnh) °C | 30.0 → 40.8 (40.8)", digest);
        }
    }
}

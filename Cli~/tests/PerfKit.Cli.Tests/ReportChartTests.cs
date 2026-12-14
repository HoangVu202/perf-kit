using System.Text.Json;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ReportChartTests
    {
        [Fact]
        public void ReportWithoutComparison_HasNoComparisonSection()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.DoesNotContain("So sánh trước / sau", html);
            Assert.DoesNotContain("class=\"banner", html);
        }

        [Fact]
        public void RenderCountersGetMinAvgP95MaxAndMissingOnesStayNull()
        {
            using var s = new SyntheticSession();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);

            Assert.NotNull(r.Render!.DrawCalls);
            Assert.Equal(80, r.Render.DrawCalls!.Min);
            Assert.Equal(80, r.Render.DrawCalls.Max);
            Assert.Equal(60, r.Render.Batches!.P95);
            Assert.Equal(50000, r.Render.Triangles!.Avg);
            Assert.Null(r.Render.SetPassCalls); // -1 on every frame: not measured, not "0"
            Assert.Null(r.Render.Vertices);
            Assert.All(r.Timeline, p => Assert.Equal(80, p.DrawCalls));
        }

        [Fact]
        public void CpuBreakdownStacksWorkThenOtherThenWait()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);

            var cpu = r.Cpu!;
            // ui/physics/anim/loading were recorded as 0: present, in stacking order; gc is reported apart
            Assert.Equal(new[] { "scripts", "render", "ui", "physics", "anim", "loading", "other", "wait" }, cpu.Categories.Select(c => c.Id));
            Assert.Equal("gc", cpu.Gc!.Id);
            Assert.InRange(cpu.Categories.Single(c => c.Id == "scripts").SharePercent, 49.9, 50.1); // 0.3 dt of a 0.6 dt main thread
            Assert.Equal(cpu.MainThreadAvgMs, cpu.Categories.Sum(c => c.AvgMs), 1);
            Assert.InRange(cpu.Categories.Single(c => c.Id == "other").SharePercent, 8, 9); // 0.05 / 0.6

            var point = r.Timeline.First(p => p.CpuMs != null);
            Assert.Equal(cpu.Categories.Count, point.CpuMs!.Length);

            // the 120 ms hitch: scripts 36 ms, render 24 ms
            Assert.Equal(new[] { "scripts", "render" }, r.TopHitches[0].Cpu.Select(m => m.Name));
            Assert.Equal(36, r.TopHitches[0].Cpu[0].Ms, 1);

            var html = HtmlReport.Build(r, data.Frames, null, null);
            Assert.Contains("data-chart=\"cpu\"", html);
            Assert.DoesNotContain("Main thread theo hạng mục", html); // table removed; the CPU chart stays
        }

        [Fact]
        public void ReleaseBuildHasNoCpuBreakdownAndOldSessionsStillLoad()
        {
            using var release = new SyntheticSession(developmentBuild: false);
            Assert.Null(Analyzer.Analyze(SessionData.Load(release.Directory), null).Cpu);

            // a session written before the cpu_* columns existed
            using var old = new SyntheticSession();
            var path = Path.Combine(old.Directory, Bravestars.Perf.ArtifactSchema.FramesFile);
            var lines = File.ReadAllLines(path).Select(l => string.Join(',', l.Split(',').Take(19)));
            File.WriteAllLines(path, lines);
            var r = Analyzer.Analyze(SessionData.Load(old.Directory), null);
            Assert.Null(r.Cpu);
            Assert.Equal(3600, r.Frames.Total);
        }

        [Fact]
        public void MissingNumbersExplainWhyAndHowToMeasure()
        {
            using var release = new SyntheticSession(developmentBuild: false);
            var data = SessionData.Load(release.Directory);
            var html = HtmlReport.Build(Analyzer.Analyze(data, null), data.Frames, null, null);

            // no adb host stats in the synthetic session: the tiles stay and open the reason plus how to measure it
            Assert.Contains("<div class=\"tile na\"><div class=\"tile-label\">GPU bận TB</div>", html);
            Assert.Contains("<div class=\"tile na\"><div class=\"tile-label\">App CPU TB</div>", html);
            Assert.Contains("<b>Vì sao:</b>", html);
            Assert.Contains("<b>Cách đo:</b>", html);
            // removed sections
            foreach (var gone in new[] { "Render (mỗi frame)", "Số liệu chi tiết", "id=\"sec-steps\"", "id=\"sec-stability\"" })
                Assert.DoesNotContain(gone, html);
        }

        [Fact]
        public void SelectKeepsOnlyConfiguredEventsWithReadableLabels()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);

            var events = ChartEvents.Select(data.Events, ChartEvents.Default);

            Assert.Equal(2, events.Count);
            Assert.Contains(events, e => e.Id == "mark" && e.Label == "boss");
            Assert.Contains(events, e => e.Id == "scene.loaded" && e.Label == "scene.loaded · Gameplay");
            Assert.DoesNotContain(events, e => e.Id == "hitch.detected");
            Assert.Empty(ChartEvents.Select(data.Events, Array.Empty<string>()));
        }

        [Fact]
        public void WildcardMatchesByPrefixOnly()
        {
            var ids = new[] { "level.*", "mark" };
            Assert.Equal("level.*", ChartEvents.MatchingEntry("level.started", ids));
            Assert.Equal("mark", ChartEvents.MatchingEntry("mark", ids));
            Assert.Null(ChartEvents.MatchingEntry("levelup", ids));
            Assert.Null(ChartEvents.MatchingEntry("marker", ids));
        }

        [Fact]
        public void ResolvePrefersCliThenConfigNextToBudgetThenDefault()
        {
            using var s = new SyntheticSession();
            var budgetPath = s.WriteBudget("{ \"schemaVersion\": 1 }");
            var configPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(budgetPath))!, ChartEvents.ConfigFileName);

            Assert.Equal(new[] { "a", "b.*" }, ChartEvents.Resolve(" a, b.* ", null, budgetPath).Ids);

            File.WriteAllText(configPath, "{ \"chartEvents\": [\"level.started\", \" \"] }");
            var (ids, source) = ChartEvents.Resolve(null, null, budgetPath);
            Assert.Equal(new[] { "level.started" }, ids);
            Assert.Equal(Path.GetFullPath(configPath), source);

            File.Delete(configPath);
            Assert.Throws<CliException>(() => ChartEvents.Resolve(null, configPath, budgetPath));
        }

        [Fact]
        public void HtmlReportEmbedsMarkersWithCategoriesInConfigOrder()
        {
            using var s = new SyntheticSession();
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            var ids = new[] { "level.started", "scene.loaded", "mark" };
            var html = HtmlReport.Build(r, data.Frames, null, null, ChartEvents.Select(data.Events, ids), ids);

            var start = html.IndexOf("id=\"perf-data\">", StringComparison.Ordinal);
            var json = html[(start + 15)..html.IndexOf("</script>", start, StringComparison.Ordinal)];
            using var doc = JsonDocument.Parse(json);

            // level.started never happened, so it takes no colour slot
            var cats = doc.RootElement.GetProperty("eventCategories").EnumerateArray().Select(e => e.GetString()).ToArray();
            Assert.Equal(new[] { "scene.loaded", "mark" }, cats);
            var markers = doc.RootElement.GetProperty("events").EnumerateArray().ToArray();
            Assert.Equal(2, markers.Length);
            Assert.Contains(markers, m => m[1].GetInt32() == 1 && m[2].GetString() == "boss");
            Assert.Contains("id=\"event-legend\"", html);
            Assert.Contains("data-chart=\"render\"", html);
        }
    }
}

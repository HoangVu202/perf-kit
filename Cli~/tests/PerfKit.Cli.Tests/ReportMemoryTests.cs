using System.Text.Json;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ReportMemoryTests
    {
        static readonly JsonSerializerOptions Opt = new() { IncludeFields = true };

        static string Html(SyntheticSession s, string? repo = null)
        {
            var data = SessionData.Load(s.Directory);
            var r = Analyzer.Analyze(data, null);
            return HtmlReport.Build(r, data.Frames, null, MemoryReportData.Build(s.Directory, repo));
        }

        static MemorySnapshotExport Export(params NativeObjectEntry[] objs) => new()
        {
            schemaVersion = MemorySnapshotExport.CurrentSchemaVersion,
            totals = new MemoryTotals { nativeBytes = 10 << 20, managedBytes = -1, graphicsBytes = 5 << 20, untrackedBytes = 0, totalCommittedBytes = 20 << 20 },
            nativeObjects = objs.ToList(),
            warnings = new List<string> { "probe-warning" },
        };

        static NativeObjectEntry Obj(string type, string name, long bytes, int id) => new() { type = type, name = name, bytes = bytes, instanceId = id };

        static void WriteSnap(SyntheticSession s, string name, MemorySnapshotExport? export)
        {
            var dir = Path.Combine(s.Directory, "snapshots");
            Directory.CreateDirectory(dir);
            var snap = Path.Combine(dir, name + ".snap");
            File.WriteAllBytes(snap, new byte[] { 0xCD, 0xCD, 0xAB, 0xAE, 1, 2 });
            if (export == null) return;
            var json = Path.Combine(dir, name + ".memory.json");
            File.WriteAllText(json, JsonSerializer.Serialize(export, Opt));
            File.SetLastWriteTimeUtc(json, File.GetLastWriteTimeUtc(snap).AddSeconds(5));
        }

        [Fact]
        public void Report_NoSnap_NoMemorySection()
        {
            using var s = new SyntheticSession();
            Assert.Null(MemoryReportData.Build(s.Directory, null));
            Assert.Contains(System.Net.WebUtility.HtmlEncode("Phiên này không chụp memory snapshot nào."), Html(s)); // explains why instead of hiding
        }

        [Fact]
        public void Report_TagsPerfKitOwnObjects()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_a", Export(Obj("RenderTexture", "PerfKitScreen", 9 << 20, 1), Obj("Texture2D", "hero", 8 << 20, 2), Obj("Mesh", "PerfKit<b>", 1000, 3), Obj("Mesh", "PerfKit<b>", 1000, 4)));
            var html = Html(s);
            Assert.Contains("PerfKitScreen <span class=\"muted\">(PerfKit)</span>", html);
            Assert.DoesNotContain("hero <span class=\"muted\">(PerfKit)</span>", html);
            Assert.Contains("hero", html);
            Assert.Contains("PerfKit&lt;b&gt; <span class=\"muted\">(PerfKit)</span>", html);
            Assert.DoesNotContain("PerfKit<b>", html);
        }

        [Fact]
        public void Report_Totals_ResidentFirst_AllocatedRenamed()
        {
            using var s = new SyntheticSession();
            var e = Export(Obj("Texture2D", "hero", 8 << 20, 2));
            e.totals.residentBytes = 300L << 20;
            e.totals.nativeResidentBytes = 4 << 20;
            WriteSnap(s, "01_a", e);
            WriteSnap(s, "02_b", Export(Obj("Texture2D", "hero", 8 << 20, 2))); // resident unknown
            var html = Html(s);
            string Chart(string label) => "<span class=\"mc-label\">" + System.Net.WebUtility.HtmlEncode(label) + "</span>";
            var resident = html.IndexOf(Chart("Resident (trên máy)"), StringComparison.Ordinal);
            var allocated = html.IndexOf(Chart("Allocated (ảo)"), StringComparison.Ordinal);
            var native = html.IndexOf(Chart("Native"), StringComparison.Ordinal);
            Assert.True(resident > 0 && resident < allocated && allocated < native);
            Assert.DoesNotContain("Tổng committed", html);
            Assert.Contains(">300.0 MB</text>", html);                     // first capture's bar
            Assert.Contains("<span class=\"mc-val\">không rõ</span>", html); // last capture's resident unknown
            Assert.Contains("Android Runtime (dalvik)", html);
        }

        static string CompareMemorySection(SyntheticSession baseline, SyntheticSession current)
        {
            var outcome = ReportWorkflow.Generate(current.Directory, new ReportOptions { ComparePath = baseline.Directory, RepoMap = new Dictionary<string, string>() });
            var html = File.ReadAllText(outcome.ReportPath);
            var start = html.IndexOf("<h3>Memory (snapshot cuối mỗi bên)</h3>", StringComparison.Ordinal);
            Assert.True(start > 0, "compare section has no memory diff");
            return html[start..html.IndexOf("</section>", start, StringComparison.Ordinal)];
        }

        static MemorySnapshotExport WithResident(long resident, params NativeObjectEntry[] objs)
        {
            var e = Export(objs);
            e.totals.residentBytes = resident;
            return e;
        }

        [Fact]
        public void ReportCompare_IncludesMemoryDiff_SameDataAsComparePage()
        {
            using var a = new SyntheticSession(model: "SM-A055F");
            using var b = new SyntheticSession(model: "SM-A055F");
            WriteSnap(a, "01_a", WithResident(100L << 20, Obj("Texture2D", "hero", 1 << 20, 1)));
            WriteSnap(b, "01_a", WithResident(150L << 20, Obj("Texture2D", "hero", 3 << 20, 1), Obj("Mesh", "newmesh", 2 << 20, 2)));
            var section = CompareMemorySection(a, b);

            var expected = PerfKit.Cli.Compare.ComparePageData.Memory(a.Directory, b.Directory);
            Assert.Equal(2, expected.Total);
            Assert.Contains("<td>Resident (trên máy)</td><td class=\"num\">100.0 MB</td><td class=\"num\">150.0 MB</td><td class=\"num worse\">", section);
            Assert.Contains("+50.0 MB", section);
            Assert.True(section.IndexOf("Resident (trên máy)", StringComparison.Ordinal) < section.IndexOf("Allocated (ảo)", StringComparison.Ordinal));
            Assert.Contains("newmesh", section);
            Assert.Contains("hero", section);
        }

        [Fact]
        public void ReportCompare_Blocked_MemoryDiffHasNoColour()
        {
            using var a = new SyntheticSession(model: "SM-A055F");
            using var b = new SyntheticSession(model: "Pixel 8");
            WriteSnap(a, "01_a", WithResident(100L << 20, Obj("Texture2D", "hero", 1 << 20, 1)));
            WriteSnap(b, "01_a", WithResident(150L << 20, Obj("Texture2D", "hero", 3 << 20, 1)));
            var section = CompareMemorySection(a, b);
            Assert.Contains("+50.0 MB", section);
            Assert.DoesNotContain("num worse", section);
            Assert.DoesNotContain("num better", section);
        }

        [Fact]
        public void ReportCompare_NoExports_ShowsUnavailable()
        {
            using var a = new SyntheticSession();
            using var b = new SyntheticSession();
            Assert.Contains(System.Net.WebUtility.HtmlEncode(PerfKit.Cli.Compare.MemoryCompare.Unavailable), CompareMemorySection(a, b));
        }

        [Fact]
        public void Report_V1Export_IsStale_ShowsExportHint()
        {
            using var s = new SyntheticSession();
            var v1 = Export(Obj("Texture2D", "hero", 8 << 20, 2));
            v1.schemaVersion = 1;
            WriteSnap(s, "01_old", v1);
            var data = MemoryReportData.Build(s.Directory, null)!;
            Assert.Empty(data.Snapshots);
            Assert.Equal(new[] { "01_old.snap" }, data.MissingExports);
            Assert.Contains(System.Net.WebUtility.HtmlEncode("Có file .snap nhưng chưa xuất ra số liệu (01_old.snap)"), Html(s));
        }

        [Fact]
        public void Report_MissingExport_ShowsHint()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_a", null);
            var html = Html(s);
            Assert.Contains("id=\"sec-memory\"", html);
            Assert.Contains(System.Net.WebUtility.HtmlEncode("chưa xuất ra số liệu"), html);
            Assert.Contains("01_a.snap", html);
        }

        [Fact]
        public void Report_MemorySection_UsesTopNOnly()
        {
            using var s = new SyntheticSession();
            var objs = Enumerable.Range(0, 30).Select(i => Obj("Texture2D", $"tex_{i:00}", 1000 + i, i + 1)).ToArray();
            WriteSnap(s, "01_a", Export(objs));
            var html = Html(s);
            Assert.Contains("tex_29", html);
            Assert.Contains("tex_10", html);
            Assert.DoesNotContain("tex_09", html);
            Assert.Contains("không rõ", html);   // managed = -1
            Assert.Contains("probe-warning", html);
            Assert.DoesNotContain("Tăng từ lần chụp đầu", html); // single snapshot: no diff
        }

        [Fact]
        public void Report_TwoSnapshots_ShowsDiffAndLeaks()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_a", Export(Obj("Texture2D", "a", 100, 1)));
            WriteSnap(s, "02_b", Export(Obj("Texture2D", "a", 100, 1), Obj("Texture2D", "newtex", 5000, 2)));
            var html = Html(s);
            Assert.Contains("Tăng từ lần chụp đầu", html);
            Assert.Contains("newtex", html);
        }

        [Fact]
        public void Report_Findings_TagsUncertainAndThirdParty()
        {
            using var s = new SyntheticSession();
            var objs = new[]
            {
                Obj("Texture2D", "dupTex", 1 << 20, 1), Obj("Texture2D", "dupTex", 1 << 20, 2),
            };
            WriteSnap(s, "01_a", Export(objs));
            var repo = Path.Combine(s.Root, "repo");
            Directory.CreateDirectory(Path.Combine(repo, "Assets", "Plugin"));
            File.WriteAllText(Path.Combine(repo, "Assets", "Plugin", "dupTex.png"), "x");
            File.WriteAllText(Path.Combine(repo, "Assets", "Plugin", "dupTex.png.meta"), "guid: 1\n");
            var withRepo = Html(s, repo);
            Assert.Contains("SDK", withRepo);
            Assert.Contains("Assets/Plugin/dupTex.png", withRepo);
            var noRepo = Html(s);
            Assert.Contains("class=\"conf maybe\"", noRepo); // no repo: cannot tell which asset file, so only suspected
            Assert.Contains("class=\"conf sure\"", withRepo); // one texture file loaded twice
            Assert.Contains("dupTex", noRepo);
        }

        [Fact]
        public void Report_CorruptExport_DegradesAndKeepsOthers()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_bad", Export());
            File.WriteAllText(Path.Combine(s.Directory, "snapshots", "01_bad.memory.json"), "{ not json");
            File.SetLastWriteTimeUtc(Path.Combine(s.Directory, "snapshots", "01_bad.memory.json"), DateTime.UtcNow.AddMinutes(1));
            WriteSnap(s, "02_ok", Export(Obj("Texture2D", "goodtex", 5000, 1)));
            var html = Html(s);
            Assert.Contains("goodtex", html);
            Assert.Contains("01_bad.memory.json", html);
            Assert.Contains(MemoryReportData.Build(s.Directory, null)!.Warnings, w => w.StartsWith("Không đọc được"));
        }

        [Fact]
        public void Report_WrongSchema_DegradesAndKeepsOthers()
        {
            using var s = new SyntheticSession();
            var bad = Export(); bad.schemaVersion = 99;
            WriteSnap(s, "01_old", bad);
            WriteSnap(s, "02_ok", Export(Obj("Texture2D", "goodtex", 5000, 1)));
            var data = MemoryReportData.Build(s.Directory, null)!;
            Assert.Single(data.Snapshots);
            Assert.Contains(data.Warnings, w => w.Contains("01_old.memory.json") && w.StartsWith("Không đọc được"));
            Assert.Contains("goodtex", Html(s));
        }

        [Fact]
        public void Series_SumsSameNameAndAlignsSnapshots()
        {
            var a = Export(Obj("Texture2D", "hero", 100, 1), Obj("Texture2D", "hero", 100, 2), Obj("Mesh", "m", 50, 3));
            var b = Export(Obj("Texture2D", "hero", 100, 1), Obj("Texture2D", "late", 900, 4));
            var series = PerfKit.Cli.Snapshot.MemoryAnalysis.Series(new[] { a, b });

            Assert.Equal(new[] { "Texture2D", "Mesh" }, series.Select(t => t.Type)); // last snapshot size first
            var tex = series[0];
            Assert.Equal(new long[] { 200, 1000 }, tex.Bytes);
            Assert.Equal(new[] { "late", "hero" }, tex.Items.Select(i => i.Name)); // largest in any snapshot first
            Assert.Equal(new long[] { 0, 900 }, tex.Items[0].Bytes);
            Assert.Equal(new long[] { 200, 100 }, tex.Items[1].Bytes);
            Assert.Equal(new[] { 2, 1 }, tex.Items[1].Counts);
            Assert.Equal(new long[] { 50, 0 }, series[1].Items[0].Bytes);
        }

        [Fact]
        public void Series_KeepsTopNPerType()
        {
            var objs = Enumerable.Range(0, 30).Select(i => Obj("Texture2D", $"tex_{i:00}", 1000 + i, i + 1)).ToArray();
            var items = PerfKit.Cli.Snapshot.MemoryAnalysis.Series(new[] { Export(objs) })[0].Items;
            Assert.Equal(PerfKit.Cli.Snapshot.MemoryAnalysis.TopN, items.Count);
            Assert.Equal("tex_29", items[0].Name);
        }

        [Fact]
        public void Report_ObjectBars_OneBarPerSnapshotInScrollArea()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_a", Export(Obj("Texture2D", "hero", 1 << 20, 1)));
            WriteSnap(s, "02_b", Export(Obj("Texture2D", "hero", 2 << 20, 1)));
            WriteSnap(s, "03_c", Export(Obj("Texture2D", "hero", 4 << 20, 1)));
            var html = Html(s);
            var start = html.IndexOf("<div class=\"memscroll\"", StringComparison.Ordinal);
            Assert.True(start > 0);
            var item = html[html.IndexOf("<div class=\"mitem\">", start, StringComparison.Ordinal)..];
            item = item[..item.IndexOf("</div></div>", StringComparison.Ordinal)];
            Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(item, "class=\"mbar-line\"").Count);
            Assert.Contains("width:25%", item);
            Assert.Contains("width:50%", item);
            Assert.Contains("width:100%", item);
            Assert.Contains("03_c|4.0 MB|1 bản", item);
            Assert.True(item.IndexOf("width:25%", StringComparison.Ordinal) < item.IndexOf("width:100%", StringComparison.Ordinal)); // capture order

            // each type is a dropdown whose header gives the last size and the change since the first capture
            Assert.Contains("<details class=\"mtype\"><summary class=\"mtype-head\"><strong>Texture2D</strong><span class=\"mtype-size\">4.0 MB</span>", html);
            Assert.Contains("+3.0 MB so với lần đầu", html);
        }

        [Fact]
        public void Report_MemoryCharts_OneChartPerTotalOneBarPerSnapshot()
        {
            using var s = new SyntheticSession();
            var a = Export(Obj("Texture2D", "hero", 1 << 20, 1));
            a.totals.residentBytes = 100L << 20;
            var b = Export(Obj("Texture2D", "hero", 1 << 20, 1));
            b.totals.residentBytes = 160L << 20;
            WriteSnap(s, "01_a", a);
            WriteSnap(s, "02_b", b);
            var html = Html(s);

            var start = html.IndexOf("<div class=\"memcharts\">", StringComparison.Ordinal);
            Assert.True(start > 0);
            var charts = html[start..html.IndexOf("<h3>Vấn đề</h3>", start, StringComparison.Ordinal)];
            foreach (var label in new[] { "Resident", "Allocated", "Native", "Managed", "Graphics", "Untracked" })
                Assert.Contains(label, charts);
            Assert.Equal(6, System.Text.RegularExpressions.Regex.Matches(charts, "<svg ").Count);

            var resident = charts[charts.IndexOf("memchart main", StringComparison.Ordinal)..];
            resident = resident[..resident.IndexOf("</svg>", StringComparison.Ordinal)];
            Assert.Contains("160.0 MB", resident);                       // last capture
            Assert.Contains("mc-delta up\">+60.0 MB", resident);         // first → last, red when growing
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(resident, "class=\"mc-bar\"").Count);

            // the memory section sits right below the charts section; the problem table follows the memory charts
            Assert.True(html.IndexOf("id=\"sec-charts\"", StringComparison.Ordinal) < html.IndexOf("id=\"sec-memory\"", StringComparison.Ordinal));
            Assert.Contains(System.Net.WebUtility.HtmlEncode("Rò rỉ (leak)"), html);
            Assert.Contains(System.Net.WebUtility.HtmlEncode("Trùng lặp (duplicate)"), html);
            Assert.Contains(System.Net.WebUtility.HtmlEncode("Quá lớn (oversize)"), html);
        }

        [Fact]
        public void Report_SectionsCollapsibleWithTableOfContents()
        {
            using var s = new SyntheticSession();
            WriteSnap(s, "01_a", Export(Obj("Texture2D", "hero", 1 << 20, 1)));
            var html = Html(s);
            Assert.Contains("<details class=\"sec\" id=\"sec-memory\" open><summary><h2>Memory</h2></summary>", html);
            Assert.Contains("<details class=\"sec\" id=\"sec-issues\" open>", html);
            Assert.Contains("<details class=\"sec\" id=\"sec-charts\"><summary>", html);
            var nav = html[html.IndexOf("<nav class=\"toc\"", StringComparison.Ordinal)..html.IndexOf("</nav>", StringComparison.Ordinal)];
            Assert.Contains("href=\"#top\"", nav);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(html, "<details class=\"sec\" id=\"(sec-[a-z]+)\""))
                Assert.Contains("href=\"#" + m.Groups[1].Value + "\"", nav);
            Assert.True(html.IndexOf("class=\"tiles\"", StringComparison.Ordinal) < html.IndexOf("<details class=\"sec\"", StringComparison.Ordinal)); // summary stays open
        }

        static string FakeProject(string root, string productName)
        {
            var dir = Path.Combine(root, "game repo");
            Directory.CreateDirectory(Path.Combine(dir, "ProjectSettings"));
            File.WriteAllText(Path.Combine(dir, "ProjectSettings", "ProjectSettings.asset"),
                "PlayerSettings:\n  companyName: B\n  productName: " + productName + "\n");
            return dir;
        }

        static void WriteMeta(SyntheticSession s, string gameId, string? projectPath, string productName)
        {
            var meta = new System.Text.Json.Nodes.JsonObject { ["gameId"] = gameId, ["productName"] = productName, ["projectPath"] = projectPath };
            File.WriteAllText(Path.Combine(s.Directory, "meta.json"), meta.ToJsonString());
        }

        [Fact]
        public void RepoForSession_UsesBuildProjectWhenNotMapped()
        {
            using var s = new SyntheticSession();
            var repo = FakeProject(s.Root, "Yarn Fever!");
            WriteMeta(s, "Yarn_Fever_", repo, "Yarn Fever!");
            var empty = new Dictionary<string, string>();
            Assert.Equal(Path.GetFullPath(repo), PerfKit.Cli.Snapshot.GameRepos.RepoForSession(s.Directory, empty));

            // the user's mapping wins
            Assert.Equal("/mapped", PerfKit.Cli.Snapshot.GameRepos.RepoForSession(s.Directory, new Dictionary<string, string> { ["Yarn_Fever_"] = "/mapped" }));
        }

        [Fact]
        public void RepoForSession_IgnoresMissingOrOtherProject()
        {
            using var s = new SyntheticSession();
            var empty = new Dictionary<string, string>();
            WriteMeta(s, "Yarn_Fever_", Path.Combine(s.Root, "not-here"), "Yarn Fever!");
            Assert.Null(PerfKit.Cli.Snapshot.GameRepos.RepoForSession(s.Directory, empty)); // built on another machine

            var other = FakeProject(s.Root, "Other Game");
            WriteMeta(s, "Yarn_Fever_", other, "Yarn Fever!");
            Assert.Null(PerfKit.Cli.Snapshot.GameRepos.RepoForSession(s.Directory, empty)); // folder holds a different game

            WriteMeta(s, "Yarn_Fever_", null, "Yarn Fever!");
            Assert.Null(PerfKit.Cli.Snapshot.GameRepos.RepoForSession(s.Directory, empty)); // older build without projectPath
        }

        [Fact]
        public void GameRepos_RepoFor()
        {
            var map = new Dictionary<string, string> { ["g"] = "/x" };
            Assert.Equal("/x", PerfKit.Cli.Snapshot.GameRepos.RepoFor("g", map));
            Assert.Null(PerfKit.Cli.Snapshot.GameRepos.RepoFor("h", map));
            Assert.Null(PerfKit.Cli.Snapshot.GameRepos.RepoFor(null, map));
        }
    }
}

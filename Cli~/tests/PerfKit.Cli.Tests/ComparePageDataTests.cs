using PerfKit.Cli.Compare;
using PerfKit.Cli.Output;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ComparePageDataTests
    {
        [Theory]
        [InlineData(ComparabilityLevel.Blocked, Change.Better, CompareColour.None)]
        [InlineData(ComparabilityLevel.Blocked, Change.Worse, CompareColour.None)]
        [InlineData(ComparabilityLevel.Caution, Change.Better, CompareColour.Better)]
        [InlineData(ComparabilityLevel.Caution, Change.Worse, CompareColour.Worse)]
        [InlineData(ComparabilityLevel.Ok, Change.Better, CompareColour.Better)]
        [InlineData(ComparabilityLevel.Ok, Change.Worse, CompareColour.Worse)]
        [InlineData(ComparabilityLevel.Ok, Change.Same, CompareColour.None)]
        [InlineData(ComparabilityLevel.Ok, Change.Unknown, CompareColour.None)]
        public void ColourFor_BlockedNeverColours(ComparabilityLevel level, Change change, CompareColour expected) =>
            Assert.Equal(expected, ComparePageData.ColourFor(level, change));

        [Fact]
        public void Run_DifferentDevice_IsBlocked_NoColourAnywhere_RawValuesKept()
        {
            using var a = new SyntheticSession(model: "SM-A055F", baseMs: 20f);
            using var b = new SyntheticSession(model: "Pixel 8", baseMs: 10f);
            var o = ComparePageData.Run(a.Directory, b.Directory);
            Assert.Equal(ComparabilityLevel.Blocked, o.Comparison.Comparability.Level);
            var banner = ComparePageData.Banner(o.Comparison.Comparability)!;
            Assert.Equal(ComparabilityLevel.Blocked, banner.Level);
            Assert.Contains(banner.Messages, m => m.StartsWith("Khác máy"));
            var sections = ComparePageData.Sections(o.Comparison);
            Assert.NotEmpty(sections);
            Assert.All(sections.SelectMany(s => s.Rows), r => Assert.Equal(CompareColour.None, r.Colour));
            var fps = sections[0].Rows.First(r => r.Name == "FPS trung bình");
            Assert.NotEqual("—", fps.Before);
            Assert.NotEqual("—", fps.After);
        }

        [Fact]
        public void Run_ManualVsManual_IsCaution_AndColours()
        {
            using var a = new SyntheticSession(baseMs: 20f);
            using var b = new SyntheticSession(baseMs: 10f);
            var o = ComparePageData.Run(a.Directory, b.Directory);
            Assert.Equal(ComparabilityLevel.Caution, o.Comparison.Comparability.Level);
            Assert.Contains(ComparePageData.Banner(o.Comparison.Comparability)!.Messages, m => m.Contains("thủ công"));
            Assert.Contains(ComparePageData.Sections(o.Comparison).SelectMany(s => s.Rows), r => r.Colour == CompareColour.Better);
        }

        [Fact]
        public void Banner_OkIsNull()
        {
            var ok = new ComparabilityResult(ComparabilityLevel.Ok, new[] { new ComparabilityReason(ComparabilityLevel.Ok, "version", "x") }, false);
            Assert.Null(ComparePageData.Banner(ok));
        }

        [Fact]
        public void Sections_HideEmpty()
        {
            var cmp = new ComparisonResult(new ComparabilityResult(ComparabilityLevel.Ok, Array.Empty<ComparabilityReason>(), false),
                new[] { new MetricDelta("m", 1, 2, true, Change.Better) }, Array.Empty<SegmentDelta>(), Array.Empty<SegmentDelta>(), Array.Empty<MetricDelta>());
            var s = Assert.Single(ComparePageData.Sections(cmp));
            Assert.Equal("Tổng quan", s.Title);
        }

        [Fact]
        public void Memory_WithoutExportsOnBothSides_IsUnavailable()
        {
            using var a = new SyntheticSession();
            using var b = new SyntheticSession();
            var m = ComparePageData.Memory(a.Directory, b.Directory);
            Assert.Null(m.Rows);
            Assert.Equal("Chưa có snapshot đã xuất ở cả hai bên", m.Message);
        }

        [Fact]
        public void Diff_RanksByBytes_AndTagsPerfKitObjects()
        {
            static MemorySnapshotExport E(params NativeObjectEntry[] o) => new() { nativeObjects = o.ToList() };
            static NativeObjectEntry O(string type, string name, long bytes) => new() { type = type, name = name, bytes = bytes };
            var m = ComparePageData.Diff(E(O("Mesh", "a", 100)), E(O("Mesh", "a", 150), O("RenderTexture", "PerfKitScreen", 9_000_000)));
            Assert.Equal(2, m.Total);
            Assert.Equal("PerfKitScreen (PerfKit)", m.Rows![0].DisplayName);
            Assert.True(m.Rows[0].IsPerfKit);
            Assert.Equal("Mới", m.Rows[0].Kind);
            Assert.Equal("Tăng", m.Rows[1].Kind);
        }

        [Fact]
        public void Diff_Totals_ResidentFirst_UnknownAndColourRules()
        {
            var before = new MemorySnapshotExport { totals = new MemoryTotals { residentBytes = 100L << 20, totalCommittedBytes = 7000L << 20, nativeBytes = 50L << 20, managedBytes = -1, graphicsBytes = 5, untrackedBytes = 5 } };
            var after = new MemorySnapshotExport { totals = new MemoryTotals { residentBytes = 120L << 20, totalCommittedBytes = 6000L << 20, nativeBytes = 50L << 20, managedBytes = 10, graphicsBytes = 5, untrackedBytes = 5 } };
            var m = ComparePageData.Diff(before, after);
            var t = m.Totals!;
            Assert.Equal(new[] { "Resident (trên máy)", "Allocated (ảo)", "Native", "Managed", "Graphics", "Untracked" }, t.Select(r => r.Name));
            Assert.Equal(("100.0 MB", "120.0 MB", "+20.0 MB", Change.Worse), (t[0].Before, t[0].After, t[0].Delta, t[0].Change));
            Assert.Equal(("-1000.0 MB", Change.Better), (t[1].Delta, t[1].Change));
            Assert.Equal(Change.Same, t[2].Change);
            Assert.Equal(("không rõ", "—", Change.Unknown), (t[3].Before, t[3].Delta, t[3].Change));

            var ok = ComparePageData.MemoryTotalCompareRows(m, ComparabilityLevel.Ok);
            Assert.Equal(CompareColour.Worse, ok[0].Colour);
            Assert.Equal(CompareColour.Better, ok[1].Colour);
            Assert.All(ComparePageData.MemoryTotalCompareRows(m, ComparabilityLevel.Blocked), r => Assert.Equal(CompareColour.None, r.Colour));

            // v1 exports (resident unknown on one side) never invent a delta.
            var v1 = ComparePageData.TotalRows(new MemoryTotals { totalCommittedBytes = 1 }, after.totals);
            Assert.Equal(("không rõ", "—"), (v1[0].Before, v1[0].Delta));
        }

        [Fact]
        public void ReportWorkflow_Compare_WritesReportInCurrentSession()
        {
            using var a = new SyntheticSession(model: "SM-A055F");
            using var b = new SyntheticSession(model: "Pixel 8");
            var outcome = ReportWorkflow.Generate(b.Directory, new ReportOptions { ComparePath = a.Directory, RepoMap = new Dictionary<string, string>() });
            // the comparison is its own file in the newer session; report.html stays the single-session report
            Assert.Equal(Path.Combine(b.Directory, ReportWorkflow.CompareFileName(a.Directory)), outcome.ReportPath);
            Assert.StartsWith("compare_", Path.GetFileName(outcome.ReportPath));
            var compare = File.ReadAllText(outcome.ReportPath);
            Assert.Contains("id=\"sec-compare\"", compare);
            foreach (var single in new[] { "id=\"sec-issues\"", "id=\"sec-charts\"", "id=\"sec-memory\"", "id=\"sec-errors\"", "id=\"sec-timeline\"", "class=\"tiles\"" })
                Assert.DoesNotContain(single, compare);
            var report = File.ReadAllText(Path.Combine(b.Directory, "report.html"));
            Assert.Contains("id=\"sec-charts\"", report);
            Assert.DoesNotContain("id=\"sec-compare\"", report);
        }

        [Theory]
        [InlineData(@"C:\perf\a", @"C:\perf\a", true)]
        [InlineData(@"C:\perf\a", @"c:\PERF\A\", true)]
        [InlineData(@"C:\perf\a", @"C:\perf\.\a", true)]
        [InlineData(@"C:\perf\a", @"C:\perf\b", false)]
        [InlineData(@"C:\perf\a", null, false)]
        public void IsSameSession_NormalisesPaths(string a, string? b, bool expected)
        {
            if (!OperatingSystem.IsWindows()) return;
            Assert.Equal(expected, ComparePageData.IsSameSession(a, b));
        }

        [Fact]
        public void Run_CorruptMemoryExport_DegradesToMessage()
        {
            using var a = new SyntheticSession();
            using var b = new SyntheticSession();
            foreach (var s in new[] { a, b })
            {
                var snaps = Path.Combine(s.Directory, "snapshots");
                Directory.CreateDirectory(snaps);
                var snap = Path.Combine(snaps, "x.snap");
                File.WriteAllText(snap, "s");
                File.WriteAllText(Path.ChangeExtension(snap, ".memory.json"), "{ not json");
                File.SetLastWriteTimeUtc(snap, DateTime.UtcNow.AddMinutes(-5));
            }
            var o = ComparePageData.Run(a.Directory, b.Directory);
            Assert.NotEmpty(o.Comparison.Overall);
            Assert.Null(o.Memory.Rows);
            Assert.StartsWith("Không đọc được", o.Memory.Message);
        }
    }
}

using System.Diagnostics;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class MemoryAnalysisTests
    {
        const long MB = 1024 * 1024;

        static NativeObjectEntry Obj(string type, string name, long bytes, int id = 0) =>
            new() { type = type, name = name, bytes = bytes, instanceId = id };

        static MemorySnapshotExport Export(params NativeObjectEntry[] objs) =>
            new() { totals = new MemoryTotals { nativeBytes = 1 }, nativeObjects = objs.ToList() };

        [Fact]
        public void Duplicates_SameTypeNameSize()
        {
            var s = MemoryAnalysis.Summarize(Export(
                Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 1000),
                Obj("Mesh", "m", 50), Obj("Mesh", "m", 50),
                Obj("Material", "", 10), Obj("Material", "", 10)));
            Assert.Equal(2, s.Duplicates.Count);
            var d = s.Duplicates[0];
            Assert.Equal(("Texture2D", "bg", 1000L, 3), (d.Type, d.Name, d.BytesEach, d.Count));
            Assert.Equal(2000, d.WastedBytes);
            Assert.Equal("Mesh", s.Duplicates[1].Type);
        }

        [Fact]
        public void Duplicates_DifferentSize_NotGrouped()
        {
            var s = MemoryAnalysis.Summarize(Export(Obj("Texture2D", "bg", 1000), Obj("Texture2D", "bg", 2000)));
            Assert.Empty(s.Duplicates);
        }

        [Fact]
        public void Oversized_Rule()
        {
            var objs = new List<NativeObjectEntry>
            {
                Obj("Texture2D", "huge", 40 * MB),
                Obj("Texture2D", "a", 1 * MB), Obj("Texture2D", "b", 1 * MB), Obj("Texture2D", "c", 1 * MB),
                Obj("Mesh", "big-but-typical", 8 * MB), Obj("Mesh", "big2", 8 * MB),
                Obj("Sprite", "small", 3 * MB),
            };
            var s = MemoryAnalysis.Summarize(new MemorySnapshotExport { nativeObjects = objs });
            var o = Assert.Single(s.Oversized);
            Assert.Equal("huge", o.name);
        }

        [Fact]
        public void Diff_AddedRemovedGrown()
        {
            var before = Export(Obj("A", "gone", 100), Obj("B", "grow", 10), Obj("C", "shrink", 50));
            var after = Export(Obj("B", "grow", 10), Obj("B", "grow", 10), Obj("C", "shrink", 20), Obj("D", "new", 500));
            var d = MemoryAnalysis.Diff(before, after);
            Assert.Equal("new", Assert.Single(d.Added).Name);
            Assert.Equal("gone", Assert.Single(d.Removed).Name);
            var g = Assert.Single(d.Grown);
            Assert.Equal((1, 2, 10L, 20L), (g.CountBefore, g.CountAfter, g.BytesBefore, g.BytesAfter));
            Assert.Equal("shrink", Assert.Single(d.Shrunk).Name);
        }

        [Fact]
        public void Leaks_ThreeIncreasing_IsMonotonic()
        {
            var snaps = new[]
            {
                Export(Obj("A", "x", 10), Obj("B", "flat", 5)),
                Export(Obj("A", "x", 10), Obj("A", "x", 10), Obj("B", "flat", 5)),
                Export(Obj("A", "x", 10), Obj("A", "x", 10), Obj("A", "x", 10), Obj("B", "flat", 5)),
            };
            var l = Assert.Single(MemoryAnalysis.DetectLeaks(snaps));
            Assert.Equal(LeakKind.Monotonic, l.Kind);
            Assert.Equal(new[] { 1, 2, 3 }, l.Counts);
            Assert.Equal(new long[] { 10, 20, 30 }, l.Bytes);
        }

        [Fact]
        public void Leaks_UpDownUp_NotLeak()
        {
            var snaps = new[]
            {
                Export(Obj("A", "x", 10)),
                Export(Obj("A", "x", 10), Obj("A", "x", 10)),
                Export(Obj("A", "x", 10)),
                Export(Obj("A", "x", 10), Obj("A", "x", 10)),
            };
            Assert.Empty(MemoryAnalysis.DetectLeaks(snaps));
        }

        [Fact]
        public void Leaks_EmptyNames_Ignored()
        {
            var snaps = new[]
            {
                Export(Obj("A", "", 10)),
                Export(Obj("A", "", 10), Obj("A", " ", 10)),
                Export(Obj("A", "", 10), Obj("A", " ", 10), Obj("A", "", 10)),
            };
            Assert.Empty(MemoryAnalysis.DetectLeaks(snaps));
        }

        [Fact]
        public void Leaks_TwoSnapshots_GrewBetweenTwo()
        {
            var snaps = new[] { Export(Obj("A", "x", 10)), Export(Obj("A", "x", 10), Obj("A", "x", 10)) };
            Assert.Equal(LeakKind.GrewBetweenTwo, Assert.Single(MemoryAnalysis.DetectLeaks(snaps)).Kind);
            Assert.Empty(MemoryAnalysis.DetectLeaks(new[] { snaps[0] }));
        }

        [Fact]
        public void Summarize_LargeExport_KeepsTopN()
        {
            var types = new[] { "T0", "T1", "T2", "T3", "T4" };
            var objs = new List<NativeObjectEntry>();
            for (int i = 0; i < 100_000; i++) objs.Add(Obj(types[i % 5], "o" + i % 1000, 100 + (i / 1000) % 3, i));
            for (int i = 0; i < 50; i++) objs.Add(Obj("T1", "", 10, 200_000 + i));
            objs.Add(Obj("T0", "outlier", 40 * MB, 300_000));
            var e = new MemorySnapshotExport { nativeObjects = objs };
            MemoryAnalysis.Summarize(Export(Obj("T0", "warm", 1)));
            var sw = Stopwatch.StartNew();
            var s = MemoryAnalysis.Summarize(e);
            sw.Stop();
            Assert.True(sw.ElapsedMilliseconds < 2000, $"took {sw.ElapsedMilliseconds} ms");
            Assert.Equal(5, s.TopByType.Count);
            Assert.All(s.TopByType.Values, v => Assert.True(v.Count <= MemoryAnalysis.TopN));
            Assert.Equal(5, s.Types.Count);
            Assert.NotEmpty(s.Duplicates);
            Assert.Contains(s.Oversized, o => o.name == "outlier");
        }
    }
}

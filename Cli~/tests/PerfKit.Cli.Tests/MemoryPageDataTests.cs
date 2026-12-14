using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class MemoryPageDataTests
    {
        static NativeObjectEntry O(string type, string name, long bytes) => new() { type = type, name = name, bytes = bytes };
        static MemorySnapshotExport E(params NativeObjectEntry[] o) => new() { nativeObjects = o.ToList() };

        [Theory]
        [InlineData("PerfKitScreen", true)]
        [InlineData("PerfKit", true)]
        [InlineData("perfkitScreen", false)]
        [InlineData("MyPerfKit", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void PerfKitObjects_PrefixMatch(string? name, bool expected) =>
            Assert.Equal(expected, PerfKitObjects.IsOwn(name));

        [Fact]
        public void Rows_SortedByBytesDescending_AndTagged()
        {
            var rows = MemoryPageData.Rows(E(O("Mesh", "a", 10), O("RenderTexture", "PerfKitScreen", 9_900_000), O("Mesh", "b", 50)));
            Assert.Equal(new[] { "PerfKitScreen", "b", "a" }, rows.Select(r => r.Name));
            Assert.True(rows[0].IsPerfKit);
            Assert.Equal("PerfKitScreen (PerfKit)", rows[0].DisplayName);
            Assert.Equal("b", rows[1].DisplayName);
        }

        [Fact]
        public void Filter_ByTypeAndName_KeepsOrder()
        {
            var rows = MemoryPageData.Rows(E(O("Texture2D", "Hero_Idle", 300), O("Mesh", "Hero", 200), O("Texture2D", "bg", 100), O("Texture2D", "hero_run", 50)));
            Assert.Same(rows, MemoryPageData.Filter(rows, MemoryPageData.AllTypes, " "));
            Assert.Equal(new[] { "Hero_Idle", "bg", "hero_run" }, MemoryPageData.Filter(rows, "Texture2D", null).Select(r => r.Name));
            Assert.Equal(new[] { "Hero_Idle", "Hero", "hero_run" }, MemoryPageData.Filter(rows, MemoryPageData.AllTypes, "HERO").Select(r => r.Name));
            Assert.Equal(new[] { "Hero_Idle", "hero_run" }, MemoryPageData.Filter(rows, "Texture2D", "hero").Select(r => r.Name));
            Assert.Equal(new[] { "Mesh", "Texture2D" }, MemoryPageData.Types(rows));
        }

        [Fact]
        public void Filter_Cancellable()
        {
            var rows = MemoryPageData.Rows(E(Enumerable.Range(0, 5000).Select(i => O("T", "n" + i, i)).ToArray()));
            var cts = new CancellationTokenSource();
            cts.Cancel();
            Assert.Throws<OperationCanceledException>(() => MemoryPageData.Filter(rows, "T", "n", cts.Token));
        }

        [Fact]
        public void BytesOrUnknown_MinusOneIsUnknown()
        {
            Assert.Equal("không rõ", MemoryPageData.BytesOrUnknown(-1));
            Assert.Equal("1.0 MB", MemoryPageData.BytesOrUnknown(1048576));
        }

        [Fact]
        public void Leaks_NeedsTwoExports_AndRanksByDelta()
        {
            Assert.Null(MemoryPageData.Leaks(new[] { E(O("Mesh", "a", 1)) }));
            var l = MemoryPageData.Leaks(new[] { E(O("Mesh", "a", 100), O("Mesh", "gone", 500)), E(O("Mesh", "a", 300), O("Mesh", "new", 50)) })!;
            Assert.Equal(3, l.ChangeTotal);
            Assert.Equal(new[] { "gone", "a", "new" }, l.Changes.Select(c => c.Name));
            Assert.Equal(new[] { "Mất", "Tăng", "Mới" }, l.Changes.Select(c => c.Kind));
            Assert.Contains(l.Suspects, s => s.Name == "a");
        }

        [Fact]
        public void ListSnapshots_AndGameId()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pk-mem-" + Guid.NewGuid().ToString("N"));
            try
            {
                var snaps = Path.Combine(dir, Bravestars.Perf.ArtifactSchema.SnapshotsDir);
                Directory.CreateDirectory(snaps);
                File.WriteAllText(Path.Combine(dir, Bravestars.Perf.ArtifactSchema.MetaFile), "{\"gameId\":\"yarn\"}");
                var s2 = Path.Combine(snaps, "02.snap");
                var s1 = Path.Combine(snaps, "01.snap");
                File.WriteAllText(s2, "x");
                File.WriteAllText(s1, "x");
                File.WriteAllText(MemorySnapshotFile.JsonPathFor(s1), "{}");
                File.SetLastWriteTimeUtc(MemorySnapshotFile.JsonPathFor(s1), DateTime.UtcNow.AddMinutes(5));
                var list = MemoryPageData.ListSnapshots(dir);
                Assert.Equal(new[] { "01.snap", "02.snap" }, list.Select(s => s.Name));
                Assert.Equal(new[] { false, true }, list.Select(s => s.Stale));
                Assert.Equal("yarn", MemoryPageData.GameIdOf(dir));
                Assert.Null(MemoryPageData.GameIdOf(Path.Combine(dir, "nope")));
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }
    }
}

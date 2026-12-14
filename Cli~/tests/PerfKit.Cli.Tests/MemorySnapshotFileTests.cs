using System.Text.Json;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class MemorySnapshotFileTests : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "perfkit-memsnap-" + Guid.NewGuid().ToString("N"));

        public MemorySnapshotFileTests() => Directory.CreateDirectory(_dir);

        public void Dispose()
        {
            try { Directory.Delete(_dir, true); } catch { }
        }

        static readonly JsonSerializerOptions Opts = new() { IncludeFields = true };

        static MemorySnapshotExport Sample(int version = MemorySnapshotExport.CurrentSchemaVersion) => new MemorySnapshotExport
        {
            schemaVersion = version,
            unityVersion = "6000.0.66f2",
            memoryProfilerVersion = "1.1.6",
            captureFlags = "ManagedObjects",
            snapshotFile = "01_loop_10.snap",
            capturedAtUtc = "2026-11-11T00:00:00Z",
            totals = new MemoryTotals { nativeBytes = 10, managedBytes = 20, graphicsBytes = 30, untrackedBytes = -1, totalCommittedBytes = 100 },
            nativeTypes = new List<TypeTotal> { new TypeTotal { type = "Texture2D", count = 3, bytes = 4096 } },
            nativeObjects = new List<NativeObjectEntry> { new NativeObjectEntry { type = "Texture2D", name = "Icon", bytes = 2048, instanceId = -42, persistent = true, dontDestroyOnLoad = false } },
            managedTypes = new List<TypeTotal> { new TypeTotal { type = "System.String", count = 7, bytes = 512 } },
            warnings = new List<string> { "w1" },
        };

        string WriteJson(string path, MemorySnapshotExport e)
        {
            File.WriteAllText(path, JsonSerializer.Serialize(e, Opts));
            return path;
        }

        [Fact]
        public void JsonPathFor_ReplacesExtension()
        {
            var p = Path.Combine("a", "b", "01_loop_10.snap");
            Assert.Equal(Path.Combine("a", "b", "01_loop_10.memory.json"), MemorySnapshotFile.JsonPathFor(p));
        }

        [Fact]
        public void IsStale_WhenSnapNewer()
        {
            var snap = Path.Combine(_dir, "a.snap");
            var json = Path.Combine(_dir, "a.memory.json");
            File.WriteAllText(snap, "x");
            Assert.True(MemorySnapshotFile.IsStale(snap)); // missing json
            WriteJson(json, Sample());
            File.SetLastWriteTimeUtc(snap, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(json, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(MemorySnapshotFile.IsStale(snap));
            File.SetLastWriteTimeUtc(json, new DateTime(2026, 1, 3, 0, 0, 0, DateTimeKind.Utc));
            Assert.False(MemorySnapshotFile.IsStale(snap));
        }

        [Fact]
        public void Load_RoundTrip()
        {
            var json = WriteJson(Path.Combine(_dir, "a.memory.json"), Sample());
            var e = MemorySnapshotFile.Load(json);
            Assert.Equal("6000.0.66f2", e.unityVersion);
            Assert.Equal(-1, e.totals.untrackedBytes);
            Assert.Equal(100, e.totals.totalCommittedBytes);
            Assert.Single(e.nativeTypes);
            Assert.Equal(3, e.nativeTypes[0].count);
            Assert.Equal(-42, e.nativeObjects[0].instanceId);
            Assert.True(e.nativeObjects[0].persistent);
            Assert.Equal("System.String", e.managedTypes[0].type);
            Assert.Equal("w1", e.warnings[0]);
        }

        [Fact]
        public void Load_WrongSchema_Throws()
        {
            var json = WriteJson(Path.Combine(_dir, "a.memory.json"), Sample(99));
            Assert.Throws<CliException>(() => MemorySnapshotFile.Load(json));
        }

        // A real v1 file has no resident fields at all.
        const string V1Json = "{\"schemaVersion\":1,\"unityVersion\":\"6000.0.66f2\",\"totals\":{\"nativeBytes\":1,\"managedBytes\":2,\"graphicsBytes\":3,\"untrackedBytes\":4,\"totalCommittedBytes\":10}," +
                              "\"nativeTypes\":[],\"nativeObjects\":[],\"managedTypes\":[],\"warnings\":[]}";

        [Fact]
        public void Load_V1_DoesNotThrow_ResidentUnknown()
        {
            var json = Path.Combine(_dir, "a.memory.json");
            File.WriteAllText(json, V1Json);
            var e = MemorySnapshotFile.Load(json);
            Assert.Equal(1, e.schemaVersion);
            Assert.Equal(10, e.totals.totalCommittedBytes);
            Assert.Equal(-1, e.totals.residentBytes);
            Assert.Equal(-1, e.totals.nativeResidentBytes);
            Assert.Equal(-1, e.totals.untrackedResidentBytes);
        }

        [Fact]
        public void IsStale_V1Json_IsStale_V2Fresh_IsNot_FutureIsNot()
        {
            var snap = Path.Combine(_dir, "a.snap");
            var json = Path.Combine(_dir, "a.memory.json");
            File.WriteAllText(snap, "x");
            File.SetLastWriteTimeUtc(snap, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

            File.WriteAllText(json, V1Json);
            File.SetLastWriteTimeUtc(json, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal(1, MemorySnapshotFile.ReadSchemaVersion(json));
            Assert.True(MemorySnapshotFile.IsStale(snap)); // older schema -> offer re-export

            WriteJson(json, Sample());
            File.SetLastWriteTimeUtc(json, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            Assert.False(MemorySnapshotFile.IsStale(snap));

            WriteJson(json, Sample(99)); // newer tool wrote it: not stale, Load reports the version instead
            File.SetLastWriteTimeUtc(json, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));
            Assert.False(MemorySnapshotFile.IsStale(snap));
        }

        [Fact]
        public void Load_V2_RoundTripsResident()
        {
            var s = Sample();
            s.totals.residentBytes = 555;
            s.totals.managedResidentBytes = 44;
            var e = MemorySnapshotFile.Load(WriteJson(Path.Combine(_dir, "a.memory.json"), s));
            Assert.Equal(555, e.totals.residentBytes);
            Assert.Equal(44, e.totals.managedResidentBytes);
            Assert.Equal(-1, e.totals.graphicsResidentBytes);
        }

        [Fact]
        public void LoadForSession_OrdersBySnapName()
        {
            var snaps = Path.Combine(_dir, "snapshots");
            Directory.CreateDirectory(snaps);
            File.WriteAllText(Path.Combine(snaps, "02_b.snap"), "x");
            File.WriteAllText(Path.Combine(snaps, "01_a.snap"), "x");
            File.WriteAllText(Path.Combine(snaps, "03_c.snap"), "x");
            var old = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            foreach (var s in Directory.GetFiles(snaps, "*.snap")) File.SetLastWriteTimeUtc(s, old);
            var j1 = WriteJson(Path.Combine(snaps, "01_a.memory.json"), Sample());
            File.SetLastWriteTimeUtc(j1, old.AddDays(1));
            // 02 has no json; 03 has stale json
            var j3 = WriteJson(Path.Combine(snaps, "03_c.memory.json"), Sample());
            File.SetLastWriteTimeUtc(j3, old.AddDays(-1));

            var list = MemorySnapshotFile.LoadForSession(_dir);
            Assert.Equal(new[] { "01_a.snap", "02_b.snap", "03_c.snap" }, list.Select(x => Path.GetFileName(x.SnapPath)).ToArray());
            Assert.NotNull(list[0].Export);
            Assert.Null(list[1].Export);
            Assert.Null(list[2].Export);
        }

        [Fact]
        public void LoadForSession_NoSnapshotsDir_ReturnsEmpty() =>
            Assert.Empty(MemorySnapshotFile.LoadForSession(_dir));
    }
}

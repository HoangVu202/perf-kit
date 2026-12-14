using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PerfKit.Shared;

namespace PerfKit.Cli.Snapshot
{
    /// <summary>Loads the <c>*.memory.json</c> exports that sit next to <c>.snap</c> files.</summary>
    public static class MemorySnapshotFile
    {
        static readonly JsonSerializerOptions Options = new() { IncludeFields = true };

        /// <summary>Oldest schema <see cref="Load"/> still reads (missing v2 fields stay -1 = unknown).</summary>
        public const int OldestReadableSchemaVersion = 1;

        static readonly Regex SchemaVersionPattern = new(@"""schemaVersion""\s*:\s*(-?\d+)", RegexOptions.CultureInvariant);

        public static string JsonPathFor(string snapPath) => Path.ChangeExtension(snapPath, ".memory.json");

        /// <summary>
        /// True when the JSON is missing, older than the .snap, or written with an OLDER schema (e.g. v1 without
        /// resident memory) so it should be re-exported. A newer/unknown schema is not stale: <see cref="Load"/> reports it.
        /// </summary>
        public static bool IsStale(string snapPath)
        {
            var json = JsonPathFor(snapPath);
            if (!File.Exists(json)) return true;
            if (File.GetLastWriteTimeUtc(json) < File.GetLastWriteTimeUtc(snapPath)) return true;
            var version = ReadSchemaVersion(json);
            return version.HasValue && version.Value < MemorySnapshotExport.CurrentSchemaVersion;
        }

        /// <summary>schemaVersion read cheaply from the start of the file (the exporter writes it first); null when not found.</summary>
        public static int? ReadSchemaVersion(string jsonPath)
        {
            try
            {
                using var stream = new FileStream(jsonPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var buffer = new byte[4096];
                var read = stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
                var m = SchemaVersionPattern.Match(Encoding.UTF8.GetString(buffer, 0, read));
                return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        public static MemorySnapshotExport Load(string jsonPath)
        {
            MemorySnapshotExport? export;
            try
            {
                export = JsonSerializer.Deserialize<MemorySnapshotExport>(File.ReadAllText(jsonPath), Options);
            }
            catch (JsonException ex)
            {
                throw new CliException($"Invalid memory snapshot JSON '{jsonPath}': {ex.Message}");
            }
            if (export == null) throw new CliException($"Empty memory snapshot JSON '{jsonPath}'.");
            if (export.schemaVersion < OldestReadableSchemaVersion || export.schemaVersion > MemorySnapshotExport.CurrentSchemaVersion)
                throw new CliException($"Unsupported memory snapshot schemaVersion {export.schemaVersion} in '{jsonPath}' (expected {MemorySnapshotExport.CurrentSchemaVersion}).");
            if (export.schemaVersion < 2 && export.totals != null)
            {
                // v1 has no resident memory: never let a missing field read as 0 bytes.
                var t = export.totals;
                t.residentBytes = t.nativeResidentBytes = t.managedResidentBytes = t.graphicsResidentBytes = t.untrackedResidentBytes = -1;
            }
            return export;
        }

        public static IReadOnlyList<(string SnapPath, MemorySnapshotExport? Export)> LoadForSession(string sessionDir)
        {
            var dir = Path.Combine(sessionDir, Bravestars.Perf.ArtifactSchema.SnapshotsDir);
            var result = new List<(string, MemorySnapshotExport?)>();
            if (!Directory.Exists(dir)) return result;
            var snaps = Directory.GetFiles(dir, "*.snap").OrderBy(Path.GetFileName, StringComparer.Ordinal);
            foreach (var snap in snaps)
                result.Add((snap, IsStale(snap) ? null : Load(JsonPathFor(snap))));
            return result;
        }
    }
}

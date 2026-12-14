using PerfKit.Cli.AssetConfig;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;

namespace PerfKit.Cli.Output
{
    /// <summary>Memory-snapshot data for the report, built only from already exported *.memory.json files.</summary>
    public sealed class MemoryReportData
    {
        public IReadOnlyList<(string SnapName, MemorySummary Summary)> Snapshots { get; init; } = Array.Empty<(string, MemorySummary)>();
        public SnapshotDiff? FirstToLast { get; init; }
        public IReadOnlyList<LeakSuspect> Leaks { get; init; } = Array.Empty<LeakSuspect>();
        public IReadOnlyList<AssetFinding> Findings { get; init; } = Array.Empty<AssetFinding>();
        public IReadOnlyList<string> MissingExports { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
        /// <summary>Per type, the largest objects with their size in each exported snapshot (same order as <see cref="Snapshots"/>).</summary>
        public IReadOnlyList<TypeSeries> Series { get; init; } = Array.Empty<TypeSeries>();

        /// <summary>Null when the session has no .snap file. Never launches Unity.</summary>
        public static MemoryReportData? Build(string sessionDir, string? repoRoot)
        {
            var dir = Path.Combine(sessionDir, Bravestars.Perf.ArtifactSchema.SnapshotsDir);
            var snapPaths = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*.snap").OrderBy(Path.GetFileName, StringComparer.Ordinal).ToList()
                : new List<string>();
            if (snapPaths.Count == 0) return null;

            var loaded = new List<(string SnapPath, MemorySnapshotExport? Export)>();
            var loadWarnings = new List<string>();
            foreach (var snap in snapPaths)
            {
                MemorySnapshotExport? export = null;
                if (!MemorySnapshotFile.IsStale(snap))
                {
                    var json = MemorySnapshotFile.JsonPathFor(snap);
                    try { export = MemorySnapshotFile.Load(json); }
                    catch (Exception ex) when (ex is CliException || ex is IOException || ex is UnauthorizedAccessException)
                    {
                        loadWarnings.Add($"Không đọc được {Path.GetFileName(json)}: {ex.Message}");
                    }
                }
                loaded.Add((snap, export));
            }

            var missing = loaded.Where(l => l.Export == null).Select(l => Path.GetFileName(l.SnapPath)).ToList();
            var ok = loaded.Where(l => l.Export != null).Select(l => (Name: Path.GetFileName(l.SnapPath), Export: l.Export!)).ToList();
            var snaps = ok.Select(o => (o.Name, MemoryAnalysis.Summarize(o.Export))).ToList();
            var warnings = loadWarnings.Concat(ok.SelectMany(o => (o.Export.warnings ?? new List<string>()).Select(w => $"{o.Name}: {w}"))).ToList();

            SnapshotDiff? diff = null;
            IReadOnlyList<LeakSuspect> leaks = Array.Empty<LeakSuspect>();
            IReadOnlyList<AssetFinding> findings = Array.Empty<AssetFinding>();
            if (ok.Count >= 2)
            {
                diff = MemoryAnalysis.Diff(ok[0].Export, ok[^1].Export);
                leaks = MemoryAnalysis.DetectLeaks(ok.Select(o => o.Export).ToList());
            }
            if (ok.Count >= 1)
            {
                var index = repoRoot != null ? AssetIndex.Build(repoRoot) : null;
                findings = AssetFindings.Build(ok[^1].Export, snaps[^1].Item2, index);
            }
            return new MemoryReportData
            {
                Snapshots = snaps, FirstToLast = diff, Leaks = leaks, Findings = findings,
                MissingExports = missing, Warnings = warnings,
                Series = MemoryAnalysis.Series(ok.Select(o => o.Export).ToList()),
            };
        }
    }
}

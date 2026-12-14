using System.Globalization;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;

namespace PerfKit.Cli.Compare
{
    public enum CompareColour { None, Better, Worse }

    public sealed record CompareRow(string Name, string Before, string After, string Delta, CompareColour Colour);

    public sealed record CompareSection(string Title, IReadOnlyList<CompareRow> Rows);

    public sealed record CompareBanner(ComparabilityLevel Level, IReadOnlyList<string> Messages);

    public sealed record MemoryDiffRow(string Kind, string Type, string Name, string Counts, string Sizes, string Delta)
    {
        public bool IsPerfKit => PerfKitObjects.IsOwn(Name);
        public string DisplayName => IsPerfKit ? Name + " " + PerfKitObjects.Tag : Name;
    }

    /// <summary>One totals line of the memory compare (Resident first); Change drives colour via <see cref="ComparePageData.ColourFor"/>.</summary>
    public sealed record MemoryTotalRow(string Name, string Before, string After, string Delta, Change Change);

    /// <summary>Memory diff between the last exported snapshot of each side; <see cref="Rows"/> and <see cref="Totals"/> are null with <see cref="Message"/> set when unavailable.</summary>
    public sealed record MemoryCompare(string Message, IReadOnlyList<MemoryDiffRow>? Rows, int Total, IReadOnlyList<MemoryTotalRow>? Totals = null)
    {
        public const string Unavailable = "Chưa có snapshot đã xuất ở cả hai bên";
    }

    public sealed record CompareOutcome(ComparisonResult Comparison, MemoryCompare Memory);

    /// <summary>Everything the Desktop compare page shows, kept out of the UI so it is testable.</summary>
    public static class ComparePageData
    {
        public const int MaxMemoryRows = 300;
        public const string SameSessionMessage = "Trước và Sau là cùng một session";

        /// <summary>True when both paths name the same folder (full path, case-insensitive, trailing separator ignored).</summary>
        public static bool IsSameSession(string? a, string? b)
        {
            if (a == null || b == null) return false;
            static string Norm(string p) => Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(Norm(a), Norm(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Colour only when the pair is comparable: Blocked never colours, Same/Unknown never colour.</summary>
        public static CompareColour ColourFor(ComparabilityLevel level, Change change)
        {
            if (level == ComparabilityLevel.Blocked) return CompareColour.None;
            return change switch
            {
                Change.Better => CompareColour.Better,
                Change.Worse => CompareColour.Worse,
                _ => CompareColour.None,
            };
        }

        /// <summary>Banner for Blocked / Caution listing every reason message; null when Ok.</summary>
        public static CompareBanner? Banner(ComparabilityResult c)
        {
            if (c.Level == ComparabilityLevel.Ok) return null;
            return new CompareBanner(c.Level, c.Reasons.Where(r => r.Level != ComparabilityLevel.Ok).Select(r => r.Message).ToList());
        }

        static string Num(double? v) => v.HasValue ? v.Value.ToString("0.##", CultureInfo.InvariantCulture) : "—";

        public static CompareRow Row(MetricDelta m, ComparabilityLevel level)
        {
            var delta = "";
            if (m.Before.HasValue && m.After.HasValue)
            {
                var d = m.After.Value - m.Before.Value;
                var sign = d >= 0 ? "+" : "-";
                delta = sign + Math.Abs(d).ToString("0.##", CultureInfo.InvariantCulture);
                if (m.Before.Value != 0)
                    delta += " (" + sign + (Math.Abs(d) / Math.Abs(m.Before.Value) * 100).ToString("0.#", CultureInfo.InvariantCulture) + "%)";
            }
            return new CompareRow(m.Name, Num(m.Before), Num(m.After), delta, ColourFor(level, m.Change));
        }

        /// <summary>Overall, Steps, Mark segments, Loops; empty sections are omitted.</summary>
        public static IReadOnlyList<CompareSection> Sections(ComparisonResult r)
        {
            var level = r.Comparability.Level;
            var list = new List<CompareSection>();
            if (r.Overall.Count > 0) list.Add(new CompareSection("Tổng quan", r.Overall.Select(m => Row(m, level)).ToList()));
            AddSegments(list, "Steps", r.Steps, level);
            AddSegments(list, "Đoạn theo mark", r.MarkSegments, level);
            if (r.Loops.Count > 0) list.Add(new CompareSection("Loops", r.Loops.Select(m => Row(m, level)).ToList()));
            return list;
        }

        static void AddSegments(List<CompareSection> list, string title, IReadOnlyList<SegmentDelta> segs, ComparabilityLevel level)
        {
            var rows = segs.SelectMany(s => s.Metrics.Select(m => Row(m, level) with { Name = s.Name + " · " + m.Name })).ToList();
            if (rows.Count > 0) list.Add(new CompareSection(title, rows));
        }

        /// <summary>Last fresh export of each side; both are required.</summary>
        public static MemoryCompare Memory(string baselineDir, string currentDir, Func<string, MemorySnapshotExport>? load = null)
        {
            load ??= snap => MemorySnapshotFile.Load(MemorySnapshotFile.JsonPathFor(snap));
            var b = LastFresh(baselineDir);
            var c = LastFresh(currentDir);
            if (b == null || c == null) return new MemoryCompare(MemoryCompare.Unavailable, null, 0);
            return Diff(load(b.SnapPath), load(c.SnapPath));
        }

        static SnapshotEntry? LastFresh(string dir) => MemoryPageData.ListSnapshots(dir).LastOrDefault(s => !s.Stale);

        public static MemoryCompare Diff(MemorySnapshotExport before, MemorySnapshotExport after)
        {
            var diff = MemoryAnalysis.Diff(before, after);
            var ranked = diff.Added.Select(d => ("Mới", d)).Concat(diff.Grown.Select(d => ("Tăng", d)))
                .Concat(diff.Shrunk.Select(d => ("Giảm", d))).Concat(diff.Removed.Select(d => ("Mất", d)))
                .OrderByDescending(x => Math.Abs(x.d.BytesAfter - x.d.BytesBefore)).ToList();
            var rows = ranked.Take(MaxMemoryRows).Select(x =>
            {
                var d = x.d;
                var delta = d.BytesAfter - d.BytesBefore;
                return new MemoryDiffRow(x.Item1, d.Type, d.Name, $"{d.CountBefore} → {d.CountAfter}",
                    $"{MemoryPageData.Mb(d.BytesBefore)} → {MemoryPageData.Mb(d.BytesAfter)}",
                    (delta >= 0 ? "+" : "-") + MemoryPageData.Mb(Math.Abs(delta)));
            }).ToList();
            return new MemoryCompare("", rows, ranked.Count, TotalRows(before.totals, after.totals));
        }

        /// <summary>Memory totals as compare rows coloured like the metric rows (Blocked never colours); empty when unavailable.</summary>
        public static IReadOnlyList<CompareRow> MemoryTotalCompareRows(MemoryCompare memory, ComparabilityLevel level) =>
            (memory.Totals ?? Array.Empty<MemoryTotalRow>()).Select(r => new CompareRow(r.Name, r.Before, r.After, r.Delta, ColourFor(level, r.Change))).ToList();

        /// <summary>Before/after totals in display order (Resident, Allocated, groups); more memory is Worse, unknown (-1) is Unknown.</summary>
        public static IReadOnlyList<MemoryTotalRow> TotalRows(MemoryTotals? before, MemoryTotals? after)
        {
            var b = MemoryPageData.TotalsInOrder(before);
            var a = MemoryPageData.TotalsInOrder(after);
            var rows = new List<MemoryTotalRow>(b.Count);
            for (var i = 0; i < b.Count; i++)
            {
                long bv = b[i].Bytes, av = a[i].Bytes;
                var delta = "—";
                var change = Change.Unknown;
                if (bv >= 0 && av >= 0)
                {
                    var d = av - bv;
                    delta = (d > 0 ? "+" : d < 0 ? "-" : "") + MemoryPageData.Mb(Math.Abs(d));
                    change = d > 0 ? Change.Worse : d < 0 ? Change.Better : Change.Same;
                }
                rows.Add(new MemoryTotalRow(b[i].Label, MemoryPageData.BytesOrUnknown(bv), MemoryPageData.BytesOrUnknown(av), delta, change));
            }
            return rows;
        }

        /// <summary>Loads and compares two sessions (no report written). Same analysis path as <c>ReportWorkflow</c>.</summary>
        public static CompareOutcome Run(string baselineDir, string currentDir, CancellationToken ct = default)
        {
            var baseData = SessionData.Load(baselineDir);
            ct.ThrowIfCancellationRequested();
            var curData = SessionData.Load(currentDir);
            ct.ThrowIfCancellationRequested();
            var baseline = Analyzer.Analyze(baseData, null);
            var current = Analyzer.Analyze(curData, null);
            ct.ThrowIfCancellationRequested();
            var comparison = SessionComparer.Compare(baseline, baseData.Frames, current, curData.Frames);
            return new CompareOutcome(comparison, SafeMemory(baselineDir, currentDir));
        }

        /// <summary><see cref="Memory"/> that never throws (a bad export becomes the message). Shared by the Compare page and report.html.</summary>
        public static MemoryCompare SafeMemory(string baselineDir, string currentDir)
        {
            try { return Memory(baselineDir, currentDir); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new MemoryCompare("Không đọc được snapshot: " + e.Message, null, 0);
            }
        }
    }
}

using PerfKit.Shared;

namespace PerfKit.Cli.Snapshot
{
    public sealed record DuplicateGroup(string Type, string Name, long BytesEach, int Count)
    {
        public long WastedBytes => BytesEach * (Count - 1);
    }

    public sealed record MemorySummary(
        MemoryTotals Totals,
        IReadOnlyList<TypeTotal> Types,
        IReadOnlyDictionary<string, IReadOnlyList<NativeObjectEntry>> TopByType,
        IReadOnlyList<DuplicateGroup> Duplicates,
        IReadOnlyList<NativeObjectEntry> Oversized);

    public sealed record ObjectDelta(string Type, string Name, int CountBefore, int CountAfter, long BytesBefore, long BytesAfter);

    public sealed record SnapshotDiff(
        IReadOnlyList<ObjectDelta> Added,
        IReadOnlyList<ObjectDelta> Removed,
        IReadOnlyList<ObjectDelta> Grown,
        IReadOnlyList<ObjectDelta> Shrunk);

    public enum LeakKind { Monotonic, GrewBetweenTwo }

    public sealed record LeakSuspect(string Type, string Name, LeakKind Kind, IReadOnlyList<int> Counts, IReadOnlyList<long> Bytes);

    /// <summary>One object name of one type across the snapshots of a session: bytes and copies per snapshot (0 = absent).</summary>
    public sealed record ItemSeries(string Name, IReadOnlyList<long> Bytes, IReadOnlyList<int> Counts);

    /// <summary>One native type across the snapshots of a session, with its largest object names.</summary>
    public sealed record TypeSeries(string Type, IReadOnlyList<long> Bytes, IReadOnlyList<int> Counts, IReadOnlyList<ItemSeries> Items);

    /// <summary>Summaries, diffs and leak heuristics over <see cref="MemorySnapshotExport"/> data.</summary>
    public static class MemoryAnalysis
    {
        public const int TopN = 20;
        public const long OversizedMinBytes = 4 * 1024 * 1024;

        static List<NativeObjectEntry> Objects(MemorySnapshotExport e) =>
            e.nativeObjects == null ? new List<NativeObjectEntry>() : e.nativeObjects.Where(o => o != null).ToList();

        static int Ord(string? a, string? b) => string.CompareOrdinal(a ?? "", b ?? "");

        static int ObjOrder(NativeObjectEntry a, NativeObjectEntry b)
        {
            if (a.bytes != b.bytes) return b.bytes.CompareTo(a.bytes);
            int c = Ord(a.name, b.name);
            return c != 0 ? c : a.instanceId.CompareTo(b.instanceId);
        }

        public static MemorySummary Summarize(MemorySnapshotExport e)
        {
            var objects = Objects(e);

            List<TypeTotal> types;
            if (e.nativeTypes is { Count: > 0 })
                types = e.nativeTypes.Where(t => t != null).ToList();
            else
                types = objects.GroupBy(o => o.type ?? "", StringComparer.Ordinal)
                    .Select(g => new TypeTotal { type = g.Key, count = g.Count(), bytes = g.Sum(o => o.bytes) }).ToList();
            types.Sort((a, b) => a.bytes != b.bytes ? b.bytes.CompareTo(a.bytes) : Ord(a.type, b.type));

            var top = new Dictionary<string, IReadOnlyList<NativeObjectEntry>>(StringComparer.Ordinal);
            var oversized = new List<NativeObjectEntry>();
            foreach (var g in objects.GroupBy(o => o.type ?? "", StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var sorted = g.ToList();
                sorted.Sort(ObjOrder); // descending by bytes
                top[g.Key] = sorted.Take(TopN).ToList();

                int n = sorted.Count;
                double median = n % 2 == 1 ? sorted[n / 2].bytes : (sorted[n / 2 - 1].bytes + sorted[n / 2].bytes) / 2.0;
                foreach (var o in sorted)
                {
                    if (o.bytes < OversizedMinBytes) break;
                    if (o.bytes >= 4 * median) oversized.Add(o);
                }
            }
            oversized.Sort((a, b) =>
            {
                if (a.bytes != b.bytes) return b.bytes.CompareTo(a.bytes);
                int c = Ord(a.type, b.type);
                return c != 0 ? c : Ord(a.name, b.name);
            });

            var dupes = objects.Where(o => !string.IsNullOrWhiteSpace(o.name))
                .GroupBy(o => (Type: o.type ?? "", Name: o.name, o.bytes))
                .Where(g => g.Count() > 1)
                .Select(g => new DuplicateGroup(g.Key.Type, g.Key.Name, g.Key.bytes, g.Count()))
                .OrderByDescending(d => d.WastedBytes)
                .ThenBy(d => d.Type, StringComparer.Ordinal)
                .ThenBy(d => d.Name, StringComparer.Ordinal)
                .ToList();

            return new MemorySummary(e.totals ?? new MemoryTotals(), types, top, dupes, oversized);
        }

        /// <summary>
        /// Per native type, the <paramref name="topN"/> object names that are largest in any snapshot, with their size in every
        /// snapshot (objects of the same type and name are summed). Types are ordered by size in the last snapshot, then in
        /// any earlier one; names by their largest size. A type's own size comes from nativeTypes when the export has it.
        /// </summary>
        public static IReadOnlyList<TypeSeries> Series(IReadOnlyList<MemorySnapshotExport> ordered, int topN = TopN)
        {
            int n = ordered.Count;
            var groups = ordered.Select(e => Group(e)).ToList();
            var typeTotals = ordered.Select(e =>
            {
                var map = new Dictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
                if (e.nativeTypes is { Count: > 0 })
                    foreach (var t in e.nativeTypes.Where(t => t != null))
                        map[t.type ?? ""] = (t.count, t.bytes);
                else
                    foreach (var o in Objects(e))
                    {
                        map.TryGetValue(o.type ?? "", out var cur);
                        map[o.type ?? ""] = (cur.Count + 1, cur.Bytes + o.bytes);
                    }
                return map;
            }).ToList();

            var result = new List<TypeSeries>();
            foreach (var type in groups.SelectMany(g => g.Keys.Select(k => k.Type)).Distinct(StringComparer.Ordinal))
            {
                var names = groups.SelectMany(g => g.Keys.Where(k => k.Type == type).Select(k => k.Name)).Distinct(StringComparer.Ordinal);
                var items = names.Select(name =>
                    {
                        var bytes = new long[n];
                        var counts = new int[n];
                        for (int i = 0; i < n; i++)
                            if (groups[i].TryGetValue((type, name), out var v)) { bytes[i] = v.Bytes; counts[i] = v.Count; }
                        return new ItemSeries(name, bytes, counts);
                    })
                    .OrderByDescending(it => it.Bytes.Max())
                    .ThenBy(it => it.Name, StringComparer.Ordinal)
                    .Take(topN)
                    .ToList();

                var typeBytes = new long[n];
                var typeCounts = new int[n];
                for (int i = 0; i < n; i++)
                    if (typeTotals[i].TryGetValue(type, out var t)) { typeBytes[i] = t.Bytes; typeCounts[i] = t.Count; }
                result.Add(new TypeSeries(type, typeBytes, typeCounts, items));
            }

            result.Sort((a, b) =>
            {
                for (int i = n - 1; i >= 0; i--)
                    if (a.Bytes[i] != b.Bytes[i]) return b.Bytes[i].CompareTo(a.Bytes[i]);
                return Ord(a.Type, b.Type);
            });
            return result;
        }

        static Dictionary<(string Type, string Name), (int Count, long Bytes)> Group(MemorySnapshotExport e, bool skipUnnamed = false)
        {
            var map = new Dictionary<(string, string), (int, long)>();
            foreach (var o in Objects(e))
            {
                if (skipUnnamed && string.IsNullOrWhiteSpace(o.name)) continue;
                var key = (o.type ?? "", o.name ?? "");
                map.TryGetValue(key, out var cur);
                map[key] = (cur.Item1 + 1, cur.Item2 + o.bytes);
            }
            return map;
        }

        public static SnapshotDiff Diff(MemorySnapshotExport before, MemorySnapshotExport after)
        {
            var b = Group(before);
            var a = Group(after);
            var added = new List<ObjectDelta>();
            var removed = new List<ObjectDelta>();
            var grown = new List<ObjectDelta>();
            var shrunk = new List<ObjectDelta>();

            foreach (var (key, av) in a)
            {
                if (!b.TryGetValue(key, out var bv))
                    added.Add(new ObjectDelta(key.Type, key.Name, 0, av.Count, 0, av.Bytes));
                else if (av.Bytes > bv.Bytes)
                    grown.Add(new ObjectDelta(key.Type, key.Name, bv.Count, av.Count, bv.Bytes, av.Bytes));
                else if (av.Bytes < bv.Bytes)
                    shrunk.Add(new ObjectDelta(key.Type, key.Name, bv.Count, av.Count, bv.Bytes, av.Bytes));
            }
            foreach (var (key, bv) in b)
                if (!a.ContainsKey(key))
                    removed.Add(new ObjectDelta(key.Type, key.Name, bv.Count, 0, bv.Bytes, 0));

            static IReadOnlyList<ObjectDelta> Sort(List<ObjectDelta> l) => l
                .OrderByDescending(d => Math.Abs(d.BytesAfter - d.BytesBefore))
                .ThenBy(d => d.Type, StringComparer.Ordinal)
                .ThenBy(d => d.Name, StringComparer.Ordinal)
                .ToList();

            return new SnapshotDiff(Sort(added), Sort(removed), Sort(grown), Sort(shrunk));
        }

        public static IReadOnlyList<LeakSuspect> DetectLeaks(IReadOnlyList<MemorySnapshotExport> ordered)
        {
            int n = ordered.Count;
            if (n < 2) return Array.Empty<LeakSuspect>();

            var groups = ordered.Select(e => Group(e, skipUnnamed: true)).ToList();
            var keys = new HashSet<(string Type, string Name)>();
            foreach (var g in groups) keys.UnionWith(g.Keys);

            var result = new List<LeakSuspect>();
            foreach (var key in keys)
            {
                var counts = new int[n];
                var bytes = new long[n];
                for (int i = 0; i < n; i++)
                    if (groups[i].TryGetValue(key, out var v)) { counts[i] = v.Count; bytes[i] = v.Bytes; }

                bool all = true;
                for (int i = 1; i < n && all; i++)
                    all = counts[i] > counts[i - 1] || bytes[i] > bytes[i - 1];
                if (!all) continue;
                result.Add(new LeakSuspect(key.Type, key.Name, n == 2 ? LeakKind.GrewBetweenTwo : LeakKind.Monotonic, counts, bytes));
            }

            return result
                .OrderByDescending(l => l.Bytes[^1] - l.Bytes[0])
                .ThenBy(l => l.Type, StringComparer.Ordinal)
                .ThenBy(l => l.Name, StringComparer.Ordinal)
                .ToList();
        }
    }
}

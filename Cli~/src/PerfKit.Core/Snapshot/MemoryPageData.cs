using System.Globalization;
using System.Text.Json.Nodes;
using PerfKit.Shared;

namespace PerfKit.Cli.Snapshot
{
    /// <summary>Recognises objects created by PerfKit itself (e.g. the "PerfKitScreen" screenshot RenderTexture) so devs are not misled.</summary>
    public static class PerfKitObjects
    {
        public const string Prefix = "PerfKit";
        public const string Tag = "(PerfKit)";

        public static bool IsOwn(string? name) => name != null && name.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public sealed record MemoryRow(string Type, string Name, long Bytes, bool Persistent, bool DontDestroyOnLoad)
    {
        public bool IsPerfKit => PerfKitObjects.IsOwn(Name);
        public string DisplayName => IsPerfKit ? Name + " " + PerfKitObjects.Tag : Name;
        public string Size => MemoryPageData.Mb(Bytes);
        public string Flags => (Persistent ? "persistent" : "") + (Persistent && DontDestroyOnLoad ? " · " : "") + (DontDestroyOnLoad ? "DDOL" : "");
    }

    public sealed record SnapshotEntry(string SnapPath, string Name, bool Stale);

    public sealed record DeltaRow(string Kind, string Type, string Name, int CountBefore, int CountAfter, long BytesBefore, long BytesAfter)
    {
        public long Delta => BytesAfter - BytesBefore;
        public string DeltaText => (Delta >= 0 ? "+" : "-") + MemoryPageData.Mb(Math.Abs(Delta));
        public string Counts => $"{CountBefore} → {CountAfter}";
        public string Sizes => $"{MemoryPageData.Mb(BytesBefore)} → {MemoryPageData.Mb(BytesAfter)}";
        public bool IsPerfKit => PerfKitObjects.IsOwn(Name);
        public string DisplayName => IsPerfKit ? Name + " " + PerfKitObjects.Tag : Name;
    }

    public sealed record LeakData(IReadOnlyList<DeltaRow> Changes, IReadOnlyList<LeakSuspect> Suspects, int ChangeTotal);

    /// <summary>Pure helpers behind the Desktop Memory page (UI-free so they are unit tested).</summary>
    public static class MemoryPageData
    {
        public const string AllTypes = "Tất cả";
        public const int MaxChanges = 300;

        public static string Mb(long bytes) =>
            (bytes / 1048576.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";

        /// <summary>Totals value as text; -1 (unknown) becomes "không rõ".</summary>
        public static string BytesOrUnknown(long bytes) => bytes < 0 ? "không rõ" : Mb(bytes);

        /// <summary>Headline total: real memory on the device (Memory Profiler "Memory Usage On Device").</summary>
        public const string ResidentLabel = "Resident (trên máy)";

        /// <summary>The old "Tổng committed": allocated address space, including virtual reservations.</summary>
        public const string AllocatedLabel = "Allocated (ảo)";

        /// <summary>What each memory total means, in the order the report's overview lists them.</summary>
        public static readonly IReadOnlyList<(string Label, string Meaning)> TotalMeanings = new[]
        {
            (ResidentLabel, "RAM thật game đang chiếm trên máy, số Memory Profiler hiện ở \"Memory Usage On Device\". Android dựa vào số này để quyết định đóng app khi thiếu RAM — đây là con số cần giảm."),
            (AllocatedLabel, "Tổng vùng nhớ đã cấp phát hoặc đặt trước, kể cả phần chưa nằm trong RAM (Android Runtime/dalvik, thư viện .so, file được map). Luôn lớn hơn nhiều so với Resident; không dùng để đánh giá mức chiếm RAM."),
            ("Native", "Bộ nhớ C++ của Unity: asset đã load ở phía CPU (texture đọc/ghi, mesh, audio, animation, font), object của scene và các hệ thống engine. Asset thừa hoặc nhân đôi thường nằm ở đây."),
            ("Managed", "Heap C# của script: object, list, dictionary, string, cache. Tăng dần qua các lần chụp mà không giảm là dấu hiệu giữ tham chiếu (event chưa gỡ, static cache) hoặc rò rỉ."),
            ("Graphics", "Bộ nhớ đồ hoạ ước tính: texture, render texture, buffer mesh trên GPU. Trên điện thoại GPU dùng chung RAM, nên texture lớn hoặc không nén làm tăng thẳng Resident."),
            ("Untracked", "Phần Unity không theo dõi được: plugin native, SDK (quảng cáo, Firebase, analytics), driver đồ hoạ, thư viện hệ thống. Muốn giảm phải xem SDK nào đang chạy hoặc dùng công cụ của Android (dumpsys meminfo)."),
        };

        public const string AllocatedNote =
            "Allocated (ảo) gồm cả vùng nhớ ảo chỉ đặt trước như Android Runtime (dalvik) và file/thư viện được map, " +
            "nên lớn hơn nhiều so với bộ nhớ thật; Resident (trên máy) mới là số Memory Profiler hiện ở \"Memory Usage On Device\".";

        /// <summary>A group's allocated size, with its resident part when known, e.g. "120.0 MB (trên máy 80.0 MB)".</summary>
        public static string GroupText(long allocated, long resident) =>
            resident < 0 || allocated < 0 ? BytesOrUnknown(allocated) : $"{Mb(allocated)} (trên máy {Mb(resident)})";

        /// <summary>Totals in display order, Resident first: (label, bytes); -1 = unknown.</summary>
        public static IReadOnlyList<(string Label, long Bytes)> TotalsInOrder(MemoryTotals? t)
        {
            t ??= new MemoryTotals { nativeBytes = -1, managedBytes = -1, graphicsBytes = -1, untrackedBytes = -1, totalCommittedBytes = -1 };
            return new[]
            {
                (ResidentLabel, t.residentBytes),
                (AllocatedLabel, t.totalCommittedBytes),
                ("Native", t.nativeBytes),
                ("Managed", t.managedBytes),
                ("Graphics", t.graphicsBytes),
                ("Untracked", t.untrackedBytes),
            };
        }

        public static IReadOnlyList<MemoryRow> Rows(MemorySnapshotExport e)
        {
            var rows = (e.nativeObjects ?? new List<NativeObjectEntry>()).Where(o => o != null)
                .Select(o => new MemoryRow(o.type ?? "", o.name ?? "", o.bytes, o.persistent, o.dontDestroyOnLoad)).ToList();
            rows.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
            return rows;
        }

        public static IReadOnlyList<string> Types(IReadOnlyList<MemoryRow> rows) =>
            rows.Select(r => r.Type).Distinct(StringComparer.Ordinal).OrderBy(t => t, StringComparer.Ordinal).ToList();

        /// <summary>Filters rows (keeping their order). type null/empty/AllTypes = any; name is a case-insensitive substring.</summary>
        public static IReadOnlyList<MemoryRow> Filter(IReadOnlyList<MemoryRow> rows, string? type, string? name, CancellationToken ct = default)
        {
            var anyType = string.IsNullOrEmpty(type) || type == AllTypes;
            var needle = name?.Trim();
            var anyName = string.IsNullOrEmpty(needle);
            if (anyType && anyName) return rows;
            var result = new List<MemoryRow>();
            for (var i = 0; i < rows.Count; i++)
            {
                if ((i & 1023) == 0) ct.ThrowIfCancellationRequested();
                var r = rows[i];
                if (!anyType && !string.Equals(r.Type, type, StringComparison.Ordinal)) continue;
                if (!anyName && r.Name.IndexOf(needle!, StringComparison.OrdinalIgnoreCase) < 0) continue;
                result.Add(r);
            }
            return result;
        }

        /// <summary>Snapshots in name order with whether each still needs (re-)exporting.</summary>
        public static IReadOnlyList<SnapshotEntry> ListSnapshots(string sessionDir)
        {
            var dir = Path.Combine(sessionDir, Bravestars.Perf.ArtifactSchema.SnapshotsDir);
            if (!Directory.Exists(dir)) return Array.Empty<SnapshotEntry>();
            return Directory.GetFiles(dir, "*.snap").OrderBy(Path.GetFileName, StringComparer.Ordinal)
                .Select(s => new SnapshotEntry(s, Path.GetFileName(s), MemorySnapshotFile.IsStale(s))).ToList();
        }

        /// <summary>gameId from the session's meta.json, or null.</summary>
        public static string? GameIdOf(string sessionDir)
        {
            try
            {
                var path = Path.Combine(sessionDir, Bravestars.Perf.ArtifactSchema.MetaFile);
                if (!File.Exists(path)) return null;
                return JsonNode.Parse(File.ReadAllText(path)) is JsonObject o && o["gameId"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        }

        /// <summary>First-to-last diff plus leak suspects; null with fewer than two exports.</summary>
        public static LeakData? Leaks(IReadOnlyList<MemorySnapshotExport> ordered)
        {
            if (ordered.Count < 2) return null;
            var diff = MemoryAnalysis.Diff(ordered[0], ordered[^1]);
            var all = new List<DeltaRow>();
            void Add(string kind, IReadOnlyList<ObjectDelta> l) =>
                all.AddRange(l.Select(d => new DeltaRow(kind, d.Type, d.Name, d.CountBefore, d.CountAfter, d.BytesBefore, d.BytesAfter)));
            Add("Mới", diff.Added); Add("Tăng", diff.Grown); Add("Giảm", diff.Shrunk); Add("Mất", diff.Removed);
            var ranked = all.OrderByDescending(d => Math.Abs(d.Delta)).ToList();
            return new LeakData(ranked.Take(MaxChanges).ToList(), MemoryAnalysis.DetectLeaks(ordered), ranked.Count);
        }
    }
}

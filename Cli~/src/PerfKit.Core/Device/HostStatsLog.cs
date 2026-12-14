using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Settings;

namespace PerfKit.Cli.Device
{
    /// <summary>One host-side sample. Null = not available on this device / this read.</summary>
    public readonly record struct HostStatsRow(long UnixMs, double? TotalCpuPct, double? GpuBusyPct, int? GpuMhz)
    {
        public bool HasValue => TotalCpuPct != null || GpuBusyPct != null || GpuMhz != null;
    }

    /// <summary>
    /// host_stats.csv contract (read by the analyzer): <c>unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz</c>. unix_ms is the host
    /// UTC time when the adb read returned (as in gpubusy.csv); an empty field means not available; invariant culture,
    /// percentages as "0.0#", gpu_mhz an integer. The rolling logs use the same format.
    /// </summary>
    public static class HostStatsCsv
    {
        public const string FileName = "host_stats.csv";
        public const string Header = "unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz";

        public static string Format(HostStatsRow r) =>
            r.UnixMs.ToString(CultureInfo.InvariantCulture) + "," +
            Pct(r.TotalCpuPct) + "," +
            Pct(r.GpuBusyPct) + "," +
            (r.GpuMhz?.ToString(CultureInfo.InvariantCulture) ?? "");

        static string Pct(double? v) => v is { } x && !double.IsNaN(x) ? x.ToString("0.0#", CultureInfo.InvariantCulture) : "";

        /// <summary>False for the header, a truncated last line (log appended while read) or anything malformed.</summary>
        public static bool TryParse(string line, out HostStatsRow row)
        {
            row = default;
            var f = line.TrimEnd('\r').Split(',');
            if (f.Length != 4 || !long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
                return false;
            if (!TryField(f[1], out var cpu) || !TryField(f[2], out var busy) || !TryField(f[3], out var mhz))
                return false;
            row = new HostStatsRow(ms, cpu, busy, mhz == null ? null : (int)Math.Round(mhz.Value));
            return true;
        }

        static bool TryField(string text, out double? value)
        {
            value = null;
            if (text.Length == 0) return true;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || double.IsNaN(v)) return false;
            value = v;
            return true;
        }

        /// <summary>Rows of a CSV, shared-read so a sampler can keep appending meanwhile.</summary>
        public static List<HostStatsRow> Read(string path)
        {
            var list = new List<HostStatsRow>();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) != null)
                if (TryParse(line, out var row))
                    list.Add(row);
            return list;
        }

        /// <summary>Rows with <paramref name="fromMs"/> ≤ unix_ms ≤ <paramref name="toMs"/>, sorted, duplicates removed.</summary>
        public static IReadOnlyList<HostStatsRow> Slice(IEnumerable<HostStatsRow> rows, long fromMs, long toMs) =>
            rows.Where(r => r.UnixMs >= fromMs && r.UnixMs <= toMs)
                .GroupBy(r => r.UnixMs).Select(g => g.First())
                .OrderBy(r => r.UnixMs)
                .ToList();

        /// <summary>Writes the file (atomically) only when at least one row has a value; returns whether it was written.</summary>
        public static bool Write(string path, IReadOnlyList<HostStatsRow> rows)
        {
            if (!rows.Any(r => r.HasValue)) return false;
            var sb = new StringBuilder();
            sb.Append(Header).Append('\n');
            foreach (var r in rows) sb.Append(Format(r)).Append('\n');
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
            return true;
        }

        /// <summary>
        /// Unix-ms range of a session from meta.json: startTimeUtc … endTimeUtc, else start + durationSeconds, else until
        /// <paramref name="nowMs"/>; widened by <paramref name="margin"/> on both sides. Null without a readable start.
        /// </summary>
        public static (long FromMs, long ToMs)? SessionRange(JsonObject meta, long nowMs, TimeSpan margin)
        {
            var start = Time(meta["startTimeUtc"]);
            if (start == null) return null;
            var startMs = start.Value.ToUnixTimeMilliseconds();
            long endMs;
            if (Time(meta["endTimeUtc"]) is { } end)
                endMs = end.ToUnixTimeMilliseconds();
            else if (meta["durationSeconds"] is JsonValue d && d.GetValueKind() == JsonValueKind.Number && d.GetValue<double>() > 0)
                endMs = startMs + (long)(d.GetValue<double>() * 1000);
            else
                endMs = nowMs;
            if (endMs < startMs) endMs = startMs;
            var m = (long)margin.TotalMilliseconds;
            return (startMs - m, endMs + m);
        }

        static DateTimeOffset? Time(JsonNode? node) =>
            node is JsonValue v && v.GetValueKind() == JsonValueKind.String &&
            DateTimeOffset.TryParse(v.GetValue<string>(), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t
                : null;
    }

    /// <summary>Where the pulled sessions' host_stats.csv come from: the rolling log of the phone they were pulled from.</summary>
    public sealed record HostStatsTarget(HostStatsLog Log, string DeviceKey);

    /// <summary>
    /// Per-device rolling log of host-side samples: &lt;dir&gt;/&lt;device key&gt;/host_stats_yyyyMMdd.csv (UTC day), same
    /// columns as host_stats.csv. Default dir is "host-stats" next to the Desktop settings.json. Files older than
    /// <see cref="Retention"/> are pruned. Thread-safe for concurrent samplers.
    /// </summary>
    public sealed class HostStatsLog
    {
        public static readonly TimeSpan Retention = TimeSpan.FromDays(7);
        public static readonly TimeSpan SessionMargin = TimeSpan.FromSeconds(5);
        const string FilePrefix = "host_stats_";
        const string DayFormat = "yyyyMMdd";

        static readonly object WriteGate = new();

        public HostStatsLog(string directory) => Directory = directory;

        public string Directory { get; }

        public static string DefaultDirectory() =>
            Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath())!, "host-stats");

        public string FileFor(string deviceKey, DateTime utcDay) =>
            Path.Combine(Directory, ArtifactSchema.SanitizeFolderName(deviceKey),
                FilePrefix + utcDay.ToString(DayFormat, CultureInfo.InvariantCulture) + ".csv");

        public void Append(string deviceKey, HostStatsRow row)
        {
            var path = FileFor(deviceKey, DateTimeOffset.FromUnixTimeMilliseconds(row.UnixMs).UtcDateTime);
            lock (WriteGate)
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream, new UTF8Encoding(false));
                if (stream.Length == 0) writer.Write(HostStatsCsv.Header + "\n");
                writer.Write(HostStatsCsv.Format(row) + "\n");
            }
        }

        /// <summary>Rows of one device between two unix-ms instants (inclusive), reading only the day files that overlap.</summary>
        public IReadOnlyList<HostStatsRow> ReadRange(string deviceKey, long fromMs, long toMs)
        {
            var rows = new List<HostStatsRow>();
            if (toMs < fromMs) return rows;
            var day = DateTimeOffset.FromUnixTimeMilliseconds(fromMs).UtcDateTime.Date;
            var last = DateTimeOffset.FromUnixTimeMilliseconds(toMs).UtcDateTime.Date;
            for (; day <= last; day = day.AddDays(1))
            {
                var path = FileFor(deviceKey, day);
                if (File.Exists(path)) rows.AddRange(HostStatsCsv.Read(path));
            }
            return HostStatsCsv.Slice(rows, fromMs, toMs);
        }

        /// <summary>
        /// Writes &lt;session&gt;/host_stats.csv from the rows overlapping the session (meta.json range ± 5 s). Returns the
        /// number of rows written; 0 when the session has no readable start or no row has a value (no file then).
        /// </summary>
        public int WriteSessionFile(string sessionDir, string deviceKey, long nowMs)
        {
            var metaPath = Path.Combine(sessionDir, ArtifactSchema.MetaFile);
            if (!File.Exists(metaPath)) return 0;
            JsonObject? meta;
            try { meta = JsonNode.Parse(File.ReadAllText(metaPath)) as JsonObject; }
            catch (JsonException) { return 0; }
            if (meta == null || HostStatsCsv.SessionRange(meta, nowMs, SessionMargin) is not { } range) return 0;
            var rows = ReadRange(deviceKey, range.FromMs, range.ToMs);
            return HostStatsCsv.Write(Path.Combine(sessionDir, HostStatsCsv.FileName), rows) ? rows.Count : 0;
        }

        /// <summary>Deletes day files older than <see cref="Retention"/> (and emptied device folders). Returns how many files went.</summary>
        public int Prune(DateTime nowUtc)
        {
            if (!System.IO.Directory.Exists(Directory)) return 0;
            var oldest = nowUtc.Date - Retention;
            var deleted = 0;
            foreach (var deviceDir in System.IO.Directory.EnumerateDirectories(Directory))
            {
                foreach (var file in System.IO.Directory.EnumerateFiles(deviceDir, FilePrefix + "*.csv"))
                {
                    var name = Path.GetFileNameWithoutExtension(file)[FilePrefix.Length..];
                    if (!DateTime.TryParseExact(name, DayFormat, CultureInfo.InvariantCulture,
                            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) || day >= oldest)
                        continue;
                    try { File.Delete(file); deleted++; }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use; next prune */ }
                }
                try
                {
                    if (!System.IO.Directory.EnumerateFileSystemEntries(deviceDir).Any())
                        System.IO.Directory.Delete(deviceDir);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return deleted;
        }
    }
}

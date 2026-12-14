using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;

namespace PerfKit.Cli.Data
{
    /// <summary>frames.csv loaded column-wise. Missing values (empty fields, unknown columns) are NaN.</summary>
    public sealed class FrameTable
    {
        readonly Dictionary<string, double[]> columns;

        FrameTable(int count, Dictionary<string, double[]> columns, int[] flags)
        {
            Count = count;
            this.columns = columns;
            Flags = flags;
        }

        public int Count { get; }
        public int[] Flags { get; }

        public bool Has(string column) => columns.ContainsKey(column) && columns[column].Any(v => !double.IsNaN(v));

        /// <summary>The column, or an all-NaN array when absent.</summary>
        public double[] Column(string name) => columns.TryGetValue(name, out var c) ? c : Enumerable.Repeat(double.NaN, Count).ToArray();

        public static FrameTable Load(string path)
        {
            using var reader = new StreamReader(path);
            var header = reader.ReadLine() ?? throw new CliException($"{path} is empty.");
            var names = header.Split(',');
            var lists = names.Select(_ => new List<double>(4096)).ToArray();

            string? line;
            while ((line = reader.ReadLine()) != null)
            {
                if (line.Length == 0)
                    continue;
                var fields = line.Split(',');
                if (fields.Length != names.Length)
                    continue; // truncated last line (app killed mid-write)
                for (var i = 0; i < names.Length; i++)
                {
                    lists[i].Add(fields[i].Length == 0
                        ? double.NaN
                        : double.TryParse(fields[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN);
                }
            }

            var count = lists.Length == 0 ? 0 : lists[0].Count;
            var dict = new Dictionary<string, double[]>(StringComparer.Ordinal);
            for (var i = 0; i < names.Length; i++)
                dict[names[i].Trim()] = lists[i].ToArray();

            var flags = dict.TryGetValue("flags", out var f)
                ? f.Select(x => double.IsNaN(x) ? 0 : (int)x).ToArray()
                : new int[count];
            return new FrameTable(count, dict, flags);
        }
    }

    /// <summary>Everything the analyzer needs from one session folder.</summary>
    public sealed class SessionData
    {
        public required string Directory { get; init; }
        public required JsonObject Meta { get; init; }
        public FrameTable? Frames { get; init; }
        public List<JsonObject> Events { get; init; } = new();
        public JsonObject? Steps { get; init; }
        /// <summary>errors.jsonl: "error" lines (first occurrence) and "count" lines (totals at the end).</summary>
        public List<JsonObject> Errors { get; init; } = new();
        public bool HasErrorsFile { get; init; }
        /// <summary>watchdog.jsonl: freeze.detected / freeze.ongoing / freeze.ended / freeze.screenshots.</summary>
        public List<JsonObject> Watchdog { get; init; } = new();
        /// <summary>exit.json: how this session's process ended (written on the next launch).</summary>
        public JsonObject? Exit { get; init; }
        /// <summary>Relative paths ("snapshots/01_loop_10.snap") of files in the artifact sub-folders.</summary>
        public List<ArtifactFile> Files { get; init; } = new();
        public List<string> LoadWarnings { get; init; } = new();
        /// <summary>gpubusy.csv (perfkit gpubusy, read on the host): host UTC time and Adreno busy %, file order; null without a file.</summary>
        public List<GpuBusySample>? GpuBusy { get; init; }
        public string? GpuBusyFile { get; init; }
        /// <summary>host_stats.csv (read over adb by PerfKit Desktop while the game measured); null without a file.</summary>
        public List<HostStatsSample>? HostStats { get; init; }

        public string? MetaString(string name) => Meta[name]?.GetValueKind() == JsonValueKind.String ? Meta[name]!.GetValue<string>() : null;
        public bool MetaBool(string name) => Meta[name]?.GetValueKind() == JsonValueKind.True;
        public string? DeviceString(string name) => Meta["device"]?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : null;
        public double? DeviceNumber(string name) => Meta["device"]?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;

        /// <summary>
        /// <paramref name="gpuBusyPath"/>: a gpubusy.csv elsewhere; by default the one in the session folder is used when present.
        /// </summary>
        public static SessionData Load(string directory, string? gpuBusyPath = null)
        {
            var metaPath = Path.Combine(directory, ArtifactSchema.MetaFile);
            if (!File.Exists(metaPath))
                throw new CliException($"{directory} has no {ArtifactSchema.MetaFile}.");

            JsonObject meta;
            try
            {
                meta = JsonNode.Parse(File.ReadAllText(metaPath)) as JsonObject
                       ?? throw new CliException($"{metaPath} is not a JSON object.");
            }
            catch (JsonException e)
            {
                throw new CliException($"{metaPath} is not valid JSON ({e.Message}). The session cannot be analyzed.");
            }
            var warnings = new List<string>();

            var schema = meta["schemaVersion"] is JsonValue sv && sv.TryGetValue<int>(out var s) ? s : 0;
            if (schema > ArtifactSchema.SchemaVersion)
                warnings.Add($"Session schema {schema} is newer than this CLI ({ArtifactSchema.SchemaVersion}); update perfkit.");

            FrameTable? frames = null;
            var framesPath = Path.Combine(directory, ArtifactSchema.FramesFile);
            if (File.Exists(framesPath))
                frames = FrameTable.Load(framesPath);
            else
                warnings.Add("frames.csv missing: frame statistics unavailable.");

            var events = ReadJsonLines(Path.Combine(directory, ArtifactSchema.EventsFile));

            JsonObject? steps = null;
            var stepsPath = Path.Combine(directory, ArtifactSchema.StepsFile);
            if (File.Exists(stepsPath))
            {
                // Written at the end of a run; a crash or kill mid-write leaves it truncated.
                try { steps = JsonNode.Parse(File.ReadAllText(stepsPath)) as JsonObject; }
                catch (JsonException) { warnings.Add("steps.json is not valid JSON (app killed while writing?): step and loop results unavailable."); }

            }
            JsonObject? exit = null;
            var exitPath = Path.Combine(directory, ArtifactSchema.ExitFile);
            if (File.Exists(exitPath))
            {
                try { exit = JsonNode.Parse(File.ReadAllText(exitPath)) as JsonObject; }
                catch (JsonException) { warnings.Add("exit.json is not valid JSON."); }
            }

            List<GpuBusySample>? gpuBusy = null;
            string? gpuBusyFile = null;
            if (gpuBusyPath != null && !File.Exists(gpuBusyPath))
                throw new CliException($"{gpuBusyPath} does not exist.");
            gpuBusyPath ??= Path.Combine(directory, GpuBusySample.FileName);
            if (File.Exists(gpuBusyPath))
            {
                gpuBusy = GpuBusySample.Load(gpuBusyPath);
                gpuBusyFile = Path.GetFullPath(gpuBusyPath);
            }

            List<HostStatsSample>? hostStats = null;
            var hostPath = Path.Combine(directory, HostStatsSample.FileName);
            if (File.Exists(hostPath))
            {
                hostStats = HostStatsSample.Load(hostPath);
                // its GPU busy column stands in for gpubusy.csv when that file is absent
                if (gpuBusy == null && hostStats.Any(h => h.GpuBusyPct != null))
                {
                    gpuBusy = hostStats.Where(h => h.GpuBusyPct != null).Select(h => new GpuBusySample(h.UnixMs, h.GpuBusyPct!.Value)).ToList();
                    gpuBusyFile = Path.GetFullPath(hostPath);
                }
            }

            var errorsPath = Path.Combine(directory, ArtifactSchema.ErrorsFile);
            if (meta["endTimeUtc"] == null)
                warnings.Add("Session has no end time: the app was probably killed or crashed while measuring" +
                              (exit != null ? " (see exit.json)." : ". Launch the app again to record how it ended (exit.json)."));

            return new SessionData
            {
                Directory = directory,
                Meta = meta,
                Frames = frames,
                Events = events,
                Steps = steps,
                Errors = ReadJsonLines(errorsPath),
                HasErrorsFile = File.Exists(errorsPath),
                Watchdog = ReadJsonLines(Path.Combine(directory, ArtifactSchema.WatchdogFile)),
                Exit = exit,
                Files = ListFiles(directory),
                LoadWarnings = warnings,
                GpuBusy = gpuBusy,
                GpuBusyFile = gpuBusyFile,
                HostStats = hostStats,
            };
        }

        /// <summary>One JSON object per line; a truncated last line (app killed mid-write) is skipped.</summary>
        static List<JsonObject> ReadJsonLines(string path)
        {
            var list = new List<JsonObject>();
            if (!File.Exists(path))
                return list;
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    if (JsonNode.Parse(line) is JsonObject o)
                        list.Add(o);
                }
                catch (JsonException)
                {
                    // truncated line
                }
            }
            return list;
        }

        static List<ArtifactFile> ListFiles(string directory)
        {
            var files = new List<ArtifactFile>();
            foreach (var sub in new[] { ArtifactSchema.SnapshotsDir, ArtifactSchema.ScreenshotsDir, ArtifactSchema.ProfilerDir })
            {
                var dir = Path.Combine(directory, sub);
                if (!System.IO.Directory.Exists(dir))
                    continue;
                foreach (var file in System.IO.Directory.GetFiles(dir).OrderBy(f => f, StringComparer.Ordinal))
                    files.Add(new ArtifactFile(sub, sub + "/" + Path.GetFileName(file), new FileInfo(file).Length));
            }
            var trace = Path.Combine(directory, ArtifactSchema.AnrTraceFile);
            if (File.Exists(trace))
                files.Add(new ArtifactFile("trace", ArtifactSchema.AnrTraceFile, new FileInfo(trace).Length));
            return files;
        }
    }

    public sealed record ArtifactFile(string Kind, string Path, long Bytes);

    /// <summary>One line of gpubusy.csv: <c>unix_ms,busy_pct</c> (host UTC time when the read returned).</summary>
    public readonly record struct GpuBusySample(long UnixMs, double BusyPct)
    {
        public const string FileName = "gpubusy.csv";
        public const string Header = "unix_ms,busy_pct";

        /// <summary>Header and malformed lines (a truncated last line after Ctrl+C) are skipped.</summary>
        public static List<GpuBusySample> Load(string path)
        {
            var list = new List<GpuBusySample>();
            foreach (var line in File.ReadLines(path))
            {
                var comma = line.IndexOf(',');
                if (comma <= 0)
                    continue;
                if (long.TryParse(line.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms) &&
                    double.TryParse(line.AsSpan(comma + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var pct) &&
                    !double.IsNaN(pct))
                    list.Add(new GpuBusySample(ms, pct));
            }
            return list;
        }

        /// <summary>The node answered "busy total" (also "0 0": readable, the GPU had no window yet / was off).</summary>
        public static bool IsKgslLine(string text)
        {
            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 && parts.All(p => long.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out _));
        }

        /// <summary>
        /// Busy % from <c>/sys/class/kgsl/kgsl-3d0/gpubusy</c> ("busy total", µs); null when the text is not two
        /// integers or the window is empty.
        /// </summary>
        public static double? Parse(string text)
        {
            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 ||
                !long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var busy) ||
                !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var total) ||
                total <= 0 || busy < 0)
                return null;
            return Math.Min(100.0, busy * 100.0 / total);
        }
    }

    public static class SessionLocator
    {
        /// <summary>The folder itself when it holds meta.json, otherwise the newest session below it.</summary>
        public static string Resolve(string? path, Action<string>? log = null)
        {
            path = Path.GetFullPath(path ?? "perf-data");
            if (File.Exists(Path.Combine(path, ArtifactSchema.MetaFile)))
                return path;
            if (!System.IO.Directory.Exists(path))
                throw new CliException($"{path} does not exist.");

            var newest = FindSessions(path).OrderByDescending(s => s.StartUtc).FirstOrDefault()
                         ?? throw new CliException($"No session (folder with {ArtifactSchema.MetaFile}) found under {path}.");
            log?.Invoke($"Using newest session: {newest.Directory}");
            return newest.Directory;
        }

        public sealed record SessionInfo(string Directory, DateTime StartUtc, JsonObject Meta);

        public static List<SessionInfo> FindSessions(string root)
        {
            var result = new List<SessionInfo>();
            foreach (var metaPath in System.IO.Directory.EnumerateFiles(root, ArtifactSchema.MetaFile, SearchOption.AllDirectories))
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(metaPath)) is not JsonObject meta)
                        continue;
                    var start = DateTime.TryParse(meta["startTimeUtc"]?.GetValue<string>(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var s)
                        ? s
                        : File.GetLastWriteTimeUtc(metaPath);
                    result.Add(new SessionInfo(Path.GetDirectoryName(metaPath)!, start, meta));
                }
                catch (JsonException)
                {
                    // not a session
                }
            }
            return result;
        }
    }
}

namespace PerfKit.Cli.Data
{
    /// <summary>
    /// One line of host_stats.csv: <c>unix_ms,total_cpu_pct,gpu_busy_pct,gpu_mhz</c> (host UTC time when the adb read
    /// returned; empty field = not available). Columns are looked up by header name.
    /// </summary>
    public readonly record struct HostStatsSample(long UnixMs, double? TotalCpuPct, double? GpuBusyPct, double? GpuMhz)
    {
        public const string FileName = "host_stats.csv";

        public static List<HostStatsSample> Load(string path)
        {
            var list = new List<HostStatsSample>();
            int ms = -1, cpu = -1, busy = -1, mhz = -1;
            foreach (var line in File.ReadLines(path))
            {
                var f = line.Split(',');
                if (ms < 0)
                {
                    ms = Array.IndexOf(f, "unix_ms");
                    cpu = Array.IndexOf(f, "total_cpu_pct");
                    busy = Array.IndexOf(f, "gpu_busy_pct");
                    mhz = Array.IndexOf(f, "gpu_mhz");
                    if (ms < 0)
                        return list;
                    continue;
                }
                if (ms >= f.Length || !long.TryParse(f[ms], NumberStyles.Integer, CultureInfo.InvariantCulture, out var unix))
                    continue;
                double? Col(int i) => i >= 0 && i < f.Length && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && !double.IsNaN(v) ? v : null;
                list.Add(new HostStatsSample(unix, Col(cpu), Col(busy), Col(mhz)));
            }
            return list;
        }
    }
}

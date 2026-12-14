using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PerfKit.Cli.Output
{
    /// <summary>An event drawn as a vertical marker on the time charts of report.html.</summary>
    public sealed record ChartEvent(double Time, string Id, string Label);

    /// <summary>
    /// Which events become chart markers. Source, first found: --chart-events "a,b" → --report-config &lt;file&gt; →
    /// perfkit.report.json next to the --budget file, in the current folder, or in Assets/PerfKit/ → <see cref="Default"/>.
    /// The file: <c>{ "chartEvents": ["level.started", "level.*", "mark"] }</c>; "x.*" matches every id starting with "x.".
    /// </summary>
    public static class ChartEvents
    {
        public const string ConfigFileName = "perfkit.report.json";
        public static readonly string[] Default = { "mark", "scene.loaded", "level.started", "level.finished" };

        /// <summary>More markers than this make the charts unreadable; the first ones in time are kept.</summary>
        public const int MaxMarkers = 300;

        /// <summary>Fields shown after the id, first present wins (e.g. "level.started · level 10").</summary>
        static readonly string[] LabelFields = { "label", "level", "scene", "step", "result", "from", "reason" };

        public static (IReadOnlyList<string> Ids, string Source) Resolve(string? cliList, string? configPath, string? budgetPath)
        {
            if (!string.IsNullOrWhiteSpace(cliList))
                return (Split(cliList), "--chart-events");

            if (configPath != null)
            {
                if (!File.Exists(configPath))
                    throw new CliException($"--report-config '{configPath}' does not exist.");
                return (Load(configPath), configPath);
            }

            var candidates = new List<string>();
            if (budgetPath != null && Path.GetDirectoryName(Path.GetFullPath(budgetPath)) is { } budgetDir)
                candidates.Add(Path.Combine(budgetDir, ConfigFileName));
            candidates.Add(ConfigFileName);
            candidates.Add(Path.Combine("Assets", "PerfKit", ConfigFileName));
            foreach (var path in candidates)
            {
                if (File.Exists(path))
                    return (Load(path), Path.GetFullPath(path));
            }
            return (Default, "default");
        }

        public static IReadOnlyList<string> Load(string path)
        {
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
                if (root?["chartEvents"] is not JsonArray array)
                    throw new CliException($"{path}: missing \"chartEvents\" array.");
                return array.Select(n => n?.ToString().Trim() ?? "").Where(s => s.Length > 0).ToList();
            }
            catch (JsonException e)
            {
                throw new CliException($"{path}: {e.Message}");
            }
        }

        public static List<ChartEvent> Select(IEnumerable<JsonObject> events, IReadOnlyList<string> ids)
        {
            var result = new List<ChartEvent>();
            if (ids.Count == 0)
                return result;
            foreach (var ev in events)
            {
                var id = ev["id"]?.ToString();
                if (id == null || !Matches(id, ids) || ev["t"] is not JsonValue tv || tv.GetValueKind() != JsonValueKind.Number)
                    continue;
                result.Add(new ChartEvent(tv.GetValue<double>(), id, Label(id, ev)));
                if (result.Count >= MaxMarkers)
                    break;
            }
            return result;
        }

        /// <summary>The configured entry an id matches (its position fixes the marker colour), or null.</summary>
        public static string? MatchingEntry(string id, IReadOnlyList<string> ids)
        {
            foreach (var pattern in ids)
            {
                if (pattern.EndsWith(".*", StringComparison.Ordinal)
                        ? id.StartsWith(pattern[..^1], StringComparison.Ordinal)
                        : string.Equals(id, pattern, StringComparison.Ordinal))
                    return pattern;
            }
            return null;
        }

        static bool Matches(string id, IReadOnlyList<string> ids) => MatchingEntry(id, ids) != null;

        static string Label(string id, JsonObject ev)
        {
            foreach (var field in LabelFields)
            {
                if (ev[field] is not JsonValue v)
                    continue;
                var text = v.GetValueKind() == JsonValueKind.Number
                    ? v.GetValue<double>().ToString("0.##", CultureInfo.InvariantCulture)
                    : v.ToString();
                if (text.Length == 0)
                    continue;
                return id == "mark" ? text : id + " · " + (field is "label" or "scene" or "step" ? text : field + " " + text);
            }
            return id;
        }

        static IReadOnlyList<string> Split(string list) =>
            list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}

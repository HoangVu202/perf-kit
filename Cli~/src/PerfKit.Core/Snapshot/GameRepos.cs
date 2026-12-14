using System.Text.Json.Nodes;

namespace PerfKit.Cli.Snapshot
{
    /// <summary>Maps a game id to the Unity repo that holds its Assets (used to enrich memory findings and run Claude).</summary>
    public static class GameRepos
    {
        public static string? RepoFor(string? gameId, IReadOnlyDictionary<string, string> map)
        {
            if (string.IsNullOrEmpty(gameId)) return null;
            return map.TryGetValue(gameId, out var path) && !string.IsNullOrWhiteSpace(path) ? path : null;
        }

        /// <summary>
        /// Repo for one session: the user's mapping for its gameId first; otherwise the project the build was made from
        /// (meta.json "projectPath", written by PerfKit builds) when that folder exists on this machine and is the same
        /// Unity project (ProjectSettings.asset with the session's productName). Null when neither applies.
        /// </summary>
        public static string? RepoForSession(string? sessionDir, IReadOnlyDictionary<string, string> map)
        {
            if (string.IsNullOrEmpty(sessionDir)) return null;
            var meta = ReadMeta(sessionDir);
            return RepoFor(Str(meta, "gameId"), map) ?? BuildProject(Str(meta, "projectPath"), Str(meta, "productName"));
        }

        /// <summary><paramref name="projectPath"/> when it is a Unity project on this machine whose product name matches, else null.</summary>
        public static string? BuildProject(string? projectPath, string? productName)
        {
            if (string.IsNullOrWhiteSpace(projectPath)) return null;
            try
            {
                var full = Path.GetFullPath(projectPath);
                var settings = Path.Combine(full, "ProjectSettings", "ProjectSettings.asset");
                if (!File.Exists(settings)) return null;
                if (!string.IsNullOrEmpty(productName) && ProductNameOf(settings) != productName) return null;
                return full;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>The productName line of ProjectSettings.asset (YAML quotes removed), or null.</summary>
        static string? ProductNameOf(string projectSettingsPath)
        {
            foreach (var raw in File.ReadLines(projectSettingsPath))
            {
                var line = raw.Trim();
                if (!line.StartsWith("productName:", StringComparison.Ordinal)) continue;
                var value = line["productName:".Length..].Trim();
                if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                    value = value[1..^1];
                return value;
            }
            return null;
        }

        static JsonObject? ReadMeta(string sessionDir)
        {
            try
            {
                var path = Path.Combine(sessionDir, Bravestars.Perf.ArtifactSchema.MetaFile);
                return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        }

        static string? Str(JsonObject? o, string key) =>
            o?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }
}

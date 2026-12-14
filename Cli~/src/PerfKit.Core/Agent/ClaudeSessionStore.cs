using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PerfKit.Cli.Agent
{
    /// <summary>The Claude Code conversation that last analysed a measuring session (one per analysis kind / baseline).</summary>
    public sealed record ClaudeSessionRecord(string Id, string WorkingDir, DateTime UpdatedUtc, bool InTerminal);

    /// <summary>
    /// Remembers, inside the measuring session folder (claude-sessions.json), which Claude conversation analysed it, so the
    /// next click can resume it instead of starting over. A record is offered only while Claude Code still has the
    /// transcript for the same working directory (resume needs both).
    /// </summary>
    public static class ClaudeSessionStore
    {
        public const string FileName = "claude-sessions.json";
        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public static string Key(AnalysisKind kind, string? baselineDir) => kind switch
        {
            AnalysisKind.Memory => "memory",
            AnalysisKind.Comparison => "compare:" + ClaudeAnalysisWorkflow.SessionIdOf(baselineDir ?? ""),
            _ => "session",
        };

        /// <summary>Claude Code stores transcripts under ~/.claude/projects/&lt;working dir with every non-alphanumeric as '-'&gt;.</summary>
        public static string ProjectFolderName(string workingDir) =>
            Regex.Replace(Path.GetFullPath(workingDir).TrimEnd('\\', '/'), "[^A-Za-z0-9]", "-");

        public static string DefaultClaudeHome() =>
            Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR") is { Length: > 0 } dir
                ? dir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        public static ClaudeSessionRecord? Find(string sessionDir, AnalysisKind kind, string? baselineDir, string workingDir,
            string? claudeHome = null)
        {
            if (!Read(sessionDir).TryGetValue(Key(kind, baselineDir), out var record)) return null;
            if (!SamePath(record.WorkingDir, workingDir)) return null;
            var transcript = Path.Combine(claudeHome ?? DefaultClaudeHome(), "projects", ProjectFolderName(workingDir), record.Id + ".jsonl");
            return File.Exists(transcript) ? record : null;
        }

        public static void Save(string sessionDir, AnalysisKind kind, string? baselineDir, ClaudeSessionRecord record)
        {
            var all = Read(sessionDir);
            all[Key(kind, baselineDir)] = record;
            var path = Path.Combine(sessionDir, FileName);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json), new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }

        static Dictionary<string, ClaudeSessionRecord> Read(string sessionDir)
        {
            var path = Path.Combine(sessionDir, FileName);
            try
            {
                return File.Exists(path)
                    ? JsonSerializer.Deserialize<Dictionary<string, ClaudeSessionRecord>>(File.ReadAllText(path), Json) ?? new()
                    : new();
            }
            catch (Exception e) when (e is JsonException or IOException or NotSupportedException)
            {
                return new();
            }
        }

        static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }
    }
}

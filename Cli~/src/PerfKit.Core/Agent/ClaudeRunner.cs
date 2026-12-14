using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PerfKit.Cli.Agent
{
    public enum ClaudeStatus { Ready, NotInstalled, Error }

    public abstract record ClaudeEvent;
    public sealed record Init(string SessionId) : ClaudeEvent;
    public sealed record Text(string Delta) : ClaudeEvent;
    public sealed record Done(string? FinalText, bool IsError) : ClaudeEvent;

    /// <summary>Runs the locally installed Claude Code CLI read-only and parses its stream-json output.</summary>
    public static class ClaudeRunner
    {
        public const string AllowedTools = "Read,Grep,Glob,Bash(perfkit analyze:*),Bash(perfkit report:*),Bash(perfkit validate:*),Bash(perfkit list:*)";

        /// <summary>Explicitly denied even if user/project .claude/settings*.json allow them (deny beats allow).</summary>
        public const string DisallowedTools = "Edit,Write,NotebookEdit";

        /// <summary>Overrides a settings defaultMode such as acceptEdits/bypassPermissions.</summary>
        public const string PermissionMode = "default";

        /// <summary>Shown when the resolved claude is a .cmd/.bat shim, which is never launched.</summary>
        public const string BatchShimMessage = "Hãy cài Claude Code bản native (claude.exe) hoặc chọn đường dẫn tới claude.exe trong cài đặt";

        public static bool IsBatchShim(string path) =>
            path.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bat", StringComparison.OrdinalIgnoreCase);

        /// <summary>Finds <c>claude</c> (configured path, else PATH) and asks it for <c>--version</c>.</summary>
        public static (ClaudeStatus Status, string? Version, string? Path) Detect(string? configuredPath)
        {
            var path = !string.IsNullOrWhiteSpace(configuredPath)
                ? (File.Exists(configuredPath) ? configuredPath : null)
                : FindOnPath();
            if (path == null) return (ClaudeStatus.NotInstalled, null, null);
            if (IsBatchShim(path)) return (ClaudeStatus.Error, null, path); // reason: BatchShimMessage
            try
            {
                var psi = new ProcessStartInfo(path)
                {
                    UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                };
                psi.ArgumentList.Add("--version");
                using var p = Process.Start(psi);
                if (p == null) return (ClaudeStatus.Error, null, path);
                var stdout = p.StandardOutput.ReadToEndAsync();
                var stderr = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(15000))
                {
                    try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    return (ClaudeStatus.Error, null, path);
                }
                var version = stdout.GetAwaiter().GetResult().Trim();
                stderr.GetAwaiter().GetResult();
                return p.ExitCode == 0 && version.Length > 0
                    ? (ClaudeStatus.Ready, version, path)
                    : (ClaudeStatus.Error, null, path);
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                return (ClaudeStatus.Error, null, path);
            }
        }

        /// <summary>Searches every PATH dir for the native binary first; a Windows claude.cmd shim is only a fallback.</summary>
        public static string? FindOnPath(string? pathVariable = null)
        {
            var dirs = (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "")
                .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            var names = OperatingSystem.IsWindows() ? new[] { "claude.exe", "claude.cmd" } : new[] { "claude" };
            foreach (var name in names)
                foreach (var dir in dirs)
                {
                    try
                    {
                        var candidate = System.IO.Path.Combine(dir.Trim('"'), name);
                        if (File.Exists(candidate)) return candidate;
                    }
                    catch (ArgumentException) { }
                }
            return null;
        }

        /// <param name="newSessionId">Fixed id for a new conversation (--session-id) so it can be resumed later.</param>
        public static IReadOnlyList<string> BuildArgs(string prompt, string? resumeSessionId, string? appendSystemPrompt = null, string? newSessionId = null)
        {
            var args = new List<string> { "-p", prompt, "--output-format", "stream-json", "--verbose",
                "--allowedTools", AllowedTools, "--disallowedTools", DisallowedTools, "--permission-mode", PermissionMode };
            if (!string.IsNullOrEmpty(appendSystemPrompt)) { args.Add("--append-system-prompt"); args.Add(appendSystemPrompt); }
            if (!string.IsNullOrEmpty(resumeSessionId)) { args.Add("--resume"); args.Add(resumeSessionId); }
            else if (!string.IsNullOrEmpty(newSessionId)) { args.Add("--session-id"); args.Add(newSessionId); }
            return args;
        }

        public static string OutputFileName(AnalysisKind kind, string? baselineSessionId) => kind switch
        {
            AnalysisKind.Memory => "claude-memory.md",
            AnalysisKind.Comparison => $"claude-compare-{baselineSessionId}.md",
            _ => "claude-analysis.md",
        };

        /// <summary>Parses one stream-json line; unknown or malformed lines give null and never throw.</summary>
        public static ClaudeEvent? ParseLine(string jsonLine)
        {
            if (string.IsNullOrWhiteSpace(jsonLine)) return null;
            try
            {
                using var doc = JsonDocument.Parse(jsonLine);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object || !TryString(root, "type", out var type)) return null;
                switch (type)
                {
                    case "system":
                        return TryString(root, "subtype", out var sub) && sub == "init" && TryString(root, "session_id", out var sid)
                            ? new Init(sid!) : null;
                    case "assistant":
                        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object
                            || !msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return null;
                        var sb = new StringBuilder();
                        foreach (var block in content.EnumerateArray())
                            if (block.ValueKind == JsonValueKind.Object && TryString(block, "type", out var bt) && bt == "text"
                                && TryString(block, "text", out var t)) sb.Append(t);
                        return sb.Length == 0 ? null : new Text(sb.ToString());
                    case "result":
                        var isError = root.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
                        TryString(root, "result", out var final);
                        return new Done(final, isError);
                    default:
                        return null;
                }
            }
            catch (JsonException) { return null; }
        }

        static bool TryString(JsonElement el, string name, out string? value)
        {
            value = null;
            if (!el.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String) return false;
            value = p.GetString();
            return true;
        }

        /// <summary>
        /// Runs claude in <paramref name="workingDir"/> (game repo when mapped, else the session dir), calling
        /// <paramref name="onEvent"/> for each parsed stdout line on a thread-pool thread. Returns the exit code.
        /// On cancellation, or any other exception (including one thrown by <paramref name="onEvent"/>), the
        /// process tree is killed before the exception propagates; cancellation throws OperationCanceledException.
        /// If claude exits non-zero without emitting a result line, a final <c>Done(stderrTail, true)</c> is emitted
        /// so the UI can show why it failed. A .cmd/.bat path is rejected with ArgumentException.
        /// </summary>
        public static async Task<int> RunAsync(string claudePath, string workingDir, IReadOnlyList<string> args,
            Action<ClaudeEvent> onEvent, CancellationToken ct)
        {
            if (IsBatchShim(claudePath)) throw new ArgumentException(BatchShimMessage, nameof(claudePath));
            ct.ThrowIfCancellationRequested();
            var psi = new ProcessStartInfo(claudePath)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = workingDir,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            Process process;
            try { process = Process.Start(psi) ?? throw new CliException("Không khởi động được Claude."); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                throw new CliException("Không khởi động được Claude: " + e.Message);
            }

            using (process)
            {
                try
                {
                    process.StandardInput.Close(); // claude -p must not wait on an open stdin pipe
                    var stderrDrain = process.StandardError.ReadToEndAsync(); // drained concurrently so a full pipe never blocks claude
                    var sawDone = false;
                    string? line;
                    while ((line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false)) != null)
                    {
                        var ev = ParseLine(line);
                        if (ev == null) continue;
                        if (ev is Done) sawDone = true;
                        onEvent(ev);
                    }
                    await process.WaitForExitAsync(ct).ConfigureAwait(false);
                    var stderr = await stderrDrain.ConfigureAwait(false);
                    if (process.ExitCode != 0 && !sawDone)
                    {
                        var tail = TailOf(stderr, 20);
                        onEvent(new Done(tail.Length > 0 ? tail : $"Claude thoát với mã {process.ExitCode}", true));
                    }
                    return process.ExitCode;
                }
                finally
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
        }

        static string TailOf(string text, int lines) =>
            string.Join('\n', text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).TakeLast(lines));
    }
}

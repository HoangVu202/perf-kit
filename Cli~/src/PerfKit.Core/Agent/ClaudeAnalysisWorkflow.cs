using System.Text;
using Bravestars.Perf;
using PerfKit.Cli.Device;
using PerfKit.Cli.Snapshot;

namespace PerfKit.Cli.Agent
{
    /// <summary>What the panel needs to start (and resume) one Claude run.</summary>
    public sealed record ClaudePlan(AnalysisKind Kind, string SessionDir, string? BaselineDir, string WorkingDir, bool HasRepo,
        string Prompt, string OutputFile, IReadOnlyList<string> Notes, string? SystemPrompt = null)
    {
        // The skill text goes with every call, follow-ups included: a resumed run does not keep an appended system prompt.
        public IReadOnlyList<string> Args(string? resumeSessionId, string? newSessionId = null) => ClaudeRunner.BuildArgs(Prompt, resumeSessionId, SystemPrompt, newSessionId);
        public IReadOnlyList<string> FollowUpArgs(string question, string resumeSessionId) => ClaudeRunner.BuildArgs(question, resumeSessionId, SystemPrompt);
        public string OutputPath => Path.Combine(SessionDir, OutputFile);
    }

    /// <summary>Prepare (analyze/export) before a Claude run, user-facing hints, and saving the conversation. Pure Core, unit-tested.</summary>
    public static class ClaudeAnalysisWorkflow
    {
        public const string InstallHint =
            "Chưa tìm thấy Claude Code. Cài bản native: Windows (PowerShell) `irm https://claude.ai/install.ps1 | iex`; " +
            "macOS `curl -fsSL https://claude.ai/install.sh | bash`. Sau đó đăng nhập bằng lệnh `claude`. " +
            "Bạn cũng có thể đặt đường dẫn tới claude.exe trong Settings.";

        public const string Separator = "\n\n────────────────────────────────────────\n\n";

        /// <summary>Null when claude is ready, else the Vietnamese message to show inline.</summary>
        public static string? StatusMessage(ClaudeStatus status, string? path) => status switch
        {
            ClaudeStatus.Ready => null,
            ClaudeStatus.NotInstalled => InstallHint,
            _ => path != null && ClaudeRunner.IsBatchShim(path)
                ? ClaudeRunner.BatchShimMessage
                : "Claude Code không chạy được" + (path != null ? ": " + path : "") + ". Kiểm tra cài đặt và đăng nhập bằng lệnh `claude`.",
        };

        public static string SessionIdOf(string dir) =>
            Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        public static bool HasAnalysis(string dir) =>
            File.Exists(Path.Combine(dir, ArtifactSchema.DigestFile)) && File.Exists(Path.Combine(dir, ArtifactSchema.AnalysisFile));

        /// <summary>
        /// Ensures digest.md/analysis.json exist (via <paramref name="analyze"/>, which is the existing report workflow),
        /// for Memory also exports missing/stale snapshots (via <paramref name="export"/>), then builds the prompt.
        /// </summary>
        public static async Task<ClaudePlan> PrepareAsync(AnalysisKind kind, string sessionDir, string? baselineDir, string? repoDir,
            Action<string> analyze, Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> export,
            IProgress<string>? progress, CancellationToken ct)
        {
            if (kind == AnalysisKind.Comparison && string.IsNullOrEmpty(baselineDir))
                throw new CliException("Thiếu session baseline để so sánh.");
            var notes = new List<string>();

            var dirs = kind == AnalysisKind.Comparison ? new[] { sessionDir, baselineDir! } : new[] { sessionDir };
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                if (HasAnalysis(dir)) continue;
                progress?.Report("Đang phân tích " + SessionIdOf(dir) + "...");
                await Task.Run(() => analyze(dir), ct).ConfigureAwait(false);
                if (!HasAnalysis(dir)) throw new CliException($"Không tạo được digest.md/analysis.json cho {dir}.");
            }

            if (kind == AnalysisKind.Memory)
            {
                var snapsDir = Path.Combine(sessionDir, ArtifactSchema.SnapshotsDir);
                var all = Directory.Exists(snapsDir) ? Directory.GetFiles(snapsDir, "*.snap") : Array.Empty<string>();
                if (all.Length == 0) throw new CliException("Session này không có file .snap nào để phân tích memory.");
                var stale = PullWorkflow.FindStaleSnapshots(new[] { sessionDir });
                if (stale.Count > 0)
                {
                    progress?.Report($"Đang xuất {stale.Count} snapshot memory...");
                    var failures = await export(stale, ct).ConfigureAwait(false);
                    if (failures.Count > 0) notes.Add("Lỗi xuất snapshot: " + string.Join("; ", failures));
                    var remaining = PullWorkflow.FindStaleSnapshots(new[] { sessionDir });
                    if (remaining.Count == all.Length)
                        throw new CliException("Không xuất được snapshot nào." + (failures.Count > 0 ? " " + string.Join("; ", failures) : ""));
                    if (remaining.Count > 0) notes.Add($"{remaining.Count} snapshot chưa xuất được nên bị bỏ qua.");
                }
            }

            var hasRepo = !string.IsNullOrWhiteSpace(repoDir) && Directory.Exists(repoDir);
            var workingDir = hasRepo ? repoDir! : sessionDir;
            var missing = AnalysisSkill.MissingIn(workingDir);
            var skillInline = missing.Contains(AnalysisSkill.Analysis);
            var rootCauseInline = missing.Contains(AnalysisSkill.RootCause);
            var prompt = ClaudePrompts.Build(kind, sessionDir, baselineDir, hasRepo, skillInline, rootCauseInline);
            var output = ClaudeRunner.OutputFileName(kind, baselineDir == null ? null : SessionIdOf(baselineDir));
            return new ClaudePlan(kind, sessionDir, baselineDir, workingDir, hasRepo, prompt, output, notes,
                AnalysisSkill.SystemPromptFor(missing));
        }

        /// <summary>Writes via a temp file then a move, so a failed write never destroys a previous good file.</summary>
        public static void SaveConversation(string path, string text)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            File.Move(tmp, path, overwrite: true);
        }
    }
}

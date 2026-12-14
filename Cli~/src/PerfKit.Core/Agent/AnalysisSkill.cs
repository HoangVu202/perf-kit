namespace PerfKit.Cli.Agent
{
    /// <summary>
    /// A skill shipped inside the CLI. Claude only discovers skills from &lt;cwd&gt;/.claude/skills, which exists in a game
    /// repo set up with PerfKit but not in a session folder; for those runs the skill text is passed with
    /// --append-system-prompt.
    /// </summary>
    public sealed class EmbeddedSkill
    {
        readonly Lazy<string> text;

        public EmbeddedSkill(string name, string purpose)
        {
            Name = name;
            Purpose = purpose;
            var resource = name + ".SKILL.md";
            text = new Lazy<string>(() =>
            {
                using var stream = typeof(EmbeddedSkill).Assembly.GetManifestResourceStream(resource)
                    ?? throw new InvalidOperationException("Embedded resource missing: " + resource);
                using var reader = new StreamReader(stream);
                return AnalysisSkill.StripFrontMatter(reader.ReadToEnd());
            });
        }

        public string Name { get; }
        /// <summary>Vietnamese: what the skill is for, used in the system prompt heading.</summary>
        public string Purpose { get; }

        /// <summary>The skill body (front matter removed), read once from the embedded copy.</summary>
        public string Text => text.Value;

        public bool IsInstalledIn(string workingDir) =>
            File.Exists(Path.Combine(workingDir, ".claude", "skills", Name, "SKILL.md"));

        public string SystemPromptPart => "Hướng dẫn của skill " + Name + " (" + Purpose + ") — làm theo khi phân tích:\n\n" + Text;
    }

    /// <summary>The skills the analysis runs use: perfkit-analysis (reading results) and finding-root-cause (bottleneck causes).</summary>
    public static class AnalysisSkill
    {
        public const string Name = "perfkit-analysis";
        public const string RootCauseName = "finding-root-cause";

        public static readonly EmbeddedSkill Analysis = new(Name, "đọc và diễn giải kết quả PerfKit");
        public static readonly EmbeddedSkill RootCause = new(RootCauseName, "tìm nguyên nhân nút thắt, bắt đầu với GPU");
        public static readonly IReadOnlyList<EmbeddedSkill> All = new[] { Analysis, RootCause };

        public static bool IsInstalledIn(string workingDir) => Analysis.IsInstalledIn(workingDir);

        /// <summary>The perfkit-analysis body (front matter removed).</summary>
        public static string Text => Analysis.Text;

        /// <summary>Skills the working directory lacks, so they must travel in the system prompt.</summary>
        public static IReadOnlyList<EmbeddedSkill> MissingIn(string workingDir) => All.Where(s => !s.IsInstalledIn(workingDir)).ToList();

        /// <summary>System prompt addition for a run whose working directory lacks some skills; null when none is missing.</summary>
        public static string? SystemPromptFor(IReadOnlyList<EmbeddedSkill> missing) =>
            missing.Count == 0 ? null : string.Join("\n\n---\n\n", missing.Select(s => s.SystemPromptPart));

        /// <summary>System prompt carrying every embedded skill.</summary>
        public static string SystemPrompt => SystemPromptFor(All)!;

        public static string StripFrontMatter(string md)
        {
            md = md.Replace("\r\n", "\n");
            if (!md.StartsWith("---\n", StringComparison.Ordinal)) return md.Trim();
            var end = md.IndexOf("\n---", 4, StringComparison.Ordinal);
            if (end < 0) return md.Trim();
            var after = md.IndexOf('\n', end + 4);
            return after < 0 ? "" : md[(after + 1)..].Trim();
        }
    }
}

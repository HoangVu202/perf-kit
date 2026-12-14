using System.Text;

namespace PerfKit.Cli.Agent
{
    /// <summary>
    /// Opens the analysis as a new Code session in the Claude desktop app through its documented link
    /// <c>claude://code/new?q=…&amp;folder=…</c>. The link only prefills the prompt (the user presses Enter) and takes no
    /// system prompt, so the full instructions go to a file in the session folder and the link carries a short prompt
    /// pointing at it: a long Vietnamese prompt, percent-encoded, would overflow the command line of the link handler.
    /// </summary>
    public static class ClaudeDesktop
    {
        public const string PromptFile = "claude-desktop-prompt.md";

        /// <summary>The file Claude reads: the skill text (when the plan has one) followed by the analysis request.</summary>
        public static string PromptFileText(ClaudePlan plan)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(plan.SystemPrompt))
                sb.Append(plan.SystemPrompt!.Trim()).Append("\n\n---\n\n");
            sb.Append(plan.Prompt.Trim()).Append('\n');
            return sb.ToString();
        }

        /// <summary>The short prompt prefilled in the Claude desktop composer.</summary>
        public static string ShortPrompt(string promptFilePath) =>
            $"Đọc file {promptFilePath} và làm đúng yêu cầu phân tích hiệu năng trong đó (trả lời bằng tiếng Việt).";

        public static string BuildUrl(string folder, string prompt) =>
            "claude://code/new?q=" + Uri.EscapeDataString(prompt) + "&folder=" + Uri.EscapeDataString(folder);

        /// <summary>Writes the prompt file and returns the link to open.</summary>
        public static string Prepare(ClaudePlan plan)
        {
            var file = Path.Combine(plan.SessionDir, PromptFile);
            File.WriteAllText(file, PromptFileText(plan), new UTF8Encoding(false));
            return BuildUrl(plan.WorkingDir, ShortPrompt(file));
        }
    }
}

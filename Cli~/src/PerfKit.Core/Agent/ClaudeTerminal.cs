using System.Diagnostics;
using System.Text;

namespace PerfKit.Cli.Agent
{
    /// <summary>
    /// Opens the same read-only Claude analysis in a real terminal (interactive Claude Code UI) instead of the app panel:
    /// Windows Terminal when installed, else a console window of its own; on macOS a .command script opened in Terminal.
    /// The skill travels as a file (--append-system-prompt-file) so no long text goes through a command line.
    /// </summary>
    public static class ClaudeTerminal
    {
        /// <param name="systemPromptFile">Skill text file when the skill is not installed in the working dir.</param>
        /// <param name="resumeSessionId">Continue the conversation the app panel already had.</param>
        /// <param name="prompt">First message of a fresh analysis; null when resuming.</param>
        public static IReadOnlyList<string> BuildArgs(string? systemPromptFile, string? resumeSessionId, string? prompt, string? newSessionId = null)
        {
            var args = new List<string>
            {
                "--allowedTools", ClaudeRunner.AllowedTools,
                "--disallowedTools", ClaudeRunner.DisallowedTools,
                "--permission-mode", ClaudeRunner.PermissionMode,
            };
            if (!string.IsNullOrEmpty(systemPromptFile)) { args.Add("--append-system-prompt-file"); args.Add(systemPromptFile); }
            if (!string.IsNullOrEmpty(resumeSessionId)) { args.Add("--resume"); args.Add(resumeSessionId); }
            else if (!string.IsNullOrEmpty(newSessionId)) { args.Add("--session-id"); args.Add(newSessionId); }
            if (!string.IsNullOrEmpty(prompt)) args.Add(prompt);
            return args;
        }

        /// <summary>
        /// wt.exe re-parses its command line: ";" starts a new tab (escape as "\;") and embedded double quotes are lost,
        /// so they become typographic quotes (the prompt is our own text, its meaning is unchanged).
        /// </summary>
        public static string ForWindowsTerminal(string arg)
        {
            var sb = new StringBuilder(arg.Length + 8);
            var open = true;
            foreach (var c in arg)
            {
                if (c == '"') { sb.Append(open ? '“' : '”'); open = !open; }
                else if (c == ';') sb.Append("\\;");
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static ProcessStartInfo WindowsStartInfo(string claudePath, string workingDir, IReadOnlyList<string> args, string? wtPath)
        {
            if (wtPath != null)
            {
                var wt = new ProcessStartInfo(wtPath) { UseShellExecute = false, WorkingDirectory = workingDir };
                foreach (var a in new[] { "-w", "new", "-d", workingDir, "--", claudePath }) wt.ArgumentList.Add(a);
                foreach (var a in args) wt.ArgumentList.Add(ForWindowsTerminal(a));
                return wt;
            }

            // UseShellExecute=true (ShellExecuteEx) always opens a new console window for a console program, whether the
            // parent is a GUI app (Desktop) or a console app (perfkit-web, which would otherwise share its console).
            // ArgumentList and WorkingDirectory still apply.
            var psi = new ProcessStartInfo(claudePath) { UseShellExecute = true, WorkingDirectory = workingDir };
            foreach (var a in args) psi.ArgumentList.Add(a);
            return psi;
        }

        public static string MacScript(string claudePath, string workingDir, IReadOnlyList<string> args)
        {
            var sb = new StringBuilder("#!/bin/bash\n");
            sb.Append("cd ").Append(ShQuote(workingDir)).Append(" || exit 1\n");
            sb.Append("exec ").Append(ShQuote(claudePath));
            foreach (var a in args) sb.Append(' ').Append(ShQuote(a));
            return sb.Append('\n').ToString();
        }

        static string ShQuote(string s) => "'" + s.Replace("'", "'\\''") + "'";

        /// <summary>wt.exe from PATH (the WindowsApps alias), or null.</summary>
        public static string? FindWindowsTerminal(string? pathVariable = null)
        {
            foreach (var dir in (pathVariable ?? Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                try
                {
                    var candidate = Path.Combine(dir.Trim(), "wt.exe");
                    if (File.Exists(candidate)) return candidate;
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        /// <summary>
        /// Writes the skill file (when needed) next to the session and starts the terminal. Returns the started program's
        /// description for the status line. Throws <see cref="CliException"/> when no terminal can be opened.
        /// </summary>
        public static string Launch(ClaudePlan plan, string claudePath, string? resumeSessionId, string? newSessionId = null)
        {
            string? skillFile = null;
            if (!string.IsNullOrEmpty(plan.SystemPrompt))
            {
                var dir = Path.Combine(Path.GetTempPath(), "perfkit-claude");
                Directory.CreateDirectory(dir);
                skillFile = Path.Combine(dir, "perfkit-analysis-skill.md");
                File.WriteAllText(skillFile, plan.SystemPrompt, new UTF8Encoding(false));
            }
            var args = BuildArgs(skillFile, resumeSessionId, resumeSessionId == null ? plan.Prompt : null, newSessionId);

            if (OperatingSystem.IsWindows())
            {
                var wt = FindWindowsTerminal();
                using var _ = Process.Start(WindowsStartInfo(claudePath, plan.WorkingDir, args, wt))
                              ?? throw new CliException("Không mở được terminal.");
                return wt != null ? "Windows Terminal" : "cửa sổ console";
            }
            if (OperatingSystem.IsMacOS())
            {
                var dir = Path.Combine(Path.GetTempPath(), "perfkit-claude");
                Directory.CreateDirectory(dir);
                var script = Path.Combine(dir, "perfkit-claude.command");
                File.WriteAllText(script, MacScript(claudePath, plan.WorkingDir, args), new UTF8Encoding(false));
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var psi = new ProcessStartInfo("open") { UseShellExecute = false };
                psi.ArgumentList.Add("-a");
                psi.ArgumentList.Add("Terminal");
                psi.ArgumentList.Add(script);
                using var _ = Process.Start(psi) ?? throw new CliException("Không mở được Terminal.");
                return "Terminal";
            }
            throw new CliException("Mở Claude trong terminal hiện chỉ hỗ trợ Windows và macOS.");
        }
    }
}

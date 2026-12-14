using PerfKit.Cli.Agent;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ClaudeTerminalTests
    {
        [Fact]
        public void FreshRun_IsInteractive_ReadOnly_WithPromptLast()
        {
            var args = ClaudeTerminal.BuildArgs("C:\\t\\skill.md", null, "Phân tích phiên");

            Assert.DoesNotContain("-p", args);
            Assert.DoesNotContain("--output-format", args);
            Assert.Equal(ClaudeRunner.AllowedTools, args[args.ToList().IndexOf("--allowedTools") + 1]);
            Assert.Equal(ClaudeRunner.DisallowedTools, args[args.ToList().IndexOf("--disallowedTools") + 1]);
            Assert.Equal(ClaudeRunner.PermissionMode, args[args.ToList().IndexOf("--permission-mode") + 1]);
            Assert.Equal("C:\\t\\skill.md", args[args.ToList().IndexOf("--append-system-prompt-file") + 1]);
            Assert.DoesNotContain("--resume", args);
            Assert.Equal("Phân tích phiên", args[^1]);
        }

        [Fact]
        public void Resume_ContinuesTheAppConversation_WithoutANewPrompt()
        {
            var args = ClaudeTerminal.BuildArgs(null, "abc-123", null);

            Assert.Equal("abc-123", args[args.ToList().IndexOf("--resume") + 1]);
            Assert.DoesNotContain("--append-system-prompt-file", args);
            Assert.Equal("abc-123", args[^1]);
        }

        [Fact]
        public void WindowsTerminalArgs_EscapeSemicolons_AndReplaceDoubleQuotes()
        {
            var safe = ClaudeTerminal.ForWindowsTerminal("đọc \"Memory: cut\"; rồi \"x\"");

            Assert.Equal("đọc “Memory: cut”\\; rồi “x”", safe);
        }

        [Fact]
        public void WindowsTerminal_StartsClaudeInWorkingDir()
        {
            var psi = ClaudeTerminal.WindowsStartInfo("C:\\c\\claude.exe", "D:\\repo", new[] { "--resume", "id;1" }, "C:\\w\\wt.exe");

            Assert.Equal("C:\\w\\wt.exe", psi.FileName);
            Assert.Equal(new[] { "-w", "new", "-d", "D:\\repo", "--", "C:\\c\\claude.exe", "--resume", "id\\;1" }, psi.ArgumentList);
            Assert.False(psi.UseShellExecute);
        }

        [Fact]
        public void WithoutWindowsTerminal_RunsClaudeInItsOwnConsole()
        {
            var psi = ClaudeTerminal.WindowsStartInfo("C:\\c\\claude.exe", "D:\\repo", new[] { "a \"b\"; c" }, null);

            Assert.Equal("C:\\c\\claude.exe", psi.FileName);
            Assert.Equal("D:\\repo", psi.WorkingDirectory);
            Assert.Equal(new[] { "a \"b\"; c" }, psi.ArgumentList);
            // ShellExecute gives a console program a new console window even when the parent is a console app (perfkit-web).
            Assert.True(psi.UseShellExecute);
        }

        [Fact]
        public void MacScript_QuotesEveryArgument()
        {
            var script = ClaudeTerminal.MacScript("/usr/local/bin/claude", "/Users/me/my repo", new[] { "it's", "x" });

            Assert.StartsWith("#!/bin/bash", script);
            Assert.Contains("cd '/Users/me/my repo'", script);
            Assert.Contains("exec '/usr/local/bin/claude' 'it'\\''s' 'x'", script);
        }
    }
}

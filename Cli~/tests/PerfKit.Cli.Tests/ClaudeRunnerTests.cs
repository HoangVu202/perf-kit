using PerfKit.Cli.Agent;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ClaudeRunnerTests
    {
        const string AllowedTools = "Read,Grep,Glob,Bash(perfkit analyze:*),Bash(perfkit report:*),Bash(perfkit validate:*),Bash(perfkit list:*)";

        [Fact]
        public void Detect_Missing_ReturnsNotInstalled()
        {
            var missing = Path.Combine(Path.GetTempPath(), "pk_nope_" + Guid.NewGuid().ToString("N"), "claude");
            var (status, version, path) = ClaudeRunner.Detect(missing);
            Assert.Equal(ClaudeStatus.NotInstalled, status);
            Assert.Null(version);
            Assert.Null(path);
        }

        [Fact]
        public void BuildArgs_ReadOnlyTools()
        {
            var args = ClaudeRunner.BuildArgs("hi", null);
            Assert.Equal(new[] { "-p", "hi", "--output-format", "stream-json", "--verbose", "--allowedTools", AllowedTools,
                "--disallowedTools", "Edit,Write,NotebookEdit", "--permission-mode", "default" }, args);
            Assert.Equal(AllowedTools, ClaudeRunner.AllowedTools);
            Assert.Equal(AllowedTools, args[args.ToList().IndexOf("--allowedTools") + 1]);
            Assert.DoesNotContain("Edit", AllowedTools.Split(','));
            Assert.DoesNotContain("Write", AllowedTools.Split(','));
        }

        [Fact]
        public void BuildArgs_Resume()
        {
            var args = ClaudeRunner.BuildArgs("hi", "abc-123");
            Assert.Equal("--resume", args[^2]);
            Assert.Equal("abc-123", args[^1]);
        }

        [Fact]
        public void BuildArgs_PathWithSpaces()
        {
            var prompt = @"Đọc C:\My Docs\perf data\digest.md";
            var args = ClaudeRunner.BuildArgs(prompt, null);
            Assert.Equal(prompt, args[1]);
            Assert.Equal(11, args.Count);
        }

        [Fact]
        public void ParseLine_InitTextResult()
        {
            var init = ClaudeRunner.ParseLine("{\"type\":\"system\",\"subtype\":\"init\",\"cwd\":\"C:\\\\x\",\"session_id\":\"199ed54a\",\"tools\":[\"Read\"]}");
            Assert.Equal(new Init("199ed54a"), init);

            var text = ClaudeRunner.ParseLine("{\"type\":\"assistant\",\"message\":{\"model\":\"m\",\"role\":\"assistant\",\"content\":[{\"type\":\"tool_use\",\"name\":\"Read\"},{\"type\":\"text\",\"text\":\"Hi! \"},{\"type\":\"text\",\"text\":\"Xin chào\"}]}}");
            Assert.Equal(new Text("Hi! Xin chào"), text);

            var done = ClaudeRunner.ParseLine("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"Hi!\",\"session_id\":\"s\"}");
            Assert.Equal(new Done("Hi!", false), done);

            var err = ClaudeRunner.ParseLine("{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true}");
            Assert.Equal(new Done(null, true), err);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("{\"type\":\"rate_limit_event\"}")]
        [InlineData("{\"type\":\"system\",\"subtype\":\"hook_started\"}")]
        [InlineData("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\"}]}}")]
        [InlineData("[1,2]")]
        public void ParseLine_UnknownOrMalformed_ReturnsNull(string line) => Assert.Null(ClaudeRunner.ParseLine(line));

        [Fact]
        public void Prompt_NoRepo_SaysCodeUnavailable()
        {
            var p = ClaudePrompts.Build(AnalysisKind.Session, @"C:\s", null, hasRepo: false);
            Assert.Contains("perfkit-analysis", p);
            Assert.Contains("chỉ đọc, không sửa file", p);
            Assert.Contains("digest.md", p);
            Assert.Contains("analysis.json", p);
            Assert.Contains("không có mã nguồn", p);
            Assert.DoesNotContain("không có mã nguồn", ClaudePrompts.Build(AnalysisKind.Session, @"C:\s", null, hasRepo: true));
        }

        // A session analysis covers the whole game performance; memory is one short part, the detailed savings
        // table belongs to the Memory analysis only.
        [Fact]
        public void Prompt_Session_CoversAllAreas_MemoryOnlyAsAPart()
        {
            var p = ClaudePrompts.Build(AnalysisKind.Session, @"C:\s", null, hasRepo: true);
            foreach (var area in new[] { "FPS", "Jank", "Stutter", "hitch", "CPU", "GPU", "draw call", "GC", "nhiệt", "lỗi C#", "Memory" })
                Assert.Contains(area, p);
            Assert.DoesNotContain(ClaudePrompts.MemorySavingsAsk, p);
            Assert.True(p.IndexOf("GPU", StringComparison.Ordinal) < p.IndexOf("Memory", StringComparison.Ordinal));

            Assert.Contains(ClaudePrompts.MemorySavingsAsk, ClaudePrompts.Build(AnalysisKind.Memory, @"C:\s", null, true));
        }

        [Fact]
        public void Prompt_MemoryAndComparison_NameTheirFiles()
        {
            Assert.Contains("snapshots/*.memory.json", ClaudePrompts.Build(AnalysisKind.Memory, @"C:\s", null, true));
            var cmp = ClaudePrompts.Build(AnalysisKind.Comparison, @"C:\s", @"C:\base dir", true);
            Assert.Contains(@"C:\base dir", cmp);
        }

        [Fact]
        public void OutputFileName_PerKind()
        {
            Assert.Equal("claude-analysis.md", ClaudeRunner.OutputFileName(AnalysisKind.Session, null));
            Assert.Equal("claude-memory.md", ClaudeRunner.OutputFileName(AnalysisKind.Memory, null));
            Assert.Equal("claude-compare-base1.md", ClaudeRunner.OutputFileName(AnalysisKind.Comparison, "base1"));
        }

        [Fact]
        public async Task RunAsync_ReturnsExitCode_AndEmitsParsedEvents()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pk_run_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var events = new List<ClaudeEvent>();
                // `dotnet --version` prints non-JSON; exercise spawn, stream and exit code.
                var code = await ClaudeRunner.RunAsync(DotnetPath(), dir, new[] { "--version" }, events.Add, CancellationToken.None);
                Assert.Equal(0, code);
                Assert.Empty(events);
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task RunAsync_Cancelled_ThrowsOperationCanceled()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                ClaudeRunner.RunAsync(DotnetPath(), Path.GetTempPath(), new[] { "--info" }, _ => { }, cts.Token));
        }

        [Fact]
        public void FindOnPath_PrefersNativeBinaryOverEarlierCmdShim()
        {
            var root = Path.Combine(Path.GetTempPath(), "pk_path_" + Guid.NewGuid().ToString("N"));
            var a = Path.Combine(root, "a");
            var b = Path.Combine(root, "b");
            Directory.CreateDirectory(a);
            Directory.CreateDirectory(b);
            try
            {
                var native = OperatingSystem.IsWindows() ? "claude.exe" : "claude";
                File.WriteAllText(Path.Combine(a, "claude.cmd"), "@echo off");
                File.WriteAllText(Path.Combine(b, native), "x");
                var sep = Path.PathSeparator;
                Assert.Equal(Path.Combine(b, native), ClaudeRunner.FindOnPath(a + sep + b));
                if (OperatingSystem.IsWindows())
                    Assert.Equal(Path.Combine(a, "claude.cmd"), ClaudeRunner.FindOnPath(a)); // fallback only
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public async Task RunAsync_NonZeroExitEmptyStderr_EmitsGenericMessage()
        {
            if (!OperatingSystem.IsWindows()) return;
            var events = new List<ClaudeEvent>();
            await ClaudeRunner.RunAsync("powershell", Path.GetTempPath(),
                new[] { "-NoProfile", "-Command", "exit 4" }, events.Add, CancellationToken.None);
            Assert.Equal(new Done("Claude thoát với mã 4", true), Assert.Single(events));
        }

        [Fact]
        public void Detect_BatchShim_IsErrorWithPath()
        {
            var shim = Path.Combine(Path.GetTempPath(), "pk_shim_" + Guid.NewGuid().ToString("N") + ".cmd");
            File.WriteAllText(shim, "@echo off");
            try
            {
                var (status, version, path) = ClaudeRunner.Detect(shim);
                Assert.Equal(ClaudeStatus.Error, status);
                Assert.Null(version);
                Assert.Equal(shim, path);
                Assert.Contains("claude.exe", ClaudeRunner.BatchShimMessage);
            }
            finally { File.Delete(shim); }
        }

        [Theory]
        [InlineData("claude.cmd")]
        [InlineData("D:/x/CLAUDE.BAT")]
        public async Task RunAsync_BatchShim_Throws(string path) =>
            await Assert.ThrowsAsync<ArgumentException>(() =>
                ClaudeRunner.RunAsync(path, Path.GetTempPath(), new[] { "-p", "x" }, _ => { }, CancellationToken.None));

        [Fact]
        public async Task RunAsync_NonZeroExitWithoutResult_EmitsErrorDoneWithStderr()
        {
            if (!OperatingSystem.IsWindows()) return;
            var events = new List<ClaudeEvent>();
            var code = await ClaudeRunner.RunAsync("powershell", Path.GetTempPath(),
                new[] { "-NoProfile", "-Command", "[Console]::Error.WriteLine('boom'); exit 3" }, events.Add, CancellationToken.None);
            Assert.Equal(3, code);
            Assert.Equal(new Done("boom", true), Assert.Single(events));
        }

        [Fact]
        public async Task RunAsync_OnEventThrows_KillsChild()
        {
            if (!OperatingSystem.IsWindows()) return;
            var dir = Path.Combine(Path.GetTempPath(), "pk_kill_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var script = "Set-Content -Path pid.txt -Value $PID; "
                    + "[Console]::Out.WriteLine('{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"x\"}'); Start-Sleep 60";
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ClaudeRunner.RunAsync("powershell", dir, new[] { "-NoProfile", "-Command", script },
                        _ => throw new InvalidOperationException("boom"), CancellationToken.None));
                var pid = int.Parse(File.ReadAllText(Path.Combine(dir, "pid.txt")).Trim());
                var gone = false;
                for (var i = 0; i < 50 && !gone; i++)
                {
                    try { using var p = System.Diagnostics.Process.GetProcessById(pid); gone = p.HasExited; }
                    catch (ArgumentException) { gone = true; }
                    if (!gone) await Task.Delay(100);
                }
                Assert.True(gone, "child process should be killed when onEvent throws");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        static string DotnetPath()
        {
            // `dotnet test` exports DOTNET_HOST_PATH; fall back to PATH lookup.
            var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
            return !string.IsNullOrEmpty(host) && File.Exists(host) ? host : "dotnet";
        }
    }
}

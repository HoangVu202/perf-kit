using PerfKit.Cli.Agent;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ClaudeAnalysisWorkflowTests
    {
        static string Temp()
        {
            var d = Path.Combine(Path.GetTempPath(), "perfkit-claude-" + Guid.NewGuid().ToString("N")[..8], "20261111_100000");
            Directory.CreateDirectory(d);
            return d;
        }

        static void Analyzed(string d)
        {
            File.WriteAllText(Path.Combine(d, "digest.md"), "x");
            File.WriteAllText(Path.Combine(d, "analysis.json"), "{}");
        }

        static void Snap(string d, string name, bool exported)
        {
            var s = Path.Combine(d, "snapshots");
            Directory.CreateDirectory(s);
            var snap = Path.Combine(s, name + ".snap");
            File.WriteAllText(snap, "s");
            File.SetLastWriteTimeUtc(snap, DateTime.UtcNow.AddMinutes(-5));
            if (exported) File.WriteAllText(Path.Combine(s, name + ".memory.json"), "{}");
        }

        static readonly Func<IReadOnlyList<string>, CancellationToken, Task<IReadOnlyList<string>>> NoExport =
            (_, _) => throw new InvalidOperationException("export must not run");

        [Fact]
        public async Task Session_RunsAnalyzeOnlyWhenOutputsMissing_AndBuildsReadOnlyArgs()
        {
            var d = Temp();
            var analyzed = new List<string>();
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, null,
                dir => { analyzed.Add(dir); Analyzed(dir); }, NoExport, null, default);
            Assert.Equal(new[] { d }, analyzed);
            Assert.Equal(d, plan.WorkingDir);
            Assert.False(plan.HasRepo);
            Assert.Equal("claude-analysis.md", plan.OutputFile);
            var args = plan.Args(null);
            Assert.Contains(ClaudeRunner.AllowedTools, args);
            // Edit tools may appear only as the value of --disallowedTools, never as allowed.
            Assert.DoesNotContain("Edit", ClaudeRunner.AllowedTools);
            Assert.Equal(ClaudeRunner.DisallowedTools, args[args.ToList().IndexOf("--disallowedTools") + 1]);
            Assert.Equal("default", args[args.ToList().IndexOf("--permission-mode") + 1]);
            Assert.DoesNotContain("--resume", args);

            analyzed.Clear();
            await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, null, dir => analyzed.Add(dir), NoExport, null, default);
            Assert.Empty(analyzed);
        }

        [Fact]
        public async Task NoSkillInWorkingDir_SendsSkillInSystemPrompt_OnEveryCall()
        {
            var d = Temp(); Analyzed(d);
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, null, _ => { }, NoExport, null, default);
            Assert.NotNull(plan.SystemPrompt);
            Assert.Contains("system prompt", plan.Prompt);
            foreach (var args in new[] { plan.Args(null).ToList(), plan.FollowUpArgs("hỏi tiếp", "sid-1").ToList() })
            {
                var i = args.IndexOf("--append-system-prompt");
                Assert.True(i > 0);
                Assert.Equal(plan.SystemPrompt, args[i + 1]);
            }
            Assert.Contains("digest.md", AnalysisSkill.Text);
            Assert.DoesNotContain("name: perfkit-analysis", AnalysisSkill.Text); // front matter removed
        }

        [Fact]
        public async Task SkillInstalledInRepo_UsesSkillByName()
        {
            var d = Temp(); Analyzed(d);
            var repo = Temp();
            foreach (var name in new[] { AnalysisSkill.Name, AnalysisSkill.RootCauseName })
            {
                var skillDir = Path.Combine(repo, ".claude", "skills", name);
                Directory.CreateDirectory(skillDir);
                File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "x");
            }
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, repo, _ => { }, NoExport, null, default);
            Assert.Null(plan.SystemPrompt);
            Assert.DoesNotContain("--append-system-prompt", plan.Args(null));
            Assert.StartsWith("Dùng skill perfkit-analysis", plan.Prompt);
            Assert.Contains("dùng skill finding-root-cause", plan.Prompt);
        }

        [Fact]
        public async Task OnlyMissingSkillsTravelInSystemPrompt()
        {
            var d = Temp(); Analyzed(d);
            var repo = Temp();
            var skillDir = Path.Combine(repo, ".claude", "skills", AnalysisSkill.Name);
            Directory.CreateDirectory(skillDir);
            File.WriteAllText(Path.Combine(skillDir, "SKILL.md"), "x");
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, repo, _ => { }, NoExport, null, default);
            Assert.Contains("skill finding-root-cause", plan.SystemPrompt);
            Assert.DoesNotContain("skill perfkit-analysis (", plan.SystemPrompt);
            Assert.StartsWith("Dùng skill perfkit-analysis", plan.Prompt);
            Assert.Contains("finding-root-cause có sẵn trong system prompt", plan.Prompt);
        }

        [Fact]
        public void StripFrontMatter_RemovesHeaderOnly()
        {
            Assert.Equal("# Body\ntext", AnalysisSkill.StripFrontMatter("---\r\nname: x\r\ndescription: y\r\n---\r\n# Body\r\ntext\r\n"));
            Assert.Equal("# No header", AnalysisSkill.StripFrontMatter("# No header\n"));
        }

        [Fact]
        public async Task Session_UsesMappedRepoAsWorkingDir()
        {
            var d = Temp(); Analyzed(d);
            var repo = Temp();
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, d, null, repo, _ => { }, NoExport, null, default);
            Assert.Equal(repo, plan.WorkingDir);
            Assert.True(plan.HasRepo);
            Assert.Equal(d, plan.OutputPath[..d.Length]);
        }

        [Fact]
        public async Task Comparison_AnalyzesBothSides_AndNamesOutputAfterBaseline()
        {
            var cur = Temp();
            var bas = Temp();
            var analyzed = new List<string>();
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Comparison, cur, bas, null,
                dir => { analyzed.Add(dir); Analyzed(dir); }, NoExport, null, default);
            Assert.Equal(new[] { cur, bas }, analyzed);
            Assert.Equal("claude-compare-20261111_100000.md", plan.OutputFile);
            Assert.StartsWith(cur, plan.OutputPath);
            Assert.Contains(bas, plan.Prompt);
        }

        [Fact]
        public async Task Comparison_WithoutBaseline_Throws() =>
            await Assert.ThrowsAsync<CliException>(() => ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Comparison, Temp(), null, null,
                _ => { }, NoExport, null, default));

        [Fact]
        public async Task Memory_ExportsStaleSnapshots_ThenSucceeds()
        {
            var d = Temp(); Analyzed(d);
            Snap(d, "a", true);
            Snap(d, "b", false);
            IReadOnlyList<string>? exported = null;
            var plan = await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Memory, d, null, null, _ => { }, (stale, _) =>
            {
                exported = stale;
                File.WriteAllText(Path.Combine(d, "snapshots", "b.memory.json"), "{}");
                return Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
            }, null, default);
            Assert.Single(exported!);
            Assert.EndsWith("b.snap", exported![0]);
            Assert.Equal("claude-memory.md", plan.OutputFile);
            Assert.Empty(plan.Notes);
        }

        [Fact]
        public async Task Memory_NothingExportable_Throws()
        {
            var d = Temp(); Analyzed(d);
            Snap(d, "a", false);
            await Assert.ThrowsAsync<CliException>(() => ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Memory, d, null, null, _ => { },
                (_, _) => Task.FromResult<IReadOnlyList<string>>(new[] { "a: lỗi" }), null, default));
        }

        [Fact]
        public async Task Memory_NoSnapshots_Throws()
        {
            var d = Temp(); Analyzed(d);
            await Assert.ThrowsAsync<CliException>(() => ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Memory, d, null, null, _ => { }, NoExport, null, default));
        }

        [Fact]
        public async Task Memory_AllFresh_SkipsExport()
        {
            var d = Temp(); Analyzed(d);
            Snap(d, "a", true);
            await ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Memory, d, null, null, _ => { }, NoExport, null, default);
        }

        [Fact]
        public async Task Cancelled_BeforeAnalyze_Throws()
        {
            var cts = new CancellationTokenSource(); cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ClaudeAnalysisWorkflow.PrepareAsync(AnalysisKind.Session, Temp(), null, null, _ => { }, NoExport, null, cts.Token));
        }

        [Fact]
        public void StatusMessage_CoversStates()
        {
            Assert.Null(ClaudeAnalysisWorkflow.StatusMessage(ClaudeStatus.Ready, "c"));
            var hint = ClaudeAnalysisWorkflow.StatusMessage(ClaudeStatus.NotInstalled, null)!;
            Assert.Contains("irm https://claude.ai/install.ps1 | iex", hint);
            Assert.Contains("curl -fsSL https://claude.ai/install.sh | bash", hint);
            Assert.Contains("`claude`", hint);
            Assert.DoesNotContain("npm", hint);
            Assert.Equal(ClaudeRunner.BatchShimMessage, ClaudeAnalysisWorkflow.StatusMessage(ClaudeStatus.Error, @"C:\x\claude.cmd"));
        }

        [Fact]
        public void SaveConversation_WritesAtomically_AndOverwrites()
        {
            var d = Temp();
            var p = Path.Combine(d, "claude-analysis.md");
            ClaudeAnalysisWorkflow.SaveConversation(p, "một");
            ClaudeAnalysisWorkflow.SaveConversation(p, "hai");
            Assert.Equal("hai", File.ReadAllText(p));
            Assert.False(File.Exists(p + ".tmp"));
        }
    }
}

namespace PerfKit.Cli.Tests
{
    public class ClaudeConversationTests
    {
        [Fact]
        public void StreamsTextCapturesSessionAndSeparatesFollowUps()
        {
            var c = new ClaudeConversation();
            c.BeginRun();
            c.Apply(new Init("sid-1"));
            Assert.Equal("Xin ", c.Apply(new Text("Xin ")));
            c.Apply(new Text("chào"));
            c.Apply(new Done("Xin chào", false));
            Assert.True(c.RunSucceeded);
            Assert.Equal("sid-1", c.SessionId);
            Assert.Equal("Xin \n\nchào", c.Text);

            c.BeginRun("Còn gì nữa?");
            Assert.False(c.RunSucceeded);
            c.Apply(new Text("Hết."));
            c.Apply(new Done("Hết.", false));
            Assert.Contains(ClaudeAnalysisWorkflow.Separator, c.Text);
            Assert.EndsWith("Bạn hỏi: Còn gì nữa?\n\nHết.", c.Text);
        }

        [Fact]
        public void FinalTextUsedOnlyWhenNothingStreamed()
        {
            var c = new ClaudeConversation();
            c.BeginRun();
            c.Apply(new Done("kết quả", false));
            Assert.Equal("kết quả", c.Text);
        }

        [Fact]
        public void ErrorDoneIsNotSuccess()
        {
            var c = new ClaudeConversation();
            c.BeginRun();
            c.Apply(new Text("một phần"));
            c.Apply(new Done("hết quota", true));
            Assert.False(c.RunSucceeded);
            Assert.Equal("hết quota", c.RunError);
            Assert.Equal("một phần", c.Text);
        }
    }
}

namespace PerfKit.Cli.Tests
{
    public class ClaudeConversationSavedTextTests
    {
        [Fact]
        public void SavedText_HasOnlyFinalAnswersAndFollowUpHeaders()
        {
            var c = new ClaudeConversation();
            c.BeginRun();
            c.Apply(new Text("Đang đọc file..."));
            c.Apply(new Text("Câu trả lời cuối."));
            c.Apply(new Done("Câu trả lời cuối.", false));
            Assert.Equal("Câu trả lời cuối.", c.SavedText);
            Assert.Contains("Đang đọc file...", c.Text);

            c.BeginRun("Thêm?");
            c.Apply(new Text("Kiểm tra..."));
            c.Apply(new Text("Đáp 2"));
            c.Apply(new Done("Đáp 2", false));
            Assert.Equal("Câu trả lời cuối." + ClaudeAnalysisWorkflow.Separator + "Bạn hỏi: Thêm?\n\nĐáp 2", c.SavedText);
        }

        [Fact]
        public void SavedText_FallsBackToLastTurn_AndSkipsFailedRuns()
        {
            var c = new ClaudeConversation();
            c.BeginRun();
            c.Apply(new Text("narration"));
            c.Apply(new Text("đáp án"));
            c.Apply(new Done(null, false));
            Assert.Equal("đáp án", c.SavedText);

            c.BeginRun("lỗi?");
            c.Apply(new Done("quota", true));
            Assert.Equal("đáp án", c.SavedText);
            c.BeginRun("lại");
            c.Apply(new Done("ok", false));
            Assert.Equal("đáp án" + ClaudeAnalysisWorkflow.Separator + "Bạn hỏi: lại\n\nok", c.SavedText);
        }
    }
}

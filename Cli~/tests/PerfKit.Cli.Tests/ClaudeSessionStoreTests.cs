using PerfKit.Cli.Agent;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class ClaudeSessionStoreTests : IDisposable
    {
        readonly string session = Temp("session");
        readonly string claudeHome = Temp("claude");
        const string Repo = @"C:\Users\me\Projects\yarnAnd";
        const string Id = "11111111-2222-3333-4444-555555555555";

        static string Temp(string tag)
        {
            var d = Path.Combine(Path.GetTempPath(), $"perfkit-cs-{tag}-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(d);
            return d;
        }

        public void Dispose()
        {
            foreach (var d in new[] { session, claudeHome })
                if (Directory.Exists(d)) Directory.Delete(d, true);
        }

        void Transcript(string workingDir, string id)
        {
            var dir = Path.Combine(claudeHome, "projects", ClaudeSessionStore.ProjectFolderName(workingDir));
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, id + ".jsonl"), "{}");
        }

        [Fact]
        public void ProjectFolderName_MatchesClaudeCodeLayout()
        {
            Assert.Equal("C--Users-DPC00042-Documents-UnityProjects-yarnAnd",
                ClaudeSessionStore.ProjectFolderName(@"C:\Users\DPC00042\Documents\UnityProjects\yarnAnd"));
        }

        [Fact]
        public void SavedSession_IsFound_WhenTranscriptExistsForTheSameWorkingDir()
        {
            ClaudeSessionStore.Save(session, AnalysisKind.Session, null, new ClaudeSessionRecord(Id, Repo, DateTime.UtcNow, true));
            Transcript(Repo, Id);

            var found = ClaudeSessionStore.Find(session, AnalysisKind.Session, null, Repo, claudeHome);

            Assert.NotNull(found);
            Assert.Equal(Id, found!.Id);
            Assert.True(found.InTerminal);
        }

        [Fact]
        public void KindsAndBaselinesAreKeptApart()
        {
            ClaudeSessionStore.Save(session, AnalysisKind.Memory, null, new ClaudeSessionRecord(Id, Repo, DateTime.UtcNow, false));
            ClaudeSessionStore.Save(session, AnalysisKind.Comparison, @"D:\data\20261101_101010",
                new ClaudeSessionRecord("cmp-id", Repo, DateTime.UtcNow, false));
            Transcript(Repo, Id);
            Transcript(Repo, "cmp-id");

            Assert.Null(ClaudeSessionStore.Find(session, AnalysisKind.Session, null, Repo, claudeHome));
            Assert.Equal(Id, ClaudeSessionStore.Find(session, AnalysisKind.Memory, null, Repo, claudeHome)!.Id);
            Assert.Equal("cmp-id", ClaudeSessionStore.Find(session, AnalysisKind.Comparison, @"D:\x\20261101_101010", Repo, claudeHome)!.Id);
            Assert.Null(ClaudeSessionStore.Find(session, AnalysisKind.Comparison, @"D:\x\20261102_101010", Repo, claudeHome));
        }

        [Fact]
        public void NotOffered_WhenTranscriptMissingOrWorkingDirChanged()
        {
            ClaudeSessionStore.Save(session, AnalysisKind.Session, null, new ClaudeSessionRecord(Id, Repo, DateTime.UtcNow, false));
            Assert.Null(ClaudeSessionStore.Find(session, AnalysisKind.Session, null, Repo, claudeHome));

            Transcript(Repo, Id);
            Assert.Null(ClaudeSessionStore.Find(session, AnalysisKind.Session, null, @"D:\other\repo", claudeHome));
        }

        [Fact]
        public void CorruptStoreFile_IsIgnored_AndOverwrittenOnSave()
        {
            File.WriteAllText(Path.Combine(session, ClaudeSessionStore.FileName), "{not json");
            Assert.Null(ClaudeSessionStore.Find(session, AnalysisKind.Session, null, Repo, claudeHome));

            ClaudeSessionStore.Save(session, AnalysisKind.Session, null, new ClaudeSessionRecord(Id, Repo, DateTime.UtcNow, false));
            Transcript(Repo, Id);
            Assert.NotNull(ClaudeSessionStore.Find(session, AnalysisKind.Session, null, Repo, claudeHome));
        }

        [Fact]
        public void NewRun_PinsTheSessionId_InAppAndInTerminal()
        {
            var app = ClaudeRunner.BuildArgs("p", null, null, Id);
            Assert.Equal(Id, app[app.ToList().IndexOf("--session-id") + 1]);
            Assert.DoesNotContain("--resume", app);

            var term = ClaudeTerminal.BuildArgs(null, null, "p", Id);
            Assert.Equal(Id, term[term.ToList().IndexOf("--session-id") + 1]);
        }

        [Fact]
        public void Conversation_Attach_ContinuesASavedAnswer()
        {
            var c = new ClaudeConversation();
            c.Attach(Id, "Kết quả cũ");

            Assert.Equal(Id, c.SessionId);
            Assert.Equal("Kết quả cũ", c.Text);

            c.BeginRun("hỏi thêm");
            c.Apply(new Done("Trả lời mới", false));
            Assert.StartsWith("Kết quả cũ", c.SavedText);
            Assert.Contains("Bạn hỏi: hỏi thêm", c.SavedText);
            Assert.EndsWith("Trả lời mới", c.SavedText);
        }
    }
}

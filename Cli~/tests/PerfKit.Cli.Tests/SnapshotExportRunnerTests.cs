using PerfKit.Cli;
using PerfKit.Cli.Snapshot;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SnapshotExportRunnerTests
    {
        [Fact]
        public void ReadProjectVersion_Parses()
        {
            var dir = Path.Combine(Path.GetTempPath(), "pk_ver_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(dir, "ProjectSettings"));
            try
            {
                File.WriteAllText(Path.Combine(dir, "ProjectSettings", "ProjectVersion.txt"),
                    "m_EditorVersion: 6000.0.66f2\nm_EditorVersionWithRevision: 6000.0.66f2 (b20bc5da3050)\n");
                Assert.Equal("6000.0.66f2", UnityLocator.ReadProjectVersion(dir));
                Assert.Null(UnityLocator.ReadProjectVersion(Path.Combine(dir, "nope")));
            }
            finally { Directory.Delete(dir, true); }
        }

        [Fact]
        public void Find_NoUnity_ReturnsNull()
        {
            Assert.Null(UnityLocator.Find(null, "0.0.0f0-does-not-exist"));
            Assert.Null(UnityLocator.Find(Path.Combine(Path.GetTempPath(), "no-such-unity.exe"), "0.0.0f0-does-not-exist"));
        }

        [Fact]
        public void Find_ConfiguredExisting_Wins()
        {
            var f = Path.GetTempFileName();
            try { Assert.Equal(f, UnityLocator.Find(f, "0.0.0f0")); }
            finally { File.Delete(f); }
        }

        [Fact]
        public void BuildArgs_PathWithSpaces()
        {
            var args = SnapshotExportRunner.BuildArgs(@"C:\my repo\SnapshotReader~", @"C:\a b\Yarn Fever!.snap", @"C:\a b\x.memory.json", @"C:\a b\x.export.log");
            Assert.Contains(@"C:\my repo\SnapshotReader~", args);
            Assert.Contains(@"C:\a b\Yarn Fever!.snap", args);
            Assert.DoesNotContain(args, a => a.StartsWith("\""));
        }

        [Fact]
        public void BuildArgs_MatchesGlobalConstraint()
        {
            var args = SnapshotExportRunner.BuildArgs("R", "S", "J", "L");
            Assert.Equal(new[]
            {
                "-batchmode", "-nographics", "-projectPath", "R", "-executeMethod", "PerfKit.SnapshotExporter.Run",
                "-perfkitSnap", "S", "-perfkitOut", "J", "-logFile", "L", "-quit",
            }, args);
        }

        [Fact]
        public async Task ExportAsync_MissingUnity_Throws()
        {
            await Assert.ThrowsAsync<CliException>(() => SnapshotExportRunner.ExportAsync(
                Path.Combine(Path.GetTempPath(), "no-such-unity.exe"), "R", Path.Combine(Path.GetTempPath(), "a.snap"), null, CancellationToken.None));
        }
    }
}

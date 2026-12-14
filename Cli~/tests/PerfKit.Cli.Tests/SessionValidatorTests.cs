using Bravestars.Perf;
using PerfKit.Cli.Validation;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SessionValidatorTests
    {
        static bool Has(ValidationReport r, string code, Severity severity) => r.Issues.Any(i => i.Code == code && i.Severity == severity);

        [Fact]
        public void ValidSynthetic_HasNoErrors()
        {
            using var s = new SyntheticSession(frames: 200);
            var r = SessionValidator.Validate(s.Directory);
            Assert.True(r.IsValid, string.Join(";", r.Issues.Select(i => i.Code)));
            Assert.Equal(s.Directory, r.SessionDir);
        }

        [Fact]
        public void MissingMeta_IsNoSession()
        {
            using var s = new SyntheticSession(frames: 50);
            File.Delete(Path.Combine(s.Directory, ArtifactSchema.MetaFile));
            var r = SessionValidator.Validate(s.Directory);
            Assert.False(r.IsValid);
            Assert.True(Has(r, "no_session", Severity.Error));
            Assert.Null(r.SessionDir);
        }

        [Fact]
        public void BrokenMetaJson_IsMetaUnreadable()
        {
            using var s = new SyntheticSession(frames: 50);
            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.MetaFile), "{ nope");
            Assert.True(Has(SessionValidator.Validate(s.Directory), "meta_unreadable", Severity.Error));
        }

        [Fact]
        public void SchemaVersion99_IsUnsupported()
        {
            using var s = new SyntheticSession(frames: 50);
            var p = Path.Combine(s.Directory, ArtifactSchema.MetaFile);
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            node["schemaVersion"] = 99;
            File.WriteAllText(p, node.ToJsonString());
            Assert.True(Has(SessionValidator.Validate(s.Directory), "schema_unsupported", Severity.Error));
        }

        [Fact]
        public void FramesHeaderChanged_IsError()
        {
            using var s = new SyntheticSession(frames: 50);
            var p = Path.Combine(s.Directory, ArtifactSchema.FramesFile);
            File.WriteAllText(p, File.ReadAllText(p).Replace("dt_ms", "delta"));
            Assert.True(Has(SessionValidator.Validate(s.Directory), "frames_header", Severity.Error));
        }

        [Fact]
        public void FramesMissing_IsError()
        {
            using var s = new SyntheticSession(frames: 50);
            File.Delete(Path.Combine(s.Directory, ArtifactSchema.FramesFile));
            Assert.True(Has(SessionValidator.Validate(s.Directory), "frames_missing", Severity.Error));
        }

        [Fact]
        public void TimeGoesBackwards_IsError()
        {
            using var s = new SyntheticSession(frames: 50);
            var p = Path.Combine(s.Directory, ArtifactSchema.FramesFile);
            var lines = File.ReadAllLines(p);
            var f = lines[20].Split(',');
            f[1] = "0.001";
            lines[20] = string.Join(',', f);
            File.WriteAllLines(p, lines);
            Assert.True(Has(SessionValidator.Validate(s.Directory), "time_not_increasing", Severity.Error));
        }

        [Fact]
        public void BadMiddleRow_IsFramesRow_Once()
        {
            using var s = new SyntheticSession(frames: 50);
            var p = Path.Combine(s.Directory, ArtifactSchema.FramesFile);
            var lines = File.ReadAllLines(p);
            lines[10] = "1,2,3";
            lines[11] = "x,y";
            File.WriteAllLines(p, lines);
            var r = SessionValidator.Validate(s.Directory);
            Assert.Single(r.Issues, i => i.Code == "frames_row");
        }

        [Fact]
        public void TruncatedTails_AreWarningsNotErrors()
        {
            using var s = new SyntheticSession(frames: 50);
            var fp = Path.Combine(s.Directory, ArtifactSchema.FramesFile);
            var ft = File.ReadAllText(fp).TrimEnd('\n');
            File.WriteAllText(fp, ft[..^20]);
            var ep = Path.Combine(s.Directory, ArtifactSchema.EventsFile);
            var et = File.ReadAllText(ep).TrimEnd('\n');
            File.WriteAllText(ep, et[..^10]);
            File.WriteAllText(Path.Combine(s.Directory, ArtifactSchema.AliveFlagFile), "1");
            var r = SessionValidator.Validate(s.Directory);
            Assert.True(r.IsValid, string.Join(";", r.Issues.Select(i => i.Code)));
            Assert.True(Has(r, "frames_truncated_tail", Severity.Warning));
            Assert.True(Has(r, "jsonl_truncated_tail", Severity.Warning));
            Assert.True(Has(r, "alive_flag", Severity.Warning));
        }

        [Fact]
        public void SnapHeader_RequiresMagic()
        {
            using var s = new SyntheticSession(frames: 50);
            var snaps = Path.Combine(s.Directory, ArtifactSchema.SnapshotsDir);
            Directory.CreateDirectory(snaps);
            File.WriteAllBytes(Path.Combine(snaps, "good.snap"), new byte[] { 0xCD, 0xCD, 0xAB, 0xAE, 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(snaps, "bad.snap"), new byte[16]);
            File.WriteAllBytes(Path.Combine(snaps, "short.snap"), new byte[] { 0xCD, 0xCD });
            var r = SessionValidator.Validate(s.Directory);
            var bad = r.Issues.Where(i => i.Code == "snap_bad_header").Select(i => i.File).ToArray();
            Assert.Contains("snapshots/bad.snap", bad);
            Assert.Contains("snapshots/short.snap", bad);
            Assert.DoesNotContain("snapshots/good.snap", bad);
        }

        [Fact]
        public void PathToFileInsideSession_ResolvesSession()
        {
            using var s = new SyntheticSession(frames: 50);
            var snaps = Path.Combine(s.Directory, ArtifactSchema.SnapshotsDir);
            Directory.CreateDirectory(snaps);
            var snap = Path.Combine(snaps, "x.snap");
            File.WriteAllBytes(snap, Array.Empty<byte>());
            Assert.Equal(s.Directory, SessionValidator.FindSessionDir(snap));
            var r = SessionValidator.Validate(snap);
            Assert.Equal(s.Directory, r.SessionDir);
            Assert.True(Has(r, "snap_bad_header", Severity.Warning));
            Assert.True(r.IsValid);
        }

        [Fact]
        public void MetaFlags_ProduceWarnings()
        {
            using var s = new SyntheticSession(frames: 50, developmentBuild: false);
            var p = Path.Combine(s.Directory, ArtifactSchema.MetaFile);
            var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p))!.AsObject();
            node["isEditor"] = true;
            File.WriteAllText(p, node.ToJsonString());
            var r = SessionValidator.Validate(s.Directory);
            Assert.True(Has(r, "editor_session", Severity.Warning));
            Assert.True(Has(r, "release_build", Severity.Warning));
        }
    }
}

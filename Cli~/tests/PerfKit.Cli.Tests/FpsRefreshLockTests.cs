using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class FpsRefreshLockTests
    {
        static AnalysisResult Analyze(double hz, int target, double avgFps)
        {
            using var s = new SyntheticSession();
            var r = Analyzer.Analyze(SessionData.Load(s.Directory), null);
            r.Session.RefreshRateHz = hz;
            r.Session.TargetFrameRate = target;
            r.Frames.AvgFps = avgFps;
            Issues.Fill(r);
            return r;
        }

        static bool Flagged(AnalysisResult r) => r.Issues.Any(i => i.Kind == "fps-refresh-lock");

        [Theory]
        [InlineData(90, 60, 44.7, "45")]   // 60 FPS game on a 90 Hz panel, measured at the cap
        [InlineData(144, 60, 47.9, "48")]
        public void FpsSittingAtTheRefreshCapIsReported(double hz, int target, double fps, string cap)
        {
            var issue = Assert.Single(Analyze(hz, target, fps).Issues, i => i.Kind == "fps-refresh-lock");
            Assert.Contains("FPS bị khoá do tần số màn hình không khớp", issue.Title);
            Assert.Contains("tối đa " + cap + " FPS", issue.Title);
            Assert.Contains("KitDisplayRefresh", issue.Detail);
        }

        [Theory]
        [InlineData(60, 60, 59)]
        [InlineData(120, 60, 59)]
        [InlineData(90, 30, 29)]
        [InlineData(59.94, 60, 59)]
        [InlineData(60, 120, 59)]   // target above the refresh rate: capped at 60, not a mismatch
        [InlineData(60, 45, 57.8)]  // recorded target is stale: the game ran near 60, so nothing is locked
        public void NoLockIsNotReported(double hz, int target, double fps) => Assert.False(Flagged(Analyze(hz, target, fps)));
    }
}

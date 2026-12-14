using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class JankDetectorTests
    {
        static byte[] Run(params double[] dt) => JankDetector.Classify(dt, new int[dt.Length]);

        [Fact]
        public void Jank_NeedsTwiceThePrevious3Average_AndOver83ms()
        {
            // 40 ms frames: 2× avg = 80, so 84 ms is a Jank, 83 ms is not (under 83.33)
            Assert.Equal(JankDetector.Jank, Run(40, 40, 40, 84)[3]);
            Assert.Equal(JankDetector.None, Run(40, 40, 40, 83)[3]);
            // 60 ms frames: 100 ms is over 83.33 but not over 2 × 60
            Assert.Equal(JankDetector.None, Run(60, 60, 60, 100)[3]);
        }

        [Fact]
        public void BigJank_Over125ms_IsAlsoCountedAsJank()
        {
            var t = new double[] { 1, 2, 3, 4 };
            var dt = new double[] { 16.7, 16.7, 16.7, 130 };
            var kinds = JankDetector.Classify(dt, new int[4]);
            Assert.Equal(JankDetector.BigJank, kinds[3]);
            var sum = JankDetector.Sum(t, dt, new int[4], kinds);
            Assert.Equal(1, sum.Janks);
            Assert.Equal(1, sum.BigJanks);
        }

        [Fact]
        public void FirstThreeFrames_AreNeverJank()
        {
            Assert.All(Run(500, 500, 500), k => Assert.Equal(JankDetector.None, k));
        }

        [Fact]
        public void SlowRun_StopsBeingJankOnceTheAverageCatchesUp()
        {
            // 100 ms after 16.7 ms frames: the 2nd slow frame still beats 2 × 44.5 ms, the 3rd (2 × 72.2) does not
            var kinds = Run(16.7, 16.7, 16.7, 100, 100, 100, 16.7);
            Assert.Equal(new byte[] { 0, 0, 0, 1, 1, 0, 0 }, kinds);
        }

        [Fact]
        public void ExcludedFrames_AreSkipped_AlsoAsHistory()
        {
            var dt = new double[] { 16.7, 16.7, 5000, 16.7, 100 };
            var flags = new[] { 0, 0, FrameFlagBits.ToolFreeze, 0, 0 };
            var kinds = JankDetector.Classify(dt, flags);
            Assert.Equal(JankDetector.None, kinds[2]);
            Assert.Equal(JankDetector.Jank, kinds[4]);
        }

        [Fact]
        public void Stutter_IsJankTimeOverTotalTime()
        {
            var dt = new double[] { 20, 20, 20, 100, 20, 20, 20, 20, 20, 140 };
            var t = new double[dt.Length];
            for (var i = 1; i < t.Length; i++) t[i] = t[i - 1] + dt[i] / 1000;
            var flags = new int[dt.Length];
            var kinds = JankDetector.Classify(dt, flags);
            var sum = JankDetector.Sum(t, dt, flags, kinds);
            Assert.Equal(2, sum.Janks);
            Assert.Equal(1, sum.BigJanks);
            Assert.Equal(100.0 * 240 / 400, sum.StutterPercent!.Value, 6);
            Assert.Equal(2 / (400 / 600000.0), sum.Per10Min(sum.Janks)!.Value, 6);
        }
    }
}

using Bravestars.Perf;

namespace PerfKit.Cli.Analysis
{
    /// <summary>
    /// Stutter rules, applied to frames.csv dt:
    /// Jank = frame time &gt; 2 × average of the previous 3 frames AND &gt; 2 film frames (1000/24 × 2 ≈ 83.33 ms);
    /// BigJank = the same with 3 film frames (125 ms), so every BigJank is also a Jank;
    /// Stutter = total time of the Jank frames ÷ total time (%).
    /// Only frames used for statistics count (excluded frames and missing dt are skipped, also as history), and the first
    /// three of them are never a Jank (no history yet). PerfKit measures the game loop, not display intervals
    /// (SurfaceFlinger), so tools that read the display give close but not identical numbers.
    /// </summary>
    public static class JankDetector
    {
        public const byte None = 0, Jank = 1, BigJank = 2;
        public const double FilmFrameMs = 1000.0 / 24;
        public const double JankMs = FilmFrameMs * 2;
        public const double BigJankMs = FilmFrameMs * 3;

        /// <summary>One entry per frame: <see cref="None"/>, <see cref="Jank"/> or <see cref="BigJank"/>.</summary>
        public static byte[] Classify(double[] dt, int[] flags)
        {
            var kinds = new byte[dt.Length];
            double p1 = 0, p2 = 0, p3 = 0; // previous three included frames, newest first
            var history = 0;
            for (var i = 0; i < dt.Length; i++)
            {
                if ((flags[i] & FrameFlagBits.ExcludedMask) != 0 || double.IsNaN(dt[i]))
                    continue;
                var d = dt[i];
                if (history >= 3)
                {
                    var twiceAvg = 2 * (p1 + p2 + p3) / 3;
                    if (d > twiceAvg && d > BigJankMs) kinds[i] = BigJank;
                    else if (d > twiceAvg && d > JankMs) kinds[i] = Jank;
                }
                p3 = p2;
                p2 = p1;
                p1 = d;
                history++;
            }
            return kinds;
        }

        public sealed record Totals(int Janks, int BigJanks, double JankMs, double TimeMs)
        {
            public double? StutterPercent => TimeMs > 0 ? 100 * JankMs / TimeMs : null;
            public double? Per10Min(int count) => TimeMs > 0 ? count / (TimeMs / 600000.0) : null;
        }

        /// <summary>Counts over the included frames with start &lt; t ≤ end (all frames when the range is open).</summary>
        public static Totals Sum(double[] t, double[] dt, int[] flags, byte[] kinds, double start = double.NegativeInfinity,
            double end = double.PositiveInfinity)
        {
            int janks = 0, big = 0;
            double jankMs = 0, timeMs = 0;
            for (var i = 0; i < dt.Length; i++)
            {
                if (!(t[i] > start && t[i] <= end) || (flags[i] & FrameFlagBits.ExcludedMask) != 0 || double.IsNaN(dt[i]))
                    continue;
                timeMs += dt[i];
                if (kinds[i] == None)
                    continue;
                janks++;
                jankMs += dt[i];
                if (kinds[i] == BigJank) big++;
            }
            return new Totals(janks, big, jankMs, timeMs);
        }
    }
}

// Pure logic: no UnityEngine usage (unit-tested from the CLI test project).
#nullable disable
using System;

namespace Bravestars.Perf
{
    /// <summary>
    /// Fixed-resolution histogram (0.1 ms buckets up to 1000 ms) for allocation-free percentiles over an unbounded
    /// number of frames. Percentiles are accurate to one bucket; min/max/mean are exact.
    /// The CLI recomputes exact percentiles from frames.csv; this is for on-device segment results and the overlay.
    /// </summary>
    public sealed class FrameTimeHistogram
    {
        public const float BucketMs = 0.1f;
        public const int BucketCount = 10000;

        readonly int[] buckets = new int[BucketCount + 1]; // last bucket = overflow (>= 1000 ms)

        public int Count { get; private set; }
        public double SumMs { get; private set; }
        public float MinMs { get; private set; } = float.MaxValue;
        public float MaxMs { get; private set; }
        public double MeanMs => Count == 0 ? 0 : SumMs / Count;

        public void Add(float ms)
        {
            if (float.IsNaN(ms) || ms < 0f)
                return;

            var index = (int)(ms / BucketMs);
            if (index > BucketCount)
                index = BucketCount;
            buckets[index]++;
            Count++;
            SumMs += ms;
            if (ms < MinMs) MinMs = ms;
            if (ms > MaxMs) MaxMs = ms;
        }

        /// <summary>Nearest-rank percentile, p in [0, 1]. Returns the bucket midpoint, clamped to [min, max].</summary>
        public float Percentile(double p)
        {
            if (Count == 0)
                return 0f;

            var rank = (int)Math.Ceiling(Math.Max(0, Math.Min(1, p)) * Count);
            if (rank < 1) rank = 1;

            var seen = 0;
            for (var i = 0; i <= BucketCount; i++)
            {
                seen += buckets[i];
                if (seen < rank)
                    continue;
                if (i == BucketCount)
                    return MaxMs;
                var mid = (i + 0.5f) * BucketMs;
                return Math.Max(MinMs, Math.Min(MaxMs, mid));
            }

            return MaxMs;
        }

        public void Clear()
        {
            Array.Clear(buckets, 0, buckets.Length);
            Count = 0;
            SumMs = 0;
            MinMs = float.MaxValue;
            MaxMs = 0f;
        }
    }
}

// Pure logic: no UnityEngine usage (unit-tested from the CLI test project).
#nullable disable
using System;

namespace Bravestars.Perf
{
    /// <summary>
    /// Flags a frame as a hitch when <c>dt &gt; max(absoluteMs, median * ratio)</c>, where the median is taken over a
    /// sliding window of recent frames. Relative to the median so 30 fps and 60 fps games both work. No allocation
    /// after construction.
    /// </summary>
    public sealed class HitchDetector
    {
        readonly float[] window;
        readonly float[] scratch;
        readonly float absoluteMs;
        readonly float ratio;
        readonly int recomputeEvery;
        readonly int minSamples;
        int count;
        int head;
        int sinceRecompute;

        public HitchDetector(int windowSize, float absoluteMs, float ratio, int recomputeEvery)
        {
            windowSize = Math.Max(3, windowSize);
            window = new float[windowSize];
            scratch = new float[windowSize];
            this.absoluteMs = Math.Max(0f, absoluteMs);
            this.ratio = Math.Max(1f, ratio);
            this.recomputeEvery = Math.Max(1, recomputeEvery);
            minSamples = Math.Min(15, windowSize);
        }

        public float Median { get; private set; }

        /// <summary>Threshold used for the last <see cref="Push"/> (0 while the window is still filling).</summary>
        public float LastThresholdMs { get; private set; }

        /// <summary>Feeds one frame. Returns true when it is a hitch. Never reports during the first frames.</summary>
        public bool Push(float deltaMs)
        {
            var hitch = false;
            if (count >= minSamples)
            {
                LastThresholdMs = Math.Max(absoluteMs, Median * ratio);
                hitch = deltaMs > LastThresholdMs;
            }
            else
            {
                LastThresholdMs = 0f;
            }

            window[head] = deltaMs;
            head = (head + 1) % window.Length;
            if (count < window.Length)
                count++;

            sinceRecompute++;
            if (count <= minSamples || sinceRecompute >= recomputeEvery)
            {
                RecomputeMedian();
                sinceRecompute = 0;
            }

            return hitch;
        }

        public void Reset()
        {
            count = 0;
            head = 0;
            sinceRecompute = 0;
            Median = 0f;
            LastThresholdMs = 0f;
        }

        void RecomputeMedian()
        {
            Array.Copy(window, scratch, count);
            Array.Sort(scratch, 0, count);
            var mid = count / 2;
            Median = count % 2 == 1 ? scratch[mid] : (scratch[mid - 1] + scratch[mid]) * 0.5f;
        }
    }
}

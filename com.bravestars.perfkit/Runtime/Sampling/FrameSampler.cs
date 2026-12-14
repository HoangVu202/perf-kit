using System;
using System.Collections.Generic;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Builds one <see cref="FrameSample"/> per frame while measuring, runs hitch and GC detection, feeds open
    /// segments and the writer. No allocation per frame except when an event is raised.
    /// </summary>
    internal sealed class FrameSampler
    {
        const int TopMarkerCount = 3;
        const double GcSpikeEventCooldownSeconds = 1.0;

        readonly PerfKitConfig config;
        readonly CounterCatalog catalog;
        readonly PerfEventBus events;
        readonly HitchDetector detector;
        readonly FrameSample[] ring;
        readonly List<SegmentAccumulator> openSegments = new List<SegmentAccumulator>();
        readonly Stack<SegmentAccumulator> pool = new Stack<SegmentAccumulator>();
        readonly CounterCatalog.MarkerValue[] topMarkers = new CounterCatalog.MarkerValue[TopMarkerCount];
        readonly FrameTiming[] frameTimings = new FrameTiming[1];

        int ringHead;
        int ringCount;
        int pendingFlags;
        long dripBytes;
        int dripFrames;
        double lastGcSpikeEventTime = double.NegativeInfinity;

        public FrameSampler(PerfKitConfig config, CounterCatalog catalog, PerfEventBus events)
        {
            this.config = config;
            this.catalog = catalog;
            this.events = events;
            detector = new HitchDetector(config.medianWindowFrames, config.hitchThresholdMs, config.hitchRatio,
                config.medianRecomputeEveryFrames);
            ring = new FrameSample[Mathf.Max(30, config.ringBufferSize)];
            HitchDetection = config.hitchDetection;
            GcAndManagedMemory = config.gcAndManagedMemory;
            DetailedCounters = config.detailedCounters;
        }

        // Module toggles. Only changed while not measuring.
        public bool HitchDetection { get; set; }
        public bool GcAndManagedMemory { get; set; }
        public bool DetailedCounters { get; set; }

        public int TotalFrames { get; private set; }
        public int TotalHitches { get; private set; }
        public float MedianMs => detector.Median;

        public void Begin()
        {
            detector.Reset();
            ringHead = 0;
            ringCount = 0;
            TotalFrames = 0;
            TotalHitches = 0;
            dripBytes = 0;
            dripFrames = 0;
            lastGcSpikeEventTime = double.NegativeInfinity;
            pendingFlags = FrameFlagBits.First;
        }

        /// <summary>Adds <see cref="FrameFlagBits"/> to the next sampled frame (its delta covers the current frame).</summary>
        public void FlagNextFrame(int bits) => pendingFlags |= bits;

        public SegmentAccumulator OpenSegment(string name, int loopIndex, double now)
        {
            var segment = pool.Count > 0 ? pool.Pop() : new SegmentAccumulator();
            segment.Open(name, loopIndex, now);
            openSegments.Add(segment);
            return segment;
        }

        public SegmentResult CloseSegment(SegmentAccumulator segment, double now)
        {
            if (segment == null || !openSegments.Remove(segment))
                return null;
            var result = segment.Close(now);
            pool.Push(segment);
            return result;
        }

        public void CloseAllSegments(double now)
        {
            foreach (var s in openSegments)
            {
                s.Close(now);
                pool.Push(s);
            }
            openSegments.Clear();
        }

        public void Tick(double now, PerfWriter writer)
        {
            var s = new FrameSample
            {
                Frame = Time.frameCount,
                Time = now,
                DeltaMs = Time.unscaledDeltaTime * 1000f,
                Flags = pendingFlags,
            };
            pendingFlags = 0;

            ReadCounters(ref s);

            if (HitchDetection && !s.IsExcluded && detector.Push(s.DeltaMs))
            {
                s.Flags |= FrameFlagBits.Hitch;
                TotalHitches++;
                RaiseHitch(in s);
            }

            if (GcAndManagedMemory && s.GcAllocBytes >= 0)
                DetectGc(in s);

            for (var i = 0; i < openSegments.Count; i++)
                openSegments[i].Add(in s);

            ring[ringHead] = s;
            ringHead = (ringHead + 1) % ring.Length;
            if (ringCount < ring.Length)
                ringCount++;

            writer?.AppendFrame(in s);
            TotalFrames++;
        }

        /// <summary>Average fps over the in-memory ring, excluding flagged frames.</summary>
        public float RecentAverageFps()
        {
            double sum = 0;
            var n = 0;
            for (var i = 0; i < ringCount; i++)
            {
                if (ring[i].IsExcluded)
                    continue;
                sum += ring[i].DeltaMs;
                n++;
            }
            return sum > 0 ? (float)(n * 1000.0 / sum) : 0f;
        }

        void ReadCounters(ref FrameSample s)
        {
            if (GcAndManagedMemory)
            {
                s.GcCount = GC.CollectionCount(0);
                s.ManagedHeapBytes = GC.GetTotalMemory(false);
                s.GcAllocBytes = catalog.GetLong(Metric.GcAllocPerFrame);
                s.GcAllocCount = catalog.GetLong(Metric.GcAllocCountPerFrame);
            }
            else
            {
                s.GcCount = -1;
                s.ManagedHeapBytes = -1;
                s.GcAllocBytes = -1;
                s.GcAllocCount = -1;
            }

            if (DetailedCounters)
            {
                s.MainThreadMs = catalog.GetMs(Metric.MainThreadTime);
                s.RenderThreadMs = catalog.GetMs(Metric.RenderThreadTime);
                s.TotalReservedBytes = catalog.GetLong(Metric.TotalReservedMemory);
                s.SystemUsedBytes = catalog.GetLong(Metric.SystemUsedMemory);
                s.GcReservedBytes = catalog.GetLong(Metric.GcReservedMemory);
                s.GfxUsedBytes = catalog.GetLong(Metric.GfxUsedMemory);
                s.DrawCalls = catalog.GetLong(Metric.DrawCalls);
                s.SetPassCalls = catalog.GetLong(Metric.SetPassCalls);
                s.Batches = catalog.GetLong(Metric.Batches);
                s.Triangles = catalog.GetLong(Metric.Triangles);
                s.Vertices = catalog.GetLong(Metric.Vertices);
                for (var c = 0; c < CpuCategories.Count; c++)
                    s.SetCpu(c, catalog.GetCpuMs(c));
                s.GpuMs = ReadGpuMs();
                for (var r = 0; r < RenderBreakdown.Count; r++)
                    s.SetRender(r, catalog.GetRenderMs(r));
            }
            else
            {
                s.MainThreadMs = -1f;
                s.RenderThreadMs = -1f;
                s.TotalReservedBytes = -1;
                s.SystemUsedBytes = -1;
                s.GcReservedBytes = -1;
                s.GfxUsedBytes = -1;
                s.DrawCalls = -1;
                s.SetPassCalls = -1;
                s.Batches = -1;
                s.Triangles = -1;
                s.Vertices = -1;
                s.ClearCpu();
                s.ClearRender();
                s.GpuMs = -1f;
            }
        }

        /// <summary>
        /// GPU time of the latest frame the GPU finished (Player Settings > Frame Timing Stats). -1 when the setting is off
        /// or the device does not report it (GLES needs GL_EXT_disjoint_timer_query).
        /// </summary>
        float ReadGpuMs()
        {
            if (!FrameTimingManager.IsFeatureEnabled())
                return -1f;
            FrameTimingManager.CaptureFrameTimings();
            if (FrameTimingManager.GetLatestTimings(1, frameTimings) == 0)
                return -1f;
            var gpu = frameTimings[0].gpuFrameTime;
            return gpu > 0 ? (float)gpu : -1f;
        }

        void RaiseHitch(in FrameSample s)
        {
            // Profiler recorders and unscaledDeltaTime both describe the previous frame, so the markers match the hitch.
            var n = catalog.GetTopMarkers(topMarkers);
            events.EmitBuiltin(BuiltinEventIds.HitchDetected,
                ("dt_ms", Math.Round(s.DeltaMs, 3)),
                ("median_ms", Math.Round(detector.Median, 3)),
                ("threshold_ms", Math.Round(detector.LastThresholdMs, 3)),
                ("top1", n > 0 ? topMarkers[0].Name : null),
                ("top1_ms", n > 0 ? Math.Round(topMarkers[0].Ms, 3) : (object)null),
                ("top2", n > 1 ? topMarkers[1].Name : null),
                ("top2_ms", n > 1 ? Math.Round(topMarkers[1].Ms, 3) : (object)null),
                ("top3", n > 2 ? topMarkers[2].Name : null),
                ("top3_ms", n > 2 ? Math.Round(topMarkers[2].Ms, 3) : (object)null));
        }

        void DetectGc(in FrameSample s)
        {
            if (s.GcAllocBytes > config.gcSpikeKB * 1024L && s.Time - lastGcSpikeEventTime >= GcSpikeEventCooldownSeconds)
            {
                lastGcSpikeEventTime = s.Time;
                events.EmitBuiltin(BuiltinEventIds.GcSpike, ("bytes", s.GcAllocBytes), ("count", s.GcAllocCount));
            }

            dripBytes += s.GcAllocBytes;
            dripFrames++;
            if (dripFrames < Mathf.Max(1, config.gcDripWindowFrames))
                return;

            var avg = (double)dripBytes / dripFrames;
            if (avg > config.gcDripKBPerFrame * 1024.0)
                events.EmitBuiltin(BuiltinEventIds.GcDrip, ("avg_bytes_per_frame", Math.Round(avg, 1)), ("frames", dripFrames));
            dripBytes = 0;
            dripFrames = 0;
        }
    }
}

// Pure logic: no UnityEngine usage (unit-tested from the CLI test project).
#nullable disable
namespace Bravestars.Perf
{
    /// <summary>Result of a closed segment: one entry of steps.json.</summary>
    public sealed class SegmentResult
    {
        public string Name;
        public int LoopIndex = -1;
        public bool Failed;
        public string FailReason;
        public double StartTime;
        public double EndTime;
        public int Frames;
        public int ExcludedFrames;
        public float MinMs;
        public float MedianMs;
        public float P95Ms;
        public float P99Ms;
        public float MaxMs;
        public double MeanMs;
        public int Hitches;
        /// <summary>-1 when GC alloc per frame is not available.</summary>
        public long GcAllocTotalBytes = -1;
        public int GcCollections;
        public long ManagedHeapStartBytes = -1;
        public long ManagedHeapEndBytes = -1;
        public long SystemUsedStartBytes = -1;
        public long SystemUsedEndBytes = -1;

        public double DurationSeconds => EndTime - StartTime;
        public double AverageFps => MeanMs > 0 ? 1000.0 / MeanMs : 0;
        public double GcAllocAvgBytesPerFrame => GcAllocTotalBytes < 0 || Frames == 0 ? -1 : (double)GcAllocTotalBytes / Frames;

        public void WriteJson(PerfJsonWriter w)
        {
            w.BeginObject()
                .Prop("name", Name)
                .Prop("loop", LoopIndex)
                .Prop("failed", Failed)
                .Name("failReason").Value(FailReason)
                .Prop("startTime", StartTime)
                .Prop("endTime", EndTime)
                .Prop("durationSeconds", DurationSeconds)
                .Prop("frames", Frames)
                .Prop("excludedFrames", ExcludedFrames)
                .Prop("avgFps", AverageFps)
                .Prop("minMs", MinMs)
                .Prop("medianMs", MedianMs)
                .Prop("meanMs", MeanMs)
                .Prop("p95Ms", P95Ms)
                .Prop("p99Ms", P99Ms)
                .Prop("maxMs", MaxMs)
                .Prop("hitches", Hitches)
                .PropOptional("gcAllocTotalBytes", GcAllocTotalBytes)
                .PropOptional("gcAllocAvgBytesPerFrame", GcAllocAvgBytesPerFrame)
                .Prop("gcCollections", GcCollections)
                .PropOptional("managedHeapStartBytes", ManagedHeapStartBytes)
                .PropOptional("managedHeapEndBytes", ManagedHeapEndBytes)
                .PropOptional("systemUsedStartBytes", SystemUsedStartBytes)
                .PropOptional("systemUsedEndBytes", SystemUsedEndBytes)
                .EndObject();
        }
    }

    /// <summary>
    /// Accumulates frames between Open and Close. Reusable (pooled by the sampler) so steps do not allocate the
    /// histogram each time.
    /// </summary>
    public sealed class SegmentAccumulator
    {
        readonly FrameTimeHistogram histogram = new FrameTimeHistogram();
        string name;
        int loopIndex;
        double startTime;
        double lastTime;
        int frames;
        int excluded;
        int hitches;
        long gcAllocTotal;
        bool gcAllocAvailable;
        int gcCountStart = -1;
        int gcCountLast = -1;
        long managedStart, managedLast;
        long systemStart, systemLast;

        public string Name => name;
        public bool IsOpen { get; private set; }
        public int Frames => frames;
        public int Hitches => hitches;
        public FrameTimeHistogram Histogram => histogram;

        public void Open(string segmentName, int loop, double time)
        {
            histogram.Clear();
            name = segmentName;
            loopIndex = loop;
            startTime = time;
            lastTime = time;
            frames = 0;
            excluded = 0;
            hitches = 0;
            gcAllocTotal = 0;
            gcAllocAvailable = false;
            gcCountStart = -1;
            gcCountLast = -1;
            managedStart = managedLast = -1;
            systemStart = systemLast = -1;
            IsOpen = true;
        }

        public void Add(in FrameSample s)
        {
            if (!IsOpen)
                return;

            frames++;
            lastTime = s.Time;

            if (gcCountStart < 0 && s.GcCount >= 0) gcCountStart = s.GcCount;
            if (s.GcCount >= 0) gcCountLast = s.GcCount;
            if (managedStart < 0) managedStart = s.ManagedHeapBytes;
            managedLast = s.ManagedHeapBytes;
            if (systemStart < 0) systemStart = s.SystemUsedBytes;
            systemLast = s.SystemUsedBytes;
            if (s.GcAllocBytes >= 0)
            {
                gcAllocAvailable = true;
                gcAllocTotal += s.GcAllocBytes;
            }

            if (s.IsExcluded)
            {
                excluded++;
                return;
            }

            histogram.Add(s.DeltaMs);
            if (s.IsHitch)
                hitches++;
        }

        public SegmentResult Close(double time)
        {
            IsOpen = false;
            return new SegmentResult
            {
                Name = name,
                LoopIndex = loopIndex,
                StartTime = startTime,
                EndTime = time > lastTime ? time : lastTime,
                Frames = frames,
                ExcludedFrames = excluded,
                MinMs = histogram.Count == 0 ? 0f : histogram.MinMs,
                MedianMs = histogram.Percentile(0.5),
                P95Ms = histogram.Percentile(0.95),
                P99Ms = histogram.Percentile(0.99),
                MaxMs = histogram.MaxMs,
                MeanMs = histogram.MeanMs,
                Hitches = hitches,
                GcAllocTotalBytes = gcAllocAvailable ? gcAllocTotal : -1,
                GcCollections = gcCountStart >= 0 ? gcCountLast - gcCountStart : 0,
                ManagedHeapStartBytes = managedStart,
                ManagedHeapEndBytes = managedLast,
                SystemUsedStartBytes = systemStart,
                SystemUsedEndBytes = systemLast,
            };
        }
    }
}

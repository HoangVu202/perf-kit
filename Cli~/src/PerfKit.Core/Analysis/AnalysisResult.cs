namespace PerfKit.Cli.Analysis
{
    // analysis.json (overview §7.2). Serialized camelCase. null = not available in this session.

    public static class Verdicts
    {
        public const string Pass = "pass";
        public const string Fail = "fail";
        public const string NoBudget = "no-budget";
    }

    public static class CheckStatus
    {
        public const string Pass = "pass";
        public const string Fail = "fail";
        public const string Skipped = "skipped";
    }

    public sealed class AnalysisResult
    {
        public int SchemaVersion { get; set; }
        public string AnalyzerVersion { get; set; } = "";
        public DateTime AnalyzedAtUtc { get; set; }
        public string Verdict { get; set; } = Verdicts.NoBudget;
        public SessionSection Session { get; set; } = new();
        public FrameStats Frames { get; set; } = new();
        public MemoryStats Memory { get; set; } = new();
        public GcStats Gc { get; set; } = new();
        public RenderStats? Render { get; set; }
        public CpuBreakdown? Cpu { get; set; }
        /// <summary>Rendering split by RenderBreakdown items (development builds); null when not recorded.</summary>
        public RenderCpuStats? RenderCpu { get; set; }
        /// <summary>Device heat over the session (Android, thermal monitor on); null without samples.</summary>
        public ThermalStats? Thermal { get; set; }
        /// <summary>GPU time per frame (FrameTimingManager); null when the build did not record it.</summary>
        public GpuStats? Gpu { get; set; }
        /// <summary>Adreno busy % read on the host (perfkit gpubusy → gpubusy.csv); null without that file.</summary>
        public GpuBusyStats? GpuBusy { get; set; }
        /// <summary>App / total CPU %, PSS, device RAM, battery power (Android system monitor, host_stats.csv); null without samples.</summary>
        public SystemStats? System { get; set; }
        /// <summary>Render / main thread CPU time against wall time; null without thread samples (older builds).</summary>
        public ThreadTimeStats? ThreadTime { get; set; }
        public List<HitchInfo> TopHitches { get; set; } = new();
        public List<StepStats> Steps { get; set; } = new();
        /// <summary>Steps aggregated by name over all loops.</summary>
        public List<StepGroup> StepGroups { get; set; } = new();
        /// <summary>GPU root-cause sweep (steps gpu.*) ranked against its baseline; null when the session has none.</summary>
        public GpuSweepResult? GpuSweep { get; set; }
        /// <summary>Memory at the end of each scenario loop; null without loops.</summary>
        public LoopStats? Loops { get; set; }
        public DiagnosticsSection Diagnostics { get; set; } = new();
        public EventStats Events { get; set; } = new();
        public BudgetSection? Budget { get; set; }
        public List<Issue> Issues { get; set; } = new();
        public List<TimelinePoint> Timeline { get; set; } = new();
        public List<string> UnavailableMetrics { get; set; } = new();
        public List<string> Warnings { get; set; } = new();
    }

    public sealed class SessionSection
    {
        public string Directory { get; set; } = "";
        public string? GameId { get; set; }
        public string? Version { get; set; }
        public string? SessionId { get; set; }
        public string? Label { get; set; }
        public string? ScenarioId { get; set; }
        /// <summary>completed, aborted, cancelled (null for manual sessions).</summary>
        public string? ScenarioResult { get; set; }
        public string? ScenarioReason { get; set; }
        public string? StartTimeUtc { get; set; }
        public double DurationSeconds { get; set; }
        public bool IsDevelopmentBuild { get; set; }
        public bool IsEditor { get; set; }
        public string? Platform { get; set; }
        public string? ScriptingBackend { get; set; }
        public string? DeviceModel { get; set; }
        public string? Chipset { get; set; }
        public string? Gpu { get; set; }
        public double? SystemMemoryMB { get; set; }
        public double? ApiLevel { get; set; }
        public double? RefreshRateHz { get; set; }
        public int? TargetFrameRate { get; set; }
        public string? DeviceTier { get; set; }
    }

    public sealed class FrameStats
    {
        public int Total { get; set; }
        public int Included { get; set; }
        public int ExcludedToolFreeze { get; set; }
        public int ExcludedWarmup { get; set; }
        public int ExcludedPaused { get; set; }
        public int ExcludedFirst { get; set; }
        public int ExcludedProfiling { get; set; }
        public double? AvgFps { get; set; }
        public double? MeanMs { get; set; }
        public double? MinMs { get; set; }
        public double? P50Ms { get; set; }
        public double? P90Ms { get; set; }
        public double? P95Ms { get; set; }
        public double? P99Ms { get; set; }
        public double? MaxMs { get; set; }
        public int Over33Ms { get; set; }
        public int Over50Ms { get; set; }
        public int Over100Ms { get; set; }
        public int Hitches { get; set; }
        public double? HitchesPerMinute { get; set; }
        /// <summary>PerfDog rules, see <see cref="JankDetector"/>. BigJanks are included in Janks.</summary>
        public int Janks { get; set; }
        public int BigJanks { get; set; }
        public double? JanksPer10Min { get; set; }
        public double? BigJanksPer10Min { get; set; }
        /// <summary>Time of the Jank frames over the time of the frames used for statistics (%).</summary>
        public double? StutterPercent { get; set; }
        public double? MainThreadP95Ms { get; set; }
        public double? RenderThreadP95Ms { get; set; }
    }

    public sealed class MemoryStats
    {
        public double? ManagedHeapStartMB { get; set; }
        public double? ManagedHeapEndMB { get; set; }
        public double? ManagedHeapPeakMB { get; set; }
        public double? ManagedHeapGrowthMB { get; set; }
        public double? SystemUsedStartMB { get; set; }
        public double? SystemUsedEndMB { get; set; }
        public double? SystemUsedPeakMB { get; set; }
        public double? SystemUsedGrowthMB { get; set; }
        public double? TotalReservedPeakMB { get; set; }
        public double? GfxUsedPeakMB { get; set; }
    }

    public sealed class GcStats
    {
        public int? Collections { get; set; }
        public double? CollectionsPerMinute { get; set; }
        public double? AllocTotalMB { get; set; }
        public double? AllocAvgKBPerFrame { get; set; }
        public double? AllocMaxKBInFrame { get; set; }
        public int SpikeEvents { get; set; }
        public int DripEvents { get; set; }
    }

    public sealed class RenderStats
    {
        public double? DrawCallsAvg { get; set; }
        public double? DrawCallsMax { get; set; }
        public double? BatchesAvg { get; set; }
        public double? SetPassCallsAvg { get; set; }
        public double? TrianglesAvg { get; set; }
        public double? TrianglesMax { get; set; }
        public double? VerticesAvg { get; set; }

        /// <summary>Per-frame spread over the frames used for statistics (min / avg / p95 / max).</summary>
        public CounterSummary? DrawCalls { get; set; }
        public CounterSummary? Batches { get; set; }
        public CounterSummary? SetPassCalls { get; set; }
        public CounterSummary? Triangles { get; set; }
        public CounterSummary? Vertices { get; set; }
    }

    public sealed class CounterSummary
    {
        public double Min { get; set; }
        public double Avg { get; set; }
        public double P95 { get; set; }
        public double Max { get; set; }
    }

    public sealed class HitchInfo
    {
        public int Frame { get; set; }
        public double Time { get; set; }
        public double DeltaMs { get; set; }
        public double? MedianMs { get; set; }
        public string? NearestEvent { get; set; }
        public List<MarkerCost> Markers { get; set; } = new();
        /// <summary>The two largest CPU categories of the hitch frame (ms), when the session recorded them.</summary>
        public List<MarkerCost> Cpu { get; set; } = new();
        /// <summary>
        /// Largest GPU time reported in the few frames after the hitch (GPU timings arrive late), when recorded.
        /// </summary>
        public double? GpuMs { get; set; }
    }

    public sealed record MarkerCost(string Name, double Ms);

    public sealed class StepStats
    {
        public string Name { get; set; } = "";
        public int Loop { get; set; }
        public bool Failed { get; set; }
        public string? FailReason { get; set; }
        public double DurationSeconds { get; set; }
        public int Frames { get; set; }
        public double? AvgFps { get; set; }
        public double? P95Ms { get; set; }
        public double? P99Ms { get; set; }
        public double? MaxMs { get; set; }
        public int Hitches { get; set; }
        /// <summary>PerfDog Jank / BigJank / Stutter over the step's frames (t in (start, end]); 0 / null without times.</summary>
        public int Janks { get; set; }
        public int BigJanks { get; set; }
        public double? StutterPercent { get; set; }
        public double? GcAllocKBPerFrame { get; set; }
        /// <summary>Session time (s) the step opened / closed; null in sessions written before steps.json had them.</summary>
        public double? StartTime { get; set; }
        public double? EndTime { get; set; }
        /// <summary>Average per frame over the step's frames (frames.csv, detailed counters on).</summary>
        public double? DrawCallsAvg { get; set; }
        public double? SetPassCallsAvg { get; set; }
        public double? TrianglesAvg { get; set; }
        /// <summary>Average of the gpubusy samples inside the step (%); null without samples.</summary>
        public double? GpuBusyPct { get; set; }
        /// <summary>System monitor averages inside the step (App CPU %, power on battery mW) and the PSS peak (MB).</summary>
        public double? AppCpuPct { get; set; }
        public double? PssPeakMB { get; set; }
        public double? PowerMW { get; set; }
        public int GpuBusySamples { get; set; }
    }

    public sealed class StepGroup
    {
        public string Name { get; set; } = "";
        public int Runs { get; set; }
        public int Failed { get; set; }
        public double? MedianDurationSeconds { get; set; }
        public double? MaxDurationSeconds { get; set; }
        public double? AvgFps { get; set; }
        /// <summary>Worst p95 over the runs.</summary>
        public double? WorstP95Ms { get; set; }
        public double? WorstMaxMs { get; set; }
        public int Hitches { get; set; }
        public int Janks { get; set; }
        public int BigJanks { get; set; }
        /// <summary>Jank time over the time of every run (%).</summary>
        public double? StutterPercent { get; set; }
        public double? GcAllocKBPerFrame { get; set; }
        /// <summary>Per-frame averages over every run, weighted by frames.</summary>
        public double? DrawCallsAvg { get; set; }
        public double? SetPassCallsAvg { get; set; }
        public double? TrianglesAvg { get; set; }
        /// <summary>Average of every gpubusy sample inside any run (%); null without samples.</summary>
        public double? GpuBusyPct { get; set; }
        public double? AppCpuPct { get; set; }
        public double? PssPeakMB { get; set; }
        public double? PowerMW { get; set; }
        public int GpuBusySamples { get; set; }
        public List<string> FailReasons { get; set; } = new();
    }

    public sealed class LoopStats
    {
        public int Count { get; set; }
        public int Failed { get; set; }
        /// <summary>Which counter <see cref="MemoryGrowthMBPer10Loops"/> is computed from: systemUsed, totalReserved or managedHeap.</summary>
        public string? Basis { get; set; }
        /// <summary>Least-squares slope × 10 over successful loops (the first one skipped when there are 4 or more).</summary>
        public double? MemoryGrowthMBPer10Loops { get; set; }
        public double? ManagedGrowthMBPer10Loops { get; set; }
        public int PointsUsed { get; set; }
        public List<LoopPoint> Points { get; set; } = new();
    }

    public sealed class LoopPoint
    {
        public int Loop { get; set; }
        public double Time { get; set; }
        public bool Failed { get; set; }
        public double? ManagedHeapMB { get; set; }
        public double? SystemUsedMB { get; set; }
        public double? TotalReservedMB { get; set; }
        public double? GfxUsedMB { get; set; }
    }

    public sealed class DiagnosticsSection
    {
        /// <summary>Null when the error watcher was off (no errors.jsonl).</summary>
        public ErrorStats? Errors { get; set; }
        /// <summary>Null when the ANR watchdog was off.</summary>
        public FreezeStats? Freezes { get; set; }
        /// <summary>How the process of this session ended (exit.json), when it did not end cleanly.</summary>
        public ExitInfo? SessionExit { get; set; }
        /// <summary>How the app run before this session ended (meta.previousExit).</summary>
        public ExitInfo? PreviousExit { get; set; }
        public List<string> Snapshots { get; set; } = new();
        public List<string> Screenshots { get; set; } = new();
        public List<string> ProfilerCaptures { get; set; } = new();
        public string? AnrTrace { get; set; }
    }

    public sealed class ErrorStats
    {
        public int Distinct { get; set; }
        public int Total { get; set; }
        public List<ErrorEntry> Top { get; set; } = new();
    }

    public sealed class ErrorEntry
    {
        public string Hash { get; set; } = "";
        public string Type { get; set; } = "";
        public string Message { get; set; } = "";
        public int Count { get; set; }
        public double FirstTime { get; set; }
        /// <summary>First stack lines, for locating the code.</summary>
        public string? Stack { get; set; }
    }

    public sealed class FreezeStats
    {
        public int Count { get; set; }
        public double? LongestSeconds { get; set; }
        /// <summary>A freeze with no freeze.ended line: the app was probably killed while frozen (ANR).</summary>
        public int Unrecovered { get; set; }
        public List<FreezeEntry> Items { get; set; } = new();
    }

    public sealed record FreezeEntry(double Time, double Seconds, bool Ended);

    public sealed class ExitInfo
    {
        public string? Source { get; set; }
        public string? Reason { get; set; }
        public string? Description { get; set; }
        public string? TimestampUtc { get; set; }
        public bool Abnormal { get; set; }
        public double? PssMB { get; set; }
    }

    public sealed class EventStats
    {
        public int Total { get; set; }
        public Dictionary<string, int> CountsById { get; set; } = new();
        public List<TimedLabel> Marks { get; set; } = new();
        public List<TimedLabel> Scenes { get; set; } = new();
        public int ToolFreezes { get; set; }
        public double ToolFreezeTotalMs { get; set; }
    }

    public sealed record TimedLabel(double Time, string Label);

    public sealed class BudgetSection
    {
        public string File { get; set; } = "";
        public string? Tier { get; set; }
        public int Failed { get; set; }
        public int Passed { get; set; }
        public int Skipped { get; set; }
        public List<BudgetCheck> Checks { get; set; } = new();
    }

    public sealed class BudgetCheck
    {
        public string Scope { get; set; } = "global";
        public string Metric { get; set; } = "";
        /// <summary>"&lt;=" or "&gt;=": how actual must compare to limit.</summary>
        public string Op { get; set; } = "<=";
        public double? Actual { get; set; }
        public double? Limit { get; set; }
        public string Status { get; set; } = CheckStatus.Skipped;
        public string? Note { get; set; }
    }

    /// <summary>Deterministic findings, ranked. Agents read these first; they do not change the verdict.</summary>
    public sealed class Issue
    {
        public string Severity { get; set; } = "info"; // high | medium | low | info
        public string Kind { get; set; } = "";
        public string Title { get; set; } = "";
        public string Detail { get; set; } = "";
    }

    public sealed class TimelinePoint
    {
        public double Time { get; set; }
        public double? Fps { get; set; }
        public double? MaxMs { get; set; }
        public int Hitches { get; set; }
        public int Janks { get; set; }
        public int BigJanks { get; set; }
        /// <summary>Time of this second's Jank frames and of all its frames used for statistics (ms).</summary>
        public double JankMs { get; set; }
        public double FrameMs { get; set; }
        public double? StutterPercent { get; set; }
        public double? ManagedHeapMB { get; set; }
        public double? SystemUsedMB { get; set; }
        /// <summary>Sum over the frames of this second.</summary>
        public double? GcAllocKB { get; set; }
        /// <summary>Average per frame over this second.</summary>
        public double? GcAllocKBPerFrame { get; set; }
        /// <summary>Largest single frame of this second.</summary>
        public double? GcAllocMaxKB { get; set; }
        /// <summary>Average per frame within the second.</summary>
        public double? DrawCalls { get; set; }
        public double? Batches { get; set; }
        public double? Triangles { get; set; }
        /// <summary>Average ms per frame within the second, one per <see cref="CpuBreakdown.Categories"/> entry.</summary>
        public double?[]? CpuMs { get; set; }
        /// <summary>Average ms per frame within the second, aligned with <see cref="RenderCpuStats.Main"/>.</summary>
        public double?[]? RenderMainMs { get; set; }
        /// <summary>Average ms per frame within the second, aligned with <see cref="RenderCpuStats.RenderThread"/>.</summary>
        public double?[]? RenderThreadMs { get; set; }
        /// <summary>Camera.Render split from the thread CPU time of the window around this second (ms per frame).</summary>
        public double? DriverWorkMs { get; set; }
        public double? DriverWaitMs { get; set; }
        /// <summary>Average of the gpubusy samples placed in this second (%).</summary>
        public double? TotalReservedMB { get; set; }
        public double? GcReservedMB { get; set; }
        public double? GfxUsedMB { get; set; }
        public double? GpuBusyPct { get; set; }
    }

    public sealed class GpuStats
    {
        /// <summary>Frames used for statistics that had a GPU time.</summary>
        public int Frames { get; set; }
        public double? AvgMs { get; set; }
        public double? P50Ms { get; set; }
        public double? P95Ms { get; set; }
        public double? MaxMs { get; set; }
        /// <summary>Frame budget the GPU is compared with (ms), from the median frame time (vsync rate).</summary>
        public double BudgetMs { get; set; }
        /// <summary>Share of frames whose GPU time exceeded the budget (%).</summary>
        public double? OverBudgetPercent { get; set; }
        /// <summary>Hitches whose GPU time covers most of the frame (GPU-bound) over all detected hitches.</summary>
        public int HitchesGpuBound { get; set; }
        public int HitchesWithGpu { get; set; }
    }

    /// <summary>
    /// Adreno GPU busy % (kgsl gpubusy), sampled from the host over adb about once per second. Placed on the session
    /// clock with meta.json startTimeUtc; samples outside the session are dropped.
    /// </summary>
    public sealed class GpuBusyStats
    {
        public string File { get; set; } = "";
        /// <summary>Samples inside the session (used for everything below).</summary>
        public int Samples { get; set; }
        /// <summary>Samples in the file that fell before the start or after the end of the session.</summary>
        public int Dropped { get; set; }
        public double? Avg { get; set; }
        public double? P50 { get; set; }
        public double? P95 { get; set; }
        public double? Max { get; set; }
    }


    /// <summary>
    /// Android system metrics (system.sampled events from the game, plus host_stats.csv read over adb by the Desktop
    /// app); null when neither is present.
    /// </summary>
    public sealed class SystemStats
    {
        public int Samples { get; set; }
        public int? Cores { get; set; }
        /// <summary>CPU time of the game process ÷ (time × cores), %.</summary>
        public double? AppCpuAvg { get; set; }
        public double? AppCpuP95 { get; set; }
        public double? AppCpuMax { get; set; }
        /// <summary>Whole device, %: from the game when /proc/stat was readable, else from host_stats.csv.</summary>
        public double? TotalCpuAvg { get; set; }
        public double? TotalCpuP95 { get; set; }
        public double? TotalCpuMax { get; set; }
        /// <summary>"device" or "adb"; null without total CPU.</summary>
        public string? TotalCpuSource { get; set; }
        public double? PssAvgMB { get; set; }
        public double? PssPeakMB { get; set; }
        public double? PssStartMB { get; set; }
        public double? PssEndMB { get; set; }
        public double? RssPeakMB { get; set; }
        public double? SwapPeakMB { get; set; }
        public double? MemTotalMB { get; set; }
        /// <summary>(MemTotal − MemAvailable) ÷ MemTotal, %.</summary>
        public double? RamUsedPeakPct { get; set; }
        /// <summary>Power on battery only (charger unplugged), mW.</summary>
        public double? PowerAvgMW { get; set; }
        public double? PowerP95MW { get; set; }
        public double? PowerMaxMW { get; set; }
        public double? CurrentAvgMA { get; set; }
        public double? VoltageAvgV { get; set; }
        /// <summary>Energy drawn while on battery, mWh.</summary>
        public double? EnergyMWh { get; set; }
        public double? BatterySeconds { get; set; }
        public double? ChargingSeconds { get; set; }
        public double? BatteryStartPct { get; set; }
        public double? BatteryEndPct { get; set; }
        /// <summary>How the raw BatteryManager current was read: "µA" (the spec) or "mA" (some vendors).</summary>
        public string? CurrentUnit { get; set; }
        public double? GpuMhzAvg { get; set; }
        public double? GpuMhzMax { get; set; }
        public List<SystemPoint> Points { get; set; } = new();
        /// <summary>host_stats.csv on the session clock.</summary>
        public List<HostPoint> Host { get; set; } = new();
    }

    public sealed class SystemPoint
    {
        public double Time { get; set; }
        public double? AppCpuPct { get; set; }
        public double? TotalCpuPct { get; set; }
        /// <summary>MHz per core; null entries = offline core.</summary>
        public int?[]? CpuMhz { get; set; }
        public double? PssMB { get; set; }
        public double? RssMB { get; set; }
        public double? SwapMB { get; set; }
        public double? VssMB { get; set; }
        public double? RamUsedPct { get; set; }
        public double? JavaMB { get; set; }
        public double? NativeMB { get; set; }
        public double? GraphicsMB { get; set; }
        public double? CodeMB { get; set; }
        public double? StackMB { get; set; }
        public double? OtherMB { get; set; }
        public double? SystemMB { get; set; }
        /// <summary>Battery current in mA, positive = drawn from the battery.</summary>
        public double? CurrentMA { get; set; }
        public double? VoltageV { get; set; }
        /// <summary>Null while charging (the current then mixes the charger in).</summary>
        public double? PowerMW { get; set; }
        public bool? Charging { get; set; }
        public double? BatteryPct { get; set; }
    }

    public sealed record HostPoint(double Time, double? TotalCpuPct, double? GpuBusyPct, double? GpuMhz);

    public sealed class ThermalStats
    {
        public int Samples { get; set; }
        public double? BatteryStartC { get; set; }
        public double? BatteryEndC { get; set; }
        public double? BatteryMaxC { get; set; }
        /// <summary>End minus start, °C.</summary>
        public double? BatteryRiseC { get; set; }
        /// <summary>Rise per 10 minutes over the session (least-squares slope), °C.</summary>
        public double? BatteryRiseCPer10Min { get; set; }
        /// <summary>Highest PowerManager thermal status: 0 none, 1 light, 2 moderate, 3 severe, 4 critical, 5 emergency, 6 shutdown.</summary>
        public int? MaxStatus { get; set; }
        public string? MaxStatusName { get; set; }
        /// <summary>Seconds spent at status moderate or above (the device is throttling).</summary>
        public double? SecondsThrottled { get; set; }
        /// <summary>Session time of the first sample at moderate or above.</summary>
        public double? FirstThrottledAt { get; set; }
        /// <summary>1.0 = throttling starts (Android 11+).</summary>
        public double? HeadroomMax { get; set; }
        public List<ThermalPoint> Points { get; set; } = new();
    }

    public sealed record ThermalPoint(double Time, double? BatteryC, int? Status, double? Headroom);

    /// <summary>Main-thread time split by PlayerLoop category (development builds only).</summary>
    public sealed class CpuBreakdown
    {
        public double MainThreadAvgMs { get; set; }
        /// <summary>Categories present in the session, stacking order, then "other" (main thread minus all of them).</summary>
        public List<CpuCategoryStats> Categories { get; set; } = new();
        /// <summary>GC.Collect runs nested inside the categories, so it is reported apart and not stacked.</summary>
        public CpuCategoryStats? Gc { get; set; }
    }

    /// <summary>
    /// Thread CPU time (schedstat) against wall time, per frame averages over the system.sampled windows. Splits the
    /// render thread's Camera.Render ("driver executes draw calls") into work and waiting inside the driver (mostly for
    /// the GPU). An estimate per window (~1 s), not per frame.
    /// </summary>
    public sealed class ThreadTimeStats
    {
        public int Windows { get; set; }
        /// <summary>Camera.Render on the render thread (ms per frame) = DriverWorkMs + DriverWaitMs.</summary>
        public double DriverMs { get; set; }
        public double DriverWorkMs { get; set; }
        public double DriverWaitMs { get; set; }
        public double DriverWaitP95Ms { get; set; }
        /// <summary>DriverWaitMs as a share of DriverMs.</summary>
        public double DriverWaitPercent { get; set; }
        /// <summary>Render thread: ran on a core / waited for a core / slept (ms per frame).</summary>
        public double RenderRunMs { get; set; }
        public double RenderRunqueueMs { get; set; }
        public double RenderSleepMs { get; set; }
        /// <summary>Main thread (UnityMain): ran on a core / waited for a core (ms per frame).</summary>
        public double? MainRunMs { get; set; }
        public double? MainRunqueueMs { get; set; }
    }

    public sealed class RenderCpuStats
    {
        public double? MainThreadAvgMs { get; set; }
        /// <summary>Main-thread items, stacking order. SharePercent = share of the main thread.</summary>
        public List<CpuCategoryStats> Main { get; set; } = new();
        /// <summary>Main-thread items that run inside <see cref="Main"/> (SetPass, batch submission): not stacked.</summary>
        public List<CpuCategoryStats> Nested { get; set; } = new();
        /// <summary>Render-thread items, stacking order. SharePercent = share of their sum.</summary>
        public List<CpuCategoryStats> RenderThread { get; set; } = new();
    }

    public sealed class CpuCategoryStats
    {
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public double AvgMs { get; set; }
        public double P95Ms { get; set; }
        public double MaxMs { get; set; }
        /// <summary>Average as a share of the average main-thread time.</summary>
        public double SharePercent { get; set; }
    }
}

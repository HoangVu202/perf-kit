// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System.Text;

namespace Bravestars.Perf
{
    /// <summary>Artifact contract (overview §7.1). Changing names or columns here is a breaking change.</summary>
    public static class ArtifactSchema
    {
        public const int SchemaVersion = 1;

        public const string DefaultRootFolder = "PerfKit";
        public const string SessionIdFormat = "yyyyMMdd_HHmmss";

        public const string MetaFile = "meta.json";
        public const string ManifestFile = "manifest.json";
        public const string FramesFile = "frames.csv";
        public const string EventsFile = "events.jsonl";
        public const string ErrorsFile = "errors.jsonl";
        public const string StepsFile = "steps.json";
        public const string SummaryFile = "summary.json";
        /// <summary>Written by the ANR watchdog thread directly, so it survives a kill during a freeze.</summary>
        public const string WatchdogFile = "watchdog.jsonl";
        /// <summary>How the process ended. Written into the session folder on the next launch (Android 11+).</summary>
        public const string ExitFile = "exit.json";
        public const string AnrTraceFile = "anr_trace.txt";
        /// <summary>At the artifact root: names the session still open. Left behind means the app died while measuring.</summary>
        public const string AliveFlagFile = "alive.flag";

        public const string SnapshotsDir = "snapshots";
        public const string ScreenshotsDir = "screenshots";
        public const string ProfilerDir = "profiler";

        // Written by the CLI next to the artifact (overview §7.2).
        public const string AnalysisFile = "analysis.json";
        public const string DigestFile = "digest.md";
        public const string ReportFile = "report.html";

        static string[] BuildFrameColumns()
        {
            var cpu = CpuCategories.All;
            var render = RenderBreakdown.All;
            var columns = new string[BaseFrameColumns.Length + cpu.Length + 1 + render.Length];
            BaseFrameColumns.CopyTo(columns, 0);
            var p = BaseFrameColumns.Length;
            for (var i = 0; i < cpu.Length; i++)
                columns[p++] = cpu[i].Column;
            columns[p++] = "gpu_ms"; // GPU time from FrameTimingManager, a few frames late
            for (var i = 0; i < render.Length; i++)
                columns[p++] = render[i].Column;
            return columns;
        }

        static readonly string[] BaseFrameColumns =
        {
            "frame",
            "t",
            "dt_ms",
            "main_ms",
            "render_ms",
            "gc_alloc_bytes",
            "gc_alloc_count",
            "gc_count",
            "managed_heap_bytes",
            "total_reserved_bytes",
            "system_used_bytes",
            "gc_reserved_bytes",
            "gfx_used_bytes",
            "draw_calls",
            "setpass_calls",
            "batches",
            "triangles",
            "vertices",
            "flags",
        };

        /// <summary>
        /// frames.csv columns, in order. Empty field = metric not available in this build. Readers look columns up by
        /// name, so new ones are only ever appended (the cpu_*_ms columns came after "flags", then gpu_ms, then rb_*_ms). Declared after
        /// <see cref="BaseFrameColumns"/>: static fields initialise in source order.
        /// </summary>
        public static readonly string[] FrameColumns = BuildFrameColumns();

        public static string FramesHeader => string.Join(",", FrameColumns);

        /// <summary>Keeps letters, digits, '.', '-' and '_'; everything else becomes '_'.</summary>
        public static string SanitizeFolderName(string value)
        {
            if (string.IsNullOrEmpty(value))
                return "unknown";

            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                var ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '.' || c == '-' || c == '_';
                sb.Append(ok ? c : '_');
            }

            var result = sb.ToString().Trim('.');
            return result.Length == 0 ? "unknown" : result;
        }
    }

    /// <summary>Bits of the frames.csv "flags" column.</summary>
    public static class FrameFlagBits
    {
        public const int Hitch = 1;
        /// <summary>The tool itself slowed this frame down (flush, snapshot, screenshot).</summary>
        public const int ToolFreeze = 2;
        public const int Warmup = 4;
        /// <summary>First frame after the app was paused / lost focus.</summary>
        public const int Paused = 8;
        /// <summary>First frame of the session (delta covers time before measuring started).</summary>
        public const int First = 16;
        /// <summary>The profiler binary log was recording (adds overhead).</summary>
        public const int Profiling = 32;

        /// <summary>Frames carrying any of these bits are excluded from frame-time statistics.</summary>
        public const int ExcludedMask = ToolFreeze | Warmup | Paused | First | Profiling;
    }

    /// <summary>Value of the "type" field in events.jsonl.</summary>
    public static class PerfEventTypes
    {
        public const string Builtin = "builtin";
        public const string Game = "game";
        public const string Mark = "mark";
        public const string Tool = "tool";
    }

    public static class BuiltinEventIds
    {
        public const string SessionStarted = "session.started";
        public const string SessionFinished = "session.finished";
        public const string ScenarioStarted = "scenario.started";
        public const string ScenarioFinished = "scenario.finished";
        public const string StepStarted = "step.started";
        public const string StepFinished = "step.finished";
        public const string LoopEnded = "loop.ended";
        public const string SceneLoaded = "scene.loaded";
        public const string HitchDetected = "hitch.detected";
        public const string GcSpike = "gc.spike";
        public const string GcDrip = "gc.drip";
        public const string MemoryThreshold = "memory.threshold";
        public const string ErrorLogged = "error.logged";
        public const string AppPaused = "app.paused";
        public const string AppResumed = "app.resumed";
        public const string ToolFreeze = "tool.freeze";
        public const string Mark = "mark";
        public const string Warning = "tool.warning";
        public const string SnapshotTaken = "snapshot.taken";
        public const string ScreenshotTaken = "screenshot.taken";
        public const string FreezeDetected = "freeze.detected";
        public const string FreezeEnded = "freeze.ended";
        public const string CommandStarted = "command.started";
        public const string CommandFinished = "command.finished";
        public const string ProfilerStarted = "profiler.started";
        public const string ProfilerStopped = "profiler.stopped";
        public const string PreviousExit = "app.previous_exit";
        /// <summary>battery_c, status (0 none … 6 shutdown), headroom (1.0 = throttling starts); any may be null.</summary>
        public const string ThermalSampled = "thermal.sampled";
        public const string ThermalStatusChanged = "thermal.status_changed";
        /// <summary>
        /// app_cpu_pct (0–100 of all cores), cores, total_cpu_pct, cpu_mhz ("1804,1804,,2200" per core), pss_mb, rss_mb,
        /// swap_mb, vss_mb, mem_total_mb, mem_avail_mb, java_mb … system_mb (Debug.MemoryInfo, every few samples),
        /// current_ua (raw BatteryManager CURRENT_NOW), voltage_mv, plugged (0 = on battery), battery_pct. Any may be missing.
        /// Thread time since the previous sample (schedstat, ms): rt_run_ms / rt_runq_ms (render thread UnityGfxDeviceW ran /
        /// waited for a core), main_run_ms / main_runq_ms (UnityMain), over thread_window_ms of wall time.
        /// </summary>
        public const string SystemSampled = "system.sampled";

        public static readonly string[] All =
        {
            SessionStarted, SessionFinished, ScenarioStarted, ScenarioFinished, StepStarted, StepFinished, LoopEnded,
            SceneLoaded, HitchDetected, GcSpike, GcDrip, MemoryThreshold, ErrorLogged, AppPaused, AppResumed,
            ToolFreeze, Mark, Warning, SnapshotTaken, ScreenshotTaken, FreezeDetected, FreezeEnded, CommandStarted,
            CommandFinished, ProfilerStarted, ProfilerStopped, PreviousExit, ThermalSampled, ThermalStatusChanged, SystemSampled,
        };
    }
}

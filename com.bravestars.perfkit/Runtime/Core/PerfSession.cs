using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Globalization;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>One measuring session: its folder, clock, writer, step results and meta.json content.</summary>
    internal sealed class PerfSession
    {
        readonly long startTimestamp;
        readonly List<SegmentResult> steps = new List<SegmentResult>();
        readonly List<LoopResult> loops = new List<LoopResult>();
        readonly List<string> warnings = new List<string>();

        PerfSession(string id, string directory, string label, PerfWriter writer)
        {
            Id = id;
            Directory = directory;
            Label = label;
            Writer = writer;
            StartUtc = DateTime.UtcNow;
            startTimestamp = Stopwatch.GetTimestamp();
        }

        public string Id { get; }
        public string Directory { get; }
        public string Label { get; }
        public PerfWriter Writer { get; }
        public DateTime StartUtc { get; }
        public DateTime? EndUtc { get; private set; }
        public string EndReason { get; private set; }
        public string ScenarioId { get; set; }
        public string ScenarioDisplayName { get; set; }
        public float ScenarioDurationSeconds { get; set; }
        /// <summary>running, completed, aborted, cancelled.</summary>
        public string ScenarioResult { get; set; }
        public string ScenarioReason { get; set; }
        /// <summary>How the app run before this one ended (when known), recorded in meta.json.</summary>
        public PreviousExit PreviousExit { get; set; }
        public IReadOnlyList<SegmentResult> Steps => steps;
        public IReadOnlyList<LoopResult> Loops => loops;
        public IReadOnlyList<string> Warnings => warnings;

        /// <summary>Seconds since the session started. Thread-safe.</summary>
        public double Now => (Stopwatch.GetTimestamp() - startTimestamp) / (double)Stopwatch.Frequency;

        public static PerfSession Create(PerfKitConfig config, string label)
        {
            var root = ArtifactPaths.Root(config);
            var (id, dir) = ArtifactPaths.CreateSessionDirectory(root, DateTime.Now);
            var capacity = Mathf.CeilToInt(Mathf.Max(0.5f, config.flushIntervalSeconds) * 240f);
            var writer = new PerfWriter(dir, config.writeFramesCsv, capacity);
            return new PerfSession(id, dir, label, writer);
        }

        public void AddStep(SegmentResult result)
        {
            if (result != null)
                steps.Add(result);
        }

        public void AddLoop(LoopResult loop)
        {
            if (loop != null)
                loops.Add(loop);
        }

        public void AddWarning(string message)
        {
            if (!warnings.Contains(message))
                warnings.Add(message);
        }

        public void MarkEnded(string reason)
        {
            EndUtc = DateTime.UtcNow;
            EndReason = reason;
        }

        public string BuildMetaJson(PerfKitServices services, bool analyzed = false)
        {
            var config = services.Config;
            var catalog = services.Catalog;
            var sampler = services.Sampler;
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject()
                .Prop("schemaVersion", ArtifactSchema.SchemaVersion)
                .Prop("packageVersion", PerfKitInfo.PackageVersion)
                .Prop("gameId", ArtifactPaths.GameId)
                .Prop("productName", Application.productName)
                .Prop("identifier", Application.identifier)
                .Prop("version", Application.version)
                .Prop("buildGuid", Application.buildGUID)
                .Name("projectPath").Value(PerfKitBuildInfo.ProjectPath)
                .Prop("sessionId", Id)
                .Name("label").Value(Label)
                .Prop("startTimeUtc", StartUtc.ToString("o", CultureInfo.InvariantCulture))
                .Name("endTimeUtc").Value(EndUtc?.ToString("o", CultureInfo.InvariantCulture))
                .Name("endReason").Value(EndReason)
                .Prop("durationSeconds", Math.Round(EndUtc.HasValue ? (EndUtc.Value - StartUtc).TotalSeconds : Now, 3))
                .Name("scenarioId").Value(ScenarioId)
                .Name("scenarioDisplayName").Value(ScenarioDisplayName)
                .Prop("scenarioDurationSeconds", ScenarioDurationSeconds)
                .Name("scenarioResult").Value(ScenarioResult)
                .Name("scenarioReason").Value(ScenarioReason)
                .Prop("profile", config.profile.ToString())
                .Prop("isDevelopmentBuild", Debug.isDebugBuild)
                .Prop("isEditor", Application.isEditor)
                .Prop("unityVersion", Application.unityVersion)
                .Prop("platform", Application.platform.ToString())
                .Prop("scriptingBackend", ScriptingBackend())
                .Prop("frameCount", sampler.TotalFrames)
                .Prop("framesCsv", Writer.FramesEnabled || Writer.FramesWritten > 0);

            w.Name("modules").BeginObject()
                .Prop("frameTime", true)
                .Prop("hitchDetection", sampler.HitchDetection)
                .Prop("gcAndManagedMemory", sampler.GcAndManagedMemory)
                .Prop("detailedCounters", sampler.DetailedCounters)
                .Prop("memorySnapshots", services.Snapshots.Enabled)
                .Prop("anrWatchdog", services.Watchdog.Enabled)
                .Prop("errorWatcher", services.Errors.Enabled)
                .Prop("screenshots", services.Screenshots.Enabled)
                .Prop("profilerOnHitch", services.Profiler.Enabled)
                .Prop("thermalMonitor", services.Thermal.Enabled)
                .Prop("systemMonitor", services.DeviceStats.Enabled)
                .EndObject();

            w.Name("registry").BeginObject()
                .Prop("source", services.Registry.Source)
                .Prop("commands", services.Registry.Commands.Count)
                .Prop("scenarios", services.Registry.Scenarios.Count)
                .EndObject();

            w.Name("previousExit");
            if (PreviousExit != null)
                PreviousExit.WriteJson(w);
            else
                w.Null();

            w.Name("hitch").BeginObject()
                .Prop("thresholdMs", config.hitchThresholdMs)
                .Prop("ratio", config.hitchRatio)
                .Prop("medianWindowFrames", config.medianWindowFrames)
                .EndObject();

            w.Name("counters");
            catalog.WriteBindingsJson(w);
            w.Name("markers");
            catalog.WriteMarkersJson(w);
            w.Name("cpuCategories");
            catalog.WriteCpuCategoriesJson(w);
            // Older sessions summed the category markers over every thread (Camera.Render of the render thread too).
            w.Prop("cpuCategoriesMainThreadOnly", true);
            w.Name("renderBreakdown");
            catalog.WriteRenderBreakdownJson(w);
            w.Name("device");
            DeviceInfo.WriteJson(w);

            w.Name("warnings").BeginArray();
            foreach (var warning in warnings)
                w.Value(warning);
            w.EndArray();

            w.Prop("analyzed", analyzed);
            w.EndObject();
            return w.ToString();
        }

        public string BuildStepsJson()
        {
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject()
                .Prop("schemaVersion", ArtifactSchema.SchemaVersion)
                .Prop("sessionId", Id)
                .Name("scenarioId").Value(ScenarioId);
            w.Name("steps").BeginArray();
            foreach (var step in steps)
                step.WriteJson(w);
            w.EndArray();
            w.Name("loops").BeginArray();
            foreach (var loop in loops)
                loop.WriteJson(w);
            w.EndArray();
            w.EndObject();
            return w.ToString();
        }

        /// <summary>Session-level summary, computed from the root segment ("session").</summary>
        public string BuildSummaryJson(SegmentResult root, PerfKitServices services)
        {
            var sampler = services.Sampler;
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject()
                .Prop("schemaVersion", ArtifactSchema.SchemaVersion)
                .Prop("sessionId", Id)
                .Prop("frames", sampler.TotalFrames)
                .Prop("hitches", sampler.TotalHitches)
                .Prop("events", services.Events.WrittenCount)
                .Prop("loops", loops.Count)
                .Prop("errorsDistinct", services.Errors.Distinct)
                .Prop("errorsTotal", services.Errors.Total)
                .Prop("freezes", services.Watchdog.FreezeCount)
                .Prop("longestFreezeSeconds", services.Watchdog.LongestFreezeSeconds)
                .Prop("snapshots", services.Snapshots.Count)
                .Prop("screenshots", services.Screenshots.Count)
                .Prop("profilerCaptures", services.Profiler.Count);

            if (root != null)
            {
                var minutes = root.DurationSeconds / 60.0;
                w.Prop("durationSeconds", root.DurationSeconds)
                    .Prop("avgFps", root.AverageFps)
                    .Prop("medianMs", root.MedianMs)
                    .Prop("p95Ms", root.P95Ms)
                    .Prop("p99Ms", root.P99Ms)
                    .Prop("maxMs", root.MaxMs)
                    .Prop("hitchesPerMinute", minutes > 0 ? root.Hitches / minutes : 0)
                    .Prop("gcCollections", root.GcCollections)
                    .PropOptional("gcAllocTotalBytes", root.GcAllocTotalBytes)
                    .PropOptional("managedHeapStartBytes", root.ManagedHeapStartBytes)
                    .PropOptional("managedHeapEndBytes", root.ManagedHeapEndBytes)
                    .PropOptional("systemUsedStartBytes", root.SystemUsedStartBytes)
                    .PropOptional("systemUsedEndBytes", root.SystemUsedEndBytes);
            }

            w.Name("note").Value("Approximate (0.1 ms histogram). perfkit analyze recomputes exact values from frames.csv.");
            w.EndObject();
            return w.ToString();
        }

        /// <summary>Commands, scenarios and events available in this build (from the registry).</summary>
        public static string BuildManifestJson(PerfRegistry registry)
        {
            var w = new PerfJsonWriter(indented: true);
            registry.WriteManifestJson(w);
            return w.ToString();
        }

        static string ScriptingBackend()
        {
#if ENABLE_IL2CPP
            return "IL2CPP";
#else
            return "Mono";
#endif
        }
    }

    internal static class PerfKitInfo
    {
        public const string PackageVersion = PerfKitVersion.Value;
    }
}

using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
#if ENABLE_PROFILER
using Unity.Profiling.Memory;
#endif

namespace Bravestars.Perf
{
    /// <summary>
    /// Memory snapshots (.snap) by rule (interval, event, loop count, memory threshold) or on request. One capture at
    /// a time; captures requested during a scenario step wait for the step to end (default timing) so the freeze does
    /// not pollute the step. Frames during a capture are flagged tool.freeze.
    /// </summary>
    internal sealed class SnapshotService : IDisposable
    {
        sealed class Request
        {
            public string Reason;
            public CaptureDepth Depth;
            public SnapshotRule Rule;
        }

        readonly PerfKitConfig config;
        readonly PerfKitServices services;
        readonly Queue<Request> deferred = new Queue<Request>();
        readonly Dictionary<SnapshotRule, int> ruleCounts = new Dictionary<SnapshotRule, int>();
        readonly Dictionary<SnapshotRule, double> ruleLastTime = new Dictionary<SnapshotRule, double>();
        PerfSession session;
        // Only touched by the capture path, which compiles under ENABLE_PROFILER.
#pragma warning disable CS0169, CS0649
        double captureStart;
        string inFlightPath;
        string inFlightReason;
#pragma warning restore CS0169, CS0649

        public SnapshotService(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            this.services = services;
            Enabled = config.memorySnapshots && Supported;
#if ENABLE_PROFILER
            if (Supported)
                MemoryProfiler.CreatingMetadata += OnCreatingMetadata;
#endif
        }

        /// <summary>Snapshots need the profiler, which only development players (and the Editor) have.</summary>
        public static bool Supported
        {
            get
            {
#if ENABLE_PROFILER
                return Debug.isDebugBuild || Application.isEditor;
#else
                return false;
#endif
            }
        }

        public bool Enabled { get; set; }
        /// <summary>Set by the scenario context while a step is measured.</summary>
        public bool InStep { get; set; }
        public bool Busy => inFlightPath != null;
        public int Count { get; private set; }
        public string LastPath { get; private set; }
        public string LastError { get; private set; }
        public int PendingCount => deferred.Count;

        public void Begin(PerfSession newSession)
        {
            session = newSession;
            deferred.Clear();
            ruleCounts.Clear();
            ruleLastTime.Clear();
            Count = 0;
            LastPath = null;
            LastError = null;
            InStep = false;
        }

        public void End()
        {
            deferred.Clear();
            session = null;
        }

        /// <summary>Queues a capture. Immediate requests (or any request outside a step) start on the next tick.</summary>
        public bool TryRequest(string reason, SnapshotTiming timing, CaptureDepth depth, SnapshotRule rule, out string error)
        {
            error = null;
            if (!Supported)
                error = "memory snapshots need a development build";
            else if (!Enabled && rule != null)
                error = "memory snapshot module is off (it only gates rule-triggered captures)";
            else if (session == null)
                error = "not measuring";
            else if (Count + deferred.Count + (Busy ? 1 : 0) >= Math.Max(1, config.maxSnapshotsPerSession))
                error = "snapshot limit reached (" + config.maxSnapshotsPerSession + ")";

            if (error != null)
            {
                LastError = error;
                return false;
            }

            deferred.Enqueue(new Request { Reason = reason, Depth = depth, Rule = rule });
            if (timing == SnapshotTiming.Immediate || !InStep)
                StartNext();
            return true;
        }

        /// <summary>Main thread, every frame while measuring.</summary>
        public void Tick(double now)
        {
            if (session == null)
                return;

            if (Busy)
            {
                services.Sampler.FlagNextFrame(FrameFlagBits.ToolFreeze);
                return;
            }

            if (!Enabled || config.snapshotRules == null)
                return;

            foreach (var rule in config.snapshotRules)
            {
                if (rule == null || !rule.enabled)
                    continue;
                switch (rule.kind)
                {
                    case SnapshotTriggerKind.Interval:
                        if (rule.intervalSeconds > 0 && now - LastTime(rule, 0) >= rule.intervalSeconds)
                            FromRule(rule, "interval", now);
                        break;
                    case SnapshotTriggerKind.MemoryThreshold:
                        var used = services.Catalog.GetLong(Metric.SystemUsedMemory);
                        if (used < 0)
                            used = services.Catalog.GetLong(Metric.TotalReservedMemory);
                        if (used >= 0 && rule.thresholdMB > 0 && used > rule.thresholdMB * 1024L * 1024L)
                            FromRule(rule, "memory_" + rule.thresholdMB + "MB", now);
                        break;
                }
            }
        }

        /// <summary>Event-triggered rules. Main thread (called after the event was written).</summary>
        public void OnEvent(string eventId)
        {
            if (session == null || !Enabled || config.snapshotRules == null || eventId == BuiltinEventIds.SnapshotTaken)
                return;
            foreach (var rule in config.snapshotRules)
            {
                if (rule != null && rule.enabled && rule.kind == SnapshotTriggerKind.Event && rule.eventId == eventId)
                    FromRule(rule, eventId, session.Now);
            }
        }

        /// <param name="loopsDone">Loops completed so far (1 after the first loop).</param>
        public void OnLoopEnded(int loopsDone, int scenarioEveryLoops)
        {
            if (session == null || !Enabled)
                return;
            if (scenarioEveryLoops > 0 && loopsDone % scenarioEveryLoops == 0)
                TryRequest("loop_" + loopsDone, SnapshotTiming.AtEndOfStep, CaptureDepth.Full, null, out _);
            if (config.snapshotRules == null)
                return;
            foreach (var rule in config.snapshotRules)
            {
                if (rule != null && rule.enabled && rule.kind == SnapshotTriggerKind.LoopEvery && rule.everyNLoops > 0
                    && loopsDone % rule.everyNLoops == 0)
                    FromRule(rule, "loop_" + loopsDone, session.Now);
            }
        }

        /// <summary>Starts deferred captures and waits until none is in flight. Yielded at step and loop boundaries.</summary>
        public IEnumerator RunDeferred()
        {
            while (session != null && (Busy || deferred.Count > 0))
            {
                if (!Busy)
                    StartNext();
                yield return null;
            }
        }

        public void Dispose()
        {
#if ENABLE_PROFILER
            if (Supported)
                MemoryProfiler.CreatingMetadata -= OnCreatingMetadata;
#endif
        }

        double LastTime(SnapshotRule rule, double fallback) => ruleLastTime.TryGetValue(rule, out var t) ? t : fallback;

        void FromRule(SnapshotRule rule, string reason, double now)
        {
            ruleCounts.TryGetValue(rule, out var count);
            if (rule.maxCaptures > 0 && count >= rule.maxCaptures)
                return;
            if (now - LastTime(rule, double.NegativeInfinity) < Math.Max(0f, rule.minSecondsBetween))
                return;

            ruleLastTime[rule] = now;
            if (TryRequest(reason, rule.timing, rule.depth, rule, out _))
                ruleCounts[rule] = count + 1;
        }

        void StartNext()
        {
            if (Busy || deferred.Count == 0 || session == null)
                return;

            var request = deferred.Dequeue();
            var free = DeviceInfo.FreeDiskBytes(session.Directory);
            if (free >= 0 && free < config.snapshotMinFreeDiskMB * 1024L * 1024L)
            {
                Skip("free disk space " + free / (1024 * 1024) + " MB below " + config.snapshotMinFreeDiskMB + " MB");
                return;
            }

#if ENABLE_PROFILER
            try
            {
                var dir = Path.Combine(session.Directory, ArtifactSchema.SnapshotsDir);
                Directory.CreateDirectory(dir);
                var path = Path.Combine(dir, (Count + 1).ToString("00") + "_" + ArtifactSchema.SanitizeFolderName(request.Reason) + ".snap");

                inFlightPath = path;
                inFlightReason = request.Reason;
                captureStart = session.Now;
                services.Watchdog.Suspend("snapshot");
                services.Sampler.FlagNextFrame(FrameFlagBits.ToolFreeze);

                var flags = request.Depth == CaptureDepth.Full
                    ? CaptureFlags.ManagedObjects | CaptureFlags.NativeObjects | CaptureFlags.NativeAllocations
                      | CaptureFlags.NativeAllocationSites | CaptureFlags.NativeStackTraces
                    : CaptureFlags.ManagedObjects | CaptureFlags.NativeObjects;

                if (config.snapshotScreenshot)
                    MemoryProfiler.TakeSnapshot(path, OnFinished, OnScreenshot, flags);
                else
                    MemoryProfiler.TakeSnapshot(path, OnFinished, flags);
            }
            catch (Exception e)
            {
                services.Watchdog.Resume("snapshot");
                inFlightPath = null;
                Skip(e.Message);
            }
#else
            Skip("profiler not available in this build");
#endif
        }

        void Skip(string reason)
        {
            LastError = reason;
            services.Log.Add("snapshot bỏ qua: " + reason);
            services.Events.EmitTool(BuiltinEventIds.Warning, ("message", "snapshot skipped: " + reason));
        }

#if ENABLE_PROFILER
        void OnFinished(string path, bool success)
        {
            var seconds = session != null ? session.Now - captureStart : 0;
            services.Watchdog.Resume("snapshot");
            services.Sampler.FlagNextFrame(FrameFlagBits.ToolFreeze);
            inFlightPath = null;

            if (!success)
            {
                Skip("capture failed");
                return;
            }

            Count++;
            LastPath = path;
            var size = File.Exists(path) ? new FileInfo(path).Length : -1;
            services.Events.EmitTool(BuiltinEventIds.SnapshotTaken,
                ("file", ArtifactSchema.SnapshotsDir + "/" + Path.GetFileName(path)),
                ("reason", inFlightReason),
                ("seconds", Math.Round(seconds, 3)),
                ("bytes", size));
            services.MarkToolFreeze("snapshot", seconds * 1000.0);
            services.Log.Add("snapshot " + Path.GetFileName(path) + " (" + (size / (1024 * 1024)) + " MB)");
        }

        void OnScreenshot(string path, bool success, Unity.Profiling.DebugScreenCapture capture)
        {
            if (!success || capture.ImageFormat != TextureFormat.RGBA32 || !capture.RawImageDataReference.IsCreated)
                return;
            try
            {
                var pixels = capture.RawImageDataReference.ToArray();
                var width = capture.Width;
                var height = capture.Height;
                var maxSize = config.screenshotMaxSize;
                var quality = config.screenshotJpegQuality;
                // Full-resolution frame from the Memory Profiler: shrink and encode off the main thread.
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        var small = ImageEncoder.Downscale(pixels, width, height, maxSize, out var w, out var h);
                        var extension = ImageEncoder.Encode(small, w, h, quality, out var bytes);
                        File.WriteAllBytes(Path.ChangeExtension(path, extension), bytes);
                    }
                    catch (Exception e)
                    {
                        Debug.LogWarning("[PerfKit] Snapshot screenshot write failed: " + e.Message);
                    }
                });
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Snapshot screenshot failed: " + e.Message);
            }
        }

        void OnCreatingMetadata(MemorySnapshotMetadata metadata)
        {
            if (inFlightPath == null || session == null)
                return;
            var ctx = services.Scenarios.Context;
            metadata.Description =
                "PerfKit session " + session.Id
                + " | reason " + inFlightReason
                + (ctx != null ? " | scenario " + ctx.Scenario.Id + " | loop " + ctx.LoopIndex + (ctx.CurrentStep != null ? " | step " + ctx.CurrentStep : "") : "")
                + " | t " + session.Now.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " s"
                + " | " + SystemInfo.deviceModel
                + " | " + Application.version;
        }
#endif
    }
}

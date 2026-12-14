using System;
using System.IO;
using UnityEngine;
#if ENABLE_PROFILER
using UnityEngine.Profiling;
#endif

namespace Bravestars.Perf
{
    /// <summary>
    /// After a hitch, records the profiler to a binary .raw for a few seconds to catch a recurring hitch in detail
    /// (open with the Profiler window: Load). Development players only. Recorded frames carry the Profiling flag and
    /// are excluded from statistics because profiling adds overhead.
    /// </summary>
    internal sealed class ProfilerCapture
    {
        readonly PerfKitConfig config;
        readonly PerfKitServices services;
        PerfSession session;
        double lastStart = double.NegativeInfinity;
#pragma warning disable CS0649 // only assigned with ENABLE_PROFILER
        double stopAt;
#pragma warning restore CS0649
        string path;

        public ProfilerCapture(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            this.services = services;
            Enabled = config.autoProfileOnHitch && Supported;
        }

        /// <summary>Not in the Editor, where it would take over the user's own Profiler window.</summary>
        public static bool Supported
        {
            get
            {
#if ENABLE_PROFILER
                return Debug.isDebugBuild && !Application.isEditor && Profiler.supported;
#else
                return false;
#endif
            }
        }

        public bool Enabled { get; set; }
        public bool Recording => path != null;
        public int Count { get; private set; }

        public void Begin(PerfSession newSession)
        {
            session = newSession;
            Count = 0;
            lastStart = double.NegativeInfinity;
        }

        public void End()
        {
            Stop();
            session = null;
        }

        public void OnHitch()
        {
            if (!Enabled || session == null || Recording || Count >= config.maxProfilerCaptures)
                return;
            var now = session.Now;
            if (now - lastStart < config.profilerCooldownSeconds)
                return;
            if (!Start("after_hitch", Math.Max(1f, config.profileSeconds), false, out _))
                Enabled = false;
        }

        /// <summary>
        /// Records now for <paramref name="seconds"/>, whatever the hitch settings (perf.profile). With
        /// <paramref name="allocationCallstacks"/>, every GC.Alloc sample keeps its managed call stack (Profiler → CPU →
        /// GC.Alloc → Related data / Show calls), at the cost of more overhead while recording.
        /// </summary>
        public bool StartManual(string label, float seconds, bool allocationCallstacks, out string error)
        {
            error = null;
            if (!Supported)
                error = "profiler capture needs a development player on device (not the Editor)";
            else if (session == null)
                error = "no session is measuring";
            else if (Recording)
                error = "a profiler capture is already recording";
            if (error != null)
                return false;
            return Start(label, Math.Max(0.5f, seconds), allocationCallstacks, out error);
        }

        bool Start(string label, float seconds, bool allocationCallstacks, out string error)
        {
            error = null;
#if ENABLE_PROFILER
            try
            {
                var now = session.Now;
                var dir = Path.Combine(session.Directory, ArtifactSchema.ProfilerDir);
                Directory.CreateDirectory(dir);
                path = Path.Combine(dir, (Count + 1).ToString("00") + "_" + label + "_t" + ((int)now) + ".raw");
                Profiler.logFile = Path.ChangeExtension(path, null); // Unity appends .raw
                Profiler.enableBinaryLog = true;
                Profiler.enableAllocationCallstacks = allocationCallstacks;
                Profiler.enabled = true;
                lastStart = now;
                stopAt = now + seconds;
                Count++;
                services.Events.EmitTool(BuiltinEventIds.ProfilerStarted, ("file", ArtifactSchema.ProfilerDir + "/" + Path.GetFileName(path)));
                return true;
            }
            catch (Exception e)
            {
                path = null;
                error = e.Message;
                Debug.LogWarning("[PerfKit] Profiler capture failed: " + e.Message);
                return false;
            }
#else
            error = "profiler not available in this player";
            return false;
#endif
        }

        public void Tick(double now)
        {
            if (!Recording)
                return;
            services.Sampler.FlagNextFrame(FrameFlagBits.Profiling);
            if (now >= stopAt)
                Stop();
        }

        void Stop()
        {
            if (!Recording)
                return;
#if ENABLE_PROFILER
            Profiler.enabled = false;
            Profiler.enableAllocationCallstacks = false;
            Profiler.enableBinaryLog = false;
            Profiler.logFile = "";
#endif
            services.Sampler.FlagNextFrame(FrameFlagBits.Profiling);
            services.Events.EmitTool(BuiltinEventIds.ProfilerStopped, ("file", ArtifactSchema.ProfilerDir + "/" + Path.GetFileName(path)));
            services.Log.Add("profiler " + Path.GetFileName(path));
            path = null;
        }
    }
}

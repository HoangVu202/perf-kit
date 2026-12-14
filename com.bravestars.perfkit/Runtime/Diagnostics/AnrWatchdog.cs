using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using Stopwatch = System.Diagnostics.Stopwatch;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Detects main-thread freezes from a background thread. The main thread stamps a heartbeat every frame; when it
    /// is older than the threshold the watchdog writes watchdog.jsonl directly (the app may be killed before the
    /// main thread ever runs again), flushes the screenshot ring buffer and queues a freeze.detected event.
    /// Silent while the app is paused/unfocused or while the tool blocks on purpose (snapshot).
    /// The background thread only touches files, the event queue and Debug.Log — no other Unity API.
    /// </summary>
    internal sealed class AnrWatchdog : IDisposable
    {
        const int PollMilliseconds = 200;
        const double OngoingReportSeconds = 5.0;

        readonly PerfKitConfig config;
        readonly PerfEventBus events;
        readonly ScreenshotService screenshots;
        readonly object fileLock = new object();
        long lastBeat;
        int toolBlocks;
        volatile bool paused;
        volatile bool running;
        volatile PerfSession session;
        Thread thread;
        StreamWriter file;

        // Owned by the watchdog thread while a freeze is ongoing; read by the main thread after it recovers.
        volatile bool frozen;
        double freezeStartSession;
        double lastOngoingReport;

        public AnrWatchdog(PerfKitConfig config, PerfEventBus events, ScreenshotService screenshots)
        {
            this.config = config;
            this.events = events;
            this.screenshots = screenshots;
            Enabled = config.anrWatchdog;
        }

        public bool Enabled { get; set; }
        public int FreezeCount { get; private set; }
        public double LongestFreezeSeconds { get; private set; }

        public void Begin(PerfSession newSession)
        {
            FreezeCount = 0;
            LongestFreezeSeconds = 0;
            if (!Enabled)
                return;

            lock (fileLock)
            {
                try
                {
                    var stream = new FileStream(Path.Combine(newSession.Directory, ArtifactSchema.WatchdogFile), FileMode.Append,
                        FileAccess.Write, FileShare.Read);
                    file = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PerfKit] Watchdog file unavailable: " + e.Message);
                    file = null;
                }
            }

            Beat();
            session = newSession;
            if (thread == null)
            {
                running = true;
                thread = new Thread(Loop) { IsBackground = true, Name = "PerfKit.Watchdog", Priority = System.Threading.ThreadPriority.AboveNormal };
                thread.Start();
            }
        }

        public void End()
        {
            session = null;
            lock (fileLock)
            {
                file?.Dispose();
                file = null;
            }
        }

        /// <summary>Main thread, every frame.</summary>
        public void Beat()
        {
            Interlocked.Exchange(ref lastBeat, Stopwatch.GetTimestamp());
            if (!frozen)
                return;

            frozen = false;
            var s = session;
            if (s == null)
                return;
            var seconds = s.Now - freezeStartSession;
            LongestFreezeSeconds = Math.Max(LongestFreezeSeconds, seconds);
            WriteLine(s, "freeze.ended", seconds);
            events.EmitBuiltin(BuiltinEventIds.FreezeEnded, ("seconds", Math.Round(seconds, 3)));
        }

        public void SetPaused(bool value)
        {
            if (!value)
                Beat();
            paused = value;
        }

        /// <summary>The tool is about to block the main thread on purpose (memory snapshot).</summary>
        public void Suspend(string reason) => Interlocked.Increment(ref toolBlocks);

        public void Resume(string reason)
        {
            Beat();
            if (Interlocked.Decrement(ref toolBlocks) < 0)
                Interlocked.Exchange(ref toolBlocks, 0);
        }

        public void Dispose()
        {
            running = false;
            End();
            thread = null;
        }

        void Loop()
        {
            while (running)
            {
                try
                {
                    Thread.Sleep(PollMilliseconds);
                    Check();
                }
                catch (ThreadInterruptedException)
                {
                    return;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PerfKit] Watchdog error: " + e.Message);
                }
            }
        }

        void Check()
        {
            var s = session;
            if (s == null || !Enabled || paused || Volatile.Read(ref toolBlocks) > 0)
                return;

            var blocked = (Stopwatch.GetTimestamp() - Interlocked.Read(ref lastBeat)) / (double)Stopwatch.Frequency;
            if (!frozen)
            {
                if (blocked < config.freezeThresholdSeconds)
                    return;

                frozen = true;
                FreezeCount++;
                freezeStartSession = s.Now - blocked; // when the last heartbeat happened
                lastOngoingReport = blocked;
                WriteLine(s, "freeze.detected", blocked);
                events.EmitBuiltin(BuiltinEventIds.FreezeDetected, ("blocked_seconds", Math.Round(blocked, 3)));
                Debug.LogWarning("[PerfKit] Main thread frozen for " + blocked.ToString("0.0", CultureInfo.InvariantCulture) + " s");
                var written = screenshots?.FlushRing("freeze") ?? 0;
                if (written > 0)
                    WriteLine(s, "freeze.screenshots", blocked, written);
                return;
            }

            if (blocked - lastOngoingReport >= OngoingReportSeconds)
            {
                lastOngoingReport = blocked;
                WriteLine(s, "freeze.ongoing", blocked);
            }
        }

        void WriteLine(PerfSession s, string kind, double seconds, int files = -1)
        {
            var w = new PerfJsonWriter();
            w.BeginObject()
                .Prop("t", Math.Round(s.Now, 4))
                .Prop("kind", kind)
                .Prop("seconds", Math.Round(seconds, 3));
            if (files >= 0)
                w.Prop("files", files);
            w.EndObject();

            lock (fileLock)
            {
                try
                {
                    file?.WriteLine(w.ToString());
                }
                catch (Exception)
                {
                    // disk full or closed: nothing else to do from this thread
                }
            }
        }
    }
}

using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bravestars.Perf
{
    /// <summary>
    /// Android system metrics on a background thread, once per <see cref="PerfKitConfig.systemIntervalSeconds"/>
    /// (works in release builds, no permission): app CPU % from /proc/self/stat, total CPU % from /proc/stat (most
    /// devices since Android 8 refuse it to apps, then it is left empty and the Desktop app reads it over adb), clock of
    /// every core, PSS / RSS / swap (smaps_rollup, status), device RAM (meminfo), the Android memory breakdown
    /// (Debug.MemoryInfo, every <see cref="PerfKitConfig.memoryDetailIntervalSeconds"/>) and battery current / voltage /
    /// charger. Writes <c>system.sampled</c> events; nothing runs on the main thread.
    /// </summary>
    internal sealed class SystemMonitor
    {
        const int TicksPerSecond = 100; // USER_HZ, 100 on every Android kernel

        readonly PerfKitConfig config;
        readonly PerfKitServices services;
        Thread thread;
        volatile bool running;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        int cores;
        bool totalUnavailable;
        bool freqUnavailable;
        bool rollupUnavailable;

        public SystemMonitor(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            this.services = services;
            Enabled = config.systemMonitor;
        }

        public static bool Supported => Application.platform == RuntimePlatform.Android;

        /// <summary>Module switch. Only changed while not measuring.</summary>
        public bool Enabled { get; set; }

        /// <summary>Last sample, for the overlay. NaN when unknown.</summary>
        public float LastAppCpuPct { get; private set; } = float.NaN;
        public float LastPssMB { get; private set; } = float.NaN;
        public float LastPowerMW { get; private set; } = float.NaN;

        public void Begin(PerfSession s)
        {
            if (!Enabled || !Supported || thread != null)
                return;
            cores = Math.Max(1, SystemInfo.processorCount);
            running = true;
            thread = new Thread(Loop) { IsBackground = true, Name = "PerfKit.System", Priority = System.Threading.ThreadPriority.BelowNormal };
            thread.Start();
        }

        public void End()
        {
            if (thread == null)
                return;
            running = false;
            wake.Set();
            thread.Join(500);
            thread = null;
        }

        void Loop()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidJNI.AttachCurrentThread();
#endif
            var jni = new Jni();
            try
            {
                jni.Init();
                var clock = Stopwatch.StartNew();
                var intervalMs = (int)(Math.Max(0.5, config.systemIntervalSeconds) * 1000);
                var detailEvery = Math.Max(intervalMs, (int)(Math.Max(1, config.memoryDetailIntervalSeconds) * 1000));
                long nextDetail = 0;
                ProcParsers.TryParseSelfStatTicks(Read("/proc/self/stat"), out var lastTicks);
                long lastBusy = 0, lastTotal = 0;
                if (!(ProcParsers.TryParseProcStat(Read("/proc/stat"), out lastBusy, out lastTotal)))
                    totalUnavailable = true;
                var lastSeconds = clock.Elapsed.TotalSeconds;
                var renderThread = new ThreadClock("UnityGfxDeviceW", "rt");
                var mainThread = new ThreadClock("UnityMain", "main");
                renderThread.Sample(clock);
                mainThread.Sample(clock);

                while (running)
                {
                    wake.WaitOne(intervalMs);
                    if (!running)
                        break;
                    var payload = new System.Collections.Generic.List<(string, object)>(24);

                    var now = clock.Elapsed.TotalSeconds;
                    var seconds = now - lastSeconds;
                    lastSeconds = now;
                    if (ProcParsers.TryParseSelfStatTicks(Read("/proc/self/stat"), out var ticks))
                    {
                        var pct = ProcParsers.CpuPercent(ticks - lastTicks, seconds, cores, TicksPerSecond);
                        lastTicks = ticks;
                        if (!double.IsNaN(pct))
                        {
                            payload.Add(("app_cpu_pct", Math.Round(pct, 2)));
                            LastAppCpuPct = (float)pct;
                        }
                    }
                    payload.Add(("cores", cores));
                    renderThread.Append(clock, payload, true);
                    mainThread.Append(clock, payload, false);
                    if (!totalUnavailable && ProcParsers.TryParseProcStat(Read("/proc/stat"), out var busy, out var total))
                    {
                        if (total > lastTotal)
                            payload.Add(("total_cpu_pct", Math.Round(100.0 * (busy - lastBusy) / (total - lastTotal), 2)));
                        lastBusy = busy;
                        lastTotal = total;
                    }
                    if (!freqUnavailable)
                    {
                        var freq = ReadFrequencies();
                        if (freq != null)
                            payload.Add(("cpu_mhz", freq));
                    }

                    ReadMemory(payload);

                    if (clock.ElapsedMilliseconds >= nextDetail)
                    {
                        nextDetail = clock.ElapsedMilliseconds + detailEvery;
                        jni.ReadMemoryDetail(payload);
                    }
                    var mw = jni.ReadBattery(payload);
                    if (!float.IsNaN(mw))
                        LastPowerMW = mw;

                    services.Events.EmitBuiltin(BuiltinEventIds.SystemSampled, payload.ToArray());
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] System monitor stopped: " + e.Message);
                services.Events.EmitTool(BuiltinEventIds.Warning, ("message", "system monitor stopped: " + e.Message));
            }
            finally
            {
                jni.Dispose();
#if UNITY_ANDROID && !UNITY_EDITOR
                AndroidJNI.DetachCurrentThread();
#endif
            }
        }

        void ReadMemory(System.Collections.Generic.List<(string, object)> payload)
        {
            long pss = -1, rss = -1, swap = -1;
            if (!rollupUnavailable)
            {
                var rollup = Read("/proc/self/smaps_rollup");
                if (rollup == null)
                    rollupUnavailable = true;
                else
                {
                    pss = ProcParsers.KbField(rollup, "Pss");
                    rss = ProcParsers.KbField(rollup, "Rss");
                    swap = ProcParsers.KbField(rollup, "SwapPss");
                    if (swap < 0)
                        swap = ProcParsers.KbField(rollup, "Swap");
                }
            }
            var status = Read("/proc/self/status");
            if (rss < 0)
                rss = ProcParsers.KbField(status, "VmRSS");
            if (swap < 0)
                swap = ProcParsers.KbField(status, "VmSwap");
            var vss = ProcParsers.KbField(status, "VmSize");
            var meminfo = Read("/proc/meminfo");
            var memTotal = ProcParsers.KbField(meminfo, "MemTotal");
            var memAvail = ProcParsers.KbField(meminfo, "MemAvailable");

            void Mb(string key, long kb)
            {
                if (kb >= 0)
                    payload.Add((key, Math.Round(kb / 1024.0, 1)));
            }
            Mb("pss_mb", pss);
            Mb("rss_mb", rss);
            Mb("swap_mb", swap);
            Mb("vss_mb", vss);
            Mb("mem_total_mb", memTotal);
            Mb("mem_avail_mb", memAvail);
            if (pss >= 0)
                LastPssMB = pss / 1024f;
        }

        /// <summary>Current clock of every core in MHz, comma separated ("" for an offline core); null when unreadable.</summary>
        string ReadFrequencies()
        {
            var sb = new StringBuilder(64);
            var any = false;
            for (var i = 0; i < cores; i++)
            {
                if (i > 0)
                    sb.Append(',');
                var text = Read("/sys/devices/system/cpu/cpu" + i + "/cpufreq/scaling_cur_freq");
                if (text != null && long.TryParse(text.Trim(), out var khz) && khz > 0)
                {
                    sb.Append(khz / 1000);
                    any = true;
                }
            }
            if (!any)
            {
                freqUnavailable = true;
                return null;
            }
            return sb.ToString();
        }

        /// <summary>
        /// CPU time of one Unity thread from /proc/self/task/&lt;tid&gt;/schedstat. Compared with the wall time and the
        /// render-thread markers, the analyzer splits the driver's draw time into work and waiting (mostly on the GPU).
        /// The thread is found by name; a failed read drops the tid so the next sample looks it up again.
        /// </summary>
        sealed class ThreadClock
        {
            const int LookupEverySamples = 10;
            readonly string name;
            readonly string prefix;
            string path;
            long lastRun = -1, lastRunqueue, lastTicks;
            int lookupIn;

            public ThreadClock(string name, string prefix)
            {
                this.name = name;
                this.prefix = prefix;
            }

            /// <summary>Reads the counters without writing anything (baseline for the next delta).</summary>
            public bool Sample(Stopwatch clock)
            {
                if (path == null)
                {
                    if (lookupIn-- > 0)
                        return false;
                    path = Find(name);
                    lookupIn = LookupEverySamples;
                    if (path == null)
                        return false;
                }
                if (!ProcParsers.TryParseSchedStat(Read(path), out var run, out var runqueue))
                {
                    path = null;
                    lastRun = -1;
                    return false;
                }
                lastRun = run;
                lastRunqueue = runqueue;
                lastTicks = clock.ElapsedTicks;
                return true;
            }

            /// <summary>Adds &lt;prefix&gt;_run_ms / _runq_ms since the previous read (and the window, once).</summary>
            public void Append(Stopwatch clock, System.Collections.Generic.List<(string, object)> payload, bool withWindow)
            {
                var run0 = lastRun;
                var runqueue0 = lastRunqueue;
                var ticks0 = lastTicks;
                if (run0 < 0 || !Sample(clock))
                {
                    if (run0 < 0)
                        Sample(clock);
                    return;
                }
                payload.Add((prefix + "_run_ms", Math.Round((lastRun - run0) / 1e6, 2)));
                payload.Add((prefix + "_runq_ms", Math.Round((lastRunqueue - runqueue0) / 1e6, 2)));
                if (withWindow)
                    payload.Add(("thread_window_ms", Math.Round((lastTicks - ticks0) * 1000.0 / Stopwatch.Frequency, 2)));
            }

            static string Find(string threadName)
            {
                try
                {
                    foreach (var dir in Directory.GetDirectories("/proc/self/task"))
                    {
                        var comm = Read(Path.Combine(dir, "comm"));
                        if (comm != null && comm.Trim() == threadName)
                            return Path.Combine(dir, "schedstat");
                    }
                }
                catch
                {
                    // no /proc (Editor, desktop): stay silent
                }
                return null;
            }
        }

        static string Read(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>Java calls; every member is a no-op outside an Android player.</summary>
        sealed class Jni : IDisposable
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            AndroidJavaObject context;
            AndroidJavaObject batteryManager;
            AndroidJavaObject batteryFilter;
            AndroidJavaClass debug;
            bool detailFailed;
            bool batteryFailed;
            static readonly (string key, string stat)[] DetailStats =
            {
                ("java_mb", "summary.java-heap"),
                ("native_mb", "summary.native-heap"),
                ("graphics_mb", "summary.graphics"),
                ("code_mb", "summary.code"),
                ("stack_mb", "summary.stack"),
                ("other_mb", "summary.private-other"),
                ("system_mb", "summary.system"),
            };
#endif

            public void Init()
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    context = player.GetStatic<AndroidJavaObject>("currentActivity");
                batteryManager = context.Call<AndroidJavaObject>("getSystemService", "batterymanager");
                batteryFilter = new AndroidJavaObject("android.content.IntentFilter", "android.intent.action.BATTERY_CHANGED");
                debug = new AndroidJavaClass("android.os.Debug");
#endif
            }

            /// <summary>Debug.MemoryInfo summary (MB). Costs a walk of the process maps, so it runs less often.</summary>
            public void ReadMemoryDetail(System.Collections.Generic.List<(string, object)> payload)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (detailFailed)
                    return;
                try
                {
                    using (var info = new AndroidJavaObject("android.os.Debug$MemoryInfo"))
                    {
                        debug.CallStatic("getMemoryInfo", info);
                        foreach (var (key, stat) in DetailStats)
                        {
                            var kb = info.Call<string>("getMemoryStat", stat);
                            if (long.TryParse(kb, out var v) && v >= 0)
                                payload.Add((key, Math.Round(v / 1024.0, 1)));
                        }
                    }
                }
                catch (Exception e)
                {
                    detailFailed = true;
                    Debug.LogWarning("[PerfKit] Memory detail unavailable: " + e.Message);
                }
#endif
            }

            /// <summary>
            /// Raw battery readings: current_ua (BatteryManager CURRENT_NOW, µA by the spec but some vendors report mA or
            /// flip the sign — the analyzer normalises), voltage_mv, plugged (0 = on battery), battery_pct. Returns the
            /// power in mW for the overlay, NaN when unknown or charging.
            /// </summary>
            public float ReadBattery(System.Collections.Generic.List<(string, object)> payload)
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                if (batteryFailed)
                    return float.NaN;
                try
                {
                    var current = batteryManager?.Call<int>("getIntProperty", 2) ?? int.MinValue; // BATTERY_PROPERTY_CURRENT_NOW
                    var voltage = -1;
                    var plugged = -1;
                    var level = -1;
                    using (var intent = context.Call<AndroidJavaObject>("registerReceiver", null, batteryFilter))
                    {
                        if (intent != null)
                        {
                            voltage = intent.Call<int>("getIntExtra", "voltage", -1);
                            plugged = intent.Call<int>("getIntExtra", "plugged", -1);
                            var raw = intent.Call<int>("getIntExtra", "level", -1);
                            var scale = intent.Call<int>("getIntExtra", "scale", -1);
                            if (raw >= 0 && scale > 0)
                                level = raw * 100 / scale;
                        }
                    }
                    if (current != int.MinValue && current != 0)
                        payload.Add(("current_ua", current));
                    if (voltage > 0)
                        payload.Add(("voltage_mv", voltage));
                    if (plugged >= 0)
                        payload.Add(("plugged", plugged));
                    if (level >= 0)
                        payload.Add(("battery_pct", level));
                    if (plugged == 0 && voltage > 0 && current != int.MinValue && current != 0)
                    {
                        var ma = Math.Abs(current) >= 20000 ? Math.Abs(current) / 1000.0 : Math.Abs(current);
                        return (float)(ma * voltage / 1000.0);
                    }
                }
                catch (Exception e)
                {
                    batteryFailed = true;
                    Debug.LogWarning("[PerfKit] Battery current unavailable: " + e.Message);
                }
#endif
                return float.NaN;
            }

            public void Dispose()
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                context?.Dispose();
                batteryManager?.Dispose();
                batteryFilter?.Dispose();
                debug?.Dispose();
#endif
            }
        }
    }
}

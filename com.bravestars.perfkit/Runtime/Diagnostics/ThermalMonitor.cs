using System;
using System.Diagnostics;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Bravestars.Perf
{
    /// <summary>
    /// Samples device heat every few seconds while measuring (Android only, works in release builds, no permission):
    /// battery temperature (sticky ACTION_BATTERY_CHANGED), thermal status (PowerManager, Android 10+) and thermal
    /// headroom (Android 11+; 1.0 = the device starts throttling). Writes <c>thermal.sampled</c> events and
    /// <c>thermal.status_changed</c> when the status moves. A sample costs one JNI round trip on the main thread; a
    /// slow one is recorded as a tool freeze so it never counts as a game hitch.
    /// </summary>
    internal sealed class ThermalMonitor
    {
        /// <summary>PowerManager.THERMAL_STATUS_* names, index = status.</summary>
        public static readonly string[] StatusNames = { "none", "light", "moderate", "severe", "critical", "emergency", "shutdown" };

        readonly PerfKitConfig config;
        readonly PerfKitServices services;
        PerfSession session;
        double nextSampleTime;
        int lastStatus;
        bool ready;
        bool failed;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject context;
        AndroidJavaObject powerManager;
        AndroidJavaObject batteryFilter;
        int sdk;
#endif

        public ThermalMonitor(PerfKitConfig config, PerfKitServices services)
        {
            this.config = config;
            this.services = services;
            Enabled = config.thermalMonitor;
        }

        public static bool Supported => Application.platform == RuntimePlatform.Android;

        /// <summary>Module switch. Only changed while not measuring.</summary>
        public bool Enabled { get; set; }

        /// <summary>Last sample, for the overlay. NaN / -1 when unknown.</summary>
        public float LastBatteryC { get; private set; } = float.NaN;
        public int LastStatus { get; private set; } = -1;
        public float LastHeadroom { get; private set; } = float.NaN;

        public void Begin(PerfSession s)
        {
            session = s;
            nextSampleTime = 0;
            lastStatus = int.MinValue;
            if (Enabled && Supported && !ready && !failed)
                Init();
        }

        public void End() => session = null;

        public void Tick(double now)
        {
            if (session == null || !Enabled || !ready || now < nextSampleTime)
                return;
            nextSampleTime = now + Math.Max(1.0, config.thermalIntervalSeconds);

            var watch = Stopwatch.StartNew();
            if (!TryRead(out var batteryC, out var status, out var headroom))
                return;
            watch.Stop();

            LastBatteryC = batteryC;
            LastStatus = status;
            LastHeadroom = headroom;

            var bus = services.Events;
            bus.EmitBuiltin(BuiltinEventIds.ThermalSampled,
                ("battery_c", float.IsNaN(batteryC) ? null : (object)Math.Round(batteryC, 1)),
                ("status", status >= 0 ? (object)status : null),
                ("headroom", float.IsNaN(headroom) ? null : (object)Math.Round(headroom, 3)));

            if (status >= 0 && lastStatus != int.MinValue && status != lastStatus)
            {
                bus.EmitBuiltin(BuiltinEventIds.ThermalStatusChanged,
                    ("from", lastStatus), ("to", status), ("label", Name(lastStatus) + " → " + Name(status)));
            }
            if (status >= 0)
                lastStatus = status;

            var ms = watch.Elapsed.TotalMilliseconds;
            if (ms > config.toolFreezeThresholdMs)
                services.MarkToolFreeze("thermal", ms);
        }

        public static string Name(int status) => status >= 0 && status < StatusNames.Length ? StatusNames[status] : "unknown";

        void Init()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
                    sdk = version.GetStatic<int>("SDK_INT");
                using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                    context = player.GetStatic<AndroidJavaObject>("currentActivity");
                batteryFilter = new AndroidJavaObject("android.content.IntentFilter", "android.intent.action.BATTERY_CHANGED");
                if (sdk >= 29)
                    powerManager = context.Call<AndroidJavaObject>("getSystemService", "power");
                ready = true;
            }
            catch (Exception e)
            {
                failed = true;
                Debug.LogWarning("[PerfKit] Thermal monitor unavailable: " + e.Message);
                services.Events.EmitTool(BuiltinEventIds.Warning, ("message", "thermal monitor unavailable: " + e.Message));
            }
#endif
        }

        bool TryRead(out float batteryC, out int status, out float headroom)
        {
            batteryC = float.NaN;
            status = -1;
            headroom = float.NaN;
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                // Sticky broadcast: registerReceiver(null, filter) returns the last battery intent without registering.
                using (var intent = context.Call<AndroidJavaObject>("registerReceiver", null, batteryFilter))
                {
                    if (intent != null)
                    {
                        var tenths = intent.Call<int>("getIntExtra", "temperature", int.MinValue);
                        if (tenths != int.MinValue)
                            batteryC = tenths / 10f;
                    }
                }
                if (powerManager != null)
                {
                    status = powerManager.Call<int>("getCurrentThermalStatus");
                    if (sdk >= 30)
                        headroom = powerManager.Call<float>("getThermalHeadroom", 10); // forecast 10 s ahead; NaN if unsupported
                }
                return true;
            }
            catch (Exception e)
            {
                ready = false;
                failed = true;
                Debug.LogWarning("[PerfKit] Thermal read failed, monitor off: " + e.Message);
                services.Events.EmitTool(BuiltinEventIds.Warning, ("message", "thermal read failed: " + e.Message));
                return false;
            }
#else
            return false;
#endif
        }
    }
}

using System;
using System.Globalization;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Options passed at launch. Android: intent string extras (<c>adb shell am start ... -e perfkit.scenario level_soak</c>,
    /// or <c>perfkit launch</c>). Editor/standalone: command line <c>-perfkit.scenario level_soak</c> or <c>--perfkit.scenario=level_soak</c>.
    /// </summary>
    internal sealed class LaunchArgs
    {
        public const string ScenarioKey = "perfkit.scenario";
        public const string DurationKey = "perfkit.duration";
        public const string StartKey = "perfkit.start";
        public const string LabelKey = "perfkit.label";
        public const string OverlayKey = "perfkit.overlay";
        public const string QuitKey = "perfkit.quit";
        public const string RemoteKey = "perfkit.remote";

        public string Scenario;
        public float DurationSeconds;
        public bool StartMeasuring;
        public string Label;
        /// <summary>Null = keep the config value.</summary>
        public bool? Overlay;
        /// <summary>Quit the app when the scenario (or the duration of a plain measurement) ends.</summary>
        public bool Quit;
        /// <summary>Null = keep the config value.</summary>
        public bool? Remote;

        public bool IsEmpty => string.IsNullOrEmpty(Scenario) && !StartMeasuring && Overlay == null && Remote == null;

        public string Describe() =>
            (Scenario != null ? "scenario=" + Scenario + " " : "")
            + (DurationSeconds > 0 ? "duration=" + DurationSeconds + " " : "")
            + (StartMeasuring ? "start " : "")
            + (Label != null ? "label=" + Label + " " : "")
            + (Overlay != null ? "overlay=" + Overlay + " " : "")
            + (Remote != null ? "remote=" + Remote + " " : "")
            + (Quit ? "quit" : "");

        public static LaunchArgs Read()
        {
            var args = new LaunchArgs();
            try
            {
                args.Scenario = Get(ScenarioKey);
                args.Label = Get(LabelKey);
                args.StartMeasuring = IsTrue(Get(StartKey));
                args.Quit = IsTrue(Get(QuitKey));
                var remote = Get(RemoteKey);
                if (remote != null)
                    args.Remote = IsTrue(remote);
                var overlay = Get(OverlayKey);
                if (overlay != null)
                    args.Overlay = IsTrue(overlay);
                if (float.TryParse(Get(DurationKey), NumberStyles.Float, CultureInfo.InvariantCulture, out var duration))
                    args.DurationSeconds = duration;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Could not read launch arguments: " + e.Message);
            }
            return args;
        }

        static bool IsTrue(string value) =>
            value != null && (value == "1" || value == "" || value.Equals("true", StringComparison.OrdinalIgnoreCase));

        static string Get(string key)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var intent = activity.Call<AndroidJavaObject>("getIntent"))
            {
                if (intent == null || !intent.Call<bool>("hasExtra", key))
                    return null;
                return intent.Call<string>("getStringExtra", key) ?? "";
            }
#else
            var commandLine = Environment.GetCommandLineArgs();
            for (var i = 0; i < commandLine.Length; i++)
            {
                var arg = commandLine[i].TrimStart('-');
                if (arg.StartsWith(key + "=", StringComparison.Ordinal))
                    return arg.Substring(key.Length + 1);
                if (arg == key)
                    return i + 1 < commandLine.Length && !commandLine[i + 1].StartsWith("-", StringComparison.Ordinal) ? commandLine[i + 1] : "";
            }
            return null;
#endif
        }
    }
}

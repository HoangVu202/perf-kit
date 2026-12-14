using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>How the previous run of the app ended.</summary>
    internal sealed class PreviousExit
    {
        public string Source;          // "ApplicationExitInfo" or "alive.flag"
        public int ReasonCode = -1;
        public string Reason;          // ANR, CRASH_NATIVE, LOW_MEMORY ...
        public string Description;
        public long TimestampMs = -1;
        public int Status = -1;
        public int Importance = -1;
        public long PssKB = -1;
        public long RssKB = -1;
        /// <summary>Session folder that was still open (alive.flag), or null.</summary>
        public string SessionDirectory;
        public string TraceFile;

        public bool Abnormal => Reason != "EXIT_SELF" && Reason != "USER_REQUESTED";

        public string Summary =>
            (Reason ?? "không rõ")
            + (string.IsNullOrEmpty(Description) ? "" : " · " + Description)
            + (TimestampMs > 0 ? " · " + DateTimeOffset.FromUnixTimeMilliseconds(TimestampMs).ToLocalTime().ToString("dd/MM HH:mm:ss", CultureInfo.InvariantCulture) : "");

        public void WriteJson(PerfJsonWriter w)
        {
            w.BeginObject()
                .Prop("source", Source)
                .Prop("reasonCode", ReasonCode)
                .Name("reason").Value(Reason)
                .Name("description").Value(Description)
                .PropOptional("timestampMs", TimestampMs)
                .Name("timestampUtc").Value(TimestampMs > 0
                    ? DateTimeOffset.FromUnixTimeMilliseconds(TimestampMs).UtcDateTime.ToString("o", CultureInfo.InvariantCulture)
                    : null)
                .Prop("status", Status)
                .Prop("importance", Importance)
                .PropOptional("pssKB", PssKB)
                .PropOptional("rssKB", RssKB)
                .Prop("abnormal", Abnormal)
                .Name("traceFile").Value(TraceFile)
                .EndObject();
        }
    }

    /// <summary>
    /// Runs once at boot. Android 11+: ActivityManager.getHistoricalProcessExitReasons (works in release builds; for
    /// an ANR also the system trace). Every device: an alive.flag left behind names the session the app died in.
    /// The result is written into that session's folder as exit.json (+ anr_trace.txt).
    /// </summary>
    internal static class ExitInfoReader
    {
        const string LastSeenKey = "perfkit.exitinfo.last";
        const int MaxTraceLines = 4000;

        static readonly string[] ReasonNames =
        {
            "UNKNOWN", "EXIT_SELF", "SIGNALED", "LOW_MEMORY", "CRASH", "CRASH_NATIVE", "ANR", "INITIALIZATION_FAILURE",
            "PERMISSION_CHANGE", "EXCESSIVE_RESOURCE_USAGE", "USER_REQUESTED", "USER_STOPPED", "DEPENDENCY_DIED",
            "OTHER", "FREEZER", "PACKAGE_STATE_CHANGE", "PACKAGE_UPDATED",
        };

        public static string AliveFlagPath(string root) => Path.Combine(root, ArtifactSchema.AliveFlagFile);

        public static void MarkAlive(string root, string sessionDirectory)
        {
            try
            {
                Directory.CreateDirectory(root);
                File.WriteAllText(AliveFlagPath(root), sessionDirectory ?? "");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] alive.flag: " + e.Message);
            }
        }

        public static void ClearAlive(string root)
        {
            try
            {
                var path = AliveFlagPath(root);
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception)
            {
                // next launch reports a false abnormal end; harmless
            }
        }

        /// <returns>Null when nothing new is known about the previous run.</returns>
        public static PreviousExit ReadAtBoot(string root, bool useExitInfo)
        {
            string openSession = null;
            try
            {
                var flag = AliveFlagPath(root);
                if (File.Exists(flag))
                {
                    openSession = File.ReadAllText(flag).Trim();
                    File.Delete(flag);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] alive.flag: " + e.Message);
            }

            PreviousExit exit = null;
            if (useExitInfo)
            {
                try
                {
                    exit = ReadApplicationExitInfo();
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PerfKit] ApplicationExitInfo unavailable: " + e.Message);
                }
            }

            var hasSession = !string.IsNullOrEmpty(openSession) && Directory.Exists(openSession);
            if (exit == null && hasSession)
                exit = new PreviousExit { Source = ArtifactSchema.AliveFlagFile, Reason = "UNKNOWN", Description = "app ended while measuring (no exit info on this device)" };
            if (exit == null)
                return null;

            if (hasSession)
            {
                exit.SessionDirectory = openSession;
                try
                {
                    if (exit.TraceFile != null)
                    {
                        var target = Path.Combine(openSession, ArtifactSchema.AnrTraceFile);
                        File.Copy(exit.TraceFile, target, true);
                        File.Delete(exit.TraceFile);
                        exit.TraceFile = ArtifactSchema.AnrTraceFile;
                    }
                    var w = new PerfJsonWriter(indented: true);
                    exit.WriteJson(w);
                    File.WriteAllText(Path.Combine(openSession, ArtifactSchema.ExitFile), w.ToString(), new UTF8Encoding(false));
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[PerfKit] Could not write exit.json: " + e.Message);
                }
            }
            return exit;
        }

        static PreviousExit ReadApplicationExitInfo()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                if (version.GetStatic<int>("SDK_INT") < 30)
                    return null;
            }

            using (var player = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            using (var activity = player.GetStatic<AndroidJavaObject>("currentActivity"))
            using (var manager = activity.Call<AndroidJavaObject>("getSystemService", "activity"))
            using (var list = manager.Call<AndroidJavaObject>("getHistoricalProcessExitReasons", Application.identifier, 0, 1))
            {
                if (list == null || list.Call<int>("size") == 0)
                    return null;

                using (var info = list.Call<AndroidJavaObject>("get", 0))
                {
                    var timestamp = info.Call<long>("getTimestamp");
                    var lastSeen = long.TryParse(PlayerPrefs.GetString(LastSeenKey, "0"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seen) ? seen : 0;
                    if (timestamp <= lastSeen)
                        return null;
                    PlayerPrefs.SetString(LastSeenKey, timestamp.ToString(CultureInfo.InvariantCulture));
                    PlayerPrefs.Save();

                    var code = info.Call<int>("getReason");
                    var exit = new PreviousExit
                    {
                        Source = "ApplicationExitInfo",
                        ReasonCode = code,
                        Reason = code >= 0 && code < ReasonNames.Length ? ReasonNames[code] : "REASON_" + code,
                        Description = info.Call<string>("getDescription"),
                        TimestampMs = timestamp,
                        Status = info.Call<int>("getStatus"),
                        Importance = info.Call<int>("getImportance"),
                        PssKB = info.Call<long>("getPss"),
                        RssKB = info.Call<long>("getRss"),
                    };

                    if (code == 6) // ANR: the system kept a trace
                        exit.TraceFile = ReadTrace(info);
                    return exit;
                }
            }
#else
            return null;
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        static string ReadTrace(AndroidJavaObject info)
        {
            using (var stream = info.Call<AndroidJavaObject>("getTraceInputStream"))
            {
                if (stream == null)
                    return null;
                using (var streamReader = new AndroidJavaObject("java.io.InputStreamReader", stream))
                using (var reader = new AndroidJavaObject("java.io.BufferedReader", streamReader))
                {
                    var path = Path.Combine(Application.temporaryCachePath, "perfkit_anr_trace.txt");
                    using (var output = new StreamWriter(path, false, new UTF8Encoding(false)))
                    {
                        for (var i = 0; i < MaxTraceLines; i++)
                        {
                            var line = reader.Call<string>("readLine");
                            if (line == null)
                                break;
                            output.WriteLine(line);
                        }
                    }
                    reader.Call("close");
                    return path;
                }
            }
        }
#endif
    }
}

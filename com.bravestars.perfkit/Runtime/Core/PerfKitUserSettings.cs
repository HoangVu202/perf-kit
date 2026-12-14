using System;
using System.IO;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Switches changed on the device (overlay) and kept across launches, in <c>&lt;artifact root&gt;/settings.json</c>.
    /// Applied on top of the config asset at boot; launch arguments still win over both. Only on/off switches live here:
    /// thresholds, limits and snapshot rules always come from the asset.
    /// </summary>
    [Serializable]
    internal sealed class PerfKitUserSettings
    {
        public const string FileName = "settings.json";

        public int version = 1;
        public bool autoStartMeasuring;
        public bool hitchDetection;
        public bool gcAndManagedMemory;
        public bool detailedCounters;
        public bool memorySnapshots;
        public bool anrWatchdog;
        public bool errorWatcher;
        public bool screenshots;
        public bool autoProfileOnHitch;
        public bool remoteControl;
        // Initialised true: settings.json written before this switch existed keeps it on (JsonUtility keeps defaults).
        public bool thermalMonitor = true;
        public bool systemMonitor = true;

        public static string PathFor(PerfKitConfig config) => Path.Combine(ArtifactPaths.Root(config), FileName);

        /// <summary>Null when there is no file or it cannot be read (then the asset values are used).</summary>
        public static PerfKitUserSettings Load(string path)
        {
            try
            {
                if (!File.Exists(path))
                    return null;
                return JsonUtility.FromJson<PerfKitUserSettings>(File.ReadAllText(path));
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Ignoring " + path + ": " + e.Message);
                return null;
            }
        }

        public void ApplyTo(PerfKitConfig config)
        {
            config.autoStartMeasuring = autoStartMeasuring;
            config.hitchDetection = hitchDetection;
            config.gcAndManagedMemory = gcAndManagedMemory;
            config.detailedCounters = detailedCounters;
            config.memorySnapshots = memorySnapshots;
            config.anrWatchdog = anrWatchdog;
            config.errorWatcher = errorWatcher;
            config.screenshots = screenshots;
            config.autoProfileOnHitch = autoProfileOnHitch;
            config.remoteControl = remoteControl;
            config.thermalMonitor = thermalMonitor;
            config.systemMonitor = systemMonitor;
        }

        /// <summary>The switches as they are right now (modules report their live state).</summary>
        public static PerfKitUserSettings Capture(PerfKitServices services)
        {
            return new PerfKitUserSettings
            {
                autoStartMeasuring = services.Config.autoStartMeasuring,
                hitchDetection = services.Sampler.HitchDetection,
                gcAndManagedMemory = services.Sampler.GcAndManagedMemory,
                detailedCounters = services.Sampler.DetailedCounters,
                memorySnapshots = services.Snapshots.Enabled,
                anrWatchdog = services.Watchdog.Enabled,
                errorWatcher = services.Errors.Enabled,
                screenshots = services.Screenshots.Enabled,
                autoProfileOnHitch = services.Profiler.Enabled,
                remoteControl = services.Config.remoteControl,
                thermalMonitor = services.Thermal.Enabled,
                systemMonitor = services.DeviceStats.Enabled,
            };
        }

        public bool Save(string path, out string error)
        {
            error = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonUtility.ToJson(this, true));
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        public static void Delete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Could not delete " + path + ": " + e.Message);
            }
        }
    }
}

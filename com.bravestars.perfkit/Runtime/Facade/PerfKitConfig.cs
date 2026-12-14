using UnityEngine;

namespace Bravestars.Perf
{
    public enum PerfKitProfile
    {
        QA,
        Dev,
        CI,
    }

    /// <summary>
    /// Settings asset, loaded from <c>Resources/PerfKitConfig</c>. Lives in the always-compiled facade assembly so the
    /// asset never has a missing script when PERFKIT_ENABLED is off (it only holds data).
    /// Create it with <c>Tools/PerfKit/Create Config</c>.
    /// </summary>
    [CreateAssetMenu(menuName = "PerfKit/Config", fileName = "PerfKitConfig")]
    public sealed class PerfKitConfig : ScriptableObject
    {
        public const string ResourcesPath = "PerfKitConfig";

        public static readonly string[] DefaultHitchMarkers =
        {
            "BehaviourUpdate",
            "PhysicsFixedUpdate",
            "Physics.Processing",
            "Camera.Render",
            "RenderPipelineManager.DoRenderLoop_Internal",
            "Gfx.WaitForPresentOnGfxThread",
            "Semaphore.WaitForSignal",
            "GC.Alloc",
            "GarbageCollector.CollectIncremental",
            "Animators.Update",
            "ParticleSystem.Update",
            "Canvas.SendWillRenderCanvases",
            "Loading.UpdatePreloading",
        };

        [Header("General")]
        [Tooltip("Changing it sets the module switches below to the preset of that profile (QA: tester with the PK button; Dev: investigating, snapshots + profiler; CI: driven by perfkit launch/remote, no overlay). Edit single switches afterwards as needed.")]
        public PerfKitProfile profile = PerfKitProfile.QA;
        [SerializeField, HideInInspector] PerfKitProfile appliedProfile = PerfKitProfile.QA;
        [Tooltip("Folder under Application.persistentDataPath.")]
        public string artifactFolderName = ArtifactSchema.DefaultRootFolder;
        [Tooltip("Oldest sessions are deleted when the artifact folder grows beyond this size. 0 = no limit.")]
        public int maxTotalMB = 2048;
        [Tooltip("Stop writing frames.csv when free disk space drops below this.")]
        public int minFreeDiskMB = 200;
        public bool autoStartMeasuring;

        [Header("Modules (defaults, toggled in the overlay)")]
        public bool hitchDetection = true;
        public bool gcAndManagedMemory = true;
        public bool detailedCounters = true;

        [Header("Frame")]
        [Tooltip("Frames kept in memory for the overlay.")]
        public int ringBufferSize = 300;
        [Tooltip("A frame is a hitch when dt > max(this, median * hitchRatio).")]
        public float hitchThresholdMs = 50f;
        public float hitchRatio = 2f;
        public int medianWindowFrames = 63;
        public int medianRecomputeEveryFrames = 15;
        [Tooltip("Profiler markers ranked when a hitch is detected (development builds only). Unknown names are ignored.")]
        public string[] hitchMarkers = (string[])DefaultHitchMarkers.Clone();

        [Header("GC")]
        [Tooltip("gc.spike event when one frame allocates more than this.")]
        public int gcSpikeKB = 256;
        [Tooltip("gc.drip event when the average allocation per frame stays above this over the drip window.")]
        public float gcDripKBPerFrame = 4f;
        public int gcDripWindowFrames = 300;

        [Header("Writer")]
        public bool writeFramesCsv = true;
        public float flushIntervalSeconds = 2f;
        public float diskCheckIntervalSeconds = 10f;
        [Tooltip("A flush slower than this marks the next frame as tool.freeze.")]
        public float toolFreezeThresholdMs = 4f;

        [Header("Overlay")]
        public bool showOverlayOnStart;
        public bool showToggleButton = true;
        public bool threeFingerTapToggle = true;
        [Range(0.5f, 3f)] public float overlayScale = 1f;

        [Header("Memory snapshots (development build with profiler support)")]
        public bool memorySnapshots;
        public SnapshotRule[] snapshotRules =
        {
            new SnapshotRule { kind = SnapshotTriggerKind.LoopEvery, everyNLoops = 10, maxCaptures = 5 },
        };
        [Tooltip("Snapshots allowed per session across all rules (manual included).")]
        public int maxSnapshotsPerSession = 10;
        [Tooltip("No snapshot is taken when free disk space is below this.")]
        public int snapshotMinFreeDiskMB = 500;
        [Tooltip("Also save the screenshot the Memory Profiler takes with each snapshot.")]
        public bool snapshotScreenshot = true;

        [Header("Diagnostics")]
        [Tooltip("Background thread that detects main-thread freezes. Works in release builds.")]
        public bool anrWatchdog = true;
        public float freezeThresholdSeconds = 3f;
        [Tooltip("Captures C# errors/exceptions into errors.jsonl (deduplicated by stack).")]
        public bool errorWatcher = true;
        [Tooltip("Reads ApplicationExitInfo on launch (Android 11+) to report how the previous run ended.")]
        public bool exitInfo = true;
        [Tooltip("Android: battery temperature, thermal status (Android 10+) and thermal headroom (Android 11+) every few seconds. Works in release builds.")]
        public bool thermalMonitor = true;
        public float thermalIntervalSeconds = 5f;
        [Tooltip("Android: app CPU %, CPU clock, PSS / RSS / swap, device RAM, Android memory breakdown and battery current / voltage on a background thread. Works in release builds.")]
        public bool systemMonitor = true;
        public float systemIntervalSeconds = 1f;
        [Tooltip("Debug.MemoryInfo (Java / native / graphics / code / stack) walks the process maps, so it is read less often.")]
        public float memoryDetailIntervalSeconds = 5f;

        [Header("Screenshots")]
        public bool screenshots = true;
        public bool screenshotOnError = true;
        public float screenshotCooldownSeconds = 10f;
        public int maxScreenshotsPerSession = 30;
        [Tooltip("Screenshots (on error, on request, with a memory snapshot) are shrunk so the long side is at most this many pixels, aspect ratio kept. 0 = full size.")]
        public int screenshotMaxSize = 720;
        [Tooltip("JPG quality of every saved screenshot.")]
        [Range(30, 95)] public int screenshotJpegQuality = 70;
        [Tooltip("Keeps small frames in memory (AsyncGPUReadback) so a freeze can still be pictured.")]
        public bool screenshotRingBuffer = true;
        public float ringBufferIntervalSeconds = 1f;
        public int ringBufferWidth = 270;
        public int ringBufferCount = 3;

        [Header("Profiler (development build)")]
        [Tooltip("Record a profiler .raw for a few seconds after a hitch, to catch the next one in detail.")]
        public bool autoProfileOnHitch;
        public float profileSeconds = 5f;
        public int maxProfilerCaptures = 3;
        public float profilerCooldownSeconds = 60f;

        [Header("Remote control")]
        [Tooltip("TCP server on 127.0.0.1 only, reached from a computer with adb forward (perfkit remote). Also switchable in the overlay and with the launch extra perfkit.remote.")]
        public bool remoteControl = true;
        public int remotePort = 7710;

        public static PerfKitConfig CreateDefault()
        {
            var config = CreateInstance<PerfKitConfig>();
            config.name = "PerfKitConfig (default)";
            return config;
        }

        /// <summary>
        /// Sets every switch that differs between the ways PerfKit is used. Called from the Inspector when the profile
        /// changes (OnValidate); thresholds, limits and snapshot rules are left as they are.
        /// <list type="bullet">
        /// <item>QA: a tester plays with the PK button, light modules only, overlay closed at start.</item>
        /// <item>Dev: investigating a problem: overlay open, memory snapshots and profiler capture after hitches.</item>
        /// <item>CI: driven from a computer (perfkit launch/remote): no overlay or button, snapshots per loop rules.</item>
        /// </list>
        /// </summary>
        public void ApplyProfilePreset(PerfKitProfile preset)
        {
            profile = preset;
            appliedProfile = preset;

            var dev = preset == PerfKitProfile.Dev;
            var ci = preset == PerfKitProfile.CI;

            autoStartMeasuring = false; // CI starts through the launch arguments of a scenario
            writeFramesCsv = true;

            showOverlayOnStart = dev;
            showToggleButton = !ci;
            threeFingerTapToggle = !ci;

            hitchDetection = true;
            gcAndManagedMemory = true;
            detailedCounters = true;

            memorySnapshots = dev || ci;
            autoProfileOnHitch = dev;

            anrWatchdog = true;
            errorWatcher = true;
            exitInfo = true;
            thermalMonitor = true;
            systemMonitor = true;
            screenshots = true;
            screenshotOnError = true;
            screenshotRingBuffer = true;

            remoteControl = true;
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            if (profile != appliedProfile)
                ApplyProfilePreset(profile);
        }
#endif
    }
}

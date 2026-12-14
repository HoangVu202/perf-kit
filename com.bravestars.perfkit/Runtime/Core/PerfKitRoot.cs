using System;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>
    /// Host object created by <see cref="PerfKitBootstrap"/> (only when PERFKIT_ENABLED is defined). It can also be
    /// placed in a scene by hand to use a specific config; the bootstrap then skips creating another one.
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(-32000)]
    [AddComponentMenu("PerfKit/PerfKit Root")]
    public sealed class PerfKitRoot : MonoBehaviour
    {
        [SerializeField] PerfKitConfig config;

        static PerfKitRoot instance;
        PerfKitServices services;

        internal static PerfKitRoot Instance => instance;

        internal static void ResetInstance() => instance = null;
        internal PerfKitServices Services => services;

        void Awake()
        {
            if (instance != null && instance != this)
            {
                Debug.LogWarning("[PerfKit] Another PerfKitRoot is already running; destroying " + name + ".");
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);

            if (config == null)
                config = Resources.Load<PerfKitConfig>(PerfKitConfig.ResourcesPath);
            if (config == null)
            {
                config = PerfKitConfig.CreateDefault();
                Debug.LogWarning("[PerfKit] No Resources/" + PerfKitConfig.ResourcesPath + " asset found, using defaults. " +
                                 "Create one with Tools/PerfKit/Create Config.");
            }

            // Work on a copy: switches flipped on the device must never write back into the asset (in the Editor the
            // loaded asset is the project file itself).
            var assetConfig = config;
            config = Instantiate(assetConfig);
            config.name = assetConfig.name;
            var settingsPath = PerfKitUserSettings.PathFor(config);
            var saved = PerfKitUserSettings.Load(settingsPath);
            saved?.ApplyTo(config);

            try
            {
                services = new PerfKitServices(config, this) { AssetConfig = assetConfig, SettingsPath = settingsPath, UsingSavedSettings = saved != null };
                PerfKit.Backend = services;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Failed to start, PerfKit disabled: " + e);
                services = null;
                enabled = false;
                return;
            }

            if (config.autoStartMeasuring)
                services.StartMeasuring("auto");
        }

        void Update() => services?.Tick();

        void OnGUI() => services?.DrawOverlay();

        void OnApplicationPause(bool paused) => services?.OnApplicationPause(paused);

        void OnApplicationFocus(bool focused) => services?.OnApplicationFocus(focused);

        void OnApplicationQuit() => services?.Shutdown("quit");

        /// <summary>Called through Invoke by the remote "quit" request and the perfkit.quit launch argument.</summary>
        internal void QuitApplication()
        {
            Debug.Log("[PerfKit] Quitting the application.");
            Application.Quit();
        }

        void OnDestroy()
        {
            if (instance != this)
                return;

            if (PerfKit.Backend == services)
                PerfKit.Backend = null;
            try
            {
                services?.Dispose();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Error while shutting down: " + e.Message);
            }
            services = null;
            instance = null;
        }
    }

    internal static class PerfKitBootstrap
    {
        // Enter Play Mode without domain reload keeps statics alive between plays.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics()
        {
            PerfKit.Backend = null;
            PerfKitRoot.ResetInstance();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot()
        {
            if (PerfKitRoot.Instance != null || UnityEngine.Object.FindAnyObjectByType<PerfKitRoot>(FindObjectsInactive.Include) != null)
                return;

            var go = new GameObject("[PerfKit]");
            go.AddComponent<PerfKitRoot>();
        }
    }
}

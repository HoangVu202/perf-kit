using System;
using UnityEngine;
using UnityEngine.SceneManagement;
using Bravestars.Automation;

namespace Bravestars.Perf
{
    /// <summary>
    /// Wires the modules together and implements the facade backend. Every entry point catches exceptions:
    /// a tool error is logged as a warning and disables measuring, it never breaks the game.
    /// </summary>
    internal sealed class PerfKitServices : IPerfKitBackend, IDisposable
    {
        const double CounterRescanDelaySeconds = 3.0;
        const float LaunchArgsDelaySeconds = 1f;

        readonly PerfKitConfig config;
        readonly PerfKitRoot host;
        readonly string artifactRoot;
        readonly PerfEventBus eventBus = new PerfEventBus();
        readonly CounterCatalog catalog = new CounterCatalog();
        readonly FrameSampler sampler;
        readonly PerfOverlay overlay;
        RemoteControlServer remote;
        LaunchArgs launchArgs;

        PerfSession session;
        SegmentAccumulator rootSegment;
        double nextFlushTime;
        double nextDiskCheckTime;
        double stopAtTime = double.PositiveInfinity;
        bool quitAfterStop;
        bool rescanned;
        bool previousExitReported;
        bool appPaused;
        bool appUnfocused;

        public PerfKitServices(PerfKitConfig config, PerfKitRoot host)
        {
            this.config = config;
            this.host = host;
            artifactRoot = ArtifactPaths.Root(config);

            catalog.Scan(config.hitchMarkers);
            sampler = new FrameSampler(config, catalog, eventBus);

            Registry = PerfRegistry.Build(this);
            foreach (var error in Registry.Errors)
            {
                Log.Add("registry: " + error);
                Debug.LogWarning("[PerfKit] Registry: " + error);
            }
            Commands = new CommandExecutor(Registry.CommandRegistry, host) { LogSink = Log.Add };
            Commands.Started += run => eventBus.EmitTool(BuiltinEventIds.CommandStarted, ("command", run.CommandId));
            Commands.Finished += run => eventBus.EmitTool(BuiltinEventIds.CommandFinished,
                ("command", run.CommandId),
                ("ok", !run.Failed),
                ("reason", run.FailReason),
                ("seconds", Math.Round(run.DurationSeconds, 3)));
            Scenarios = new ScenarioRunner(this);

            Screenshots = new ScreenshotService(config, this);
            Snapshots = new SnapshotService(config, this);
            Watchdog = new AnrWatchdog(config, eventBus, Screenshots);
            Errors = new ErrorWatcher(config, eventBus, Screenshots);
            Profiler = new ProfilerCapture(config, this);
            Thermal = new ThermalMonitor(config, this);
            DeviceStats = new SystemMonitor(config, this);
            eventBus.Raised += OnEventRaised;

            try
            {
                PreviousExit = ExitInfoReader.ReadAtBoot(artifactRoot, config.exitInfo);
                if (PreviousExit != null)
                    Log.Add("lần chạy trước: " + PreviousExit.Summary);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[PerfKit] Exit info: " + e.Message);
            }

            overlay = new PerfOverlay(config, this);

            launchArgs = LaunchArgs.Read();
            // perfkit.remote on the launch intent wins over the config, so automation can reach any perf build.
            SetRemote(launchArgs.Remote ?? config.remoteControl);
            if (launchArgs.IsEmpty)
                launchArgs = null;
            else if (launchArgs.Overlay != null)
                overlay.Visible = launchArgs.Overlay.Value;

            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        /// <summary>Starts or stops the remote control server (overlay toggle, launch argument, config).</summary>
        public void SetRemote(bool on)
        {
            if (on)
            {
                if (remote != null && remote.Running)
                    return;
                remote?.Dispose();
                remote = new RemoteControlServer(config.remotePort, new RemoteCommands(this).Handle);
                remote.Start();
                Log.Add(remote.Running ? "remote bật: 127.0.0.1:" + remote.Port : "remote lỗi: " + remote.Error);
            }
            else if (remote != null)
            {
                remote.Dispose();
                remote = null;
                Log.Add("remote tắt");
            }
        }

        // ---- switches kept on the device (settings.json) --------------------------------------------------------

        /// <summary>The config asset as shipped; <see cref="Config"/> is a runtime copy with the saved switches on top.</summary>
        public PerfKitConfig AssetConfig { get; set; }
        public string SettingsPath { get; set; }
        public bool UsingSavedSettings { get; set; }
        public string SettingsError { get; private set; }

        /// <summary>Writes the current switches so the next launch starts with them.</summary>
        public void SaveUserSettings()
        {
            if (string.IsNullOrEmpty(SettingsPath))
                return;
            if (PerfKitUserSettings.Capture(this).Save(SettingsPath, out var error))
            {
                UsingSavedSettings = true;
                SettingsError = null;
            }
            else
            {
                SettingsError = error;
                Log.Add("lưu settings lỗi: " + error);
            }
        }

        /// <summary>Deletes settings.json and puts every switch back to the asset's value (not while measuring).</summary>
        public void ResetUserSettings()
        {
            if (IsMeasuring)
                return;
            if (!string.IsNullOrEmpty(SettingsPath))
                PerfKitUserSettings.Delete(SettingsPath);
            UsingSavedSettings = false;
            SettingsError = null;
            var asset = AssetConfig != null ? AssetConfig : config;
            config.autoStartMeasuring = asset.autoStartMeasuring;
            config.remoteControl = asset.remoteControl;
            sampler.HitchDetection = asset.hitchDetection;
            sampler.GcAndManagedMemory = asset.gcAndManagedMemory;
            sampler.DetailedCounters = asset.detailedCounters;
            Snapshots.Enabled = asset.memorySnapshots && SnapshotService.Supported;
            Watchdog.Enabled = asset.anrWatchdog;
            Errors.Enabled = asset.errorWatcher;
            Screenshots.Enabled = asset.screenshots;
            Profiler.Enabled = asset.autoProfileOnHitch && ProfilerCapture.Supported;
            Thermal.Enabled = asset.thermalMonitor;
            DeviceStats.Enabled = asset.systemMonitor;
            SetRemote(asset.remoteControl);
            Log.Add("settings về mặc định của config");
        }

        public PerfKitConfig Config => config;
        public PerfKitRoot Host => host;
        public CounterCatalog Catalog => catalog;
        public FrameSampler Sampler => sampler;
        public PerfEventBus Events => eventBus;
        public PerfOverlay Overlay => overlay;
        public PerfRegistry Registry { get; }
        public CommandExecutor Commands { get; }
        public ScenarioRunner Scenarios { get; }
        public SnapshotService Snapshots { get; }
        public ScreenshotService Screenshots { get; }
        public AnrWatchdog Watchdog { get; }
        public ErrorWatcher Errors { get; }
        public ProfilerCapture Profiler { get; }
        public ThermalMonitor Thermal { get; }
        public SystemMonitor DeviceStats { get; }
        public RemoteControlServer Remote => remote;
        public PerfLogBuffer Log { get; } = new PerfLogBuffer();
        public PreviousExit PreviousExit { get; }
        public bool IsMeasuring => session != null;
        public PerfSession CurrentSession => session;

        /// <summary>Folder of the last finished session (for the overlay's export section).</summary>
        public string LastSessionDirectory { get; private set; }
        public string LastError { get; private set; }

        // ---- IPerfKitBackend ------------------------------------------------------------------------------------

        public void Mark(string label)
        {
            eventBus.Emit(PerfEventTypes.Mark, BuiltinEventIds.Mark, new (string, object)[] { ("label", label) });
        }

        public void Raise(string eventId, (string key, object value)[] payload)
        {
            eventBus.Emit(PerfEventTypes.Game, eventId, payload);
        }

        public void TakeSnapshot(string reason)
        {
            if (!Snapshots.TryRequest(string.IsNullOrEmpty(reason) ? "manual" : reason, SnapshotTiming.AtEndOfStep, CaptureDepth.Full, null, out var error))
                Log.Add("snapshot: " + error);
        }

        public void StartMeasuring(string label)
        {
            if (session != null)
                return;

            try
            {
                LastError = null;
                ArtifactPaths.PruneOldSessions(artifactRoot, config.maxTotalMB * 1024L * 1024L, null);
                session = PerfSession.Create(config, label);
                session.Writer.WriteAllText(ArtifactSchema.ManifestFile, PerfSession.BuildManifestJson(Registry));
                ExitInfoReader.MarkAlive(artifactRoot, session.Directory);

                catalog.StartRecording();
                sampler.Begin();
                var current = session;
                eventBus.Attach(current.Writer, () => current.Now);
                rootSegment = sampler.OpenSegment("session", -1, 0);

                Screenshots.Begin(current);
                Snapshots.Begin(current);
                Watchdog.Begin(current);
                Errors.Begin(current);
                Profiler.Begin(current);
                Thermal.Begin(current);
                DeviceStats.Begin(current);

                rescanned = false;
                nextFlushTime = Math.Max(0.25, config.flushIntervalSeconds);
                nextDiskCheckTime = 0;
                CheckDiskSpace();

                eventBus.EmitBuiltin(BuiltinEventIds.SessionStarted, ("label", label));
                if (PreviousExit != null && !previousExitReported)
                {
                    previousExitReported = true;
                    session.PreviousExit = PreviousExit;
                    eventBus.EmitBuiltin(BuiltinEventIds.PreviousExit,
                        ("reason", PreviousExit.Reason), ("description", PreviousExit.Description), ("source", PreviousExit.Source));
                }
                session.Writer.WriteAllText(ArtifactSchema.MetaFile, session.BuildMetaJson(this));
                Log.Add("bắt đầu đo: " + session.Id);
                Debug.Log("[PerfKit] Measuring started: " + session.Directory);
            }
            catch (Exception e)
            {
                Fail("start", e);
            }
        }

        public void StopMeasuring() => StopMeasuringInternal("stopped");

        public bool StartScenario(string scenarioId, float durationSeconds)
        {
            if (Scenarios.TryStart(scenarioId, durationSeconds, null, false, out var error))
                return true;
            Log.Add("scenario " + scenarioId + ": " + error);
            Debug.LogWarning("[PerfKit] Scenario '" + scenarioId + "' not started: " + error);
            return false;
        }

        public void StopScenario() => Scenarios.Cancel();

        // ---- Unity callbacks, forwarded by PerfKitRoot ------------------------------------------------------------

        public void Tick()
        {
            try
            {
                Watchdog.Beat();
                remote?.ProcessPending();
                overlay.Update();

                if (launchArgs != null && Time.realtimeSinceStartup >= LaunchArgsDelaySeconds)
                    ApplyLaunchArgs();

                if (session == null)
                {
                    eventBus.Drain(Time.frameCount);
                    return;
                }

                var now = session.Now;
                sampler.Tick(now, session.Writer);

                if (!rescanned && now >= CounterRescanDelaySeconds)
                {
                    rescanned = true;
                    catalog.Scan(null);
                }

                eventBus.Drain(Time.frameCount);
                if (session == null)
                    return; // an event handler stopped measuring

                Snapshots.Tick(now);
                Screenshots.Tick(now);
                Profiler.Tick(now);
                Thermal.Tick(now);

                if (now >= nextFlushTime)
                {
                    nextFlushTime = now + Math.Max(0.25, config.flushIntervalSeconds);
                    session.Writer.Flush();
                    if (session.Writer.LastFlushMs > config.toolFreezeThresholdMs)
                        MarkToolFreeze("flush", session.Writer.LastFlushMs);
                }

                if (now >= nextDiskCheckTime)
                    CheckDiskSpace();

                if (now >= stopAtTime)
                    StopMeasuringInternal("duration");
            }
            catch (Exception e)
            {
                Fail("tick", e);
            }
        }

        public void DrawOverlay()
        {
            try
            {
                overlay.OnGUI();
            }
            catch (Exception e)
            {
                // IMGUI layout errors must not spam every frame
                if (LastError == null)
                    Debug.LogWarning("[PerfKit] Overlay error: " + e.Message);
                LastError = e.Message;
            }
        }

        public void OnApplicationPause(bool paused)
        {
            appPaused = paused;
            Watchdog.SetPaused(appPaused || appUnfocused);
            if (session == null)
                return;
            eventBus.EmitBuiltin(paused ? BuiltinEventIds.AppPaused : BuiltinEventIds.AppResumed);
            if (paused)
            {
                // Persist what we have: the app may never come back.
                SafeFlush();
                sampler.FlagNextFrame(FrameFlagBits.Paused);
            }
        }

        public void OnApplicationFocus(bool focused)
        {
            appUnfocused = !focused;
            Watchdog.SetPaused(appPaused || appUnfocused);
            if (session != null && !focused)
                sampler.FlagNextFrame(FrameFlagBits.Paused);
        }

        /// <summary>Records that the tool itself made the current frame slow.</summary>
        public void MarkToolFreeze(string cause, double ms)
        {
            if (session == null)
                return;
            sampler.FlagNextFrame(FrameFlagBits.ToolFreeze);
            eventBus.EmitTool(BuiltinEventIds.ToolFreeze, ("cause", cause), ("ms", Math.Round(ms, 3)));
        }

        public void Shutdown(string reason) => StopMeasuringInternal(reason);

        public void Dispose()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            eventBus.Raised -= OnEventRaised;
            StopMeasuringInternal("destroyed");
            remote?.Dispose();
            Watchdog.Dispose();
            Snapshots.Dispose();
            Screenshots.Dispose();
            Errors.Dispose();
            catalog.Dispose();
            overlay.Dispose();
        }

        // ---- internals ------------------------------------------------------------------------------------------

        void ApplyLaunchArgs()
        {
            var args = launchArgs;
            launchArgs = null;
            Log.Add("launch: " + args.Describe());
            Debug.Log("[PerfKit] Launch arguments: " + args.Describe());

            if (!string.IsNullOrEmpty(args.Scenario))
            {
                if (!Scenarios.TryStart(args.Scenario, args.DurationSeconds, args.Label, args.Quit, out var error))
                {
                    Log.Add("launch scenario lỗi: " + error);
                    Debug.LogWarning("[PerfKit] Launch scenario '" + args.Scenario + "' failed: " + error);
                    if (args.Quit)
                        host.Invoke(nameof(PerfKitRoot.QuitApplication), 0.5f);
                }
                return;
            }

            if (args.StartMeasuring && session == null)
            {
                StartMeasuring(args.Label ?? "launch");
                if (session != null && args.DurationSeconds > 0)
                    stopAtTime = session.Now + args.DurationSeconds;
                quitAfterStop = args.Quit;
            }
        }

        void OnEventRaised(string type, string id)
        {
            if (id == BuiltinEventIds.HitchDetected)
                Profiler.OnHitch();
            Snapshots.OnEvent(id);
        }

        void StopMeasuringInternal(string reason)
        {
            if (session == null)
                return;

            Scenarios.Cancel();
            var s = session;
            session = null;
            stopAtTime = double.PositiveInfinity;
            try
            {
                var now = s.Now;
                var root = sampler.CloseSegment(rootSegment, now);
                rootSegment = null;
                sampler.CloseAllSegments(now);
                s.AddStep(root);
                s.MarkEnded(reason);
                if (s.ScenarioResult == "running")
                    s.ScenarioResult = "cancelled";

                Profiler.End();
                Thermal.End();
                DeviceStats.End();
                Snapshots.End();
                Screenshots.End();
                Errors.End();
                Watchdog.End();

                eventBus.EmitBuiltin(BuiltinEventIds.SessionFinished, ("reason", reason));
                eventBus.Detach(Time.frameCount);
                catalog.StopRecording();

                s.Writer.WriteAllText(ArtifactSchema.StepsFile, s.BuildStepsJson());
                s.Writer.WriteAllText(ArtifactSchema.SummaryFile, s.BuildSummaryJson(root, this));
                s.Writer.WriteAllText(ArtifactSchema.MetaFile, s.BuildMetaJson(this));
                LastSessionDirectory = s.Directory;
                Log.Add("kết thúc đo (" + reason + "): " + s.Id);
                Debug.Log("[PerfKit] Measuring finished (" + reason + "): " + s.Directory);
            }
            catch (Exception e)
            {
                LastError = e.Message;
                Debug.LogWarning("[PerfKit] Failed to finish session: " + e);
            }
            finally
            {
                try { s.Writer.Dispose(); }
                catch (Exception) { /* already reported */ }
                ExitInfoReader.ClearAlive(artifactRoot);
            }

            if (quitAfterStop)
            {
                quitAfterStop = false;
                host.Invoke(nameof(PerfKitRoot.QuitApplication), 0.2f);
            }
        }

        void CheckDiskSpace()
        {
            if (session == null)
                return;
            nextDiskCheckTime = session.Now + Math.Max(1.0, config.diskCheckIntervalSeconds);

            var free = DeviceInfo.FreeDiskBytes(session.Directory);
            if (free < 0 || free >= config.minFreeDiskMB * 1024L * 1024L || !session.Writer.FramesEnabled)
                return;

            session.Writer.StopFrames();
            var message = "frames.csv stopped at t=" + session.Now.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + "s: free disk space " + (free / (1024 * 1024)) + " MB below " + config.minFreeDiskMB + " MB";
            session.AddWarning(message);
            eventBus.EmitTool(BuiltinEventIds.Warning, ("message", message));
            Debug.LogWarning("[PerfKit] " + message);
        }

        void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (session != null)
                eventBus.EmitBuiltin(BuiltinEventIds.SceneLoaded, ("scene", scene.name), ("mode", mode.ToString()));
        }

        void SafeFlush()
        {
            try { session?.Writer.Flush(); }
            catch (Exception e) { Debug.LogWarning("[PerfKit] Flush failed: " + e.Message); }
        }

        void Fail(string where, Exception e)
        {
            LastError = where + ": " + e.Message;
            Debug.LogWarning("[PerfKit] Error during " + where + ", measuring disabled: " + e);
            if (session != null)
            {
                try { session.AddWarning("aborted after error during " + where + ": " + e.Message); }
                catch (Exception) { /* ignore */ }
                StopMeasuringInternal("error");
            }
        }
    }
}

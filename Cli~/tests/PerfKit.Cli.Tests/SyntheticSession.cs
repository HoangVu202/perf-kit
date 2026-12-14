using System.Text;
using Bravestars.Perf;

namespace PerfKit.Cli.Tests
{
    /// <summary>
    /// Writes a session folder through the same shared code the package uses (FrameSample.FormatCsvLine,
    /// PerfJsonWriter, ArtifactSchema), so the CLI is tested against the real artifact contract.
    /// </summary>
    public sealed class SyntheticSession : IDisposable
    {
        static int Rb(string id) => Array.FindIndex(RenderBreakdown.All, i => i.Id == id);

        public string Root { get; }
        public string Directory { get; }

        public SyntheticSession(
            string model = "SM-A055F",
            int frames = 3600,
            float baseMs = 16.7f,
            int[]? hitchFrames = null,
            bool developmentBuild = true,
            long managedGrowthPerFrame = 0,
            float? gpuMs = null,
            bool legacyCpuCategories = false)
        {
            Root = Path.Combine(Path.GetTempPath(), "perfkit-test-" + Guid.NewGuid().ToString("N")[..8]);
            Directory = Path.Combine(Root, "ThreadScrew", "1.0.1_abcd1234", "20261015_101500");
            System.IO.Directory.CreateDirectory(Directory);
            hitchFrames ??= new[] { 600, 1800, 3000 };

            var csv = new StringBuilder(ArtifactSchema.FramesHeader).Append('\n');
            var events = new StringBuilder();
            var buf = new char[FrameSample.MaxCsvLineLength];
            double t = 0;
            for (var i = 0; i < frames; i++)
            {
                var hitch = Array.IndexOf(hitchFrames, i) >= 0;
                var dt = i == 0 ? 400f : hitch ? 120f : baseMs + (i % 7) * 0.1f;
                t += dt / 1000.0;
                var s = new FrameSample
                {
                    Frame = 100 + i,
                    Time = t,
                    DeltaMs = dt,
                    MainThreadMs = developmentBuild ? dt * 0.6f : -1,
                    RenderThreadMs = developmentBuild ? dt * 0.4f : -1,
                    GcAllocBytes = developmentBuild ? 1024 : -1,
                    GcAllocCount = developmentBuild ? 3 : -1,
                    GcCount = i / 600,
                    ManagedHeapBytes = 40L * 1024 * 1024 + managedGrowthPerFrame * i,
                    TotalReservedBytes = -1,
                    SystemUsedBytes = developmentBuild ? 600L * 1024 * 1024 : -1,
                    GcReservedBytes = -1,
                    GfxUsedBytes = -1,
                    DrawCalls = developmentBuild ? 80 : -1,
                    SetPassCalls = -1,
                    Batches = developmentBuild ? 60 : -1,
                    Triangles = developmentBuild ? 50000 : -1,
                    Vertices = -1,
                    Flags = i == 0 ? FrameFlagBits.First : hitch ? FrameFlagBits.Hitch : i == 1200 ? FrameFlagBits.ToolFreeze : 0,
                    // GPU timings arrive late: a hitch frame's GPU time (110 ms) lands two rows after it
                    GpuMs = gpuMs == null ? -1 : Array.IndexOf(hitchFrames, i - 2) >= 0 ? 110f : gpuMs.Value,
                };
                if (developmentBuild)
                {
                    // main = 0.6 dt: scripts 0.3 + render 0.2 + wait 0.05, the rest (0.05 dt) is "other"
                    s.CpuScriptsMs = dt * 0.3f;
                    s.CpuRenderMs = dt * 0.2f;
                    s.CpuWaitMs = dt * 0.05f;
                    s.CpuGcMs = i % 600 == 599 ? 2f : 0f;
                }
                else
                {
                    s.ClearCpu();
                }
                s.ClearRender();
                if (developmentBuild)
                {
                    // main: cull 0.5 + queue 0.5 + opaque 1.5 (setpass 0.3 inside); render thread: draw 3 + gpu wait 6
                    s.SetRender(Rb("cull"), 0.5f);
                    s.SetRender(Rb("queue"), 0.5f);
                    s.SetRender(Rb("opaque"), 1.5f);
                    s.SetRender(Rb("setpass"), 0.3f);
                    s.SetRender(Rb("rt_draw"), 3f);
                    s.SetRender(Rb("rt_gpu"), 6f);
                }
                csv.Append(buf, 0, s.FormatCsvLine(buf));

                if (hitch)
                {
                    events.Append(Line(w => w.Prop("t", t).Prop("frame", s.Frame).Prop("type", PerfEventTypes.Builtin).Prop("id", BuiltinEventIds.HitchDetected)
                        .Prop("dt_ms", dt).Prop("median_ms", 16.7).Prop("top1", "Loading.UpdatePreloading").Prop("top1_ms", 80.5)
                        .Prop("top2", "BehaviourUpdate").Prop("top2_ms", 20.1)));
                }
                if (i == 1799)
                    events.Append(Line(w => w.Prop("t", t).Prop("frame", s.Frame).Prop("type", PerfEventTypes.Builtin).Prop("id", BuiltinEventIds.SceneLoaded).Prop("scene", "Gameplay")));
            }
            events.Append(Line(w => w.Prop("t", 5.0).Prop("frame", 400).Prop("type", PerfEventTypes.Mark).Prop("id", BuiltinEventIds.Mark).Prop("label", "boss")));

            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.FramesFile), csv.ToString());
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.EventsFile), events.ToString());
            var metaJson = System.Text.Json.Nodes.JsonNode.Parse(Meta(model, developmentBuild, t))!.AsObject();
            if (!legacyCpuCategories)
                metaJson["cpuCategoriesMainThreadOnly"] = true;
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.MetaFile), metaJson.ToJsonString());
        }

        static string Line(Action<PerfJsonWriter> body)
        {
            var w = new PerfJsonWriter();
            w.BeginObject();
            body(w);
            w.EndObject();
            return w + "\n";
        }

        static string Meta(string model, bool dev, double duration)
        {
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject()
                .Prop("schemaVersion", ArtifactSchema.SchemaVersion)
                .Prop("gameId", "ThreadScrew")
                .Prop("version", "1.0.1")
                .Prop("sessionId", "20261015_101500")
                .Prop("label", "manual")
                .Prop("startTimeUtc", "2026-10-15T03:15:00.0000000Z")
                .Prop("endTimeUtc", "2026-10-15T03:16:00.0000000Z")
                .Prop("durationSeconds", duration)
                .Name("scenarioId").Null()
                .Prop("isDevelopmentBuild", dev)
                .Prop("isEditor", false)
                .Prop("platform", "Android")
                .Prop("scriptingBackend", "IL2CPP");
            w.Name("counters").BeginArray()
                .BeginObject().Prop("metric", "DrawCalls").Prop("bound", dev).EndObject()
                .BeginObject().Prop("metric", "GcAllocPerFrame").Prop("bound", dev).EndObject()
                .EndArray();
            w.Name("device").BeginObject()
                .Prop("model", model).Prop("chipset", "MT6769").Prop("gpu", "Mali-G52").Prop("systemMemoryMB", 4000)
                .Prop("apiLevel", 33).Prop("refreshRateHz", 60).Prop("targetFrameRate", 60)
                .EndObject();
            w.Name("warnings").BeginArray().EndArray();
            w.Prop("analyzed", false).EndObject();
            return w.ToString();
        }

        /// <summary>
        /// Adds what a scenario run with every diagnostics module on leaves behind: steps.json with per-loop steps and
        /// loop memory, errors.jsonl, watchdog.jsonl, a snapshot file and the scenario fields in meta.json.
        /// Memory grows <paramref name="growthMBPerLoop"/> per loop; loop 0 is 50 MB higher (cache warm-up) and
        /// <paramref name="failedLoop"/> fails its "play" step.
        /// </summary>
        public void AddScenario(int loops = 8, double growthMBPerLoop = 2, int failedLoop = 3, string result = "completed")
        {
            const long MB = 1024 * 1024;
            var w = new PerfJsonWriter(indented: true);
            w.BeginObject().Name("steps").BeginArray();
            w.BeginObject().Prop("name", "session").Prop("loop", -1).Prop("startTime", 0.0).Prop("endTime", 60.0).Prop("durationSeconds", 60.0).Prop("frames", 3600).EndObject();
            // back to back from t = 1 s: loop 0 is open_level [1, 2), play [2, 7); loop 1 open_level [7, 8), play [8, 13.1) …
            var cursor = 1.0;
            for (var loop = 0; loop < loops; loop++)
            {
                foreach (var step in new[] { "open_level", "play" })
                {
                    var failed = loop == failedLoop && step == "play";
                    var duration = step == "play" ? 5.0 + loop * 0.1 : 1.0;
                    w.BeginObject().Prop("name", step).Prop("loop", loop).Prop("startTime", cursor).Prop("endTime", cursor + duration).Prop("durationSeconds", duration)
                        .Prop("frames", 300).Prop("avgFps", 58.0).Prop("p95Ms", step == "play" ? 20.0 + loop : 18.0).Prop("p99Ms", 30.0)
                        .Prop("maxMs", 40.0).Prop("hitches", step == "play" ? 1 : 0).Prop("gcAllocAvgBytesPerFrame", 2048.0).Prop("failed", failed);
                    if (failed)
                        w.Prop("failReason", "timeout waiting for WinPopup");
                    w.EndObject();
                    cursor += duration;
                }
            }
            w.EndArray().Name("loops").BeginArray();
            for (var loop = 0; loop < loops; loop++)
            {
                var system = (600 + loop * growthMBPerLoop + (loop == 0 ? 50 : 0)) * MB;
                w.BeginObject().Prop("loop", loop).Prop("t", 10.0 + loop * 6).Prop("failed", loop == failedLoop)
                    .Prop("managedHeapBytes", (long)((40 + loop * growthMBPerLoop / 2) * MB)).Prop("systemUsedBytes", (long)system).EndObject();
            }
            w.EndArray().EndObject();
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.StepsFile), w.ToString());

            var errors = new StringBuilder();
            errors.Append(Line(e => e.Prop("kind", "error").Prop("t", 12.5).Prop("hash", "a1").Prop("type", "Exception")
                .Prop("message", "NullReferenceException: Object reference not set\nsecond line").Prop("stack", "WinPopup.Show () (at Assets/WinPopup.cs:42)\nLevel.End ()")));
            errors.Append(Line(e => e.Prop("kind", "error").Prop("t", 20.0).Prop("hash", "b2").Prop("type", "Error").Prop("message", "Missing sprite icon_7")));
            errors.Append(Line(e => e.Prop("kind", "count").Prop("hash", "a1").Prop("count", 7).Prop("firstT", 12.5).Prop("lastT", 50.0)));
            errors.Append(Line(e => e.Prop("kind", "count").Prop("hash", "b2").Prop("count", 1).Prop("firstT", 20.0).Prop("lastT", 20.0)));
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.ErrorsFile), errors.ToString());

            var watchdog = new StringBuilder();
            watchdog.Append(Line(e => e.Prop("t", 33.0).Prop("kind", "freeze.detected").Prop("seconds", 3.0)));
            watchdog.Append(Line(e => e.Prop("t", 35.0).Prop("kind", "freeze.ongoing").Prop("seconds", 5.0)));
            watchdog.Append(Line(e => e.Prop("t", 35.4).Prop("kind", "freeze.ended").Prop("seconds", 5.4)));
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.WatchdogFile), watchdog.ToString());

            var snapshots = Path.Combine(Directory, ArtifactSchema.SnapshotsDir);
            System.IO.Directory.CreateDirectory(snapshots);
            File.WriteAllBytes(Path.Combine(snapshots, "loop_000.snap"), new byte[] { 0xCD, 0xCD, 0xAB, 0xAE, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 });

            var meta = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(Directory, ArtifactSchema.MetaFile)))!.AsObject();
            meta["scenarioId"] = "level_soak";
            meta["scenarioResult"] = result;
            if (result != "completed")
                meta["scenarioReason"] = "3 failed loops in a row";
            meta["modules"] = new System.Text.Json.Nodes.JsonObject { ["anrWatchdog"] = true, ["errorWatcher"] = true };
            File.WriteAllText(Path.Combine(Directory, ArtifactSchema.MetaFile), meta.ToJsonString());
        }

        /// <summary>meta.json startTimeUtc of every synthetic session.</summary>
        public static readonly DateTimeOffset StartUtc = new(2026, 10, 15, 3, 15, 0, TimeSpan.Zero);

        /// <summary>Host unix ms that is <paramref name="sessionSeconds"/> after the session start.</summary>
        public static long UnixMsAt(double sessionSeconds) => StartUtc.ToUnixTimeMilliseconds() + (long)Math.Round(sessionSeconds * 1000);

        /// <summary>
        /// Writes a gpubusy.csv the way "perfkit gpubusy" does (host unix ms, busy %), into the session folder or to
        /// <paramref name="path"/>. Returns the file path.
        /// </summary>
        public string WriteGpuBusy(IEnumerable<(long unixMs, double pct)> samples, string? path = null)
        {
            path ??= Path.Combine(Directory, PerfKit.Cli.Data.GpuBusySample.FileName);
            var sb = new StringBuilder(PerfKit.Cli.Data.GpuBusySample.Header).Append('\n');
            foreach (var (ms, pct) in samples)
                sb.Append(ms.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(',')
                    .Append(pct.ToString("0.0#", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
            File.WriteAllText(path, sb.ToString());
            return path;
        }

        public string WriteBudget(string json)
        {
            var path = Path.Combine(Root, "perfkit.budget.json");
            File.WriteAllText(path, json);
            return path;
        }

        public void Dispose()
        {
            try { System.IO.Directory.Delete(Root, true); }
            catch (IOException) { }
        }
    }
}

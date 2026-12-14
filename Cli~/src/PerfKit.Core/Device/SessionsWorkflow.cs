using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Data;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;

namespace PerfKit.Cli.Device
{
    /// <summary>One row of the Sessions page, read from meta.json without loading frames.</summary>
    public sealed record SessionListItem(string Directory, string Game, string Version, DateTime StartUtc,
        string? ScenarioId, string Device, bool HasSnapshot, bool HasReport, SessionCapabilities? Capabilities = null)
    {
        public const string ManualScenario = "chơi tay";

        public string Scenario => string.IsNullOrWhiteSpace(ScenarioId) ? ManualScenario : ScenarioId!;
    }

    /// <summary>
    /// What a session measured, read from its analysis.json (written by "Tạo report" / perfkit analyze). Null when the
    /// session has not been analyzed yet.
    /// </summary>
    public sealed record SessionCapabilities(bool DevBuild, bool DeviceStats, bool GpuBusy, bool Power, bool Thermal)
    {
        public static SessionCapabilities? Read(string sessionDir)
        {
            var path = Path.Combine(sessionDir, ArtifactSchema.AnalysisFile);
            if (!File.Exists(path)) return null;
            try
            {
                using var stream = File.OpenRead(path);
                using var doc = System.Text.Json.JsonDocument.Parse(stream);
                var root = doc.RootElement;
                static System.Text.Json.JsonElement? Obj(System.Text.Json.JsonElement e, string name) =>
                    e.ValueKind == System.Text.Json.JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Object ? v : null;
                static bool Num(System.Text.Json.JsonElement? e, string name) =>
                    e is { } o && o.TryGetProperty(name, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.Number;
                var session = Obj(root, "session");
                var system = Obj(root, "system");
                return new SessionCapabilities(
                    session is { } s && s.TryGetProperty("isDevelopmentBuild", out var dev) && dev.ValueKind == System.Text.Json.JsonValueKind.True,
                    Num(system, "appCpuAvg") || Num(system, "pssPeakMB"),
                    Num(Obj(root, "gpuBusy"), "avg"),
                    Num(system, "powerAvgMW"),
                    Num(Obj(root, "thermal"), "batteryMaxC"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
        }
    }

    /// <summary>Testable orchestration behind the Sessions page.</summary>
    public static class SessionsWorkflow
    {
        public static IReadOnlyList<SessionListItem> List(string perfDataDir)
        {
            if (!System.IO.Directory.Exists(perfDataDir)) return Array.Empty<SessionListItem>();
            return SessionLocator.FindSessions(perfDataDir)
                .OrderByDescending(s => s.StartUtc)
                .Select(ToItem)
                .ToList();
        }

        public static SessionListItem ToItem(SessionLocator.SessionInfo s)
        {
            var meta = s.Meta;
            var snaps = Path.Combine(s.Directory, ArtifactSchema.SnapshotsDir);
            var hasSnap = false;
            try { hasSnap = System.IO.Directory.Exists(snaps) && System.IO.Directory.EnumerateFiles(snaps, "*.snap").Any(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return new SessionListItem(
                s.Directory,
                Str(meta, "gameId") ?? "?",
                Str(meta, "version") ?? "?",
                s.StartUtc,
                Str(meta, "scenarioId"),
                (meta["device"] as JsonObject) is { } d ? Str(d, "model") ?? "" : "",
                hasSnap,
                File.Exists(Path.Combine(s.Directory, ArtifactSchema.ReportFile)),
                SessionCapabilities.Read(s.Directory));
        }

        /// <summary>
        /// Moves a session folder to the Recycle Bin (Windows) / Trash (macOS) so a mistaken delete can be undone. Only a
        /// folder holding a meta.json is accepted. Throws when the platform has no trash.
        /// </summary>
        public static void MoveSessionToTrash(string sessionDir)
        {
            var dir = Path.GetFullPath(sessionDir);
            if (!File.Exists(Path.Combine(dir, ArtifactSchema.MetaFile)))
                throw new InvalidOperationException("Không phải thư mục session (thiếu meta.json): " + dir);
            if (OperatingSystem.IsWindows())
            {
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir,
                    Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                return;
            }
            if (OperatingSystem.IsMacOS())
            {
                var trash = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".Trash");
                System.IO.Directory.CreateDirectory(trash);
                var target = Path.Combine(trash, Path.GetFileName(dir));
                if (System.IO.Directory.Exists(target)) target += "_" + DateTime.Now.ToString("HHmmss");
                System.IO.Directory.Move(dir, target);
                return;
            }
            throw new PlatformNotSupportedException("Hệ điều hành này không có Thùng rác; hãy xoá thư mục bằng tay: " + dir);
        }

        static string? Str(JsonObject o, string name) =>
            o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

        /// <summary>Orders a pair so the older session is the baseline (first) and the newer is the current one.</summary>
        public static (string Baseline, string Current) OrderPair(SessionListItem a, SessionListItem b) =>
            a.StartUtc <= b.StartUtc ? (a.Directory, b.Directory) : (b.Directory, a.Directory);

        /// <summary>
        /// The production exporter: Unity batch export, serialized by the gate. <see cref="SnapshotExportRunner.ExportAsync"/>
        /// already runs through <see cref="SnapshotExportGate"/> (non-reentrant), so it must not be wrapped again.
        /// </summary>
        public static readonly PullWorkflow.Exporter GatedExporter = SnapshotExportRunner.ExportAsync;

        /// <summary>Resolves the Unity editor and the reader project for a snapshot export; Reader is null when Unity is not found. Blocking: call off the UI thread.</summary>
        public static (string? Unity, string? Reader) ResolveExport(AppSettings settings, string pinnedUnityVersion)
        {
            var unityConfigured = string.IsNullOrWhiteSpace(settings.UnityPath) ? null : settings.UnityPath.Trim();
            var readerConfigured = string.IsNullOrWhiteSpace(settings.ReaderProjectPath) ? null : settings.ReaderProjectPath.Trim();
            var unity = UnityLocator.Find(unityConfigured, pinnedUnityVersion);
            return (unity, unity == null ? null : readerConfigured ?? UnityLocator.DefaultReaderProject());
        }
    }
}

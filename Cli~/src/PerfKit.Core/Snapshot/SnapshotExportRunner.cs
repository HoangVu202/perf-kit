using System.Diagnostics;
using PerfKit.Cli.Device;

namespace PerfKit.Cli.Snapshot
{
    /// <summary>Runs the SnapshotReader~ Unity project in batchmode to turn a .snap into *.memory.json.</summary>
    public static class SnapshotExportRunner
    {
        public const string FirstRunNote = "Lần đầu Unity cần import project, có thể mất vài phút";

        public static IReadOnlyList<string> BuildArgs(string readerProject, string snap, string json, string log) => new[]
        {
            "-batchmode", "-nographics", "-projectPath", readerProject,
            "-executeMethod", "PerfKit.SnapshotExporter.Run",
            "-perfkitSnap", snap, "-perfkitOut", json,
            "-logFile", log, "-quit",
        };

        /// <summary>The Unity log sits next to the JSON as <c>&lt;name&gt;.export.log</c>.</summary>
        public static string LogPathFor(string snapPath)
        {
            var json = MemorySnapshotFile.JsonPathFor(snapPath);
            const string suffix = ".memory.json";
            return json.EndsWith(suffix, StringComparison.Ordinal) ? json[..^suffix.Length] + ".export.log" : json + ".export.log";
        }

        /// <summary>
        /// Wraps an exporter in the process-wide <see cref="SnapshotExportGate"/>. The gate is non-reentrant, so an
        /// export path must be wrapped exactly once: <see cref="ExportAsync"/> already is, never wrap it again.
        /// </summary>
        public static PullWorkflow.Exporter WithGate(PullWorkflow.Exporter core) =>
            (unity, reader, snap, log, ct) => SnapshotExportGate.RunAsync(() => core(unity, reader, snap, log, ct), log, ct);

        static readonly PullWorkflow.Exporter Gated = WithGate(ExportCoreAsync);

        /// <summary>The single gated entry point for every export path (CLI, Devices, Sessions, Memory, Claude panel).</summary>
        public static Task<string> ExportAsync(string unityPath, string readerProject, string snapPath, IProgress<string>? log, CancellationToken ct) =>
            Gated(unityPath, readerProject, snapPath, log, ct);

        static async Task<string> ExportCoreAsync(string unityPath, string readerProject, string snapPath, IProgress<string>? log, CancellationToken ct)
        {
            snapPath = Path.GetFullPath(snapPath);
            var json = MemorySnapshotFile.JsonPathFor(snapPath);
            var logFile = LogPathFor(snapPath);
            if (!File.Exists(unityPath)) throw new CliException($"Không tìm thấy Unity: {unityPath}");
            if (!File.Exists(snapPath)) throw new CliException($"Không tìm thấy snapshot: {snapPath}");

            var psi = new ProcessStartInfo(unityPath) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in BuildArgs(Path.GetFullPath(readerProject), snapPath, json, logFile))
                psi.ArgumentList.Add(a);

            if (!Directory.Exists(Path.Combine(readerProject, "Library")))
                log?.Report(FirstRunNote);
            log?.Report($"Unity export: {Path.GetFileName(snapPath)}");

            Process process;
            try { process = Process.Start(psi) ?? throw new CliException("Không khởi động được Unity."); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                throw new CliException("Không khởi động được Unity: " + e.Message);
            }

            using (process)
            {
                try
                {
                    await process.WaitForExitAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                    throw;
                }
            }

            if (File.Exists(json) && !MemorySnapshotFile.IsStale(snapPath))
            {
                log?.Report($"Xong: {json}");
                return json;
            }
            throw new CliException($"Unity không tạo ra {json}.\n{TailOf(logFile, 20)}");
        }

        static string TailOf(string logFile, int lines)
        {
            if (!File.Exists(logFile)) return $"(không có log: {logFile})";
            try
            {
                return string.Join('\n', File.ReadAllLines(logFile).TakeLast(lines));
            }
            catch (IOException e) { return "(không đọc được log: " + e.Message + ")"; }
        }
    }
}

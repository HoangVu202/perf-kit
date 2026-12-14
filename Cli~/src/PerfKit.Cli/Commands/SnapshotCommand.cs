using Bravestars.Perf;
using PerfKit.Cli.Data;
using PerfKit.Cli.Snapshot;
using PerfKit.Cli.Validation;

namespace PerfKit.Cli.Commands
{
    public static class SnapshotCommand
    {
        public static int Run(CliArgs args)
        {
            var path = args.PositionalOrNull(0) ?? throw new CliException("Usage: perfkit snapshot <session|.snap> [--unity <path>] [--reader <SnapshotReader~ path>]");
            var snaps = new List<string>();
            if (File.Exists(path) && path.EndsWith(".snap", StringComparison.OrdinalIgnoreCase))
                snaps.Add(Path.GetFullPath(path));
            else
            {
                var dir = SessionLocator.Resolve(path, Console.Error.WriteLine);
                var snapDir = Path.Combine(dir, ArtifactSchema.SnapshotsDir);
                if (Directory.Exists(snapDir))
                    snaps.AddRange(Directory.GetFiles(snapDir, "*.snap").OrderBy(Path.GetFileName, StringComparer.Ordinal));
            }
            if (snaps.Count == 0) throw new CliException("Không có file .snap nào để export.");

            var stale = snaps.Where(MemorySnapshotFile.IsStale).ToList();
            foreach (var snap in snaps.Except(stale))
                Console.WriteLine(MemorySnapshotFile.JsonPathFor(snap));
            if (stale.Count == 0) return ExitCodes.Ok;

            var reader = args.Option("reader") ?? UnityLocator.DefaultReaderProject();
            var version = UnityLocator.ReadProjectVersion(reader)
                          ?? throw new CliException($"Không đọc được ProjectSettings/ProjectVersion.txt trong {reader}.");
            var unity = UnityLocator.Find(args.Option("unity"), version)
                        ?? throw new CliException($"Không tìm thấy Unity {version}; truyền --unity <Unity.exe>.");

            var progress = new Progress<string>(Console.Error.WriteLine);
            foreach (var snap in stale)
            {
                if (!SessionValidator.HasValidSnapHeader(snap))
                    throw new CliException($"{Path.GetFileName(snap)} rỗng hoặc hỏng (sai header).");
                var json = SnapshotExportRunner.ExportAsync(unity, reader, snap, progress, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine(json);
            }
            return ExitCodes.Ok;
        }
    }
}

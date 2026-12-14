using Bravestars.Perf;
using PerfKit.Cli.Device;

namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// Copies PerfKit sessions from a device (see <see cref="SessionPuller"/>).
    /// Existing local sessions are kept unless --force.
    /// </summary>
    public static class PullCommand
    {
        sealed class StderrLog : IProgress<string>
        {
            public void Report(string value) => Console.Error.WriteLine(value);
        }

        public static int Run(CliArgs args)
        {
            var package = args.RequireOption("package");
            var folder = args.Option("folder") ?? ArtifactSchema.DefaultRootFolder;
            var outDir = Path.GetFullPath(args.Option("out") ?? "perf-data");
            var adb = new Adb(args.Option("adb"), args.Option("serial"));
            var force = args.Flag("force");

            var added = SessionPuller.Pull(adb, package, folder, outDir, force, null, new StderrLog(), CancellationToken.None).Added;
            Console.WriteLine(added.Count == 0
                ? $"No new sessions (local copy in {outDir} is up to date; --force to overwrite)."
                : $"{added.Count} new session(s) in {outDir}:");
            foreach (var dir in added)
                Console.WriteLine("  " + Path.GetRelativePath(outDir, dir));
            return ExitCodes.Ok;
        }
    }
}

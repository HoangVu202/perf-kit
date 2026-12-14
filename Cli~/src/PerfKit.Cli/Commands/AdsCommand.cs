using PerfKit.Cli.Device;
using System.Diagnostics;
using System.Globalization;
using PerfKit.Cli.Ads;

namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// "perfkit ads": watches the device and closes full-screen ads (game independent). Runs until --duration elapses, the
    /// app exits, or Ctrl+C. Each ad is logged to the console and a JSON-lines file, and marked in the running PerfKit
    /// session (via remote control) when the app is back.
    /// </summary>
    public static class AdsCommand
    {
        public static int Run(CliArgs args)
        {
            var package = args.RequireOption("package");
            var adb = new Adb(args.Option("adb"), args.Option("serial"));
            double? duration = null;
            if (args.Option("duration") is { } d)
            {
                if (!double.TryParse(d, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                    throw new CliException($"--duration '{d}' must be a positive number of seconds.");
                duration = seconds;
            }
            Watch(adb, package, ReadOptions(args), duration, args.Option("log"), !args.Flag("no-mark"), !args.Flag("no-uiautomator"));
            return ExitCodes.Ok;
        }

        public static AdWatcherOptions ReadOptions(CliArgs args)
        {
            var o = new AdWatcherOptions { DryRun = args.Flag("dry-run"), AllowAdClicks = args.Flag("allow-ad-clicks") };
            o.BackAfter = Seconds(args, "back-after", o.BackAfter);
            o.GiveUpAfter = Seconds(args, "give-up-after", o.GiveUpAfter);
            o.MinWait = Seconds(args, "min-wait", o.MinWait);
            return o;
        }

        static double Seconds(CliArgs args, string name, double fallback)
        {
            if (args.Option(name) is not { } text)
                return fallback;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || v < 0)
                throw new CliException($"--{name} '{text}' must be a number of seconds.");
            return v;
        }

        /// <summary>Blocks until the duration elapses, the app exits, or Ctrl+C.</summary>
        public static void Watch(Adb adb, string package, AdWatcherOptions options, double? durationSeconds, string? logPath,
            bool markSession, bool useUiAutomator)
        {
            logPath ??= Path.Combine("perf-data", "ads_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".jsonl");
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(logPath))!);
            using var logFile = new StreamWriter(logPath, append: true) { AutoFlush = true };

            var stopwatch = Stopwatch.StartNew();
            var device = new AdbAdDevice(adb, package, useUiAutomator);
            var watcher = new AdWatcher(device, package, options, () => stopwatch.Elapsed.TotalSeconds, (id, fields) =>
            {
                logFile.WriteLine(AdWatcher.ToJsonLine(DateTimeOffset.Now, id, fields));
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {AdWatcher.Describe(id, fields)}");
            });

            var markAvailable = markSession && adb.Run($"forward tcp:{RemoteCommand.DefaultPort} tcp:{RemoteCommand.DefaultPort}").ExitCode == 0;
            if (markAvailable)
            {
                watcher.OnAdClosed = (activity, method, seconds) =>
                {
                    var name = activity.Contains('.') ? activity[(activity.LastIndexOf('.') + 1)..] : activity;
                    var label = $"ad {name} closed by {method} after {seconds:0}s";
                    // Best effort: no PerfKit build or remote off simply means no mark.
                    if (!RemoteCommand.TrySend(RemoteCommand.DefaultPort, RemoteCommand.BuildRequest(new[] { "mark", label }), 3000, out _))
                        markAvailable = false;
                };
            }

            var cancel = false;
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true;
                cancel = true;
            };
            Console.CancelKeyPress += onCancel;
            Console.WriteLine($"Watching {package} for full-screen ads{(options.DryRun ? " (dry run: nothing is tapped)" : "")}. " +
                              $"Log: {logPath}. Ctrl+C to stop.");
            try
            {
                while (!cancel)
                {
                    if (durationSeconds is { } limit && stopwatch.Elapsed.TotalSeconds >= limit)
                        break;
                    var tickStart = stopwatch.Elapsed.TotalSeconds;
                    if (!watcher.Tick())
                    {
                        Console.WriteLine($"{package} is no longer running.");
                        break;
                    }
                    var spent = stopwatch.Elapsed.TotalSeconds - tickStart;
                    if (spent < 1)
                        Thread.Sleep(TimeSpan.FromSeconds(1 - spent));
                }
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
            Console.WriteLine($"Ads seen {watcher.AdsSeen}, closed {watcher.AdsClosed}, stuck {watcher.AdsStuck}. Log: {logPath}");
        }
    }
}

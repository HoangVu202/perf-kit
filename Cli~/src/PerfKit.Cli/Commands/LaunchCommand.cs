using PerfKit.Cli.Device;
namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// (Re)starts the app on a device with PerfKit launch options as intent string extras
    /// (read by LaunchArgs in the package): perfkit.remote, perfkit.scenario, perfkit.duration, perfkit.start, perfkit.label,
    /// perfkit.overlay, perfkit.quit.
    /// </summary>
    public static class LaunchCommand
    {
        public static int Run(CliArgs args)
        {
            var package = args.RequireOption("package");
            var adb = new Adb(args.Option("adb"), args.Option("serial"));

            var extras = BuildExtras(args);
            if (extras.Count == 0)
                Console.Error.WriteLine("note: no PerfKit option given, the app starts normally.");

            if (!args.Flag("no-restart"))
                adb.Run($"shell am force-stop {package}");

            var component = args.Option("activity") is { } activity
                ? (activity.Contains('/') ? activity : package + "/" + activity)
                : ResolveActivity(adb, package);

            var command = $"shell am start -n {component} " + string.Join(" ", extras.Select(e => $"-e {e.Key} {ShellQuote(e.Value)}"));
            var result = adb.Run(command.TrimEnd());
            var output = (result.Output + result.Error).Trim();
            if (result.ExitCode != 0 || output.Contains("Error", StringComparison.Ordinal))
                throw new CliException("am start failed: " + output);

            Console.WriteLine($"Started {component}" + (extras.Count > 0 ? " with " + string.Join(" ", extras.Select(e => $"{e.Key}={e.Value}")) : ""));
            if (extras.ContainsKey("perfkit.quit"))
                Console.WriteLine($"The app quits when the run ends; then: perfkit pull --package {package}");

            if (args.Flag("close-ads"))
            {
                double? watchFor = null;
                if (extras.TryGetValue("perfkit.duration", out var d))
                    watchFor = double.Parse(d, System.Globalization.CultureInfo.InvariantCulture) + 60;
                var adOptions = AdsCommand.ReadOptions(args);
                adOptions.StopWhenAppExits = true;
                AdsCommand.Watch(adb, package, adOptions, watchFor, args.Option("log"), true, !args.Flag("no-uiautomator"));
            }
            return ExitCodes.Ok;
        }

        public static Dictionary<string, string> BuildExtras(CliArgs args)
        {
            var extras = new Dictionary<string, string>(StringComparer.Ordinal);
            if (args.Option("scenario") is { } scenario)
                extras["perfkit.scenario"] = scenario;
            if (args.Option("duration") is { } duration)
            {
                if (!double.TryParse(duration, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) || seconds <= 0)
                    throw new CliException($"--duration '{duration}' must be a positive number of seconds.");
                extras["perfkit.duration"] = duration;
            }
            if (args.Flag("start"))
                extras["perfkit.start"] = "true";
            if (args.Option("label") is { } label)
                extras["perfkit.label"] = label;
            if (args.Option("overlay") is { } overlay)
            {
                if (overlay is not ("true" or "false" or "1" or "0"))
                    throw new CliException("--overlay takes true or false.");
                extras["perfkit.overlay"] = overlay is "true" or "1" ? "true" : "false";
            }
            if (args.Flag("remote"))
                extras["perfkit.remote"] = "true";
            if (args.Flag("quit"))
                extras["perfkit.quit"] = "true";
            return extras;
        }

        public static string ResolveActivity(Adb adb, string package)
        {
            var result = adb.Run($"shell cmd package resolve-activity --brief {package}");
            var component = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .LastOrDefault(l => l.Contains('/'));
            return component ?? throw new CliException(
                $"Could not resolve the launcher activity of {package} (is it installed?). Pass --activity <name>.");
        }

        /// <summary>adb shell joins its arguments into one device shell command line, so values are single-quoted.</summary>
        public static string ShellQuote(string value) => "'" + value.Replace("'", "'\\''") + "'";
    }
}

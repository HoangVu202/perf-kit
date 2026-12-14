using Bravestars.Perf;
using PerfKit.Cli;
using PerfKit.Cli.Commands;

// Exit codes: 0 = ok / budget passed, 1 = budget failed, 2 = usage or runtime error.
Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    var cli = CliArgs.Parse(args);
    switch (cli.Command)
    {
        case "pull": return PullCommand.Run(cli);
        case "list": return ListCommand.Run(cli);
        case "analyze": return AnalyzeCommand.Run(cli);
        case "report": return ReportCommand.Run(cli);
        case "validate": return ValidateCommand.Run(cli);
        case "snapshot": return SnapshotCommand.Run(cli);
        case "launch": return LaunchCommand.Run(cli);
        case "remote": return RemoteCommand.Run(cli);
        case "ads": return AdsCommand.Run(cli);
        case "max-test-mode": return MaxTestModeCommand.Run(cli);
        case "gpubusy": return GpuBusyCommand.Run(cli);
        case "version":
        case "--version":
            Console.WriteLine($"perfkit {PerfKitVersion.Value} (artifact schema {ArtifactSchema.SchemaVersion})");
            return ExitCodes.Ok;
        case null:
        case "help":
        case "--help":
        case "-h":
            Console.WriteLine(Usage.Text);
            return cli.Command == null ? ExitCodes.Error : ExitCodes.Ok;
        default:
            Console.Error.WriteLine($"Unknown command '{cli.Command}'.");
            Console.WriteLine(Usage.Text);
            return ExitCodes.Error;
    }
}
catch (CliException e)
{
    Console.Error.WriteLine("error: " + e.Message);
    return ExitCodes.Error;
}
catch (Exception e)
{
    Console.Error.WriteLine("error: " + e);
    return ExitCodes.Error;
}

namespace PerfKit.Cli
{
    public static class ExitCodes
    {
        public const int Ok = 0;
        public const int BudgetFailed = 1;
        public const int Error = 2;
    }

    public static class Usage
    {
        public const string Text = """
            perfkit — pull, analyze and report PerfKit sessions

            Usage:
              perfkit pull    --package <id> [--out <dir>] [--serial <s>] [--adb <path>] [--folder PerfKit] [--force]
              perfkit list    [<dir>]
              perfkit analyze <session|dir> [--budget <file>] [--gpubusy <csv>] [--quiet]
              perfkit report  <session|dir> [--budget <file>] [--gpubusy <csv>] [--compare <session>] [--chart-events "id,id.*"] [--report-config <file>] [--repo <path>]
              perfkit validate <session|file>
              perfkit snapshot <session|.snap> [--unity <path>] [--reader <SnapshotReader~ path>]
              perfkit launch  --package <id> [--remote] [--scenario <id>] [--duration <s>] [--start] [--label <text>] [--overlay true|false] [--quit]
                              [--activity <name>] [--no-restart] [--serial <s>] [--adb <path>] [--close-ads]
              perfkit remote  <request...> [--port 7710] [--local] [--serial <s>] [--adb <path>]
              perfkit ads     --package <id> [--duration <s>] [--log <file>] [--dry-run] [--back-after 40] [--give-up-after 150]
                              [--min-wait 3] [--no-mark] [--no-uiautomator] [--allow-ad-clicks] [--serial <s>] [--adb <path>]
              perfkit max-test-mode --package <id> [--off] [--no-restart] [--dump-dir <dir>] [--serial <s>] [--adb <path>]
              perfkit gpubusy [--out gpubusy.csv] [--duration <s>] [--interval-ms 1000] [--serial <s>] [--adb <path>]
              perfkit version

            <session> is a folder containing meta.json. When a parent folder is given, the newest session below it is used.
            --out defaults to ./perf-data.

            analyze writes analysis.json and digest.md next to the session and sets "analyzed" in its meta.json.
              gpubusy.csv in the session folder (or --gpubusy <csv>) adds Adreno GPU busy % per second and per step.
            report runs analyze (if needed) and writes report.html.
              Events drawn as markers on the time charts: --chart-events, else --report-config, else perfkit.report.json next to
              the budget / in the current folder / in Assets/PerfKit/, else mark, scene.loaded, level.started, level.finished.
              File: { "chartEvents": ["level.started", "level.*", "mark"] } — "x.*" matches every id starting with "x.".
            snapshot exports each stale .snap of a session to <name>.memory.json by running Unity in batchmode (SnapshotReader~;
              the first run imports the project and takes minutes).
            launch restarts the app with PerfKit intent extras (e.g. --scenario level_soak --duration 600 --quit).
            remote sends one request to the in-app server (on by default; launch --remote forces it on): ping, status, list, start [label],
              stop, scenario <id> [seconds], stop_scenario, run <command> [key=value ...], mark <label>, snapshot,
              screenshot, overlay on|off, quit. --local skips adb forward (Editor / standalone).
            ads watches the device and closes full-screen ads of any SDK: the X/close/skip control (uiautomator), then BACK, then
              taps in the top corners; brings the app back if an ad opened the store. Logs ads_*.jsonl and marks the PerfKit session.
              --allow-ad-clicks also presses an ad's install/play button when it has no X (some playables only show the X after a
              store visit). That is a click: test ads only (max-test-mode), never live ads.
              launch --close-ads runs it right after starting the app (until the app exits, or --duration + 60 s).
            gpubusy samples Adreno GPU busy % (/sys/class/kgsl/kgsl-3d0/gpubusy, read through adb: the app cannot) and appends
              "unix_ms,busy_pct" lines (host UTC time). Run it while a session records, until Ctrl+C or --duration (0 = until Ctrl+C),
              then copy the CSV into the session folder as gpubusy.csv (or pass --gpubusy to analyze / report).
            max-test-mode turns AppLovin MAX test mode on (--off: off) for this device with the Mediation Debugger switch, restarts the
              app and checks the switch again. Needs a PerfKit build with remote control; any game using MAX.

            Exit codes: 0 ok / budget passed, 1 budget failed, 2 error.
            """;
    }

    /// <summary>Minimal parser: first token = command, "--name value" options, "--flag" switches, rest positional.</summary>
    public sealed class CliArgs
    {
        static readonly HashSet<string> Switches = new(StringComparer.Ordinal) { "force", "quiet", "start", "quit", "local", "no-restart", "remote", "close-ads", "dry-run", "no-mark", "no-uiautomator", "off", "allow-ad-clicks" };

        readonly Dictionary<string, string> options = new(StringComparer.Ordinal);
        readonly HashSet<string> flags = new(StringComparer.Ordinal);

        public string? Command { get; private set; }
        public List<string> Positional { get; } = new();

        public static CliArgs Parse(string[] argv)
        {
            var result = new CliArgs();
            for (var i = 0; i < argv.Length; i++)
            {
                var token = argv[i];
                if (token.StartsWith("--", StringComparison.Ordinal) && token.Length > 2 && result.Command != null)
                {
                    var name = token[2..];
                    var eq = name.IndexOf('=');
                    if (eq >= 0)
                        result.options[name[..eq]] = name[(eq + 1)..];
                    else if (Switches.Contains(name) || i + 1 >= argv.Length || argv[i + 1].StartsWith("--", StringComparison.Ordinal))
                        result.flags.Add(name);
                    else
                        result.options[name] = argv[++i];
                }
                else if (result.Command == null)
                {
                    result.Command = token;
                }
                else
                {
                    result.Positional.Add(token);
                }
            }
            return result;
        }

        /// <summary>An option given without a value ("--budget" last, or followed by another option) is an error, not "absent".</summary>
        public string? Option(string name)
        {
            if (options.TryGetValue(name, out var v))
                return v;
            if (flags.Contains(name))
                throw new CliException($"--{name} needs a value.");
            return null;
        }

        public string RequireOption(string name) =>
            Option(name) ?? throw new CliException($"--{name} is required.");

        public bool Flag(string name) => flags.Contains(name);

        public string? PositionalOrNull(int index) => index < Positional.Count ? Positional[index] : null;
    }
}

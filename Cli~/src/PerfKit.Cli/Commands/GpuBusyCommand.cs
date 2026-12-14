using PerfKit.Cli.Device;
using System.Diagnostics;
using System.Globalization;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// "perfkit gpubusy": samples how busy the Adreno GPU is (/sys/class/kgsl/kgsl-3d0/gpubusy, readable by adb shell
    /// but not by the app) and appends <c>unix_ms,busy_pct</c> lines to a CSV. unix_ms is the host UTC time when the read
    /// returned; analyze places it on the session clock with meta.json startTimeUtc. One short "adb shell cat" per
    /// sample: nothing runs on the device between samples, and a dropped adb connection only loses that sample.
    /// </summary>
    public static class GpuBusyCommand
    {
        const string Node = HostStatsProbe.GpuBusyNode;
        const int PrintEvery = 10;
        const int MaxConsecutiveFailures = 5;

        public static int Run(CliArgs args)
        {
            var outPath = Path.GetFullPath(args.Option("out") ?? GpuBusySample.FileName);
            var duration = ParseDouble(args.Option("duration"), "duration", 0);
            var intervalMs = (int)ParseDouble(args.Option("interval-ms"), "interval-ms", 1000);
            if (duration < 0 || intervalMs < 100)
                throw new CliException("--duration must be ≥ 0 and --interval-ms ≥ 100.");
            var adb = new Adb(args.Option("adb"), args.Option("serial"));

            // Fail early with a clear message on a non-Adreno device or a missing node.
            var first = adb.Run($"shell cat {Node}");
            if (first.ExitCode != 0 || !GpuBusySample.IsKgslLine(first.Output))
                throw new CliException($"Cannot read {Node} (Adreno / kgsl only): {(first.Error + first.Output).Trim()}");

            var stop = new CancellationTokenSource();
            ConsoleCancelEventHandler onCancel = (_, e) =>
            {
                e.Cancel = true; // let the loop flush and close the file
                stop.Cancel();
            };
            Console.CancelKeyPress += onCancel;

            var newFile = !File.Exists(outPath) || new FileInfo(outPath).Length == 0;
            Directory.CreateDirectory(Path.GetDirectoryName(outPath)!);
            var written = 0;
            var skipped = 0;
            double sum = 0;
            try
            {
                using var writer = new StreamWriter(outPath, append: true, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
                if (newFile)
                    writer.WriteLine(GpuBusySample.Header);
                Console.Error.WriteLine($"gpubusy → {outPath} every {intervalMs} ms " +
                                        (duration > 0 ? $"for {duration.ToString("0.#", CultureInfo.InvariantCulture)} s" : "until Ctrl+C"));

                var clock = Stopwatch.StartNew();
                var failures = 0;
                for (var n = 0; !stop.IsCancellationRequested; n++)
                {
                    if (duration > 0 && clock.Elapsed.TotalSeconds >= duration)
                        break;

                    var result = adb.Run($"shell cat {Node}");
                    var unixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    var pct = result.ExitCode == 0 ? GpuBusySample.Parse(result.Output) : null;
                    if (pct != null)
                    {
                        failures = 0;
                        writer.WriteLine(unixMs.ToString(CultureInfo.InvariantCulture) + "," + pct.Value.ToString("0.0#", CultureInfo.InvariantCulture));
                        written++;
                        sum += pct.Value;
                        if (written % PrintEvery == 0)
                            Console.WriteLine($"{written} samples · last {pct.Value:0.0}% · avg {sum / written:0.0}%");
                    }
                    else if (result.ExitCode != 0 && ++failures >= MaxConsecutiveFailures)
                    {
                        Console.Error.WriteLine($"adb failed {failures} times in a row, stopping: {result.Error.Trim()}");
                        break;
                    }
                    else
                    {
                        skipped++; // total == 0 (GPU window empty) or a transient adb error
                    }

                    // fixed schedule, so slow adb calls do not drift the rate
                    var next = (n + 1) * (long)intervalMs;
                    var wait = next - clock.ElapsedMilliseconds;
                    if (wait > 0)
                        stop.Token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(wait));
                }
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }

            Console.WriteLine($"{written} samples written to {outPath}" + (written > 0 ? $" (avg {sum / written:0.0}%)" : "") +
                              (skipped > 0 ? $", {skipped} skipped" : ""));
            if (written == 0 && skipped > 0)
                Console.Error.WriteLine("Every read was \"0 0\" (no GPU window): is the screen off or the device asleep?");
            return ExitCodes.Ok;
        }

        static double ParseDouble(string? text, string name, double fallback)
        {
            if (text == null)
                return fallback;
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                ? v
                : throw new CliException($"--{name} must be a number.");
        }
    }
}

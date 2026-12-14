using System.Globalization;
using System.Text.RegularExpressions;
using Bravestars.Perf;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Device
{
    /// <summary>Aggregate jiffies of the first <c>/proc/stat</c> line; <see cref="Idle"/> already includes iowait.</summary>
    public readonly record struct CpuJiffies(long Total, long Idle);

    /// <summary>One parsed probe: raw CPU jiffies (a % needs the previous read), GPU busy %, GPU clock.</summary>
    public sealed record HostStatsRead(CpuJiffies? Cpu, double? GpuBusyPct, bool GpuBusyReadable, int? GpuMhz, bool Complete);

    /// <summary>
    /// Pure parsing behind host-side sampling. One <c>adb shell</c> call reads /proc/stat, the Adreno gpubusy node and the
    /// GPU clock together; each section is preceded by a marker line, so a missing file (silenced with 2>/dev/null) leaves
    /// its section empty instead of shifting another value into its place. Also the cheap alive.flag check that tells
    /// whether the PerfKit game is measuring.
    /// </summary>
    public static class HostStatsProbe
    {
        public const string GpuBusyNode = "/sys/class/kgsl/kgsl-3d0/gpubusy";
        public const string GpuClkNode = "/sys/class/kgsl/kgsl-3d0/gpuclk";
        public const string DevfreqNode = "/sys/class/kgsl/kgsl-3d0/devfreq/cur_freq";

        const string CpuMark = "@@pk_cpu";
        const string GpuBusyMark = "@@pk_gpubusy";
        const string ClockMark = "@@pk_gpuclk";
        const string EndMark = "@@pk_end";
        const string AliveOkMark = "@@pk_ok";

        static readonly Regex PackageId = new("^[A-Za-z0-9._]+$", RegexOptions.CultureInvariant);
        static readonly Regex FolderName = new("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);

        /// <summary>Device-side script: no double quotes (survives Windows argument quoting), every read silenced on error.</summary>
        public static readonly string SampleScript =
            $"echo {CpuMark}; head -n 1 /proc/stat 2>/dev/null; " +
            $"echo {GpuBusyMark}; cat {GpuBusyNode} 2>/dev/null; " +
            $"echo {ClockMark}; cat {GpuClkNode} 2>/dev/null || cat {DevfreqNode} 2>/dev/null; " +
            $"echo {EndMark}";

        public static IReadOnlyList<string> SampleArgs() => new[] { "shell", SampleScript };

        /// <summary>
        /// Lists alive.flag of any app's PerfKit root on external storage, plus the internal (run-as) one of
        /// <paramref name="package"/> when given. The trailing marker tells "no flag" apart from "adb failed".
        /// Package and folder only reach the script when they are plain identifiers.
        /// </summary>
        public static IReadOnlyList<string> AliveArgs(string? package, string folder = ArtifactSchema.DefaultRootFolder)
        {
            if (!FolderName.IsMatch(folder)) folder = ArtifactSchema.DefaultRootFolder;
            var script = $"ls /sdcard/Android/data/*/files/{folder}/{ArtifactSchema.AliveFlagFile} 2>/dev/null; ";
            var pkg = package?.Trim();
            if (!string.IsNullOrEmpty(pkg) && PackageId.IsMatch(pkg))
                script += $"run-as {pkg} ls files/{folder}/{ArtifactSchema.AliveFlagFile} 2>/dev/null; ";
            script += $"echo {AliveOkMark}";
            return new[] { "shell", script };
        }

        /// <summary>Null when the device did not run the alive script (adb error); otherwise whether a flag exists.</summary>
        public static bool? ParseAlive(string output)
        {
            var ok = false;
            var alive = false;
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                if (line == AliveOkMark) ok = true;
                else if (line.EndsWith("/" + ArtifactSchema.AliveFlagFile, StringComparison.Ordinal) && !line.Contains('*'))
                    alive = true;
            }
            return ok ? alive : null;
        }

        /// <summary>
        /// First /proc/stat line ("cpu  user nice system idle iowait irq softirq steal guest guest_nice"). Total sums
        /// user..steal (guest time is already counted in user/nice); idle = idle + iowait. Null for anything else.
        /// </summary>
        public static CpuJiffies? ParseProcStatCpu(string line)
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 5 || parts[0] != "cpu")
                return null;
            var values = new List<long>();
            foreach (var p in parts.Skip(1).Take(8))
            {
                if (!long.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < 0)
                    return null;
                values.Add(v);
            }
            var idle = values[3] + (values.Count > 4 ? values[4] : 0);
            return new CpuJiffies(values.Sum(), idle);
        }

        /// <summary>
        /// Total CPU % (0–100) between two reads: 100·Δbusy/Δtotal with busy = total − idle − iowait. Null when the counters
        /// did not advance or went backwards (device rebooted).
        /// </summary>
        public static double? CpuPercent(CpuJiffies previous, CpuJiffies current)
        {
            var dTotal = current.Total - previous.Total;
            var dIdle = current.Idle - previous.Idle;
            if (dTotal <= 0 || dIdle < 0 || dIdle > dTotal)
                return null;
            return Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100);
        }

        /// <summary>GPU clock text in Hz → MHz. A value that already looks like MHz (≤ 10000) is kept; "0" (clock gated) is 0.</summary>
        public static int? ParseClockMhz(string text)
        {
            var token = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
            if (token == null || !long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) || v < 0)
                return null;
            if (v >= 1_000_000) return (int)Math.Round(v / 1_000_000.0);
            if (v <= 10_000) return (int)v;
            return null; // 10 kHz .. 1 MHz: neither Hz nor MHz of a real GPU
        }

        /// <summary>Splits the combined probe output by marker. A missing or unreadable file leaves its value null.</summary>
        public static HostStatsRead ParseSample(string output)
        {
            var sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            List<string>? current = null;
            var complete = false;
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                switch (line)
                {
                    case CpuMark:
                    case GpuBusyMark:
                    case ClockMark:
                        current = sections[line] = new List<string>();
                        continue;
                    case EndMark:
                        complete = true;
                        current = null;
                        continue;
                }
                if (line.Length > 0) current?.Add(line);
            }

            CpuJiffies? cpu = null;
            if (sections.TryGetValue(CpuMark, out var cpuLines))
                cpu = cpuLines.Select(ParseProcStatCpu).FirstOrDefault(c => c != null);

            double? busy = null;
            var readable = false;
            if (sections.TryGetValue(GpuBusyMark, out var gpuLines) && gpuLines.Count > 0)
            {
                readable = GpuBusySample.IsKgslLine(gpuLines[0]);
                busy = readable ? GpuBusySample.Parse(gpuLines[0]) : null;
            }

            int? mhz = null;
            if (sections.TryGetValue(ClockMark, out var clockLines) && clockLines.Count > 0)
                mhz = ParseClockMhz(clockLines[0]);

            return new HostStatsRead(cpu, busy, readable, mhz, complete);
        }

        /// <summary>
        /// A stable id of the phone (ro.serialno), so its USB and WiFi connections share one rolling log. Falls back to the
        /// adb serial. Always a plain folder name.
        /// </summary>
        public static string ResolveDeviceKey(IAdbRunner adb)
        {
            try
            {
                var r = adb.Run(new[] { "shell", "getprop", "ro.serialno" });
                var value = r.Output.Trim();
                if (r.ExitCode == 0 && value.Length > 0 && value != "unknown" && !value.Contains('\n'))
                    return ArtifactSchema.SanitizeFolderName(value);
            }
            catch (Exception)
            {
                // fall back to the adb serial
            }
            return ArtifactSchema.SanitizeFolderName(adb.Serial ?? "unknown");
        }
    }
}

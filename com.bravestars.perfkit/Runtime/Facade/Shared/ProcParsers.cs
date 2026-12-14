// Shared between the Unity package and the perfkit CLI (linked as source). No UnityEngine usage allowed here.
#nullable disable
using System;
using System.Globalization;

namespace Bravestars.Perf
{
    /// <summary>Parsers for the Linux /proc text the system monitor reads on Android.</summary>
    public static class ProcParsers
    {
        /// <summary>
        /// utime + stime (clock ticks) from /proc/self/stat. The command name in field 2 may contain spaces and
        /// parentheses, so fields are counted from the last ')': utime and stime are fields 14 and 15.
        /// </summary>
        public static bool TryParseSelfStatTicks(string text, out long ticks)
        {
            ticks = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            var close = text.LastIndexOf(')');
            if (close < 0)
                return false;
            var f = text.Substring(close + 1).Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            // f[0] is field 3 (state)
            if (f.Length < 13
                || !long.TryParse(f[11], NumberStyles.Integer, CultureInfo.InvariantCulture, out var utime)
                || !long.TryParse(f[12], NumberStyles.Integer, CultureInfo.InvariantCulture, out var stime))
                return false;
            ticks = utime + stime;
            return true;
        }

        /// <summary>
        /// /proc/self/task/&lt;tid&gt;/schedstat: "run_ns wait_ns timeslices" — time the thread ran on a core and time it was
        /// runnable but waiting for one (both nanoseconds since the thread started). Sleeping time is in neither.
        /// </summary>
        public static bool TryParseSchedStat(string text, out long runNs, out long runqueueNs)
        {
            runNs = runqueueNs = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            var f = text.Split(new[] { ' ', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            return f.Length >= 2
                   && long.TryParse(f[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out runNs)
                   && long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out runqueueNs)
                   && runNs >= 0 && runqueueNs >= 0;
        }

        /// <summary>Busy and total jiffies from the aggregate "cpu" line of /proc/stat (busy = total − idle − iowait).</summary>
        public static bool TryParseProcStat(string text, out long busy, out long total)
        {
            busy = total = 0;
            if (string.IsNullOrEmpty(text))
                return false;
            var end = text.IndexOf('\n');
            var line = end < 0 ? text : text.Substring(0, end);
            var f = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 5 || f[0] != "cpu")
                return false;
            long idle = 0;
            for (var i = 1; i < f.Length && i <= 8; i++) // user nice system idle iowait irq softirq steal
            {
                if (!long.TryParse(f[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v))
                    return false;
                total += v;
                if (i == 4 || i == 5)
                    idle += v;
            }
            busy = total - idle;
            return total > 0;
        }

        /// <summary>The kB value of "Key:  1234 kB" lines (/proc/meminfo, /proc/self/status, smaps_rollup); -1 when absent.</summary>
        public static long KbField(string text, string key)
        {
            if (string.IsNullOrEmpty(text))
                return -1;
            var at = 0;
            while (true)
            {
                var i = text.IndexOf(key, at, StringComparison.Ordinal);
                if (i < 0)
                    return -1;
                // must start a line and be followed by ':'
                var lineStart = i == 0 || text[i - 1] == '\n';
                var colon = i + key.Length;
                if (lineStart && colon < text.Length && text[colon] == ':')
                {
                    var p = colon + 1;
                    while (p < text.Length && (text[p] == ' ' || text[p] == '\t'))
                        p++;
                    var s = p;
                    while (p < text.Length && char.IsDigit(text[p]))
                        p++;
                    return p > s && long.TryParse(text.Substring(s, p - s), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : -1;
                }
                at = i + key.Length;
            }
        }

        /// <summary>Normalized CPU % (0–100 of every core) for <paramref name="ticks"/> clock ticks over <paramref name="seconds"/>.</summary>
        public static double CpuPercent(long ticks, double seconds, int cores, int ticksPerSecond = 100)
        {
            if (seconds <= 0 || cores <= 0 || ticks < 0)
                return double.NaN;
            return 100.0 * ticks / ticksPerSecond / (seconds * cores);
        }
    }
}

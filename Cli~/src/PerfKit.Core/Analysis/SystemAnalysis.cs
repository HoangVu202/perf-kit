using System.Globalization;
using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Analysis
{
    public static partial class Analyzer
    {
        /// <summary>A raw BatteryManager current whose median magnitude is below this is taken as mA, not µA.</summary>
        internal const double MilliampThreshold = 20000;

        /// <summary>A gap longer than this between two on-battery samples is not integrated into the energy.</summary>
        const double MaxEnergyGapSeconds = 5;

        static void FillSystem(SessionData d, AnalysisResult r)
        {
            var events = d.Events
                .Where(e => e["id"]?.ToString() == BuiltinEventIds.SystemSampled && Num(e["t"]) != null)
                .OrderBy(e => Num(e["t"])!.Value)
                .ToList();
            var host = AlignHost(d, r);
            if (events.Count == 0 && host.Count == 0)
                return;

            var s = new SystemStats { Samples = events.Count, Host = host };
            var raw = events.Select(e => Num(e["current_ua"])).Where(v => v is not null and not 0).Select(v => Math.Abs(v!.Value)).OrderBy(v => v).ToList();
            var milliamps = raw.Count > 0 && Percentile(raw, 0.5) < MilliampThreshold;
            if (raw.Count > 0)
                s.CurrentUnit = milliamps ? "mA" : "µA";
            // The spec says positive = into the battery; vendors differ, so the sign while on battery decides.
            var onBattery = events.Where(e => Num(e["plugged"]) == 0 && Num(e["current_ua"]) is not null and not 0)
                .Select(e => Num(e["current_ua"])!.Value).OrderBy(v => v).ToList();
            var drawSign = onBattery.Count > 0 && Percentile(onBattery, 0.5) > 0 ? 1.0 : -1.0;

            foreach (var e in events)
            {
                var p = new SystemPoint
                {
                    Time = R(Num(e["t"])!.Value),
                    AppCpuPct = RN(Num(e["app_cpu_pct"])),
                    TotalCpuPct = RN(Num(e["total_cpu_pct"])),
                    CpuMhz = ParseMhz(e["cpu_mhz"]?.ToString()),
                    PssMB = RN(Num(e["pss_mb"])),
                    RssMB = RN(Num(e["rss_mb"])),
                    SwapMB = RN(Num(e["swap_mb"])),
                    VssMB = RN(Num(e["vss_mb"])),
                    JavaMB = RN(Num(e["java_mb"])),
                    NativeMB = RN(Num(e["native_mb"])),
                    GraphicsMB = RN(Num(e["graphics_mb"])),
                    CodeMB = RN(Num(e["code_mb"])),
                    StackMB = RN(Num(e["stack_mb"])),
                    OtherMB = RN(Num(e["other_mb"])),
                    SystemMB = RN(Num(e["system_mb"])),
                    BatteryPct = RN(Num(e["battery_pct"])),
                };
                if (Num(e["mem_total_mb"]) is > 0 and var total && Num(e["mem_avail_mb"]) is { } avail)
                    p.RamUsedPct = R(100 * (total - avail) / total);
                if (Num(e["plugged"]) is { } plugged)
                    p.Charging = plugged != 0;
                if (Num(e["voltage_mv"]) is > 0 and var mv)
                    p.VoltageV = R(mv / 1000);
                if (Num(e["current_ua"]) is { } ua and not 0)
                {
                    p.CurrentMA = R(drawSign * ua / (milliamps ? 1 : 1000));
                    if (p.Charging == false && p.VoltageV != null && p.CurrentMA > 0)
                        p.PowerMW = R(p.CurrentMA.Value * p.VoltageV.Value);
                }
                s.Points.Add(p);
            }

            s.Cores = events.Select(e => Num(e["cores"])).FirstOrDefault(v => v != null) is { } c ? (int)c : null;
            (s.AppCpuAvg, s.AppCpuP95, s.AppCpuMax) = Summary(s.Points.Select(p => p.AppCpuPct));
            if (s.Points.Any(p => p.TotalCpuPct != null))
            {
                (s.TotalCpuAvg, s.TotalCpuP95, s.TotalCpuMax) = Summary(s.Points.Select(p => p.TotalCpuPct));
                s.TotalCpuSource = "device";
            }
            else if (host.Any(h => h.TotalCpuPct != null))
            {
                (s.TotalCpuAvg, s.TotalCpuP95, s.TotalCpuMax) = Summary(host.Select(h => h.TotalCpuPct));
                s.TotalCpuSource = "adb";
            }
            (s.GpuMhzAvg, _, s.GpuMhzMax) = Summary(host.Select(h => h.GpuMhz));

            var pss = s.Points.Where(p => p.PssMB != null).ToList();
            if (pss.Count > 0)
            {
                s.PssAvgMB = R(pss.Average(p => p.PssMB!.Value));
                s.PssPeakMB = pss.Max(p => p.PssMB);
                s.PssStartMB = pss[0].PssMB;
                s.PssEndMB = pss[^1].PssMB;
            }
            s.RssPeakMB = s.Points.Max(p => p.RssMB);
            s.SwapPeakMB = s.Points.Max(p => p.SwapMB);
            s.RamUsedPeakPct = s.Points.Max(p => p.RamUsedPct);
            s.MemTotalMB = events.Select(e => Num(e["mem_total_mb"])).LastOrDefault(v => v != null);

            (s.PowerAvgMW, s.PowerP95MW, s.PowerMaxMW) = Summary(s.Points.Select(p => p.PowerMW));
            var battery = s.Points.Where(p => p.PowerMW != null).ToList();
            if (battery.Count > 0)
            {
                s.CurrentAvgMA = R(battery.Average(p => p.CurrentMA!.Value));
                s.VoltageAvgV = R(battery.Average(p => p.VoltageV!.Value));
            }
            double energy = 0, onBatterySeconds = 0, chargingSeconds = 0;
            for (var i = 0; i + 1 < s.Points.Count; i++)
            {
                var a = s.Points[i];
                var gap = s.Points[i + 1].Time - a.Time;
                if (gap <= 0 || gap > MaxEnergyGapSeconds)
                    continue;
                if (a.Charging == true)
                    chargingSeconds += gap;
                else if (a.PowerMW != null)
                {
                    onBatterySeconds += gap;
                    energy += a.PowerMW.Value * gap / 3600;
                }
            }
            if (battery.Count > 0)
            {
                s.EnergyMWh = R(energy);
                s.BatterySeconds = R(onBatterySeconds);
            }
            if (s.Points.Any(p => p.Charging != null))
                s.ChargingSeconds = R(chargingSeconds);
            s.BatteryStartPct = s.Points.FirstOrDefault(p => p.BatteryPct != null)?.BatteryPct;
            s.BatteryEndPct = s.Points.LastOrDefault(p => p.BatteryPct != null)?.BatteryPct;
            r.System = s;

            foreach (var step in r.Steps)
            {
                if (step.StartTime is not { } a || step.EndTime is not { } b)
                    continue;
                var inside = s.Points.Where(p => p.Time >= a && p.Time < b).ToList();
                step.AppCpuPct = Avg(inside.Select(p => p.AppCpuPct));
                step.PssPeakMB = inside.Max(p => p.PssMB);
                step.PowerMW = Avg(inside.Select(p => p.PowerMW));
            }
        }

        /// <summary>host_stats.csv on the session clock, like gpubusy.csv (see <see cref="AlignGpuBusy"/>).</summary>
        static List<HostPoint> AlignHost(SessionData d, AnalysisResult r)
        {
            var list = new List<HostPoint>();
            if (d.HostStats == null || !DateTime.TryParse(r.Session.StartTimeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                return list;
            var startMs = new DateTimeOffset(start, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var end = r.Session.DurationSeconds > 0 ? r.Session.DurationSeconds
                : d.Frames is { Count: > 0 } f ? f.Column("t")[^1] : double.PositiveInfinity;
            foreach (var h in d.HostStats)
            {
                var t = (h.UnixMs - startMs) / 1000.0 - GpuBusyLagSeconds;
                if (t >= 0 && t <= end)
                    list.Add(new HostPoint(R(t), RN(h.TotalCpuPct), RN(h.GpuBusyPct), RN(h.GpuMhz)));
            }
            list.Sort((a, b) => a.Time.CompareTo(b.Time));
            return list;
        }

        static int?[]? ParseMhz(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            var parts = text.Split(',');
            var mhz = parts.Select(p => int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : (int?)null).ToArray();
            return mhz.Any(v => v != null) ? mhz : null;
        }

        static (double? Avg, double? P95, double? Max) Summary(IEnumerable<double?> values)
        {
            var v = values.Where(x => x != null).Select(x => x!.Value).OrderBy(x => x).ToList();
            if (v.Count == 0)
                return (null, null, null);
            return (R(v.Average()), R(Percentile(v, 0.95)), R(v[^1]));
        }

        static double? Avg(IEnumerable<double?> values)
        {
            var v = values.Where(x => x != null).Select(x => x!.Value).ToList();
            return v.Count > 0 ? R(v.Average()) : null;
        }
    }
}

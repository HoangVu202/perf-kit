using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using Bravestars.Perf;

namespace PerfKit.Cli.Compare
{
    public enum Change { Better, Worse, Same, Unknown }

    /// <summary><see cref="Change"/> is <see cref="Change.Same"/> when |Δ| is under <see cref="SessionComparer.SameThresholdPct"/> % of Before.</summary>
    public sealed record MetricDelta(string Name, double? Before, double? After, bool HigherIsBetter, Change Change);

    /// <summary>One step group, or one manual-mark segment, with its metric deltas.</summary>
    public sealed record SegmentDelta(string Name, IReadOnlyList<MetricDelta> Metrics);

    public sealed record ComparisonResult(
        ComparabilityResult Comparability,
        IReadOnlyList<MetricDelta> Overall,
        IReadOnlyList<SegmentDelta> Steps,
        IReadOnlyList<SegmentDelta> MarkSegments,
        IReadOnlyList<MetricDelta> Loops);

    /// <summary>Structured before/after comparison shared by report.html and the desktop app.</summary>
    public static class SessionComparer
    {
        public const double SameThresholdPct = 3;

        public static ComparisonResult Compare(AnalysisResult baseline, FrameTable? baselineFrames,
            AnalysisResult current, FrameTable? currentFrames)
        {
            var comparability = Comparability.Check(baseline, current);
            return new ComparisonResult(comparability, Overall(baseline, current), Steps(baseline, current),
                comparability.IsManual ? MarkSegments(baseline, baselineFrames, current, currentFrames) : Array.Empty<SegmentDelta>(),
                Loops(baseline, current));
        }

        static MetricDelta Delta(string name, double? before, double? after, bool higherIsBetter)
        {
            var change = Change.Unknown;
            if (before.HasValue && after.HasValue)
            {
                var d = after.Value - before.Value;
                var pct = before.Value != 0 ? Math.Abs(d) / Math.Abs(before.Value) * 100 : (d == 0 ? 0 : double.PositiveInfinity);
                change = pct < SameThresholdPct ? Change.Same : (d > 0) == higherIsBetter ? Change.Better : Change.Worse;
            }
            return new MetricDelta(name, before, after, higherIsBetter, change);
        }

        // Same rows, names, order and inclusion conditions as the table report.html always had.
        static IReadOnlyList<MetricDelta> Overall(AnalysisResult b, AnalysisResult r)
        {
            var rows = new List<MetricDelta>
            {
                Delta("FPS trung bình", b.Frames.AvgFps, r.Frames.AvgFps, true),
                Delta("Frame time p50 (ms)", b.Frames.P50Ms, r.Frames.P50Ms, false),
                Delta("Frame time p95 (ms)", b.Frames.P95Ms, r.Frames.P95Ms, false),
                Delta("Frame time p99 (ms)", b.Frames.P99Ms, r.Frames.P99Ms, false),
                Delta("Jank / 10 phút", b.Frames.JanksPer10Min, r.Frames.JanksPer10Min, false),
                Delta("BigJank / 10 phút", b.Frames.BigJanksPer10Min, r.Frames.BigJanksPer10Min, false),
                Delta("Stutter (%)", b.Frames.StutterPercent, r.Frames.StutterPercent, false),
                Delta("Hitch / phút", b.Frames.HitchesPerMinute, r.Frames.HitchesPerMinute, false),
            };
            if (b.Gpu != null || r.Gpu != null)
            {
                rows.Add(Delta("GPU median (ms)", b.Gpu?.P50Ms, r.Gpu?.P50Ms, false));
                rows.Add(Delta("GPU p95 (ms)", b.Gpu?.P95Ms, r.Gpu?.P95Ms, false));
                rows.Add(Delta("Frame GPU vượt ngân sách (%)", b.Gpu?.OverBudgetPercent, r.Gpu?.OverBudgetPercent, false));
            }
            if (b.GpuBusy?.Avg != null || r.GpuBusy?.Avg != null)
                rows.Add(Delta("GPU bận TB (%)", b.GpuBusy?.Avg, r.GpuBusy?.Avg, false));
            rows.Add(Delta("GC / phút", b.Gc.CollectionsPerMinute, r.Gc.CollectionsPerMinute, false));
            rows.Add(Delta("Alloc KB/frame", b.Gc.AllocAvgKBPerFrame, r.Gc.AllocAvgKBPerFrame, false));
            rows.Add(Delta("Managed heap đỉnh (MB)", b.Memory.ManagedHeapPeakMB, r.Memory.ManagedHeapPeakMB, false));
            rows.Add(Delta("System used đỉnh (MB)", b.Memory.SystemUsedPeakMB, r.Memory.SystemUsedPeakMB, false));
            rows.Add(Delta("Nhiệt độ pin đỉnh (°C)", b.Thermal?.BatteryMaxC, r.Thermal?.BatteryMaxC, false));
            rows.Add(Delta("Thời gian hạ xung (s)", b.Thermal?.SecondsThrottled, r.Thermal?.SecondsThrottled, false));
            if (b.System != null || r.System != null)
            {
                rows.Add(Delta("App CPU TB (%)", b.System?.AppCpuAvg, r.System?.AppCpuAvg, false));
                if (b.System?.TotalCpuAvg != null || r.System?.TotalCpuAvg != null)
                    rows.Add(Delta("Total CPU TB (%)", b.System?.TotalCpuAvg, r.System?.TotalCpuAvg, false));
                rows.Add(Delta("PSS đỉnh (MB)", b.System?.PssPeakMB, r.System?.PssPeakMB, false));
                if (b.System?.PowerAvgMW != null || r.System?.PowerAvgMW != null)
                    rows.Add(Delta("Công suất TB (mW)", b.System?.PowerAvgMW, r.System?.PowerAvgMW, false));
            }
            return rows;
        }

        static IReadOnlyList<SegmentDelta> Steps(AnalysisResult b, AnalysisResult r)
        {
            var result = new List<SegmentDelta>();
            foreach (var after in r.StepGroups)
            {
                var before = b.StepGroups.FirstOrDefault(g => g.Name == after.Name);
                if (before == null || result.Any(s => s.Name == after.Name))
                    continue;
                result.Add(new SegmentDelta(after.Name, new[]
                {
                    Delta("AvgFps", before.AvgFps, after.AvgFps, true),
                    Delta("WorstP95Ms", before.WorstP95Ms, after.WorstP95Ms, false),
                    Delta("WorstMaxMs", before.WorstMaxMs, after.WorstMaxMs, false),
                    Delta("Janks", before.Janks, after.Janks, false),
                    Delta("BigJanks", before.BigJanks, after.BigJanks, false),
                    Delta("StutterPercent", before.StutterPercent, after.StutterPercent, false),
                    Delta("Hitches", before.Hitches, after.Hitches, false),
                    Delta("GcAllocKBPerFrame", before.GcAllocKBPerFrame, after.GcAllocKBPerFrame, false),
                    Delta("MedianDurationSeconds", before.MedianDurationSeconds, after.MedianDurationSeconds, false),
                }));
            }
            return result;
        }

        static IReadOnlyList<MetricDelta> Loops(AnalysisResult b, AnalysisResult r)
        {
            if (b.Loops == null || r.Loops == null)
                return Array.Empty<MetricDelta>();
            return new[]
            {
                Delta("MemoryGrowthMBPer10Loops", b.Loops.MemoryGrowthMBPer10Loops, r.Loops.MemoryGrowthMBPer10Loops, false),
                Delta("ManagedGrowthMBPer10Loops", b.Loops.ManagedGrowthMBPer10Loops, r.Loops.ManagedGrowthMBPer10Loops, false),
            };
        }

        // ---- manual mark segments -------------------------------------------------------------------------------

        sealed record Segment(string Label, int Occurrence, double Start, double End);

        /// <summary>One segment per mark: from the mark to the next mark on the same side (the last one runs to the end).</summary>
        static List<Segment> Segments(AnalysisResult a)
        {
            var marks = a.Events.Marks.OrderBy(m => m.Time).ToList();
            var seen = new Dictionary<string, int>();
            var list = new List<Segment>();
            for (var i = 0; i < marks.Count; i++)
            {
                seen[marks[i].Label] = seen.TryGetValue(marks[i].Label, out var n) ? n + 1 : 1;
                list.Add(new Segment(marks[i].Label, seen[marks[i].Label], marks[i].Time,
                    i + 1 < marks.Count ? marks[i + 1].Time : double.PositiveInfinity));
            }
            return list;
        }

        static IReadOnlyList<SegmentDelta> MarkSegments(AnalysisResult b, FrameTable? bf, AnalysisResult r, FrameTable? rf)
        {
            if (bf == null || rf == null)
                return Array.Empty<SegmentDelta>();
            var before = Segments(b);
            var after = Segments(r);
            var repeated = after.Concat(before).Where(s => s.Occurrence > 1).Select(s => s.Label).ToHashSet();
            var result = new List<SegmentDelta>();
            foreach (var a in after)
            {
                var bs = before.FirstOrDefault(s => s.Label == a.Label && s.Occurrence == a.Occurrence);
                if (bs == null)
                    continue;
                var x = Stats(bf, bs.Start, bs.End);
                var y = Stats(rf, a.Start, a.End);
                result.Add(new SegmentDelta(repeated.Contains(a.Label) ? $"{a.Label} #{a.Occurrence}" : a.Label, new[]
                {
                    Delta("AvgFps", x.AvgFps, y.AvgFps, true),
                    Delta("P95Ms", x.P95Ms, y.P95Ms, false),
                    Delta("Janks", x.Janks, y.Janks, false),
                    Delta("StutterPercent", x.Stutter, y.Stutter, false),
                    Delta("Hitches", x.Hitches, y.Hitches, false),
                }));
            }
            return result;
        }

        /// <summary>Same frame rule as the analyzer: excluded frames and missing dt are dropped; frames with start &lt; t ≤ end count.</summary>
        static (double? AvgFps, double? P95Ms, double? Hitches, double? Janks, double? Stutter) Stats(FrameTable f, double start, double end)
        {
            var t = f.Column("t");
            var dt = f.Column("dt_ms");
            var included = new List<double>();
            var hitches = 0;
            for (var i = 0; i < f.Count; i++)
            {
                if (!(t[i] > start && t[i] <= end) || (f.Flags[i] & FrameFlagBits.ExcludedMask) != 0 || double.IsNaN(dt[i]))
                    continue;
                included.Add(dt[i]);
                if ((f.Flags[i] & FrameFlagBits.Hitch) != 0)
                    hitches++;
            }
            if (included.Count == 0)
                return (null, null, null, null, null);
            var sum = included.Sum();
            included.Sort();
            var jank = JankDetector.Sum(t, dt, f.Flags, JankDetector.Classify(dt, f.Flags), start, end);
            return (Analyzer.R(1000.0 * included.Count / sum), Analyzer.R(Analyzer.Percentile(included, 0.95)), hitches,
                jank.Janks, jank.StutterPercent is { } st ? Analyzer.R(st) : null);
        }
    }
}

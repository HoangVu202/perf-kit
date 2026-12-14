using Bravestars.Perf;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Analysis
{
    public static partial class Analyzer
    {
        /// <summary>A window with fewer frames than this (loading, paused) is not used for the split.</summary>
        const int MinThreadWindowFrames = 5;

        /// <summary>
        /// Splits the render thread's "driver executes draw calls" time (Camera.Render) into work and waiting, once per
        /// system.sampled window. On OpenGL ES the driver waits for the GPU (full command queue, buffers still in use)
        /// inside the draw calls, so the marker holds both. The thread's own CPU time (schedstat) tells them apart:
        /// sleeping = wall − ran − waited for a core; minus the sleeps that have their own marker (waiting for the main
        /// thread, present) leaves the sleep inside the driver, capped at the marker time.
        /// </summary>
        static void FillThreadTime(SessionData d, AnalysisResult r)
        {
            var f = d.Frames;
            if (f == null || f.Count == 0)
                return;
            string Col(string id) => RenderBreakdown.All.First(i => i.Id == id).Column;
            if (!f.Has(Col("rt_draw")))
                return;
            var events = d.Events
                .Where(e => e["id"]?.ToString() == BuiltinEventIds.SystemSampled && Num(e["t"]) != null && Num(e["rt_run_ms"]) != null)
                .OrderBy(e => Num(e["t"])!.Value)
                .ToList();
            if (events.Count == 0)
                return;

            var t = f.Column("t");
            var draw = f.Column(Col("rt_draw"));
            var present = f.Column(Col("rt_gpu"));
            var idle = f.Column(Col("rt_idle"));
            double V(double[] c, int i) => double.IsNaN(c[i]) || c[i] < 0 ? 0 : c[i];

            var s = new ThreadTimeStats();
            double totalFrames = 0, sumDraw = 0, sumWait = 0, sumRtRun = 0, sumRtRunq = 0, sumRtSleep = 0;
            double mainFrames = 0, sumMainRun = 0, sumMainRunq = 0;
            var waits = new List<double>();
            var byTime = r.Timeline.ToDictionary(p => p.Time);
            double? previousT = null;
            var start = 0;
            foreach (var e in events)
            {
                var end = Num(e["t"])!.Value;
                var windowMs = Num(e["thread_window_ms"]) ?? (previousT is { } p ? (end - p) * 1000 : double.NaN);
                previousT = end;
                if (double.IsNaN(windowMs) || windowMs <= 0)
                    continue;
                var from = end - windowMs / 1000;
                while (start < f.Count && t[start] < from)
                    start++;
                int n = 0;
                double wDraw = 0, wKnownSleep = 0;
                for (var i = start; i < f.Count && t[i] <= end; i++)
                {
                    if (double.IsNaN(t[i]))
                        continue;
                    n++;
                    wDraw += V(draw, i);
                    wKnownSleep += V(present, i) + V(idle, i);
                }
                if (n < MinThreadWindowFrames)
                    continue;

                var run = Num(e["rt_run_ms"])!.Value;
                var runq = Num(e["rt_runq_ms"]) ?? 0;
                var sleep = Math.Max(0, windowMs - run - runq);
                var wait = Math.Clamp(sleep - wKnownSleep, 0, wDraw);
                s.Windows++;
                totalFrames += n;
                sumDraw += wDraw;
                sumWait += wait;
                sumRtRun += run;
                sumRtRunq += runq;
                sumRtSleep += sleep;
                waits.Add(wait / n);
                if (Num(e["main_run_ms"]) is { } mainRun)
                {
                    mainFrames += n;
                    sumMainRun += mainRun;
                    sumMainRunq += Num(e["main_runq_ms"]) ?? 0;
                }

                var second = Math.Floor(end - windowMs / 2000);
                if (byTime.TryGetValue(second, out var point))
                {
                    point.DriverWorkMs = R((wDraw - wait) / n);
                    point.DriverWaitMs = R(wait / n);
                }
            }
            if (s.Windows == 0)
                return;

            waits.Sort();
            s.DriverMs = R(sumDraw / totalFrames);
            s.DriverWaitMs = R(sumWait / totalFrames);
            s.DriverWorkMs = R((sumDraw - sumWait) / totalFrames);
            s.DriverWaitP95Ms = R(Percentile(waits, 0.95));
            s.DriverWaitPercent = sumDraw > 0 ? R(100 * sumWait / sumDraw) : 0;
            s.RenderRunMs = R(sumRtRun / totalFrames);
            s.RenderRunqueueMs = R(sumRtRunq / totalFrames);
            s.RenderSleepMs = R(sumRtSleep / totalFrames);
            if (mainFrames > 0)
            {
                s.MainRunMs = R(sumMainRun / mainFrames);
                s.MainRunqueueMs = R(sumMainRunq / mainFrames);
            }
            r.ThreadTime = s;
        }
    }
}

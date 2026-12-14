using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Bravestars.Perf;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Analysis
{
    /// <summary>
    /// Deterministic analysis of one session: same input, same output. Recomputes everything from frames.csv
    /// (exact percentiles) rather than trusting the on-device summary.
    /// </summary>
    public static partial class Analyzer
    {
        const double Mb = 1024.0 * 1024.0;
        const int TopHitchCount = 10;
        /// <summary>FrameTimingManager reports a frame's GPU time a few frames later, in a later frames.csv row.</summary>
        const int GpuLagFrames = 4;
        /// <summary>A hitch is GPU-bound when the GPU alone took this share of the frame.</summary>
        const double GpuBoundShare = 0.75;
        /// <summary>
        /// kgsl gpubusy reports the last closed window (≥ 1 s, swapped about once per second), so a value read at host time
        /// T describes roughly [T − 1.5, T − 0.5]: it is placed at its centre, T − 1 s.
        /// </summary>
        public const double GpuBusyLagSeconds = 1.0;

        public static AnalysisResult Analyze(SessionData data, Budget? budget, DateTime? now = null)
        {
            var r = new AnalysisResult
            {
                SchemaVersion = ArtifactSchema.SchemaVersion,
                AnalyzerVersion = PerfKitVersion.Value,
                AnalyzedAtUtc = now ?? DateTime.UtcNow,
            };
            r.Warnings.AddRange(data.LoadWarnings);
            if (data.Meta["warnings"] is JsonArray metaWarnings)
                r.Warnings.AddRange(metaWarnings.Select(w => w?.ToString()).Where(w => !string.IsNullOrEmpty(w))!);

            FillSession(data, r);
            FillEvents(data, r);
            byte[]? janks = null;
            if (data.Frames != null && data.Frames.Count > 0)
            {
                CorrectRenderCategory(data, r);
                janks = JankDetector.Classify(data.Frames.Column("dt_ms"), data.Frames.Flags);
                FillFrames(data.Frames, r, janks);
                FillMemoryAndGc(data.Frames, r);
                FillRender(data.Frames, r);
                FillTimeline(data.Frames, r, janks);
                FillCpu(data.Frames, r);
                FillRenderCpu(data.Frames, r);
            }
            FillThermal(data, r);
            FillTopHitches(data, r);
            if (data.Frames != null && r.Cpu != null)
                FillHitchCpu(data.Frames, r);
            if (data.Frames != null && data.Frames.Count > 0)
                FillGpu(data.Frames, r);
            FillSteps(data, r);
            if (data.Frames != null && data.Frames.Count > 0)
            {
                FillStepCounters(data.Frames, r);
                FillStepJank(data.Frames, r, janks!);
            }
            FillGpuBusy(data, r);
            FillSystem(data, r);
            FillThreadTime(data, r);
            FillStepGroups(r);
            FillGpuSweep(r);
            FillLoops(data, r);
            FillDiagnostics(data, r);
            FillUnavailable(data, r);
            AddBuildWarnings(r);

            if (budget != null)
            {
                r.Budget = budget.Evaluate(r);
                r.Session.DeviceTier = r.Budget.Tier;
                r.Verdict = r.Budget.Failed > 0 ? Verdicts.Fail : Verdicts.Pass;
            }

            Issues.Fill(r);
            return r;
        }

        static void FillSession(SessionData d, AnalysisResult r)
        {
            r.Session = new SessionSection
            {
                Directory = d.Directory,
                GameId = d.MetaString("gameId"),
                Version = d.MetaString("version"),
                SessionId = d.MetaString("sessionId"),
                Label = d.MetaString("label"),
                ScenarioId = d.MetaString("scenarioId"),
                ScenarioResult = d.MetaString("scenarioResult"),
                ScenarioReason = d.MetaString("scenarioReason"),
                StartTimeUtc = d.MetaString("startTimeUtc"),
                DurationSeconds = d.Meta["durationSeconds"] is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : 0,
                IsDevelopmentBuild = d.MetaBool("isDevelopmentBuild"),
                IsEditor = d.MetaBool("isEditor"),
                Platform = d.MetaString("platform"),
                ScriptingBackend = d.MetaString("scriptingBackend"),
                DeviceModel = d.DeviceString("model"),
                Chipset = d.DeviceString("chipset") ?? d.DeviceString("processor"),
                Gpu = d.DeviceString("gpu"),
                SystemMemoryMB = d.DeviceNumber("systemMemoryMB"),
                ApiLevel = d.DeviceNumber("apiLevel"),
                RefreshRateHz = d.DeviceNumber("refreshRateHz"),
                TargetFrameRate = d.DeviceNumber("targetFrameRate") is { } tfr ? (int)tfr : null,
            };
        }

        static void FillFrames(FrameTable f, AnalysisResult r, byte[] janks)
        {
            var dt = f.Column("dt_ms");
            var included = new List<double>(f.Count);
            var s = r.Frames;
            s.Total = f.Count;

            for (var i = 0; i < f.Count; i++)
            {
                var flags = f.Flags[i];
                if ((flags & FrameFlagBits.ExcludedMask) != 0)
                {
                    if ((flags & FrameFlagBits.ToolFreeze) != 0) s.ExcludedToolFreeze++;
                    else if ((flags & FrameFlagBits.Warmup) != 0) s.ExcludedWarmup++;
                    else if ((flags & FrameFlagBits.Paused) != 0) s.ExcludedPaused++;
                    else if ((flags & FrameFlagBits.Profiling) != 0) s.ExcludedProfiling++;
                    else s.ExcludedFirst++;
                    continue;
                }
                if (double.IsNaN(dt[i]))
                    continue;

                included.Add(dt[i]);
                if ((flags & FrameFlagBits.Hitch) != 0) s.Hitches++;
                if (dt[i] > 33.4) s.Over33Ms++;
                if (dt[i] > 50) s.Over50Ms++;
                if (dt[i] > 100) s.Over100Ms++;
            }

            s.Included = included.Count;
            if (included.Count == 0)
                return;

            var sum = included.Sum();
            included.Sort();
            s.MeanMs = R(sum / included.Count);
            s.AvgFps = R(1000.0 * included.Count / sum);
            s.MinMs = R(included[0]);
            s.MaxMs = R(included[^1]);
            s.P50Ms = R(Percentile(included, 0.50));
            s.P90Ms = R(Percentile(included, 0.90));
            s.P95Ms = R(Percentile(included, 0.95));
            s.P99Ms = R(Percentile(included, 0.99));

            var minutes = sum / 60000.0;
            s.HitchesPerMinute = minutes > 0 ? R(s.Hitches / minutes) : null;
            var jank = JankDetector.Sum(f.Column("t"), dt, f.Flags, janks);
            s.Janks = jank.Janks;
            s.BigJanks = jank.BigJanks;
            s.JanksPer10Min = RN(jank.Per10Min(jank.Janks));
            s.BigJanksPer10Min = RN(jank.Per10Min(jank.BigJanks));
            s.StutterPercent = RN(jank.StutterPercent);
            s.MainThreadP95Ms = IncludedPercentile(f, "main_ms", 0.95);
            s.RenderThreadP95Ms = IncludedPercentile(f, "render_ms", 0.95);
        }

        static void FillMemoryAndGc(FrameTable f, AnalysisResult r)
        {
            var m = r.Memory;
            (m.ManagedHeapStartMB, m.ManagedHeapEndMB, m.ManagedHeapPeakMB) = StartEndPeak(f.Column("managed_heap_bytes"));
            (m.SystemUsedStartMB, m.SystemUsedEndMB, m.SystemUsedPeakMB) = StartEndPeak(f.Column("system_used_bytes"));
            m.ManagedHeapGrowthMB = m.ManagedHeapEndMB - m.ManagedHeapStartMB;
            m.SystemUsedGrowthMB = m.SystemUsedEndMB - m.SystemUsedStartMB;
            m.TotalReservedPeakMB = StartEndPeak(f.Column("total_reserved_bytes")).peak;
            m.GfxUsedPeakMB = StartEndPeak(f.Column("gfx_used_bytes")).peak;
            if (m.ManagedHeapGrowthMB.HasValue) m.ManagedHeapGrowthMB = R(m.ManagedHeapGrowthMB.Value);
            if (m.SystemUsedGrowthMB.HasValue) m.SystemUsedGrowthMB = R(m.SystemUsedGrowthMB.Value);

            var g = r.Gc;
            var counts = f.Column("gc_count").Where(v => !double.IsNaN(v)).ToArray();
            if (counts.Length > 0)
            {
                g.Collections = (int)(counts[^1] - counts[0]);
                var minutes = DurationMinutes(f);
                g.CollectionsPerMinute = minutes > 0 ? R(g.Collections.Value / minutes) : null;
            }

            var alloc = f.Column("gc_alloc_bytes");
            var allocValues = alloc.Where((v, i) => !double.IsNaN(v) && (f.Flags[i] & FrameFlagBits.ExcludedMask) == 0).ToArray();
            if (allocValues.Length > 0)
            {
                g.AllocTotalMB = R(allocValues.Sum() / Mb);
                g.AllocAvgKBPerFrame = R(allocValues.Average() / 1024.0);
                g.AllocMaxKBInFrame = R(allocValues.Max() / 1024.0);
            }
        }

        static void FillRender(FrameTable f, AnalysisResult r)
        {
            if (!f.Has("draw_calls") && !f.Has("triangles") && !f.Has("batches"))
                return;

            r.Render = new RenderStats
            {
                DrawCallsAvg = Avg(f.Column("draw_calls")),
                DrawCallsMax = Max(f.Column("draw_calls")),
                BatchesAvg = Avg(f.Column("batches")),
                SetPassCallsAvg = Avg(f.Column("setpass_calls")),
                TrianglesAvg = Avg(f.Column("triangles")),
                TrianglesMax = Max(f.Column("triangles")),
                VerticesAvg = Avg(f.Column("vertices")),
                DrawCalls = Summary(f, "draw_calls"),
                Batches = Summary(f, "batches"),
                SetPassCalls = Summary(f, "setpass_calls"),
                Triangles = Summary(f, "triangles"),
                Vertices = Summary(f, "vertices"),
            };
        }

        /// <summary>One point per second of session time.</summary>
        static void FillTimeline(FrameTable f, AnalysisResult r, byte[] janks)
        {
            var t = f.Column("t");
            var dt = f.Column("dt_ms");
            var managed = f.Column("managed_heap_bytes");
            var system = f.Column("system_used_bytes");
            var reserved = f.Has("total_reserved_bytes") ? f.Column("total_reserved_bytes") : null;
            var gcReserved = f.Has("gc_reserved_bytes") ? f.Column("gc_reserved_bytes") : null;
            var gfx = f.Has("gfx_used_bytes") ? f.Column("gfx_used_bytes") : null;
            var alloc = f.Column("gc_alloc_bytes");
            var draws = f.Has("draw_calls") ? f.Column("draw_calls") : null;
            var batches = f.Has("batches") ? f.Column("batches") : null;
            var tris = f.Has("triangles") ? f.Column("triangles") : null;

            var i = 0;
            while (i < f.Count)
            {
                var bucket = Math.Floor(t[i]);
                double sumDt = 0, maxDt = 0, allocSum = 0, allocMax = 0;
                int n = 0, hitches = 0, allocN = 0, jankN = 0, bigN = 0;
                double jankMs = 0;
                var hasAlloc = false;
                double drawSum = 0, batchSum = 0, triSum = 0;
                int drawN = 0, batchN = 0, triN = 0;
                double managedLast = double.NaN, systemLast = double.NaN;
                double reservedLast = double.NaN, gcReservedLast = double.NaN, gfxLast = double.NaN;
                for (; i < f.Count && Math.Floor(t[i]) == bucket; i++)
                {
                    if (managed[i] > 0) managedLast = managed[i];
                    if (system[i] > 0) systemLast = system[i];
                    if (reserved != null && reserved[i] > 0) reservedLast = reserved[i];
                    if (gcReserved != null && gcReserved[i] > 0) gcReservedLast = gcReserved[i];
                    if (gfx != null && gfx[i] >= 0 && !double.IsNaN(gfx[i])) gfxLast = gfx[i];
                    if ((f.Flags[i] & FrameFlagBits.ExcludedMask) != 0 || double.IsNaN(dt[i]))
                        continue;
                    sumDt += dt[i];
                    maxDt = Math.Max(maxDt, dt[i]);
                    n++;
                    if ((f.Flags[i] & FrameFlagBits.Hitch) != 0) hitches++;
                    if (janks[i] != JankDetector.None) { jankN++; jankMs += dt[i]; if (janks[i] == JankDetector.BigJank) bigN++; }
                    if (!double.IsNaN(alloc[i])) { allocSum += alloc[i]; allocMax = Math.Max(allocMax, alloc[i]); allocN++; hasAlloc = true; }
                    if (draws != null && !double.IsNaN(draws[i])) { drawSum += draws[i]; drawN++; }
                    if (batches != null && !double.IsNaN(batches[i])) { batchSum += batches[i]; batchN++; }
                    if (tris != null && !double.IsNaN(tris[i])) { triSum += tris[i]; triN++; }
                }

                r.Timeline.Add(new TimelinePoint
                {
                    Time = bucket,
                    Fps = sumDt > 0 ? R(1000.0 * n / sumDt) : null,
                    MaxMs = n > 0 ? R(maxDt) : null,
                    Hitches = hitches,
                    Janks = jankN,
                    BigJanks = bigN,
                    JankMs = R(jankMs),
                    FrameMs = R(sumDt),
                    StutterPercent = sumDt > 0 ? R(100 * jankMs / sumDt) : null,
                    ManagedHeapMB = double.IsNaN(managedLast) ? null : R(managedLast / Mb),
                    SystemUsedMB = double.IsNaN(systemLast) ? null : R(systemLast / Mb),
                    TotalReservedMB = double.IsNaN(reservedLast) ? null : R(reservedLast / Mb),
                    GcReservedMB = double.IsNaN(gcReservedLast) ? null : R(gcReservedLast / Mb),
                    GfxUsedMB = double.IsNaN(gfxLast) ? null : R(gfxLast / Mb),
                    GcAllocKB = hasAlloc ? R(allocSum / 1024.0) : null,
                    GcAllocKBPerFrame = hasAlloc ? R(allocSum / allocN / 1024.0) : null,
                    GcAllocMaxKB = hasAlloc ? R(allocMax / 1024.0) : null,
                    DrawCalls = drawN > 0 ? R(drawSum / drawN) : null,
                    Batches = batchN > 0 ? R(batchSum / batchN) : null,
                    Triangles = triN > 0 ? R(triSum / triN) : null,
                });
            }
        }

        /// <summary>PowerManager.THERMAL_STATUS_MODERATE: from here on the device throttles.</summary>
        public const int ThermalThrottledStatus = 2;
        public static readonly string[] ThermalStatusNames = { "none", "light", "moderate", "severe", "critical", "emergency", "shutdown" };

        public static string ThermalStatusName(int? status) =>
            status is >= 0 and < 7 ? ThermalStatusNames[status.Value] : "—";

        static void FillThermal(SessionData d, AnalysisResult r)
        {
            var points = d.Events
                .Where(e => e["id"]?.ToString() == BuiltinEventIds.ThermalSampled && Num(e["t"]) != null)
                .Select(e => new ThermalPoint(R(Num(e["t"])!.Value), RN(Num(e["battery_c"])), Num(e["status"]) is { } s ? (int)s : null, RN(Num(e["headroom"]))))
                .OrderBy(p => p.Time)
                .ToList();
            if (points.Count == 0)
                return;

            var battery = points.Where(p => p.BatteryC != null).ToList();
            var statuses = points.Where(p => p.Status != null).ToList();
            var t = new ThermalStats { Samples = points.Count, Points = points };
            if (battery.Count > 0)
            {
                t.BatteryStartC = battery[0].BatteryC;
                t.BatteryEndC = battery[^1].BatteryC;
                t.BatteryMaxC = battery.Max(p => p.BatteryC);
                t.BatteryRiseC = R(t.BatteryEndC!.Value - t.BatteryStartC!.Value);
                if (battery.Count >= 3 && battery[^1].Time - battery[0].Time >= 60)
                    t.BatteryRiseCPer10Min = R(Slope(battery.Select(p => (p.Time, p.BatteryC!.Value)).ToList()) * 600);
            }
            if (statuses.Count > 0)
            {
                t.MaxStatus = statuses.Max(p => p.Status);
                t.MaxStatusName = ThermalStatusName(t.MaxStatus);
                // each sample stands for the time until the next one
                double throttled = 0;
                for (var i = 0; i < statuses.Count; i++)
                {
                    if (statuses[i].Status < ThermalThrottledStatus)
                        continue;
                    t.FirstThrottledAt ??= statuses[i].Time;
                    var next = i + 1 < statuses.Count ? statuses[i + 1].Time : statuses[i].Time;
                    throttled += next - statuses[i].Time;
                }
                t.SecondsThrottled = R(throttled);
            }
            if (points.Any(p => p.Headroom != null))
                t.HeadroomMax = points.Max(p => p.Headroom);
            r.Thermal = t;
        }

        const int OtherCpu = -1;
        public const string OtherCpuId = "other";

        /// <summary>Stacking order: work categories, then "other" (main thread minus every category), then waiting.</summary>
        static List<int> CpuOrder(FrameTable f, out double[]?[] columns)
        {
            var all = CpuCategories.All;
            columns = all.Select(c => f.Has(c.Column) ? f.Column(c.Column) : null).ToArray();
            var cols = columns;
            var present = Enumerable.Range(0, all.Length).Where(c => cols[c] != null && cols[c]!.Any(v => !double.IsNaN(v))).ToList();
            if (present.Count == 0 || !f.Has("main_ms"))
                return new List<int>();
            var order = present.Where(c => c != CpuCategories.Gc && c != CpuCategories.Wait && c != CpuCategories.Editor).ToList();
            order.Add(OtherCpu);
            if (present.Contains(CpuCategories.Wait))
                order.Add(CpuCategories.Wait);
            // only Editor sessions have it; skipped when every frame is 0 so players do not show an empty band
            if (present.Contains(CpuCategories.Editor) && cols[CpuCategories.Editor]!.Any(v => v > 0))
                order.Add(CpuCategories.Editor);
            return order;
        }

        /// <summary>Ms of category <paramref name="c"/> in frame <paramref name="i"/>; NaN when the frame has no main-thread time.</summary>
        static double CpuValue(int c, int i, double[] main, double[]?[] columns, List<int> order)
        {
            if (double.IsNaN(main[i]) || main[i] <= 0)
                return double.NaN;
            if (c != OtherCpu)
                return columns[c] is { } col && !double.IsNaN(col[i]) ? col[i] : 0;
            var sum = 0.0;
            foreach (var k in order)
            {
                if (k != OtherCpu && columns[k] is { } col && !double.IsNaN(col[i]))
                    sum += col[i];
            }
            return Math.Max(0, main[i] - sum);
        }

        /// <summary>
        /// Sessions recorded before meta.cpuCategoriesMainThreadOnly summed the CPU category markers over every thread, so
        /// "rendering" also held Camera.Render of the render thread. When the render breakdown recorded that part
        /// (rb_rt_draw_ms), take it out frame by frame; otherwise warn that rendering is overstated.
        /// </summary>
        static void CorrectRenderCategory(SessionData data, AnalysisResult r)
        {
            if (data.MetaBool("cpuCategoriesMainThreadOnly"))
                return;
            var f = data.Frames!;
            var renderColumn = CpuCategories.All[CpuCategories.Rendering].Column;
            if (!f.Has(renderColumn))
                return;
            var rtDraw = RenderBreakdown.All.First(i => i.Id == "rt_draw").Column;
            if (!f.Has(rtDraw))
            {
                r.Warnings.Add("Phiên cũ: hạng mục Rendering cộng cả Camera.Render của render thread (không có cột " + rtDraw +
                               " để trừ), nên Rendering bị tính cao và \"Khác (engine)\" bị tính thấp.");
                return;
            }
            var render = f.Column(renderColumn);
            var draw = f.Column(rtDraw);
            for (var i = 0; i < render.Length; i++)
            {
                if (!double.IsNaN(render[i]) && !double.IsNaN(draw[i]))
                    render[i] = Math.Max(0, render[i] - draw[i]);
            }
            r.Warnings.Add("Phiên cũ: đã trừ Camera.Render của render thread (" + rtDraw + ") khỏi hạng mục Rendering của main thread.");
        }

        static void FillCpu(FrameTable f, AnalysisResult r)
        {
            var order = CpuOrder(f, out var columns);
            if (order.Count == 0)
                return;
            var main = f.Column("main_ms");
            var included = Enumerable.Range(0, f.Count)
                .Where(i => (f.Flags[i] & FrameFlagBits.ExcludedMask) == 0 && !double.IsNaN(main[i]) && main[i] > 0).ToList();
            if (included.Count == 0)
                return;

            var mainAvg = included.Average(i => main[i]);
            CpuCategoryStats Stats(int c)
            {
                var values = included.Select(i => CpuValue(c, i, main, columns, order)).ToList();
                values.Sort();
                var avg = values.Average();
                return new CpuCategoryStats
                {
                    Id = c == OtherCpu ? OtherCpuId : CpuCategories.All[c].Id,
                    Label = c == OtherCpu ? "Khác (engine, chưa phân loại)" : CpuCategories.All[c].Label,
                    AvgMs = R(avg),
                    P95Ms = R(Percentile(values, 0.95)),
                    MaxMs = R(values[^1]),
                    SharePercent = R(100 * avg / mainAvg),
                };
            }

            r.Cpu = new CpuBreakdown
            {
                MainThreadAvgMs = R(mainAvg),
                Categories = order.Select(Stats).ToList(),
                Gc = columns[CpuCategories.Gc] is { } gc && gc.Any(v => !double.IsNaN(v)) ? Stats(CpuCategories.Gc) : null,
            };

            // per-second averages, aligned with r.Cpu.Categories
            var t = f.Column("t");
            var byTime = r.Timeline.ToDictionary(p => p.Time);
            var k = 0;
            while (k < included.Count)
            {
                var bucket = Math.Floor(t[included[k]]);
                var sums = new double[order.Count];
                var n = 0;
                for (; k < included.Count && Math.Floor(t[included[k]]) == bucket; k++, n++)
                {
                    for (var c = 0; c < order.Count; c++)
                        sums[c] += CpuValue(order[c], included[k], main, columns, order);
                }
                if (byTime.TryGetValue(bucket, out var point))
                    point.CpuMs = sums.Select(s => (double?)R(s / n)).ToArray();
            }
        }

        public const string RenderOtherId = "render_other";

        /// <summary>RenderBreakdown items: averages over the frames used for statistics, and per-second stacks.</summary>
        static void FillRenderCpu(FrameTable f, AnalysisResult r)
        {
            var items = RenderBreakdown.All;
            var columns = items.Select(it => f.Has(it.Column) ? f.Column(it.Column) : null).ToArray();
            if (columns.All(c => c == null))
                return;
            var included = Enumerable.Range(0, f.Count).Where(i => (f.Flags[i] & FrameFlagBits.ExcludedMask) == 0).ToList();
            if (included.Count == 0)
                return;

            var main = f.Column("main_ms");
            var mainValues = included.Select(i => main[i]).Where(v => !double.IsNaN(v) && v > 0).ToList();
            var mainAvg = mainValues.Count > 0 ? mainValues.Average() : double.NaN;

            CpuCategoryStats? Stats(int k)
            {
                if (columns[k] is not { } c)
                    return null;
                var values = included.Select(i => c[i]).Where(v => !double.IsNaN(v) && v >= 0).ToList();
                if (values.Count == 0)
                    return null;
                values.Sort();
                return new CpuCategoryStats
                {
                    Id = items[k].Id,
                    Label = items[k].Label,
                    AvgMs = R(values.Average()),
                    P95Ms = R(Percentile(values, 0.95)),
                    MaxMs = R(values[^1]),
                };
            }

            var stats = Enumerable.Range(0, items.Length).Select(Stats).ToArray();
            var mainStack = Enumerable.Range(0, items.Length)
                .Where(k => stats[k] != null && items[k].Source == RenderBreakdown.Thread.Main && !items[k].Nested).ToList();
            var nested = Enumerable.Range(0, items.Length)
                .Where(k => stats[k] != null && items[k].Source == RenderBreakdown.Thread.Main && items[k].Nested).ToList();
            var renderStack = Enumerable.Range(0, items.Length)
                .Where(k => stats[k] != null && items[k].Source == RenderBreakdown.Thread.Render).ToList();
            if (mainStack.Count + renderStack.Count == 0)
                return;

            foreach (var k in mainStack.Concat(nested))
                stats[k]!.SharePercent = double.IsNaN(mainAvg) ? 0 : R(100 * stats[k]!.AvgMs / mainAvg);
            var renderSum = renderStack.Sum(k => stats[k]!.AvgMs);
            foreach (var k in renderStack)
                stats[k]!.SharePercent = renderSum > 0 ? R(100 * stats[k]!.AvgMs / renderSum) : 0;

            // The main-thread items sit inside the "render" CPU category; what is left of it (UI canvas rendering,
            // renderer updates, IMGUI, camera setup) is its own band so the stack adds up to that category.
            double[]? rest = null;
            if (mainStack.Count > 0 && f.Has(CpuCategories.All[CpuCategories.Rendering].Column))
            {
                var category = f.Column(CpuCategories.All[CpuCategories.Rendering].Column);
                rest = new double[f.Count];
                for (var i = 0; i < f.Count; i++)
                {
                    var used = mainStack.Sum(k => columns[k]![i] is var v && !double.IsNaN(v) && v > 0 ? v : 0);
                    rest[i] = double.IsNaN(category[i]) || category[i] < 0 ? double.NaN : Math.Max(0, category[i] - used);
                }
            }

            r.RenderCpu = new RenderCpuStats
            {
                MainThreadAvgMs = double.IsNaN(mainAvg) ? null : R(mainAvg),
                Main = mainStack.Select(k => stats[k]!).ToList(),
                Nested = nested.Select(k => stats[k]!).ToList(),
                RenderThread = renderStack.Select(k => stats[k]!).ToList(),
            };
            if (rest != null)
            {
                var values = included.Select(i => rest[i]).Where(v => !double.IsNaN(v)).ToList();
                if (values.Count > 0)
                {
                    values.Sort();
                    var avg = values.Average();
                    r.RenderCpu.Main.Add(new CpuCategoryStats
                    {
                        Id = RenderOtherId,
                        Label = "Khác trong Rendering (cập nhật renderer / skinned mesh, thiết lập camera)",
                        AvgMs = R(avg),
                        P95Ms = R(Percentile(values, 0.95)),
                        MaxMs = R(values[^1]),
                        SharePercent = double.IsNaN(mainAvg) ? 0 : R(100 * avg / mainAvg),
                    });
                }
                else
                {
                    rest = null;
                }
            }

            // per-second averages, aligned with the stacks
            var t = f.Column("t");
            var byTime = r.Timeline.ToDictionary(p => p.Time);
            double?[] Avg(List<int> stack, List<int> rows) => stack.Select(k =>
            {
                var v = rows.Select(i => columns[k]![i]).Where(x => !double.IsNaN(x) && x >= 0).ToList();
                return v.Count > 0 ? (double?)R(v.Average()) : null;
            }).ToArray();
            foreach (var g in included.GroupBy(i => Math.Floor(t[i])))
            {
                if (!byTime.TryGetValue(g.Key, out var point))
                    continue;
                var rows = g.ToList();
                if (mainStack.Count > 0)
                {
                    var stack = Avg(mainStack, rows);
                    if (rest != null)
                    {
                        var v = rows.Select(i => rest[i]).Where(x => !double.IsNaN(x)).ToList();
                        stack = stack.Append(v.Count > 0 ? R(v.Average()) : null).ToArray();
                    }
                    point.RenderMainMs = stack;
                }
                if (renderStack.Count > 0) point.RenderThreadMs = Avg(renderStack, rows);
            }
        }

        static void FillHitchCpu(FrameTable f, AnalysisResult r)
        {
            var order = CpuOrder(f, out var columns);
            if (order.Count == 0)
                return;
            var main = f.Column("main_ms");
            var frame = f.Column("frame");
            var index = new Dictionary<int, int>(f.Count);
            for (var i = 0; i < f.Count; i++)
            {
                if (!double.IsNaN(frame[i]))
                    index[(int)frame[i]] = i;
            }
            foreach (var h in r.TopHitches)
            {
                if (!index.TryGetValue(h.Frame, out var i))
                    continue;
                h.Cpu = order
                    .Select(c => new MarkerCost(c == OtherCpu ? OtherCpuId : CpuCategories.All[c].Id, CpuValue(c, i, main, columns, order)))
                    .Where(m => !double.IsNaN(m.Ms) && m.Ms > 0)
                    .OrderByDescending(m => m.Ms)
                    .Take(2)
                    .Select(m => m with { Ms = R(m.Ms) })
                    .ToList();
            }
        }

        /// <summary>
        /// GPU time per frame (gpu_ms, 0 or empty = not reported). Compared with the vsync budget taken from the median
        /// frame time, and matched with hitches over the next <see cref="GpuLagFrames"/> rows.
        /// </summary>
        static void FillGpu(FrameTable f, AnalysisResult r)
        {
            if (!f.Has("gpu_ms"))
                return;
            var gpu = f.Column("gpu_ms");
            var dt = f.Column("dt_ms");
            var values = new List<double>();
            for (var i = 0; i < f.Count; i++)
            {
                if ((f.Flags[i] & FrameFlagBits.ExcludedMask) == 0 && gpu[i] > 0)
                    values.Add(gpu[i]);
            }
            if (values.Count == 0)
                return;

            var budget = r.Frames.P50Ms is > 0 ? r.Frames.P50Ms.Value : 1000.0 / 60.0;
            var g = new GpuStats
            {
                Frames = values.Count,
                AvgMs = R(values.Average()),
                BudgetMs = R(budget),
                OverBudgetPercent = R(100.0 * values.Count(v => v > budget) / values.Count),
            };
            values.Sort();
            g.P50Ms = R(Percentile(values, 0.50));
            g.P95Ms = R(Percentile(values, 0.95));
            g.MaxMs = R(values[^1]);

            for (var i = 0; i < f.Count; i++)
            {
                if ((f.Flags[i] & FrameFlagBits.Hitch) == 0)
                    continue;
                var ms = GpuAfter(gpu, i);
                if (double.IsNaN(ms))
                    continue;
                g.HitchesWithGpu++;
                if (ms >= GpuBoundShare * dt[i])
                    g.HitchesGpuBound++;
            }
            r.Gpu = g;

            var frame = f.Column("frame");
            var index = new Dictionary<int, int>(f.Count);
            for (var i = 0; i < f.Count; i++)
            {
                if (!double.IsNaN(frame[i]))
                    index[(int)frame[i]] = i;
            }
            foreach (var h in r.TopHitches)
            {
                if (index.TryGetValue(h.Frame, out var i) && GpuAfter(gpu, i) is var ms && !double.IsNaN(ms))
                    h.GpuMs = R(ms);
            }
        }

        /// <summary>Largest GPU time in row <paramref name="i"/> and the next <see cref="GpuLagFrames"/> rows; NaN if none.</summary>
        static double GpuAfter(double[] gpu, int i)
        {
            var best = double.NaN;
            for (var k = i; k < gpu.Length && k <= i + GpuLagFrames; k++)
            {
                if (gpu[k] > 0 && (double.IsNaN(best) || gpu[k] > best))
                    best = gpu[k];
            }
            return best;
        }

        static void FillEvents(SessionData d, AnalysisResult r)
        {
            var e = r.Events;
            e.Total = d.Events.Count;
            foreach (var ev in d.Events)
            {
                var id = ev["id"]?.ToString() ?? "?";
                e.CountsById[id] = e.CountsById.GetValueOrDefault(id) + 1;
                var time = Num(ev["t"]) ?? 0;
                switch (id)
                {
                    case BuiltinEventIds.Mark:
                        e.Marks.Add(new TimedLabel(time, ev["label"]?.ToString() ?? ""));
                        break;
                    case BuiltinEventIds.SceneLoaded:
                        e.Scenes.Add(new TimedLabel(time, ev["scene"]?.ToString() ?? ""));
                        break;
                    case BuiltinEventIds.ToolFreeze:
                        e.ToolFreezes++;
                        e.ToolFreezeTotalMs = R(e.ToolFreezeTotalMs + (Num(ev["ms"]) ?? 0));
                        break;
                    case BuiltinEventIds.GcSpike:
                        r.Gc.SpikeEvents++;
                        break;
                    case BuiltinEventIds.GcDrip:
                        r.Gc.DripEvents++;
                        break;
                }
            }
            e.CountsById = e.CountsById.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToDictionary(kv => kv.Key, kv => kv.Value);
        }

        static void FillTopHitches(SessionData d, AnalysisResult r)
        {
            var context = d.Events
                .Where(e => e["id"]?.ToString() is { } id && id != BuiltinEventIds.HitchDetected && id != BuiltinEventIds.ToolFreeze)
                .Select(e => (time: Num(e["t"]) ?? 0, label: e["id"] + (e["label"] != null ? ":" + e["label"] : e["scene"] != null ? ":" + e["scene"] : "")))
                .ToList();

            r.TopHitches = d.Events
                .Where(e => e["id"]?.ToString() == BuiltinEventIds.HitchDetected)
                .Select(e =>
                {
                    var time = Num(e["t"]) ?? 0;
                    var info = new HitchInfo
                    {
                        Frame = (int)(Num(e["frame"]) ?? 0),
                        Time = R(time),
                        DeltaMs = R(Num(e["dt_ms"]) ?? 0),
                        MedianMs = Num(e["median_ms"]),
                        // nearest preceding non-hitch event within 2 s: usually what triggered the work
                        NearestEvent = context.Where(c => c.time <= time + 0.05 && time - c.time <= 2.0)
                            .OrderByDescending(c => c.time).Select(c => c.label).FirstOrDefault(),
                    };
                    for (var k = 1; k <= 3; k++)
                    {
                        var name = e["top" + k]?.ToString();
                        var ms = Num(e["top" + k + "_ms"]);
                        if (!string.IsNullOrEmpty(name) && ms.HasValue)
                            info.Markers.Add(new MarkerCost(name, R(ms.Value)));
                    }
                    return info;
                })
                .OrderByDescending(h => h.DeltaMs)
                .Take(TopHitchCount)
                .ToList();
        }

        static void FillSteps(SessionData d, AnalysisResult r)
        {
            if (d.Steps?["steps"] is not JsonArray steps)
                return;

            foreach (var node in steps.OfType<JsonObject>())
            {
                var frames = (int)(Num(node["frames"]) ?? 0);
                var allocAvg = Num(node["gcAllocAvgBytesPerFrame"]);
                r.Steps.Add(new StepStats
                {
                    Name = node["name"]?.ToString() ?? "",
                    Loop = (int)(Num(node["loop"]) ?? -1),
                    Failed = node["failed"]?.GetValueKind() == JsonValueKind.True,
                    FailReason = node["failReason"]?.GetValueKind() == JsonValueKind.String ? node["failReason"]!.GetValue<string>() : null,
                    DurationSeconds = R(Num(node["durationSeconds"]) ?? 0),
                    Frames = frames,
                    AvgFps = RN(Num(node["avgFps"])),
                    P95Ms = RN(Num(node["p95Ms"])),
                    P99Ms = RN(Num(node["p99Ms"])),
                    MaxMs = RN(Num(node["maxMs"])),
                    Hitches = (int)(Num(node["hitches"]) ?? 0),
                    GcAllocKBPerFrame = allocAvg.HasValue ? R(allocAvg.Value / 1024.0) : null,
                    StartTime = RN(Num(node["startTime"])),
                    EndTime = RN(Num(node["endTime"])),
                });
            }

            // The root "session" step duplicates the global stats; keep it only when it is the sole step.
            if (r.Steps.Count > 1)
                r.Steps.RemoveAll(s => s.Name == "session" && s.Loop < 0);
        }

        /// <summary>PerfDog Jank / BigJank / Stutter over each step's frames (t in (start, end]).</summary>
        static void FillStepJank(FrameTable f, AnalysisResult r, byte[] janks)
        {
            var t = f.Column("t");
            var dt = f.Column("dt_ms");
            foreach (var step in r.Steps)
            {
                if (step.StartTime is not { } start || step.EndTime is not { } end)
                    continue;
                var sum = JankDetector.Sum(t, dt, f.Flags, janks, start, end);
                step.Janks = sum.Janks;
                step.BigJanks = sum.BigJanks;
                step.StutterPercent = RN(sum.StutterPercent);
            }
        }

        /// <summary>Draw calls, SetPass calls and triangles per frame over each step's frames (t in (start, end]).</summary>
        static void FillStepCounters(FrameTable f, AnalysisResult r)
        {
            // only counters that were recorded (all 0 / -1 = counter not running, see Summary)
            var draws = r.Render?.DrawCalls != null ? f.Column("draw_calls") : null;
            var setPass = r.Render?.SetPassCalls != null ? f.Column("setpass_calls") : null;
            var tris = r.Render?.Triangles != null ? f.Column("triangles") : null;
            if (draws == null && setPass == null && tris == null)
                return;
            var t = f.Column("t");
            foreach (var step in r.Steps)
            {
                if (step.StartTime is not { } start || step.EndTime is not { } end)
                    continue;
                double ds = 0, ss = 0, ts = 0;
                int dn = 0, sn = 0, tn = 0;
                for (var i = 0; i < f.Count; i++)
                {
                    if (!(t[i] > start && t[i] <= end) || (f.Flags[i] & FrameFlagBits.ExcludedMask) != 0)
                        continue;
                    if (draws != null && draws[i] >= 0) { ds += draws[i]; dn++; }
                    if (setPass != null && setPass[i] >= 0) { ss += setPass[i]; sn++; }
                    if (tris != null && tris[i] >= 0) { ts += tris[i]; tn++; }
                }
                step.DrawCallsAvg = dn > 0 ? R(ds / dn) : null;
                step.SetPassCallsAvg = sn > 0 ? R(ss / sn) : null;
                step.TrianglesAvg = tn > 0 ? R(ts / tn) : null;
            }
        }

        /// <summary>
        /// gpubusy.csv samples on the session clock: t = (unix_ms − startTimeUtc) / 1000 − <see cref="GpuBusyLagSeconds"/>,
        /// the same clock as frames.csv t, events and step start/end (seconds since the session started). Samples with
        /// t &lt; 0 or t &gt; the session end are dropped.
        /// </summary>
        internal static List<(double Time, double Pct)> AlignGpuBusy(SessionData d, AnalysisResult r, out int dropped)
        {
            dropped = 0;
            var aligned = new List<(double, double)>();
            if (d.GpuBusy == null || !DateTime.TryParse(r.Session.StartTimeUtc, CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start))
                return aligned;
            var startMs = new DateTimeOffset(start, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var end = r.Session.DurationSeconds > 0 ? r.Session.DurationSeconds
                : d.Frames is { Count: > 0 } f ? f.Column("t")[^1] : double.PositiveInfinity;
            foreach (var s in d.GpuBusy)
            {
                var t = (s.UnixMs - startMs) / 1000.0 - GpuBusyLagSeconds;
                if (t < 0 || t > end)
                    dropped++;
                else
                    aligned.Add((t, s.BusyPct));
            }
            aligned.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            return aligned;
        }

        static void FillGpuBusy(SessionData d, AnalysisResult r)
        {
            if (d.GpuBusy == null)
                return;
            var samples = AlignGpuBusy(d, r, out var dropped);
            var stats = new GpuBusyStats { File = d.GpuBusyFile ?? GpuBusySample.FileName, Samples = samples.Count, Dropped = dropped };
            r.GpuBusy = stats;
            if (samples.Count == 0)
            {
                r.Warnings.Add($"gpubusy: {d.GpuBusy.Count} sample(s) in {Path.GetFileName(stats.File)}, none inside the session " +
                               "(recorded at another time, or the host and device clocks differ).");
                return;
            }

            var values = samples.Select(s => s.Pct).OrderBy(v => v).ToList();
            stats.Avg = R(values.Average());
            stats.P50 = R(Percentile(values, 0.50));
            stats.P95 = R(Percentile(values, 0.95));
            stats.Max = R(values[^1]);

            var byTime = r.Timeline.ToDictionary(p => p.Time);
            foreach (var g in samples.GroupBy(s => Math.Floor(s.Time)))
            {
                if (byTime.TryGetValue(g.Key, out var point))
                    point.GpuBusyPct = R(g.Average(s => s.Pct));
            }

            foreach (var step in r.Steps)
            {
                if (step.StartTime is not { } a || step.EndTime is not { } b)
                    continue;
                var inside = samples.Where(s => s.Time >= a && s.Time < b).ToList();
                step.GpuBusySamples = inside.Count;
                step.GpuBusyPct = inside.Count > 0 ? R(inside.Average(s => s.Pct)) : null;
            }
        }

        /// <summary>Weighted average of the non-null values (weight ≤ 0 counts as 1); null when none.</summary>
        static double? Weighted(IEnumerable<(double? value, double weight)> items)
        {
            double sum = 0, weights = 0;
            foreach (var (v, w) in items)
            {
                if (v == null)
                    continue;
                var k = w > 0 ? w : 1;
                sum += v.Value * k;
                weights += k;
            }
            return weights > 0 ? R(sum / weights) : null;
        }

        static void FillStepGroups(AnalysisResult r)
        {
            foreach (var group in r.Steps.GroupBy(s => s.Name))
            {
                var runs = group.ToList();
                var durations = runs.Select(s => s.DurationSeconds).OrderBy(v => v).ToList();
                var fps = runs.Where(s => s.AvgFps.HasValue).Select(s => s.AvgFps!.Value).ToList();
                var alloc = runs.Where(s => s.GcAllocKBPerFrame.HasValue).Select(s => s.GcAllocKBPerFrame!.Value).ToList();
                r.StepGroups.Add(new StepGroup
                {
                    Name = group.Key,
                    Runs = runs.Count,
                    Failed = runs.Count(s => s.Failed),
                    MedianDurationSeconds = durations.Count > 0 ? R(Percentile(durations, 0.5)) : null,
                    MaxDurationSeconds = durations.Count > 0 ? R(durations[^1]) : null,
                    AvgFps = fps.Count > 0 ? R(fps.Average()) : null,
                    WorstP95Ms = runs.Max(s => s.P95Ms),
                    WorstMaxMs = runs.Max(s => s.MaxMs),
                    Hitches = runs.Sum(s => s.Hitches),
                    Janks = runs.Sum(s => s.Janks),
                    BigJanks = runs.Sum(s => s.BigJanks),
                    StutterPercent = Weighted(runs.Select(s => (s.StutterPercent, s.DurationSeconds))),
                    GcAllocKBPerFrame = alloc.Count > 0 ? R(alloc.Average()) : null,
                    DrawCallsAvg = Weighted(runs.Select(s => (s.DrawCallsAvg, (double)s.Frames))),
                    SetPassCallsAvg = Weighted(runs.Select(s => (s.SetPassCallsAvg, (double)s.Frames))),
                    TrianglesAvg = Weighted(runs.Select(s => (s.TrianglesAvg, (double)s.Frames))),
                    GpuBusyPct = Weighted(runs.Where(s => s.GpuBusySamples > 0).Select(s => (s.GpuBusyPct, (double)s.GpuBusySamples))),
                    GpuBusySamples = runs.Sum(s => s.GpuBusySamples),
                    AppCpuPct = Weighted(runs.Select(s => (s.AppCpuPct, s.DurationSeconds))),
                    PssPeakMB = runs.Max(s => s.PssPeakMB),
                    PowerMW = Weighted(runs.Select(s => (s.PowerMW, s.DurationSeconds))),
                    FailReasons = runs.Where(s => s.FailReason != null).Select(s => s.FailReason!).Distinct().Take(3).ToList(),
                });
            }
        }

        /// <summary>
        /// Memory recorded at the end of each loop (same game state every time). The slope of a least-squares line
        /// through the successful loops estimates a leak independent of when the session was stopped.
        /// </summary>
        static void FillLoops(SessionData d, AnalysisResult r)
        {
            if (d.Steps?["loops"] is not JsonArray loops || loops.Count == 0)
                return;

            var stats = new LoopStats();
            foreach (var node in loops.OfType<JsonObject>())
            {
                stats.Points.Add(new LoopPoint
                {
                    Loop = (int)(Num(node["loop"]) ?? stats.Points.Count),
                    Time = R(Num(node["t"]) ?? 0),
                    Failed = node["failed"]?.GetValueKind() == JsonValueKind.True,
                    ManagedHeapMB = ToMb(Num(node["managedHeapBytes"])),
                    SystemUsedMB = ToMb(Num(node["systemUsedBytes"])),
                    TotalReservedMB = ToMb(Num(node["totalReservedBytes"])),
                    GfxUsedMB = ToMb(Num(node["gfxUsedBytes"])),
                });
            }
            stats.Count = stats.Points.Count;
            stats.Failed = stats.Points.Count(p => p.Failed);

            var usable = stats.Points.Where(p => !p.Failed).ToList();
            if (usable.Count >= 4)
                usable = usable.Skip(1).ToList(); // the first loop fills caches and pools
            stats.PointsUsed = usable.Count;

            (string basis, Func<LoopPoint, double?> read)[] bases =
            {
                ("systemUsed", p => p.SystemUsedMB),
                ("totalReserved", p => p.TotalReservedMB),
                ("managedHeap", p => p.ManagedHeapMB),
            };
            foreach (var (basis, read) in bases)
            {
                if (usable.Count < 3 || usable.Any(p => read(p) == null))
                    continue;
                stats.Basis = basis;
                stats.MemoryGrowthMBPer10Loops = R(Slope(usable.Select(p => ((double)p.Loop, read(p)!.Value)).ToList()) * 10);
                break;
            }
            if (usable.Count >= 3 && usable.All(p => p.ManagedHeapMB != null))
                stats.ManagedGrowthMBPer10Loops = R(Slope(usable.Select(p => ((double)p.Loop, p.ManagedHeapMB!.Value)).ToList()) * 10);

            r.Loops = stats;
        }

        static void FillDiagnostics(SessionData d, AnalysisResult r)
        {
            var diag = r.Diagnostics;

            if (d.HasErrorsFile)
            {
                var errors = new ErrorStats();
                var byHash = new Dictionary<string, ErrorEntry>(StringComparer.Ordinal);
                foreach (var line in d.Errors)
                {
                    var hash = line["hash"]?.ToString() ?? "";
                    switch (line["kind"]?.ToString())
                    {
                        case "error":
                            byHash[hash] = new ErrorEntry
                            {
                                Hash = hash,
                                Type = line["type"]?.ToString() ?? "",
                                Message = FirstLine(line["message"]?.ToString()),
                                Count = 1,
                                FirstTime = R(Num(line["t"]) ?? 0),
                                Stack = FirstLines(line["stack"]?.ToString(), 4),
                            };
                            break;
                        case "count":
                            if (byHash.TryGetValue(hash, out var entry))
                                entry.Count = (int)(Num(line["count"]) ?? entry.Count);
                            break;
                    }
                }
                errors.Distinct = byHash.Count;
                errors.Total = byHash.Values.Sum(e => e.Count);
                errors.Top = byHash.Values.OrderByDescending(e => e.Count).ThenBy(e => e.FirstTime).Take(10).ToList();
                diag.Errors = errors;
            }

            var watchdogOn = d.Meta["modules"]?["anrWatchdog"]?.GetValueKind() == JsonValueKind.True;
            if (watchdogOn || d.Watchdog.Count > 0)
            {
                var freezes = new FreezeStats();
                FreezeEntry? open = null;
                double openLongest = 0;
                foreach (var line in d.Watchdog)
                {
                    var kind = line["kind"]?.ToString();
                    var time = Num(line["t"]) ?? 0;
                    var seconds = Num(line["seconds"]) ?? 0;
                    if (kind == "freeze.detected")
                    {
                        if (open != null)
                            freezes.Items.Add(open with { Seconds = R(openLongest) });
                        open = new FreezeEntry(R(time - seconds), R(seconds), false);
                        openLongest = seconds;
                    }
                    else if (kind == "freeze.ongoing" && open != null)
                    {
                        openLongest = Math.Max(openLongest, seconds);
                    }
                    else if (kind == "freeze.ended" && open != null)
                    {
                        freezes.Items.Add(open with { Seconds = R(Math.Max(openLongest, seconds)), Ended = true });
                        open = null;
                    }
                }
                if (open != null)
                    freezes.Items.Add(open with { Seconds = R(openLongest) });

                freezes.Count = freezes.Items.Count;
                freezes.Unrecovered = freezes.Items.Count(i => !i.Ended);
                freezes.LongestSeconds = freezes.Items.Count > 0 ? freezes.Items.Max(i => i.Seconds) : null;
                diag.Freezes = freezes;
            }

            diag.SessionExit = ReadExit(d.Exit);
            diag.PreviousExit = ReadExit(d.Meta["previousExit"] as JsonObject);
            diag.Snapshots = d.Files.Where(f => f.Kind == ArtifactSchema.SnapshotsDir && f.Path.EndsWith(".snap")).Select(f => f.Path).ToList();
            diag.Screenshots = d.Files.Where(f => f.Kind == ArtifactSchema.ScreenshotsDir).Select(f => f.Path).ToList();
            diag.ProfilerCaptures = d.Files.Where(f => f.Kind == ArtifactSchema.ProfilerDir).Select(f => f.Path).ToList();
            diag.AnrTrace = d.Files.FirstOrDefault(f => f.Kind == "trace")?.Path;
        }

        static ExitInfo? ReadExit(JsonObject? o)
        {
            if (o == null)
                return null;
            var pss = Num(o["pssKB"]);
            return new ExitInfo
            {
                Source = o["source"]?.ToString(),
                Reason = o["reason"]?.ToString(),
                Description = o["description"]?.ToString(),
                TimestampUtc = o["timestampUtc"]?.ToString(),
                Abnormal = o["abnormal"]?.GetValueKind() != JsonValueKind.False,
                PssMB = pss.HasValue ? R(pss.Value / 1024.0) : null,
            };
        }

        static string FirstLine(string? text)
        {
            if (string.IsNullOrEmpty(text))
                return "";
            var newline = text.IndexOf('\n');
            return (newline >= 0 ? text[..newline] : text).Trim();
        }

        static string? FirstLines(string? text, int count)
        {
            if (string.IsNullOrEmpty(text))
                return null;
            return string.Join("\n", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Take(count));
        }

        /// <summary>Least-squares slope of y over x.</summary>
        internal static double Slope(List<(double x, double y)> points)
        {
            var n = points.Count;
            var mx = points.Average(p => p.x);
            var my = points.Average(p => p.y);
            double num = 0, den = 0;
            foreach (var (x, y) in points)
            {
                num += (x - mx) * (y - my);
                den += (x - mx) * (x - mx);
            }
            return n < 2 || den == 0 ? 0 : num / den;
        }

        static double? ToMb(double? bytes) => bytes is > 0 ? R(bytes.Value / Mb) : null; // 0 = no data (see StartEndPeak)

        static void FillUnavailable(SessionData d, AnalysisResult r)
        {
            if (d.Meta["counters"] is not JsonArray counters)
                return;
            foreach (var c in counters.OfType<JsonObject>())
            {
                if (c["bound"]?.GetValueKind() != JsonValueKind.True)
                    r.UnavailableMetrics.Add(c["metric"]?.ToString() ?? "?");
            }
        }

        static void AddBuildWarnings(AnalysisResult r)
        {
            if (r.Session.IsEditor)
                r.Warnings.Add("Measured in the Unity Editor: numbers are not representative of a device.");
            if (!r.Session.IsDevelopmentBuild && !r.Session.IsEditor)
                r.Warnings.Add("Release build: profiler counters, GC alloc per frame and hitch markers are unavailable. Do not compare absolute numbers with development builds.");
            if (r.Frames.Total > 0 && r.Frames.Included < r.Frames.Total * 0.9)
                r.Warnings.Add($"{r.Frames.Total - r.Frames.Included} of {r.Frames.Total} frames excluded (tool freeze / pause / warmup).");
        }

        // ---- helpers --------------------------------------------------------------------------------------------

        internal static double Percentile(List<double> sorted, double p)
        {
            var rank = (int)Math.Ceiling(p * sorted.Count);
            return sorted[Math.Clamp(rank, 1, sorted.Count) - 1];
        }

        static CounterSummary? Summary(FrameTable f, string column)
        {
            if (!f.Has(column))
                return null;
            var c = f.Column(column);
            var values = c.Where((v, i) => !double.IsNaN(v) && (f.Flags[i] & FrameFlagBits.ExcludedMask) == 0).ToList();
            if (values.Count == 0 || values.All(v => v == 0))
                return null; // never recorded (all 0 = counter not running)
            values.Sort();
            return new CounterSummary { Min = R(values[0]), Avg = R(values.Average()), P95 = R(Percentile(values, 0.95)), Max = R(values[^1]) };
        }

        static double? IncludedPercentile(FrameTable f, string column, double p)
        {
            var c = f.Column(column);
            var values = c.Where((v, i) => !double.IsNaN(v) && (f.Flags[i] & FrameFlagBits.ExcludedMask) == 0).ToList();
            if (values.Count == 0)
                return null;
            values.Sort();
            return R(Percentile(values, p));
        }

        /// <summary>Memory is never 0: a 0 is a counter without data yet (first frame) or not recording, so it is skipped.</summary>
        static (double? start, double? end, double? peak) StartEndPeak(double[] bytes)
        {
            var values = bytes.Where(v => !double.IsNaN(v) && v > 0).ToArray();
            if (values.Length == 0)
                return (null, null, null);
            return (R(values[0] / Mb), R(values[^1] / Mb), R(values.Max() / Mb));
        }

        static double DurationMinutes(FrameTable f)
        {
            var t = f.Column("t");
            return f.Count < 2 ? 0 : (t[^1] - t[0]) / 60.0;
        }

        static double? Avg(double[] c)
        {
            var v = c.Where(x => !double.IsNaN(x)).ToArray();
            return v.Length == 0 ? null : R(v.Average());
        }

        static double? Max(double[] c)
        {
            var v = c.Where(x => !double.IsNaN(x)).ToArray();
            return v.Length == 0 ? null : R(v.Max());
        }

        static double? Num(JsonNode? node) =>
            node is JsonValue v && v.GetValueKind() == JsonValueKind.Number ? v.GetValue<double>() : null;

        internal static double R(double v) => Math.Round(v, 3, MidpointRounding.AwayFromZero);
        static double? RN(double? v) => v.HasValue ? R(v.Value) : null;

        internal static string F(double? v, string format = "0.0") =>
            v.HasValue ? v.Value.ToString(format, CultureInfo.InvariantCulture) : "—";
    }
}

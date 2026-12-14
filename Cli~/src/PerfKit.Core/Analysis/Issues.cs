
using static PerfKit.Cli.Analysis.Analyzer;

namespace PerfKit.Cli.Analysis
{
    /// <summary>
    /// Fixed rules that turn the numbers into a ranked list of findings. Thresholds here only decide what is
    /// worth pointing at; pass/fail comes exclusively from the budget file.
    /// </summary>
    public static class Issues
    {
        static readonly string[] SeverityOrder = { "high", "medium", "low", "info" };

        public static void Fill(AnalysisResult r)
        {
            var list = r.Issues;
            list.Clear();

            if (r.Budget != null)
            {
                foreach (var c in r.Budget.Checks.Where(c => c.Status == CheckStatus.Fail))
                {
                    list.Add(new Issue
                    {
                        Severity = "high",
                        Kind = "budget",
                        Title = $"Vượt budget {c.Metric} ({c.Scope})",
                        Detail = $"Thực tế {F(c.Actual, "0.##")}, giới hạn {c.Op} {F(c.Limit, "0.##")}" +
                                 (r.Budget.Tier != null ? $" (hạng máy {r.Budget.Tier})" : ""),
                    });
                }
            }

            var f = r.Frames;
            if (f.HitchesPerMinute is { } hpm && hpm >= 3)
            {
                var culprit = r.TopHitches.SelectMany(h => h.Markers.Take(1)).GroupBy(m => m.Name)
                    .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(m => m.Ms)).FirstOrDefault();
                list.Add(new Issue
                {
                    Severity = hpm >= 10 ? "high" : "medium",
                    Kind = "hitch",
                    Title = $"Hitch thường xuyên: {F(hpm)} lần/phút ({f.Hitches} lần)",
                    Detail = culprit != null
                        ? $"Marker tốn nhất hay gặp ở hitch nặng: {culprit.Key} ({culprit.Count()}/{r.TopHitches.Count} hitch top)."
                        : "Không có dữ liệu marker (release build hoặc marker không bind được).",
                });
            }

            if (f.P95Ms is { } p95 && f.P50Ms is { } p50 && p50 > 0 && p95 > p50 * 1.8)
            {
                list.Add(new Issue
                {
                    Severity = "medium",
                    Kind = "frame-pacing",
                    Title = "Frame time dao động mạnh",
                    Detail = $"p95 {F(p95)} ms gấp {F(p95 / p50, "0.0")} lần median {F(p50)} ms.",
                });
            }

            var target = TargetFps(r);
            // A frame is shown only on a vsync: when the refresh rate is not a whole multiple of the target, FPS is capped at
            // refresh ÷ ceil(refresh ÷ target) (60 FPS on 90 Hz → 45) whatever the CPU / GPU do. Reported only when the measured
            // FPS really sits at that cap: the recorded target can be stale (the game may change it after start), and a target
            // above the refresh rate is simply capped at the refresh rate.
            if (target > 0 && r.Session.RefreshRateHz is { } hz && hz > target && !r.Session.IsEditor
                && Math.Abs(hz / target - Math.Round(hz / target)) > 0.05 && hz / Math.Ceiling(hz / target - 0.05) is var cap && cap < target * 0.95
                && f.AvgFps is { } avgFps && avgFps <= cap * 1.05)
            {
                list.Add(new Issue
                {
                    Severity = "high",
                    Kind = "fps-refresh-lock",
                    Title = $"FPS bị khoá do tần số màn hình không khớp: {F(hz, "0.#")} Hz với mục tiêu {target} FPS → tối đa {F(cap, "0.#")} FPS",
                    Detail = $"Frame chỉ hiện được ở mỗi lần quét màn hình, nên {F(hz, "0.#")} Hz không chia hết cho {target} thì FPS dừng ở {F(cap, "0.#")}" +
                             (f.AvgFps is { } a ? $" (phiên này TB {F(a)})" : "") +
                             ". FPS thấp do đó không phải lỗi CPU / GPU. Sửa: gọi KitDisplayRefresh.Match(Application.targetFrameRate) " +
                             "(Assets/_KIT/Scripts/Runtime/KitDisplayRefresh.cs) để chọn tần số là bội của FPS mục tiêu, rồi đo lại.",
                });
            }

            if (target > 0 && f.AvgFps is { } fps && fps < target * 0.9)
            {
                list.Add(new Issue
                {
                    Severity = fps < target * 0.75 ? "high" : "medium",
                    Kind = "fps",
                    Title = $"FPS trung bình {F(fps)} thấp hơn mục tiêu {target}",
                    Detail = $"p95 frame time {F(f.P95Ms)} ms, main thread p95 {F(f.MainThreadP95Ms)} ms, render thread p95 {F(f.RenderThreadP95Ms)} ms.",
                });
            }

            if (r.Thermal is { } th)
            {
                if (th.MaxStatus is { } st && st >= Analyzer.ThermalThrottledStatus)
                {
                    list.Add(new Issue
                    {
                        Severity = st >= 3 ? "high" : "medium",
                        Kind = "thermal",
                        Title = $"Máy nóng tới mức {th.MaxStatusName}: bị hạ xung {F(th.SecondsThrottled, "0")} s (từ t = {F(th.FirstThrottledAt, "0")} s)",
                        Detail = $"Nhiệt độ pin {F(th.BatteryStartC)} → {F(th.BatteryEndC)} °C (đỉnh {F(th.BatteryMaxC)}). FPS sau mốc này có thể thấp vì hạ xung chứ không vì code; so với biểu đồ CPU/GPU để xem game làm máy nóng ở đâu.",
                    });
                }
                else if (th.HeadroomMax is { } hr && hr >= 0.9)
                {
                    list.Add(new Issue
                    {
                        Severity = "medium",
                        Kind = "thermal",
                        Title = $"Thermal headroom lên {F(hr, "0.00")}: sắp bị hạ xung",
                        Detail = $"Nhiệt độ pin {F(th.BatteryStartC)} → {F(th.BatteryEndC)} °C. Phiên dài hơn có thể bị hạ xung.",
                    });
                }
            }

            // With a loop trend the end-of-loop slope (memory-leak issue) replaces the start/end comparison.
            var m = r.Memory;
            var hasLoopTrend = r.Loops?.MemoryGrowthMBPer10Loops != null;
            if (!hasLoopTrend && m.ManagedHeapGrowthMB is { } mg && mg >= 20)
                list.Add(Memory("Managed heap tăng " + F(mg) + " MB trong phiên", m.ManagedHeapStartMB, m.ManagedHeapEndMB, m.ManagedHeapPeakMB));
            if (!hasLoopTrend && m.SystemUsedGrowthMB is { } sg && sg >= 50)
                list.Add(Memory("System used memory tăng " + F(sg) + " MB trong phiên", m.SystemUsedStartMB, m.SystemUsedEndMB, m.SystemUsedPeakMB));

            var g = r.Gc;
            if (g.CollectionsPerMinute is { } gcm && gcm >= 6)
            {
                list.Add(new Issue
                {
                    Severity = "medium",
                    Kind = "gc",
                    Title = $"GC chạy {F(gcm)} lần/phút",
                    Detail = $"Alloc trung bình {F(g.AllocAvgKBPerFrame)} KB/frame, lớn nhất {F(g.AllocMaxKBInFrame)} KB trong một frame.",
                });
            }
            else if (g.AllocAvgKBPerFrame is { } kb && kb >= 4)
            {
                list.Add(new Issue
                {
                    Severity = "medium",
                    Kind = "gc",
                    Title = $"Alloc đều đặn {F(kb)} KB/frame",
                    Detail = $"{g.DripEvents} sự kiện gc.drip, {g.SpikeEvents} sự kiện gc.spike. Tìm code alloc trong Update/LateUpdate.",
                });
            }

            if (g.SpikeEvents > 0 && !list.Any(i => i.Kind == "gc"))
            {
                list.Add(new Issue
                {
                    Severity = "low",
                    Kind = "gc",
                    Title = $"{g.SpikeEvents} frame alloc đột biến (gc.spike)",
                    Detail = $"Alloc lớn nhất {F(g.AllocMaxKBInFrame)} KB trong một frame. Xem thời điểm trong events.jsonl.",
                });
            }

            if (r.Events.ToolFreezeTotalMs > 0 && r.Session.DurationSeconds > 0 &&
                r.Events.ToolFreezeTotalMs / 1000.0 > r.Session.DurationSeconds * 0.01)
            {
                list.Add(new Issue
                {
                    Severity = "info",
                    Kind = "tool",
                    Title = "Tool tự gây chậm đáng kể",
                    Detail = $"{r.Events.ToolFreezes} lần tool.freeze, tổng {F(r.Events.ToolFreezeTotalMs)} ms (đã loại khỏi thống kê).",
                });
            }

            AddStabilityIssues(r, list);
            AddScenarioIssues(r, list);

            if (r.UnavailableMetrics.Count > 0 && !r.Session.IsDevelopmentBuild)
            {
                list.Add(new Issue
                {
                    Severity = "info",
                    Kind = "build",
                    Title = "Release build: thiếu một phần số liệu",
                    Detail = "Không có: " + string.Join(", ", r.UnavailableMetrics) + ".",
                });
            }

            var ordered = list.OrderBy(i => Array.IndexOf(SeverityOrder, i.Severity)).ToList();
            list.Clear();
            list.AddRange(ordered);
        }

        static void AddStabilityIssues(AnalysisResult r, List<Issue> list)
        {
            var d = r.Diagnostics;
            if (d.SessionExit is { Abnormal: true } exit)
            {
                list.Add(new Issue
                {
                    Severity = "high",
                    Kind = "exit",
                    Title = $"App chết trong lúc đo: {exit.Reason}",
                    Detail = (exit.Description ?? "") + (exit.PssMB.HasValue ? $" · PSS lúc chết {F(exit.PssMB, "0")} MB" : "") +
                             (d.AnrTrace != null ? $" · trace ANR: {d.AnrTrace}" : "") + $" (nguồn {exit.Source}).",
                });
            }
            if (d.PreviousExit is { Abnormal: true } previous)
            {
                list.Add(new Issue
                {
                    Severity = previous.Reason is "ANR" or "CRASH" or "CRASH_NATIVE" or "LOW_MEMORY" ? "medium" : "low",
                    Kind = "exit",
                    Title = $"Lần chạy trước phiên này kết thúc vì {previous.Reason}",
                    Detail = (previous.Description ?? "") + (previous.TimestampUtc != null ? $" · lúc {previous.TimestampUtc}" : "") + ".",
                });
            }

            if (d.Freezes is { Count: > 0 } freezes)
            {
                list.Add(new Issue
                {
                    Severity = "high",
                    Kind = "freeze",
                    Title = $"Main thread đóng băng {freezes.Count} lần, lâu nhất {F(freezes.LongestSeconds, "0.0")} s",
                    Detail = string.Join("; ", freezes.Items.Take(5).Select(i => $"t={F(i.Time, "0.0")} s: {F(i.Seconds, "0.0")} s{(i.Ended ? "" : " (không hồi phục)")}")) +
                             (d.Screenshots.Any(s => s.Contains("freeze")) ? ". Có ảnh lúc freeze trong screenshots/." : "."),
                });
            }

            if (d.Errors is { Distinct: > 0 } errors)
            {
                var top = errors.Top[0];
                list.Add(new Issue
                {
                    Severity = errors.Top.Any(e => e.Type == "Exception") ? "high" : "medium",
                    Kind = "errors",
                    Title = $"{errors.Distinct} loại lỗi C#, tổng {errors.Total} lần",
                    Detail = $"Nhiều nhất: ×{top.Count} {top.Type}: {Truncate(top.Message, 160)}" +
                             (top.Stack != null ? $" — tại {Truncate(top.Stack.Split('\n')[0], 120)}" : "") + ". Chi tiết trong errors.jsonl.",
                });
            }
        }

        static void AddScenarioIssues(AnalysisResult r, List<Issue> list)
        {
            if (r.Session.ScenarioResult is "aborted")
            {
                list.Add(new Issue
                {
                    Severity = "high",
                    Kind = "scenario",
                    Title = $"Kịch bản {r.Session.ScenarioId} dừng giữa chừng",
                    Detail = (r.Session.ScenarioReason ?? "không rõ lý do") + ". Số liệu chỉ phản ánh phần đã chạy.",
                });
            }

            var failedGroups = r.StepGroups.Where(g => g.Failed > 0).ToList();
            if (failedGroups.Count > 0)
            {
                list.Add(new Issue
                {
                    Severity = "medium",
                    Kind = "scenario",
                    Title = $"{failedGroups.Sum(g => g.Failed)} lần step lỗi",
                    Detail = string.Join("; ", failedGroups.Select(g => $"{g.Name} {g.Failed}/{g.Runs}" +
                                                                         (g.FailReasons.Count > 0 ? $" ({Truncate(g.FailReasons[0], 100)})" : ""))),
                });
            }

            if (r.Loops is { MemoryGrowthMBPer10Loops: { } growth } loops && growth >= 5)
            {
                list.Add(new Issue
                {
                    Severity = growth >= 20 ? "high" : "medium",
                    Kind = "memory-leak",
                    Title = $"Memory tăng {F(growth)} MB mỗi 10 vòng ({loops.Basis})",
                    Detail = $"Đo cuối mỗi vòng ở cùng trạng thái, {loops.PointsUsed} vòng hợp lệ" +
                             (loops.ManagedGrowthMBPer10Loops.HasValue ? $"; managed heap {F(loops.ManagedGrowthMBPer10Loops)} MB/10 vòng" : "") +
                             ". Managed tăng → giữ tham chiếu (event, cache, static); chỉ native tăng → texture/asset chưa unload. So 2 snapshot đầu/cuối trong Memory Profiler.",
                });
            }
        }

        static string Truncate(string text, int max) => text.Length <= max ? text : text[..max] + "…";

        static Issue Memory(string title, double? start, double? end, double? peak) => new()
        {
            Severity = "medium",
            Kind = "memory",
            Title = title,
            Detail = $"Đầu {F(start)} MB → cuối {F(end)} MB, đỉnh {F(peak)} MB. Một phiên đơn lẻ chưa đủ kết luận rò rỉ; cần scenario lặp để so mức cuối mỗi vòng.",
        };

        /// <summary>targetFrameRate -1 means the platform default: 30 fps on mobile.</summary>
        static int TargetFps(AnalysisResult r) => r.Session.TargetFrameRate is { } t ? (t > 0 ? t : 30) : 0;
    }
}

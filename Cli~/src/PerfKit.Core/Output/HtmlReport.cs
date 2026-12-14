using System.Net;
using System.Text;
using System.Text.Json;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Compare;
using PerfKit.Cli.Data;
using static PerfKit.Cli.Analysis.Analyzer;

namespace PerfKit.Cli.Output
{
    /// <summary>
    /// Self-contained report.html: no CDN, no external files, so it can be mailed or attached as-is.
    /// Tables are rendered here; the line charts are drawn client-side as SVG from embedded JSON so they can
    /// carry a crosshair tooltip.
    /// </summary>
    public static partial class HtmlReport
    {
        const int MaxFramePoints = 2000;

        static readonly JsonSerializerOptions EmbedJson = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        public static string Build(AnalysisResult r, FrameTable? frames, ComparisonResult? comparison, MemoryReportData? memory,
            IReadOnlyList<ChartEvent>? events = null, IReadOnlyList<string>? eventIds = null, MemoryCompare? memoryCompare = null)
        {
            var s = r.Session;
            var sb = new StringBuilder(64 * 1024);
            sb.Append("<!doctype html><html lang=\"vi\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.Append("<title>PerfKit ").Append(E(s.SessionId)).Append("</title><style>").Append(Css).Append("</style></head><body>");
            sb.Append("<div class=\"viz-root\"><main class=\"content\" id=\"top\">");
            var toc = new List<(string Id, string Title)>();

            // ---- header -----------------------------------------------------------------------------------------
            sb.Append("<header><h1>").Append(E(s.GameId)).Append(' ').Append(E(s.Version)).Append(" <span class=\"muted\">/ ")
                .Append(E(s.SessionId)).Append("</span></h1>");
            sb.Append("<p class=\"muted\">").Append(E(s.DeviceModel)).Append(" · ").Append(E(s.Chipset)).Append(" · ")
                .Append(s.IsEditor ? "Unity Editor" : s.IsDevelopmentBuild ? "development build" : "release build")
                .Append(" · ").Append(F(s.DurationSeconds, "0")).Append(" s")
                .Append(s.ScenarioId != null ? " · kịch bản " + E(s.ScenarioId) : "")
                .Append(s.DeviceTier != null ? " · hạng máy " + E(s.DeviceTier) : "").Append("</p>");
            sb.Append(VerdictBadge(r)).Append("</header>");

            // ---- headline tiles ---------------------------------------------------------------------------------
            var f = r.Frames;
            sb.Append("<section class=\"tiles\">");
            Tile(sb, "FPS trung bình", F(f.AvgFps), null, "Số frame vẽ được mỗi giây, trung bình cả phiên. Cao và đều là tốt.");
            Tile(sb, "Frame time p95", F(f.P95Ms), "ms", "95% số frame xong trong thời gian này; 5% còn lại chậm hơn. 16,7 ms = 60 FPS, 33,3 ms = 30 FPS.");
            Tile(sb, "Frame time p99", F(f.P99Ms), "ms", "Chỉ 1% số frame chậm hơn mức này: phản ánh các lần khựng hiếm.");
            Tile(sb, "Jank", f.Janks.ToString(), F(f.JanksPer10Min) + " /10 phút", "Frame giật người chơi thấy được (cách tính PerfDog): dài hơn 2 lần TB 3 frame trước và hơn 83,3 ms.");
            Tile(sb, "BigJank", f.BigJanks.ToString(), F(f.BigJanksPer10Min) + " /10 phút", "Jank nặng: như Jank nhưng hơn 125 ms. Cũng được tính là Jank.");
            Tile(sb, "Stutter", F(f.StutterPercent, "0.00"), "%", "Tỉ lệ thời gian nằm trong các frame Jank. Càng gần 0 càng mượt.");
            if (r.Gc.Collections != null)
                Tile(sb, "GC", r.Gc.Collections.Value.ToString(System.Globalization.CultureInfo.InvariantCulture), "lần", "Số lần C# dọn rác. Mỗi lần có thể làm khựng main thread.");
            else
                NaTile(sb, "GC", NeedsDevBuild(r, "số lần GC"));
            if (r.Memory.ManagedHeapPeakMB != null)
                Tile(sb, "Managed heap đỉnh", F(r.Memory.ManagedHeapPeakMB), "MB", "Bộ nhớ C# (object, mảng, string) lớn nhất trong phiên.");
            else
                NaTile(sb, "Managed heap đỉnh", NeedsDevBuild(r, "managed heap"));
            var sysTiles = r.System;
            if (sysTiles?.AppCpuAvg != null)
                Tile(sb, "App CPU TB", F(sysTiles.AppCpuAvg, "0.0"), "%" + (sysTiles.Cores != null ? " · " + sysTiles.Cores + " nhân" : ""),
                    "CPU game dùng ÷ tổng CPU của mọi nhân." + (sysTiles.Cores != null ? $" 1 nhân chạy kín = {F(100.0 / sysTiles.Cores.Value, "0.#")}%." : ""));
            else
                NaTile(sb, "App CPU TB", NoSystem(r, "CPU của game"));
            if (sysTiles?.TotalCpuAvg != null)
                Tile(sb, "Total CPU TB", F(sysTiles.TotalCpuAvg, "0.0"), "%", "CPU cả máy (game + hệ thống + app nền). Cao hơn App CPU nhiều là có thứ khác chiếm CPU.");
            else
                NaTile(sb, "Total CPU TB", NoSystem(r, "CPU cả máy"));
            if (sysTiles?.PssPeakMB != null)
                Tile(sb, "PSS đỉnh", F(sysTiles.PssPeakMB, "0"), "MB", "RAM thật của game theo Android (phần dùng chung chia đều). Android dựa vào số này để kill app khi thiếu RAM.");
            else
                NaTile(sb, "PSS đỉnh", NoSystem(r, "PSS"));
            if (sysTiles?.PowerAvgMW != null)
                Tile(sb, "Công suất TB", F(sysTiles.PowerAvgMW, "0"), "mW", "Điện năng cả máy tiêu thụ lúc dùng pin (game + màn hình + hệ thống). Thấp hơn là ít nóng, ít tốn pin.");
            else
                NaTile(sb, "Công suất TB", NoPower(r));
            if (r.GpuBusy?.Avg != null)
                Tile(sb, "GPU bận TB", F(r.GpuBusy.Avg), "% · p95 " + F(r.GpuBusy.P95) + "%", "% thời gian GPU Adreno làm việc (driver đếm). Gần 100% là GPU nghẽn.");
            else
                NaTile(sb, "GPU bận TB", NoGpuBusy(r));
            sb.Append("</section>");

            if (comparison != null)
                Compare(sb, toc, comparison, memoryCompare);

            // ---- issues -----------------------------------------------------------------------------------------
            Sec(sb, toc, "issues", "Vấn đề nổi bật", open: true);
            if (r.Issues.Count == 0)
                sb.Append("<p class=\"muted\">Không có vấn đề nào vượt ngưỡng quan sát.</p>");
            else
            {
                sb.Append("<ul class=\"issues\">");
                foreach (var i in r.Issues)
                    sb.Append("<li><span class=\"sev sev-").Append(E(i.Severity)).Append("\">").Append(E(i.Severity)).Append("</span> <strong>")
                        .Append(E(i.Title)).Append("</strong><br><span class=\"muted\">").Append(E(i.Detail)).Append("</span></li>");
                sb.Append("</ul>");
            }
            sb.Append(EndSec);

            ErrorsSection(sb, toc, r);

            // ---- charts -----------------------------------------------------------------------------------------
            Sec(sb, toc, "charts", "Biểu đồ");
            if (events is { Count: > 0 })
                sb.Append("<div class=\"legend\" id=\"event-legend\"><span class=\"muted\">Mốc sự kiện (bấm để ẩn/hiện):</span></div>");
            sb.Append("<p class=\"muted note\">Kéo thanh dưới mỗi biểu đồ để xem một khoảng thời gian: mọi biểu đồ theo thời gian và các số TB / p95 / p99 / max phía trên đều tính lại cho khoảng đó.</p>");
            sb.Append("<p class=\"muted note\">Mỗi biểu đồ gom các chỉ số liên quan thành tab; dưới tab là giải thích ý nghĩa và cách đọc của từng đường.</p>");
            Fig(sb, "fps", "FPS &amp; Frame time", "độ mượt: FPS, Jank / BigJank / Stutter theo cách tính PerfDog, frame time từng frame");
            // Every chart is always shown; a tab without data says "không có" and opens the reason and how to measure it.
            var sys = r.System;
            Fig(sb, "cpu", "CPU Usage", "CPU % của game và cả máy, xung CPU, thời gian main / render thread theo hạng mục");
            Fig(sb, "gpu", "GPU Usage", "GPU bận %, xung GPU, GPU time của Unity");
            Fig(sb, "memory", "Memory", "RAM của game chia theo Native / Managed / Graphics / Untracked, PSS / RSS / Swap, chi tiết Android, RAM máy, managed heap, GC alloc");
            Fig(sb, "power", "Power", "điện năng tiêu thụ: công suất, dòng điện, điện áp, % pin" +
                (sys?.ChargingSeconds is > 0 ? " — nền xám là lúc cắm sạc / cáp USB, không tính công suất" : ""));
            Fig(sb, "thermal", "Nhiệt độ", "nhiệt độ pin, trạng thái nhiệt, thermal headroom");
            Fig(sb, "render", "Rendering", "draw call, batch, triangles mỗi frame");
            if (r.Loops is { } loops && loops.Points.Count(p => !p.Failed) >= 2)
                Fig(sb, "loops", "Memory theo vòng", $"memory cuối mỗi vòng kịch bản — {E(loops.Basis ?? "—")} xu hướng {F(loops.MemoryGrowthMBPer10Loops)} MB / 10 vòng" +
                    (loops.Points.Any(p => p.ManagedHeapMB.HasValue) ? $", managed heap {F(loops.ManagedGrowthMBPer10Loops)} MB / 10 vòng" : ""));
            foreach (var metric in r.UnavailableMetrics)
                NaLine(sb, "Counter " + metric, NeedsDevBuild(r, "counter " + metric));
            sb.Append(EndSec);

            MemorySection(sb, toc, memory);

            // ---- tables -----------------------------------------------------------------------------------------
            if (r.Budget != null)
            {
                Sec(sb, toc, "budget", "Budget");
                sb.Append("<p class=\"muted\">").Append(E(r.Budget.File)).Append("</p><div class=\"tw\"><table><thead><tr><th>Phạm vi</th><th>Chỉ số</th><th class=\"num\">Thực tế</th><th class=\"num\">Giới hạn</th><th>Kết quả</th></tr></thead><tbody>");
                foreach (var c in r.Budget.Checks)
                    sb.Append("<tr><td>").Append(E(c.Scope)).Append("</td><td>").Append(E(c.Metric)).Append("</td><td class=\"num\">").Append(F(c.Actual, "0.##"))
                        .Append("</td><td class=\"num\">").Append(E(c.Op)).Append(' ').Append(F(c.Limit, "0.##")).Append("</td><td>").Append(StatusCell(c.Status))
                        .Append(c.Note != null ? " <span class=\"muted\">" + E(c.Note) + "</span>" : "").Append("</td></tr>");
                sb.Append("</tbody></table></div>").Append(EndSec);
            }

            if (r.TopHitches.Count > 0)
            {
                var withCpu = r.TopHitches.Any(h => h.Cpu.Count > 0);
                Sec(sb, toc, "hitches", "Hitch nặng nhất");
                sb.Append("<div class=\"tw\"><table><thead><tr><th class=\"num\">t (s)</th><th class=\"num\">Frame</th><th class=\"num\">ms</th><th class=\"num\">Median</th>")
                    .Append(withCpu ? "<th>Hạng mục CPU lớn nhất</th>" : "").Append("<th>Marker tốn nhất</th><th>Sự kiện gần nhất</th></tr></thead><tbody>");
                foreach (var h in r.TopHitches)
                {
                    sb.Append("<tr><td class=\"num\">").Append(F(h.Time, "0.00")).Append("</td><td class=\"num\">").Append(h.Frame).Append("</td><td class=\"num\">").Append(F(h.DeltaMs))
                        .Append("</td><td class=\"num\">").Append(F(h.MedianMs)).Append("</td><td>");
                    if (withCpu)
                        sb.Append(h.Cpu.Count == 0 ? "—" : E(string.Join(", ", h.Cpu.Select(m => $"{m.Name} {F(m.Ms)} ms")))).Append("</td><td>");
                    sb.Append(h.Markers.Count == 0 ? "—" : E(string.Join(", ", h.Markers.Select(m => $"{m.Name} {F(m.Ms)} ms"))))
                        .Append("</td><td>").Append(E(h.NearestEvent ?? "—")).Append("</td></tr>");
                }
                sb.Append("</tbody></table></div>").Append(EndSec);
            }

            if (r.GpuSweep is { } sweep)
                GpuSweepSection(sb, toc, sweep);

            if (r.Warnings.Count > 0)
            {
                Sec(sb, toc, "warnings", "Cảnh báo");
                sb.Append("<ul>");
                foreach (var w in r.Warnings)
                    sb.Append("<li>").Append(E(w)).Append("</li>");
                sb.Append("</ul>").Append(EndSec);
            }


            Sec(sb, toc, "timeline", "Dữ liệu theo giây");
            sb.Append("<div class=\"tw\"><table><thead><tr><th class=\"num\">t (s)</th><th class=\"num\">FPS</th><th class=\"num\">Max ms</th><th class=\"num\">Jank / BigJank</th><th class=\"num\">Stutter %</th><th class=\"num\">Hitch</th><th class=\"num\">Managed MB</th><th class=\"num\">System MB</th><th class=\"num\">Alloc KB/frame TB</th><th class=\"num\">Alloc KB frame lớn nhất</th></tr></thead><tbody>");
            foreach (var p in r.Timeline)
                sb.Append("<tr><td class=\"num\">").Append(F(p.Time, "0")).Append("</td><td class=\"num\">").Append(F(p.Fps)).Append("</td><td class=\"num\">").Append(F(p.MaxMs))
                    .Append("</td><td class=\"num\">").Append(p.Janks).Append(" / ").Append(p.BigJanks)
                    .Append("</td><td class=\"num\">").Append(F(p.StutterPercent, "0.0")).Append("</td><td class=\"num\">").Append(p.Hitches).Append("</td><td class=\"num\">").Append(F(p.ManagedHeapMB)).Append("</td><td class=\"num\">")
                    .Append(F(p.SystemUsedMB)).Append("</td><td class=\"num\">").Append(F(p.GcAllocKBPerFrame)).Append("</td><td class=\"num\">").Append(F(p.GcAllocMaxKB)).Append("</td></tr>");
            sb.Append("</tbody></table></div>").Append(EndSec);

            sb.Append("<footer class=\"muted\">perfkit ").Append(E(r.AnalyzerVersion)).Append(" · ").Append(r.AnalyzedAtUtc.ToString("u")).Append("</footer>");
            sb.Append("</main>");
            Toc(sb, toc);
            sb.Append("</div><div id=\"tip\" class=\"tip\" hidden></div>");

            sb.Append("<script type=\"application/json\" id=\"perf-data\">").Append(ChartData(r, frames, events, eventIds)).Append("</script>");
            sb.Append("<script>").Append(Js).Append("</script></body></html>");
            return sb.ToString();
        }

        /// <summary>
        /// A comparison report: only what compares the two sessions (metrics, steps, loops, marks, memory snapshots), none of
        /// the single-session sections, which stay in each session's own report.html.
        /// </summary>
        public static string BuildComparison(AnalysisResult baseline, AnalysisResult current, ComparisonResult comparison, MemoryCompare? memoryCompare)
        {
            var sb = new StringBuilder(32 * 1024);
            sb.Append("<!doctype html><html lang=\"vi\"><head><meta charset=\"utf-8\">");
            sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
            sb.Append("<title>So sánh ").Append(E(baseline.Session.SessionId)).Append(" → ").Append(E(current.Session.SessionId))
                .Append("</title><style>").Append(Css).Append("</style></head><body>");
            sb.Append("<div class=\"viz-root\"><main class=\"content\" id=\"top\">");
            var toc = new List<(string Id, string Title)>();

            string Line(PerfKit.Cli.Analysis.SessionSection s) =>
                E(s.GameId) + " " + E(s.Version) + " / " + E(s.SessionId) + " <span class=\"muted\">· " + E(s.DeviceModel) + " · " +
                (s.IsEditor ? "Unity Editor" : s.IsDevelopmentBuild ? "development build" : "release build") + " · " + F(s.DurationSeconds, "0") + " s" +
                (s.ScenarioId != null ? " · kịch bản " + E(s.ScenarioId) : "") + "</span>";
            sb.Append("<header><h1>So sánh 2 phiên đo</h1>")
                .Append("<p><strong>Trước (baseline):</strong> ").Append(Line(baseline.Session)).Append("</p>")
                .Append("<p><strong>Sau:</strong> ").Append(Line(current.Session)).Append("</p></header>");

            Compare(sb, toc, comparison, memoryCompare);

            sb.Append("<footer class=\"muted\">perfkit ").Append(E(current.AnalyzerVersion)).Append(" · ").Append(current.AnalyzedAtUtc.ToString("u")).Append("</footer>");
            sb.Append("</main>");
            Toc(sb, toc);
            sb.Append("</div><div id=\"tip\" class=\"tip\" hidden></div>");
            // the shared script expects the data block; the comparison has no time charts, so frames are left out
            sb.Append("<script type=\"application/json\" id=\"perf-data\">").Append(ChartData(current, null, null, null)).Append("</script>");
            sb.Append("<script>").Append(Js).Append("</script></body></html>");
            return sb.ToString();
        }

        static void Compare(StringBuilder sb, List<(string Id, string Title)> toc, ComparisonResult c, MemoryCompare? memory)
        {
            var blocked = c.Comparability.Level == ComparabilityLevel.Blocked;
            Sec(sb, toc, "compare", "So sánh trước / sau", open: true);
            Banner(sb, c.Comparability);
            CompareTable(sb, "Chỉ số", c.Overall, blocked);
            if (c.Steps.Count > 0)
            {
                sb.Append("<h3>Theo bước</h3>");
                foreach (var step in c.Steps)
                    CompareTable(sb, step.Name, Labelled(step.Metrics), blocked);
            }
            if (c.Loops.Count > 0)
            {
                sb.Append("<h3>Vòng lặp</h3>");
                CompareTable(sb, "Chỉ số", Labelled(c.Loops), blocked);
            }
            if (c.MarkSegments.Count > 0)
            {
                sb.Append("<h3>Theo mốc đánh dấu</h3>");
                foreach (var seg in c.MarkSegments)
                    CompareTable(sb, seg.Name, Labelled(seg.Metrics), blocked);
            }
            if (memory != null)
                MemoryCompareSection(sb, memory, c.Comparability.Level);
            sb.Append(EndSec);
        }

        static IReadOnlyList<MetricDelta> Labelled(IReadOnlyList<MetricDelta> rows) =>
            rows.Select(m => m with { Name = MetricLabel(m.Name) }).ToList();

        static string MetricLabel(string name) => name switch
        {
            "AvgFps" => "FPS trung bình",
            "WorstP95Ms" => "p95 xấu nhất (ms)",
            "WorstMaxMs" => "Frame chậm nhất (ms)",
            "P95Ms" => "Frame time p95 (ms)",
            "Hitches" => "Hitch",
            "Janks" => "Jank",
            "BigJanks" => "BigJank",
            "StutterPercent" => "Stutter (%)",
            "GcAllocKBPerFrame" => "Alloc KB/frame",
            "MedianDurationSeconds" => "Thời lượng median (s)",
            "MemoryGrowthMBPer10Loops" => "Tăng bộ nhớ / 10 vòng (MB)",
            "ManagedGrowthMBPer10Loops" => "Tăng managed heap / 10 vòng (MB)",
            _ => name,
        };

        static void Banner(StringBuilder sb, ComparabilityResult c)
        {
            var heading = c.Level switch
            {
                ComparabilityLevel.Blocked => "Không so được",
                ComparabilityLevel.Caution => "Cẩn thận khi so",
                _ => null,
            };
            if (heading != null)
            {
                sb.Append("<div class=\"banner banner-").Append(c.Level == ComparabilityLevel.Blocked ? "blocked" : "caution")
                    .Append("\"><strong>").Append(heading).Append("</strong><ul>");
                foreach (var reason in c.Reasons.Where(x => x.Level != ComparabilityLevel.Ok))
                    sb.Append("<li>").Append(E(reason.Message)).Append("</li>");
                sb.Append("</ul></div>");
            }
            foreach (var reason in c.Reasons.Where(x => x.Level == ComparabilityLevel.Ok))
                sb.Append("<p class=\"muted note\">").Append(E(reason.Message)).Append("</p>");
        }

        static void CompareTable(StringBuilder sb, string title, IReadOnlyList<MetricDelta> rows, bool blocked)
        {
            sb.Append("<div class=\"tw\"><table><thead><tr><th>").Append(E(title)).Append("</th><th class=\"num\">Trước</th><th class=\"num\">Sau</th><th class=\"num\">Chênh lệch</th></tr></thead><tbody>");
            foreach (var m in rows)
                CompareRow(sb, m, blocked);
            sb.Append("</tbody></table></div>");
        }

        /// <summary>When the pair is not comparable the numbers stay but carry no better/worse colouring or wording.</summary>
        static void CompareRow(StringBuilder sb, MetricDelta m, bool blocked)
        {
            var delta = "—";
            if (m.Before.HasValue && m.After.HasValue)
            {
                var d = m.After.Value - m.Before.Value;
                var pct = m.Before.Value != 0 ? d / Math.Abs(m.Before.Value) * 100 : 0;
                delta = (d >= 0 ? "+" : "") + F(d, "0.##") + (m.Before.Value != 0 ? $" ({(pct >= 0 ? "+" : "")}{F(pct, "0")}%)" : "");
            }
            var cls = blocked ? "" : m.Change == Change.Better ? "better" : m.Change == Change.Worse ? "worse" : "";
            var arrow = cls == "better" ? "▲ tốt hơn " : cls == "worse" ? "▼ kém hơn " : "";
            sb.Append("<tr><td>").Append(E(m.Name)).Append("</td><td class=\"num\">").Append(F(m.Before, "0.##")).Append("</td><td class=\"num\">").Append(F(m.After, "0.##"))
                .Append("</td><td class=\"num ").Append(cls).Append("\">").Append(arrow).Append(E(delta)).Append("</td></tr>");
        }

        /// <summary>Colour per RenderBreakdown item id: follows the item, never its rank. Waiting on the other side is grey.</summary>
        internal static string RenderColorVar(string id) => id switch
        {
            "cull" => "--series-1",
            "queue" => "--series-2",
            "opaque" => "--event-1",
            "transparent" => "--event-2",
            "rt_draw" => "--series-1",
            "rt_ui" => "--event-1",
            "rt_gpu" => "--series-2",
            "rt_draw_wait" => "--event-4",
            "render_other" => "--event-3",
            _ => "--text-muted",
        };

        /// <summary>Colour per CPU category id: follows the category, never its rank. "other" is grey.</summary>
        internal static string CpuColorVar(string id) => id switch
        {
            "scripts" => "--series-1",
            "render" => "--series-2",
            "ui" => "--event-1",
            "physics" => "--event-2",
            "anim" => "--event-3",
            "loading" => "--event-4",
            "wait" => "--event-5",
            "editor" => "--axis",
            _ => "--text-muted",
        };

        static void CpuRow(StringBuilder sb, CpuCategoryStats c, string? colorVar)
        {
            sb.Append("<tr><td>");
            if (colorVar != null)
                sb.Append("<i class=\"key\" style=\"background:var(").Append(colorVar).Append(")\"></i>");
            sb.Append(E(c.Label)).Append("</td><td class=\"num\">").Append(F(c.AvgMs, "0.00")).Append("</td><td class=\"num\">").Append(F(c.P95Ms, "0.00"))
                .Append("</td><td class=\"num\">").Append(F(c.MaxMs, "0.0")).Append("</td><td class=\"num\">").Append(F(c.SharePercent, "0")).Append("%</td></tr>");
        }

        static void RenderRow(StringBuilder sb, string name, CounterSummary? c)
        {
            if (c == null)
                return;
            sb.Append("<tr><td>").Append(E(name)).Append("</td><td class=\"num\">").Append(F(c.Min, "#,0")).Append("</td><td class=\"num\">")
                .Append(F(c.Avg, "#,0")).Append("</td><td class=\"num\">").Append(F(c.P95, "#,0")).Append("</td><td class=\"num\">")
                .Append(F(c.Max, "#,0")).Append("</td></tr>");
        }

        static string ChartData(AnalysisResult r, FrameTable? frames, IReadOnlyList<ChartEvent>? events, IReadOnlyList<string>? eventIds)
        {
            // Marker colour follows the config entry (in config order), never the event's rank; only entries that occur
            // get a colour and a legend item.
            var list = events ?? Array.Empty<ChartEvent>();
            string EntryOf(ChartEvent e) => eventIds != null ? ChartEvents.MatchingEntry(e.Id, eventIds) ?? e.Id : e.Id;
            var occurring = list.Select(EntryOf).ToHashSet(StringComparer.Ordinal);
            var categories = (eventIds ?? list.Select(e => e.Id).Distinct().ToList()).Where(occurring.Contains).ToList();
            var markers = list.Select(e => new object[] { R(e.Time), categories.IndexOf(EntryOf(e)), e.Label }).ToList();

            // Every frame used for statistics (the page downsamples what is visible), and the Jank frames [t, dt, kind].
            var ft = new List<double>();
            var fdt = new List<double>();
            var jankPoints = new List<double[]>();
            // [second, GPU ms avg, frame time avg]
            var gpuPoints = new List<double?[]>();
            if (frames != null && frames.Count > 0)
            {
                var t = frames.Column("t");
                var dt = frames.Column("dt_ms");
                var gpu = frames.Column("gpu_ms");
                var kinds = JankDetector.Classify(dt, frames.Flags);
                var included = Enumerable.Range(0, frames.Count)
                    .Where(i => (frames.Flags[i] & FrameFlagBits.ExcludedMask) == 0 && !double.IsNaN(dt[i]) && !double.IsNaN(t[i])).ToArray();
                foreach (var i in included)
                {
                    ft.Add(Math.Round(t[i], 3));
                    fdt.Add(Math.Round(dt[i], 2));
                    if (kinds[i] != JankDetector.None)
                        jankPoints.Add(new[] { Math.Round(t[i], 3), Math.Round(dt[i], 2), kinds[i] });
                }
                foreach (var g in included.GroupBy(i => Math.Floor(t[i])))
                {
                    var gv = g.Select(i => gpu[i]).Where(x => !double.IsNaN(x) && x > 0).ToList();
                    gpuPoints.Add(new double?[] { g.Key, gv.Count > 0 ? R(gv.Average()) : null, R(g.Average(i => dt[i])) });
                }
            }

            var payload = new
            {
                ft = new { t = ft, dt = fdt },
                maxPoints = MaxFramePoints,
                janks = jankPoints,
                gpu = gpuPoints.Any(p => p[1] != null) ? gpuPoints : null,
                // [t, fps, managed, system, alloc/frame, draws, batches, tris, gpubusy, janks, bigJanks, stutter %, jank ms, frame ms, alloc max KB]
                timeline = r.Timeline.Select(p => new double?[]
                {
                    p.Time, p.Fps, p.ManagedHeapMB, p.SystemUsedMB, p.GcAllocKBPerFrame, p.DrawCalls, p.Batches, p.Triangles, p.GpuBusyPct,
                    p.Janks, p.BigJanks, p.StutterPercent, p.JankMs, p.FrameMs, p.GcAllocMaxKB,
                }),
                events = markers,
                eventCategories = categories,
                // [t, battery °C, status, headroom]
                thermal = r.Thermal?.Points.Select(p => new double?[] { p.Time, p.BatteryC, p.Status, p.Headroom }),
                thermalNames = Analyzer.ThermalStatusNames,
                cpuMain = CpuMainStack(r),
                cpuRender = RenderThreadStack(r),
                loops = r.Loops?.Points.Where(p => !p.Failed)
                    .Select(p => new double?[] { p.Loop, p.SystemUsedMB ?? p.TotalReservedMB ?? p.ManagedHeapMB, p.ManagedHeapMB }),
                // [t, app cpu, total cpu, pss, rss, swap, ram %, java, native, graphics, code, stack, other, system, mA, V, mW, charging 0/1, battery %, vss]
                sys = r.System?.Points.Select(p => new double?[]
                {
                    p.Time, p.AppCpuPct, p.TotalCpuPct, p.PssMB, p.RssMB, p.SwapMB, p.RamUsedPct, p.JavaMB, p.NativeMB, p.GraphicsMB, p.CodeMB,
                    p.StackMB, p.OtherMB, p.SystemMB, p.CurrentMA, p.VoltageV, p.PowerMW, p.Charging is { } c ? (c ? 1 : 0) : null, p.BatteryPct, p.VssMB,
                }),
                cores = r.System?.Cores,
                // [t, MHz of core 0, core 1, ...]
                cpuMhz = r.System?.Points.Where(p => p.CpuMhz != null).Select(p => new double?[] { p.Time }.Concat(p.CpuMhz!.Select(v => (double?)v))),
                // [t, total cpu %, gpu busy %, gpu MHz] read over adb
                host = r.System?.Host.Select(h => new double?[] { h.Time, h.TotalCpuPct, h.GpuBusyPct, h.GpuMhz }),
                memStack = MemoryStack(r),
                // why each chart tab may be empty and how to get it; the script shows it on tabs without data
                na = ChartReasons(r),
            };
            // Default encoder escapes '<', so the JSON cannot close the script element.
            return JsonSerializer.Serialize(payload, EmbedJson);
        }

        /// <summary>
        /// Memory split like Unity's Memory Profiler, per second: Native = Total Reserved − Managed − Graphics, Managed =
        /// GC reserved (managed heap when absent), Graphics = Gfx used, Untracked = Resident − Total Reserved, where
        /// Resident is the PSS of the system monitor (nearest sample within 2 s) or else Unity's System Used Memory.
        /// Rows [t, native, managed, graphics, untracked]; alloc [t, total reserved]; resident [t, MB]. Null without Total Reserved.
        /// </summary>
        internal static object? MemoryStack(AnalysisResult r)
        {
            var seconds = r.Timeline.Where(p => p.TotalReservedMB != null).ToList();
            if (seconds.Count == 0)
                return null;
            var pss = r.System?.Points.Where(p => p.PssMB != null).ToList() ?? new List<SystemPoint>();
            var usePss = pss.Count > 0;
            var rows = new List<double?[]>();
            var alloc = new List<double?[]>();
            var resident = new List<double?[]>();
            var k = 0;
            foreach (var p in seconds)
            {
                var reserved = p.TotalReservedMB!.Value;
                var managed = p.GcReservedMB ?? p.ManagedHeapMB ?? 0;
                var graphics = p.GfxUsedMB ?? 0;
                var native = Math.Max(0, reserved - managed - graphics);
                double? res = null;
                if (usePss)
                {
                    while (k + 1 < pss.Count && Math.Abs(pss[k + 1].Time - p.Time) <= Math.Abs(pss[k].Time - p.Time))
                        k++;
                    if (Math.Abs(pss[k].Time - p.Time) <= 2)
                        res = pss[k].PssMB;
                }
                else
                    res = p.SystemUsedMB;
                rows.Add(new double?[] { p.Time, R(native), R(managed), R(graphics), res is { } v ? R(Math.Max(0, v - reserved)) : null });
                alloc.Add(new double?[] { p.Time, R(reserved) });
                if (res != null)
                    resident.Add(new double?[] { p.Time, res });
            }
            return new
            {
                rows,
                alloc,
                resident,
                residentSource = resident.Count == 0 ? null : usePss ? "PSS" : "System Used (Unity)",
                hasGraphics = seconds.Any(p => p.GfxUsedMB != null),
            };
        }

        /// <summary>A stacked band: colour variable, lightened toward the background by <paramref name="Shade"/> (0..1).</summary>
        internal sealed record StackCat(string Id, string Label, string Color, double Shade);

        /// <summary>
        /// Render-thread items per second. With thread CPU time, "driver executes draw calls" becomes two bands: the
        /// driver working and the driver waiting (mostly on the GPU); a second without a split keeps it all as work.
        /// </summary>
        static object? RenderThreadStack(AnalysisResult r)
        {
            if (r.RenderCpu is not { RenderThread.Count: > 0 } rc)
                return null;
            var drawIndex = rc.RenderThread.FindIndex(c => c.Id == "rt_draw");
            if (r.ThreadTime == null || drawIndex < 0)
            {
                return new
                {
                    cats = rc.RenderThread.Select(c => new StackCat(c.Id, c.Label, RenderColorVar(c.Id), 0)),
                    rows = r.Timeline.Where(p => p.RenderThreadMs != null).Select(p => new double?[] { p.Time }.Concat(p.RenderThreadMs!)),
                };
            }
            var cats = new List<StackCat>();
            for (var k = 0; k < rc.RenderThread.Count; k++)
            {
                var c = rc.RenderThread[k];
                if (k != drawIndex)
                {
                    cats.Add(new StackCat(c.Id, c.Label, RenderColorVar(c.Id), 0));
                    continue;
                }
                cats.Add(new StackCat("rt_draw_work", "Driver làm việc (CPU)", RenderColorVar("rt_draw"), 0));
                cats.Add(new StackCat("rt_draw_wait", "Chờ trong driver (phần lớn chờ GPU, ước tính)", RenderColorVar("rt_draw_wait"), 0));
            }
            var rows = r.Timeline.Where(p => p.RenderThreadMs != null).Select(p =>
            {
                var row = new List<double?> { p.Time };
                for (var k = 0; k < p.RenderThreadMs!.Length; k++)
                {
                    if (k != drawIndex)
                    {
                        row.Add(p.RenderThreadMs[k]);
                        continue;
                    }
                    var draw = p.RenderThreadMs[k];
                    if (draw != null && p.DriverWaitMs is { } wait)
                    {
                        var w = Math.Min(wait, draw.Value);
                        row.Add(R(draw.Value - w));
                        row.Add(R(w));
                    }
                    else
                    {
                        row.Add(draw);
                        row.Add(null);
                    }
                }
                return row;
            });
            return new { cats, rows };
        }

        /// <summary>
        /// Main-thread CPU categories per second, with the Rendering category replaced by its render breakdown (culling,
        /// queue, opaque, transparent, rest), which adds up to it. Seconds without the breakdown put the whole category in
        /// the last band. Null without CPU categories.
        /// </summary>
        internal static object? CpuMainStack(AnalysisResult r)
        {
            if (r.Cpu is not { } cpu || cpu.Categories.Count == 0)
                return null;
            var renderIdx = cpu.Categories.FindIndex(c => c.Id == "render");
            var sub = renderIdx >= 0 && r.RenderCpu is { Main.Count: > 0 } rc ? rc.Main : null;
            var cats = new List<StackCat>();
            for (var k = 0; k < cpu.Categories.Count; k++)
            {
                var c = cpu.Categories[k];
                if (k == renderIdx && sub != null)
                    cats.AddRange(sub.Select((s, j) => new StackCat(s.Id, "Rendering · " + s.Label, "--series-2", R(0.7 * j / sub.Count))));
                else
                    cats.Add(new StackCat(c.Id, c.Label, CpuColorVar(c.Id), 0));
            }
            var rows = r.Timeline.Where(p => p.CpuMs != null).Select(p =>
            {
                var row = new List<double?> { p.Time };
                for (var k = 0; k < cpu.Categories.Count; k++)
                {
                    var v = k < p.CpuMs!.Length ? p.CpuMs[k] : null;
                    if (k != renderIdx || sub == null)
                        row.Add(v);
                    else if (p.RenderMainMs is { } rm && rm.Length == sub.Count)
                        row.AddRange(rm);
                    else
                    {
                        row.AddRange(Enumerable.Repeat<double?>(0, sub.Count - 1));
                        row.Add(v);
                    }
                }
                return row;
            });
            return new { cats, rows };
        }

        static string VerdictBadge(AnalysisResult r) => r.Verdict switch
        {
            Verdicts.Pass => "<p class=\"verdict good\">✔ ĐẠT budget</p>",
            Verdicts.Fail => $"<p class=\"verdict critical\">✖ KHÔNG ĐẠT budget — {r.Budget?.Failed} chỉ số vượt ngưỡng</p>",
            _ => "<p class=\"verdict neutral\">Chưa chấm budget</p>",
        };

        static string StatusCell(string status) => status switch
        {
            CheckStatus.Pass => "<span class=\"good\">✔ đạt</span>",
            CheckStatus.Fail => "<span class=\"critical\">✖ không đạt</span>",
            _ => "<span class=\"muted\">– bỏ qua</span>",
        };

        /// <summary>
        /// Opens one collapsible report section (everything after the summary tiles) and records it for the side table of
        /// contents. The inner &lt;section&gt; keeps the content markup unchanged; close with <see cref="EndSec"/>.
        /// </summary>
        /// <summary>GPU root-cause sweep: one row per switched-off feature, biggest saving first, with a bar.</summary>
        static void GpuSweepSection(StringBuilder sb, List<(string Id, string Title)> toc, GpuSweepResult s)
        {
            var byGpu = s.Basis == "gpuBusy";
            Sec(sb, toc, "gpu-sweep", "Nguyên nhân GPU", open: true);
            sb.Append("<p class=\"muted\">Kịch bản tắt lần lượt từng thứ trên cùng một màn và so với baseline. Thứ nào tắt đi làm ")
              .Append(byGpu ? "GPU bận % giảm" : "frame time giảm").Append(" nhiều nhất là thứ GPU tốn nhiều nhất. ✔ = vượt ngưỡng nhiễu (")
              .Append(byGpu ? F(s.NoiseGpuBusyPct) + " điểm" : F(s.NoiseFrameMs, "0.00") + " ms")
              .Append(", gấp đôi độ trôi giữa baseline đầu và cuối). Các nhóm có thể chồng nhau nên không cộng các dòng.</p>");
            sb.Append("<p>Baseline: GPU bận <b>").Append(F(s.BaselineGpuBusyPct)).Append(" %</b> · FPS ").Append(F(s.BaselineFps))
              .Append(" · draw call ").Append(F(s.BaselineDrawCalls, "0")).Append(" · tris ").Append(F(s.BaselineTriangles, "#,0"))
              .Append(" · trôi GPU ").Append(F(s.DriftGpuBusyPct)).Append(" điểm</p>");
            foreach (var note in s.Notes)
                sb.Append("<p class=\"warn\">").Append(E(note)).Append("</p>");

            var max = s.Rows.Select(x => byGpu ? -(x.GpuBusyDelta ?? 0) : -(x.FrameMsDelta ?? 0)).DefaultIfEmpty(0).Max();
            sb.Append("<div class=\"tw\"><table><thead><tr><th>#</th><th>Tắt / ẩn</th><th>Mức giảm</th><th class=\"num\">GPU bận %</th><th class=\"num\">Δ GPU</th><th class=\"num\">% tải GPU</th><th class=\"num\">FPS</th><th class=\"num\">Δ frame ms</th><th class=\"num\">Δ draw call</th><th class=\"num\">Δ tris</th><th>Nghĩa là</th></tr></thead><tbody>");
            var i = 0;
            foreach (var row in s.Rows)
            {
                var saving = byGpu ? -(row.GpuBusyDelta ?? 0) : -(row.FrameMsDelta ?? 0);
                var width = max > 0 && saving > 0 ? Math.Round(saving / max * 100) : 0;
                var color = row.Significant ? "var(--series-1)" : "var(--axis)";
                sb.Append("<tr><td>").Append(++i).Append("</td><td>").Append(E(row.Label)).Append(row.Significant ? " ✔" : "")
                  .Append(row.Failed ? " <span class=\"critical\">(lỗi)</span>" : "")
                  .Append("</td><td style=\"min-width:90px\"><div style=\"height:10px;border-radius:3px;background:").Append(color)
                  .Append(";width:").Append(width.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append("%\"></div></td><td class=\"num\">")
                  .Append(F(row.GpuBusyPct)).Append("</td><td class=\"num\">").Append(F(row.GpuBusyDelta)).Append("</td><td class=\"num\">")
                  .Append(F(row.GpuShareOfLoadPct, "0")).Append("</td><td class=\"num\">").Append(F(row.Fps)).Append("</td><td class=\"num\">")
                  .Append(F(row.FrameMsDelta, "0.00")).Append("</td><td class=\"num\">").Append(F(row.DrawCallsDelta, "0")).Append("</td><td class=\"num\">")
                  .Append(F(row.TrianglesDelta, "#,0")).Append("</td><td class=\"note\">").Append(E(row.Meaning)).Append("</td></tr>");
            }
            sb.Append("</tbody></table></div>").Append(EndSec);
        }

        static void Sec(StringBuilder sb, List<(string Id, string Title)> toc, string id, string title, bool open = false)
        {
            toc.Add((id, title));
            sb.Append("<details class=\"sec\" id=\"sec-").Append(id).Append('"').Append(open ? " open" : "")
                .Append("><summary><h2>").Append(TitleHtml(title)).Append("</h2></summary><section>");
        }

        /// <summary>Section titles are fixed Vietnamese text: escape markup only, keep letters readable in the source.</summary>
        static string TitleHtml(string title) => title.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

        const string EndSec = "</section></details>";

        /// <summary>Side table of contents: a link per section; the script opens the section before scrolling to it.</summary>
        static void Toc(StringBuilder sb, List<(string Id, string Title)> toc)
        {
            sb.Append("<nav class=\"toc\" aria-label=\"Mục lục\"><div class=\"toc-title\">Mục lục</div><ol>");
            sb.Append("<li><a href=\"#top\">Tóm tắt</a></li>");
            foreach (var (id, title) in toc)
                sb.Append("<li><a href=\"#sec-").Append(id).Append("\">").Append(TitleHtml(title)).Append("</a></li>");
            sb.Append("</ol><div class=\"toc-actions\"><button type=\"button\" data-toc=\"open\">Mở tất cả</button>")
                .Append("<button type=\"button\" data-toc=\"close\">Đóng tất cả</button></div></nav>");
        }

        static void Tile(StringBuilder sb, string label, string value, string? unit, string? hint = null) =>
            sb.Append("<div class=\"tile\"><div class=\"tile-label\">").Append(E(label)).Append("</div><div class=\"tile-value\">")
                .Append(E(value)).Append(unit != null ? "<span class=\"unit\"> " + E(unit) + "</span>" : "").Append("</div>")
                .Append(hint != null ? "<div class=\"tile-hint\">" + E(hint) + "</div>" : "").Append("</div>");

        static void Fig(StringBuilder sb, string id, string title, string summary) =>
            sb.Append("<figure class=\"chart\" data-chart=\"").Append(id).Append("\"><figcaption><strong>").Append(title).Append("</strong> — ").Append(summary).Append("</figcaption></figure>");

        static string E(string? s) => WebUtility.HtmlEncode(s ?? "—");

        const string Css = """
            .viz-root{color-scheme:light;--surface-0:#f4f3f0;--surface-1:#fcfcfb;--text-primary:#0b0b0b;--text-secondary:#52514e;--text-muted:#76756f;--grid:#e3e2dd;--axis:#b9b8b1;--series-1:#2a78d6;--series-2:#eb6834;--series-3:#1baf7a;--event-1:#1baf7a;--event-2:#eda100;--event-3:#e87ba4;--event-4:#008300;--event-5:#6250d6;--good:#0ca30c;--warning:#fab219;--serious:#ec835a;--critical:#d03b3b}
            @media (prefers-color-scheme:dark){:root:where(:not([data-theme="light"])) .viz-root{color-scheme:dark;--surface-0:#121211;--surface-1:#1a1a19;--text-primary:#f0efec;--text-secondary:#c3c2b7;--text-muted:#9a998f;--grid:#2c2c2a;--axis:#4a4a46;--series-1:#3987e5;--series-2:#d95926;--series-3:#199e70;--event-1:#199e70;--event-2:#c98500;--event-3:#d55181;--event-4:#008300;--event-5:#9085e9}}
            :root[data-theme="dark"] .viz-root{color-scheme:dark;--surface-0:#121211;--surface-1:#1a1a19;--text-primary:#f0efec;--text-secondary:#c3c2b7;--text-muted:#9a998f;--grid:#2c2c2a;--axis:#4a4a46;--series-1:#3987e5;--series-2:#d95926;--series-3:#199e70;--event-1:#199e70;--event-2:#c98500;--event-3:#d55181;--event-4:#008300;--event-5:#9085e9}
            *{box-sizing:border-box}
            body{margin:0;background:#f4f3f0;font:14px/1.5 system-ui,-apple-system,"Segoe UI",Roboto,sans-serif}
            @media (prefers-color-scheme:dark){body{background:#121211}}
            .viz-root{background:var(--surface-0);color:var(--text-primary);max-width:1360px;margin:0 auto;padding:24px 16px 48px;display:grid;grid-template-columns:220px minmax(0,1fr);gap:24px;align-items:start}
            .content{grid-column:2;grid-row:1;min-width:0}
            .toc{grid-column:1;grid-row:1;position:sticky;top:16px;max-height:calc(100vh - 32px);overflow-y:auto;font-size:13px;background:var(--surface-1);border:1px solid var(--grid);border-radius:8px;padding:10px 0}
            .toc-title{font-weight:600;color:var(--text-secondary);font-size:12px;text-transform:uppercase;letter-spacing:.04em;padding:0 14px 6px}
            .toc ol{list-style:none;margin:0;padding:0}.toc a{display:block;padding:5px 14px;color:var(--text-secondary);text-decoration:none;border-left:3px solid transparent}
            .toc a:hover{color:var(--text-primary);background:var(--surface-0)}.toc a.active{color:var(--text-primary);border-left-color:var(--series-1);font-weight:600}
            .toc-actions{display:flex;gap:6px;padding:8px 14px 0;border-top:1px solid var(--grid);margin-top:6px}
            .toc-actions button{font:inherit;font-size:12px;color:var(--text-secondary);background:var(--surface-0);border:1px solid var(--grid);border-radius:6px;padding:4px 8px;cursor:pointer}
            .toc a:focus-visible,.toc-actions button:focus-visible,details.sec>summary:focus-visible{outline:2px solid var(--series-1);outline-offset:1px}
            @media (max-width:820px){.viz-root{grid-template-columns:minmax(0,1fr)}.content{grid-column:1;grid-row:2}.toc{grid-column:1;grid-row:1;position:static;max-height:none}}
            details.sec{margin:12px 0 0;background:var(--surface-1);border:1px solid var(--grid);border-radius:8px;scroll-margin-top:16px}
            details.sec>summary{list-style:none;display:flex;align-items:center;gap:8px;padding:10px 14px;color:var(--text-primary)}
            details.sec>summary::-webkit-details-marker{display:none}
            details.sec>summary::before{content:"▸";color:var(--text-muted);display:inline-block;transition:transform .15s}
            details.sec[open]>summary::before{transform:rotate(90deg)}
            details.sec>summary h2{margin:0;font-size:16px}
            details.sec>section{padding:0 14px 14px}
            details.sec .tw,details.sec .chart,details.sec .issues li{background:var(--surface-0)}
            #top{scroll-margin-top:16px}
            .mlegend{flex-wrap:wrap;margin:6px 0 8px}
            .memscroll{max-height:560px;overflow-y:auto;background:var(--surface-0);border:1px solid var(--grid);border-radius:8px;padding:0 12px 8px}
            .memscroll:focus-visible{outline:2px solid var(--series-1);outline-offset:1px}
            .memscroll details.mtype{margin:0;border-bottom:1px solid var(--grid)}.memscroll details.mtype:last-child{border-bottom:0}
            .mtype-head{position:sticky;top:0;z-index:1;background:var(--surface-0);padding:9px 0;font-size:13px;list-style:none;display:flex;flex-wrap:wrap;align-items:baseline;gap:4px 12px;color:var(--text-primary)}
            .mtype-head::-webkit-details-marker{display:none}
            .mtype-head::before{content:"▸";color:var(--text-muted);display:inline-block;transition:transform .15s}
            details.mtype[open]>.mtype-head::before{transform:rotate(90deg)}details.mtype[open]>.mtype-head{border-bottom:1px solid var(--grid)}
            .mtype-head strong{flex:1 1 200px;overflow-wrap:anywhere}.mtype-size{font-weight:600;font-variant-numeric:tabular-nums}
            .mtype-trend{margin:6px 0 2px}
            table.memsum td.meaning{color:var(--text-secondary);font-size:12px;min-width:240px}
            .mitem{display:grid;grid-template-columns:minmax(120px,32%) minmax(0,1fr);gap:12px;padding:6px 0;border-bottom:1px solid var(--grid);align-items:center}
            .mtype .mitem:last-child{border-bottom:0}
            .mname{font-size:13px;overflow-wrap:anywhere}
            .mbars{display:flex;flex-direction:column;gap:2px}
            .mbar-line{display:flex;align-items:center;gap:8px;min-height:10px;cursor:default}
            .mtrack{flex:1;min-width:0}
            .mbar{display:block;height:8px;border-radius:0 4px 4px 0}
            .mval{flex:none;width:64px;text-align:right;font-size:11px;color:var(--text-muted);font-variant-numeric:tabular-nums;white-space:nowrap}
            @media (max-width:600px){.mitem{grid-template-columns:minmax(0,1fr)}}
            h1{font-size:22px;margin:0 0 4px}h2{font-size:16px;margin:28px 0 10px}
            .muted{color:var(--text-muted)}.banner{border-radius:6px;padding:8px 12px;margin:8px 0;color:var(--text-primary)}.banner ul{margin:4px 0 0 18px;padding:0}.banner-blocked{border-left:4px solid var(--critical);background:rgba(208,59,59,.12)}.banner-caution{border-left:4px solid var(--warning);background:rgba(250,178,25,.14)}.note{font-size:12px}.warn{color:var(--text-primary);border-left:3px solid var(--warning);padding-left:8px}
            .verdict{display:inline-block;margin:8px 0 0;padding:4px 10px;border-radius:6px;font-weight:600;background:var(--surface-1);border:1px solid var(--grid)}
            .good{color:var(--good)}.critical{color:var(--critical)}.neutral{color:var(--text-secondary)}
            .tiles{display:grid;grid-template-columns:repeat(auto-fit,minmax(150px,1fr));gap:10px;margin-top:18px}
            .tile{background:var(--surface-1);border:1px solid var(--grid);border-radius:8px;padding:10px 12px}
            .tile-label{color:var(--text-secondary);font-size:12px}.tile-value{font-size:22px;font-weight:600;font-variant-numeric:tabular-nums}.unit{font-size:12px;font-weight:400;color:var(--text-muted)}
            .issues{list-style:none;padding:0;margin:0}.issues li{background:var(--surface-1);border:1px solid var(--grid);border-radius:8px;padding:8px 12px;margin-bottom:6px}
            .sev{display:inline-block;font-size:11px;padding:1px 6px;border-radius:4px;border:1px solid var(--axis);color:var(--text-secondary);text-transform:uppercase}
            .sev-high{border-color:var(--critical);color:var(--critical)}.sev-medium{border-color:var(--serious)}
            .tw{overflow-x:auto;background:var(--surface-1);border:1px solid var(--grid);border-radius:8px}
            table{width:100%;border-collapse:collapse}tbody tr:last-child>*{border-bottom:0}
            th,td{padding:6px 10px;border-bottom:1px solid var(--grid);text-align:left;vertical-align:top}thead th{color:var(--text-secondary);font-weight:600;font-size:12px}
            tbody th{font-weight:400;color:var(--text-secondary);white-space:nowrap}.num{text-align:right;font-variant-numeric:tabular-nums}
            td.better{color:var(--good)}td.worse{color:var(--critical)}
            .chart{margin:0 0 16px;background:var(--surface-1);border:1px solid var(--grid);border-radius:8px;padding:10px 12px}
            figcaption{color:var(--text-secondary);font-size:12px;margin-bottom:6px}
            .chart svg{display:block;width:100%;height:auto;touch-action:pan-y}
            .chart .gridline{stroke:var(--grid);stroke-width:1}.chart .axis-label{fill:var(--text-muted);font-size:11px;font-variant-numeric:tabular-nums}
            .chart .ln{fill:none;stroke-width:2;stroke-linejoin:round}.chart .ln.thin{stroke-width:1.5}.chart .ln.dash{stroke-dasharray:6 3}
            .chart .dot{stroke:var(--surface-1);stroke-width:2}
            .cstats-w{overflow-x:auto;margin:0 0 6px}
            .cdesc{margin:2px 0 10px;padding-left:18px;font-size:13px;line-height:1.45;color:var(--text-secondary);max-width:110ch}.cdesc li{margin:2px 0}.cdesc strong{color:var(--text-primary);font-weight:600}
            .tile-hint{margin-top:4px;font-size:11.5px;line-height:1.35;color:var(--text-muted)}
            table.cstats{width:auto;font-size:12px}.cstats th,.cstats td{padding:2px 10px 2px 0;border-bottom:0;white-space:nowrap}
            .cstats td.num,.cstats th.num{padding-left:14px}.cstats td:first-child{color:var(--text-secondary)}.cstats tbody tr:first-child td{font-weight:600;color:var(--text-primary)}
            .chips{display:flex;flex-wrap:wrap;gap:4px 18px;font-size:12px;color:var(--text-secondary);margin:0 0 6px}.chips strong{color:var(--text-primary);font-variant-numeric:tabular-nums}
            .ctabs{display:flex;flex-wrap:wrap;gap:6px;margin:0 0 8px}
            .ctab,.rreset{font:inherit;font-size:12px;color:var(--text-secondary);background:var(--surface-1);border:1px solid var(--grid);border-radius:999px;padding:4px 12px;min-height:28px;cursor:pointer}
            .ctab[aria-pressed="true"]{color:var(--text-primary);border-color:var(--series-1);font-weight:600}
            .ctab.na{border-style:dashed;color:var(--text-muted)}
            .na-chart{margin:8px 0;padding:12px 14px;border:1px dashed var(--grid);border-radius:8px;background:var(--surface-0)}
            .na-chart p{margin:4px 0}
            .na-chart .na-title{font-weight:600;color:var(--text-secondary)}
            .sub-chart{margin:14px 0 2px;font-size:13px;font-weight:600;color:var(--text-secondary)}
            .conf{display:inline-block;padding:1px 8px;border-radius:10px;font-size:12px;white-space:nowrap}
            .conf.sure{background:rgba(208,59,59,.12);color:var(--critical)}
            .conf.maybe{background:rgba(250,178,25,.18);color:#8a5a00}
            .conf.fact{background:var(--surface-0);color:var(--text-secondary)}
            .ctab:focus-visible,.rreset:focus-visible{outline:2px solid var(--series-1);outline-offset:1px}
            .range{margin-top:4px}
            .rtrack{position:relative;height:24px;margin:0 1.2% 0 4.8%}
            .rtrack::before{content:"";position:absolute;left:0;right:0;top:10px;height:4px;border-radius:2px;background:var(--grid)}
            .rsel{position:absolute;top:10px;height:4px;border-radius:2px;background:var(--series-1)}
            .rtrack input{position:absolute;left:-7px;width:calc(100% + 14px);top:0;height:24px;margin:0;background:none;pointer-events:none;-webkit-appearance:none;appearance:none}
            .rtrack input::-webkit-slider-runnable-track{background:none;height:24px}.rtrack input::-moz-range-track{background:none}
            .rtrack input::-webkit-slider-thumb{pointer-events:auto;-webkit-appearance:none;appearance:none;width:14px;height:22px;margin-top:1px;border-radius:4px;background:var(--surface-1);border:2px solid var(--series-1);cursor:ew-resize}
            .rtrack input::-moz-range-thumb{pointer-events:auto;width:10px;height:18px;border-radius:4px;background:var(--surface-1);border:2px solid var(--series-1);cursor:ew-resize}
            .rtrack input:focus-visible::-webkit-slider-thumb{outline:2px solid var(--text-primary);outline-offset:1px}
            .rtrack input:focus-visible::-moz-range-thumb{outline:2px solid var(--text-primary);outline-offset:1px}
            .rmeta{display:flex;align-items:center;gap:10px;margin:2px 1.2% 0 4.8%;min-height:28px}
            .rlabel{font-size:12px;color:var(--text-secondary);font-variant-numeric:tabular-nums}
            .chart .evt{stroke-width:1;opacity:.55}.chart .evt-dot{stroke:var(--surface-1);stroke-width:1.5}
            .chart .area{stroke:var(--surface-1);stroke-width:.5}
            .chart .band{fill:var(--serious);opacity:.16}
            .chart .evt-neutral{stroke:var(--text-primary);stroke-width:1;stroke-dasharray:3 3;opacity:.45}
            .key{display:inline-block;width:8px;height:8px;border-radius:2px;margin-right:6px}
            #event-legend{flex-wrap:wrap;gap:6px;margin:0 0 10px;align-items:center}
            .ev-toggle,.ev-all{font:inherit;font-size:12px;color:var(--text-secondary);background:var(--surface-1);border:1px solid var(--grid);border-radius:999px;padding:6px 10px;min-height:32px;cursor:pointer}
            .ev-toggle[aria-pressed="false"]{color:var(--text-muted);text-decoration:line-through;opacity:.6}.ev-toggle[aria-pressed="false"] i{background:var(--text-muted)!important}
            .ev-all{color:var(--text-muted)}.ev-toggle:focus-visible,.ev-all:focus-visible{outline:2px solid var(--series-1);outline-offset:1px}
            .chart .ref{stroke:var(--text-secondary);stroke-width:1;stroke-dasharray:4 4}.chart .ref-label{fill:var(--text-secondary);font-size:11px}
            .chart .direct-label{fill:var(--text-secondary);font-size:11px;paint-order:stroke;stroke:var(--surface-1);stroke-width:3px}
            .chart .cross{stroke:var(--text-muted);stroke-width:1}
            .legend{display:flex;flex-wrap:wrap;gap:4px 14px;font-size:12px;color:var(--text-secondary);margin-top:4px}.legend i{display:inline-block;width:10px;height:10px;border-radius:2px;margin-right:5px;vertical-align:-1px}
            .tip{position:fixed;pointer-events:none;background:var(--surface-1,#fff);color:var(--text-primary,#000);border:1px solid var(--axis,#999);border-radius:6px;padding:6px 8px;font-size:12px;box-shadow:0 2px 8px rgba(0,0,0,.15);z-index:10}
            .tip strong{font-variant-numeric:tabular-nums}
            details{margin-top:24px}summary{cursor:pointer;color:var(--text-secondary)}details table{margin-top:8px}
            pre{white-space:pre-wrap;word-break:break-word;font-size:12px;margin:4px 0 0;color:var(--text-secondary)}
            footer{margin-top:32px;font-size:12px}
            .err{color:var(--critical)}.errlist{margin:0 0 10px;padding-left:18px}.errlist li{margin:3px 0;font-weight:600}
            table.errtable td{vertical-align:top}details.stack{margin:4px 0 0}details.stack summary{font-size:12px}
            .tile.na{border-style:dashed}.tile.na .tile-value{color:var(--text-muted);display:block}.tile.na .na-tag{display:block}
            details.na-d{margin:0}details.na-d>summary{list-style:none;cursor:pointer}details.na-d>summary::-webkit-details-marker{display:none}
            .na-tag{font-size:11.5px;color:var(--text-muted);text-decoration:underline dotted}
            .na-body{margin-top:6px;font-size:12.5px;line-height:1.45;color:var(--text-secondary)}.na-body p{margin:4px 0}.na-body b{color:var(--text-primary)}
            details.na-line{margin:6px 0;padding:8px 12px;background:var(--surface-0);border:1px dashed var(--grid);border-radius:8px}
            .memcharts{display:grid;grid-template-columns:repeat(auto-fill,minmax(250px,1fr));gap:10px;margin:8px 0 14px}
            .memchart{background:var(--surface-0);border:1px solid var(--grid);border-radius:8px;padding:8px 10px}.memchart.main{border-color:var(--series-1)}
            .mc-head{display:flex;align-items:baseline;gap:8px;flex-wrap:wrap}.mc-label{font-size:12px;color:var(--text-secondary);flex:1}
            .mc-val{font-size:18px;font-weight:600;font-variant-numeric:tabular-nums}.mc-delta{font-size:12px;font-variant-numeric:tabular-nums}
            .mc-delta.up{color:var(--critical)}.mc-delta.down{color:var(--good)}.mc-note{font-size:11.5px;color:var(--text-muted);margin:2px 0 4px}
            .memchart svg{display:block;width:100%;height:auto}.memchart .mc-bar{fill:var(--series-1)}.memchart .gridline{stroke:var(--grid)}
            .memchart .mc-num{fill:var(--text-secondary);font-size:10px;font-variant-numeric:tabular-nums}.memchart .axis-label{fill:var(--text-muted);font-size:10px}.mc-axis{font-size:11px;color:var(--text-muted);margin-top:2px}
            table.probs td{vertical-align:top}table.probs td:first-child{white-space:nowrap}details.more{margin:6px 0 0}details.more .tw{margin-top:6px}
            """;

        // Line charts with a crosshair tooltip and event markers. All DOM text goes through textContent.
        const string Js = """
            (function(){
            // Table of contents: a link opens its section, then scrolls to it; the section in view is highlighted.
            const secs=[...document.querySelectorAll('details.sec')];
            const tocLinks=new Map([...document.querySelectorAll('.toc a')].map(a=>[a.getAttribute('href').slice(1),a]));
            const markActive=id=>{tocLinks.forEach(l=>l.classList.remove('active'));const l=tocLinks.get(id);if(l)l.classList.add('active');};
            const openTo=id=>{const t=document.getElementById(id);if(!t)return;if(t.tagName==='DETAILS')t.open=true;t.scrollIntoView({block:'start'});markActive(id);};
            tocLinks.forEach((a,id)=>a.addEventListener('click',e=>{e.preventDefault();openTo(id);try{history.replaceState(null,'','#'+id);}catch(x){}}));
            document.querySelectorAll('[data-toc]').forEach(b=>b.addEventListener('click',()=>secs.forEach(d=>d.open=b.dataset.toc==='open')));
            if(location.hash)openTo(decodeURIComponent(location.hash.slice(1)));
            if('IntersectionObserver' in window){const io=new IntersectionObserver(es=>es.forEach(en=>{if(en.isIntersecting)markActive(en.target.id);}),{rootMargin:'0px 0px -75% 0px'});secs.forEach(s=>io.observe(s));}
            const data=JSON.parse(document.getElementById('perf-data').textContent);
            const tip=document.getElementById('tip');
            const NS='http://www.w3.org/2000/svg';
            const W=1000,H=240,L=48,R=12,T=16,B=24;
            const el=(n,a,p)=>{const e=document.createElementNS(NS,n);for(const k in a)e.setAttribute(k,a[k]);if(p)p.appendChild(e);return e;};
            const fmt=(v,d)=>v==null?'—':Number(v).toFixed(d);
            function nice(max){if(!(max>0))return 1;const p=Math.pow(10,Math.floor(Math.log10(max)));const n=max/p;return (n<=1?1:n<=2?2:n<=5?5:10)*p;}
            const css=getComputedStyle(document.querySelector('.viz-root'));
            const cv=n=>css.getPropertyValue(n).trim();
            const series=cv('--series-1'),series2=cv('--series-2'),series3=cv('--series-3'),crit=cv('--critical'),muted=cv('--text-muted');
            // Four marker colours (aqua, yellow, magenta, violet); green is left out, it reads like aqua. Later entries are grey.
            const EV=[1,2,3,5].map(i=>cv('--event-'+i));
            const evColor=c=>c>=0&&c<EV.length?EV[c]:muted;
            const evs=data.events||[],cats=data.eventCategories||[];
            const legend=(host,items)=>{const lg=document.createElement('div');lg.className='legend';items.forEach(([c,label])=>{const s=document.createElement('span');const i=document.createElement('i');i.style.background=c;s.appendChild(i);s.appendChild(document.createTextNode(label));lg.appendChild(s);});host.appendChild(lg);};
            const evLegend=document.getElementById('event-legend');
            // Event toggles: hidden entries are remembered by name (per viewer, browser storage) and hidden on every chart.
            const HIDE_KEY='perfkit.report.hiddenEvents';
            let hiddenNames=[];try{hiddenNames=JSON.parse(localStorage.getItem(HIDE_KEY)||'[]');}catch(e){}
            const hid=new Set(cats.map((c,i)=>hiddenNames.includes(c)?i:-1).filter(i=>i>=0));
            const evStyle=document.createElement('style');document.head.appendChild(evStyle);
            const applyHidden=()=>{evStyle.textContent=[...hid].map(i=>'.viz-root [data-ev="'+i+'"]{display:none}').join('');
              try{const keep=hiddenNames.filter(n=>!cats.includes(n));localStorage.setItem(HIDE_KEY,JSON.stringify(keep.concat([...hid].map(i=>cats[i]))));}catch(e){}
              if(evLegend)evLegend.querySelectorAll('button[data-i]').forEach(b=>b.setAttribute('aria-pressed',String(!hid.has(+b.dataset.i))));};
            if(evLegend&&cats.length){
              cats.forEach((c,i)=>{const b=document.createElement('button');b.type='button';b.className='ev-toggle';b.dataset.i=i;
                const k=document.createElement('i');k.style.background=evColor(i);b.appendChild(k);b.appendChild(document.createTextNode(i<EV.length?c:c+' (xám)'));
                b.addEventListener('click',()=>{hid.has(i)?hid.delete(i):hid.add(i);applyHidden();});evLegend.appendChild(b);});
              [['Tất cả',()=>hid.clear()],['Không',()=>cats.forEach((c,i)=>hid.add(i))]].forEach(([t,f])=>{const b=document.createElement('button');b.type='button';b.className='ev-all';b.textContent=t;
                b.addEventListener('click',()=>{f();applyHidden();});evLegend.appendChild(b);});
            }
            applyHidden();
            const nearest=(pts,xv)=>{let lo=0,hi=pts.length-1;while(hi-lo>1){const m=(lo+hi)>>1;if(pts[m][0]<xv)lo=m;else hi=m;}return Math.abs(pts[lo][0]-xv)<Math.abs(pts[hi][0]-xv)?pts[lo]:pts[hi];};
            // m:ss on time axes; tenths when the visible range is short.
            const fmtT=(s,fine)=>{if(s==null||isNaN(s))return '—';const neg=s<0;s=Math.abs(s);const m=Math.floor(s/60);let x=s-m*60;const t=fine?x.toFixed(1):Math.floor(x).toString();return (neg?'-':'')+m+':'+(x<10?'0':'')+t;};
            // TB / p95 / p99 / max; percentiles interpolate between ranks like the analyzer.
            function pstats(vals){const v=vals.filter(x=>x!=null&&!isNaN(x)).sort((a,b)=>a-b);if(!v.length)return null;
              const q=p=>{const k=(v.length-1)*p,lo=Math.floor(k),hi=Math.ceil(k);return v[lo]+(v[hi]-v[lo])*(k-lo);};
              let s=0;for(const x of v)s+=x;return {avg:s/v.length,p95:q(.95),p99:q(.99),max:v[v.length-1]};}
            function statsTable(host,rows,unit,digits){
              const tb=document.createElement('table');tb.className='cstats';const h=tb.createTHead().insertRow();
              [unit||'','TB','p95','p99','max'].forEach((t,i)=>{const th=document.createElement('th');th.textContent=t;if(i)th.className='num';h.appendChild(th);});
              const b=tb.createTBody();
              rows.forEach(r=>{const tr=b.insertRow();const c0=tr.insertCell();if(r.color){const k=document.createElement('i');k.className='key';k.style.background=r.color;c0.appendChild(k);}
                c0.appendChild(document.createTextNode(r.name));['avg','p95','p99','max'].forEach(k=>{const c=tr.insertCell();c.className='num';c.textContent=r.st?fmt(r.st[k],digits):'—';});});
              const w=document.createElement('div');w.className='cstats-w';w.appendChild(tb);host.appendChild(w);}
            function chips(host,items){const d=document.createElement('div');d.className='chips';
              items.forEach(([label,value])=>{const s=document.createElement('span');s.appendChild(document.createTextNode(label+' '));const b=document.createElement('strong');b.textContent=value;s.appendChild(b);d.appendChild(s);});host.appendChild(d);}
            const noData=host=>{const m=document.createElement('p');m.className='muted';m.textContent='Không có dữ liệu trong khoảng này.';host.appendChild(m);};
            // Lighten a #rrggbb colour toward the chart background (stacked sub-bands of one category).
            const surf=cv('--surface-1');
            const hex=c=>/^#[0-9a-f]{6}$/i.test(c)?[1,3,5].map(i=>parseInt(c.slice(i,i+2),16)):null;
            const mix=(c,t)=>{const a=hex(c),b=hex(surf);if(!a||!b||!t)return c;return 'rgb('+a.map((v,i)=>Math.round(v+(b[i]-v)*t)).join(',')+')';};
            const catColor=c=>mix(cv(c.color)||muted,c.shade||0);
            // Shared time window: every time chart shows [view[0], view[1]] and recomputes its numbers for it.
            const tl=data.timeline||[];
            const FT=data.ft||{t:[],dt:[]};
            const ends=[FT.t[0],FT.t[FT.t.length-1],tl.length?tl[0][0]:null,tl.length?tl[tl.length-1][0]+1:null].filter(v=>v!=null);
            const T0=ends.length?Math.min(...ends):0, T1=ends.length?Math.max(Math.max(...ends),T0+1):1;
            let view=[T0,T1];
            const redraws=[],sliders=[];let raf=0;
            const setView=(a,b)=>{view=[Math.max(T0,a),Math.min(T1,b)];sliders.forEach(s=>s());
              // one redraw per frame while dragging; a hidden tab gets no animation frames, so draw right away there
              if(document.hidden){redraws.forEach(f=>f());return;}cancelAnimationFrame(raf);raf=requestAnimationFrame(()=>redraws.forEach(f=>f()));};
            const lowerBound=(arr,v)=>{let lo=0,hi=arr.length;while(lo<hi){const m=(lo+hi)>>1;if(arr[m]<v)lo=m+1;else hi=m;}return lo;};
            const inView=(pts,x0,x1)=>pts.filter(p=>p[0]>=x0&&p[0]<=x1);
            // Range slider under a time chart: two thumbs over one track, aligned with the plot area. All sliders move together.
            function slider(fig){
              const w=document.createElement('div');w.className='range';
              const tr=document.createElement('div');tr.className='rtrack';const sel=document.createElement('div');sel.className='rsel';tr.appendChild(sel);
              const step=(T1-T0)>600?1:0.1,gap=Math.min(2,(T1-T0)/10);
              const mk=label=>{const i=document.createElement('input');i.type='range';i.min=T0;i.max=T1;i.step=step;i.setAttribute('aria-label',label);tr.appendChild(i);return i;};
              const a=mk('Bắt đầu khoảng xem'),b=mk('Kết thúc khoảng xem');
              a.addEventListener('input',()=>setView(Math.min(+a.value,view[1]-gap),view[1]));
              b.addEventListener('input',()=>setView(view[0],Math.max(+b.value,view[0]+gap)));
              const meta=document.createElement('div');meta.className='rmeta';const lab=document.createElement('span');lab.className='rlabel';meta.appendChild(lab);
              const reset=document.createElement('button');reset.type='button';reset.className='rreset';reset.textContent='Xem toàn bộ';reset.addEventListener('click',()=>setView(T0,T1));meta.appendChild(reset);
              w.appendChild(tr);w.appendChild(meta);fig.appendChild(w);
              const sync=()=>{a.value=view[0];b.value=view[1];const p=v=>(v-T0)/(T1-T0)*100;sel.style.left=p(view[0])+'%';sel.style.width=(p(view[1])-p(view[0]))+'%';
                const fine=view[1]-view[0]<20;lab.textContent=fmtT(view[0],fine)+' – '+fmtT(view[1],fine)+'  ('+fmt(view[1]-view[0],fine?1:0)+' s)';
                reset.hidden=view[0]<=T0&&view[1]>=T1;};
              sliders.push(sync);sync();
            }
            // Axes, grid and the svg for one chart body. Returns the svg and the scales.
            function frame(host,label,x0,x1,ymax,opt){
              const svg=el('svg',{viewBox:'0 0 '+W+' '+H,role:'img','aria-label':label},host);
              const y0=opt.ymin||0;
              const sx=v=>L+(v-x0)/(x1-x0)*(W-L-R), sy=v=>T+(1-(Math.min(Math.max(v,y0),ymax)-y0)/(ymax-y0))*(H-T-B);
              for(let i=0;i<=4;i++){const v=y0+(ymax-y0)*i/4,y=sy(v);el('line',{class:'gridline',x1:L,x2:W-R,y1:y,y2:y},svg);const t=el('text',{class:'axis-label',x:L-6,y:y+4,'text-anchor':'end'},svg);t.textContent=fmt(v,v<10?1:0);}
              const timed=opt.time!==false,fine=x1-x0<20;
              for(let i=0;i<=5;i++){const v=x0+(x1-x0)*i/5;const t=el('text',{class:'axis-label',x:sx(v),y:H-6,'text-anchor':i==0?'start':i==5?'end':'middle'},svg);
                t.textContent=timed?fmtT(v,fine):(opt.xPrefix||'')+fmt(v,0);}
              return {svg,sx,sy};
            }
            // Event markers: coloured by category, or neutral where the chart's own colours would clash.
            function markers(svg,sx,x0,x1,neutral){
              evs.forEach(e=>{if(e[0]<x0||e[0]>x1)return;const x=sx(e[0]);
                if(neutral){el('line',{class:'evt-neutral',x1:x,x2:x,y1:T,y2:H-B,'data-ev':e[1]},svg);return;}
                el('line',{class:'evt',x1:x,x2:x,y1:T,y2:H-B,stroke:evColor(e[1]),'data-ev':e[1]},svg);el('circle',{class:'evt-dot',cx:x,cy:T-8,r:4,fill:evColor(e[1]),'data-ev':e[1]},svg);});
            }
            const row=(color,text,bold)=>{const d=document.createElement('div');if(color){const k=document.createElement('i');k.className='key';k.style.background=color;d.appendChild(k);}const s=document.createElement(bold?'strong':'span');s.textContent=text;d.appendChild(s);tip.appendChild(d);};
            const tipEvents=(xv,x0,x1)=>{const tol=(x1-x0)*0.008;let n=0;for(const ev of evs){if(n<4&&!hid.has(ev[1])&&Math.abs(ev[0]-xv)<=tol){row(evColor(ev[1]),ev[2]+' ('+fmtT(ev[0],true)+')');n++;}}};
            const showTip=e=>{tip.hidden=false;tip.style.left=Math.min(e.clientX+12,innerWidth-260)+'px';tip.style.top=(e.clientY+12)+'px';};
            const hover=(svg,x0,x1,sx,draw)=>{const cross=el('line',{class:'cross',y1:T,y2:H-B,visibility:'hidden'},svg);
              svg.addEventListener('pointermove',e=>{const r=svg.getBoundingClientRect();const vx=(e.clientX-r.left)/r.width*W;const xv=x0+(vx-L)/(W-L-R)*(x1-x0);
                tip.textContent='';const x=draw(xv);cross.setAttribute('x1',sx(x));cross.setAttribute('x2',sx(x));cross.setAttribute('visibility','visible');showTip(e);});
              svg.addEventListener('pointerleave',()=>{tip.hidden=true;cross.setAttribute('visibility','hidden');});};
            // Line chart. opt.series: [{pts,color,name,unit?,digits?,dash?,thin?,noStats?}]; the first is the main line.
            // opt.stats replaces the per-series numbers; opt.chips adds totals above them; opt.dots: [{pts,color}].
            function lines(host,label,x0,x1,opt){
              const timed=opt.time!==false;
              const ser=opt.series.map(s=>({...s,pts:inView(s.pts.filter(p=>p[1]!=null),x0,x1)}));
              if(opt.chips)chips(host,opt.chips);
              const st=opt.stats||ser.filter(s=>!s.noStats).map(s=>({color:ser.length>1?s.color:null,name:s.name||'',st:pstats(s.pts.map(p=>p[1]))}));
              if(st.length)statsTable(host,st,opt.unit,opt.digits);
              const live=ser.filter(s=>s.pts.length);
              if(!live.length){noData(host);return;}
              let ymax=Math.max(...live.flatMap(s=>s.pts.map(p=>p[1])),opt.ref||0);
              if(opt.cap)ymax=Math.min(ymax,opt.cap);
              ymax=opt.yMax!=null?opt.yMax:nice(ymax*1.05);
              const {svg,sx,sy}=frame(host,label,x0,x1,ymax,opt);
              (opt.bands||[]).forEach(b=>{const a=sx(Math.max(b[0],x0)),z=sx(Math.min(b[1],x1));if(z>a)el('rect',{class:'band',x:a,y:T,width:z-a,height:H-T-B},svg);});
              if(timed)markers(svg,sx,x0,x1,false);
              if(opt.ref){const y=sy(opt.ref);el('line',{class:'ref',x1:L,x2:W-R,y1:y,y2:y},svg);const t=el('text',{class:'ref-label',x:opt.labels?L+4:W-R,y:y-4,'text-anchor':opt.labels?'start':'end'},svg);t.textContent=opt.refLabel;}
              live.forEach(s=>el('path',{class:'ln'+(s.dash?' dash':'')+(s.thin?' thin':''),stroke:s.color,d:s.pts.map((q,i)=>(i?'L':'M')+sx(q[0]).toFixed(1)+' '+sy(q[1]).toFixed(1)).join('')},svg));
              (opt.dots||[]).forEach(d=>inView(d.pts,x0,x1).forEach(p=>el('circle',{class:'dot',cx:sx(p[0]),cy:sy(p[1]),r:4,fill:d.color},svg)));
              if(opt.labels){
                const ends=live.map(s=>({name:s.name,y:sy(s.pts[s.pts.length-1][1])})).sort((a,b)=>a.y-b.y);
                ends.forEach((e,i)=>{let y=e.y-6;if(i&&y-ends[i-1].ly<13)y=ends[i-1].ly+13;y=Math.max(T+10,Math.min(H-B-2,y));e.ly=y;
                  const t=el('text',{class:'direct-label',x:W-R-4,y,'text-anchor':'end'},svg);t.textContent=e.name;});
              }
              if(opt.legend)legend(host,opt.legend);
              else if(ser.length>1)legend(host,ser.map(s=>[s.color,s.name]));
              hover(svg,x0,x1,sx,xv=>{const p=nearest(live[0].pts,xv);
                live.forEach(s=>{const q=s===live[0]?p:nearest(s.pts,xv);const u=s.unit!=null?s.unit:opt.unit;
                  row(live.length>1?s.color:null,fmt(q[1],s.digits!=null?s.digits:opt.digits)+(u?' '+u:'')+(s.name?' '+s.name:''),true);});
                if(opt.note){const n=opt.note(p);if(n)row(null,n);}
                row(null,timed?'t = '+fmtT(p[0],true):(opt.xPrefix||'')+fmt(p[0],0));
                if(timed)tipEvents(xv,x0,x1);
                return p[0];});
            }
            // Stacked areas, first category at the bottom. rows: [t, v0, v1, ...] aligned with cats.
            // opt: unit ('ms'), digits (2), totalName, noCap (no axis cap), lines: [{pts,color,name,dash}] drawn over the areas.
            function stack(host,label,x0,x1,allRows,cats,opt){
              opt=opt||{};const unit=opt.unit||'ms',dg=opt.digits!=null?opt.digits:2;
              const rows=inView(allRows,x0,x1);
              const colors=cats.map(catColor);
              const cum=rows.map(r=>{let s=0;return [r[0]].concat(cats.map((c,i)=>s+=(r[i+1]||0)));});
              const ov=(opt.lines||[]).map(s=>({...s,pts:inView(s.pts.filter(p=>p[1]!=null),x0,x1)}));
              const st=[{color:null,name:opt.totalName||'Tổng',st:pstats(cum.map(r=>r[cats.length]))}];
              ov.forEach(s=>st.push({color:s.color,name:s.name,st:pstats(s.pts.map(p=>p[1]))}));
              for(let i=cats.length-1;i>=0;i--)st.push({color:colors[i],name:cats[i].label,st:pstats(rows.map(r=>r[i+1]))});
              statsTable(host,st,unit,dg);
              if(!rows.length){noData(host);return;}
              const totals=cum.map(r=>r[r.length-1]).sort((a,b)=>a-b);
              let top=totals[totals.length-1];ov.forEach(s=>s.pts.forEach(p=>{if(p[1]>top)top=p[1];}));
              const p95=totals[Math.min(totals.length-1,Math.floor(totals.length*0.95))];
              // a loading second can be 50x a normal one: cap the axis so normal seconds stay readable
              const ymax=opt.noCap?nice(top*1.05):nice(Math.min(totals[totals.length-1],Math.max(p95*1.6,20))*1.05);
              const {svg,sx,sy}=frame(host,label,x0,x1,ymax,{});
              cats.forEach((c,i)=>{
                const top=cum.map(r=>sx(r[0]).toFixed(1)+' '+sy(r[i+1]).toFixed(1));
                const bottom=cum.map(r=>sx(r[0]).toFixed(1)+' '+sy(i?r[i]:0).toFixed(1)).reverse();
                el('path',{class:'area',d:'M'+top.join('L')+'L'+bottom.join('L')+'Z',fill:colors[i]},svg);
              });
              ov.forEach(s=>{if(s.pts.length)el('path',{class:'ln'+(s.dash?' dash':''),stroke:s.color,d:s.pts.map((q,i)=>(i?'L':'M')+sx(q[0]).toFixed(1)+' '+sy(q[1]).toFixed(1)).join('')},svg);});
              markers(svg,sx,x0,x1,true);
              legend(host,cats.map((c,i)=>[colors[i],c.label]).concat(ov.map(s=>[s.color,s.name])));
              hover(svg,x0,x1,sx,xv=>{const r=nearest(rows,xv);
                row(null,(opt.totalName||'Tổng')+' '+fmt(cum[rows.indexOf(r)][cats.length],dg)+' '+unit+'  ·  t = '+fmtT(r[0]),true);
                ov.forEach(s=>{if(s.pts.length)row(s.color,fmt(nearest(s.pts,xv)[1],dg)+' '+unit+' '+s.name);});
                for(let i=cats.length-1;i>=0;i--)row(colors[i],fmt(r[i+1],dg)+' '+unit+' '+cats[i].label);
                tipEvents(xv,x0,x1);
                return r[0];});
            }
            // One chart: optional tabs, a body redrawn for the shared window, and the slider under it.
            function mount(fig,variants,timed){
              variants=variants.filter(Boolean);if(!variants.length)return;
              const label=fig.querySelector('figcaption').textContent;
              const real=variants.some(v=>!v.na);
              let cur=Math.max(0,variants.findIndex(v=>!v.na));
              const body=document.createElement('div');body.className='cbody';
              const draw=()=>{body.textContent='';const v=variants[cur];
                if(v.na){naBox(body,v);return;}
                if(v.desc&&v.desc.length){const u=document.createElement('ul');u.className='cdesc';
                  v.desc.forEach(d=>{const li=document.createElement('li');const i=d.indexOf(': ');
                    if(i>0&&i<40){const b=document.createElement('strong');b.textContent=d.slice(0,i+1);li.appendChild(b);li.appendChild(document.createTextNode(d.slice(i+1)));}else li.textContent=d;
                    u.appendChild(li);});body.appendChild(u);}
                v.draw(body,label,view[0],view[1]);};
              if(variants.length>1){const tabs=document.createElement('div');tabs.className='ctabs';tabs.setAttribute('role','group');
                variants.forEach((v,i)=>{const b=document.createElement('button');b.type='button';b.className='ctab'+(v.na?' na':'');b.textContent=v.name+(v.na?' — không có':'');b.setAttribute('aria-pressed',String(i===cur));
                  b.addEventListener('click',()=>{cur=i;tabs.querySelectorAll('button').forEach((x,j)=>x.setAttribute('aria-pressed',String(j===i)));draw();});tabs.appendChild(b);});
                fig.appendChild(tabs);}
              fig.appendChild(body);
              if(timed!==false&&real){slider(fig);redraws.push(draw);}
              draw();
            }
            // A tab whose data was not measured: say so, why, and how to measure it next time.
            const NA=data.na||{};
            const na=(key,name)=>({name,na:NA[key]||{r:'Phiên này không có số liệu này.',h:''}});
            function naBox(host,v){
              const d=document.createElement('div');d.className='na-chart';
              const t=document.createElement('p');t.className='na-title';t.textContent='Không có dữ liệu: '+v.name;d.appendChild(t);
              [['Vì sao: ',v.na.r],['Cách đo: ',v.na.h]].forEach(([k,txt])=>{if(!txt)return;const p=document.createElement('p');
                const b=document.createElement('b');b.textContent=k;p.appendChild(b);p.appendChild(document.createTextNode(txt));d.appendChild(p);});
              host.appendChild(d);
            }
            const col=i=>tl.map(p=>[p[0],p[i]]);
            const stutterColor=cv('--event-5'),jankColor=series2;
            const S=data.sys||[],HST=data.host||[];
            const sysCol=i=>S.map(p=>[p[0],p[i]]);
            const has=(pts)=>pts.some(p=>p[1]!=null);
            const pal=[series,series2,series3,cv('--event-2'),cv('--event-3'),cv('--event-5'),cv('--event-4'),muted];
            // Cores that report the same clock all session (one cluster) share one line.
            function coreSeries(m){
              const n=Math.max(0,...m.map(r=>r.length-1)),groups=[];
              for(let c=1;c<=n;c++){const key=m.map(r=>r[c]).join(',');const g=groups.find(x=>x.key===key);if(g)g.ids.push(c-1);else groups.push({key,ids:[c-1]});}
              const name=ids=>ids.length>2&&ids[ids.length-1]-ids[0]===ids.length-1?'CPU '+ids[0]+'–'+ids[ids.length-1]:'CPU '+ids.join(', ');
              return groups.map((g,i)=>({pts:m.map(r=>[r[0],r[g.ids[0]+1]]),color:pal[i%pal.length],name:name(g.ids)}));
            }
            const D={
              fps:['FPS: số frame vẽ được mỗi giây (trung bình trong giây). 60 là mượt với máy 60 Hz; tụt xuống là người chơi thấy chậm.',
                'Jank: số frame giật trong giây theo cách tính PerfDog: frame dài hơn 2 lần trung bình 3 frame trước VÀ dài hơn 83,3 ms (2 frame phim 24 fps). Người chơi thấy rõ là khựng.',
                'BigJank: như Jank nhưng dài hơn 125 ms (3 frame phim): khựng nặng. BigJank cũng được đếm là Jank.',
                'Stutter: % thời gian của giây nằm trong các frame Jank. Tổng cả khoảng = thời gian frame Jank ÷ tổng thời gian; càng gần 0 càng mượt.',
                'Khác PerfDog: PerfKit đo vòng lặp game, PerfDog đo lúc màn hình hiển thị (SurfaceFlinger), nên số gần giống nhưng không trùng khít.'],
              frames:['Frame time: thời gian của từng frame (ms). 16,7 ms = 60 FPS, 33,3 ms = 30 FPS. Mỗi điểm là frame chậm nhất trong nhóm; kéo thanh dưới để phóng to tới từng frame.',
                'p95 / p99: 95% / 99% số frame nhanh hơn mức này. p99 cao mà TB thấp là game chạy nhanh nhưng thỉnh thoảng khựng.',
                'Chấm cam / đỏ: frame Jank / BigJank.'],
              cpuPct:['App CPU: thời gian CPU mà riêng game dùng ÷ (thời gian × số nhân), như mặc định của PerfDog. 100% = mọi nhân chạy kín.',
                'Total CPU: CPU của cả máy (game + hệ điều hành + app nền). Cao hơn App CPU nhiều là có thứ khác đang chiếm CPU, phiên đo bị nhiễu. Đọc trong game khi máy cho phép, không thì do PerfKit Desktop đọc qua adb khi máy kết nối (cáp hoặc WiFi).',
                'Đường "1 nhân chạy kín": game Unity chủ yếu dồn việc vào main thread và render thread, mỗi luồng 1 nhân. App CPU thấp KHÔNG có nghĩa CPU không nghẽn: xem tab Main thread (ms) để biết.',
                '% luôn phải đọc cùng xung CPU: máy hạ xung vì nóng thì cùng lượng việc ra % cao hơn.'],
              cpuMhz:['Xung CPU: tần số hiện tại của từng cụm nhân (MHz). Các nhân luôn cùng xung được gộp thành 1 đường (một cụm: nhân tiết kiệm điện / nhân hiệu năng).',
                'Xung tụt giữa phiên (nhất là khi nhiệt độ lên) là máy đang hạ xung: cùng một việc sẽ chậm hơn, FPS giảm dù code không đổi.'],
              cpuMain:['Main thread: thời gian main thread làm mỗi frame (ms, TB theo giây), chồng theo hạng mục: Scripts (Update của game), Rendering (dựng frame: culling, sắp xếp, ghi lệnh vẽ; các sắc cam), UI, Physics, Animator, Loading…',
                'Chờ VSync / target FPS / GPU: main thread rảnh đứng chờ. Phần này lớn là CPU còn dư; khi FPS thấp mà phần chờ lớn thì nút thắt là GPU.',
                'Tổng gần bằng frame time và phần chờ nhỏ là main thread nghẽn: giảm hạng mục lớn nhất.'],
              cpuRender:['Render thread: luồng đưa lệnh vẽ cho driver đồ hoạ: thực thi lệnh vẽ, UI overlay, chờ GPU, chờ main thread.',
                '"Chờ main thread" lớn không có nghĩa CPU nghẽn: trên Android khi GPU chậm thì main thread đứng chờ trước, nên render thread cũng rảnh theo.',
                'Bản build có đo thời gian CPU của thread: "thực thi lệnh vẽ" được tách thành "Driver làm việc (CPU)" và "Chờ trong driver" (ước tính theo giây: driver OpenGL ES đứng chờ GPU ngay trong lệnh vẽ). Chờ lớn → giảm tải GPU; làm việc lớn → giảm draw call / SetPass.'],
              gpuBusy:['GPU bận: % thời gian GPU Adreno thực sự làm việc trong mỗi giây, do driver đếm (kgsl gpubusy), PerfKit Desktop đọc qua adb. Đây là số PerfDog dùng cho GPU Usage.',
                'Gần 90–100% là GPU nghẽn: giảm độ phân giải, overdraw, hiệu ứng toàn màn hình, shader nặng. Thấp mà FPS vẫn thấp thì nút thắt ở CPU.',
                'Đọc cùng xung GPU: bận 90% ở xung thấp khác hẳn bận 90% ở xung tối đa.',
                'Biểu đồ FPS bên dưới cùng khoảng thời gian: FPS tụt đúng lúc GPU bận gần 100% là GPU nghẽn.'],
              gpuMhz:['Xung GPU: tần số GPU (MHz). Driver tự tăng khi GPU bận và hạ khi máy nóng; xung tụt trong khi GPU bận cao là đang bị hạ xung vì nhiệt.'],
              gpuTime:['GPU time: thời gian Unity đo cho GPU vẽ 1 frame (FrameTimingManager, ms, TB theo giây).',
                'Trên GPU di động các frame chồng lên nhau và số đo gồm cả thời gian chờ, nên số này không đáng tin để so với frame time: chỉ dùng để xem xu hướng (tăng / giảm, so màn chơi). Muốn biết GPU có nghẽn không thì xem tab GPU bận.'],
              memUnity:['Cách chia như Unity Memory Profiler; các dải cộng lại bằng Resident (RAM thật của game).',
                'Native: bộ nhớ engine C++ (asset đã nạp như audio, mesh trên CPU, scene, object Unity, bộ đệm của engine) = Allocated − Managed − Graphics.',
                'Managed: heap C# (object, mảng, string của game và plugin C#). Chỉ tăng mà không giảm là rò rỉ hoặc giữ tham chiếu.',
                'Graphics: texture, mesh, render target trên GPU theo ước tính của Unity (Gfx Used).',
                'Untracked: phần Unity không theo dõi = Resident − Allocated: thư viện .so, SDK quảng cáo / analytics (Java + native), driver đồ hoạ, mã chương trình. Là ước tính, Memory Profiler chia chi tiết hơn nên không khớp tuyệt đối.',
                'Allocated (đường đứt): tổng bộ nhớ Unity đã cấp phát (Total Reserved).'],
              memPss:['PSS: RAM thật của game, phần dùng chung với app khác (thư viện hệ thống) chia theo tỉ lệ. Android dùng số này để quyết định kill app khi thiếu RAM; đây là đường "Memory" của PerfDog.',
                'RSS: như PSS nhưng tính trọn phần dùng chung, luôn lớn hơn PSS.',
                'Swap: phần RAM của game bị nén vào zRAM. Swap tăng là máy đang thiếu RAM, dễ bị kill khi ra nền.',
                'System Used (Unity): số Unity báo cho bộ nhớ hệ điều hành cấp cho game, gần với PSS / RSS.'],
              memAndroid:['Chi tiết theo Android (Debug.MemoryInfo, giống "adb shell dumpsys meminfo"), đọc mỗi vài giây.',
                'Java: heap Java (SDK quảng cáo, Firebase, plugin Java). Native: malloc của C/C++ (gồm cả bộ nhớ native của Unity và SDK). Graphics: bộ nhớ GPU driver báo (texture, buffer).',
                'Code: file .so / dex / apk đã nạp. Stack: stack các luồng. Other: phần riêng khác. System: phần hệ thống dùng chung chia cho game.'],
              memRam:['RAM máy: % RAM cả máy đang dùng = (tổng RAM − RAM còn trống) ÷ tổng RAM. Gần đầy thì Android bắt đầu kill app nền, rồi tới game.'],
              memManaged:['Managed heap: bộ nhớ C# đang dùng (MB). Tăng dần theo thời gian rồi không về là dấu hiệu rò rỉ; răng cưa lên xuống là GC dọn rác.'],
              memSystem:['System Used: bộ nhớ hệ điều hành cấp cho game theo Unity (MB), gần với PSS / RSS.'],
              memAlloc:['GC alloc: lượng bộ nhớ C# cấp phát mới mỗi frame (KB/frame, TB theo giây; đường mảnh là frame lớn nhất trong giây). Cấp phát nhiều làm GC chạy thường xuyên hơn và gây khựng. Lý tưởng gần 0 khi đang chơi.'],
              powerMw:['Công suất: điện năng cả máy tiêu thụ (mW) = dòng điện × điện áp pin. Gồm game, màn hình, CPU, GPU, mạng: so các phiên cùng độ sáng, cùng mạng.',
                'Chỉ tính lúc dùng pin: khi cắm sạc hoặc cáp USB (nền xám) dòng điện lẫn dòng sạc nên bỏ qua. Muốn đọc Total CPU cùng lúc thì kết nối PerfKit Desktop qua WiFi thay cho cáp.',
                'Mạch đo pin cập nhật khoảng mỗi giây trở lên: dùng để so màn chơi / bản build, không soi từng frame.'],
              powerMa:['Dòng điện: dòng lấy từ pin (mA). Dương = đang xả pin; âm = đang sạc.'],
              powerV:['Điện áp: điện áp pin (V). Giảm dần khi pin cạn; công suất = dòng × điện áp.'],
              powerPct:['Pin: % pin còn lại. Tụt nhanh là game tốn pin.'],
              battery:['Nhiệt độ pin (°C). Máy nóng lên thì hạ xung CPU / GPU để tự bảo vệ và FPS tụt; nền màu là lúc trạng thái nhiệt từ moderate trở lên (đang hạ xung).'],
              headroom:['Thermal headroom (Android 11+): dự báo nhiệt độ so với ngưỡng hạ xung. 1.0 = bắt đầu hạ xung; càng gần 1 càng sắp bị hạ xung.'],
              draws:['Draw call: số lệnh vẽ CPU gửi cho GPU mỗi frame. Batch: số lô sau khi Unity gộp (static / dynamic batching, SRP batcher). Nhiều draw call / batch làm main thread và render thread tốn thời gian.'],
              tris:['Triangles: số tam giác GPU vẽ mỗi frame. Nhiều tam giác tốn GPU ở bước xử lý đỉnh; trên máy yếu nên giữ thấp, dùng LOD.'],
              loops:['Memory cuối mỗi vòng kịch bản. Đường đi lên đều qua các vòng là rò rỉ: mỗi lần chơi lại giữ thêm bộ nhớ.'],
              loopsManaged:['Managed heap cuối mỗi vòng. Tăng đều qua các vòng là C# giữ object không giải phóng.'],
            };
            document.querySelectorAll('[data-chart]').forEach(fig=>{
              const L1=(o)=>(h,l,a,b)=>lines(h,l,a,b,o);
              switch(fig.dataset.chart){
                case 'fps':
                  mount(fig,[{name:'FPS / Jank',desc:D.fps,draw:(h,l,x0,x1)=>{
                    const v=inView(tl,x0,x1);let j=0,bj=0,jm=0,fm=0;v.forEach(p=>{j+=p[9]||0;bj+=p[10]||0;jm+=p[12]||0;fm+=p[13]||0;});
                    const per10=n=>fm>0?fmt(n/(fm/600000),1):'—';
                    lines(h,l,x0,x1,{unit:'',digits:1,
                      chips:[['Jank',j+' ('+per10(j)+' /10 phút)'],['BigJank',bj+' ('+per10(bj)+' /10 phút)'],['Stutter',fm>0?fmt(100*jm/fm,2)+' %':'—']],
                      stats:[{color:null,name:'FPS (theo giây)',st:pstats(v.map(p=>p[1]))}],
                      series:[{pts:col(1),color:series,name:'FPS',unit:'fps'},
                        {pts:col(9),color:jankColor,name:'Jank',unit:'',digits:0,thin:true},
                        {pts:col(10),color:crit,name:'BigJank',unit:'',digits:0,thin:true},
                        {pts:col(11),color:stutterColor,name:'Stutter',unit:'%',digits:1,thin:true}]});}},
                    FT.t.length&&{name:'Frame time',desc:D.frames,draw:(h,l,x0,x1)=>{
                    const lo=lowerBound(FT.t,x0),hi=lowerBound(FT.t,x1+1e-9),n=hi-lo;
                    const step=Math.max(1,Math.ceil(n/(data.maxPoints||2000))),pts=[];
                    for(let k=lo;k<hi;k+=step){let best=k;for(let q=k+1;q<Math.min(k+step,hi);q++)if(FT.dt[q]>FT.dt[best])best=q;pts.push([FT.t[best],FT.dt[best]]);}
                    const st=pstats(FT.dt.slice(lo,hi));const p95=st?st.p95:16;
                    const jk=data.janks||[];
                    lines(h,l,x0,x1,{unit:'ms',digits:1,stats:[{color:null,name:'frame time (từng frame)',st}],
                      series:[{pts,color:series,name:'frame time',unit:'ms'}],ref:st?st.p95:null,refLabel:'p95 '+fmt(p95,1)+' ms',cap:Math.max(100,p95*6),
                      dots:[{pts:jk.filter(p=>p[2]===1),color:jankColor},{pts:jk.filter(p=>p[2]===2),color:crit}],
                      legend:jk.length?[[series,'frame time'],[jankColor,'Jank'],[crit,'BigJank']]:null});}}]);
                  break;
                case 'cpu': {
                  const app=sysCol(1),tot=has(sysCol(2))?sysCol(2):HST.map(p=>[p[0],p[1]]),cores=data.cores,mhz=data.cpuMhz||[];
                  mount(fig,[(has(app)||has(tot))?{name:'CPU %',desc:D.cpuPct,draw:L1({unit:'%',digits:1,
                      ref:cores?100/cores:null,refLabel:cores?'1 nhân chạy kín ('+fmt(100/cores,1)+'%)':'',
                      series:[{pts:app,color:series,name:'App CPU'},{pts:tot,color:series2,name:'Total CPU'}]})}:na('cpuPct','CPU %'),
                    mhz.length?{name:'Xung CPU (MHz)',desc:D.cpuMhz,draw:L1({unit:'MHz',digits:0,series:coreSeries(mhz)})}:na('cpuMhz','Xung CPU (MHz)'),
                    data.cpuMain?{name:'Main thread (ms)',desc:D.cpuMain,draw:(h,l,a,b)=>stack(h,l,a,b,data.cpuMain.rows,data.cpuMain.cats)}:na('cpuMain','Main thread (ms)'),
                    data.cpuRender?{name:'Render thread (ms)',desc:D.cpuRender,draw:(h,l,a,b)=>stack(h,l,a,b,data.cpuRender.rows,data.cpuRender.cats)}:na('cpuRender','Render thread (ms)')]);
                  break; }
                case 'gpu': {
                  const g=data.gpu,busy=tl.some(p=>p[8]!=null),gm=HST.map(p=>[p[0],p[3]]);
                  // GPU busy with the FPS of the same window below it, to see whether FPS drops when the GPU is full
                  mount(fig,[busy?{name:'GPU bận (%)',desc:D.gpuBusy,draw:(h,l,a,b)=>{
                      lines(h,l,a,b,{unit:'%',digits:1,yMax:100,series:[{pts:col(8),color:series3,name:'GPU bận'}]});
                      const s=document.createElement('p');s.className='sub-chart';s.textContent='FPS cùng khoảng thời gian (để so với GPU bận)';h.appendChild(s);
                      lines(h,l,a,b,{unit:'fps',digits:1,series:[{pts:col(1),color:series,name:'FPS'}]});}}:na('gpuBusy','GPU bận (%)'),
                    has(gm)?{name:'Xung GPU (MHz)',desc:D.gpuMhz,draw:L1({unit:'MHz',digits:0,series:[{pts:gm,color:series3,name:'GPU'}]})}:na('gpuMhz','Xung GPU (MHz)'),
                    g?{name:'GPU time (ms)',desc:D.gpuTime,draw:L1({unit:'ms',digits:1,
                      series:[{pts:g.map(p=>[p[0],p[1]]),color:series3,name:'GPU'}]})}:na('gpuTime','GPU time (ms)')]);
                  break; }
                case 'memory': {
                  const M=data.memStack,mb={unit:'MB',digits:1};
                  const cats=[{label:'Native',color:'--series-1'},{label:'Managed',color:'--series-3'},{label:'Graphics',color:'--series-2'}];
                  if(M&&M.residentSource)cats.push({label:'Untracked',color:'--event-5'});
                  const andCats=[['Java','--series-3'],['Native','--series-1'],['Graphics','--series-2'],['Code','--event-2'],['Stack','--event-3'],['Other','--event-5'],['System','--text-muted']].map(c=>({label:c[0],color:c[1]}));
                  const andRows=S.filter(p=>p[7]!=null).map(p=>[p[0],p[7],p[8],p[9],p[10],p[11],p[12],p[13]]);
                  const pss=sysCol(3),rss=sysCol(4),swap=sysCol(5),sysUsed=col(3);
                  mount(fig,[M?{name:'Tổng quan (như Memory Profiler)',desc:D.memUnity,draw:(h,l,a,b)=>stack(h,l,a,b,M.rows.map(r=>r.slice(0,1+cats.length)),cats,
                      {...mb,noCap:true,totalName:M.residentSource?'Resident ('+M.residentSource+')':'Allocated',lines:[{pts:M.alloc,color:cv('--text-secondary'),name:'Allocated (Total Reserved)',dash:true}]})}:na('memUnity','Tổng quan (như Memory Profiler)'),
                    (has(pss)||has(rss))?{name:'PSS / RSS / Swap',desc:D.memPss,draw:L1({...mb,series:[{pts:pss,color:series,name:'PSS'},{pts:rss,color:series2,name:'RSS',thin:true},
                      {pts:swap,color:crit,name:'Swap',thin:true},{pts:sysUsed,color:muted,name:'System Used (Unity)',dash:true}]})}:na('memPss','PSS / RSS / Swap'),
                    andRows.length?{name:'Chi tiết Android',desc:D.memAndroid,draw:(h,l,a,b)=>stack(h,l,a,b,andRows,andCats,{...mb,noCap:true,totalName:'Tổng (PSS)'})}:na('memAndroid','Chi tiết Android'),
                    has(sysCol(6))?{name:'RAM máy (%)',desc:D.memRam,draw:L1({unit:'%',digits:1,yMax:100,series:[{pts:sysCol(6),color:series,name:'RAM máy đã dùng'}]})}:na('memRam','RAM máy (%)'),
                    has(col(2))?{name:'Managed heap',desc:D.memManaged,draw:L1({...mb,series:[{pts:col(2),color:series3,name:''}]})}:na('memManaged','Managed heap'),
                    !has(pss)&&has(sysUsed)&&{name:'System used',desc:D.memSystem,draw:L1({...mb,series:[{pts:sysUsed,color:series,name:''}]})},
                    has(col(4))?{name:'GC alloc',desc:D.memAlloc,draw:L1({unit:'KB/frame',digits:1,series:[{pts:col(4),color:series,name:'TB / frame'},{pts:col(14),color:series2,name:'frame lớn nhất',thin:true,noStats:true}]})}:na('memAlloc','GC alloc')]);
                  break; }
                case 'power': {
                  const bands=[];S.forEach((p,i)=>{if(p[17]===1)bands.push([p[0],i+1<S.length?S[i+1][0]:p[0]]);});
                  const v=sysCol(15).filter(p=>p[1]!=null).map(p=>p[1]);
                  mount(fig,[has(sysCol(16))?{name:'Công suất (mW)',desc:D.powerMw,draw:L1({unit:'mW',digits:0,bands,series:[{pts:sysCol(16),color:crit,name:''}]})}:na('powerMw','Công suất (mW)'),
                    has(sysCol(14))?{name:'Dòng điện (mA)',desc:D.powerMa,draw:L1({unit:'mA',digits:0,bands,series:[{pts:sysCol(14),color:series,name:''}]})}:na('powerMa','Dòng điện (mA)'),
                    v.length?{name:'Điện áp (V)',desc:D.powerV,draw:L1({unit:'V',digits:2,bands,ymin:Math.max(0,Math.floor(Math.min(...v)*10)/10-0.1),series:[{pts:sysCol(15),color:series2,name:''}]})}:na('powerV','Điện áp (V)'),
                    has(sysCol(18))?{name:'Pin (%)',desc:D.powerPct,draw:L1({unit:'%',digits:0,bands,series:[{pts:sysCol(18),color:series3,name:''}]})}:na('powerPct','Pin (%)')]);
                  break; }
                case 'thermal': {
                  const th=data.thermal||[],names=data.thermalNames||[],pts=th.map(p=>[p[0],p[1],p[2]]);
                  // a sample at moderate (2) or above stands for the time until the next sample
                  const bands=[];th.forEach((p,i)=>{if(p[2]!=null&&p[2]>=2)bands.push([p[0],i+1<th.length?th[i+1][0]:p[0]]);});
                  const vals=pts.filter(p=>p[1]!=null).map(p=>p[1]),hr=th.map(p=>[p[0],p[3]]);
                  mount(fig,[vals.length?{name:'Nhiệt độ pin (°C)',desc:D.battery,draw:L1({unit:'°C',digits:1,ymin:Math.max(0,Math.floor(Math.min(...vals)/5)*5-5),bands,
                      series:[{pts,color:series,name:''}],note:p=>p[2]!=null?'trạng thái nhiệt: '+(names[p[2]]||p[2]):null})}:na('battery','Nhiệt độ pin (°C)'),
                    has(hr)?{name:'Headroom',desc:D.headroom,draw:L1({unit:'',digits:2,ref:1,refLabel:'bắt đầu hạ xung',series:[{pts:hr,color:series,name:''}]})}:na('headroom','Headroom')]);
                  break; }
                case 'render':
                  mount(fig,[(has(col(5))||has(col(6)))?{name:'Draw call / batch',desc:D.draws,draw:L1({unit:'',digits:0,series:[{pts:col(5),color:series,name:'draw call'},{pts:col(6),color:series2,name:'batch'}]})}:na('draws','Draw call / batch'),
                    has(col(7))?{name:'Triangles',desc:D.tris,draw:L1({unit:'tris',digits:0,series:[{pts:col(7),color:series,name:''}]})}:na('tris','Triangles')]);
                  break;
                case 'loops': {
                  const pts=k=>(data.loops||[]).map(p=>[p[0],p[k]]).filter(p=>p[1]!=null);
                  const m=pts(1),mg=pts(2);if(!m.length&&!mg.length)break;
                  const all=m.concat(mg),a=Math.min(...all.map(p=>p[0])),b=Math.max(Math.max(...all.map(p=>p[0])),a+1);
                  const opt={unit:'MB',digits:1,xPrefix:'vòng ',time:false};
                  mount(fig,[m.length&&{name:'Memory',desc:D.loops,draw:(h,l)=>lines(h,l,a,b,{...opt,series:[{pts:m,color:series,name:''}]})},
                    mg.length&&{name:'Managed heap',desc:D.loopsManaged,draw:(h,l)=>lines(h,l,a,b,{...opt,series:[{pts:mg,color:series3,name:''}]})}],false);
                  break; }
              }
            });
            // Memory object bars: one tooltip per bar (snapshot, size, copies). Lines are separated by '|'.
            document.querySelectorAll('.mbar-line[data-tip]').forEach(b=>{
              b.addEventListener('pointermove',e=>{tip.textContent='';b.dataset.tip.split('|').forEach((t,i)=>row(i?null:b.dataset.color,t,i===1));showTip(e);});
              b.addEventListener('pointerleave',()=>{tip.hidden=true;});});
            })();
            """;
    }
}

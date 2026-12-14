using System.Text;
using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using static PerfKit.Cli.Analysis.Analyzer;

namespace PerfKit.Cli.Output
{
    /// <summary>
    /// digest.md: the short version an agent or a person reads first (target &lt; 200 lines).
    /// Conclusion, ranked issues, key numbers, worst hitches, then pointers to the detailed files.
    /// </summary>
    public static class DigestWriter
    {
        const int MaxIssues = 8;
        const int MaxHitches = 5;
        const int MaxSteps = 20;
        const int MaxEvents = 10;

        public static string Build(AnalysisResult r)
        {
            var sb = new StringBuilder();
            var s = r.Session;
            var f = r.Frames;

            sb.AppendLine($"# PerfKit digest — {s.GameId} {s.Version} / {s.SessionId}");
            sb.AppendLine();
            sb.AppendLine($"**Kết luận: {VerdictText(r)}**");
            sb.AppendLine();

            sb.AppendLine("## Phiên đo");
            sb.AppendLine($"- Thiết bị: {s.DeviceModel ?? "?"} · chip {s.Chipset ?? "?"} · GPU {s.Gpu ?? "?"} · RAM {F(s.SystemMemoryMB, "0")} MB · API {F(s.ApiLevel, "0")}" +
                          (s.DeviceTier != null ? $" · hạng máy **{s.DeviceTier}**" : ""));
            sb.AppendLine($"- Build: {(s.IsEditor ? "Unity Editor" : s.IsDevelopmentBuild ? "development" : "release")} · {s.ScriptingBackend ?? "?"} · {s.Platform}");
            sb.AppendLine($"- Thời lượng: {F(s.DurationSeconds, "0")} s · nhãn: {s.Label ?? "—"} · kịch bản: {s.ScenarioId ?? "đo thủ công"}" +
                          (s.ScenarioResult != null ? $" ({s.ScenarioResult}{(s.ScenarioReason != null ? ": " + s.ScenarioReason : "")})" : ""));
            sb.AppendLine();

            sb.AppendLine("## Vấn đề nổi bật");
            if (r.Issues.Count == 0)
                sb.AppendLine("Không có vấn đề nào vượt ngưỡng quan sát.");
            foreach (var issue in r.Issues.Take(MaxIssues))
                sb.AppendLine($"- **[{issue.Severity}] {issue.Title}** — {issue.Detail}");
            if (r.Issues.Count > MaxIssues)
                sb.AppendLine($"- … {r.Issues.Count - MaxIssues} vấn đề khác trong analysis.json");
            sb.AppendLine();

            sb.AppendLine("## Số liệu chính");
            sb.AppendLine("| Chỉ số | Giá trị |");
            sb.AppendLine("|---|---|");
            Row(sb, "FPS trung bình", F(f.AvgFps));
            Row(sb, "Frame time median / p95 / p99 / max (ms)", $"{F(f.P50Ms)} / {F(f.P95Ms)} / {F(f.P99Ms)} / {F(f.MaxMs)}");
            Row(sb, "Main thread / render thread p95 (ms)", $"{F(f.MainThreadP95Ms)} / {F(f.RenderThreadP95Ms)}");
            if (r.Gpu is { } gpu)
            {
                Row(sb, "GPU median / p95 / max (ms)", $"{F(gpu.P50Ms)} / {F(gpu.P95Ms)} / {F(gpu.MaxMs)}");
                Row(sb, $"Frame GPU vượt {F(gpu.BudgetMs)} ms (ngân sách 1 frame)", $"{F(gpu.OverBudgetPercent)}%");
                Row(sb, "Hitch do GPU (GPU ≥ 75% frame)", $"{gpu.HitchesGpuBound} / {gpu.HitchesWithGpu}");
            }
            if (r.GpuBusy is { } gb)
                Row(sb, "GPU bận (kgsl gpubusy) TB / p95 / max %", gb.Samples > 0
                    ? $"{F(gb.Avg)} / {F(gb.P95)} / {F(gb.Max)} ({gb.Samples} mẫu)"
                    : $"— (không mẫu nào nằm trong phiên, bỏ {gb.Dropped})");
            Row(sb, "Jank / BigJank (cách tính PerfDog)", $"{f.Janks} ({F(f.JanksPer10Min)} /10 phút) / {f.BigJanks} ({F(f.BigJanksPer10Min)} /10 phút)");
            Row(sb, "Stutter (thời gian frame Jank / tổng thời gian)", $"{F(f.StutterPercent, "0.00")}%");
            Row(sb, "Hitch", $"{f.Hitches} ({F(f.HitchesPerMinute)} /phút)");
            Row(sb, "Frame > 33 / 50 / 100 ms", $"{f.Over33Ms} / {f.Over50Ms} / {f.Over100Ms}");
            Row(sb, "Frame dùng để thống kê", $"{f.Included} / {f.Total}");
            Row(sb, "GC", $"{(r.Gc.Collections?.ToString() ?? "—")} lần ({F(r.Gc.CollectionsPerMinute)} /phút) · alloc {F(r.Gc.AllocAvgKBPerFrame)} KB/frame");
            Row(sb, "Managed heap đầu → cuối (đỉnh) MB", $"{F(r.Memory.ManagedHeapStartMB)} → {F(r.Memory.ManagedHeapEndMB)} ({F(r.Memory.ManagedHeapPeakMB)})");
            Row(sb, "System used đầu → cuối (đỉnh) MB", $"{F(r.Memory.SystemUsedStartMB)} → {F(r.Memory.SystemUsedEndMB)} ({F(r.Memory.SystemUsedPeakMB)})");
            if (r.Thermal is { } th)
            {
                Row(sb, "Nhiệt độ pin đầu → cuối (đỉnh) °C", $"{F(th.BatteryStartC)} → {F(th.BatteryEndC)} ({F(th.BatteryMaxC)})" +
                    (th.BatteryRiseCPer10Min != null ? $" · {F(th.BatteryRiseCPer10Min)} °C / 10 phút" : ""));
                Row(sb, "Trạng thái nhiệt cao nhất · hạ xung", $"{th.MaxStatusName ?? "—"} · {F(th.SecondsThrottled, "0")} s" +
                    (th.FirstThrottledAt != null ? $" (từ t = {F(th.FirstThrottledAt, "0")} s)" : "") +
                    (th.HeadroomMax != null ? $" · headroom max {F(th.HeadroomMax, "0.00")}" : ""));
            }
            if (r.System is { } sys)
            {
                Row(sb, "App CPU TB / p95 / max % (CPU của game ÷ tất cả nhân)", $"{F(sys.AppCpuAvg)} / {F(sys.AppCpuP95)} / {F(sys.AppCpuMax)}" +
                    (sys.Cores != null ? $" · {sys.Cores} nhân (1 nhân chạy kín = {F(100.0 / sys.Cores.Value, "0.#")}%)" : ""));
                if (sys.TotalCpuAvg != null)
                    Row(sb, "Total CPU TB / p95 / max % (cả máy)", $"{F(sys.TotalCpuAvg)} / {F(sys.TotalCpuP95)} / {F(sys.TotalCpuMax)} ({(sys.TotalCpuSource == "adb" ? "đọc qua adb" : "đọc trong game")})");
                if (sys.PssPeakMB != null)
                    Row(sb, "PSS đầu → cuối (đỉnh) MB · RAM máy dùng đỉnh", $"{F(sys.PssStartMB)} → {F(sys.PssEndMB)} ({F(sys.PssPeakMB)}) · swap đỉnh {F(sys.SwapPeakMB)} MB · RAM máy {F(sys.RamUsedPeakPct, "0")}% của {F(sys.MemTotalMB, "0")} MB");
                if (sys.PowerAvgMW != null)
                    Row(sb, "Công suất TB / p95 / max mW (lúc dùng pin)", $"{F(sys.PowerAvgMW, "0")} / {F(sys.PowerP95MW, "0")} / {F(sys.PowerMaxMW, "0")} · {F(sys.CurrentAvgMA, "0")} mA × {F(sys.VoltageAvgV, "0.00")} V · {F(sys.EnergyMWh, "0.0")} mWh trong {F(sys.BatterySeconds, "0")} s");
                else if (sys.ChargingSeconds is > 0)
                    Row(sb, "Công suất", $"— (máy cắm sạc / cáp USB suốt {F(sys.ChargingSeconds, "0")} s: dòng điện lẫn dòng sạc)");
                if (sys.GpuMhzAvg != null)
                    Row(sb, "Xung GPU TB / max MHz", $"{F(sys.GpuMhzAvg, "0")} / {F(sys.GpuMhzMax, "0")}");
            }
            if (r.Render != null)
            {
                RenderRow(sb, "Draw call", r.Render.DrawCalls);
                RenderRow(sb, "Batch", r.Render.Batches);
                RenderRow(sb, "SetPass call", r.Render.SetPassCalls);
                RenderRow(sb, "Triangles", r.Render.Triangles);
                RenderRow(sb, "Vertices", r.Render.Vertices);
            }
            sb.AppendLine();
            if (r.GpuBusy != null)
            {
                sb.AppendLine(GpuBusyNote);
                sb.AppendLine();
            }

            if (r.Cpu is { } cpu)
            {
                sb.AppendLine("## Main thread theo hạng mục");
                sb.AppendLine($"Main thread TB {F(cpu.MainThreadAvgMs, "0.00")} ms/frame. \"Chờ\" = main thread đứng chờ VSync / target FPS / GPU.");
                sb.AppendLine();
                sb.AppendLine("| hạng mục | TB ms | p95 ms | max ms | % main thread |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var c in cpu.Categories.OrderByDescending(c => c.AvgMs).Append(cpu.Gc).OfType<CpuCategoryStats>())
                    sb.AppendLine($"| {c.Label} | {F(c.AvgMs, "0.00")} | {F(c.P95Ms, "0.00")} | {F(c.MaxMs)} | {F(c.SharePercent, "0")}% |");
                sb.AppendLine();
            }

            if (r.RenderCpu is { } rc)
            {
                sb.AppendLine("## Render: main thread ghi lệnh vẽ · render thread thực thi");
                sb.AppendLine("Main thread dựng frame (culling, hàng đợi, lượt vẽ vật đặc / trong suốt: sắp xếp, SetPass, ghi lệnh draw call); render thread đưa lệnh cho driver rồi chờ GPU. SetPass và ghi lệnh draw call nằm bên trong các lượt vẽ của main thread. \"Chờ main thread gửi lệnh\" lớn chưa chắc là CPU nghẽn: trên Android khi GPU chậm, main thread đứng chờ (hạng mục \"Chờ VSync / GPU\") nên render thread rảnh. So GPU ms với frame time và phần main thread làm việc thật (trừ phần chờ) để biết bên nào là nút thắt.");
                sb.AppendLine();
                sb.AppendLine("| thread | mục | TB ms | p95 ms | max ms | % |");
                sb.AppendLine("|---|---|---|---|---|---|");
                foreach (var c in rc.Main)
                    sb.AppendLine($"| main | {c.Label} | {F(c.AvgMs, "0.00")} | {F(c.P95Ms, "0.00")} | {F(c.MaxMs)} | {F(c.SharePercent, "0")}% main thread |");
                foreach (var c in rc.Nested)
                    sb.AppendLine($"| main (bên trong) | {c.Label} | {F(c.AvgMs, "0.00")} | {F(c.P95Ms, "0.00")} | {F(c.MaxMs)} | {F(c.SharePercent, "0")}% main thread |");
                foreach (var c in rc.RenderThread)
                {
                    sb.AppendLine($"| render | {c.Label} | {F(c.AvgMs, "0.00")} | {F(c.P95Ms, "0.00")} | {F(c.MaxMs)} | {F(c.SharePercent, "0")}% render thread |");
                    if (c.Id == "rt_draw" && r.ThreadTime is { } tt)
                    {
                        sb.AppendLine($"| render (bên trong) | ↳ driver làm việc (CPU, ước tính) | {F(tt.DriverWorkMs, "0.00")} | — | — | {F(100 - tt.DriverWaitPercent, "0")}% mục driver |");
                        sb.AppendLine($"| render (bên trong) | ↳ chờ trong driver (phần lớn là chờ GPU, ước tính) | {F(tt.DriverWaitMs, "0.00")} | {F(tt.DriverWaitP95Ms, "0.00")} | — | {F(tt.DriverWaitPercent, "0")}% mục driver |");
                    }
                }
                sb.AppendLine();
                if (r.ThreadTime is { } threadTime)
                    sb.AppendLine(ThreadTimeNote(threadTime));
                sb.AppendLine();
            }

            if (r.TopHitches.Count > 0)
            {
                var withCpu = r.TopHitches.Any(h => h.Cpu.Count > 0);
                var withGpu = r.TopHitches.Any(h => h.GpuMs != null);
                sb.AppendLine("## Hitch nặng nhất");
                sb.AppendLine("| t (s) | frame | ms | " + (withGpu ? "GPU ms | " : "") + (withCpu ? "hạng mục CPU lớn nhất | " : "") + "marker tốn nhất | sự kiện gần nhất |");
                sb.AppendLine("|---|---|---|" + (withGpu ? "---|" : "") + (withCpu ? "---|" : "") + "---|---|");
                foreach (var h in r.TopHitches.Take(MaxHitches))
                {
                    var markers = h.Markers.Count == 0 ? "—" : string.Join(", ", h.Markers.Select(m => $"{m.Name} {F(m.Ms)}"));
                    var cpuCell = withCpu ? (h.Cpu.Count == 0 ? "— | " : string.Join(", ", h.Cpu.Select(m => $"{m.Name} {F(m.Ms)}")) + " | ") : "";
                    var gpuCell = withGpu ? $"{F(h.GpuMs)} | " : "";
                    sb.AppendLine($"| {F(h.Time, "0.00")} | {h.Frame} | {F(h.DeltaMs)} | {gpuCell}{cpuCell}{markers} | {h.NearestEvent ?? "—"} |");
                }
                sb.AppendLine();
            }

            if (r.Steps.Count > 0 && !(r.Steps.Count == 1 && r.Steps[0].Name == "session"))
            {
                var gpuCol = r.StepGroups.Any(g => g.GpuBusyPct != null);
                var drawCol = r.StepGroups.Any(g => g.DrawCallsAvg != null);
                var setPassCol = r.StepGroups.Any(g => g.SetPassCallsAvg != null);
                var trisCol = r.StepGroups.Any(g => g.TrianglesAvg != null);
                var extra = (gpuCol ? 1 : 0) + (drawCol ? 1 : 0) + (setPassCol ? 1 : 0) + (trisCol ? 1 : 0);
                sb.AppendLine("## Theo step (gộp mọi vòng)");
                sb.AppendLine("| step | lần chạy | lỗi | thời gian median / max (s) | FPS TB | p95 xấu nhất ms | max ms | jank / bigjank | stutter % | hitch | alloc KB/frame |" +
                              (gpuCol ? " GPU bận % |" : "") + (drawCol ? " draw call TB |" : "") + (setPassCol ? " SetPass TB |" : "") + (trisCol ? " tris TB |" : ""));
                sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|" + string.Concat(Enumerable.Repeat("---|", extra)));
                foreach (var g in r.StepGroups.OrderByDescending(x => x.WorstP95Ms ?? 0).Take(MaxSteps))
                    sb.AppendLine($"| {g.Name} | {g.Runs} | {g.Failed} | {F(g.MedianDurationSeconds, "0.00")} / {F(g.MaxDurationSeconds, "0.00")} | {F(g.AvgFps)} | {F(g.WorstP95Ms)} | {F(g.WorstMaxMs)} | {g.Janks} / {g.BigJanks} | {F(g.StutterPercent, "0.00")} | {g.Hitches} | {F(g.GcAllocKBPerFrame)} |" +
                                  (gpuCol ? $" {F(g.GpuBusyPct)} |" : "") + (drawCol ? $" {F(g.DrawCallsAvg, "0")} |" : "") +
                                  (setPassCol ? $" {F(g.SetPassCallsAvg, "0")} |" : "") + (trisCol ? $" {F(g.TrianglesAvg, "#,0")} |" : ""));
                sb.AppendLine();
                sb.AppendLine("Từng lần chạy (từng vòng) nằm trong `analysis.json` → `steps`.");
                sb.AppendLine();
            }

            AppendGpuSweep(sb, r);

            if (r.Loops is { } loops)
            {
                sb.AppendLine("## Memory cuối mỗi vòng");
                sb.AppendLine($"- {loops.Count} vòng ({loops.Failed} vòng lỗi), dùng {loops.PointsUsed} vòng để tính xu hướng" +
                              (loops.Count >= 4 ? " (bỏ vòng đầu)" : ""));
                sb.AppendLine($"- Xu hướng {loops.Basis ?? "—"}: **{F(loops.MemoryGrowthMBPer10Loops)} MB / 10 vòng** · managed heap: {F(loops.ManagedGrowthMBPer10Loops)} MB / 10 vòng");
                var shown = loops.Points.Count <= 12 ? loops.Points : loops.Points.Take(6).Concat(loops.Points.TakeLast(6)).ToList();
                sb.AppendLine();
                sb.AppendLine("| vòng | t (s) | system used MB | total reserved MB | managed MB | GFX MB |");
                sb.AppendLine("|---|---|---|---|---|---|");
                foreach (var p in shown)
                    sb.AppendLine($"| {p.Loop}{(p.Failed ? " (lỗi)" : "")} | {F(p.Time, "0")} | {F(p.SystemUsedMB)} | {F(p.TotalReservedMB)} | {F(p.ManagedHeapMB)} | {F(p.GfxUsedMB)} |");
                if (shown.Count < loops.Points.Count)
                    sb.AppendLine($"| … {loops.Points.Count - shown.Count} vòng giữa trong analysis.json | | | | | |");
                sb.AppendLine();
            }

            AppendStability(sb, r);

            if (r.Budget != null)
            {
                sb.AppendLine($"## Budget ({Path.GetFileName(r.Budget.File)})");
                sb.AppendLine($"{r.Budget.Passed} đạt · {r.Budget.Failed} không đạt · {r.Budget.Skipped} bỏ qua");
                sb.AppendLine();
                sb.AppendLine("| phạm vi | chỉ số | thực tế | giới hạn | kết quả |");
                sb.AppendLine("|---|---|---|---|---|");
                foreach (var c in r.Budget.Checks.OrderBy(c => c.Status == CheckStatus.Fail ? 0 : c.Status == CheckStatus.Skipped ? 2 : 1))
                    sb.AppendLine($"| {c.Scope} | {c.Metric} | {F(c.Actual, "0.##")} | {c.Op} {F(c.Limit, "0.##")} | {c.Status}{(c.Note != null ? " — " + c.Note : "")} |");
                sb.AppendLine();
            }

            if (r.Events.Total > 0)
            {
                sb.AppendLine("## Sự kiện");
                sb.AppendLine(string.Join(" · ", r.Events.CountsById.Take(MaxEvents).Select(kv => $"{kv.Key} ×{kv.Value}")));
                sb.AppendLine();
            }

            if (r.Warnings.Count > 0)
            {
                sb.AppendLine("## Cảnh báo");
                foreach (var w in r.Warnings)
                    sb.AppendLine("- " + w);
                sb.AppendLine();
            }

            sb.AppendLine("## Dữ liệu chi tiết");
            sb.AppendLine($"- `{ArtifactSchema.AnalysisFile}`: toàn bộ số liệu, timeline theo giây, top {r.TopHitches.Count} hitch, kết quả budget");
            sb.AppendLine($"- `{ArtifactSchema.EventsFile}`: sự kiện theo thời gian" + (r.Steps.Count > 0 ? $" · `{ArtifactSchema.StepsFile}`: kết quả từng step và memory cuối mỗi vòng" : ""));
            sb.AppendLine($"- `{ArtifactSchema.FramesFile}`: dữ liệu thô từng frame ({f.Total} dòng) — chỉ đọc khi thật cần");
            sb.AppendLine($"- `{ArtifactSchema.ReportFile}`: báo cáo trực quan (`perfkit report`)");
            var d = r.Diagnostics;
            if (d.Snapshots.Count > 0)
                sb.AppendLine($"- Memory snapshot ({d.Snapshots.Count}, mở bằng Memory Profiler, so đầu/cuối): " + string.Join(", ", d.Snapshots.Select(x => $"`{x}`")));
            if (d.ProfilerCaptures.Count > 0)
                sb.AppendLine($"- Profiler sau hitch ({d.ProfilerCaptures.Count}, Profiler → Load): " + string.Join(", ", d.ProfilerCaptures.Select(x => $"`{x}`")));
            if (d.Screenshots.Count > 0)
                sb.AppendLine($"- Ảnh chụp ({d.Screenshots.Count}): `{ArtifactSchema.ScreenshotsDir}/`");
            if (d.Errors != null)
                sb.AppendLine($"- `{ArtifactSchema.ErrorsFile}`: lỗi C# kèm stack");
            if (d.AnrTrace != null)
                sb.AppendLine($"- `{d.AnrTrace}`: trace ANR do Android ghi");
            return sb.ToString();
        }

        static void AppendGpuSweep(StringBuilder sb, AnalysisResult r)
        {
            if (r.GpuSweep is not { } s)
                return;
            var byGpu = s.Basis == "gpuBusy";
            sb.AppendLine("## Tìm nguyên nhân GPU (tắt từng thứ, so với baseline)");
            sb.AppendLine($"- Baseline: GPU bận **{F(s.BaselineGpuBusyPct)} %** · FPS {F(s.BaselineFps)} ({F(s.BaselineFrameMs, "0.00")} ms) · draw call {F(s.BaselineDrawCalls, "0")} · tris {F(s.BaselineTriangles, "#,0")}");
            sb.AppendLine($"- Trôi giữa baseline đầu và cuối: GPU {F(s.DriftGpuBusyPct)} điểm · frame {F(s.DriftFrameMs, "0.00")} ms → ngưỡng nhiễu " +
                          (byGpu ? $"{F(s.NoiseGpuBusyPct)} điểm GPU bận" : $"{F(s.NoiseFrameMs, "0.00")} ms"));
            sb.AppendLine($"- Xếp hạng theo {(byGpu ? "GPU bận % giảm" : "frame time giảm")}, lớn nhất trước; ✔ = vượt ngưỡng nhiễu.");
            foreach (var note in s.Notes)
                sb.AppendLine("- " + note);
            sb.AppendLine();
            sb.AppendLine("| # | tắt / ẩn | GPU bận % | Δ GPU (điểm) | % tải GPU | FPS | Δ frame ms | Δ draw call | Δ tris | rõ | nghĩa là |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            var i = 0;
            foreach (var row in s.Rows)
                sb.AppendLine($"| {++i} | {row.Label}{(row.Failed ? " (lỗi)" : "")} | {F(row.GpuBusyPct)} | {F(row.GpuBusyDelta)} | {F(row.GpuShareOfLoadPct, "0")} | {F(row.Fps)} | {F(row.FrameMsDelta, "0.00")} | {F(row.DrawCallsDelta, "0")} | {F(row.TrianglesDelta, "#,0")} | {(row.Significant ? "✔" : "")} | {row.Meaning} |");
            sb.AppendLine();
            sb.AppendLine("Đọc theo skill finding-root-cause (§GPU). Các nhóm ẩn có thể chồng nhau (một vật vừa là sprite vừa trong suốt): không cộng các dòng lại.");
            sb.AppendLine();
        }

        static void AppendStability(StringBuilder sb, AnalysisResult r)
        {
            var d = r.Diagnostics;
            if (d.Errors == null && d.Freezes == null && d.SessionExit == null && d.PreviousExit == null)
                return;

            sb.AppendLine("## Ổn định");
            if (d.SessionExit != null)
                sb.AppendLine($"- **Phiên này kết thúc bất thường: {d.SessionExit.Reason}** — {d.SessionExit.Description} (nguồn {d.SessionExit.Source})");
            if (d.PreviousExit != null)
                sb.AppendLine($"- Lần chạy trước phiên: {d.PreviousExit.Reason} — {d.PreviousExit.Description}");
            if (d.Freezes != null)
                sb.AppendLine(d.Freezes.Count == 0
                    ? "- Không có freeze main thread"
                    : $"- Freeze main thread: {d.Freezes.Count} lần, lâu nhất {F(d.Freezes.LongestSeconds)} s, {d.Freezes.Unrecovered} lần không hồi phục");
            if (d.Errors != null)
            {
                sb.AppendLine(d.Errors.Distinct == 0 ? "- Không có lỗi C#" : $"- Lỗi C#: {d.Errors.Distinct} loại, {d.Errors.Total} lần");
                foreach (var e in d.Errors.Top.Take(5))
                {
                    var at = e.Stack?.Split('\n')[0];
                    sb.AppendLine($"  - ×{e.Count} `{e.Type}` {e.Message}" + (at != null ? $" — `{at}`" : "") + $" (t={F(e.FirstTime, "0.0")} s)");
                }
            }
            sb.AppendLine();
        }

        static string VerdictText(AnalysisResult r) => r.Verdict switch
        {
            Verdicts.Pass => $"ĐẠT budget ({r.Budget?.Passed} chỉ số)",
            Verdicts.Fail => $"KHÔNG ĐẠT budget ({r.Budget?.Failed} chỉ số vượt ngưỡng)",
            _ => "chưa chấm (không có file budget)",
        };

        public const string GpuBusyNote =
            "GPU bận (%) đọc từ máy tính qua adb (`perfkit gpubusy`, /sys/class/kgsl/kgsl-3d0/gpubusy), độ phân giải ~1 s và căn theo đồng hồ máy tính: step ngắn (< 3 s) có ít mẫu nên số liệu không chính xác.";

        /// <summary>How the driver split was estimated, and the thread CPU time behind it (shared with the HTML report).</summary>
        public static string ThreadTimeNote(ThreadTimeStats t) =>
            $"Tách mục \"Driver thực thi draw call\" theo thời gian CPU thật của render thread (/proc schedstat, {t.Windows} cửa sổ ~1 s): " +
            $"render thread chạy CPU {F(t.RenderRunMs, "0.00")} ms/frame, chờ tới lượt CPU {F(t.RenderRunqueueMs, "0.00")}, ngủ {F(t.RenderSleepMs, "0.00")}" +
            (t.MainRunMs is { } m ? $"; main thread chạy CPU {F(m, "0.00")} ms/frame, chờ tới lượt CPU {F(t.MainRunqueueMs, "0.00")}" : "") +
            ". Chờ trong driver = ngủ − chờ main thread − chờ present, tối đa bằng mục driver. Là ước tính theo giây, gồm mọi kiểu chờ trong driver " +
            "(GPU chưa xong, bộ đệm GPU còn dùng, khoá); driver chờ kiểu quay vòng vẫn tính là làm việc. Chờ lớn → giảm tải GPU; làm việc lớn → giảm draw call / SetPass.";

        static void Row(StringBuilder sb, string name, string value) => sb.AppendLine($"| {name} | {value} |");

        static void RenderRow(StringBuilder sb, string name, CounterSummary? s)
        {
            if (s != null)
                Row(sb, name + " min / TB / p95 / max (mỗi frame)", $"{F(s.Min, "0")} / {F(s.Avg, "0")} / {F(s.P95, "0")} / {F(s.Max, "0")}");
        }
    }
}

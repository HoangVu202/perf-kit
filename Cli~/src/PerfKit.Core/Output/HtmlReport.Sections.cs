using System.Globalization;
using System.Text;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.AssetConfig;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;
using static PerfKit.Cli.Analysis.Analyzer;

namespace PerfKit.Cli.Output
{
    public static partial class HtmlReport
    {
        // ---- "chưa đo được": every missing number explains itself on click ------------------------------------------------

        /// <summary>Why a number is missing and how to get it next time.</summary>
        sealed record NotMeasured(string Reason, string How);

        /// <summary>A headline tile whose value is missing: "—" that opens the reason and how to measure it.</summary>
        static void NaTile(StringBuilder sb, string label, NotMeasured na) =>
            sb.Append("<div class=\"tile na\"><div class=\"tile-label\">").Append(E(label)).Append("</div>")
                .Append("<details class=\"na-d\"><summary><span class=\"tile-value\">—</span> <span class=\"na-tag\">chưa đo được · bấm để xem</span></summary>")
                .Append(NaBody(na)).Append("</details></div>");

        /// <summary>A missing chart / block inside a section: one line that expands to the reason and how to measure it.</summary>
        static void NaLine(StringBuilder sb, string title, NotMeasured na) =>
            sb.Append("<details class=\"na-d na-line\"><summary><strong>").Append(E(title)).Append("</strong> <span class=\"na-tag\">chưa đo được · bấm để xem</span></summary>")
                .Append(NaBody(na)).Append("</details>");

        static string NaBody(NotMeasured na) =>
            "<div class=\"na-body\"><p><b>Vì sao:</b> " + E(na.Reason) + "</p><p><b>Cách đo:</b> " + E(na.How) + "</p></div>";

        const string HostStatsHow =
            "Cắm máy (USB hoặc adb WiFi) và mở PerfKit Web ở trang Thiết bị trong suốt lúc đo. PerfKit đọc CPU / GPU / RAM của máy qua adb " +
            "và gộp vào session khi pull.";

        static NotMeasured NeedsDevBuild(AnalysisResult r, string what) => r.Session.IsDevelopmentBuild
            ? new($"Build là development nhưng {what} không có trong phiên này (counter của Unity không gắn được hoặc module tắt).",
                "Kiểm tra module tương ứng của PerfKit đang bật trong build, rồi đo lại.")
            : new($"Build release không có ProfilerRecorder nên Unity không cho đọc {what}.",
                "Build bản Development Build (File > Build Profiles > bật Development Build), cài lên máy rồi đo lại cùng kịch bản.");

        static NotMeasured NoSystem(AnalysisResult r, string what) => new(
            r.System == null
                ? $"Phiên này không có số liệu hệ thống Android ({what}): PerfKit không đọc được máy qua adb lúc đo."
                : $"Có số liệu hệ thống nhưng thiếu {what} (máy không cho đọc mục này).",
            HostStatsHow);

        static NotMeasured NoPower(AnalysisResult r) => r.System?.ChargingSeconds is > 0
            ? new("Máy cắm sạc / cáp USB suốt lúc đo nên Android không báo dòng xả pin (công suất chỉ đo được khi chạy bằng pin).",
                "Kết nối adb qua WiFi (trang Thiết bị → Chuyển sang WiFi), rút cáp USB, giữ cùng độ sáng màn hình rồi đo lại.")
            : NoSystem(r, "công suất / pin");

        static NotMeasured NoGpuBusy(AnalysisResult r)
        {
            var adreno = (r.Session.Gpu ?? "").Contains("Adreno", StringComparison.OrdinalIgnoreCase);
            return new(
                adreno || string.IsNullOrEmpty(r.Session.Gpu)
                    ? "Không có mẫu GPU bận trong phiên: PerfKit không đọc được /sys/class/kgsl/kgsl-3d0/gpubusy qua adb lúc đo."
                    : $"GPU của máy là {r.Session.Gpu}: % GPU bận chỉ đọc được trên GPU Adreno (Qualcomm).",
                adreno || string.IsNullOrEmpty(r.Session.Gpu)
                    ? HostStatsHow
                    : "Đo trên máy dùng chip Snapdragon (GPU Adreno), hoặc xem GPU time của Unity ở biểu đồ GPU.");
        }

        /// <summary>
        /// Reason + how-to for every chart tab, keyed like the script's descriptions. The script only reads the entry of a tab
        /// that has no data, so every tab is listed whether or not it was measured.
        /// </summary>
        static Dictionary<string, object> ChartReasons(AnalysisResult r)
        {
            static object J(NotMeasured na) => new { r = na.Reason, h = na.How };
            var thermal = new NotMeasured("Phiên này không có mẫu nhiệt độ (sự kiện thermal.sampled chỉ có trên Android, do module Thermal của PerfKit ghi).",
                "Đo trên máy Android với module Thermal của PerfKit bật (mặc định bật), phiên đủ dài (vài phút) để thấy xu hướng.");
            return new()
            {
                ["cpuPct"] = J(NoSystem(r, "CPU % của game / cả máy")),
                ["cpuMhz"] = J(NoSystem(r, "xung CPU")),
                ["cpuMain"] = J(NeedsDevBuild(r, "thời gian main thread theo hạng mục")),
                ["cpuRender"] = J(NeedsDevBuild(r, "thời gian render thread")),
                ["gpuBusy"] = J(NoGpuBusy(r)),
                ["gpuMhz"] = J(NoSystem(r, "xung GPU")),
                ["gpuTime"] = J(new("Unity không trả GPU time (FrameTimingManager) trên máy / bản build này.",
                    "Bật Player Settings > Other Settings > Frame Timing Stats, build lại và đo trên máy có hỗ trợ (đa số máy Android dùng Vulkan / GLES 3).")),
                ["memUnity"] = J(NeedsDevBuild(r, "bộ nhớ Unity (Total Reserved / Gfx)")),
                ["memPss"] = J(NoSystem(r, "PSS / RSS / Swap")),
                ["memAndroid"] = J(NoSystem(r, "chi tiết bộ nhớ Android")),
                ["memRam"] = J(NoSystem(r, "RAM cả máy")),
                ["memManaged"] = J(NeedsDevBuild(r, "managed heap")),
                ["memAlloc"] = J(NeedsDevBuild(r, "GC alloc mỗi frame")),
                ["powerMw"] = J(NoPower(r)),
                ["powerMa"] = J(NoPower(r)),
                ["powerV"] = J(NoSystem(r, "điện áp pin")),
                ["powerPct"] = J(NoSystem(r, "% pin")),
                ["battery"] = J(thermal),
                ["headroom"] = J(new("Máy không trả thermal headroom (chỉ có từ Android 11, và không phải máy nào cũng hỗ trợ).",
                    "Đo trên máy Android 11 trở lên; nếu máy vẫn không trả thì xem trạng thái nhiệt ở tab Nhiệt độ pin.")),
                ["draws"] = J(NeedsDevBuild(r, "draw call / batch")),
                ["tris"] = J(NeedsDevBuild(r, "số triangles")),
            };
        }

        // ---- Error / Exception ---------------------------------------------------------------------------------------------

        /// <summary>Every problem the run itself hit: C# exceptions, freezes, an abnormal exit, an aborted scenario. Red text.</summary>
        static void ErrorsSection(StringBuilder sb, List<(string Id, string Title)> toc, AnalysisResult r)
        {
            var d = r.Diagnostics;
            var errorCount = d.Errors?.Total ?? 0;
            var freezeCount = d.Freezes?.Count ?? 0;
            var aborted = string.Equals(r.Session.ScenarioResult, "aborted", StringComparison.OrdinalIgnoreCase);
            var exit = d.SessionExit is { Abnormal: true } ? d.SessionExit : null;
            var any = errorCount > 0 || freezeCount > 0 || aborted || exit != null || d.AnrTrace != null;

            Sec(sb, toc, "errors", "Error / Exception" + (any ? $" ({errorCount + freezeCount + (aborted ? 1 : 0) + (exit != null ? 1 : 0)})" : ""), open: any);
            if (!any && d.Errors != null)
                sb.Append("<p class=\"good\">Không phát hiện lỗi: không có exception C#, freeze hay thoát bất thường.</p>");

            var lines = new List<string>();
            if (exit != null)
                lines.Add($"App bị dừng bất thường: {exit.Reason} — {exit.Description}" + (exit.Source != null ? $" ({exit.Source})" : ""));
            if (aborted)
                lines.Add("Kịch bản dừng giữa chừng" + (r.Session.ScenarioReason != null ? ": " + r.Session.ScenarioReason : "") + ". Số liệu chỉ tính phần đã chạy.");
            if (d.Freezes is { Count: > 0 } fz)
                lines.Add($"Main thread bị treo {fz.Count} lần, lâu nhất {F(fz.LongestSeconds)} s" + (fz.Unrecovered > 0 ? $", {fz.Unrecovered} lần không hồi phục" : "") +
                    " — lúc t = " + string.Join(", ", fz.Items.Take(8).Select(i => F(i.Time, "0") + " s (" + F(i.Seconds, "0.0") + " s)")) + (fz.Items.Count > 8 ? ", …" : ""));
            if (d.AnrTrace != null)
                lines.Add("Có trace ANR (Android báo app không phản hồi): " + d.AnrTrace);
            if (lines.Count > 0)
            {
                sb.Append("<ul class=\"errlist\">");
                foreach (var l in lines) sb.Append("<li class=\"err\">").Append(E(l)).Append("</li>");
                sb.Append("</ul>");
            }

            if (d.Errors is { Top.Count: > 0 } errors)
            {
                sb.Append("<p class=\"err\"><strong>").Append(errors.Distinct).Append(" loại exception, ").Append(errors.Total).Append(" lần</strong> (nhiều nhất trước; bấm để xem stack).</p>");
                sb.Append("<div class=\"tw\"><table class=\"errtable\"><thead><tr><th class=\"num\">Lần</th><th class=\"num\">t đầu (s)</th><th>Loại</th><th>Thông điệp</th></tr></thead><tbody>");
                foreach (var e in errors.Top)
                {
                    sb.Append("<tr><td class=\"num err\">").Append(e.Count).Append("</td><td class=\"num\">").Append(F(e.FirstTime, "0.0"))
                        .Append("</td><td class=\"err\">").Append(E(e.Type)).Append("</td><td><span class=\"err\">").Append(E(e.Message)).Append("</span>");
                    if (e.Stack != null)
                        sb.Append("<details class=\"stack\"><summary>Stack</summary><pre>").Append(E(e.Stack)).Append("</pre></details>");
                    sb.Append("</td></tr>");
                }
                sb.Append("</tbody></table></div>");
                if (d.Screenshots.Count > 0)
                    sb.Append("<p class=\"muted note\">Ảnh màn hình lúc lỗi / freeze: ").Append(d.Screenshots.Count).Append(" ảnh trong thư mục ")
                        .Append(E(Bravestars.Perf.ArtifactSchema.ScreenshotsDir)).Append("/ của session.</p>");
            }

            if (d.Errors == null)
                NaLine(sb, "Exception C#", new("Phiên này không ghi lỗi C# (module bắt log lỗi của PerfKit không chạy).",
                    "Bật module Diagnostics / ghi lỗi của PerfKit trong build (mặc định bật), rồi đo lại."));
            if (d.Freezes == null)
                NaLine(sb, "Freeze main thread", new("Phiên này không có watchdog theo dõi main thread.",
                    "Bật watchdog của PerfKit (module Diagnostics) trong build, rồi đo lại."));
            sb.Append(EndSec);
        }

        // ---- Memory ----------------------------------------------------------------------------------------------------------

        /// <summary>
        /// Memory from the snapshots: one bar chart per total (Resident, Allocated, Native, Managed, Graphics, Untracked) with a
        /// bar per snapshot, then one short "Vấn đề" table (leak, duplicate, oversized, asset settings, growth) whose rows
        /// expand to the detail lists.
        /// </summary>
        static void MemorySection(StringBuilder sb, List<(string Id, string Title)> toc, MemoryReportData? m)
        {
            Sec(sb, toc, "memory", "Memory", open: true);
            if (m == null || m.Snapshots.Count == 0)
            {
                NaLine(sb, "Memory snapshot", m is { MissingExports.Count: > 0 }
                    ? new("Có file .snap nhưng chưa xuất ra số liệu (" + string.Join(", ", m.MissingExports) + ").",
                        "Mở session ở trang Sessions của PerfKit Web và bấm Tạo report (bật \"Tự động xuất snapshot memory\" trong Cài đặt), " +
                        "hoặc chạy perfkit snapshot <thư mục session>.")
                    : new("Phiên này không chụp memory snapshot nào.",
                        "Thêm bước chụp snapshot vào kịch bản (ví dụ mỗi lần vào level), hoặc chạy perfkit remote snapshot trong lúc đo; " +
                        "cần ít nhất 2 snapshot để thấy rò rỉ."));
                foreach (var w in m?.Warnings ?? Array.Empty<string>())
                    sb.Append("<p class=\"warn\">").Append(E(w)).Append("</p>");
                sb.Append(EndSec);
                return;
            }

            if (m.MissingExports.Count > 0)
                sb.Append("<p class=\"warn\">Còn snapshot chưa xuất: ").Append(E(string.Join(", ", m.MissingExports))).Append("</p>");
            if (m.Warnings.Count > 0)
            {
                sb.Append("<details class=\"more\"><summary>Ghi chú khi đọc snapshot (").Append(m.Warnings.Count).Append(")</summary><ul class=\"note\">");
                foreach (var w in m.Warnings) sb.Append("<li>").Append(E(w)).Append("</li>");
                sb.Append("</ul></details>");
            }

            MemoryCharts(sb, m);
            MemoryProblems(sb, m);

            if (m.Series.Count > 0)
            {
                sb.Append("<details class=\"more\"><summary>Đối tượng lớn nhất theo loại</summary>");
                ObjectBars(sb, m);
                sb.Append("</details>");
            }
            sb.Append(EndSec);
        }

        static readonly (string Label, string Note, Func<MemoryTotals, long> Pick)[] MemoryMetrics =
        {
            (MemoryPageData.ResidentLabel, "RAM thật đang dùng trên máy — số cần giảm", t => t.residentBytes),
            (MemoryPageData.AllocatedLabel, "vùng nhớ ảo đã cấp, gồm cả map file / runtime", t => t.totalCommittedBytes),
            ("Native", "bộ nhớ C++ của Unity: asset, scene, hệ thống", t => t.nativeBytes),
            ("Managed", "heap C# (object, list, string)", t => t.managedBytes),
            ("Graphics", "texture, mesh, render target trên GPU", t => t.graphicsBytes),
            ("Untracked", "plugin, SDK quảng cáo, .so, driver — ước tính", t => t.untrackedBytes),
        };

        static void MemoryCharts(StringBuilder sb, MemoryReportData m)
        {
            var n = m.Snapshots.Count;
            sb.Append("<p class=\"muted note\">Mỗi biểu đồ là một chỉ số, mỗi cột là một lần chụp theo thứ tự (")
                .Append(string.Join(" · ", m.Snapshots.Select((s, i) => (i + 1) + " = " + SnapLabel(s.SnapName))))
                .Append("). Rê chuột lên cột để xem số. ").Append(MemoryPageData.AllocatedNote).Append("</p>");
            sb.Append("<div class=\"memcharts\">");
            foreach (var (label, note, pick) in MemoryMetrics)
            {
                var values = m.Snapshots.Select(s => pick(s.Summary.Totals)).ToList();
                var last = values[^1];
                var delta = n > 1 ? MemDelta(values[0], last) : null;
                sb.Append("<div class=\"memchart").Append(label == MemoryPageData.ResidentLabel ? " main" : "").Append("\"><div class=\"mc-head\"><span class=\"mc-label\">")
                    .Append(E(label)).Append("</span><span class=\"mc-val\">").Append(Mem(last)).Append("</span>");
                if (delta != null)
                    sb.Append("<span class=\"mc-delta ").Append(values[^1] > values[0] ? "up" : "down").Append("\">").Append(delta).Append("</span>");
                sb.Append("</div><div class=\"mc-note\">").Append(E(note)).Append("</div>");
                var baseline = MemoryBarSvg(sb, m, values);
                if (baseline > 0)
                    sb.Append("<div class=\"mc-axis\">Trục bắt đầu từ ").Append(Mem((long)baseline)).Append(" để thấy rõ chênh lệch</div>");
                sb.Append("</div>");
            }
            sb.Append("</div>");
        }

        /// <summary>Bars of one total across the snapshots, value on top, snapshot number below. Unknown (-1) = empty slot.</summary>
        static double MemoryBarSvg(StringBuilder sb, MemoryReportData m, IReadOnlyList<long> values)
        {
            const double W = 300, H = 120, top = 16, bottom = 18;
            var n = values.Count;
            var known = values.Where(v => v >= 0).ToList();
            var max = Math.Max(1, known.Count == 0 ? 1 : known.Max());
            var min = known.Count == 0 ? 0 : known.Min();
            // Start the axis below the smallest bar so small changes between snapshots stay visible; the baseline is labelled.
            var baseline = known.Count < 2 || max == min ? 0 : Math.Max(0, min - (max - min) * 1.5);
            var slot = W / n;
            var bar = Math.Min(48, slot * 0.6);
            var inv = CultureInfo.InvariantCulture;
            sb.Append("<svg viewBox=\"0 0 300 120\" role=\"img\"><line class=\"gridline\" x1=\"0\" x2=\"300\" y1=\"")
                .Append((H - bottom).ToString("0.#", inv)).Append("\" y2=\"").Append((H - bottom).ToString("0.#", inv)).Append("\"/>");
            for (int i = 0; i < n; i++)
            {
                var cx = slot * i + slot / 2;
                var v = values[i];
                sb.Append("<g><title>").Append(E((i + 1) + ". " + SnapLabel(m.Snapshots[i].SnapName) + ": " + Mem(v))).Append("</title>");
                if (v >= 0)
                {
                    var h = Math.Max(2, (H - top - bottom) * (v - baseline) / Math.Max(1, max - baseline));
                    sb.Append("<rect class=\"mc-bar\" x=\"").Append((cx - bar / 2).ToString("0.#", inv)).Append("\" y=\"").Append((H - bottom - h).ToString("0.#", inv))
                        .Append("\" width=\"").Append(bar.ToString("0.#", inv)).Append("\" height=\"").Append(h.ToString("0.#", inv)).Append("\" rx=\"2\"/>");
                    if (n <= 12)
                        sb.Append("<text class=\"mc-num\" x=\"").Append(cx.ToString("0.#", inv)).Append("\" y=\"").Append((H - bottom - h - 4).ToString("0.#", inv))
                            .Append("\" text-anchor=\"middle\">").Append(MemShort(v)).Append("</text>");
                }
                else
                    sb.Append("<text class=\"mc-num\" x=\"").Append(cx.ToString("0.#", inv)).Append("\" y=\"").Append((H - bottom - 4).ToString("0.#", inv))
                        .Append("\" text-anchor=\"middle\">?</text>");
                sb.Append("<text class=\"axis-label\" x=\"").Append(cx.ToString("0.#", inv)).Append("\" y=\"").Append((H - 4).ToString("0.#", inv))
                    .Append("\" text-anchor=\"middle\">").Append(i + 1).Append("</text></g>");
            }
            sb.Append("</svg>");
            return baseline;
        }

        /// <summary>
        /// One row per problem kind with its count, the memory it costs and the three biggest items; each row expands to the
        /// full (capped) list.
        /// </summary>
        static void MemoryProblems(StringBuilder sb, MemoryReportData m)
        {
            var last = m.Snapshots[^1].Summary;
            sb.Append("<h3>Vấn đề</h3><p class=\"muted note\"><span class=\"conf sure\">Chắc chắn</span> = có bằng chứng rõ (đọc từ .meta của đúng 1 asset, hoặc 1 asset bị load nhiều bản). ")
                .Append("<span class=\"conf maybe\">Nghi ngờ</span> = suy ra theo quy tắc, cần kiểm tra lại trước khi sửa (tên trùng nhiều asset, so sánh theo median, snapshot khác trạng thái game…). ")
                .Append("<span class=\"conf fact\">Số đo</span> = con số đo được, chưa chắc là lỗi.</p>");
            sb.Append("<div class=\"tw\"><table class=\"probs\"><thead><tr><th>Vấn đề</th><th>Độ tin cậy</th><th class=\"num\">Số mục</th><th class=\"num\">Ảnh hưởng</th><th>Lớn nhất</th></tr></thead><tbody>");

            // Leak: growth across snapshots is only a leak when they were taken in the same game state
            const string leakWhy = "Tăng qua các snapshot; chỉ chắc là rò rỉ khi các snapshot chụp cùng một trạng thái game (ví dụ cùng màn Home).";
            if (m.Snapshots.Count < 2)
                ProblemRow(sb, "Rò rỉ (leak)", "—", "—", "—", "<span class=\"muted\">Cần ít nhất 2 snapshot cùng một trạng thái game để so.</span>", null);
            else
                ProblemRow(sb, "Rò rỉ (leak)", m.Leaks.Count == 0 ? "—" : ConfCell(0, m.Leaks.Count, leakWhy), m.Leaks.Count.ToString(CultureInfo.InvariantCulture),
                    m.Leaks.Count == 0 ? "—" : "+" + Mem(Math.Max(0, m.Leaks.Sum(l => l.Bytes[^1] - l.Bytes[0]))),
                    m.Leaks.Count == 0 ? "<span class=\"good\">Không phát hiện</span>"
                        : Top3(m.Leaks.OrderByDescending(l => l.Bytes[^1] - l.Bytes[0]).Select(l => ObjName(l.Name) + " <span class=\"muted\">" + E(l.Type) + " ×" + string.Join("→", l.Counts) + "</span>")),
                    m.Leaks.Count == 0 ? null : inner =>
                    {
                        inner.Append("<table><thead><tr><th>Độ tin cậy</th><th>Loại</th><th>Tên</th><th>Kiểu</th><th>Số lượng</th><th>Dung lượng</th></tr></thead><tbody>");
                        foreach (var l in m.Leaks.Take(MemoryListCap))
                            inner.Append("<tr><td>").Append(ConfTag(false, leakWhy)).Append("</td><td>").Append(E(l.Type)).Append("</td><td>").Append(ObjName(l.Name)).Append("</td><td>").Append(l.Kind).Append("</td><td>")
                                .Append(string.Join(" → ", l.Counts)).Append("</td><td>").Append(string.Join(" → ", l.Bytes.Select(Mem))).Append("</td></tr>");
                        inner.Append("</tbody></table>");
                        More(inner, m.Leaks.Count);
                    });

            // Duplicate
            // Asset types first: a duplicated texture / mesh / clip is usually the same asset loaded twice, while duplicated
            // components are usually several instances of one prefab. Certain = an asset type whose name maps to exactly one
            // asset file in the repo (so it really is one asset loaded several times).
            var dups = last.Duplicates.OrderBy(d => IsAssetType(d.Type) ? 0 : 1).ThenByDescending(d => d.WastedBytes).ToList();
            var where = m.Findings.Where(f => f.Kind == FindingKind.Duplicate)
                .GroupBy(f => (f.Type, f.ObjectName)).ToDictionary(g => g.Key, g => g.First());
            AssetFinding? Where(DuplicateGroup d) => where.TryGetValue((d.Type, d.Name), out var f) ? f : null;
            bool DupSure(DuplicateGroup d) => IsAssetType(d.Type) && Where(d) is { Certain: true };
            string DupWhy(DuplicateGroup d) => DupSure(d) ? "Asset có đúng 1 file trong repo nhưng có nhiều bản trong bộ nhớ: bị load nhiều lần."
                : IsAssetType(d.Type) ? "Cùng loại + tên + kích thước, nhưng không tìm được đúng 1 file asset trong repo (chưa có --repo, hoặc nhiều file cùng tên)."
                : "Component / object trùng thường chỉ là nhiều instance của cùng một prefab, không phải lãng phí.";
            var dupSure = dups.Count(DupSure);
            ProblemRow(sb, "Trùng lặp (duplicate)", dups.Count == 0 ? "—" : ConfCell(dupSure, dups.Count - dupSure, null), dups.Count.ToString(CultureInfo.InvariantCulture),
                dups.Count == 0 ? "—" : Mem(dups.Sum(d => d.WastedBytes)) + " lãng phí",
                dups.Count == 0 ? "<span class=\"good\">Không có</span>"
                    : Top3(dups.Select(d => ConfTag(DupSure(d), DupWhy(d)) + " " + ObjName(d.Name) + " <span class=\"muted\">" + E(d.Type) + " ×" + d.Count + ", " + Mem(d.WastedBytes) + "</span>")) +
                      "<div class=\"muted note\">Cùng loại + tên + kích thước. Component (ParticleSystem, RectTransform…) trùng thường chỉ là nhiều instance của một prefab; " +
                      "texture / mesh / audio trùng mới hay là asset bị load 2 lần.</div>",
                dups.Count == 0 ? null : inner =>
                {
                    inner.Append("<table><thead><tr><th>Độ tin cậy</th><th>Loại</th><th>Tên</th><th class=\"num\">Số bản</th><th class=\"num\">Mỗi bản</th><th class=\"num\">Lãng phí</th><th>Đường dẫn</th></tr></thead><tbody>");
                    foreach (var d in dups.Take(MemoryListCap))
                    {
                        var f = Where(d);
                        inner.Append("<tr><td>").Append(ConfTag(DupSure(d), DupWhy(d))).Append("</td><td>").Append(E(d.Type)).Append("</td><td>").Append(ObjName(d.Name))
                            .Append(f is { ThirdParty: true } ? " <span class=\"muted\">[SDK]</span>" : "")
                            .Append("</td><td class=\"num\">").Append(d.Count)
                            .Append("</td><td class=\"num\">").Append(Mem(d.BytesEach)).Append("</td><td class=\"num\">").Append(Mem(d.WastedBytes)).Append("</td><td>")
                            .Append(f == null || f.Paths.Count == 0 ? "—" : string.Join("<br>", f.Paths.Select(p => E(p)))).Append("</td></tr>");
                    }
                    inner.Append("</tbody></table>");
                    More(inner, dups.Count);
                });

            // Oversized: a rule of thumb (≥ 4× the median of its type), never certain
            var oversized = m.Findings.Where(f => f.Kind == FindingKind.Oversized).ToList();
            FindingRow(sb, "Quá lớn (oversize)", oversized, _ => false,
                "Lớn ≥ 4 lần median các object cùng loại; có thể là cố ý (ảnh nền, atlas lớn), cần xem lại.",
                "So với các object cùng loại (≥ 4 lần median).");
            // Asset settings read from .meta: certain when the object name maps to exactly one asset file
            var config = m.Findings.Where(f => f.Kind is not (FindingKind.Oversized or FindingKind.Duplicate)).ToList();
            FindingRow(sb, "Cấu hình asset", config, f => f.Certain,
                "Đọc từ .meta; Nghi ngờ khi tên object khớp nhiều file asset nên chưa biết đúng file nào.",
                config.Count == 0 ? null : string.Join(" · ", config.GroupBy(f => f.Kind).Select(g => KindName(g.Key) + " " + g.Count())));

            // Growth first → last: measured, but growing is not necessarily wrong
            if (m.FirstToLast is { } diff)
            {
                var grown = diff.Grown.Concat(diff.Added).Where(x => x.BytesAfter - Math.Max(0, x.BytesBefore) > 0)
                    .OrderByDescending(x => x.BytesAfter - Math.Max(0, x.BytesBefore)).ToList();
                ProblemRow(sb, "Tăng từ lần chụp đầu → cuối",
                    grown.Count == 0 ? "—" : "<span class=\"conf fact\" title=\"Đo được thật; tăng có thể là bình thường nếu 2 lần chụp ở 2 màn khác nhau.\">Số đo</span>",
                    grown.Count.ToString(CultureInfo.InvariantCulture),
                    grown.Count == 0 ? "—" : "+" + Mem(grown.Sum(x => x.BytesAfter - Math.Max(0, x.BytesBefore))),
                    grown.Count == 0 ? "<span class=\"muted\">Không có</span>"
                        : Top3(grown.Select(x => ObjName(x.Name) + " <span class=\"muted\">" + E(x.Type) + " " + Mem(Math.Max(0, x.BytesBefore)) + " → " + Mem(x.BytesAfter) + "</span>")),
                    grown.Count == 0 ? null : inner =>
                    {
                        DiffTable(inner, "Mới xuất hiện", diff.Added);
                        DiffTable(inner, "Tăng", diff.Grown);
                        DiffTable(inner, "Đã biến mất", diff.Removed);
                        DiffTable(inner, "Giảm", diff.Shrunk);
                    });
            }
            sb.Append("</tbody></table></div>");
        }

        static void FindingRow(StringBuilder sb, string title, IReadOnlyList<AssetFinding> rows, Func<AssetFinding, bool> sure, string maybeWhy, string? note)
        {
            var nSure = rows.Count(sure);
            ProblemRow(sb, title, rows.Count == 0 ? "—" : ConfCell(nSure, rows.Count - nSure, null), rows.Count.ToString(CultureInfo.InvariantCulture),
                rows.Count == 0 ? "—" : Mem(rows.Sum(f => f.Bytes)),
                rows.Count == 0 ? "<span class=\"good\">Không có</span>"
                    : Top3(rows.OrderByDescending(f => f.Bytes).Select(f => ConfTag(sure(f), sure(f) ? "Đọc từ .meta của đúng 1 file asset." : maybeWhy) + " " + E(f.Type) + " " + ObjName(f.ObjectName) +
                                                                          " <span class=\"muted\">" + Mem(f.Bytes) + (f.Paths.Count == 1 ? " · " + E(f.Paths[0]) : "") + "</span>")) +
                      (note != null ? "<div class=\"muted note\">" + E(note) + "</div>" : ""),
                rows.Count == 0 ? null : inner =>
                {
                    inner.Append("<table><thead><tr><th>Độ tin cậy</th><th>Loại</th><th>Asset</th><th class=\"num\">Dung lượng</th><th>Đường dẫn</th><th>Chi tiết</th></tr></thead><tbody>");
                    foreach (var f in rows.Take(MemoryListCap))
                        inner.Append("<tr><td>").Append(ConfTag(sure(f), sure(f) ? "Đọc từ .meta của đúng 1 file asset." : maybeWhy)).Append("</td><td>")
                            .Append(E(KindName(f.Kind))).Append("</td><td>").Append(E(f.Type)).Append(' ').Append(ObjName(f.ObjectName))
                            .Append(f.ThirdParty ? " <span class=\"muted\">[SDK]</span>" : "")
                            .Append("</td><td class=\"num\">").Append(Mem(f.Bytes)).Append("</td><td>")
                            .Append(f.Paths.Count == 0 ? "—" : string.Join("<br>", f.Paths.Select(p => E(p)))).Append("</td><td>").Append(E(f.Detail)).Append("</td></tr>");
                    inner.Append("</tbody></table>");
                    More(inner, rows.Count);
                });
        }

        /// <summary>One badge: "Chắc chắn" or "Nghi ngờ", with the reason as a tooltip.</summary>
        static string ConfTag(bool sure, string why) =>
            "<span class=\"conf " + (sure ? "sure" : "maybe") + "\" title=\"" + E(why) + "\">" + (sure ? "Chắc chắn" : "Nghi ngờ") + "</span>";

        /// <summary>A row's confidence: how many items are certain and how many only suspected.</summary>
        static string ConfCell(int sure, int maybe, string? why)
        {
            var parts = new List<string>();
            var t = why != null ? " title=\"" + E(why) + "\"" : "";
            if (sure > 0) parts.Add("<span class=\"conf sure\"" + t + ">Chắc chắn " + sure + "</span>");
            if (maybe > 0) parts.Add("<span class=\"conf maybe\"" + t + ">Nghi ngờ " + maybe + "</span>");
            return parts.Count == 0 ? "—" : string.Join(" ", parts);
        }

        static bool IsAssetType(string type) => type is "Texture2D" or "Mesh" or "AudioClip" or "Font" or "Material" or "Sprite"
            or "Shader" or "AnimationClip" or "Texture3D" or "Cubemap" or "TMP_FontAsset";

        static string KindName(FindingKind k) => k switch
        {
            FindingKind.ReadWriteEnabled => "Bật Read/Write",
            FindingKind.Uncompressed => "Không nén",
            FindingKind.MipmapsOnUi => "Mipmap trên UI",
            FindingKind.AudioDecompressOnLoad => "Audio giải nén khi load",
            FindingKind.LargeFontAtlas => "Font atlas lớn",
            FindingKind.Duplicate => "Trùng lặp",
            FindingKind.Oversized => "Quá lớn",
            _ => k.ToString(),
        };

        /// <summary>The three first items (already ordered), one per line; the HTML in each item is already escaped.</summary>
        static string Top3(IEnumerable<string> items) => string.Join("<br>", items.Take(3));

        /// <summary>A problem row; when <paramref name="detail"/> is given the title expands to the full list below the row.</summary>
        static void ProblemRow(StringBuilder sb, string title, string confHtml, string count, string impact, string topHtml, Action<StringBuilder>? detail)
        {
            sb.Append("<tr><td><strong>").Append(E(title)).Append("</strong></td><td>").Append(confHtml).Append("</td><td class=\"num\">").Append(E(count))
                .Append("</td><td class=\"num\">").Append(E(impact)).Append("</td><td>").Append(topHtml);
            if (detail != null)
            {
                var inner = new StringBuilder();
                detail(inner);
                sb.Append("<details class=\"more\"><summary>Xem tất cả</summary><div class=\"tw\">").Append(inner).Append("</div></details>");
            }
            sb.Append("</td></tr>");
        }
    }
}

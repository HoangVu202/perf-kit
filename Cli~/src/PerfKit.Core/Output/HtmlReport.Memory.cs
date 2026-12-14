using System.Text;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;

namespace PerfKit.Cli.Output
{
    public static partial class HtmlReport
    {
        /// <summary>Max rows shown in each of the duplicate / finding / diff / leak lists.</summary>
        public const int MemoryListCap = 50;

        static string Mem(long b) => b < 0 ? "không rõ" : (b / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";

        /// <summary>Escaped object name, with a muted tag when PerfKit itself created the object.</summary>
        static string ObjName(string? name) =>
            E(name) + (PerfKitObjects.IsOwn(name) ? " <span class=\"muted\">" + PerfKitObjects.Tag + "</span>" : "");

        static void More(StringBuilder sb, int total)
        {
            if (total > MemoryListCap)
                sb.Append("<p class=\"muted note\">… và ").Append(total - MemoryListCap).Append(" mục khác</p>");
        }

        /// <summary>
        /// Last-snapshot memory diff inside the compare section: the same <see cref="PerfKit.Cli.Compare.MemoryCompare"/> the
        /// Desktop compare page shows. Totals are coloured only when the pair is comparable (Blocked never colours).
        /// </summary>
        static void MemoryCompareSection(StringBuilder sb, PerfKit.Cli.Compare.MemoryCompare m, PerfKit.Cli.Compare.ComparabilityLevel level)
        {
            sb.Append("<h3>Memory (snapshot cuối mỗi bên)</h3>");
            if (m.Rows == null)
            {
                sb.Append("<p class=\"muted note\">").Append(E(m.Message)).Append("</p>");
                return;
            }

            sb.Append("<div class=\"tw\"><table><thead><tr><th>Tổng</th><th class=\"num\">Trước</th><th class=\"num\">Sau</th><th class=\"num\">Chênh lệch</th></tr></thead><tbody>");
            foreach (var t in PerfKit.Cli.Compare.ComparePageData.MemoryTotalCompareRows(m, level))
            {
                var cls = t.Colour == PerfKit.Cli.Compare.CompareColour.Better ? "better" : t.Colour == PerfKit.Cli.Compare.CompareColour.Worse ? "worse" : "";
                var arrow = cls == "better" ? "▲ tốt hơn " : cls == "worse" ? "▼ kém hơn " : "";
                sb.Append("<tr><td>").Append(t.Name).Append("</td><td class=\"num\">").Append(E(t.Before)).Append("</td><td class=\"num\">").Append(E(t.After))
                    .Append("</td><td class=\"num ").Append(cls).Append("\">").Append(arrow).Append(E(t.Delta)).Append("</td></tr>");
            }
            sb.Append("</tbody></table></div>");
            sb.Append("<p class=\"muted note\">").Append(MemoryPageData.AllocatedNote).Append("</p>");

            if (m.Rows.Count == 0)
            {
                sb.Append("<p class=\"muted note\">Hai snapshot giống nhau.</p>");
                return;
            }
            sb.Append("<div class=\"tw\"><table><thead><tr><th>Thay đổi</th><th>Loại</th><th>Tên</th><th class=\"num\">Chênh lệch</th><th class=\"num\">Dung lượng</th><th class=\"num\">Số bản</th></tr></thead><tbody>");
            foreach (var d in m.Rows.Take(MemoryListCap))
                sb.Append("<tr><td>").Append(E(d.Kind)).Append("</td><td>").Append(E(d.Type)).Append("</td><td>").Append(ObjName(d.Name))
                    .Append("</td><td class=\"num\">").Append(E(d.Delta)).Append("</td><td class=\"num\">").Append(E(d.Sizes))
                    .Append("</td><td class=\"num\">").Append(E(d.Counts)).Append("</td></tr>");
            sb.Append("</tbody></table></div>");
            More(sb, m.Total);
        }

        /// <summary>Short size for a bar label: KB under 1 MB so small objects do not all read "0.0 MB".</summary>
        static string MemShort(long b) => b <= 0 ? "—"
            : b < 1048576 ? (b / 1024.0).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " KB"
            : Mem(b);

        /// <summary>
        /// Sequential ramp for snapshot order (one hue, light → dark): the first capture is the lightest, the last the darkest.
        /// The tint is mixed into the surface so it stays opaque on both themes.
        /// </summary>
        static string SnapColor(int i, int count)
        {
            var pct = count <= 1 ? 100 : 35 + (int)Math.Round(65.0 * i / (count - 1));
            return pct >= 100 ? "var(--series-1)" : $"color-mix(in srgb, var(--series-1) {pct}%, var(--surface-0))";
        }

        static string SnapLabel(string snapName) => Path.GetFileNameWithoutExtension(snapName);

        /// <summary>
        /// One scrollable area grouped by native type: every listed object gets one horizontal bar per snapshot, stacked
        /// in capture order, so growth between captures shows as longer bars further down. Bars share one scale per type.
        /// </summary>
        static void ObjectBars(StringBuilder sb, MemoryReportData m)
        {
            int n = m.Snapshots.Count;
            if (m.Series.Count == 0) return;
            sb.Append("<h3>Đối tượng theo loại</h3><p class=\"muted note\">Top ").Append(MemoryAnalysis.TopN)
                .Append(" đối tượng lớn nhất của mỗi loại (cùng tên được cộng gộp). Mỗi đối tượng có ").Append(n == 1 ? "1 thanh" : n + " thanh, mỗi lần chụp một thanh theo thứ tự chụp")
                .Append("; thang đo riêng cho từng loại. Bấm vào một loại để xổ danh sách; rê chuột lên thanh để xem chi tiết.</p>");
            sb.Append("<div class=\"legend mlegend\">");
            for (int i = 0; i < n; i++)
                sb.Append("<span><i style=\"background:").Append(SnapColor(i, n)).Append("\"></i>").Append(E(SnapLabel(m.Snapshots[i].SnapName))).Append("</span>");
            sb.Append("</div><div class=\"memscroll\" tabindex=\"0\" aria-label=\"Đối tượng theo loại\">");
            foreach (var t in m.Series)
            {
                if (t.Items.Count == 0) continue;
                long max = Math.Max(1, t.Items.Max(it => it.Bytes.Max()));
                var change = n > 1 ? MemDelta(t.Bytes[0], t.Bytes[^1]) : null;
                sb.Append("<details class=\"mtype\"><summary class=\"mtype-head\"><strong>").Append(E(t.Type)).Append("</strong>")
                    .Append("<span class=\"mtype-size\">").Append(Mem(t.Bytes[^1])).Append("</span>")
                    .Append("<span class=\"muted\">").Append(t.Counts[^1]).Append(" đối tượng").Append(change != null ? " · " + change + " so với lần đầu" : "").Append("</span></summary>");
                if (n > 1)
                    sb.Append("<p class=\"muted note mtype-trend\">Qua các lần chụp: ").Append(string.Join(" → ", t.Bytes.Select(Mem)))
                        .Append(" · ").Append(string.Join(" → ", t.Counts)).Append(" đối tượng</p>");
                foreach (var it in t.Items)
                {
                    var name = string.IsNullOrWhiteSpace(it.Name) ? "(không tên)" : it.Name;
                    var copies = it.Counts.Max();
                    sb.Append("<div class=\"mitem\"><div class=\"mname\">").Append(ObjName(name))
                        .Append(copies > 1 ? " <span class=\"muted\">×" + copies + "</span>" : "").Append("</div><div class=\"mbars\">");
                    for (int i = 0; i < n; i++)
                    {
                        var b = it.Bytes[i];
                        var pct = b <= 0 ? 0 : Math.Max(0.5, b * 100.0 / max);
                        var color = SnapColor(i, n);
                        var tipText = SnapLabel(m.Snapshots[i].SnapName) + "|" + (b <= 0 ? "không có" : Mem(b)) + "|" + (b <= 0 ? "" : it.Counts[i] + " bản");
                        sb.Append("<div class=\"mbar-line\" data-color=\"").Append(E(color)).Append("\" data-tip=\"").Append(E(tipText)).Append("\"><span class=\"mtrack\"><span class=\"mbar\" style=\"width:")
                            .Append(pct.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)).Append("%;background:").Append(color)
                            .Append("\"></span></span><span class=\"mval\">").Append(MemShort(b)).Append("</span></div>");
                    }
                    sb.Append("</div></div>");
                }
                sb.Append("</details>");
            }
            sb.Append("</div>");
        }

        /// <summary>Signed MB change, or null when either side is unknown.</summary>
        static string? MemDelta(long before, long after)
        {
            if (before < 0 || after < 0) return null;
            var d = (after - before) / 1048576.0;
            return (d >= 0 ? "+" : "") + d.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }

        // MemorySection: see HtmlReport.Sections.cs

        static void DiffTable(StringBuilder sb, string title, IReadOnlyList<ObjectDelta> rows)
        {
            if (rows.Count == 0) return;
            sb.Append("<details><summary>").Append(E(title)).Append(" (").Append(rows.Count).Append(")</summary><div class=\"tw\"><table><thead><tr><th>Loại</th><th>Tên</th><th class=\"num\">Số lượng</th><th class=\"num\">Dung lượng</th></tr></thead><tbody>");
            foreach (var r in rows.Take(MemoryListCap))
                sb.Append("<tr><td>").Append(E(r.Type)).Append("</td><td>").Append(ObjName(r.Name)).Append("</td><td class=\"num\">").Append(r.CountBefore).Append(" → ").Append(r.CountAfter)
                    .Append("</td><td class=\"num\">").Append(Mem(r.BytesBefore)).Append(" → ").Append(Mem(r.BytesAfter)).Append("</td></tr>");
            sb.Append("</tbody></table></div>");
            More(sb, rows.Count);
            sb.Append("</details>");
        }
    }
}

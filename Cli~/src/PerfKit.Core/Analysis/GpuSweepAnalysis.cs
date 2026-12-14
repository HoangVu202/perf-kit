namespace PerfKit.Cli.Analysis
{
    /// <summary>
    /// Result of a GPU root-cause sweep (scenario gpu_root_cause / GpuSweep): measured steps named gpu.&lt;variant&gt;,
    /// each one rendering feature switched off, compared with gpu.baseline (+ gpu.baseline_end).
    /// </summary>
    public sealed class GpuSweepResult
    {
        /// <summary>"gpuBusy" when GPU busy % was read over adb for the steps, else "frameTime".</summary>
        public string Basis { get; set; } = "frameTime";
        public double? BaselineGpuBusyPct { get; set; }
        public double? BaselineFps { get; set; }
        public double? BaselineFrameMs { get; set; }
        public double? BaselineDrawCalls { get; set; }
        public double? BaselineTriangles { get; set; }
        /// <summary>gpu.baseline_end − gpu.baseline: how much the device drifted (heat, background work) during the sweep.</summary>
        public double? DriftGpuBusyPct { get; set; }
        public double? DriftFrameMs { get; set; }
        /// <summary>A change smaller than this is treated as noise (max of 3 points and twice the drift).</summary>
        public double? NoiseGpuBusyPct { get; set; }
        public double? NoiseFrameMs { get; set; }
        /// <summary>Baseline FPS at the frame-rate cap: frame time cannot show savings, only GPU busy % can.</summary>
        public bool FpsCapped { get; set; }
        /// <summary>Biggest saving first.</summary>
        public List<GpuSweepRow> Rows { get; set; } = new();
        public List<string> Notes { get; set; } = new();
    }

    public sealed class GpuSweepRow
    {
        /// <summary>Step name without the gpu. prefix, e.g. scale_050, no_shadows, hide.transparent, hide.shader:X.</summary>
        public string Variant { get; set; } = "";
        public string Label { get; set; } = "";
        /// <summary>What a large saving on this row means.</summary>
        public string Meaning { get; set; } = "";
        public bool Failed { get; set; }
        public double? GpuBusyPct { get; set; }
        public double? GpuBusyDelta { get; set; }
        /// <summary>GpuBusyDelta ÷ baseline GPU busy (%): share of the GPU load this feature costs.</summary>
        public double? GpuShareOfLoadPct { get; set; }
        public double? Fps { get; set; }
        public double? FrameMs { get; set; }
        public double? FrameMsDelta { get; set; }
        public double? DrawCallsDelta { get; set; }
        public double? TrianglesDelta { get; set; }
        /// <summary>The saving is larger than the noise of the run.</summary>
        public bool Significant { get; set; }
    }

    public static partial class Analyzer
    {
        public const string GpuSweepPrefix = "gpu.";
        const double MinGpuNoise = 3;
        const double MinFrameMsNoise = 0.5;

        static void FillGpuSweep(AnalysisResult r)
        {
            var steps = r.StepGroups.Where(g => g.Name.StartsWith(GpuSweepPrefix, StringComparison.Ordinal)).ToList();
            var start = steps.FirstOrDefault(g => g.Name == GpuSweepPrefix + "baseline");
            if (start == null)
                return;
            var end = steps.FirstOrDefault(g => g.Name == GpuSweepPrefix + "baseline_end");
            var bases = end != null ? new[] { start, end } : new[] { start };

            var s = new GpuSweepResult
            {
                BaselineGpuBusyPct = Mean(bases.Select(b => b.GpuBusyPct)),
                BaselineFps = Mean(bases.Select(b => b.AvgFps)),
                BaselineDrawCalls = Mean(bases.Select(b => b.DrawCallsAvg)),
                BaselineTriangles = Mean(bases.Select(b => b.TrianglesAvg)),
            };
            s.BaselineFrameMs = FrameMs(s.BaselineFps);
            s.Basis = s.BaselineGpuBusyPct != null ? "gpuBusy" : "frameTime";
            if (end != null)
            {
                s.DriftGpuBusyPct = Diff(end.GpuBusyPct, start.GpuBusyPct);
                s.DriftFrameMs = Diff(FrameMs(end.AvgFps), FrameMs(start.AvgFps));
            }
            else
            {
                s.Notes.Add("Thiếu gpu.baseline_end (kịch bản dừng sớm?): không ước lượng được độ trôi, ngưỡng nhiễu dùng mức tối thiểu.");
            }
            s.NoiseGpuBusyPct = s.BaselineGpuBusyPct != null ? R(Math.Max(MinGpuNoise, 2 * Math.Abs(s.DriftGpuBusyPct ?? 0))) : null;
            s.NoiseFrameMs = s.BaselineFrameMs != null ? R(Math.Max(MinFrameMsNoise, 2 * Math.Abs(s.DriftFrameMs ?? 0))) : null;

            var target = r.Session.TargetFrameRate is > 0 ? r.Session.TargetFrameRate : null;
            var cap = target ?? r.Session.RefreshRateHz;
            s.FpsCapped = s.BaselineFps != null && cap is > 0 && s.BaselineFps >= cap * 0.95;
            if (s.FpsCapped)
                s.Notes.Add($"FPS baseline ({F1(s.BaselineFps)}) đã chạm trần {F1(cap)}: tắt bớt không làm FPS tăng thêm, chỉ GPU bận % cho thấy phần tiết kiệm.");
            if (s.Basis == "frameTime")
                s.Notes.Add("Không có GPU bận % theo step (chưa kết nối PerfKit Desktop đọc gpubusy qua adb lúc đo): xếp hạng theo frame time, kém chính xác hơn.");
            if (s.DriftGpuBusyPct is { } drift && Math.Abs(drift) >= 10)
                s.Notes.Add($"Baseline cuối lệch baseline đầu {F1(drift)} điểm GPU bận: máy nóng lên hoặc có việc nền; chỉ tin các mức giảm lớn, nên để máy nguội rồi đo lại.");

            foreach (var g in steps)
            {
                if (g == start || g == end)
                    continue;
                var variant = g.Name[GpuSweepPrefix.Length..];
                var (label, meaning) = Describe(variant);
                var fms = FrameMs(g.AvgFps);
                var row = new GpuSweepRow
                {
                    Variant = variant,
                    Label = label,
                    Meaning = meaning,
                    Failed = g.Failed > 0,
                    GpuBusyPct = g.GpuBusyPct,
                    GpuBusyDelta = Diff(g.GpuBusyPct, s.BaselineGpuBusyPct),
                    Fps = g.AvgFps,
                    FrameMs = fms,
                    FrameMsDelta = Diff(fms, s.BaselineFrameMs),
                    DrawCallsDelta = Diff(g.DrawCallsAvg, s.BaselineDrawCalls),
                    TrianglesDelta = Diff(g.TrianglesAvg, s.BaselineTriangles),
                };
                if (row.GpuBusyDelta != null && s.BaselineGpuBusyPct is > 0)
                    row.GpuShareOfLoadPct = R(-row.GpuBusyDelta.Value / s.BaselineGpuBusyPct.Value * 100);
                row.Significant = s.Basis == "gpuBusy"
                    ? row.GpuBusyDelta is { } d && -d > s.NoiseGpuBusyPct
                    : !s.FpsCapped && row.FrameMsDelta is { } m && -m > s.NoiseFrameMs;
                s.Rows.Add(row);
            }

            s.Rows = s.Basis == "gpuBusy"
                ? s.Rows.OrderBy(x => x.GpuBusyDelta ?? double.MaxValue).ToList()
                : s.Rows.OrderBy(x => x.FrameMsDelta ?? double.MaxValue).ToList();
            r.GpuSweep = s;
        }

        /// <summary>Vietnamese label and what a large saving means, from the variant name GpuSweep uses.</summary>
        public static (string label, string meaning) Describe(string variant)
        {
            const string fill = "nghẽn ở khâu tô điểm ảnh (độ phân giải, vẽ đè, fragment shader) hoặc băng thông, không phải số tam giác";
            switch (variant)
            {
                case "scale_075": return ("Độ phân giải 75 %", "GPU giảm gần theo số điểm ảnh (−44 %) ⇒ " + fill);
                case "scale_050": return ("Độ phân giải 50 %", "GPU giảm gần theo số điểm ảnh (−75 %) ⇒ " + fill + "; giảm ít ⇒ nghẽn ở xử lý đỉnh / số lượt vẽ");
                case "no_shadows": return ("Tắt bóng đổ", "pass bóng đổ (vẽ cảnh thêm một lần vào shadow map) tốn: giảm shadow distance, bỏ cast shadow ở vật nhỏ, hoặc bóng giả (blob)");
                case "texture_mip2": return ("Texture nhỏ đi 4 lần (bỏ 2 mip)", "băng thông đọc texture: nén ASTC, giảm max size, bật mipmap cho texture 3D");
                case "no_msaa": return ("Tắt MSAA", "MSAA tốn băng thông / bộ nhớ trên màn này");
                case "no_depth_texture": return ("Tắt depth texture", "camera đang vẽ thêm pass depth chỉ để có depth texture: bỏ nếu không shader nào cần");
                case "hide.transparent": return ("Ẩn vật trong suốt", "vẽ đè (overdraw) của vật blend: thu nhỏ vùng trong suốt, bớt lớp chồng, dùng cutout / opaque khi được");
                case "hide.particle": return ("Ẩn particle", "particle tốn (thường do vẽ đè): ít hạt hơn, hạt nhỏ hơn, shader đơn giản");
                case "hide.ui": return ("Ẩn UI", "UI tốn: ảnh full màn hình trong suốt chồng nhau, mask, nhiều Canvas");
                case "hide.sprite": return ("Ẩn sprite", "sprite tốn: sprite lớn trong suốt chồng nhau, nền full màn hình");
                case "hide.spine": return ("Ẩn Spine", "nhân vật / hiệu ứng Spine tốn: nhiều đỉnh, nhiều vùng trong suốt");
                case "hide.mesh": return ("Ẩn mesh 3D", "mesh 3D tốn: so với giảm độ phân giải để biết là do số tam giác hay do tô điểm ảnh");
            }
            if (variant.StartsWith("hide.camera:", StringComparison.Ordinal))
                return ("Tắt camera " + variant["hide.camera:".Length..], "camera phụ này vẽ thêm một lượt (clear, render target riêng): gộp vào camera chính hoặc chỉ vẽ khi cần");
            if (variant.StartsWith("hide.shader:", StringComparison.Ordinal))
                return ("Ẩn shader " + variant["hide.shader:".Length..], "các vật dùng shader này tốn: xem shader (số lần đọc texture, phép tính, trong suốt) và số vật / diện tích chúng chiếm");
            if (variant.StartsWith("hide.", StringComparison.Ordinal))
                return ("Ẩn " + variant["hide.".Length..], "nhóm riêng của game này tốn GPU");
            return (variant, "");
        }

        static double? Mean(IEnumerable<double?> values)
        {
            var list = values.Where(v => v != null).Select(v => v!.Value).ToList();
            return list.Count > 0 ? R(list.Average()) : null;
        }

        static double? Diff(double? a, double? b) => a != null && b != null ? R(a.Value - b.Value) : null;

        static double? FrameMs(double? fps) => fps is > 0 ? R(1000 / fps.Value) : null;

        static string F1(double? v) => v?.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) ?? "—";
    }
}

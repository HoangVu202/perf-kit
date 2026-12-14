using PerfKit.Cli.Analysis;

namespace PerfKit.Cli.Compare
{
    public enum ComparabilityLevel { Ok, Caution, Blocked }

    public sealed record ComparabilityReason(ComparabilityLevel Level, string Code, string Message);

    /// <summary>Level is the worst reason level (Ok when none).</summary>
    public sealed record ComparabilityResult(ComparabilityLevel Level, IReadOnlyList<ComparabilityReason> Reasons, bool IsManual);

    /// <summary>Decides whether a before/after pair can be compared (spec §8b).</summary>
    public static class Comparability
    {
        public const double BatteryStartToleranceC = 3.0;
        public const double DurationTolerancePercent = 20.0;

        public static ComparabilityResult Check(AnalysisResult baseline, AnalysisResult current)
        {
            var b = baseline.Session;
            var c = current.Session;
            var reasons = new List<ComparabilityReason>();

            void Add(ComparabilityLevel level, string code, string message) =>
                reasons.Add(new ComparabilityReason(level, code, message));

            // Blocked
            if (b.DeviceModel != c.DeviceModel)
                Add(ComparabilityLevel.Blocked, "device_model", $"Khác máy: {Show(b.DeviceModel)} ≠ {Show(c.DeviceModel)}");
            if (b.Platform != c.Platform)
                Add(ComparabilityLevel.Blocked, "platform", $"Khác nền tảng: {Show(b.Platform)} ≠ {Show(c.Platform)}");
            if (b.ScenarioId != c.ScenarioId)
                Add(ComparabilityLevel.Blocked, "scenario", $"Khác kịch bản: {Show(b.ScenarioId, "thủ công")} ≠ {Show(c.ScenarioId, "thủ công")}");
            if (b.IsDevelopmentBuild != c.IsDevelopmentBuild)
                Add(ComparabilityLevel.Blocked, "build_type", $"Khác loại build: {Build(b.IsDevelopmentBuild)} ≠ {Build(c.IsDevelopmentBuild)}");
            if (b.IsEditor || c.IsEditor)
                Add(ComparabilityLevel.Blocked, "editor", $"Phiên chạy trong Editor: trước={YesNo(b.IsEditor)}, sau={YesNo(c.IsEditor)}");
            if (b.ScriptingBackend != c.ScriptingBackend)
                Add(ComparabilityLevel.Blocked, "scripting_backend", $"Khác scripting backend: {Show(b.ScriptingBackend)} ≠ {Show(c.ScriptingBackend)}");
            if (b.TargetFrameRate != c.TargetFrameRate)
                Add(ComparabilityLevel.Blocked, "target_fps", $"Khác target FPS: {Show(b.TargetFrameRate)} ≠ {Show(c.TargetFrameRate)}");
            if (Aborted(b) || Aborted(c))
                Add(ComparabilityLevel.Blocked, "scenario_aborted", $"Kịch bản bị hủy giữa chừng: trước={Show(b.ScenarioResult)}, sau={Show(c.ScenarioResult)}");

            // Caution
            bool isManual = b.ScenarioId == null && c.ScenarioId == null;
            if (isManual)
                Add(ComparabilityLevel.Caution, "manual", "Phiên thủ công: hai lần chơi không lặp lại được, chỉ mang tính tham khảo");

            int? statusB = baseline.Thermal?.MaxStatus, statusC = current.Thermal?.MaxStatus;
            if (statusB != statusC)
                Add(ComparabilityLevel.Caution, "thermal_status", $"Khác mức nhiệt tối đa: {Show(statusB)} ≠ {Show(statusC)}");

            double? batB = baseline.Thermal?.BatteryStartC, batC = current.Thermal?.BatteryStartC;
            if (batB.HasValue && batC.HasValue && Math.Abs(batC.Value - batB.Value) > BatteryStartToleranceC)
                Add(ComparabilityLevel.Caution, "battery_start",
                    $"Nhiệt pin lúc bắt đầu lệch: {batB.Value:0.#} °C ≠ {batC.Value:0.#} °C (> {BatteryStartToleranceC:0.#} °C)");

            if (DurationDiffers(b.DurationSeconds, c.DurationSeconds))
                Add(ComparabilityLevel.Caution, "duration",
                    $"Thời lượng lệch > {DurationTolerancePercent:0}%: {b.DurationSeconds:0.#}s ≠ {c.DurationSeconds:0.#}s");

            if (b.ApiLevel != c.ApiLevel)
                Add(ComparabilityLevel.Caution, "api_level", $"Khác API level: {Show(b.ApiLevel)} ≠ {Show(c.ApiLevel)}");

            // Ok-level note
            if (b.Version != c.Version)
                Add(ComparabilityLevel.Ok, "version", "Khác version — trường hợp trước/sau sửa");

            var level = reasons.Count == 0 ? ComparabilityLevel.Ok : reasons.Max(r => r.Level);
            return new ComparabilityResult(level, reasons, isManual);
        }

        private static bool Aborted(SessionSection s) =>
            s.ScenarioId != null && string.Equals(s.ScenarioResult, "aborted", StringComparison.OrdinalIgnoreCase);

        private static bool DurationDiffers(double before, double after)
        {
            if (before <= 0 && after <= 0) return false;
            if (before <= 0) return true;
            return Math.Abs(after - before) / before * 100.0 > DurationTolerancePercent;
        }

        private static string Show(string? v, string missing = "?") => string.IsNullOrEmpty(v) ? missing : v;
        private static string Show<T>(T? v) where T : struct => v.HasValue ? Convert.ToString(v.Value, System.Globalization.CultureInfo.InvariantCulture) ?? "?" : "?";
        private static string Build(bool dev) => dev ? "development" : "release";
        private static string YesNo(bool v) => v ? "có" : "không";
    }
}

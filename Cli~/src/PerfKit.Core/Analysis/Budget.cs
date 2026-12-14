using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PerfKit.Cli.Analysis
{
    /// <summary>
    /// perfkit.budget.json (overview §7.3). A limit is a number, or an object keyed by device tier
    /// (with optional "default"). Device tiers are matched in declaration order against the device model,
    /// '*' as wildcard, case-insensitive.
    /// </summary>
    public sealed class Budget
    {
        /// <summary>Metric name → (direction, how to read it). Lower-is-better unless listed in <see cref="MinMetrics"/>.</summary>
        public static readonly IReadOnlyDictionary<string, Func<AnalysisResult, double?>> GlobalMetrics =
            new Dictionary<string, Func<AnalysisResult, double?>>(StringComparer.Ordinal)
            {
                ["p50FrameMs"] = r => r.Frames.P50Ms,
                ["p95FrameMs"] = r => r.Frames.P95Ms,
                ["p99FrameMs"] = r => r.Frames.P99Ms,
                ["maxFrameMs"] = r => r.Frames.MaxMs,
                ["minAvgFps"] = r => r.Frames.AvgFps,
                ["hitchesPerMinute"] = r => r.Frames.HitchesPerMinute,
                ["janksPer10Min"] = r => r.Frames.JanksPer10Min,
                ["bigJanksPer10Min"] = r => r.Frames.BigJanksPer10Min,
                ["stutterPercent"] = r => r.Frames.StutterPercent,
                ["gcCollectionsPerMinute"] = r => r.Gc.CollectionsPerMinute,
                ["gcAllocKBPerFrame"] = r => r.Gc.AllocAvgKBPerFrame,
                ["managedHeapPeakMB"] = r => r.Memory.ManagedHeapPeakMB,
                ["managedHeapGrowthMB"] = r => r.Memory.ManagedHeapGrowthMB,
                ["systemUsedPeakMB"] = r => r.Memory.SystemUsedPeakMB,
                ["systemUsedGrowthMB"] = r => r.Memory.SystemUsedGrowthMB,
                ["drawCallsAvg"] = r => r.Render?.DrawCallsAvg,
                ["trianglesAvg"] = r => r.Render?.TrianglesAvg,
                ["memoryGrowthMBPer10Loops"] = r => r.Loops?.MemoryGrowthMBPer10Loops,
                ["managedGrowthMBPer10Loops"] = r => r.Loops?.ManagedGrowthMBPer10Loops,
                ["errorsDistinct"] = r => r.Diagnostics.Errors?.Distinct,
                ["freezes"] = r => r.Diagnostics.Freezes?.Count,
                ["failedSteps"] = r => r.Steps.Count == 0 ? null : r.Steps.Count(s => s.Failed),
                ["maxBatteryTempC"] = r => r.Thermal?.BatteryMaxC,
                ["batteryTempRiseC"] = r => r.Thermal?.BatteryRiseC,
                ["maxThermalStatus"] = r => r.Thermal?.MaxStatus,
                ["thermalThrottledSeconds"] = r => r.Thermal?.SecondsThrottled,
                ["appCpuAvgPct"] = r => r.System?.AppCpuAvg,
                ["totalCpuAvgPct"] = r => r.System?.TotalCpuAvg,
                ["pssPeakMB"] = r => r.System?.PssPeakMB,
                ["swapPeakMB"] = r => r.System?.SwapPeakMB,
                ["powerAvgMW"] = r => r.System?.PowerAvgMW,
            };

        /// <summary>Why a global metric can be missing, for the "skipped" note.</summary>
        static readonly IReadOnlyDictionary<string, string> MissingReasons = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["memoryGrowthMBPer10Loops"] = "needs a scenario with at least 3 successful loops",
            ["managedGrowthMBPer10Loops"] = "needs a scenario with at least 3 successful loops",
            ["errorsDistinct"] = "error watcher was off",
            ["freezes"] = "ANR watchdog was off",
            ["failedSteps"] = "no scenario steps in this session",
            ["maxBatteryTempC"] = "no thermal samples (Android only, thermal monitor on)",
            ["batteryTempRiseC"] = "no thermal samples (Android only, thermal monitor on)",
            ["maxThermalStatus"] = "no thermal status (Android 10+, thermal monitor on)",
            ["thermalThrottledSeconds"] = "no thermal status (Android 10+, thermal monitor on)",
            ["appCpuAvgPct"] = "no system samples (Android only, system monitor on)",
            ["totalCpuAvgPct"] = "no total CPU (most devices hide it from apps: connect the device to PerfKit Desktop over USB / WiFi while measuring)",
            ["pssPeakMB"] = "no system samples (Android only, system monitor on)",
            ["swapPeakMB"] = "no system samples (Android only, system monitor on)",
            ["powerAvgMW"] = "no on-battery samples (charger / USB cable plugged in the whole time, or the device does not report the current)",
        };

        public static readonly IReadOnlyDictionary<string, Func<StepStats, double?>> StepMetrics =
            new Dictionary<string, Func<StepStats, double?>>(StringComparer.Ordinal)
            {
                ["p95FrameMs"] = s => s.P95Ms,
                ["p99FrameMs"] = s => s.P99Ms,
                ["maxFrameMs"] = s => s.MaxMs,
                ["minAvgFps"] = s => s.AvgFps,
                ["hitches"] = s => s.Hitches,
                ["janks"] = s => s.Janks,
                ["bigJanks"] = s => s.BigJanks,
                ["stutterPercent"] = s => s.StutterPercent,
                ["gcAllocKBPerFrame"] = s => s.GcAllocKBPerFrame,
                ["durationSeconds"] = s => s.DurationSeconds,
                ["appCpuPct"] = s => s.AppCpuPct,
                ["pssPeakMB"] = s => s.PssPeakMB,
                ["powerMW"] = s => s.PowerMW,
            };

        static readonly HashSet<string> MinMetrics = new(StringComparer.Ordinal) { "minAvgFps" };

        readonly List<(string tier, Regex[] patterns)> tiers = new();
        readonly JsonObject global;
        readonly JsonObject steps;

        Budget(string path, JsonObject root)
        {
            Path = path;
            if (root["deviceTiers"] is JsonObject tierObj)
            {
                foreach (var (tier, node) in tierObj)
                {
                    var patterns = node is JsonArray arr
                        ? arr.Select(p => p?.GetValue<string>()).Where(p => !string.IsNullOrEmpty(p)).Select(p => Glob(p!)).ToArray()
                        : Array.Empty<Regex>();
                    tiers.Add((tier, patterns));
                }
            }
            global = root["global"] as JsonObject ?? new JsonObject();
            steps = root["steps"] as JsonObject ?? new JsonObject();
        }

        public string Path { get; }

        public static Budget Load(string path)
        {
            if (!File.Exists(path))
                throw new CliException($"Budget file {path} not found.");
            try
            {
                var root = JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true,
                }) as JsonObject ?? throw new CliException($"Budget file {path} must be a JSON object.");
                return new Budget(System.IO.Path.GetFullPath(path), root);
            }
            catch (JsonException e)
            {
                throw new CliException($"Budget file {path} is not valid JSON: {e.Message}");
            }
        }

        public string? ResolveTier(string? deviceModel)
        {
            var model = deviceModel ?? "";
            foreach (var (tier, patterns) in tiers)
            {
                if (patterns.Any(p => p.IsMatch(model)))
                    return tier;
            }
            return null;
        }

        public BudgetSection Evaluate(AnalysisResult r)
        {
            var tier = ResolveTier(r.Session.DeviceModel);
            var section = new BudgetSection { File = Path, Tier = tier };

            foreach (var (metric, node) in global)
            {
                var check = NewCheck("global", metric, node, tier);
                if (!GlobalMetrics.TryGetValue(metric, out var read))
                    check.Note = "unknown metric";
                else
                    Decide(check, read(r), MissingReasons.GetValueOrDefault(metric));
                section.Checks.Add(check);
            }

            foreach (var (key, node) in steps)
            {
                if (node is not JsonObject metrics)
                    continue;

                // "scenarioId/stepName" or "stepName". Worst value over all loops of the step is checked.
                var slash = key.IndexOf('/');
                var scenario = slash >= 0 ? key[..slash] : null;
                var stepName = slash >= 0 ? key[(slash + 1)..] : key;
                var matching = scenario != null && scenario != r.Session.ScenarioId
                    ? new List<StepStats>()
                    : r.Steps.Where(s => s.Name == stepName).ToList();

                foreach (var (metric, limitNode) in metrics)
                {
                    var check = NewCheck("step:" + key, metric, limitNode, tier);
                    if (!StepMetrics.TryGetValue(metric, out var read))
                    {
                        check.Note = "unknown metric";
                    }
                    else
                    {
                        var values = matching.Select(read).Where(v => v.HasValue).Select(v => v!.Value).ToList();
                        double? worst = values.Count == 0 ? null : check.Op == ">=" ? values.Min() : values.Max();
                        Decide(check, worst, matching.Count == 0 ? "step not found in this session" : null);
                    }
                    section.Checks.Add(check);
                }
            }

            section.Passed = section.Checks.Count(c => c.Status == CheckStatus.Pass);
            section.Failed = section.Checks.Count(c => c.Status == CheckStatus.Fail);
            section.Skipped = section.Checks.Count(c => c.Status == CheckStatus.Skipped);
            return section;
        }

        static BudgetCheck NewCheck(string scope, string metric, JsonNode? limitNode, string? tier)
        {
            return new BudgetCheck
            {
                Scope = scope,
                Metric = metric,
                Op = MinMetrics.Contains(metric) ? ">=" : "<=",
                Limit = ResolveLimit(limitNode, tier),
            };
        }

        static void Decide(BudgetCheck check, double? actual, string? skipReason)
        {
            check.Actual = actual.HasValue ? Math.Round(actual.Value, 3) : null;
            if (check.Note != null)
                return;
            if (check.Limit == null)
            {
                check.Note = "no limit for this device tier";
                return;
            }
            if (actual == null)
            {
                check.Note = skipReason ?? "metric not available in this session";
                return;
            }

            var ok = check.Op == ">=" ? actual.Value >= check.Limit.Value : actual.Value <= check.Limit.Value;
            check.Status = ok ? CheckStatus.Pass : CheckStatus.Fail;
        }

        static double? ResolveLimit(JsonNode? node, string? tier)
        {
            switch (node)
            {
                case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                    return v.GetValue<double>();
                case JsonObject o:
                    var byTier = tier != null ? o[tier] : null;
                    var chosen = byTier ?? o["default"];
                    return chosen is JsonValue cv && cv.GetValueKind() == JsonValueKind.Number ? cv.GetValue<double>() : null;
                default:
                    return null;
            }
        }

        static Regex Glob(string pattern) =>
            new("^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

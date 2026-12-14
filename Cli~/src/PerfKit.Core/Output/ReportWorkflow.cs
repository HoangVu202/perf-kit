using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Compare;
using PerfKit.Cli.Data;
using PerfKit.Cli.Snapshot;

namespace PerfKit.Cli.Output
{
    /// <summary>Inputs of one report run; the CLI maps its options onto this, the Desktop passes the defaults.</summary>
    public sealed class ReportOptions
    {
        public string? BudgetPath { get; init; }
        public string? GpuBusyPath { get; init; }
        public string? ComparePath { get; init; }
        public string? ChartEventsOption { get; init; }
        public string? ReportConfigPath { get; init; }
        /// <summary>gameId to Unity repo, used to enrich memory findings (<see cref="GameRepos.RepoFor"/>).</summary>
        public IReadOnlyDictionary<string, string>? RepoMap { get; init; }
        /// <summary>The CLI --repo value: used for the session's own gameId instead of <see cref="RepoMap"/>.</summary>
        public string? RepoOverride { get; init; }
    }

    public sealed record ReportOutcome(string ReportPath, AnalysisResult Result);

    /// <summary>
    /// Analyze + write analysis.json/digest.md + build and write report.html. Shared by `perfkit report` and the Desktop
    /// Sessions page so both produce the same files. <paramref name="log"/> receives the diagnostic lines the CLI prints to stderr.
    /// </summary>
    public static class ReportWorkflow
    {
        public static ReportOutcome Generate(string sessionDir, ReportOptions options, Action<string>? log = null)
        {
            var budgetPath = options.BudgetPath;
            var budget = budgetPath != null ? Budget.Load(budgetPath) : null;

            var data = SessionData.Load(sessionDir, options.GpuBusyPath);
            var result = Analyzer.Analyze(data, budget);
            AnalysisFiles.Write(result);

            // The comparison goes to its own file with only the comparison in it; report.html stays the single-session report.
            string? comparePath = null;
            if (options.ComparePath != null)
            {
                var baseDir = SessionLocator.Resolve(options.ComparePath, log);
                var baselineData = SessionData.Load(baseDir);
                var baseline = Analyzer.Analyze(baselineData, budget);
                var comparison = SessionComparer.Compare(baseline, baselineData.Frames, result, data.Frames);
                var memoryCompare = ComparePageData.SafeMemory(baseDir, sessionDir);
                comparePath = Path.Combine(sessionDir, CompareFileName(baseDir));
                File.WriteAllText(comparePath, HtmlReport.BuildComparison(baseline, result, comparison, memoryCompare), new System.Text.UTF8Encoding(false));
            }

            var (eventIds, eventSource) = ChartEvents.Resolve(options.ChartEventsOption, options.ReportConfigPath, budgetPath);
            var events = ChartEvents.Select(data.Events, eventIds);
            log?.Invoke($"chart events ({eventSource}): {string.Join(", ", eventIds)} → {events.Count} marker(s)");

            var repo = options.RepoOverride ?? GameRepos.RepoForSession(sessionDir, options.RepoMap ?? new Dictionary<string, string>());
            var memory = MemoryReportData.Build(sessionDir, repo);

            var html = HtmlReport.Build(result, data.Frames, null, memory, events, eventIds);
            var path = Path.Combine(sessionDir, ArtifactSchema.ReportFile);
            File.WriteAllText(path, html, new System.Text.UTF8Encoding(false));
            // with --compare the caller opens the comparison
            return new ReportOutcome(comparePath ?? path, result);
        }

        /// <summary>compare_&lt;baseline session folder&gt;.html, written in the newer session's folder.</summary>
        public static string CompareFileName(string baselineDir) =>
            "compare_" + Path.GetFileName(Path.TrimEndingDirectorySeparator(baselineDir)) + ".html";
    }
}

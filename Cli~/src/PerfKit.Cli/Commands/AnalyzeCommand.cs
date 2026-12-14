using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;
using static PerfKit.Cli.Analysis.Analyzer;

namespace PerfKit.Cli.Commands
{
    public static class AnalyzeCommand
    {
        public static int Run(CliArgs args)
        {
            var result = AnalyzeAndWrite(args.PositionalOrNull(0), args.Option("budget"), args.Option("gpubusy"));
            if (!args.Flag("quiet"))
                PrintSummary(result);
            return result.Verdict == Verdicts.Fail ? ExitCodes.BudgetFailed : ExitCodes.Ok;
        }

        public static AnalysisResult AnalyzeAndWrite(string? sessionPath, string? budgetPath, string? gpuBusyPath = null)
        {
            var dir = SessionLocator.Resolve(sessionPath, Console.Error.WriteLine);
            var data = SessionData.Load(dir, gpuBusyPath);
            var budget = budgetPath != null ? Budget.Load(budgetPath) : null;
            var result = Analyze(data, budget);
            AnalysisFiles.Write(result);
            return result;
        }

        static void PrintSummary(AnalysisResult r)
        {
            var f = r.Frames;
            Console.WriteLine($"{r.Session.SessionId}  {r.Session.DeviceModel}  {F(r.Session.DurationSeconds, "0")} s");
            Console.WriteLine($"  fps {F(f.AvgFps)} · p95 {F(f.P95Ms)} ms · p99 {F(f.P99Ms)} ms · hitches {f.Hitches} ({F(f.HitchesPerMinute)}/min)");
            if (r.GpuBusy is { Avg: not null } gb)
                Console.WriteLine($"  gpu busy {F(gb.Avg)}% avg · p95 {F(gb.P95)}% · max {F(gb.Max)}% ({gb.Samples} samples)");
            if (r.Budget != null)
                Console.WriteLine($"  budget: {r.Budget.Passed} pass, {r.Budget.Failed} fail, {r.Budget.Skipped} skipped → {r.Verdict.ToUpperInvariant()}");
            foreach (var issue in r.Issues.Take(5))
                Console.WriteLine($"  [{issue.Severity}] {issue.Title}");
            Console.WriteLine($"  → {Path.Combine(r.Session.Directory, Bravestars.Perf.ArtifactSchema.DigestFile)}");
        }
    }

    public static class ListCommand
    {
        public static int Run(CliArgs args)
        {
            var root = Path.GetFullPath(args.PositionalOrNull(0) ?? "perf-data");
            if (!Directory.Exists(root))
                throw new CliException($"{root} does not exist.");

            var sessions = SessionLocator.FindSessions(root).OrderByDescending(s => s.StartUtc).ToList();
            if (sessions.Count == 0)
            {
                Console.WriteLine("No sessions.");
                return ExitCodes.Ok;
            }

            Console.WriteLine($"{"start (UTC)",-20} {"duration",8} {"verdict",-10} {"label/scenario",-20} path");
            foreach (var s in sessions)
            {
                var duration = s.Meta["durationSeconds"] is System.Text.Json.Nodes.JsonValue dv && dv.TryGetValue<double>(out var secs) ? secs.ToString("0") + " s" : "?";
                var verdict = s.Meta["verdict"]?.ToString() ?? (s.Meta["analyzed"]?.ToString() == "true" ? "analyzed" : "-");
                var label = s.Meta["scenarioId"]?.ToString() ?? s.Meta["label"]?.ToString() ?? "";
                Console.WriteLine($"{s.StartUtc:yyyy-MM-dd HH:mm:ss} {duration,8} {verdict,-10} {label,-20} {Path.GetRelativePath(root, s.Directory)}");
            }
            return ExitCodes.Ok;
        }
    }
}

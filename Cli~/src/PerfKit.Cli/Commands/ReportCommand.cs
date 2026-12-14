using Bravestars.Perf;
using PerfKit.Cli.Analysis;
using PerfKit.Cli.Data;
using PerfKit.Cli.Output;

namespace PerfKit.Cli.Commands
{
    public static class ReportCommand
    {
        public static int Run(CliArgs args)
        {
            var dir = SessionLocator.Resolve(args.PositionalOrNull(0), Console.Error.WriteLine);
            var outcome = ReportWorkflow.Generate(dir, new ReportOptions
            {
                BudgetPath = args.Option("budget"),
                GpuBusyPath = args.Option("gpubusy"),
                ComparePath = args.Option("compare"),
                ChartEventsOption = args.Option("chart-events"),
                ReportConfigPath = args.Option("report-config"),
                RepoOverride = args.Option("repo"),
            }, Console.Error.WriteLine);
            Console.WriteLine(outcome.ReportPath);
            return outcome.Result.Verdict == Verdicts.Fail ? ExitCodes.BudgetFailed : ExitCodes.Ok;
        }
    }
}

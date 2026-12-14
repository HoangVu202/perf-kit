using PerfKit.Cli.Validation;

namespace PerfKit.Cli.Commands
{
    public static class ValidateCommand
    {
        public static int Run(CliArgs args)
        {
            var path = args.PositionalOrNull(0) ?? throw new CliException("Usage: perfkit validate <session|file>");
            var report = SessionValidator.Validate(path);
            foreach (var i in report.Issues)
                Console.WriteLine($"{(i.Severity == Severity.Error ? "ERROR" : "WARN")} {i.Code}: {i.Message}");
            if (report.IsValid)
                Console.WriteLine($"OK {report.SessionDir}");
            return report.IsValid ? ExitCodes.Ok : ExitCodes.Error;
        }
    }
}

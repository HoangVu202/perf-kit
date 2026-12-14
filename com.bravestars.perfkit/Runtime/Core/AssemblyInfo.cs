using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PerfKit.Tests.Editor")]
[assembly: InternalsVisibleTo("PerfKit.Editor.Automation")]
// perf.* commands take the services in their constructor: PerfKit registers them itself.
[assembly: Bravestars.Automation.SelfRegisteredCommands]

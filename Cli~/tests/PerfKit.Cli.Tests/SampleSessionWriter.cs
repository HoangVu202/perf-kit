using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SampleSessionWriter
    {
        /// <summary>
        /// Regenerates samples/sessions/ (for trying the CLI without a device) when PERFKIT_WRITE_SAMPLES=1.
        /// A no-op in normal test runs.
        /// </summary>
        [Fact]
        public void WriteSamplesWhenRequested()
        {
            if (Environment.GetEnvironmentVariable("PERFKIT_WRITE_SAMPLES") != "1")
                return;

            var target = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/sessions"));
            if (Directory.Exists(target))
                Directory.Delete(target, true);

            using var s = new SyntheticSession(model: "SM-A055F", frames: 7200, managedGrowthPerFrame: 4000);
            s.AddScenario(loops: 12, growthMBPerLoop: 1.5);
            var dest = Path.Combine(target, Path.GetRelativePath(s.Root, s.Directory));
            Directory.CreateDirectory(dest);
            foreach (var f in Directory.GetFiles(s.Directory, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(dest, Path.GetRelativePath(s.Directory, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
        }
    }
}

using PerfKit.Cli.Snapshot;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class SnapshotExportGateTests
    {
        sealed class Collect : IProgress<string>
        {
            public List<string> Items = new();
            public void Report(string value) { lock (Items) Items.Add(value); }
        }

        [Fact]
        public async Task TwoConcurrentExports_Serialize_AndSecondReportsWaiting()
        {
            var active = 0;
            var maxActive = 0;
            var release = new TaskCompletionSource();
            var started = new TaskCompletionSource();
            var log = new Collect();

            async Task<int> Work(bool first)
            {
                var now = Interlocked.Increment(ref active);
                lock (log) maxActive = Math.Max(maxActive, now);
                if (first) { started.SetResult(); await release.Task; }
                Interlocked.Decrement(ref active);
                return 1;
            }

            var t1 = SnapshotExportGate.RunAsync(() => Work(true), log, CancellationToken.None);
            try
            {
                await started.Task;
                var t2 = SnapshotExportGate.RunAsync(() => Work(false), log, CancellationToken.None);
                await Task.Delay(100);
                Assert.False(t2.IsCompleted);
                Assert.Contains(SnapshotExportGate.WaitingNote, log.Items);
                release.TrySetResult();
                await Task.WhenAll(t1, t2);
                Assert.Equal(1, maxActive);
            }
            finally
            {
                release.TrySetResult(); // never leave the static gate held
                try { await t1; } catch (Exception) { }
            }
        }

        [Fact]
        public async Task WaitingExport_CanBeCancelled_AndGateIsReleased()
        {
            var release = new TaskCompletionSource();
            var started = new TaskCompletionSource();
            var t1 = SnapshotExportGate.RunAsync(async () => { started.SetResult(); await release.Task; return 1; }, null, CancellationToken.None);
            try
            {
                await started.Task;
                using var cts = new CancellationTokenSource();
                var t2 = SnapshotExportGate.RunAsync(() => Task.FromResult(2), null, cts.Token);
                cts.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t2);
            }
            finally
            {
                release.TrySetResult();
                try { await t1; } catch (Exception) { }
            }
            Assert.Equal(3, await SnapshotExportGate.RunAsync(() => Task.FromResult(3), null, CancellationToken.None));
        }

        // Regression (final review C1): the production exporter used by Sessions/Memory/Claude panel wrapped the
        // already-gated SnapshotExportRunner.ExportAsync in the non-reentrant gate again, so it hung forever.
        [Fact]
        public async Task ProductionGatedExporter_DoesNotDeadlock()
        {
            var missing = Path.Combine(Path.GetTempPath(), "perfkit-no-unity-" + Guid.NewGuid().ToString("N"), "Unity.exe");
            var work = PerfKit.Cli.Device.SessionsWorkflow.GatedExporter(missing, Path.GetTempPath(), missing + ".snap", null, CancellationToken.None);
            // Real gate + real ExportCore (fails fast: Unity missing). A double gate times out here instead.
            await Assert.ThrowsAsync<CliException>(() => work.WaitAsync(TimeSpan.FromSeconds(10)));
        }

        [Fact]
        public async Task GatedFakeExporter_ThroughExportStale_Completes()
        {
            var dir = Directory.CreateTempSubdirectory("perfkit-gate-").FullName;
            try
            {
                var snap = Path.Combine(dir, "a.snap");
                File.WriteAllBytes(snap, new byte[] { 1 });
                var calls = 0;
                var exporter = SnapshotExportRunner.WithGate((u, r, s, log, ct) => { calls++; return Task.FromResult(s); });
                var summary = await PerfKit.Cli.Device.PullWorkflow
                    .ExportStaleAsync(new[] { snap, snap }, "u", "r", exporter, null, CancellationToken.None)
                    .WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(2, summary.Exported);
                Assert.Equal(2, calls);
                Assert.Empty(summary.Failures);
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}

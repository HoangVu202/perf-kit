namespace PerfKit.Cli.Snapshot
{
    /// <summary>Process-wide gate: Unity locks the reader project, so only one export call (one Unity batch process, i.e. one snapshot, not a whole batch of snapshots) runs at a time (shared by every page).</summary>
    public static class SnapshotExportGate
    {
        public const string WaitingNote = "Đang chờ export khác...";

        static readonly SemaphoreSlim Gate = new(1, 1);

        public static async Task<T> RunAsync<T>(Func<Task<T>> work, IProgress<string>? log, CancellationToken ct)
        {
            if (!Gate.Wait(0))
            {
                log?.Report(WaitingNote);
                await Gate.WaitAsync(ct).ConfigureAwait(false);
            }
            try { return await work().ConfigureAwait(false); }
            finally { Gate.Release(); }
        }
    }
}

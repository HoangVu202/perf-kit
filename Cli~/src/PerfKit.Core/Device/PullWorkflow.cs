using Bravestars.Perf;
using PerfKit.Cli.Snapshot;
using PerfKit.Cli.Validation;

namespace PerfKit.Cli.Device
{
    /// <summary>A session on the device plus whether the same game/version/id already exists under PerfDataDir.</summary>
    public sealed record RemoteSessionRow(string RelativePath, bool IsLocal);

    /// <summary>Validation summary of one pulled session.</summary>
    public sealed record SessionCheck(string Directory, int Errors, int Warnings)
    {
        public bool IsOk => Errors == 0 && Warnings == 0;

        public string Summary => IsOk ? "OK" : $"{Errors} lỗi, {Warnings} cảnh báo";
    }

    public sealed record PullOutcome(PullResult Pull, IReadOnlyList<SessionCheck> Checks);

    public sealed record ExportSummary(int Exported, int Skipped, IReadOnlyList<string> Failures);

    /// <summary>
    /// Orchestration behind the Devices page: list remote sessions (marking local ones), pull, validate and
    /// export stale snapshots. Pure Core so it is unit-tested against a fake <see cref="IAdbRunner"/>.
    /// Local layout mirrors the CLI: PerfDataDir/&lt;game&gt;/&lt;version&gt;/&lt;id&gt;.
    /// </summary>
    public static class PullWorkflow
    {
        public delegate Task<string> Exporter(string unityPath, string readerProject, string snapPath,
            IProgress<string>? log, CancellationToken ct);

        public static string LocalPath(string perfDataDir, string relativePath) =>
            Path.Combine(perfDataDir, relativePath.Replace('/', Path.DirectorySeparatorChar));

        public static IReadOnlyList<RemoteSessionRow> ListWithLocal(IAdbRunner adb, string package, string folder, string perfDataDir)
        {
            return SessionPuller.ListRemote(adb, package, folder)
                .Select(r => new RemoteSessionRow(r.RelativePath, Directory.Exists(LocalPath(perfDataDir, r.RelativePath))))
                .OrderByDescending(r => r.RelativePath, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>
        /// Pulls only <paramref name="only"/> and validates every session that was added. On ANY failure or cancellation the
        /// session folders this pull created (possibly half-copied) are deleted before rethrowing, so none shows as "đã có" unvalidated.
        /// <paramref name="afterSessionCopied"/> is a test seam invoked after each session folder lands under PerfDataDir.
        /// With <paramref name="hostStats"/>, each added session also gets host_stats.csv from that device's rolling log
        /// (best effort: a failure is logged, never fails the pull).
        /// </summary>
        public static PullOutcome PullAndValidate(IAdbRunner adb, string package, string folder, string perfDataDir,
            IReadOnlyCollection<string> only, IProgress<string>? log, CancellationToken ct,
            Action<string>? afterSessionCopied = null, HostStatsTarget? hostStats = null, Func<long>? nowMs = null)
        {
            // Only sessions absent before this pull can be created by it (force=false never overwrites).
            var preexisting = only.Where(r => Directory.Exists(LocalPath(perfDataDir, r))).ToHashSet(StringComparer.Ordinal);
            try
            {
                var pull = SessionPuller.Pull(adb, package, folder, perfDataDir, false, only, log, ct, afterSessionCopied);
                var checks = new List<SessionCheck>();
                foreach (var dir in pull.Added)
                {
                    ct.ThrowIfCancellationRequested();
                    if (hostStats != null)
                        WriteHostStats(dir, hostStats, (nowMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()))(), log);
                    try
                    {
                        var report = SessionValidator.Validate(dir);
                        checks.Add(new SessionCheck(dir,
                            report.Issues.Count(i => i.Severity == Severity.Error),
                            report.Issues.Count(i => i.Severity == Severity.Warning)));
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        checks.Add(new SessionCheck(dir, 1, 0));
                        log?.Report($"Không kiểm tra được {dir}: {e.Message}");
                    }
                }
                return new PullOutcome(pull, checks);
            }
            catch (Exception)
            {
                RemoveCreated(only, preexisting, perfDataDir, log);
                throw;
            }
        }

        static void WriteHostStats(string sessionDir, HostStatsTarget target, long nowMs, IProgress<string>? log)
        {
            try
            {
                var rows = target.Log.WriteSessionFile(sessionDir, target.DeviceKey, nowMs);
                if (rows > 0)
                    log?.Report($"{HostStatsCsv.FileName}: {rows} mẫu CPU/GPU đọc qua adb");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                log?.Report($"Không ghi được {HostStatsCsv.FileName} cho {sessionDir}: {e.Message}");
            }
        }

        static void RemoveCreated(IEnumerable<string> only, HashSet<string> preexisting, string perfDataDir, IProgress<string>? log)
        {
            foreach (var rel in only)
            {
                if (preexisting.Contains(rel)) continue;
                // Never delete outside PerfDataDir, whatever the device reported.
                var dir = PathGuard.ResolveUnder(perfDataDir, rel);
                if (dir == null) continue;
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log?.Report($"Không xoá được {dir}: {e.Message}");
                }
            }
        }

        /// <summary>Stale (or missing-JSON) .snap files in the given sessions' snapshots folders.</summary>
        public static IReadOnlyList<string> FindStaleSnapshots(IEnumerable<string> sessionDirs)
        {
            var list = new List<string>();
            foreach (var dir in sessionDirs)
            {
                var snaps = Path.Combine(dir, ArtifactSchema.SnapshotsDir);
                if (!Directory.Exists(snaps)) continue;
                foreach (var snap in Directory.GetFiles(snaps, "*.snap").OrderBy(s => s, StringComparer.Ordinal))
                    if (MemorySnapshotFile.IsStale(snap))
                        list.Add(snap);
            }
            return list;
        }

        /// <summary>
        /// Exports snapshots one after another. IsStale is re-checked right before each export so pre-existing fresh JSON is
        /// never re-run, and a failing snapshot does not stop the queue. Cancellation propagates.
        /// </summary>
        public static async Task<ExportSummary> ExportStaleAsync(IReadOnlyList<string> snaps, string unityPath, string readerProject,
            Exporter exporter, IProgress<string>? log, CancellationToken ct)
        {
            int done = 0, skipped = 0;
            var failures = new List<string>();
            for (var i = 0; i < snaps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var snap = snaps[i];
                if (!MemorySnapshotFile.IsStale(snap)) { skipped++; continue; }
                log?.Report($"Xuất snapshot {i + 1}/{snaps.Count}: {Path.GetFileName(snap)}");
                try
                {
                    await exporter(unityPath, readerProject, snap, log, ct).ConfigureAwait(false);
                    done++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception e)
                {
                    failures.Add($"{Path.GetFileName(snap)}: {FirstLine(e.Message)}");
                }
            }
            return new ExportSummary(done, skipped, failures);
        }

        static string FirstLine(string s)
        {
            var i = s.IndexOf('\n');
            return (i < 0 ? s : s[..i]).Trim();
        }
    }
}

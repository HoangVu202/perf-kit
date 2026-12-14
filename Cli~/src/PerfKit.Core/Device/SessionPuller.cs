using System.Formats.Tar;
using Bravestars.Perf;
using PerfKit.Cli.Data;

namespace PerfKit.Cli.Device
{
    /// <summary>A session folder on the device, relative to the PerfKit root folder (forward slashes).</summary>
    public sealed record RemoteSession(string RelativePath);

    public sealed record PullResult(IReadOnlyList<string> Added, IReadOnlyList<string> Skipped, string Source);

    /// <summary>
    /// Lists and copies PerfKit sessions from a device. Application.persistentDataPath on Android is normally
    /// /sdcard/Android/data/&lt;package&gt;/files; when adb cannot read it the internal files dir is read with
    /// "run-as" (debuggable builds only). Every adb call goes through the injected runner.
    /// </summary>
    public static class SessionPuller
    {
        public const string External = "external";
        public const string RunAs = "run-as";

        public static IReadOnlyList<RemoteSession> ParseMetaList(string findOutput, string remoteRoot)
        {
            var root = remoteRoot.Replace('\\', '/').TrimEnd('/') + "/";
            var suffix = "/" + ArtifactSchema.MetaFile;
            var result = new List<RemoteSession>();
            foreach (var raw in findOutput.Split('\n'))
            {
                var line = raw.Trim().Replace('\\', '/');
                if (!line.EndsWith(suffix, StringComparison.Ordinal))
                    continue;
                var dir = line[..^suffix.Length];
                if (dir.StartsWith(root, StringComparison.Ordinal))
                    dir = dir[root.Length..];
                // Device output is untrusted: never list a path that is rooted or escapes the folder.
                if (PathGuard.IsSafeRelative(dir) && result.All(r => r.RelativePath != dir))
                    result.Add(new RemoteSession(dir));
            }
            return result;
        }

        public static IReadOnlyList<RemoteSession> ListRemote(IAdbRunner adb, string package, string folder)
        {
            var root = $"/sdcard/Android/data/{package}/files/{folder}";
            var ext = adb.Run(new[] { "shell", "find", root, "-name", ArtifactSchema.MetaFile });
            // find exits 1 on partial permission-denied while still printing valid entries: trust the output first.
            var found = ParseMetaList(ext.Output, root);
            if (found.Count > 0 || ext.ExitCode == 0)
                return found;

            var runAsRoot = $"files/{folder}";
            var ra = adb.Run(new[] { "exec-out", "run-as", package, "find", runAsRoot, "-name", ArtifactSchema.MetaFile });
            found = ParseMetaList(ra.Output, runAsRoot);
            if (found.Count > 0 || ra.ExitCode == 0)
                return found;
            throw NotReadable(package, folder);
        }

        public static PullResult Pull(IAdbRunner adb, string package, string folder, string outDir, bool force,
            IReadOnlyCollection<string>? only, IProgress<string>? log, CancellationToken ct, Action<string>? afterSessionCopied = null)
        {
            // Selections come from device output: drop rooted / ".." paths before anything touches the disk.
            foreach (var bad in only?.Where(r => !PathGuard.IsSafeRelative(r)) ?? Enumerable.Empty<string>())
                log?.Report($"Skipping unsafe session path: {bad}");
            var wanted = only?.Where(PathGuard.IsSafeRelative).Select(Normalize).ToList();
            if (wanted is { Count: 0 })
                return new PullResult(Array.Empty<string>(), Array.Empty<string>(), External);
            var staging = Path.Combine(Path.GetTempPath(), "perfkit-pull-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(staging);
            try
            {
                string source;
                string kind;
                var ext = PullExternal(adb, package, folder, staging, wanted, log, ct);
                if (ext != null)
                {
                    source = ext;
                    kind = External;
                }
                else
                {
                    ct.ThrowIfCancellationRequested();
                    source = PullRunAs(adb, package, folder, staging, wanted, log)
                             ?? throw NotReadable(package, folder);
                    kind = RunAs;
                }

                ct.ThrowIfCancellationRequested();
                var (added, skipped) = Merge(source, outDir, force, wanted, ct, afterSessionCopied);
                return new PullResult(added, skipped, kind);
            }
            finally
            {
                TryDelete(staging);
            }
        }

        static string Normalize(string rel) => rel.Replace('\\', '/').Trim('/');

        static CliException NotReadable(string package, string folder) => new(
            $"Could not read {folder}/ for {package}. Check that the app has measured at least once, " +
            "the device is authorized (adb devices), and for internal storage that the build is debuggable.");

        static string? PullExternal(IAdbRunner adb, string package, string folder, string staging,
            List<string>? wanted, IProgress<string>? log, CancellationToken ct)
        {
            var remote = $"/sdcard/Android/data/{package}/files/{folder}";
            var local = Path.Combine(staging, folder);

            if (wanted == null)
            {
                var result = adb.Run(new[] { "pull", remote, staging });
                if (result.ExitCode == 0 && Directory.Exists(local))
                    return local;
                log?.Report($"adb pull {remote} failed: {result.Error.Trim()}");
                return null;
            }

            foreach (var rel in wanted)
            {
                ct.ThrowIfCancellationRequested();
                var target = PathGuard.ResolveUnder(local, rel)
                             ?? throw new CliException($"Unsafe session path from device: {rel}");
                var parent = Path.GetDirectoryName(target)!;
                Directory.CreateDirectory(parent);
                var result = adb.Run(new[] { "pull", $"{remote}/{rel}", parent });
                if (result.ExitCode != 0)
                {
                    log?.Report($"adb pull {remote}/{rel} failed: {result.Error.Trim()}");
                    return null;
                }
            }
            return local;
        }

        static string? PullRunAs(IAdbRunner adb, string package, string folder, string staging,
            List<string>? wanted, IProgress<string>? log)
        {
            log?.Report("Trying run-as (internal storage, debuggable builds only)…");
            var tarPath = Path.Combine(staging, "perfkit.tar");
            var args = new List<string> { "exec-out", "run-as", package, "tar", "-cf", "-", "-C", "files" };
            if (wanted == null)
                args.Add(folder);
            else
                args.AddRange(wanted.Select(r => $"{folder}/{r}"));
            var result = adb.RunToFile(args, tarPath);
            if (result.ExitCode != 0 || !File.Exists(tarPath) || new FileInfo(tarPath).Length < 512)
            {
                log?.Report("run-as failed: " + result.Error.Trim());
                return null;
            }

            var extractDir = Path.Combine(staging, "runas");
            Directory.CreateDirectory(extractDir);
            try
            {
                TarFile.ExtractToDirectory(tarPath, extractDir, overwriteFiles: true);
            }
            catch (Exception e) when (e is InvalidDataException or IOException)
            {
                log?.Report("run-as returned an unreadable archive: " + e.Message);
                return null;
            }

            var local = Path.Combine(extractDir, folder);
            return Directory.Exists(local) ? local : null;
        }

        /// <summary>Copies each session folder (one with meta.json) keeping its relative path.</summary>
        static (List<string> Added, List<string> Skipped) Merge(string source, string outDir, bool force,
            List<string>? wanted, CancellationToken ct, Action<string>? afterSessionCopied)
        {
            var added = new List<string>();
            var skipped = new List<string>();
            foreach (var session in SessionLocator.FindSessions(source))
            {
                ct.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(source, session.Directory);
                if (wanted != null && !wanted.Contains(Normalize(relative)))
                    continue;
                var target = PathGuard.ResolveUnder(outDir, relative);
                if (target == null) continue; // never write outside outDir
                if (Directory.Exists(target))
                {
                    if (!force)
                    {
                        skipped.Add(target);
                        continue;
                    }
                    Directory.Delete(target, true);
                }

                CopyDirectory(session.Directory, target);
                added.Add(target);
                afterSessionCopied?.Invoke(target);
            }
            return (added, skipped);
        }

        static void CopyDirectory(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var dest = Path.Combine(to, Path.GetRelativePath(from, file));
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                File.Copy(file, dest, overwrite: true);
            }
        }

        static void TryDelete(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (IOException) { /* temp folder, ignore */ }
            catch (UnauthorizedAccessException) { /* ignore */ }
        }
    }
}

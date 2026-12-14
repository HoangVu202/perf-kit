using System.Text.RegularExpressions;
using Bravestars.Perf;

namespace PerfKit.Cli.Device
{
    public sealed record RemoteRefusal(string Session, string Reason);

    public sealed record RemoteDeleteResult(IReadOnlyList<string> Deleted, IReadOnlyList<RemoteRefusal> Refused);

    /// <summary>
    /// Deletes sessions from the device once they are safely on the PC. A session is deleted only when every file the
    /// device lists for it exists under PerfDataDir with the same size (meta.json only has to exist: the CLI rewrites it
    /// after analysis). A session still being recorded therefore never matches and is kept. Paths come from device output,
    /// so only game/version/id paths made of plain characters are ever passed to adb.
    /// </summary>
    public static class RemoteCleanup
    {
        static readonly Regex Segment = new("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant);
        const string StatFormat = "%s:%n";

        enum Access { External, RunAs }

        public static RemoteDeleteResult DeletePulled(IAdbRunner adb, string package, string folder, string perfDataDir,
            IReadOnlyCollection<string> sessions, IProgress<string>? log, CancellationToken ct)
        {
            var deleted = new List<string>();
            var refused = new List<RemoteRefusal>();
            foreach (var raw in sessions)
            {
                ct.ThrowIfCancellationRequested();
                var session = raw.Replace('\\', '/'); // no trimming: a rooted path must stay invalid
                var reason = TryDelete(adb, package, folder, perfDataDir, session, log);
                if (reason == null) deleted.Add(session);
                else refused.Add(new RemoteRefusal(raw, reason));
            }
            return new RemoteDeleteResult(deleted, refused);
        }

        /// <summary>game/version/id, each a plain folder name: nothing a shell could interpret, no "..", never a parent folder.</summary>
        public static bool IsDeletableSessionPath(string session)
        {
            var parts = session.Split('/');
            return parts.Length == 3 && parts.All(p => p != "." && p != ".." && Segment.IsMatch(p));
        }

        static string? TryDelete(IAdbRunner adb, string package, string folder, string perfDataDir, string session, IProgress<string>? log)
        {
            if (!IsDeletableSessionPath(session) || !Segment.IsMatch(folder) || !Segment.IsMatch(package))
                return "đường dẫn không hợp lệ, không xoá";

            var localDir = PathGuard.ResolveUnder(perfDataDir, session);
            if (localDir == null || !File.Exists(Path.Combine(localDir, ArtifactSchema.MetaFile)))
                return "chưa có trên PC (pull trước rồi mới xoá)";

            log?.Report($"Đang so file của {session} với bản trên PC...");
            var (access, files) = ListFiles(adb, package, folder, session);
            if (access == null || files.Count == 0)
                return "không đọc được file của session trên máy";

            foreach (var (rel, size) in files)
            {
                var localFile = PathGuard.ResolveUnder(localDir, rel);
                if (localFile == null || !File.Exists(localFile))
                    return $"PC thiếu file {rel}";
                if (rel != ArtifactSchema.MetaFile && new FileInfo(localFile).Length != size)
                    return $"{rel} trên máy khác bản trên PC ({size} so với {new FileInfo(localFile).Length} byte), có thể session còn đang ghi";
            }

            log?.Report($"Đang xoá {session} trên máy...");
            var root = Root(access.Value, package, folder);
            var rm = adb.Run(Command(access.Value, package, "rm", "-rf", $"{root}/{session}"));
            var (_, left) = ListFiles(adb, package, folder, session, access);
            if (left.Count > 0)
                return "xoá trên máy không thành công: " + (rm.Error.Trim().Length > 0 ? rm.Error.Trim() : $"còn {left.Count} file");

            // Empty version / game folders: rmdir only removes empty folders, and never goes above the PerfKit root.
            var parts = session.Split('/');
            adb.Run(Command(access.Value, package, "rmdir", $"{root}/{parts[0]}/{parts[1]}"));
            adb.Run(Command(access.Value, package, "rmdir", $"{root}/{parts[0]}"));
            return null;
        }

        static string Root(Access access, string package, string folder) => access == Access.External
            ? $"/sdcard/Android/data/{package}/files/{folder}"
            : $"files/{folder}";

        static IReadOnlyList<string> Command(Access access, string package, params string[] args) => access == Access.External
            ? new[] { "shell" }.Concat(args).ToArray()
            : new[] { "exec-out", "run-as", package }.Concat(args).ToArray();

        /// <summary>Files of one session with their size, relative to the session folder. Tries external storage, then run-as.</summary>
        static (Access? Access, List<(string Rel, long Size)> Files) ListFiles(IAdbRunner adb, string package, string folder,
            string session, Access? only = null)
        {
            foreach (var access in only != null ? new[] { only.Value } : new[] { Access.External, Access.RunAs })
            {
                var dir = $"{Root(access, package, folder)}/{session}";
                var result = adb.Run(Command(access, package, "find", dir, "-type", "f", "-exec", "stat", "-c", StatFormat, "{}", "+"));
                var files = ParseStat(result.Output, dir);
                if (files.Count > 0 || (result.ExitCode == 0 && only != null))
                    return (access, files);
            }
            return (null, new List<(string, long)>());
        }

        static List<(string Rel, long Size)> ParseStat(string output, string dir)
        {
            var files = new List<(string, long)>();
            var prefix = dir + "/";
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var colon = line.IndexOf(':');
                if (colon <= 0 || !long.TryParse(line[..colon], out var size)) continue;
                var path = line[(colon + 1)..];
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                var rel = path[prefix.Length..];
                if (PathGuard.IsSafeRelative(rel)) files.Add((rel, size));
            }
            return files;
        }
    }
}

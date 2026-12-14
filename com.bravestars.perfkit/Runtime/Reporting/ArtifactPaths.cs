using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace Bravestars.Perf
{
    /// <summary>Folder layout of overview §7.1: &lt;root&gt;/&lt;gameId&gt;/&lt;version&gt;/&lt;sessionId&gt;/.</summary>
    internal static class ArtifactPaths
    {
        public static string Root(PerfKitConfig config)
        {
            var folder = string.IsNullOrEmpty(config.artifactFolderName) ? ArtifactSchema.DefaultRootFolder : config.artifactFolderName;
            return Path.Combine(Application.persistentDataPath, ArtifactSchema.SanitizeFolderName(folder));
        }

        public static string GameId => ArtifactSchema.SanitizeFolderName(Application.productName);

        public static string ShortBuildGuid
        {
            get
            {
                var guid = Application.buildGUID;
                if (string.IsNullOrEmpty(guid))
                    return "editor";
                return guid.Length > 8 ? guid.Substring(0, 8) : guid;
            }
        }

        public static string VersionFolder => ArtifactSchema.SanitizeFolderName(Application.version + "_" + ShortBuildGuid);

        /// <summary>Creates a unique session directory and returns (sessionId, path).</summary>
        public static (string sessionId, string path) CreateSessionDirectory(string root, DateTime localNow)
        {
            var parent = Path.Combine(root, GameId, VersionFolder);
            var baseId = localNow.ToString(ArtifactSchema.SessionIdFormat, System.Globalization.CultureInfo.InvariantCulture);
            var id = baseId;
            for (var n = 2; Directory.Exists(Path.Combine(parent, id)); n++)
                id = baseId + "_" + n;

            var path = Path.Combine(parent, id);
            Directory.CreateDirectory(path);
            return (id, path);
        }

        /// <summary>
        /// Deletes the oldest session folders until the artifact root is below <paramref name="maxTotalBytes"/>.
        /// Only folders containing a meta.json are considered sessions. Never deletes <paramref name="keep"/>.
        /// Returns the number of deleted sessions.
        /// </summary>
        public static int PruneOldSessions(string root, long maxTotalBytes, string keep)
        {
            if (maxTotalBytes <= 0 || !Directory.Exists(root))
                return 0;

            var sessions = new List<(string path, DateTime created, long size)>();
            long total = 0;
            foreach (var meta in Directory.GetFiles(root, ArtifactSchema.MetaFile, SearchOption.AllDirectories))
            {
                var dir = Path.GetDirectoryName(meta);
                var size = DirectorySize(dir);
                total += size;
                sessions.Add((dir, Directory.GetCreationTimeUtc(dir), size));
            }

            if (total <= maxTotalBytes)
                return 0;

            sessions.Sort((a, b) => a.created.CompareTo(b.created));
            var deleted = 0;
            foreach (var s in sessions)
            {
                if (total <= maxTotalBytes)
                    break;
                if (keep != null && string.Equals(Path.GetFullPath(s.path), Path.GetFullPath(keep), StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    Directory.Delete(s.path, true);
                    total -= s.size;
                    deleted++;
                }
                catch (Exception)
                {
                    // in use or permission problem: skip
                }
            }

            return deleted;
        }

        static long DirectorySize(string dir)
        {
            long size = 0;
            foreach (var f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { size += new FileInfo(f).Length; }
                catch (Exception) { /* vanished */ }
            }
            return size;
        }
    }
}

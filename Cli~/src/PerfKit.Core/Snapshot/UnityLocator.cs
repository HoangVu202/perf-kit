namespace PerfKit.Cli.Snapshot
{
    /// <summary>Finds the Unity Editor executable and the SnapshotReader~ project.</summary>
    public static class UnityLocator
    {
        const string ReaderDirName = "SnapshotReader~";

        public static string? ReadProjectVersion(string projectDir)
        {
            var file = Path.Combine(projectDir, "ProjectSettings", "ProjectVersion.txt");
            if (!File.Exists(file)) return null;
            foreach (var line in File.ReadLines(file))
            {
                const string key = "m_EditorVersion:";
                if (line.StartsWith(key, StringComparison.Ordinal))
                {
                    var v = line[key.Length..].Trim();
                    return v.Length == 0 ? null : v;
                }
            }
            return null;
        }

        public static IReadOnlyList<string> Candidates(string version)
        {
            var list = new List<string>();
            if (OperatingSystem.IsWindows())
            {
                foreach (var root in new[]
                {
                    Environment.GetEnvironmentVariable("ProgramFiles"),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    @"C:\Program Files",
                })
                    if (!string.IsNullOrEmpty(root))
                        list.Add(Path.Combine(root, "Unity", "Hub", "Editor", version, "Editor", "Unity.exe"));
            }
            else if (OperatingSystem.IsMacOS())
            {
                list.Add($"/Applications/Unity/Hub/Editor/{version}/Unity.app/Contents/MacOS/Unity");
            }
            else
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                list.Add(Path.Combine(home, "Unity", "Hub", "Editor", version, "Editor", "Unity"));
            }
            return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>The configured path when it exists, else the first existing default install of <paramref name="version"/>; null when none.</summary>
        public static string? Find(string? configured, string version)
        {
            if (!string.IsNullOrWhiteSpace(configured))
                return File.Exists(configured) ? configured : null;
            return Candidates(version).FirstOrDefault(File.Exists);
        }

        /// <summary>Walks up from the running assembly to the repo's SnapshotReader~ project.</summary>
        public static string DefaultReaderProject()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                foreach (var rel in new[] { Path.Combine("Assets", "PerfToolKit", ReaderDirName), ReaderDirName })
                {
                    var candidate = Path.Combine(dir.FullName, rel);
                    if (File.Exists(Path.Combine(candidate, "ProjectSettings", "ProjectVersion.txt")))
                        return candidate;
                }
                dir = dir.Parent;
            }
            throw new CliException($"Không tìm thấy {ReaderDirName} gần perfkit; truyền --reader <đường dẫn {ReaderDirName}>.");
        }
    }
}

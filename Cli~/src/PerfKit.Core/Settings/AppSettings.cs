using System.Text.Json;
using System.Text.Json.Serialization;

namespace PerfKit.Cli.Settings
{
    /// <summary>User settings of PerfKit Desktop, stored in the OS user config dir (never in the repo).</summary>
    public sealed class AppSettings
    {
        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        public string PerfDataDir { get; set; } = DefaultPerfDataDir();

        /// <summary>Per-run override (e.g. perfkit-web --perf-data). Never serialized, so saving settings keeps <see cref="PerfDataDir"/>.</summary>
        [JsonIgnore]
        public string? PerfDataDirOverride { get; set; }

        /// <summary>The directory to actually read and write: the per-run override when set, else <see cref="PerfDataDir"/>.</summary>
        [JsonIgnore]
        public string EffectivePerfDataDir => string.IsNullOrWhiteSpace(PerfDataDirOverride) ? PerfDataDir : PerfDataDirOverride;
        public Dictionary<string, string> GameRepos { get; set; } = NewRepos();
        public string? AdbPath { get; set; }
        public string? UnityPath { get; set; }
        public string? ClaudePath { get; set; }
        public string? ReaderProjectPath { get; set; }
        public string? LastPackageId { get; set; }
        public bool AutoExportSnapshots { get; set; } = true;
        /// <summary>Run the Claude analysis in a terminal (interactive Claude Code) instead of the app panel.</summary>
        public bool ClaudeInTerminal { get; set; }
        /// <summary>Open the Claude analysis as a new Code session in the Claude desktop app (wins over ClaudeInTerminal).</summary>
        public bool ClaudeInDesktop { get; set; }
        /// <summary>"ip:port" endpoints that connected over WiFi at least once (most recent first). Never pairing codes.</summary>
        public List<string> WifiEndpoints { get; set; } = new();
        /// <summary>Try "adb connect" for <see cref="WifiEndpoints"/> in the background when the app starts.</summary>
        public bool AutoReconnectWifi { get; set; } = true;

        public const int MaxWifiEndpoints = 10;

        /// <summary>Moves <paramref name="endpoint"/> to the front of <see cref="WifiEndpoints"/>; false when nothing changed.</summary>
        public bool RememberWifiEndpoint(string endpoint)
        {
            if (WifiEndpoints.Count > 0 && WifiEndpoints[0] == endpoint) return false;
            WifiEndpoints.Remove(endpoint);
            WifiEndpoints.Insert(0, endpoint);
            if (WifiEndpoints.Count > MaxWifiEndpoints)
                WifiEndpoints.RemoveRange(MaxWifiEndpoints, WifiEndpoints.Count - MaxWifiEndpoints);
            return true;
        }

        static Dictionary<string, string> NewRepos() => new(StringComparer.OrdinalIgnoreCase);

        static string DefaultPerfDataDir() =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "perf-data");

        public static string DefaultPath()
        {
            var root = OperatingSystem.IsMacOS()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support")
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(root, "PerfKitDesktop", "settings.json");
        }

        public static AppSettings Load(string? path = null)
        {
            try
            {
                path ??= DefaultPath();
                if (!File.Exists(path)) return new AppSettings();
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json);
                if (s == null) return new AppSettings();
                s.GameRepos = s.GameRepos == null
                    ? NewRepos()
                    : new Dictionary<string, string>(s.GameRepos, StringComparer.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(s.PerfDataDir)) s.PerfDataDir = DefaultPerfDataDir();
                s.WifiEndpoints = s.WifiEndpoints == null
                    ? new List<string>()
                    : s.WifiEndpoints.Where(e => !string.IsNullOrWhiteSpace(e)).Distinct(StringComparer.Ordinal).ToList();
                return s;
            }
            catch (Exception)
            {
                return new AppSettings();
            }
        }

        public void Save(string? path = null)
        {
            path ??= DefaultPath();
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, path, overwrite: true);
        }
    }
}

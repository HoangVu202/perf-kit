using System.Collections.ObjectModel;
using PerfKit.Cli.Agent;
using PerfKit.Cli.Device;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;

namespace PerfKit.App.ViewModels;

public sealed class RepoRow : ViewModelBase
{
    string gameId = "";
    string path = "";
    public string GameId { get => gameId; set => Set(ref gameId, value); }
    public string Path { get => path; set => Set(ref path, value); }
}

public sealed class SettingsViewModel : ViewModelBase
{
    public const string PinnedUnityVersion = "6000.0.66f2";

    readonly AppSettings settings;
    readonly string? savePath;
    string perfDataDir, adbPath, unityPath, claudePath, readerProjectPath, lastPackageId;
    bool autoExport;
    bool claudeInTerminal, claudeInDesktop;
    string adbResult = "", unityResult = "", claudeResult = "", saveResult = "";

    public SettingsViewModel(AppSettings settings, string? savePath = null)
    {
        this.settings = settings;
        this.savePath = savePath;
        perfDataDir = settings.PerfDataDir;
        adbPath = settings.AdbPath ?? "";
        unityPath = settings.UnityPath ?? "";
        claudePath = settings.ClaudePath ?? "";
        readerProjectPath = settings.ReaderProjectPath ?? "";
        lastPackageId = settings.LastPackageId ?? "";
        autoExport = settings.AutoExportSnapshots;
        claudeInTerminal = settings.ClaudeInTerminal;
        claudeInDesktop = settings.ClaudeInDesktop;
        Repos = new ObservableCollection<RepoRow>(
            settings.GameRepos.Select(kv => new RepoRow { GameId = kv.Key, Path = kv.Value }));
    }

    public ObservableCollection<RepoRow> Repos { get; }

    public string PerfDataDir { get => perfDataDir; set => Set(ref perfDataDir, value); }
    public string AdbPath { get => adbPath; set => Set(ref adbPath, value); }
    public string UnityPath { get => unityPath; set => Set(ref unityPath, value); }
    public string ClaudePath { get => claudePath; set => Set(ref claudePath, value); }
    public string ReaderProjectPath { get => readerProjectPath; set => Set(ref readerProjectPath, value); }
    public string LastPackageId { get => lastPackageId; set => Set(ref lastPackageId, value); }
    public bool AutoExportSnapshots { get => autoExport; set => Set(ref autoExport, value); }
    public bool ClaudeInTerminal { get => claudeInTerminal; set => Set(ref claudeInTerminal, value); }
    public bool ClaudeInDesktop { get => claudeInDesktop; set => Set(ref claudeInDesktop, value); }

    public string AdbResult { get => adbResult; private set => Set(ref adbResult, value); }
    public string UnityResult { get => unityResult; private set => Set(ref unityResult, value); }
    public string ClaudeResult { get => claudeResult; private set => Set(ref claudeResult, value); }
    public string SaveResult { get => saveResult; private set => Set(ref saveResult, value); }

    public void AddRepo() => Repos.Add(new RepoRow());
    public void RemoveRepo(RepoRow row) => Repos.Remove(row);

    static string? NullIfBlank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    public void Save()
    {
        try
        {
            settings.PerfDataDir = string.IsNullOrWhiteSpace(PerfDataDir) ? settings.PerfDataDir : PerfDataDir.Trim();
            settings.AdbPath = NullIfBlank(AdbPath);
            settings.UnityPath = NullIfBlank(UnityPath);
            settings.ClaudePath = NullIfBlank(ClaudePath);
            settings.ReaderProjectPath = NullIfBlank(ReaderProjectPath);
            settings.LastPackageId = NullIfBlank(LastPackageId);
            settings.AutoExportSnapshots = AutoExportSnapshots;
            settings.ClaudeInTerminal = ClaudeInTerminal;
            settings.ClaudeInDesktop = ClaudeInDesktop;
            var repos = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in Repos)
                if (!string.IsNullOrWhiteSpace(r.GameId) && !string.IsNullOrWhiteSpace(r.Path))
                    repos[r.GameId.Trim()] = r.Path.Trim();
            settings.GameRepos = repos;
            settings.Save(savePath);
            SaveResult = "Đã lưu: " + (savePath ?? AppSettings.DefaultPath());
        }
        catch (Exception ex)
        {
            SaveResult = "Lỗi khi lưu: " + ex.Message;
        }
    }

    // Each check runs off the UI thread and always yields a one-line Vietnamese result.
    public async Task CheckAdbAsync()
    {
        AdbResult = "Đang kiểm tra...";
        var configured = NullIfBlank(AdbPath);
        AdbResult = await Task.Run(() => CheckAdb(configured));
    }

    public async Task CheckUnityAsync()
    {
        UnityResult = "Đang kiểm tra...";
        var configured = NullIfBlank(UnityPath);
        UnityResult = await Task.Run(() => CheckUnity(configured));
    }

    public async Task CheckClaudeAsync()
    {
        ClaudeResult = "Đang kiểm tra...";
        var configured = NullIfBlank(ClaudePath);
        ClaudeResult = await Task.Run(() => CheckClaude(configured));
    }

    public static string CheckAdb(string? configured)
    {
        try
        {
            if (configured != null && !File.Exists(configured))
                return "Lỗi — không tìm thấy file: " + configured;
            var adb = new Adb(configured, null);
            var r = adb.Run("version");
            if (r.ExitCode != 0) return "Lỗi — adb thoát với mã " + r.ExitCode + ": " + r.Error.Trim();
            var first = r.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
            return "OK — " + (first ?? "adb");
        }
        catch (PerfKit.Cli.CliException)
        {
            return "Lỗi — không tìm thấy adb. Chọn đường dẫn adb, đặt ANDROID_HOME hoặc thêm platform-tools vào PATH.";
        }
        catch (Exception ex)
        {
            return "Lỗi — " + ex.Message;
        }
    }

    public static string CheckUnity(string? configured)
    {
        try
        {
            var found = UnityLocator.Find(configured, PinnedUnityVersion);
            if (found != null) return $"OK — Unity {PinnedUnityVersion}: {found}";
            return configured != null
                ? "Lỗi — không tìm thấy file: " + configured
                : $"Lỗi — không tìm thấy Unity {PinnedUnityVersion}. Hãy cài qua Unity Hub hoặc chọn đường dẫn Unity.exe.";
        }
        catch (Exception ex)
        {
            return "Lỗi — " + ex.Message;
        }
    }

    public static string CheckClaude(string? configured)
    {
        try
        {
            var (status, version, path) = ClaudeRunner.Detect(configured);
            return status switch
            {
                ClaudeStatus.Ready => "OK — " + (version ?? "claude") + (path != null ? " (" + path + ")" : ""),
                ClaudeStatus.NotInstalled => "Lỗi — không tìm thấy Claude Code. Hãy cài hoặc chọn đường dẫn claude.exe.",
                _ => path != null && ClaudeRunner.IsBatchShim(path)
                    ? "Lỗi — " + ClaudeRunner.BatchShimMessage
                    : "Lỗi — Claude Code không chạy được" + (path != null ? ": " + path : "") + ".",
            };
        }
        catch (Exception ex)
        {
            return "Lỗi — " + ex.Message;
        }
    }
}

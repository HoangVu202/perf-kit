using PerfKit.Cli.Settings;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class AppSettingsTests
    {
        static string TempFile() => Path.Combine(Path.GetTempPath(), "perfkit-settings-" + Guid.NewGuid().ToString("N"), "settings.json");

        [Fact]
        public void Settings_RoundTrip()
        {
            var file = TempFile();
            try
            {
                var s = new AppSettings
                {
                    PerfDataDir = "D:/perf",
                    AdbPath = "adb",
                    UnityPath = "u",
                    ClaudePath = "c",
                    ReaderProjectPath = "r",
                    LastPackageId = "com.x",
                    AutoExportSnapshots = false,
                };
                s.GameRepos["threadscrew"] = "D:/repo";
                s.Save(file);
                Assert.False(File.Exists(file + ".tmp"));

                var back = AppSettings.Load(file);
                Assert.Equal("D:/perf", back.PerfDataDir);
                Assert.Equal("adb", back.AdbPath);
                Assert.Equal("u", back.UnityPath);
                Assert.Equal("c", back.ClaudePath);
                Assert.Equal("r", back.ReaderProjectPath);
                Assert.Equal("com.x", back.LastPackageId);
                Assert.False(back.AutoExportSnapshots);
                Assert.Equal("D:/repo", back.GameRepos["THREADSCREW"]);
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { } }
        }

        [Fact]
        public void Settings_WifiEndpoints_RoundTrip_DefaultAutoReconnectOn()
        {
            var file = TempFile();
            try
            {
                var s = new AppSettings();
                Assert.True(s.AutoReconnectWifi);
                Assert.True(s.RememberWifiEndpoint("192.168.1.5:5555"));
                Assert.True(s.RememberWifiEndpoint("192.168.1.6:41234"));
                Assert.True(s.RememberWifiEndpoint("192.168.1.5:5555")); // moves to front
                Assert.False(s.RememberWifiEndpoint("192.168.1.5:5555"));
                for (var i = 0; i < 20; i++) s.RememberWifiEndpoint($"10.0.0.{i}:5555");
                Assert.Equal(AppSettings.MaxWifiEndpoints, s.WifiEndpoints.Count);
                s.AutoReconnectWifi = false;
                s.Save(file);

                var back = AppSettings.Load(file);
                Assert.False(back.AutoReconnectWifi);
                Assert.Equal(s.WifiEndpoints, back.WifiEndpoints);
                Assert.Equal("10.0.0.19:5555", back.WifiEndpoints[0]);

                File.WriteAllText(file, "{\"WifiEndpoints\":null}");
                var nulls = AppSettings.Load(file);
                Assert.Empty(nulls.WifiEndpoints);
                Assert.True(nulls.AutoReconnectWifi);
            }
            finally { try { Directory.Delete(Path.GetDirectoryName(file)!, true); } catch { } }
        }

        [Fact]
        public void Settings_Corrupt_ReturnsDefaults()
        {
            var file = TempFile();
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                File.WriteAllText(file, "{ not json");
                var s = AppSettings.Load(file);
                Assert.Empty(s.GameRepos);
                Assert.True(s.AutoExportSnapshots);
                Assert.EndsWith("perf-data", s.PerfDataDir);
            }
            finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
        }

        [Fact]
        public void Settings_Missing_ReturnsDefaults_AndMissingGameReposBecomesEmpty()
        {
            var file = TempFile();
            Assert.Empty(AppSettings.Load(file).GameRepos);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            try
            {
                File.WriteAllText(file, "{\"PerfDataDir\":\"x\",\"GameRepos\":null}");
                var s = AppSettings.Load(file);
                Assert.Equal("x", s.PerfDataDir);
                Assert.NotNull(s.GameRepos);
            }
            finally { Directory.Delete(Path.GetDirectoryName(file)!, true); }
        }
    }
}

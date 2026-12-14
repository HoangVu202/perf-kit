using PerfKit.Cli.Device;
using PerfKit.Cli.Commands;

namespace PerfKit.Cli.Ads
{
    /// <summary><see cref="IAdDevice"/> over adb.</summary>
    public sealed class AdbAdDevice : IAdDevice
    {
        const string DumpPath = "/sdcard/perfkit_ui.xml";

        readonly Adb adb;
        readonly string package;
        readonly bool useUiAutomator;
        (int, int)? screen;

        public AdbAdDevice(Adb adb, string package, bool useUiAutomator = true)
        {
            this.adb = adb;
            this.package = package;
            this.useUiAutomator = useUiAutomator;
        }

        public TopActivity? TopActivity()
        {
            // grep on the device: the full dump is several hundred KB.
            var result = adb.Run("shell \"dumpsys activity activities | grep -E 'ResumedActivity'\"");
            return AndroidUi.ParseResumedActivity(result.Output);
        }

        public IReadOnlyList<UiNode> DumpUi(out string source)
        {
            if (useUiAutomator)
            {
                // Fails with "could not get idle state" while a video plays; the hierarchy dump below works then.
                var dump = adb.Run("shell uiautomator dump " + DumpPath);
                if (dump.ExitCode == 0 && dump.Output.Contains("dumped", StringComparison.OrdinalIgnoreCase))
                {
                    var nodes = AndroidUi.ParseUiAutomator(adb.Run("exec-out cat " + DumpPath).Output);
                    if (nodes.Count > 0)
                    {
                        source = "uiautomator";
                        return nodes;
                    }
                }
            }
            source = "dumpsys";
            return AndroidUi.ParseViewHierarchy(adb.Run("shell dumpsys activity top").Output);
        }

        public (int Width, int Height) ScreenSize()
        {
            screen ??= AndroidUi.ParseWmSize(adb.Run("shell wm size").Output) ?? (1080, 1920);
            return screen.Value;
        }

        public void Tap(int x, int y) => adb.Run($"shell input tap {x} {y}");

        public void Back() => adb.Run("shell input keyevent 4");

        /// <summary>Like tapping the launcher icon: brings the existing task to the front without restarting it.</summary>
        public void BringAppToFront() => adb.Run($"shell monkey -p {package} -c android.intent.category.LAUNCHER 1");

        public bool AppRunning()
        {
            var result = adb.Run("shell pidof " + package);
            return result.ExitCode == 0 && result.Output.Trim().Length > 0;
        }
    }
}

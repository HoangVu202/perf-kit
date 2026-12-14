using PerfKit.Cli.Device;
using System.Diagnostics;
using System.Globalization;
using PerfKit.Cli.Ads;

namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// "perfkit max-test-mode": turns AppLovin MAX test mode on (or off with --off) for the connected device, through the
    /// Mediation Debugger's own control (a switch in older MAX, "Select Test Mode Network → Enable" in MAX 13+), then restarts the app (MAX applies it at start) and reads the switch again to confirm.
    /// Needs a PERFKIT_ENABLED build with remote control (the in-app command ads.max_debugger opens the debugger). Game
    /// independent: works for any app using MAX.
    /// </summary>
    public static class MaxTestModeCommand
    {
        public static int Run(CliArgs args)
        {
            var package = args.RequireOption("package");
            var adb = new Adb(args.Option("adb"), args.Option("serial"));
            // The debugger is matched on its portrait layout; a device lying sideways with auto-rotate on opens it in
            // landscape and the test mode rows are not found. Lock portrait for the run, then restore the user's setting.
            var autoRotate = adb.Run("shell settings get system accelerometer_rotation").Output.Trim();
            var userRotation = adb.Run("shell settings get system user_rotation").Output.Trim();
            adb.Run("shell settings put system accelerometer_rotation 0");
            adb.Run("shell settings put system user_rotation 0");
            try
            {
                return Run(args, adb, package);
            }
            finally
            {
                if (userRotation is "0" or "1" or "2" or "3")
                    adb.Run($"shell settings put system user_rotation {userRotation}");
                if (autoRotate is "0" or "1")
                    adb.Run($"shell settings put system accelerometer_rotation {autoRotate}");
            }
        }

        static int Run(CliArgs args, Adb adb, string package)
        {
            var enable = !args.Flag("off");
            var dumpDir = args.Option("dump-dir") ?? "perf-data";

            Forward(adb);
            var state = OpenAndSet(adb, package, enable, apply: true, dumpDir);
            if (state.On == enable && !state.ChangedSomething)
            {
                // Nothing to apply. MAX 13 keeps debugger test mode for the current app session only, so a restart here
                // would turn it back off.
                Console.WriteLine($"Test mode is already {(enable ? "on" : "off")}; the app is not restarted.");
                return ExitCodes.Ok;
            }

            if (args.Flag("no-restart"))
            {
                Console.WriteLine("Restart the app for MAX to apply it.");
                return ExitCodes.Ok;
            }

            Console.WriteLine("Restarting the app...");
            adb.Run($"shell am force-stop {package}");
            var component = LaunchCommand.ResolveActivity(adb, package);
            adb.Run($"shell am start -n {component} -e perfkit.remote true");

            if (!WaitForRemote(adb, 90))
                throw new CliException("The app did not answer on the remote port after the restart; check the device.");
            var after = OpenAndSet(adb, package, enable, apply: false, dumpDir);
            if (after.On != enable)
                throw new CliException($"Test mode is still {(after.On ? "on" : "off")} after the restart.");
            Console.WriteLine($"MAX test mode is {(enable ? "ON" : "OFF")} on this device." +
                              (enable ? " Ads now show a \"Test Ad\" label; perfkit ads --allow-ad-clicks is safe on this device." : ""));
            return ExitCodes.Ok;
        }

        sealed record SwitchState(bool On, bool ChangedSomething);

        static void Forward(Adb adb)
        {
            var forward = adb.Run($"forward tcp:{RemoteCommand.DefaultPort} tcp:{RemoteCommand.DefaultPort}");
            if (forward.ExitCode != 0)
                throw new CliException("adb forward failed: " + (forward.Error + forward.Output).Trim());
        }

        static bool WaitForRemote(Adb adb, double seconds)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                Forward(adb);
                if (RemoteCommand.TrySend(RemoteCommand.DefaultPort, "ping", 2000, out _))
                    return true;
                Thread.Sleep(1000);
            }
            return false;
        }

        /// <summary>Opens the debugger, finds the test mode switch, flips it when <paramref name="apply"/> and it differs, closes the debugger.</summary>
        static SwitchState OpenAndSet(Adb adb, string package, bool enable, bool apply, string dumpDir)
        {
            if (!RemoteCommand.TrySend(RemoteCommand.DefaultPort, "run ads.max_debugger", 5000, out var response))
                throw new CliException("Could not open the Mediation Debugger: " + (response ?? "the app does not answer on the remote port") +
                                       $". Start it with: perfkit launch --package {package} --remote");

            var device = new AdbAdDevice(adb, package);
            if (!WaitUntil(() => MaxDebuggerUi.IsDebuggerActivity(device.TopActivity()), 75))
                throw new CliException("The Mediation Debugger did not open within 75 s (is MAX initialised? see logcat for AppLovin).");
            Thread.Sleep(1500);

            try
            {
                for (var attempt = 0; attempt < 8; attempt++)
                {
                    var nodes = device.DumpUi(out _);
                    // MAX 13+: status row + "Enable" action instead of a switch.
                    if (MaxDebuggerUi.FindTestModeStatus(nodes) is bool on)
                    {
                        if (!apply || on == enable)
                            return new SwitchState(on, false);
                        if (MaxDebuggerUi.FindNetworkAction(nodes, enable) is { } action)
                        {
                            Console.WriteLine($"Turning MAX test mode {(enable ? "on" : "off")}...");
                            device.Tap(action.Bounds.CenterX, action.Bounds.CenterY);
                            Thread.Sleep(1500);
                            if (MaxDebuggerUi.FindConfirm(device.DumpUi(out _)) is { } ok)
                            {
                                Console.WriteLine($"Confirming '{(ok.Text + " " + ok.Description).Trim()}'.");
                                device.Tap(ok.Bounds.CenterX, ok.Bounds.CenterY);
                                Thread.Sleep(1500);
                            }
                            return new SwitchState(enable, true); // checked again after the restart
                        }
                        // The status row is visible but its action row (just above it) is not: scroll back a little.
                        var (sw0, sh0) = device.ScreenSize();
                        adb.Run($"shell input swipe {sw0 / 2} {sh0 * 2 / 5} {sw0 / 2} {sh0 * 3 / 5} 300");
                        Thread.Sleep(1000);
                        continue;
                    }

                    if (MaxDebuggerUi.FindTestModeSwitch(nodes) is { } sw)
                    {
                        if (!apply || sw.Checked == enable)
                            return new SwitchState(sw.Checked, false);
                        Console.WriteLine($"Turning MAX test mode {(enable ? "on" : "off")}...");
                        device.Tap(sw.Bounds.CenterX, sw.Bounds.CenterY);
                        Thread.Sleep(1500);
                        var afterTap = device.DumpUi(out _);
                        if (MaxDebuggerUi.FindConfirm(afterTap) is { } confirm)
                        {
                            Console.WriteLine($"Confirming '{(confirm.Text + " " + confirm.Description).Trim()}'.");
                            device.Tap(confirm.Bounds.CenterX, confirm.Bounds.CenterY);
                            Thread.Sleep(1500);
                            // A confirmed restart may already have closed the app.
                            if (!MaxDebuggerUi.IsDebuggerActivity(device.TopActivity()))
                                return new SwitchState(enable, true);
                            afterTap = device.DumpUi(out _);
                        }
                        var now = MaxDebuggerUi.FindTestModeSwitch(afterTap);
                        return new SwitchState(now?.Checked ?? enable, true);
                    }

                    if (MaxDebuggerUi.FindTestModeEntry(nodes) is { } entry && attempt % 2 == 0)
                    {
                        device.Tap(entry.Bounds.CenterX, entry.Bounds.CenterY);
                        Thread.Sleep(1500);
                        continue;
                    }

                    // Not on screen: scroll the list down.
                    var (w, h) = device.ScreenSize();
                    adb.Run($"shell input swipe {w / 2} {h * 3 / 4} {w / 2} {h / 4} 300");
                    Thread.Sleep(1000);
                }

                var path = SaveDump(adb, dumpDir);
                throw new CliException("Could not find the Test Mode switch in the Mediation Debugger. UI dump saved to " + path +
                                       " (send it so the matching can be adjusted).");
            }
            finally
            {
                CloseDebugger(device);
            }
        }

        static void CloseDebugger(AdbAdDevice device)
        {
            for (var i = 0; i < 6 && MaxDebuggerUi.IsDebuggerActivity(device.TopActivity()); i++)
            {
                device.Back();
                Thread.Sleep(700);
            }
        }

        static bool WaitUntil(Func<bool> condition, double seconds)
        {
            var sw = Stopwatch.StartNew();
            while (sw.Elapsed.TotalSeconds < seconds)
            {
                if (condition())
                    return true;
                Thread.Sleep(1000);
            }
            return false;
        }

        static string SaveDump(Adb adb, string dir)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "max_debugger_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".xml");
            adb.Run("shell uiautomator dump /sdcard/perfkit_ui.xml");
            File.WriteAllText(path, adb.Run("exec-out cat /sdcard/perfkit_ui.xml").Output);
            return Path.GetFullPath(path);
        }
    }
}

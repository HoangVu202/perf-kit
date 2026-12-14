using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class AdbDevicesTests
    {
        const string Mixed = """
            List of devices attached
            R58N12345      device usb:1-1 product:a05sxx model:SM_A055F device:a05s transport_id:3
            emulator-5554  unauthorized transport_id:4
            ZY22           offline

            """;

        [Fact]
        public void Parse_MixedStates()
        {
            var devices = AdbDevices.Parse(Mixed);

            Assert.Equal(3, devices.Count);
            Assert.Equal("R58N12345", devices[0].Serial);
            Assert.Equal(DeviceState.Device, devices[0].State);
            Assert.Equal("SM A055F", devices[0].Model);
            Assert.Equal("a05sxx", devices[0].Product);
            Assert.Equal(DeviceState.Unauthorized, devices[1].State);
            Assert.Null(devices[1].Model);
            Assert.Equal(DeviceState.Offline, devices[2].State);
        }

        [Fact]
        public void Parse_Empty_ReturnsEmpty()
        {
            Assert.Empty(AdbDevices.Parse("List of devices attached\n\n"));
            Assert.Empty(AdbDevices.Parse("* daemon not running; starting now at tcp:5037\n* daemon started successfully\nList of devices attached\n"));
        }

        /// <summary>Fake runner that returns whatever output the test sets; counts calls.</summary>
        sealed class FakeAdb : IAdbRunner
        {
            public string Output = "";
            public string? Serial => null;
            public int Calls;

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                Calls++;
                Assert.Equal(new[] { "devices", "-l" }, args);
                return new Adb.Result(0, Output, "");
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) =>
                throw new NotSupportedException();
        }

        [Fact]
        public void DeviceMonitor_RaisesChangedOnlyWhenListDiffers()
        {
            var fake = new FakeAdb { Output = "List of devices attached\nR58N device\n" };
            var raised = new List<IReadOnlyList<DeviceInfo>>();

            using var monitor = new DeviceMonitor(() => fake, DeviceMonitor.DefaultInterval);
            monitor.Changed += raised.Add;

            monitor.PollOnce();
            Assert.Single(raised);
            Assert.Equal("R58N", raised[0][0].Serial);

            monitor.PollOnce();
            Assert.Single(raised);
            Assert.Equal(2, fake.Calls);

            fake.Output = "List of devices attached\n";
            monitor.PollOnce();
            Assert.Equal(2, raised.Count);
            Assert.Empty(raised[1]);
        }

        [Fact]
        public void DeviceMonitor_ThrowingSubscriber_DoesNotEscapePoll_AndPollingContinues()
        {
            var fake = new FakeAdb { Output = "List of devices attached\nR58N device\n" };
            using var monitor = new DeviceMonitor(() => fake, DeviceMonitor.DefaultInterval);
            var count = 0;
            monitor.Changed += _ => { count++; throw new InvalidOperationException("ui bug"); };

            monitor.PollOnce();
            fake.Output = "List of devices attached\n";
            monitor.PollOnce();
            Assert.Equal(2, count);
        }

        [Fact]
        public void DeviceMonitor_NoEventsAfterDispose()
        {
            var fake = new FakeAdb { Output = "List of devices attached\nR58N device\n" };
            var monitor = new DeviceMonitor(() => fake, DeviceMonitor.DefaultInterval);
            var count = 0;
            monitor.Changed += _ => count++;
            monitor.Dispose();
            monitor.PollOnce();
            Assert.Equal(0, count);
        }

        [Fact]
        public void DeviceMonitor_OverlappingPoll_IsSkipped()
        {
            var fake = new FakeAdb { Output = "List of devices attached\nR58N device\n" };
            var raised = 0;
            var monitor = new DeviceMonitor(() => fake, DeviceMonitor.DefaultInterval);
            // A re-entrant poll from inside the handler stands in for a slow overlapping poll.
            monitor.Changed += _ => { raised++; fake.Output = "List of devices attached\n"; monitor.PollOnce(); };
            monitor.PollOnce();
            Assert.Equal(1, raised);
            monitor.Dispose();
        }


        [Fact]
        public void Adb_CancelToken_KillsProcessAndThrowsCanceled()
        {
            if (!OperatingSystem.IsWindows()) return;
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
            var adb = new Adb(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", null) { CancelToken = cts.Token };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Throws<OperationCanceledException>(() => adb.Run("/c ping -n 30 127.0.0.1 >nul"));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        }
        [Fact]
        public void Adb_Timeout_KillsProcessAndThrows()
        {
            if (!OperatingSystem.IsWindows()) return;
            var adb = new Adb(Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe", null) { Timeout = TimeSpan.FromMilliseconds(500) };
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Assert.Throws<CliException>(() => adb.Run("/c ping -n 30 127.0.0.1 >nul"));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10));
        }
    }
}

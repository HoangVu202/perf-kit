using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class HostStatsSamplerTests
    {
        static string Temp() => Path.Combine(Path.GetTempPath(), "perfkit-sampler-" + Guid.NewGuid().ToString("N")[..8]);

        const long T0 = 1_763_540_000_000;

        static string Sample(long total, long idle, string gpu = "50 100", string clk = "585000000") =>
            $"@@pk_cpu\ncpu  {total - idle} 0 0 {idle} 0 0 0 0 0 0\n@@pk_gpubusy\n{gpu}\n@@pk_gpuclk\n{clk}\n@@pk_end\n";

        /// <summary>Scripted device: alive answers and sample answers are dequeued; cancels the run when a queue runs dry.</summary>
        sealed class ScriptedAdb : IAdbRunner
        {
            public readonly Queue<Adb.Result> Alive = new();
            public readonly Queue<Adb.Result> Samples = new();
            public readonly List<string> Calls = new();
            public CancellationTokenSource Stop = new();

            public string? Serial => "R58N";

            public Adb.Result Run(IReadOnlyList<string> args)
            {
                var isAlive = args[1].Contains("alive.flag");
                Calls.Add(isAlive ? "alive" : "sample");
                var q = isAlive ? Alive : Samples;
                if (q.Count == 0)
                {
                    Stop.Cancel();
                    throw new OperationCanceledException(Stop.Token);
                }
                return q.Dequeue();
            }

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => throw new NotSupportedException();
        }

        sealed class FakeClock
        {
            public long Now = T0;
            public readonly List<TimeSpan> Waits = new();

            public Task Delay(TimeSpan t, CancellationToken ct)
            {
                ct.ThrowIfCancellationRequested();
                Waits.Add(t);
                Now += (long)t.TotalMilliseconds;
                return Task.CompletedTask;
            }
        }

        static readonly Adb.Result AliveYes = new(0, "/sdcard/Android/data/com.x/files/PerfKit/alive.flag\n@@pk_ok\n", "");
        static readonly Adb.Result AliveNo = new(0, "@@pk_ok\n", "");

        [Fact]
        public async Task SamplesWhileAlive_FirstCpuEmpty_ThenDelta()
        {
            var dir = Temp();
            try
            {
                var adb = new ScriptedAdb();
                adb.Alive.Enqueue(AliveYes);
                adb.Samples.Enqueue(new Adb.Result(0, Sample(1000, 800), ""));
                adb.Samples.Enqueue(new Adb.Result(0, Sample(1100, 850, gpu: "", clk: ""), "")); // non-Adreno style answer
                adb.Samples.Enqueue(new Adb.Result(0, Sample(1200, 950), ""));
                var clock = new FakeClock();
                var statuses = new List<HostSamplerStatus>();
                var log = new HostStatsLog(dir);
                var sampler = new HostStatsSampler(adb, "R58N", log, () => "com.x", statuses.Add, () => clock.Now, clock.Delay);

                await sampler.RunAsync(adb.Stop.Token);

                Assert.Equal(3, sampler.Samples);
                var rows = log.ReadRange("R58N", T0 - 1, T0 + 60_000);
                Assert.Equal(3, rows.Count);
                Assert.Equal(new HostStatsRow(rows[0].UnixMs, null, 50, 585), rows[0]);
                Assert.Equal(50.0, rows[1].TotalCpuPct); // Δtotal 100, Δidle 50
                Assert.Null(rows[1].GpuBusyPct);
                Assert.Null(rows[1].GpuMhz);
                Assert.Equal(0.0, rows[2].TotalCpuPct); // Δtotal 100, Δidle 100
                Assert.Contains(statuses, s => s.Phase == HostSamplerPhase.Sampling && s.GpuBusyReadable == false &&
                                               s.Text.Contains("Không đọc được gpubusy (không phải Adreno)"));
                Assert.Contains(statuses, s => s.Text == "Đang đọc CPU/GPU qua adb · 3 mẫu");
                Assert.Equal(HostSamplerPhase.Stopped, statuses[^1].Phase);
                Assert.All(clock.Waits, w => Assert.True(w <= HostStatsSampler.SampleInterval));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task NotAlive_OnlyChecksAliveEveryFiveSeconds_AndWritesNothing()
        {
            var dir = Temp();
            try
            {
                var adb = new ScriptedAdb();
                adb.Alive.Enqueue(AliveNo);
                adb.Alive.Enqueue(AliveNo);
                var clock = new FakeClock();
                var statuses = new List<HostSamplerStatus>();
                var sampler = new HostStatsSampler(adb, "R58N", new HostStatsLog(dir), () => null, statuses.Add, () => clock.Now, clock.Delay);

                await sampler.RunAsync(adb.Stop.Token);

                Assert.Equal(new[] { "alive", "alive", "alive" }, adb.Calls);
                Assert.Equal(new[] { HostStatsSampler.AliveInterval, HostStatsSampler.AliveInterval }, clock.Waits);
                Assert.Contains(statuses, s => s.Phase == HostSamplerPhase.WaitingForGame);
                Assert.False(Directory.Exists(dir));
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Fact]
        public async Task RepeatedAdbFailures_BackOff()
        {
            var dir = Temp();
            try
            {
                var adb = new ScriptedAdb();
                adb.Alive.Enqueue(AliveYes);
                for (var i = 0; i < 4; i++) adb.Samples.Enqueue(new Adb.Result(1, "", "error: device offline"));
                var clock = new FakeClock();
                var statuses = new List<HostSamplerStatus>();
                var sampler = new HostStatsSampler(adb, "R58N", new HostStatsLog(dir), () => null, statuses.Add, () => clock.Now, clock.Delay);

                await sampler.RunAsync(adb.Stop.Token);

                // 2 short retries, then 5 s back-off (and the alive flag is re-checked: the queue is empty → stop)
                Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5) }, clock.Waits);
                var backoff = Assert.Single(statuses, s => s.Phase == HostSamplerPhase.Backoff);
                Assert.Equal(3, backoff.Failures);
                Assert.Contains("device offline", backoff.Text);
                Assert.Equal(0, sampler.Samples);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
        }

        [Theory]
        [InlineData(3, 5)]
        [InlineData(4, 10)]
        [InlineData(5, 20)]
        [InlineData(6, 40)]
        [InlineData(7, 60)]
        [InlineData(50, 60)]
        public void BackoffFor_DoublesUpToOneMinute(int failures, int seconds) =>
            Assert.Equal(TimeSpan.FromSeconds(seconds), HostStatsSampler.BackoffFor(failures));

        sealed class IdleAdb : IAdbRunner
        {
            readonly string serial;
            public IdleAdb(string serial) => this.serial = serial;
            public string? Serial => serial;

            public Adb.Result Run(IReadOnlyList<string> args) =>
                args.Contains("getprop") ? new Adb.Result(0, serial.StartsWith("192.") ? "PHONE1\n" : serial + "\n", "")
                    : new Adb.Result(0, "@@pk_ok\n", "");

            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => throw new NotSupportedException();
        }

        static async Task<Task> WaitFor(Func<Task?> get)
        {
            for (var i = 0; i < 200; i++)
            {
                if (get() is { } t) return t;
                await Task.Delay(10);
            }
            throw new TimeoutException();
        }

        [Fact]
        public async Task Service_OneSamplerPerSerial_StopsOnDisconnect()
        {
            var dir = Temp();
            var created = new List<string>();
            using var service = new HostStatsService(new HostStatsLog(dir), () => null, () => null,
                (serial, ct) => { lock (created) created.Add(serial); return new IdleAdb(serial); });
            var a = new DeviceInfo("R58N", DeviceState.Device, "SM", null);
            var unauthorized = new DeviceInfo("XYZ", DeviceState.Unauthorized, null, null);

            service.ApplyDevices(new[] { a, unauthorized });
            service.ApplyDevices(new[] { a, unauthorized });
            Assert.Equal(new[] { "R58N" }, service.ActiveSerials);

            var task = await WaitFor(() => service.SamplerTask("R58N"));
            service.ApplyDevices(Array.Empty<DeviceInfo>());
            Assert.Empty(service.ActiveSerials);
            await task.WaitAsync(TimeSpan.FromSeconds(10)); // cancelled sampler really ends
            Assert.Equal(new[] { "R58N" }, created);
            Assert.Equal("", service.StatusText("R58N"));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }

        [Fact]
        public async Task Service_SamePhoneOverUsbAndWifi_SamplesOnce()
        {
            var dir = Temp();
            using var service = new HostStatsService(new HostStatsLog(dir), () => null, () => null,
                (serial, ct) => new IdleAdb(serial));
            // Both connections report ro.serialno PHONE1 (IdleAdb maps 192.* → PHONE1; "PHONE1" serial → PHONE1).
            service.ApplyDevices(new[]
            {
                new DeviceInfo("PHONE1", DeviceState.Device, null, null),
                new DeviceInfo("192.168.1.5:5555", DeviceState.Device, null, null),
            });

            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline &&
                   !(service.StatusText("PHONE1").Length > 0 && service.StatusText("192.168.1.5:5555").Length > 0))
                await Task.Delay(10);

            var texts = new[] { service.StatusText("PHONE1"), service.StatusText("192.168.1.5:5555") };
            Assert.Single(texts, t => t.Contains("kết nối khác"));
            Assert.Equal("PHONE1", service.DeviceKey("192.168.1.5:5555"));
            service.Dispose();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}

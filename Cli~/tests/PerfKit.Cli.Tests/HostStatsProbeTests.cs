using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class HostStatsProbeTests
    {
        // user nice system idle iowait irq softirq steal guest guest_nice
        const string Stat1 = "cpu  100 0 100 700 100 0 0 0 50 0";
        const string Stat2 = "cpu  250 0 150 1000 100 0 0 0 80 0";

        [Fact]
        public void ParseProcStatCpu_SumsUserToSteal_IdleIncludesIowait()
        {
            var c = HostStatsProbe.ParseProcStatCpu(Stat1);
            Assert.NotNull(c);
            Assert.Equal(1000, c!.Value.Total); // guest columns excluded (already inside user/nice)
            Assert.Equal(800, c.Value.Idle);
        }

        [Theory]
        [InlineData("cpu0 1 2 3 4 5 6 7")]
        [InlineData("intr 12345")]
        [InlineData("cpu 1 2 x 4")]
        [InlineData("cpu 1 2 3")]
        [InlineData("")]
        public void ParseProcStatCpu_RejectsOtherLines(string line) => Assert.Null(HostStatsProbe.ParseProcStatCpu(line));

        [Fact]
        public void CpuPercent_FromDelta()
        {
            var a = HostStatsProbe.ParseProcStatCpu(Stat1)!.Value;
            var b = HostStatsProbe.ParseProcStatCpu(Stat2)!.Value;
            // Δtotal = 500, Δidle (idle+iowait) = 300 → busy 200 → 40 %
            Assert.Equal(40.0, HostStatsProbe.CpuPercent(a, b)!.Value, 6);
        }

        [Fact]
        public void CpuPercent_NullWhenCountersDidNotAdvanceOrWentBack()
        {
            var a = new CpuJiffies(1000, 800);
            Assert.Null(HostStatsProbe.CpuPercent(a, a));
            Assert.Null(HostStatsProbe.CpuPercent(a, new CpuJiffies(500, 100))); // reboot
            Assert.Null(HostStatsProbe.CpuPercent(a, new CpuJiffies(1100, 1000))); // idle grew more than total
        }

        static string Output(string cpu, string gpubusy, string clock, bool end = true) =>
            "@@pk_cpu\r\n" + cpu + "\r\n@@pk_gpubusy\r\n" + gpubusy + "\r\n@@pk_gpuclk\r\n" + clock + "\r\n" + (end ? "@@pk_end\r\n" : "");

        [Fact]
        public void ParseSample_AllSections()
        {
            var r = HostStatsProbe.ParseSample(Output(Stat1, "  6210  10000", "585000000"));
            Assert.True(r.Complete);
            Assert.Equal(new CpuJiffies(1000, 800), r.Cpu);
            Assert.True(r.GpuBusyReadable);
            Assert.Equal(62.1, r.GpuBusyPct!.Value, 6);
            Assert.Equal(585, r.GpuMhz);
        }

        [Fact]
        public void ParseSample_MissingFilesLeaveOnlyTheirValueEmpty()
        {
            // Non-Adreno phone: gpubusy and both clock nodes missing (stderr silenced → empty sections).
            var r = HostStatsProbe.ParseSample(Output(Stat1, "", ""));
            Assert.True(r.Complete);
            Assert.NotNull(r.Cpu);
            Assert.False(r.GpuBusyReadable);
            Assert.Null(r.GpuBusyPct);
            Assert.Null(r.GpuMhz);
        }

        [Fact]
        public void ParseSample_MissingProcStatDoesNotShiftGpuValues()
        {
            var r = HostStatsProbe.ParseSample(Output("", "50 100", "300000000"));
            Assert.Null(r.Cpu);
            Assert.Equal(50.0, r.GpuBusyPct);
            Assert.Equal(300, r.GpuMhz);
        }

        [Fact]
        public void ParseSample_EmptyGpuWindowIsReadableButHasNoValue()
        {
            var r = HostStatsProbe.ParseSample(Output(Stat1, "0 0", ""));
            Assert.True(r.GpuBusyReadable);
            Assert.Null(r.GpuBusyPct);
        }

        [Fact]
        public void ParseSample_TruncatedOutputIsIncomplete()
        {
            Assert.False(HostStatsProbe.ParseSample(Output(Stat1, "1 2", "3", end: false)).Complete);
            Assert.False(HostStatsProbe.ParseSample("error: device offline").Complete);
        }

        [Theory]
        [InlineData("585000000", 585)]
        [InlineData("257000000\n", 257)]
        [InlineData("0", 0)]
        [InlineData("600", 600)]
        [InlineData("500000", null)]
        [InlineData("abc", null)]
        [InlineData("", null)]
        public void ParseClockMhz(string text, int? expected) => Assert.Equal(expected, HostStatsProbe.ParseClockMhz(text));

        [Fact]
        public void SampleScript_IsOneShellCallSilencingEveryRead()
        {
            var args = HostStatsProbe.SampleArgs();
            Assert.Equal(2, args.Count);
            Assert.Equal("shell", args[0]);
            Assert.DoesNotContain("\"", args[1]);
            Assert.Contains("/proc/stat 2>/dev/null", args[1]);
            Assert.Contains(HostStatsProbe.GpuBusyNode + " 2>/dev/null", args[1]);
            Assert.Contains(HostStatsProbe.GpuClkNode + " 2>/dev/null || cat " + HostStatsProbe.DevfreqNode, args[1]);
        }

        [Fact]
        public void AliveArgs_OnlyPutsPlainPackageIntoScript()
        {
            Assert.Contains("run-as com.bravestars.game ls files/PerfKit/alive.flag", HostStatsProbe.AliveArgs("com.bravestars.game")[1]);
            Assert.DoesNotContain("run-as", HostStatsProbe.AliveArgs("x; rm -rf /")[1]);
            Assert.DoesNotContain("run-as", HostStatsProbe.AliveArgs(null)[1]);
            Assert.Contains("/sdcard/Android/data/*/files/PerfKit/alive.flag", HostStatsProbe.AliveArgs(null)[1]);
        }

        [Theory]
        [InlineData("/sdcard/Android/data/com.x/files/PerfKit/alive.flag\n@@pk_ok\n", true)]
        [InlineData("files/PerfKit/alive.flag\r\n@@pk_ok\r\n", true)]
        [InlineData("@@pk_ok\n", false)]
        [InlineData("", null)]
        [InlineData("error: closed", null)]
        public void ParseAlive(string output, bool? expected) => Assert.Equal(expected, HostStatsProbe.ParseAlive(output));

        sealed class PropAdb : IAdbRunner
        {
            readonly Adb.Result result;
            public PropAdb(Adb.Result result) => this.result = result;
            public string? Serial => "192.168.1.5:5555";
            public Adb.Result Run(IReadOnlyList<string> args) => result;
            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => result;
        }

        [Fact]
        public void ResolveDeviceKey_UsesSerialNoElseSanitizedAdbSerial()
        {
            Assert.Equal("R58N123", HostStatsProbe.ResolveDeviceKey(new PropAdb(new Adb.Result(0, "R58N123\r\n", ""))));
            Assert.Equal("192.168.1.5_5555", HostStatsProbe.ResolveDeviceKey(new PropAdb(new Adb.Result(0, "\n", ""))));
            Assert.Equal("192.168.1.5_5555", HostStatsProbe.ResolveDeviceKey(new PropAdb(new Adb.Result(1, "", "error: closed"))));
        }
    }
}

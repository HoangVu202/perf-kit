using PerfKit.Cli.Device;
using Xunit;

namespace PerfKit.Cli.Tests
{
    public class AdbWifiTests
    {
        [Theory]
        [InlineData("192.168.1.5:5555", true)]
        [InlineData("10.0.0.2:41234", true)]
        [InlineData("adb-R58N123-AbCdEf._adb-tls-connect._tcp", true)]
        [InlineData("R58N123ABC", false)]
        [InlineData("emulator-5554", false)]
        [InlineData("300.1.1.1:5555", false)]
        [InlineData("192.168.1.5:0", false)]
        [InlineData("192.168.1.5:70000", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsWifiSerial(string? serial, bool expected) => Assert.Equal(expected, AdbWifi.IsWifiSerial(serial));

        [Fact]
        public void EndpointOf_OnlyForIpPortSerials()
        {
            Assert.Equal("192.168.1.5:5555", AdbWifi.EndpointOf("192.168.1.5:5555"));
            Assert.Null(AdbWifi.EndpointOf("adb-R58N-x._adb-tls-connect._tcp"));
            Assert.Null(AdbWifi.EndpointOf("R58N123"));
        }

        [Fact]
        public void ParseWlanIp_ReadsInetOfWlan0()
        {
            const string output =
                "47: wlan0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500 qdisc mq state UP group default qlen 3000\n" +
                "    inet 192.168.1.23/24 brd 192.168.1.255 scope global wlan0\n" +
                "       valid_lft forever preferred_lft forever\n";
            Assert.Equal("192.168.1.23", AdbWifi.ParseWlanIp(output));
            Assert.Equal("10.1.2.3", AdbWifi.ParseWlanIp("    inet 10.1.2.3 scope global wlan0\r\n"));
        }

        [Theory]
        [InlineData("")]
        [InlineData("Device \"wlan0\" does not exist.")]
        [InlineData("    inet 127.0.0.1/8 scope host lo")]
        [InlineData("    inet6 fe80::1/64 scope link")]
        public void ParseWlanIp_NullWithoutWifi(string output) => Assert.Null(AdbWifi.ParseWlanIp(output));

        [Theory]
        [InlineData("192.168.1.5:37123", null, "192.168.1.5:37123")]
        [InlineData(" 192.168.1.5 ", 5555, "192.168.1.5:5555")]
        [InlineData("phone.local:5555", null, "phone.local:5555")]
        [InlineData("192.168.1.5", null, null)]
        [InlineData("192.168.1.5:abc", null, null)]
        [InlineData("192.168.1.500:5555", null, null)]
        [InlineData("-s:5555", null, null)]
        [InlineData("a b:5555", null, null)]
        [InlineData("", 5555, null)]
        public void TryNormalizeEndpoint(string text, int? defaultPort, string? expected)
        {
            var ok = AdbWifi.TryNormalizeEndpoint(text, defaultPort, out var endpoint);
            Assert.Equal(expected != null, ok);
            if (expected != null) Assert.Equal(expected, endpoint);
        }

        [Theory]
        [InlineData("123456", true)]
        [InlineData(" 123456 ", true)]
        [InlineData("12345", false)]
        [InlineData("12345a", false)]
        public void IsPairingCode(string code, bool expected) => Assert.Equal(expected, AdbWifi.IsPairingCode(code));

        static Adb.Result Out(string text, int exit = 0) => new(exit, text, "");

        [Theory]
        [InlineData("connected to 192.168.1.5:5555")]
        [InlineData("already connected to 192.168.1.5:5555")]
        public void ClassifyConnect_Success(string output)
        {
            var r = AdbWifi.ClassifyConnect("192.168.1.5:5555", Out(output));
            Assert.True(r.Ok);
            Assert.Equal("192.168.1.5:5555", r.Endpoint);
        }

        [Theory]
        [InlineData("failed to connect to '192.168.1.5:5555': Connection timed out")]
        [InlineData("cannot connect to 192.168.1.5:5555: A connection attempt failed because the connected party did not properly respond after a period of time, or established connection failed because connected host has failed to respond. (10060)")]
        [InlineData("failed to connect to '192.168.1.5:5555': No route to host")]
        [InlineData("failed to connect to '192.168.1.5:5555': Network is unreachable")]
        public void ClassifyConnect_Unreachable(string output)
        {
            var r = AdbWifi.ClassifyConnect("192.168.1.5:5555", Out(output));
            Assert.False(r.Ok);
            Assert.Equal(WifiFailure.Unreachable, r.Failure);
            Assert.Equal("Không tới được 192.168.1.5:5555 từ PC. Kiểm tra PC và điện thoại cùng mạng; WiFi khách / cách ly thiết bị (AP isolation) hoặc khác VLAN sẽ chặn kết nối.", r.Message);
            Assert.Equal(output, r.Raw);
        }

        [Fact]
        public void ClassifyConnect_OurTimeoutCountsAsUnreachable()
        {
            var r = AdbWifi.ClassifyConnect("192.168.1.5:5555", new Adb.Result(1, "", "adb không phản hồi sau 12 giây."));
            Assert.Equal(WifiFailure.Unreachable, r.Failure);
        }

        [Theory]
        [InlineData("failed to connect to '192.168.1.5:5555': Connection refused")]
        [InlineData("cannot connect to 192.168.1.5:5555: No connection could be made because the target machine actively refused it. (10061)")]
        public void ClassifyConnect_Refused(string output)
        {
            var r = AdbWifi.ClassifyConnect("192.168.1.5:5555", Out(output));
            Assert.Equal(WifiFailure.Refused, r.Failure);
            Assert.Contains("từ chối kết nối", r.Message);
            Assert.Contains("Wireless debugging", r.Message);
        }

        [Fact]
        public void ClassifyConnect_AuthAndUnknown()
        {
            Assert.Equal(WifiFailure.Unauthorized, AdbWifi.ClassifyConnect("1.2.3.4:5555", Out("failed to authenticate to 1.2.3.4:5555")).Failure);
            var other = AdbWifi.ClassifyConnect("1.2.3.4:5555", Out("something odd"));
            Assert.Equal(WifiFailure.Other, other.Failure);
            Assert.Contains("something odd", other.Message);
        }

        [Fact]
        public void ClassifyPair_SuccessAndWrongCode_ScrubsCode()
        {
            var ok = AdbWifi.ClassifyPair("192.168.1.5:37123", Out("Successfully paired to 192.168.1.5:37123 [guid=adb-R58N-AbC]"), "482913");
            Assert.True(ok.Ok);

            var bad = AdbWifi.ClassifyPair("192.168.1.5:37123", Out("Failed: Wrong password or connection was dropped. code 482913"), "482913");
            Assert.False(bad.Ok);
            Assert.Equal(WifiFailure.PairingFailed, bad.Failure);
            Assert.Contains("mã ghép đôi sai hoặc đã hết hạn", bad.Message);
            Assert.DoesNotContain("482913", bad.Raw);
            Assert.DoesNotContain("482913", bad.Message);

            Assert.Equal(WifiFailure.Unreachable,
                AdbWifi.ClassifyPair("192.168.1.5:37123", Out("failed to connect to 192.168.1.5:37123: Connection timed out"), "482913").Failure);
        }

        [Fact]
        public void ClassifyDisconnect()
        {
            Assert.True(AdbWifi.ClassifyDisconnect("1.2.3.4:5555", Out("disconnected 1.2.3.4:5555")).Ok);
            Assert.False(AdbWifi.ClassifyDisconnect("1.2.3.4:5555", Out("error: no such device '1.2.3.4:5555'", 1)).Ok);
        }

        sealed class FakeAdb : IAdbRunner
        {
            readonly Func<IReadOnlyList<string>, Adb.Result> answer;
            public readonly List<string> Calls = new();
            public FakeAdb(string? serial, Func<IReadOnlyList<string>, Adb.Result> answer)
            {
                Serial = serial;
                this.answer = answer;
            }
            public string? Serial { get; }
            public Adb.Result Run(IReadOnlyList<string> args)
            {
                Calls.Add(string.Join(' ', args));
                return answer(args);
            }
            public Adb.Result RunToFile(IReadOnlyList<string> args, string file) => throw new NotSupportedException();
        }

        [Fact]
        public void SwitchToWifi_ReadsIp_Tcpip_Waits_Connects()
        {
            var device = new FakeAdb("R58N", a => a[0] == "shell"
                ? Out("    inet 192.168.1.23/24 brd 192.168.1.255 scope global wlan0\n")
                : Out("restarting in TCP mode port: 5555"));
            var connects = 0;
            var server = new FakeAdb(null, _ => ++connects == 1
                ? Out("failed to connect to '192.168.1.23:5555': Connection refused") // adbd still restarting
                : Out("connected to 192.168.1.23:5555"));
            var waits = new List<TimeSpan>();

            var r = AdbWifi.SwitchToWifi(device, server, waits.Add, CancellationToken.None);

            Assert.True(r.Ok);
            Assert.Equal("192.168.1.23:5555", r.Endpoint);
            Assert.Contains("rút cáp USB", r.Message);
            Assert.Equal(new[] { "shell ip -f inet addr show wlan0", "tcpip 5555" }, device.Calls);
            Assert.Equal(new[] { "connect 192.168.1.23:5555", "connect 192.168.1.23:5555" }, server.Calls);
            Assert.Equal(2, waits.Count);
        }

        [Fact]
        public void SwitchToWifi_NoWifiIp_StopsBeforeTcpip()
        {
            var device = new FakeAdb("R58N", _ => Out("Device \"wlan0\" does not exist.", 1));
            var server = new FakeAdb(null, _ => throw new InvalidOperationException("must not connect"));
            var r = AdbWifi.SwitchToWifi(device, server, _ => { }, CancellationToken.None);
            Assert.Equal(WifiFailure.NoWifiIp, r.Failure);
            Assert.Single(device.Calls);
        }

        [Fact]
        public void ReconnectAll_SkipsInvalidAndNeverThrows()
        {
            var server = new FakeAdb(null, a => a[1].StartsWith("10.") ? throw new IOException("boom") : Out("connected to " + a[1]));
            var results = AdbWifi.ReconnectAll(server, new[] { "192.168.1.5:5555", "not valid!", "10.0.0.1:5555", "192.168.1.6" }, CancellationToken.None);
            Assert.Equal(new[] { "connect 192.168.1.5:5555", "connect 10.0.0.1:5555", "connect 192.168.1.6:5555" }, server.Calls);
            Assert.Equal(2, results.Count(r => r.Ok));
        }
    }
}

using System.Globalization;
using System.Text.RegularExpressions;

namespace PerfKit.Cli.Device
{
    public enum WifiFailure { None, Unreachable, Refused, Unauthorized, PairingFailed, NoWifiIp, Other }

    /// <summary>Outcome of a WiFi adb operation: a Vietnamese <see cref="Message"/> for the page, the raw adb text for details.</summary>
    public sealed record WifiResult(bool Ok, WifiFailure Failure, string Message, string Raw, string? Endpoint = null);

    /// <summary>
    /// adb over WiFi: legacy "adb tcpip 5555" switch from a USB device, Android 11+ Wireless debugging pairing, connect and
    /// disconnect. adb prints most connect/pair failures with exit code 0, so results are classified from the text.
    /// Pure helpers (serial / endpoint / ip parsing, classification) are separated so they are unit-tested.
    /// </summary>
    public static class AdbWifi
    {
        public const int TcpipPort = 5555;
        public static readonly TimeSpan SwitchWait = TimeSpan.FromSeconds(2);

        static readonly Regex IpPort = new(@"^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3}):(\d{1,5})$", RegexOptions.CultureInvariant);
        static readonly Regex HostName = new(@"^[A-Za-z0-9]([A-Za-z0-9.-]{0,252})$", RegexOptions.CultureInvariant);
        static readonly Regex Inet = new(@"\binet\s+(\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3})(?:/\d+)?", RegexOptions.CultureInvariant);
        static readonly Regex PairingCode = new(@"^\d{6}$", RegexOptions.CultureInvariant);

        /// <summary>"192.168.1.5:5555" (tcpip / connect) or an mDNS "adb-…._adb-tls-connect._tcp" serial (auto-connected Wireless debugging).</summary>
        public static bool IsWifiSerial(string? serial)
        {
            if (string.IsNullOrWhiteSpace(serial)) return false;
            var s = serial.Trim();
            if (s.Contains("._adb-tls-connect._tcp", StringComparison.Ordinal)) return true;
            var m = IpPort.Match(s);
            return m.Success && ValidIp(m) && int.Parse(m.Groups[5].Value, CultureInfo.InvariantCulture) is > 0 and <= 65535;
        }

        /// <summary>The "ip:port" of a WiFi serial (null for USB / mDNS serials).</summary>
        public static string? EndpointOf(string serial) => IpPort.IsMatch(serial.Trim()) && IsWifiSerial(serial) ? serial.Trim() : null;

        static bool ValidIp(Match m)
        {
            for (var i = 1; i <= 4; i++)
                if (int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) > 255) return false;
            return true;
        }

        /// <summary>
        /// Normalises user input "host:port" (or "host" when <paramref name="defaultPort"/> is given) to "host:port".
        /// Only IPv4 or plain host names: nothing that could be read as an adb option.
        /// </summary>
        public static bool TryNormalizeEndpoint(string? text, int? defaultPort, out string endpoint)
        {
            endpoint = "";
            var t = text?.Trim() ?? "";
            if (t.Length == 0) return false;
            string host;
            int port;
            var colon = t.LastIndexOf(':');
            if (colon < 0)
            {
                if (defaultPort == null) return false;
                host = t;
                port = defaultPort.Value;
            }
            else
            {
                host = t[..colon];
                if (!int.TryParse(t[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out port)) return false;
            }
            if (port is <= 0 or > 65535 || !HostName.IsMatch(host)) return false;
            if (host.All(c => char.IsDigit(c) || c == '.') && !IsWifiSerial(host + ":" + port)) return false; // bad IPv4
            endpoint = host + ":" + port.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        public static bool IsPairingCode(string? code) => code != null && PairingCode.IsMatch(code.Trim());

        /// <summary>IPv4 of wlan0 from <c>ip -f inet addr show wlan0</c> ("inet 192.168.1.23/24 brd … scope global wlan0").</summary>
        public static string? ParseWlanIp(string ipOutput)
        {
            foreach (Match m in Inet.Matches(ipOutput))
            {
                var ip = m.Groups[1].Value;
                if (!ip.StartsWith("127.", StringComparison.Ordinal) && IsWifiSerial(ip + ":1"))
                    return ip;
            }
            return null;
        }

        // ---- classification ---------------------------------------------------------------------------------------

        static readonly string[] UnreachableMarks =
        {
            "timed out", "timeout", "no route to host", "network is unreachable", "host is unreachable", "unreachable",
            "did not properly respond", "10060", "10065", "10051", "không phản hồi",
        };

        static readonly string[] RefusedMarks = { "refused", "10061" };

        public static string UnreachableMessage(string endpoint)
        {
            var (host, port) = Split(endpoint);
            return $"Không tới được {host}:{port} từ PC. Kiểm tra PC và điện thoại cùng mạng; WiFi khách / cách ly thiết bị (AP isolation) hoặc khác VLAN sẽ chặn kết nối.";
        }

        public static string RefusedMessage(string endpoint) =>
            $"{endpoint} từ chối kết nối: cổng chưa mở. Với cổng {TcpipPort}: cắm USB rồi bấm \"Chuyển sang WiFi\" (adb tcpip; " +
            "điện thoại khởi động lại thì phải làm lại). Với Wireless debugging (Android 11+): bật lại Wireless debugging và " +
            "dùng đúng IP:port đang hiện trong đó (cổng đổi mỗi lần bật).";

        static (string Host, string Port) Split(string endpoint)
        {
            var i = endpoint.LastIndexOf(':');
            return i < 0 ? (endpoint, TcpipPort.ToString(CultureInfo.InvariantCulture)) : (endpoint[..i], endpoint[(i + 1)..]);
        }

        static string Raw(Adb.Result r) => (r.Output + (r.Error.Length > 0 ? "\n" + r.Error : "")).Trim();

        static bool Has(string text, IEnumerable<string> marks) => marks.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase));

        /// <summary>Classifies <c>adb connect</c> output ("connected to", "already connected to", "failed to connect to …: …").</summary>
        public static WifiResult ClassifyConnect(string endpoint, Adb.Result r)
        {
            var raw = Raw(r);
            var lower = raw.ToLowerInvariant();
            if (lower.Contains("connected to") && !lower.Contains("failed") && !lower.Contains("cannot") && !lower.Contains("unable"))
                return new WifiResult(true, WifiFailure.None, $"Đã kết nối {endpoint} qua WiFi.", raw, endpoint);
            return Failure(endpoint, raw, isPairing: false);
        }

        /// <summary>Classifies <c>adb pair</c> output. The pairing code is scrubbed from the raw text so it is never shown or kept.</summary>
        public static WifiResult ClassifyPair(string endpoint, Adb.Result r, string code)
        {
            var raw = Scrub(Raw(r), code);
            if (raw.Contains("Successfully paired", StringComparison.OrdinalIgnoreCase))
                return new WifiResult(true, WifiFailure.None,
                    $"Đã ghép đôi với {endpoint}. Giờ nhập IP:port kết nối (dòng \"IP address & Port\" trong Wireless debugging) rồi bấm Kết nối.", raw);
            return Failure(endpoint, raw, isPairing: true);
        }

        public static WifiResult ClassifyDisconnect(string endpoint, Adb.Result r)
        {
            var raw = Raw(r);
            if (raw.Contains("disconnected", StringComparison.OrdinalIgnoreCase) && !raw.Contains("error", StringComparison.OrdinalIgnoreCase))
                return new WifiResult(true, WifiFailure.None, $"Đã ngắt {endpoint}.", raw);
            return new WifiResult(false, WifiFailure.Other, $"Không ngắt được {endpoint}: {FirstLine(raw)}", raw);
        }

        static WifiResult Failure(string endpoint, string raw, bool isPairing)
        {
            if (Has(raw, UnreachableMarks))
                return new WifiResult(false, WifiFailure.Unreachable, UnreachableMessage(endpoint), raw);
            if (Has(raw, RefusedMarks))
                return isPairing
                    ? new WifiResult(false, WifiFailure.Refused,
                        $"{endpoint} từ chối ghép đôi: cổng ghép đôi đã đóng. Mở lại \"Ghép đôi thiết bị bằng mã ghép nối\" trên điện thoại và dùng IP:port + mã mới.", raw)
                    : new WifiResult(false, WifiFailure.Refused, RefusedMessage(endpoint), raw);
            if (isPairing)
                return new WifiResult(false, WifiFailure.PairingFailed,
                    "Ghép đôi thất bại: mã ghép đôi sai hoặc đã hết hạn. Mở lại \"Ghép đôi thiết bị bằng mã ghép nối\" trên điện thoại " +
                    "và nhập mã mới (mã và cổng ghép đôi đổi mỗi lần mở).", raw);
            if (raw.Contains("authenticate", StringComparison.OrdinalIgnoreCase) || raw.Contains("unauthorized", StringComparison.OrdinalIgnoreCase))
                return new WifiResult(false, WifiFailure.Unauthorized,
                    $"{endpoint} chưa cho phép PC này: mở khoá điện thoại và bấm Cho phép, hoặc ghép đôi lại (Android 11+).", raw);
            return new WifiResult(false, WifiFailure.Other, $"Không kết nối được {endpoint}: {FirstLine(raw)}", raw);
        }

        static string Scrub(string text, string code) =>
            string.IsNullOrWhiteSpace(code) ? text : text.Replace(code.Trim(), "******", StringComparison.Ordinal);

        static string FirstLine(string s)
        {
            var t = s.Trim();
            if (t.Length == 0) return "adb không trả lời";
            var i = t.IndexOf('\n');
            return (i < 0 ? t : t[..i]).Trim();
        }

        // ---- operations (runner without -s for connect/pair/disconnect, with -s for the USB device) ----------------

        static Adb.Result Safe(IAdbRunner adb, IReadOnlyList<string> args)
        {
            try { return adb.Run(args); }
            catch (CliException e) { return new Adb.Result(1, "", e.Message); } // our timeout → "không phản hồi" = unreachable
        }

        public static WifiResult Connect(IAdbRunner server, string endpoint) =>
            ClassifyConnect(endpoint, Safe(server, new[] { "connect", endpoint }));

        /// <summary>The code goes to adb as an argument only; it is never logged and is scrubbed from the result.</summary>
        public static WifiResult Pair(IAdbRunner server, string endpoint, string code) =>
            ClassifyPair(endpoint, Safe(server, new[] { "pair", endpoint, code.Trim() }), code);

        public static WifiResult Disconnect(IAdbRunner server, string endpoint) =>
            ClassifyDisconnect(endpoint, Safe(server, new[] { "disconnect", endpoint }));

        /// <summary>
        /// Why a remembered endpoint did not reconnect, in terms of what the user does next. Port 5555 refused means the
        /// phone rebooted (adb tcpip does not survive it); another port refused means Wireless debugging was turned off or
        /// got a new port; unreachable means the phone is off the network or its IP changed.
        /// </summary>
        public static string ReconnectHint(string endpoint, WifiFailure failure)
        {
            var (host, port) = Split(endpoint);
            var tcpip = port == TcpipPort.ToString(CultureInfo.InvariantCulture);
            return failure switch
            {
                WifiFailure.Refused when tcpip =>
                    $"{endpoint}: điện thoại đã khởi động lại nên cổng {TcpipPort} đóng. Cắm USB (hoặc bật Gỡ lỗi không dây và Kết nối) rồi bấm \"Chuyển sang WiFi\".",
                WifiFailure.Refused =>
                    $"{endpoint}: Gỡ lỗi không dây đã tắt hoặc đổi cổng. Bật lại trong Tuỳ chọn nhà phát triển, nhập IP:port mới rồi bấm Kết nối " +
                    $"(sau đó bấm \"Chuyển sang WiFi\" để có cổng cố định {TcpipPort}).",
                WifiFailure.Unreachable =>
                    $"{endpoint}: không tới được {host}. Điện thoại đang tắt WiFi, khác mạng với PC, hoặc đã đổi IP (xem IP mới trong Cài đặt WiFi của điện thoại).",
                WifiFailure.Unauthorized =>
                    $"{endpoint}: điện thoại chưa cho phép PC này. Mở khoá điện thoại và bấm Cho phép.",
                _ => $"{endpoint}: không kết nối được.",
            };
        }

        /// <summary>Startup reconnect of remembered endpoints: one short "adb connect" each, invalid entries skipped, never throws.</summary>
        public static IReadOnlyList<WifiResult> ReconnectAll(IAdbRunner server, IEnumerable<string> endpoints, CancellationToken ct)
        {
            var results = new List<WifiResult>();
            foreach (var raw in endpoints)
            {
                if (ct.IsCancellationRequested) break;
                if (!TryNormalizeEndpoint(raw, TcpipPort, out var endpoint)) continue;
                try { results.Add(Connect(server, endpoint)); }
                catch (Exception) { /* silent: the phone is simply not around */ }
            }
            return results;
        }

        /// <summary>
        /// USB device → WiFi: read wlan0 IP, <c>adb tcpip 5555</c>, wait for adbd to restart, <c>adb connect ip:5555</c>
        /// (one retry when refused: adbd may still be restarting). <paramref name="wait"/> is a test seam.
        /// </summary>
        public static WifiResult SwitchToWifi(IAdbRunner device, IAdbRunner server, Action<TimeSpan> wait, CancellationToken ct)
        {
            var ipResult = Safe(device, new[] { "shell", "ip", "-f", "inet", "addr", "show", "wlan0" });
            var ip = ipResult.ExitCode == 0 ? ParseWlanIp(ipResult.Output) : null;
            if (ip == null)
                return new WifiResult(false, WifiFailure.NoWifiIp,
                    "Không đọc được IP WiFi của điện thoại (wlan0). Bật WiFi trên điện thoại và kết nối cùng mạng với PC rồi thử lại.",
                    Raw(ipResult));

            ct.ThrowIfCancellationRequested();
            var tcpip = Safe(device, new[] { "tcpip", TcpipPort.ToString(CultureInfo.InvariantCulture) });
            var tcpipRaw = Raw(tcpip);
            if (tcpip.ExitCode != 0 || tcpipRaw.Contains("error", StringComparison.OrdinalIgnoreCase))
                return new WifiResult(false, WifiFailure.Other, $"Không bật được adb qua WiFi (adb tcpip {TcpipPort}): {FirstLine(tcpipRaw)}", tcpipRaw);

            var endpoint = $"{ip}:{TcpipPort}";
            wait(SwitchWait);
            ct.ThrowIfCancellationRequested();
            var result = Connect(server, endpoint);
            if (result.Failure == WifiFailure.Refused)
            {
                wait(SwitchWait);
                ct.ThrowIfCancellationRequested();
                result = Connect(server, endpoint);
            }
            return result.Ok
                ? result with { Message = $"Đã chuyển sang WiFi ({endpoint}). Giờ có thể rút cáp USB." }
                : result;
        }
    }
}

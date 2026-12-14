using PerfKit.Cli.Device;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PerfKit.Cli.Commands
{
    /// <summary>
    /// Sends one request line to the in-app remote control server (PerfKitConfig.remoteControl) and prints the
    /// JSON response. On a device the port is forwarded with "adb forward" first; --local talks to 127.0.0.1
    /// directly (Editor or standalone player).
    /// </summary>
    public static class RemoteCommand
    {
        public const int DefaultPort = 7710;
        const int TimeoutMs = 15000;

        public static int Run(CliArgs args)
        {
            if (args.Positional.Count == 0)
                throw new CliException("remote needs a request, e.g. 'perfkit remote status' or 'perfkit remote scenario level_soak 600'.");

            var port = DefaultPort;
            if (args.Option("port") is { } portText && (!int.TryParse(portText, out port) || port is <= 0 or > 65535))
                throw new CliException($"--port '{portText}' is not a valid port.");

            if (!args.Flag("local"))
            {
                var adb = new Adb(args.Option("adb"), args.Option("serial"));
                var forward = adb.Run($"forward tcp:{port} tcp:{port}");
                if (forward.ExitCode != 0)
                    throw new CliException("adb forward failed: " + (forward.Error + forward.Output).Trim());
            }

            var line = BuildRequest(args.Positional);
            var response = Send(port, line);
            Console.WriteLine(response);
            return IsOk(response) ? ExitCodes.Ok : ExitCodes.Error;
        }

        /// <summary>Tokens with spaces are quoted so the in-app tokenizer keeps them together.</summary>
        public static string BuildRequest(IEnumerable<string> tokens) =>
            string.Join(" ", tokens.Select(t => t.Contains(' ') ? "\"" + t.Replace("\"", "") + "\"" : t));

        /// <summary>One request with a short timeout; false instead of an exception when nothing answers.</summary>
        public static bool TrySend(int port, string line, int timeoutMs, out string? response)
        {
            response = null;
            try
            {
                using var client = new TcpClient();
                if (!client.ConnectAsync("127.0.0.1", port).Wait(timeoutMs))
                    return false;
                client.ReceiveTimeout = timeoutMs;
                client.SendTimeout = timeoutMs;
                using var stream = client.GetStream();
                using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
                using var reader = new StreamReader(stream, Encoding.UTF8);
                writer.WriteLine(line);
                response = reader.ReadLine();
                return response != null && IsOk(response);
            }
            catch (Exception e) when (e is AggregateException or SocketException or IOException)
            {
                return false;
            }
        }

        static string Send(int port, string line)
        {
            using var client = new TcpClient();
            try
            {
                if (!client.ConnectAsync("127.0.0.1", port).Wait(TimeoutMs))
                    throw new CliException($"Timed out connecting to 127.0.0.1:{port}.");
            }
            catch (AggregateException e) when (e.InnerException is SocketException se)
            {
                throw new CliException($"Cannot connect to 127.0.0.1:{port} ({se.SocketErrorCode}). " +
                                       "Is the app running a PERFKIT_ENABLED build with Remote control on? Turn it on in the overlay (tab Chung), " +
                                       "or restart the app with it: perfkit launch --package <id> --remote");
            }

            client.ReceiveTimeout = TimeoutMs;
            client.SendTimeout = TimeoutMs;
            using var stream = client.GetStream();
            using var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n", AutoFlush = true };
            using var reader = new StreamReader(stream, Encoding.UTF8);
            writer.WriteLine(line);
            try
            {
                return reader.ReadLine() ?? throw new CliException("Connection closed without a response " +
                                                                    "(over adb this usually means nothing listens on the device port).");
            }
            catch (IOException)
            {
                throw new CliException($"No response within {TimeoutMs / 1000} s.");
            }
        }

        static bool IsOk(string response)
        {
            try
            {
                using var doc = JsonDocument.Parse(response);
                return doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True;
            }
            catch (JsonException)
            {
                return false;
            }
        }
    }
}

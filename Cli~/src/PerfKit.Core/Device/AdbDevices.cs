namespace PerfKit.Cli.Device
{
    public enum DeviceState { Device, Unauthorized, Offline, Other }

    public sealed record DeviceInfo(string Serial, DeviceState State, string? Model, string? Product);

    /// <summary>Parses the output of <c>adb devices -l</c>.</summary>
    public static class AdbDevices
    {
        public static IReadOnlyList<DeviceInfo> Parse(string devicesLOutput)
        {
            var list = new List<DeviceInfo>();
            foreach (var raw in devicesLOutput.Split('\n'))
            {
                var line = raw.Trim();
                // Skip blank lines, the "List of devices attached" header and "* daemon ..." noise.
                if (line.Length == 0 || line.StartsWith("List of devices", StringComparison.Ordinal) || line.StartsWith('*'))
                    continue;

                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                    continue;

                string? model = null;
                string? product = null;
                foreach (var token in parts.Skip(2))
                {
                    var colon = token.IndexOf(':');
                    if (colon <= 0)
                        continue;
                    var key = token[..colon];
                    var value = token[(colon + 1)..];
                    if (key == "model")
                        model = value.Replace('_', ' ');
                    else if (key == "product")
                        product = value;
                }

                list.Add(new DeviceInfo(parts[0], ParseState(parts[1]), model, product));
            }
            return list;
        }

        public static string Hint(DeviceState s) => s switch
        {
            DeviceState.Unauthorized => "Mở khoá máy và bấm Cho phép gỡ lỗi USB",
            DeviceState.Offline => "Rút cáp cắm lại hoặc chạy adb kill-server",
            _ => "",
        };

        static DeviceState ParseState(string state) => state switch
        {
            "device" => DeviceState.Device,
            "unauthorized" => DeviceState.Unauthorized,
            "offline" => DeviceState.Offline,
            _ => DeviceState.Other,
        };
    }

    /// <summary>
    /// Polls <c>adb devices -l</c> and raises <see cref="Changed"/> whenever the device list differs
    /// from the previous poll (the first poll always raises it). adb failures are reported as an empty list.
    /// </summary>
    public sealed class DeviceMonitor : IDisposable
    {
        public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(2);

        readonly Func<IAdbRunner> adbFactory;
        readonly TimeSpan interval;
        readonly object gate = new();
        Timer? timer;
        IReadOnlyList<DeviceInfo>? last;
        int polling;
        volatile bool disposed;

        public DeviceMonitor(Func<IAdbRunner> adbFactory, TimeSpan interval)
        {
            this.adbFactory = adbFactory;
            this.interval = interval;
        }

        public event Action<IReadOnlyList<DeviceInfo>>? Changed;

        public void Start()
        {
            lock (gate)
            {
                timer ??= new Timer(_ => PollOnce(), null, TimeSpan.Zero, interval);
            }
        }

        internal void PollOnce()
        {
            // Skip when a previous poll is still running (slow adb) so Changed events cannot overlap or reorder.
            if (disposed || Interlocked.Exchange(ref polling, 1) == 1)
                return;
            try { PollCore(); }
            finally { Volatile.Write(ref polling, 0); }
        }

        void PollCore()
        {
            IReadOnlyList<DeviceInfo> devices;
            try
            {
                var result = adbFactory().Run(new[] { "devices", "-l" });
                devices = result.ExitCode == 0 ? AdbDevices.Parse(result.Output) : Array.Empty<DeviceInfo>();
            }
            catch (Exception)
            {
                devices = Array.Empty<DeviceInfo>();
            }

            lock (gate)
            {
                if (disposed || (last != null && devices.SequenceEqual(last)))
                    return;
                last = devices;
            }
            // A throwing subscriber must never escape the timer callback (it would crash the process).
            try { Changed?.Invoke(devices); }
            catch (Exception) { /* subscriber bug; keep polling */ }
        }

        public void Dispose()
        {
            disposed = true;
            lock (gate)
            {
                timer?.Dispose();
                timer = null;
            }
        }
    }
}

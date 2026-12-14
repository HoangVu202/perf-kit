namespace PerfKit.Cli.Device
{
    /// <summary>
    /// Keeps one <see cref="HostStatsSampler"/> per connected device (USB or WiFi) for the whole app lifetime, independent
    /// of which page is open. Watches <c>adb devices</c> itself every <see cref="DevicePollInterval"/>; a device that
    /// disappears (or leaves the "device" state) has its sampler cancelled, which also kills its running adb call.
    /// Never two samplers for one serial, and two connections of the same phone (same ro.serialno) share one sampler.
    /// Everything runs on the thread pool; <see cref="StatusChanged"/> fires there too.
    /// </summary>
    public sealed class HostStatsService : IDisposable
    {
        public static readonly TimeSpan DevicePollInterval = TimeSpan.FromSeconds(5);
        static readonly TimeSpan AdbCallTimeout = TimeSpan.FromSeconds(8);

        sealed class Entry
        {
            public readonly CancellationTokenSource Cts = new();
            public Task Task = Task.CompletedTask;
            public HostSamplerStatus? Status;
            public string? Key;
        }

        readonly HostStatsLog log;
        readonly Func<string?> adbPath;
        readonly Func<string?> package;
        readonly Func<string, CancellationToken, IAdbRunner?> adbFor;
        readonly Func<TimeSpan, CancellationToken, Task> delay;
        readonly object gate = new();
        readonly Dictionary<string, Entry> samplers = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> claimedKeys = new(StringComparer.Ordinal);
        DeviceMonitor? monitor;
        bool disposed;

        /// <param name="adbPath">Resolved on every poll (Settings may change it); null = adb not found.</param>
        /// <param name="package">Current package id (for the run-as alive.flag check); may be null.</param>
        /// <param name="adbFor">Test seam: the runner for one serial. Default: a real adb with a short timeout.</param>
        public HostStatsService(HostStatsLog log, Func<string?> adbPath, Func<string?> package,
            Func<string, CancellationToken, IAdbRunner?>? adbFor = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            this.log = log;
            this.adbPath = adbPath;
            this.package = package;
            this.adbFor = adbFor ?? DefaultAdb;
            this.delay = delay ?? Task.Delay;
        }

        public HostStatsLog Log => log;

        /// <summary>Raised (on a pool thread) with the serial whose status changed or whose sampler stopped.</summary>
        public event Action<string>? StatusChanged;

        IAdbRunner? DefaultAdb(string serial, CancellationToken ct)
        {
            var path = adbPath();
            return path == null ? null : new Adb(path, serial) { Timeout = AdbCallTimeout, CancelToken = ct };
        }

        public void Start()
        {
            lock (gate)
            {
                if (disposed || monitor != null) return;
                monitor = new DeviceMonitor(
                    () => new Adb(adbPath() ?? throw new CliException("adb not found"), null) { Timeout = AdbCallTimeout },
                    DevicePollInterval);
                monitor.Changed += ApplyDevices;
            }
            monitor.Start();
            _ = Task.Run(PruneQuietly);
        }

        void PruneQuietly()
        {
            try { log.Prune(DateTime.UtcNow); }
            catch (Exception) { /* best effort */ }
        }

        /// <summary>Status line for a device row; empty when nothing is sampling it.</summary>
        public string StatusText(string serial)
        {
            lock (gate)
                return samplers.TryGetValue(serial, out var e) ? e.Status?.Text ?? "" : "";
        }

        /// <summary>Rolling-log key of a sampled device (its ro.serialno), or null when not resolved yet.</summary>
        public string? DeviceKey(string serial)
        {
            lock (gate)
                return samplers.TryGetValue(serial, out var e) ? e.Key : null;
        }

        public IReadOnlyCollection<string> ActiveSerials
        {
            get { lock (gate) return samplers.Keys.ToList(); }
        }

        internal Task? SamplerTask(string serial)
        {
            lock (gate)
                return samplers.TryGetValue(serial, out var e) ? e.Task : null;
        }

        /// <summary>Starts samplers for new ready devices and cancels those gone. Idempotent; safe from any thread.</summary>
        public void ApplyDevices(IReadOnlyList<DeviceInfo> devices)
        {
            var ready = devices.Where(d => d.State == DeviceState.Device).Select(d => d.Serial).ToHashSet(StringComparer.Ordinal);
            var stopped = new List<string>();
            var started = false;
            lock (gate)
            {
                if (disposed) return;
                foreach (var serial in samplers.Keys.Where(s => !ready.Contains(s)).ToList())
                {
                    Cancel(samplers[serial]);
                    samplers.Remove(serial);
                    stopped.Add(serial);
                }
                foreach (var serial in ready.Where(s => !samplers.ContainsKey(s)))
                {
                    var entry = new Entry();
                    samplers[serial] = entry;
                    var ct = entry.Cts.Token;
                    entry.Task = Task.Run(() => RunAsync(serial, entry, ct));
                    started = true;
                }
            }
            foreach (var serial in stopped) Raise(serial);
            if (started) _ = Task.Run(PruneQuietly);
        }

        async Task RunAsync(string serial, Entry entry, CancellationToken ct)
        {
            string? key = null;
            var claimed = false;
            try
            {
                var adb = adbFor(serial, ct);
                if (adb == null) return;
                key = HostStatsProbe.ResolveDeviceKey(adb);
                lock (gate) entry.Key = key;
                while (!(claimed = TryClaim(key, serial)))
                {
                    SetStatus(serial, entry, new HostSamplerStatus(HostSamplerPhase.OtherConnection, 0, null, 0, 0, null));
                    await delay(HostStatsSampler.AliveInterval, ct).ConfigureAwait(false);
                }
                var sampler = new HostStatsSampler(adb, key, log, package, s => SetStatus(serial, entry, s), delay: delay);
                await sampler.RunAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* a sampler must never take the app down */ }
            finally
            {
                if (claimed && key != null)
                    lock (gate)
                        if (claimedKeys.TryGetValue(key, out var owner) && owner == serial)
                            claimedKeys.Remove(key);
            }
        }

        bool TryClaim(string key, string serial)
        {
            lock (gate)
            {
                if (claimedKeys.TryGetValue(key, out var owner) && owner != serial && samplers.ContainsKey(owner))
                    return false;
                claimedKeys[key] = serial;
                return true;
            }
        }

        void SetStatus(string serial, Entry entry, HostSamplerStatus status)
        {
            lock (gate)
            {
                if (!samplers.TryGetValue(serial, out var current) || current != entry) return;
                entry.Status = status;
            }
            Raise(serial);
        }

        void Raise(string serial)
        {
            try { StatusChanged?.Invoke(serial); }
            catch (Exception) { /* subscriber bug */ }
        }

        static void Cancel(Entry e)
        {
            try { e.Cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            DeviceMonitor? m;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                m = monitor;
                monitor = null;
                foreach (var e in samplers.Values) Cancel(e);
                samplers.Clear();
            }
            m?.Dispose();
        }
    }
}

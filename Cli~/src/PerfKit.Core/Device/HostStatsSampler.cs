namespace PerfKit.Cli.Device
{
    public enum HostSamplerPhase { Starting, WaitingForGame, Sampling, Backoff, OtherConnection, Stopped }

    /// <summary>What a sampler is doing, for the Devices page.</summary>
    public sealed record HostSamplerStatus(HostSamplerPhase Phase, int Samples, bool? GpuBusyReadable, int Failures,
        int BackoffSeconds, string? LastError)
    {
        public string Text => Phase switch
        {
            HostSamplerPhase.Starting => "Đang chuẩn bị đọc CPU/GPU qua adb...",
            HostSamplerPhase.WaitingForGame => "CPU/GPU qua adb: chờ game bắt đầu đo" + (Samples > 0 ? $" · đã ghi {Samples} mẫu" : ""),
            HostSamplerPhase.Sampling => GpuBusyReadable == false
                ? $"Đang đọc CPU qua adb · {Samples} mẫu · Không đọc được gpubusy (không phải Adreno)"
                : $"Đang đọc CPU/GPU qua adb · {Samples} mẫu",
            HostSamplerPhase.Backoff => $"CPU/GPU qua adb: lỗi {Failures} lần liên tiếp, thử lại sau {BackoffSeconds} giây" +
                                        (string.IsNullOrEmpty(LastError) ? "" : $" ({LastError})"),
            HostSamplerPhase.OtherConnection => "CPU/GPU qua adb: đang đọc qua kết nối khác của cùng máy",
            _ => "",
        };
    }

    /// <summary>
    /// Host-side sampling of one device. Checks every <see cref="AliveInterval"/> (one cheap adb shell) whether a PerfKit
    /// game is measuring (alive.flag); while it is, reads CPU / GPU once per <see cref="SampleInterval"/> with ONE adb shell
    /// call and appends the row to the device's rolling log. Repeated adb failures back off up to <see cref="MaxBackoff"/>.
    /// Runs until cancelled. Adb calls block, so run it off the UI thread. Clock and delay are injectable for tests.
    /// </summary>
    public sealed class HostStatsSampler
    {
        public static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
        public static readonly TimeSpan AliveInterval = TimeSpan.FromSeconds(5);
        public static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(60);
        public const int FailuresBeforeBackoff = 3;

        readonly IAdbRunner adb;
        readonly string deviceKey;
        readonly HostStatsLog log;
        readonly Func<string?> package;
        readonly Action<HostSamplerStatus>? onStatus;
        readonly Func<long> nowMs;
        readonly Func<TimeSpan, CancellationToken, Task> delay;

        int samples;
        int failures;
        bool? gpuReadable;
        string? lastError;
        CpuJiffies? previousCpu;
        long nextAliveCheck;

        public HostStatsSampler(IAdbRunner adb, string deviceKey, HostStatsLog log, Func<string?> package,
            Action<HostSamplerStatus>? onStatus = null, Func<long>? nowMs = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
        {
            this.adb = adb;
            this.deviceKey = deviceKey;
            this.log = log;
            this.package = package;
            this.onStatus = onStatus;
            this.nowMs = nowMs ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            this.delay = delay ?? Task.Delay;
        }

        public int Samples => samples;

        /// <summary>Loops until <paramref name="ct"/> is cancelled; never throws.</summary>
        public async Task RunAsync(CancellationToken ct)
        {
            try
            {
                Publish(HostSamplerPhase.Starting);
                while (!ct.IsCancellationRequested)
                    await StepAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { lastError = e.Message; }
            Publish(HostSamplerPhase.Stopped);
        }

        async Task StepAsync(CancellationToken ct)
        {
            if (nowMs() >= nextAliveCheck)
            {
                var r = TryRun(HostStatsProbe.AliveArgs(package()), ct);
                var alive = r == null ? null : HostStatsProbe.ParseAlive(r.Output);
                if (alive == null)
                {
                    await FailAsync(r, ct).ConfigureAwait(false);
                    return;
                }
                failures = 0;
                nextAliveCheck = nowMs() + (long)AliveInterval.TotalMilliseconds;
                if (alive == false)
                {
                    previousCpu = null; // the next measurement starts a fresh CPU delta
                    Publish(HostSamplerPhase.WaitingForGame);
                    await delay(AliveInterval, ct).ConfigureAwait(false);
                    return;
                }
            }

            var started = nowMs();
            var s = TryRun(HostStatsProbe.SampleArgs(), ct);
            var unixMs = nowMs(); // when the read returned, like gpubusy.csv
            var read = s is { ExitCode: 0 } ? HostStatsProbe.ParseSample(s.Output) : null;
            if (read is not { Complete: true })
            {
                await FailAsync(s, ct).ConfigureAwait(false);
                return;
            }

            failures = 0;
            double? cpu = previousCpu is { } p && read.Cpu is { } c ? HostStatsProbe.CpuPercent(p, c) : null;
            previousCpu = read.Cpu;
            gpuReadable = read.GpuBusyReadable;
            try
            {
                log.Append(deviceKey, new HostStatsRow(unixMs, cpu, read.GpuBusyPct, read.GpuMhz));
                samples++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                lastError = e.Message;
            }
            Publish(HostSamplerPhase.Sampling);

            var wait = (long)SampleInterval.TotalMilliseconds - (nowMs() - started);
            if (wait > 0)
                await delay(TimeSpan.FromMilliseconds(wait), ct).ConfigureAwait(false);
        }

        Adb.Result? TryRun(IReadOnlyList<string> args, CancellationToken ct)
        {
            try
            {
                return adb.Run(args);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception e)
            {
                lastError = FirstLine(e.Message);
                return null;
            }
        }

        async Task FailAsync(Adb.Result? r, CancellationToken ct)
        {
            failures++;
            previousCpu = null;
            if (r != null)
            {
                var text = FirstLine(r.Error.Length > 0 ? r.Error : r.Output);
                lastError = text.Length > 0 ? text : $"adb exit {r.ExitCode}";
            }
            if (failures < FailuresBeforeBackoff)
            {
                await delay(SampleInterval, ct).ConfigureAwait(false);
                return;
            }
            var backoff = BackoffFor(failures);
            Publish(HostSamplerPhase.Backoff, (int)backoff.TotalSeconds);
            nextAliveCheck = 0; // re-check alive.flag first after a pause
            await delay(backoff, ct).ConfigureAwait(false);
        }

        /// <summary>5 s after <see cref="FailuresBeforeBackoff"/> failures in a row, doubling up to <see cref="MaxBackoff"/>.</summary>
        public static TimeSpan BackoffFor(int consecutiveFailures)
        {
            var exponent = Math.Clamp(consecutiveFailures - FailuresBeforeBackoff, 0, 10);
            var seconds = Math.Min(MaxBackoff.TotalSeconds, 5 * Math.Pow(2, exponent));
            return TimeSpan.FromSeconds(seconds);
        }

        void Publish(HostSamplerPhase phase, int backoffSeconds = 0)
        {
            try { onStatus?.Invoke(new HostSamplerStatus(phase, samples, gpuReadable, failures, backoffSeconds, lastError)); }
            catch (Exception) { /* subscriber bug; keep sampling */ }
        }

        static string FirstLine(string s)
        {
            var t = s.Trim();
            var i = t.IndexOf('\n');
            return (i < 0 ? t : t[..i]).Trim();
        }
    }
}

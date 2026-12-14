using System.Collections.ObjectModel;
using Bravestars.Perf;
using PerfKit.Cli;
using PerfKit.Cli.Device;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;

namespace PerfKit.App.ViewModels;

public sealed class DeviceRow : ViewModelBase
{
    string hostStatus = "";

    public DeviceRow(DeviceInfo info)
    {
        Info = info;
        Serial = info.Serial;
        Model = info.Model ?? info.Product ?? "(không rõ)";
        State = info.State switch
        {
            DeviceState.Device => "Sẵn sàng",
            DeviceState.Unauthorized => "Chưa cấp quyền (unauthorized)",
            DeviceState.Offline => "Offline",
            _ => "Không xác định",
        };
        Hint = AdbDevices.Hint(info.State);
        IsWifi = AdbWifi.IsWifiSerial(info.Serial);
        Connection = IsWifi ? $"(WiFi {AdbWifi.EndpointOf(info.Serial) ?? info.Serial})" : "(USB)";
    }

    public DeviceInfo Info { get; }
    public string Serial { get; }
    public string Model { get; }
    public string State { get; }
    public string Hint { get; }
    public bool IsWifi { get; }
    /// <summary>"(WiFi ip:port)" or "(USB)".</summary>
    public string Connection { get; }
    /// <summary>Already on the fixed adb tcpip port (5555): nothing to switch.</summary>
    public bool OnTcpipPort => AdbWifi.EndpointOf(Serial) is { } e && e.EndsWith(":" + AdbWifi.TcpipPort, StringComparison.Ordinal);
    /// <summary>USB, or Wireless debugging (random port / mDNS): "adb tcpip 5555" gives a fixed port that survives toggling Wireless debugging.</summary>
    public bool CanSwitchToWifi => !OnTcpipPort && Info.State == DeviceState.Device;
    public bool CanDisconnect => IsWifi;
    public string Display => (IsWifi ? $"{Model}  ·  {State}  {Connection}" : $"{Serial}  ·  {Model}  ·  {State}  {Connection}") +
                             (Hint.Length == 0 ? "" : $"  —  {Hint}");

    /// <summary>Host-side CPU/GPU sampler status for this device (empty when none).</summary>
    public string HostStatus
    {
        get => hostStatus;
        set { if (Set(ref hostStatus, value)) OnChanged(nameof(HasHostStatus)); }
    }

    public bool HasHostStatus => hostStatus.Length > 0;
}

public sealed class SessionRow : ViewModelBase
{
    bool selected;
    string check = "";

    public SessionRow(string relativePath, bool isLocal)
    {
        RelativePath = relativePath;
        IsLocal = isLocal;
    }

    public string RelativePath { get; }
    public bool IsLocal { get; private set; }
    public string LocalText => IsLocal ? "đã có" : "";
    public bool IsSelected { get => selected; set => Set(ref selected, value); }
    public string Check { get => check; set => Set(ref check, value); }

    public void MarkLocal()
    {
        IsLocal = true;
        IsSelected = false;
        OnChanged(nameof(IsLocal));
        OnChanged(nameof(LocalText));
    }
}

public sealed class DevicesViewModel : ViewModelBase, IBackgroundWork
{
    static readonly TimeSpan PollTimeout = TimeSpan.FromSeconds(6);
    static readonly TimeSpan ListTimeout = TimeSpan.FromSeconds(30);
    static readonly TimeSpan PullTimeout = TimeSpan.FromMinutes(5);
    /// <summary>adb connect to an unreachable host can hang ~20 s; killed earlier it reads as "không phản hồi" = unreachable.</summary>
    static readonly TimeSpan WifiTimeout = TimeSpan.FromSeconds(12);

    readonly AppSettings settings;
    readonly string? savePath;
    readonly Action<Action> post;
    readonly HostStatsService? hostStats;
    readonly object monitorGate = new();
    DeviceMonitor? monitor;
    int generation;
    bool disposed;

    string packageId;
    bool adbMissing;
    string adbMessage = "";
    string status = "";
    string progress = "";
    string error = "";
    bool busy;
    DeviceRow? selectedDevice;
    CancellationTokenSource? cts;

    public DevicesViewModel(AppSettings settings, Action<Action> post, string? savePath = null,
        HostStatsService? hostStats = null)
    {
        this.settings = settings;
        this.savePath = savePath;
        this.post = post;
        this.hostStats = hostStats;
        packageId = settings.LastPackageId ?? "";
        Devices = new ObservableCollection<DeviceRow>();
        Sessions = new ObservableCollection<SessionRow>();
        Checks = new ObservableCollection<string>();
        if (hostStats != null) hostStats.StatusChanged += OnHostStatusChanged;
    }

    public ObservableCollection<DeviceRow> Devices { get; }
    public ObservableCollection<SessionRow> Sessions { get; }
    public ObservableCollection<string> Checks { get; }

    public string PackageId { get => packageId; set => Set(ref packageId, value); }
    public bool AdbMissing { get => adbMissing; private set { if (Set(ref adbMissing, value)) OnChanged(nameof(AdbOk)); } }
    public bool AdbOk => !adbMissing;
    public string AdbMessage { get => adbMessage; private set => Set(ref adbMessage, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string Progress { get => progress; private set => Set(ref progress, value); }
    public string Error { get => error; private set { if (Set(ref error, value)) OnChanged(nameof(HasError)); } }
    public bool HasError => error.Length > 0;
    public bool Busy { get => busy; private set { if (Set(ref busy, value)) OnChanged(nameof(CanAct)); } }
    public bool CanAct => !busy;
    public bool NoDevices => Devices.Count == 0;
    public bool HasChecks => Checks.Count > 0;

    public DeviceRow? SelectedDevice
    {
        get => selectedDevice;
        set => Set(ref selectedDevice, value);
    }

    // ---- adb resolution + device monitor -------------------------------------------------------------------------

    string? ResolveAdbPath() => ResolveAdbPath(settings);

    /// <summary>The configured adb (must exist) or the auto-located one; null when none.</summary>
    public static string? ResolveAdbPath(AppSettings settings)
    {
        var configured = string.IsNullOrWhiteSpace(settings.AdbPath) ? null : settings.AdbPath.Trim();
        if (configured != null) return File.Exists(configured) ? configured : null;
        return Adb.Locate();
    }

    Adb? CreateAdb(string? serial, TimeSpan timeout, CancellationToken ct)
    {
        var path = ResolveAdbPath();
        return path == null ? null : new Adb(path, serial) { Timeout = timeout, CancelToken = ct };
    }

    /// <summary>Re-checks adb and (re)starts device polling. Safe to call repeatedly (page attach, "Thử lại").</summary>
    public void Start()
    {
        if (disposed) return;
        StopMonitor();
        var path = ResolveAdbPath();
        if (path == null)
        {
            AdbMissing = true;
            AdbMessage = string.IsNullOrWhiteSpace(settings.AdbPath)
                ? "Không tìm thấy adb. Hãy vào Settings, đặt \"Đường dẫn adb\" (hoặc đặt ANDROID_HOME / thêm platform-tools vào PATH), rồi bấm Thử lại."
                : "Không tìm thấy file adb tại: " + settings.AdbPath + ". Hãy vào Settings sửa \"Đường dẫn adb\", rồi bấm Thử lại.";
            Devices.Clear();
            OnChanged(nameof(NoDevices));
            return;
        }

        AdbMissing = false;
        AdbMessage = "";
        int gen;
        DeviceMonitor m;
        lock (monitorGate)
        {
            gen = ++generation;
            m = new DeviceMonitor(() => new Adb(path, null) { Timeout = PollTimeout }, DeviceMonitor.DefaultInterval);
            monitor = m;
        }
        m.Changed += list => OnDevicesChanged(gen, list);
        m.Start();
    }

    public void Stop() => StopMonitor();

    /// <summary>True while the adb device poller exists (tests).</summary>
    internal bool MonitorRunning { get { lock (monitorGate) return monitor != null; } }

    void StopMonitor()
    {
        DeviceMonitor? m;
        lock (monitorGate)
        {
            generation++;
            m = monitor;
            monitor = null;
        }
        m?.Dispose();
    }

    // Runs on the timer thread: never throw, never touch UI state directly.
    void OnDevicesChanged(int gen, IReadOnlyList<DeviceInfo> list)
    {
        try
        {
            post(() =>
            {
                try
                {
                    if (disposed) return;
                    lock (monitorGate) { if (gen != generation) return; }
                    ApplyDevices(list);
                }
                catch (Exception e) { Error = "Lỗi cập nhật danh sách máy: " + e.Message; }
            });
        }
        catch (Exception) { /* dispatcher shut down */ }
    }

    public void ApplyDevices(IReadOnlyList<DeviceInfo> list)
    {
        var keep = SelectedDevice?.Serial;
        Devices.Clear();
        foreach (var d in list)
            Devices.Add(new DeviceRow(d) { HostStatus = hostStats?.StatusText(d.Serial) ?? "" });
        SelectedDevice = Devices.FirstOrDefault(d => d.Serial == keep)
                         ?? Devices.FirstOrDefault(d => d.Info.State == DeviceState.Device);
        OnChanged(nameof(NoDevices));
    }

    // Raised on a pool thread by the sampler service.
    void OnHostStatusChanged(string serial)
    {
        var service = hostStats;
        if (service == null) return;
        try
        {
            post(() =>
            {
                if (disposed) return;
                var text = service.StatusText(serial);
                foreach (var row in Devices.Where(d => d.Serial == serial))
                    row.HostStatus = text;
            });
        }
        catch (Exception) { /* dispatcher shut down */ }
    }

    // ---- WiFi (adb tcpip / Wireless debugging) --------------------------------------------------------------------

    string pairEndpoint = "";
    string pairCode = "";
    string connectEndpoint = "";
    string wifiDetails = "";

    public string PairEndpoint { get => pairEndpoint; set => Set(ref pairEndpoint, value); }
    /// <summary>Only held in memory for the next "Ghép đôi"; cleared after each attempt, never saved or logged.</summary>
    public string PairCode { get => pairCode; set => Set(ref pairCode, value); }
    public string ConnectEndpoint { get => connectEndpoint; set => Set(ref connectEndpoint, value); }
    /// <summary>Raw adb output of the last WiFi operation (pairing code scrubbed).</summary>
    public string WifiDetails { get => wifiDetails; private set { if (Set(ref wifiDetails, value)) OnChanged(nameof(HasWifiDetails)); } }
    public bool HasWifiDetails => wifiDetails.Length > 0;

    public bool AutoReconnectWifi
    {
        get => settings.AutoReconnectWifi;
        set
        {
            if (settings.AutoReconnectWifi == value) return;
            settings.AutoReconnectWifi = value;
            OnChanged();
            SaveSettings("Không lưu được lựa chọn tự kết nối lại: ");
        }
    }

    public string RememberedWifiText => settings.WifiEndpoints.Count == 0
        ? ""
        : "Máy đã kết nối qua WiFi: " + string.Join(", ", settings.WifiEndpoints);
    public bool HasRememberedWifi => settings.WifiEndpoints.Count > 0;

    void SaveSettings(string errorPrefix)
    {
        try { settings.Save(savePath); }
        catch (Exception e) { Error = errorPrefix + e.Message; }
    }

    void ApplyWifiResult(WifiResult result, bool remember)
    {
        WifiDetails = result.Raw;
        if (!result.Ok)
        {
            Error = result.Message;
            return;
        }
        Status = result.Message;
        if (remember && result.Endpoint != null && settings.RememberWifiEndpoint(result.Endpoint))
        {
            SaveSettings("Không lưu được máy WiFi: ");
            OnChanged(nameof(RememberedWifiText));
            OnChanged(nameof(HasRememberedWifi));
        }
    }

    public async Task SwitchToWifiAsync(DeviceRow row)
    {
        if (Busy) return;
        if (!row.CanSwitchToWifi)
        {
            Error = row.OnTcpipPort ? $"Máy này đã kết nối qua WiFi cổng {AdbWifi.TcpipPort}." : "Máy chưa sẵn sàng (" + row.State + "). " + row.Hint;
            return;
        }
        Status = "";
        var serial = row.Serial;
        // From Wireless debugging: its ip:port changes every time it is turned on, so forget it once 5555 works.
        var oldEndpoint = row.IsWifi ? AdbWifi.EndpointOf(serial) : null;
        await RunAsync($"Đang chuyển {row.Model} sang WiFi cổng {AdbWifi.TcpipPort}...", async ct =>
        {
            var device = CreateAdb(serial, WifiTimeout, ct);
            var server = CreateAdb(null, WifiTimeout, ct);
            if (device == null || server == null) { Start(); return; }
            var result = await Task.Run(() => AdbWifi.SwitchToWifi(device, server, t => ct.WaitHandle.WaitOne(t), ct));
            if (result.Ok && row.IsWifi)
                result = result with
                {
                    Message = $"Đã chuyển sang cổng cố định ({result.Endpoint}). PerfKit sẽ tự kết nối lại địa chỉ này; " +
                              "điện thoại khởi động lại thì bật lại Gỡ lỗi không dây rồi bấm \"Chuyển sang WiFi\" lần nữa.",
                };
            ApplyWifiResult(result, remember: true);
            if (result.Ok && oldEndpoint != null && oldEndpoint != result.Endpoint && settings.WifiEndpoints.Remove(oldEndpoint))
            {
                SaveSettings("Không lưu được danh sách máy WiFi: ");
                OnChanged(nameof(RememberedWifiText));
                OnChanged(nameof(HasRememberedWifi));
            }
        });
    }

    public async Task PairAsync()
    {
        if (Busy) return;
        var code = PairCode.Trim();
        if (!AdbWifi.TryNormalizeEndpoint(PairEndpoint, null, out var endpoint))
        {
            Error = "IP:port ghép đôi không hợp lệ. Nhập đúng dòng hiện trong \"Ghép đôi thiết bị bằng mã ghép nối\", ví dụ 192.168.1.23:37123.";
            return;
        }
        if (!AdbWifi.IsPairingCode(code))
        {
            Error = "Mã ghép đôi phải là 6 chữ số hiện trên điện thoại.";
            return;
        }
        PairCode = ""; // never kept past one attempt
        Status = "";
        await RunAsync($"Đang ghép đôi với {endpoint}...", async ct =>
        {
            var server = CreateAdb(null, WifiTimeout, ct);
            if (server == null) { Start(); return; }
            var result = await Task.Run(() => AdbWifi.Pair(server, endpoint, code));
            ApplyWifiResult(result, remember: false);
            if (result.Ok && ConnectEndpoint.Trim().Length == 0)
                ConnectEndpoint = endpoint[..(endpoint.LastIndexOf(':') + 1)]; // same IP, the connect port differs
        });
    }

    public async Task ConnectAsync()
    {
        if (Busy) return;
        if (!AdbWifi.TryNormalizeEndpoint(ConnectEndpoint, AdbWifi.TcpipPort, out var endpoint))
        {
            Error = "IP:port kết nối không hợp lệ, ví dụ 192.168.1.23:5555 hoặc dòng \"IP address & Port\" trong Wireless debugging.";
            return;
        }
        Status = "";
        await RunAsync($"Đang kết nối {endpoint}...", async ct =>
        {
            var server = CreateAdb(null, WifiTimeout, ct);
            if (server == null) { Start(); return; }
            var result = await Task.Run(() => AdbWifi.Connect(server, endpoint));
            ApplyWifiResult(result, remember: true);
        });
    }

    /// <summary>"Ngắt": adb disconnect, and forget the endpoint so it is not auto-reconnected at the next start.</summary>
    public async Task DisconnectAsync(DeviceRow row)
    {
        if (Busy || !row.IsWifi) return;
        Status = "";
        var endpoint = AdbWifi.EndpointOf(row.Serial) ?? row.Serial;
        await RunAsync($"Đang ngắt {endpoint}...", async ct =>
        {
            var server = CreateAdb(null, WifiTimeout, ct);
            if (server == null) { Start(); return; }
            var result = await Task.Run(() => AdbWifi.Disconnect(server, endpoint));
            ApplyWifiResult(result, remember: false);
            if (result.Ok && settings.WifiEndpoints.Remove(endpoint))
            {
                SaveSettings("Không lưu được danh sách máy WiFi: ");
                OnChanged(nameof(RememberedWifiText));
                OnChanged(nameof(HasRememberedWifi));
            }
        });
    }

    /// <summary>
    /// "Kết nối lại": adb connect every remembered endpoint now (not only at app start), and say for each failure what to do
    /// (rebooted, Wireless debugging off, IP changed). Endpoints stay remembered: the phone may just be away.
    /// </summary>
    public async Task ReconnectRememberedNowAsync()
    {
        if (Busy || settings.WifiEndpoints.Count == 0) return;
        Status = "";
        var endpoints = settings.WifiEndpoints.ToList();
        await RunAsync($"Đang kết nối lại {endpoints.Count} máy WiFi...", async ct =>
        {
            var server = CreateAdb(null, WifiTimeout, ct);
            if (server == null) { Start(); return; }
            var ok = new List<string>();
            var failed = new List<string>();
            var raw = new List<string>();
            foreach (var e in endpoints)
            {
                ct.ThrowIfCancellationRequested();
                if (!AdbWifi.TryNormalizeEndpoint(e, AdbWifi.TcpipPort, out var endpoint)) continue;
                var r = await Task.Run(() => AdbWifi.Connect(server, endpoint), ct);
                raw.Add(endpoint + ": " + r.Raw);
                if (r.Ok) ok.Add(endpoint);
                else failed.Add(AdbWifi.ReconnectHint(endpoint, r.Failure));
            }
            WifiDetails = string.Join("\n", raw);
            Status = ok.Count > 0 ? "Đã kết nối lại: " + string.Join(", ", ok) + "." : "";
            Error = string.Join("\n", failed);
        });
    }

    /// <summary>
    /// App start: background "adb connect" for every remembered endpoint (short timeout, silent on failure). The device
    /// monitors pick the connected ones up on their next poll.
    /// </summary>
    public static Task ReconnectRememberedAsync(AppSettings settings, CancellationToken ct)
    {
        if (!settings.AutoReconnectWifi || settings.WifiEndpoints.Count == 0) return Task.CompletedTask;
        var endpoints = settings.WifiEndpoints.ToList();
        var path = ResolveAdbPath(settings);
        if (path == null) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                var server = new Adb(path, null) { Timeout = TimeSpan.FromSeconds(5), CancelToken = ct };
                AdbWifi.ReconnectAll(server, endpoints, ct);
            }
            catch (Exception) { /* silent */ }
        });
    }

    // ---- list / pull ----------------------------------------------------------------------------------------------

    bool TryPrepare(out string package, out string serial)
    {
        package = PackageId.Trim();
        serial = "";
        Error = "";
        if (package.Length == 0) { Error = "Hãy nhập package ID của game (ví dụ com.bravestars.threadscrew)."; return false; }
        if (SelectedDevice == null) { Error = "Chưa có máy nào được chọn. Cắm máy Android và bật USB debugging, hoặc kết nối qua WiFi."; return false; }
        if (SelectedDevice.Info.State != DeviceState.Device)
        {
            Error = "Máy chưa sẵn sàng (" + SelectedDevice.State + "). " + SelectedDevice.Hint;
            return false;
        }
        serial = SelectedDevice.Serial;
        RememberPackage(package);
        return true;
    }

    void RememberPackage(string package)
    {
        if (settings.LastPackageId == package) return;
        try
        {
            settings.LastPackageId = package;
            settings.Save(savePath);
        }
        catch (Exception e) { Error = "Không lưu được package ID: " + e.Message; }
    }

    public void Cancel()
    {
        var source = cts;
        if (source == null) return;
        Progress = "Đang huỷ...";
        try { source.Cancel(); } catch (ObjectDisposedException) { }
    }

    public async Task ListAsync()
    {
        if (Busy || !TryPrepare(out var package, out var serial)) return;
        CancelDelete();
        var dir = settings.EffectivePerfDataDir;
        await RunAsync("Đang liệt kê session trên máy...", async ct =>
        {
            var adb = CreateAdb(serial, ListTimeout, ct);
            if (adb == null) { Start(); return; }
            var rows = await Task.Run(() => PullWorkflow.ListWithLocal(adb, package, ArtifactSchema.DefaultRootFolder, dir));
            Sessions.Clear();
            foreach (var r in rows) Sessions.Add(new SessionRow(r.RelativePath, r.IsLocal));
            Status = rows.Count == 0
                ? "Không có session nào trên máy (app đã đo lần nào chưa?)."
                : $"{rows.Count} session trên máy, {rows.Count(r => !r.IsLocal)} chưa có trên PC.";
        });
    }

    public Task PullSelectedAsync() => PullAsync(Sessions.Where(s => s.IsSelected && !s.IsLocal).ToList());

    public Task PullAllNewAsync() => PullAsync(Sessions.Where(s => !s.IsLocal).ToList());

    // ---- delete on device (only sessions already on the PC) -------------------------------------------------------

    List<SessionRow> pendingDelete = new();

    public bool HasPendingDelete => pendingDelete.Count > 0;
    public string PendingDeleteText => pendingDelete.Count == 0 ? "" :
        $"Xoá {pendingDelete.Count} session trên máy? Bản trên PC giữ nguyên; trên máy xoá rồi không lấy lại được. " +
        "Session nào có file chưa khớp với PC (ví dụ đang đo dở) sẽ được giữ lại.";

    public void AskDeleteSelected() => AskDelete(Sessions.Where(s => s.IsSelected).ToList(), "Chọn session đã có trên PC (cột \"đã có\") để xoá trên máy.");

    public void AskDeleteAllPulled() => AskDelete(Sessions.ToList(), "Không có session nào trên máy đã có trên PC.");

    void AskDelete(List<SessionRow> rows, string emptyText)
    {
        if (Busy) return;
        Error = "";
        var pulled = rows.Where(r => r.IsLocal).ToList();
        SetPendingDelete(pulled);
        var notPulled = rows.Count(r => !r.IsLocal);
        Status = pulled.Count == 0 ? emptyText
            : notPulled > 0 ? $"Bỏ qua {notPulled} session chưa có trên PC." : "";
    }

    public void CancelDelete() => SetPendingDelete(new List<SessionRow>());

    void SetPendingDelete(List<SessionRow> rows)
    {
        pendingDelete = rows;
        OnChanged(nameof(HasPendingDelete));
        OnChanged(nameof(PendingDeleteText));
    }

    public async Task ConfirmDeleteAsync()
    {
        var rows = pendingDelete;
        SetPendingDelete(new List<SessionRow>());
        if (Busy || rows.Count == 0 || !TryPrepare(out var package, out var serial)) return;
        var dir = settings.EffectivePerfDataDir;
        Checks.Clear();
        OnChanged(nameof(HasChecks));

        await RunAsync($"Đang xoá {rows.Count} session trên máy...", async ct =>
        {
            var adb = CreateAdb(serial, ListTimeout, ct);
            if (adb == null) { Start(); return; }
            var log = new UiProgress(this);
            var result = await Task.Run(() => RemoteCleanup.DeletePulled(adb, package, ArtifactSchema.DefaultRootFolder, dir,
                rows.Select(r => r.RelativePath).ToList(), log, ct));
            foreach (var row in rows.Where(r => result.Deleted.Contains(r.RelativePath)))
                Sessions.Remove(row);
            foreach (var refusal in result.Refused)
                Checks.Add($"Giữ lại {refusal.Session}: {refusal.Reason}");
            OnChanged(nameof(HasChecks));
            Status = $"Đã xoá {result.Deleted.Count} session trên máy" +
                     (result.Refused.Count > 0 ? $", giữ lại {result.Refused.Count} (xem lý do bên dưới)." : ".");
        });
    }

    // One busy span covers pull, validation and the export queue so nothing can overlap in the gaps.
    async Task PullAsync(List<SessionRow> rows)
    {
        if (Busy) return;
        if (rows.Count == 0) { Error = ""; Status = "Không có session nào để pull (chọn session chưa có trên PC)."; return; }
        if (!TryPrepare(out var package, out var serial)) return;
        var dir = settings.EffectivePerfDataDir;
        var only = rows.Select(r => r.RelativePath).ToList();
        Checks.Clear();
        OnChanged(nameof(HasChecks));

        await RunAsync($"Đang pull {rows.Count} session...", async ct =>
        {
            var adb = CreateAdb(serial, PullTimeout, ct);
            if (adb == null) { Start(); return; }
            var log = new UiProgress(this);
            var service = hostStats;
            var outcome = await Task.Run(() =>
            {
                // host_stats.csv comes from the rolling log of this phone (same key as its sampler: ro.serialno).
                var target = service == null
                    ? null
                    : new HostStatsTarget(service.Log, service.DeviceKey(serial) ?? HostStatsProbe.ResolveDeviceKey(adb));
                return PullWorkflow.PullAndValidate(adb, package, ArtifactSchema.DefaultRootFolder, dir, only, log, ct,
                    hostStats: target);
            });
            foreach (var c in outcome.Checks)
                Checks.Add($"{Path.GetRelativePath(dir, c.Directory).Replace('\\', '/')}: {c.Summary}");
            OnChanged(nameof(HasChecks));
            foreach (var r in rows)
                if (outcome.Pull.Added.Any(a => PathsEqual(a, PullWorkflow.LocalPath(dir, r.RelativePath))))
                {
                    r.MarkLocal();
                    var c = outcome.Checks.FirstOrDefault(x => PathsEqual(x.Directory, PullWorkflow.LocalPath(dir, r.RelativePath)));
                    if (c != null) r.Check = c.Summary;
                }
            Status = $"Đã pull {outcome.Pull.Added.Count} session vào {dir}" +
                     (outcome.Pull.Skipped.Count > 0 ? $" ({outcome.Pull.Skipped.Count} bỏ qua vì đã có)" : "") + ".";

            if (settings.AutoExportSnapshots && outcome.Pull.Added.Count > 0)
                await ExportAsync(outcome.Pull.Added, log, ct);
        });
    }

    static bool PathsEqual(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    // Runs inside RunAsync, so any exception ends up in the inline Error.
    async Task ExportAsync(IReadOnlyList<string> sessionDirs, IProgress<string> log, CancellationToken ct)
    {
        // File scans / probing run off the UI thread; failures surface through RunAsync's catch.
        var (snaps, unity, reader) = await Task.Run(() =>
        {
            var found = PullWorkflow.FindStaleSnapshots(sessionDirs);
            if (found.Count == 0) return (found, (string?)null, (string?)null);
            var (u, r) = SessionsWorkflow.ResolveExport(settings, SettingsViewModel.PinnedUnityVersion);
            return (found, u, r);
        });
        if (snaps.Count == 0) return;
        if (unity == null || reader == null)
        {
            Status += $" Có {snaps.Count} snapshot chưa xuất nhưng không tìm thấy Unity {SettingsViewModel.PinnedUnityVersion}; bỏ qua xuất tự động (xem Settings).";
            return;
        }

        Progress = $"Đang xuất {snaps.Count} snapshot memory...";
        var summary = await PullWorkflow.ExportStaleAsync(snaps, unity, reader, SnapshotExportRunner.ExportAsync, log, ct);
        Status += $" Đã xuất {summary.Exported} snapshot.";
        if (summary.Failures.Count > 0)
            Error = "Xuất snapshot lỗi: " + string.Join("; ", summary.Failures);
    }

    /// <summary>Runs an operation with busy state, cancel and an inline Vietnamese error. Busy stays true until the work has really finished. Never throws.</summary>
    async Task RunAsync(string startText, Func<CancellationToken, Task> body)
    {
        Busy = true;
        Error = "";
        Progress = startText;
        var source = new CancellationTokenSource();
        cts = source;
        try
        {
            await body(source.Token);
        }
        catch (OperationCanceledException)
        {
            Status = "Đã huỷ.";
        }
        catch (CliException e)
        {
            Error = e.Message;
        }
        catch (Exception e)
        {
            Error = "Lỗi: " + e.Message;
        }
        finally
        {
            Progress = "";
            cts = null;
            source.Dispose();
            Busy = false;
        }
    }

    sealed class UiProgress : IProgress<string>
    {
        readonly DevicesViewModel vm;
        public UiProgress(DevicesViewModel vm) => this.vm = vm;

        public void Report(string value)
        {
            try { vm.post(() => { if (!vm.disposed && vm.Busy) vm.Progress = value; }); }
            catch (Exception) { }
        }
    }

    public void Dispose()
    {
        disposed = true;
        if (hostStats != null) hostStats.StatusChanged -= OnHostStatusChanged;
        Cancel();
        StopMonitor();
    }
}

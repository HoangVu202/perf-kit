using System.Collections.ObjectModel;
using PerfKit.Cli;
using PerfKit.Cli.Agent;
using PerfKit.Cli.AssetConfig;
using PerfKit.Cli.Device;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;
using PerfKit.Shared;

namespace PerfKit.App.ViewModels;

/// <summary>Shared hand-off of the "current session" from the Sessions page to the Memory page.</summary>
public sealed class CurrentSession
{
    public string? Dir { get; private set; }
    public event Action? Changed;

    public void Set(string? dir)
    {
        if (string.Equals(Dir, dir, StringComparison.OrdinalIgnoreCase)) return;
        Dir = dir;
        Changed?.Invoke();
    }
}

public sealed record DuplicateRow(string Type, string DisplayName, int Count, string Each, string Wasted);

public sealed record FindingRow(string Kind, string Type, string DisplayName, string Size, string Paths, string Detail, string Flags);

public sealed record SuspectRow(string Type, string DisplayName, string Kind, string Counts, string Sizes);

public sealed class MemoryViewModel : ViewModelBase, IBackgroundWork
{
    const int FilterDebounceMs = 250;

    readonly AppSettings settings;
    readonly CurrentSession current;
    readonly Action<AnalysisKind, string, string?>? askClaude;
    readonly Action<Action> post;
    readonly Func<string, IReadOnlyList<SnapshotEntry>> listSnapshots;
    readonly Func<string, MemorySnapshotExport> load;
    readonly Func<string, AssetIndex> buildIndex;
    readonly Func<PullWorkflow.Exporter> exporter;

    string? sessionDir;
    string? loadedDir;
    bool pendingReload;
    IReadOnlyList<SnapshotEntry> snapshots = Array.Empty<SnapshotEntry>();
    readonly Dictionary<string, MemorySnapshotExport> exports = new(StringComparer.OrdinalIgnoreCase);
    SnapshotEntry? selectedSnapshot;
    LeakData? leakData;
    int usableExports;

    AssetIndex? index;
    string? indexRepo;
    string? appliedRepo;

    IReadOnlyList<MemoryRow> allRows = Array.Empty<MemoryRow>();
    CancellationTokenSource? cts;
    CancellationTokenSource? filterCts;
    int snapshotGeneration;
    int filterGeneration;
    bool disposed;
    bool attached;

    string status = "";
    string progress = "";
    string error = "";
    bool busy;
    string sessionText = "Chưa chọn session. Chọn một session ở trang Sessions hoặc bấm \"Chọn session…\".";
    string warningsText = "";
    string nativeText = "", managedText = "", graphicsText = "", untrackedText = "", allocatedText = "", residentText = "";
    bool showExport;
    string exportText = "";
    string selectedType = MemoryPageData.AllTypes;
    string nameFilter = "";
    IReadOnlyList<string> types = new[] { MemoryPageData.AllTypes };
    IReadOnlyList<MemoryRow> rows = Array.Empty<MemoryRow>();
    string rowsSummary = "";
    string findingsMessage = "";
    string leakMessage = "";

    public MemoryViewModel(AppSettings settings, CurrentSession current, Action<Action> post,
        Func<string, IReadOnlyList<SnapshotEntry>>? listSnapshots = null, Func<string, MemorySnapshotExport>? load = null,
        Func<string, AssetIndex>? buildIndex = null, Func<PullWorkflow.Exporter>? exporter = null,
        Action<AnalysisKind, string, string?>? askClaude = null)
    {
        this.settings = settings;
        this.current = current;
        this.askClaude = askClaude;
        this.post = post;
        this.listSnapshots = listSnapshots ?? MemoryPageData.ListSnapshots;
        this.load = load ?? (snap => MemorySnapshotFile.Load(MemorySnapshotFile.JsonPathFor(snap)));
        this.buildIndex = buildIndex ?? AssetIndex.Build;
        this.exporter = exporter ?? (() => SessionsWorkflow.GatedExporter);
        current.Changed += OnCurrentChanged;
        Snapshots = new ObservableCollection<SnapshotEntry>();
        Duplicates = new ObservableCollection<DuplicateRow>();
        Findings = new ObservableCollection<FindingRow>();
        Changes = new ObservableCollection<DeltaRow>();
        Suspects = new ObservableCollection<SuspectRow>();
    }

    public ObservableCollection<SnapshotEntry> Snapshots { get; }
    public ObservableCollection<DuplicateRow> Duplicates { get; }
    public ObservableCollection<FindingRow> Findings { get; }
    public ObservableCollection<DeltaRow> Changes { get; }
    public ObservableCollection<SuspectRow> Suspects { get; }

    public string Status { get => status; private set => Set(ref status, value); }
    public string Progress { get => progress; private set => Set(ref progress, value); }
    public string Error { get => error; private set { if (Set(ref error, value)) OnChanged(nameof(HasError)); } }
    public bool HasError => error.Length > 0;
    public bool Busy { get => busy; private set { if (Set(ref busy, value)) OnChanged(nameof(CanAct)); } }
    public bool CanAct => !busy;
    public string SessionText { get => sessionText; private set => Set(ref sessionText, value); }
    public string WarningsText { get => warningsText; private set { if (Set(ref warningsText, value)) OnChanged(nameof(HasWarnings)); } }
    public bool HasWarnings => warningsText.Length > 0;
    public string NativeText { get => nativeText; private set => Set(ref nativeText, value); }
    public string ManagedText { get => managedText; private set => Set(ref managedText, value); }
    public string GraphicsText { get => graphicsText; private set => Set(ref graphicsText, value); }
    public string UntrackedText { get => untrackedText; private set => Set(ref untrackedText, value); }
    public string AllocatedText { get => allocatedText; private set => Set(ref allocatedText, value); }
    public string ResidentText { get => residentText; private set => Set(ref residentText, value); }
    public string ResidentLabel => MemoryPageData.ResidentLabel;
    public string AllocatedLabel => MemoryPageData.AllocatedLabel;
    public string AllocatedNote => MemoryPageData.AllocatedNote;
    public bool ShowExport { get => showExport; private set => Set(ref showExport, value); }
    public string ExportText { get => exportText; private set => Set(ref exportText, value); }
    public IReadOnlyList<string> Types { get => types; private set => Set(ref types, value); }
    public IReadOnlyList<MemoryRow> Rows { get => rows; private set => Set(ref rows, value); }
    public string RowsSummary { get => rowsSummary; private set => Set(ref rowsSummary, value); }
    public string FindingsMessage { get => findingsMessage; private set { if (Set(ref findingsMessage, value)) OnChanged(nameof(HasFindingsMessage)); } }
    public bool HasFindingsMessage => findingsMessage.Length > 0;
    public string LeakMessage { get => leakMessage; private set { if (Set(ref leakMessage, value)) { OnChanged(nameof(HasLeakMessage)); OnChanged(nameof(HasLeakData)); } } }
    public bool HasLeakMessage => leakMessage.Length > 0;
    public bool HasLeakData => leakMessage.Length == 0;
    public string? SessionDir => sessionDir;

    public string SelectedType
    {
        get => selectedType;
        set { if (Set(ref selectedType, value ?? MemoryPageData.AllTypes)) ScheduleFilter(0); }
    }

    public string NameFilter
    {
        get => nameFilter;
        set { if (Set(ref nameFilter, value ?? "")) ScheduleFilter(FilterDebounceMs); }
    }

    public SnapshotEntry? SelectedSnapshot
    {
        get => selectedSnapshot;
        set
        {
            if (value == null || ReferenceEquals(value, selectedSnapshot) || selectedSnapshot != null && value.SnapPath == selectedSnapshot.SnapPath) return;
            selectedSnapshot = value;
            OnChanged();
            _ = ApplySelectedAsync();
        }
    }

    // ---- session selection -----------------------------------------------------------------------------------------

    void OnCurrentChanged()
    {
        pendingReload = true;
        if (attached && !Busy && !disposed) _ = OnShownAsync();
    }

    public void OnAttached() => attached = true;

    public void OnHidden() => attached = false;

    /// <summary>Called when the page comes on screen: loads the shared current session (or re-checks the repo mapping).</summary>
    public async Task OnShownAsync()
    {
        if (disposed || Busy) return;
        if (pendingReload || loadedDir == null && current.Dir != null)
        {
            pendingReload = false;
            if (current.Dir != null && !string.Equals(current.Dir, loadedDir, StringComparison.OrdinalIgnoreCase))
            {
                await LoadSessionAsync(current.Dir);
                return;
            }
        }
        if (selectedSnapshot != null && !selectedSnapshot.Stale && RepoPath() != appliedRepo)
            await ApplySelectedAsync();
    }

    /// <summary>Used by the page's own "Chọn session…" button.</summary>
    public async Task PickSessionAsync(string dir)
    {
        if (Busy) return;
        if (!File.Exists(Path.Combine(dir, Bravestars.Perf.ArtifactSchema.MetaFile)))
        {
            Error = "Thư mục này không phải session (thiếu meta.json).";
            return;
        }
        pendingReload = false;
        current.Set(dir);
        pendingReload = false;
        await LoadSessionAsync(dir);
    }

    public void ReportError(string message) => Error = message;

    public void AskClaude()
    {
        if (sessionDir == null) { Error = "Chưa chọn session. Chọn một session ở trang Sessions hoặc bấm \"Chọn session…\"."; return; }
        Error = "";
        askClaude?.Invoke(AnalysisKind.Memory, sessionDir, null);
    }

    async Task LoadSessionAsync(string dir)
    {
        if (Busy) return;
        await RunAsync("Đang đọc snapshot...", async ct =>
        {
            var list = await Task.Run(() => listSnapshots(dir), ct);
            var loaded = new Dictionary<string, MemorySnapshotExport>(StringComparer.OrdinalIgnoreCase);
            var failures = new List<string>();
            await Task.Run(() =>
            {
                foreach (var s in list.Where(s => !s.Stale))
                {
                    ct.ThrowIfCancellationRequested();
                    try { loaded[s.SnapPath] = load(s.SnapPath); }
                    catch (Exception e) when (e is CliException or IOException or UnauthorizedAccessException)
                    {
                        failures.Add($"{s.Name}: {e.Message}");
                    }
                }
            }, ct);
            ct.ThrowIfCancellationRequested();

            sessionDir = dir;
            loadedDir = dir;
            snapshots = list;
            exports.Clear();
            foreach (var kv in loaded) exports[kv.Key] = kv.Value;
            Snapshots.Clear();
            foreach (var s in list) Snapshots.Add(s);
            var ordered = list.Where(s => exports.ContainsKey(s.SnapPath)).Select(s => exports[s.SnapPath]).ToList();
            usableExports = ordered.Count;
            leakData = await Task.Run(() => MemoryPageData.Leaks(ordered), ct);
            ShowLeaks();

            SessionText = "Session: " + dir;
            var pick = list.LastOrDefault(s => exports.ContainsKey(s.SnapPath)) ?? list.LastOrDefault();
            selectedSnapshot = pick;
            OnChanged(nameof(SelectedSnapshot));
            if (failures.Count > 0) Error = "Không đọc được: " + string.Join("; ", failures);
            await ApplySelectedCoreAsync(ct);
        });
    }

    // ---- snapshot display ------------------------------------------------------------------------------------------

    Task ApplySelectedAsync() => Busy ? Task.CompletedTask : RunAsync("Đang phân tích snapshot...", ApplySelectedCoreAsync);

    string? RepoPath() => GameRepos.RepoForSession(sessionDir, settings.GameRepos);

    async Task ApplySelectedCoreAsync(CancellationToken ct)
    {
        CancelFilter();
        var gen = ++snapshotGeneration;
        var snap = selectedSnapshot;
        if (snap == null)
        {
            ClearSnapshotView();
            ShowExport = false;
            Status = sessionDir == null ? "" : "Session này không có file .snap nào.";
            return;
        }
        if (!exports.TryGetValue(snap.SnapPath, out var export))
        {
            ClearSnapshotView();
            var missing = snapshots.Count(s => !exports.ContainsKey(s.SnapPath));
            ExportText = snap.Stale
                ? $"Snapshot {snap.Name} chưa được xuất (thiếu hoặc cũ hơn file .snap). Có {missing} snapshot cần xuất."
                : $"Không đọc được bản xuất của {snap.Name}. Xuất lại để thử lần nữa.";
            ShowExport = true;
            Status = "";
            return;
        }
        ShowExport = snapshots.Any(s => s.Stale);
        if (ShowExport)
            ExportText = $"Có {snapshots.Count(s => s.Stale)} snapshot chưa được xuất trong session này (không hiện trong Leak).";

        var gameId = sessionDir == null ? null : MemoryPageData.GameIdOf(sessionDir);
        var repo = GameRepos.RepoForSession(sessionDir, settings.GameRepos);
        var (rowsAll, dupes, findings, indexNote) = await Task.Run(() =>
        {
            var rowsAll = MemoryPageData.Rows(export);
            var summary = MemoryAnalysis.Summarize(export);
            AssetIndex? idx = null;
            string? note = null;
            if (repo == null) note = $"Chưa gán repo cho game {gameId ?? "?"} — vào Settings";
            else if (!Directory.Exists(repo)) note = $"Repo của game {gameId} không tồn tại: {repo} — kiểm tra trong Settings";
            else
            {
                if (index == null || !string.Equals(indexRepo, repo, StringComparison.OrdinalIgnoreCase))
                {
                    index = buildIndex(repo);
                    indexRepo = repo;
                }
                idx = index;
            }
            ct.ThrowIfCancellationRequested();
            var f = note == null ? AssetFindings.Build(export, summary, idx) : Array.Empty<AssetFinding>();
            return (rowsAll, summary.Duplicates, f, note);
        }, ct);
        ct.ThrowIfCancellationRequested();
        if (gen != snapshotGeneration) return;

        CancelFilter();
        appliedRepo = repo;
        allRows = rowsAll;
        var t = export.totals ?? new MemoryTotals();
        ResidentText = MemoryPageData.BytesOrUnknown(t.residentBytes);
        AllocatedText = MemoryPageData.BytesOrUnknown(t.totalCommittedBytes);
        NativeText = MemoryPageData.GroupText(t.nativeBytes, t.nativeResidentBytes);
        ManagedText = MemoryPageData.GroupText(t.managedBytes, t.managedResidentBytes);
        GraphicsText = MemoryPageData.GroupText(t.graphicsBytes, t.graphicsResidentBytes);
        UntrackedText = MemoryPageData.GroupText(t.untrackedBytes, t.untrackedResidentBytes);
        WarningsText = export.warnings is { Count: > 0 } w ? string.Join(Environment.NewLine, w) : "";

        Types = new[] { MemoryPageData.AllTypes }.Concat(MemoryPageData.Types(rowsAll)).ToList();
        selectedType = MemoryPageData.AllTypes;
        OnChanged(nameof(SelectedType));
        nameFilter = "";
        OnChanged(nameof(NameFilter));
        Rows = rowsAll;
        RowsSummary = $"{rowsAll.Count:N0} object";

        Duplicates.Clear();
        foreach (var d in dupes)
            Duplicates.Add(new DuplicateRow(d.Type, PerfKitObjects.IsOwn(d.Name) ? d.Name + " " + PerfKitObjects.Tag : d.Name, d.Count,
                MemoryPageData.Mb(d.BytesEach), MemoryPageData.Mb(d.WastedBytes)));
        Findings.Clear();
        foreach (var f in findings) Findings.Add(ToRow(f));
        FindingsMessage = indexNote ?? (findings.Count == 0 ? "Không có lỗi cấu hình nào." : "");
        Status = $"{snap.Name}: {rowsAll.Count:N0} object, {dupes.Count} nhóm trùng.";
    }

    void ClearSnapshotView()
    {
        allRows = Array.Empty<MemoryRow>();
        Rows = allRows;
        RowsSummary = "";
        Types = new[] { MemoryPageData.AllTypes };
        NativeText = ManagedText = GraphicsText = UntrackedText = AllocatedText = ResidentText = "";
        WarningsText = "";
        Duplicates.Clear();
        Findings.Clear();
        FindingsMessage = "";
    }

    static string KindText(FindingKind k) => k switch
    {
        FindingKind.ReadWriteEnabled => "Read/Write bật",
        FindingKind.Uncompressed => "Không nén",
        FindingKind.MipmapsOnUi => "Mipmap trên UI",
        FindingKind.AudioDecompressOnLoad => "Audio giải nén khi load",
        FindingKind.LargeFontAtlas => "Atlas font lớn",
        FindingKind.Duplicate => "Trùng",
        FindingKind.Oversized => "Quá lớn",
        _ => k.ToString(),
    };

    static FindingRow ToRow(AssetFinding f)
    {
        var flags = new List<string>();
        if (f.ThirdParty) flags.Add("bên thứ ba");
        if (!f.Certain) flags.Add("chưa chắc chắn");
        if (PerfKitObjects.IsOwn(f.ObjectName)) flags.Add(PerfKitObjects.Tag);
        return new FindingRow(KindText(f.Kind), f.Type, f.ObjectName, MemoryPageData.Mb(f.Bytes),
            f.Paths.Count == 0 ? "(không tìm thấy trong repo)" : string.Join("; ", f.Paths), f.Detail, string.Join(", ", flags));
    }

    void ShowLeaks()
    {
        Changes.Clear();
        Suspects.Clear();
        if (leakData == null)
        {
            LeakMessage = "Cần ≥ 2 snapshot đã xuất";
            return;
        }
        foreach (var c in leakData.Changes) Changes.Add(c);
        foreach (var s in leakData.Suspects)
            Suspects.Add(new SuspectRow(s.Type, PerfKitObjects.IsOwn(s.Name) ? s.Name + " " + PerfKitObjects.Tag : s.Name,
                s.Kind == LeakKind.Monotonic ? "Tăng liên tục" : "Tăng giữa 2 snapshot",
                string.Join(" → ", s.Counts), string.Join(" → ", s.Bytes.Select(MemoryPageData.Mb))));
        LeakMessage = "";
    }

    public string LeakSummary => leakData == null ? "" :
        $"Đổi giữa snapshot đầu và cuối ({usableExports} snapshot): {leakData.ChangeTotal:N0} thay đổi" +
        (leakData.ChangeTotal > leakData.Changes.Count ? $", hiện {leakData.Changes.Count} lớn nhất" : "") +
        $"; {leakData.Suspects.Count:N0} nghi leak.";

    // ---- filtering (debounced, off the UI thread) -----------------------------------------------------------------

    void CancelFilter()
    {
        filterGeneration++;
        var old = filterCts;
        filterCts = null;
        try { old?.Cancel(); } catch (ObjectDisposedException) { }
        old?.Dispose();
    }

    void ScheduleFilter(int delayMs)
    {
        CancelFilter();
        if (disposed) return;
        var source = new CancellationTokenSource();
        filterCts = source;
        var gen = ++filterGeneration;
        var type = selectedType;
        var name = nameFilter;
        var all = allRows;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delayMs > 0) await Task.Delay(delayMs, source.Token);
                var result = MemoryPageData.Filter(all, type, name, source.Token);
                post(() =>
                {
                    if (disposed || gen != filterGeneration) return;
                    Rows = result;
                    RowsSummary = result.Count == all.Count ? $"{all.Count:N0} object" : $"{result.Count:N0} / {all.Count:N0} object";
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                post(() => Error = "Lỗi khi lọc: " + e.Message);
            }
        });
    }

    // ---- export ------------------------------------------------------------------------------------------------------

    public async Task ExportAsync()
    {
        if (Busy || sessionDir == null) return;
        var dir = sessionDir;
        await RunAsync("Đang chuẩn bị export snapshot...", async ct =>
        {
            var stale = await Task.Run(() => PullWorkflow.FindStaleSnapshots(new[] { dir }), ct);
            var all = snapshots.Where(s => !exports.ContainsKey(s.SnapPath)).Select(s => s.SnapPath).Union(stale, StringComparer.OrdinalIgnoreCase).ToList();
            if (all.Count == 0) { Status = "Không có snapshot nào cần xuất."; return; }
            var (unity, reader) = await Task.Run(() =>
            {
            return SessionsWorkflow.ResolveExport(settings, SettingsViewModel.PinnedUnityVersion);
            }, ct);
            if (unity == null || reader == null)
            {
                Error = $"Không tìm thấy Unity {SettingsViewModel.PinnedUnityVersion} để xuất snapshot. Vào Settings đặt đường dẫn Unity.";
                return;
            }
            Progress = $"Đang xuất {all.Count} snapshot memory...";
            var summary = await PullWorkflow.ExportStaleAsync(all, unity, reader, exporter(), new UiProgress(this), ct);
            var note = $"Đã xuất {summary.Exported} snapshot.";
            if (summary.Failures.Count > 0) note += " Lỗi: " + string.Join("; ", summary.Failures) + ".";
            Status = note;
            if (summary.Failures.Count > 0) Error = note;
            loadedDir = null;
        });
        if (loadedDir == null && !disposed) await LoadSessionAsync(dir);
    }

    // ---- plumbing ----------------------------------------------------------------------------------------------------

    public void Cancel()
    {
        var source = cts;
        if (source == null) return;
        Progress = "Đang huỷ...";
        try { source.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Runs an operation with busy state, cancel and an inline Vietnamese error. Busy stays true until the work finished. Never throws.</summary>
    async Task RunAsync(string startText, Func<CancellationToken, Task> body)
    {
        Busy = true;
        Error = "";
        Progress = startText;
        var source = new CancellationTokenSource();
        cts = source;
        try { await body(source.Token); }
        catch (OperationCanceledException) { Status = "Đã huỷ."; }
        catch (CliException e) { Error = e.Message; }
        catch (Exception e) { Error = "Lỗi: " + e.Message; }
        finally
        {
            Progress = "";
            cts = null;
            source.Dispose();
            Busy = false;
            OnChanged(nameof(LeakSummary));
            if (attached && pendingReload && !disposed) post(() => { if (attached && !disposed && !Busy) _ = OnShownAsync(); });
        }
    }

    sealed class UiProgress : IProgress<string>
    {
        readonly MemoryViewModel vm;
        public UiProgress(MemoryViewModel vm) => this.vm = vm;

        public void Report(string value)
        {
            try { vm.post(() => { if (!vm.disposed && vm.Busy) vm.Progress = value; }); }
            catch (Exception) { }
        }
    }

    public void Dispose()
    {
        disposed = true;
        current.Changed -= OnCurrentChanged;
        Cancel();
        try { filterCts?.Cancel(); } catch (ObjectDisposedException) { }
    }
}

using System.Collections.ObjectModel;
using Bravestars.Perf;
using PerfKit.Cli.Agent;
using PerfKit.Cli;
using PerfKit.Cli.Device;
using PerfKit.Cli.Output;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;
using PerfKit.Cli.Validation;
using PerfKit.App.Services;

namespace PerfKit.App.ViewModels;

public sealed class IssueRow
{
    public IssueRow(ValidationIssue issue)
    {
        IsError = issue.Severity == Cli.Validation.Severity.Error;
        Severity = IsError ? "Lỗi" : "Cảnh báo";
        Code = issue.Code;
        Message = issue.Message;
    }

    public string Severity { get; }
    public bool IsError { get; }
    public string Code { get; }
    public string Message { get; }
}

public sealed class SessionListRow : ViewModelBase
{
    string validation = "…";
    bool hasReport;

    public SessionListRow(SessionListItem item)
    {
        Item = item;
        hasReport = item.HasReport;
        Date = item.StartUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    }

    public SessionListItem Item { get; }
    public ValidationReport? Report { get; set; }
    public string Directory => Item.Directory;
    public string Game => Item.Game;
    public string Version => Item.Version;
    public string Date { get; }
    public string Scenario => Item.Scenario;
    public string Device => Item.Device;
    public string Snapshot => Item.HasSnapshot ? "có" : "";

    // What the session measured ("✓" / "–"), from analysis.json; "?" until the session is analyzed ("Tạo report").
    const string Yes = "✓", No = "–", Unknown = "?";
    SessionCapabilities? capabilities;
    string Cap(Func<SessionCapabilities, bool> pick) => (capabilities ?? Item.Capabilities) is { } c ? (pick(c) ? Yes : No) : Unknown;

    /// <summary>Re-reads analysis.json after a report was generated.</summary>
    public void RefreshCapabilities()
    {
        capabilities = SessionCapabilities.Read(Directory);
        foreach (var p in new[] { nameof(DevBuild), nameof(DeviceStats), nameof(GpuBusy), nameof(Power), nameof(Thermal) }) OnChanged(p);
    }
    public string DevBuild => Cap(c => c.DevBuild);
    public string DeviceStats => Cap(c => c.DeviceStats);
    public string GpuBusy => Cap(c => c.GpuBusy);
    public string Power => Cap(c => c.Power);
    public string Thermal => Cap(c => c.Thermal);
    public string HasSnapshotMark => Item.HasSnapshot ? Yes : No;
    public string Validation { get => validation; private set => Set(ref validation, value); }
    public bool HasReport { get => hasReport; set => Set(ref hasReport, value); }

    public void ApplyReport(ValidationReport report)
    {
        Report = report;
        var errors = report.Issues.Count(i => i.Severity == Cli.Validation.Severity.Error);
        var warnings = report.Issues.Count - errors;
        Validation = errors > 0 ? $"✖ {errors}" : warnings > 0 ? $"⚠ {warnings}" : "✔";
    }

    public void ApplyFailure() => Validation = "?";
}

public sealed class SessionsViewModel : ViewModelBase, IBackgroundWork
{
    readonly AppSettings settings;
    readonly Action<string, string> navigateToCompare;
    readonly Action<Action> post;
    readonly Func<string, ValidationReport> validate;
    readonly Func<string, IReadOnlyList<SessionListItem>> list;
    readonly Func<PullWorkflow.Exporter> exporter;
    readonly Action<string?>? targetChanged;
    readonly Action<AnalysisKind, string, string?>? askClaude;
    readonly Action<string> deleteSession;
    IReadOnlyList<SessionListRow> selected = Array.Empty<SessionListRow>();
    CancellationTokenSource? cts;
    CancellationTokenSource? validationCts;
    bool disposed;

    string status = "";
    string progress = "";
    string error = "";
    bool busy;
    string? pickedDir;
    string issuesTitle = "";
    bool showExportPrompt;
    string exportPromptText = "";
    IReadOnlyList<string> pendingStale = Array.Empty<string>();
    string? pendingDir;

    public SessionsViewModel(AppSettings settings, Action<string, string> navigateToCompare,
        Action<Action> post, Func<string, ValidationReport>? validate = null,
        Func<string, IReadOnlyList<SessionListItem>>? list = null, Func<PullWorkflow.Exporter>? exporter = null,
        Action<string?>? targetChanged = null, Action<AnalysisKind, string, string?>? askClaude = null,
        Action<string>? deleteSession = null)
    {
        this.targetChanged = targetChanged;
        this.askClaude = askClaude;
        this.deleteSession = deleteSession ?? SessionsWorkflow.MoveSessionToTrash;
        this.settings = settings;
        this.navigateToCompare = navigateToCompare;
        this.post = post;
        this.validate = validate ?? SessionValidator.Validate;
        this.list = list ?? SessionsWorkflow.List;
        this.exporter = exporter ?? (() => SessionsWorkflow.GatedExporter);
        Rows = new ObservableCollection<SessionListRow>();
        Issues = new ObservableCollection<IssueRow>();
    }

    public ObservableCollection<SessionListRow> Rows { get; }
    public ObservableCollection<IssueRow> Issues { get; }

    /// <summary>Raised when picking a path should clear the list selection (the page owns the ListBox).</summary>
    public event Action? ClearSelectionRequested;

    public string Status { get => status; private set => Set(ref status, value); }
    public string Progress { get => progress; private set => Set(ref progress, value); }
    public string Error { get => error; private set { if (Set(ref error, value)) OnChanged(nameof(HasError)); } }
    public bool HasError => error.Length > 0;
    public bool Busy { get => busy; private set { if (Set(ref busy, value)) { OnChanged(nameof(CanAct)); OnChanged(nameof(CanCompare)); OnChanged(nameof(CanDelete)); } } }
    public bool CanAct => !busy;
    public string IssuesTitle { get => issuesTitle; private set => Set(ref issuesTitle, value); }
    public bool HasIssues => Issues.Count > 0;
    public bool ShowExportPrompt { get => showExportPrompt; private set => Set(ref showExportPrompt, value); }
    public string ExportPromptText { get => exportPromptText; private set => Set(ref exportPromptText, value); }
    public string? PickedDir => pickedDir;
    public string PickedText => pickedDir == null ? "" : "Đang dùng: " + pickedDir;
    public bool HasPicked => pickedDir != null;
    /// <summary>The directories of the currently selected rows.</summary>
    public IReadOnlyList<string> SelectedDirs => selected.Select(r => r.Directory).ToList();

    public bool CanCompare => !busy && selected.Count == 2;

    /// <summary>The session the actions apply to: the picked path, else the single selected row.</summary>
    public string? TargetDir => pickedDir ?? (selected.Count == 1 ? selected[0].Directory : null);
    public bool HasTarget => TargetDir != null;
    public bool CanOpenReport => TargetDir is { } d && File.Exists(Path.Combine(d, ArtifactSchema.ReportFile));

    void TargetChanged()
    {
        OnChanged(nameof(TargetDir));
        OnChanged(nameof(HasTarget));
        OnChanged(nameof(CanOpenReport));
        OnChanged(nameof(PickedText));
        OnChanged(nameof(HasPicked));
        OnChanged(nameof(CanCompare));
        if (TargetDir is { } t) targetChanged?.Invoke(t); // the Memory page follows the selected session
    }

    // ---- list + lazy validation ------------------------------------------------------------------------------------

    public async Task RefreshAsync()
    {
        if (Busy) return;
        var dir = settings.EffectivePerfDataDir;
        IReadOnlyList<SessionListItem>? items = null;
        await RunAsync("Đang đọc danh sách session...", async ct =>
        {
            items = await Task.Run(() => list(dir), ct);
            ct.ThrowIfCancellationRequested();
            CancelValidation();
            Rows.Clear();
            foreach (var i in items) Rows.Add(new SessionListRow(i));
            Status = !Directory.Exists(dir)
                ? $"Thư mục dữ liệu không tồn tại: {dir}. Đặt lại \"PerfDataDir\" trong Settings."
                : items.Count == 0 ? $"Không có session nào trong {dir}." : $"{items.Count} session trong {dir}.";
        });
        if (items is { Count: > 0 } && !disposed)
            _ = ValidateRowsAsync(Rows.ToList());
    }

    void CancelValidation()
    {
        var c = validationCts;
        validationCts = null;
        try { c?.Cancel(); } catch (ObjectDisposedException) { }
    }

    async Task ValidateRowsAsync(IReadOnlyList<SessionListRow> rows)
    {
        var source = new CancellationTokenSource();
        validationCts = source;
        var ct = source.Token;
        try
        {
            foreach (var row in rows)
            {
                if (ct.IsCancellationRequested || disposed) return;
                try
                {
                    var report = row.Report ?? await Task.Run(() => validate(row.Directory));
                    if (ct.IsCancellationRequested || disposed) return;
                    row.ApplyReport(report);
                    if (selected.Count == 1 && ReferenceEquals(selected[0], row) && pickedDir == null) ShowIssues(report, row.Directory);
                }
                catch (Exception) { row.ApplyFailure(); }
            }
        }
        catch (Exception) { /* background only: never crash the app */ }
    }

    // ---- selection / issues ----------------------------------------------------------------------------------------

    public void SetSelection(IEnumerable<SessionListRow> rows)
    {
        selected = rows.ToList();
        OnChanged(nameof(SelectedDirs));
        OnChanged(nameof(CanDelete));
        if (selected.Count > 0 && pickedDir != null)
        {
            pickedDir = null;
            ClearIssues();
        }
        TargetChanged();
        if (selected.Count == 1) _ = ShowRowIssuesAsync(selected[0]);
        else if (pickedDir == null) ClearIssues();
    }

    async Task ShowRowIssuesAsync(SessionListRow row)
    {
        try
        {
            var report = row.Report ?? await Task.Run(() => validate(row.Directory));
            row.ApplyReport(report);
            if (selected.Count == 1 && ReferenceEquals(selected[0], row) && pickedDir == null) ShowIssues(report, row.Directory);
        }
        catch (Exception e) { Error = "Không kiểm tra được session: " + e.Message; }
    }

    void ShowIssues(ValidationReport report, string label)
    {
        Issues.Clear();
        foreach (var i in report.Issues) Issues.Add(new IssueRow(i));
        IssuesTitle = report.Issues.Count == 0
            ? $"{label}: hợp lệ, không có vấn đề."
            : $"{label}: {report.Issues.Count(i => i.Severity == Cli.Validation.Severity.Error)} lỗi, " +
              $"{report.Issues.Count(i => i.Severity == Cli.Validation.Severity.Warning)} cảnh báo";
        OnChanged(nameof(HasIssues));
    }

    void ClearIssues()
    {
        Issues.Clear();
        IssuesTitle = "";
        OnChanged(nameof(HasIssues));
    }

    /// <summary>Validates any path (session folder, meta.json, a .snap...) and makes its session the action target.</summary>
    public async Task PickPathAsync(string path)
    {
        if (Busy) return;
        await RunAsync("Đang kiểm tra...", async ct =>
        {
            var report = await Task.Run(() => validate(path), ct);
            ct.ThrowIfCancellationRequested();
            if (report.SessionDir == null)
            {
                pickedDir = null;
                ShowIssues(report, path);
                TargetChanged();
                Error = report.Issues.FirstOrDefault()?.Message ?? "Không tìm thấy session.";
                return;
            }
            selected = Array.Empty<SessionListRow>();
            OnChanged(nameof(SelectedDirs));
            ClearSelectionRequested?.Invoke();
            pickedDir = report.SessionDir;
            ShowIssues(report, report.SessionDir);
            TargetChanged();
            Status = report.IsValid ? "Session hợp lệ." : "Session có lỗi, xem danh sách bên dưới.";
        });
    }

    // ---- report ------------------------------------------------------------------------------------------------------

    public async Task GenerateReportAsync()
    {
        if (Busy) return;
        var dir = TargetDir;
        if (dir == null) { Error = "Hãy chọn một session trong danh sách (hoặc bấm \"Chọn thư mục\" / \"Chọn file\") trước."; return; }
        ShowExportPrompt = false;
        await RunAsync("Đang kiểm tra snapshot...", async ct =>
        {
            var stale = await Task.Run(() => PullWorkflow.FindStaleSnapshots(new[] { dir }), ct);
            if (stale.Count > 0)
            {
                pendingDir = dir;
                pendingStale = stale;
                ExportPromptText = $"Session có {stale.Count} snapshot chưa được xuất memory (.memory.json thiếu hoặc cũ). " +
                                   "Export snapshot trước để report có phần Memory đầy đủ?";
                ShowExportPrompt = true;
                Status = "";
                return;
            }
            await GenerateCoreAsync(dir, ct);
        });
    }

    public async Task ExportThenGenerateAsync()
    {
        if (Busy || pendingDir == null) return;
        var dir = pendingDir;
        var stale = pendingStale;
        ShowExportPrompt = false;
        await RunAsync("Đang chuẩn bị export snapshot...", async ct =>
        {
            var (unity, reader) = await Task.Run(() =>
            {
            return SessionsWorkflow.ResolveExport(settings, SettingsViewModel.PinnedUnityVersion);
            }, ct);
            if (unity == null || reader == null)
            {
                Error = $"Không tìm thấy Unity {SettingsViewModel.PinnedUnityVersion} để export snapshot. " +
                        "Vào Settings đặt đường dẫn Unity, hoặc bấm \"Tạo report\" rồi chọn \"Bỏ qua\".";
                return;
            }
            Progress = $"Đang xuất {stale.Count} snapshot memory...";
            var summary = await PullWorkflow.ExportStaleAsync(stale, unity, reader, exporter(), new UiProgress(this), ct);
            var note = $"Đã xuất {summary.Exported} snapshot.";
            if (summary.Failures.Count > 0) note += " Lỗi: " + string.Join("; ", summary.Failures) + ".";
            await GenerateCoreAsync(dir, ct, note);
        });
    }

    public async Task SkipExportAndGenerateAsync()
    {
        if (Busy || pendingDir == null) return;
        var dir = pendingDir;
        ShowExportPrompt = false;
        await RunAsync("Đang tạo report...", ct => GenerateCoreAsync(dir, ct));
    }

    async Task GenerateCoreAsync(string dir, CancellationToken ct, string? prefix = null)
    {
        ct.ThrowIfCancellationRequested();
        Progress = "Đang phân tích và tạo report...";
        var options = new ReportOptions { RepoMap = settings.GameRepos };
        var outcome = await Task.Run(() => ReportWorkflow.Generate(dir, options), ct);
        foreach (var r in Rows.Where(r => string.Equals(r.Directory, dir, StringComparison.OrdinalIgnoreCase))) { r.HasReport = true; r.RefreshCapabilities(); }
        Status = (prefix == null ? "" : prefix + " ") + "Đã tạo report: " + outcome.ReportPath;
        OnChanged(nameof(CanOpenReport));
    }

    public void OpenReport()
    {
        if (TargetDir is not { } dir) return;
        var path = Path.Combine(dir, ArtifactSchema.ReportFile);
        if (!File.Exists(path)) { Error = "Chưa có report.html. Bấm \"Tạo report\" trước."; return; }
        TryOpen(path);
    }

    public void OpenFolder()
    {
        if (TargetDir is not { } dir) return;
        TryOpen(dir);
    }

    void TryOpen(string path)
    {
        try { Error = ""; ShellOpen.Open(path); }
        catch (Exception e) { Error = $"Không mở được {path}: {e.Message}"; }
    }

    public void AskClaude()
    {
        if (TargetDir is not { } dir) { Error = "Hãy chọn một session trong danh sách (hoặc bấm \"Chọn thư mục\" / \"Chọn file\") trước."; return; }
        Error = "";
        askClaude?.Invoke(AnalysisKind.Session, dir, null);
    }

    public bool CanDelete => !busy && selected.Count > 0;

    /// <summary>
    /// Moves the selected sessions to the Recycle Bin / Trash (recoverable), then refreshes the list. The page asks the
    /// user to confirm first. Only rows of the list can be deleted, never a picked path.
    /// </summary>
    public async Task DeleteSelectedAsync()
    {
        if (!CanDelete) return;
        var dirs = selected.Select(r => r.Directory).ToList();
        var moved = 0;
        var failures = new List<string>();
        await RunAsync($"Đang chuyển {dirs.Count} session vào Thùng rác...", async ct =>
        {
            foreach (var dir in dirs)
            {
                ct.ThrowIfCancellationRequested();
                try { await Task.Run(() => deleteSession(dir), ct); moved++; }
                catch (Exception e) when (e is not OperationCanceledException) { failures.Add(Path.GetFileName(dir) + ": " + e.Message); }
            }
        });
        selected = Array.Empty<SessionListRow>();
        OnChanged(nameof(SelectedDirs));
        OnChanged(nameof(CanDelete));
        TargetChanged();
        ClearIssues();
        await RefreshAsync();
        Status = $"Đã chuyển {moved} session vào Thùng rác (khôi phục được từ đó).";
        if (failures.Count > 0) Error = "Không xoá được: " + string.Join("; ", failures);
    }

    public void Compare()
    {
        if (!CanCompare) return;
        var (baseline, current) = SessionsWorkflow.OrderPair(selected[0].Item, selected[1].Item);
        navigateToCompare(baseline, current);
    }

    // ---- plumbing ----------------------------------------------------------------------------------------------------

    public void ReportError(string message) => Error = message;

    public void Cancel()
    {
        var source = cts;
        if (source == null) return;
        Progress = "Đang huỷ...";
        try { source.Cancel(); } catch (ObjectDisposedException) { }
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
        readonly SessionsViewModel vm;
        public UiProgress(SessionsViewModel vm) => this.vm = vm;

        public void Report(string value)
        {
            try { vm.post(() => { if (!vm.disposed && vm.Busy) vm.Progress = value; }); }
            catch (Exception) { }
        }
    }

    public void Dispose()
    {
        disposed = true;
        Cancel();
        CancelValidation();
    }
}

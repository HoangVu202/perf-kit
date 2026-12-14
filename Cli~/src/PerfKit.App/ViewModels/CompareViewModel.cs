using System.Collections.ObjectModel;
using Bravestars.Perf;
using PerfKit.Cli;
using PerfKit.Cli.Agent;
using PerfKit.Cli.Compare;
using PerfKit.Cli.Output;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;
using PerfKit.App.Services;

namespace PerfKit.App.ViewModels;

public sealed class CompareViewModel : ViewModelBase, IBackgroundWork
{
    readonly AppSettings settings;
    readonly ComparePair pair;
    readonly Action<Action> post;
    readonly Func<string, string, CancellationToken, CompareOutcome> compare;
    readonly Func<string, string, IReadOnlyDictionary<string, string>, string> generate;
    readonly Action<string> open;
    readonly Action<AnalysisKind, string, string?>? askClaude;

    string? baselineDir;
    string? currentDir;
    bool pendingPair;
    bool attached;
    bool disposed;
    int generation;
    CancellationTokenSource? cts;

    string status = "";
    string progress = "";
    string error = "";
    bool busy;
    bool hasResult;
    string bannerText = "";
    ComparabilityLevel bannerLevel = ComparabilityLevel.Ok;
    string memoryMessage = "";
    string? reportPath;
    bool canCancel = true;

    public CompareViewModel(AppSettings settings, ComparePair pair, Action<Action> post,
        Func<string, string, CancellationToken, CompareOutcome>? compare = null,
        Func<string, string, IReadOnlyDictionary<string, string>, string>? generate = null,
        Action<string>? open = null, Action<AnalysisKind, string, string?>? askClaude = null)
    {
        this.settings = settings;
        this.pair = pair;
        this.post = post;
        this.compare = compare ?? ((b, c, ct) => ComparePageData.Run(b, c, ct));
        this.generate = generate ?? ((b, c, repos) =>
            ReportWorkflow.Generate(c, new ReportOptions { ComparePath = b, RepoMap = repos }).ReportPath);
        this.open = open ?? ShellOpen.Open;
        this.askClaude = askClaude;
        pair.Changed += OnPairChanged;
        pendingPair = pair.HasPair;
        Sections = new ObservableCollection<CompareSection>();
        BannerMessages = new ObservableCollection<string>();
        MemoryRows = new ObservableCollection<MemoryDiffRow>();
        MemoryTotals = new ObservableCollection<CompareRow>();
    }

    public ObservableCollection<CompareSection> Sections { get; }
    public ObservableCollection<string> BannerMessages { get; }
    public ObservableCollection<MemoryDiffRow> MemoryRows { get; }

    /// <summary>Resident first, then Allocated (virtual) and the groups; Blocked pairs are never coloured.</summary>
    public ObservableCollection<CompareRow> MemoryTotals { get; }
    public bool HasMemoryTotals => MemoryTotals.Count > 0;
    public string AllocatedNote => MemoryPageData.AllocatedNote;

    public string Status { get => status; private set => Set(ref status, value); }
    public string Progress { get => progress; private set => Set(ref progress, value); }
    public string Error { get => error; private set { if (Set(ref error, value)) OnChanged(nameof(HasError)); } }
    public bool HasError => error.Length > 0;
    public bool Busy { get => busy; private set { if (Set(ref busy, value)) { OnChanged(nameof(CanAct)); OnChanged(nameof(CanCompare)); OnChanged(nameof(CanReport)); } } }
    public bool CanAct => !busy;
    public bool CanCompare => !busy && baselineDir != null && currentDir != null;
    public bool CanReport => CanCompare;

    public void AskClaude()
    {
        if (baselineDir == null || currentDir == null) { Error = "Chọn hai session (Trước / Sau) trước."; return; }
        if (SelfCompare()) return;
        Error = "";
        askClaude?.Invoke(AnalysisKind.Comparison, currentDir, baselineDir);
    }
    public string? BaselineDir => baselineDir;
    public string? CurrentDir => currentDir;
    public string BaselineText => baselineDir ?? "(chưa chọn)";
    public string CurrentText => currentDir ?? "(chưa chọn)";
    public bool HasResult { get => hasResult; private set => Set(ref hasResult, value); }
    public bool HasBanner => bannerLevel != ComparabilityLevel.Ok && BannerMessages.Count > 0;
    public bool IsBlocked => bannerLevel == ComparabilityLevel.Blocked;
    public bool IsCaution => bannerLevel == ComparabilityLevel.Caution;
    public bool IsComparable => hasResult && bannerLevel == ComparabilityLevel.Ok;
    public string BannerText { get => bannerText; private set => Set(ref bannerText, value); }
    public string MemoryMessage { get => memoryMessage; private set { if (Set(ref memoryMessage, value)) OnChanged(nameof(HasMemoryMessage)); } }
    public bool HasMemoryMessage => memoryMessage.Length > 0;
    public bool HasMemoryRows => MemoryRows.Count > 0;
    public bool CanCancel { get => canCancel; private set => Set(ref canCancel, value); }
    public bool CanOpenReport => reportPath != null && File.Exists(reportPath);

    // ---- pair pickup -----------------------------------------------------------------------------------------------

    void OnPairChanged()
    {
        pendingPair = true;
        if (attached && !Busy && !disposed) _ = OnShownAsync();
    }

    public void OnAttached() => attached = true;

    public void OnHidden() => attached = false;

    /// <summary>Called when the page comes on screen: takes a new pair from the Sessions page, if any, and compares it.</summary>
    public async Task OnShownAsync()
    {
        if (disposed || Busy || !pendingPair) return;
        pendingPair = false;
        if (!pair.HasPair) return;
        SetDirs(pair.BaselineDir, pair.CurrentDir);
        await CompareAsync();
    }

    void SetDirs(string? b, string? c)
    {
        baselineDir = b;
        currentDir = c;
        ClearResult();
        OnChanged(nameof(BaselineDir));
        OnChanged(nameof(CurrentDir));
        OnChanged(nameof(BaselineText));
        OnChanged(nameof(CurrentText));
        OnChanged(nameof(CanCompare));
        OnChanged(nameof(CanReport));
    }

    public void ReportError(string message) => Error = message;

    bool SelfCompare()
    {
        if (!ComparePageData.IsSameSession(baselineDir, currentDir)) return false;
        Error = ComparePageData.SameSessionMessage;
        return true;
    }

    static bool IsSession(string dir) => File.Exists(Path.Combine(dir, ArtifactSchema.MetaFile));

    public async Task PickBaselineAsync(string dir) => await PickAsync(dir, true);

    public async Task PickCurrentAsync(string dir) => await PickAsync(dir, false);

    async Task PickAsync(string dir, bool isBaseline)
    {
        if (Busy) return;
        if (!IsSession(dir))
        {
            Error = "Thư mục này không phải session (thiếu meta.json).";
            return;
        }
        Error = "";
        if (isBaseline) SetDirs(dir, currentDir); else SetDirs(baselineDir, dir);
        if (CanCompare) await CompareAsync();
    }

    public async Task SwapAsync()
    {
        if (Busy) return;
        SetDirs(currentDir, baselineDir);
        if (CanCompare) await CompareAsync();
    }

    // ---- compare ---------------------------------------------------------------------------------------------------

    void ClearResult()
    {
        generation++;
        HasResult = false;
        Sections.Clear();
        BannerMessages.Clear();
        MemoryRows.Clear();
        MemoryTotals.Clear();
        bannerLevel = ComparabilityLevel.Ok;
        BannerText = "";
        MemoryMessage = "";
        Status = "";
        reportPath = null;
        OnChanged(nameof(HasBanner));
        OnChanged(nameof(IsBlocked));
        OnChanged(nameof(IsCaution));
        OnChanged(nameof(IsComparable));
        OnChanged(nameof(HasMemoryRows));
        OnChanged(nameof(HasMemoryTotals));
        OnChanged(nameof(CanOpenReport));
    }

    public async Task CompareAsync()
    {
        if (Busy || baselineDir == null || currentDir == null || SelfCompare()) return;
        var b = baselineDir;
        var c = currentDir;
        await RunAsync("Đang phân tích hai session...", async ct =>
        {
            var gen = ++generation;
            var outcome = await Task.Run(() => compare(b, c, ct), ct);
            ct.ThrowIfCancellationRequested();
            if (gen != generation) return;
            Apply(outcome);
        });
    }

    void Apply(CompareOutcome outcome)
    {
        ClearResultKeepGeneration();
        var cmp = outcome.Comparison;
        var banner = ComparePageData.Banner(cmp.Comparability);
        bannerLevel = banner?.Level ?? ComparabilityLevel.Ok;
        if (banner != null)
        {
            foreach (var m in banner.Messages) BannerMessages.Add(m);
            BannerText = banner.Level == ComparabilityLevel.Blocked
                ? "Không so sánh được — không tô màu tốt/xấu"
                : "Cẩn thận khi so sánh";
        }
        foreach (var s in ComparePageData.Sections(cmp)) Sections.Add(s);
        if (outcome.Memory.Rows == null) MemoryMessage = outcome.Memory.Message;
        else
        {
            foreach (var r in outcome.Memory.Rows) MemoryRows.Add(r);
            foreach (var r in ComparePageData.MemoryTotalCompareRows(outcome.Memory, cmp.Comparability.Level)) MemoryTotals.Add(r);
            MemoryMessage = outcome.Memory.Rows.Count == 0 ? "Hai snapshot giống nhau." :
                outcome.Memory.Total > outcome.Memory.Rows.Count ? $"Hiện {outcome.Memory.Rows.Count:N0} / {outcome.Memory.Total:N0} thay đổi lớn nhất." : "";
        }
        HasResult = true;
        Status = "Đã so sánh.";
        OnChanged(nameof(HasBanner));
        OnChanged(nameof(IsBlocked));
        OnChanged(nameof(IsCaution));
        OnChanged(nameof(IsComparable));
        OnChanged(nameof(HasMemoryRows));
        OnChanged(nameof(HasMemoryTotals));
        OnChanged(nameof(CanOpenReport));
    }

    void ClearResultKeepGeneration()
    {
        var g = generation;
        ClearResult();
        generation = g;
    }

    // ---- report ----------------------------------------------------------------------------------------------------

    /// <summary>Same as <c>perfkit report &lt;current&gt; --compare &lt;baseline&gt;</c>, with the repo taken from Settings.</summary>
    public async Task GenerateReportAsync()
    {
        if (Busy || baselineDir == null || currentDir == null || SelfCompare()) return;
        var b = baselineDir;
        var c = currentDir;
        var repos = new Dictionary<string, string>(settings.GameRepos);
        string path = "";
        await RunAsync("Đang tạo report so sánh...", async ct =>
        {
            // Generate takes no token, so it cannot be cancelled: Huỷ is disabled and the status stays "đang tạo" until it ends.
            CanCancel = false;
            try { path = await Task.Run(() => generate(b, c, repos)); }
            finally { CanCancel = true; }
            reportPath = path;
            Status = "Đã tạo report so sánh: " + path;
            OnChanged(nameof(CanOpenReport));
        });
    }

    public void OpenReport()
    {
        if (reportPath == null || !File.Exists(reportPath)) { Error = "Chưa có report.html. Bấm \"Tạo report so sánh\" trước."; return; }
        try { Error = ""; open(reportPath); }
        catch (Exception e) { Error = $"Không mở được {reportPath}: {e.Message}"; }
    }

    // ---- plumbing --------------------------------------------------------------------------------------------------

    public void Cancel()
    {
        var source = cts;
        if (source == null || !canCancel) return;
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
            if (attached && pendingPair && !disposed) post(() => { if (attached && !disposed && !Busy) _ = OnShownAsync(); });
        }
    }

    public void Dispose()
    {
        disposed = true;
        pair.Changed -= OnPairChanged;
        Cancel();
    }
}

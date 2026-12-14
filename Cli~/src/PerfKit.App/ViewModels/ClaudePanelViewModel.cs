using System.Collections.Concurrent;
using PerfKit.Cli;
using PerfKit.Cli.Agent;
using PerfKit.Cli.Device;
using PerfKit.Cli.Output;
using PerfKit.Cli.Settings;
using PerfKit.Cli.Snapshot;

namespace PerfKit.App.ViewModels;

/// <summary>The collapsible right-hand panel that asks the local Claude Code CLI (read-only) for optimisation advice.</summary>
public sealed class ClaudePanelViewModel : ViewModelBase, IBackgroundWork
{
    public delegate Task<int> Runner(string claudePath, string workingDir, IReadOnlyList<string> args, Action<ClaudeEvent> onEvent, CancellationToken ct);

    public delegate Task<ClaudePlan> Preparer(AnalysisKind kind, string sessionDir, string? baselineDir, IProgress<string> progress, CancellationToken ct);

    readonly AppSettings settings;
    readonly Action<Action> post;
    readonly Func<string?, (ClaudeStatus Status, string? Version, string? Path)> detect;
    readonly Runner runner;
    readonly Preparer prepare;
    readonly Action<string, string> save;
    /// <summary>(plan, claudePath, resumeId, newSessionId) → where it opened.</summary>
    readonly Func<ClaudePlan, string, string?, string?, string> launchTerminal;
    readonly string? claudeHome;
    /// <summary>Opens the plan as a new Code session in the Claude desktop app.</summary>
    readonly Action<ClaudePlan> launchDesktop;

    readonly ConcurrentQueue<ClaudeEvent> pending = new();
    ClaudeConversation conversation = new();
    ClaudePlan? plan;
    string? claudePath;
    ClaudeSessionRecord? previous;
    CancellationTokenSource? cts;
    int generation;
    bool disposed;

    bool isOpen;
    bool busy;
    string title = "Phân tích bằng Claude";
    string text = "";
    string status = "";
    string progress = "";
    string error = "";
    string followUp = "";

    public ClaudePanelViewModel(AppSettings settings, Action<Action> post,
        Func<string?, (ClaudeStatus, string?, string?)>? detect = null, Runner? runner = null,
        Preparer? prepare = null, Action<string, string>? save = null,
        Func<ClaudePlan, string, string?, string?, string>? launchTerminal = null, string? claudeHome = null,
        Action<ClaudePlan>? launchDesktop = null)
    {
        this.launchDesktop = launchDesktop ?? (p => Services.ShellOpen.Open(ClaudeDesktop.Prepare(p)));
        this.settings = settings;
        this.post = post;
        this.detect = detect ?? ClaudeRunner.Detect;
        this.runner = runner ?? ClaudeRunner.RunAsync;
        this.prepare = prepare ?? DefaultPrepareAsync;
        this.save = save ?? ClaudeAnalysisWorkflow.SaveConversation;
        this.launchTerminal = launchTerminal ?? ((p, c, r, n) => ClaudeTerminal.Launch(p, c, r, n));
        this.claudeHome = claudeHome;
    }

    public bool IsOpen { get => isOpen; private set => Set(ref isOpen, value); }
    public bool Busy { get => busy; private set { if (Set(ref busy, value)) { OnChanged(nameof(CanSend)); OnChanged(nameof(CanOpenTerminal)); OnChanged(nameof(HasChoice)); } } }
    public string Title { get => title; private set => Set(ref title, value); }
    public string Text { get => text; private set => Set(ref text, value); }
    public string Status { get => status; private set => Set(ref status, value); }
    public string Progress { get => progress; private set => Set(ref progress, value); }
    public string Error { get => error; private set { if (Set(ref error, value)) OnChanged(nameof(HasError)); } }
    public bool HasError => error.Length > 0;

    public string FollowUp
    {
        get => followUp;
        set { if (Set(ref followUp, value ?? "")) OnChanged(nameof(CanSend)); }
    }

    public bool CanSend => !busy && plan != null && !string.IsNullOrEmpty(conversation.SessionId) && followUp.Trim().Length > 0;

    public bool CanOpenTerminal => !busy && plan != null && claudePath != null;

    /// <summary>An earlier conversation for this session exists: the panel asks "continue" or "new" before running.</summary>
    public bool HasChoice => previous != null && !busy;

    public string ChoiceText => previous == null ? "" :
        $"Session này đã được Claude phân tích lúc {previous.UpdatedUtc.ToLocalTime():dd/MM HH:mm} " +
        $"({(previous.InTerminal ? "trong Terminal" : "trong app")}). Tiếp tục cuộc trò chuyện đó (giữ lịch sử) hay phân tích lại từ đầu?";

    void SetPrevious(ClaudeSessionRecord? record)
    {
        previous = record;
        OnChanged(nameof(HasChoice));
        OnChanged(nameof(ChoiceText));
    }

    /// <summary>
    /// Continues this analysis in a terminal: resumes the current conversation (app or terminal, full history), or starts
    /// the analysis there with a remembered id when there is none yet.
    /// </summary>
    public void OpenInTerminal()
    {
        if (!CanOpenTerminal) return;
        Error = "";
        SetPrevious(null);
        try
        {
            var resume = string.IsNullOrEmpty(conversation.SessionId) ? null : conversation.SessionId;
            string? fresh = null;
            if (resume == null)
            {
                fresh = Guid.NewGuid().ToString();
                Remember(plan!, fresh, inTerminal: true);
                conversation.Attach(fresh, conversation.SavedText);
                OnChanged(nameof(CanSend));
            }
            var where = launchTerminal(plan!, claudePath!, resume, fresh);
            Status = resume != null
                ? $"Đã mở {where}, tiếp tục cuộc trò chuyện này (claude --resume)."
                : $"Đã mở {where} để Claude phân tích.";
        }
        catch (Exception e) when (e is CliException or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Error = "Không mở được terminal: " + e.Message;
        }
    }

    public void Close()
    {
        Cancel();
        SetPrevious(null);
        IsOpen = false;
    }

    /// <summary>Opens the panel for a session (called from the Sessions / Memory / Compare pages).</summary>
    public void Open(AnalysisKind kind, string sessionDir, string? baselineDir = null) => _ = OpenAsync(kind, sessionDir, baselineDir);

    /// <summary>Prepares the data, then either asks continue/new (an earlier conversation exists) or starts a new analysis.</summary>
    public async Task OpenAsync(AnalysisKind kind, string sessionDir, string? baselineDir = null)
    {
        IsOpen = true;
        if (Busy) { Status = "Đang chạy, hãy bấm Dừng rồi thử lại."; return; }
        plan = null;
        SetPrevious(null);
        conversation = new ClaudeConversation();
        Text = "";
        FollowUp = "";
        Title = kind switch
        {
            AnalysisKind.Memory => "Claude: phân tích memory",
            AnalysisKind.Comparison => "Claude: phân tích so sánh",
            _ => "Claude: phân tích session",
        };
        ClaudeSessionRecord? found = null;
        if (settings.ClaudeInDesktop)
        {
            // Claude desktop runs the analysis itself: no Claude Code CLI needed here, no resume (each link is a new session).
            await RunAsync("Đang chuẩn bị dữ liệu...", async (gen, ct) =>
            {
                var p = await prepare(kind, sessionDir, baselineDir, new UiProgress(this, gen), ct);
                ct.ThrowIfCancellationRequested();
                plan = p;
                OpenInDesktop(p);
            });
            return;
        }
        await RunAsync("Đang kiểm tra Claude...", async (gen, ct) =>
        {
            claudePath = await DetectAsync(ct);
            if (claudePath == null) return;
            Progress = "Đang chuẩn bị dữ liệu...";
            var p = await prepare(kind, sessionDir, baselineDir, new UiProgress(this, gen), ct);
            ct.ThrowIfCancellationRequested();
            plan = p;
            Status = string.Join(" ", p.Notes);
            found = await Task.Run(() => ClaudeSessionStore.Find(p.SessionDir, p.Kind, p.BaselineDir, p.WorkingDir, claudeHome), ct);
            if (found != null)
            {
                Text = await Task.Run(() => ReadSaved(p), ct);
                return;
            }
            await StartNewCoreAsync(p, ct);
        });
        if (found != null && plan != null) SetPrevious(found);
    }

    void OpenInDesktop(ClaudePlan p)
    {
        try
        {
            launchDesktop(p);
            Status = string.Join(" ", p.Notes);
            Text = "Đã mở Claude desktop (tab Code) với prompt điền sẵn: bấm Enter ở đó để bắt đầu phân tích.\n" +
                   $"Thư mục làm việc: {p.WorkingDir}. Lần đầu Claude desktop sẽ hỏi xác nhận thư mục này.\n" +
                   $"Hướng dẫn đầy đủ nằm trong {Path.Combine(p.SessionDir, ClaudeDesktop.PromptFile)}; nếu Claude hỏi quyền đọc file " +
                   "ngoài thư mục làm việc thì cho phép.\n" +
                   "Nếu Claude desktop không mở: kiểm tra đã cài app Claude, hoặc tắt tuỳ chọn \"mở trong Claude desktop\" trong Settings.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Error = "Không mở được Claude desktop: " + e.Message;
        }
    }

    /// <summary>"Tiếp tục": resume the remembered conversation, in a terminal or (with its saved answer shown) in the app.</summary>
    public async Task ContinuePreviousAsync()
    {
        var record = previous;
        if (record == null || plan == null || claudePath == null || Busy) return;
        SetPrevious(null);
        conversation = new ClaudeConversation();
        conversation.Attach(record.Id, await Task.Run(() => ReadSaved(plan)));
        Text = conversation.Text;
        OnChanged(nameof(CanSend));
        if (settings.ClaudeInTerminal)
        {
            OpenInTerminal();
            return;
        }
        Status = "Đang tiếp tục phân tích trước: hỏi thêm ở ô bên dưới, hoặc bấm \"Mở trong Terminal\".";
    }

    /// <summary>"Phân tích mới": forget the earlier conversation for this session and start over.</summary>
    public async Task StartNewAsync()
    {
        var p = plan;
        if (p == null || claudePath == null || Busy) return;
        SetPrevious(null);
        conversation = new ClaudeConversation();
        Text = "";
        await RunAsync("Đang bắt đầu phân tích mới...", async (_, ct) => await StartNewCoreAsync(p, ct));
    }

    async Task StartNewCoreAsync(ClaudePlan p, CancellationToken ct)
    {
        var id = Guid.NewGuid().ToString();
        if (settings.ClaudeInTerminal)
        {
            Remember(p, id, inTerminal: true);
            var where = launchTerminal(p, claudePath!, null, id);
            conversation.Attach(id, "");
            Text = $"Đã mở Claude trong {where}: xem kết quả và hỏi tiếp ở đó.\n" +
                   "Lần sau bấm phân tích session này sẽ có lựa chọn tiếp tục cuộc trò chuyện đó.\n" +
                   "(Tắt tuỳ chọn \"mở trong Terminal\" trong Settings để chạy trong app.)";
            return;
        }
        Remember(p, id, inTerminal: false);
        await StreamAsync(p.Args(null, id), null, ct);
    }

    void Remember(ClaudePlan p, string id, bool inTerminal)
    {
        try
        {
            ClaudeSessionStore.Save(p.SessionDir, p.Kind, p.BaselineDir, new ClaudeSessionRecord(id, p.WorkingDir, DateTime.UtcNow, inTerminal));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Status = "Không lưu được id phiên Claude (" + e.Message + "), lần sau sẽ không tiếp tục được.";
        }
    }

    static string ReadSaved(ClaudePlan p)
    {
        try { return File.Exists(p.OutputPath) ? File.ReadAllText(p.OutputPath) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }


    public async Task SendFollowUpAsync()
    {
        if (!CanSend || plan == null || conversation.SessionId is not { } sid) return;
        var question = followUp.Trim();
        var p = plan;
        FollowUp = "";
        await RunAsync("Đang gửi câu hỏi...", async (gen, ct) =>
        {
            claudePath = await DetectAsync(ct);
            if (claudePath == null) return;
            await StreamAsync(p.FollowUpArgs(question, sid), question, ct);
        });
    }

    async Task<string?> DetectAsync(CancellationToken ct)
    {
        var configured = string.IsNullOrWhiteSpace(settings.ClaudePath) ? null : settings.ClaudePath.Trim();
        var (st, _, path) = await Task.Run(() => detect(configured), ct);
        if (ClaudeAnalysisWorkflow.StatusMessage(st, path) is { } msg)
        {
            Error = msg;
            return null;
        }
        return path;
    }

    async Task StreamAsync(IReadOnlyList<string> args, string? question, CancellationToken ct)
    {
        var p = plan!;
        var gen = generation;
        conversation.BeginRun(question);
        Text = conversation.Text;
        Progress = "Claude đang trả lời...";
        while (pending.TryDequeue(out _)) { }
        try
        {
            await runner(claudePath!, p.WorkingDir, args, ev =>
            {
                pending.Enqueue(ev);
                post(() => { if (gen == generation && !disposed) Drain(); });
            }, ct);
        }
        finally { Drain(); } // events posted late are applied now, in order, before the run is judged
        if (conversation.RunError is { } err) { Error = err; Status = "Claude báo lỗi, không ghi đè file cũ."; return; }
        if (!conversation.RunSucceeded) { Error = "Claude kết thúc mà không trả kết quả."; return; }
        var path = p.OutputPath;
        var snapshot = conversation.SavedText;
        try
        {
            await Task.Run(() => save(path, snapshot), CancellationToken.None);
            Status = "Đã lưu: " + path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "Không lưu được " + path + ": " + e.Message;
        }
    }

    void Drain()
    {
        var changed = false;
        while (pending.TryDequeue(out var ev))
            if (conversation.Apply(ev).Length > 0) changed = true;
        if (changed) Text = conversation.Text;
        OnChanged(nameof(CanSend));
    }

    public void Cancel()
    {
        var source = cts;
        if (source == null) return;
        Progress = "Đang dừng...";
        try { source.Cancel(); } catch (ObjectDisposedException) { }
    }

    /// <summary>Runs with busy state, cancel and an inline Vietnamese error; never throws. Busy stays true until the work finished.</summary>
    async Task RunAsync(string startText, Func<int, CancellationToken, Task> body)
    {
        Busy = true;
        Error = "";
        Status = "";
        Progress = startText;
        var gen = ++generation;
        var source = new CancellationTokenSource();
        cts = source;
        try { await body(gen, source.Token); }
        catch (OperationCanceledException) { Status = "Đã dừng, không lưu."; }
        catch (CliException e) { Error = e.Message; }
        catch (ArgumentException e) { Error = e.Message; }
        catch (Exception e) { Error = "Lỗi: " + e.Message; }
        finally
        {
            Progress = "";
            cts = null;
            source.Dispose();
            Busy = false;
        }
    }

    async Task<ClaudePlan> DefaultPrepareAsync(AnalysisKind kind, string dir, string? baseline, IProgress<string> progress, CancellationToken ct)
    {
        var repo = GameRepos.RepoForSession(dir, settings.GameRepos);
        return await ClaudeAnalysisWorkflow.PrepareAsync(kind, dir, baseline, repo,
            d => ReportWorkflow.Generate(d, new ReportOptions { RepoMap = settings.GameRepos }),
            async (stale, token) =>
            {
                var (unity, reader) = await Task.Run(() =>
                {
                return SessionsWorkflow.ResolveExport(settings, SettingsViewModel.PinnedUnityVersion);
                }, token);
                if (unity == null || reader == null)
                    throw new CliException($"Không tìm thấy Unity {SettingsViewModel.PinnedUnityVersion} để xuất snapshot memory. Vào Settings đặt đường dẫn Unity.");
                var summary = await PullWorkflow.ExportStaleAsync(stale, unity, reader, SessionsWorkflow.GatedExporter, progress, token);
                return summary.Failures;
            }, progress, ct);
    }

    sealed class UiProgress : IProgress<string>
    {
        readonly ClaudePanelViewModel vm;
        readonly int gen;
        public UiProgress(ClaudePanelViewModel vm, int gen) { this.vm = vm; this.gen = gen; }

        public void Report(string value)
        {
            try { vm.post(() => { if (!vm.disposed && vm.generation == gen && vm.Busy) vm.Progress = value; }); }
            catch (Exception) { }
        }
    }

    public void Dispose()
    {
        disposed = true;
        Cancel();
    }
}

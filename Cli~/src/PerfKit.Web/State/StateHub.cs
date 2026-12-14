using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using System.Threading.Channels;
using PerfKit.App;

namespace PerfKit.Web;

/// <summary>
/// Watches every page view model (on the UiLoop) and fans out SSE frames to subscribers whenever a page's
/// projected JSON changes. All view model access happens on the loop; Subscribe/Publish/Dispose are thread-safe.
/// </summary>
public sealed class StateHub : IDisposable
{
    public static readonly string[] PageKeys = ["devices", "sessions", "compare", "memory", "settings", "claude", "app"];

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private const int TickMs = 100;
    private const int FullRefreshTicks = 10; // 1000 ms

    internal sealed class Page(string key, Func<object> project)
    {
        public string Key { get; } = key;
        public Func<object> Project { get; } = project;
        public bool Dirty = true;
        public string? LastJson;
        public long Version;
        public string? LastFrame;
        public PropertyChangedEventHandler RowHandler = null!;
    }

    private sealed class Watched
    {
        public Page Page = null!;
        public INotifyPropertyChanged Owner = null!;
        public PropertyChangedEventHandler OwnerHandler = null!;
        public List<(INotifyCollectionChanged Col, NotifyCollectionChangedEventHandler Handler,
            HashSet<INotifyPropertyChanged> Rows)> Collections = new();
    }

    private readonly UiLoop loop;
    private readonly AppShell shell;
    private readonly Func<string> currentPage;
    private readonly int port;
    private readonly Dictionary<string, Page> pages = new();
    private readonly List<Watched> watched = new();
    private readonly List<Subscriber> subscribers = new(); // guarded by gate
    private readonly object gate = new();
    private readonly Timer timer;
    private int ticks;
    private volatile bool disposed;

    /// <summary>Must be constructed on the UiLoop thread: it touches (and so creates) every page view model.</summary>
    public StateHub(UiLoop loop, AppShell shell, Func<string> currentPage, int port = 0)
    {
        this.loop = loop;
        this.shell = shell;
        this.currentPage = currentPage;
        this.port = port;

        Add("devices", shell.Devices, () => PageProjections.Devices(shell.Devices));
        Add("sessions", shell.Sessions, () => PageProjections.Sessions(shell.Sessions));
        Add("compare", shell.Compare, () => PageProjections.Compare(shell.Compare));
        Add("memory", shell.Memory, () => PageProjections.Memory(shell.Memory));
        Add("settings", shell.SettingsPage, () => PageProjections.Settings(shell.SettingsPage));
        Add("claude", shell.Claude, () => PageProjections.Claude(shell.Claude));
        pages["app"] = new Page("app", () => PageProjections.App(shell, currentPage(), port));
        shell.CompareRequested += OnCompareRequested;

        timer = new Timer(_ => loop.Post(Tick), null, TickMs, TickMs);
    }

    /// <summary>
    /// The returned reader is coalescing: a reader that stops reading (frozen background tab) holds at most one pending
    /// state frame per page (the latest) plus any pending nav events, so memory stays bounded.
    /// </summary>
    public ChannelReader<string> Subscribe(CancellationToken ct)
    {
        var sub = new Subscriber();
        if (disposed) { sub.Complete(); return sub; }
        ct.Register(() =>
        {
            lock (gate) subscribers.Remove(sub);
            sub.Complete();
        });
        loop.Post(() =>
        {
            if (disposed || ct.IsCancellationRequested) { sub.Complete(); return; }
            try
            {
                foreach (var p in pages.Values) Refresh(p); // may broadcast to existing subscribers
                foreach (var key in PageKeys)
                    if (pages[key].LastFrame is { } frame) sub.WriteState(key, frame);
            }
            catch (Exception ex) { Console.Error.WriteLine($"[StateHub] {ex}"); }
            lock (gate)
            {
                if (!disposed && !ct.IsCancellationRequested) subscribers.Add(sub);
                else sub.Complete();
            }
        });
        return sub;
    }

    /// <summary>Forces a re-projection of one page on the next tick.</summary>
    public void Publish(string page) => loop.Post(() =>
    {
        if (pages.TryGetValue(page, out var p)) p.Dirty = true;
    });

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        timer.Dispose();
        List<Subscriber> list;
        lock (gate) { list = subscribers.ToList(); subscribers.Clear(); }
        foreach (var sub in list) sub.Complete();
        // Detach from the view models on the loop (dropped silently when the loop is already gone).
        loop.Post(Detach);
    }

    // ---- loop thread ---------------------------------------------------------------------------------------------

    private void Add(string key, INotifyPropertyChanged vm, Func<object> project)
    {
        var page = new Page(key, project);
        page.RowHandler = (_, _) => page.Dirty = true;
        pages[key] = page;
        var w = new Watched { Owner = vm, Page = page };
        w.OwnerHandler = (_, e) =>
        {
            page.Dirty = true;
            if (e.PropertyName is "Busy" or null or "") pages["app"].Dirty = true;
        };
        vm.PropertyChanged += w.OwnerHandler;

        foreach (var prop in vm.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0) continue;
            if (!typeof(INotifyCollectionChanged).IsAssignableFrom(prop.PropertyType)) continue;
            if (prop.GetValue(vm) is not INotifyCollectionChanged col) continue;
            var rows = new HashSet<INotifyPropertyChanged>(ReferenceEqualityComparer.Instance);
            NotifyCollectionChangedEventHandler h = (_, _) => { page.Dirty = true; Resubscribe(col, rows, page); };
            col.CollectionChanged += h;
            w.Collections.Add((col, h, rows));
            Resubscribe(col, rows, page);
        }
        watched.Add(w);
    }

    private void Resubscribe(INotifyCollectionChanged col, HashSet<INotifyPropertyChanged> rows, Page page)
    {
        var now = new HashSet<INotifyPropertyChanged>(ReferenceEqualityComparer.Instance);
        if (col is IEnumerable items)
            foreach (var item in items)
                if (item is INotifyPropertyChanged n) now.Add(n);
        foreach (var gone in rows.Where(r => !now.Contains(r)).ToList())
        {
            gone.PropertyChanged -= page.RowHandler;
            rows.Remove(gone);
        }
        foreach (var added in now)
            if (rows.Add(added)) added.PropertyChanged += page.RowHandler;
        page.Dirty = true;
    }

    private void OnCompareRequested()
    {
        pages["app"].Dirty = true;
        Broadcast(null, "event: nav\ndata: {\"page\":\"compare\"}\n\n");
    }

    private void Tick()
    {
        if (disposed) return;
        try
        {
            var all = ++ticks % FullRefreshTicks == 0;
            foreach (var p in pages.Values)
            {
                if (!all && !p.Dirty) continue;
                Refresh(p);
            }
        }
        catch (Exception ex) { Console.Error.WriteLine($"[StateHub] {ex}"); }
    }

    private void Refresh(Page p)
    {
        p.Dirty = false;
        string json;
        try { json = JsonSerializer.Serialize(p.Project(), JsonOptions); }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[StateHub] projecting '{p.Key}' failed: {ex.Message}");
            return;
        }
        if (json == p.LastJson) return;
        p.LastJson = json;
        p.Version++;
        p.LastFrame = $"event: state\ndata: {{\"page\":\"{p.Key}\",\"version\":{p.Version},\"data\":{json}}}\n\n";
        Broadcast(p.Key, p.LastFrame);
    }

    /// <summary>A state frame replaces the subscriber's pending frame of the same page; a nav frame (page null) is always kept.</summary>
    private void Broadcast(string? page, string frame)
    {
        Subscriber[] list;
        lock (gate) list = subscribers.ToArray();
        foreach (var sub in list)
        {
            if (page is null) sub.WriteNav(frame); else sub.WriteState(page, frame);
        }
    }

    /// <summary>Single-reader channel that keeps only the latest pending state frame per page.</summary>
    private sealed class Subscriber : ChannelReader<string>
    {
        private sealed class Entry(string? page, string frame)
        {
            public string? Page = page;
            public string Frame = frame;
        }

        private readonly object sync = new();
        private readonly LinkedList<Entry> queue = new();
        private readonly Dictionary<string, Entry> pendingState = new();
        private readonly TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private TaskCompletionSource<bool>? waiter;
        private bool completed;

        public override Task Completion => done.Task;
        public override bool CanCount => false;

        public void WriteState(string page, string frame)
        {
            lock (sync)
            {
                if (completed) return;
                if (pendingState.TryGetValue(page, out var e)) e.Frame = frame;
                else
                {
                    e = new Entry(page, frame);
                    pendingState[page] = e;
                    queue.AddLast(e);
                }
                Wake();
            }
        }

        public void WriteNav(string frame)
        {
            lock (sync)
            {
                if (completed) return;
                queue.AddLast(new Entry(null, frame));
                Wake();
            }
        }

        public void Complete()
        {
            lock (sync)
            {
                completed = true;
                Wake();
                if (queue.Count == 0) done.TrySetResult();
            }
        }

        private void Wake()
        {
            var w = waiter;
            waiter = null;
            w?.TrySetResult(queue.Count > 0);
        }

        public override bool TryRead([System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string item)
        {
            lock (sync)
            {
                if (queue.First is { } node)
                {
                    queue.RemoveFirst();
                    if (node.Value.Page is { } page) pendingState.Remove(page);
                    item = node.Value.Frame;
                    if (completed && queue.Count == 0) done.TrySetResult();
                    return true;
                }
                item = null;
                return false;
            }
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default)
        {
            TaskCompletionSource<bool> w;
            lock (sync)
            {
                if (queue.Count > 0) return new ValueTask<bool>(true);
                if (completed) return new ValueTask<bool>(false);
                waiter ??= new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                w = waiter;
            }
            if (!cancellationToken.CanBeCanceled) return new ValueTask<bool>(w.Task);
            return new ValueTask<bool>(w.Task.WaitAsync(cancellationToken));
        }
    }

    private void Detach()
    {
        shell.CompareRequested -= OnCompareRequested;
        foreach (var w in watched)
        {
            w.Owner.PropertyChanged -= w.OwnerHandler;
            foreach (var (col, h, rows) in w.Collections)
            {
                col.CollectionChanged -= h;
                foreach (var r in rows) r.PropertyChanged -= w.Page.RowHandler;
                rows.Clear();
            }
        }
        watched.Clear();
    }
}

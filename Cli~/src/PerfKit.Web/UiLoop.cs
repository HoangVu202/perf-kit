using System.Collections.Concurrent;

namespace PerfKit.Web;

/// <summary>
/// Single dedicated thread that owns every AppShell/ViewModel access. Installs a
/// SynchronizationContext so async continuations return to the loop thread.
/// </summary>
public sealed class UiLoop : IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;
    private readonly LoopContext _context;
    // Waiters (RunAsync tasks, cross-thread Send calls) failed if the loop stops before they finish.
    private readonly ConcurrentDictionary<object, Action> _pending = new();

    public UiLoop()
    {
        _context = new LoopContext(this);
        _thread = new Thread(Run) { IsBackground = true, Name = "PerfKit UI" };
        _thread.Start();
    }

    public bool IsLoopThread => Thread.CurrentThread == _thread;

    /// <summary>Fire-and-forget; silently dropped after Dispose.</summary>
    public void Post(Action action) => Enqueue(static s => ((Action)s!)(), action);

    public Task RunAsync(Func<Task> body)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var key = new object();
        _pending[key] = () => tcs.TrySetException(new ObjectDisposedException(nameof(UiLoop)));
        _ = tcs.Task.ContinueWith(_ => _pending.TryRemove(key, out Action? _), TaskScheduler.Default);
        if (!Enqueue(async _ =>
        {
            try { await body(); tcs.TrySetResult(); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }, null))
            tcs.TrySetException(new ObjectDisposedException(nameof(UiLoop)));
        return tcs.Task;
    }

    public Task<T> InvokeAsync<T>(Func<T> func)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Enqueue(_ =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        }, null))
            tcs.TrySetException(new ObjectDisposedException(nameof(UiLoop)));
        return tcs.Task;
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (IsLoopThread) return;
        if (_thread.Join(TimeSpan.FromSeconds(2))) _queue.Dispose();
    }

    private bool Enqueue(SendOrPostCallback callback, object? state)
    {
        try { _queue.Add((callback, state)); return true; }
        catch (InvalidOperationException) { return false; } // completed or disposed
    }

    private void Run()
    {
        SynchronizationContext.SetSynchronizationContext(_context);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
        {
            try { callback(state); }
            catch (Exception ex) { Console.Error.WriteLine($"[UiLoop] {ex}"); }
        }
        // Loop stopped: anything still waiting would otherwise hang forever.
        foreach (var fail in _pending.Values) fail();
    }

    private sealed class LoopContext(UiLoop loop) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => loop.Enqueue(d, state);

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (loop.IsLoopThread) { d(state); return; }
            using var done = new ManualResetEventSlim();
            Exception? error = null;
            var key = new object();
            loop._pending[key] = () => { error = new ObjectDisposedException(nameof(UiLoop)); done.Set(); };
            try
            {
                if (!loop.Enqueue(s =>
                {
                    try { d(s); } catch (Exception ex) { error = ex; } finally { done.Set(); }
                }, state))
                    throw new ObjectDisposedException(nameof(UiLoop));
                done.Wait();
            }
            finally { loop._pending.TryRemove(key, out Action? _); }
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
        }

        public override SynchronizationContext CreateCopy() => this;
    }
}

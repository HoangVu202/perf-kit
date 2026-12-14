using PerfKit.Web;
using Xunit;

namespace PerfKit.Web.Tests;

public class UiLoopTests
{
    [Fact] public async Task AwaitContinuationReturnsToLoopThread()
    {
        using var loop = new UiLoop(); bool before = false, after = false;
        await loop.RunAsync(async () => { before = loop.IsLoopThread; await Task.Run(() => Thread.Sleep(10)); after = loop.IsLoopThread; });
        Assert.True(before); Assert.True(after);
    }
    [Fact] public async Task ThrowingPostDoesNotKillLoop()
    {
        var err = Console.Error; Console.SetError(TextWriter.Null);
        try
        {
            using var loop = new UiLoop(); loop.Post(() => throw new InvalidOperationException("x"));
            Assert.Equal(42, await loop.InvokeAsync(() => 42));
        }
        finally { Console.SetError(err); }
    }
    [Fact] public async Task RunAsyncPropagatesException()
    {
        using var loop = new UiLoop();
        await Assert.ThrowsAsync<InvalidOperationException>(() => loop.RunAsync(() => throw new InvalidOperationException()));
    }
    [Fact] public async Task PostsRunInOrder()
    {
        using var loop = new UiLoop(); var seen = new List<int>();
        for (var i = 0; i < 100; i++) { var n = i; loop.Post(() => seen.Add(n)); }
        await loop.InvokeAsync(() => 0); Assert.Equal(Enumerable.Range(0, 100), seen);
    }

    [Fact] public async Task DisposeReturnsWithinLimitWhileLoopBusy()
    {
        var loop = new UiLoop(); var started = new ManualResetEventSlim();
        loop.Post(() => { started.Set(); Thread.Sleep(5000); });
        Assert.True(started.Wait(2000));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Task.Run(loop.Dispose);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2.5), sw.Elapsed.ToString());
    }

    [Fact] public async Task SendFromOtherThreadReturnsAndRethrows()
    {
        using var loop = new UiLoop();
        var ctx = await loop.InvokeAsync(() => SynchronizationContext.Current!);
        Assert.NotNull(ctx);
        var ranOnLoop = false;
        await Task.Run(() => ctx.Send(_ => ranOnLoop = loop.IsLoopThread, null));
        Assert.True(ranOnLoop);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Run(() => ctx.Send(_ => throw new InvalidOperationException("boom"), null)));
    }

    [Fact] public async Task CallsAfterDisposeFailFast()
    {
        var loop = new UiLoop();
        var ctx = await loop.InvokeAsync(() => SynchronizationContext.Current!);
        loop.Dispose();
        var work = Task.Run(async () =>
        {
            await Assert.ThrowsAsync<ObjectDisposedException>(() => loop.InvokeAsync(() => 1));
            await Assert.ThrowsAsync<ObjectDisposedException>(() => loop.RunAsync(() => Task.CompletedTask));
            Assert.Throws<ObjectDisposedException>(() => ctx.Send(_ => { }, null));
        });
        Assert.Same(work, await Task.WhenAny(work, Task.Delay(1000)));
        await work;
    }

    [Fact] public async Task DisposeFromLoopThreadDoesNotHang()
    {
        var loop = new UiLoop();
        var task = loop.InvokeAsync(() => { loop.Dispose(); return 1; });
        Assert.Same(task, await Task.WhenAny(task, Task.Delay(2000)));
        Assert.Equal(1, await task);
    }

    [Fact] public async Task InFlightRunAsyncCompletesAfterDispose()
    {
        var loop = new UiLoop(); var started = new TaskCompletionSource();
        var run = loop.RunAsync(async () => { started.SetResult(); await Task.Delay(300); });
        await started.Task;
        loop.Dispose();
        Assert.Same(run, await Task.WhenAny(run, Task.Delay(3000)));
        Assert.True(run.IsCompleted);
    }
}

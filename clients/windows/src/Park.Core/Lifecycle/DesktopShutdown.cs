namespace Park.Core.Lifecycle;

/// <summary>
/// Executes async operations strictly in FIFO order; supports awaiting queue settlement.
/// </summary>
public sealed class SerialExecutor
{
    private readonly Lock _lock = new();
    private Task _tail = Task.CompletedTask;

    public Task Settled
    {
        get { lock (_lock) return _tail; }
    }

    public Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        lock (_lock)
        {
            var next = _tail.ContinueWith(_ => action(), TaskScheduler.Default).Unwrap();
            _tail = next.ContinueWith(_ => { }, TaskScheduler.Default);
            return next;
        }
    }

    public Task RunAsync(Func<Task> action) =>
        RunAsync(async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        });
}

/// <summary>
/// Tracks async native resource teardowns kicked off from synchronous UI Unloaded/Closed callbacks.
/// </summary>
public sealed class PendingDisposals
{
    public static PendingDisposals Instance { get; } = new();

    private readonly Lock _lock = new();
    private readonly HashSet<Task> _pending = [];

    public void Add(Task task)
    {
        if (task.IsCompleted) return;
        lock (_lock)
        {
            _pending.Add(task);
        }
        _ = task.ContinueWith(t =>
        {
            lock (_lock) _pending.Remove(t);
        }, TaskScheduler.Default);
    }

    public async Task DrainAsync()
    {
        while (true)
        {
            Task[] current;
            lock (_lock)
            {
                if (_pending.Count == 0) return;
                current = [.. _pending];
            }
            await Task.WhenAll(current).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Gives pending writes and runtime cleanup a bounded opportunity to finish before process exit.
/// </summary>
public sealed class DesktopShutdown(
    Func<Task> prepare,
    Func<Task> detach,
    Func<Task> flush,
    Func<Task> stop)
{
    public async Task<bool> ExitAsync()
    {
        try
        {
            await CleanUpAsync().WaitAsync(TimeSpan.FromMilliseconds(2500)).ConfigureAwait(false);
        }
        catch
        {
            // A failed or stalled teardown must still allow the window to close.
        }
        return true;
    }

    private async Task CleanUpAsync()
    {
        // Return control to Closing before running teardown on the UI context.
        await Task.Yield();
        await prepare();
        await detach();
        await PendingDisposals.Instance.DrainAsync();
        await flush();
        await stop();
    }
}

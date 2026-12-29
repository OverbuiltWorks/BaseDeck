namespace BaseDeck.UI;

/// <summary>
/// Sends only the newest value to the device (UI thread). Dragging a slider fires many changes; queuing a
/// HID write for each one makes the device lag seconds behind and replay stale values afterwards.
/// </summary>
internal sealed class LatestWriter
{
    private readonly Func<int, Task> _write;
    private int? _pending;
    private bool _running;
    private TaskCompletionSource? _currentDone;
    private TaskCompletionSource? _pendingDone;

    public LatestWriter(Func<int, Task> write) => _write = write;

    /// <summary>True while values are queued or being written.</summary>
    public bool Busy => _running;

    public void Post(int value) => _ = PostAsync(value);

    /// <summary>Queues <paramref name="value"/> (replacing any not-yet-started value) and completes once it or a newer value finishes writing.</summary>
    public Task PostAsync(int value)
    {
        _pending = value;
        _pendingDone ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = _pendingDone.Task;
        if (!_running) _ = DrainAsync();
        return wait;
    }

    private async Task DrainAsync()
    {
        _running = true;
        try
        {
            while (_pending is int v)
            {
                _pending = null;
                _currentDone = _pendingDone;
                _pendingDone = null;
                try { await _write(v); }
                catch (Exception e) { App.Log(e); }
                finally
                {
                    _currentDone?.TrySetResult();
                    _currentDone = null;
                }
            }
        }
        finally
        {
            _running = false;
            _currentDone?.TrySetResult();
            _currentDone = null;
            _pendingDone?.TrySetResult();
            _pendingDone = null;
        }
    }
}

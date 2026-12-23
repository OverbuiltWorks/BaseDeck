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

    public LatestWriter(Func<int, Task> write) => _write = write;

    /// <summary>True while values are queued or being written.</summary>
    public bool Busy => _running;

    public async void Post(int value)
    {
        _pending = value;
        if (_running) return;
        _running = true;
        try
        {
            while (_pending is int v)
            {
                _pending = null;
                try { await _write(v); } catch (Exception e) { App.Log(e); }
            }
        }
        finally { _running = false; }
    }
}

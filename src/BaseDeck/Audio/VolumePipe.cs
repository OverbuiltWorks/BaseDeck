using System.IO;
using System.IO.Pipes;
using System.Text;

namespace BaseDeck.Audio;

/// <summary>
/// Local named pipe (\\.\pipe\NovaLite.Volume, current Windows user only) so other volume UIs —
/// tray mixers and the like — can show and set the headset's real volume, which Windows can't
/// report, and show and change headset status. Newline-delimited flat JSON, UTF-8. See README "Volume pipe".
/// Server → client, one snapshot per message type, kept separately (latest per type):
///   "state"   — volume; sent after every change.
///   "headset" — station link, battery, charging, spare, noise control, sidetone, mic; sent when any field changes.
///   On connect the client gets the latest "state" line, then the latest "headset" line.
/// Client → server:
///   {"type":"set","percent":n}, {"type":"step","delta":n}, {"type":"mute","muted":b} — volume;
///   {"type":"setAnc","mode":"off|transparency|anc"}, {"type":"setSidetone","level":0..3} — answered with a headset line;
///   {"type":"get"} — both snapshots; {"type":"getHeadset"} — the headset snapshot only.
/// </summary>
internal sealed class VolumePipe : IDisposable
{
    private const int MaxClients = 16;
    /// <summary>
    /// Commands one client may have waiting for the UI thread (a flood must not freeze the app). Of those beyond it, the
    /// newest of each kind is kept, so the last volume asked for is the one that stays; steps are dropped.
    /// </summary>
    internal const int MaxQueued = 64;
    private const int MaxLineBytes = 64 * 1024;
    private const int WriteTimeoutMs = 1000;

    /// <summary>Snapshot types, in the order a new client receives them.</summary>
    private static readonly string[] Types = { "state", "headset" };

    private readonly string _name;
    private readonly Action<PipeCommand, Action<string>, Action> _onCommand;
    private readonly CancellationTokenSource _cts = new();
    private int _ctsRefs = 2; // Dispose() + AcceptLoop(); each Serve() adds 1
    private readonly List<Client> _clients = new();
    private readonly Dictionary<string, string> _latest = new();

    /// <param name="onCommand">Gets each command, a callback that sends a "headset" line to that client only, and one to call when the command is done.</param>
    public VolumePipe(string name, Action<PipeCommand, Action<string>, Action> onCommand)
    {
        _name = name;
        _onCommand = onCommand;
        _ = Task.Run(AcceptLoop);
    }

    private void ReleaseCts() { if (Interlocked.Decrement(ref _ctsRefs) == 0) _cts.Dispose(); }

    /// <summary>Send a new snapshot of one message type to every client (latest wins per type and client).</summary>
    public void Publish(string type, string json)
    {
        lock (_latest) _latest[type] = json;
        lock (_clients) foreach (var c in _clients) c.Send(type, json);
    }

    private void SendLatest(Client c, params string[] types)
    {
        lock (_latest)
            foreach (var t in types)
                if (_latest.TryGetValue(t, out var json)) c.Send(t, json);
    }

    private async Task AcceptLoop()
    {
        try
        {
            bool reported = false;
            while (!_cts.IsCancellationRequested)
            {
                NamedPipeServerStream? s = null;
                try
                {
                    s = new NamedPipeServerStream(_name, PipeDirection.InOut, MaxClients,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 4096, 4096);
                    await s.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                    reported = false;
                    Interlocked.Increment(ref _ctsRefs);
                    _ = Serve(s);
                }
                catch (OperationCanceledException) { s?.Dispose(); break; }
                catch (Exception e)
                {
                    s?.Dispose();
                    // Another Windows user's BaseDeck has the pipe, or all connections are taken: keep trying, say so once.
                    if (!reported) { reported = true; App.Log(e); }
                    try { await Task.Delay(1000, _cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            }
        }
        finally { ReleaseCts(); }
    }

    private async Task Serve(NamedPipeServerStream s)
    {
        Client? c = null;
        try
        {
            c = new Client(s, _cts.Token);
            lock (_clients) _clients.Add(c);
            SendLatest(c, Types);
            var buf = new byte[1024];
            using var line = new MemoryStream();
            while (!_cts.IsCancellationRequested && !c.IsClosed)
            {
                int n = await s.ReadAsync(buf, _cts.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    if (line.Length > 0) DispatchLine(c, line);
                    break;
                }
                int pos = 0;
                while (pos < n)
                {
                    int nl = Array.IndexOf(buf, (byte)'\n', pos, n - pos);
                    int chunk = nl >= 0 ? nl - pos : n - pos;
                    if (line.Length + chunk > MaxLineBytes) return; // oversized line: drop client
                    if (chunk > 0) line.Write(buf, pos, chunk);
                    if (nl < 0) break;
                    DispatchLine(c, line);
                    line.SetLength(0);
                    pos = nl + 1;
                }
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException) { }
        finally
        {
            if (c != null)
            {
                lock (_clients) _clients.Remove(c);
                c.Dispose();
            }
            else s.Dispose();
            ReleaseCts();
        }
    }

    private void DispatchLine(Client c, MemoryStream line)
    {
        int len = (int)line.Length;
        if (len == 0) return;
        var raw = line.GetBuffer();
        if (raw[len - 1] == (byte)'\r') len--;
        if (len == 0) return;
        var text = raw.AsSpan(0, len);
        if (text.StartsWith(Encoding.UTF8.Preamble)) text = text[Encoding.UTF8.Preamble.Length..]; // some clients begin with a byte-order mark
        switch (PipeCommand.Parse(text))
        {
            case null: return; // malformed or out of range: ignored
            case PipeCommand.Get: SendLatest(c, Types); return;
            case PipeCommand.GetHeadset: SendLatest(c, "headset"); return;
            case { } cmd:
                if (c.TryEnqueue(cmd)) Run(c, cmd);
                return;
        }
    }

    private void Run(Client c, PipeCommand cmd) =>
        _onCommand(cmd, json => c.Send("headset", json), () => { if (c.Done() is { } next) Run(c, next); });

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _cts.Cancel();
        lock (_clients) { foreach (var c in _clients) c.Dispose(); _clients.Clear(); }
        ReleaseCts();
    }

    /// <summary>One connection: a send loop that writes the newest pending snapshot of each type, in arrival order.</summary>
    private sealed class Client : IDisposable
    {
        private readonly NamedPipeServerStream _s;
        private readonly SemaphoreSlim _signal = new(0, 1);
        private readonly List<(string Type, string Json)> _pending = new();
        private readonly CancellationTokenSource _cts;
        private int _disposed;
        private volatile bool _closed;
        private int _queued;
        private readonly List<PipeCommand> _late = new(); // the newest of each kind that found the queue full; also the lock

        /// <summary>True if the command may run now; otherwise it is kept for later or dropped.</summary>
        public bool TryEnqueue(PipeCommand cmd)
        {
            lock (_late)
            {
                if (_queued < MaxQueued && _late.Count == 0) { _queued++; return true; }
                if (cmd is PipeCommand.StepVolume) return false;
                _late.RemoveAll(c => c.GetType() == cmd.GetType());
                _late.Add(cmd);
                return false;
            }
        }

        /// <summary>A command is done. Returns one that waited, to run in its place.</summary>
        public PipeCommand? Done()
        {
            lock (_late)
            {
                if (_late.Count == 0) { _queued--; return null; } // also after it has hung up: what it asked for last still counts
                var next = _late[0];
                _late.RemoveAt(0);
                return next;
            }
        }

        public bool IsClosed => _closed;

        public Client(NamedPipeServerStream s, CancellationToken serverCt)
        {
            _s = s;
            _cts = CancellationTokenSource.CreateLinkedTokenSource(serverCt);
            _ = Task.Run(SendLoop);
        }

        public void Send(string type, string json)
        {
            if (_closed) return;
            lock (_pending)
            {
                int i = _pending.FindIndex(p => p.Type == type);
                if (i >= 0) _pending[i] = (type, json); else _pending.Add((type, json));
            }
            try { _signal.Release(); } catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { }
        }

        private async Task SendLoop()
        {
            var enc = new UTF8Encoding(false);
            try
            {
                while (!_closed && !_cts.IsCancellationRequested)
                {
                    await _signal.WaitAsync(_cts.Token).ConfigureAwait(false);
                    (string Type, string Json)[] batch;
                    lock (_pending) { batch = _pending.ToArray(); _pending.Clear(); }
                    foreach (var (_, json) in batch)
                    {
                        if (_closed || _cts.IsCancellationRequested) break;
                        var b = enc.GetBytes(json + "\n");
                        using var writeCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                        writeCts.CancelAfter(WriteTimeoutMs);
                        await _s.WriteAsync(b, writeCts.Token).ConfigureAwait(false);
                        await _s.FlushAsync(writeCts.Token).ConfigureAwait(false);
                    }
                }
            }
            catch { }
            finally
            {
                Dispose();
                _signal.Dispose();
                _cts.Dispose();
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            _closed = true;
            try { _cts.Cancel(); } catch { }
            try { _signal.Release(); } catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { }
            try { _s.Dispose(); } catch { }
        }
    }
}

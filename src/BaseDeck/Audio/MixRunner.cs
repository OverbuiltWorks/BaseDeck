namespace BaseDeck.Audio;

/// <summary>What the Mix page shows. <paramref name="Seq"/>: up to which request of the user this already goes.</summary>
internal sealed record MixState(long Seq, bool Reachable, IReadOnlyList<MixApp> Apps, IReadOnlyList<(string Name, string Output)> Elsewhere, IReadOnlyList<string> Closed, bool CanPutBack, string? Problem)
{
    public bool Equals(MixState? o) => o != null && (Seq, Reachable, CanPutBack, Problem) == (o.Seq, o.Reachable, o.CanPutBack, o.Problem) && Apps.SequenceEqual(o.Apps) && Elsewhere.SequenceEqual(o.Elsewhere) && Closed.SequenceEqual(o.Closed);
    public override int GetHashCode() => Seq.GetHashCode();
}

/// <summary>
/// Runs the mix on a thread of its own, which Windows needs for telling about new sounds and which keeps a slow program from
/// holding up the window. It follows the headset's output only while the page is visible, the mix isn't in the middle, or a
/// program is owed its level; otherwise it sleeps. All members can be used from any thread.
/// </summary>
internal sealed class Mixer : IDisposable
{
    /// <summary>Everything is reported by Windows; looking around now and then is only a safety net.</summary>
    private const int LookVisibleMs = 5000, LookMs = 15_000, RetryOwedMs = 60_000, ReadAgainMs = 10_000;
    /// <summary>At most about 30 rounds a second, however fast a slider moves.</summary>
    private const int PauseMs = 30;

    private readonly Func<IMixSystem> _open;
    private readonly string _journal;
    private readonly Thread _thread;
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _lock = new();

    // What is asked for, under _lock.
    private long _seq;
    private int _position;
    private string? _output;
    private bool _visible, _stop, _putBack, _rescan, _lost, _fading;
    private readonly Dictionary<string, MixSide> _sides;
    private readonly HashSet<string> _newSides = [];
    private readonly Dictionary<string, float> _levels = [];

    private MixState? _last;
    private bool _reachable = true;
    private string? _followed;       // the output asked for in the last round
    private IReadOnlyList<(string, string)> _elsewhere = [];
    private int _disposed;

    /// <summary>Something on the page changed (mixer thread).</summary>
    public event Action<MixState>? Changed;

    /// <summary>Counts requests: a state with a lower number is from before the last one.</summary>
    public long Seq { get { lock (_lock) return _seq; } }

    public Mixer(Func<IMixSystem> open, string journal, IReadOnlyDictionary<string, MixSide> sides)
    {
        _open = open;
        _journal = journal;
        _sides = new(sides);
        _thread = new Thread(Run) { IsBackground = true, Name = "Mix" };
        _thread.SetApartmentState(ApartmentState.MTA);
        AppDomain.CurrentDomain.UnhandledException += OnCrash;
        _thread.Start();
    }

    /// <summary>The program is about to end because of an error somewhere: the levels go back all the same.</summary>
    private void OnCrash(object sender, UnhandledExceptionEventArgs e) => Dispose();

    private void Ask(Action change)
    {
        lock (_lock)
        {
            if (_stop) return;
            change();
            _seq++;
            _wake.Set();
        }
    }

    public void Move(int position) => Ask(() => _position = Math.Clamp(position, -100, 100));
    /// <summary>The headset's output, or null when Windows has none.</summary>
    public void SetOutput(string? endpointId) => Ask(() => _output = endpointId);
    public void Show(bool visible) => Ask(() => { _visible = visible; _rescan |= visible; });
    public void SetSide(string key, MixSide side) => Ask(() => { _sides[key] = side; _newSides.Add(key); });
    public void SetLevel(string key, float level) => Ask(() => _levels[key] = level);
    public void PutAllBack() => Ask(() => { _position = 0; _putBack = true; _levels.Clear(); });

    private void OnSignal(MixSignal s)
    {
        lock (_lock)
        {
            if (_stop) return;
            if (s == MixSignal.Sessions) _rescan = true;
            else if (s == MixSignal.Lost) _lost = true;
            else if (s == MixSignal.Ducking) _fading = true;
            _wake.Set();
        }
    }

    private void Run()
    {
        IMixSystem? system = null;
        MixCore? core = null;
        long lookAt = 0, readAt = 0;
        int wait = 0;
        while (true)
        {
            _wake.WaitOne(wait);
            lock (_lock) if (_stop) break;
            try
            {
                if (core == null)
                {
                    system = _open();
                    system.Signal += OnSignal;
                }
                if (core == null || (core.Unread && Environment.TickCount64 >= readAt))
                {
                    core?.Close();
                    core = new MixCore(system!, new MixJournal(_journal), () => Environment.TickCount64);
                    (lookAt, readAt) = (0, Environment.TickCount64 + ReadAgainMs);
                }
                wait = Round(core, ref lookAt);
                if (core.Unread) wait = (int)Math.Clamp(readAt - Environment.TickCount64, 1, wait == Timeout.Infinite ? int.MaxValue : wait);
                Thread.Sleep(PauseMs);
            }
            catch (Exception e)
            {
                App.Log(e);
                _reachable = false;
                wait = LookVisibleMs;
                bool visible;
                lock (_lock) visible = _visible;
                if (visible) Publish(new(Seq, false, [], [], [], core?.HasChanged == true, core?.Problem));
            }
        }
        try { core?.Close(); }
        catch (Exception e) { App.Log(e); }
        try { system?.Dispose(); }
        catch (Exception e) { App.Log(e); }
    }

    /// <summary>Do what was asked for since the last time. Returns how long there is nothing to do.</summary>
    private int Round(MixCore core, ref long lookAt)
    {
        long seq, now = Environment.TickCount64;
        string? output;
        bool visible, putBack, rescan, lost;
        List<(string Key, float Level)> levels;
        lock (_lock)
        {
            (seq, output, visible, putBack, rescan, lost) = (_seq, _output, _visible, _putBack, _rescan, _lost);
            _putBack = _rescan = _lost = false;
            levels = _levels.Select(l => (l.Key, l.Value)).ToList();
            _levels.Clear();
            foreach (var (key, side) in _sides)
                if (_newSides.Contains(key)) core.SetSide(key, side); else core.Chosen.TryAdd(key, side);
            _newSides.Clear();
            core.Position = _position;
            if (_fading) core.Fading();
            _fading = false;
        }
        if (core.Endpoint != null && (lost || core.Endpoint != output)) core.Close();
        if (output != _followed) lookAt = 0;
        _followed = output;
        if (putBack) core.PutAllBack();
        bool looked = false;
        if (core.Endpoint != null)
        {
            if (rescan || core.NeedsRescan || now >= lookAt) { core.Rescan(); lookAt = now + (visible ? LookVisibleMs : LookMs); looked = true; }
            foreach (var (key, level) in levels) core.SetBase(key, level);
            core.Apply();
        }

        bool active = visible || core.Position != 0;
        bool watch = output != null && (active || core.IsOwed(output));
        if (!watch) { core.Close(); _reachable = true; lookAt = 0; }
        else if (core.Endpoint == null && (now >= lookAt || rescan || lost))
        {
            _reachable = core.Watch(output!);
            lookAt = now + (visible ? LookVisibleMs : active ? LookMs : RetryOwedMs);
            looked = true;
        }
        // Right after a change, and when that has settled.
        if (core.Due is { } due && due <= now) core.Settle();

        if (looked && visible) _elsewhere = core.ChatElsewhere();
        if (visible || core.Problem != _last?.Problem)
            Publish(new(seq, _reachable, core.Apps(), _elsewhere, core.ClosedWhileDown(), core.HasChanged, core.Problem));

        if (core.NeedsRescan) return LookVisibleMs;
        // While only a program's return is awaited, Windows' own report is enough.
        long next = watch && (active || core.Endpoint == null) ? lookAt : long.MaxValue;
        if (core.Due is { } later) next = Math.Min(next, later);
        return next == long.MaxValue ? Timeout.Infinite : (int)Math.Clamp(next - Environment.TickCount64, 1, 60_000);
    }

    private void Publish(MixState state)
    {
        if (state.Equals(_last)) return;
        _last = state;
        Changed?.Invoke(state);
    }

    /// <summary>Put every level back and end. Waits for it, but not forever.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        AppDomain.CurrentDomain.UnhandledException -= OnCrash;
        lock (_lock)
        {
            _stop = true;
            _wake.Set();
        }
        if (Thread.CurrentThread == _thread) return;
        if (_thread.Join(3000)) _wake.Dispose();
        else App.Log("The mix didn't end in time; levels are put back at the next start.");
    }
}

using System.Text.Json.Nodes;
using BaseDeck.Device;

namespace BaseDeck.Audio;

public enum BridgeMode
{
    /// <summary>Headset endpoint not present, or the feature is off.</summary>
    Inactive,
    /// <summary>The endpoint has a working volume range: Windows controls it natively, nothing to do.</summary>
    Native,
    /// <summary>Endpoint volume is fixed, but Windows keeps the slider value: mirror it onto the base station.</summary>
    Mirror,
    /// <summary>Windows can't hold any slider value (the case on 12E0): volume keys drive the base station.</summary>
    Keys,
}

/// <summary>
/// Gives Windows its volume control back. The base station's USB volume control reports a
/// 0 dB..0 dB range, so Windows' own volume does nothing to the headset. This maps Windows
/// volume input onto the base station's hardware volume (the knob's control) — no virtual
/// audio device, no driver. Also owns the "current headset volume" used by the app's sliders.
///
/// Safety rules: nothing is changed until the real volume has been read from the base station,
/// everything stops when the base station goes, and a slider that might not be a volume slider
/// can only raise the volume a little at a time.
/// Everything here runs on the UI thread, except the send loop and where noted.
/// </summary>
internal sealed class VolumeBridge : IDisposable
{
    internal const int KeyStep = 2;          // raw steps per volume-key press or wheel notch (28 over the range)
    internal const int UncertainRise = 10;   // percent: the most one reading of an unknown slider may raise the volume
    private const int SettleMs = 1000;       // ignore Windows' own notifications this long after attaching

    private readonly Func<int, Task> _setRaw;
    private readonly IAudioSystem _audio;
    private readonly IVolumeInput? _input;
    private readonly Action<Action> _post;
    private readonly VolumePipe? _pipe;
    private IAudioEndpoint? _endpoint;
    private volatile string? _endpointId;
    private volatile bool _isDefault;
    private volatile bool _lastMuted;
    private volatile bool _known;            // the real volume has been read since the base station connected
    private volatile BridgeMode _mode = BridgeMode.Inactive;

    private int _raw = NovaProDevice.VolumeSteps; // 0 = max … 56 = min; only meaningful while _known
    private int _rawPending = -1;
    private int _rawSent = -1;
    private long _lastLocalChange = -10_000;  // TickCount64 of the last change BaseDeck itself made
    private long _attachedAt;
    private int _refreshQueued;
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _sendLoop;
    private volatile bool _disposed;

    public BridgeMode Mode => _mode;
    public bool Enabled { get; private set; }

    /// <summary>Windows plays through the headset (multimedia role).</summary>
    public bool IsDefault => _isDefault;
    /// <summary>Windows lists the headset as a sound output.</summary>
    public bool HasOutput => _endpointId != null;

    /// <summary>Is the headset's volume known (base station connected and read)?</summary>
    public bool Known => _known;

    /// <summary>Headset volume in percent (base-station hardware volume); 0 until it is known.</summary>
    public int Percent => _known ? RawToPercent(_raw) : 0;

    /// <summary>Volume changed from any source (knob, keys, app slider): percent.</summary>
    public event Action<int>? LevelChanged;
    /// <summary>Volume was changed outside the app's own sliders: show an on-screen level (percent).</summary>
    public event Action<int>? ShowLevel;
    /// <summary>The endpoint, its mute or the mode changed.</summary>
    public event Action? StateChanged;
    /// <summary>A headset command from a pipe client, with a callback that answers that client.</summary>
    public event Func<PipeCommand, Action<string>, Task>? HeadsetCommand;

    /// <param name="post">Runs an action on the UI thread.</param>
    public VolumeBridge(Func<int, Task> setRawVolume, IAudioSystem audio, IVolumeInput? input, string? pipeName, Action<Action> post)
    {
        _setRaw = setRawVolume;
        _audio = audio;
        _post = post;
        _audio.DevicesChanged += QueueRefresh;
        _audio.DefaultOutputChanged += OnDefaultChanged;
        _input = input;
        if (_input != null)
        {
            _input.Active = () => Capturing;
            _input.Stepped += louder => Post(() => Step(-louder));
            _input.SliderMoved += (p, trusted) => Post(() => ApplySlider(p, trusted));
        }
        _sendLoop = Task.Run(SendLoop);
        if (pipeName != null) _pipe = new VolumePipe(pipeName, (cmd, reply, done) => Post(() => _ = RunPipeCommandAsync(cmd, reply, done)));
    }

    private void Post(Action action)
    {
        if (!_disposed) _post(() => { if (!_disposed) action(); });
    }

    /// <summary>BaseDeck can set this endpoint's volume and Windows can't.</summary>
    private bool Controls => _mode == BridgeMode.Keys && _known;

    /// <summary>Volume keys and sliders are BaseDeck's: only while the headset is what's playing (any thread).</summary>
    private bool Capturing => !_disposed && _isDefault && Controls;

    private void RaiseLevel() { LevelChanged?.Invoke(Percent); Publish(); }
    private void RaiseState() { _input?.ActiveChanged(); StateChanged?.Invoke(); Publish(); }

    // ---- Pipe -------------------------------------------------------------------------------

    /// <summary>
    /// Push the real volume to pipe clients, if anything changed. Repeating it could start a loop with a client
    /// that answers by setting Windows' volume; a command is always answered.
    /// </summary>
    private void Publish(bool always = false)
    {
        var json = StateJson();
        if (!always && json == _lastState) return;
        _lastState = json;
        _pipe?.Publish("state", json);
    }
    private string? _lastState;

    private string StateJson() => new JsonObject
    {
        ["type"] = "state",
        ["version"] = 1,
        ["active"] = Controls,        // BaseDeck controls this endpoint's volume
        ["isDefault"] = _isDefault,   // it is the default output (multimedia role)
        ["endpointId"] = _endpointId,
        ["endpointName"] = _endpoint?.Name,
        ["percent"] = Percent,
        ["muted"] = IsMuted,
    }.ToJsonString();

    /// <summary>Push a new "headset" snapshot to pipe clients.</summary>
    public void PublishHeadset(string json) { if (!_disposed) _pipe?.Publish("headset", json); }

    private async Task RunPipeCommandAsync(PipeCommand cmd, Action<string> reply, Action done)
    {
        try { await OnPipeCommandAsync(cmd, reply); }
        catch (Exception ex) { App.Log(ex); }
        finally { done(); }
    }

    internal Task OnPipeCommandAsync(PipeCommand cmd, Action<string> reply)
    {
        if (_disposed) return Task.CompletedTask;
        // Headset commands don't depend on Windows' audio device and await HID completion so VolumePipe backpressure applies.
        if (cmd is PipeCommand.SetNoise or PipeCommand.SetSidetone)
            return HeadsetCommand is { } handler ? InvokeHeadsetCommandAsync(handler, cmd, reply) : Task.CompletedTask;
        OnPipeCommand(cmd, reply);
        return Task.CompletedTask;
    }

    private static async Task InvokeHeadsetCommandAsync(Func<PipeCommand, Action<string>, Task> handler, PipeCommand cmd, Action<string> reply)
    {
        foreach (Func<PipeCommand, Action<string>, Task> sub in handler.GetInvocationList())
            await sub(cmd, reply);
    }

    internal void OnPipeCommand(PipeCommand cmd, Action<string> reply)
    {
        if (_disposed) return;
        // Headset commands don't depend on Windows' audio device.
        if (cmd is PipeCommand.SetNoise or PipeCommand.SetSidetone) { _ = OnPipeCommandAsync(cmd, reply); return; }
        if (!Controls || (cmd.EndpointId != null && cmd.EndpointId != _endpointId)) { Publish(always: true); return; }
        switch (cmd)
        {
            case PipeCommand.SetVolume s: SetPercent(s.Percent); break;
            case PipeCommand.Mute m: SetMuted(m.Muted); break;
            case PipeCommand.StepVolume { Delta: var delta }:
            {
                int next = PercentToRaw(Percent + delta);
                if (delta != 0 && next == _raw) next = _raw - Math.Sign(delta); // always move at least one hardware step
                SetRaw(next, unmute: delta > 0);
                break;
            }
        }
        Publish(always: true);
    }

    // ---- Volume -----------------------------------------------------------------------------

    public static int RawToPercent(int raw) =>
        (int)Math.Round((1 - Math.Clamp(raw, 0, NovaProDevice.VolumeSteps) / (double)NovaProDevice.VolumeSteps) * 100);
    public static int PercentToRaw(int percent) =>
        (int)Math.Round((100 - Math.Clamp(percent, 0, 100)) / 100.0 * NovaProDevice.VolumeSteps);

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        Enabled = enabled;
        Refresh();
    }

    private void SetRaw(int raw, bool unmute)
    {
        if (_disposed || !_known) return; // never guess: the first change would be a jump to who knows where
        _raw = Math.Clamp(raw, 0, NovaProDevice.VolumeSteps);
        Queue(_raw);
        if (unmute) Unmute();
        MirrorToWindows();
        RaiseLevel();
    }

    /// <summary>Set headset volume from a slider or a pipe client. Only turning it up unmutes: going down mustn't bring sound back.</summary>
    public void SetPercent(int percent) => SetRaw(PercentToRaw(percent), unmute: PercentToRaw(percent) < _raw);

    /// <summary>Step the volume from keys or wheel. Negative raw delta = louder.</summary>
    private void Step(int rawDelta)
    {
        if (!Capturing || rawDelta == 0) return;
        SetRaw(_raw + rawDelta, unmute: rawDelta < 0);
        ShowLevel?.Invoke(Percent);
    }

    /// <summary>What to do with a slider reading: one that may not be a volume slider can't make a sudden jump up.</summary>
    internal static int LimitRise(int current, int requested, bool trusted) =>
        trusted ? requested : Math.Min(requested, current + UncertainRise);

    private void ApplySlider(int percent, bool trusted)
    {
        if (!Capturing) return;
        if (!trusted)
        {
            // The same reading again: that slider didn't move, so something else caused this, maybe a pipe client
            // answering our own last change. Raising step by step each time would end at full volume.
            long now = Environment.TickCount64;
            bool still = percent == _unsurePercent && now - _unsureAt < 1000;
            (_unsurePercent, _unsureAt) = (percent, now);
            if (still) return;
        }
        SetPercent(LimitRise(Percent, percent, trusted));
        ShowLevel?.Invoke(Percent);
    }

    private int _unsurePercent = -1;
    private long _unsureAt;

    /// <summary>Windows' mute on the headset endpoint (it does stick, unlike its volume).</summary>
    public bool IsMuted => !_disposed && _endpoint?.Muted == true;

    public void ToggleMute() => SetMuted(!IsMuted);

    private void SetMuted(bool muted)
    {
        if (_disposed || _endpoint == null) return;
        if (_endpoint.SetMuted(muted)) _lastMuted = muted;
        RaiseState();
    }

    /// <summary>Windows mutes the headset when a slider reaches 0; turning volume back up should unmute it.</summary>
    private void Unmute()
    {
        if (_endpoint?.Muted == true && _endpoint.SetMuted(false)) _lastMuted = false;
    }

    private void MirrorToWindows()
    {
        if (_mode == BridgeMode.Mirror) _endpoint?.SetLevel(Percent / 100f);
    }

    /// <summary>True shortly after BaseDeck changed the volume itself: a device read may still show the old value.</summary>
    private bool ChangedLocallyRecently =>
        Volatile.Read(ref _rawPending) >= 0 || Environment.TickCount64 - Interlocked.Read(ref _lastLocalChange) < 800;

    /// <summary>
    /// Volume read from the base station: raw 0 = max … 56 = min. A difference means the headset dial or the
    /// base-station knob moved it. The first reading after connecting only sets the starting point.
    /// </summary>
    public void OnHardwareVolume(int raw)
    {
        if (_disposed || raw < 0 || raw > NovaProDevice.VolumeSteps) return; // not a volume: don't act on it
        bool first = !_known;
        if (!first && (ChangedLocallyRecently || raw == _raw)) return;
        int before = Volatile.Read(ref _rawSent); // what the hardware had, which isn't _raw if the last change failed to reach it
        _raw = raw;
        Volatile.Write(ref _rawSent, raw);
        _known = true;
        if (!first && raw < before) Unmute(); // knob turned up
        MirrorToWindows();
        RaiseLevel();
        if (first) RaiseState(); else ShowLevel?.Invoke(Percent);
    }

    /// <summary>The base station is gone: its volume is unknown until it is read again.</summary>
    public void OnHardwareGone()
    {
        if (_disposed || !_known) return;
        _known = false;
        Interlocked.Exchange(ref _rawPending, -1);
        Volatile.Write(ref _rawSent, -1);
        RaiseState();
    }

    // ---- Windows endpoint -------------------------------------------------------------------

    /// <summary>Windows announces one plug or unplug as a burst of changes: look once, after it.</summary>
    private void QueueRefresh()
    {
        if (_disposed || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        _ = Task.Delay(300).ContinueWith(_ => { Interlocked.Exchange(ref _refreshQueued, 0); Post(Refresh); }, TaskScheduler.Default);
    }

    private void OnDefaultChanged(string? id)
    {
        _isDefault = id != null && id == _endpointId;
        Post(RaiseState);
    }

    /// <summary>Re-detect the endpoint and its behaviour.</summary>
    public void Refresh()
    {
        if (_disposed) return;
        var fresh = _audio.FindHeadsetOutput();
        if (fresh != null && _endpoint != null && fresh.Id == _endpoint.Id && _endpoint.Level != null && Enabled == (_mode is BridgeMode.Keys or BridgeMode.Mirror))
        {
            fresh.Dispose(); // some other device came or went: ours is still there and set up
            _isDefault = _audio.IsDefaultOutput(_endpoint.Id);
            RaiseState();
            return;
        }

        Detach();
        _endpoint = fresh;
        _endpointId = fresh?.Id;
        _isDefault = fresh != null && _audio.IsDefaultOutput(fresh.Id);
        if (fresh != null)
        {
            _lastMuted = fresh.Muted == true;
            _mode = Classify(fresh);
            _attachedAt = Environment.TickCount64;
            fresh.Changed += OnEndpointChanged;
            MirrorOnAttach();
        }
        RaiseState();
    }

    private void MirrorOnAttach() { if (_known) MirrorToWindows(); }

    private BridgeMode Classify(IAudioEndpoint e)
    {
        if (e.Range is not { } range || e.Level is not float level) return BridgeMode.Inactive;
        if (range.MaxDb - range.MinDb >= 0.01f) return BridgeMode.Native;
        if (!Enabled) return BridgeMode.Inactive;
        // Does Windows hold a slider value even though the hardware ignores it? (Not on 12E0 firmware.)
        float probe = level > 0.5f ? level - 0.03f : level + 0.03f;
        e.SetLevel(probe);
        bool holds = e.Level is float now && Math.Abs(now - probe) < 0.005f;
        e.SetLevel(level);
        return holds ? BridgeMode.Mirror : BridgeMode.Keys;
    }

    /// <summary>System thread.</summary>
    private void OnEndpointChanged(EndpointChange c)
    {
        if (_disposed) return;
        bool muteChanged = c.Muted != _lastMuted;
        _lastMuted = c.Muted;
        if (c.Own) return;
        if (muteChanged) { Post(RaiseState); return; }
        if (_mode == BridgeMode.Keys)
        {
            // Windows can't hold the value it was given; find out what the user asked for.
            if (Capturing) _input?.Poke();
            Post(() => Publish());
        }
        else if (_mode == BridgeMode.Mirror && float.IsFinite(c.Level))
        {
            int percent = (int)Math.Round(Math.Clamp(c.Level, 0f, 1f) * 100);
            Post(() =>
            {
                // Just after a device appears Windows restores its stored level, often 100%: that isn't the user.
                if (_mode != BridgeMode.Mirror || !_known || Environment.TickCount64 - _attachedAt < SettleMs) { MirrorOnAttach(); return; }
                if (PercentToRaw(percent) == _raw) return;
                _raw = PercentToRaw(percent);
                Queue(_raw);
                RaiseLevel();
            });
        }
    }

    // ---- Sending ----------------------------------------------------------------------------

    /// <summary>Latest-value-wins: rapid changes collapse into a few device writes.</summary>
    private void Queue(int raw)
    {
        if (_disposed) return;
        Interlocked.Exchange(ref _lastLocalChange, Environment.TickCount64);
        Interlocked.Exchange(ref _rawPending, raw);
        try { _signal.Release(); } catch (Exception e) when (e is SemaphoreFullException or ObjectDisposedException) { /* already signalled or shutting down */ }
    }

    private async Task SendLoop()
    {
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                await _signal.WaitAsync(_cts.Token).ConfigureAwait(false);
                int r = Volatile.Read(ref _rawPending);
                if (r < 0) continue;
                try
                {
                    if (r != Volatile.Read(ref _rawSent))
                    {
                        await _setRaw(r).ConfigureAwait(false);
                        Volatile.Write(ref _rawSent, r);
                        Interlocked.Exchange(ref _lastLocalChange, Environment.TickCount64);
                    }
                }
                catch (Exception e)
                {
                    // Not applied: let the next reading from the base station correct what is shown.
                    Interlocked.Exchange(ref _lastLocalChange, -10_000);
                    if (e is not (OperationCanceledException or ObjectDisposedException)) App.Log(e);
                }
                // Done, unless a newer value arrived meanwhile (it has its own signal).
                Interlocked.CompareExchange(ref _rawPending, -1, r);
            }
        }
        catch (OperationCanceledException) { }
    }

    private void Detach()
    {
        _mode = BridgeMode.Inactive;
        _lastMuted = false;
        if (_endpoint == null) return;
        _endpoint.Changed -= OnEndpointChanged;
        _endpoint.Dispose();
        _endpoint = null;
        _endpointId = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _audio.DevicesChanged -= QueueRefresh;
        _audio.DefaultOutputChanged -= OnDefaultChanged;
        _input?.Dispose();
        _pipe?.Dispose();
        Detach();
        _ = _sendLoop.ContinueWith(_ => { _signal.Dispose(); _cts.Dispose(); }, TaskScheduler.Default);
    }
}

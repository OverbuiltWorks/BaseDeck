namespace BaseDeck.Sound;

internal enum VoiceState { Off, Starting, On, NoMicrophone, NoCable, Blocked, InUse, Trouble }

/// <summary>
/// Keeps the voice going while the switch is on: opens the devices, passes the sound on, and when something is in the way
/// says what and tries again by itself. While it is off there is no thread and no open device. Call it from one thread.
/// </summary>
internal sealed class VoiceEngine(IVoiceDevices devices) : IDisposable
{
    private Run? _run, _last;

    /// <summary>For the tests: how much shorter all waits are.</summary>
    internal double Hurry { get; init; } = 1;

    /// <summary>State, or whether the voice is processed, has changed (any thread).</summary>
    public event Action? Changed;

    public VoiceState State => _run?.State ?? VoiceState.Off;
    /// <summary>The processing failed, so the microphone is passed on as it is.</summary>
    public bool Plain => _run is { State: VoiceState.On, Pipe.Failure: not null };
    /// <summary>The devices in use, while it is on.</summary>
    public SoundDevice? Microphone => _run?.Microphone;
    public SoundDevice? Output => _run?.Output;
    internal VoicePipe? Pipe => _run?.Pipe;

    public void Start(string? microphone, string? output, VoiceSettings settings)
    {
        _run?.End();
        _run = new Run(this, devices, microphone, output, settings);
        _run.Begin(after: _last);
        _last = _run;
        Changed?.Invoke();
    }

    public void Stop()
    {
        if (_run == null) return;
        _run.End();
        _run = null;
        Changed?.Invoke();
    }

    /// <summary>Other settings from the next 10 ms on.</summary>
    public void Use(VoiceSettings settings) => _run?.Use(settings);

    /// <summary>Something was plugged in or out: no need to wait any longer.</summary>
    public void DevicesChanged() => _run?.Wake();

    public (float Before, float After) TakeLevels() => _run?.Pipe?.TakeLevels() ?? default;

    /// <summary>Ends it and waits, a second at most, until the microphone is closed.</summary>
    public void Dispose()
    {
        Stop();
        _last?.Wait(1000);
    }

    /// <summary>From switching on to switching off, on a thread of its own. After End() it reports nothing any more.</summary>
    private sealed class Run(VoiceEngine owner, IVoiceDevices devices, string? microphoneId, string? outputId, VoiceSettings settings)
    {
        private readonly object _signalLock = new();
        private readonly ManualResetEvent _end = new(false);
        private readonly AutoResetEvent _wake = new(false);
        private bool _handlesDisposed;
        private volatile VoiceSettings _settings = settings;
        private volatile VoiceChain? _chain;
        private volatile VoicePipe? _pipe;
        private volatile VoiceState _state = VoiceState.Starting;
        private volatile bool _ended;
        private Thread? _thread;

        public VoiceState State => _state;
        public VoicePipe? Pipe => _pipe;
        public SoundDevice? Microphone { get; private set; }
        public SoundDevice? Output { get; private set; }

        /// <param name="after">The one before closes its devices first.</param>
        public void Begin(Run? after)
        {
            _thread = new Thread(() =>
            {
                try
                {
                    after?.Wait(3000);
                    after = null;
                    Loop();
                }
                finally { DisposeHandles(); }
            }) { IsBackground = true, Name = "Voice" };
            _thread.Start();
        }

        public void Use(VoiceSettings s) { _settings = s; if (_chain is { } c) c.Settings = s; }
        public void Wake() { lock (_signalLock) if (!_handlesDisposed) _wake.Set(); }
        public void End() { _ended = true; lock (_signalLock) if (!_handlesDisposed) _end.Set(); }
        public void Wait(int ms) => _thread?.Join(ms);

        private void DisposeHandles()
        {
            lock (_signalLock)
            {
                if (_handlesDisposed) return;
                _handlesDisposed = true;
                _end.Dispose();
                _wake.Dispose();
            }
        }

        private void Loop()
        {
            // How long to wait after the first failure, the second, …; a change of devices ends the wait.
            int[] waits = [300, 1000, 2000, 5000, 10_000, 30_000];
            for (int failures = 0; !_ended; failures++)
            {
                VoiceState problem;
                long since = Environment.TickCount64;
                try { problem = Carry(); }
                catch (SoundDeviceException e)
                {
                    problem = e.Problem switch { SoundProblem.Blocked => VoiceState.Blocked, SoundProblem.InUse => VoiceState.InUse, SoundProblem.Gone => VoiceState.Starting, _ => VoiceState.Trouble };
                    if (problem == VoiceState.Trouble) App.Log("Voice: " + e.Message);
                }
                catch (Exception e) { App.Log(e); problem = VoiceState.Trouble; }
                finally { _pipe = null; }
                if (_ended) return;

                if (_state == VoiceState.On && Environment.TickCount64 - since > 10_000 * owner.Hurry) failures = 0; // it worked for a while
                // A device that is just gone is usually back at once, after sleep for example. Say so only when it isn't.
                if (problem == VoiceState.Starting && failures >= 1) problem = VoiceState.Trouble;
                Report(problem);
                int wait = problem switch
                {
                    VoiceState.NoMicrophone or VoiceState.NoCable => 30_000, // Windows tells when one comes
                    VoiceState.Blocked or VoiceState.InUse => 5000,          // but not about these
                    _ => waits[Math.Min(failures, waits.Length - 1)],
                };
                if (WaitHandle.WaitAny([_end, _wake], (int)(wait * owner.Hurry)) != 1) continue;
                // One device arrives as a flood of messages, and needs a moment.
                do { if (_end.WaitOne((int)(500 * owner.Hurry))) return; } while (_wake.WaitOne(0));
                failures = -1;
            }
        }

        /// <summary>Opens both devices and passes sound on until it is ended or something fails. Returns what is missing.</summary>
        private VoiceState Carry()
        {
            var to = VoiceDevices.Output(devices.Outputs(), outputId);
            if (to == null) return VoiceState.NoCable;
            var from = VoiceDevices.Microphone(devices.Microphones(), microphoneId);
            if (from == null) return VoiceState.NoMicrophone;
            Exception? broken = null;
            try { _chain = new VoiceChain(_settings); }
            catch (Exception e) { App.Log(e); broken = e; _chain = null; }

            using var boost = devices.BoostThread();
            using var output = devices.OpenOutput(to.Id);
            if (_ended) return VoiceState.Off;
            using var microphone = devices.OpenMicrophone(from.Id);
            var pipe = new VoicePipe(microphone, output, _chain, () => Environment.TickCount64, broken);
            if (_chain is { } c) c.Settings = _settings; // may have changed meanwhile
            (Microphone, Output) = (from, to);
            _pipe = pipe;
            bool plain = broken != null;
            WaitHandle[] any = [_end, microphone.Ready, output.Ready];
            while (!_ended)
            {
                WaitHandle.WaitAny(any, 500);
                pipe.Pump();
                if (pipe.Flowing) Report(VoiceState.On);
                if (plain || pipe.Failure is not { } failure) continue;
                plain = true;
                App.Log(failure);
                if (!_ended) owner.Changed?.Invoke();
            }
            return VoiceState.Off;
        }

        private void Report(VoiceState state)
        {
            if (_state == state || _ended) return;
            _state = state;
            owner.Changed?.Invoke();
        }
    }
}

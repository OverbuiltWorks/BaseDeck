namespace BaseDeck.Sound;

internal enum TestState { Empty, Recording, Ready, PlayingBefore, PlayingAfter }

/// <summary>
/// Records a few seconds of the microphone in memory and plays them on the headset, with and without the processing.
/// Never written to disk, and gone after <see cref="Forget"/>. Call it from one thread.
/// </summary>
internal sealed class HearYourself(IVoiceDevices devices) : IDisposable
{
    public const int Seconds = 8;
    private const int Rate = VoiceChain.Rate, Shortest = Rate / 2;
    /// <summary>Playback is turned down to at most this: average level of the loud parts, and highest peak.</summary>
    internal const float LoudestAverage = 0.1f, LoudestPeak = 0.5f;

    private sealed class Job
    {
        private readonly object _endLock = new();
        private bool _disposed;
        public readonly ManualResetEvent End = new(false);
        public volatile bool Ended;
        public Thread? Thread;
        public void Stop() { Ended = true; lock (_endLock) if (!_disposed) End.Set(); }
        public void DisposeEnd() { lock (_endLock) { if (_disposed) return; _disposed = true; End.Dispose(); } }
    }

    private readonly object _lock = new();
    private Job? _job;
    private Thread? _lastThread;
    private float[]? _before, _after;
    private VoiceSettings? _madeWith;
    private float _peakBefore;
    private volatile int _done, _all = 1;

    /// <summary>State or problem has changed (any thread).</summary>
    public event Action? Changed;
    public TestState State { get; private set; }
    /// <summary>Why the last recording or playback didn't work.</summary>
    public VoiceState? Problem { get; private set; }
    /// <summary>The headset's output wasn't there to play on.</summary>
    public bool NoHeadset { get; private set; }
    /// <summary>Nothing can be heard in the recording: a muted microphone, for example.</summary>
    public bool Silent { get; private set; }
    /// <summary>How far the recording or playback is, 0 to 1.</summary>
    public double Progress => Math.Clamp(_done / (double)_all, 0, 1);
    public float TakeLevel() => Interlocked.Exchange(ref _peakBefore, 0);

    public void Record(string? microphoneId) => Begin(TestState.Recording, job =>
    {
        var from = VoiceDevices.Microphone(devices.Microphones(), microphoneId);
        if (from == null) { Finish(job, TestState.Empty, VoiceState.NoMicrophone); return; }
        var sound = new float[Seconds * Rate];
        int have = 0;
        _all = sound.Length;
        using (devices.BoostThread())
        using (var microphone = devices.OpenMicrophone(from.Id))
        {
            WaitHandle[] any = [job.End, microphone.Ready];
            for (long heard = Environment.TickCount64; have < sound.Length && !job.Ended;)
            {
                WaitHandle.WaitAny(any, 500);
                for (int n; (n = microphone.Read(sound.AsSpan(have, Math.Min(480, sound.Length - have)))) > 0; heard = Environment.TickCount64)
                {
                    var part = sound.AsSpan(have, n);
                    for (int i = 0; i < n; i++) part[i] = float.IsFinite(part[i]) ? Math.Clamp(part[i], -1, 1) : 0;
                    _peakBefore = MathF.Max(_peakBefore, VoiceChain.Peak(part));
                    _done = have += n;
                }
                if (Environment.TickCount64 - heard > 2000) throw new SoundDeviceException(SoundProblem.Gone, "The microphone sends no sound.");
            }
        }
        lock (_lock)
        {
            if (_job != job) return;
            (_before, _after, _madeWith) = (have >= Shortest ? sound[..have] : null, null, null);
            Silent = VoiceChain.Peak(sound.AsSpan(0, have)) < 0.001f; // -60 dB, quieter than any room with a voice in it
        }
        Finish(job, have >= Shortest ? TestState.Ready : TestState.Empty);
    });

    /// <summary>Plays the recording as it is, or as it sounds with these settings.</summary>
    public void Play(bool processed, VoiceSettings settings)
    {
        if (_before == null) return;
        Begin(processed ? TestState.PlayingAfter : TestState.PlayingBefore, job =>
        {
            float[]? before, after;
            lock (_lock) { before = _before; after = _madeWith == settings ? _after : null; }
            if (before == null) { Finish(job, TestState.Empty); return; }
            if (after == null)
            {
                after = Process(before, settings);
                lock (_lock) if (_before == before) (_after, _madeWith) = (after, settings);
            }
            // One volume for both, so that they can be compared.
            float volume = MathF.Min(Volume(before), Volume(after));
            var headset = devices.Outputs().FirstOrDefault(d => d.IsHeadset);
            if (headset == null) { Finish(job, TestState.Ready, noHeadset: true); return; }

            var sound = processed ? after : before;
            _all = sound.Length;
            var part = new float[480];
            using (devices.BoostThread())
            using (var output = devices.OpenOutput(headset.Id))
            {
                WaitHandle[] any = [job.End, output.Ready];
                int at = 0;
                // The silence at the end lets the last of it be heard before the output is closed.
                for (long played = Environment.TickCount64; at < sound.Length + Rate / 10 && !job.Ended;)
                {
                    WaitHandle.WaitAny(any, 500);
                    for (int room = output.Room; room > 0 && at < sound.Length + Rate / 10; played = Environment.TickCount64)
                    {
                        int n = Math.Min(room, part.Length);
                        for (int i = 0; i < n; i++) part[i] = at + i < sound.Length ? sound[at + i] * volume : 0;
                        output.Write(part.AsSpan(0, n));
                        room -= n;
                        _done = at += n;
                    }
                    if (Environment.TickCount64 - played > 2000) throw new SoundDeviceException(SoundProblem.Gone, "The headset takes no sound.");
                }
            }
            Finish(job, TestState.Ready);
        });
    }

    /// <summary>Ends a recording, keeping what there is, or a playback.</summary>
    public void Stop() => _job?.Stop();

    /// <summary>Ends whatever runs and lets go of the recording.</summary>
    public void Forget()
    {
        lock (_lock)
        {
            _job?.Stop();
            _job = null;
            (_before, _after, _madeWith, Problem, NoHeadset) = (null, null, null, null, false);
            if (State == TestState.Empty) return;
            State = TestState.Empty;
        }
        Changed?.Invoke();
    }

    public void Dispose()
    {
        Thread? thread;
        lock (_lock)
        {
            thread = _lastThread;
            _lastThread = null;
            _job?.Stop();
            _job = null;
            (_before, _after, _madeWith, Problem, NoHeadset) = (null, null, null, null, false);
            State = TestState.Empty;
        }
        thread?.Join(1000);
    }

    internal static float[] Process(float[] sound, VoiceSettings settings)
    {
        // The processing is a little late: feed it that much silence at the end, and leave out the start.
        var chain = new VoiceChain(settings);
        int late = VoiceChain.DelayWith(settings);
        var padded = new float[(sound.Length + late + VoiceChain.Frame - 1) / VoiceChain.Frame * VoiceChain.Frame];
        sound.CopyTo(padded, 0);
        for (int i = 0; i < padded.Length; i += VoiceChain.Frame) chain.Process(padded.AsSpan(i, VoiceChain.Frame));
        return padded[late..(late + sound.Length)];
    }

    /// <summary>1, or less for a recording that would be loud in the headset.</summary>
    internal static float Volume(float[] sound)
    {
        var levels = Enumerable.Range(0, sound.Length / 480).Select(i => VoiceChain.Rms(sound.AsSpan(i * 480, 480))).Order().ToArray();
        float loud = levels.Length == 0 ? 0 : levels[(int)(levels.Length * 0.95)], peak = VoiceChain.Peak(sound);
        return MathF.Min(1, MathF.Min(LoudestAverage / MathF.Max(loud, 1e-6f), LoudestPeak / MathF.Max(peak, 1e-6f)));
    }

    private void Begin(TestState state, Action<Job> work)
    {
        var job = new Job();
        lock (_lock)
        {
            var before = _lastThread;
            _job?.Stop();
            _job = job;
            (State, Problem, NoHeadset, _done) = (state, null, false, 0);
            job.Thread = new Thread(() =>
            {
                try
                {
                    before?.Join(3000);
                    if (!job.Ended) work(job);
                    else Finish(job, _before != null ? TestState.Ready : TestState.Empty);
                }
                catch (Exception e)
                {
                    var problem = (e as SoundDeviceException)?.Problem switch { SoundProblem.Blocked => VoiceState.Blocked, SoundProblem.InUse => VoiceState.InUse, SoundProblem.Gone => VoiceState.NoMicrophone, _ => VoiceState.Trouble };
                    bool playing = state != TestState.Recording;
                    if (playing) problem = VoiceState.Trouble;
                    if (problem == VoiceState.Trouble) App.Log(e);
                    Finish(job, _before != null ? TestState.Ready : TestState.Empty, problem, noHeadset: playing);
                }
                finally { job.DisposeEnd(); }
            }) { IsBackground = true, Name = "Hear yourself" };
            _lastThread = job.Thread;
            job.Thread.Start();
        }
        Changed?.Invoke();
    }

    /// <summary>One that has been replaced by another says nothing any more.</summary>
    private void Finish(Job job, TestState state, VoiceState? problem = null, bool noHeadset = false)
    {
        lock (_lock)
        {
            if (_job != job) return;
            (State, Problem, NoHeadset) = (state, problem, noHeadset);
        }
        Changed?.Invoke();
    }
}

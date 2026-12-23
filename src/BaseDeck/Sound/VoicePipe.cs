namespace BaseDeck.Sound;

/// <summary>
/// Microphone, processing, buffer, cable: moves what is there each time it is asked to. One thread does all of it, since
/// the work for 10 ms of sound takes a small part of a millisecond. Allocates nothing after the constructor.
/// </summary>
internal sealed class VoicePipe(IMicrophoneStream microphone, IOutputStream output, VoiceChain? chain, Func<long> clockMs, Exception? broken = null)
{
    /// <summary>Windows delivers silence too, so a device that says nothing for this long has stopped working.</summary>
    private const int DeadAfterMs = 2000;

    private readonly float[] _frame = new float[VoiceChain.Frame], _plain = new float[VoiceChain.Frame];
    private readonly DriftBuffer _buffer = new();
    private VoiceChain? _chain = chain;
    private int _have;
    private long _heard = clockMs(), _played = clockMs();
    private float _before, _after;

    public DriftBuffer Buffer => _buffer;
    /// <summary>The microphone has sent something: an open one may still stay mute.</summary>
    public bool Flowing { get; private set; }
    /// <summary>Why the plain microphone is passed on instead of the processed one.</summary>
    public Exception? Failure { get; private set; } = broken;

    public void Pump()
    {
        long now = clockMs();
        for (int n; (n = microphone.Read(_frame.AsSpan(_have))) > 0;)
        {
            _heard = now;
            _have += n;
            if (_have < _frame.Length) continue;
            _have = 0;
            Flowing = true;
            _before = MathF.Max(_before, VoiceChain.Peak(_frame));
            Process();
            _after = MathF.Max(_after, VoiceChain.Peak(_frame));
            _buffer.Write(_frame);
        }
        for (int room = output.Room; room > 0; _played = now)
        {
            var part = _plain.AsSpan(0, Math.Min(room, _plain.Length));
            _buffer.Read(part);
            output.Write(part);
            room -= part.Length;
        }
        if (now - _heard > DeadAfterMs) throw new SoundDeviceException(SoundProblem.Gone, "The microphone stopped sending sound.");
        if (now - _played > DeadAfterMs) throw new SoundDeviceException(SoundProblem.Gone, "The output stopped taking sound.");
    }

    private void Process()
    {
        if (_chain != null)
        {
            _frame.CopyTo(_plain, 0);
            try { _chain.Process(_frame); return; }
            catch (Exception e)
            {
                // Others must go on hearing something: from here on the microphone as it is.
                Failure = e;
                _chain = null;
                _plain.CopyTo(_frame, 0);
            }
        }
        for (int i = 0; i < _frame.Length; i++) _frame[i] = float.IsFinite(_frame[i]) ? Math.Clamp(_frame[i], -1, 1) : 0;
    }

    /// <summary>The loudest samples since the last call (any thread; the audio thread may miss one reset, which doesn't matter).</summary>
    public (float Before, float After) TakeLevels() => (Interlocked.Exchange(ref _before, 0), Interlocked.Exchange(ref _after, 0));
}

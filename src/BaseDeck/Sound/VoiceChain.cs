namespace BaseDeck.Sound;

/// <summary>
/// Everything that is done to the voice, 10 ms at a time: noise removal, gate, EQ, even loudness, and a limiter that
/// nothing gets past. Runs on the audio thread: it allocates nothing and waits for nothing.
/// </summary>
internal sealed class VoiceChain(VoiceSettings settings)
{
    public const int Rate = 48000, Frame = NoiseRemover.Frame;
    /// <summary>How many samples the output is behind the input, without the gate.</summary>
    public const int Delay = NoiseRemover.Delay + Limiter.Delay;

    /// <summary>The same with these settings: the gate needs more time, but only while it is on.</summary>
    public static int DelayWith(VoiceSettings settings) => Delay + (settings.Gate ? Gate.Delay : 0);

    /// <summary>May be replaced from any thread; used from the next frame on.</summary>
    public volatile VoiceSettings Settings = settings;

    private readonly NoiseRemover _noise = new();
    private readonly VoiceEq _eq = new();
    private readonly Gate _gate = new();
    private readonly Leveler _leveler = new();
    private readonly Limiter _limiter = new();

    /// <param name="frame">480 samples; replaced by the result, which is never above <see cref="Limiter.Ceiling"/>.</param>
    public void Process(Span<float> frame)
    {
        // One broken sample from a driver would otherwise stay in the filters for good.
        for (int i = 0; i < frame.Length; i++) frame[i] = float.IsFinite(frame[i]) ? Math.Clamp(frame[i], -4f, 4f) : 0;
        var s = Settings;
        float voice = _noise.Process(frame, s.NoiseLeft);
        voice = _gate.Process(frame, voice, s.Gate);
        _eq.Process(frame, s.Filters);
        _leveler.Process(frame, voice, s.EvenLoudness);
        _limiter.Process(frame);
        for (int i = 0; i < frame.Length; i++)
            if (!float.IsFinite(frame[i])) { Reset(); frame.Clear(); return; }
    }

    public void Reset()
    {
        _noise.Reset();
        _eq.Reset();
        _gate.Reset();
        _leveler.Reset();
        _limiter.Reset();
    }

    /// <summary>The loudest sample, 0 to 1 and more.</summary>
    public static float Peak(ReadOnlySpan<float> samples)
    {
        float peak = 0;
        foreach (float x in samples) peak = MathF.Max(peak, MathF.Abs(x));
        return peak;
    }

    /// <summary>The average power, as an amplitude.</summary>
    public static float Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (float x in samples) sum += x * (double)x;
        return samples.Length == 0 ? 0 : (float)Math.Sqrt(sum / samples.Length);
    }

    public static float Db(float amplitude) => 20 * MathF.Log10(MathF.Max(amplitude, 1e-6f));
}

/// <summary>Second-order filters one after the other.</summary>
internal sealed class VoiceEq
{
    private readonly double[] _memory = new double[2 * VoiceSettings.MaxFilters];

    public void Process(Span<float> x, double[] filters)
    {
        for (int f = 0; f < filters.Length / 5; f++)
        {
            double b0 = filters[f * 5], b1 = filters[f * 5 + 1], b2 = filters[f * 5 + 2], a1 = filters[f * 5 + 3], a2 = filters[f * 5 + 4];
            double m0 = _memory[2 * f], m1 = _memory[2 * f + 1];
            for (int i = 0; i < x.Length; i++)
            {
                double v = x[i], y = b0 * v + m0;
                m0 = b1 * v - a1 * y + m1;
                m1 = b2 * v - a2 * y;
                x[i] = (float)y;
            }
            // What fades away into the smallest numbers a processor knows makes it slow.
            _memory[2 * f] = Math.Abs(m0) < 1e-20 ? 0 : m0;
            _memory[2 * f + 1] = Math.Abs(m1) < 1e-20 ? 0 : m1;
        }
    }

    public void Reset() => Array.Clear(_memory);
}

/// <summary>
/// Silence between words. It opens for a voice, not for loudness, so a keyboard doesn't open it. The probability rises
/// only 30 to 60 ms after a soft first sound like S or F has begun. So while the gate is on, the sound waits for it, and
/// hardly anything is missing from the start of a word. Next to a loud fan the probability takes longer, up to 190 ms, and
/// the softest first sounds may be lost: waiting that long for them would be heard by everybody in every conversation.
/// </summary>
internal sealed class Gate
{
    public const float Open = 0.4f, StayOpen = 0.25f;
    /// <summary>Closed is very quiet, not dead silent: that sounds like a lost connection.</summary>
    public const float Closed = 0.01f;
    /// <summary>How long the sound waits for the guess.</summary>
    public const int LookaheadMs = 50;
    private const int Ahead = LookaheadMs * VoiceChain.Rate / 1000 / VoiceChain.Frame;
    /// <summary>How many samples later the sound comes out while the gate is on.</summary>
    public const int Delay = Ahead * VoiceChain.Frame;
    /// <summary>300 ms, and as much as the sound is late, or the ends of words would be cut.</summary>
    private const int HoldFrames = 30 + Ahead;
    /// <summary>
    /// The gain follows its aim quickly but never at once, so it has no corners, whenever the aim turns around: with little time to
    /// wait the gate often opens in the middle of a sound, where a sudden change would be a click. 90 % open after 16 ms.
    /// </summary>
    private static readonly float Up = Step(0.004), Down = Step(0.06), Follow = Step(0.004);

    private readonly float[] _late = new float[Delay], _voices = new float[Ahead];
    private float _aim = 1, _gain = 1;
    private int _hold = HoldFrames, _at;
    private bool _wasOn;

    private static float Step(double seconds) => (float)(1 - Math.Exp(-1 / (seconds * VoiceChain.Rate)));

    /// <param name="x">One frame.</param>
    /// <returns>The probability that belongs to the sound that comes out.</returns>
    public float Process(Span<float> x, float voice, bool on)
    {
        float belongs = Wait(x, voice, on);
        if (!on || voice >= Open || (_hold > 0 && voice >= StayOpen)) _hold = HoldFrames;
        else if (_hold > 0) _hold--;
        float to = _hold > 0 ? 1 : Closed;
        if (_gain == to && _aim == to && to == 1) return belongs;
        float step = to == 1 ? Up : Down;
        for (int i = 0; i < x.Length; i++)
        {
            _aim += (to - _aim) * step;
            _gain += (_aim - _gain) * Follow;
            x[i] *= _gain;
        }
        if (Math.Abs(_gain - to) < 1e-4f && Math.Abs(_aim - to) < 1e-4f) _gain = _aim = to;
        return belongs;
    }

    /// <summary>
    /// Swaps the frame for the one from <see cref="Ahead"/> frames ago. While the gate is off the frame stays, but it is
    /// remembered all the same, so that switching can fade from one to the other instead of clicking.
    /// </summary>
    private float Wait(Span<float> x, float voice, bool on)
    {
        var late = _late.AsSpan(_at * VoiceChain.Frame, x.Length);
        float before = _voices[_at];
        _voices[_at] = voice;
        _at = (_at + 1) % Ahead;
        for (int i = 0; i < x.Length; i++)
        {
            float now = x[i], then = late[i], faded = (i + 1f) / x.Length;
            late[i] = now;
            x[i] = on == _wasOn ? (on ? then : now) : on ? now + (then - now) * faded : then + (now - then) * faded;
        }
        _wasOn = on;
        return on ? before : voice;
    }

    public void Reset() { _aim = _gain = 1; _hold = HoldFrames; Array.Clear(_late); Array.Clear(_voices); }
}

/// <summary>
/// Even loudness: a slow gain brings the voice to the usual level, measured only while somebody speaks, so pauses aren't
/// turned up; then a compressor takes down what is much louder, like a laugh.
/// </summary>
internal sealed class Leveler
{
    /// <summary>The level speech is brought to, and how far that may go.</summary>
    public const float TargetDb = -22, MostUp = 15, MostDown = 12;
    private const float Threshold = -18, Ratio = 3, Knee = 6;
    private const float SlowDb = 0.05f; // per frame: 5 dB a second
    private static readonly float Attack = (float)(1 - Math.Exp(-1 / (0.004 * VoiceChain.Rate))), Release = (float)(1 - Math.Exp(-1 / (0.12 * VoiceChain.Rate)));

    private float _level = -100, _gainDb, _gain = 1, _envelope;

    public float GainDb => _gainDb;

    public void Process(Span<float> x, float voice, bool on)
    {
        float db = VoiceChain.Db(VoiceChain.Rms(x));
        if (!on) _gainDb = _gainDb > 0 ? MathF.Max(0, _gainDb - 0.3f) : MathF.Min(0, _gainDb + 0.3f);
        else if (voice > 0.6f && db > -60)
        {
            // Follows the louder parts of speech: up quickly, down slowly.
            _level = _level < -90 ? db : _level + (db - _level) * (db > _level ? 0.1f : 0.01f);
            float wanted = Math.Clamp(TargetDb - _level, -MostDown, MostUp);
            _gainDb += Math.Clamp(wanted - _gainDb, -4 * SlowDb, SlowDb);
        }
        if (!on && _gainDb == 0 && _gain == 1) { _envelope = 0; _level = -100; return; }

        float to = MathF.Pow(10, _gainDb / 20), step = (to - _gain) / x.Length;
        for (int i = 0; i < x.Length; i++)
        {
            _gain += step;
            float y = x[i] * _gain, a = MathF.Abs(y);
            _envelope += (a - _envelope) * (a > _envelope ? Attack : Release);
            // The envelope follows peaks, about 3 dB above the average of a tone.
            if (on && _envelope > 0.05f)
            {
                float over = 20 * MathF.Log10(_envelope) - Threshold;
                float cut = over <= -Knee / 2 ? 0 : over >= Knee / 2 ? over : (over + Knee / 2) * (over + Knee / 2) / (2 * Knee);
                if (cut > 0) y *= MathF.Exp(cut * (1 / Ratio - 1) * 0.11512925f);
            }
            x[i] = y;
        }
        _gain = to;
    }

    public void Reset() { _level = -100; _gainDb = 0; _gain = 1; _envelope = 0; }
}

/// <summary>
/// Turns loud peaks down before they come: it sees 2 ms ahead. The gain is the smallest one needed within that time,
/// averaged over the same time, so at every sample it is at most what that sample needs.
/// </summary>
internal sealed class Limiter
{
    /// <summary>-1 dB: leaves room for what a later conversion adds between the samples.</summary>
    public const float Ceiling = 0.891f;
    private const int Ahead = 96;
    public const int Delay = Ahead - 1;
    private static readonly float Recover = (float)(1 - Math.Exp(-1 / (0.05 * VoiceChain.Rate)));

    private readonly float[] _late = new float[Ahead], _needed = new float[Ahead], _smooth = new float[Ahead];
    private int _at, _smallestAge;
    private float _smallest = 1, _held = 1;
    private double _sum = Ahead;

    public Limiter() => Reset();

    public void Process(Span<float> x)
    {
        for (int i = 0; i < x.Length; i++)
        {
            float v = x[i], a = MathF.Abs(v), need = a > Ceiling ? Ceiling / a : 1;
            _late[_at] = v;
            _needed[_at] = need;
            // The smallest of the last 96; looked up again only when the old one has left.
            if (need <= _smallest) { _smallest = need; _smallestAge = 0; }
            else if (++_smallestAge >= Ahead)
            {
                _smallest = 1; _smallestAge = 0;
                for (int k = 0; k < Ahead; k++)
                {
                    int age = (_at - k + Ahead) % Ahead;
                    if (_needed[age] < _smallest) { _smallest = _needed[age]; _smallestAge = k; }
                }
            }
            _held = MathF.Min(_smallest, _held + (1 - _held) * Recover);
            _sum += (double)_held - _smooth[_at];
            _smooth[_at] = _held;
            _at = (_at + 1) % Ahead;
            float y = _late[_at] * (float)(_sum / Ahead);
            x[i] = Math.Clamp(y, -Ceiling, Ceiling); // for the last rounding error only
        }
    }

    public void Reset()
    {
        Array.Clear(_late);
        Array.Fill(_needed, 1);
        Array.Fill(_smooth, 1);
        _at = _smallestAge = 0;
        _smallest = _held = 1;
        _sum = Ahead;
    }
}

namespace BaseDeck.Sound;

/// <summary>
/// Between a microphone and an output that each have their own clock. Two "48 kHz" devices differ by a few samples a
/// second, so a plain buffer runs empty or full within minutes. This one watches how full it is and plays a tiny bit
/// faster or slower, at most a tenth of a percent, which nobody hears. Used by one thread only; allocates nothing.
/// </summary>
internal sealed class DriftBuffer
{
    private const int Rate = VoiceChain.Rate, Size = 1 << 14, Mask = Size - 1, Fade = 240;
    /// <summary>How much is kept waiting on average: 25 ms, enough for both devices' 10 ms blocks and a late thread.</summary>
    public const int Target = 1200;
    /// <summary>This much more than wanted (after the PC was busy) is skipped instead of played off slowly.</summary>
    public const int TooFull = Target + 1920;
    private const double Quick = 0.04, Slow = 0.0004, MostCorrection = 0.001, Smoothing = 1.5;

    private readonly float[] _ring = new float[Size];
    private long _written;
    private double _pos;
    private double _level = Target, _sum;
    private bool _playing;
    private int _fadeIn;

    /// <summary>Times it ran empty after it had started, and times it skipped ahead.</summary>
    public int RanEmpty { get; private set; }
    public int Skipped { get; private set; }
    public double Waiting => _written - _pos;
    public double Speed { get; private set; } = 1;

    public void Write(ReadOnlySpan<float> samples)
    {
        foreach (float x in samples) _ring[_written++ & Mask] = x;
        if (Waiting > Size - 8) _pos = _written - Target; // the output stood still for a third of a second
    }

    /// <summary>Always fills all of it: with silence while there isn't enough.</summary>
    public void Read(Span<float> to)
    {
        if (!_playing)
        {
            if (Waiting < Target) { to.Clear(); return; }
            _pos = _written - Target;
            _playing = true;
            _fadeIn = Fade;
            _level = Target;
        }
        else if (Waiting > TooFull) SkipAhead();

        _level += (Waiting - _level) * Math.Min(1, to.Length / (Smoothing * Rate));
        double error = (_level - Target) / Rate, time = to.Length / (double)Rate;
        _sum = Math.Clamp(_sum + error * Slow * time, -MostCorrection, MostCorrection);
        Speed = 1 + Math.Clamp(error * Quick + _sum, -MostCorrection, MostCorrection);

        int ready = Math.Min(to.Length, Math.Max(0, (int)((Waiting - 3) / Speed)));
        for (int i = 0; i < ready; i++)
        {
            float x = At(_pos);
            _pos += Speed;
            if (_fadeIn > 0) x *= 1 - _fadeIn-- / (float)Fade;
            to[i] = x;
        }
        if (ready == to.Length) return;
        // Ran empty: end softly, and start again once enough is waiting.
        RanEmpty++;
        _playing = false;
        int fade = Math.Min(Fade, ready);
        for (int i = 0; i < fade; i++) to[ready - 1 - i] *= i / (float)fade;
        to[ready..].Clear();
    }

    /// <summary>To the usual distance, with 5 ms of both sounds mixed into each other.</summary>
    private void SkipAhead()
    {
        Skipped++;
        double from = _pos, to = _written - Target;
        // The mix is written where playing goes on, so reading needs no second position.
        long at = (long)to;
        for (int i = 0; i < Fade; i++)
        {
            float mix = i / (float)Fade;
            _ring[(at + i) & Mask] = _ring[(at + i) & Mask] * mix + At(from + i) * (1 - mix);
        }
        _pos = at;
        _level = Target;
    }

    /// <summary>Between two samples: a curve through the four around it.</summary>
    private float At(double pos)
    {
        long i = (long)pos;
        float f = (float)(pos - i);
        float a = _ring[(i - 1) & Mask], b = _ring[i & Mask], c = _ring[(i + 1) & Mask], d = _ring[(i + 2) & Mask];
        float k1 = .5f * (c - a), k2 = a - 2.5f * b + 2 * c - .5f * d, k3 = .5f * (d - a) + 1.5f * (b - c);
        return ((k3 * f + k2) * f + k1) * f + b;
    }
}

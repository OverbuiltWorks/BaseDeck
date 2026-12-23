namespace BaseDeck.Sound;

/// <summary>
/// Keeps both channels under a ceiling. It sees peaks 2 ms ahead and turns down smoothly before they arrive,
/// both channels alike so that directions stay where they are.
/// </summary>
internal sealed class BinauralLimiter(float ceiling)
{
    private const int Ahead = 96;
    private const double Release = 1.0 / (0.08 * BinauralRenderer.SampleRate);
    public const int Latency = Ahead - 1;

    private readonly float[] _left = new float[Ahead], _right = new float[Ahead], _smooth = Ones();
    // The smallest gain needed within the look-ahead: a queue of gains that only rise, with the time each was needed.
    private readonly float[] _need = new float[Ahead + 1];
    private readonly long[] _at = new long[Ahead + 1];
    private int _head, _count, _pos;
    private long _now;
    private double _gain = 1, _sum = Ahead;

    private static float[] Ones() { var a = new float[Ahead]; Array.Fill(a, 1); return a; }

    public void Reset()
    {
        Array.Clear(_left); Array.Clear(_right); Array.Fill(_smooth, 1);
        _head = _count = _pos = 0;
        _gain = 1; _sum = Ahead;
    }

    public void Process(Span<float> left, Span<float> right)
    {
        int size = _need.Length;
        for (int i = 0; i < left.Length; i++, _now++)
        {
            float peak = Math.Max(Math.Abs(left[i]), Math.Abs(right[i]));
            float need = peak > ceiling ? ceiling / peak : 1;
            while (_count > 0 && _need[(_head + _count - 1) % size] >= need) _count--;
            int tail = (_head + _count++) % size;
            _need[tail] = need; _at[tail] = _now;
            if (_at[_head] <= _now - Ahead) { _head = (_head + 1) % size; _count--; }

            // Down at once, up slowly; the average over the look-ahead makes "at once" a ramp that is done in time.
            _gain = Math.Min(_need[_head], _gain + (1 - _gain) * Release);
            _sum += (float)_gain - _smooth[_pos];
            _smooth[_pos] = (float)_gain;
            float g = (float)Math.Min(1, _sum / Ahead);

            (_left[_pos], left[i]) = (left[i], _left[(_pos + 1) % Ahead]);
            (_right[_pos], right[i]) = (right[i], _right[(_pos + 1) % Ahead]);
            left[i] = Math.Clamp(left[i] * g, -ceiling, ceiling);
            right[i] = Math.Clamp(right[i] * g, -ceiling, ceiling);
            _pos = (_pos + 1) % Ahead;
        }
    }
}

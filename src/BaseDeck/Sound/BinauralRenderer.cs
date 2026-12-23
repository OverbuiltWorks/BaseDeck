using BaseDeck.Eq;

namespace BaseDeck.Sound;

/// <summary>
/// Turns 7.1 sound into two channels for headphones: every speaker is heard from its own direction, through
/// <see cref="BinauralHead"/>. 48 kHz, interleaved 32-bit float in Windows' 7.1 order
/// (front left, front right, centre, bass, back left, back right, side left, side right).
/// Any block size; nothing is allocated after the constructor. Not for several threads at once.
/// </summary>
internal sealed class BinauralRenderer
{
    public const int SampleRate = 48000, Channels = 8;
    private const int Lfe = 3;
    /// <summary>Where the speakers stand, clockwise from the front. The bass channel has no direction.</summary>
    internal static readonly double[] Azimuths = [-30, 30, 0, 0, -150, 150, -90, 90];

    /// <summary>Eight channels add up to more than two can carry: this much room is kept, and the limiter does the rest.</summary>
    public const float Headroom = 0.5f; // -6 dB
    public const float Ceiling = 0.891f; // -1 dBFS
    private const float Half = 0.70710678f;

    private const int Block = 256;
    private const int Taps = 16, Centre = Taps / 2 - 1;
    private static readonly int HeadLatency = Centre + (int)Math.Ceiling(BinauralHead.RadiusTime * SampleRate);
    /// <summary>Frames from input to output.</summary>
    public static int Latency => HeadLatency + BinauralLimiter.Latency;

    // The virtual room: walls in metres from the listener, who sits a little in front of the middle. No floor or
    // ceiling: their echo comes from the speaker's own direction within 4 ms and only colours the sound.
    private const double SpeakerDistance = 2, SideWall = 2.6, FrontWall = 2.8, BackWall = 3.4, WallReflects = 0.7;

    /// <summary>One way from a speaker to an ear: straight, or by a wall.</summary>
    private struct Path
    {
        public int Channel, Ear, Delay;
        public float[]? Fraction; // the part of the delay between two samples; echoes don't need it that exact
        public float B0, B1, A1, X1, Y1;
    }

    /// <summary>A second-order filter with its memory.</summary>
    private struct Section
    {
        public double B0, B1, B2, A1, A2, Z1, Z2;

        public Section(ParametricBand band)
        {
            var c = Biquad.Coefficients(band);
            (B0, B1, B2, A1, A2) = (c.b0 / c.a0, c.b1 / c.a0, c.b2 / c.a0, c.a1 / c.a0, c.a2 / c.a0);
        }
    }

    private readonly Path[] _direct, _echoes;
    private readonly Section[][] _tone = new Section[Channels][];
    private readonly float[][] _line = new float[Channels][]; // what each speaker played: the past, then the current block
    private readonly int _past;
    private readonly int[] _quiet = new int[Channels];
    private readonly float[][] _dry = [new float[Block], new float[Block]], _wet = [new float[Block], new float[Block]];
    private readonly float[] _dull = new float[2]; // walls swallow treble
    private readonly BinauralLimiter _limiter = new(Ceiling);
    private readonly double _echoEnergy;
    private float _room, _roomNow, _levelNow;

    /// <summary>How much of the room is heard: 0 none, 1 a lively room. Loudness stays the same.</summary>
    public float Room { get => _room; set => _room = float.IsFinite(value) ? Math.Clamp(value, 0, 1) : 0; }

    public BinauralRenderer(float room = 0.3f)
    {
        var direct = new List<Path>();
        var echoes = new List<Path>();
        for (int c = 0; c < Channels; c++)
        {
            _tone[c] = [];
            if (c == Lfe) continue;
            double az = Azimuths[c];
            _tone[c] = Tone(az);
            AddEars(direct, c, az, HeadLatency, 1, exact: true);
            double x = SpeakerDistance * Math.Sin(az * Math.PI / 180), y = SpeakerDistance * Math.Cos(az * Math.PI / 180);
            foreach (var (ix, iy) in new[] { (2 * SideWall - x, y), (-2 * SideWall - x, y), (x, 2 * FrontWall - y), (x, -2 * BackWall - y) })
            {
                double distance = Math.Sqrt(ix * ix + iy * iy), gain = WallReflects * SpeakerDistance / distance;
                double later = (distance - SpeakerDistance) / BinauralHead.SpeedOfSound * SampleRate;
                AddEars(echoes, c, Math.Atan2(ix, iy) * 180 / Math.PI, HeadLatency + later, gain, exact: false);
                _echoEnergy += gain * gain / (Channels - 1);
            }
        }
        _direct = direct.ToArray();
        _echoes = echoes.ToArray();
        _past = echoes.Max(p => p.Delay) + Taps;
        for (int c = 0; c < Channels; c++) _line[c] = new float[_past + Block];
        Room = room;
        Reset();
    }

    private static void AddEars(List<Path> paths, int channel, double azimuth, double delay, double gain, bool exact)
    {
        for (int ear = 0; ear < 2; ear++)
        {
            double angle = BinauralHead.EarAngle(azimuth, ear == 1), at = delay + BinauralHead.Delay(angle) * SampleRate;
            var (b0, b1, a1) = BinauralHead.Shadow(angle, SampleRate);
            paths.Add(new Path
            {
                Channel = channel, Ear = ear, B0 = (float)(b0 * gain), B1 = (float)(b1 * gain), A1 = (float)a1,
                Delay = exact ? (int)Math.Floor(at) - Centre : (int)Math.Round(at), Fraction = exact ? Between(at - Math.Floor(at)) : null,
            });
        }
    }

    /// <summary>A windowed sinc: delays by <see cref="Centre"/> samples and a fraction without dulling the treble.</summary>
    private static float[] Between(double fraction)
    {
        var h = new double[Taps];
        for (int k = 0; k < Taps; k++)
        {
            double t = k - Centre - fraction, w = Math.Cos(Math.PI * t / Taps);
            h[k] = (Math.Abs(t) < 1e-9 ? 1 : Math.Sin(Math.PI * t) / (Math.PI * t)) * w * w;
        }
        double sum = h.Sum();
        return h.Select(v => (float)(v / sum)).ToArray();
    }

    /// <summary>
    /// The head model alone makes the sides bright and the centre dull. Both ears together get the same tone and
    /// loudness from every direction here; what tells directions apart, the difference between the ears, stays.
    /// </summary>
    private static Section[] Tone(double azimuth)
    {
        var l = BinauralHead.Shadow(BinauralHead.EarAngle(azimuth, false), SampleRate);
        var r = BinauralHead.Shadow(BinauralHead.EarAngle(azimuth, true), SampleRate);
        // |left|² + |right|² is itself the square of a first-order filter, g0 + g1 z over the same 1 + a1 z. This is its inverse.
        double even = l.B0 * l.B0 + l.B1 * l.B1 + r.B0 * r.B0 + r.B1 * r.B1, odd = 2 * (l.B0 * l.B1 + r.B0 * r.B1);
        double sum = Math.Sqrt(even + odd), difference = Math.Sqrt(even - odd), g0 = (sum + difference) / 2, g1 = (sum - difference) / 2;
        var flat = new Section { B0 = 1 / g0, B1 = l.A1 / g0, A1 = g1 / g0 };
        return Math.Abs(azimuth) switch
        {
            // What both front speakers play meets itself at each ear, 0.26 ms apart: more bass, a dip at 1.5 kHz.
            // This halves it; more would spoil what only one of them plays.
            30 => [flat, new(new(FilterType.LowShelf, 500, -1.3, 0.707)), new(new(FilterType.Peaking, 1300, 2.2, 1.4))],
            // A round head can't tell behind from in front. Ears do, by tone: less treble, a little more around 1.2 kHz.
            // Taste, not measurement.
            > 90 => [flat, new(new(FilterType.HighShelf, 4000, -4, 0.707)), new(new(FilterType.Peaking, 1200, 2, 1))],
            _ => [flat],
        };
    }

    /// <summary>Forget everything played so far.</summary>
    public void Reset()
    {
        for (int c = 0; c < Channels; c++)
        {
            Array.Clear(_line[c]);
            for (int s = 0; s < _tone[c].Length; s++) _tone[c][s].Z1 = _tone[c][s].Z2 = 0;
            _quiet[c] = int.MaxValue / 2;
        }
        Forget(_direct, -1);
        Forget(_echoes, -1);
        Array.Clear(_dull);
        _limiter.Reset();
        _roomNow = _room;
        _levelNow = Level(_room);
    }

    private static void Forget(Path[] paths, int channel)
    {
        for (int i = 0; i < paths.Length; i++) if (channel < 0 || paths[i].Channel == channel) paths[i].X1 = paths[i].Y1 = 0;
    }

    private float Level(float room) => (float)(Headroom / Math.Sqrt(1 + _echoEnergy * room * room));

    /// <summary>Eight channels in, two out, both interleaved. Returns the number of frames.</summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int frames = Math.Min(input.Length / Channels, output.Length / 2);
        for (int at = 0; at < frames; at += Block)
        {
            int n = Math.Min(Block, frames - at);
            ProcessBlock(input.Slice(at * Channels, n * Channels), output.Slice(at * 2, n * 2), n);
        }
        return frames;
    }

    private void ProcessBlock(ReadOnlySpan<float> input, Span<float> output, int n)
    {
        for (int c = 0; c < Channels; c++)
        {
            var now = _line[c].AsSpan(_past, n);
            bool silent = true;
            for (int i = 0; i < n; i++)
            {
                float v = input[i * Channels + c];
                now[i] = float.IsFinite(v) ? Math.Clamp(v, -1000, 1000) : 0; // one bad sample would stay in the filters for ever
            }
            foreach (ref var s in _tone[c].AsSpan()) Filter(ref s, now);
            foreach (float v in now) if (v != 0) { silent = false; break; }
            _quiet[c] = silent ? Math.Min(_quiet[c] + n, int.MaxValue / 2) : 0;
        }
        for (int ear = 0; ear < 2; ear++) { Array.Clear(_dry[ear], 0, n); Array.Clear(_wet[ear], 0, n); }

        foreach (ref var p in _direct.AsSpan()) if (Heard(ref p)) Straight(ref p, _line[p.Channel], _dry[p.Ear].AsSpan(0, n));
        if (_room > 0 || _roomNow > 0)
            foreach (ref var p in _echoes.AsSpan()) if (Heard(ref p)) Echo(ref p, _line[p.Channel], _wet[p.Ear].AsSpan(0, n));

        // Changes of the room fade over the block.
        float level = Level(_room), roomStep = (_room - _roomNow) / n, levelStep = (level - _levelNow) / n;
        var bass = _line[Lfe].AsSpan(_past - HeadLatency, n);
        for (int ear = 0; ear < 2; ear++)
        {
            var dry = _dry[ear].AsSpan(0, n);
            var wet = _wet[ear].AsSpan(0, n);
            float dull = _dull[ear], room = _roomNow, l = _levelNow;
            for (int i = 0; i < n; i++)
            {
                dull += 0.5f * (wet[i] - dull); // about 5 kHz
                room += roomStep; l += levelStep;
                dry[i] = (dry[i] + dull * room) * l + bass[i] * (Half * Headroom);
            }
            _dull[ear] = Settle(dull);
        }
        _roomNow = _room; _levelNow = level;

        _limiter.Process(_dry[0].AsSpan(0, n), _dry[1].AsSpan(0, n));
        for (int i = 0; i < n; i++) { output[2 * i] = _dry[0][i]; output[2 * i + 1] = _dry[1][i]; }
        for (int c = 0; c < Channels; c++) Array.Copy(_line[c], n, _line[c], 0, _past);
    }

    /// <summary>A speaker that has been silent for longer than its last echo takes costs nothing: stereo sound in 7.1 is common.</summary>
    private bool Heard(ref Path p)
    {
        if (_quiet[p.Channel] < _past + 1024) return true;
        p.X1 = p.Y1 = 0;
        return false;
    }

    /// <summary>Filters fade towards zero without reaching it, and numbers that small are slow to calculate with.</summary>
    private static float Settle(float v) => Math.Abs(v) < 1e-15f ? 0 : v;

    private static void Filter(ref Section s, Span<float> x)
    {
        double z1 = s.Z1, z2 = s.Z2;
        for (int i = 0; i < x.Length; i++)
        {
            double v = x[i], y = s.B0 * v + z1;
            z1 = s.B1 * v - s.A1 * y + z2;
            z2 = s.B2 * v - s.A2 * y;
            x[i] = (float)y;
        }
        bool settled = Math.Abs(z1) < 1e-15 && Math.Abs(z2) < 1e-15;
        s.Z1 = settled ? 0 : z1;
        s.Z2 = settled ? 0 : z2;
    }

    private void Straight(ref Path p, float[] line, Span<float> ear)
    {
        float x1 = p.X1, y1 = p.Y1;
        var h = p.Fraction.AsSpan(0, Taps);
        for (int i = 0; i < ear.Length; i++)
        {
            var x = line.AsSpan(_past + i - p.Delay - (Taps - 1), Taps);
            float v = 0;
            for (int k = 0; k < Taps; k++) v += h[k] * x[Taps - 1 - k];
            y1 = p.B0 * v + p.B1 * x1 - p.A1 * y1;
            x1 = v;
            ear[i] += y1;
        }
        p.X1 = Settle(x1); p.Y1 = Settle(y1);
    }

    private void Echo(ref Path p, float[] line, Span<float> ear)
    {
        float x1 = p.X1, y1 = p.Y1;
        var x = line.AsSpan(_past - p.Delay, ear.Length);
        for (int i = 0; i < ear.Length; i++)
        {
            y1 = p.B0 * x[i] + p.B1 * x1 - p.A1 * y1;
            x1 = x[i];
            ear[i] += y1;
        }
        p.X1 = Settle(x1); p.Y1 = Settle(y1);
    }

    /// <summary>The usual fold to stereo, with the same headroom, so that switching between the two doesn't change the loudness.</summary>
    public static void Downmix(ReadOnlySpan<float> input, Span<float> output)
    {
        for (int i = 0; i < output.Length / 2; i++)
        {
            var f = input.Slice(i * Channels, Channels);
            float both = Half * (f[2] + f[Lfe]);
            output[2 * i] = Headroom * (f[0] + both + Half * (f[4] + f[6]));
            output[2 * i + 1] = Headroom * (f[1] + both + Half * (f[5] + f[7]));
        }
    }
}

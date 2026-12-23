// The noise removal of RNNoise v0.1, ported to C#. https://github.com/xiph/rnnoise/tree/v0.1
//
// Copyright (c) 2017, Mozilla
// Copyright (c) 2007-2017, Jean-Marc Valin
// Copyright (c) 2005-2017, Xiph.Org Foundation
// Copyright (c) 2003-2004, Mark Borgerding
//
// Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
// following conditions are met:
//
// - Redistributions of source code must retain the above copyright notice, this list of conditions and the following
//   disclaimer.
// - Redistributions in binary form must reproduce the above copyright notice, this list of conditions and the following
//   disclaimer in the documentation and/or other materials provided with the distribution.
// - Neither the name of the Xiph.Org Foundation nor the names of its contributors may be used to endorse or promote
//   products derived from this software without specific prior written permission.
//
// THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS ``AS IS'' AND ANY EXPRESS OR IMPLIED WARRANTIES,
// INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
// DISCLAIMED. IN NO EVENT SHALL THE FOUNDATION OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL,
// EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS
// OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN
// CONTRACT, STRICT LIABILITY, OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
// SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

using System.Numerics;
using System.Runtime.InteropServices;

namespace BaseDeck.Sound;

/// <summary>
/// Takes noise out of a voice, 10 ms at a time: a small neural network decides how much of each of 22 frequency bands is
/// voice. 48 kHz, mono. What comes out is 10 ms behind what goes in. Nothing is allocated after the constructor.
/// </summary>
/// <remarks>
/// Two things differ from v0.1: gains may not fall faster than 0.6 per frame (in the paper and in v0.1.1, missing in v0.1),
/// and the noise can be left in partly. Compared with the C program over 30 s of voice-like sound, the difference is below -120 dB.
/// </remarks>
internal sealed class NoiseRemover
{
    public const int Frame = 480;
    /// <summary>How far the output is behind the input.</summary>
    public const int Delay = Frame;

    private const int Window = 2 * Frame, Bins = Frame + 1, Bands = 22, Features = 42, Deltas = 6, Memory = 8;
    private const int MinPeriod = 60, MaxPeriod = 768, PitchLength = MaxPeriod + Window;
    private const float FromUnit = 32768; // the network was trained on 16-bit samples

    /// <summary>Where the bands meet, in bins of 50 Hz.</summary>
    private static readonly int[] Edges = [0, 4, 8, 12, 16, 20, 24, 28, 32, 40, 48, 56, 64, 80, 96, 112, 136, 160, 192, 240, 312, 400];
    private static readonly float[] HalfWindow = new float[Frame];
    private static readonly float[] Cosines = new float[Bands * Bands];
    private static readonly float[] TurnCos = new float[Bins], TurnSin = new float[Bins];

    private readonly Network _network = new();
    private readonly Fourier _fourier = new(Window), _halfFourier = new(Frame);

    // From one frame to the next
    private readonly float[] _before = new float[Frame], _overlap = new float[Frame], _sound = new float[PitchLength], _lastGains = new float[Bands];
    private readonly float[][] _cepstra = Enumerable.Range(0, Memory).Select(_ => new float[Bands]).ToArray();
    private int _cepstrum, _lastPeriod;
    private float _lastPitchGain;
    private float _high0, _high1;

    // Within one frame
    private readonly float[] _in = new float[Frame], _re = new float[Window], _im = new float[Window], _evens = new float[Frame], _odds = new float[Frame];
    private readonly float[] _xr = new float[Bins], _xi = new float[Bins], _pr = new float[Bins], _pi = new float[Bins], _dryR = new float[Bins], _dryI = new float[Bins], _perBin = new float[Bins];
    private readonly float[] _ex = new float[Bands], _ep = new float[Bands], _corr = new float[Bands], _log = new float[Bands], _gains = new float[Bands], _ratio = new float[Bands], _dct = new float[Bands];
    private readonly float[] _features = new float[Features];
    private readonly float[] _half = new float[PitchLength / 2], _x4 = new float[Window / 4], _y4 = new float[(Window + MaxPeriod - 3 * MinPeriod) / 4];
    private readonly float[] _lags = new float[(MaxPeriod - 3 * MinPeriod) / 2], _energies = new float[MaxPeriod / 2 + 1];

    static NoiseRemover()
    {
        for (int i = 0; i < Frame; i++)
        {
            double s = Math.Sin(.5 * Math.PI * (i + .5) / Frame);
            HalfWindow[i] = (float)Math.Sin(.5 * Math.PI * s * s);
        }
        for (int i = 0; i < Bins; i++) (TurnSin[i], TurnCos[i]) = ((float, float))Math.SinCos(-2 * Math.PI * i / Window);
        for (int i = 0; i < Bands; i++)
            for (int j = 0; j < Bands; j++)
                Cosines[i * Bands + j] = (float)(Math.Cos((i + .5) * j * Math.PI / Bands) * (j == 0 ? Math.Sqrt(.5) : 1));
    }

    /// <summary>The network's gains for the last frame, for the tests.</summary>
    internal ReadOnlySpan<float> Gains => _gains;
    internal int Period => _lastPeriod;

    /// <param name="frame">480 samples between -1 and 1; replaced by the result.</param>
    /// <param name="keep">How much of what isn't voice is left in, as a factor: 0 removes all it can, 1 leaves the sound as it is.</param>
    /// <returns>How likely it is that somebody speaks, 0 to 1.</returns>
    public float Process(Span<float> frame, float keep)
    {
        // Below about 20 Hz is only rumble and offset.
        for (int i = 0; i < Frame; i++)
        {
            float x = frame[i] * FromUnit, y = x + _high0;
            _high0 = (float)(_high1 + (-2 * (double)x - -1.99599f * (double)y));
            _high1 = (float)(1 * (double)x - 0.99600f * (double)y);
            _in[i] = y;
        }

        float voice = 0;
        bool silent = Analyse();
        if (!silent)
        {
            if (keep > 0) { _xr.CopyTo(_dryR, 0); _xi.CopyTo(_dryI, 0); }
            voice = _network.Run(_features, _gains);
            FilterPitch();
            for (int b = 0; b < Bands; b++) _lastGains[b] = _gains[b] = MathF.Max(_gains[b], .6f * _lastGains[b]);
            ToBins(_gains);
            float wet = 1 - keep;
            for (int i = 0; i < Bins; i++)
            {
                _xr[i] *= _perBin[i] * wet;
                _xi[i] *= _perBin[i] * wet;
            }
            if (keep > 0)
                for (int i = 0; i < Bins; i++) { _xr[i] += keep * _dryR[i]; _xi[i] += keep * _dryI[i]; }
        }

        // Back to samples. The transform runs forwards, so its result is in reverse order.
        for (int i = 0; i < Bins; i++) { _re[i] = _xr[i]; _im[i] = _xi[i]; }
        for (int i = Bins; i < Window; i++) { _re[i] = _xr[Window - i]; _im[i] = -_xi[Window - i]; }
        _fourier.Transform(_re, _im);
        for (int i = 0; i < Frame; i++)
        {
            float first = i == 0 ? _re[0] : _re[Window - i], second = _re[Frame - i];
            frame[i] = (first * HalfWindow[i] + _overlap[i]) * (1 / FromUnit);
            _overlap[i] = second * HalfWindow[Frame - 1 - i];
        }
        return voice;
    }

    public void Reset()
    {
        _network.Reset();
        foreach (var a in _cepstra.Append(_before).Append(_overlap).Append(_sound).Append(_lastGains)) Array.Clear(a);
        _cepstrum = _lastPeriod = 0;
        _lastPitchGain = _high0 = _high1 = 0;
    }

    /// <summary>Fills the spectra, band energies and features. True when there is no sound to speak of.</summary>
    private bool Analyse()
    {
        Array.Copy(_sound, Frame, _sound, 0, PitchLength - Frame);
        _in.CopyTo(_sound, PitchLength - Frame);
        int period = FindPeriod();

        // This frame with the one before, and the same length of sound one pitch period earlier.
        _before.CopyTo(_re, 0);
        _in.CopyTo(_re, Frame);
        _in.CopyTo(_before, 0);
        Spectrum(_re, _xr, _xi);
        Spectrum(_sound.AsSpan(PitchLength - Window - period, Window), _pr, _pi);
        BandSums(_ex, _xr, _xi, _xr, _xi);
        BandSums(_ep, _pr, _pi, _pr, _pi);
        BandSums(_corr, _xr, _xi, _pr, _pi);

        for (int b = 0; b < Bands; b++) _corr[b] = (float)(_corr[b] / Math.Sqrt(.001 + _ex[b] * _ep[b]));
        Cosine(_corr, _dct);
        for (int i = 0; i < Deltas; i++) _features[Bands + 2 * Deltas + i] = _dct[i];
        _features[Bands + 2 * Deltas] -= 1.3f;
        _features[Bands + 2 * Deltas + 1] -= 0.9f;
        _features[Bands + 3 * Deltas] = .01f * (period - 300);

        float loudest = -2, follow = -2, energy = 0;
        for (int b = 0; b < Bands; b++)
        {
            float l = (float)Math.Log10(1e-2 + _ex[b]);
            l = MathF.Max(loudest - 7, MathF.Max(follow - 1.5f, l));
            loudest = MathF.Max(loudest, l);
            follow = MathF.Max(follow - 1.5f, l);
            _log[b] = l;
            energy += _ex[b];
        }
        if (energy < 0.04f) return true;

        float[] c0 = _cepstra[_cepstrum], c1 = _cepstra[(_cepstrum + Memory - 1) % Memory], c2 = _cepstra[(_cepstrum + Memory - 2) % Memory];
        Cosine(_log, c0);
        c0[0] -= 12;
        c0[1] -= 4;
        _cepstrum = (_cepstrum + 1) % Memory;
        for (int i = 0; i < Bands; i++) _features[i] = c0[i];
        for (int i = 0; i < Deltas; i++)
        {
            _features[i] = c0[i] + c1[i] + c2[i];
            _features[Bands + i] = c0[i] - c2[i];
            _features[Bands + Deltas + i] = c0[i] - 2 * c1[i] + c2[i];
        }
        // How much the last 80 ms differ among themselves: noise is more alike than speech.
        float variability = 0;
        for (int i = 0; i < Memory; i++)
        {
            float nearest = 1e15f;
            for (int j = 0; j < Memory; j++)
            {
                if (j == i) continue;
                float distance = 0;
                for (int k = 0; k < Bands; k++) { float d = _cepstra[i][k] - _cepstra[j][k]; distance += d * d; }
                nearest = MathF.Min(nearest, distance);
            }
            variability += nearest;
        }
        _features[Bands + 3 * Deltas + 1] = variability / Memory - 2.1f;
        return false;
    }

    /// <summary>The windowed samples' transform: even and odd samples go through one of half the length, and are then put together.</summary>
    private void Spectrum(ReadOnlySpan<float> x, float[] re, float[] im)
    {
        for (int i = 0; i < Frame; i += 2)
        {
            _evens[i / 2] = x[i] * HalfWindow[i] * (1f / Window);
            _odds[i / 2] = x[i + 1] * HalfWindow[i + 1] * (1f / Window);
            _evens[(Frame + i) / 2] = x[Frame + i] * HalfWindow[Frame - 1 - i] * (1f / Window);
            _odds[(Frame + i) / 2] = x[Frame + i + 1] * HalfWindow[Frame - 2 - i] * (1f / Window);
        }
        _halfFourier.Transform(_evens, _odds);
        for (int k = 0; k < Bins; k++)
        {
            int a = k % Frame, b = (Frame - k) % Frame;
            float er = .5f * (_evens[a] + _evens[b]), ei = .5f * (_odds[a] - _odds[b]);
            float odr = .5f * (_odds[a] + _odds[b]), odi = .5f * (_evens[b] - _evens[a]);
            re[k] = er + odr * TurnCos[k] - odi * TurnSin[k];
            im[k] = ei + odr * TurnSin[k] + odi * TurnCos[k];
        }
    }

    /// <summary>Real part of a times the conjugate of b, summed over overlapping triangular bands.</summary>
    private static void BandSums(float[] sums, float[] ar, float[] ai, float[] br, float[] bi)
    {
        Array.Clear(sums);
        for (int b = 0; b < Bands - 1; b++)
        {
            int from = Edges[b], size = Edges[b + 1] - from;
            float low = 0, high = 0;
            for (int j = 0; j < size; j++)
            {
                float f = (float)j / size, v = ar[from + j] * br[from + j] + ai[from + j] * bi[from + j];
                low += (1 - f) * v;
                high += f * v;
            }
            sums[b] += low;
            sums[b + 1] += high;
        }
        sums[0] *= 2;
        sums[Bands - 1] *= 2;
    }

    private void ToBins(float[] bands)
    {
        for (int b = 0; b < Bands - 1; b++)
        {
            int from = Edges[b], size = Edges[b + 1] - from;
            for (int j = 0; j < size; j++) { float f = (float)j / size; _perBin[from + j] = (1 - f) * bands[b] + f * bands[b + 1]; }
        }
        // Above 20 kHz stays 0.
    }

    private static void Cosine(float[] from, float[] to)
    {
        for (int i = 0; i < Bands; i++)
        {
            float sum = 0;
            for (int j = 0; j < Bands; j++) sum += from[j] * Cosines[j * Bands + i];
            to[i] = (float)(sum * Math.Sqrt(2.0 / 22));
        }
    }

    /// <summary>Strengthens what repeats at the pitch period, which takes out noise between the harmonics of a voice.</summary>
    private void FilterPitch()
    {
        for (int b = 0; b < Bands; b++)
        {
            float e = _corr[b], g = _gains[b], r = 1;
            if (!(e > g)) r = (float)Math.Sqrt(Math.Clamp(e * e * (1 - g * g) / (.001 + g * g * (1 - e * e)), 0, 1));
            _ratio[b] = (float)(r * Math.Sqrt(_ex[b] / (1e-8 + _ep[b])));
        }
        ToBins(_ratio);
        for (int i = 0; i < Bins; i++) { _xr[i] += _perBin[i] * _pr[i]; _xi[i] += _perBin[i] * _pi[i]; }
        BandSums(_ratio, _xr, _xi, _xr, _xi);
        for (int b = 0; b < Bands; b++) _ratio[b] = (float)Math.Sqrt(_ex[b] / (1e-8 + _ratio[b]));
        ToBins(_ratio);
        for (int i = 0; i < Bins; i++) { _xr[i] *= _perBin[i]; _xi[i] *= _perBin[i]; }
    }

    // ---- Pitch: at half and quarter rate, then checked for octave errors ------------------------------------------------

    private int FindPeriod()
    {
        HalveRate();
        const int range = MaxPeriod - 3 * MinPeriod;
        var y = _half.AsSpan();
        var x = y[(MaxPeriod / 2)..];
        for (int i = 0; i < _x4.Length; i++) _x4[i] = x[2 * i];
        for (int i = 0; i < _y4.Length; i++) _y4[i] = y[2 * i];
        for (int i = 0; i < range / 4; i++) _lags[i] = Dot(_x4, _y4.AsSpan(i, Window / 4));
        var (first, second) = BestTwo(_lags, _y4, Window / 4, range / 4);
        for (int i = 0; i < range / 2; i++)
            _lags[i] = Math.Abs(i - 2 * first) > 2 && Math.Abs(i - 2 * second) > 2 ? 0 : MathF.Max(-1, Dot(x[..(Window / 2)], y.Slice(i, Window / 2)));
        (first, _) = BestTwo(_lags, y, Window / 2, range / 2);
        int offset = 0;
        if (first > 0 && first < range / 2 - 1)
        {
            float a = _lags[first - 1], b = _lags[first], c = _lags[first + 1];
            offset = c - a > .7f * (b - a) ? 1 : a - c > .7f * (b - c) ? -1 : 0;
        }
        int period = MaxPeriod - (2 * first - offset);
        _lastPitchGain = RemoveOctaves(ref period);
        return _lastPeriod = period;
    }

    /// <summary>Every second sample of the smoothed sound, with its overall colour flattened.</summary>
    private void HalveRate()
    {
        var x = _sound;
        var y = _half;
        for (int i = 1; i < y.Length; i++) y[i] = .5f * (.5f * (x[2 * i - 1] + x[2 * i + 1]) + x[2 * i]);
        y[0] = .5f * (.5f * x[1] + x[0]);

        Span<float> ac = stackalloc float[5], lpc = stackalloc float[4], taps = stackalloc float[5];
        lpc.Clear();
        for (int k = 0; k <= 4; k++) ac[k] = Dot(y.AsSpan(k), y.AsSpan(0, y.Length - k));
        ac[0] *= 1.0001f;
        for (int k = 1; k <= 4; k++) ac[k] -= ac[k] * (.008f * k) * (.008f * k);
        if (ac[0] != 0)
        {
            float error = ac[0];
            for (int i = 0; i < 4; i++)
            {
                float rr = 0;
                for (int j = 0; j < i; j++) rr += lpc[j] * ac[i - j];
                rr += ac[i + 1];
                float r = -rr / error;
                lpc[i] = r;
                for (int j = 0; j < (i + 1) >> 1; j++)
                {
                    float a = lpc[j], b = lpc[i - 1 - j];
                    lpc[j] = a + r * b;
                    lpc[i - 1 - j] = b + r * a;
                }
                error -= r * r * error;
                if (error < .001f * ac[0]) break;
            }
        }
        float scale = 1;
        for (int i = 0; i < 4; i++) { scale *= .9f; lpc[i] *= scale; }
        taps[0] = lpc[0] + .8f;
        for (int i = 1; i < 4; i++) taps[i] = lpc[i] + .8f * lpc[i - 1];
        taps[4] = .8f * lpc[3];
        float m0 = 0, m1 = 0, m2 = 0, m3 = 0, m4 = 0;
        for (int i = 0; i < y.Length; i++)
        {
            float v = y[i];
            y[i] = v + taps[0] * m0 + taps[1] * m1 + taps[2] * m2 + taps[3] * m3 + taps[4] * m4;
            m4 = m3; m3 = m2; m2 = m1; m1 = m0; m0 = v;
        }
    }

    /// <summary>The two lags with the strongest correlation for their energy.</summary>
    private static (int, int) BestTwo(ReadOnlySpan<float> corr, ReadOnlySpan<float> y, int length, int lags)
    {
        float num0 = -1, num1 = -1, den0 = 0, den1 = 0, energy = 1;
        int best0 = 0, best1 = 1;
        for (int i = 0; i < length; i++) energy += y[i] * y[i];
        for (int i = 0; i < lags; i++)
        {
            if (corr[i] > 0)
            {
                float n = corr[i] * 1e-12f;
                n *= n;
                if (n * den1 > num1 * energy)
                {
                    if (n * den0 > num0 * energy)
                    {
                        (num1, den1, best1) = (num0, den0, best0);
                        (num0, den0, best0) = (n, energy, i);
                    }
                    else (num1, den1, best1) = (n, energy, i);
                }
            }
            energy = MathF.Max(1, energy + (y[i + length] * y[i + length] - y[i] * y[i]));
        }
        return (best0, best1);
    }

    private static ReadOnlySpan<byte> SecondCheck => [0, 0, 3, 2, 3, 2, 5, 2, 3, 2, 3, 2, 5, 2, 3, 2];

    /// <summary>A period may really be a half, a third… of the one found. Returns how strongly the sound repeats.</summary>
    private float RemoveOctaves(ref int period)
    {
        const int max = MaxPeriod / 2, min = MinPeriod / 2, n = Window / 2;
        int t0 = Math.Min(period / 2, max - 1), last = _lastPeriod / 2, t = t0;
        ReadOnlySpan<float> all = _half, x = all.Slice(max, n);
        float xx = Dot(x, x), xy = Dot(x, all.Slice(max - t0, n)), yy = xx;
        _energies[0] = xx;
        for (int i = 1; i <= max; i++)
        {
            yy = yy + all[max - i] * all[max - i] - all[max + n - i] * all[max + n - i];
            _energies[i] = MathF.Max(0, yy);
        }
        yy = _energies[t0];
        float bestXy = xy, bestYy = yy, g0 = Strength(xy, xx, yy), g = g0;
        for (int k = 2; k <= 15; k++)
        {
            int t1 = (2 * t0 + k) / (2 * k);
            if (t1 < min) break;
            int t2 = k == 2 ? t1 + t0 > max ? t0 : t0 + t1 : (2 * SecondCheck[k] * t0 + k) / (2 * k);
            xy = .5f * (Dot(x, all.Slice(max - t1, n)) + Dot(x, all.Slice(max - t2, n)));
            yy = .5f * (_energies[t1] + _energies[t2]);
            float g1 = Strength(xy, xx, yy);
            float sameAsBefore = Math.Abs(t1 - last) <= 1 ? _lastPitchGain : Math.Abs(t1 - last) <= 2 && 5 * k * k < t0 ? .5f * _lastPitchGain : 0;
            // Very short periods are easily found by mistake.
            float threshold = t1 < 3 * min ? MathF.Max(.4f, .85f * g0 - sameAsBefore) : MathF.Max(.3f, .7f * g0 - sameAsBefore);
            if (g1 > threshold) { bestXy = xy; bestYy = yy; t = t1; g = g1; }
        }
        bestXy = MathF.Max(0, bestXy);
        float gain = bestYy <= bestXy ? 1 : bestXy / (bestYy + 1);
        float before = Dot(x, all.Slice(max - (t - 1), n)), at = Dot(x, all.Slice(max - t, n)), after = Dot(x, all.Slice(max - (t + 1), n));
        int offset = after - before > .7f * (at - before) ? 1 : before - after > .7f * (at - after) ? -1 : 0;
        period = Math.Max(MinPeriod, 2 * t + offset);
        return MathF.Min(gain, g);

        static float Strength(float xy, float xx, float yy) => (float)(xy / Math.Sqrt(1 + xx * yy));
    }

    private static float Dot(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        int size = Vector<float>.Count, i = 0;
        b = b[..a.Length];
        var sums = Vector<float>.Zero;
        for (; i <= a.Length - size; i += size) sums += new Vector<float>(a.Slice(i, size)) * new Vector<float>(b.Slice(i, size));
        float sum = Vector.Sum(sums);
        for (; i < a.Length; i++) sum += a[i] * b[i];
        return sum;
    }

    // ---- The network ----------------------------------------------------------------------------------------------------

    /// <summary>Three small recurrent layers between two plain ones, with weights of one signed byte each.</summary>
    private sealed class Network
    {
        private readonly float[] _denseW, _denseB, _voiceW, _voiceR, _voiceB, _noiseW, _noiseR, _noiseB, _cleanW, _cleanR, _cleanB, _gainW, _gainB, _speechW, _speechB;
        private readonly float[] _dense = new float[24], _voice = new float[24], _noise = new float[48], _clean = new float[96], _speech = new float[1];
        private readonly float[] _noiseIn = new float[24 + 24 + Features], _cleanIn = new float[24 + 48 + Features], _sums = new float[3 * 96];

        public Network()
        {
            using var s = typeof(NoiseRemover).Assembly.GetManifestResourceStream("noise-model.bin") ?? throw new InvalidOperationException("The noise removal's data is missing.");
            // In the order of rnn_data.c.
            float[] Next(int count)
            {
                var bytes = new byte[count];
                s.ReadExactly(bytes);
                return Array.ConvertAll(bytes, b => (float)(sbyte)b);
            }
            _denseW = Next(1008); _denseB = Next(24);
            _voiceW = Next(1728); _voiceR = Next(1728); _voiceB = Next(72);
            _noiseW = Next(12960); _noiseR = Next(6912); _noiseB = Next(144);
            _cleanW = Next(32832); _cleanR = Next(27648); _cleanB = Next(288);
            _gainW = Next(2112); _gainB = Next(22);
            _speechW = Next(24); _speechB = Next(1);
            if (s.ReadByte() != -1) throw new InvalidOperationException("The noise removal's data has the wrong size.");
        }

        public void Reset() { Array.Clear(_voice); Array.Clear(_noise); Array.Clear(_clean); }

        /// <summary>Fills the 22 gains and returns the probability of speech.</summary>
        public float Run(float[] features, float[] gains)
        {
            Dense(_denseW, _denseB, features, _dense);
            for (int i = 0; i < _dense.Length; i++) _dense[i] = Tanh(_dense[i]);
            Recurrent(_voiceW, _voiceR, _voiceB, _dense, _voice);
            Dense(_speechW, _speechB, _voice, _speech);
            _dense.CopyTo(_noiseIn, 0); _voice.CopyTo(_noiseIn, 24); features.CopyTo(_noiseIn, 48);
            Recurrent(_noiseW, _noiseR, _noiseB, _noiseIn, _noise);
            _voice.CopyTo(_cleanIn, 0); _noise.CopyTo(_cleanIn, 24); features.CopyTo(_cleanIn, 72);
            Recurrent(_cleanW, _cleanR, _cleanB, _cleanIn, _clean);
            Dense(_gainW, _gainB, _clean, gains);
            for (int i = 0; i < gains.Length; i++) gains[i] = Sigmoid(gains[i]);
            return Sigmoid(_speech[0]);
        }

        private static void Dense(float[] weights, float[] bias, float[] input, float[] output)
        {
            bias.CopyTo(output, 0);
            for (int j = 0; j < input.Length; j++) AddScaled(output, weights.AsSpan(j * output.Length, output.Length), input[j]);
            for (int i = 0; i < output.Length; i++) output[i] *= 1f / 256;
        }

        /// <summary>A gated recurrent layer; the weights for update, reset and candidate lie next to each other.</summary>
        private void Recurrent(float[] weights, float[] back, float[] bias, float[] input, float[] state)
        {
            int n = state.Length;
            var sums = _sums.AsSpan(0, 3 * n);
            bias.CopyTo(sums);
            for (int j = 0; j < input.Length; j++) AddScaled(sums, weights.AsSpan(j * 3 * n, 3 * n), input[j]);
            var gates = sums[..(2 * n)];
            for (int j = 0; j < n; j++) AddScaled(gates, back.AsSpan(j * 3 * n, 2 * n), state[j]);
            for (int i = 0; i < gates.Length; i++) gates[i] = Sigmoid(gates[i] * (1f / 256));
            var candidate = sums[(2 * n)..];
            for (int j = 0; j < n; j++) AddScaled(candidate, back.AsSpan(j * 3 * n + 2 * n, n), state[j] * gates[n + j]);
            for (int i = 0; i < n; i++) state[i] = gates[i] * state[i] + (1 - gates[i]) * MathF.Max(0, candidate[i] * (1f / 256));
        }

        private static void AddScaled(Span<float> to, ReadOnlySpan<float> weights, float by)
        {
            if (by == 0) return; // often: these layers cut off below zero
            var tv = MemoryMarshal.Cast<float, Vector<float>>(to);
            var wv = MemoryMarshal.Cast<float, Vector<float>>(weights);
            var factor = new Vector<float>(by);
            for (int i = 0; i < tv.Length; i++) tv[i] += wv[i] * factor;
            for (int i = tv.Length * Vector<float>.Count; i < to.Length; i++) to[i] += weights[i] * by;
        }

        private static readonly float[] Tanhs = Enumerable.Range(0, 201).Select(i => (float)Math.Round(Math.Tanh(.04 * i), 6)).ToArray();

        /// <summary>From a table, as in the original: the layers feed back into themselves, so small differences grow.</summary>
        private static float Tanh(float x)
        {
            if (!(x < 8)) return 1;
            if (!(x > -8)) return -1;
            float sign = 1;
            if (x < 0) { x = -x; sign = -1; }
            int i = (int)MathF.Floor(.5f + 25 * x);
            x -= .04f * i;
            float y = Tanhs[i];
            return sign * (y + x * (1 - y * y) * (1 - y * x));
        }

        private static float Sigmoid(float x) => .5f + .5f * Tanh(.5f * x);
    }
}

/// <summary>A complex Fourier transform (forwards, not scaled) of a length made of 2, 3 and 5.</summary>
internal sealed class Fourier
{
    private readonly List<(int Radix, int Groups, int Stride, float[] Cos, float[] Sin, float[] TurnCos, float[] TurnSin)> _stages = new();
    private float[] _re, _im;

    public Fourier(int length)
    {
        _re = new float[length];
        _im = new float[length];
        // The odd factors first: the later stages then have long inner loops, and there are only quick ones left.
        for (int n = length, stride = 1; n > 1;)
        {
            int r = n % 5 == 0 ? 5 : n % 3 == 0 ? 3 : n % 4 == 0 ? 4 : n % 2 == 0 ? 2 : throw new ArgumentException("Length must be made of 2, 3 and 5.");
            int groups = n / r;
            float[] cos = new float[groups * r], sin = new float[groups * r], turnCos = new float[r * r], turnSin = new float[r * r];
            for (int p = 0; p < groups; p++)
                for (int k = 0; k < r; k++) { var (s, c) = Math.SinCos(-2 * Math.PI * p * k / n); cos[p * r + k] = (float)c; sin[p * r + k] = (float)s; }
            for (int t = 0; t < r; t++)
                for (int k = 0; k < r; k++) { var (s, c) = Math.SinCos(-2 * Math.PI * (t * k % r) / r); turnCos[t * r + k] = (float)c; turnSin[t * r + k] = (float)s; }
            _stages.Add((r, groups, stride, cos, sin, turnCos, turnSin));
            n = groups;
            stride *= r;
        }
    }

    /// <summary>Replaces the values. (Stockham's order: each stage writes to the other pair of arrays, and nothing has to be sorted.)</summary>
    public void Transform(float[] re, float[] im)
    {
        float[] ar = re, ai = im, br = _re, bi = _im;
        foreach (var (r, groups, stride, cos, sin, turnCos, turnSin) in _stages)
        {
            for (int p = 0; p < groups; p++)
                if (r == 4) Four(ar, ai, br, bi, p, groups, stride, cos, sin);
                else
                    for (int k = 0; k < r; k++)
                    {
                        float wr = cos[p * r + k], wi = sin[p * r + k];
                        for (int q = 0; q < stride; q++)
                        {
                            float sr = 0, si = 0;
                            for (int t = 0; t < r; t++)
                            {
                                float xr = ar[q + stride * (p + groups * t)], xi = ai[q + stride * (p + groups * t)], c = turnCos[t * r + k], s = turnSin[t * r + k];
                                sr += xr * c - xi * s;
                                si += xr * s + xi * c;
                            }
                            br[q + stride * (r * p + k)] = sr * wr - si * wi;
                            bi[q + stride * (r * p + k)] = sr * wi + si * wr;
                        }
                    }
            (ar, br) = (br, ar);
            (ai, bi) = (bi, ai);
        }
        if (ar == re) return;
        ar.CopyTo(re, 0);
        ai.CopyTo(im, 0);
    }

    private static void Four(float[] ar, float[] ai, float[] br, float[] bi, int p, int groups, int stride, float[] cos, float[] sin)
    {
        float c1 = cos[4 * p + 1], s1 = sin[4 * p + 1], c2 = cos[4 * p + 2], s2 = sin[4 * p + 2], c3 = cos[4 * p + 3], s3 = sin[4 * p + 3];
        int from = stride * p, step = stride * groups, to = 4 * stride * p;
        ReadOnlySpan<float> r0 = ar.AsSpan(from, stride), r1 = ar.AsSpan(from + step, stride), r2 = ar.AsSpan(from + 2 * step, stride), r3 = ar.AsSpan(from + 3 * step, stride);
        ReadOnlySpan<float> i0 = ai.AsSpan(from, stride), i1 = ai.AsSpan(from + step, stride), i2 = ai.AsSpan(from + 2 * step, stride), i3 = ai.AsSpan(from + 3 * step, stride);
        for (int q = 0; q < stride; q++)
        {
            float pr = r0[q] + r2[q], pi = i0[q] + i2[q], mr = r0[q] - r2[q], mi = i0[q] - i2[q];
            float sr = r1[q] + r3[q], si = i1[q] + i3[q], dr = r1[q] - r3[q], di = i1[q] - i3[q];
            float yr = mr + di, yi = mi - dr, zr = pr - sr, zi = pi - si, vr = mr - di, vi = mi + dr;
            br[to + q] = pr + sr; bi[to + q] = pi + si;
            br[to + stride + q] = yr * c1 - yi * s1; bi[to + stride + q] = yr * s1 + yi * c1;
            br[to + 2 * stride + q] = zr * c2 - zi * s2; bi[to + 2 * stride + q] = zr * s2 + zi * c2;
            br[to + 3 * stride + q] = vr * c3 - vi * s3; bi[to + 3 * stride + q] = vr * s3 + vi * c3;
        }
    }
}

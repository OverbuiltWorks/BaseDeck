using System.IO;
using BaseDeck.Eq;
using BaseDeck.Sound;

namespace BaseDeck.Tests;

/// <summary>What is done to the voice, on made-up signals only.</summary>
internal static class SoundTests
{
    private const int Rate = VoiceChain.Rate, Frame = VoiceChain.Frame;

    private static VoiceSettings Settings(int noise = 0, string shape = "Natural", bool gate = false, bool even = false, params double[] bands)
    {
        var p = new VoicePreferences { NoiseRemoval = noise, Shape = shape, Gate = gate, EvenLoudness = even, Bands = bands };
        p.Clean();
        return new VoiceSettings(p);
    }

    /// <summary>Through the noise remover, put back in time.</summary>
    private static float[] Denoise(float[] x, float keep = 0)
    {
        var n = new NoiseRemover();
        var y = new float[x.Length + 2 * Frame];
        x.CopyTo(y, 0);
        for (int i = 0; i + Frame <= y.Length; i += Frame) n.Process(y.AsSpan(i, Frame), keep);
        return y[Frame..(Frame + x.Length)];
    }

    private static float[] Tone(double hz, double level, double seconds) =>
        Enumerable.Range(0, (int)(seconds * Rate)).Select(i => (float)(level * Math.Sin(2 * Math.PI * hz * i / Rate))).ToArray();

    private static double Db(ReadOnlySpan<float> x) => 20 * Math.Log10(Math.Max(1e-9, VoiceChain.Rms(x)));

    // ---- Noise removal --------------------------------------------------------------------------------------------------

    /// <summary>
    /// noise-reference.bin holds 100 frames that the original C program made out of the signal below: for each frame the
    /// speech probability, the pitch period, the 22 gains and every 16th sample. (RNNoise v0.1 compiled with clang, plus
    /// the smoothing of gains from v0.1.1.)
    /// </summary>
    [Test] static void NoiseRemovalGivesTheSameAsTheOriginalProgram()
    {
        using var f = new BinaryReader(typeof(SoundTests).Assembly.GetManifestResourceStream("noise-reference.bin")!);
        var n = new NoiseRemover();
        uint seed = 12345;
        double phase = 0;
        var x = new float[Frame];
        for (int k = 0; k < 100; k++)
        {
            for (int i = 0; i < Frame; i++)
            {
                double t = (k * Frame + i) / 48000.0;
                phase += 2 * Math.PI * (140 + 40 * Math.Sin(2 * Math.PI * 0.7 * t)) / 48000;
                if (phase > 2 * Math.PI) phase -= 2 * Math.PI;
                double v = 0;
                for (int h = 1; h <= 20; h++) v += Math.Sin(h * phase) / h;
                double talk = t % 1 < 0.6 ? 0.5 - 0.5 * Math.Cos(2 * Math.PI * 4 * t) : 0;
                seed = seed * 1664525 + 1013904223;
                x[i] = (float)(k < 5 ? 0 : 0.12 * talk * v + 0.02 * (seed / 4294967296.0 * 2 - 1));
            }
            float voice = n.Process(x, 0);
            Check.Near(f.ReadSingle(), voice, 1e-4, $"speech probability in frame {k}");
            Check.Equal((int)f.ReadSingle(), n.Period, $"pitch period in frame {k}");
            for (int b = 0; b < 22; b++) { float g = f.ReadSingle(); if (k >= 5) Check.Near(g, n.Gains[b], 1e-4, $"gain {b} in frame {k}"); }
            for (int i = 0; i < Frame; i += 16) Check.Near(f.ReadSingle(), x[i], 1e-5, $"sample {i} of frame {k}");
        }
    }

    [Test] static void TheFastTransformIsAFourierTransform()
    {
        var r = new Random(3);
        foreach (int n in new[] { 480, 960 })
        {
            float[] re = Enumerable.Range(0, n).Select(_ => r.NextSingle() - .5f).ToArray(), im = Enumerable.Range(0, n).Select(_ => r.NextSingle() - .5f).ToArray();
            float[] a = [.. re], b = [.. im];
            new Fourier(n).Transform(a, b);
            for (int k = 0; k < n; k += 7)
            {
                double sr = 0, si = 0;
                for (int i = 0; i < n; i++) { var (s, c) = Math.SinCos(-2 * Math.PI * ((long)i * k % n) / n); sr += re[i] * c - im[i] * s; si += re[i] * s + im[i] * c; }
                Check.Near(sr, a[k], 1e-4, $"real part {k} of {n}");
                Check.Near(si, b[k], 1e-4, $"imaginary part {k} of {n}");
            }
        }
    }

    [Test] static void WithNoiseRemovalOffTheSoundStaysAsItIs()
    {
        var x = Tone(1000, 0.3, 1).Zip(Tone(6300, 0.1, 1), (a, b) => a + b).ToArray();
        var y = Denoise(x, keep: 1);
        // Except for its filter against rumble below 15 Hz, which turns the phase of 1 kHz a little.
        double m0 = 0, m1 = 0, error = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double v = x[i] + m0;
            (m0, m1) = (m1 - 2 * x[i] + 1.99599 * v, x[i] - 0.996 * v);
            if (i > Rate / 2) error = Math.Max(error, Math.Abs(v - y[i]));
        }
        Check.True(error < 1e-4, $"the same sound, 10 ms later (difference {error})");
    }

    [Test] static void SilenceStaysSilence()
    {
        Check.Equal(0f, VoiceChain.Peak(Denoise(new float[Rate])), "noise removal");
        var chain = new VoiceChain(Settings(3, "Radio", gate: true, even: true));
        var x = new float[Frame];
        for (int i = 0; i < 100; i++) { chain.Process(x); Check.Equal(0f, VoiceChain.Peak(x), "everything on"); }
    }

    [Test] static void ThePitchOfAPulseTrainIsFound()
    {
        var n = new NoiseRemover();
        var x = new float[Frame];
        for (int k = 0; k < 30; k++)
        {
            for (int i = 0; i < Frame; i++) x[i] = (k * Frame + i) % 240 == 0 ? 0.5f : 0;
            n.Process(x, 0);
        }
        Check.Equal(240, n.Period, "200 Hz at 48 kHz");
    }

    private static float[] Noise(string kind, int length)
    {
        var r = new Random(7);
        double White() => r.NextDouble() * 2 - 1;
        var x = new float[length];
        double b0 = 0, b1 = 0, b2 = 0, low = 0;
        for (int i = 0; i < length; i++)
        {
            double w = White(), v = w;
            if (kind == "pink") { b0 = 0.99765 * b0 + w * 0.0990460; b1 = 0.96300 * b1 + w * 0.2965164; b2 = 0.57000 * b2 + w * 1.0526913; v = b0 + b1 + b2 + w * 0.1848; }
            // Air, and a motor's hum with its harmonics.
            if (kind == "fan") { low += (w - low) * 0.08; v = 3 * low; for (int h = 1; h <= 4; h++) v += 0.15 / h * Math.Sin(2 * Math.PI * 118 * h * i / Rate); }
            x[i] = (float)v;
        }
        float scale = 0.01f / VoiceChain.Rms(x); // -40 dB
        for (int i = 0; i < length; i++) x[i] *= scale;
        return x;
    }

    /// <summary>Speech-like: a gliding tone with formants, in syllables, for 2.4 of every 3 seconds.</summary>
    private static float[] Speech(double seconds)
    {
        var x = new float[(int)(seconds * Rate)];
        double phase = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double t = i / (double)Rate, f0 = 130 + 25 * Math.Sin(2 * Math.PI * 0.6 * t);
            phase += 2 * Math.PI * f0 / Rate;
            if (t % 3 >= 2.4) continue;
            double syllable = 0.5 - 0.5 * Math.Cos(2 * Math.PI * 5 * t), v = 0;
            double first = 500 + 200 * Math.Sin(2 * Math.PI * 1.3 * t), second = 1500 + 500 * Math.Sin(2 * Math.PI * 0.9 * t);
            for (int h = 1; h * f0 < 5000; h++)
            {
                double f = h * f0;
                v += Math.Sin(h * phase) * (1 / (1 + Math.Pow((f - first) / 150, 2)) + 0.5 / (1 + Math.Pow((f - second) / 200, 2)) + 0.25 / (1 + Math.Pow((f - 2700) / 300, 2)) + 0.02);
            }
            x[i] = (float)(0.1 * syllable * v);
        }
        return x;
    }

    [Test] static void NoiseGoesAndSpeechStays()
    {
        var speech = Speech(15);
        foreach (string kind in new[] { "white", "pink", "fan" })
            foreach (var (strength, atLeast) in new[] { (2, 17.0), (3, 21.0) })
            {
                var noise = Noise(kind, speech.Length);
                var mixed = speech.Zip(noise, (a, b) => a + b).ToArray();
                var clean = Denoise(mixed, strength == 2 ? Settings(2).NoiseLeft : 0);
                // After the first 3 seconds; pauses from 0.3 s after a word to just before the next.
                double before = 0, after = 0, spoken = 0, kept = 0;
                int pauses = 0, words = 0;
                for (int s = 1; s < 5; s++)
                {
                    int from = (int)((s * 3 + 2.7) * Rate), length = (int)(0.25 * Rate);
                    before += Math.Pow(VoiceChain.Rms(mixed.AsSpan(from, length)), 2);
                    after += Math.Pow(VoiceChain.Rms(clean.AsSpan(from, length)), 2);
                    pauses++;
                    from = s * 3 * Rate; length = (int)(2.4 * Rate);
                    spoken += Math.Pow(VoiceChain.Rms(speech.AsSpan(from, length)), 2);
                    kept += Math.Pow(VoiceChain.Rms(clean.AsSpan(from, length)), 2);
                    words++;
                }
                double less = 10 * Math.Log10(before / after), change = 10 * Math.Log10(kept / spoken);
                Console.WriteLine($"      {kind,-5} noise, {(strength == 2 ? "medium" : "strong")}: pauses {less:0.0} dB quieter, speech {change:0.00} dB");
                Check.True(less >= atLeast, $"{kind} noise is at least {atLeast} dB quieter in pauses ({less:0.0})");
                Check.Near(0, change, 2, $"speech level with {kind} noise");
            }
    }

    // ---- The rest of the chain ------------------------------------------------------------------------------------------

    private static float[] Run(VoiceChain chain, float[] x)
    {
        var y = new float[x.Length / Frame * Frame];
        Array.Copy(x, y, y.Length);
        for (int i = 0; i < y.Length; i += Frame) chain.Process(y.AsSpan(i, Frame));
        return y;
    }

    [Test] static void EveryVoiceShapeHasTheCurveItIsDrawnWith()
    {
        foreach (var shape in VoiceSettings.Shapes)
        {
            var p = new VoicePreferences { NoiseRemoval = 0, Shape = shape.Name, Bands = [3, 0, -4, 0, 2] };
            var curve = VoiceSettings.Curve(p);
            Check.True(curve.Count <= VoiceSettings.MaxFilters, "enough memory for the filters");
            foreach (double hz in new[] { 60.0, 130, 400, 1000, 3000, 9000 })
            {
                var x = Tone(hz, 0.05, 1);
                new VoiceEq().Process(x, new VoiceSettings(p).Filters);
                Check.Near(Biquad.SumDb(curve, hz), Db(x.AsSpan(Rate / 2)) - Db(Tone(hz, 0.05, 1)), 0.05, $"{shape.Name} at {hz} Hz");
            }
            Check.True(VoiceSettings.Curve(new() { Shape = shape.Name }).Max(b => b.Gain) <= 4, "no shape boosts more than 4 dB in one place");
        }
    }

    [Test] static void NothingGetsPastTheLimiter()
    {
        var r = new Random(5);
        var limiter = new Limiter();
        float highest = 0;
        for (int k = 0; k < 3000; k++)
        {
            var x = new float[Frame];
            double loud = r.NextDouble() * 4;
            for (int i = 0; i < Frame; i++) x[i] = (float)(k % 3 == 0 ? loud * (r.NextDouble() * 2 - 1) : k % 3 == 1 ? loud * Math.Sin(i * 0.3) : r.Next(200) == 0 ? 4 : 0.01);
            limiter.Process(x);
            highest = MathF.Max(highest, VoiceChain.Peak(x));
        }
        Check.True(highest <= Limiter.Ceiling, $"never above {Limiter.Ceiling} (was {highest})");
        Check.True(highest > 0.85, $"but close to it ({highest})");
    }

    [Test] static void TheLimiterTurnsDownInsteadOfCuttingOff()
    {
        // Its gain, seen on a tone twice too loud: a clean tone, not a square one.
        var x = Tone(400, 1.8, 1);
        new Limiter().Process(x);
        var last = x.AsSpan(Rate / 2, Rate / 4);
        double c = 0, s = 0;
        for (int i = 0; i < last.Length; i++) { c += last[i] * Math.Cos(2 * Math.PI * 400 * i / Rate); s += last[i] * Math.Sin(2 * Math.PI * 400 * i / Rate); }
        double tone = Math.Sqrt(c * c + s * s) * 2 / last.Length, all = VoiceChain.Rms(last) * Math.Sqrt(2), rest = Math.Sqrt(Math.Max(0, all * all - tone * tone));
        Check.True(rest / tone < 0.03, $"distortion below 3 % ({rest / tone:0.0000})");
        var quiet = Tone(400, 0.5, 1);
        var same = (float[])quiet.Clone();
        new Limiter().Process(same);
        Check.True(same.AsSpan(Limiter.Delay).SequenceEqual(quiet.AsSpan(0, quiet.Length - Limiter.Delay)), "what isn't loud passes unchanged");
    }

    [Test] static void TheGateOpensForAVoiceOnly()
    {
        var gate = new Gate();
        float Level(float voice, double seconds)
        {
            float last = 0;
            for (int i = 0; i < seconds * 100; i++) { var x = Enumerable.Repeat(0.1f, Frame).ToArray(); gate.Process(x, voice, on: true); last = x[^1]; }
            return last;
        }
        Check.Near(0.1, Level(0.9f, 0.3), 0.001, "open while speaking");
        Check.Near(0.1, Level(0.05f, 0.25), 0.001, "still open in a short pause");
        Check.True(Level(0.05f, 1) < 0.0012, "closed in a long one");
        Check.True(Level(0.35f, 0.5) < 0.0012, "half a guess doesn't open it");
        Check.True(Level(0.9f, 0.02) > 0.09, "open within 20 ms");
        var y = Enumerable.Repeat(0.1f, Frame).ToArray();
        for (int i = 0; i < 100; i++) { Array.Fill(y, 0.1f); gate.Process(y, 0, on: false); }
        Check.Equal(0.1f, y[^1], "switched off");
    }

    /// <summary>
    /// A soft consonant (hiss) and then a vowel, after a pause, in a quiet room. The network is sure of a voice only some
    /// 50 ms after the consonant has begun.
    /// </summary>
    [Test] static void TheFirstSoundOfASentenceIsNotSwallowed()
    {
        var r = new Random(9);
        var x = new float[9 * Rate];
        double low = 0, last = 0, phase = 0;
        for (int i = 0; i < x.Length; i++)
        {
            double t = i / (double)Rate % 1.8, white = r.NextDouble() * 2 - 1;
            low += 0.5 * (white - low);
            double hiss = low - last, v = 0.00003 * white;
            last = low;
            if (t is > 1.0 and < 1.08) v += 0.5 * hiss * Math.Min(1, (t - 1) / 0.01);
            if (t is >= 1.07 and < 1.6)
            {
                double f0 = 140 - 30 * (t - 1.07), loud = 0.09 * Math.Min(1, (t - 1.07) / 0.02) * Math.Min(1, (1.6 - t) / 0.05);
                phase += 2 * Math.PI * f0 / Rate;
                for (int h = 1; h * f0 < 5000; h++)
                {
                    double f = h * f0;
                    v += loud * Math.Sin(h * phase) * (1 / (1 + Math.Pow((f - 600) / 150, 2)) + 0.5 / (1 + Math.Pow((f - 1500) / 200, 2)) + 0.25 / (1 + Math.Pow((f - 2700) / 300, 2)) + 0.02);
                }
            }
            x[i] = (float)v;
        }
        // Hear yourself leaves out the delay, which is longer with the gate: both must lie on top of each other.
        float[] open = HearYourself.Process(x, Settings(2)), gated = HearYourself.Process(x, Settings(2, gate: true));
        for (int k = 1; k < 5; k++)
        {
            int at = (int)((k * 1.8 + 1.01) * Rate), vowel = at + Rate / 5, n = Rate / 20;
            double lost = Db(open.AsSpan(at, n)) - Db(gated.AsSpan(at, n));
            Console.WriteLine($"      the gate takes {lost:0.0} dB from the consonant");
            Check.True(lost < 3, $"the consonant is heard ({lost:0.0} dB quieter than without the gate)");
            for (int i = vowel; i < vowel + n; i++) Check.Near(open[i], gated[i], 0.001, "the vowel is the same, at the same time");
            int pause = (int)((k * 1.8 + 0.8) * Rate);
            Check.True(Db(open.AsSpan(pause, n)) - Db(gated.AsSpan(pause, n)) > 30 || Db(gated.AsSpan(pause, n)) < -120, "and the pause is silent");
        }
    }

    [Test] static void TheGateCutsNoEndsOfWords()
    {
        // Each frame carries its own number, so that it is recognised when it comes out.
        const int LastWord = 40, Late = Gate.Delay / Frame;
        var gate = new Gate();
        var x = new float[Frame];
        for (int k = 0; k < 200; k++)
        {
            float voice = k <= LastWord ? 0.9f : 0.01f;
            Array.Fill(x, k + 1);
            float belongs = gate.Process(x, voice, on: true);
            int sound = k - Late;
            if (sound < 0) continue;
            Check.Equal(sound <= LastWord ? 0.9f : 0.01f, belongs, $"the guess that belongs to frame {sound}");
            // It used to close with the 30th frame after the voice.
            if (sound < LastWord + 30) Check.True(x.All(v => v == sound + 1), $"frame {sound} comes through whole, {sound - LastWord} after the voice");
            if (sound == LastWord + 30) Check.True(x[^1] < sound + 1, "then it closes, not later than before");
        }
        Check.True(x[^1] < 2.1, "closed in the end");
    }

    /// <summary>With 50 ms to look ahead the gate often opens in the middle of a sound. A corner or a jump in its gain would be a click.</summary>
    [Test] static void TheGateOpensAndClosesWithoutAClick()
    {
        Check.Equal(50 * Rate / 1000, Gate.Delay, "50 ms");
        // A steady signal shows the gain itself: closed, open, closed again, twice, and once reopened halfway down.
        var gate = new Gate();
        var gain = new List<float>();
        void Run(float voice, int frames) { for (int k = 0; k < frames; k++) { var x = Enumerable.Repeat(1f, Frame).ToArray(); gate.Process(x, voice, on: true); gain.AddRange(x); } }
        Run(0, 200);
        int opens = gain.Count;
        Check.Near(Gate.Closed, gain[^1], 1e-3, "closed");
        Run(0.9f, 60);
        int openAt = gain.FindIndex(opens, g => g > 0.9f) - opens;
        Check.True(openAt < Gate.Delay / 2, $"open {openAt / 48.0:0.0} ms after the guess, long before the sound that caused it comes out");
        Check.Equal(1f, gain[^1], "fully open");
        Run(0, 45); Run(0.9f, 40); Run(0, 200);
        Check.Near(Gate.Closed, gain[^1], 1e-3, "closed again");
        double step = 0, corner = 0;
        for (int i = Gate.Delay + 2; i < gain.Count; i++)
        {
            step = Math.Max(step, Math.Abs(gain[i] - gain[i - 1]));
            corner = Math.Max(corner, Math.Abs(gain[i] - 2 * gain[i - 1] + gain[i - 2]));
        }
        Console.WriteLine($"      largest step {step:0.00000}, largest corner {corner:0.0000000}");
        Check.True(step < 0.0025, $"no jump ({step})");
        Check.True(corner < 0.0002, $"no corner ({corner}); a gain that starts at full speed has one of 0.01");

        // And what is heard: next to no energy far above a low tone, where a click has most of its own.
        var tone = Tone(200, 0.5, 6);
        var heard = (float[])tone.Clone();
        var g2 = new Gate();
        for (int k = 0; k < heard.Length / Frame; k++) g2.Process(heard.AsSpan(k * Frame, Frame), k % 120 < 50 ? 0.9f : 0, on: true);
        double High(float[] s) { double most = 0; for (int i = Gate.Delay + 8; i < s.Length; i++) { double d = 0; double[] c = [1, -4, 6, -4, 1]; for (int j = 0; j < 5; j++) d += c[j] * s[i - j]; most = Math.Max(most, Math.Abs(d)); } return most; }
        Check.True(High(heard) < 2e-4, $"no click ({High(heard):0.0000000})");
    }

    [Test] static void SwitchingTheGateDoesNotClick()
    {
        // The delay is 88 and a half turns of this tone: the late sound is just the opposite of the direct one.
        var x = Tone(88.5 * Rate / Gate.Delay, 0.3, 4);
        var y = (float[])x.Clone();
        var gate = new Gate();
        bool on = false;
        for (int k = 0; k < y.Length / Frame; k++)
        {
            // Also the other way before the sound that was waiting is through.
            if (k is 50 or 101 or 150 or 153 or 154 or 201 or 260) on = !on;
            gate.Process(y.AsSpan(k * Frame, Frame), 0.9f, on);
        }
        double Step(float[] s) { double most = 0; for (int i = 1; i < s.Length; i++) most = Math.Max(most, Math.Abs(s[i] - s[i - 1])); return most; }
        double allowed = Step(x) + 2.1 * 0.3 / Frame;
        Check.True(Step(y) <= allowed, $"no jump: at most {allowed:0.0000} from one sample to the next (was {Step(y):0.0000})");
        Check.True(y.AsSpan(0, 50 * Frame).SequenceEqual(x.AsSpan(0, 50 * Frame)), "off, nothing is changed or late");
        Check.True(y.AsSpan(51 * Frame, 50 * Frame).SequenceEqual(x.AsSpan(51 * Frame - Gate.Delay, 50 * Frame)), "on, it is the same sound, later");
        Check.True(y.AsSpan(102 * Frame, 48 * Frame).SequenceEqual(x.AsSpan(102 * Frame, 48 * Frame)), "off again, it is on time");
    }

    [Test] static void LoudnessIsEvenedOut()
    {
        // The same words 20 dB apart: what is left of the difference.
        float[] speech = Speech(12);
        double Out(double gain, bool even) => Db(Run(new VoiceChain(Settings(2, even: even)), speech.Select(x => (float)(x * gain)).ToArray()).AsSpan(9 * Rate, 2 * Rate));
        double loud = Out(1.5, true), quiet = Out(0.15, true), was = Out(1.5, false) - Out(0.15, false);
        Console.WriteLine($"      loud {loud:0.0} dB, quiet {quiet:0.0} dB; without: {was:0.0} dB apart");
        Check.True(loud - quiet < 6, $"20 dB become less than 6 ({loud - quiet:0.0})");
        Check.True(was > 18, "and stay 20 when it is off");

        // Pauses aren't pumped up.
        var leveler = new Leveler();
        for (int i = 0; i < 1000; i++) { var x = Enumerable.Repeat(0.0005f, Frame).ToArray(); leveler.Process(x, 0.1f, on: true); }
        Check.Equal(0f, leveler.GainDb, "gain after ten seconds without a voice");
    }

    [Test] static void BrokenSamplesGiveSilenceNotAStuckFilter()
    {
        var speech = Speech(3);
        foreach (float bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, 1e30f, -1e30f })
        {
            var chain = new VoiceChain(Settings(2, "Radio", gate: true, even: true, 9, 9, 9, 9, 9));
            var x = (float[])speech.Clone();
            for (int i = Rate; i < Rate + 2000; i++) x[i] = bad;
            var y = Run(chain, x);
            Check.True(y.All(float.IsFinite), $"only numbers come out ({bad})");
            Check.True(VoiceChain.Peak(y) <= Limiter.Ceiling, $"never too loud ({bad})");
            Check.True(VoiceChain.Rms(y.AsSpan(2 * Rate, Rate / 4)) > 0.01, $"the voice is back a second later ({bad})");
        }
    }

    [Test] static void TheWorkFitsManyTimesIntoItsTimeAndAllocatesNothing()
    {
        var chain = new VoiceChain(Settings(2, "Radio", gate: true, even: true, 1, 2, 3, 4, 5));
        var speech = Speech(3);
        var noise = Noise("pink", speech.Length);
        var x = speech.Zip(noise, (a, b) => a + b).ToArray();
        var frame = new float[Frame];
        void Once(int k) { x.AsSpan(k % 300 * Frame, Frame).CopyTo(frame); chain.Process(frame); }
        for (int k = 0; k < 600; k++) Once(k); // until it is compiled
        double worst = 0;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        long memory = GC.GetAllocatedBytesForCurrentThread();
        for (int k = 0; k < 1500; k++)
        {
            double at = clock.Elapsed.TotalMilliseconds;
            Once(k);
            worst = Math.Max(worst, clock.Elapsed.TotalMilliseconds - at);
        }
        double average = clock.Elapsed.TotalMilliseconds / 1500;
        memory = GC.GetAllocatedBytesForCurrentThread() - memory;
        Check.Equal(0L, memory, "bytes allocated in 15 seconds of sound");
        Console.WriteLine($"      {average:0.000} ms of work for 10 ms of sound, {worst:0.00} at worst");
        Check.True(average < 2, $"far below 10 ms also on a busy PC ({average:0.00})");
    }

    // ---- Two clocks -----------------------------------------------------------------------------------------------------

    [Test] static void TwoClocksStayTogetherForAnHour()
    {
        foreach (double ppm in new[] { 300.0, -300 })
        {
            var buffer = new DriftBuffer();
            var r = new Random(11);
            double[] lateness = new double[2];
            float[] block = new float[Frame], heard = new float[Frame];
            double phase = 0, step = 2 * Math.PI * 440 / Rate, nextIn = 0, nextOut = 0.004, least = double.MaxValue, most = 0, jump = 0;
            float last = 0;
            for (double t = 0; t < 3600;)
            {
                // Each side is a block of 10 ms by its own clock, up to 3 ms late.
                if (nextIn <= nextOut)
                {
                    t = nextIn;
                    for (int i = 0; i < Frame; i++) { block[i] = (float)Math.Sin(phase); phase += step; }
                    phase %= 2 * Math.PI;
                    buffer.Write(block);
                    nextIn = Next(nextIn, 0.01 / (1 + ppm / 1e6), 0);
                }
                else
                {
                    t = nextOut;
                    if (t > 60) { least = Math.Min(least, buffer.Waiting); most = Math.Max(most, buffer.Waiting); }
                    buffer.Read(heard);
                    if (t > 1) foreach (float x in heard) { jump = Math.Max(jump, Math.Abs(x - last)); last = x; }
                    else last = heard[^1];
                    nextOut = Next(nextOut, 0.01, 1);
                }
            }
            Console.WriteLine($"      {ppm:+0;-0} ppm: {least / 48:0.0} to {most / 48:0.0} ms waiting, speed {(buffer.Speed - 1) * 1e6:+0;-0} ppm");
            Check.Equal(0, buffer.RanEmpty, "times it ran empty");
            Check.Equal(0, buffer.Skipped, "times it skipped");
            Check.Near(ppm, (buffer.Speed - 1) * 1e6, 150, "the speed found");
            // A 440 Hz tone changes by at most 0.0576 from one sample to the next: more would be a click.
            Check.True(jump < 0.0585, $"no clicks (largest step {jump:0.0000})");

            double Next(double now, double length, int which)
            {
                double late = lateness[which];
                lateness[which] = r.NextDouble() * 0.003;
                return now - late + length + lateness[which];
            }
        }
    }

    [Test] static void RunningEmptyAndTooFullIsSmoothedOver()
    {
        var buffer = new DriftBuffer();
        var tone = Tone(200, 0.5, 2);
        var y = new List<float>();
        var part = new float[Frame];
        int at = 0;
        void Write(int blocks) { for (; blocks > 0; blocks--, at += Frame) buffer.Write(tone.AsSpan(at, Frame)); }
        void Read(int blocks) { for (; blocks > 0; blocks--) { buffer.Read(part); y.AddRange(part); } }
        Read(2);
        Check.True(y.All(v => v == 0), "silence before there is enough");
        for (int i = 0; i < 20; i++) { Write(1); Read(1); }
        Read(6); // the microphone has stopped
        Check.Equal(1, buffer.RanEmpty, "ran empty");
        Check.True(y.TakeLast(Frame).All(v => v == 0), "silence then");
        for (int i = 0; i < 20; i++) { Write(1); Read(1); }
        Write(10); // the PC was busy
        for (int i = 0; i < 20; i++) { Write(1); Read(1); }
        Check.Equal(1, buffer.Skipped, "skipped ahead");
        Check.True(buffer.Waiting < DriftBuffer.TooFull, "back to a short delay");
        double jump = 0;
        for (int i = 1; i < y.Count; i++) jump = Math.Max(jump, Math.Abs(y[i] - y[i - 1]));
        Check.True(jump < 0.02, $"no clicks anywhere (largest step {jump:0.0000})");
        buffer.Write(new float[40_000]); // far more than fits
        buffer.Read(part);
        Check.True(buffer.Waiting < DriftBuffer.TooFull, "and still in order");
    }
}

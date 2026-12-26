using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Sound;
using BaseDeck.UI;

namespace BaseDeck.Tests;

/// <summary>3D sound: the head model, the renderer, the sample, and the card with a simulated Windows. Nothing is played.</summary>
internal static class SpatialTests
{
    private const int Rate = BinauralRenderer.SampleRate;

    // The head

    [Test] static void TheHeadModelHasThePublishedNumbers()
    {
        foreach (var (angle, alpha, b0, b1, at1k, at5k, at16k, us) in new[]
        {
            (0.0, 2.0000, 1.924499, -1.773498, 3.38, 5.84, 6.01, -255.1), (30, 1.8186, 1.756764, -1.605762, 2.80, 5.03, 5.19, -220.9),
            (60, 1.3436, 1.317627, -1.166625, 1.19, 2.46, 2.56, -127.6), (90, 0.7564, 0.774823, -0.623822, -0.80, -2.25, -2.42, 0.0),
            (120, 0.2814, 0.335686, -0.184685, -1.94, -8.87, -10.90, 133.6), (150, 0.1000, 0.167951, -0.016949, -2.13, -11.93, -19.14, 267.1),
            (180, 0.2814, 0.335686, -0.184685, -1.94, -8.87, -10.90, 400.7),
        })
        {
            var h = BinauralHead.Shadow(angle, Rate);
            Check.Near(alpha, BinauralHead.Alpha(angle), 0.0001, $"alpha at {angle}");
            Check.Near(b0, h.B0, 0.000001, $"b0 at {angle}");
            Check.Near(b1, h.B1, 0.000001, $"b1 at {angle}");
            Check.Near(-0.848998, h.A1, 0.000001, $"a1 at {angle}");
            Check.Near(us, BinauralHead.Delay(angle) * 1e6, 0.1, $"delay at {angle}");
            foreach (var (f, db) in new[] { (1000, at1k), (5000, at5k), (16000, at16k) })
            {
                var z = System.Numerics.Complex.Exp(new(0, -2 * Math.PI * f / Rate));
                Check.Near(db, 20 * Math.Log10(((h.B0 + h.B1 * z) / (1 + h.A1 * z)).Magnitude), 0.01, $"{f} Hz at {angle}");
            }
        }
    }

    [Test] static void TheEarsHearASideSourceApartByTheKnownTime()
    {
        double Apart(double az) => (BinauralHead.Delay(BinauralHead.EarAngle(az, false)) - BinauralHead.Delay(BinauralHead.EarAngle(az, true))) * 1e6;
        Check.Near(261, Apart(30), 1, "30 degrees");
        Check.Near(656, Apart(90), 1, "90 degrees");
        Check.Near(-656, Apart(-90), 1, "the other side");
        Check.Near(0, Apart(0), 0.001, "in front");
        Check.Near(0, Apart(180), 0.001, "behind");
    }

    // The renderer

    private static float[] Render(float room, Func<int, int, float> sample, int frames = Rate, int block = 480)
    {
        var x = new float[frames * 8];
        for (int i = 0; i < frames; i++) for (int c = 0; c < 8; c++) x[i * 8 + c] = sample(i, c);
        var y = new float[frames * 2];
        var r = new BinauralRenderer(room);
        for (int at = 0; at < frames; at += block)
        {
            int n = Math.Min(block, frames - at);
            Check.Equal(n, r.Process(x.AsSpan(at * 8, n * 8), y.AsSpan(at * 2, n * 2)), "frames");
        }
        return y;
    }

    private static float[] Click(int channel, float room = 0) => Render(room, (i, c) => i == 0 && c == channel ? 0.5f : 0, 4096);

    private static double Power(float[] y, int ear) { double p = 0; for (int i = ear; i < y.Length; i += 2) p += (double)y[i] * y[i]; return p; }

    /// <summary>Response in dB at a frequency, both ears' power together, or one ear's.</summary>
    private static double Db(float[] y, double f, int ear = -1)
    {
        double power = 0;
        for (int e = 0; e < 2; e++)
        {
            if (ear >= 0 && ear != e) continue;
            var sum = System.Numerics.Complex.Zero;
            for (int i = 0; i < y.Length / 2; i++) sum += y[2 * i + e] * System.Numerics.Complex.Exp(new(0, -2 * Math.PI * f * i / Rate));
            power += sum.Real * sum.Real + sum.Imaginary * sum.Imaginary;
        }
        return 10 * Math.Log10(Math.Max(power, 1e-20) / (0.5 * 0.5 * BinauralRenderer.Headroom * BinauralRenderer.Headroom));
    }

    /// <summary>How much later the left ear hears it than the right one, in samples: the best match of the two.</summary>
    private static int LeftLater(float[] y)
    {
        double best = 0; int at = 0;
        for (int lag = -40; lag <= 40; lag++)
        {
            double s = 0;
            for (int i = 50; i < y.Length / 2 - 50; i++) s += y[2 * (i + lag)] * y[2 * i + 1];
            if (s > best) (best, at) = (s, lag);
        }
        return at;
    }

    [Test] static void EveryChannelIsHeardFromItsOwnSide()
    {
        // Front left, front right, centre, bass, back left, back right, side left, side right.
        foreach (var (channel, side, samples) in new[] { (0, -1, 12.5), (1, 1, 12.5), (2, 0, 0), (3, 0, 0), (4, -1, 12.5), (5, 1, 12.5), (6, -1, 31.5), (7, 1, 31.5) })
        {
            var y = Click(channel);
            double left = Power(y, 0), right = Power(y, 1);
            Check.True(left > 0 && right > 0, $"channel {channel} reaches both ears");
            if (side == 0) Check.Near(0, 10 * Math.Log10(right / left), 0.01, $"channel {channel} is as loud on both sides");
            else Check.True(side * 10 * Math.Log10(right / left) > 5, $"channel {channel} is louder on its side ({10 * Math.Log10(right / left):0.0} dB)");
            Check.Near(side * samples, LeftLater(y), 1.5, $"channel {channel}: time between the ears");
        }
    }

    [Test] static void LeftAndRightAreMirrorImages()
    {
        foreach (var (l, r) in new[] { (0, 1), (4, 5), (6, 7) })
        {
            var a = Click(l, 0.5f); var b = Click(r, 0.5f);
            for (int i = 0; i < a.Length / 2; i++)
                if (Math.Abs(a[2 * i] - b[2 * i + 1]) > 1e-6 || Math.Abs(a[2 * i + 1] - b[2 * i]) > 1e-6) throw new Exception($"channels {l} and {r} differ at {i}");
        }
    }

    [Test] static void BehindSoundsDifferentFromInFront()
    {
        var front = Click(1); var back = Click(5);
        double Difference(double f) => Db(back, f) - Db(front, f);
        Check.True(Difference(10000) < -3, $"less treble from behind ({Difference(10000):0.0} dB)");
        Check.Near(0, Difference(200), 1.5, "the bass is alike");
        // With a room, the walls answer at other times too.
        var a = Click(1, 1); var b = Click(5, 1);
        int First(float[] y) { double top = y.Max(Math.Abs); for (int i = 250; i < y.Length / 2; i++) if (Math.Abs(y[2 * i + 1]) > top * 0.05) return i; return 0; }
        Check.True(Math.Abs(First(a) - First(b)) > 48, $"the first echo comes at another time ({First(a)}, {First(b)})");
    }

    [Test] static void BassIsPassedToBothEarsUnfiltered()
    {
        var y = Click(3);
        int at = BinauralRenderer.Latency;
        Check.Near(0.5 * Math.Sqrt(0.5) * BinauralRenderer.Headroom, y[2 * at], 1e-6, "left");
        Check.Near(y[2 * at], y[2 * at + 1], 0, "right");
        Check.Near(y[2 * at] * y[2 * at], Power(y, 0), 1e-9, "nothing else");
    }

    [Test] static void TheToneOfTheFrontPairStaysNearFlat()
    {
        double Range(IEnumerable<double> values) { var v = values.ToArray(); return (v.Max() - v.Min()) / 2; }
        var f = Enumerable.Range(0, 25).Select(i => 50 * Math.Pow(2, i / 3.0)).ToArray();
        var one = Click(0);
        var both = Render(0, (i, c) => i == 0 && c < 2 ? 0.5f : 0, 4096);
        // Music has parts that both speakers play and parts that only one does; half of each is typical.
        double[] typical = f.Select(x => 10 * Math.Log10((Math.Pow(10, Db(both, x) / 10) + 2 * Math.Pow(10, Db(one, x) / 10)) / 2)).ToArray();
        Check.True(Range(typical) < 1.5, $"typical music within ±{Range(typical):0.00} dB");
        Check.True(Range(f.Select(x => Db(one, x))) < 2.2, $"one speaker within ±{Range(f.Select(x => Db(one, x))):0.00} dB");
        foreach (int c in new[] { 2, 6, 7 }) Check.True(Range(f.Append(16000).Select(x => Db(Click(c), x))) < 0.3, $"channel {c} is flat");
        Console.WriteLine($"      front pair: typical ±{Range(typical):0.00} dB, one side ±{Range(f.Select(x => Db(one, x))):0.00} dB, mono ±{Range(f.Select(x => Db(both, x))):0.00} dB");
    }

    /// <summary>Pink-like noise, the same every time.</summary>
    private static float[][] Noise(int count, double level = 0.05, int frames = Rate * 2)
    {
        var random = new Random(3);
        return Enumerable.Range(0, count).Select(_ =>
        {
            double a = 0, b = 0, c = 0;
            return Enumerable.Range(0, frames).Select(_ =>
            {
                double w = 2 * random.NextDouble() - 1;
                a = 0.99765 * a + w * 0.0990460; b = 0.96300 * b + w * 0.2965164; c = 0.57000 * c + w * 1.0526913;
                return (float)(level * (a + b + c + w * 0.1848));
            }).ToArray();
        }).ToArray();
    }

    [Test] static void ItIsAsLoudAsStereoWhateverTheRoom()
    {
        var n = Noise(3);
        float Front(int i, int c) => c switch { 0 => (n[0][i] + n[2][i]) * 0.7071f, 1 => (n[1][i] + n[2][i]) * 0.7071f, _ => 0 };
        var plain = new float[n[0].Length * 2];
        BinauralRenderer.Downmix(Enumerable.Range(0, n[0].Length * 8).Select(i => Front(i / 8, i % 8)).ToArray(), plain);
        double stereo = BinauralDemo.LoudnessOf(plain);
        foreach (float room in new[] { 0, 0.3f, 1 })
        {
            double around = BinauralDemo.LoudnessOf(Render(room, Front, n[0].Length));
            Console.WriteLine($"      room {room}: {around - stereo:+0.00;-0.00} dB against stereo");
            Check.Near(stereo, around, 0.5, $"loudness with room {room}");
        }
        // And from every direction.
        double front = BinauralDemo.LoudnessOf(Render(0, (i, c) => c == 0 ? n[0][i] : 0, n[0].Length));
        foreach (int channel in new[] { 2, 4, 5, 6, 7 })
            Check.Near(front, BinauralDemo.LoudnessOf(Render(0, (i, c) => c == channel ? n[0][i] : 0, n[0].Length)), 1.5, $"channel {channel} against front left");
    }

    [Test] static void NothingGetsPastTheCeiling()
    {
        var n = Noise(8, 0.6, Rate);
        foreach (var y in new[] { Render(1, (_, _) => 1, Rate / 2), Render(0.5f, (i, c) => n[c][i]), Render(0, (i, c) => i / 50 % 2 == 0 ? 1 : -1, Rate / 2), Render(1, (i, c) => i % 4800 == 0 ? 30 : 0) })
        {
            float top = y.Max(Math.Abs);
            Check.True(top <= BinauralRenderer.Ceiling, $"peak {top}");
            Check.True(top > BinauralRenderer.Ceiling * 0.8, $"not turned down more than needed ({top})");
        }
    }

    [Test] static void TheLimiterLeavesQuietSoundAloneAndTurnsBothSidesAlike()
    {
        var l = Enumerable.Range(0, 9600).Select(i => 0.5f * MathF.Sin(i * 0.05f)).ToArray();
        var r = l.Select(v => v * 0.5f).ToArray();
        var (a, b) = ((float[])l.Clone(), (float[])r.Clone());
        var limiter = new BinauralLimiter(0.891f);
        limiter.Process(a, b);
        for (int i = BinauralLimiter.Latency; i < a.Length; i++) if (a[i] != l[i - BinauralLimiter.Latency]) throw new Exception($"changed at {i}");
        for (int i = 0; i < l.Length; i++) { a[i] = l[i] * 4; b[i] = r[i] * 4; }
        limiter.Process(a, b);
        for (int i = 200; i < a.Length; i++) if (Math.Abs(a[i] - 2 * b[i]) > 1e-4 && Math.Abs(a[i]) < 0.89) throw new Exception($"the sides moved at {i}: {a[i]} {b[i]}");
    }

    [Test] static void SilenceStaysSilenceAndSoundFadesToIt()
    {
        Check.True(Render(1, (_, _) => 0).All(v => v == 0), "silence");
        var y = Render(1, (i, c) => i < 480 ? 0.3f * MathF.Sin(i * 0.3f + c) : 0);
        Check.True(y.Take(2000).Any(v => v != 0), "there was sound");
        Check.True(y.Skip(Rate).All(v => v == 0), "silent again within half a second");
    }

    [Test] static void BrokenSamplesDoNoLastingHarm()
    {
        var y = Render(0.5f, (i, c) => i == 100 ? float.NaN : i == 200 ? float.PositiveInfinity : i is > 300 and < 400 ? float.MaxValue : i > 20000 ? 0.1f * MathF.Sin(i * 0.1f) : 0);
        Check.True(y.All(float.IsFinite), "all numbers");
        Check.True(y.Skip(60000).Any(v => Math.Abs(v) > 0.01), "still playing");
        var r = new BinauralRenderer { Room = float.NaN };
        Check.Equal(0f, r.Room, "a broken setting");
        r.Room = 7;
        Check.Equal(1f, r.Room, "too large a setting");
    }

    [Test] static void AnyBlockSizeGivesTheSameSoundAndNothingIsAllocated()
    {
        var n = Noise(8, 0.1, 9600);
        var a = Render(0.4f, (i, c) => n[c][i], 9600, 9600);
        foreach (int block in new[] { 1, 37, 256, 480 })
        {
            var b = Render(0.4f, (i, c) => n[c][i], 9600, block);
            for (int i = 0; i < a.Length; i++) if (Math.Abs(a[i] - b[i]) > 1e-5) throw new Exception($"block {block} differs at {i}: {a[i]} {b[i]}");
        }

        var r = new BinauralRenderer(0.5f);
        var x = new float[480 * 8]; var y = new float[480 * 2];
        for (int i = 0; i < x.Length; i++) x[i] = n[i % 8][i / 8];
        r.Process(x, y);
        long Allocated()
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) { r.Room = i % 2; r.Process(x, y); }
            r.Reset();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
        // Best of a few: the runtime itself now and then allocates while it compiles a busy method again.
        Check.Equal(0L, Enumerable.Range(0, 4).Min(_ => Allocated()), "bytes allocated");
    }

    [Test] static void ItIsFastEnoughToRunAllDay()
    {
        var n = Noise(8, 0.1, 480);
        var x = new float[480 * 8]; var y = new float[480 * 2];
        for (int i = 0; i < x.Length; i++) x[i] = n[i % 8][i / 8];
        var r = new BinauralRenderer(0.5f);
        for (int i = 0; i < 300; i++) r.Process(x, y);
        double Seconds() { var clock = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 200; i++) r.Process(x, y); return clock.Elapsed.TotalSeconds; }
        double busy = Enumerable.Range(0, 3).Min(_ => Seconds()) / 2; // 200 blocks are 2 s of sound
        Array.Clear(x);
        for (int i = 0; i < 100; i++) r.Process(x, y);
        double idle = Enumerable.Range(0, 3).Min(_ => Seconds()) / 2;
        Console.WriteLine($"      all channels {busy * 100:0.00} % of a core, silence {idle * 100:0.00} %, {BinauralRenderer.Latency * 1000.0 / Rate:0.0} ms late");
        Check.True(busy < 0.25, $"less than a quarter of a core even on a busy PC ({busy * 100:0.0} %)");
        Check.True(idle < busy, "silence is cheaper");
    }

    // The sample

    private static float[] Part(float[] y, double from, double to) => y[((int)(from * Rate) * 2)..((int)(to * Rate) * 2)];

    [Test] static void TheSampleIsSafeToPlayAndEquallyLoudBothWays()
    {
        var (stereo, around) = BinauralDemo.Render();
        foreach (var y in new[] { stereo, around })
        {
            Check.Equal(BinauralDemo.Seconds * Rate * 2, y.Length, "length");
            Check.True(y.All(float.IsFinite), "all numbers");
            double peak = 20 * Math.Log10(y.Max(Math.Abs)), loud = BinauralDemo.LoudnessOf(y);
            Console.WriteLine($"      peak {peak:0.0} dBFS, loudness {loud:0.0} LUFS");
            Check.True(peak < -3, $"peak {peak:0.0} dBFS");
            Check.True(loud is < -20 and > -40, $"modest level ({loud:0.0} LUFS)");
            Check.True(Part(y, 0, 0.01).Concat(Part(y, 7.98, 8)).All(v => Math.Abs(v) < 0.001), "starts and ends without a click");
        }
        Check.Near(BinauralDemo.LoudnessOf(stereo), BinauralDemo.LoudnessOf(around), 0.5, "loudness");
    }

    [Test] static void TheStepsWalkRoundTheHead()
    {
        var (stereo, around) = BinauralDemo.Render();
        double Right(float[] y, double at) { var p = Part(y, at, at + 0.4); return 10 * Math.Log10(Power(p, 1) / Power(p, 0)); }
        Check.Near(0, Right(around, 0), 0.5, "starts in front");
        Check.True(Right(around, 2) > 2.5, $"then right ({Right(around, 2):0.0} dB)");
        Check.Near(0, Right(around, 4), 0.5, "then behind");
        Check.True(Right(around, 6) < -2.5, $"then left ({Right(around, 6):0.0} dB)");
        Check.Near(31, LeftLater(Part(around, 2, 2.4)), 2, "the right ear hears it first");
        Check.Near(-31, LeftLater(Part(around, 6, 6.4)), 2, "the left ear hears it first");
        Check.Equal(0, LeftLater(Part(stereo, 1, 1.4)), "stereo has no time between the ears");
        Check.Near(90, BinauralDemo.DirectionAt(2), 0.001, "the picture says right too");

        // The same step from in front and from behind: alike in stereo, not in 3D.
        var random = Noise(1, 0.2, Rate)[0];
        float[] From(double az, bool threeD)
        {
            var gains = BinauralDemo.Pan(az);
            if (threeD) return Render(0, (i, c) => random[i] * gains[c]);
            var y = new float[Rate * 2];
            BinauralRenderer.Downmix(Enumerable.Range(0, Rate * 8).Select(i => random[i / 8] * gains[i % 8]).ToArray(), y);
            return y;
        }
        double Tone(float[] y) => Db(y, 8000) - Db(y, 300);
        Check.Near(Tone(From(30, false)), Tone(From(150, false)), 0.01, "stereo: no difference");
        Check.True(Tone(From(30, true)) - Tone(From(150, true)) > 3, "3D: less treble from behind");
    }

    [Test] static void SoundBetweenTwoSpeakersIsSharedAtEqualPower()
    {
        for (int az = -360; az <= 360; az += 15)
        {
            var g = BinauralDemo.Pan(az);
            Check.Near(1, g.Sum(v => v * v), 1e-5, $"power at {az}");
            Check.True(g.Count(v => v > 1e-6) is 1 or 2 && g[3] == 0, $"speakers at {az}");
        }
        Check.Near(1, BinauralDemo.Pan(90)[7], 1e-6, "right is the right side speaker");
        Check.Near(1, BinauralDemo.Pan(-150)[4], 1e-6, "behind left is the back left speaker");
    }

    [Test] static void TheWavFileIsWellFormed()
    {
        var wav = BinauralDemo.Wav([0, 1, -1, 0.5f]);
        Check.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Check.Equal("WAVEfmt ", System.Text.Encoding.ASCII.GetString(wav, 8, 8));
        Check.Equal("data", System.Text.Encoding.ASCII.GetString(wav, 36, 4));
        Check.Equal(wav.Length - 8, BitConverter.ToInt32(wav, 4), "file size");
        Check.Equal(8, BitConverter.ToInt32(wav, 40), "data size");
        Check.Equal(48000, BitConverter.ToInt32(wav, 24), "rate");
        Check.Equal("0 32767 -32767 16384", string.Join(" ", Enumerable.Range(0, 4).Select(i => BitConverter.ToInt16(wav, 44 + 2 * i))), "samples");
    }

    // The way to Windows, up to its door

    [Test] static void WindowsIsAskedAboutTheRightDevice()
    {
        const string id = "{0.0.0.00000000}.{01234567-89ab-cdef-0123-456789abcdef}";
        Check.Equal(@"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{01234567-89ab-cdef-0123-456789abcdef}#{e6327cad-dcec-4949-ae8a-991e976a79d2}", WindowsSpatialSound.DevicePath(id));
        Check.Equal(WindowsSpatialSound.DevicePath(id), WindowsSpatialSound.DevicePath(WindowsSpatialSound.DevicePath(id)), "twice is once");
        Check.Equal("ms-settings:sound-properties?endpointId=" + id, WindowsSpatialSound.SettingsLink(id));
        Check.Equal("ms-settings:sound", WindowsSpatialSound.SettingsLink(null));
    }

    /// <summary>Places counted in windows.media.audio.idl: three for IUnknown, three for IInspectable, then the interface's own.</summary>
    [Test] static void TheMethodsAreWhereWindowsHasThem()
    {
        foreach (var (type, method, slot) in new[]
        {
            (typeof(ISpatialConfigurationStatics), "GetForDeviceId", 6), (typeof(ISpatialConfiguration), "IsSpatialAudioSupported", 7),
            (typeof(ISpatialConfiguration), "ActiveSpatialAudioFormat", 9), (typeof(ISpatialConfiguration), "DefaultSpatialAudioFormat", 10),
            (typeof(ISpatialConfiguration), "SetDefaultSpatialAudioFormatAsync", 11), (typeof(ISpatialOperation), "GetResults", 8),
            (typeof(ISpatialResult), "Status", 6), (typeof(IAsyncOperationInfo), "Status", 7), (typeof(IAsyncOperationInfo), "ErrorCode", 8), (typeof(IAsyncOperationInfo), "Cancel", 9),
        })
            Check.Equal(slot, Marshal.GetStartComSlot(type) + Array.IndexOf(type.GetMethods().OrderBy(m => m.MetadataToken).ToArray(), type.GetMethod(method)), $"{type.Name}.{method}");
    }

    [ComImport, Guid("44A9796F-723E-4FDF-A218-033E75B0C084"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUriFactory
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        [PreserveSig] int CreateUri(IntPtr text, out IUri uri);
    }

    [ComImport, Guid("9E365E57-48B2-4160-956F-C7385120BBFC"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUri
    {
        void GetIids(); void GetRuntimeClassName(); void GetTrustLevel();
        [PreserveSig] int AbsoluteUri(out IntPtr text);
    }

    /// <summary>The same way of calling, with a class of Windows that only takes text apart: it has nothing to do with sound.</summary>
    [Test] static async Task ThisWayOfCallingWindowsWorks()
    {
        await Task.Run(() =>
        {
            var factory = WindowsSpatialSound.Activate<IUriFactory>("Windows.Foundation.Uri");
            Check.Equal(0, WindowsSpatialSound.UseText("HTTP://example.com/a", h => (factory.CreateUri(h, out var u), u), out var uri), "created");
            Check.Equal("http://example.com/a", WindowsSpatialSound.RawText(uri.AbsoluteUri));
        });
        Check.Throws<COMException>(() => WindowsSpatialSound.Activate<IUriFactory>("BaseDeck.NoSuchClass"), "a class that doesn't exist");
    }

    /// <summary>Plays Windows' part behind the real calling code.</summary>
    private sealed class FakeWindows : ISpatialConfigurationStatics, ISpatialConfiguration, ISpatialOperation, ISpatialResult, IAsyncOperationInfo
    {
        public string? Asked;
        public string Chosen = "", Active = "";
        public int Result, Answer, State = 1, Error, Sets, ActiveAfterReads, GoneAfterSet;
        public bool Keeps = true, Cancelled;

        private static int Give(string text, out IntPtr h) => WindowsSpatialSound.WindowsCreateString(text, text.Length, out h);
        void ISpatialConfigurationStatics.GetIids() { } void ISpatialConfigurationStatics.GetRuntimeClassName() { } void ISpatialConfigurationStatics.GetTrustLevel() { }
        void ISpatialConfiguration.GetIids() { } void ISpatialConfiguration.GetRuntimeClassName() { } void ISpatialConfiguration.GetTrustLevel() { }
        void ISpatialOperation.GetIids() { } void ISpatialOperation.GetRuntimeClassName() { } void ISpatialOperation.GetTrustLevel() { }
        void ISpatialResult.GetIids() { } void ISpatialResult.GetRuntimeClassName() { } void ISpatialResult.GetTrustLevel() { }
        void IAsyncOperationInfo.GetIids() { } void IAsyncOperationInfo.GetRuntimeClassName() { } void IAsyncOperationInfo.GetTrustLevel() { }

        public int GetForDeviceId(IntPtr id, out ISpatialConfiguration? c) {
            Asked = Read(id); c = this;
            return Sets > 0 && GoneAfterSet-- > 0 ? unchecked((int)0x80070490) : 0;
        }
        private static string Read(IntPtr h) => WindowsSpatialSound.RawText((out IntPtr copy) => { copy = Copy(h); return 0; });
        [DllImport("combase.dll")] private static extern int WindowsDuplicateString(IntPtr h, out IntPtr copy);
        private static IntPtr Copy(IntPtr h) { WindowsDuplicateString(h, out var copy); return copy; }

        public int DeviceId(out IntPtr id) => Give(Asked ?? "", out id);
        public int IsSpatialAudioSupported(out byte supported) { supported = 1; return 0; }
        public int IsSpatialAudioFormatSupported(IntPtr format, out byte supported) { supported = 1; return 0; }
        public int ActiveSpatialAudioFormat(out IntPtr format)
        {
            if (Sets > 0 && Keeps && ActiveAfterReads-- <= 0) Active = Chosen;
            return Give(Active, out format);
        }
        public int DefaultSpatialAudioFormat(out IntPtr format) => Give(Chosen, out format);
        public int SetDefaultSpatialAudioFormatAsync(IntPtr format, out ISpatialOperation? o)
        {
            Sets++; o = this;
            if (Answer == 0 && Result == 0 && Keeps) Chosen = Read(format);
            return Answer;
        }
        public int SetCompleted(IntPtr handler) => 0;
        public int GetCompleted(out IntPtr handler) { handler = 0; return 0; }
        public int GetResults(out ISpatialResult? result) { result = this; return 0; }
        int ISpatialResult.Status(out int status) { status = Result; return 0; }
        public int Id(out uint id) { id = 1; return 0; }
        int IAsyncOperationInfo.Status(out int status) { status = State; return 0; }
        public int ErrorCode(out int error) { error = Error; return 0; }
        public int Cancel() { Cancelled = true; return 0; }
        public int Close() => 0;
    }

    [Test] static async Task ChangingItWaitsUntilWindowsUsesItAndNeverWritesTwice()
    {
        var w = new FakeWindows { ActiveAfterReads = 3 };
        var s = new WindowsSpatialSound(() => w) { AnswerTime = TimeSpan.FromMilliseconds(200), SettleTime = TimeSpan.FromMilliseconds(600) };
        Check.Equal(new SpatialState(true, SpatialFormat.Off, SpatialFormat.Off), s.Read("{0.0.0.00000000}.{x}"), "nothing means off");
        Check.True(w.Asked!.StartsWith(@"\\?\SWD#MMDEVAPI#{0.0.0.00000000}.{x}#", StringComparison.Ordinal), "asked with the device path");
        Check.Equal(new SpatialChange(true), await s.SetAsync("{x}", SpatialFormat.WindowsSonic));
        Check.Equal(SpatialFormat.WindowsSonic, w.Active, "in use by then");
        Check.Equal(new SpatialChange(true), await s.SetAsync("{x}", SpatialFormat.WindowsSonic));
        Check.Equal(1, w.Sets, "changes, which interrupt the sound");
        w.ActiveAfterReads = 1000;
        Check.True((await s.SetAsync("{x}", SpatialFormat.Off)).Done, "chosen but not in use yet is fine");
    }

    [Test] static async Task ADeviceThatRestartsWithTheNewFormatIsNoFailure()
    {
        var w = new FakeWindows { GoneAfterSet = 2 };
        var s = new WindowsSpatialSound(() => w) { SettleTime = TimeSpan.FromSeconds(5) };
        Check.Equal(new SpatialChange(true), await s.SetAsync("{x}", SpatialFormat.WindowsSonic));
        Check.Equal(SpatialFormat.WindowsSonic, w.Active, "in use by then");
    }

    [Test] static async Task EveryRefusalOfWindowsBecomesASentence()
    {
        const int denied = unchecked((int)0x80070005);
        async Task<string> Why(FakeWindows w)
        {
            var c = await new WindowsSpatialSound(() => w) { AnswerTime = TimeSpan.FromMilliseconds(120), SettleTime = TimeSpan.FromMilliseconds(120) }.SetAsync("{x}", SpatialFormat.WindowsSonic);
            Check.True(!c.Done, "refused");
            return c.Why!;
        }
        try
        {
            const string locked = "Windows doesn't let other apps change this setting on your PC.";
            Check.Equal(locked, await Why(new() { Result = 1 }));
            Check.Equal("Windows says the license for this format has expired.", await Why(new() { Result = 2 }));
            Check.Equal(locked, await Why(new() { Answer = denied }));
            Check.Equal(locked, await Why(new() { State = 3, Error = denied }));
            Check.Equal("Windows says this format isn't set up for this headset.", await Why(new() { Result = 3 }));
            Check.Equal("Windows says this headset doesn't support it.", await Why(new() { Result = 4 }));
            Check.Equal("Windows didn't provide a reason.", await Why(new() { Result = 5 }));
            Check.Equal("Windows didn't apply the change.", await Why(new() { Keeps = false }));
            Check.Equal("Windows reported an error.", await Why(new() { Answer = unchecked((int)0x80004005) }));
            var slow = new FakeWindows { State = 0 };
            Check.Equal("Windows didn't respond.", await Why(slow));
            Check.True(slow.Cancelled, "called off");
        }
        finally { System.IO.File.Delete(ErrorLog.FilePath); } // these are logged, and other tests want an empty log
    }

    // The card

    private sealed class Rig
    {
        public readonly SimulatedAudio Audio = new();
        public readonly SimulatedSpatialSound Windows = new();
        public readonly List<byte[]?> Played = new();
        public bool CanPlay = true;
        public MainWindow Window = null!;
        public SpatialCard Card => Window.Spatial;
        public void Press(ButtonBase b) { Check.True(b.IsVisible && b.IsEnabled, $"{b.Name} can be pressed"); b.RaiseEvent(new(ButtonBase.ClickEvent)); }
        public Task Says(string text) => Check.Eventually(() => Card.StateText.Text.Contains(text), $"\"{text}\" (says \"{Card.StateText.Text}\")");
    }

    private static Task Run(Action<Rig> setup, Func<Rig, Task> test, bool logged = false) => Ui.Run(async () =>
    {
        var r = new Rig();
        setup(r);
        System.IO.File.Delete(ErrorLog.FilePath);
        System.IO.File.WriteAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json"), "{}");
        r.Window = new MainWindow(new AppServices
        {
            OpenStation = () => new SimulatedStation().Open(), Audio = r.Audio, ShowTray = false, StartTime = TimeSpan.Zero, Spatial = r.Windows,
            PlaySound = w => { r.Played.Add(w); return r.CanPlay; },
        });
        Ui.ShowOffScreen(r.Window);
        await Ui.Idle(100);
        try
        {
            Check.Equal(0, r.Windows.Reads, "questions to Windows before the page is opened");
            r.Window.ShowPage(r.Window.TabSettings);
            await Ui.Idle();
            await test(r);
        }
        finally { r.Window.ForceClose(); }
        Check.Equal(logged, System.IO.File.Exists(ErrorLog.FilePath), "something in error.log");
        System.IO.File.Delete(ErrorLog.FilePath);
    });

    [Test] static Task WindowsSonicIsSwitchedOnlyOnAClick() => Run(_ => { }, async r =>
    {
        await r.Says("3D sound is off");
        Check.True(r.Card.OffBtn.IsChecked == true && r.Card.SonicBtn.IsChecked == false, "off is marked");
        Check.Equal(0, r.Windows.Written.Count, "changes without a click");
        r.Card.SonicBtn.IsChecked = true;
        await r.Says("Windows Sonic is on");
        r.Card.OffBtn.IsChecked = true;
        await r.Says("3D sound is off");
        Check.Equal(SpatialFormat.WindowsSonic + SpatialFormat.Off, string.Concat(r.Windows.Written), "changes");
        Check.True(!System.IO.File.ReadAllText(System.IO.Path.Combine(AppEnv.DataDir, "settings.json")).Contains("B53D940C"), "nothing remembered");
    });

    [Test] static Task AChangeInWindowsIsShownWhenComingBack() => Run(r => r.Windows.State = new(true, SpatialFormat.WindowsSonic, SpatialFormat.WindowsSonic), async r =>
    {
        await r.Says("Windows Sonic is on");
        Check.True(r.Card.SonicBtn.IsChecked == true, "marked");
        r.Windows.State = new(true, SpatialFormat.WindowsSonic, SpatialFormat.Off);
        r.Audio.RaiseDevicesChanged();
        await r.Says("isn't active right now");
        r.Window.ShowPage(r.Window.TabHeadset);
        await Ui.Idle();
        int reads = r.Windows.Reads;
        r.Audio.RaiseDevicesChanged();
        await Task.Delay(500);
        Check.Equal(reads, r.Windows.Reads, "questions while the card isn't shown");
        Check.Equal(0, r.Windows.Written.Count, "changes");
    });

    [Test] static Task DolbyIsNamedAndNeverReplacedWithoutAsking() => Run(r => r.Windows.State = new(true, "{1459AC38-3875-49BF-BB59-0FE80F4D395D}", "{1459AC38-3875-49BF-BB59-0FE80F4D395D}"), async r =>
    {
        await r.Says("Dolby Atmos for Headphones is active");
        Check.True(r.Card.OffBtn.IsChecked == false && r.Card.SonicBtn.IsChecked == false, "neither is marked");
        r.Card.SonicBtn.IsChecked = true;
        Check.True(r.Card.Ask.IsVisible && r.Card.AskText.Text.StartsWith("Replace Dolby Atmos for Headphones with Windows Sonic?"), r.Card.AskText.Text);
        Check.True(r.Card.SonicBtn.IsChecked == false, "not marked before the answer");
        r.Press(r.Card.KeepBtn);
        await Ui.Idle(50);
        Check.Equal(0, r.Windows.Written.Count, "changes after Keep");
        Check.True(!r.Card.Ask.IsVisible, "question gone");
        r.Card.OffBtn.IsChecked = true;
        Check.Equal("Turn off", (string)r.Card.ReplaceBtn.Content);
        r.Press(r.Card.ReplaceBtn);
        await r.Says("3D sound is off");
        Check.Equal(SpatialFormat.Off, r.Windows.Written.Single(), "the change");
    });

    private const string Dolby = "{1459AC38-3875-49BF-BB59-0FE80F4D395D}", Dts = "{4444ACB0-8DC0-4C2C-A0D8-2C76DB470F86}";

    [Test] static Task AFormatChosenInWindowsMeanwhileIsNotReplacedEither() => Run(_ => { }, async r =>
    {
        await r.Says("3D sound is off");
        r.Windows.State = new(true, Dolby, Dolby); // in Windows' settings, next to this window: nobody told the card
        r.Card.SonicBtn.IsChecked = true;
        await Check.Eventually(() => r.Card.Ask.IsVisible, "asked first");
        Check.Equal(0, r.Windows.Written.Count, "changes before the answer");
        Check.True(r.Card.AskText.Text.StartsWith("Replace Dolby Atmos for Headphones") && r.Card.SonicBtn.IsEnabled && r.Card.SonicBtn.IsChecked == false, r.Card.AskText.Text);
        // The question is about Dolby. When that is no longer what is on, an old "Replace" must not hit something else.
        r.Windows.State = new(true, Dts, Dts);
        r.Audio.RaiseDevicesChanged();
        await r.Says("DTS Headphone:X is active");
        Check.True(!r.Card.Ask.IsVisible, "the old question is gone");
        r.Card.SonicBtn.IsChecked = true;
        await Check.Eventually(() => r.Card.Ask.IsVisible, "asked about DTS");
        r.Windows.State = new(true, Dolby, Dolby);
        r.Press(r.Card.ReplaceBtn);
        await Check.Eventually(() => r.Card.Ask.IsVisible && r.Card.AskText.Text.StartsWith("Replace Dolby"), "asked again, about what is really on");
        Check.Equal(0, r.Windows.Written.Count, "changes");
        r.Press(r.Card.ReplaceBtn);
        await r.Says("Windows Sonic is on");
        Check.Equal(SpatialFormat.WindowsSonic, r.Windows.Written.Single(), "the change");
    });

    [Test] static Task AFailureThatWasNoneIsNotReported() => Run(r => (r.Windows.Refuses, r.Windows.Takes) = ("Windows didn't answer.", TimeSpan.FromMilliseconds(300)), async r =>
    {
        await r.Says("3D sound is off");
        r.Card.SonicBtn.IsChecked = true;
        await r.Says("Applying change");
        await Check.Eventually(() => r.Windows.Written.Count == 1, "under way");
        r.Windows.State = new(true, SpatialFormat.WindowsSonic, SpatialFormat.WindowsSonic); // late, but it did it
        await r.Says("Windows Sonic is on");
        await Ui.Idle(100);
        Check.True(!r.Card.Ask.IsVisible && r.Windows.Opened.Count == 0, "nothing to complain about");

        // The headset is unplugged meanwhile: there is no page of settings to open for it.
        r.Card.OffBtn.IsChecked = true;
        await Check.Eventually(() => r.Windows.Written.Count == 2, "under way");
        r.Audio.Output = null;
        await r.Says("Connect it to change this");
        await Ui.Idle(100);
        Check.True(!r.Card.Ask.IsVisible && r.Windows.Opened.Count == 0, "the card says what is wrong already");
    });

    [Test] static Task WhenWindowsRefusesTheRightSettingsOpenWithWhatToClick() => Run(r => r.Windows.Refuses = "Windows doesn't let other apps change this on your PC.", async r =>
    {
        await r.Says("3D sound is off");
        r.Card.SonicBtn.IsChecked = true;
        await Check.Eventually(() => r.Card.Ask.IsVisible, "told");
        Check.True(r.Card.AskText.Text.Contains("doesn't let other apps") && r.Card.AskText.Text.Contains("under Spatial sound, choose Windows Sonic for Headphones"), r.Card.AskText.Text);
        Check.Equal("sim-out", r.Windows.Opened.Single(), "settings of the headset");
        Check.True(r.Card.OffBtn.IsChecked == true && r.Card.SonicBtn.IsEnabled && !r.Card.ReplaceBtn.IsVisible, "shows what is true");
        // The user does it there.
        r.Windows.State = new(true, SpatialFormat.WindowsSonic, SpatialFormat.WindowsSonic);
        r.Audio.RaiseDevicesChanged();
        await r.Says("Windows Sonic is on");
        Check.True(!r.Card.Ask.IsVisible, "settled");
        r.Windows.SettingsOpen = false;
        r.Press(r.Card.SettingsBtn);
        Check.True(r.Card.Ask.IsVisible && r.Card.AskText.Text.Contains("Settings > System > Sound"), "the way there by hand");
    });

    [Test] static Task WithoutTheHeadsetNothingCanBeSwitched() => Run(r => r.Audio.Output = null, async r =>
    {
        await r.Says("Connect it to change this");
        Check.True(!r.Card.OffBtn.IsEnabled && !r.Card.SonicBtn.IsEnabled, "switch off");
        Check.Equal(0, r.Windows.Reads, "questions about no device");
        r.Press(r.Card.SettingsBtn);
        Check.Equal(null, r.Windows.Opened.Single(), "general sound settings");
        r.Audio.Output = new("sim-out", "Headphones");
        r.Audio.RaiseDevicesChanged();
        await r.Says("3D sound is off");
        Check.True(r.Card.SonicBtn.IsEnabled, "back");
        r.Windows.State = new(false, SpatialFormat.Off, SpatialFormat.Off);
        r.Audio.RaiseDevicesChanged();
        await r.Says("doesn't offer 3D sound");
        Check.True(!r.Card.SonicBtn.IsEnabled && r.Card.OffBtn.IsChecked == false, "not supported");
    });

    [Test] static Task NoAnswerFromWindowsIsSaid() => Run(r => r.Windows.Fails = new COMException("no such class"), async r =>
    {
        await r.Says("Couldn't read 3D sound status");
        Check.True(!r.Card.SonicBtn.IsEnabled && r.Card.SettingsBtn.IsEnabled, "only the settings are left");
    }, logged: true);

    [Test] static Task TheSampleIsPlayedOnAClickAndStopsWithThePage() => Run(_ => { }, async r =>
    {
        await r.Says("3D sound is off");
        Check.Equal(0, r.Played.Count, "sounds without a click");
        r.Press(r.Card.AroundBtn);
        await Check.Eventually(() => r.Card.StopBtn.IsEnabled, "playing");
        Check.True(r.Card.DemoText.Text.StartsWith("In 3D: "), r.Card.DemoText.Text);
        double top = Canvas.GetTop(r.Card.Steps);
        await Check.Eventually(() => Canvas.GetTop(r.Card.Steps) > top + 1, "the steps move");
        var first = r.Played.Single();
        r.Press(r.Card.StereoBtn);
        await Check.Eventually(() => r.Played.Count == 3, "the other one");
        Check.True(r.Played[1] == null && r.Played[2] is { } second && second != first && second.Length == first!.Length, "stopped, then the other version");
        r.Window.ShowPage(r.Window.TabHeadset);
        await Ui.Idle();
        Check.True(r.Played.Count == 4 && r.Played[3] == null && !r.Card.StopBtn.IsEnabled, "stopped with the page");
    });

    [Test] static Task ASampleThatCannotBeHeardIsExplained() => Run(r => { r.CanPlay = false; r.Audio.DefaultId = "speakers"; }, async r =>
    {
        await r.Says("3D sound is off");
        Check.True(r.Card.DemoText.Text.Contains("playing through another device"), r.Card.DemoText.Text);
        r.Press(r.Card.StereoBtn);
        await Check.Eventually(() => r.Card.DemoText.Text.Contains("couldn't play the sample"), "said so");
        Check.True(!r.Card.StopBtn.IsEnabled, "nothing to stop");
    });
}

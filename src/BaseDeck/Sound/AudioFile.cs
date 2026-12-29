using System.IO;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace BaseDeck.Sound;

/// <summary>Reads a piece of a music file with Windows' own decoders (Media Foundation): MP3, AAC, FLAC, WMA, WAV.</summary>
internal static unsafe class AudioFile
{
    private const int MaxMinutes = 4;
    private const uint FirstAudio = 0xFFFFFFFD, AllStreams = 0xFFFFFFFE, EndOfStream = 2, FormatChanged = 0x20;

    private static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        ChannelCount = new("37e48bf5-645e-4c5b-89de-ada9e29b696a"), SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba"),
        Audio = new("73647561-0000-0010-8000-00aa00389b71"), Float = new("00000003-0000-0010-8000-00aa00389b71");

    /// <summary>The fullest <paramref name="seconds"/> of the file's first minutes, as 48 kHz stereo that can be looped.</summary>
    public static float[] ReadLoudestPart(string path, int seconds = 30)
    {
        var (samples, rate) = Watched(watch => Decode(path, seconds, watch), TimeSpan.FromSeconds(10));
        if (samples.Length < rate * 4) throw new IOException("The file is shorter than two seconds.");
        var part = Resample(samples, rate);
        int fade = Loudness.Rate / 20; // 50 ms at both ends, so that the loop doesn't click
        for (int i = 0; i < fade; i++)
            for (int c = 0; c < 2; c++)
            {
                part[2 * i + c] *= i / (float)fade;
                part[^(2 * i + 2 - c)] *= i / (float)fade;
            }
        return part;
    }

    /// <summary>What the reading thread and the one waiting for it tell each other.</summary>
    internal sealed class Watch
    {
        public volatile int Pieces;
        public volatile bool GaveUp;
    }

    /// <summary>
    /// A damaged file can keep Windows' decoder busy for ever, and nothing can stop it from outside. So it reads on a
    /// thread of its own, which is left behind when no sound comes for as long as <paramref name="patience"/>.
    /// </summary>
    internal static T Watched<T>(Func<Watch, T> read, TimeSpan patience)
    {
        var watch = new Watch();
        T? result = default;
        ExceptionDispatchInfo? error = null;
        var t = new Thread(() =>
        {
            try { result = read(watch); }
            catch (Exception e) { error = ExceptionDispatchInfo.Capture(e); }
        }) { IsBackground = true, Name = "Music file" };
        t.Start();
        int seen = 0;
        long since = Environment.TickCount64;
        while (!t.Join(100))
        {
            if (watch.Pieces != seen) (seen, since) = (watch.Pieces, Environment.TickCount64);
            else if (Environment.TickCount64 - since >= patience.TotalMilliseconds)
            {
                watch.GaveUp = true;
                try { t.Priority = ThreadPriority.Lowest; } catch (ThreadStateException) { } // it has just ended
                throw new IOException("Windows can't play this file.");
            }
        }
        error?.Throw();
        return result!;
    }

    /// <summary>Keeps the fullest part of what goes through it, not all of it: minutes of music are a hundred megabytes.</summary>
    internal sealed class Fullest(int rate, int seconds)
    {
        private readonly int _blocks = seconds * 2; // of half a second
        private readonly Queue<(float[] Samples, double Energy)> _last = new();
        private readonly Stack<float[]> _spare = new();
        private List<float[]> _best = [];
        private double _most = -1;
        private float[] _block = new float[rate / 2 * 2];
        private int _used;

        public long Frames { get; private set; }

        public void Add(float left, float right)
        {
            _block[_used++] = left;
            _block[_used++] = right;
            Frames++;
            if (_used == _block.Length) EndBlock();
        }

        private void EndBlock()
        {
            double energy = 0;
            foreach (float x in _block) energy += x * (double)x;
            _last.Enqueue((_block, energy));
            if (_last.Count > _blocks)
            {
                var gone = _last.Dequeue().Samples;
                if (!_best.Contains(gone)) _spare.Push(gone);
            }
            if (_last.Count == _blocks && _last.Sum(b => b.Energy) is var e && e > _most)
            {
                _most = e;
                var before = _best;
                _best = _last.Select(b => b.Samples).ToList();
                foreach (var b in before) if (!_best.Contains(b)) _spare.Push(b);
            }
            _block = _spare.TryPop(out var used) ? used : new float[_block.Length];
            _used = 0;
        }

        /// <summary>All of it when it was shorter than the part asked for.</summary>
        public float[] Get() => _best.Count > 0 ? _best.SelectMany(b => b).ToArray() : [.. _last.SelectMany(b => b.Samples), .. _block.AsSpan(0, _used)];
    }

    /// <summary>To 48 kHz, with a windowed sinc that also removes what the new rate can't hold.</summary>
    internal static float[] Resample(ReadOnlySpan<float> stereo, int rate)
    {
        if (rate == Loudness.Rate) return stereo.ToArray();
        const int half = 24, fine = 512;
        double ratio = rate / (double)Loudness.Rate, cut = Math.Min(1, 1 / ratio) * 0.95, reach = half / cut;
        var table = new double[(int)(reach * fine) + 2];
        for (int i = 0; i < table.Length; i++)
        {
            double x = i / (double)fine, w = x >= reach ? 0 : 0.5 + 0.5 * Math.Cos(Math.PI * x / reach);
            table[i] = w * cut * (x == 0 ? 1 : Math.Sin(Math.PI * x * cut) / (Math.PI * x * cut));
        }
        int from = stereo.Length / 2, to = (int)(from / ratio);
        var result = new float[to * 2];
        for (int n = 0; n < to; n++)
        {
            double at = n * ratio, l = 0, r = 0;
            int first = Math.Max(0, (int)Math.Ceiling(at - reach)), last = Math.Min(from - 1, (int)Math.Floor(at + reach));
            for (int i = first; i <= last; i++)
            {
                double k = table[(int)(Math.Abs(i - at) * fine + 0.5)];
                l += k * stereo[2 * i];
                r += k * stereo[2 * i + 1];
            }
            result[2 * n] = (float)l;
            result[2 * n + 1] = (float)r;
        }
        return result;
    }

    private static (float[] Stereo, int Rate) Decode(string path, int seconds, Watch watch)
    {
        Check(MFStartup(0x00020070, 1)); // without the parts for networks
        IntPtr reader = 0, type = 0;
        try
        {
            Check(MFCreateSourceReaderFromURL(path, 0, out reader));
            Check(((delegate* unmanaged<IntPtr, uint, int, int>)Method(reader, 4))(reader, AllStreams, 0));
            Check(((delegate* unmanaged<IntPtr, uint, int, int>)Method(reader, 4))(reader, FirstAudio, 1));
            Check(MFCreateMediaType(out type));
            fixed (Guid* major = &Major, audio = &Audio, subtype = &Subtype, wanted = &Float)
            {
                var set = (delegate* unmanaged<IntPtr, Guid*, Guid*, int>)Method(type, 24);
                Check(set(type, major, audio));
                Check(set(type, subtype, wanted));
            }
            Check(((delegate* unmanaged<IntPtr, uint, uint*, IntPtr, int>)Method(reader, 7))(reader, FirstAudio, null, type));
            var (channels, rate) = Format(reader);
            var data = new Fullest(rate, seconds);
            while (data.Frames < rate * 60L * MaxMinutes && !watch.GaveUp)
            {
                uint flags;
                IntPtr sample = 0, buffer = 0;
                Check(((delegate* unmanaged<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Method(reader, 9))(reader, FirstAudio, 0, null, &flags, null, &sample));
                try
                {
                    if ((flags & FormatChanged) != 0)
                    {
                        var (c, r) = Format(reader);
                        if (r != rate && data.Frames > 0) break; // what came before is enough
                        if (r != rate) data = new Fullest(r, seconds);
                        (channels, rate) = (c, r);
                    }
                    if (sample != 0)
                    {
                        watch.Pieces++;
                        Check(((delegate* unmanaged<IntPtr, IntPtr*, int>)Method(sample, 41))(sample, &buffer));
                        byte* bytes;
                        uint length;
                        Check(((delegate* unmanaged<IntPtr, byte**, uint*, uint*, int>)Method(buffer, 3))(buffer, &bytes, null, &length));
                        try
                        {
                            var x = new ReadOnlySpan<float>(bytes, (int)(length / 4));
                            for (int i = 0; i + channels <= x.Length; i += channels)
                            {
                                float l = x[i], r = channels > 1 ? x[i + 1] : l;
                                if (channels >= 6) { l = 0.6f * l + 0.42f * x[i + 2]; r = 0.6f * r + 0.42f * x[i + 2]; } // the voice is in the middle speaker
                                data.Add(float.IsFinite(l) ? l : 0, float.IsFinite(r) ? r : 0);
                            }
                        }
                        finally { ((delegate* unmanaged<IntPtr, int>)Method(buffer, 4))(buffer); }
                    }
                }
                finally { Release(buffer); Release(sample); }
                if ((flags & EndOfStream) != 0) break;
            }
            return (data.Get(), rate);
        }
        catch (COMException e) { throw new IOException("Windows can't play this file.", e); }
        finally { Release(type); Release(reader); MFShutdown(); }
    }

    private static (int Channels, int Rate) Format(IntPtr reader)
    {
        IntPtr type;
        Check(((delegate* unmanaged<IntPtr, uint, IntPtr*, int>)Method(reader, 6))(reader, FirstAudio, &type));
        try
        {
            uint channels, rate;
            fixed (Guid* c = &ChannelCount, r = &SamplesPerSecond)
            {
                var get = (delegate* unmanaged<IntPtr, Guid*, uint*, int>)Method(type, 7);
                Check(get(type, c, &channels));
                Check(get(type, r, &rate));
            }
            if (channels is 0 or > 32 || rate is < 8000 or > 768000) throw new IOException("Windows can't play this file.");
            return ((int)channels, (int)rate);
        }
        finally { Release(type); }
    }

    private static void* Method(IntPtr o, int index) => (*(void***)o)[index];
    private static void Release(IntPtr o) { if (o != 0) Marshal.Release(o); }
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);
}

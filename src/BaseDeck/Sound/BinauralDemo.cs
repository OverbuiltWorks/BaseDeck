using System.Buffers.Binary;
using System.Text;

namespace BaseDeck.Sound;

/// <summary>
/// "Hear the difference": footsteps walk once around the listener, made here from noise, as 7.1 sound the way a game
/// plays it. The same steps are then folded to stereo and rendered for headphones, equally loud.
/// </summary>
internal static class BinauralDemo
{
    public const int Seconds = 8;
    private const int Rate = BinauralRenderer.SampleRate, Channels = BinauralRenderer.Channels, StepsPerSecond = 2;
    /// <summary>About as loud as quiet music, and never near full scale.</summary>
    private const double Loudness = -26, Peak = 0.6;

    /// <summary>Where the steps are, clockwise in degrees: in front at the start, then to the right.</summary>
    public static double DirectionAt(double seconds) => 360 * Math.Clamp(seconds / Seconds, 0, 1);

    /// <summary>Both versions as interleaved stereo.</summary>
    public static (float[] Stereo, float[] Around) Render()
    {
        var scene = Scene();
        int frames = scene.Length / Channels, late = BinauralRenderer.Latency;
        var stereo = new float[frames * 2];
        BinauralRenderer.Downmix(scene, stereo);
        // The renderer answers a few milliseconds late: play on past the end and leave the start out.
        var padded = new float[(frames + late) * Channels];
        scene.CopyTo(padded, 0);
        var rendered = new float[(frames + late) * 2];
        new BinauralRenderer(room: 0.4f).Process(padded, rendered);
        var around = rendered[(late * 2)..];

        double stereoGain = Gain(stereo), aroundGain = Gain(around);
        // The one with the higher peaks decides for both.
        double less = Math.Min(1, Peak / Math.Max(Highest(stereo) * stereoGain, Highest(around) * aroundGain));
        Scale(stereo, stereoGain * less);
        Scale(around, aroundGain * less);
        return (stereo, around);
    }

    private static double Gain(float[] x) => Math.Pow(10, (Loudness - LoudnessOf(x)) / 20);
    private static float Highest(float[] x) => x.Max(Math.Abs);
    private static void Scale(float[] x, double gain) { for (int i = 0; i < x.Length; i++) x[i] = (float)(x[i] * gain); }

    private static float[] Scene()
    {
        var scene = new float[Seconds * Rate * Channels];
        var random = new Random(7); // the same steps every time
        for (int step = 0; step < Seconds * StepsPerSecond; step++)
        {
            var sound = Step(random, step % 2 == 0);
            var gains = Pan(DirectionAt((double)step / StepsPerSecond));
            int start = step * Rate / StepsPerSecond + Rate / 50;
            for (int i = 0; i < sound.Length; i++)
                for (int c = 0; c < Channels; c++) scene[(start + i) * Channels + c] += sound[i] * gains[c];
        }
        return scene;
    }

    /// <summary>A shoe on gravel: a dull heel, then the sole, with small stones under both.</summary>
    private static float[] Step(Random random, bool left)
    {
        var x = new float[Rate * 35 / 100];
        Hit(0, 1, 0.018, 70);
        Hit(Rate * (left ? 75 : 85) / 1000, 0.7, 0.045, 95);
        for (int stone = 0; stone < 26; stone++)
        {
            int at = (int)(Rate * (0.01 + 0.2 * random.NextDouble() * random.NextDouble()));
            double level = 0.8 * random.NextDouble(), pitch = 1800 + 6000 * random.NextDouble();
            for (int i = 0; i < Rate / 160; i++) x[at + i] += (float)(level * Math.Exp(-i / (0.0011 * Rate)) * Math.Sin(2 * Math.PI * pitch * i / Rate));
        }
        return x;

        void Hit(int at, double level, double length, double pitch)
        {
            double low = 0;
            for (int i = 0; at + i < x.Length; i++)
            {
                double t = (double)i / Rate, white = 2 * random.NextDouble() - 1;
                low += 0.35 * (white - low); // softer above about 3 kHz
                double attack = Math.Min(1, t / 0.0015), end = Math.Min(1, (x.Length - at - i) / (0.02 * Rate));
                x[at + i] += (float)(level * attack * end * (1.1 * low * Math.Exp(-t / length) + 0.35 * Math.Sin(2 * Math.PI * pitch * t) * Math.Exp(-t / 0.03)));
            }
        }
    }

    /// <summary>The two speakers on either side of a direction share the sound at equal power, as games do.</summary>
    internal static float[] Pan(double azimuth)
    {
        var ring = Enumerable.Range(0, Channels).Where(c => c != 3).Select(c => (Channel: c, Angle: (BinauralRenderer.Azimuths[c] + 360) % 360)).OrderBy(s => s.Angle).ToArray();
        var gains = new float[Channels];
        azimuth = (azimuth % 360 + 360) % 360;
        for (int i = 0; i < ring.Length; i++)
        {
            var (a, b) = (ring[i], ring[(i + 1) % ring.Length]);
            double width = (b.Angle - a.Angle + 360) % 360, within = (azimuth - a.Angle + 360) % 360;
            if (within >= width) continue;
            gains[a.Channel] = (float)Math.Cos(within / width * Math.PI / 2);
            gains[b.Channel] = (float)Math.Sin(within / width * Math.PI / 2);
            break;
        }
        return gains;
    }

    /// <summary>Loudness of 48 kHz stereo as people hear it (ITU-R BS.1770, without its pauses rule), in LUFS.</summary>
    internal static double LoudnessOf(ReadOnlySpan<float> stereo)
    {
        double power = 0;
        for (int ear = 0; ear < 2; ear++)
        {
            double a1 = 0, a2 = 0, b1 = 0, b2 = 0;
            for (int i = ear; i < stereo.Length; i += 2)
            {
                double w = stereo[i] + 1.69065929318241 * a1 - 0.73248077421585 * a2;
                double shelf = 1.53512485958697 * w - 2.69169618940638 * a1 + 1.19839281085285 * a2;
                (a2, a1) = (a1, w);
                double v = shelf + 1.99004745483398 * b1 - 0.99007225036621 * b2;
                double heard = v - 2 * b1 + b2;
                (b2, b1) = (b1, v);
                power += heard * heard;
            }
        }
        return -0.691 + 10 * Math.Log10(Math.Max(power / Math.Max(1, stereo.Length / 2), 1e-20));
    }

    /// <summary>A 16-bit WAV file in memory. Pinned, because Windows reads it while it plays.</summary>
    public static byte[] Wav(ReadOnlySpan<float> stereo)
    {
        var wav = GC.AllocateUninitializedArray<byte>(44 + stereo.Length * 2, pinned: true);
        var s = wav.AsSpan();
        Encoding.ASCII.GetBytes("RIFF    WAVEfmt ", s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], wav.Length - 8);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], 2);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], Rate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], Rate * 4);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], 4);
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        Encoding.ASCII.GetBytes("data", s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], stereo.Length * 2);
        for (int i = 0; i < stereo.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..], (short)Math.Round(Math.Clamp(stereo[i], -1, 1) * 32767));
        return wav;
    }
}

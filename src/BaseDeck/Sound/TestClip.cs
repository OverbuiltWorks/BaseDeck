namespace BaseDeck.Sound;

/// <summary>
/// A short piece of music, calculated here: drums, bass, chords and a melody, so that there is something to hear in every
/// band. It loops without a gap.
/// </summary>
internal static class TestClip
{
    private const int Rate = Loudness.Rate;
    private const double Beat = 0.5; // 120 beats per minute

    public static float[] Make()
    {
        const int beats = 32;
        int length = (int)(beats * Beat * Rate);
        var left = new double[length];
        var right = new double[length];
        var random = new Random(1);

        // Notes run past the end into the beginning: that is what makes the loop seamless.
        void Add(double beat, double seconds, double pan, Func<double, double> sound)
        {
            int start = (int)(beat * Beat * Rate), n = (int)(seconds * Rate);
            double l = Math.Cos((pan + 1) * Math.PI / 4), r = Math.Sin((pan + 1) * Math.PI / 4);
            for (int i = 0; i < n; i++)
            {
                double x = sound(i / (double)Rate);
                left[(start + i) % length] += x * l;
                right[(start + i) % length] += x * r;
            }
        }
        static double Hz(int note) => 440 * Math.Pow(2, (note - 69) / 12.0);
        static double Env(double t, double attack, double fall) => Math.Min(1, t / attack) * Math.Exp(-t / fall);

        int[][] chords = [[57, 60, 64, 69], [53, 57, 60, 65], [48, 55, 60, 64], [55, 59, 62, 67]];
        int[] roots = [33, 29, 36, 31];
        int[] melody = [76, 72, 74, 76, 0, 79, 76, 0, 72, 69, 72, 74, 0, 72, 69, 0, 67, 72, 76, 74, 0, 72, 74, 0, 71, 74, 79, 78, 76, 74, 71, 0];
        for (int bar = 0; bar < beats / 4; bar++)
        {
            int at = bar * 4, c = bar % 4;
            // Kick, snare, hi-hat.
            foreach (var b in new[] { 0, 2.5 }) Add(at + b, 0.4, 0, t => 0.5 * Env(t, 0.002, 0.11) * Math.Sin(2 * Math.PI * (46 * t + 5 * (1 - Math.Exp(-t * 32)))));
            foreach (var b in new[] { 1, 3 })
            {
                double low = 0;
                Add(at + b, 0.3, 0.05, t => { double n = random.NextDouble() * 2 - 1; low += 0.45 * (n - low); return Env(t, 0.001, 0.07) * (0.16 * low + 0.05 * n + 0.13 * Math.Sin(2 * Math.PI * 190 * t)); });
            }
            for (int h = 0; h < 8; h++)
            {
                double last = 0, loud = h % 2 == 0 ? 0.07 : 0.045;
                Add(at + h * 0.5, 0.12, 0.35, t => { double n = random.NextDouble() * 2 - 1, x = n - last; last = n; return loud * Env(t, 0.0005, h == 7 ? 0.05 : 0.02) * x; });
            }
            // Bass.
            foreach (var (b, up) in new[] { (0.0, 0), (1.5, 0), (2.0, 12), (3.0, 7) })
            {
                double f = Hz(roots[c] + up);
                Add(at + b, 0.6, 0, t => 0.26 * Env(t, 0.005, 0.3) * (Math.Sin(2 * Math.PI * f * t) + 0.5 * Math.Sin(4 * Math.PI * f * t) + 0.25 * Math.Sin(6 * Math.PI * f * t)));
            }
            // Chords: plucked, harmonics fading sooner the higher they are.
            for (int s = 0; s < 4; s++)
                foreach (var note in chords[c])
                {
                    double f = Hz(note), pan = (note % 5 - 2) * 0.3;
                    Add(at + s + (s % 2) * 0.5, 1.1, pan, t =>
                    {
                        double x = 0;
                        for (int k = 1; k <= 10; k++) x += Math.Exp(-t * (2 + 1.4 * k)) / k * Math.Sin(2 * Math.PI * f * k * t);
                        return 0.055 * Math.Min(1, t / 0.002) * x;
                    });
                }
        }
        // A melody with the colour of a voice: a buzz shaped by three vowel resonances, some vibrato and breath.
        for (int m = 0; m < melody.Length; m++)
        {
            if (melody[m] == 0) continue;
            double f = Hz(melody[m] - 12);
            double[][] vowels = [[730, 1090, 2440], [530, 1840, 2480], [570, 840, 2410]];
            var v = vowels[m % 3];
            Add(m, 0.62, -0.1, t =>
            {
                double e = Math.Min(1, t / 0.03) * Math.Min(1, (0.62 - t) / 0.12), x = 0, phase = f * t + 0.012 * Math.Sin(2 * Math.PI * 5.5 * t);
                for (int k = 1; k * f < 9000; k++)
                {
                    double h = k * f, shape = 0.02 + v.Sum(p => 1 / (1 + Math.Pow((h - p) / (60 + p * 0.05), 2)));
                    x += shape / Math.Sqrt(k) * Math.Sin(2 * Math.PI * k * phase);
                }
                return 0.075 * e * (x + 0.05 * (random.NextDouble() * 2 - 1));
            });
        }

        double peak = Math.Max(left.Max(Math.Abs), right.Max(Math.Abs));
        var clip = new float[length * 2];
        for (int i = 0; i < length; i++) { clip[2 * i] = (float)(left[i] / peak * 0.7); clip[2 * i + 1] = (float)(right[i] / peak * 0.7); }
        return clip;
    }
}

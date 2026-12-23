using BaseDeck.Eq;

namespace BaseDeck.Sound;

/// <summary>How loud something sounds: ITU-R BS.1770-5 (LUFS), for stereo at 48 kHz.</summary>
internal static class Loudness
{
    /// <summary>Samples per second and channels everywhere in the blind comparison.</summary>
    public const int Rate = 48000, Channels = 2;

    // BS.1770-5, annex 1, tables 1 and 2: what the head does, then what the ear does to bass. b0, b1, b2, a1, a2.
    private static readonly double[] Head = [1.53512485958697, -2.69169618940638, 1.19839281085285, -1.69065929318241, 0.73248077421585];
    private static readonly double[] Bass = [1, -2, 1, -1.99004745483398, 0.99007225036621];

    /// <summary>The loudness once the ten bands have been applied. Negative infinity for silence.</summary>
    public static double Of(float[] stereo, IReadOnlyList<double>? gains = null)
    {
        var filters = new List<double[]>();
        for (int i = 0; i < (gains?.Count ?? 0); i++)
        {
            if (gains![i] == 0) continue;
            var (b0, b1, b2, a0, a1, a2) = Biquad.Coefficients(new(FilterType.Peaking, HardwareEq.Frequencies[i], gains[i], HardwareEq.BandQ));
            filters.Add([b0 / a0, b1 / a0, b2 / a0, a1 / a0, a2 / a0]);
        }
        filters.Add(Head);
        filters.Add(Bass);

        // 400 ms blocks, a new one every 100 ms: keep the energy of each 100 ms.
        int step = Rate / 10, steps = stereo.Length / Channels / step;
        var energy = new double[steps];
        Parallel.For(0, Channels, c =>
        {
            var mine = new double[steps];
            var memory = new double[filters.Count * 2];
            for (int s = 0, at = c; s < steps; s++)
                for (int n = 0; n < step; n++, at += Channels)
                {
                    double x = stereo[at];
                    for (int f = 0; f < filters.Count; f++)
                    {
                        var k = filters[f];
                        double y = k[0] * x + memory[2 * f];
                        memory[2 * f] = k[1] * x - k[3] * y + memory[2 * f + 1];
                        memory[2 * f + 1] = k[2] * x - k[4] * y;
                        x = y;
                    }
                    mine[s] += x * x;
                }
            lock (energy) for (int s = 0; s < steps; s++) energy[s] += mine[s];
        });

        var blocks = new List<double>();
        for (int s = 0; s + 4 <= steps; s++) blocks.Add((energy[s] + energy[s + 1] + energy[s + 2] + energy[s + 3]) / (4 * step));
        // Pauses don't count: first what is nearly silent, then what is far below the rest.
        blocks.RemoveAll(b => Lufs(b) < -70);
        if (blocks.Count == 0) return double.NegativeInfinity;
        double floor = Lufs(blocks.Average()) - 10;
        return Lufs(blocks.Where(b => Lufs(b) >= floor).Average());
    }

    private static double Lufs(double energy) => energy <= 0 ? double.NegativeInfinity : -0.691 + 10 * Math.Log10(energy);

    /// <summary>
    /// How far to turn the music down for each EQ, in dB, so that all sound equally loud and none can overload.
    /// Only ever down: the headset's volume isn't touched.
    /// </summary>
    public static double[] Match(float[] stereo, params IReadOnlyList<double>[] eqs)
    {
        var loud = eqs.Select(g => Of(stereo, g)).ToArray();
        if (loud.Any(double.IsInfinity)) return new double[eqs.Length];
        double quietest = loud.Min();
        var trims = loud.Select(l => quietest - l).ToArray();
        var f = HardwareEq.AnalysisFrequencies();
        double peak = 20 * Math.Log10(Math.Max(stereo.Max(Math.Abs), 1e-6));
        double over = Enumerable.Range(0, eqs.Length).Max(i => peak + trims[i] + Math.Max(0, f.Max(x => HardwareEq.ResponseDb(eqs[i], x))));
        return trims.Select(t => t - Math.Max(0, over)).ToArray();
    }
}

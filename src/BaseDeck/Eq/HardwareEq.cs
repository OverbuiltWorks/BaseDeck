namespace BaseDeck.Eq;

/// <summary>
/// Model of the base station's onboard 10-band EQ, and a fitter that turns any
/// parametric curve (e.g. a Sonar preset) into the closest 10 hardware gains.
/// </summary>
public static class HardwareEq
{
    public const int BandCount = 10;
    public static readonly double[] Frequencies = { 32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
    public const double BandQ = 1.414;
    public const double MinGain = -10;
    public const double MaxGain = 10;
    public const double Step = 0.5;

    public static readonly string[] Labels = { "32", "64", "125", "250", "500", "1k", "2k", "4k", "8k", "16k" };

    /// <summary>One byte per band, counting half decibels up from -10 dB: 0 is -10 dB, 20 is flat, 40 is +10 dB.</summary>
    public static byte Encode(double gainDb) => (byte)Math.Clamp((int)Math.Round(2 * (10 + Quantize(gainDb))), 0, 40);

    public static double Decode(byte value) => value / 2.0 - 10;

    public static double Quantize(double gainDb) => !double.IsFinite(gainDb) ? 0 :
        Math.Clamp(Math.Round(gainDb / Step) * Step, MinGain, MaxGain);

    public static IReadOnlyList<ParametricBand> AsBands(IReadOnlyList<double> gains)
    {
        var list = new ParametricBand[BandCount];
        for (int i = 0; i < BandCount; i++)
            list[i] = new ParametricBand(FilterType.Peaking, Frequencies[i], gains[i], BandQ);
        return list;
    }

    public static double ResponseDb(IReadOnlyList<double> gains, double f)
    {
        double sum = 0;
        for (int i = 0; i < BandCount; i++)
            if (gains[i] != 0)
                sum += Biquad.MagnitudeDb(new ParametricBand(FilterType.Peaking, Frequencies[i], gains[i], BandQ), f);
        return sum;
    }

    /// <summary>Log-spaced analysis frequencies, 20 Hz to 20 kHz.</summary>
    public static double[] AnalysisFrequencies(int count = 160)
    {
        var f = new double[count];
        double lo = Math.Log10(20), hi = Math.Log10(20000);
        for (int i = 0; i < count; i++) f[i] = Math.Pow(10, lo + (hi - lo) * i / (count - 1));
        return f;
    }

    /// <summary>
    /// Least-squares fit (bounded Levenberg-Marquardt, then a quantized polish)
    /// of the ten hardware gains to a target parametric curve.
    /// </summary>
    public static double[] Fit(IReadOnlyList<ParametricBand> target) => Fit(f => Biquad.SumDb(target, f));

    /// <param name="target">Wanted level in dB by frequency.</param>
    public static double[] Fit(Func<double, double> target)
    {
        var freqs = AnalysisFrequencies(120);
        int n = freqs.Length;
        var t = new double[n];
        var w = new double[n];
        for (int k = 0; k < n; k++)
        {
            // Beyond what 10 bands of +/-10 dB can reach, chasing the target only distorts the rest.
            t[k] = Math.Clamp(target(freqs[k]), -14, 14);
            w[k] = freqs[k] < 25 || freqs[k] > 17000 ? 0.3 : 1.0;
        }

        // Start from the target sampled at each band centre: already close for gentle curves.
        var g = new double[BandCount];
        for (int i = 0; i < BandCount; i++)
            g[i] = Math.Clamp(target(Frequencies[i]) * 0.7, MinGain, MaxGain);

        double lambda = 1e-2;
        double cost = Cost(g, freqs, t, w);
        var jac = new double[n, BandCount];
        var r = new double[n];
        for (int iter = 0; iter < 60; iter++)
        {
            for (int k = 0; k < n; k++) r[k] = ResponseDb(g, freqs[k]) - t[k];
            for (int i = 0; i < BandCount; i++)
            {
                const double h = 0.05;
                var gp = (double[])g.Clone(); gp[i] += h;
                var gm = (double[])g.Clone(); gm[i] -= h;
                for (int k = 0; k < n; k++)
                    jac[k, i] = (Biquad.MagnitudeDb(Band(i, gp[i]), freqs[k]) - Biquad.MagnitudeDb(Band(i, gm[i]), freqs[k])) / (2 * h);
            }

            // Normal equations: (J^T W J + lambda diag) d = -J^T W r
            var A = new double[BandCount, BandCount];
            var b = new double[BandCount];
            for (int i = 0; i < BandCount; i++)
            {
                for (int j = i; j < BandCount; j++)
                {
                    double s = 0;
                    for (int k = 0; k < n; k++) s += jac[k, i] * w[k] * jac[k, j];
                    A[i, j] = A[j, i] = s;
                }
                double sb = 0;
                for (int k = 0; k < n; k++) sb -= jac[k, i] * w[k] * r[k];
                b[i] = sb;
            }

            bool accepted = false, converged = false;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                var Ad = (double[,])A.Clone();
                for (int i = 0; i < BandCount; i++) Ad[i, i] += lambda * (A[i, i] + 1e-6);
                var d = Solve(Ad, b);
                if (d == null) { lambda *= 10; continue; }
                var gn = new double[BandCount];
                for (int i = 0; i < BandCount; i++) gn[i] = Math.Clamp(g[i] + d[i], MinGain, MaxGain);
                double c = Cost(gn, freqs, t, w);
                if (c < cost)
                {
                    converged = cost - c < 1e-6 * (1 + cost);
                    g = gn; cost = c; accepted = true;
                    lambda = Math.Max(lambda / 3, 1e-6);
                    break;
                }
                lambda *= 4;
            }
            if (!accepted || converged) break;
        }

        // Snap to the 0.5 dB hardware grid, then polish band by band on that grid.
        for (int i = 0; i < BandCount; i++) g[i] = Quantize(g[i]);
        cost = Cost(g, freqs, t, w);
        for (int pass = 0; pass < 6; pass++)
        {
            bool changed = false;
            for (int i = 0; i < BandCount; i++)
            {
                foreach (var delta in new[] { -Step, Step })
                {
                    double old = g[i];
                    double nv = Quantize(old + delta);
                    if (nv == old) continue;
                    g[i] = nv;
                    double c = Cost(g, freqs, t, w);
                    if (c + 1e-9 < cost) { cost = c; changed = true; break; }
                    g[i] = old;
                }
            }
            if (!changed) break;
        }
        return g;
    }

    /// <summary>RMS error in dB between a hardware curve and a target over 30 Hz - 16 kHz.</summary>
    public static double RmsError(IReadOnlyList<double> gains, IReadOnlyList<ParametricBand> target)
    {
        var freqs = AnalysisFrequencies(120).Where(f => f >= 30 && f <= 16000).ToArray();
        double s = 0;
        foreach (var f in freqs)
        {
            double e = ResponseDb(gains, f) - Math.Clamp(Biquad.SumDb(target, f), -14, 14);
            s += e * e;
        }
        return Math.Sqrt(s / freqs.Length);
    }

    private static ParametricBand Band(int i, double gain) => new(FilterType.Peaking, Frequencies[i], gain, BandQ);

    private static double Cost(double[] g, double[] freqs, double[] t, double[] w)
    {
        double s = 0;
        for (int k = 0; k < freqs.Length; k++)
        {
            double e = ResponseDb(g, freqs[k]) - t[k];
            s += w[k] * e * e;
        }
        return s;
    }

    private static double[]? Solve(double[,] A, double[] b)
    {
        int n = b.Length;
        var m = (double[,])A.Clone();
        var x = (double[])b.Clone();
        for (int c = 0; c < n; c++)
        {
            int p = c;
            for (int r = c + 1; r < n; r++) if (Math.Abs(m[r, c]) > Math.Abs(m[p, c])) p = r;
            if (Math.Abs(m[p, c]) < 1e-12) return null;
            if (p != c)
            {
                for (int k = 0; k < n; k++) (m[c, k], m[p, k]) = (m[p, k], m[c, k]);
                (x[c], x[p]) = (x[p], x[c]);
            }
            for (int r = c + 1; r < n; r++)
            {
                double f = m[r, c] / m[c, c];
                for (int k = c; k < n; k++) m[r, k] -= f * m[c, k];
                x[r] -= f * x[c];
            }
        }
        for (int r = n - 1; r >= 0; r--)
        {
            double s = x[r];
            for (int k = r + 1; k < n; k++) s -= m[r, k] * x[k];
            x[r] = s / m[r, r];
        }
        return x;
    }
}

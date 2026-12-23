namespace BaseDeck.Eq;

/// <summary>Filter types used by SteelSeries Sonar presets (RBJ audio EQ cookbook set).</summary>
public enum FilterType
{
    Peaking,
    LowShelf,
    HighShelf,
    LowPass,
    HighPass,
    Notch,
    AllPass,
    BandPass0dB,
    BandPassPeakQ,
}

public sealed record ParametricBand(FilterType Type, double Frequency, double Gain, double Q, bool Enabled = true)
{
    /// <summary>The type's name in Sonar's files.</summary>
    public static string NameOf(FilterType t) => t switch
    {
        FilterType.LowShelf => "lowShelving",
        FilterType.HighShelf => "highShelving",
        FilterType.LowPass => "lowPass",
        FilterType.HighPass => "highPass",
        FilterType.Notch => "notchFilter",
        FilterType.AllPass => "allPass",
        FilterType.BandPass0dB => "bandPassPeak0dB",
        FilterType.BandPassPeakQ => "bandPassPeakQ",
        _ => "peakingEQ",
    };

    /// <summary>Null for a type that isn't known; a missing one is a peaking filter.</summary>
    public static FilterType? ParseType(string? sonarType) => sonarType switch
    {
        "peakingEQ" => FilterType.Peaking,
        "lowShelving" => FilterType.LowShelf,
        "highShelving" => FilterType.HighShelf,
        "lowPass" => FilterType.LowPass,
        "highPass" => FilterType.HighPass,
        "notchFilter" => FilterType.Notch,
        "allPass" => FilterType.AllPass,
        "bandPassPeak0dB" => FilterType.BandPass0dB,
        "bandPassPeakQ" => FilterType.BandPassPeakQ,
        null => FilterType.Peaking,
        _ => null,
    };
}

/// <summary>Magnitude response of RBJ biquads, evaluated in dB.</summary>
public static class Biquad
{
    public const double SampleRate = 48000;

    public static double MagnitudeDb(ParametricBand band, double f)
    {
        if (!band.Enabled || !double.IsFinite(band.Frequency + band.Gain + band.Q)) return 0;
        var (b0, b1, b2, a0, a1, a2) = Coefficients(band);
        double w = 2 * Math.PI * f / SampleRate;
        double c1 = Math.Cos(w), s1 = Math.Sin(w), c2 = Math.Cos(2 * w), s2 = Math.Sin(2 * w);
        double nr = b0 + b1 * c1 + b2 * c2, ni = -(b1 * s1 + b2 * s2);
        double dr = a0 + a1 * c1 + a2 * c2, di = -(a1 * s1 + a2 * s2);
        double mag2 = (nr * nr + ni * ni) / Math.Max(dr * dr + di * di, 1e-300);
        return 10 * Math.Log10(Math.Max(mag2, 1e-12));
    }

    public static double SumDb(IEnumerable<ParametricBand> bands, double f)
    {
        double total = 0;
        foreach (var b in bands) total += MagnitudeDb(b, f);
        return total;
    }

    internal static (double b0, double b1, double b2, double a0, double a1, double a2) Coefficients(ParametricBand band)
    {
        double f0 = Math.Clamp(band.Frequency, 10, SampleRate / 2 * 0.98);
        double q = Math.Clamp(band.Q, 0.05, 50);
        double A = Math.Pow(10, Math.Clamp(band.Gain, -40, 40) / 40);
        double w0 = 2 * Math.PI * f0 / SampleRate;
        double cos = Math.Cos(w0), sin = Math.Sin(w0);
        double alpha = sin / (2 * q);
        double sqA = Math.Sqrt(A);

        switch (band.Type)
        {
            case FilterType.LowShelf:
                return (
                    A * ((A + 1) - (A - 1) * cos + 2 * sqA * alpha),
                    2 * A * ((A - 1) - (A + 1) * cos),
                    A * ((A + 1) - (A - 1) * cos - 2 * sqA * alpha),
                    (A + 1) + (A - 1) * cos + 2 * sqA * alpha,
                    -2 * ((A - 1) + (A + 1) * cos),
                    (A + 1) + (A - 1) * cos - 2 * sqA * alpha);
            case FilterType.HighShelf:
                return (
                    A * ((A + 1) + (A - 1) * cos + 2 * sqA * alpha),
                    -2 * A * ((A - 1) + (A + 1) * cos),
                    A * ((A + 1) + (A - 1) * cos - 2 * sqA * alpha),
                    (A + 1) - (A - 1) * cos + 2 * sqA * alpha,
                    2 * ((A - 1) - (A + 1) * cos),
                    (A + 1) - (A - 1) * cos - 2 * sqA * alpha);
            case FilterType.LowPass:
                return ((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            case FilterType.HighPass:
                return ((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
            case FilterType.Notch:
                return (1, -2 * cos, 1, 1 + alpha, -2 * cos, 1 - alpha);
            case FilterType.AllPass:
                return (1 - alpha, -2 * cos, 1 + alpha, 1 + alpha, -2 * cos, 1 - alpha);
            case FilterType.BandPass0dB:
                return (alpha, 0, -alpha, 1 + alpha, -2 * cos, 1 - alpha);
            case FilterType.BandPassPeakQ:
                return (sin / 2, 0, -sin / 2, 1 + alpha, -2 * cos, 1 - alpha);
            default: // Peaking
                return (1 + alpha * A, -2 * cos, 1 - alpha * A, 1 + alpha / A, -2 * cos, 1 - alpha / A);
        }
    }
}

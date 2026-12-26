using BaseDeck.Eq;

namespace BaseDeck.Sound;

/// <summary>What the user chose on the Microphone page, as it is kept in the settings file.</summary>
public sealed class VoicePreferences
{
    public bool On { get; set; }
    /// <summary>It was on at some time, so the tray menu offers it.</summary>
    public bool Used { get; set; }
    /// <summary>Windows' id of the microphone; null for the headset's.</summary>
    public string? Microphone { get; set; }
    /// <summary>Windows' id of the output the voice is played into; null for the virtual cable that is found.</summary>
    public string? Output { get; set; }
    /// <summary>0 off, 1 light, 2 medium, 3 strong.</summary>
    public int NoiseRemoval { get; set; } = 2;
    public string Shape { get; set; } = "Natural";
    public bool Gate { get; set; }
    public bool EvenLoudness { get; set; } = true;
    /// <summary>The user's own five bands, in dB, on top of the shape.</summary>
    public double[] Bands { get; set; } = new double[VoiceSettings.BandCount];

    /// <summary>A file edited by hand, or damaged, may hold anything.</summary>
    internal void Clean()
    {
        NoiseRemoval = Math.Clamp(NoiseRemoval, 0, 3);
        Shape = VoiceSettings.Shapes.FirstOrDefault(s => string.Equals(s.Name, Shape, StringComparison.OrdinalIgnoreCase))?.Name ?? "Natural";
        var bands = Bands ?? [];
        Bands = Enumerable.Range(0, VoiceSettings.BandCount)
            .Select(i => i < bands.Length && double.IsFinite(bands[i]) ? Math.Clamp(bands[i], -VoiceSettings.MaxBandGain, VoiceSettings.MaxBandGain) : 0).ToArray();
    }
}

/// <summary>A way to colour the voice: what it cuts below, and its EQ.</summary>
internal sealed record VoiceShape(string Name, string About, double CutBelow, params ParametricBand[] Eq);

/// <summary>The settings as the audio thread uses them: worked out beforehand, and never changed, so they can be swapped at any time.</summary>
internal sealed class VoiceSettings
{
    public const int BandCount = 5;
    public const double MaxBandGain = 9;

    public static readonly VoiceShape[] Shapes =
    [
        new("Natural", "Your natural voice with low-end rumble filtered out.", 80),
        new("Clear", "Cuts boxiness and boosts vocal clarity for easier listening.", 100,
            new(FilterType.Peaking, 300, -3, 1.0), new(FilterType.Peaking, 3200, 3.5, 0.9), new(FilterType.HighShelf, 8000, 2, 0.7)),
        new("Warm", "Fuller and smoother, helpful for thin or sharp mics.", 70,
            new(FilterType.LowShelf, 200, 4, 0.7), new(FilterType.Peaking, 3500, -2, 1.0), new(FilterType.HighShelf, 8000, -2, 0.7)),
        new("Radio", "Deep, broadcast-style vocal presence.", 85,
            new(FilterType.Peaking, 130, 4, 0.9), new(FilterType.Peaking, 400, -4, 1.0), new(FilterType.Peaking, 3000, 4, 0.8), new(FilterType.HighShelf, 9000, 1.5, 0.7)),
    ];

    /// <summary>The five bands under "More".</summary>
    public static readonly (string Name, string Label, FilterType Type, double Frequency, double Q)[] Bands =
    [
        ("Depth", "120 Hz", FilterType.LowShelf, 120, 0.7), ("Body", "300 Hz", FilterType.Peaking, 300, 1.0), ("Middle", "1 kHz", FilterType.Peaking, 1000, 1.0),
        ("Clarity", "3 kHz", FilterType.Peaking, 3000, 1.0), ("Air", "8 kHz", FilterType.HighShelf, 8000, 0.7),
    ];

    /// <summary>How much of the noise each strength leaves in: all, -12 dB, -24 dB, as little as possible.</summary>
    private static readonly float[] Leaves = [1, 0.25f, 0.063f, 0];

    /// <summary>Filters one after the other: b0, b1, b2, a1, a2 of each, scaled so that a0 is 1.</summary>
    public readonly double[] Filters;
    public readonly float NoiseLeft;
    public readonly bool Gate, EvenLoudness;

    public VoiceSettings(VoicePreferences p)
    {
        NoiseLeft = Leaves[Math.Clamp(p.NoiseRemoval, 0, 3)];
        Gate = p.Gate;
        EvenLoudness = p.EvenLoudness;
        var bands = Curve(p);
        Filters = new double[bands.Count * 5];
        for (int i = 0; i < bands.Count; i++)
        {
            var (b0, b1, b2, a0, a1, a2) = Biquad.Coefficients(bands[i]);
            Filters[i * 5] = b0 / a0; Filters[i * 5 + 1] = b1 / a0; Filters[i * 5 + 2] = b2 / a0; Filters[i * 5 + 3] = a1 / a0; Filters[i * 5 + 4] = a2 / a0;
        }
    }

    public const int MaxFilters = 1 + 4 + BandCount;

    /// <summary>High-pass, shape and own bands. Every shape fills the same places, so changing it never mixes up the filters' memories.</summary>
    internal static List<ParametricBand> Curve(VoicePreferences p)
    {
        var shape = Shapes.FirstOrDefault(s => s.Name == p.Shape) ?? Shapes[0];
        var none = new ParametricBand(FilterType.Peaking, 1000, 0, 1);
        var list = new List<ParametricBand> { new(FilterType.HighPass, shape.CutBelow, 0, 0.707) };
        for (int i = 0; i < 4; i++) list.Add(i < shape.Eq.Length ? shape.Eq[i] : none);
        for (int i = 0; i < BandCount; i++)
            list.Add(new(Bands[i].Type, Bands[i].Frequency, i < p.Bands.Length ? p.Bands[i] : 0, Bands[i].Q));
        return list;
    }
}

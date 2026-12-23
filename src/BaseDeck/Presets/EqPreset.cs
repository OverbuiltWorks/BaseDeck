using System.Text.Json;
using System.Text.Json.Nodes;
using BaseDeck.Eq;

namespace BaseDeck.Presets;

public enum PresetSource { BuiltIn, Mine }

public sealed class EqPreset : System.ComponentModel.INotifyPropertyChanged
{
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Stable id for settings (favourites): category + name.</summary>
    public string Key => $"{Category}|{Name}";

    private bool _favorite;
    /// <summary>Starred: shown in the tray pop-up.</summary>
    public bool IsFavorite
    {
        get => _favorite;
        set { if (_favorite == value) return; _favorite = value; PropertyChanged?.Invoke(this, new(nameof(IsFavorite))); }
    }

    public required string Name { get; init; }
    /// <summary>"BaseDeck" or "My presets".</summary>
    public required string Category { get; init; }
    public PresetSource Source { get; init; }

    /// <summary>What it does, in a few words.</summary>
    public string? Description { get; init; }
    public string Subtitle => Description ?? (Parametric != null ? "My presets · imported" : Category);

    /// <summary>Parametric definition (imported presets); null for plain 10-band presets.</summary>
    public IReadOnlyList<ParametricBand>? Parametric { get; init; }

    /// <summary>Explicit 10 hardware gains (user presets); computed by fitting when null.</summary>
    public double[]? Gains { get; init; }

    public string? FilePath { get; init; }

    /// <summary>Filters in an imported preset that BaseDeck doesn't know and left out.</summary>
    public IReadOnlyList<string> SkippedFilters { get; init; } = [];

    private double[]? _fitted;

    public double[] HardwareGains => Gains ?? (_fitted ??= Parametric != null ? HardwareEq.Fit(Parametric) : new double[HardwareEq.BandCount]);

    public override string ToString() => Name;

    /// <summary>Parse a Sonar preset JSON (bare preset, or one wrapped in {"data": {...}}).</summary>
    /// <param name="skipped">Receives the names of filter types that aren't known; those bands are left out.</param>
    /// <exception cref="FormatException"/>
    public static IReadOnlyList<ParametricBand> ParseSonar(JsonNode root, List<string>? skipped = null)
    {
        static JsonNode? Get(JsonNode? n, string name) => (n as JsonObject)?[name];
        var data = Get(root, "data");
        var peq = (Get(root, "parametricEQ") ?? Get(data, "parametricEQ") ?? Get(Get(data, "data"), "parametricEQ")) as JsonObject
            ?? throw new FormatException("This isn't a Sonar EQ preset: it has no EQ curve.");
        var bands = new List<ParametricBand>();
        if (!On(peq["enabled"])) return bands;
        for (int i = 1; i <= 20; i++)
        {
            if (peq[$"filter{i}"] is not JsonObject f || !On(f["enabled"])) continue;
            string? typeName = f["type"] is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
            if (ParametricBand.ParseType(typeName) is not { } type) { skipped?.Add(typeName!); continue; }
            // Sonar's own limits are narrower; these only keep a damaged file from breaking the maths.
            bands.Add(new ParametricBand(type, Math.Clamp(Num(f["frequency"], 1000), 10, 24000), Math.Clamp(Num(f["gain"], 0), -24, 24), Math.Clamp(Num(f["qFactor"], 0.707), 0.05, 50)));
        }
        return bands;
    }

    private static bool On(JsonNode? n) => n is not JsonValue v || !v.TryGetValue<bool>(out var on) || on;

    private static double Num(JsonNode? n, double fallback)
    {
        if (n is JsonValue v)
        {
            if (v.TryGetValue<double>(out var d) && double.IsFinite(d)) return d;
            if (v.TryGetValue<string>(out var s) && double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out d) && double.IsFinite(d)) return d;
        }
        return fallback;
    }

    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
}

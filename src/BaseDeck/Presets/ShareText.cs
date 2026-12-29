using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BaseDeck.Eq;

namespace BaseDeck.Presets;

/// <summary>What was found in pasted text: exactly one of Link, Gains and Bands is set.</summary>
public sealed record PastedPreset(string? Name, string What)
{
    /// <summary>A Sonar share link: still has to be fetched.</summary>
    public string? Link { get; init; }
    public double[]? Gains { get; init; }
    public IReadOnlyList<ParametricBand>? Bands { get; init; }
    public IReadOnlyList<string> Skipped { get; init; } = [];
}

/// <summary>
/// Presets as text. Sharing one makes a line that people can read, and set by hand on the base station:
///   BaseDeck EQ "Footsteps": -5 -4 -2.5 0 +0.5 0 +2 +3 +1 -1 dB (32 Hz to 16 kHz)
/// Reading takes that, Sonar links, preset files, and the two formats of Equalizer APO that AutoEq also writes.
/// </summary>
public static partial class ShareText
{
    public static string Write(string name, IReadOnlyList<double> gains) =>
        $"BaseDeck EQ \"{name.Replace('"', '\'')}\": {string.Join(' ', gains.Select(g => g.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)))} dB (32 Hz to 16 kHz)";

    // Up to the bracket, quotation mark or asterisk that a chat program puts around a link.
    [GeneratedRegex(@"https://www\.steelseries\.com/deeplink/[^\s<>()\[\]""'*|\u2019\u201C\u201D\u00AB\u00BB]+", RegexOptions.IgnoreCase)] private static partial Regex SonarLink();
    [GeneratedRegex("[\"\u201C\u201E\u00AB](?<name>[^\"\u201C\u201D\u00AB\u00BB\r\n]{1,60})[\"\u201D\u201C\u00BB]")] private static partial Regex Quoted();
    // Any text can come from the clipboard, and reading it must not take long. Hence (?>…): a gap is taken whole, not split in every way that is possible.
    // Ten numbers in a row, separated by spaces, commas, semicolons, slashes or bars; not part of longer numbers or words.
    [GeneratedRegex(@"(?<![\w.])[+-]?\d{1,2}(\.\d+)?(?:(?:\s*dB)?(?>[ \t]*(?:[,;/|][ \t]*)?)(?<=[ \t,;/|])[+-]?\d{1,2}(\.\d+)?){9}(?![\w.]*\d)", RegexOptions.IgnoreCase)] private static partial Regex TenNumbers();
    [GeneratedRegex(@"[+-]?\d{1,2}(\.\d+)?")] private static partial Regex Number();
    [GeneratedRegex(@"(?<=\d),(?=\d)")] private static partial Regex DecimalComma();
    [GeneratedRegex(@"^[1-9]\d{0,2}(,\d{3})+$")] private static partial Regex Thousands();
    [GeneratedRegex(@"^[ \t]*Filter(?>\s*)\d*(?>\s*):\s*ON\s+(?<type>[A-Z]+)(\s+\d+(\.\d+)?\s*dB)?\s+Fc\s+(?<f>[\d.,]+)\s*(?<k>k?)Hz(\s+Gain\s+(?<g>[+-]?[\d.,]+)\s*dB)?(\s+Q\s+(?<q>[\d.,]+))?(\s+BW\s+Oct\s+(?<bw>[\d.,]+))?", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex ApoFilter();
    [GeneratedRegex(@"^[ \t]*GraphicEQ\s*:\s*(?<points>[^\r\n]+)", RegexOptions.IgnoreCase | RegexOptions.Multiline)] private static partial Regex ApoGraphic();

    /// <summary>What this text holds, or null when there is no preset in it.</summary>
    public static PastedPreset? Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100_000) return null;
        text = text.Replace('\u2212', '-').Replace('\u2013', '-').Replace('\u00A0', ' '); // minus signs and spaces that chat programs make
        if (SonarLink().Match(text) is { Success: true } link) return new(null, "Sonar share link") { Link = link.Value.TrimEnd('.', ',', ';', ':', '!', '?') }; // the end of the sentence
        if (text.TrimStart().StartsWith('{')) return FromJson(text);

        var bands = new List<ParametricBand>();
        var skipped = new List<string>();
        foreach (Match m in ApoFilter().Matches(text))
        {
            FilterType? type = m.Groups["type"].Value.ToUpperInvariant() switch
            {
                "PK" or "PEQ" or "MODAL" => FilterType.Peaking,
                "LS" or "LSC" or "LSQ" => FilterType.LowShelf,
                "HS" or "HSC" or "HSQ" => FilterType.HighShelf,
                "LP" or "LPQ" => FilterType.LowPass,
                "HP" or "HPQ" => FilterType.HighPass,
                "NO" => FilterType.Notch,
                "AP" => FilterType.AllPass,
                "BP" => FilterType.BandPass0dB,
                _ => null,
            };
            if (type is not { } t) { skipped.Add(m.Groups["type"].Value); continue; }
            double f = m.Groups["k"].Value.Length > 0 ? Num(m.Groups["f"].Value, 1) * 1000 : Hz(m.Groups["f"].Value, 1000);
            double q = m.Groups["q"].Success ? Num(m.Groups["q"].Value, 0.707)
                : m.Groups["bw"].Success && Math.Pow(2, Math.Clamp(Num(m.Groups["bw"].Value, 1), 0.05, 8)) is var octaves ? Math.Sqrt(octaves) / (octaves - 1) : 0.707;
            bands.Add(new(t, Math.Clamp(f, 10, 24000), Math.Clamp(Num(m.Groups["g"].Value, 0), -24, 24), Math.Clamp(q, 0.05, 50)));
        }
        if (bands.Count > 0) return new(null, $"Equalizer APO or AutoEq, {bands.Count} filters") { Bands = bands.Take(20).ToList(), Skipped = skipped };

        if (ApoGraphic().Match(text) is { Success: true } graphic && FromGraphic(graphic.Groups["points"].Value) is { } fitted)
            return new(null, "Equalizer APO or AutoEq, graphic") { Gains = fitted };

        // "-5,0 -4,0 -2,5" in much of the world: a comma right between digits. In "-5,-4,0,2" some commas are too, but then it isn't ten numbers.
        var ten = TenNumbers().Match(DecimalComma().Replace(text, "."));
        if (!ten.Success) ten = TenNumbers().Match(text);
        if (ten.Success)
        {
            var gains = Number().Matches(ten.Value).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToArray();
            if (gains.Length != HardwareEq.BandCount || gains.Any(g => Math.Abs(g) > 12)) return null; // frequencies, a phone number…
            return new(Quoted().Match(text[..ten.Index]) is { Success: true } q ? q.Groups["name"].Value.Trim() : null, "ten band levels") { Gains = gains.Select(HardwareEq.Quantize).ToArray() };
        }
        return null;
    }

    private static PastedPreset? FromJson(string text)
    {
        try
        {
            var p = PresetLibrary.ParseMine(text, "");
            string? name = string.IsNullOrWhiteSpace(p.Name) ? null : PresetLibrary.NewName(p.Name) is { Length: > 0 } clean ? clean : null;
            return p.Parametric is { } bands ? new(name, "preset file") { Bands = bands } : new(name, "preset file") { Gains = p.Gains!.Select(HardwareEq.Quantize).ToArray() };
        }
        catch (FormatException) { }
        try
        {
            var skipped = new List<string>();
            return new(null, "Sonar preset file") { Bands = EqPreset.ParseSonar(JsonNode.Parse(text)!, skipped), Skipped = skipped };
        }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>"20 -1.2; 25 -0.8; …": frequency and level. Only the shape counts, so the average is taken out.</summary>
    private static double[]? FromGraphic(string points)
    {
        var p = points.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(x => x.Length == 2)
            .Select(x => (F: Hz(x[0], double.NaN), Db: Num(x[1], double.NaN))).Where(x => x.F > 0 && double.IsFinite(x.F + x.Db)).OrderBy(x => x.F).ToArray();
        if (p.Length < 3) return null;
        double At(double f)
        {
            int i = Array.FindIndex(p, x => x.F >= f);
            if (i <= 0) return i < 0 ? p[^1].Db : p[0].Db;
            double t = Math.Log(f / p[i - 1].F) / Math.Log(p[i].F / p[i - 1].F);
            return p[i - 1].Db + t * (p[i].Db - p[i - 1].Db);
        }
        double mean = HardwareEq.AnalysisFrequencies().Where(f => f is > 30 and < 16000).Average(At);
        return HardwareEq.Fit(f => At(f) - mean);
    }

    /// <summary>"1,000" Hz is a thousand; nobody writes a frequency with three decimals.</summary>
    private static double Hz(string s, double fallback) => Num(Thousands().IsMatch(s) ? s.Replace(",", "") : s, fallback);

    private static double Num(string s, double fallback) =>
        double.TryParse(s.Contains('.') ? s.Replace(",", "") : s.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : fallback;

    /// <summary>Bands in the form preset files use.</summary>
    internal static JsonObject ToSonar(IReadOnlyList<ParametricBand> bands)
    {
        var peq = new JsonObject { ["enabled"] = true };
        for (int i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            peq[$"filter{i + 1}"] = new JsonObject { ["enabled"] = b.Enabled, ["type"] = ParametricBand.NameOf(b.Type), ["frequency"] = b.Frequency, ["gain"] = b.Gain, ["qFactor"] = b.Q };
        }
        return new JsonObject { ["parametricEQ"] = peq };
    }
}

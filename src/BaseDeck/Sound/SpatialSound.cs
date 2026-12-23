namespace BaseDeck.Sound;

/// <summary>What Windows says about 3D sound on one device. Formats are Windows' ids, see <see cref="SpatialFormat"/>.</summary>
/// <param name="Chosen">What the user picked.</param>
/// <param name="Active">What is really in use at the moment.</param>
internal readonly record struct SpatialState(bool Supported, string Chosen, string Active);

/// <summary>How a change went; <paramref name="Why"/> is a sentence for the user when it didn't work.</summary>
internal readonly record struct SpatialChange(bool Done, string? Why = null);

/// <summary>Windows' "Spatial sound" setting. It belongs to the user: read when shown, changed only on a click.</summary>
internal interface ISpatialSound
{
    /// <summary>Slow; not for the UI thread. Throws when Windows gives no answer.</summary>
    SpatialState Read(string endpointId);
    Task<SpatialChange> SetAsync(string endpointId, string format);
    /// <summary>Open Windows' sound settings, at this device when there is one. False when that didn't work.</summary>
    bool OpenSettings(string? endpointId);
}

/// <summary>The ids of Windows.Media.Audio.SpatialAudioFormatSubtype.</summary>
internal static class SpatialFormat
{
    public const string Off = "{00000000-0000-0000-0000-000000000000}";
    public const string WindowsSonic = "{B53D940C-B846-4831-9F76-D102B9B725A0}";

    private static readonly Dictionary<string, string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        [Off] = "Off",
        [WindowsSonic] = "Windows Sonic",
        ["{1459AC38-3875-49BF-BB59-0FE80F4D395D}"] = "Dolby Atmos for Headphones",
        ["{A289735D-FA3E-4E35-9D7D-B6F896ACB2E7}"] = "Dolby Atmos for home theater",
        ["{4C81E564-C8EF-4AD9-9F2C-9EF995533790}"] = "Dolby Atmos for speakers",
        ["{4444ACB0-8DC0-4C2C-A0D8-2C76DB470F86}"] = "DTS Headphone:X",
        ["{ADAFD3C6-AC4C-404A-836A-9615E9060564}"] = "DTS:X Ultra",
        ["{10201B4A-3322-4967-BF40-2CAA9BAFCA44}"] = "DTS:X for home theater",
    };

    public static string NameOf(string format) => Names.GetValueOrDefault(format, "Another 3D sound format");

    /// <summary>Windows may answer "off" with nothing at all.</summary>
    public static string Clean(string? format) => string.IsNullOrWhiteSpace(format) ? Off : format.Trim().ToUpperInvariant();
}

/// <summary>Stand-in for Windows, for `--demo` and the tests.</summary>
internal sealed class SimulatedSpatialSound : ISpatialSound
{
    public SpatialState State { get; set; } = new(true, SpatialFormat.Off, SpatialFormat.Off);
    /// <summary>Windows refuses changes, with this reason.</summary>
    public string? Refuses { get; set; }
    public Exception? Fails { get; set; }
    public bool SettingsOpen { get; set; } = true;
    public TimeSpan Takes { get; set; }
    public List<string> Written { get; } = new();
    public List<string?> Opened { get; } = new();
    public int Reads;

    public SpatialState Read(string endpointId) { Interlocked.Increment(ref Reads); return Fails != null ? throw Fails : State; }

    public async Task<SpatialChange> SetAsync(string endpointId, string format)
    {
        Written.Add(format);
        await Task.Delay(Takes);
        if (Refuses != null) return new(false, Refuses);
        State = State with { Chosen = format, Active = format };
        return new(true);
    }

    public bool OpenSettings(string? endpointId) { Opened.Add(endpointId); return SettingsOpen; }
}

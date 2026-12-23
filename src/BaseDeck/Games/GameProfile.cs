using System.IO;
using BaseDeck.Device;
using BaseDeck.Presets;

namespace BaseDeck.Games;

/// <summary>A game the user added, and what the headset is set to while it is played.</summary>
public sealed class GameProfile
{
    public string Name { get; set; } = "";
    /// <summary>The program, with its folder. Follows the game when it is moved.</summary>
    public string Path { get; set; } = "";
    /// <summary>Package family of a Store or Game Pass game: its folder changes with each update, this doesn't.</summary>
    public string? Package { get; set; }
    public bool On { get; set; } = true;
    /// <summary>Key of a preset, "Station|0" to "Station|18" for one in the base station, or null: the EQ is left alone.</summary>
    public string? Preset { get; set; }
    /// <summary>File name of the user's own preset, to find it again under a new name.</summary>
    public string? PresetFile { get; set; }
    /// <summary>Null: left alone.</summary>
    public NoiseMode? Noise { get; set; }
    /// <summary>0 (off) to 3, or null: left alone.</summary>
    public int? Sidetone { get; set; }

    internal string Exe => System.IO.Path.GetFileName(Path);

    internal void Use(EqPreset p)
    {
        Preset = p.Key;
        PresetFile = p.FilePath == null ? null : System.IO.Path.GetFileName(p.FilePath);
    }

    /// <summary>Settings can be edited by hand or come from a newer version: only keep what makes sense.</summary>
    internal static List<GameProfile> Checked(List<GameProfile>? games)
    {
        var ok = (games ?? []).Where(g => g is { Name: not null } && (!string.IsNullOrWhiteSpace(g.Path) || !string.IsNullOrWhiteSpace(g.Package))).ToList();
        foreach (var g in ok)
        {
            g.Path ??= "";
            if (g.Name.Trim().Length == 0) g.Name = System.IO.Path.GetFileNameWithoutExtension(g.Path) is { Length: > 0 } n ? n : "Game";
            if (g.Noise is { } m && !Enum.IsDefined(m)) g.Noise = null;
            if (g.Sidetone is < 0 or > 3) g.Sidetone = null;
        }
        return ok;
    }
}

/// <summary>A curve and the program of the game it was made for.</summary>
public sealed record MadeEq(string Path, double[] Gains);

/// <summary>The EQ of a profile: a preset, or a sound that is built into the base station.</summary>
internal readonly record struct GameSound(string Key, string Name, int Slot, EqPreset? Preset)
{
    private const string Station = "Station|";
    public static readonly string[] StationNames = ["Flat", "Bass Boost", "Focus", "Smiley"];

    public static string StationKey(int slot) => Station + slot;
    public static string StationName(int slot) => slot < StationNames.Length ? StationNames[slot] : "Base station preset";

    /// <summary>What a profile plays; null when it leaves the EQ alone, or its preset is gone.</summary>
    public static GameSound? Of(GameProfile? g, IReadOnlyList<EqPreset> presets)
    {
        if (g?.Preset is not { } key) return null;
        if (key.StartsWith(Station, StringComparison.Ordinal))
            return int.TryParse(key[Station.Length..], out int slot) && slot is >= 0 and <= StationProtocol.LastSlot and not StationProtocol.CustomSlot
                ? new(key, StationName(slot), slot, null) : null;
        return Find(g, presets) is { } p ? new(p.Key, p.Name, StationProtocol.CustomSlot, p) : null;
    }

    private static EqPreset? Find(GameProfile g, IReadOnlyList<EqPreset> presets) => presets.FirstOrDefault(p => p.Key == g.Preset)
        ?? (g.PresetFile == null ? null : presets.FirstOrDefault(p => p.FilePath != null && Path.GetFileName(p.FilePath).Equals(g.PresetFile, StringComparison.OrdinalIgnoreCase)));

    /// <summary>A preset that got another name is still the same file: remember the new name.</summary>
    /// <returns>True if something changed.</returns>
    public static bool FollowRenames(IEnumerable<GameProfile> games, IReadOnlyList<EqPreset> presets)
    {
        bool changed = false;
        foreach (var g in games)
            if (g.Preset != null && Find(g, presets) is { } p && p.Key != g.Preset) { g.Use(p); changed = true; }
        return changed;
    }
}

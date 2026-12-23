using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using BaseDeck.UI;

namespace BaseDeck.Games;

/// <summary>
/// How the headset was set before a game's profile changed it. Kept in a file while a profile plays, so the user's own
/// sound also comes back after a crash or a power cut. A game's sound is never saved in the base station.
/// </summary>
internal sealed class GameSession
{
    public ushort ProductId { get; set; }
    /// <summary>The user's own EQ; null while the profile leaves it alone.</summary>
    public OwnEq? Eq { get; set; }
    /// <summary>What the profile plays: the sound mode, and the curve if it has one.</summary>
    public int SlotSet { get; set; }
    public double[]? CurveSet { get; set; }
    /// <summary>The Custom slot doesn't hold the user's curve at the moment.</summary>
    public bool CurveWritten { get; set; }
    /// <summary>The EQ was changed by hand during the game.</summary>
    public bool ByHand { get; set; }
    /// <summary>A sound is on its way. If that is cut short, the base station holds the user's own, the one before or half of the new one: in any case nothing from elsewhere.</summary>
    public bool Sending { get; set; }
    public Held Noise { get; set; } = new();
    public Held Sidetone { get; set; } = new();
    /// <summary>Settings were saved in the base station while the headset still had something of a game's.</summary>
    public bool SavedMeanwhile { get; set; }

    /// <summary>The sound was set in this connection, by this copy of BaseDeck. Otherwise look first what the base station holds.</summary>
    [JsonIgnore] public bool Live { get; set; }
    /// <summary>Undo and redo from before the game.</summary>
    [JsonIgnore] public EqHistory? OwnHistory { get; set; }
    /// <summary>What was made by hand, while the base station is unplugged.</summary>
    [JsonIgnore] public (EqMoment Eq, int Slot)? Hand { get; set; }
    [JsonIgnore] public bool Empty => Eq == null && Noise.Before == null && Sidetone.Before == null;

    internal sealed class OwnEq
    {
        public int Slot { get; set; }
        public double[] Gains { get; set; } = [];
        public string? Preset { get; set; }
        public string Title { get; set; } = "";
        /// <summary>Not yet saved in the base station when the game started.</summary>
        public bool Unsaved { get; set; }
    }

    /// <summary>One setting in the headset that a profile changed.</summary>
    internal sealed class Held
    {
        public int? Before { get; set; }
        public int? Set { get; set; }
        /// <summary>Changed by hand since: then it stays.</summary>
        public bool ByHand { get; set; }
        /// <summary>Set while the headset has been on, in this connection.</summary>
        [JsonIgnore] public int? Sent { get; set; }
        public void Clear() { Before = Set = Sent = null; ByHand = false; }
    }

    private static string FilePath => Path.Combine(AppEnv.DataDir, "before-game.json");

    public static GameSession? Load()
    {
        for (int tries = 0; ; tries++) try
        {
            var s = JsonSerializer.Deserialize<GameSession>(File.ReadAllText(FilePath));
            if (s == null || s.Noise == null || s.Sidetone == null) return null;
            if (s.Eq is { } eq && (eq.Gains is not { Length: BaseDeck.Eq.HardwareEq.BandCount } || !eq.Gains.All(double.IsFinite) || eq.Slot is < 0 or > Device.StationProtocol.LastSlot)) s.Eq = null;
            if (s.Eq != null) s.Eq.Title ??= "";
            if (s.Noise.Before is < 0 or > 2) s.Noise.Clear();
            if (s.Sidetone.Before is < 0 or > 3) s.Sidetone.Clear();
            return s.Empty ? null : s;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 5) { Thread.Sleep(100); } // a virus scanner, usually
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { App.Log(e); return null; }
    }

    /// <summary>Write the file, or delete it when nothing is left to put back.</summary>
    public void Save()
    {
        int mine = ++_saves;
        try
        {
            if (Empty) File.Delete(FilePath);
            else Presets.PresetLibrary.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(this));
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            App.Log(e);
            if (Empty) DeleteLater(FilePath, mine);
        }
    }
    private static int _saves;

    /// <summary>Left behind, it would put an old sound back at the next start. Unless another game has written it since.</summary>
    private static async void DeleteLater(string path, int save)
    {
        for (int tries = 0; tries < 20; tries++)
        {
            await Task.Delay(500);
            if (save != _saves) return;
            try { File.Delete(path); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // a virus scanner takes a moment
        }
    }
}

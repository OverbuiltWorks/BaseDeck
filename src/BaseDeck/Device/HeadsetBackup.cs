using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BaseDeck.Device;

/// <summary>
/// The headset's settings as BaseDeck first found them, kept so they can be put back. Written once per
/// base-station model and never overwritten; what couldn't be read the first time is filled in later.
/// The volume is left out on purpose: restoring it could be a sudden jump.
/// </summary>
internal sealed class HeadsetBackup
{
    public DateTime Taken { get; set; }
    public int? EqSlot { get; set; }
    public double[]? CustomEq { get; set; }
    public int? Gain { get; set; }
    public NoiseMode? Noise { get; set; }
    public int? Transparency { get; set; }
    public int? MicVolume { get; set; }
    public int? Sidetone { get; set; }
    public int? MicLed { get; set; }
    public int? AutoOff { get; set; }
    /// <summary>GG had the dial mixing game and chat.</summary>
    public bool? ChatMix { get; set; }
    /// <summary>The base station's own settings by name. A name from another version is skipped.</summary>
    public Dictionary<string, int>? Station { get; set; }
    public StreamMix? StreamMix { get; set; }
    /// <summary>Windows' own level for the microphone (0–1), noted before BaseDeck first changes it. Null: never changed.</summary>
    public float? WindowsMicLevel { get; set; }
    /// <summary>BaseDeck has written an EQ, so what the Custom slot holds from now on isn't the old one.</summary>
    public bool EqWritten { get; set; }

    /// <summary>Why this isn't in a file yet, or null.</summary>
    [JsonIgnore] public string? Unwritten { get; private set; }
    private ushort _productId;

    private static string FilePath(ushort productId) => Path.Combine(AppEnv.DataDir, $"headset-before-{productId:X4}.json");

    public static HeadsetBackup? Load(ushort productId) => TryLoad(productId, out var b) ? b : null;

    /// <returns>False if there may be a backup that can't be read just now: it must not be replaced.</returns>
    private static bool TryLoad(ushort productId, out HeadsetBackup? backup)
    {
        backup = null;
        string path = FilePath(productId);
        try
        {
            backup = JsonSerializer.Deserialize<HeadsetBackup>(File.ReadAllText(path));
            if (backup != null) backup._productId = productId;
            return true;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return true; }
        catch (JsonException e)
        {
            // Damaged for good: put it aside, and make a new one.
            App.Log(e);
            try { File.Move(path, $"{path}.unreadable", overwrite: true); return true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); return false; }
    }

    private void Save(ushort productId)
    {
        try
        {
            Presets.PresetLibrary.WriteAllTextAtomic(FilePath(productId), JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            Unwritten = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); Unwritten = e.Message; }
    }

    /// <summary>Call before BaseDeck writes an EQ.</summary>
    public void BeforeEqWrite(ushort productId)
    {
        if (EqWritten && Unwritten == null) return;
        EqWritten = true;
        Save(productId);
    }

    /// <summary>Call before BaseDeck changes Windows' level for the microphone.</summary>
    public void BeforeMicLevelChange(ushort productId, float? level)
    {
        if (WindowsMicLevel != null || level == null) return;
        WindowsMicLevel = level;
        Save(productId);
    }

    /// <summary>
    /// Remember what <paramref name="s"/> holds, unless an earlier backup already does. Call before writing anything.
    /// Null if there is an earlier one that can't be read just now.
    /// </summary>
    /// <param name="earlier">The one from the last call. If its file couldn't be written, it still knows the first values; the headset may not.</param>
    public static HeadsetBackup? Keep(ushort productId, DeviceState s, HeadsetBackup? earlier = null)
    {
        if (!TryLoad(productId, out var b)) return null;
        bool write = b == null;
        if (b == null && earlier?._productId == productId) b = earlier;
        bool first = b == null;
        b ??= new HeadsetBackup { Taken = DateTime.Now, _productId = productId };
        string before = JsonSerializer.Serialize(b);
        if (first)
        {
            b.EqSlot = s.EqPreset;
            b.Gain = s.Gain;
            b.MicVolume = s.MicVolume;
            b.Sidetone = s.Sidetone;
            b.ChatMix = s.SonarModeOn;
        }
        if (!b.EqWritten) b.CustomEq ??= s.CustomEq; // the base station may not know it until the headset has been on
        if (s.HeadsetOnline)
        {
            // Only readable, and only changeable, while the headset is on.
            b.Noise ??= s.Noise;
            b.Transparency ??= s.TransparencyLevel;
            b.MicLed ??= s.MicLed;
            b.AutoOff ??= s.AutoOff;
        }
        // Older versions neither read nor changed these, so what they are the first time this one sees them is still the old value.
        b.Station ??= new();
        foreach (var (which, value) in s.Station) b.Station.TryAdd(which.ToString(), value);
        b.StreamMix ??= s.StreamMix;
        if (write || JsonSerializer.Serialize(b) != before) b.Save(productId);
        return b;
    }


    /// <summary>Send the remembered settings back. Values that weren't known, or that can't be set, are skipped.</summary>
    /// <param name="turnedDown">Told the new volume if it was turned down, before the gain goes up.</param>
    public async Task RestoreAsync(NovaProDevice d)
    {
        if (CustomEq is { Length: Eq.HardwareEq.BandCount } eq) await d.SetCustomEqAsync(eq).ConfigureAwait(false);
        // Writing the curve selects the Custom slot by itself.
        if (EqSlot is >= 0 and <= StationProtocol.LastSlot && (EqSlot != StationProtocol.CustomSlot || CustomEq == null)) await d.SelectEqPresetAsync(EqSlot.Value).ConfigureAwait(false);
        if (Gain is 1 or 2) await d.SetGainAsync(Gain == 2).ConfigureAwait(false);
        if (Transparency is >= 1 and <= 10) await d.SetTransparencyAsync(Transparency.Value).ConfigureAwait(false);
        if (Noise is NoiseMode n && Enum.IsDefined(n)) await d.SetNoiseModeAsync(n).ConfigureAwait(false);
        if (MicVolume is >= 1 and <= 10) await d.SetMicVolumeAsync(MicVolume.Value).ConfigureAwait(false);
        if (Sidetone is >= 0 and <= 3) await d.SetSidetoneAsync(Sidetone.Value).ConfigureAwait(false);
        if (MicLed is >= 1 and <= 10) await d.SetMicLedAsync(MicLed.Value).ConfigureAwait(false);
        if (AutoOff is >= 0 and <= 6) await d.SetAutoOffAsync(AutoOff.Value).ConfigureAwait(false);
        if (ChatMix is bool mix) await d.SetDialAsync(mix).ConfigureAwait(false);
        await RestoreStationAsync(d).ConfigureAwait(false);
    }

    /// <summary>Would putting this back change it?</summary>
    public bool Changes(StationSetting which, IReadOnlyDictionary<StationSetting, int> now) =>
        Station?.TryGetValue(which.ToString(), out int old) == true && now.TryGetValue(which, out int current) && old != current && old is >= 0 and <= 255
        && StationProtocol.IsAllowed([(byte)which, (byte)old]);

    /// <summary>Only what differs: the wireless mode can interrupt the sound for a moment.</summary>
    private async Task RestoreStationAsync(NovaProDevice d)
    {
        if (Station is not { Count: > 0 } && StreamMix == null) return;
        var now = await d.ReadStateAsync().ConfigureAwait(false);
        foreach (var which in Enum.GetValues<StationSetting>())
            if (Changes(which, now.Station)) await d.SetStationAsync(which, Station![which.ToString()]).ConfigureAwait(false);
        if (StreamMix is { Main: >= 0 and <= 100, Aux: >= 0 and <= 100, Mic: >= 0 and <= 100 } mix && now.StreamMix != null)
            await d.SetStreamMixAsync(mix.Main, mix.Aux, mix.Mic).ConfigureAwait(false);
    }
}

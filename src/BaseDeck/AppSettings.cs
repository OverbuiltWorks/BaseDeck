using System.IO;
using System.Text.Json;
using BaseDeck.Games;
using BaseDeck.Presets;

namespace BaseDeck;

public sealed class AppSettings
{
    public bool VolumeBridge { get; set; } = true;
    public bool ShowVolumePopup { get; set; } = true;
    public bool LowBatteryAlert { get; set; } = true;
    /// <summary>The tray icon is the battery's level as a number while a headset that tells it is on.</summary>
    public bool TrayBattery { get; set; } = true;
    public string? LastPreset { get; set; }
    /// <summary>Category and name of the last preset; LastPreset alone comes from older versions.</summary>
    public string? LastPresetKey { get; set; }
    public List<string> Favorites { get; set; } = new();
    public bool TrayHintShown { get; set; }
    public bool WelcomeSeen { get; set; }
    /// <summary>What the user chose for the dial after GG changed it: "volume", "chatmix", or null (not asked yet).</summary>
    public string? Dial { get; set; }
    /// <summary>Game/chat mix: "game", "chat" or "off" for programs (file names without .exe) the user has sorted.</summary>
    public Dictionary<string, string>? MixSides { get; set; }
    /// <summary>The headset's dial moves the mix.</summary>
    public bool MixDial { get; set; }
    /// <summary>The mix has been used: show it in the tray pop-up.</summary>
    public bool MixUsed { get; set; }
    /// <summary>Untested base-station models (product ids) whose notice was dismissed.</summary>
    public List<string> ModelNoticeSeen { get; set; } = new();
    /// <summary>Product id of the headset that was only read last, so that its page is shown while it isn't plugged in; null for a Nova Pro Wireless.</summary>
    public string? LastModel { get; set; }
    /// <summary>Product ids of the headsets whose owner has allowed commands that nobody has tried on real hardware yet.</summary>
    public List<string> ExperimentalWrites { get; set; } = new();
    /// <summary>Global hotkeys: the name of the action and the keys, like "MicMute": "Ctrl+Alt+M". None unless the user has chosen some.</summary>
    public Dictionary<string, string> Hotkeys { get; set; } = new();

    /// <summary>What the headset played before a blind comparison; null once it is back.</summary>
    public EqBefore? EqBeforeBlindTest { get; set; }
    public sealed class EqBefore { public double[]? Gains { get; set; } public int? Slot { get; set; } }

    /// <summary>The base station plays without EQ only for a comparison. Still set at the next connection, that was cut short.</summary>
    public bool ComparingWithoutEq { get; set; }

    /// <summary>Turn the base station's screen off after this many minutes without anyone there; 0 is never.</summary>
    public int ScreenOffMinutes { get; set; }
    /// <summary>The Microphone page.</summary>
    public Sound.VoicePreferences Voice { get; set; } = new();
    /// <summary>The games with a profile, in the order they are listed.</summary>
    public List<GameProfile> Games { get; set; } = new();
    /// <summary>An EQ made while playing, until the user has said whether to keep it.</summary>
    public MadeEq? MadeInGame { get; set; }
    /// <summary>Last main window position and size; null until the user moves or resizes the window.</summary>
    public WindowBounds? Window { get; set; }
    public sealed class WindowBounds { public double Left { get; set; } public double Top { get; set; } public double Width { get; set; } public double Height { get; set; } public bool Maximized { get; set; } }

    private static string FilePath => Path.Combine(AppEnv.DataDir, "settings.json");

    /// <summary>There was no settings file: this is the first launch.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool FirstLaunch { get; private set; }

    /// <summary>There is a settings file, but it couldn't be read: these are the defaults.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Unreadable { get; private set; }
    private bool _keepOld; // the file that couldn't be read has yet to be copied, before anything replaces it

    /// <summary>Members this version doesn't know (from a newer one) are kept.</summary>
    [System.Text.Json.Serialization.JsonExtensionData]
    public Dictionary<string, JsonElement>? Other { get; set; }

    public static AppSettings Load()
    {
        for (int tries = 0; ; tries++) try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new();
            s.Favorites ??= new();
            s.ModelNoticeSeen ??= new();
            s.ExperimentalWrites ??= new();
            s.Hotkeys ??= new();
            s.Voice ??= new();
            s.Games = GameProfile.Checked(s.Games);
            if (s.MadeInGame is not { Path: not null, Gains.Length: Eq.HardwareEq.BandCount }) s.MadeInGame = null;
            // Older versions kept spaces around the names of imported presets.
            s.LastPreset = s.LastPreset?.Trim();
            s.Favorites = s.Favorites.Where(f => f != null).Select(f => f.IndexOf('|') is >= 0 and var i ? f[..(i + 1)] + f[(i + 1)..].Trim() : f).Distinct().ToList();
            return s;
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return new() { FirstLaunch = true }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && tries < 5) { Thread.Sleep(100); } // a virus scanner, usually
        catch (Exception e)
        {
            // Unreadable: start from the defaults, but keep the file, since the next save would replace it.
            App.Log(e);
            var s = new AppSettings { Unreadable = true, _keepOld = true };
            try { s.KeepOld(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { App.Log(ex); }
            return s;
        }
    }

    private void KeepOld()
    {
        if (_keepOld && File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".unreadable", overwrite: true);
        _keepOld = false;
    }

    public void Save()
    {
        try
        {
            KeepOld(); // if it still can't be copied, it isn't replaced either
            PresetLibrary.WriteAllTextAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { App.Log(e); SaveFailed?.Invoke(e.Message); }
    }

    /// <summary>The settings couldn't be written; with the reason.</summary>
    public event Action<string>? SaveFailed;
}

using BaseDeck.Audio;
using BaseDeck.Device;
using BaseDeck.Device.Models;
using BaseDeck.Hid;
using BaseDeck.Games;
using BaseDeck.Sound;

namespace BaseDeck;

/// <summary>What the main window talks to: the real headset and Windows, or simulated ones.</summary>
internal sealed record AppServices
{
    /// <summary>Find and open the base station, or null when there is none.</summary>
    public required Func<NovaProDevice?> OpenStation { get; init; }
    /// <summary>For the headsets that are only read; null to look for none.</summary>
    public IHidBus? Headsets { get; init; }
    public required IAudioSystem Audio { get; init; }
    /// <summary>Volume keys, wheel and sliders; null when there is nothing to listen to.</summary>
    public Func<IVolumeInput>? VolumeInput { get; init; }
    public Func<bool> GgRunning { get; init; } = () => false;
    /// <summary>Windows' volume mixer. Called on the thread that uses it; simulated unless the real one is asked for.</summary>
    public Func<IMixSystem> Mix { get; init; } = SimulatedMix.WithPrograms;
    public bool ShowTray { get; init; } = true;
    /// <summary>The room for windows, without the taskbar; the main screen's unless a test asks for a smaller one.</summary>
    public System.Windows.Size Screen { get; init; } = System.Windows.SystemParameters.WorkArea.Size;
    /// <summary>The same for the screen a window is on now; null when that isn't followed.</summary>
    public Func<System.Windows.Window, System.Windows.Size?> ScreenOf { get; init; } = _ => null;
    public Install.IStartAtSignIn StartAtSignIn { get; init; } = new Install.NoStartAtSignIn();
    /// <summary>The Microsoft Store version: Windows installs and removes it, and deletes its files with it.</summary>
    public bool FromStore { get; init; }
    /// <summary>The user's Documents folder.</summary>
    public string Documents { get; init; } = "";
    /// <summary>Since the last key or mouse movement on this PC.</summary>
    public Func<TimeSpan> PcIdle { get; init; } = () => TimeSpan.Zero;
    /// <summary>The game controller in a slot, see <see cref="GameControllers"/>. No controllers unless told otherwise.</summary>
    public Func<int, uint?> Controller { get; init; } = _ => null;
    /// <summary>A game or a film fills the screen, and Windows keeps its messages back until it is over.</summary>
    public Func<bool> FullScreen { get; init; } = () => false;
    /// <summary>Which programs run and which one is in front, for the game profiles.</summary>
    public Func<IPrograms> Programs { get; init; } = () => new SimulatedPrograms();
    public GameTimes GameTimes { get; init; } = GameTimes.Default;
    /// <summary>The clipboard: text to it (false when another program keeps it busy), and from it.</summary>
    public Func<string, bool> Copy { get; init; } = _ => true;
    public Func<string?> Paste { get; init; } = () => null;
    /// <summary>Global hotkeys. Simulated unless told otherwise, so no test takes keys from anybody.</summary>
    public Func<Input.IHotkeyHost> Hotkeys { get; init; } = () => new Input.SimulatedHotkeys();
    /// <summary>Pixels of a tray icon on the taskbar's screen, now.</summary>
    public Func<int> TraySize { get; init; } = UI.TrayIcon.TraySize;
    /// <summary>For the tests: answers instead of the internet when a share link is imported.</summary>
    public Func<System.Net.Http.HttpMessageHandler>? Web { get; init; }
    /// <summary>Plays the music of the blind comparison.</summary>
    public Func<Sound.ILoopPlayer> LoopPlayer { get; init; } = () => new Sound.SilentPlayer();
    public TimeSpan? BlindFade { get; init; }
    /// <summary>Microphones and outputs for the voice processing. Simulated unless told otherwise, so no test can open a real one.</summary>
    public Sound.IVoiceDevices Voice { get; init; } = new Sound.SimulatedVoice();
    /// <summary>For the tests: shortens the waits before a microphone is tried again.</summary>
    public double VoiceHurry { get; init; } = 1;
    /// <summary>A web page or a page of Windows' settings; false when it couldn't be opened.</summary>
    public Func<string, bool> OpenLink { get; init; } = _ => true;
    /// <summary>Windows' own 3D sound setting.</summary>
    public ISpatialSound Spatial { get; init; } = new SimulatedSpatialSound();
    /// <summary>Plays a WAV file from memory, null stops it; false when Windows can't. Without it there is no sound.</summary>
    public Func<byte[]?, bool>? PlaySound { get; init; }
    /// <summary>How long a base station that was just plugged in, or woke up, is left alone to start.</summary>
    public TimeSpan StartTime { get; init; } = TimeSpan.FromSeconds(4);
    public TimeSpan ReconnectEvery { get; init; } = TimeSpan.FromSeconds(3);

    public static AppServices Real() => new()
    {
        OpenStation = NovaProDevice.TryOpen,
        Headsets = new WindowsHid(),
        Audio = new WindowsAudio(),
        VolumeInput = () => new WindowsVolumeInput(),
        GgRunning = GgWatch.IsRunning,
        StartAtSignIn = Install.StorePackage.Running
            ? new Install.StartupTaskStart(new Install.WinRtStartupTask("StartAtSignIn"), () => new Install.CurrentUserRegistry().Get(Install.Setup.RunKey, AppEnv.Id) as string)
            : new Install.RunKeyStart(new Install.CurrentUserRegistry(), Environment.ProcessPath),
        FromStore = Install.StorePackage.Running,
        Documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        LoopPlayer = () => new Sound.WaveLoopPlayer(),
        PcIdle = PcInput.Idle,
        Controller = XInput.State,
        FullScreen = PcInput.FullScreen,
        Mix = () => new WindowsMixSystem(),
        Programs = () => new WindowsPrograms(),
        Spatial = new WindowsSpatialSound(),
        PlaySound = SpatialPlayer.Play,
        Hotkeys = () => new Input.WindowsHotkeys(),
        Copy = UI.ImportDialog.CopyText,
        Paste = UI.ImportDialog.PasteText,
        Voice = new Sound.WasapiVoice(),
        OpenLink = UI.MainWindow.OpenWithWindows,
        ScreenOf = UI.MonitorHelper.RoomFor,
    };

    /// <summary>What can stand after `--demo=`, besides nothing for the Nova Pro Wireless.</summary>
    public static IEnumerable<string> DemoNames => SimulatedHeadset.Demos.Select(d => d.Name).Append("wrongport");

    /// <summary>One of <see cref="DemoNames"/>, or null for the Nova Pro Wireless.</summary>
    public static AppServices Simulated(string? headset = null)
    {
        if (headset != null)
        {
            var bus = new SimulatedBus();
            if (headset == "wrongport") bus.Add(0x2246);
            else bus.Headsets.Add(SimulatedHeadset.Demo(headset));
            return new() { OpenStation = () => null, Headsets = bus, Audio = new SimulatedAudio { InputModel = bus.Headsets.FirstOrDefault()?.Model.Id }, Copy = UI.ImportDialog.CopyText, Paste = UI.ImportDialog.PasteText, ScreenOf = UI.MonitorHelper.RoomFor, Hotkeys = () => new Input.WindowsHotkeys() };
        }
        var station = new SimulatedStation();
        return new() { OpenStation = station.Open, Audio = new SimulatedAudio(), Copy = UI.ImportDialog.CopyText, Paste = UI.ImportDialog.PasteText, OpenLink = UI.MainWindow.OpenWithWindows, Programs = SimulatedPrograms.Demo, ScreenOf = UI.MonitorHelper.RoomFor, Hotkeys = () => new Input.WindowsHotkeys() };
    }
}

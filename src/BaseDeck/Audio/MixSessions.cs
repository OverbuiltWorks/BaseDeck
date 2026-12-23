using System.IO;

namespace BaseDeck.Audio;

/// <summary>Which end of the mix a program belongs to.</summary>
internal enum MixSide { Game, Chat, Off }

/// <summary>What Windows has to say about its programs' sound, without details: look again.</summary>
internal enum MixSignal
{
    /// <summary>Another program or the user changed a level.</summary>
    Levels,
    /// <summary>A program started, stopped or ended its sound.</summary>
    Sessions,
    /// <summary>The device or Windows' sound service went away.</summary>
    Lost,
    /// <summary>Windows starts or stops turning other sounds down for a call.</summary>
    Ducking,
}

/// <summary>One line in Windows' volume mixer: a program's sound on one output (an "audio session").</summary>
internal interface IMixSession : IDisposable
{
    /// <summary>Unique, also between two running copies of a program.</summary>
    string InstanceId { get; }
    /// <summary>The same every time this program runs: what Windows remembers its volume by.</summary>
    string Id { get; }
    uint ProcessId { get; }
    /// <summary>The program the user knows: for a page shown inside another program, that program.</summary>
    string? Path { get; }
    bool IsSystemSounds { get; }
    bool IsPlaying { get; }
    /// <summary>The program has closed it, or is no longer running.</summary>
    bool IsOver { get; }
    /// <summary>0 to 1; null when Windows doesn't answer.</summary>
    float? Volume { get; }
    bool IsMuted { get; }
    bool SetVolume(float volume);
    /// <summary>Report changes from now on.</summary>
    void Follow();
}

/// <summary>Windows' volume mixer for one output. Used from one thread, except for the event.</summary>
internal interface IMixSystem : IDisposable
{
    bool Open(string endpointId);
    void Close();
    /// <summary>Every session of the open output. Ones already known may be among them, also twice: the caller disposes those.</summary>
    IReadOnlyList<IMixSession> Discover();
    /// <summary>Programs playing to other outputs: path, and the name of the output.</summary>
    IReadOnlyList<(string Path, string Output)> Elsewhere();
    /// <summary>What a program calls itself, and its icon (frozen).</summary>
    (string? Name, System.Windows.Media.ImageSource? Icon) Look(string path);
    /// <summary>The program was certainly removed from this PC.</summary>
    bool IsUninstalled(string path);
    /// <summary>Raised on a system thread, but never for a change made through <see cref="IMixSession.SetVolume"/>.</summary>
    event Action<MixSignal>? Signal;
}

/// <summary>What is known about programs by their file name.</summary>
internal static class MixPrograms
{
    private static HashSet<string> Names(params string[] names) => new(names, StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> Chat = Names("discord", "discordptb", "discordcanary", "vesktop", "ts3client_win64", "ts3client_win32", "teamspeak",
        "ms-teams", "ms-teams_modulehost", "teams", "zoom", "slack", "mumble", "telegram", "signal", "element", "whatsapp", "whatsapp.root", "skype", "guilded", "ventrilo", "webex");
    private static readonly HashSet<string> Browsers = Names("chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "zen", "librewolf");
    /// <summary>Sonar plays everybody's sound once more; BaseDeck's own makes none.</summary>
    private static readonly HashSet<string> Ignored = Names([.. Device.GgWatch.ProcessNames, "basedeck"]);

    /// <summary>A program's file name without ".exe": what the user's choice is remembered by.</summary>
    public static string KeyOf(string path)
    {
        var name = Path.GetFileName(path);
        return (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name).ToLowerInvariant();
    }

    public static bool IsIgnored(string key) => Ignored.Contains(key);
    public static bool IsBrowser(string key) => Browsers.Contains(key);
    public static bool IsChat(string key) => Chat.Contains(key);
    /// <summary>Until the user says otherwise. Windows' own sounds (explorer) are left alone like its system sounds.</summary>
    public static MixSide Default(string key) => IsChat(key) ? MixSide.Chat : key == "explorer" ? MixSide.Off : MixSide.Game;

    /// <summary>"C:\…\My Game-Win64-Shipping.exe" → "My Game", for programs that don't say what they are called.</summary>
    public static string NameFromFile(string path)
    {
        var name = Path.GetFileName(path);
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int unreal = name.IndexOf("-Win64-", StringComparison.OrdinalIgnoreCase);
        return unreal > 0 ? name[..unreal] : name;
    }

    /// <summary>
    /// The path inside a session's identifier, "{endpoint}|\Device\HarddiskVolume3\…\app.exe%b{guid}". Undocumented, so only
    /// for programs that Windows doesn't let us ask.
    /// </summary>
    public static string? PathFromId(string id)
    {
        int bar = id.IndexOf('|'), end = id.LastIndexOf("%b", StringComparison.Ordinal);
        if (bar < 0) return null;
        var path = end > bar ? id[(bar + 1)..end] : id[(bar + 1)..];
        return path.Contains('\\') && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    /// <summary>
    /// The program that shows a web page inside itself (WhatsApp, Teams…), found by going up from the process that plays the
    /// sound. Process numbers are reused, so a "parent" that is younger than its child is somebody else.
    /// </summary>
    public static string? HostOf(uint pid, Func<uint, (uint Parent, long Started, string? Path)?> look)
    {
        if (look(pid) is not { } child) return null;
        for (int up = 0; up < 6; up++)
        {
            if (child.Parent == 0 || look(child.Parent) is not { Path: { } path } parent || parent.Started > child.Started) return null;
            if (KeyOf(path) != WebView) return path;
            child = parent;
        }
        return null;
    }
    public const string WebView = "msedgewebview2";
}

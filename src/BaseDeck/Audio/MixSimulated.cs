using System.Windows.Media;

namespace BaseDeck.Audio;

/// <summary>
/// Windows' volume mixer for `--demo` and the tests. Like the real one it remembers every program's level by itself, and
/// gives it to the program's next session.
/// </summary>
internal sealed class SimulatedMix : IMixSystem
{
    public const string Headset = "sim-out"; // as in SimulatedAudio

    public sealed class Session(SimulatedMix owner, string endpoint, string path, uint pid, string stream) : IMixSession
    {
        public string Endpoint => endpoint;
        public string InstanceId { get; } = $"{endpoint}|{path}%b{stream}|{pid}";
        public string Id { get; } = $"{endpoint}|{path}%b{stream}";
        public uint ProcessId => pid;
        public string? Path { get; set; } = path;
        public bool IsSystemSounds { get; set; }
        public bool IsPlaying { get; set; } = true;
        public bool IsOver { get; set; }
        public bool IsMuted { get; set; }
        /// <summary>Doesn't answer yet.</summary>
        public bool Silent;
        /// <summary>What BaseDeck set, in order.</summary>
        public List<float> Written { get; } = [];
        public float Level = 1;
        /// <summary>The program's answer to a change made by somebody else, for programs that insist.</summary>
        public Func<float, float>? Reaction;

        public float? Volume { get { lock (owner._lock) return owner.Gone || Silent ? null : Level; } }
        public bool SetVolume(float volume)
        {
            lock (owner._lock)
            {
                if (owner.Gone) return false;
                Written.Add(volume);
                if (IsOver && !owner.RemembersLate) return true;
                Level = owner._remembered[Id] = volume;
                if (Reaction == null) return true;
                Level = owner._remembered[Id] = Reaction(volume);
            }
            owner.Signal?.Invoke(MixSignal.Levels);
            return true;
        }
        /// <summary>The program itself, or the user in Windows' volume mixer.</summary>
        public void Change(float level)
        {
            lock (owner._lock) Level = owner._remembered[Id] = level;
            owner.Signal?.Invoke(MixSignal.Levels);
        }
        /// <summary>The program ends.</summary>
        public void End()
        {
            lock (owner._lock) { IsOver = true; IsPlaying = false; owner._sessions.Remove(this); }
            owner.Signal?.Invoke(MixSignal.Sessions);
        }
        public void Pause() { IsPlaying = false; owner.Signal?.Invoke(MixSignal.Sessions); }
        public void Follow() { }
        public void Dispose() { }
    }

    private readonly object _lock = new();
    private readonly List<Session> _sessions = [];
    private readonly Dictionary<string, float> _remembered = [];
    private readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase);
    private string? _open;
    private uint _nextPid = 100;

    /// <summary>The headset is unplugged.</summary>
    public bool Gone { get; set; }
    /// <summary>Does a level set after a program closed reach Windows' memory? (Not known of the real one.)</summary>
    public bool RemembersLate { get; set; }
    /// <summary>Report every session twice, as when it is both announced and listed.</summary>
    public bool Twice { get; set; }
    public HashSet<string> Uninstalled { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>How often the output was opened, and its sessions were asked for.</summary>
    public int Opened, Looked;
    public bool IsOpen => _open != null;

    public event Action<MixSignal>? Signal;
    public void Raise(MixSignal s) => Signal?.Invoke(s);

    /// <summary>A program starts to play. Its level is what Windows remembers of it.</summary>
    public Session Start(string path, string? name = null, float? level = null, string endpoint = Headset, string stream = "{0}", uint? pid = null)
    {
        Session s;
        lock (_lock)
        {
            s = new Session(this, endpoint, path, pid ?? _nextPid++, stream);
            if (level is float l) _remembered[s.Id] = l;
            s.Level = _remembered.GetValueOrDefault(s.Id, 1);
            if (name != null) _names[path] = name;
            _sessions.Add(s);
        }
        Signal?.Invoke(MixSignal.Sessions);
        return s;
    }

    public bool Open(string endpointId)
    {
        Opened++;
        if (Gone) return false;
        _open = endpointId;
        return true;
    }
    public void Close() => _open = null;

    public IReadOnlyList<IMixSession> Discover()
    {
        lock (_lock)
        {
            Looked++;
            var here = Gone ? [] : _sessions.Where(s => s.Endpoint == _open).ToList();
            return Twice ? [.. here, .. here] : here;
        }
    }

    public IReadOnlyList<(string Path, string Output)> Elsewhere()
    {
        lock (_lock) return _sessions.Where(s => s.Endpoint != _open && s.IsPlaying).Select(s => (s.Path!, s.Endpoint)).ToList();
    }

    public (string? Name, ImageSource? Icon) Look(string path) => (_names.GetValueOrDefault(path), null);
    public bool IsUninstalled(string path) => Uninstalled.Contains(path);
    public void Dispose() => Close();

    /// <summary>Some programs for the demo.</summary>
    public static SimulatedMix WithPrograms()
    {
        var m = new SimulatedMix();
        m.Start(@"C:\Demo\StarCourier-Win64-Shipping.exe", level: 0.8f);
        m.Start(@"C:\Demo\Discord.exe", "Discord");
        m.Start(@"C:\Demo\chrome.exe", "Google Chrome", 0.6f).IsPlaying = false;
        m.Start(@"C:\Demo\Spotify.exe", "Spotify", 0.45f).IsPlaying = false;
        return m;
    }
}
